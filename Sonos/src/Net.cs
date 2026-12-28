using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace SonosControl;

internal static class Log
{
    /// <summary>Settings and log: %APPDATA%\StanSonos (another folder for tests).</summary>
    public static readonly string Dir = Environment.GetEnvironmentVariable("STAN_SONOS_DATA") is { Length: > 0 } d ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StanSonos");
    private static readonly object Gate = new();

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                var file = Path.Combine(Dir, "plugin.log");
                if (File.Exists(file) && new FileInfo(file).Length > 500_000) File.Move(file, file + ".old", true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}\n");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>What a speaker answered when it did not do what was asked; <see cref="Code"/> is the UPnP error.</summary>
internal sealed class SonosException(string action, int code) : Exception($"{action}: Sonos error {code}")
{
    public int Code { get; } = code;
}

/// <summary>Talks to one speaker over the home network: UPnP, no account and no cloud.</summary>
internal static class Soap
{
    // Never through a proxy: the speakers are on this network.
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2), MaxConnectionsPerServer = 3 }) { Timeout = Timeout.InfiniteTimeSpan };

    private static string PathOf(string service) => service switch
    {
        "ZoneGroupTopology" or "MusicServices" => "/" + service,
        "ContentDirectory" => "/MediaServer/ContentDirectory",
        _ => "/MediaRenderer/" + service,
    };

    /// <summary>A question is asked once more when the speaker drops the connection; an order never is, it may have been carried out.</summary>
    public static async Task<Dictionary<string, string>> Call(string host, string service, string action, int seconds, params (string Name, object Value)[] args)
    {
        bool question = action.StartsWith("Get", StringComparison.Ordinal) || action is "Browse" or "ListAvailableServices";
        try { return await Once(host, service, action, seconds, args); }
        catch (HttpRequestException e) when (question && e.HttpRequestError != HttpRequestError.ConnectionError) { await Task.Delay(100); return await Once(host, service, action, seconds, args); }
    }

    private static async Task<Dictionary<string, string>> Once(string host, string service, string action, int seconds, params (string Name, object Value)[] args)
    {
        var urn = $"urn:schemas-upnp-org:service:{service}:1";
        var body = new StringBuilder("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body>")
            .Append($"<u:{action} xmlns:u=\"{urn}\">");
        foreach (var (name, value) in args) body.Append($"<{name}>{SecurityElement.Escape(value.ToString())}</{name}>");
        body.Append($"</u:{action}></s:Body></s:Envelope>");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"http://{host}{PathOf(service)}/Control") { Content = new StringContent(body.ToString(), Encoding.UTF8, "text/xml") };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{urn}#{action}\"");
        // A connection of its own each time: a speaker that just changed its group may never answer on an old one.
        request.Headers.ConnectionClose = true;
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        HttpResponseMessage sent;
        string text;
        try { sent = await Http.SendAsync(request, cancel.Token); text = await sent.Content.ReadAsStringAsync(cancel.Token); }
        catch (OperationCanceledException) { throw new TimeoutException($"{action}: {host} did not answer in {clock.ElapsedMilliseconds} ms"); }
        if (clock.ElapsedMilliseconds > 2000) Log.Write($"slow: {action} on {host} took {clock.ElapsedMilliseconds} ms");
        using var answer = sent;
        if (!answer.IsSuccessStatusCode)
        {
            int code = (int)answer.StatusCode;
            try { if (int.TryParse(XDocument.Parse(text).Descendants().FirstOrDefault(x => x.Name.LocalName == "errorCode")?.Value, out var upnp)) code = upnp; }
            catch (System.Xml.XmlException) { }
            throw new SonosException(action, code);
        }
        var result = new Dictionary<string, string>();
        foreach (var x in XDocument.Parse(text).Descendants().FirstOrDefault(x => x.Name.LocalName == action + "Response")?.Elements() ?? []) result[x.Name.LocalName] = x.Value;
        return result;
    }

    /// <summary>A cover, at most 5 MB.</summary>
    public static async Task<byte[]?> Picture(string url)
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        using var answer = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        if (!answer.IsSuccessStatusCode || answer.Content.Headers.ContentLength > 5_000_000) return null;
        await using var from = await answer.Content.ReadAsStreamAsync(cancel.Token);
        using var ms = new MemoryStream();
        var buffer = new byte[1 << 15];
        for (int n; (n = await from.ReadAsync(buffer, cancel.Token)) > 0;)
        {
            ms.Write(buffer, 0, n);
            if (ms.Length > 5_000_000) return null;
        }
        return ms.ToArray();
    }

    /// <summary>True for an ordinary failure of the network or a speaker, which a caller can live with.</summary>
    public static bool Expected(Exception e) => e is SonosException or TimeoutException or HttpRequestException or OperationCanceledException or IOException or SocketException or System.Xml.XmlException;
}

/// <summary>
/// Finds speakers. Every real network adapter is asked by itself: with a VPN on (NordLynx) Windows would send the question into
/// the tunnel. One speaker is enough, it knows all the others. The addresses are kept, so the next start is quick.
/// </summary>
internal static class Finder
{
    private static readonly string File_ = Path.Combine(Log.Dir, "speakers.json");
    public static readonly bool Testing = Environment.GetEnvironmentVariable("STAN_SONOS_HOSTS") is { Length: > 0 };
    private static readonly string? Fixed = Environment.GetEnvironmentVariable("STAN_SONOS_HOSTS"); // tests: host:port, no searching

    public static List<string> Saved()
    {
        if (Fixed is { Length: > 0 }) return Fixed.Split(',').ToList();
        try { return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(File_))?.Where(h => h != null && Local(h)).ToList() ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static void Save(List<string> hosts)
    {
        if (Fixed is { Length: > 0 }) return;
        try { Directory.CreateDirectory(Log.Dir); File.WriteAllText(File_, JsonSerializer.Serialize(hosts)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("speakers.json: " + e.Message); }
    }

    /// <summary>host:port on this network. Nothing else is ever talked to as a speaker.</summary>
    public static bool Local(string host)
    {
        if (!IPEndPoint.TryParse(host, out var end) || end.AddressFamily != AddressFamily.InterNetwork || end.Port == 0) return false;
        var b = end.Address.GetAddressBytes();
        return b[0] is 10 or 127 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 169 && b[1] == 254);
    }

    public static async Task<List<string>> Search()
    {
        if (Fixed is { Length: > 0 }) return Saved();
        var adapters = Adapters();
        var found = (await Task.WhenAll(adapters.Select(a => Ask(a, "239.255.255.250", 1900, Encoding.ASCII.GetBytes(
            "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 1\r\nST: urn:schemas-upnp-org:device:ZonePlayer:1\r\n\r\n"), "Sonos")))).SelectMany(x => x).Distinct().ToList();
        var how = "SSDP";
        if (found.Count == 0)
        {
            how = "mDNS";
            // One question: who is _sonos._tcp.local (PTR)? Asked from an ordinary port, so the answers come straight back.
            byte[] question = [0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 6, .. "_sonos"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0, 12, 0x80, 1];
            found = (await Task.WhenAll(adapters.Select(a => Ask(a, "224.0.0.251", 5353, question, "_sonos")))).SelectMany(x => x).Distinct().ToList();
        }
        Log.Write($"search on {string.Join(", ", adapters)}: {found.Count} found{(found.Count > 0 ? " with " + how : "")}");
        return found.Select(ip => ip + ":1400").Where(Local).ToList();
    }

    /// <summary>The addresses of this PC on real networks: no VPN, no tunnel.</summary>
    private static List<IPAddress> Adapters()
    {
        string[] vpn = ["nordlynx", "wireguard", "openvpn", "tap-", "tunnel", "vpn", "wintun"];
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.SupportsMulticast
                && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
                && !vpn.Any(v => n.Description.Contains(v, StringComparison.OrdinalIgnoreCase) || n.Name.Contains(v, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList();
    }

    private static async Task<List<string>> Ask(IPAddress from, string to, int port, byte[] question, string expect)
    {
        var found = new List<string>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(from, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, from.GetAddressBytes());
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 2);
            var target = new IPEndPoint(IPAddress.Parse(to), port);
            await udp.SendAsync(question, target);
            await udp.SendAsync(question, target);
            using var cancel = new CancellationTokenSource(1800);
            while (true)
            {
                var r = await udp.ReceiveAsync(cancel.Token);
                if (Encoding.Latin1.GetString(r.Buffer).Contains(expect)) found.Add(r.RemoteEndPoint.Address.ToString());
            }
        }
        catch (OperationCanceledException) { }
        catch (SocketException e) { Log.Write($"search on {from}: {e.Message}"); }
        return found;
    }
}
