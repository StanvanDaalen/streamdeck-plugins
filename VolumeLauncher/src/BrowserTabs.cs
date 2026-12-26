using Interop.UIAutomationClient;

namespace GameVolume;

/// <summary>
/// A browser's tabs, read through Windows UI Automation (what screen readers use): which tab plays the video
/// the dial shows, and switching to that tab, also when another tab is in front.
/// </summary>
public static class BrowserTabs
{
    private const int ControlTypeProperty = 30003, ClassNameProperty = 30012, TabItemControl = 50019, SelectionItemPattern = 10010;

    private static CUIAutomation? _uia;

    public sealed record Tab(IntPtr Window, string Name, bool Selected, IUIAutomationSelectionItemPattern Pattern)
    {
        public void Select()
        {
            try { Pattern.Select(); } catch (Exception e) { SettingsStore.Log("select tab: " + e.Message); }
        }
    }

    /// <summary>
    /// The tab of this browser process that plays this media: its name holds the title the site reported, or else
    /// the service's name (Netflix's tab is just "Netflix"). Null when nothing matches or the browser does not answer.
    /// A window in fullscreen hides its tab bar; then no tab is found there, and the window title still works.
    /// </summary>
    public static Tab? Find(string process, MediaInfo media)
    {
        var task = Task.Run(() => Search(process, media));
        try { return task.Wait(TimeSpan.FromSeconds(1.5)) ? task.Result : null; }
        catch (Exception e) { SettingsStore.Log("browser tabs: " + e.Message); return null; }
    }

    public sealed record Page(IntPtr Window, string Title, string Url);

    private const int EditControl = 50004, ValuePattern = 10002;
    private static (DateTime At, string Process, List<Page> Pages) _pages = (DateTime.MinValue, "", new());

    /// <summary>
    /// The page each browser window shows (its active tab): title and address. Kept for a few seconds, as the
    /// dial asks often. Null entries are left out; a window in fullscreen still has its address bar for this.
    /// </summary>
    public static List<Page> ActivePages(string process)
    {
        lock (typeof(BrowserTabs))
        {
            if (_pages.Process == process && DateTime.UtcNow - _pages.At < TimeSpan.FromSeconds(3)) return _pages.Pages;
        }
        var task = Task.Run(() =>
        {
            var list = new List<Page>();
            _uia ??= new CUIAutomation();
            var isEdit = _uia.CreatePropertyCondition(ControlTypeProperty, EditControl);
            foreach (var hwnd in WindowControl.AppWindows(process))
            {
                try
                {
                    var edit = _uia.ElementFromHandle(hwnd).FindFirst(TreeScope.TreeScope_Descendants, isEdit);
                    if (edit?.GetCurrentPattern(ValuePattern) is IUIAutomationValuePattern value)
                        list.Add(new Page(hwnd, Native.WindowTitle(hwnd), value.CurrentValue ?? ""));
                }
                catch { }
            }
            return list;
        });
        List<Page> pages;
        try { pages = task.Wait(TimeSpan.FromSeconds(1.5)) ? task.Result : new(); }
        catch { pages = new(); }
        lock (typeof(BrowserTabs)) _pages = (DateTime.UtcNow, process, pages);
        return pages;
    }

    /// <summary>
    /// Brings a tab of this service or website to the front: a page in front of its window by its address, any other tab by
    /// a title that signs with the service's name ("... - Twitch"). False when there is none.
    /// </summary>
    public static bool Show(string process, string host, IReadOnlyList<string> names)
    {
        var task = Task.Run(() =>
        {
            foreach (var p in ActivePages(process))
                if (HostOf(p.Url) is { } at && (at == host || at.EndsWith("." + host, StringComparison.Ordinal))) return (Window: p.Window, Tab: (Tab?)null);
            _uia ??= new CUIAutomation();
            var isTab = _uia.CreateAndCondition(_uia.CreatePropertyCondition(ControlTypeProperty, TabItemControl), _uia.CreatePropertyCondition(ClassNameProperty, "Tab"));
            foreach (var hwnd in names.Count == 0 ? [] : WindowControl.AppWindows(process))
                try
                {
                    var tabs = _uia.ElementFromHandle(hwnd).FindAll(TreeScope.TreeScope_Descendants, isTab);
                    for (int i = 0; i < tabs.Length; i++)
                        if (tabs.GetElement(i) is var el && el.CurrentName is { } name && Signs(name, names)
                            && el.GetCurrentPattern(SelectionItemPattern) is IUIAutomationSelectionItemPattern pattern)
                            return (Window: hwnd, Tab: new Tab(hwnd, name, false, pattern));
                }
                catch { }
            return (Window: IntPtr.Zero, Tab: null);
        });
        try
        {
            if (!task.Wait(TimeSpan.FromSeconds(2)) || task.Result.Window == IntPtr.Zero) return false;
            var (window, tab) = task.Result;
            WindowControl.Activate(window);
            tab?.Select();
            return true;
        }
        catch (Exception e) { SettingsStore.Log("show tab: " + e.Message); return false; }
    }

    internal static string? HostOf(string url) =>
        Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var u) && u.Host.Length > 0
            ? u.Host.ToLowerInvariant() is var h && h.StartsWith("www.", StringComparison.Ordinal) ? h[4..] : h : null;

    /// <summary>The title is the service's name, or starts or ends with it. Chrome adds memory use and the like behind a tab's name.</summary>
    internal static bool Signs(string title, IReadOnlyList<string> names)
    {
        title = StreamingServices.WithoutCount(System.Text.RegularExpressions.Regex.Replace(title, @"\s+[-–—]\s+(?:Memory usage|Geheugengebruik|Audio|Pinned|Vastgezet|Part of|Onderdeel van).*$", ""));
        return names.Any(n => title.Equals(n, StringComparison.OrdinalIgnoreCase)
            || System.Text.RegularExpressions.Regex.IsMatch(title, $@"(?:[|\-–—:·•]\s*{System.Text.RegularExpressions.Regex.Escape(n)}\s*$)|^{System.Text.RegularExpressions.Regex.Escape(n)}\s*[|\-–—:·•]", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    private static Tab? Search(string process, MediaInfo media)
    {
        var title = media.WindowText;
        var services = media.Service?.TitleNames ?? Array.Empty<string>();
        _uia ??= new CUIAutomation();
        // Chrome's own tabs (class "Tab"), not tab-like parts of a web page such as YouTube's "All / Recent" chips.
        var isTab = _uia.CreateAndCondition(_uia.CreatePropertyCondition(ControlTypeProperty, TabItemControl),
                                            _uia.CreatePropertyCondition(ClassNameProperty, "Tab"));

        Tab? byTitle = null, byService = null;
        foreach (var hwnd in WindowControl.AppWindows(process))
        {
            IUIAutomationElementArray tabs;
            try { tabs = _uia.ElementFromHandle(hwnd).FindAll(TreeScope.TreeScope_Descendants, isTab); }
            catch { continue; }
            for (int i = 0; i < tabs.Length; i++)
            {
                try
                {
                    var el = tabs.GetElement(i);
                    var name = el.CurrentName ?? "";
                    bool titleHit = title.Length > 1 && name.Contains(title, StringComparison.OrdinalIgnoreCase);
                    bool serviceHit = services.Any(s => s.Length > 1 && name.Contains(s, StringComparison.OrdinalIgnoreCase));
                    if (!titleHit && !(serviceHit && byService == null)) continue;
                    if (el.GetCurrentPattern(SelectionItemPattern) is not IUIAutomationSelectionItemPattern pattern) continue;
                    var tab = new Tab(hwnd, name, pattern.CurrentIsSelected != 0, pattern);
                    if (titleHit) { byTitle = tab; if (tab.Selected) return tab; }
                    else byService = tab;
                }
                catch { }
            }
        }
        return byTitle ?? byService;
    }
}
