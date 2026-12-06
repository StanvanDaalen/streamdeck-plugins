namespace StanSpotify;

/// <summary>
/// "Lower Spotify while gaming" is gone (1.4.30). If it had lowered Spotify when the plugin was updated, its file with
/// the normal volume is still there: put that volume back once, then remove the file.
/// </summary>
internal static class DuckLeftover
{
    private static readonly string RestoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSpotify", "duck-restore.txt");
    private static bool _done;

    /// <summary>Call every tick; does its work once, as soon as Spotify plays.</summary>
    public static void Check()
    {
        if (_done) return;
        try
        {
            if (!File.Exists(RestoreFile)) { _done = true; return; }
            if (!int.TryParse(File.ReadAllText(RestoreFile), out var volume)) { File.Delete(RestoreFile); _done = true; return; }
            if (SpotifyAudio.Volume() == null) return; // Spotify plays nothing yet
            SpotifyAudio.Set(Math.Clamp(volume, 0, 100));
            File.Delete(RestoreFile);
            Log.Write($"Spotify back to {volume}% (left lowered by Lower Spotify while gaming)");
        }
        catch (Exception e) { Log.Write("duck file: " + e.Message); }
        _done = true;
    }
}
