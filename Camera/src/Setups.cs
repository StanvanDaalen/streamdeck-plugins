using System.Text.Json.Nodes;

namespace CameraControl;

/// <summary>A setup ("preset") saved in Insta360 Link Controller.</summary>
internal sealed record Setup(string Id, string Name, Pose Pose, bool Default, string? Photo);

/// <summary>Reads the setups from the file Link Controller keeps in Documents. It is never written to.</summary>
internal static class Setups
{
    private static List<Setup> _list = new();
    private static string? _path;
    private static DateTime _time;

    public static List<Setup> Load(string? serial)
    {
        try
        {
            var file = Find(serial);
            if (file == null) { _path = null; return _list = new(); }
            if (file.FullName == _path && file.LastWriteTimeUtc == _time) return _list;
            using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var list = new List<Setup>();
            foreach (var x in JsonNode.Parse(stream)?["preset_scence_info"]?.AsArray() ?? new()) // their spelling
            {
                if (x?["ptz_info"] is not { } p) continue;
                int mode = (int?)p["video_mode"] ?? 0;
                // Saved while the camera was changing mode: a normal picture.
                if (mode == Device.Changing) mode = Device.Normal;
                // Their yaw and pitch are in tenths of a degree.
                list.Add(new($"{x["id"]}", (string?)x["name"] ?? "Setup", new(((double?)p["yaw"] ?? 0) / 10, ((double?)p["pitch"] ?? 0) / 10, (int?)p["zoom"] ?? 100, mode),
                    (bool?)x["is_default"] == true, (string?)x["thumbnail"]));
            }
            (_path, _time, _list) = (file.FullName, file.LastWriteTimeUtc, list);
        }
        catch (Exception e) { Log.Write("setups: " + e.Message); } // being saved right now: keep what we have
        return _list;
    }

    private static FileInfo? Find(string? serial)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Path.Combine(home, "Documents") }.Distinct()
            .Select(d => new DirectoryInfo(Path.Combine(d, "Insta360", "Webcam-desktop"))).Where(d => d.Exists)
            .SelectMany(d => d.GetFiles("*_preset_scene.json", SearchOption.AllDirectories))
            .OrderByDescending(f => serial is { Length: > 0 } && f.Name.StartsWith(serial, StringComparison.OrdinalIgnoreCase)).ThenByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault();
    }
}
