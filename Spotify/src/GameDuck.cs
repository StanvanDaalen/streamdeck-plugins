using GameVolume;

namespace StanSpotify;

/// <summary>
/// "Lower Spotify while gaming": while a game from the Steam, Epic, Xbox or custom game library runs, Spotify
/// plays at a share of its normal volume, and gets its normal volume back when the game closes. The normal
/// volume is kept in a file so a plugin restart can still put it back.
/// </summary>
internal sealed class GameDuck
{
    private static readonly string RestoreFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSpotify", "duck-restore.txt");

    private readonly GameLibrary _library = new();
    private readonly GameDetector _detector;
    private RunningGame? _game;
    private DateTime _libraryLoaded = DateTime.MinValue, _lastScan = DateTime.MinValue;
    private int _missedScans;
    private int? _restore = ReadRestore();

    public GameDuck()
    {
        SettingsStore.LogFile = "spotify.log";
        _detector = new GameDetector(_library);
    }

    /// <summary>Call every tick. percent = Spotify volume while gaming as a share of normal, or null when the option is off.</summary>
    public void Update(int? percent)
    {
        if (percent == null)
        {
            Restore();
            return;
        }
        if (DateTime.UtcNow - _lastScan < TimeSpan.FromSeconds(2)) return;
        _lastScan = DateTime.UtcNow;

        if (DateTime.UtcNow - _libraryLoaded > TimeSpan.FromMinutes(5))
        {
            if (_libraryLoaded == DateTime.MinValue) SettingsStore.Load(); else SettingsStore.Reload();
            _library.Reload();
            _libraryLoaded = DateTime.UtcNow;
        }

        var found = _detector.FindCurrent(_game);
        if (found == null && _game != null && ++_missedScans < 2) found = _game; // ride out a brief window swap
        else if (found != null) _missedScans = 0;
        if (found?.Entry.Id != _game?.Entry.Id) Log.Write("game: " + (found?.Entry.Name ?? "(none)"));
        _game = found;

        if (_game == null) { Restore(); return; }

        var current = SpotifyAudio.Volume();
        if (current == null) return; // Spotify plays nothing yet
        float factor = Math.Clamp(percent.Value, 0, 100) / 100f;
        if (_restore == null)
        {
            SaveRestore(current.Value);
            SpotifyAudio.Set((int)Math.Round(current.Value * factor));
            Log.Write($"lowered Spotify {current}% -> {Math.Round(current.Value * factor)}%");
        }
        else if (factor > 0 && Math.Abs(current.Value - _restore.Value * factor) > 2)
        {
            // The volume was changed by hand while lowered: the normal volume follows that choice.
            SaveRestore(Math.Clamp((int)Math.Round(current.Value / factor), 0, 100));
        }
    }

    private void Restore()
    {
        if (_restore == null || SpotifyAudio.Volume() == null) return;
        SpotifyAudio.Set(_restore.Value);
        Log.Write($"Spotify back to {_restore}%");
        SaveRestore(null);
    }

    private void SaveRestore(int? value)
    {
        _restore = value;
        try
        {
            if (value == null) File.Delete(RestoreFile);
            else { Directory.CreateDirectory(Path.GetDirectoryName(RestoreFile)!); File.WriteAllText(RestoreFile, value.ToString()); }
        }
        catch (Exception e) { Log.Write("duck file: " + e.Message); }
    }

    private static int? ReadRestore()
    {
        try { return File.Exists(RestoreFile) && int.TryParse(File.ReadAllText(RestoreFile), out var v) ? v : null; }
        catch { return null; }
    }
}
