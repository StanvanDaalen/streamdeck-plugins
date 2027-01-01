using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace DialStack;

/// <summary>JSON messages, one per line, over a pipe. Sending never waits, so neither side can block the other.</summary>
internal sealed class JsonPipe(PipeStream pipe)
{
    /// <summary>The pipe between Hold Dial Stack and the plugins in it (another name for tests).</summary>
    public static string Name => Environment.GetEnvironmentVariable("STAN_DIALSTACK_PIPE") is { Length: > 0 } s ? s : "StanDialStack";

    private readonly Channel<string> _out = Channel.CreateUnbounded<string>(new() { SingleReader = true });

    public void Send(JsonObject msg) => _out.Writer.TryWrite(msg.ToJsonString());

    /// <summary>Runs until the other side goes away.</summary>
    public async Task RunAsync(Func<JsonObject, Task> handle)
    {
        var writing = Task.Run(async () =>
        {
            try
            {
                await foreach (var line in _out.Reader.ReadAllAsync())
                {
                    await pipe.WriteAsync(Encoding.UTF8.GetBytes(line + "\n"));
                    await pipe.FlushAsync();
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
        });
        try
        {
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 1 << 16, leaveOpen: true);
            while (await reader.ReadLineAsync() is { } line)
                if (JsonNode.Parse(line) is JsonObject m) await handle(m);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        finally
        {
            _out.Writer.TryComplete();
            pipe.Dispose();
        }
        await writing;
    }
}

/// <summary>
/// Lets the Hold Dial Stack plugin show this plugin's dial. It sends the same events as Stream Deck, with a context
/// that starts with "stack:"; whatever this plugin sends to such a context goes back to it. Without Hold Dial Stack
/// nothing happens. Extra event: "stackCancel", when a press turned out to be the hold that goes to the next dial.
/// Linked into every plugin whose dial can be stacked.
/// </summary>
internal sealed class StackLink(string plugin, Func<JsonObject, Task> handle, Action<string> log)
{
    public const string Prefix = "stack:";
    /// <summary>Hears the context of a stacked dial when it appears or goes, before the plugin does.</summary>
    public static Action<string>? Appears;
    private volatile JsonPipe? _pipe;

    public static bool Stacked(string? context) => context?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    /// <summary>True when the message is for a stacked dial (and has been passed on).</summary>
    public bool Route(JsonObject msg)
    {
        if (msg["context"] is not JsonValue v || !v.TryGetValue<string>(out var id) || !Stacked(id)) return false;
        _pipe?.Send(msg);
        return true;
    }

    public async Task RunAsync()
    {
        while (true)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", JsonPipe.Name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await client.ConnectAsync(500);
                var pipe = new JsonPipe(client);
                pipe.Send(new JsonObject { ["event"] = "hello", ["plugin"] = plugin });
                _pipe = pipe;
                log("dial stack: connected");
                var shown = new Dictionary<string, string>();
                try
                {
                    await pipe.RunAsync(async m =>
                    {
                        var id = (string?)m["context"] ?? "";
                        if ((string?)m["event"] is "willAppear" or "willDisappear") Appears?.Invoke(id);
                        if ((string?)m["event"] == "willAppear") shown[id] = (string?)m["action"] ?? "";
                        if ((string?)m["event"] == "willDisappear") shown.Remove(id);
                        await handle(m);
                    });
                }
                finally
                {
                    _pipe = null;
                    log("dial stack: gone");
                    foreach (var (id, action) in shown)
                        await handle(new JsonObject { ["event"] = "willDisappear", ["context"] = id, ["action"] = action });
                }
            }
            catch (TimeoutException) { }
            catch (Exception e) { log("dial stack: " + e.Message); }
            await Task.Delay(2000);
        }
    }
}
