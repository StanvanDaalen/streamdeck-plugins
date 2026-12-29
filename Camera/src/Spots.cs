using System.Text.Json;

namespace CameraControl;

/// <summary>Places you saved with a key, without Link Controller. Every key with the same number shares one.</summary>
internal static class Spots
{
    private static readonly string File = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanCamera", "spots.json");
    private static Dictionary<string, Pose>? _all;

    private static Dictionary<string, Pose> All
    {
        get
        {
            if (_all != null) return _all;
            try { _all = System.IO.File.Exists(File) ? JsonSerializer.Deserialize<Dictionary<string, Pose>>(System.IO.File.ReadAllText(File)) : null; }
            catch (Exception e)
            {
                Log.Write("spots: " + e.Message);
                // Keep what we cannot read, instead of writing over it with the next spot.
                try { System.IO.File.Copy(File, File + ".unreadable", true); } catch { }
            }
            return _all ??= new();
        }
    }

    public static Pose? Get(string number) => All.TryGetValue(number, out var p)
        ? new Pose(Math.Clamp(p.Pan, -Camera.PanMax, Camera.PanMax), Math.Clamp(p.Tilt, Camera.TiltMin, Camera.TiltMax), Math.Clamp(p.Zoom, Camera.ZoomMin, Camera.ZoomMax), p.Mode == Device.DeskView ? p.Mode : Device.Normal)
        : null;

    /// <summary>False when it could not be saved.</summary>
    public static bool Save(string number, Pose p)
    {
        try
        {
            var next = new Dictionary<string, Pose>(All) { [number] = p with { Mode = p.Mode == Device.DeskView ? p.Mode : Device.Normal } };
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File + ".new", JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
            System.IO.File.Move(File + ".new", File, true);
            _all = next;
            return true;
        }
        catch (Exception e) { Log.Write("spots: " + e.Message); return false; }
    }
}
