using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace PcStats;

/// <summary>The free programs that share what Windows does not: which are installed, which version to take and where to get it.</summary>
internal static class Programs
{
    /// <param name="Label">What to take, in words: also says that a beta is not needed.</param>
    private sealed record App(string Id, string UninstallName, string Folder, string Exe, Version Wanted, string Label, string Url);

    // The versions that were current in December 2026. Newer is fine too. Afterburner 4.6.6 is the first final version
    // that knows Ryzen 9000 and Core Ultra 200, fixes a hole in its driver, and brings RivaTuner 7.3.7 along.
    private static readonly App[] All =
    {
        new("afterburner", "MSI Afterburner", "MSI Afterburner", "MSIAfterburner.exe", new(4, 6, 6), "4.6.6 Final", "https://www.msi.com/Landing/afterburner/graphics-cards"),
        new("rivatuner", "RivaTuner Statistics Server", "RivaTuner Statistics Server", "RTSS.exe", new(7, 3, 7), "7.3.7 Final", "https://www.guru3d.com/download/rtss-rivatuner-statistics-server-download/"),
        new("coretemp", "Core Temp", "Core Temp", "Core Temp.exe", new(1, 21), "1.21", "https://www.alcpu.com/CoreTemp/"),
    };

    private static string? PathOf(App a)
    {
        foreach (var root in new[] { @"SOFTWARE\WOW6432Node", "SOFTWARE" })
        {
            using var list = Registry.LocalMachine.OpenSubKey(root + @"\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var name in list?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using var k = list!.OpenSubKey(name);
                if ((k?.GetValue("DisplayName") as string)?.StartsWith(a.UninstallName, StringComparison.OrdinalIgnoreCase) != true) continue;
                var dir = k!.GetValue("InstallLocation") as string;
                if (string.IsNullOrWhiteSpace(dir)) dir = Path.GetDirectoryName((k!.GetValue("UninstallString") as string)?.Split('"', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
                if (!string.IsNullOrWhiteSpace(dir) && Path.Combine(dir.Trim('"'), a.Exe) is var exe && File.Exists(exe)) return exe;
            }
        }
        return new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), a.Folder, a.Exe)).FirstOrDefault(File.Exists);
    }

    /// <summary>For the settings: per program its version (null: not installed), whether that is old, and whether it runs.</summary>
    public static JsonObject State()
    {
        var all = new JsonObject();
        foreach (var a in All)
        {
            var o = new JsonObject { ["wanted"] = a.Label };
            all[a.Id] = o;
            try
            {
                if (PathOf(a) is not { } exe) continue;
                var v = FileVersionInfo.GetVersionInfo(exe);
                o["version"] = $"{v.FileMajorPart}.{v.FileMinorPart}" + (v.FileBuildPart > 0 ? $".{v.FileBuildPart}" : "");
                o["old"] = new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart) < new Version(a.Wanted.Major, a.Wanted.Minor, Math.Max(0, a.Wanted.Build));
                var running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
                o["running"] = running.Length > 0;
                foreach (var p in running) p.Dispose();
            }
            catch (Exception e) { Log.Write($"{a.Id}: {e.Message}"); }
        }
        return all;
    }

    /// <summary>Opens the maker's download page in the browser. Nothing is downloaded by the plugin.</summary>
    public static void Download(string? id) { if (All.FirstOrDefault(a => a.Id == id) is { } a) Open(a.Url, null); }

    public static void Start(string? id)
    {
        if (All.FirstOrDefault(a => a.Id == id) is { } a && PathOf(a) is { } exe) Open(exe, Path.GetDirectoryName(exe));
    }

    private static void Open(string what, string? dir)
    {
        // Afterburner and Core Temp ask for administrator rights; answering No there ends up here.
        try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true, WorkingDirectory = dir ?? "" })?.Dispose(); }
        catch (Exception e) { Log.Write($"open {what}: {e.Message}"); }
    }
}
