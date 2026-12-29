using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace VpnControl;

/// <summary>
/// The VPN keeps working while Stream Deck is closed, restarts or is updated. All the work is done by one background
/// process (the engine), that runs from its own folder and starts with Windows. What Stream Deck starts only tells the
/// engine where Stream Deck is; the engine then connects to it by itself, and stays when Stream Deck goes away.
/// </summary>
internal static class Engine
{
    private static readonly string Suffix = Store.Testing ? "Test" + Store.TestPort : "";
    private static readonly string Pipe = "StanVpnEngine" + Suffix, One = @"Local\StanVpnEngine" + Suffix;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "Stream Deck VPN";
    private static readonly string Home = Store.Testing ? Path.Combine(Store.Dir, "engine")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Stream Deck VPN Engine");
    /// <summary>Where the plugin is, to notice that it was removed.</summary>
    private static string PluginFile => Path.Combine(Home, "plugin.txt");
    /// <summary>Another build is another engine, also when the version stayed the same.</summary>
    private static readonly string Build = typeof(Engine).Module.ModuleVersionId.ToString("N")[..12];

    // ---------- the side that Stream Deck starts ----------

    /// <summary>Until Stream Deck closes or the engine stops. False when there is no engine to be had.</summary>
    public static async Task<bool> Connect(int port, string uuid, string register)
    {
        bool started = false;
        for (var until = DateTime.UtcNow.AddSeconds(20); DateTime.UtcNow < until; await Task.Delay(200))
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.ConnectAsync(300); }
                catch (TimeoutException)
                {
                    if (!started) { Start(); started = true; }
                    continue;
                }
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await Write(pipe, new JsonObject { ["build"] = Build, ["port"] = port, ["uuid"] = uuid, ["register"] = register });
                if (await reader.ReadLineAsync(limit.Token) is not { } line || JsonNode.Parse(line) is not JsonObject answer) continue;
                if ((bool?)answer["ok"] != true)
                {
                    // From before an update: it stops by itself, and this build takes its place.
                    try { using var old = Process.GetProcessById((int)answer["pid"]!); await old.WaitForExitAsync(limit.Token); }
                    catch (ArgumentException) { } // already gone
                    started = false;
                    continue;
                }
                // The engine says when Stream Deck closed. Without that it stopped by itself: Stream Deck then starts this again.
                if (await reader.ReadLineAsync() == null) Environment.Exit(1);
                return true;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or JsonException) { Store.Log("engine: " + e.Message); }
            catch (Exception e) { Store.Log("engine: " + e); return false; }
        }
        Store.Log("engine: does not start");
        return false;
    }

    /// <summary>From a copy: Stream Deck can then always replace or remove the plugin folder.</summary>
    private static void Start()
    {
        var plugin = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, ".."));
        var folder = Path.Combine(Home, Build);
        var ready = Path.Combine(folder, "ready");
        if (!File.Exists(ready))
        {
            foreach (var part in new[] { "bin", "chrome-extension" })
                foreach (var file in Directory.GetFiles(Path.Combine(plugin, part), "*", SearchOption.AllDirectories))
                    Copy(file, Path.Combine(folder, Path.GetRelativePath(plugin, file)));
            Copy(Path.Combine(plugin, "manifest.json"), Path.Combine(folder, "manifest.json"));
            File.WriteAllText(ready, "");
        }
        File.WriteAllText(PluginFile, plugin);
        var exe = Path.Combine(folder, "bin", "StanVpn.exe");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Store.Testing && StartOutside($"\"{exe}\" --background", home)) return; // a test needs the environment of this process
        // Through the shell, so that it does not keep anything of Stream Deck open.
        Process.Start(new ProcessStartInfo(exe, "--background") { UseShellExecute = true, WorkingDirectory = home })?.Dispose();
    }

    /// <summary>
    /// Started by Windows (WMI) instead of by us: what Stream Deck starts is in one job with it, and Windows can stop
    /// everything in a job together with its owner.
    /// </summary>
    private static bool StartOutside(string command, string folder)
    {
        try
        {
            dynamic locator = Activator.CreateInstance(Type.GetTypeFromProgID("WbemScripting.SWbemLocator", true)!)!;
            dynamic processes = locator.ConnectServer(".", @"root\cimv2").Get("Win32_Process");
            dynamic ask = processes.Methods_.Item("Create").InParameters.SpawnInstance_();
            ask.Properties_.Item("CommandLine").Value = command;
            ask.Properties_.Item("CurrentDirectory").Value = folder;
            int result = Convert.ToInt32(processes.ExecMethod_("Create", ask).Properties_.Item("ReturnValue").Value);
            if (result != 0) Store.Log("engine: Windows does not start it: " + result);
            return result == 0;
        }
        catch (Exception e) { Store.Log("engine: " + e.Message); return false; }
    }

    private static void Copy(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.Copy(from, to, true);
    }

    private static async Task Write(PipeStream pipe, JsonObject m)
    {
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(m.ToJsonString() + "\n"));
        await pipe.FlushAsync();
    }

    // ---------- the engine ----------

    public static async Task Run()
    {
        using var one = new Mutex(false, One, out bool first);
        if (!first) return;
        Store.Log("engine: started " + Build);
        Register();
        var plugin = new Plugin();
        plugin.Start();
        _ = WatchPlugin(plugin);
        CancellationTokenSource? last = null;
        while (true)
        {
            try
            {
                var pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(); }
                catch { pipe.Dispose(); throw; }
                _ = Serve(pipe);
            }
            catch (Exception e) { Store.Log("engine: " + e.Message); await Task.Delay(1000); }
        }

        async Task Serve(NamedPipeServerStream pipe)
        {
            try
            {
                using var closing = pipe;
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                if (await reader.ReadLineAsync(limit.Token) is not { } line || JsonNode.Parse(line) is not JsonObject ask) return;
                bool same = (string?)ask["build"] == Build;
                await Write(pipe, new JsonObject { ["ok"] = same, ["pid"] = Environment.ProcessId });
                if (!same)
                {
                    pipe.WaitForPipeDrain();
                    Store.Log("engine: makes place for " + (string?)ask["build"]);
                    Environment.Exit(0); // Chrome stays as it is; the new one goes on where this one stopped
                }
                using var stop = new CancellationTokenSource();
                try { Interlocked.Exchange(ref last, stop)?.Cancel(); } catch (ObjectDisposedException) { }
                // Ends when Stream Deck closes, or when it stops the process that it started.
                _ = reader.ReadLineAsync().ContinueWith(_ => { try { stop.Cancel(); } catch (ObjectDisposedException) { } });
                Store.Log("engine: Stream Deck is there");
                try { await plugin.WithDeck((int)ask["port"]!, (string)ask["uuid"]!, (string)ask["register"]!, stop.Token); }
                finally { Interlocked.CompareExchange(ref last, null, stop); }
                Store.Log("engine: Stream Deck is gone");
                await Write(pipe, new JsonObject { ["closed"] = true });
                pipe.WaitForPipeDrain();
            }
            catch (Exception e) { Store.Log("engine: " + e.Message); }
        }
    }

    /// <summary>Starts with Windows, and clears away the engines from before an update.</summary>
    private static void Register()
    {
        if (Store.Testing) return;
        try
        {
            using var run = Registry.CurrentUser.CreateSubKey(RunKey);
            run.SetValue(RunName, $"\"{Environment.ProcessPath}\" --background");
            foreach (var dir in Directory.GetDirectories(Home))
                if (Path.GetFileName(dir) != Build)
                    try
                    {
                        File.Delete(Path.Combine(dir, "ready")); // first: half a folder is never used again
                        Directory.Delete(dir, true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // next time
        }
        catch (Exception e) { Store.Log("engine: " + e.Message); }
    }

    /// <summary>The plugin was removed from Stream Deck: then this goes too. An update takes the folder away for a moment only.</summary>
    private static async Task WatchPlugin(Plugin plugin)
    {
        for (int gone = 0; gone < 10;)
        {
            await Task.Delay(TimeSpan.FromMinutes(1));
            try { gone = File.Exists(Path.Combine(File.ReadAllText(PluginFile).Trim(), "manifest.json")) ? 0 : gone + 1; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Store.Log("engine: the plugin was removed");
        await plugin.Leave();
        if (!Store.Testing)
            try { using var run = Registry.CurrentUser.OpenSubKey(RunKey, true); run?.DeleteValue(RunName, false); }
            catch (Exception e) { Store.Log("engine: " + e.Message); }
        Environment.Exit(0);
    }
}
