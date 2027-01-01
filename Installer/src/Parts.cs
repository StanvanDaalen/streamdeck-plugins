using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32;

namespace PluginInstaller
{
    /// <summary>Load: its files are ready, but Chrome does not have it yet.</summary>
    internal enum State { Ok, Missing, Old, Load, Busy, Waiting, Failed }

    /// <summary>Leads someone through the step in Chrome that no program can do. Returns when loaded() is true, or when it is for later.</summary>
    internal delegate void Guide(string name, string folder, string oldFolder, Func<bool> loaded);

    /// <summary>One thing that has to be there: a program, a plugin or an extension.</summary>
    internal abstract class Part
    {
        public string Name, About, Version, Newest, Note;
        /// <summary>What to take out of this installer for it.</summary>
        public string File;
        /// <summary>The rest works without it.</summary>
        public bool Optional;
        public bool Wanted = true;
        public State State = State.Missing;

        /// <summary>Looks whether it is there. Changes nothing.</summary>
        public void Look()
        {
            Version = Note = null;
            try { State = Find(); }
            catch (Exception e) { State = State.Failed; Note = e.Message; }
        }

        /// <summary>A new look, which keeps what the last try had to say while nothing changed.</summary>
        public void Again()
        {
            if (State == State.Ok) return;
            var (state, note) = (State, Note);
            Look();
            if (State != State.Ok && (state == State.Waiting || state == State.Failed)) (State, Note) = (state, note);
            else if (State == state) Note = note;
        }

        /// <summary>Gets it when it is not there or old.</summary>
        public void Get(Action<string> say, Guide guide)
        {
            Look();
            if (State == State.Ok) return;
            Now(State.Busy, null);
            try { Install(say, guide); }
            catch (Exception e) { State = State.Failed; Note = e.Message; }
        }

        public void Now(State state, string note) { State = state; Note = note; }

        protected abstract State Find();
        protected abstract void Install(Action<string> say, Guide guide);
        protected State Judge() => Versions.IsOld(Version, Newest) ? State.Old : State.Ok;
    }

    /// <summary>A program of another maker, from winget or from its own site.</summary>
    internal sealed class Tool : Part
    {
        public string Uninstall, Exe, Winget, Page, Url, Sha256;
        public int WindowsBuild;

        /// <summary>What a plugin cannot do without.</summary>
        public static IEnumerable<Tool> For(string plugin)
        {
            if (plugin != "com.stan.scarlett") yield break;
            yield return new Tool { Name = "Focusrite Control 2", About = "Focusrite's app for your Scarlett (4th generation).", Uninstall = "^Focusrite Control 2", Winget = "FocusriteAudioEngineeringLtd.FocusriteControl2", Page = "https://focusrite.com/downloads" };
            // This version on purpose: the plugin was made and tested with it, and every version of these tools is still a preview.
            yield return new Tool
            {
                Name = "Windows MIDI Services Tools", About = "From Microsoft. Connects the plugin to Focusrite Control 2.", Exe = @"%ProgramW6432%\Windows MIDI Services\Tools\midi.exe", WindowsBuild = 26200,
                Url = "https://github.com/microsoft/MIDI/releases/download/inbox-preview-13/Windows.MIDI.Services.Tools.0.99.96-preview.13-x64.exe",
                Sha256 = "7db44ed5bcf770ebc22de9f06c65b6e2f0e24ef4a31d4faa15d47ee68fa66497", Page = "https://github.com/microsoft/MIDI/releases/tag/inbox-preview-13",
            };
        }

        protected override State Find()
        {
            bool there;
            if (Places.Test != null) // "Name=version" on each line
            {
                var list = Path.Combine(Places.Test, "programs.txt");
                var line = System.IO.File.Exists(list) ? System.IO.File.ReadAllLines(list).FirstOrDefault(l => l.StartsWith(Name + "=")) : null;
                Version = line?.Substring(Name.Length + 1);
                there = line != null;
            }
            else there = Uninstall != null && Installed() || Exe != null && System.IO.File.Exists(Environment.ExpandEnvironmentVariables(Exe));
            return there ? Judge() : State.Missing;
        }

        private bool Installed()
        {
            bool found = false;
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var list = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        foreach (var name in list?.GetSubKeyNames() ?? new string[0])
                            using (var k = list.OpenSubKey(name))
                                if (k?.GetValue("DisplayName") is string title && Regex.IsMatch(title, Uninstall, RegexOptions.IgnoreCase))
                                {
                                    found = true;
                                    var v = k.GetValue("DisplayVersion") as string;
                                    if (Version == null || Versions.IsOld(Version, v)) Version = v;
                                }
            return found;
        }

        protected override void Install(Action<string> say, Guide guide)
        {
            if (Places.Test != null) throw new Exception("Not in a test: " + Name);
            if (WindowsBuild > 0 && Build() < WindowsBuild) throw new Exception($"{Name} needs Windows 11 25H2 or newer. Update Windows first.");
            var last = "";
            if (Url != null)
            {
                var file = Download.Get(Url, Sha256, say);
                say($"Follow the installer of {Name} that opened.");
                using (var run = Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })) run?.WaitForExit();
                Inside.Done(file);
            }
            else
            {
                var winget = Path.Combine(Places.Local, @"Microsoft\WindowsApps\winget.exe");
                if (!System.IO.File.Exists(winget)) throw new Exception($"Windows cannot install {Name} by itself here. Get it from {Page}");
                say($"Installing {Name}… Windows may ask for permission.");
                var start = new ProcessStartInfo(winget, $"install --id {Winget} --exact --source winget --accept-source-agreements --accept-package-agreements --disable-interactivity")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var run = Process.Start(start))
                {
                    run.OutputDataReceived += (s, e) => { if (e.Data != null && Regex.IsMatch(e.Data, "[A-Za-z]{3}")) last = " (" + e.Data.Trim() + ")"; };
                    run.ErrorDataReceived += (s, e) => { };
                    run.BeginOutputReadLine();
                    run.BeginErrorReadLine();
                    run.WaitForExit();
                }
            }
            Look();
            if (State != State.Ok) throw new Exception($"{Name} was not installed. Try again, or get it from {Page}{last}");
        }

        private static int Build()
        {
            using (var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var k = root.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion")) return int.TryParse(k?.GetValue("CurrentBuildNumber") as string, out var n) ? n : 0;
        }
    }

    /// <summary>A plugin. Stream Deck installs it itself, after you said yes there.</summary>
    internal sealed class Plugin : Part
    {
        private readonly string _id;
        private string Home => Path.Combine(Places.Plugins, _id + ".sdPlugin");

        public Plugin(string id) { _id = id; }

        protected override State Find()
        {
            var file = Path.Combine(Home, "manifest.json");
            if (!System.IO.File.Exists(file)) return State.Missing;
            Version = Json.Text(Json.Read(file), "Version");
            return Judge();
        }

        protected override void Install(Action<string> say, Guide guide)
        {
            string got = Inside.Take(File, say), file = got;
            if (got.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) // the keys are inside the Video Snap installer
            {
                file = Path.Combine(Places.Temp(), "VideoSnap.streamDeckPlugin");
                if (Run.Quiet(got, "--keys", Places.Temp()) != 0 || !System.IO.File.Exists(file)) throw new Exception("The keys could not be taken out of the Video Snap installer.");
            }
            if (Places.Test == null) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
            else if (System.IO.File.Exists(Path.Combine(Places.Test, "confirm.txt"))) // instead of Stream Deck and the click there
            {
                if (Directory.Exists(Home)) Directory.Delete(Home, true);
                ZipFile.ExtractToDirectory(file, Places.Plugins);
            }
            say("Stream Deck asks whether you want to install it. Confirm it there.");
            for (int i = 0; i < (Places.Test == null ? 120 : 2); i++)
            {
                Thread.Sleep(1000);
                Look();
                if (State != State.Ok) continue;
                Inside.Done(file);
                Inside.Done(got);
                return;
            }
            State = State.Waiting;
            Note = "Not confirmed in Stream Deck yet. Click Install to ask again.";
        }
    }

    /// <summary>An extension: a folder that stays where it is, and Chrome that has loaded it from there.</summary>
    internal sealed class Extension : Part
    {
        private readonly string _folder;
        private bool _helperMissing;
        private Loaded _loaded;

        public Extension(string folder) { _folder = Path.Combine(Places.Local, folder); }

        /// <summary>Video Snap has a helper, which its own installer registers with Chrome.</summary>
        private bool OwnInstaller => File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

        private bool FolderReady(out string version)
        {
            version = Json.Text(Json.Read(Path.Combine(_folder, "manifest.json")), "version");
            return version != null && !Versions.IsOld(version, Newest);
        }

        protected override State Find()
        {
            _helperMissing = OwnInstaller && !Helper();
            // Loaded from another folder, such as one you made yourself, is fine too. The newest one counts.
            _loaded = Chrome.Extensions().Where(x => x.Name == Name || string.Equals(x.Folder, _folder, StringComparison.OrdinalIgnoreCase))
                .Aggregate((Loaded)null, (a, b) => a == null || Versions.IsOld(a.Version, b.Version) ? b : a);
            if (_loaded == null)
            {
                if (!FolderReady(out var ready) || _helperMissing) return State.Missing;
                Version = ready;
                return State.Load;
            }
            Version = _loaded.Version;
            if (_helperMissing) { Note = "The helper of Video Snap is missing."; return State.Old; }
            if (_loaded.Off) Note = $"The extension {Name} is turned off in chrome://extensions.";
            return Judge();
        }

        private static bool Helper()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Places.HelperKey))
                return k?.GetValue("") is string json && Json.Text(Json.Read(json), "path") is string exe && System.IO.File.Exists(exe);
        }

        protected override void Install(Action<string> say, Guide guide)
        {
            if (!Chrome.Here) throw new Exception("The extension needs Google Chrome. Install that first.");
            // Never an older one over a newer one: a plugin renews this folder too.
            if (_helperMissing || !FolderReady(out _))
            {
                var file = Inside.Take(File, say);
                say($"Putting {Name} in its folder…");
                if (!OwnInstaller) Unpack(file);
                else if (Run.Quiet(file, "--setup", Path.GetDirectoryName(_folder), Places.HelperKey) != 0)
                    throw new Exception("Video Snap could not be replaced. Close Chrome completely and click Install again.");
                Inside.Done(file);
            }
            Look();
            if (State == State.Ok) { Note = Note ?? "Updated. Chrome uses it the next time it starts, or sooner."; return; }
            say("Do the last step in Chrome.");
            guide?.Invoke(Name, _folder, _loaded?.Folder, () => { Look(); return State == State.Ok; });
            Look();
            if (State != State.Ok) Note = "Ready, but not loaded in Chrome yet. Click Install for the steps.";
        }

        private void Unpack(string file)
        {
            Directory.CreateDirectory(_folder);
            var root = Path.GetFullPath(_folder) + Path.DirectorySeparatorChar;
            using (var zip = ZipFile.OpenRead(file))
                // The manifest last: with a higher version in it, an extension can load itself again.
                foreach (var e in zip.Entries.Where(e => e.Name.Length > 0).OrderBy(e => Path.GetFileName(e.FullName) == "manifest.json"))
                {
                    var to = Path.GetFullPath(Path.Combine(_folder, e.FullName));
                    if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new Exception("The extension is damaged.");
                    Directory.CreateDirectory(Path.GetDirectoryName(to));
                    for (int i = 0; ; i++) // the plugin may be renewing the same file
                        try { e.ExtractToFile(to, true); break; } catch (IOException) when (i < 10) { Thread.Sleep(200); }
                }
        }
    }

    internal sealed class Loaded { public string Name, Folder, Version; public bool Off; }

    internal static class Chrome
    {
        public static string Exe => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), @"Google\Chrome\Application\chrome.exe")).FirstOrDefault(File.Exists);
        public static bool Here => Places.Test != null ? Directory.Exists(Places.ChromeData) : Exe != null;

        /// <summary>The extensions that were loaded from a folder, in every profile. Chrome writes this down within some ten seconds. Only read.</summary>
        public static List<Loaded> Extensions()
        {
            var found = new List<Loaded>();
            if (!Directory.Exists(Places.ChromeData)) return found;
            foreach (var profile in Directory.GetDirectories(Places.ChromeData))
                foreach (var name in new[] { "Secure Preferences", "Preferences" })
                {
                    if (!(Json.Get(Json.Read(Path.Combine(profile, name)), "extensions", "settings") is Dictionary<string, object> all)) continue;
                    foreach (var x in all.Values)
                    {
                        if (!(Json.Get(x, "location") is 4) || !(Json.Text(x, "path") is string folder)) continue; // 4: Load unpacked
                        var manifest = Json.Read(Path.Combine(folder, "manifest.json"));
                        if (manifest == null) continue;
                        var off = Json.Get(x, "disable_reasons");
                        found.Add(new Loaded { Name = Json.Text(manifest, "name"), Version = Json.Text(manifest, "version"), Folder = folder.TrimEnd('\\'), Off = off is object[] list ? list.Length > 0 : off is int n && n != 0 });
                    }
                }
            return found;
        }
    }

    internal static class Run
    {
        public static int Quiet(string exe, params string[] args)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, string.Join(" ", args.Select(a => "\"" + a.TrimEnd('\\') + "\""))) { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }
}
