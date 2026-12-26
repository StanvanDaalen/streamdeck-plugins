using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// More streaming services to put in the app row and to continue series on. They are known by their address only (a tab or
/// a title that merely mentions "Peacock" or "Plex" is no reason to think so), and their logo is the site's own icon.
/// The Chrome extension's manifest.json and the list in watch.html name the same sites.
/// </summary>
internal static class MoreServices
{
    /// <summary>Host: the site itself, also with something in front. Start: its first page, without https://.</summary>
    internal sealed record Site(string Id, string Name, string? Color, string Host, string Start, params string[] Titles);

    internal static readonly Site[] All =
    {
        new("amcplus", "AMC+", null, "amcplus.com", "www.amcplus.com", "AMC+"),
        new("arte", "ARTE", "#FA481C", "arte.tv", "www.arte.tv"),
        new("britbox", "BritBox", "#0F6FFF", "britbox.com", "www.britbox.com", "BritBox"),
        new("canalplus", "CANAL+", null, "canalplus.com", "www.canalplus.com", "CANAL+"),
        new("channel4", "Channel 4", "#AAFF89", "channel4.com", "www.channel4.com", "Channel 4"),
        new("crunchyroll", "Crunchyroll", "#F47521", "crunchyroll.com", "www.crunchyroll.com", "Crunchyroll"),
        new("curiosity", "CuriosityStream", "#FFB300", "curiositystream.com", "curiositystream.com", "CuriosityStream", "Curiosity Stream"),
        new("discoveryplus", "Discovery+", "#2175D9", "discoveryplus.com", "www.discoveryplus.com", "discovery+", "Discovery Plus"),
        new("hayu", "Hayu", "#FF2E63", "hayu.com", "www.hayu.com", "hayu"),
        new("hulu", "Hulu", "#1CE783", "hulu.com", "www.hulu.com", "Hulu"),
        new("joyn", "Joyn", "#7A5CFF", "joyn.de", "www.joyn.de", "Joyn"),
        new("kijk", "KIJK", "#FF4F00", "kijk.nl", "www.kijk.nl", "KIJK"),
        new("mubi", "MUBI", "#1F5BFF", "mubi.com", "mubi.com", "MUBI"),
        new("nlziet", "NLZIET", "#FF6A13", "nlziet.nl", "www.nlziet.nl", "NLZIET"),
        new("now", "NOW", "#00B3A4", "nowtv.com", "www.nowtv.com"),
        new("npo", "NPO Start", "#FF6D00", "npo.nl", "npo.nl/start", "NPO Start"),
        new("pathethuis", "Pathé Thuis", "#FFC426", "pathe-thuis.nl", "www.pathe-thuis.nl", "Pathé Thuis"),
        new("peacock", "Peacock", "#FCCC12", "peacocktv.com", "www.peacocktv.com", "Peacock"),
        new("plex", "Plex", "#E5A00D", "plex.tv", "app.plex.tv", "Plex"),
        new("plutotv", "Pluto TV", "#FFF200", "pluto.tv", "pluto.tv", "Pluto TV"),
        new("rakuten", "Rakuten TV", "#BF0000", "rakuten.tv", "www.rakuten.tv", "Rakuten TV"),
        new("rtlplus", "RTL+", "#FF3D7F", "plus.rtl.de", "plus.rtl.de", "RTL+"),
        new("shudder", "Shudder", "#D0021B", "shudder.com", "www.shudder.com", "Shudder"),
        new("starz", "STARZ", "#1FB6A6", "starz.com", "www.starz.com", "STARZ"),
        new("streamz", "Streamz", "#FF3C8E", "streamz.be", "www.streamz.be", "Streamz"),
        new("tubi", "Tubi", "#7408FF", "tubitv.com", "tubitv.com", "Tubi"),
        new("vtmgo", "VTM GO", "#E50043", "vtmgo.be", "www.vtmgo.be", "VTM GO"),
    };

    /// <summary>Only a tile: live channels, or a site that is more than its player.</summary>
    internal static readonly AppTile[] TilesOnly =
    {
        new("iplayer", "BBC iPlayer", "#FF4C98", "https://www.bbc.co.uk/iplayer"), new("itvx", "ITVX", "#DEEB52", "https://www.itv.com"),
        new("vrtmax", "VRT MAX", "#FF4632", "https://www.vrt.be/vrtmax/"), new("dazn", "DAZN", "#F8FF13", "https://www.dazn.com"),
        new("kick", "Kick", "#53FC18", "https://kick.com"), new("fubo", "Fubo", "#FA4616", "https://www.fubo.tv"), new("sling", "Sling TV", "#0A7CFF", "https://www.sling.com"),
    };

    internal static IEnumerable<StreamingService> Services => All.Select(s => new StreamingService(s.Id, s.Name, s.Color, s.Titles, Array.Empty<string>(), true));

    internal static string? Find(string host) =>
        All.FirstOrDefault(s => host == s.Host || host.EndsWith("." + s.Host, StringComparison.Ordinal))?.Id;

    internal static string? Start(string id) => All.FirstOrDefault(s => s.Id == id)?.Start;

    // These play trailers on their other pages.
    internal static readonly Dictionary<string, Regex> Players = new()
    {
        ["hulu"] = new("^/watch/"), ["crunchyroll"] = new(@"/watch/"), ["peacock"] = new("^/watch/playback/"),
    };
}
