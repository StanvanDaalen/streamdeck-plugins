using System.Text.RegularExpressions;

namespace SetupKey;

/// <summary>A folder, such as a repository, that opens in Visual Studio Code instead of Explorer.</summary>
internal static class Code
{
    public const string Missing = "VS Code is not installed on this PC";
    private static readonly string? Test = Environment.GetEnvironmentVariable("STAN_SETUP_CODE") is { Length: > 0 } t ? t : null;

    public static bool Is(string exe) => Regex.IsMatch(Path.GetFileName(exe), @"^Code( - Insiders)?\.exe$", RegexOptions.IgnoreCase);

    private static string? _exe;
    private static DateTime _at;

    /// <summary>Where VS Code is; null when it is not installed.</summary>
    public static string? Exe()
    {
        if (Test != null) return Test;
        if (_at != default && DateTime.UtcNow - _at < TimeSpan.FromSeconds(30)) return _exe;
        string In(Environment.SpecialFolder f, string rest) => Path.Combine(Environment.GetFolderPath(f), rest);
        var found = new[] { "", " Insiders" }.SelectMany(kind =>
        {
            var file = kind.Length > 0 ? "Code - Insiders.exe" : "Code.exe";
            return new[]
            {
                In(Environment.SpecialFolder.LocalApplicationData, $@"Programs\Microsoft VS Code{kind}\{file}"),
                In(Environment.SpecialFolder.ProgramFiles, $@"Microsoft VS Code{kind}\{file}"),
                // Installed somewhere else: as Windows knows it for "Open with".
                Regex.Match(Microsoft.Win32.Registry.GetValue($@"HKEY_CLASSES_ROOT\Applications\{file}\shell\open\command", "", null) as string ?? "", "^\"([^\"]+)\"").Groups[1].Value,
            };
        }).FirstOrDefault(File.Exists);
        (_exe, _at) = (found, DateTime.UtcNow);
        return found;
    }

    /// <summary>The same folder and place, opened with the other: "code" or "folder". A new object, as the layout window still shows the old one.</summary>
    public static SavedWindow With(SavedWindow w, string kind)
    {
        var to = Files.Folder(w.Folder);
        if (kind == "code") (to.Kind, to.Name, to.Exe, to.Class) = ("code", NameOf(w.Folder), Exe() ?? "", "Chrome_WidgetWin_1");
        (to.Id, to.On, to.Order, to.Place, to.Spot) = (w.Id, w.On, w.Order, w.Place, w.Spot);
        return to;
    }

    /// <summary>The folder a shortcut to VS Code opens.</summary>
    public static string? FolderIn(string args)
    {
        var path = Regex.Replace(args, @"(^|\s)(-n|--new-window|-r|--reuse-window)(?=\s|$)", " ").Trim().Trim('"');
        return Path.IsPathFullyQualified(path) && Directory.Exists(path) ? path : null;
    }

    public static string? Start(SavedWindow s)
    {
        if (!Directory.Exists(s.Folder)) return $"{s.Folder} is gone";
        if ((File.Exists(s.Exe) ? s.Exe : Exe()) is not { } exe) return Missing;
        // A folder that is open already comes to the front; another one never takes the place of what you have open.
        Desk.Run(exe, new[] { "--new-window", s.Folder });
        return null;
    }

    /// <summary>As VS Code writes it in its title: the folder's own name, or the whole drive.</summary>
    private static string NameOf(string folder) => Path.GetFileName(folder.TrimEnd('\\')) is { Length: > 0 } n ? n : folder;

    /// <summary>Whether this window shows the folder, by its title ("file - folder - Visual Studio Code"). Null: the title does not tell.</summary>
    public static bool? Shows(SavedWindow s, OpenWindow w)
    {
        if (!Is(w.Exe)) return false;
        // Behind the folder can be "[Administrator]", and the name of a profile.
        if (Regex.Match(w.Title, @"^(.+) - Visual Studio Code( - Insiders)?( \[[^\]]*\])?$") is not { Success: true } m) return null;
        return Regex.IsMatch(m.Groups[1].Value, $@"(^|\s-\s|^●\s){Regex.Escape(NameOf(s.Folder))}( \[[^\]]*\])?( - [^-]+)?$", RegexOptions.IgnoreCase);
    }
}
