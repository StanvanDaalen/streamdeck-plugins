using System.Security.Cryptography;
using System.Text;

namespace GameVolume;

/// <summary>
/// What was looked up for your series (TVmaze) and the pictures on their keys, kept in %APPDATA%\StanGameVolume\kept, so they are
/// there at once the next time. What was not used for a month and a half goes.
/// </summary>
internal static class Kept
{
    private static string Folder => Path.Combine(SettingsStore.Dir, "kept");
    private static int _cleaned;

    private static string FileOf(string kind, string key) =>
        Path.Combine(Folder, kind + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToLowerInvariant())))[..24] + ".txt");

    /// <summary>The text and how old it is; null when it is not there.</summary>
    public static (string Text, TimeSpan Age)? Read(string kind, string key)
    {
        try
        {
            var file = new FileInfo(FileOf(kind, key));
            return file.Exists ? (File.ReadAllText(file.FullName), DateTime.UtcNow - file.LastWriteTimeUtc) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Write(string kind, string key, string text)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var file = FileOf(kind, key);
            var temporary = file + "." + Guid.NewGuid().ToString("N")[..6];
            File.WriteAllText(temporary, text);
            File.Move(temporary, file, true);
            if (Interlocked.Exchange(ref _cleaned, 1) == 1) return;
            foreach (var old in new DirectoryInfo(Folder).GetFiles().Where(f => DateTime.UtcNow - f.LastWriteTimeUtc > TimeSpan.FromDays(45))) old.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { SettingsStore.Log("kept: " + e.Message); }
    }
}
