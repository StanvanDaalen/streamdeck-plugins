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
