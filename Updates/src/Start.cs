using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using PluginInstaller;

namespace PluginStore
{
    /// <summary>Started by you: the app with all plugins. Started by Stream Deck: the key Plugin Updates.</summary>
    internal static class Start
    {
        public const string Id = "com.stan.updates";

        private static string Own => Path.Combine(Places.Local, "Stream Deck Plugins", "StreamDeckPlugins.exe");

        [STAThread]
        private static int Main(string[] args)
        {
            string Arg(string name) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
            if (Arg("-port") is string port && Arg("-pluginUUID") is string uuid && Arg("-registerEvent") is string register)
            {
                Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile); // otherwise the plugin folder stays locked
                new Key(int.Parse(port), uuid, register).Run().GetAwaiter().GetResult();
                return 0;
            }
            if (Arg("--renew") is string old)
            {
                Environment.CurrentDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                try { using (var p = Process.GetProcessById(int.Parse(old))) p.WaitForExit(10000); } catch (ArgumentException) { } // closed already
                Open(false);
                return 0;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // For the tests. --assets draws the pictures of the plugin; --check and --install write the state of every plugin; --picture draws the window, with --tab and --open (ids of plugins).
            if (Arg("--assets") is string images) { KeyArt.Write(images); return 0; }
            if (Arg("--picture") is string picture) { using (var w = new Store(Arg("--tab"), true, Arg("--open"))) w.Picture(picture); return 0; }
            if (Arg("--check") is string check) { Say(Catalog.Load(), check); return 0; }
            if (Places.Test != null && Arg("--install") is string ids)
            {
                var list = Catalog.Load();
                Inside.Fetch = list.Fetch;
                foreach (var e in list.Entries.Where(e => ids == "updates" ? e.HasUpdate : ids.Split(',').Contains(e.Id)))
                    foreach (var p in e.Todo().ToList()) p.Get(text => { }, null);
                Say(list, Arg("--out"));
                return 0;
            }
            using (var one = new Mutex(true, "StanStreamDeckPlugins" + (Places.Test == null ? "" : "Test"), out var first))
            {
                if (!first) { Native.Front("Stream Deck Plugins"); return 0; }
                Application.Run(new Store(args.Contains("--updates") ? "updates" : null, false));
            }
            return 0;
        }

        private static void Say(Catalog list, string file) =>
            File.WriteAllLines(file, list.Entries.Select(e => $"{e.Id}\t{e.Main.State}\t{e.Main.Version}\t{e.Extension?.State}\t{(e.HasUpdate ? "update" : e.Unfinished ? "unfinished" : "")}\t{e.Plugin?.Note}{e.Extension?.Note}"));

        /// <summary>After an update of the key: its new program waits until this window is closed and then opens the new one.</summary>
        public static bool Renew()
        {
            var file = Path.Combine(Places.Plugins, Id + ".sdPlugin", "bin", "StreamDeckPlugins.exe");
            if (!File.Exists(file)) return false;
            using (var me = Process.GetCurrentProcess()) Process.Start(new ProcessStartInfo(file, "--renew " + me.Id) { UseShellExecute = false })?.Dispose();
            return true;
        }

        /// <summary>Opens the app from the key: a copy outside the plugin folder, so the app can also update the plugin it came from.</summary>
        public static void Open(bool updates)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Own));
            var me = Assembly.GetExecutingAssembly().Location;
            try { File.Copy(me, Own, true); } catch (IOException) when (File.Exists(Own)) { } // it is open already
            Process.Start(new ProcessStartInfo(Own, updates ? "--updates" : "") { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(Own) })?.Dispose();
        }
    }
}
