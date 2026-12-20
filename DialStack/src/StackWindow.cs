using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace DialStack;

/// <summary>
/// Puts the opened stack exactly over Stream Deck's own window, just as large. Stream Deck gives every window of a
/// plugin 500 x 650 pixels, wherever it likes, and ignores the size the page asks for.
/// </summary>
internal static class StackWindow
{
    private const string Title = "Hold Dial Stack"; // the <title> of stack.html; Stream Deck adds " - Stream Deck"
    private static int _run;

    /// <summary>Waits for the window to open (at most 5 s) and places it. A newer call ends an older one.</summary>
    public static void Place() => new Thread(() =>
    {
        int run = Interlocked.Increment(ref _run);
        try
        {
            SetThreadDpiAwarenessContext(-4); // real pixels on every screen
            for (var sw = Stopwatch.StartNew(); sw.ElapsedMilliseconds < 5000 && run == _run; Thread.Sleep(10))
            {
                var (main, stack) = Find();
                if (stack == 0) continue;
                if (main == 0 || !GetWindowRect(main, out var m)) return;
                // Without NOSENDCHANGING Stream Deck cuts it back to 500 x 650.
                SetWindowPos(stack, 0, m.Left, m.Top, m.Right - m.Left, m.Bottom - m.Top, SwpNoZOrder | SwpNoActivate | SwpNoSendChanging);
                return;
            }
        }
        catch (Exception e) { Log.Write("place window: " + e.Message); }
    }) { IsBackground = true }.Start();

    private static (nint Main, nint Stack) Find()
    {
        var ids = Process.GetProcessesByName("StreamDeck").Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        nint main = 0, stack = 0;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var id);
            if (!ids.Contains(id) || !IsWindowVisible(h) || IsIconic(h)) return true;
            var text = new StringBuilder(200);
            GetWindowText(h, text, text.Capacity);
            var title = text.ToString();
            if (title == "Stream Deck") main = h;
            else if (title.StartsWith(Title, StringComparison.Ordinal)) stack = h;
            return true;
        }, 0);
        return (main, stack);
    }

    private const uint SwpNoZOrder = 0x4, SwpNoActivate = 0x10, SwpNoSendChanging = 0x400;

    private struct Rect { public int Left, Top, Right, Bottom; }
    private delegate bool EnumProc(nint window, nint extra);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, nint extra);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
