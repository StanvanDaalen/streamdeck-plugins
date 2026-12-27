using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PcStats;

/// <summary>One program with everything it runs: Chrome is one line, not forty.</summary>
/// <param name="Key">Its file; two programs with the same name stay apart.</param>
/// <param name="Memory">Bytes, counted as Task Manager does (memory no other program shares).</param>
/// <param name="Cpu">Percent of the whole processor.</param>
/// <param name="Own">A program of yours that can be closed; false for Windows itself, services and Stream Deck.</param>
internal sealed record App(string Key, string Name, double Memory, double Cpu, List<int> Pids, bool Own);

/// <summary>Which programs run and what they use. One question to Windows for all of them, so it costs next to nothing.</summary>
internal sealed class Apps
{
    private sealed record Proc(int Id, int Parent, long Born, long Time, long Memory, string Name);
    private sealed record Known(string? Path, bool MySession);

    private readonly Dictionary<(int Id, long Born), Known> _known = new();
    private Dictionary<(int Id, long Born), long> _before = new();
    private long _beforeAt;
    private List<App> _last = new();

    /// <summary>All programs, in no order. Within a second of the last call it gives the same answer.</summary>
    public List<App> Read(bool force = false)
    {
        long at = Stopwatch.GetTimestamp();
        double since = _beforeAt == 0 ? double.MaxValue : Stopwatch.GetElapsedTime(_beforeAt, at).TotalSeconds;
        if (since < 0.9 && !force) return _last;
        var all = Snapshot();
        if (all.Count == 0) return _last;
        var byId = all.ToDictionary(p => p.Id);
        foreach (var gone in _known.Keys.Where(k => !byId.TryGetValue(k.Id, out var p) || p.Born != k.Born).ToList()) _known.Remove(gone);

        // After a long pause (or at the first look) there is nothing to compare with yet.
        bool cpu = since < 15;
        double span = since * 1e7 * Environment.ProcessorCount;
        var groups = new Dictionary<string, (double Memory, double Cpu, List<int> Pids, string? Path, string Name, bool Mine)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in all)
        {
            var head = Head(p, byId);
            var k = Look(head);
            var key = k.Path ?? head.Name;
            var g = groups.TryGetValue(key, out var was) ? was : (0, 0, new List<int>(), k.Path, head.Name, false);
            g.Memory += p.Memory;
            if (cpu && _before.TryGetValue((p.Id, p.Born), out long t) && p.Time > t) g.Cpu += 100 * (p.Time - t) / span;
            g.Pids.Add(p.Id);
            g.Mine |= k.MySession;
            groups[key] = g;
        }
        _before = all.ToDictionary(p => (p.Id, p.Born), p => p.Time);
        _beforeAt = at;
        return _last = groups.Select(x => new App(x.Key, NameOf(x.Value.Path, x.Value.Name), x.Value.Memory, x.Value.Cpu, x.Value.Pids, x.Value.Mine && IsOwn(x.Value.Path))).ToList();
    }

    /// <summary>The process a process belongs to: the same program that started it, or for a built-in browser and a recorder that came along, the program around it.</summary>
    private Proc Head(Proc p, Dictionary<int, Proc> byId)
    {
        var head = p;
        bool part = IsPart(p);
        var at = p;
        for (int i = 0; i < 12 && byId.TryGetValue(at.Parent, out var up) && up.Born <= at.Born && up.Id != at.Id; i++, at = up)
        {
            if (part && !IsPart(up)) return Look(up).Path is { } path && !UnderWindows(path) ? up : head;
            if (up.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) head = up;
        }
        return head;
    }

    private bool IsPart(Proc p) => p.Name.Equals("msedgewebview2.exe", StringComparison.OrdinalIgnoreCase)
        || p.Name is "obs64.exe" or "clipper-recorder.exe" && Look(p).Path is { } path
            && path.StartsWith(Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)) + "\\", StringComparison.OrdinalIgnoreCase);

    private Known Look(Proc p)
    {
        if (_known.TryGetValue((p.Id, p.Born), out var k)) return k;
        return _known[(p.Id, p.Born)] = new(PathOf(p.Id), ProcessIdToSessionId(p.Id, out int s) && s == MySession);
    }

    private static readonly int MySession = Process.GetCurrentProcess().SessionId;
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\";
    private static bool UnderWindows(string path) => path.StartsWith(Windows, StringComparison.OrdinalIgnoreCase);

    private static bool IsOwn(string? path) => path != null && !UnderWindows(path)
        && !path.Contains(@"\StreamDeck\", StringComparison.OrdinalIgnoreCase) // Stream Deck and its plugins, this one too
        && !path.Contains(@"\NVIDIA Corporation\", StringComparison.OrdinalIgnoreCase) && !path.Contains(@"\Windows Defender\", StringComparison.OrdinalIgnoreCase);

    // ---------- names ----------

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] Makers = { "Google ", "Microsoft ", "Mozilla ", "NVIDIA " };

    private static string NameOf(string? path, string file)
    {
        var key = path ?? file;
        if (Names.TryGetValue(key, out var hit)) return hit;
        var plain = Path.GetFileNameWithoutExtension(file).Replace("-Win64-Shipping", "");
        if (plain.Length > 1 && char.IsLower(plain[0])) plain = char.ToUpperInvariant(plain[0]) + plain[1..];
        string? name = null;
        try { if (path != null) name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        // Many games carry the name of their engine instead of their own.
        if (string.IsNullOrEmpty(name) || name.Length > 24 || UnderWindows(key) || name is "BootstrapPackagedGame" or "Electron" or "Unity Player" or "UnrealEngine" or "Application") name = plain;
        foreach (var m in Makers) if (name.StartsWith(m, StringComparison.OrdinalIgnoreCase) && name.Length > m.Length) name = name[m.Length..];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        return Names[key] = name;
    }

    public static string Size(double bytes) => bytes >= 1000 * 1048576.0 ? (bytes / 1073741824).ToString("0.0") + " GB" : (bytes / 1048576).ToString("0") + " MB";

    // ---------- windows ----------

    /// <summary>The windows of a program you can see or have minimized, the front one first.</summary>
    public static List<IntPtr> WindowsOf(App a)
    {
        var pids = a.Pids.ToHashSet();
        var found = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out int pid);
            if (pids.Contains(pid) && IsWindowVisible(h) && GetWindow(h, 4) == IntPtr.Zero && GetWindowTextLengthW(h) > 0
                && !(DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0)) found.Add(h);
            return true;
        }, IntPtr.Zero);
        return found.OrderBy(h => IsIconic(h) ? 1 : 0).ToList();
    }

    public static void Show(IntPtr h)
    {
        if (IsIconic(h)) ShowWindowAsync(h, 9);
        uint front = GetWindowThreadProcessId(GetForegroundWindow(), out _), me = GetCurrentThreadId();
        bool joined = front != 0 && front != me && AttachThreadInput(me, front, true);
        BringWindowToTop(h);
        SetForegroundWindow(h);
        if (joined) AttachThreadInput(me, front, false);
        if (GetForegroundWindow() == h) return;
        // Windows only allows this right after input; a tap on Alt counts as that.
        keybd_event(0x12, 0, 0, UIntPtr.Zero);
        keybd_event(0x12, 0, 2, UIntPtr.Zero);
        SetForegroundWindow(h);
    }

    /// <summary>The same as a click on the X of each of its windows: a program can still ask to save.</summary>
    public static void AskToClose(App a) { foreach (var h in WindowsOf(a)) PostMessageW(h, 0x0010, IntPtr.Zero, IntPtr.Zero); }

    /// <summary>Ends what is left of a program without a window. False when Windows does not allow it.</summary>
    public static bool End(App a)
    {
        bool ok = true;
        foreach (int id in a.Pids)
            try { using var p = Process.GetProcessById(id); p.Kill(); }
            catch (ArgumentException) { } // already gone
            catch (InvalidOperationException) { }
            catch (Exception e) { ok = false; Log.Write($"close {a.Name}: {e.Message}"); }
        return ok;
    }

    // ---------- Windows ----------

    private static int _size = 1 << 20;

    /// <summary>SystemProcessInformation: every process with its times and memory, without opening any of them.</summary>
    private static List<Proc> Snapshot()
    {
        var list = new List<Proc>();
        for (int attempt = 0; attempt < 5; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(_size);
            try
            {
                int status = NtQuerySystemInformation(5, buffer, _size, out int needed);
                if (status == unchecked((int)0xC0000004)) { _size = needed + (1 << 17); continue; } // more processes than room
                if (status != 0) return list;
                for (var at = buffer; ;)
                {
                    int next = Marshal.ReadInt32(at), id = (int)Marshal.ReadInt64(at, 80);
                    var text = Marshal.ReadIntPtr(at, 64);
                    // 0 is "idle"; Task Manager does not count it either.
                    if (id != 0)
                        list.Add(new Proc(id, (int)Marshal.ReadInt64(at, 88), Marshal.ReadInt64(at, 32), Marshal.ReadInt64(at, 40) + Marshal.ReadInt64(at, 48), Marshal.ReadInt64(at, 8),
                            text == IntPtr.Zero ? "System" : Marshal.PtrToStringUni(text, (ushort)Marshal.ReadInt16(at, 56) / 2)));
                    if (next == 0) return list;
                    at += next;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        return list;
    }

    private static string? PathOf(int id)
    {
        var h = OpenProcess(0x1000, false, id); // only its name, also for a program that runs as administrator
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int n = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("ntdll.dll")] private static extern int NtQuerySystemInformation(int what, IntPtr buffer, int size, out int needed);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder path, ref int size);
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(int id, out int session);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint what);
    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(IntPtr h);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr h, int what, out int value, int size);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr h, int how);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
