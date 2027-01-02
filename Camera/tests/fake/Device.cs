using System.Globalization;

namespace CameraControl;

internal readonly record struct Pose(double Pan, double Tilt, int Zoom, int Mode);

/// <summary>A camera that is only a file ("pan tilt zoom mode"; no file: no camera), so a test never moves a real one.</summary>
internal sealed class Device : IDisposable
{
    public const int Normal = 0, Tracking = 1, DeskView = 6, Changing = 255;
    private static readonly string At = Environment.GetEnvironmentVariable("STAN_TEST_CAMERA")!;
    public static Device? Open() => File.Exists(At) ? new() : null;
    public bool Asleep() => false;
    public Pose Read() { var p = File.ReadAllText(At).Split(' ').Select(x => double.Parse(x, CultureInfo.InvariantCulture)).ToArray(); return new(p[0], p[1], (int)p[2], (int)p[3]); }
    private static void Write(Pose p) => File.WriteAllText(At, string.Create(CultureInfo.InvariantCulture, $"{p.Pan} {p.Tilt} {p.Zoom} {p.Mode}"));
    public (int Pan, int Tilt) Standard() => ((int)Read().Pan, (int)Read().Tilt);
    public string Serial() => "TEST";
    public void SetMode(int mode) => Write(Read() with { Mode = mode });
    public void Aim(double pan, double tilt) => Write(Read() with { Pan = pan, Tilt = tilt });
    public void Zoom(int zoom) => Write(Read() with { Zoom = zoom });
    public void Dispose() { }
}
