namespace GameVolume;

/// <summary>One thing with a sound of its own that gets a whole dial screen in the streams panel.</summary>
internal sealed class StreamItem
{
    public required string Id { get; init; }
    public string Title = "", Subtitle = "";
    /// <summary>Its picture, and its service's small white logo and colour.</summary>
    public string? Cover, Badge, Color;
    public int Volume = 100;
    public bool Muted, Playing, Live;
    /// <summary>Live right now, so it can jump to the live moment (a replay cannot).</summary>
    public bool CanLive;
    /// <summary>The browser it is in ("chrome", "msedge"), its service, and what plays as the page reported it.</summary>
    public string App = "chrome";
    public StreamingService? Service;
    public Func<MediaInfo>? Media;
    /// <summary>A short word in the middle of the screen when something needs attention.</summary>
    public string Note = "";
}

/// <summary>
/// What the streams panel (PluginStreams.cs) shows and controls. Now only the videos in the browser
/// (<see cref="BrowserStreams"/>); another list, such as Discord's servers, can be shown by the same panel.
/// </summary>
internal interface IStreamSource
{
    /// <summary>In a fixed order, so a stream keeps its dial.</summary>
    IReadOnlyList<StreamItem> Items { get; }
    event Action Changed;
    void Set(StreamItem item, int? volume = null, bool? muted = null);
    void Play(StreamItem item, bool on);
    void ToLive(StreamItem item);
    void Seek(StreamItem item, TimeSpan position);
    /// <summary>"next" or "previous".</summary>
    void Skip(StreamItem item, string way);
    /// <summary>Brings it to the front and returns its window's title; null when that did not work.</summary>
    Task<string?> Show(StreamItem item);
}
