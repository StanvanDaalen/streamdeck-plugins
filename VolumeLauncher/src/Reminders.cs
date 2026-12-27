using System.Text.Json.Nodes;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace GameVolume;

/// <summary>An episode you want to hear about when it comes out.</summary>
public sealed class Reminder
{
    public string Series { get; set; } = "";
    public string Title { get; set; } = "";
    public int Season { get; set; }
    public int Episode { get; set; }
    public DateTime Airs { get; set; }
    public string Url { get; set; } = "";
}

/// <summary>
/// The reminders of the Upcoming keys: a Windows notification at the moment an episode comes out, which stays in the
/// notification center. A click on it opens the episode at Trakt. When the PC was off then, it comes at the next start.
/// </summary>
internal static class Reminders
{
    private const string AppId = "Stan.VolumeLauncher";
    private static Dictionary<string, Reminder> All => SettingsStore.Current.Reminders;

    public static bool Has(string key) => All.ContainsKey(key);

    public static void Toggle(Trackers.Coming c)
    {
        if (!All.Remove(c.Key)) All[c.Key] = new Reminder { Series = c.Series, Title = c.Title, Season = c.Season, Episode = c.Episode, Airs = c.Airs, Url = c.Url };
        SettingsStore.MarkDirty();
    }

    /// <summary>The date of an episode may still move.</summary>
    public static void Follow(IEnumerable<Trackers.Coming> calendar)
    {
        foreach (var c in calendar)
            if (All.TryGetValue(c.Key, out var r) && r.Airs != c.Airs) { r.Airs = c.Airs; SettingsStore.MarkDirty(); }
    }

    public static void Tick()
    {
        foreach (var (key, r) in All.Where(x => x.Value.Airs <= DateTime.UtcNow).ToList())
        {
            All.Remove(key);
            SettingsStore.MarkDirty();
            if (DateTime.UtcNow - r.Airs < TimeSpan.FromDays(7)) Show(r);
        }
    }

    internal static void Show(Reminder r)
    {
        var code = $"S{r.Season} E{r.Episode}" + (r.Title.Length > 0 ? " \u00b7 " + r.Title : "");
        SettingsStore.Log($"reminder: {r.Series} {code}");
        if (SettingsStore.Testing) return;
        try
        {
            // Windows wants to know who tells it.
            using (var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + AppId))
                app.SetValue("DisplayName", "Volume & Launcher");
            var xml = new XmlDocument();
            xml.LoadXml("<toast activationType=\"protocol\"><visual><binding template=\"ToastGeneric\"><text/><text/></binding></visual></toast>");
            if (Uri.TryCreate(r.Url, UriKind.Absolute, out var u) && u.Scheme == "https") xml.DocumentElement.SetAttribute("launch", u.AbsoluteUri);
            var texts = xml.GetElementsByTagName("text");
            texts[0].AppendChild(xml.CreateTextNode(r.Series + " is out"));
            texts[1].AppendChild(xml.CreateTextNode(code));
            ToastNotificationManager.CreateToastNotifier(AppId).Show(new ToastNotification(xml));
        }
        catch (Exception e) { SettingsStore.Log("reminder: " + e.Message); }
    }
}
