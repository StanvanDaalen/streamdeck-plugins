using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace StanSpotify;

/// <summary>
/// The remote control of a Google TV or Android TV, as in the Google Home app: turns the TV on and opens Spotify on it. The TV
/// shows a code once; after that it knows this PC by a certificate, kept encrypted for this Windows user in tv.dat.
/// </summary>
internal sealed class TvRemote
{
    private static readonly string File_ = Path.Combine(Log.Dir, "tv.dat");
    private static readonly int PairPort = Port("STANSPOTIFY_TEST_TVPAIR", 6467), RemotePort = Port("STANSPOTIFY_TEST_TV", 6466);
    private static int Port(string test, int real) =>
#if TEST
        int.Parse(Environment.GetEnvironmentVariable(test) ?? "1");
#else
        real;
#endif

    /// <summary>A TV this PC may control. Key: the hash of the TV's own certificate, so nothing else can pose as it.</summary>
    private sealed record Tv(string Id, string Name, string Address, string Key);

    private readonly object _lock = new();
    private readonly List<Tv> _tvs = new();
    private X509Certificate2? _own;

    private (SslStream Stream, NearDevice Tv)? _pairing;

    public TvRemote() => Load();

    public bool Knows(string id) { lock (_lock) return _tvs.Any(t => t.Id == id); }

    /// <summary>The TVs this PC may control, also when they are asleep and do not answer.</summary>
    public List<NearDevice> Known { get { lock (_lock) return _tvs.Select(t => new NearDevice(t.Id, t.Name, "TV", t.Address, true)).ToList(); } }

    // ---------- pairing ----------

    /// <summary>Lets the TV show its code.</summary>
    public async Task StartPairing(NearDevice tv)
    {
        CancelPairing();
        var s = await Connect(tv.Address, PairPort, null);
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            async Task Step(byte[] message, int answer)
            {
                await Send(s, Join(Field(1, 2), Field(2, 200), message), stop.Token);
                var r = await Read(s, stop.Token);
                if (Number(r, 2) != 200 || !r.ContainsKey(answer)) throw new IOException($"the TV refused (status {Number(r, 2)})");
            }
            var code = Join(Field(1, 3), Field(2, 6)); // six characters: 0-9 and A-F
            await Step(Field(10, Join(Field(1, "atvremote"), Field(2, "Stream Deck"))), 11);
            await Step(Field(20, Join(Field(1, code), Field(3, 1))), 20);
            await Step(Field(30, Join(Field(1, code), Field(2, 1))), 31);
            lock (_lock) _pairing = (s, tv);
        }
        catch { s.Dispose(); throw; }
    }

    public void CancelPairing() { lock (_lock) { _pairing?.Stream.Dispose(); _pairing = null; } }

    /// <summary>The code from the TV. False: not the right one; the TV then needs a new code.</summary>
    public async Task<bool> FinishPairing(string code)
    {
        (SslStream Stream, NearDevice Tv) p;
        lock (_lock)
        {
            if (_pairing is not { } waiting) return false;
            (p, _pairing) = (waiting, null);
        }
        using var s = p.Stream;
        byte[] typed;
        try { typed = Convert.FromHexString(code.Trim()); } catch (FormatException) { return false; }
        if (typed.Length != 3) return false;
        using var tvCert = new X509Certificate2(s.RemoteCertificate!);
        using RSA own = Own().GetRSAPublicKey()!, theirs = tvCert.GetRSAPublicKey() ?? throw new IOException("the TV has another kind of key");
        RSAParameters a = own.ExportParameters(false), b = theirs.ExportParameters(false);
        var secret = SHA256.HashData(Join(a.Modulus!, a.Exponent!, b.Modulus!, b.Exponent!, typed[1..]));
        if (secret[0] != typed[0]) return false;
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await Send(s, Join(Field(1, 2), Field(2, 200), Field(40, Field(1, secret))), stop.Token);
        var r = await Read(s, stop.Token);
        if (Number(r, 2) != 200 || !r.ContainsKey(41)) return false;
        lock (_lock)
        {
            _tvs.RemoveAll(t => t.Id == p.Tv.Id);
            _tvs.Add(new Tv(p.Tv.Id, p.Tv.Name, p.Tv.Address, tvCert.GetCertHashString(HashAlgorithmName.SHA256)));
            Save();
        }
        return true;
    }

    public void Forget(string id) { lock (_lock) { _tvs.RemoveAll(t => t.Id == id); Save(); } }

    // ---------- control ----------

    /// <summary>Turns the TV on when it is off and opens Spotify on it. False when it did not answer.</summary>
    public async Task<bool> OpenSpotify(string id, string? address = null)
    {
        Tv? tv;
        lock (_lock) tv = _tvs.FirstOrDefault(t => t.Id == id);
        if (tv == null) return false;
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var s = await Connect(address ?? tv.Address, RemotePort, tv.Key);
            if (address != null && address != tv.Address) lock (_lock) { _tvs[_tvs.IndexOf(tv)] = tv with { Address = address }; Save(); }
            bool asked = false;
            while (true)
            {
                var m = await Read(s, stop.Token);
                if (m.ContainsKey(1)) await Send(s, Field(1, Join(Field(1, 622), Field(2, Join(Field(1, "PC"), Field(2, "Stream Deck"), Field(3, 1), Field(4, "1"), Field(5, "atvremote"), Field(6, "1.0.0"))))), stop.Token);
                else if (m.ContainsKey(2)) await Send(s, Field(2, Field(1, 622)), stop.Token);
                else if (m.TryGetValue(8, out var ping)) await Send(s, Field(9, Field(1, Number(Parse(ping), 1))), stop.Token);
                else if (m.TryGetValue(40, out var power) && !asked)
                {
                    if (Number(Parse(power), 1) == 0)
                    {
                        await Send(s, Field(10, Join(Field(1, 26), Field(2, 3))), stop.Token); // the power button
                        Log.Write("tv: turned on");
                        await Task.Delay(4000, stop.Token);
                    }
                    await Send(s, Field(90, Field(1, "spotify://")), stop.Token);
                    asked = true;
                    Log.Write("tv: asked to open Spotify");
                    await Task.Delay(300, stop.Token);
                    return true;
                }
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or AuthenticationException) { Log.Write("tv: " + e.Message); return false; }
    }

    private async Task<SslStream> Connect(string address, int port, string? key)
    {
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(6));
            await tcp.ConnectAsync(address, port, stop.Token);
            var s = new SslStream(tcp.GetStream(), false);
            await s.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = "atvremote",
                ClientCertificates = new X509CertificateCollection { Own() },
                LocalCertificateSelectionCallback = (_, _, _, _, _) => Own(),
                // The TV made its certificate itself: any while pairing (the code proves it is the TV), after that only that one.
                RemoteCertificateValidationCallback = (_, cert, _, _) => cert != null && (key == null || cert.GetCertHashString(HashAlgorithmName.SHA256) == key),
            }, stop.Token);
            return s;
        }
        catch { tcp.Dispose(); throw; }
    }

    // ---------- the TV's messages (protobuf) ----------

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    private static byte[] Var(int n)
    {
        var b = new List<byte>();
        uint v = (uint)n;
        do { b.Add((byte)(v & 127 | (v > 127 ? 128u : 0))); v >>= 7; } while (v > 0);
        return b.ToArray();
    }

    private static byte[] Field(int field, int value) => Join(Var(field << 3), Var(value));
    private static byte[] Field(int field, byte[] value) => Join(Var(field << 3 | 2), Var(value.Length), value);
    private static byte[] Field(int field, string value) => Field(field, Encoding.UTF8.GetBytes(value));

    private static async Task Send(SslStream s, byte[] message, CancellationToken stop) => await s.WriteAsync(Join(Var(message.Length), message), stop);

    private static async Task<Dictionary<int, byte[]>> Read(SslStream s, CancellationToken stop)
    {
        var one = new byte[1];
        int length = 0;
        for (int shift = 0; ; shift += 7)
        {
            if (shift > 21) throw new IOException("the TV sent something unknown");
            await s.ReadExactlyAsync(one, stop);
            length |= (one[0] & 127) << shift;
            if (one[0] < 128) break;
        }
        var b = new byte[length];
        await s.ReadExactlyAsync(b, stop);
        return Parse(b);
    }

    /// <summary>The fields of a message; a number is kept as its bytes.</summary>
    private static Dictionary<int, byte[]> Parse(byte[] b)
    {
        var fields = new Dictionary<int, byte[]>();
        try
        {
            for (int i = 0; i < b.Length;)
            {
                int tag = Next(b, ref i), from = i;
                int length = (tag & 7) switch { 0 => 0, 1 => 8, 2 => Next(b, ref i), 5 => 4, _ => throw new IOException("the TV sent something unknown") };
                if ((tag & 7) == 0) { while (b[i++] > 127) { } fields[tag >> 3] = b[from..i]; continue; }
                fields[tag >> 3] = b[i..(i + length)];
                i += length;
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { throw new IOException("the TV sent half a message"); }
        return fields;
    }

    private static int Next(byte[] b, ref int i)
    {
        long n = 0;
        for (int shift = 0; ; shift += 7) { byte x = b[i++]; if (shift < 35) n |= (long)(x & 127) << shift; if (x < 128) return (int)n; }
    }

    private static int Number(Dictionary<int, byte[]> m, int field) { int i = 0; return m.TryGetValue(field, out var b) && b.Length > 0 ? Next(b, ref i) : 0; }

    // ---------- what is kept ----------

    private X509Certificate2 Own()
    {
        lock (_lock)
        {
            if (_own != null) return _own;
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=atvremote", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(20));
            _own = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null, X509KeyStorageFlags.Exportable); // Windows cannot use a key that was just made
#if TEST
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllText(Path.Combine(Log.Dir, "tv.pem"), _own.ExportCertificatePem());
#endif
            return _own;
        }
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(File_)) return;
            var o = JsonNode.Parse(ProtectedData.Unprotect(File.ReadAllBytes(File_), null, DataProtectionScope.CurrentUser))!;
            _own = X509CertificateLoader.LoadPkcs12(Convert.FromBase64String((string)o["own"]!), null, X509KeyStorageFlags.Exportable);
            foreach (var t in o["tvs"]!.AsArray()) _tvs.Add(new Tv((string)t!["id"]!, (string)t["name"]!, (string)t["address"]!, (string)t["key"]!));
        }
        catch (Exception e) { _tvs.Clear(); Log.Write("tv: could not read: " + e.Message); }
    }

    private void Save()
    {
        try
        {
            var o = new JsonObject
            {
                ["own"] = Convert.ToBase64String(Own().Export(X509ContentType.Pfx)),
                ["tvs"] = new JsonArray(_tvs.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["name"] = t.Name, ["address"] = t.Address, ["key"] = t.Key }).ToArray()),
            };
            Directory.CreateDirectory(Log.Dir);
            File.WriteAllBytes(File_, ProtectedData.Protect(Encoding.UTF8.GetBytes(o.ToJsonString()), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) { Log.Write("tv: could not save: " + e.Message); }
    }
}
