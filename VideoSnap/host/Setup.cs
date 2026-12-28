using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Win32;

namespace SideVideo;

/// <summary>
/// Only in the build for other people (dotnet publish -p:ExtensionZip=...), which has the extension inside: opened with a
/// double click it installs itself and tells Chrome about the helper, for this user only. No PowerShell or unpacking.
/// Chrome itself always starts the helper with the id of the extension, so then this is not used.
/// The keys for Stream Deck are behind the end of the program (build.ps1), so the helper that stays does not carry them.
/// </summary>
internal static class Setup
{
    private const string Name = "nl.stan.sidevideo", Extension = "chrome-extension://jmcbcfkdkdifllhfldoophkdfjegamma/";
    private const string ChromeKey = @"Software\Google\Chrome\NativeMessagingHosts\" + Name;
    private static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VideoSnap");

    private static Stream? Inside => Assembly.GetExecutingAssembly().GetManifestResourceStream("extension.zip");

    /// <summary>False: this is not for the setup. "--setup"/"--unsetup" folder key: without windows, for a test.</summary>
    public static bool Handles(string[] args)
    {
        using (var inside = Inside) if (inside == null) return false;
        bool done = false;
        var thread = new Thread(() => done = Run(args)); // a thread of its own: the clipboard needs this kind, the helper itself does not
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return done;
    }

    private static bool Run(string[] args)
    {
        switch (args)
        {
            case ["--setup", var folder, var key]: Environment.ExitCode = Quiet(() => Install(folder, key)); return true;
            case ["--keys", var folder]: Environment.ExitCode = Quiet(() => TakeKeys(folder)); return true;
            case ["--unsetup", var folder, var key]: Environment.ExitCode = Quiet(() => Remove(folder, key)); return true;
            case ["--remove"]:
                if (Ask("Video Snap van deze pc verwijderen?")) Show(() => { Remove(Home, ChromeKey); return "Verwijderd. Haal Video Snap zelf nog weg in chrome://extensions. De map " + Home + " kun je daarna weggooien."; });
                return true;
            case []:
                if (Ask("Video Snap installeren?\n\nHet hulpprogramma en de extensie komen in " + Home + ", en het hulpprogramma wordt aangemeld bij Chrome. Alleen voor jouw account."))
                {
                    bool done = false;
                    Show(() =>
                    {
                        Install(Home, ChromeKey);
                        var extension = Path.Combine(Home, "extension");
                        try { Clipboard.SetText(extension); } catch { }
                        done = true;
                        return "Gelukt: het hulpprogramma werkt.\n\nNu nog in Chrome:\n"
                            + "1. Haal een oude Video Snap weg in chrome://extensions.\n"
                            + "2. Zet daar rechtsboven de ontwikkelaarsmodus aan.\n"
                            + "3. Klik op 'Uitgepakte extensie laden', plak dit adres bij Map (het is al gekopieerd) en kies de map:\n\n" + extension + "\n\n"
                            + "4. Ververs de pagina met de video.\n\nVerwijderen kan later met:\n\"" + Path.Combine(Home, "hulpprogramma", "SideVideoHost.exe") + "\" --remove";
                    });
                    if (done && Keys(Environment.ProcessPath!).Length > 0 && HasStreamDeck
                        && MessageBox.Show("Je hebt een Stream Deck. Ook de drie knoppen van Video Snap installeren?\n\nVideo Snap, Zoom to Fill en Picture-in-Picture. Stream Deck vraagt het daarna zelf nog een keer.", "Video Snap", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                        try { Process.Start(new ProcessStartInfo(TakeKeys(Path.GetTempPath())) { UseShellExecute = true })?.Dispose(); }
                        catch (Exception e) { MessageBox.Show("De knoppen zijn niet geïnstalleerd: " + e.Message, "Video Snap", MessageBoxButtons.OK, MessageBoxIcon.Error); }
                }
                return true;
        }
        return false;
    }

    private static bool HasStreamDeck { get { using var k = Registry.ClassesRoot.OpenSubKey(".streamDeckPlugin"); return k != null; } }

    private static readonly byte[] KeysMark = "VideoSnapKeys1"u8.ToArray();

    /// <summary>Where the keys are in the file: the program, the keys, their length (8 bytes) and the mark. Length 0: there are none.</summary>
    private static (long Start, long Length) Keys(string file)
    {
        using var f = File.OpenRead(file);
        var end = new byte[8 + KeysMark.Length];
        if (f.Length < end.Length) return (f.Length, 0);
        f.Seek(-end.Length, SeekOrigin.End);
        f.ReadExactly(end);
        long length = BitConverter.ToInt64(end, 0), start = f.Length - end.Length - length;
        return end.AsSpan(8).SequenceEqual(KeysMark) && length > 0 && start > 0 ? (start, length) : (f.Length, 0);
    }

    private static void Copy(string from, long start, long length, string to)
    {
        using var f = File.OpenRead(from);
        using var t = File.Create(to);
        f.Position = start;
        var buffer = new byte[1 << 20];
        for (int n; length > 0; length -= n)
        {
            f.ReadExactly(buffer, 0, n = (int)Math.Min(length, buffer.Length));
            t.Write(buffer, 0, n);
        }
    }

    private static string TakeKeys(string folder)
    {
        var (start, length) = Keys(Environment.ProcessPath!);
        if (length == 0) throw new Exception("ze zitten niet in dit bestand.");
        var file = Path.Combine(folder, "VideoSnap.streamDeckPlugin");
        Copy(Environment.ProcessPath!, start, length, file);
        return file;
    }

    private static bool Ask(string text) => MessageBox.Show(text, "Video Snap", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK;

    private static void Show(Func<string> what)
    {
        try { MessageBox.Show(what(), "Video Snap", MessageBoxButtons.OK, MessageBoxIcon.Information); }
        catch (Exception e) { MessageBox.Show("Mislukt: " + e.Message, "Video Snap", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }

    private static int Quiet(Action what) { try { what(); return 0; } catch (Exception e) { Program.Log("setup: " + e.Message); return 1; } }

    /// <summary>Everything is made and tried next to what is there; only then it takes its place, so a failure leaves the old one working.</summary>
    private static void Install(string folder, string key)
    {
        string helper = Path.Combine(folder, "hulpprogramma"), exe = Path.Combine(helper, "SideVideoHost.exe"), newExe = Path.Combine(helper, "SideVideoHost.nieuw.exe");
        string extension = Path.Combine(folder, "extension"), newExtension = Path.Combine(folder, "extension.nieuw");
        string json = Path.Combine(folder, Name + ".json"), me = Environment.ProcessPath!;
        try
        {
            Directory.CreateDirectory(helper);
            if (Directory.Exists(newExtension)) Directory.Delete(newExtension, true); // of a time that was cut off
            using (var inside = Inside!) ZipFile.ExtractToDirectory(inside, newExtension);
            if (!string.Equals(Path.GetFullPath(exe), Path.GetFullPath(me), StringComparison.OrdinalIgnoreCase))
            {
                Copy(me, 0, Keys(me).Start, newExe);
                Try(newExe);
                try { File.Move(newExe, exe, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new Exception("het hulpprogramma is niet te vervangen. Sluit Chrome helemaal en probeer het opnieuw. (" + e.Message + ")"); }
            }
            Directory.CreateDirectory(extension);
            // The manifest last: with a higher version in it, the extension loads itself again.
            foreach (var file in Directory.GetFiles(newExtension).OrderBy(f => Path.GetFileName(f) == "manifest.json")) File.Copy(file, Path.Combine(extension, Path.GetFileName(file)), true);
            File.WriteAllText(json, JsonSerializer.Serialize(new { name = Name, description = "Video Snap", type = "stdio", path = exe, allowed_origins = new[] { Extension } }));
            using var k = Registry.CurrentUser.CreateSubKey(key);
            k.SetValue("", json);
        }
        finally
        {
            try { File.Delete(newExe); if (Directory.Exists(newExtension)) Directory.Delete(newExtension, true); } catch { }
        }
    }

    // The way Chrome starts it: then it waits for messages, and stops when there will be no more.
    private static void Try(string exe)
    {
        Process p;
        try { p = Process.Start(new ProcessStartInfo(exe, Extension) { UseShellExecute = false, RedirectStandardInput = true })!; }
        catch (Exception e) { throw new Exception("Windows of de virusscanner houdt het hulpprogramma tegen. (" + e.Message + ")"); }
        using (p)
        {
            bool runs = !p.WaitForExit(2500);
            p.StandardInput.Close();
            if (!runs || !p.WaitForExit(10000) || p.ExitCode != 0) throw new Exception("het hulpprogramma stopt meteen weer. Misschien houdt de virusscanner het tegen.");
        }
    }

    private static void Remove(string folder, string key)
    {
        Registry.CurrentUser.DeleteSubKey(key, false);
        var extension = Path.Combine(folder, "extension");
        if (Directory.Exists(extension)) Directory.Delete(extension, true);
        File.Delete(Path.Combine(folder, Name + ".json"));
    }
}
