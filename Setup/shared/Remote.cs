using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace StanRemote;

/// <summary>
/// Lets the Setup key ask another of these plugins to do something ("lights to this scene"). One question and one
/// answer, each a line of JSON, over a pipe that only this Windows user can open. Linked into Monitor, Scarlett Switch
/// and Hue Control, which each keep control of their own device.
/// </summary>
internal static class Remote
{
    private static string Pipe(string plugin) => "StanRemote." + plugin;

    /// <summary>Answers questions for as long as the plugin runs.</summary>
    public static async Task Serve(string plugin, Func<JsonObject, Task<JsonObject>> answer, Action<string> log)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Pipe(plugin), PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
                if (await reader.ReadLineAsync(limit.Token) is not { } line || JsonNode.Parse(line) is not JsonObject ask) continue;
                JsonObject reply;
                try { reply = await answer(ask); }
                catch (Exception e) { log("remote: " + e.Message); reply = new JsonObject { ["error"] = e.Message }; }
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(reply.ToJsonString() + "\n"), limit.Token);
                await pipe.FlushAsync(limit.Token);
                pipe.WaitForPipeDrain();
            }
            catch (Exception e)
            {
                log("remote: " + e.Message);
                await Task.Delay(1000);
            }
        }
    }

    /// <summary>Asks a plugin; null when it does not run (or is a version without this).</summary>
    public static async Task<JsonObject?> Ask(string plugin, JsonObject question, int seconds = 15)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            using var pipe = new NamedPipeClientStream(".", Pipe(plugin), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(700, limit.Token);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(question.ToJsonString() + "\n"), limit.Token);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            return await reader.ReadLineAsync(limit.Token) is { } line ? JsonNode.Parse(line) as JsonObject : null;
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException) { return null; }
    }
}
