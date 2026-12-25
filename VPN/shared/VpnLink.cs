using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace StanVpnLink;

/// <summary>
/// Lets Volume &amp; Launcher ask VPN Control for a country before it opens a streaming service. One question and one answer,
/// each a line of JSON, over a pipe that only this Windows user can open. Linked into both plugins.
/// </summary>
internal static class VpnLink
{
    /// <summary>Another name for a test beside the installed plugins.</summary>
    private static readonly string Pipe = Environment.GetEnvironmentVariable("STAN_VPN_PIPE") is { Length: > 0 } test ? test : "StanVpnControl";

    /// <summary>Answers questions for as long as the plugin runs.</summary>
    public static async Task Serve(Func<JsonObject, Task<JsonObject>> answer, Action<string> log)
    {
        while (true)
        {
            try
            {
                var pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                try { await pipe.WaitForConnectionAsync(); }
                catch { pipe.Dispose(); throw; }
                _ = Reply(pipe, answer, log); // connecting takes a while: the next question does not wait for it
            }
            catch (Exception e)
            {
                log("link: " + e.Message);
                await Task.Delay(1000);
            }
        }
    }

    private static async Task Reply(NamedPipeServerStream pipe, Func<JsonObject, Task<JsonObject>> answer, Action<string> log)
    {
        try
        {
            using var closing = pipe;
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            if (await reader.ReadLineAsync(limit.Token) is not { } line || JsonNode.Parse(line) is not JsonObject ask) return;
            var reply = await answer(ask);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(reply.ToJsonString() + "\n"));
            await pipe.FlushAsync();
            pipe.WaitForPipeDrain();
        }
        catch (Exception e) { log("link: " + e.Message); }
    }

    /// <summary>The answer; null when VPN Control does not run, is an older version, or takes too long.</summary>
    public static async Task<JsonObject?> Ask(JsonObject question, int seconds)
    {
        try
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
            using var pipe = new NamedPipeClientStream(".", Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(1000, limit.Token);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(question.ToJsonString() + "\n"), limit.Token);
            using var reader = new StreamReader(pipe, new UTF8Encoding(false), false, 4096, leaveOpen: true);
            return await reader.ReadLineAsync(limit.Token) is { } line ? JsonNode.Parse(line) as JsonObject : null;
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException) { return null; }
    }
}
