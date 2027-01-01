using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace PluginInstaller
{
    /// <summary>Where things are on this PC. With STAN_INSTALL_TEST set to a folder, everything stays inside that folder.</summary>
    internal static class Places
    {
        public static readonly string Test = Environment.GetEnvironmentVariable("STAN_INSTALL_TEST") is string t && t.Length > 0 ? Path.GetFullPath(t) : null;
        public static readonly string Roaming = Test != null ? Path.Combine(Test, "Roaming") : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        public static readonly string Local = Test != null ? Path.Combine(Test, "Local") : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        public static readonly string Plugins = Path.Combine(Roaming, @"Elgato\StreamDeck\Plugins");
        public static readonly string ChromeData = Path.Combine(Local, @"Google\Chrome\User Data");
        /// <summary>Where Chrome looks for the helper of Video Snap.</summary>
        public static readonly string HelperKey = (Test != null ? @"Software\StanInstallTest\" + Path.GetFileName(Test) + "\\" : @"Software\Google\Chrome\NativeMessagingHosts\") + "nl.stan.sidevideo";

        public static string Temp() => Directory.CreateDirectory(Path.Combine(Test ?? Path.GetTempPath(), "StreamDeckPluginsInstaller")).FullName;
    }

    /// <summary>What is inside this installer. build.ps1 puts it in: info.json, and the files it names.</summary>
    internal static class Inside
    {
        /// <summary>Nothing of this in the app with all plugins (Updates), which gets its files from GitHub.</summary>
        private static readonly object Info = Assembly.GetExecutingAssembly().GetManifestResourceInfo("info") == null ? null : Json.Parse(new StreamReader(Open("info"), Encoding.UTF8).ReadToEnd());
        /// <summary>Gets a file from somewhere else than this program, and says how far it is.</summary>
        public static Func<string, Action<string>, string> Fetch;
        public static readonly string Title = Json.Text(Info, "title");
        /// <summary>What is left to do afterwards, if anything.</summary>
        public static readonly string[] After = Json.Items(Info, "after").OfType<string>().ToArray();

        private static Stream Open(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream(name) ?? throw new Exception($"This installer is damaged: {name} is not in it.");

        public static List<Part> Parts()
        {
            var parts = new List<Part>();
            foreach (var x in Json.Items(Info, "parts"))
            {
                Part p;
                if (Json.Text(x, "id") is string id)
                {
                    p = new Plugin(id);
                    parts.Add(new Tool { Name = "Elgato Stream Deck", About = "The app of your Stream Deck.", Uninstall = "^Elgato Stream Deck", Newest = "6.5", Winget = "Elgato.StreamDeck", Page = "https://www.elgato.com/s/downloads" });
                    parts.AddRange(Tool.For(id));
                }
                else p = new Extension(Json.Text(x, "folder"));
                p.Name = Json.Text(x, "name");
                p.About = Json.Text(x, "about");
                p.Newest = Json.Text(x, "version");
                p.File = Json.Text(x, "file");
                p.Optional = Json.Get(x, "optional") is true;
                parts.Add(p);
            }
            foreach (var p in parts) p.Look();
            // Without a Stream Deck there is nothing to do with keys that you can do without.
            if (parts.OfType<Plugin>().Any(p => p.Optional) && parts.OfType<Tool>().Any(t => t.State == State.Missing)) parts.RemoveAll(p => p is Tool || p is Plugin);
            bool had = parts.Any(p => !(p is Tool) && !p.Optional && p.State != State.Missing);
            // Something optional that was left out before is not pushed again with an update.
            foreach (var p in parts) p.Wanted = !(p.Optional && p.State == State.Missing && had);
            return parts;
        }

        /// <summary>Writes a file that is in this installer to a temporary folder.</summary>
        public static string Take(string name, Action<string> say)
        {
            if (Fetch != null) return Fetch(name, say);
            var file = Path.Combine(Places.Temp(), name);
            using (var from = Open(name)) using (var to = File.Create(file)) from.CopyTo(to);
            return file;
        }

        public static void Done(string file)
        {
            if (Fetch != null && file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return; // Video Snap is needed twice; the app clears the folder when it closes
            try { File.Delete(file); } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
        }
    }

    internal static class Download
    {
        /// <summary>Downloads a file and only keeps it when it is exactly the one that was tested.</summary>
        public static string Get(string url, string sha256, Action<string> say)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var file = Path.Combine(Places.Temp(), Path.GetFileName(new Uri(url).LocalPath));
            var ask = (HttpWebRequest)WebRequest.Create(url);
            ask.UserAgent = "StreamDeckPluginsInstaller";
            using (var hash = SHA256.Create())
            {
                using (var answer = ask.GetResponse())
                using (var from = answer.GetResponseStream())
                using (var to = File.Create(file))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0, all = answer.ContentLength;
                    int shown = -1;
                    for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
                    {
                        to.Write(buffer, 0, n);
                        hash.TransformBlock(buffer, 0, n, null, 0);
                        done += n;
                        int percent = all > 0 ? (int)(done * 100 / all) : 0;
                        if (percent != shown) say($"Downloading… {shown = percent}% of {Math.Max(1, all / 1000000)} MB");
                    }
                    hash.TransformFinalBlock(buffer, 0, 0);
                }
                if (BitConverter.ToString(hash.Hash).Replace("-", "").Equals(sha256, StringComparison.OrdinalIgnoreCase)) return file;
            }
            File.Delete(file);
            throw new Exception("The download is damaged or changed, so it was not opened. Try again.");
        }
    }

    internal static class Versions
    {
        public static bool IsOld(string version, string min) => Number(version) is Version v && Number(min) is Version m && v < m;

        /// <summary>1.2 and 1.2.0 are the same; what comes after the numbers does not count.</summary>
        private static Version Number(string s)
        {
            var n = Regex.Match(s ?? "", @"^\d+(\.\d+){0,3}").Value.Split('.').Where(x => x.Length > 0).Select(x => int.TryParse(x, out var i) ? i : 0).ToList();
            if (n.Count == 0) return null;
            while (n.Count < 4) n.Add(0);
            return new Version(n[0], n[1], n[2], n[3]);
        }

        /// <summary>1.2.1.0 is written as 1.2.1.</summary>
        public static string Short(string s) => s == null ? null : Regex.Replace(s, @"^(\d+\.\d+\.\d+)\.0$", "$1");
    }

    internal static class Json
    {
        public static object Parse(string text) => new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 1000 }.DeserializeObject(text);

        public static object Get(object o, params string[] path)
        {
            foreach (var p in path) if (!(o is Dictionary<string, object> d) || !d.TryGetValue(p, out o)) return null;
            return o;
        }

        public static string Text(object o, params string[] path) => Get(o, path) as string;
        public static IEnumerable<object> Items(object o, params string[] path) => Get(o, path) as object[] ?? new object[0];

        /// <summary>A file that another program may be writing. Null when it is not there or cannot be read.</summary>
        public static object Read(string file)
        {
            try
            {
                if (!File.Exists(file)) return null;
                using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(f, Encoding.UTF8)) return Parse(r.ReadToEnd());
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is ArgumentException || e is InvalidOperationException) { return null; }
        }
    }
}
