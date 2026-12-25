# Streaming services: special handling in Volume & Launcher

The App Volume dial and the App Key show what a browser or app plays from the Windows media session. Many sites
report little there, so two parts help:

- **The plugin** (`VolumeLauncher/src`): `StreamingServices.cs` (which service, tidying titles, race names),
  `Plugin.cs` → `FetchMedia` / `IsLive` / `ToggleFullscreen`, `Matches.cs` (football), `EpisodeArt.cs` (TVmaze
  stills), `Flags.cs` (race flags), `ServiceLogos.cs` (the small white logos), `ChromeExtension.cs` (the extension
  hint).
- **The Chrome extension** "Stream Deck Now Playing" (`VolumeLauncher/sdPlugin/chrome-extension/nowplaying.js`): reads
  title, picture and timeline from the page and hands them to the browser's media session; presses the site's own
  Skip / Next episode / Fullscreen buttons; turns muted race streams on.

Everything below is per site. "Works" was seen on the real Stream Deck; "To test" was built but not yet seen live.

## How a service is recognised

1. The service's own Windows app (process name, e.g. `netflix`, `disneyplus`).
2. In a browser: the tab that plays, its title ("… | Disney+", "Netflix: …"), or its web address (Prime Video names
   no service in its tab). Without a match a browser counts as YouTube.

## Shared behaviour

| What | How | Where |
|---|---|---|
| Episode on top, series below | Titles such as "Watch FBI Season 5 Episode 1: Hero's Journey - Paramount+" and "S3: Afl. 6 …" are split | `StreamingServices.Tidy` |
| Original episode name | TVmaze's name for that season and episode replaces the service's translation (setting *Original episode titles*) | `EpisodeArt.OriginalName`, `Plugin.FetchMedia` |
| Episode still | TVmaze, when the service gives no picture and the title names season and episode | `EpisodeArt` |
| LIVE | An endless length, a length that grows, or a rewind window that moves along. Disney+ and Apple TV never count as live | `Plugin.IsLive`, `StreamingService.NeverLive` |
| Next / previous | The extension presses Skip intro / recap / credits, else Next episode; previous starts the episode over | `nowplaying.js` `next()` / `previous()` |
| Fullscreen | Esc when fullscreen. Browser: Ctrl+Alt+Shift+F → the extension presses the site's fullscreen button (also in shadow DOM), else makes the player box fullscreen; then F as fallback. App: F, then F11 | `WindowControl.ToggleFullscreen`, `nowplaying.js` `toggleFullscreen()` |
| Back to the big player | Clicks "Return / Jump to video" in mini players (Paramount+) | `nowplaying.js` `returnToVideo()` |
| Extension hint | Shown when a browser reported only the service's name in the last 2 minutes **and** the Chrome profile that plays (`Chrome.UserData.Profile10` → `Profile 10`) does not list the extension folder in its preferences | `ChromeExtension.NeedsLoading` |

## Continue Watching

`WatchHistory.cs` keeps what played for 30 seconds: one entry per series, or per film or video. It needs the address of the tab (`url`, extension 1.11.0). On Netflix, Disney+, HBO Max and YouTube only the address of the player counts, as trailers also play on the home page. Of the query only YouTube's `v` is kept. Live, motorsport, TikTok, Ziggo GO, Odido TV, KPN TV and ESPN are left out. YouTube is opened at the time you were (`t=`); the others remember that themselves.

## Per site

### YouTube (`youtube.com`)
- **Works**: title and channel from YouTube itself, red, logo, timeline, live streams (LIVE).
- The extension does not run on YouTube (YouTube reports enough itself, and its own next/previous must stay).
- **Fullscreen**: F (YouTube's own key). **To test**: from the dial with YouTube in a background tab.

### TikTok (`tiktok.com`)
- TikTok tells Windows nothing, so Chrome passes on the tab's title: the collection or feed ("Collectie PC gemaakt
  door …", "For You"), never the video. Without the extension the dial still knows TikTok from the tab's address.
- **Works** (extension 1.6.0): the video that plays (TikTok loads the next one ahead, paused) and the nearest box around
  it that holds no other video: caption from `[data-e2e="video-desc"]` without hashtags (title), maker from the
  `/@name` link in that box (artist, `@name`), its cover picture; album `TikTok` so the plugin knows the service.
  Checked on the For You feed and a video's own page (logged out); a collection's player is assumed to use the same
  boxes. **To test**: a collection while logged in.
- **Next / previous**: TikTok's own arrows (`feed-navigation-next` / `-prev`), else the arrow keys.
- Shown as it comes, like YouTube: no episode split, picture lookup or score.

### Netflix (`netflix.com`)
- **Works**: the extension reads Netflix's own player data (series, episode, `S1:E3`, still); next episode from its
  episode list when no button shows; previous via Netflix's player (a direct time change is refused).
- **Fullscreen** (extension 1.5.2): `[data-uia="control-fullscreen-enter"]`. **To test**.

### Disney+ (`disneyplus.com`)
- Disney+ itself reports "Bones | Disney+" (the page title), no artist, no picture, and its video has an endless
  length (Chrome reports that as live). The player is built from web components with open shadow roots
  (`disney-web-player-ui`, `title-bug`, `progress-bar`, `toggle-fullscreen`, `play-next`, `skip-overlay`), and the
  title bar and timeline only exist while the controls show.
- **Fixed in 3.20.28 / extension 1.5.2** (checked on the page, 2026-12-06): the extension reads `title-bug span`
  ("Bones" + "S3: Afl. 6 Stagiaire in de verbrandingsoven"; a film has one line) and the timeline's
  `.progress-bar__seekable-range` `aria-valuenow` / `aria-valuemax` (episode seconds), keeps the difference with the
  video's own clock, and sets `mediaSession.setPositionState`; Windows then gets the real length (44:22) and position.
  Until the title bar was seen (it needs real mouse use or a pause), the page title gives the series or film. The
  plugin no longer treats Disney+ as live.
- **Seeking** on the dial only works within what the video has loaded (`video.seekable`, about a minute); Disney+
  loads a new part for a bigger jump.
- **Works** (2026-12-06): *Bones* S3 E6 with title, still and timeline; with *Original episode titles* the English name (*Intern in the Incinerator*).
- **Works** (2026-12-06): Fullscreen from the dial, with the window in front, behind another window or minimized.
- **To do**: a picture and the original title for films (Disney+ gives neither; TVmaze only has series).
- **To test**: a film (title, timeline, no LIVE), autoplay of the next episode, the dial's Next (Skip intro /
  Volgende afspelen), the App Key's logo.

### Paramount+ (`paramountplus.com`)
- **Works**: Paramount+ tells Windows only the series ("FBI"); the plugin takes the tab title "Watch FBI Season 5
  Episode 1: Hero's Journey - Paramount+" instead (`FromTab`), the still comes from TVmaze. Next: `.btn-next`;
  the "Jump to video" mini player is clicked away.
- **Fullscreen**: worked with F before; now the extension button first. **To test**.

### HBO Max (`hbomax.com`, `max.com`)
- Overlay `[data-testid="player-ux-asset-title"]` / `…-subtitle`, skip and up-next buttons by `data-testid`.
- HBO Max tells Windows the names in the language of the account, without season and episode, and no picture.
- Extension 1.10.1: finds the video of the address (`/video/watch/<id>`) in the page's React state and takes
  `originalName`, `seasonNumber`, `episodeNumber` and `show.originalName`; the still then comes from TVmaze. Without
  that data HBO Max's own report stays.
- **To test**: a film, next, fullscreen (`player-ux-fullscreen-button`).

### Prime Video (`primevideo.com`, `amazon.*`)
- Recognised by address (its tab names no service). Overlay `.atvwebplayersdk-title-text` / `-subtitle-text`, kept
  for the page when the overlay hides. Football: the match from the tab ("Chelsea v Liverpool kijken").
- **Works**: football matches with badges and score. **To test**: series, fullscreen.

### Viaplay, Videoland, SkyShowtime
- Generic: the extension's known overlays, elements named like a title near the video, schema.org data, `og:title`.
- Viaplay and Videoland: football from the tab title.
- **To test**: titles, timeline, fullscreen on each.

### Apple TV (`tv.apple.com`)
- Generic reading; white (no colour of its own); never live.
- **To test**: everything.

### Ziggo GO (`ziggogo.tv`)
- A Flutter app: the extension turns on its accessibility mode and reads the programme bar ("ESPN 2 UHD, Eredivisie,
  AZ - PSV, …, NU, 20:00 - 21:55"). The channel and start time are passed as `guide:` so a match that runs over is
  still found. Never trusts its own report ("Ziggo GO").
- **Works**: live TV, football with badges and score (1.1.83).

### Odido TV (`odido.nl`), KPN TV (`kpn.com`), ESPN (`espn.nl`, `espn.com`)
- Odido: live TV line "1 NPO 1 | NOS WK-kwalificatie Voetbal" → programme over channel; a programme that names only
  the competition gets the national team's match on now.
- KPN, ESPN: generic reading and football from the tab title.
- **To test**: KPN TV and ESPN titles; fullscreen on all three.

### F1 TV (`f1tv.formula1.com`), MotoGP (`motogp.com`), WEC (`fiawec.tv`, `fiawec.com`)
- Race on top (*Spanish GP*), session below (*Practice 1*, *Qualifying*, *Sprint*, *Race*), the weekend's flag.
  F1 TV: from the page title; MotoGP: from the player's feed name ("…_MotoGP_SPR"); F2 and F3 on F1 TV get their own
  colour and logo. A stream that starts muted is read from its tab, and the extension turns the sound on in the
  first seconds. Live without a timeline counts as live.
- **Racing settings** (Streaming → Racing): Country flag, F2 and F3 colours, Muted streams.
- **Works**: F1 TV, MotoGP. **To test**: WEC, the three Racing settings off, fullscreen on each (Bitmovin /
  Video.js buttons).

## Testing checklist

1. In `chrome://extensions`, **Reload** the extension after a plugin update (check: in the page's DevTools,
   `document.documentElement.dataset.streamDeckNowPlaying` is the new version).
2. Per site: play something, look at the dial and the App Key (title, series, picture, logo, timeline or LIVE),
   then pause, Next, Fullscreen on and off (also with the video in a background tab).
3. Diagnostic without Stream Deck: `VolumeLauncher.exe --now-playing out.txt --count 10` lists what Chrome reports
   (title, artist, position, length, the media session's profile, whether that profile has the extension, the
   service and the tidied text). `--tidy-test out.txt --service disney --titles "a|b"` shows how titles are split.
