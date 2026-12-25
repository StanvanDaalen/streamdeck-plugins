using System.Collections.Concurrent;
using System.Drawing;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VpnControl;

public sealed record Country(string Code, string Name, int Id);

/// <summary>NordVPN's public list of countries and servers. No login is used or sent here.</summary>
internal static class Nord
{
    private const string Api = "https://api.nordvpn.com/v1/", Proxy = "filters%5Bservers_technologies%5D%5Bidentifier%5D=proxy_ssl";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static string CountryFile => Path.Combine(Store.Dir, "countries.json");

    public static List<Country> Countries { get; private set; } = new();

    public static Country Find(string code) => Countries.FirstOrDefault(c => c.Code == code) ?? new Country(code, code, 0);

    /// <summary>The list kept from last time at once, then the current one.</summary>
    public static async Task LoadCountries()
    {
        try { if (File.Exists(CountryFile)) Countries = JsonSerializer.Deserialize<List<Country>>(File.ReadAllText(CountryFile)) ?? new(); }
        catch (Exception e) { Store.Log("countries: " + e.Message); }
        while (true)
        {
            try
            {
                var list = JsonNode.Parse(await Http.GetStringAsync(Api + "servers/countries?" + Proxy))!.AsArray()
                    .Select(c => new Country((string)c!["code"]!, (string)c["name"]!, (int)c["id"]!)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
                if (list.Count == 0) throw new InvalidDataException("empty list");
                Countries = list;
                Directory.CreateDirectory(Store.Dir);
                File.WriteAllText(CountryFile, JsonSerializer.Serialize(list));
                return;
            }
            catch (Exception e) { Store.Log("countries: " + e.Message); }
            await Task.Delay(TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>The proxy address of a quiet server there; another one than <paramref name="not"/> when there is a choice.</summary>
    public static async Task<string> Server(Country country, string? not)
    {
        if (country.Id == 0) throw new InvalidOperationException("No country list");
        JsonArray found;
        try { found = JsonNode.Parse(await Http.GetStringAsync($"{Api}servers/recommendations?{Proxy}&filters%5Bcountry_id%5D={country.Id}&limit=5"))!.AsArray(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { Store.Log("servers: " + e.Message); throw new InvalidOperationException("No connection"); }
        var hosts = found.SelectMany(s => s!["technologies"]!.AsArray()).Where(t => (string?)t!["identifier"] == "proxy_ssl")
            .SelectMany(t => t!["metadata"]!.AsArray()).Where(m => (string?)m!["name"] == "proxy_hostname").Select(m => (string)m!["value"]!)
            .Where(h => h.EndsWith(".proxy.nordvpn.com", StringComparison.Ordinal)).Distinct().ToList();
        if (hosts.Count > 1) hosts.RemoveAll(h => h == not);
        return hosts.Count > 0 ? hosts[Random.Shared.Next(hosts.Count)] : throw new InvalidOperationException("No server there");
    }

    // ---------- flags ----------

    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> Flags = new();
    public static event Action? FlagLoaded;

    /// <summary>The flag (from flagcdn.com, kept on disk), or null until it has loaded.</summary>
    public static Bitmap? Flag(string code) => LoadFlag(code) is { IsCompletedSuccessfully: true } task ? task.Result : null;

    public static Task<Bitmap?> LoadFlag(string code)
    {
        if (code.Length != 2 || !code.All(char.IsAsciiLetterUpper)) return Task.FromResult<Bitmap?>(null);
        return Flags.GetOrAdd(code, c => Task.Run(async () =>
        {
            try
            {
                var file = Path.Combine(Store.Dir, "flags", c.ToLowerInvariant() + ".png");
                if (!File.Exists(file))
                {
                    var bytes = await Http.GetByteArrayAsync($"https://flagcdn.com/w320/{c.ToLowerInvariant()}.png");
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    await File.WriteAllBytesAsync(file, bytes);
                }
                using var read = new Bitmap(new MemoryStream(await File.ReadAllBytesAsync(file)));
                return new Bitmap(read);
            }
            catch (Exception e)
            {
                Store.Log($"flag {c}: {e.Message}");
                _ = Task.Delay(TimeSpan.FromMinutes(1)).ContinueWith(_ => Flags.TryRemove(c, out var _));
                return null;
            }
            finally { _ = Task.Delay(50).ContinueWith(_ => FlagLoaded?.Invoke()); }
        }));
    }
}
