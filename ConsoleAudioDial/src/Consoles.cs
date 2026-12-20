namespace PS5Plugin;

/// <summary>
/// The console on the capture card (Look → Console): its name, its color for the bar, the cover and the color ring,
/// and whether it has the plugin's own small mark (only PlayStation; no brand logos of others).
/// </summary>
public sealed record ConsoleKind(string Id, string Name, string Color, string Light, string Dark, bool Mark)
{
    public static readonly ConsoleKind[] All =
    {
        new("ps5", "PlayStation 5", "#0070D1", "#0A6CD6", "#00439C", true),
        new("xbox", "Xbox", "#107C10", "#1A9A1A", "#0B5A0B", false),
        new("switch", "Nintendo Switch", "#E60012", "#F0283A", "#A8000D", false),
        new("other", "Console", "#FFFFFF", "#5A5A5A", "#2A2A2A", false),
    };

    public static ConsoleKind Of(string? id) => All.FirstOrDefault(k => k.Id == id) ?? All[0];
}
