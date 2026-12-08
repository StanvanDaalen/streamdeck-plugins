namespace GameVolume;

/// <summary>
/// ESPN's public sports data is served on two addresses with the same answers. Some internet connections get
/// "403 Access Denied" on the first (ESPN's Akamai edge blocks their address) while the second works, so a refusal
/// is tried once more on the other address, and the one that answered is used first from then on.
/// </summary>
public static class Espn
{
    private static readonly string[] Hosts = { "site.api.espn.com", "site.web.api.espn.com" };
    private static volatile int _preferred;

    /// <summary>The address the plugin uses now, for the score check.</summary>
    public static string Host => Hosts[_preferred];

    /// <summary>The score check found the first address refused and the second working: use the second at once.</summary>
    public static void UseSecond()
    {
        if (_preferred == 1) return;
        _preferred = 1;
        SettingsStore.Log($"espn: {Hosts[0]} refused in the score check, using {Hosts[1]}");
    }

    /// <summary>GET of a path such as "/apis/site/v2/sports/soccer/all/scoreboard", on the address that works.</summary>
    public static async Task<HttpResponseMessage> GetAsync(HttpClient http, string path)
    {
        int first = _preferred;
        var response = await http.GetAsync("https://" + Hosts[first] + path);
        if (response.StatusCode is not (System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.ServiceUnavailable)) return response;
        int other = 1 - first;
        HttpResponseMessage second;
        try { second = await http.GetAsync("https://" + Hosts[other] + path); }
        catch { return response; }
        if (!second.IsSuccessStatusCode) { second.Dispose(); return response; }
        int refused = (int)response.StatusCode;
        response.Dispose();
        if (_preferred != other)
        {
            _preferred = other;
            SettingsStore.Log($"espn: {Hosts[first]} refused ({refused}), using {Hosts[other]}");
        }
        return second;
    }
}
