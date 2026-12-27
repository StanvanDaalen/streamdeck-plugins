using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>A video service an App Volume dial can recognise, with its colour and small black-and-white logo.</summary>
public sealed record StreamingService(string Id, string Name, string? Color, string[] TitleNames, string[] Processes, bool ByAddress = false)
{
    /// <summary>F1 TV, MotoGP and WEC: race and session instead of episode and series, with the country's flag.</summary>
    public bool Motorsport => Id is "f1tv" or "motogp" or "wec";

    public string Badge => ByAddress ? "images/media/badge-web.svg" : $"images/media/badge-{Id}.svg";

    /// <summary>
    /// Services without live TV here (Disney+, Apple TV, Paramount+, Videoland, SkyShowtime): their player's endless
    /// video length (Disney+ plays every film as one) means no timeline, and an advert that stops the episode's time
    /// while it "plays" (Paramount+) never makes it live.
    /// </summary>
    public bool NeverLive => Id is "disney" or "appletv" or "paramount" or "videoland" or "skyshowtime";

    /// <summary>
    /// Mostly on demand, with now and then a live event (Netflix, HBO Max): live only from a timeline that grows or has
    /// no end, never from time left that stands still while it plays, which is what an advert does.
    /// </summary>
    public bool MostlyOnDemand => Id is "netflix" or "hbomax";

    /// <summary>
    /// YouTube and TikTok: a video and its channel or maker, never an episode, a series or a match, so their text is
    /// shown as it comes and no episode picture or score is looked up.
    /// </summary>
    public bool VideoSite => Id is "youtube" or "tiktok";
}

/// <summary>
/// Works out which video service an app is playing, and turns what the service reports into
/// "episode on top, series below", like YouTube's video and channel.
/// </summary>
public static class StreamingServices
{
    // TitleNames: how the service names itself in the tab title or the media info (longest first where they overlap).
    // Processes: the service's own Windows app, for when the dial is set to that app instead of a browser.
    // Apple TV has no colour of its own (it is black and white), so it keeps the standard white.
    public static readonly StreamingService[] All =
    [
        new("youtube", "YouTube", "#FF0033", new[] { "YouTube" }, Array.Empty<string>()),
        new("tiktok", "TikTok", "#FE2C55", new[] { "TikTok" }, new[] { "tiktok" }),
        new("netflix", "Netflix", "#E50914", new[] { "Netflix" }, new[] { "netflix" }),
        new("hbomax", "HBO Max", "#2F5BFF", new[] { "HBO Max", "Max" }, new[] { "hbomax", "max" }),
        new("paramount", "Paramount+", "#0064FF", new[] { "Paramount+", "Paramount Plus" }, new[] { "paramountplus", "paramount" }),
        new("viaplay", "Viaplay", "#FF2A63", new[] { "Viaplay" }, new[] { "viaplay" }),
        new("videoland", "Videoland", "#E4002B", new[] { "Videoland" }, new[] { "videoland" }),
        new("skyshowtime", "SkyShowtime", "#8A4DFF", new[] { "SkyShowtime" }, new[] { "skyshowtime" }),
        new("f1tv", "F1 TV", "#E10600", new[] { "F1 TV", "F1TV" }, new[] { "f1tv" }),
        new("motogp", "MotoGP", "#C80502", new[] { "MotoGP VideoPass", "MotoGP™ VideoPass", "MotoGP™", "MotoGP" }, new[] { "motogp" }),
        new("wec", "WEC", "#00A3E0", new[] { "FIA WEC TV", "WEC TV", "FIA WEC", "WEC" }, new[] { "wec" }),
        new("disney", "Disney+", "#1F80E0", new[] { "Disney+", "Disney Plus" }, new[] { "disneyplus", "disney" }),
        new("appletv", "Apple TV", null, new[] { "Apple TV+", "Apple TV" }, new[] { "appletv" }),
        new("prime", "Prime Video", "#1A98FF", new[] { "Prime Video", "Amazon Prime Video" }, new[] { "primevideo", "amazonprimevideo" }),
        // Dutch TV and sport: football matches get both clubs' badges (Matches).
        new("ziggo", "Ziggo GO", "#FF5F00", new[] { "Ziggo GO", "Ziggo Sport", "Ziggo" }, new[] { "ziggogo" }),
        new("espn", "ESPN", "#EC1C24", new[] { "ESPN Watch", "ESPN" }, new[] { "espn" }),
        new("kpn", "KPN TV", "#00C300", new[] { "KPN TV", "KPN iTV", "KPN" }, new[] { "kpntv" }),
        new("odido", "Odido TV", null, new[] { "Odido TV", "Odido" }, new[] { "odidotv" }),
        .. MoreServices.Services,
    ];

    public static readonly StreamingService YouTube = All[0];

    // The services' web addresses, for tabs whose title does not name the service (Prime Video: "Chelsea v Liverpool kijken").
    private static readonly (Regex Host, string Id)[] Hosts =
    {
        (new(@"(^|\.)youtube\.com|(^|\.)youtu\.be"), "youtube"), (new(@"(^|\.)tiktok\.com"), "tiktok"), (new(@"(^|\.)netflix\.com"), "netflix"),
        (new(@"(^|\.)(hbomax|max)\.com"), "hbomax"), (new(@"(^|\.)paramountplus\.com"), "paramount"),
        (new(@"(^|\.)viaplay\.\w+"), "viaplay"), (new(@"(^|\.)videoland\.com"), "videoland"),
        (new(@"(^|\.)skyshowtime\.com"), "skyshowtime"), (new(@"(^|\.)disneyplus\.com"), "disney"),
        (new(@"^tv\.apple\.com"), "appletv"), (new(@"(^|\.)primevideo\.com|(^|\.)amazon\.(com|nl|de|co\.uk)"), "prime"),
        (new(@"(^|\.)ziggogo\.tv"), "ziggo"), (new(@"(^|\.)espn\.(nl|com)"), "espn"),
        (new(@"(^|\.)kpn\.com"), "kpn"), (new(@"(^|\.)odido\.nl"), "odido"),
        (new(@"^f1tv\.formula1\.com"), "f1tv"), (new(@"(^|\.)motogp\.com"), "motogp"), (new(@"(^|\.)fiawec\.(tv|com)"), "wec"),
    };

    /// <summary>The service of a web address (the browser's address bar), or null.</summary>
    public static StreamingService? ForUrl(string url)
    {
        var host = Regex.Match(url, @"^(?:\w+://)?(?<h>[^/:?#\s]+)").Groups["h"].Value.ToLowerInvariant();
        if (host.Length == 0) return null;
        var id = Hosts.FirstOrDefault(h => h.Host.IsMatch(host)).Id ?? MoreServices.Find(host);
        return id == null ? null : All.FirstOrDefault(s => s.Id == id);
    }

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "firefox", "brave", "opera", "vivaldi" };

    public static bool IsBrowser(string app) => Browsers.Contains(app);

    /// <summary>The service whose own app this is, or null.</summary>
    public static StreamingService? ForProcess(string app) =>
        All.FirstOrDefault(s => s.Processes.Any(p => p.Equals(app, StringComparison.OrdinalIgnoreCase)));

    // A service name as a separate word, so "Max" never matches "Maximum".
    private static bool Names(string text, string name) =>
        Regex.IsMatch(text, $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(name)}(?![\p{{L}}\p{{N}}])", RegexOptions.IgnoreCase);

    private static StreamingService? InText(string text) =>
        text.Length == 0 ? null : All.FirstOrDefault(s => !s.ByAddress && s.TitleNames.Any(n => Names(text, n)));

    /// <summary>
    /// Which service the app is playing. A browser is matched on its window titles (the active tab), preferring the
    /// window that shows what is playing; without a match it stays YouTube, which is what browsers mostly play.
    /// </summary>
    public static StreamingService? Detect(string app, MediaInfo m, string? playingTab = null)
    {
        if (ForProcess(app) is { } own) return own;
        if (!IsBrowser(app)) return null;
        var titles = WindowControl.WindowTitles(app);
        var playing = titles.FirstOrDefault(t => m.Title.Length > 3 && t.Contains(m.Title, StringComparison.OrdinalIgnoreCase));
        // 1. The window showing what plays. 2. The tab that plays it, also when another tab of its window is in front
        // (so F1 TV in front does not make a paused Paramount+ episode look like F1). 3. A title that signs with the
        // service ("… - Paramount+", "Netflix: …"). 4. Any window's tab. 5. The service named anywhere in the text,
        // last so an episode called "Max" is not HBO Max.
        // Tabs that do not name their service (Prime Video) are known by their address: the page that shows what
        // plays, else any page in front on a known service other than YouTube.
        var pages = BrowserTabs.ActivePages(app);
        StreamingService? byUrl = null;
        if (playing != null && pages.FirstOrDefault(p => p.Title == playing) is { } shown) byUrl = ForUrl(shown.Url);
        var anyUrl = pages.Select(p => ForUrl(p.Url)).FirstOrDefault(s => s is { ByAddress: false } && s != YouTube);
        return (playing != null ? InText(playing) : null)
            ?? (playingTab != null ? InText(playingTab) : null)
            ?? byUrl
            // The Chrome extension names TikTok here. A TV guide's channel ("guide:ESPN 1|18:45" on Ziggo GO) is the
            // channel, not the service, so it never counts.
            ?? (m.Album is { Length: > 0 } album && !album.StartsWith("guide:", StringComparison.Ordinal) ? InText(album) : null)
            ?? Signed(m.Title) ?? Signed(m.Artist)
            // A page that is on a service says more than a window that only mentions one: "KPN BV 151756484 |
            // Whitevision" is an invoice in another window, not KPN TV.
            ?? anyUrl
            ?? titles.Select(InText).FirstOrDefault(s => s != null && s != YouTube)
            ?? InText(m.Artist) ?? InText(m.Title)
            ?? YouTube;
    }

    // " - Google Chrome", " - Microsoft Edge", " — Mozilla Firefox" at the end of a browser window's title.
    private static readonly Regex BrowserName = new(@"\s+[-–—]\s+(?:Google Chrome|Microsoft​?\s?Edge|Mozilla Firefox|Brave|Opera|Vivaldi)\s*$", RegexOptions.IgnoreCase);

    // Per browser: the reported title and the fuller tab title found for it, so it stays while another tab is in front.
    private static readonly Dictionary<string, (string Reported, string Tab)> Tabs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Some sites (Paramount+) tell Windows only the series ("FBI"), while their tab says it all:
    /// "Watch FBI Season 5 Episode 1: Hero's Journey - Paramount+". Then the tab's title is used instead,
    /// but only when it names a season or episode, so a film or a site's own good report is left alone.
    /// </summary>
    public static MediaInfo FromTab(string app, MediaInfo m, StreamingService s, string? playingTab = null)
    {
        if (!IsBrowser(app) || s.VideoSite || s.Motorsport || m.Artist.Length > 0) return m;
        var reported = m.Title.Trim();
        if (reported.Length < 2 || Regex.IsMatch(reported, Code, RegexOptions.IgnoreCase)) return m;
        var tab = WindowControl.WindowTitles(app).Append(playingTab ?? "")
            .Select(t => BrowserName.Replace(t, "").Trim())
            .FirstOrDefault(t => t.Length > reported.Length && t.Contains(reported, StringComparison.OrdinalIgnoreCase)
                                 && Regex.IsMatch(t, Code, RegexOptions.IgnoreCase));
        lock (Tabs)
        {
            if (tab != null) Tabs[app] = (reported, tab);
            else if (Tabs.TryGetValue(app, out var known) && known.Reported == reported) tab = known.Tab;
        }
        return tab != null ? m with { Title = tab } : m;
    }

    /// <summary>The same by the title of its own page, for Continue Watching.</summary>
    public static MediaInfo FromPage(MediaInfo m, string page) =>
        m.Artist.Length == 0 && m.Title.Trim() is { Length: > 1 } reported && !Regex.IsMatch(reported, Code, RegexOptions.IgnoreCase)
            && page.Length > reported.Length && page.Contains(reported, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(page, Code, RegexOptions.IgnoreCase)
            ? m with { Title = page.Trim() } : m;

    // The service's name as the title's first or last part: "… - Paramount+", "… | Netflix", "Disney+ | …".
    private static StreamingService? Signed(string text) =>
        text.Length == 0 ? null : All.FirstOrDefault(s => s.TitleNames.Any(n =>
            Regex.IsMatch(text, $@"(?:[|\-–—:·•]|\bon\b)\s*{Regex.Escape(n)}(?:\.\w+)?\s*$|^{Regex.Escape(n)}\s*[|\-–—:·•]", RegexOptions.IgnoreCase)));

    // "S1:E3", "S1 E3", "Season 1 Episode 8", "Seizoen 1 Aflevering 2", "S3: Afl. 6" (Disney+), "Episode 3", "Ep. 3".
    private const string Code = @"\b(?:S(?:eason|eizoen)?\s*(?<s>\d+)\s*[:,.]?\s*(?:E|Ep\.?|Episode|Aflevering|Afl\.?)\s*(?<e>\d+)|(?:Episode|Aflevering|Afl\.|Ep\.?)\s*(?<e>\d+))\b";

    // Series, then the code (with or without a separator), then the episode's own name.
    private static readonly Regex Episode = new($@"^(?<series>.+?)(?:\s*[:\-–|,]\s*|\s+){Code}\s*(?:[:\-–|.]\s*)?(?<episode>.*)$", RegexOptions.IgnoreCase);
    // Only a code in front of the episode's name, when the series comes separately.
    private static readonly Regex Leading = new($@"^{Code}\s*(?:[:\-–|.]\s*)?(?<episode>.*)$", RegexOptions.IgnoreCase);

    private static readonly HashSet<string> Menu = [.. "audio audiospoor audiosporen audiotrack audiotracks audiodescription audiodescriptie audiodeskription tonspur tonspuren subtitle subtitles subtitling caption captions cc ondertitel ondertitels ondertiteling dovenondertiteling untertitel untertitelung sous titres subtitulos legendas legenda sottotitoli undertexter undertekster undertekst tekstitys tekstitykset titulky napisy feliratok felirat subtitrare subtitrari titlovi podnapisi altyazi altyazilar субтитри субтитры υποτιτλοι".Split(' ')];
    private static readonly HashSet<string> MenuChoice = [.. "taal talen language languages sprache sprachen langue langues idioma idiomas lingua lingue sprak sprog instellingen instelling settings setting einstellungen parametres ajustes impostazioni opties options uit aan off on aus an ein desactive desactives active actives desactivado desactivados activado activados desativado desativadas no non si geen none aucun aucune keine kein ninguno nessuno brak zadne av pa til fra pois wylaczone vypnuto ki be auto automatisch automatic default standaard standard selecteren selectie kies select choose and en und et y e i og och ja a de la for voor original origineel originele originalversion vo vf vost sdh ad hi stereo surround dolby digital atmos forced full tekst text track tracks spoor sporen spur beschrijving description descriptie gesproken spoken hearing impaired slechthorenden doven slechtzienden".Split(' ')];
    private static readonly Lazy<HashSet<string>> LanguageNames = new(() => System.Globalization.CultureInfo.GetCultures(System.Globalization.CultureTypes.NeutralCultures)
        .SelectMany(c => PlainWords(c.EnglishName).Concat(PlainWords(c.NativeName))).Concat(PlainWords("Nederlands Engels Duits Frans Spaans Italiaans Portugees Zweeds Deens Noors Fins Pools Turks Oekraïens")).ToHashSet());

    private static string[] PlainWords(string text) =>
        Regex.Split(Regex.Replace(Regex.Replace(text, @"(\p{Ll})(?=\p{Lu})", "$1 ").Normalize(System.Text.NormalizationForm.FormD), @"\p{M}", "").ToLowerInvariant().Replace('ł', 'l'), @"[^\p{L}]+").Where(w => w.Length > 0).ToArray();

    /// <summary>The text of a player's menu ("OndertitelingUit", "Audio Nederlands"), not of a video: every word in it belongs to such a menu. In step with menuText in nowplaying.js.</summary>
    internal static bool MenuText(string text)
    {
        if (text.Length is 0 or > 140) return false;
        var words = PlainWords(text);
        return words.Any(Menu.Contains) && words.Length <= 12 && words.All(w => Menu.Contains(w) || MenuChoice.Contains(w) || LanguageNames.Value.Contains(w));
    }

    /// <summary>
    /// The episode on top and the series below. The service's own name and "Watch" are removed from both, and a title
    /// like "Series Season 1 Episode 8: Episode" is split in two; the season and episode numbers are kept for the
    /// episode picture. Returns the media unchanged for YouTube and TikTok.
    /// </summary>
    public static MediaInfo Tidy(MediaInfo m, StreamingService s)
    {
        if (s.VideoSite) return m;
        if (s.Motorsport) return Race(m, s);
        string title = Strip(m.Title, s), artist = Strip(m.Artist, s);
        // The menu for subtitles or audio, which an older extension took for the episode: then only the series.
        if (MenuText(title)) (title, artist) = (MenuText(artist) ? "" : artist, "");
        if (artist.Equals(title, StringComparison.OrdinalIgnoreCase)) artist = "";
        int? season = null, number = null;
        var e = artist.Length == 0 ? Episode.Match(title) : Leading.Match(title);
        if (e.Success)
        {
            if (int.TryParse(e.Groups["s"].Value, out var sn)) season = sn;
            if (int.TryParse(e.Groups["e"].Value, out var en)) number = en;
            var episode = e.Groups["episode"].Value.Trim(' ', '"', '“', '”');
            var code = season != null ? $"S{season}:E{number}" : $"Episode {number}";
            title = episode.Length > 0 ? episode : code;
            if (artist.Length == 0) artist = e.Groups["series"].Value.Trim();
        }
        // Nothing left but the service's name (Netflix shows no episode in its tab): show the service itself.
        if (title.Length == 0) { title = artist.Length > 0 ? artist : s.Name; artist = ""; }
        return m with { Title = title, Artist = artist, Season = season, Episode = number };
    }

    /// <summary>F1 TV also streams Formula 2 and 3: "f2" or "f3" for those (own colour and logo), otherwise null.</summary>
    public static string? Series(StreamingService s, MediaInfo m)
    {
        if (s.Id != "f1tv" || !SettingsStore.Current.SeriesColors) return null;
        var text = $"{m.RawTitle} {m.Title} {m.Artist}";
        if (Regex.IsMatch(text, @"\b(F2|Formula\s*2|Formule\s*2)\b", RegexOptions.IgnoreCase)) return "f2";
        if (Regex.IsMatch(text, @"\b(F3|Formula\s*3|Formule\s*3)\b", RegexOptions.IgnoreCase)) return "f3";
        return null;
    }

    /// <summary>F2 blue and F3 orange, from their logos; null for anything else.</summary>
    public static string? SeriesColor(StreamingService s, MediaInfo m) => Series(s, m) switch
    {
        "f2" => "#0098D8",
        "f3" => "#E05000",
        _ => null,
    };

    // Sessions, most specific first: "Sprint Qualifying" before "Sprint" and "Qualifying", "Race" last.
    // Also the Dutch names F1 TV uses in Dutch ("Vrije training 3", "Kwalificatie", "Sprintkwalificatie").
    private static readonly (Regex Pattern, string Name)[] Sessions =
    {
        (new(@"sprint\s*(qualifying|shootout|kwalificatie)|\bSQ\b", RegexOptions.IgnoreCase), "Sprint Qualifying"),
        (new(@"\bsprint(?:race)?\b", RegexOptions.IgnoreCase), "Sprint"), // Dutch F1 TV: "F2 Sprintrace"
        (new(@"\bhyperpole\b", RegexOptions.IgnoreCase), "Hyperpole"),
        (new(@"\b(pre[\s-]?(race|qualifying|sprint)(\s*show)?|grid\s*walk|build[\s-]?up)\b", RegexOptions.IgnoreCase), "Pre-race"),
        (new(@"\b(post[\s-]?race(\s*show)?|press\s*conference)\b", RegexOptions.IgnoreCase), "Post-race"),
        (new(@"\bhighlights\b", RegexOptions.IgnoreCase), "Highlights"),
        (new(@"\bwarm[\s-]?up\b", RegexOptions.IgnoreCase), "Warm Up"),
        (new(@"\b(qualifying|quali|kwalificatie|Q[12])\b", RegexOptions.IgnoreCase), "Qualifying"),
        (new(@"\b(?:free\s*)?practice\s*(?<n>\d)|\bvrije\s*training\s*(?<n>\d)|\bFP\s*(?<n>\d)\b|\b(?:practice|vrije\s*training)\b", RegexOptions.IgnoreCase), "Practice"),
        (new(@"\b(race|feature\s*race|hoofdrace|featurerace)\b", RegexOptions.IgnoreCase), "Race"),
    };

    // "Spanish Grand Prix", "6 Hours of Spa-Francorchamps", "24 Hours of Le Mans", "Qatar 1812 km", "Lone Star Le Mans".
    private static readonly Regex Event = new(
        @"(?<name>(?:[\p{Lu}][\p{L}'’.&-]*\s+){1,3}?)(?:Grand\s*Prix|GP)\b|(?<full>\d+\s*Hours\s+of\s+[\p{L}][\p{L}'’.-]*(?:\s+[\p{Lu}][\p{L}'’.-]*)*)|(?<full>[\p{Lu}][\p{L}]*\s*\d{3,4}\s*km)\b|(?<full>Lone Star Le Mans)",
        RegexOptions.IgnoreCase);

    // Words in the event name -> the weekend's country (ISO code), for its flag. F1, MotoGP and WEC venues.
    private static readonly (string Word, string Code)[] Countries =
    {
        ("Emilia", "it"), ("Romagna", "it"), ("Imola", "it"), ("Italian", "it"), ("Italy", "it"), ("Monza", "it"), ("Mugello", "it"), ("San Marino", "sm"),
        ("Abu Dhabi", "ae"), ("Saudi", "sa"), ("Bahrain", "bh"), ("Qatar", "qa"), ("Lusail", "qa"),
        ("Australian", "au"), ("Australia", "au"), ("Japanese", "jp"), ("Japan", "jp"), ("Fuji", "jp"), ("Motegi", "jp"), ("Chinese", "cn"), ("China", "cn"),
        ("Miami", "us"), ("Las Vegas", "us"), ("United States", "us"), ("Americas", "us"), ("Lone Star", "us"), ("Austin", "us"), ("COTA", "us"), ("Sebring", "us"),
        ("Monaco", "mc"), ("Canadian", "ca"), ("Canada", "ca"),
        ("Spanish", "es"), ("Spain", "es"), ("España", "es"), ("Espana", "es"), ("Aragón", "es"), ("Valenciana", "es"),
        ("Italia", "it"), ("Deutschland", "de"), ("Österreich", "at"), ("Barcelona", "es"), ("Catalan", "es"), ("Catalunya", "es"), ("Madrid", "es"), ("Aragon", "es"), ("Valencia", "es"), ("Jerez", "es"),
        ("Austrian", "at"), ("Austria", "at"), ("British", "gb"), ("Silverstone", "gb"), ("Great Britain", "gb"),
        ("Hungarian", "hu"), ("Hungary", "hu"), ("Balaton", "hu"), ("Belgian", "be"), ("Belgium", "be"), ("Spa", "be"),
        ("Dutch", "nl"), ("Netherlands", "nl"), ("Assen", "nl"), ("Zandvoort", "nl"),
        ("Azerbaijan", "az"), ("Baku", "az"), ("Singapore", "sg"), ("Mexico", "mx"), ("Mexican", "mx"),
        ("São Paulo", "br"), ("Sao Paulo", "br"), ("Brazilian", "br"), ("Brazil", "br"), ("Interlagos", "br"),
        ("Le Mans", "fr"), ("French", "fr"), ("France", "fr"), ("Portuguese", "pt"), ("Portugal", "pt"), ("Portimão", "pt"), ("Portimao", "pt"),
        ("German", "de"), ("Germany", "de"), ("Sachsenring", "de"), ("Czech", "cz"), ("Brno", "cz"),
        ("Thai", "th"), ("Thailand", "th"), ("Argentine", "ar"), ("Argentina", "ar"), ("Indonesian", "id"), ("Indonesia", "id"), ("Mandalika", "id"),
        ("Malaysian", "my"), ("Malaysia", "my"), ("Sepang", "my"), ("Kazakhstan", "kz"), ("Indian", "in"), ("India", "in"), ("Turkish", "tr"), ("Turkey", "tr"),
    };

    private static readonly Dictionary<string, string> Demonyms = new()
    {
        ["es"] = "Spanish", ["it"] = "Italian", ["sm"] = "San Marino", ["pt"] = "Portuguese", ["fr"] = "French", ["de"] = "German",
        ["at"] = "Austrian", ["cz"] = "Czech", ["nl"] = "Dutch", ["gb"] = "British", ["jp"] = "Japanese", ["au"] = "Australian",
        ["my"] = "Malaysian", ["th"] = "Thai", ["id"] = "Indonesian", ["ar"] = "Argentine", ["qa"] = "Qatar", ["hu"] = "Hungarian",
        ["mx"] = "Mexico City", ["br"] = "Brazilian", ["be"] = "Belgian", ["ca"] = "Canadian", ["mc"] = "Monaco", ["cn"] = "Chinese",
    };

    // Regions with their own weekend in a country that has several (MotoGP in Spain and Italy).
    private static readonly (string Word, string Name)[] Regions =
    {
        ("Valencian", "Valencia"), ("Valenciana", "Valencia"), ("Catalunya", "Catalan"), ("Aragón", "Aragon"), ("Aragon", "Aragon"),
        ("Jerez", "Spanish"), ("Emilia", "Emilia Romagna"), ("San Marino", "San Marino"), ("Americas", "Americas"), ("Mugello", "Italian"),
    };

    private static string? CountryOf(string text) =>
        Countries.FirstOrDefault(c => Regex.IsMatch(text, $@"(?<!\p{{L}}){Regex.Escape(c.Word)}(?!\p{{L}})", RegexOptions.IgnoreCase)).Code;

    /// <summary>Motorsport: the event on top (e.g. "Spanish GP"), the session below (Practice 1, Qualifying, Race, …).</summary>
    private static MediaInfo Race(MediaInfo m, StreamingService s)
    {
        var text = $"{Strip(m.Title, s)} - {Strip(m.Artist, s)}".Trim(' ', '-');
        // Dutch titles put GP first: "GP Qatar 2026", "GP van Abu Dhabi" -> "Qatar GP 2026", "Abu Dhabi GP".
        text = Regex.Replace(text, @"(^|[-|:–]\s*)GP\s+(?:van\s+|de\s+|of\s+)?(?<place>\p{Lu}[\p{L}'’.-]*(?:\s+\p{Lu}[\p{L}'’.-]*)?)",
            g => $"{g.Groups[1].Value}{g.Groups["place"].Value} GP");
        // Sponsor and series names in official event names only make it longer ("FORMULA 1 ARAMCO GRAN PREMIO …").
        text = Regex.Replace(text, @"\b(FORMULA\s*1|F1|MotoGP™?|FIA\s*WEC|WEC|FIA)\b", " ", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"\s{2,}", " ").Trim();

        string session = "";
        foreach (var (pattern, name) in Sessions)
            if (pattern.Match(text) is { Success: true } sm)
            {
                session = name == "Practice" && sm.Groups["n"].Success ? $"Practice {sm.Groups["n"].Value}" : name;
                break;
            }

        // Moto2 and Moto3 keep their class with the session ("Moto3 Race"). F2 and F3 do not: their own logo and
        // colour already say it, so the session is just "Sprint", like F1.
        if (session.Length > 0 && Regex.Match(text, @"\bMoto[23]\b", RegexOptions.IgnoreCase) is { Success: true } cls)
            session = cls.Value.Replace("moto", "Moto").Replace("MOTO", "Moto") + " " + session;

        string evt = "";
        if (Event.Match(text) is { Success: true } em)
            evt = em.Groups["full"].Success ? em.Groups["full"].Value.Trim() : $"{em.Groups["name"].Value.Trim()} GP";
        if (evt.Length == 0)
        {
            // No known event name: the first part of the title that is not only the session.
            evt = text.Split(new[] { " - ", " | ", " – ", ": " }, StringSplitOptions.RemoveEmptyEntries)
                      .Select(p => p.Trim()).FirstOrDefault(p => !Sessions.Any(x => x.Pattern.IsMatch(p)) || p.Length > 25) ?? "";
        }
        evt = Regex.Replace(evt, @"\s+\d{4}$", "").Trim();
        var country = CountryOf(text);
        // Official names ("Gran Premio Red Bull de España", "Grand Prix of the Americas") become the short English one.
        if (Regex.Match(evt, @"\b(Gran\s+Premio|Grand\s+Prix|Großer\s+Preis|Grande\s+Prémio)\b(?<rest>.*)$", RegexOptions.IgnoreCase) is { Success: true } official)
        {
            var region = Regions.FirstOrDefault(r => official.Value.Contains(r.Word, StringComparison.OrdinalIgnoreCase)).Name;
            if (region != null) evt = $"{region} GP";
            else if (Regex.Match(official.Groups["rest"].Value, @"^\s*(?:of|van)\s+(?:the\s+|de\s+)?(?<place>[\p{L}\s]+)$", RegexOptions.IgnoreCase) is { Success: true } of)
                evt = $"{of.Groups["place"].Value.Trim()} GP";
            else if (country != null && Demonyms.TryGetValue(country, out var demonym))
                evt = $"{demonym} GP";
        }
        if (evt.Length > 0 && evt == evt.ToUpperInvariant())
            evt = Regex.Replace(System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(evt.ToLowerInvariant()), @"\bGp\b", "GP");
        if (evt.Length == 0) evt = session.Length > 0 ? session : s.Name;
        if (evt == session) session = "";
        return m with { Title = evt, Artist = session, Country = country };
    }

    /// <summary>A tab title without the count of new messages some sites put in front: "(3) Disney+" -> "Disney+".</summary>
    public static string WithoutCount(string text) => Regex.Replace(text.Trim(), @"^\(\d{1,3}\+?\)\s*", "");

    private static string Strip(string text, StreamingService s)
    {
        text = WithoutCount(text);
        foreach (var n in s.TitleNames)
        {
            var name = Regex.Escape(n);
            // "… | Netflix", "… - Disney+", "Netflix: …", "… on Prime Video", and a bare "netflix.com".
            text = Regex.Replace(text, $@"\s*(?:[|\-–—:·•]|\bon\b|\bop\b)\s*{name}(?:\.\w+)?\s*$", "", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, $@"^{name}(?:\.\w+)?\s*[|\-–—:·•]\s*", "", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(text, $@"^(?:www\.)?{name.Replace(@"\ ", "")}(?:\.\w+)*$", RegexOptions.IgnoreCase)
                || text.Equals(n, StringComparison.OrdinalIgnoreCase)) text = "";
        }
        text = Regex.Replace(text, @"^(?:Watch|Kijk|Bekijk)\s+", "", RegexOptions.IgnoreCase);
        return text.Trim(' ', '|', '-', '–', ':', '·');
    }
}
