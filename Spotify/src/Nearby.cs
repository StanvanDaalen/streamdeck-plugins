using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>A device on the home network that Spotify can play on. Tv: it can be turned on and told to open Spotify (Google TV, Android TV).</summary>
internal sealed record NearDevice(string Id, string Name, string Type, string Address, bool Tv);

/// <summary>
/// Finds the devices on the home network by asking for them (mDNS), as the Spotify app does. Spotify's servers only tell a plugin
/// about devices that used Spotify lately. The number a device gives here is the same one Spotify's servers know it by.
/// </summary>
internal static class Nearby
{
    private const string Connect = "_spotify-connect._tcp.local", TvRemote = "_androidtvremote2._tcp.local";
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 100_000 };

    public static async Task<List<NearDevice>> Find()
    {
#if TEST
        if (Environment.GetEnvironmentVariable("STANSPOTIFY_TEST_NEARBY") is not { } fake) return new();
        return JsonNode.Parse(fake)!.AsArray().Select(d => new NearDevice((string)d!["id"]!, (string)d["name"]!, "TV", "127.0.0.1", (bool)d["tv"]!)).ToList();
#else
        return await Scan();
#endif
    }

    public static async Task<List<NearDevice>> Scan()
    {
        var players = new Dictionary<string, (int Port, string Path)>();
        var tvs = new HashSet<string>();
        await Task.WhenAll(Addresses().Select(a => Ask(a, players, tvs)));
        var found = await Task.WhenAll(players.Select(p => Info(p.Key, p.Value.Port, p.Value.Path, tvs.Contains(p.Key))));
        return found.OfType<NearDevice>().GroupBy(d => d.Id).Select(g => g.First()).OrderBy(d => d.Name).ToList();
    }

    private static List<IPAddress> Addresses() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
        .Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList();

    private static async Task Ask(IPAddress from, Dictionary<string, (int, string)> players, HashSet<string> tvs)
    {
        try
        {
            using var udp = new UdpClient(new IPEndPoint(from, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, from.GetAddressBytes());
            var question = Question(Connect, TvRemote);
            var to = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            var end = DateTime.UtcNow.AddSeconds(2.6);
            _ = Task.Run(async () =>
            {
                // Twice: a device that sleeps, or a full network, may miss the first.
                try { for (int i = 0; i < 2; i++) { await udp.SendAsync(question, to); await Task.Delay(900); } } catch { }
            });
            while (end - DateTime.UtcNow is { Ticks: > 0 } left)
            {
                using var stop = new CancellationTokenSource(left);
                var answer = await udp.ReceiveAsync(stop.Token);
                try { lock (players) Read(answer.Buffer, answer.RemoteEndPoint.Address.ToString(), players, tvs); }
                catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException) { } // not a whole answer
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException) { } // a network without multicast (a VPN)
    }

    private static byte[] Question(params string[] names)
    {
        var b = new List<byte> { 0, 0, 0, 0, 0, (byte)names.Length, 0, 0, 0, 0, 0, 0 };
        foreach (var name in names)
        {
            foreach (var part in name.Split('.')) { b.Add((byte)part.Length); b.AddRange(Encoding.ASCII.GetBytes(part)); }
            b.AddRange(new byte[] { 0, 0, 12, 0x80, 1 }); // PTR, answer straight to us
        }
        return b.ToArray();
    }

    private static void Read(byte[] b, string from, Dictionary<string, (int, string)> players, HashSet<string> tvs)
    {
        int Short(int at) => b[at] << 8 | b[at + 1];
        int i = 12;
        for (int n = Short(4); n > 0; n--) { Name(b, ref i); i += 4; }
        int port = 0;
        string path = "/zc";
        for (int n = Short(6) + Short(8) + Short(10); n > 0; n--)
        {
            var name = Name(b, ref i);
            int type = Short(i), length = Short(i + 8), data = i + 10;
            i = data + length;
            if (name.EndsWith(TvRemote, StringComparison.OrdinalIgnoreCase)) tvs.Add(from);
            if (!name.EndsWith(Connect, StringComparison.OrdinalIgnoreCase)) continue;
            if (type == 33) port = Short(data + 4);
            if (type == 16)
                for (int t = data; t < i; t += b[t] + 1)
                    if (Encoding.UTF8.GetString(b, t + 1, b[t]) is var text && text.StartsWith("CPath=", StringComparison.OrdinalIgnoreCase)) path = text[6..];
        }
        if (port > 0) players[from] = (port, path.StartsWith('/') ? path : "/" + path);
    }

    private static string Name(byte[] b, ref int i)
    {
        var name = new StringBuilder();
        int at = i, jumps = 0;
        bool jumped = false;
        while (b[at] != 0)
        {
            if (b[at] >= 192)
            {
                if (++jumps > 20) throw new ArgumentException("loop in a name");
                int to = (b[at] & 63) << 8 | b[at + 1];
                if (!jumped) i = at + 2;
                (jumped, at) = (true, to);
                continue;
            }
            if (name.Length > 0) name.Append('.');
            name.Append(Encoding.UTF8.GetString(b, at + 1, b[at]));
            at += b[at] + 1;
        }
        if (!jumped) i = at + 1;
        return name.ToString();
    }

    private static async Task<NearDevice?> Info(string address, int port, string path, bool tv)
    {
        try
        {
            var n = JsonNode.Parse(await Http.GetStringAsync($"http://{address}:{port}{path}?action=getInfo&version=2.7.1"));
            string id = (string?)n?["deviceID"] ?? "", name = (string?)n?["remoteName"] ?? "";
            return id.Length == 0 || name.Length == 0 ? null : new NearDevice(id, name, (string?)n!["deviceType"] ?? "", address, tv);
        }
        catch (Exception e) { Log.Write($"nearby: {address} did not answer: {e.Message}"); return null; }
    }
}
