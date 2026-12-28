using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SetupKey;

/// <summary>
/// What you choose in a window of Explorer: a file, a shortcut, a program or a folder. A program becomes an app of the setup
/// and a link to a website a Chrome window. The rest opens as with a double-click, and its window is looked for afterwards.
/// </summary>
internal static class Files
{
    // ---------- choosing ----------

    private static int _open;
    private static IntPtr _owner;

    /// <summary>Shows the window to choose in. Empty when you cancel, or when it is open already (that one comes to the front).</summary>
    public static async Task<List<string>> Browse(bool folders)
    {
        if (Interlocked.Exchange(ref _open, 1) == 1) { ToFront(_owner); return new(); }
        try
        {
            var done = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var t = new Thread(() => { try { done.SetResult(Show(folders)); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            return await done.Task;
        }
        finally { Interlocked.Exchange(ref _open, 0); }
    }

    private static List<string> Show(bool folders)
    {
        Win.SetThreadDpiAwarenessContext(-4); // sharp on every monitor
        GetCursorPos(out var at);
        // A window of our own that you do not see: the dialog opens where your mouse is, and in front of everything.
        _owner = CreateWindowExW(0x88, "Static", "", 0x90000000, at.X, at.Y, 1, 1, 0, 0, 0, 0);
        var dialog = (IFileOpenDialog)new FileOpenDialog();
        try
        {
            ToFront(_owner);
            var id = folders ? new Guid("5b1f7a52-6d0c-4a55-9a53-0f7c1d1c2a02") : new Guid("5b1f7a52-6d0c-4a55-9a53-0f7c1d1c2a01");
            dialog.SetClientGuid(ref id); // each remembers its own last folder
            dialog.GetOptions(out uint options);
            // Several at a time, only what is on a disk, and nothing in "recent files". A shortcut itself, not what it points to.
            dialog.SetOptions(options | 0x200 | 0x40 | 0x1000 | 0x2000000 | (folders ? 0x20u : 0x100000u));
            dialog.SetTitle(folders ? "Choose folders for this setup" : "Choose files, shortcuts or programs for this setup");
            dialog.SetOkButtonLabel("Add to setup");
            var item = typeof(IShellItem).GUID;
            if (SHCreateItemFromParsingName("shell:Desktop", 0, ref item, out var desktop) == 0) dialog.SetDefaultFolder(desktop);
            var list = new List<string>();
            int hr = dialog.Show(_owner);
            if (hr == unchecked((int)0x800704C7)) return list; // cancelled
            Marshal.ThrowExceptionForHR(hr);
            dialog.GetResults(out var results);
            results.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                results.GetItemAt(i, out var one);
                if (one.GetDisplayName(0x80058000, out var text) != 0) continue;
                if (Marshal.PtrToStringUni(text) is { Length: > 0 } path) list.Add(path);
                Marshal.FreeCoTaskMem(text);
            }
            return list;
        }
        finally { Marshal.ReleaseComObject(dialog); DestroyWindow(_owner); _owner = 0; }
    }

    /// <summary>Windows only lets the program you work in bring a window to the front, so we join that one for a moment.</summary>
    private static void ToFront(IntPtr h)
    {
        if (h == 0) return;
        var dialog = GetLastActivePopup(h);
        uint mine = GetCurrentThreadId(), theirs = Win.GetWindowThreadProcessId(Win.GetForegroundWindow(), out _);
        bool joined = theirs != 0 && theirs != mine && AttachThreadInput(mine, theirs, true);
        SetForegroundWindow(dialog != 0 ? dialog : h);
        if (joined) AttachThreadInput(mine, theirs, false);
    }

    // ---------- what it becomes in a setup ----------

    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
    /// <summary>They start a game; the window of the game is another one.</summary>
    private const string Launchers = @"steam|steamwebhelper|EpicGamesLauncher|Battle\.net( Launcher)?|upc|UbisoftConnect|EADesktop|EALauncher|GalaxyClient";
    /// <summary>Programs that open something else when they get an instruction: their own window says nothing about it.</summary>
    private static readonly Regex Starters = new(@"^(" + Launchers + "|cmd|powershell|pwsh|wt|wscript|cscript|mshta|pythonw?|py|javaw?|node|rundll32|explorer)$", RegexOptions.IgnoreCase);

    /// <summary>Asks the shell about shortcuts, so on an STA thread of its own.</summary>
    public static async Task<List<SavedWindow>> Make(IEnumerable<string> paths, SavedSetup setup)
    {
        var done = new TaskCompletionSource<List<SavedWindow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            var list = new List<SavedWindow>();
            foreach (var p in paths)
                try { list.Add(From(p, setup)); }
                catch (Exception e) { Log.Write("file: " + e.Message); if (File.Exists(p)) list.Add(Plain(p)); }
            // Without a place of its own yet: in the middle of the main monitor.
            foreach (var w in list) if (w.Place.Monitor.Length == 0 && Desk.Middle() is { } middle) w.Place = middle;
            done.SetResult(list);
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return await done.Task;
    }

    private static SavedWindow From(string path, SavedSetup setup)
    {
        if (Directory.Exists(path)) return Folder(path);
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".exe": return Program(path, "", "", null, setup) ?? Plain(path);
            case ".url":
                var url = Line(path, "URL");
                return Chrome.AnyConnected && IsWeb(url) ? Site(url, Path.GetFileNameWithoutExtension(path), "", setup) : Plain(path);
            case ".lnk":
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
                dynamic item = shell.NameSpace(Path.GetDirectoryName(path)!).ParseName(Path.GetFileName(path));
                string Get(string name) => item.ExtendedProperty(name) as string ?? "";
                string target = Get("System.Link.TargetParsingPath"), args = Get("System.Link.Arguments"), id = Get("System.AppUserModel.ID");
                if (Directory.Exists(target)) return Folder(target);
                if (!File.Exists(target) && ((string, string, string)?)InStartMenu((object)shell, target) is { } app)
                {
                    // Dragged out of the Start menu: it points to the entry there, and not to a program.
                    (target, args, id) = app;
                    if (target.Contains("://")) return Plain(StartLink(target) ?? path, Path.GetFileNameWithoutExtension(path));
                }
                if (target.Length == 0 && id.Contains('!')) return new SavedWindow { Name = Path.GetFileNameWithoutExtension(path), Title = Path.GetFileNameWithoutExtension(path), AppId = id, Store = true };
                if (Code.Is(target) && Code.FolderIn(args) is { } repo) return Code.With(Folder(repo), "code");
                if (target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target)) return Program(target, args, id, path, setup) ?? Plain(path, exe: target);
                return File.Exists(target) && args.Length == 0 && !target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? From(target, setup) : Plain(path);
            default: return Plain(path);
        }
    }

    /// <summary>The program, its instructions and the id of an entry in the Start menu; the program is an address for a game of Steam.</summary>
    private static (string Target, string Args, string Id)? InStartMenu(object from, string target)
    {
        // Dragged from the results of a search, only the name is left of it.
        var name = target.StartsWith("search-ms:", StringComparison.OrdinalIgnoreCase) ? Uri.UnescapeDataString(target[(target.LastIndexOf('\\') + 1)..]) : null;
        if (target.Length == 0) return null;
        dynamic shell = from;
        foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
        {
            string title = item.Name, id = item.Path;
            if (name != null ? title != name : !id.Equals(target, StringComparison.OrdinalIgnoreCase)) continue;
            return (item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? "", item.ExtendedProperty("System.Link.Arguments") as string ?? "", id);
        }
        return null;
    }

    /// <summary>The link in the Start menu with this address: that one has the icon.</summary>
    private static string? StartLink(string address) => new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms }
        .SelectMany(f => Directory.EnumerateFiles(Environment.GetFolderPath(f), "*.url", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        .FirstOrDefault(f => Line(f, "URL").Equals(address, StringComparison.OrdinalIgnoreCase));

    private static string Line(string url, string key)
    {
        try { return File.ReadLines(url).FirstOrDefault(l => l.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))?[(key.Length + 1)..].Trim() ?? ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>The icon Explorer shows. A link names its own; the shell often has only a white page for that at first.</summary>
    public static Bitmap? Icon(string path)
    {
        if (Path.GetExtension(path).Equals(".url", StringComparison.OrdinalIgnoreCase) && Line(path, "IconFile") is { Length: > 0 } file && File.Exists(file)
            && System.Drawing.Icon.ExtractIcon(file, int.TryParse(Line(path, "IconIndex"), out int n) ? n : 0, 256) is { } icon)
            using (icon) return icon.ToBitmap();
        return Apps.ItemIcon(path);
    }

    private static bool IsWeb(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    public static SavedWindow Folder(string path) => new()
    { Kind = "folder", Name = "Folder", Title = path, Folder = path, Exe = Windows + "explorer.exe", Class = "CabinetWClass" };

    private static SavedWindow Plain(string path, string? name = null, string exe = "")
    {
        bool link = Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".exe";
        return new() { Kind = "file", Name = name ?? (link ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path)), Title = path, File = path, Exe = exe };
    }

    private static SavedWindow Site(string url, string title, string profile, SavedSetup setup)
    {
        var w = Editor.ChromeWindow(setup, profile);
        w.Tabs.Add(new SavedTab { Url = url, Title = title, Active = true });
        return w;
    }

    /// <summary>A program as an app of the setup, so it is recognized when it is open already. Null: only open the file.</summary>
    private static SavedWindow? Program(string exe, string args, string id, string? link, SavedSetup setup)
    {
        var name = link != null ? Path.GetFileNameWithoutExtension(link) : null;
        var file = Path.GetFileNameWithoutExtension(exe);
        var profile = Regex.Match(args, "--profile-directory=\"?([^\"]+?)\"?(?= --|$)").Groups[1].Value;
        if (id.Contains("_crx_") && Chrome.Exe(Array.Empty<SavedWindow>()) is { } chrome)
            return new SavedWindow { Name = name ?? file, Title = name ?? file, AppId = id, Exe = chrome, Profile = profile };
        if (file.Equals("chrome", StringComparison.OrdinalIgnoreCase))
        {
            var rest = Regex.Replace(args, "--profile-directory=(\"[^\"]*\"|\\S+)|\"--profile-directory=[^\"]*\"", "").Trim().Trim('"');
            return rest.Length == 0 ? Editor.ChromeWindow(setup, profile) : Chrome.AnyConnected && IsWeb(rest) ? Site(rest, name ?? rest, profile, setup) : null;
        }
        if (Desk.PlacesItself(exe) || args.Length > 0 && Starters.IsMatch(file)) return null;
        if (exe.StartsWith(Windows, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(file, "^(taskmgr|mstsc)$", RegexOptions.IgnoreCase)) return null;
        var real = Apps.Real(exe, args);
        if (name == null)
        {
            try { name = FileVersionInfo.GetVersionInfo(exe).FileDescription?.Trim(); } catch (IOException) { }
            if (name is not { Length: > 0 and < 40 }) name = file;
        }
        // Through its shortcut, which can hold instructions, a folder to start in, or "as administrator".
        return new SavedWindow { Name = name, Title = name, Exe = real, File = real == exe ? link : null };
    }

    // ---------- opening ----------

    /// <summary>Opens it as a double-click does; a message when that did not work.</summary>
    public static string? Start(SavedWindow s)
    {
        var path = s.File!;
        if (!File.Exists(path)) return $"{s.Name} is gone: {path}";
        try
        {
            // A browser would put it beside the tabs of a window you are using.
            if (s.Kind == "file" && !IsLink(path) && Handler(path) is { } app && IsBrowser(app)) Desk.Run(app, new[] { "--new-window", new Uri(path).AbsoluteUri });
            else Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(path)! })?.Dispose();
            return null;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1155) { return $"{s.Name}: Windows has no app to open this with"; }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return $"{s.Name} was not allowed to start"; }
    }

    /// <summary>A script often has no window.</summary>
    public static bool IsScript(SavedWindow s) => Regex.IsMatch(s.File ?? "", @"\.(bat|cmd|vbs|js|ps1|ahk|reg)$", RegexOptions.IgnoreCase);

    /// <summary>How long the key waits for its window.</summary>
    public static TimeSpan Patience(SavedWindow s) => TimeSpan.FromSeconds(IsScript(s) ? 5 : 20);

    // ---------- its window ----------

    /// <summary>The window that a file got, as long as it is open: its title may say nothing about the file.</summary>
    private static readonly ConcurrentDictionary<string, (IntPtr H, string Exe)> Known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>It is opened first and its window looked for afterwards: a file, or a folder in VS Code.</summary>
    public static bool Opens(SavedWindow s) => s.File != null || s.Kind == "code";
    private static string KeyOf(SavedWindow s) => s.File ?? Desk.StartKey(s);

    public static void Remember(SavedWindow s, IntPtr h) { if (Opens(s)) Known[KeyOf(s)] = (h, Win.ProcessOf(h).Item1); }

    private static bool IsLink(string path) => Path.GetExtension(path).ToLowerInvariant() is ".lnk" or ".url" or ".exe" or ".bat" or ".cmd" or ".vbs" or ".appref-ms";
    private static bool IsBrowser(string exe) => Regex.IsMatch(Path.GetFileName(exe), @"^(chrome|msedge|firefox|brave|opera|vivaldi)\.exe$", RegexOptions.IgnoreCase);

    /// <summary>How surely this window shows the file; 0 = not.</summary>
    public static int Score(SavedWindow s, OpenWindow w)
    {
        if (!Opens(s)) return 0;
        // Another folder can be opened in the same window of VS Code, so there the title goes first.
        if (s.Kind == "code" && Code.Shows(s, w) is { } shown) return shown ? 200 : 0;
        if (Known.TryGetValue(KeyOf(s), out var k) && k.H == w.H && k.Exe == w.Exe) return 300;
        if (s.Kind != "file" || s.File == null || w.Kind == "folder") return 0;
        if (Home(s) is { } home) return w.Exe.StartsWith(home, StringComparison.OrdinalIgnoreCase) ? 250 : 0;
        if (IsLink(s.File)) return 0;
        var app = Handler(s.File);
        if (app != null ? !SameApp(app, w.Exe) : IsBrowser(w.Exe)) return 0;
        string name = Path.GetFileName(s.File), stem = Path.GetFileNameWithoutExtension(s.File);
        if (Regex.IsMatch(w.Title, $@"(?<!\w){Regex.Escape(name)}(?!\w)", RegexOptions.IgnoreCase)) return 200;
        // Many apps leave the ".docx" out.
        return stem.Length > 0 && Regex.IsMatch(w.Title, $@"^\W*{Regex.Escape(stem)}(\s+[-–—|\[(].*)?$", RegexOptions.IgnoreCase) ? 150 : 0;
    }

    /// <summary>
    /// Files whose window has a title that says nothing: a new window of the app that opens such files, or the only new window
    /// there is. Not at once, since a title often comes a moment later.
    /// </summary>
    /// <param name="fresh">Windows that came after the press and belong to nothing else in the setup, with when they were first seen.</param>
    public static List<(SavedWindow S, OpenWindow W)> Guess(List<SavedWindow> missing, List<(OpenWindow W, DateTime Seen)> fresh)
    {
        // One that opens a whole set of windows, such as a workspace of PowerToys: none of them is "its" window.
        var files = missing.Where(s => Opens(s) && !Desk.PlacesItself(s.Exe)).ToList();
        var ripe = fresh.Where(f => f.W.Kind == "app" && !Regex.IsMatch(f.W.ExeName, $"^({Launchers})$", RegexOptions.IgnoreCase) && DateTime.UtcNow - f.Seen > TimeSpan.FromSeconds(2.5)).Select(f => f.W).ToList();
        var found = new List<(SavedWindow, OpenWindow)>();
        foreach (var s in files)
        {
            if (s.Kind == "code")
            {
                // Only for a title of your own without the folder in it. Its usual title can take a few seconds, so not too soon.
                var own = fresh.Where(f => Code.Is(f.W.Exe) && Code.Shows(s, f.W) == null && DateTime.UtcNow - f.Seen > TimeSpan.FromSeconds(8)).Select(f => f.W).ToList();
                if (own.Count == 1 && files.Count(f => f.Kind == "code") == 1) { ripe.Remove(own[0]); found.Add((s, own[0])); }
                continue;
            }
            var app = IsLink(s.File!) ? null : Handler(s.File!);
            var w = app != null ? ripe.FirstOrDefault(x => SameApp(app, x.Exe)) : files.Count == 1 && ripe.Count == 1 ? ripe[0] : null;
            if (w == null) continue;
            ripe.Remove(w);
            found.Add((s, w));
        }
        return found;
    }

    private static readonly ConcurrentDictionary<string, (string? Folder, DateTime At)> Homes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For the link of a game of Steam, Epic or Ubisoft: the folder it is installed in. Every window from there is the game.</summary>
    public static string? Home(SavedWindow s)
    {
        if (s.Kind != "file" || s.File == null || !s.File.EndsWith(".url", StringComparison.OrdinalIgnoreCase)) return null;
        if (Homes.TryGetValue(s.File, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(1)) return known.Folder;
        string? folder = null;
        try { folder = FindHome(s.File); } catch (Exception e) { Log.Write($"folder of {s.Name}: {e.Message}"); }
        // Never a whole drive, or a folder with other programs in it.
        folder = folder == null ? null : Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        if (folder != null && (!Directory.Exists(folder) || folder.Count(c => c == '\\') < 3)) folder = null;
        Homes[s.File] = (folder, DateTime.UtcNow);
        return folder;
    }

    private static string? FindHome(string link)
    {
        var url = Line(link, "URL");
        if (Regex.Match(url, @"^steam://(?:rungameid|run|launch)/(\d+)", RegexOptions.IgnoreCase) is { Success: true } steam)
        {
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is not string root) return null;
            var list = Path.Combine(root, "steamapps", "libraryfolders.vdf");
            var libraries = (File.Exists(list) ? Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\"").Select(m => m.Groups[1].Value.Replace(@"\\", @"\")) : Array.Empty<string>()).Prepend(root);
            foreach (var apps in libraries.Select(l => Path.Combine(l, "steamapps")))
                if (Path.Combine(apps, $"appmanifest_{steam.Groups[1].Value}.acf") is var about && File.Exists(about)
                    && Regex.Match(File.ReadAllText(about), "\"installdir\"\\s+\"([^\"]+)\"") is { Success: true } dir) return Path.Combine(apps, "common", dir.Groups[1].Value);
            return null;
        }
        if (Regex.Match(url, @"^uplay://launch/(\d+)", RegexOptions.IgnoreCase) is { Success: true } ubisoft)
            return Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs\" + ubisoft.Groups[1].Value, "InstallDir", null) as string;
        // Epic, and others that take their icon from the game itself.
        var icon = Line(link, "IconFile");
        return url.Length > 0 && !IsWeb(url) && icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !icon.StartsWith(Windows, StringComparison.OrdinalIgnoreCase)
            && !Regex.IsMatch(Path.GetFileNameWithoutExtension(icon), $"^({Launchers})$", RegexOptions.IgnoreCase) ? Path.GetDirectoryName(icon) : null;
    }

    private static bool SameApp(string a, string b)
    {
        static string Bare(string p) => Regex.Replace(p, @"\d+(\.\d+)+", "#");
        return Bare(a).Equals(Bare(b), StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(a).Equals(Path.GetFileNameWithoutExtension(b), StringComparison.OrdinalIgnoreCase)
            || Path.GetDirectoryName(a) is { } d && d.Equals(Path.GetDirectoryName(b), StringComparison.OrdinalIgnoreCase) && !d.StartsWith(Windows, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly ConcurrentDictionary<string, (string? Exe, DateTime At)> Handlers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The program Windows opens such a file with; null when that is an app from the Store or not known.</summary>
    private static string? Handler(string path)
    {
        var ext = Path.GetExtension(path);
        if (ext.Length == 0) return null;
        if (Handlers.TryGetValue(ext, out var known) && DateTime.UtcNow - known.At < TimeSpan.FromMinutes(1)) return known.Exe;
        var text = new StringBuilder(1024);
        uint n = 1024;
        string? exe = AssocQueryStringW(0, 2, ext, "open", text, ref n) == 0 && File.Exists(text.ToString()) ? text.ToString() : null;
        if (exe != null && (exe.StartsWith(Windows, StringComparison.OrdinalIgnoreCase) || exe.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))) exe = null;
        Handlers[ext] = (exe, DateTime.UtcNow);
        return exe;
    }

    // ---------- Windows ----------

    private struct Spot { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Spot p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetLastActivePopup(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int AssocQueryStringW(uint flags, uint what, string assoc, string? extra, StringBuilder text, ref uint n);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")] private class FileOpenDialog { }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem { void BindToHandler(); void GetParent(); [PreserveSig] int GetDisplayName(uint kind, out IntPtr text); }

    [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemArray
    {
        void BindToHandler(); void GetPropertyStore(); void GetPropertyDescriptionList(); void GetAttributes();
        void GetCount(out uint n); void GetItemAt(uint i, out IShellItem item);
    }

    /// <summary>The order is that of Windows; what is not used has no parameters here.</summary>
    [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialog
    {
        [PreserveSig] int Show(IntPtr owner);
        void SetFileTypes(); void SetFileTypeIndex(); void GetFileTypeIndex(); void Advise(); void Unadvise();
        void SetOptions(uint o); void GetOptions(out uint o);
        void SetDefaultFolder(IShellItem i); void SetFolder(); void GetFolder(); void GetCurrentSelection(); void SetFileName(); void GetFileName();
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string s); void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string s);
        void SetFileNameLabel(); void GetResult(); void AddPlace(); void SetDefaultExtension(); void Close();
        void SetClientGuid(ref Guid id); void ClearClientData(); void SetFilter();
        void GetResults(out IShellItemArray items);
    }
}
