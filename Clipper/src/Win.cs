using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace ClipperControl;

internal static partial class Keyboard
{
    /// <summary>Clipper names keys like a browser does (KeyboardEvent.code); the same list as in its hotkey.rs.</summary>
    public static ushort? Vk(string code)
    {
        if (code.Length == 4 && code.StartsWith("Key", StringComparison.Ordinal) && code[3] is >= 'A' and <= 'Z') return code[3];
        if (code.Length == 6 && code.StartsWith("Digit", StringComparison.Ordinal) && char.IsAsciiDigit(code[5])) return code[5];
        if (code.StartsWith("Numpad", StringComparison.Ordinal) && int.TryParse(code.AsSpan(6), out var d) && d is >= 0 and <= 9) return (ushort)(0x60 + d);
        if (code[0] == 'F' && int.TryParse(code.AsSpan(1), out var f) && f is >= 1 and <= 24) return (ushort)(0x70 + f - 1);
        return code switch
        {
            "Backquote" => 0xC0, "Minus" => 0xBD, "Equal" => 0xBB, "BracketLeft" => 0xDB, "BracketRight" => 0xDD, "Backslash" => 0xDC, "Semicolon" => 0xBA, "Quote" => 0xDE,
            "Comma" => 0xBC, "Period" => 0xBE, "Slash" => 0xBF, "Space" => 0x20, "Tab" => 0x09, "Insert" => 0x2D, "Delete" => 0x2E, "Home" => 0x24, "End" => 0x23,
            "PageUp" => 0x21, "PageDown" => 0x22, "PrintScreen" => 0x2C, "Pause" => 0x13, "ScrollLock" => 0x91, "ArrowUp" => 0x26, "ArrowDown" => 0x28, "ArrowLeft" => 0x25,
            "ArrowRight" => 0x27, "NumpadAdd" => 0x6B, "NumpadSubtract" => 0x6D, "NumpadMultiply" => 0x6A, "NumpadDivide" => 0x6F, "NumpadDecimal" => 0x6E,
            _ => null,
        };
    }

    [StructLayout(LayoutKind.Sequential)] private struct Input { public uint Type; public KeyInput Key; private readonly long _pad; }
    [StructLayout(LayoutKind.Sequential)] private struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint n, Input[] list, int size);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out int pid);

    /// <summary>Whether the window you are working in belongs to this program.</summary>
    public static bool InFront(string process)
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
        try { using var p = Process.GetProcessById(pid); return p.ProcessName.Equals(process, StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }

    /// <summary>
    /// Clipper wants exactly these modifiers. Shift or Ctrl held in a game (sprint, crouch) would spoil the shortcut,
    /// so they go up for this moment and come back after it.
    /// </summary>
    public static void Send(ushort vk, bool shift, bool ctrl, bool alt)
    {
        (ushort Vk, bool Want)[] mods = { (0xA0, shift), (0xA1, false), (0xA2, ctrl), (0xA3, false), (0xA4, alt), (0xA5, false) };
        var before = new List<Input>();
        var after = new List<Input>();
        foreach (var (m, want) in mods)
        {
            bool held = (GetAsyncKeyState(m) & 0x8000) != 0;
            if (held == want) continue;
            before.Add(Key(m, !want));
            after.Insert(0, Key(m, want));
        }
        Send(before.Append(Key(vk, false)));
        // Long enough for Clipper to read which modifiers are down.
        Thread.Sleep(40);
        Send(after.Prepend(Key(vk, true)));
    }

    private static Input Key(ushort vk, bool up)
    {
        bool extended = vk is 0xA3 or 0xA5 or (>= 0x21 and <= 0x28) or 0x2C or 0x2D or 0x2E or 0x6F;
        return new Input { Type = 1, Key = new KeyInput { Vk = vk, Scan = (ushort)MapVirtualKey(vk, 0), Flags = (up ? 2u : 0) | (extended ? 1u : 0) } };
    }

    private static void Send(IEnumerable<Input> keys)
    {
        var list = keys.ToArray();
        if (SendInput((uint)list.Length, list, Marshal.SizeOf<Input>()) != list.Length) Log.Write("shortcut not sent: " + Marshal.GetLastWin32Error());
    }
}

/// <summary>Files on the clipboard, as if you copied them in Explorer.</summary>
internal static class FileClipboard
{
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint h);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint h);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint h);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint h);

    public static bool Copy(string path)
    {
        nint window = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, -3, 0, 0, 0); // the clipboard wants an owner
        try
        {
            for (int i = 0; ; i++)
            {
                if (OpenClipboard(window)) break;
                if (i == 20) { Log.Write("clipboard is busy"); return false; }
                Thread.Sleep(25);
            }
            try
            {
                EmptyClipboard();
                // DROPFILES: offset of the list, a point, "not client area" and "wide text"; the list ends with two zeros.
                var names = Encoding.Unicode.GetBytes(path + "\0\0");
                var data = new byte[20 + names.Length];
                data[0] = 20; data[16] = 1;
                names.CopyTo(data, 20);
                return Put(15, data) & Put(RegisterClipboardFormat("Preferred DropEffect"), new byte[] { 1, 0, 0, 0 });
            }
            finally { CloseClipboard(); }
        }
        finally { if (window != 0) DestroyWindow(window); }
    }

    private static bool Put(uint format, byte[] data)
    {
        nint h = GlobalAlloc(2, (nuint)data.Length);
        if (h == 0) return false;
        Marshal.Copy(data, 0, GlobalLock(h), data.Length);
        GlobalUnlock(h);
        if (SetClipboardData(format, h) != 0) return true; // now it belongs to Windows
        GlobalFree(h);
        return false;
    }
}

internal static class Shell
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOp { public nint Window; public uint Func; public string From; public string? To; public ushort Flags; public bool Aborted; public nint Names; public string? Title; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHFileOperation(ref FileOp op);

    /// <summary>To the recycle bin. If that cannot be done Windows asks first, it never just deletes.</summary>
    public static bool Recycle(string path)
    {
        // Undo, no questions, silent, no error box, but a warning when it would be gone for good.
        var op = new FileOp { Func = 3, From = path + "\0", Flags = 0x40 | 0x10 | 0x4 | 0x400 | 0x4000 };
        int r = SHFileOperation(ref op);
        if (r != 0) Log.Write($"recycle bin: {r}");
        return r == 0 && !op.Aborted;
    }

    public static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    public static void Reveal(string path) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false })?.Dispose();
}

/// <summary>The logo of a game: from Steam, else the icon of the program. Kept, so it is also there next time.</summary>
internal static class GameLogo
{
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(nint h, uint flags, StringBuilder name, ref uint size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, nint[] icons, uint[] ids, uint n, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint h);

    private static readonly string Dir = Path.Combine(Log.Dir, "games");
    private static readonly Dictionary<string, (Bitmap? Image, int Pid)> Had = new();

    public static Bitmap? Of(string? game, int pid)
    {
        if (game == null) return null;
        if (Had.TryGetValue(game, out var had) && (had.Image != null || had.Pid == pid)) return had.Image;
        Bitmap? image = null;
        try { image = Find(game, pid); } catch (Exception e) { Log.Write($"logo of {game}: {e.Message}"); }
        Had[game] = (image, pid);
        return image;
    }

    private static Bitmap? Read(string file)
    {
        if (!File.Exists(file)) return null;
        using var ms = new MemoryStream(File.ReadAllBytes(file));
        using var b = new Bitmap(ms);
        return Trim(b);
    }

    private static Bitmap? Find(string game, int pid)
    {
        var name = string.Concat(game.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var kept = Path.Combine(Dir, name + ".png");
        if (Read(kept) is { } b) return b;
        var exe = ExeOf(pid);
        var found = (exe == null ? null : Steam(exe) ?? IconOf(exe)) ?? Read(Path.Combine(ClipperApp.Dir, "icons", name + ".png"));
        if (found != null) { Directory.CreateDirectory(Dir); found.Save(kept, System.Drawing.Imaging.ImageFormat.Png); }
        return found;
    }

    private static string? ExeOf(int pid)
    {
        nint h = OpenProcess(0x1000, false, pid);
        if (h == 0) return null;
        try { var sb = new StringBuilder(1024); uint n = 1024; return QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null; }
        finally { CloseHandle(h); }
    }

    /// <summary>...\steamapps\common\Raft\Raft.exe belongs to the app whose manifest says "installdir" "Raft".</summary>
    private static Bitmap? Steam(string exe)
    {
        const string mark = @"\steamapps\common\";
        int at = exe.IndexOf(mark, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var folder = exe[(at + mark.Length)..].Split('\\')[0];
        var app = Directory.GetFiles(exe[..(at + 11)], "appmanifest_*.acf").FirstOrDefault(f => File.ReadAllText(f).Contains($"\"{folder}\"", StringComparison.OrdinalIgnoreCase));
        if (app == null || Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) is not string steam) return null;
        var id = Path.GetFileNameWithoutExtension(app)["appmanifest_".Length..];
        var cache = Path.Combine(steam, "appcache", "librarycache", id);
        return Directory.Exists(cache) ? Directory.GetFiles(cache, "logo.png", SearchOption.AllDirectories).Select(Read).FirstOrDefault(x => x != null) : null;
    }

    private static Bitmap? IconOf(string exe)
    {
        var icons = new nint[1];
        if (PrivateExtractIcons(exe, 0, 128, 128, icons, new uint[1], 1, 0) is 0 or uint.MaxValue || icons[0] == 0) return null;
        try { using var i = Icon.FromHandle(icons[0]); using var b = i.ToBitmap(); return Trim(b); }
        finally { DestroyIcon(icons[0]); }
    }

    /// <summary>Without the empty edge, and no bigger than needed.</summary>
    private static Bitmap Trim(Bitmap source)
    {
        float k = Math.Min(1, 240f / Math.Max(source.Width, source.Height));
        using var b = new Bitmap(source, Math.Max(1, (int)(source.Width * k)), Math.Max(1, (int)(source.Height * k)));
        int l = b.Width, t = b.Height, r = -1, u = -1;
        for (int y = 0; y < b.Height; y++)
            for (int x = 0; x < b.Width; x++)
                if (b.GetPixel(x, y).A > 24) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); u = Math.Max(u, y); }
        return r < 0 ? new Bitmap(b) : b.Clone(new Rectangle(l, t, r - l + 1, u - t + 1), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
    }
}
