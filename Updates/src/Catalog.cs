using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using PluginInstaller;

namespace PluginStore
{
    /// <summary>One plugin in the list, with what comes along with it.</summary>
    internal sealed class Entry
    {
        public string Id, Name, About, Needs, For, Group, Guide, File, Sha256;
        public long Size;
        public Image Icon;
        public Plugin Plugin;
        public Extension Extension;
        /// <summary>The plugin works without its extension.</summary>
        public bool Optional;
        public List<Tool> Tools;

        /// <summary>The thing itself: the plugin, or an extension that has none.</summary>
        public Part Main => (Part)Plugin ?? Extension;
        public bool Installed => Main.Version != null;
        public bool HasUpdate => Installed && Main.State == State.Old || Extension != null && Extension.State == State.Old;
        /// <summary>The plugin is there, but something it cannot do without is not.</summary>
        public bool Unfinished => Installed && !HasUpdate && (Extension != null && !Optional && Extension.State != State.Ok || Tools.Any(t => t.State == State.Missing));

        public void Look()
        {
            Plugin?.Look();
            Extension?.Look();
            foreach (var t in Tools) t.Look();
        }

        /// <summary>What a click on its button gets, in this order.</summary>
        /// <param name="deck">Without a Stream Deck only an extension that works by itself (Video Snap).</param>
        public IEnumerable<Part> Todo(bool deck = true)
        {
            bool had = Installed;
            if (Plugin == null) { yield return Extension; yield break; }
            if (!deck) { if (Extension != null && Extension.File == File) yield return Extension; yield break; }
            foreach (var t in Tools) yield return t;
            yield return Plugin;
            // Something optional that was left out before is not pushed again with an update.
            if (Extension != null && !(Optional && had && Extension.State == State.Missing)) yield return Extension;
        }
    }

    /// <summary>The list on GitHub: plugins.json in the release "plugins", made by package.ps1.</summary>
    internal sealed class Catalog
    {
        public const string Site = "https://github.com/StanvanDaalen/streamdeck-plugins";
        private const string Release = Site + "/releases/download/plugins/";
        /// <summary>The form of the list this program can read.</summary>
        private const int Format = 1;

        public readonly List<Entry> Entries = new List<Entry>();
        public readonly List<string> Groups = new List<string>();
        private readonly Dictionary<string, byte[]> _small = new Dictionary<string, byte[]>();
        private readonly Dictionary<string, string> _taken = new Dictionary<string, string>();

        /// <summary>The last list, so the key knows something right after a start without internet.</summary>
        private static string Kept => Path.Combine(Places.Local, "Stream Deck Plugins", "plugins.json");

        public static Catalog Load()
        {
            string text;
            if (Places.Test != null) text = System.IO.File.ReadAllText(Path.Combine(Places.Test, "release", "plugins.json"), Encoding.UTF8);
            else
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var ask = (HttpWebRequest)WebRequest.Create(Release + "plugins.json");
                ask.UserAgent = "StreamDeckPlugins";
                ask.Timeout = ask.ReadWriteTimeout = 20000;
                using (var answer = ask.GetResponse()) using (var r = new StreamReader(answer.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
            }
            var list = new Catalog(Json.Parse(text));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Kept));
                System.IO.File.WriteAllText(Kept, text, new UTF8Encoding(false));
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return list;
        }

        public static Catalog Last()
        {
            try { return Json.Read(Kept) is object o ? new Catalog(o) : null; }
            catch (Exception) { return null; }
        }

        private Catalog(object o)
        {
            if (!(Json.Get(o, "format") is int format) || format > Format) throw new Exception("There is a newer version of this app. Get it from " + Site);
            foreach (var x in Json.Items(o, "extensions"))
                if (Json.Text(x, "zip") is string zip) _small[Json.Text(x, "id") + ".zip"] = Convert.FromBase64String(zip);
            foreach (var g in Json.Items(o, "groups"))
            {
                Groups.Add(Json.Text(g, "name"));
                foreach (var x in Json.Items(g, "plugins"))
                {
                    var e = new Entry
                    {
                        Id = Json.Text(x, "id"), Name = Json.Text(x, "name"), About = Json.Text(x, "about"), Needs = Json.Text(x, "needs"), For = Json.Text(x, "for"), Group = Json.Text(g, "name"),
                        Guide = Site + "/blob/main/docs/plugins/" + Json.Text(x, "guide"), File = Json.Text(x, "file"), Sha256 = Json.Text(x, "sha256"), Size = Convert.ToInt64(Json.Get(x, "size") ?? 0), Optional = Json.Get(x, "optional") is true,
                    };
                    // These become names of files and folders.
                    if (!Plain(e.Id) || !Plain(e.File)) throw new Exception("The list of plugins is damaged.");
                    if (Json.Text(x, "icon") is string icon) e.Icon = Image.FromStream(new MemoryStream(Convert.FromBase64String(icon)));
                    e.Plugin = new Plugin(e.Id) { Name = e.Name, Newest = Json.Text(x, "version"), File = e.File };
                    e.Tools = Tool.For(e.Id).ToList();
                    if (Json.Text(x, "extension") is string id && Json.Items(o, "extensions").FirstOrDefault(y => Json.Text(y, "id") == id) is object ext)
                        e.Extension = new Extension(Json.Text(ext, "folder")) { Name = Json.Text(ext, "name"), Newest = Json.Text(ext, "version"), File = _small.ContainsKey(id + ".zip") ? id + ".zip" : e.File };
                    Entries.Add(e);
                }
            }
            // Extensions without a plugin. Apart from the groups, so an app from before this still reads the list.
            if (Json.Get(o, "chrome") is object chrome)
            {
                var group = Json.Text(chrome, "name");
                Groups.Add(group);
                foreach (var x in Json.Items(chrome, "extensions"))
                {
                    var id = Json.Text(x, "extension");
                    if (!_small.ContainsKey(id + ".zip")) continue;
                    var ext = Json.Items(o, "extensions").First(y => Json.Text(y, "id") == id);
                    Entries.Add(new Entry
                    {
                        Id = id, Name = Json.Text(x, "name"), About = Json.Text(x, "about"), Needs = Json.Text(x, "needs"), For = "Chrome extension", Group = group, Guide = Json.Text(x, "guide"), File = id + ".zip",
                        Icon = Image.FromStream(new MemoryStream(Convert.FromBase64String(Json.Text(x, "icon")))), Tools = new List<Tool>(),
                        Extension = new Extension(Json.Text(ext, "folder")) { Name = Json.Text(ext, "name"), Newest = Json.Text(ext, "version"), File = id + ".zip" },
                    });
                }
            }
            Look();
        }

        private static bool Plain(string s) => !string.IsNullOrEmpty(s) && s.All(c => c < 128 && char.IsLetterOrDigit(c) || c == '.' || c == '-') && !s.Contains("..");

        public void Look() { foreach (var e in Entries) e.Look(); }
        public int Updates => Entries.Count(e => e.HasUpdate);
        public int Have => Entries.Count(e => e.Installed);

        /// <summary>A file of the release, only when it is exactly the one in the list.</summary>
        public string Fetch(string name, Action<string> say)
        {
            var file = Path.Combine(Places.Temp(), name);
            if (_small.TryGetValue(name, out var zip)) { System.IO.File.WriteAllBytes(file, zip); return file; }
            // Video Snap is asked for twice: its extension and its keys.
            if (_taken.TryGetValue(name, out var there) && System.IO.File.Exists(there)) return there;
            var e = Entries.First(x => x.File == name);
            if (Places.Test != null) System.IO.File.Copy(Path.Combine(Places.Test, "release", name), file, true);
            else file = Download.Get(Release + name, e.Sha256, say);
            return _taken[name] = file;
        }
    }
}
