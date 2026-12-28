using System.Text.Json.Nodes;

namespace F1;

/// <summary>The state of the track as the light panels beside it show it.</summary>
public enum TrackState { None, Clear, Yellow, DoubleYellow, SafetyCar, Vsc, VscEnding, Red, Finish }

public static class Track
{
    /// <summary>
    /// From MultiViewer's timing, so at the moment you are watching. TrackStatus knows one yellow; a double
    /// yellow and the finish come from the race control messages. After the chequered flag it stays Finish
    /// until the next part starts (qualifying) or the session is closed; only a red flag goes before it.
    /// </summary>
    public static TrackState From(JsonObject? timing)
    {
        if (timing == null) return TrackState.None;
        var status = (string?)timing["TrackStatus"]?["Status"] ?? "1";
        if (status == "5") return TrackState.Red;
        bool finish = false;
        var doubles = new HashSet<string>(); // sectors under double yellow ("" = the whole track)
        foreach (var m in Messages(timing))
        {
            var sector = m?["Sector"]?.ToString() ?? "";
            switch (((string?)m?["Flag"] ?? "").ToUpperInvariant())
            {
                case "CHEQUERED": finish = true; break;
                case "GREEN": finish = false; doubles.Clear(); break;
                case "RED": doubles.Clear(); break;
                case "DOUBLE YELLOW": doubles.Add(sector); break;
                case "YELLOW": doubles.Remove(sector); break;
                case "CLEAR": if (sector.Length == 0) doubles.Clear(); else doubles.Remove(sector); break;
            }
        }
        if (finish) return TrackState.Finish;
        return status switch
        {
            "2" => doubles.Count > 0 ? TrackState.DoubleYellow : TrackState.Yellow,
            "4" => TrackState.SafetyCar,
            "6" => TrackState.Vsc,
            "7" => TrackState.VscEnding,
            _ => TrackState.Clear,
        };
    }

    /// <summary>The race control messages, oldest first (a list, or sometimes keyed by number).</summary>
    private static IEnumerable<JsonNode?> Messages(JsonObject timing) => timing["RaceControlMessages"]?["Messages"] switch
    {
        JsonArray a => a,
        JsonObject o => o.OrderBy(kv => int.TryParse(kv.Key, out var n) ? n : int.MaxValue).Select(kv => kv.Value),
        _ => Array.Empty<JsonNode?>(),
    };
}
