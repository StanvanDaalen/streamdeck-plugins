using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace SetupKey;

/// <summary>The apps in the Start menu, to put in a setup without opening them first.</summary>
internal static class Apps
{
    private static List<SavedWindow> _all = new();
    private static DateTime _at;
    private static readonly SemaphoreSlim One = new(1, 1);

    public static async Task<List<SavedWindow>> All()
    {
        await One.WaitAsync();
        try
        {
            if (DateTime.UtcNow - _at < TimeSpan.FromMinutes(2)) return _all;
            var done = new TaskCompletionSource<List<SavedWindow>>(TaskCreationOptions.RunContinuationsAsynchronously);
            // Its own STA thread: the shell answers there much faster.
            var t = new Thread(() => { try { done.SetResult(Read()); } catch (Exception e) { Log.Write("apps: " + e.Message); done.SetResult(_all); } }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            _all = await done.Task;
            _at = DateTime.UtcNow;
            return _all;
        }
        finally { One.Release(); }
    }

    private static readonly Regex NoApp = new(@"\b(uninstall|verwijderen|deinstall|readme|command prompt|troubleshooter)\b", RegexOptions.IgnoreCase);
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";

    private static List<SavedWindow> Read()
    {
        var list = new List<SavedWindow>();
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        foreach (dynamic item in shell.NameSpace("shell:AppsFolder").Items())
        {
            try
            {
                string name = item.Name, id = item.Path;
                string exe = item.ExtendedProperty("System.Link.TargetParsingPath") as string ?? "", args = item.ExtendedProperty("System.Link.Arguments") as string ?? "";
                if (NoApp.IsMatch(name)) continue;
                var w = new SavedWindow { Name = name, Title = name };
                if (exe.Length == 0)
                {
                    if (!id.Contains('!')) continue;
                    (w.AppId, w.Store) = (id, true);
                }
                else if (id.Contains("_crx_"))
                {
                    if (Chrome.Exe(Array.Empty<SavedWindow>()) is not { } chrome) continue;
                    (w.AppId, w.Exe) = (id, chrome);
                    w.Profile = Regex.Match(args, "--profile-directory=\"?([^\"]+?)\"?(?= --|$)").Groups[1].Value;
                }
                else
                {
                    if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe)) continue;
                    if (exe.StartsWith(Windows, StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(exe, @"\\(taskmgr|mstsc)\.exe$", RegexOptions.IgnoreCase)) continue;
                    if (Path.GetFileName(exe).Equals("chrome.exe", StringComparison.OrdinalIgnoreCase)) continue; // has its own tile
                    w.Exe = Real(exe, args);
                    if (args.Length > 0 && w.Exe == exe) w.Shortcut = id;
                }
                if (w.Exe.Length > 0 && Desk.PlacesItself(w.Exe)) continue;
                list.Add(w);
            }
            catch (Exception e) when (e is COMException or ArgumentException or IOException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        }
        return list.DistinctBy(w => (w.Name, Desk.StartKey(w))).OrderBy(w => w.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>The program whose window you get. Discord's shortcut starts a small one, which starts the newest "app-1.0.9200\Discord.exe".</summary>
    public static string Real(string exe, string args)
    {
        var dir = Path.GetDirectoryName(exe)!;
        var file = Regex.Match(args, "--processStart \"?([^\" ]+\\.exe)") is { Success: true } m ? m.Groups[1].Value : Path.GetFileName(exe);
        var newest = Directory.GetDirectories(dir, "app-*").Select(d => Path.Combine(d, file)).Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        if (newest != null) return newest;
        var without = Path.Combine(dir, Regex.Replace(file, @" Launcher\.exe$", ".exe")); // Battle.net
        return File.Exists(without) ? without : exe;
    }

    // ---------- icons ----------

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IImageFactory { [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap); }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IImageFactory item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr o);

    /// <summary>The icon the Start menu shows for an app.</summary>
    public static Bitmap? ShellIcon(string id) => ItemIcon(@"shell:AppsFolder\" + id);

    /// <summary>The icon Explorer shows for a file or shortcut.</summary>
    public static Bitmap? ItemIcon(string path)
    {
        var iid = typeof(IImageFactory).GUID;
        if (SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var item) != 0) return null;
        try
        {
            if (item.GetImage(new Size(128, 128), 4, out var h) != 0) return null; // 4: the icon, no thumbnail
            try
            {
                using var flat = Image.FromHbitmap(h);
                if (Image.GetPixelFormatSize(flat.PixelFormat) != 32) return new Bitmap(flat);
                // The transparency is there, but GDI+ does not see it by itself.
                var bits = flat.LockBits(new Rectangle(Point.Empty, flat.Size), ImageLockMode.ReadOnly, flat.PixelFormat);
                try { using var clear = new Bitmap(flat.Width, flat.Height, bits.Stride, PixelFormat.Format32bppPArgb, bits.Scan0); return new Bitmap(clear); }
                finally { flat.UnlockBits(bits); }
            }
            finally { DeleteObject(h); }
        }
        finally { Marshal.ReleaseComObject(item); }
    }
}
