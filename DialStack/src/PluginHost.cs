using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Win32;

namespace DialStack;

/// <summary>
/// Runs a second copy of another maker's plugin, for its dials in the stacks, and is Stream Deck for it: the same
/// arguments, the same WebSocket. The copy Stream Deck runs knows nothing about it.
/// </summary>
internal sealed class PluginHost(string plugin, int deckPort, string info, Func<PluginHost, JsonObject, Task> received, Func<PluginHost, bool, Task> changed)
{
    private readonly string _uuid = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private volatile Channel<string>? _out;

    public string Plugin => plugin;
    /// <summary>Gave up: it does not start, or keeps stopping.</summary>
    public bool Failed { get; private set; }

    public void Start() => _ = Task.Run(RunAsync);
    public void Stop() => _stop.Cancel();
    public void Send(JsonObject msg) => _out?.Writer.TryWrite(msg.ToJsonString());

    private async Task RunAsync()
    {
        for (int bad = 0; !_stop.IsCancellationRequested;)
        {
            var life = Stopwatch.StartNew();
            try { await OnceAsync(); }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (Exception e) { Log.Write($"{plugin}: {e.Message}"); }
            if (_stop.IsCancellationRequested) break;
            bad = life.Elapsed > TimeSpan.FromMinutes(2) ? 0 : bad + 1;
            Failed = bad >= 3;
            await changed(this, false);
            if (Failed) { Log.Write($"{plugin}: gave up"); return; }
            try { await Task.Delay(2000, _stop.Token); } catch (OperationCanceledException) { }
        }
        await changed(this, false);
    }

    private async Task OnceAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        Process? process = null;
        try
        {
            process = await StartProcess(((IPEndPoint)listener.LocalEndpoint).Port);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            var gone = process.WaitForExitAsync(limit.Token);
            while (true)
            {
                var accept = listener.AcceptTcpClientAsync(limit.Token).AsTask();
                if (await Task.WhenAny(accept, gone) == gone)
                {
                    limit.Token.ThrowIfCancellationRequested();
                    throw new IOException($"stopped before it connected (exit code {process.ExitCode})");
                }
                using var client = await accept;
                client.NoDelay = true;
                WebSocket? ws = null;
                try { ws = await Handshake(client.GetStream(), limit.Token); }
                catch (Exception e) when (e is IOException or FormatException) { }
                if (ws == null) continue;
                using (ws)
                {
                    // Only the copy we started knows this id.
                    var first = await Receive(ws, limit.Token);
                    if ((string?)first?["event"] != "registerPlugin" || (string?)first["uuid"] != _uuid) continue;
                    limit.CancelAfter(Timeout.InfiniteTimeSpan);
                    await Talk(ws);
                }
                return;
            }
        }
        catch (OperationCanceledException) when (!_stop.IsCancellationRequested) { throw new IOException("did not connect"); }
        finally
        {
            _out = null;
            listener.Stop();
            if (process != null)
            {
                // Most plugins stop by themselves when Stream Deck is gone.
                using var wait = new CancellationTokenSource(2000);
                try { await process.WaitForExitAsync(wait.Token); }
                catch (OperationCanceledException) { try { process.Kill(true); } catch { } }
                process.Dispose();
            }
        }
    }

    private async Task Talk(WebSocket ws)
    {
        var queue = _out = Channel.CreateUnbounded<string>(new() { SingleReader = true });
        using var end = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        var writing = Task.Run(async () =>
        {
            try { await foreach (var text in queue.Reader.ReadAllAsync(end.Token)) await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, end.Token); }
            catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException) { }
        });
        try
        {
            await changed(this, true);
            while (await Receive(ws, _stop.Token) is { } m) await received(this, m);
        }
        catch (WebSocketException) { }
        finally { end.Cancel(); await writing; }
    }

    // ---------- WebSocket ----------

    private static async Task<WebSocket?> Handshake(NetworkStream stream, CancellationToken stop)
    {
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n"))
        {
            if (head.Length > 16384 || await stream.ReadAsync(one, stop) == 0) return null;
            head.Append((char)one[0]);
        }
        const string name = "Sec-WebSocket-Key:";
        var key = head.ToString().Split("\r\n").FirstOrDefault(l => l.StartsWith(name, StringComparison.OrdinalIgnoreCase))?[name.Length..].Trim();
        if (key == null) return null;
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), stop);
        return WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(30));
    }

    private static async Task<JsonObject?> Receive(WebSocket ws, CancellationToken stop)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[1 << 16];
        while (true)
        {
            var r = await ws.ReceiveAsync(buffer, stop);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, r.Count);
            if (!r.EndOfMessage) continue;
            try { if (JsonNode.Parse(Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length)) is JsonObject m) return m; }
            catch (System.Text.Json.JsonException) { }
            ms.SetLength(0);
        }
    }

    // ---------- starting it ----------

    private async Task<Process> StartProcess(int port)
    {
        var dir = OtherPlugins.Dir(plugin);
        var about = JsonNode.Parse(info) as JsonObject ?? new();
        var manifest = OtherPlugins.Manifest(plugin);
        about["plugin"] = new JsonObject { ["uuid"] = plugin, ["version"] = (string?)manifest?["Version"] ?? "1.0" };
        var command = manifest != null ? Command(dir, manifest, port, about) : await Running(dir);
        var start = new ProcessStartInfo(command[0]) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in command.Skip(1)) start.ArgumentList.Add(a);
        if (command[0] != Edge())
            foreach (var a in new[] { "-port", port.ToString(), "-pluginUUID", _uuid, "-registerEvent", "registerPlugin", "-info", about.ToJsonString() }) start.ArgumentList.Add(a);
        var process = Process.Start(start) ?? throw new IOException("did not start");
        Together.Add(process);
        Log.Write($"{plugin}: started");
        return process;
    }

    private List<string> Command(string dir, JsonObject manifest, int port, JsonObject about)
    {
        var code = (string?)manifest["CodePathWin"] ?? (string?)manifest["CodePath"] ?? throw new IOException("has nothing to run on Windows");
        var path = Path.GetFullPath(Path.Combine(dir, code));
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".js" or ".mjs" or ".cjs":
                // Stream Deck's own Node.js, the version the plugin asks for.
                var want = ((string?)manifest["Nodejs"]?["Version"] ?? "20").Split('.')[0];
                var node = Path.GetFullPath(Path.Combine(OtherPlugins.Plugins, "..", "NodeJS"));
                var exe = (Directory.Exists(node) ? Directory.GetDirectories(node, want + ".*") : [])
                    .OrderByDescending(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version()).Select(d => Path.Combine(d, "node.exe")).FirstOrDefault(File.Exists)
                    ?? throw new IOException($"Stream Deck has no Node.js {want}");
                return [exe, "--no-global-search-paths", path];
            case ".html" or ".htm":
                // Stream Deck runs these in a hidden browser page; so do we.
                var args = new JsonObject { ["page"] = new Uri(path).AbsoluteUri, ["port"] = port, ["uuid"] = _uuid, ["info"] = about.ToJsonString() };
                return [Edge() ?? throw new IOException("needs Microsoft Edge"), "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync",
                    "--disable-background-timer-throttling", "--disable-renderer-backgrounding", "--allow-file-access-from-files", "--disable-web-security",
                    "--user-data-dir=" + Path.Combine(Path.GetTempPath(), "StanDialStack", plugin),
                    new Uri(OtherPlugins.HostPage).AbsoluteUri + "#" + Uri.EscapeDataString(args.ToJsonString())];
            default:
                if (!File.Exists(path) && File.Exists(path + ".exe")) path += ".exe";
                return [path];
        }
    }

    private static string? Edge() => Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe", "", null) as string is { } p && File.Exists(p) ? p : null;

    /// <summary>With a protected manifest: the way Stream Deck itself started this plugin. It may still have to do that.</summary>
    private async Task<List<string>> Running(string dir)
    {
        if (!Directory.Exists(dir)) throw new IOException("is not installed");
        for (int i = 0; i < 20; i++)
        {
            foreach (var p in Process.GetProcesses())
                using (p)
                {
                    if (CommandLine.Of(p.Id) is not { } args) continue;
                    int at = args.IndexOf("-port");
                    if (at < 1 || at + 1 >= args.Count || args[at + 1] != deckPort.ToString()) continue;
                    if (args.Take(at).Any(a => a.Replace('/', '\\').StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))) return args.Take(at).ToList();
                }
            await Task.Delay(1500, _stop.Token);
        }
        throw new IOException("is not running in Stream Deck, or runs inside it");
    }
}

/// <summary>Plugins we started stop with us, also when Stream Deck ends this plugin without asking.</summary>
internal static class Together
{
    private static readonly nint Job = Make();

    public static void Add(Process p) { if (Job == 0 || !AssignProcessToJobObject(Job, p.Handle)) Log.Write("job: " + Marshal.GetLastPInvokeError()); }

    private static unsafe nint Make()
    {
        var job = CreateJobObjectW(0, 0);
        // JOBOBJECT_EXTENDED_LIMIT_INFORMATION: 144 bytes on 64-bit, LimitFlags at 16; 0x2000 = kill on close, 0x1000 = a child may leave.
        var limits = stackalloc byte[144];
        new Span<byte>(limits, 144).Clear();
        *(uint*)(limits + 16) = 0x2000;
        return job != 0 && SetInformationJobObject(job, 9, limits, 144) ? job : 0;
    }

    [DllImport("kernel32", SetLastError = true)] private static extern nint CreateJobObjectW(nint attributes, nint name);
    [DllImport("kernel32", SetLastError = true)] private static extern unsafe bool SetInformationJobObject(nint job, int kind, void* info, int size);
    [DllImport("kernel32", SetLastError = true)] private static extern bool AssignProcessToJobObject(nint job, nint process);
}

internal static class CommandLine
{
    /// <summary>The program and arguments of a process, or null when it may not be asked.</summary>
    public static unsafe List<string>? Of(int id)
    {
        var process = OpenProcess(0x1000, false, id); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process == 0) return null;
        try
        {
            NtQueryInformationProcess(process, 60, null, 0, out int size); // ProcessCommandLineInformation
            if (size is <= 0 or > 1 << 20) return null;
            var buffer = new byte[size];
            fixed (byte* b = buffer)
            {
                if (NtQueryInformationProcess(process, 60, b, size, out _) != 0) return null;
                var text = new string(*(char**)(b + 8), 0, *(ushort*)b / 2); // UNICODE_STRING
                if (!text.Contains("-registerEvent")) return null;
                var argv = CommandLineToArgvW(text, out int count);
                if (argv == null) return null;
                var list = new List<string>();
                for (int i = 0; i < count; i++) list.Add(new string(argv[i]));
                LocalFree((nint)argv);
                return list;
            }
        }
        finally { CloseHandle(process); }
    }

    [DllImport("kernel32")] private static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);
    [DllImport("ntdll")] private static extern unsafe int NtQueryInformationProcess(nint process, int kind, void* info, int size, out int needed);
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern unsafe char** CommandLineToArgvW(string text, out int count);
}
