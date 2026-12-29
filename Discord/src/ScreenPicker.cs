using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DiscordControl;

/// <summary>
/// Chooses a screen in Discord's own "share your screen" window. Discord's link can only open that window (or stream a
/// game it knows), not name a screen, so this presses its buttons through Windows' accessibility (UI Automation): no mouse and
/// no keys. It goes by the build of the window, not by its words, so it works in every language. When anything is not as
/// expected it presses nothing: the window stays open and you choose yourself.
/// </summary>
internal static class ScreenPicker
{
    public static string? ChooseMainScreen(TimeSpan timeout, Func<bool> shared, Func<Action?>? showDiscord = null, bool press = true) =>
        Choose(Screens().FindIndex(s => s.Main) + 1, null, timeout, shared, showDiscord, press);

    /// <summary>Waits for Discord's window and chooses a screen by its number, or a window by its title. Null when it worked,
    /// otherwise what to tell you.</summary>
    /// <param name="showDiscord">Brings a minimized Discord back when its window does not show; returns what to do afterwards.</param>
    /// <param name="shared">True once you share (a game Discord knows starts at once, without the window).</param>
    public static string? Choose(int number, string? title, TimeSpan timeout, Func<bool> shared, Func<Action?>? showDiscord = null, bool press = true)
    {
        var end = DateTime.UtcNow + timeout;
        var automation = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
        automation.CreateTrueCondition(out var all);
        int count = Screens().Count;
        string ask = title == null ? "Choose a screen in Discord" : "Choose the window in Discord";
        bool tabPressed = false;
        Action? putAway = null;
        var showAt = DateTime.UtcNow + TimeSpan.FromSeconds(1.5);
        while (DateTime.UtcNow < end)
        {
            if (shared()) return null;
            try
            {
                foreach (var window in DiscordWindows())
                {
                    automation.ElementFromHandle(window, out var root);
                    if (Find(root, all) is not { } picker) continue;
                    if (!tabPressed)
                    {
                        // The tabs are always: apps, screens, cameras.
                        if (!Press(picker.Tabs[title == null ? 1 : 0])) return ask;
                        tabPressed = true;
                        break;
                    }
                    if (!Selected(picker.Tabs[title == null ? 1 : 0])) break;
                    if (title != null)
                    {
                        // Two windows with the same title: no guessing.
                        var windows = Descendants(picker.Dialog, all).Where(e => Number(e, ControlType) == Button && Text(e, Name) == title).ToList();
                        if (windows.Count == 0) break;
                        if (windows.Count > 1 || !Press(windows[0])) return ask;
                        putAway?.Invoke();
                        return null;
                    }
                    var tiles = Tiles(picker, all);
                    if (tiles.Count != count) break;
                    // With one monitor there is one tile; otherwise they are "Screen 1", "Screen 2", ….
                    var tile = count == 1 ? tiles[0] : tiles.SingleOrDefault(t => t.Number == number);
                    if (tile.Element == null) return ask;
                    Store.Log($"share: screen {number} of {count}");
                    if (!press) return null;
                    if (!Press(tile.Element)) return ask;
                    putAway?.Invoke();
                    return null;
                }
            }
            catch (COMException) { } // The window changed while it was read: look again.
            if (!tabPressed && showDiscord != null && DateTime.UtcNow > showAt) { putAway = showDiscord(); showDiscord = null; }
            Thread.Sleep(120);
        }
        Store.Log(tabPressed ? "share: the screens did not show as expected" : "share: Discord's window did not show");
        return tabPressed ? ask : "Discord did not open";
    }

    /// <summary>Opens the share window with Discord's own button. Discord's link would start a game that is open instead. False
    /// when the button is not there: Discord is minimized, or in a language this does not know.</summary>
    public static bool Open()
    {
        try
        {
            var automation = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
            automation.CreateTrueCondition(out var all);
            foreach (var window in DiscordWindows())
            {
                automation.ElementFromHandle(window, out var root);
                if (ShareButton(root, all) is { } button && Press(button)) return true;
            }
        }
        catch (COMException e) { Store.Log("share: " + e.Message); }
        return false;
    }

    private static IUIAutomationElement? ShareButton(IUIAutomationElement root, IUIAutomationCondition all) => Descendants(root, all).FirstOrDefault(e =>
        Number(e, ControlType) == Button && Regex.IsMatch(Text(e, Name), "^(share your screen|deel je scherm|scherm delen)", RegexOptions.IgnoreCase));

    private record struct Picker(IUIAutomationElement Dialog, List<IUIAutomationElement> Tabs);

    /// <summary>The share window: a dialog with exactly three tabs.</summary>
    private static Picker? Find(IUIAutomationElement root, IUIAutomationCondition all)
    {
        foreach (var dialog in Descendants(root, all).Where(e => Text(e, AriaRole) == "dialog"))
        {
            var tabs = Descendants(dialog, all).Where(e => Number(e, ControlType) == TabItem).ToList();
            if (tabs.Count == 3) return new(dialog, tabs);
        }
        return null;
    }

    /// <summary>The screens to choose from: the buttons whose name ends in a number.</summary>
    private static List<(IUIAutomationElement Element, int Number)> Tiles(Picker picker, IUIAutomationCondition all)
    {
        var found = new List<(IUIAutomationElement, int)>();
        foreach (var button in Descendants(picker.Dialog, all).Where(e => Number(e, ControlType) == Button))
        {
            // Discord gives the button itself the name: "Screen 1", in the language of Discord.
            var match = Regex.Match(Text(button, Name), @"^\D+(\d+)$");
            if (match.Success) found.Add((button, int.Parse(match.Groups[1].Value)));
            // With one monitor it can be called just "Entire screen", like the tab.
            else if (Text(button, Name) is { Length: > 0 } only && only == Text(picker.Tabs[1], Name)) found.Add((button, 1));
        }
        return found;
    }

    /// <summary>Everything in Discord's share window, for checking (nothing of the rest of Discord).</summary>
    public static string Dump()
    {
        var text = new StringBuilder();
        var automation = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
        automation.CreateTrueCondition(out var all);
        text.AppendLine($"main screen: {Screens().FindIndex(s => s.Main) + 1} of {Screens().Count}");
        foreach (var window in DiscordWindows())
        {
            automation.ElementFromHandle(window, out var root);
            var elements = Descendants(root, all).ToList();
            text.AppendLine($"window {window}: {elements.Count} elements, dialogs: {elements.Count(e => Text(e, AriaRole) == "dialog")}");
            if (Find(root, all) is not { } picker) continue;
            foreach (var e in Descendants(picker.Dialog, all))
                text.AppendLine($"  {Number(e, ControlType)} role={Text(e, AriaRole)} selected={Selected(e)} name={Text(e, Name)}");
        }
        return text.ToString();
    }

    /// <summary>For checking: opens the share window with Discord's own button and shows its screens, without choosing one.</summary>
    public static string Inspect()
    {
        var automation = (IUIAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e"))!)!;
        automation.CreateTrueCondition(out var all);
        foreach (var window in DiscordWindows())
        {
            automation.ElementFromHandle(window, out var root);
            if (ShareButton(root, all) is not { } share) continue;
            Press(share);
            Thread.Sleep(1500);
            automation.ElementFromHandle(window, out root);
            if (Find(root, all) is not { } picker) return "opened, but not found\n" + Dump();
            Press(picker.Tabs[1]);
            Thread.Sleep(2500);
            return Dump();
        }
        return "no share button (not in a call?)";
    }

    // ---------- the screens ----------

    /// <summary>The monitors in Windows' own order, which is how Discord counts them.</summary>
    public static List<(string Device, bool Main)> Screens()
    {
        var screens = new List<(string, bool)>();
        var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
        for (uint i = 0; EnumDisplayDevicesW(null, i, ref device, 0); i++)
        {
            if ((device.State & 1) == 0) continue; // not in use
            screens.Add((device.Name, (device.State & 4) != 0));
        }
        return screens;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice info, uint flags);

    // ---------- Discord's windows ----------

    private delegate bool WindowProc(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] private static extern bool EnumWindows(WindowProc proc, IntPtr state);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);

    private static List<IntPtr> DiscordWindows()
    {
        var pids = new HashSet<int>();
        // A test brings its own window and never touches the real Discord.
        if (Store.Testing) { if (int.TryParse(Environment.GetEnvironmentVariable("STAN_DISCORD_WINDOW"), out var test)) pids.Add(test); }
        else foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
            foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { pids.Add(p.Id); p.Dispose(); }
        var windows = new List<IntPtr>();
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pids.Contains(pid) && IsWindowVisible(hwnd)) windows.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    // ---------- UI Automation ----------
    // Declared here instead of taken from WPF, so the plugin needs nothing more than it did.

    private const int ControlType = 30003, Name = 30005, AriaRole = 30101, IsSelected = 30079;
    private const int Button = 50000, TabItem = 50019, TextControl = 50020;

    private static IEnumerable<IUIAutomationElement> Descendants(IUIAutomationElement element, IUIAutomationCondition all)
    {
        element.FindAll(4, all, out var array);
        if (array == null) yield break;
        array.GetLength(out var length);
        for (int i = 0; i < length; i++)
        {
            array.GetElement(i, out var e);
            yield return e;
        }
    }

    private static object? Value(IUIAutomationElement e, int property) { e.GetCurrentPropertyValue(property, out var value); return value; }
    private static string Text(IUIAutomationElement e, int property) => Value(e, property) as string ?? "";
    private static int Number(IUIAutomationElement e, int property) => Value(e, property) is int i ? i : 0;
    private static bool Selected(IUIAutomationElement e) => Value(e, IsSelected) is true;

    private static bool Press(IUIAutomationElement e)
    {
        e.GetCurrentPattern(10000, out var pattern);
        if (pattern is IUIAutomationInvokePattern invoke) { invoke.Invoke(); return true; }
        e.GetCurrentPattern(10010, out pattern);
        if (pattern is IUIAutomationSelectionItemPattern item) { item.Select(); return true; }
        return false;
    }

    // Only the methods used here have their real shape; the others keep the order right.
    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomation
    {
        void CompareElements(); void CompareRuntimeIds(); void GetRootElement();
        void ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache(); void ElementFromHandleBuildCache();
        void ElementFromPointBuildCache(); void GetFocusedElementBuildCache(); void CreateTreeWalker(); void ControlViewWalker();
        void ContentViewWalker(); void RawViewWalker(); void RawViewCondition(); void ControlViewCondition(); void ContentViewCondition();
        void CreateCacheRequest();
        void CreateTrueCondition(out IUIAutomationCondition condition);
    }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationCondition { }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElement
    {
        void SetFocus(); void GetRuntimeId(); void FindFirst();
        void FindAll(int scope, IUIAutomationCondition condition, out IUIAutomationElementArray? found);
        void FindFirstBuildCache(); void FindAllBuildCache(); void BuildUpdatedCache();
        void GetCurrentPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object? value);
        void GetCurrentPropertyValueEx(); void GetCachedPropertyValue(); void GetCachedPropertyValueEx();
        void GetCurrentPatternAs(); void GetCachedPatternAs();
        void GetCurrentPattern(int pattern, [MarshalAs(UnmanagedType.IUnknown)] out object? value);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationElementArray
    {
        void GetLength(out int length);
        void GetElement(int index, out IUIAutomationElement element);
    }

    [ComImport, Guid("fb377fbe-8ea6-46d5-9c73-6499642d3059"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationInvokePattern { void Invoke(); }

    [ComImport, Guid("a8efa66a-0fda-421a-9194-38021f3578ea"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUIAutomationSelectionItemPattern { void Select(); }
}
