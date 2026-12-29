using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Interop.UIAutomationClient;

namespace VpnControl;

/// <summary>
/// The site in the Chrome window that is in front of the other Chrome windows, read from its address bar through Windows
/// UI Automation. The extension could only tell this with a new permission, and Chrome switches an extension off until you
/// agree when an update asks for one. Only looked at while a VPN Site key is on the Stream Deck, and nothing is kept.
/// </summary>
internal static class FrontSite
{
    private const int EditControl = 50004, ControlTypeProperty = 30003, ClassNameProperty = 30012, ValuePattern = 10002;
    private static CUIAutomation? _uia;
    private static IntPtr _window;
    private static IUIAutomationElement? _bar;
    private static int _looking;

    /// <summary>"" when the page in front is not a website, or Chrome is closed.</summary>
    public static string Host { get; private set; } = "";

    /// <summary>Looks again. True when the site changed. Two at once: the second one leaves it to the first.</summary>
    public static bool Look()
    {
        if (Interlocked.Exchange(ref _looking, 1) == 1) return false;
        try
        {
            // A test has no Chrome of its own: it says in a file which site is in front.
            var now = Store.Testing && File.Exists(Path.Combine(Store.Dir, "front.txt")) ? HostOf(File.ReadAllText(Path.Combine(Store.Dir, "front.txt"))) : Read();
            if (now == null || now == Host) return false;
            Host = now;
            return true;
        }
        catch (Exception e) when (e is COMException or IOException or InvalidOperationException) { _bar = null; return false; }
        finally { _looking = 0; }
    }

    /// <summary>Null when it cannot be told now: you are typing in the address bar. Then the last one stays.</summary>
    private static string? Read()
    {
        foreach (var window in Windows())
        {
            if (window != _window || _bar == null)
            {
                _uia ??= new CUIAutomation();
                // By its class: a text field in a web page is an edit control too.
                var isBar = _uia.CreateAndCondition(_uia.CreatePropertyCondition(ControlTypeProperty, EditControl), _uia.CreatePropertyCondition(ClassNameProperty, "OmniboxViewViews"));
                (_window, _bar) = (window, _uia.ElementFromHandle(window).FindFirst(TreeScope.TreeScope_Descendants, isBar));
            }
            if (_bar == null) continue; // an app window without an address bar
            if (_bar.CurrentHasKeyboardFocus != 0) return null;
            return HostOf((_bar.GetCurrentPattern(ValuePattern) as IUIAutomationValuePattern)?.CurrentValue ?? "");
        }
        return "";
    }

    /// <summary>As the menu in Chrome does it (clean and valid in popup.js).</summary>
    internal static string HostOf(string address)
    {
        var host = Regex.Replace(Regex.Replace(Regex.Replace(address.Trim().ToLowerInvariant(), "^https?://", ""), @"^(\*\.|www\.)", ""), "[/:?#].*$", "", RegexOptions.Singleline);
        return Regex.IsMatch(host, @"^[a-z0-9-]+(\.[a-z0-9-]+)+$") ? host : "";
    }

    /// <summary>Chrome's windows, the one in front first.</summary>
    private static List<IntPtr> Windows()
    {
        var ids = System.Diagnostics.Process.GetProcessesByName("chrome").Select(p => { using (p) return (uint)p.Id; }).ToHashSet();
        var found = new List<IntPtr>();
        if (ids.Count > 0) EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || GetWindowTextLength(h) == 0) return true;
            GetWindowThreadProcessId(h, out var id);
            if (!ids.Contains(id)) return true;
            var name = new StringBuilder(64);
            GetClassName(h, name, 64);
            if (name.ToString() == "Chrome_WidgetWin_1") found.Add(h);
            return true;
        }, 0);
        return found;
    }

    private delegate bool Each(IntPtr window, IntPtr more);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Each each, IntPtr more);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
}
