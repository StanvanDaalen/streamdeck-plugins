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
        /// <summary>Short: one line. More: what it does, point by point. News: its last changes, each with a date.</summary>
        public string Short;
        /// <summary>Use: what it is for. Skip: when you do not need it. First: the first step after installing.</summary>
        public string Use, Skip, First, Project;
        /// <summary>Goes: the plugins that go well with it, and why. Adds: the plugins that can do more when this one is there too, and what.</summary>
        public List<(string Project, string Why)> Goes = new List<(string, string)>(), Adds = new List<(string, string)>();
        public string[] More;
        public List<KeyValuePair<string, string>> News;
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

        /// <summary>Until when GitHub wants to be left alone.</summary>
        private static string Wait => Path.Combine(Places.Local, "Stream Deck Plugins", "wait.txt");

        /// <summary>When GitHub was last asked for the list, in local time.</summary>
        public DateTime Asked = DateTime.Now;

        /// <summary>
        /// The list, from GitHub at most once a minute, however often you click: the app and the key share the last one. When GitHub says
        /// it is too busy nobody asks again before the time it gives.
        /// </summary>
        public static Catalog Load()
        {
            var now = DateTime.UtcNow;
            int rest = Places.Test == null ? 60 : int.TryParse(Given("rest.txt"), out var s) ? s : 0;
            if (System.IO.File.Exists(Kept) && now - System.IO.File.GetLastWriteTimeUtc(Kept) is TimeSpan age && age >= TimeSpan.Zero && age.TotalSeconds < rest && Last() is Catalog same) return same;
            var until = System.IO.File.Exists(Wait) ? System.IO.File.GetLastWriteTimeUtc(Wait) : DateTime.MinValue;
            if (until > now && until < now.AddHours(1.1)) throw Busy(until);
            string text;
            try { text = Ask(); }
            catch (WebException e) when (e.Response is HttpWebResponse r)
            {
                bool much = (int)r.StatusCode == 429 || r.StatusCode == HttpStatusCode.Forbidden || r.StatusCode == HttpStatusCode.ServiceUnavailable;
                throw Later(much ? int.TryParse(r.Headers["Retry-After"], out var n) ? n : 600 : 60);
            }
            var list = new Catalog(Json.Parse(text));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Kept));
                System.IO.File.WriteAllText(Kept, text, new UTF8Encoding(false));
                System.IO.File.Delete(Wait);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return list;
        }

        private static Exception Busy(DateTime until) => new Exception($"GitHub is busy. You can check again at {until.ToLocalTime():HH:mm}.");

        private static Exception Later(int seconds)
        {
            var until = DateTime.UtcNow.AddSeconds(Math.Max(60, Math.Min(3600, seconds)));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Wait));
                System.IO.File.WriteAllText(Wait, "");
                System.IO.File.SetLastWriteTimeUtc(Wait, until);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { }
            return Busy(until);
        }

        private static string Given(string file) => System.IO.File.Exists(Path.Combine(Places.Test, file)) ? System.IO.File.ReadAllText(Path.Combine(Places.Test, file)) : null;

        private static string Ask()
        {
            string text;
            if (Places.Test != null)
            {
                System.IO.File.AppendAllText(Path.Combine(Places.Test, "asked.txt"), ".");
                if (int.TryParse(Given("busy.txt"), out var s)) throw Later(s);
                text = System.IO.File.ReadAllText(Path.Combine(Places.Test, "release", "plugins.json"), Encoding.UTF8);
            }
            else
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var ask = (HttpWebRequest)WebRequest.Create(Release + "plugins.json");
                ask.UserAgent = "StreamDeckPlugins";
                ask.Timeout = ask.ReadWriteTimeout = 20000;
                using (var answer = ask.GetResponse()) using (var r = new StreamReader(answer.GetResponseStream(), Encoding.UTF8)) text = r.ReadToEnd();
            }
            return text;
        }

        public static Catalog Last()
        {
            try { return Json.Read(Kept) is object o ? new Catalog(o) { Asked = System.IO.File.GetLastWriteTime(Kept) } : null; }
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
                    Tell(e, x);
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
                    var alone = new Entry
                    {
                        Id = id, Name = Json.Text(x, "name"), About = Json.Text(x, "about"), Needs = Json.Text(x, "needs"), For = "Chrome extension", Group = group, Guide = Json.Text(x, "guide"), File = id + ".zip",
                        Icon = Image.FromStream(new MemoryStream(Convert.FromBase64String(Json.Text(x, "icon")))), Tools = new List<Tool>(),
                        Extension = new Extension(Json.Text(ext, "folder")) { Name = Json.Text(ext, "name"), Newest = Json.Text(ext, "version"), File = id + ".zip" },
                    };
                    Tell(alone, x);
                    Entries.Add(alone);
                }
            }
            Starts(o);
            if (Sets.Count == 0 && Own.Value != null) Starts(_own);
            Look();
        }

        private static object _own;

        /// <summary>Where to start: for what you do, the plugins to take first and what you can add later.</summary>
        public readonly List<(string Name, string About, string[] Start, string[] Add)> Sets = new List<(string, string, string[], string[])>();

        private void Starts(object o)
        {
            foreach (var s in Json.Items(o, "sets")) Sets.Add((Json.Text(s, "name"), Json.Text(s, "about"), Json.Items(s, "start").OfType<string>().ToArray(), Json.Items(s, "later").OfType<string>().ToArray()));
        }

        /// <summary>The plugins that add something to this one.</summary>
        public IEnumerable<(Entry Other, string Why)> Extras(Entry e) => Entries.SelectMany(o => o.Adds.Where(a => a.Project == e.Project).Select(a => (o, a.Why)));

        public Entry Of(string project) => Entries.FirstOrDefault(e => e.Project == project);

        private static readonly Lazy<Dictionary<string, object>> Own = new Lazy<Dictionary<string, object>>(() =>
        {
            using (var r = new StreamReader(System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("catalog"), Encoding.UTF8))
            {
                var all = Json.Parse(r.ReadToEnd());
                _own = all;
                return Json.Items(all, "groups").SelectMany(g => Json.Items(g, "plugins")).Concat(Json.Items(Json.Get(all, "chrome"), "extensions")).ToDictionary(x => Json.Text(x, "extension") is string id && Json.Text(x, "project") == null ? id : Json.Text(x, "file"));
            }
        });

        private static void Tell(Entry e, object x)
        {
            var known = x;
            if (Json.Text(x, "use") == null) x = Own.Value.TryGetValue(e.Id, out var own) || Own.Value.TryGetValue(Path.GetFileNameWithoutExtension(e.File), out own) ? own : x;
            e.Short = Json.Text(x, "short") ?? e.About;
            e.More = Json.Items(x, "more").OfType<string>().ToArray();
            e.Use = Json.Text(x, "use"); e.Skip = Json.Text(x, "skip"); e.First = Json.Text(x, "first"); e.Project = Json.Text(x, "project");
            List<(string, string)> Others(string name) => Json.Items(x, name).Select(g => (Json.Text(g, "project"), Json.Text(g, "why"))).Where(g => g.Item1 != null && g.Item2 != null).ToList();
            e.Goes = Others("goes"); e.Adds = Others("adds");
            e.News = Json.Items(known, "news").Select(n => new KeyValuePair<string, string>(Json.Text(n, "date"), Json.Text(n, "text"))).Where(n => n.Value != null).ToList();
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
