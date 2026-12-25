using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;

namespace VpnControl;

/// <summary>
/// The way from Chrome to the NordVPN server: Chrome's connections come in here, on this PC only, and go on over an
/// encrypted connection with your login. So Chrome never asks for a login. That matters next to the NordVPN extension,
/// which refuses every login question of a NordVPN server that it did not choose itself.
/// </summary>
internal static class Relay
{
    public static readonly int Port = Store.TestPort is { } t ? t + 1 : 38623; // the same number as in chrome-extension\background.js
    private const int ServerPort = 89;

    /// <summary>The server in use ("nl123.proxy.nordvpn.com"); null: nothing goes through.</summary>
    public static string? Server;
    /// <summary>The server refused the login at the last connection.</summary>
    public static bool Refused;
    /// <summary>NordVPN: too many devices at the same time. It counts every server you were just on as one.</summary>
    public static bool Limit;

    // A test runs its own server.
    private static readonly string? Test = Store.Testing ? Environment.GetEnvironmentVariable("STAN_VPN_SERVER") : null;

    public static async Task Serve()
    {
        bool told = false;
        while (true)
        {
            var listener = new TcpListener(IPAddress.Loopback, Port) { ExclusiveAddressUse = true };
            try
            {
                listener.Start(200);
                told = false;
                while (true) _ = Handle(await listener.AcceptTcpClientAsync());
            }
            catch (Exception e) { if (!told) Store.Log("relay: " + e.Message); told = true; }
            finally { listener.Stop(); }
            await Task.Delay(3000);
        }
    }

    private static async Task Handle(TcpClient client)
    {
        using var closing = client;
        try
        {
            client.NoDelay = true;
            var from = client.GetStream();
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var (head, rest) = await ReadHead(from, limit.Token);
            if (head == null) return;
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ');
            // Only what a browser sends to a proxy. A page that asks this address for something gets nothing.
            if (first.Length != 3 || !(first[0] == "CONNECT" || first[1].StartsWith("http://", StringComparison.OrdinalIgnoreCase))) { await Say(from, "400 Bad Request"); return; }
            if (Server is not { } server || Login.Header is not { } login) { await Say(from, "503 Service Unavailable"); return; }

            using var up = new TcpClient { NoDelay = true };
            using var tls = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            SslStream to;
            try
            {
                if (Test is { } t) await up.ConnectAsync(IPEndPoint.Parse(t), tls.Token); else await up.ConnectAsync(server, ServerPort, tls.Token);
                to = new SslStream(up.GetStream(), false, Test != null ? (_, _, _, _) => true : null); // checks the certificate, except in a test
                await to.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = server }, tls.Token);
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException)
            {
                await Say(from, "502 Bad Gateway");
                return;
            }
            await using (to)
            {
                bool tunnel = first[0] == "CONNECT", upgrade = lines.Any(l => l.StartsWith("Upgrade:", StringComparison.OrdinalIgnoreCase));
                var ask = new StringBuilder().Append(lines[0]).Append("\r\n");
                foreach (var line in lines.Skip(1))
                    if (line.Length > 0 && !line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)
                        && (tunnel || upgrade || !line.StartsWith("Connection:", StringComparison.OrdinalIgnoreCase))) ask.Append(line).Append("\r\n");
                // One request per connection without a tunnel, as only the first gets the login added.
                if (!tunnel && !upgrade) ask.Append("Connection: close\r\n");
                ask.Append("Proxy-Authorization: ").Append(login).Append("\r\n\r\n");
                await to.WriteAsync(Encoding.Latin1.GetBytes(ask.ToString()));
                if (rest.Length > 0) await to.WriteAsync(rest);

                // Without a tunnel the body still has to go up while the answer is awaited.
                var upward = tunnel ? null : Copy(from, to);
                var (answer, more) = await ReadHead(to, limit.Token);
                if (answer == null) { await Say(from, "502 Bad Gateway"); return; }
                if (answer.Split(' ', 3) is [_, "407", ..])
                {
                    if (!Refused) Store.Log("refused: " + string.Join(" | ", answer.Split("\r\n").Take(12))); // why, as far as the server says
                    Refused = true;
                    Limit = answer.Contains("session_limit_reached", StringComparison.OrdinalIgnoreCase);
                    await Say(from, "502 Bad Gateway"); // never the question itself: Chrome would show a login window
                    return;
                }
                Refused = false;
                await from.WriteAsync(Encoding.Latin1.GetBytes(answer + "\r\n\r\n"));
                if (more.Length > 0) await from.WriteAsync(more);
                var down = Copy(to, from);
                upward ??= Copy(from, to);
                if (tunnel || upgrade) { if (await Task.WhenAny(upward, down) == upward) await Task.WhenAny(down, Task.Delay(TimeSpan.FromSeconds(30))); }
                else await down;
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException) { } // one side stopped
        catch (Exception e) { Store.Log("relay: " + e); }
    }

    private static async Task Copy(Stream from, Stream to)
    {
        try
        {
            await from.CopyToAsync(to, 1 << 16);
            if (to is SslStream s) await s.ShutdownAsync();
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or InvalidOperationException) { }
    }

    private static Task Say(Stream to, string status) =>
        to.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n")).AsTask();

    /// <summary>The request or answer up to the empty line, and what already came after it.</summary>
    private static async Task<(string? Head, byte[] After)> ReadHead(Stream s, CancellationToken stop)
    {
        var buffer = new byte[1 << 16];
        int length = 0;
        while (length < buffer.Length)
        {
            int n = await s.ReadAsync(buffer.AsMemory(length), stop);
            if (n == 0) return (null, []);
            int end = buffer.AsSpan(0, length + n).IndexOf("\r\n\r\n"u8);
            length += n;
            if (end >= 0) return (Encoding.Latin1.GetString(buffer, 0, end), buffer[(end + 4)..length]);
        }
        return (null, []);
    }

    public const string TooMany = "Too many devices";

    /// <summary>Whether the internet is reached through NordVPN this way. Null when it is, otherwise what went wrong.</summary>
    public static async Task<string?> Check()
    {
        Refused = Limit = false;
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = new WebProxy("127.0.0.1", Port), UseProxy = true }) { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            var r = System.Text.Json.Nodes.JsonNode.Parse(await http.GetStringAsync(Test != null ? "http://insights.test/" : "https://api.nordvpn.com/v1/helpers/ips/insights"));
            return (bool?)r?["protected"] == true ? null : "No connection";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            Store.Log($"check {Server}: {e.Message}");
            return Limit ? TooMany : Refused ? "Login refused" : "No connection";
        }
    }
}
