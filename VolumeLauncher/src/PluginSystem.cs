using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace GameVolume;

/// <summary>
/// The Windows volume itself: the System Volume dial, the System Key, the Output Device key and the Microphone key.
/// Each extra of the dial and System Key (what plays, switching output, a volume limit, a fixed level, microphone)
/// can be turned on and off per dial or key.
/// </summary>
internal sealed partial class Plugin
{
    private const string SystemAction = "com.stan.gamevolume.system";
    private const string SystemKeyAction = "com.stan.gamevolume.systemkey";
    private const string OutputKeyAction = "com.stan.gamevolume.outputkey";
    private const string MicKeyAction = "com.stan.gamevolume.mickey";

    /// <summary>The app whose media Windows shows now, for System Volume dials and keys that show what plays.</summary>
    private string? _systemApp;

    /// <summary>The output device before the last switch, so an Output Device key for one device can switch back.</summary>
    private string? _previousOutput;

    private static bool IsSystem(Ctx c) => c.Action is SystemAction or SystemKeyAction or OutputKeyAction or MicKeyAction;
    private static bool IsVolumeSystem(Ctx c) => c.Action is SystemAction or SystemKeyAction;
    private static bool IsMediaDial(Ctx c) => c.Action == AppAction || IsVolumeSystem(c);

    /// <summary>The app a media dial shows: its own app, or for the System Volume dial the app Windows shows as playing.</summary>
    private string DialApp(Ctx c) => IsVolumeSystem(c) ? _systemApp ?? "" : Str(c, "app", "");

    /// <summary>An extra of the System Volume dial or key; all are on until turned off.</summary>
    // Defaults (settings version 3): the extras are off, except the microphone on a pressed turn and the device name.
    private static bool Feature(Ctx c, string key) => c.Settings[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : key is "featureMic" or "showAdapter";

    /// <summary>The output device the dial is set to, or null for Windows' default device.</summary>
    private static string? DeviceId(Ctx c) => Str(c, "device", "") is { Length: > 0 } d ? d : null;

    private static int Preset(Ctx c) => int.TryParse(Str(c, "presetLevel", "25"), out var p) ? Math.Clamp(p, 0, 100) : 25;

    private static string GestureDefault(Ctx c, string gesture) => (c.Action, gesture) switch
    {
        (OutputKeyAction, "singleAction") => "device",
        (MicKeyAction, "singleAction") => "micmute",
        (OutputKeyAction or MicKeyAction, "holdAction") => "soundsettings",
        (OutputKeyAction or MicKeyAction, _) => "none",
        (SystemAction or SystemKeyAction, "singleAction") => "mute",
        (SystemAction or SystemKeyAction, "doubleAction") => "device",
        (SystemAction or SystemKeyAction, "holdAction") => "preset",
        (SystemAction or SystemKeyAction, "tripleAction") => "none",
        // App Volume (settings version 3): the user's own setup, like a media dial.
        (AppAction, "singleAction") => "playpause",
        (AppAction, "doubleAction") => "next",
        (AppAction, "tripleAction") => "previous",
        // A browser (settings version 6): the streams panel; mute is on every stream there.
        (AppAction, "holdAction") => StreamingServices.IsBrowser(Str(c, "app", "")) ? "streams" : "mute",
        (AppAction, "tapAction") => "fullscreen",
        (AppAction, "touchHoldAction") => "window",
        (_, "singleAction") => "mute",
        (_, "doubleAction") => "window",
        (_, "tripleAction") => "none",
        (_, "holdAction") => "close",
        _ => "dial",
    };

    // In a Hold Dial Stack a hold goes to the next dial.
    private static string Gesture(Ctx c, string gesture) => gesture == "holdAction" && DialStack.StackLink.Stacked(c.Id) ? "none" : Str(c, gesture, GestureDefault(c, gesture));

    /// <summary>The highest volume allowed on a device, when this dial's limit is on.</summary>
    private static float Limit(Ctx c, string? deviceId) =>
        Feature(c, "featureLimit") && deviceId != null && G.DeviceLimits.TryGetValue(deviceId, out var max) ? max : 1f;

    private (int Volume, bool Muted) DialVolume(Ctx c)
    {
        if (IsSystem(c))
        {
            var level = SystemAudio.Level(DeviceId(c));
            return ((int)Math.Round((level?.Volume ?? 0f) * 100f), level?.Muted ?? false);
        }
        var sessions = SessionsFor(c);
        return ((int)Math.Round((AudioSessions.Volume(sessions) ?? 0f) * 100f), sessions.Count > 0 && AudioSessions.Muted(sessions));
    }

    /// <summary>Every two seconds: a device above its limit (raised with the keyboard, say) goes back down to it.</summary>
    private void EnforceLimits()
    {
        var targets = _contexts.Values.Where(c => IsVolumeSystem(c) && Feature(c, "featureLimit"))
            .Select(c => DeviceId(c) ?? SystemAudio.DefaultId()).OfType<string>().Distinct().ToList();
        foreach (var id in targets)
        {
            if (!G.DeviceLimits.TryGetValue(id, out var max) || max >= 1f) continue;
            if (SystemAudio.Level(id) is { } level && level.Volume > max + 0.005f) SystemAudio.SetVolume(id, max);
        }
    }

    // ---------- turning and gestures ----------

    private async Task RotateSystem(Ctx c, int ticks, bool pressed)
    {
        if (TilesShown(c) && !(pressed && !Feature(c, "featureMic") && MediaFor(c) is { CanSeek: true })) RaiseTiles(c);
        if (pressed && Feature(c, "featureMic"))
        {
            var mic = SystemAudio.Microphone();
            if (mic == null) { await ShowOverlay(c, "No microphone"); return; }
            SystemAudio.SetMicrophone(MathF.Round((mic.Value.Volume + ticks * Step(c) / 100f) * 100f) / 100f);
            // The dial shows the microphone for a moment: its icon, name and level, then the volume again.
            var shown = TimeSpan.FromMilliseconds(1500);
            c.MicUntil = DateTime.UtcNow + shown;
            await RenderDial(c);
            _ = Task.Delay(shown + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => WithGate(() =>
                _contexts.ContainsKey(c.Id) && DateTime.UtcNow >= c.MicUntil ? RenderDial(c) : Task.CompletedTask));
            return;
        }
        if (pressed && MediaFor(c) is { CanSeek: true, HasTimeline: true } playing)
        {
            await Seek(c, playing, ticks);
            return;
        }
        var id = DeviceId(c);
        if (SystemAudio.Level(id) is not { } level) return;
        var max = Limit(c, id ?? SystemAudio.DefaultId());
        var v = MathF.Round(Math.Clamp(level.Volume + ticks * Step(c) / 100f, 0f, max) * 100f) / 100f;
        SystemAudio.SetVolume(id, v);
        if (level.Muted && ticks > 0) SystemAudio.SetMute(id, false);
        ShowVolumeBriefly(c);
        if (ticks > 0 && max < 1f && v >= max - 0.001f) await ShowOverlay(c, $"Limit {Math.Round(max * 100)}%");
        else await RenderDial(c);
    }

    private async Task ToggleSystemMute(Ctx c)
    {
        var id = DeviceId(c);
        if (SystemAudio.Level(id) is not { } level) return;
        SystemAudio.SetMute(id, !level.Muted);
        ShowVolumeBriefly(c);
        await RenderSystemAll();
    }

    /// <summary>
    /// Switches Windows' output device. An Output Device key set to one device switches to it, and back to the
    /// device before when it already is the one in use. Otherwise: the next device of the chosen ones.
    /// </summary>
    private async Task SwitchOutput(Ctx c)
    {
        if (c.Action != OutputKeyAction && !Feature(c, "featureSwitch")) return;
        var all = SystemAudio.Outputs();
        var current = SystemAudio.DefaultId();
        OutputDevice? next;
        if (c.Action == OutputKeyAction && Str(c, "target", "") is { Length: > 0 } target)
        {
            next = target != current
                ? all.FirstOrDefault(d => d.Id == target)
                : all.FirstOrDefault(d => d.Id == _previousOutput && d.Id != current) ?? Cycle(c, all).FirstOrDefault(d => d.Id != current);
            if (next == null) { await Alert(c); return; }
        }
        else
        {
            var cycle = Cycle(c, all);
            if (cycle.Count < 2) { await Alert(c); return; }
            int i = cycle.FindIndex(d => d.Id == current);
            next = cycle[(i + 1) % cycle.Count];
        }
        if (!SystemAudio.SetDefault(next.Id)) { await Alert(c); return; }
        _previousOutput = current;
        SettingsStore.Log("output: " + next.Name);
        if (c.Encoder || c.Action == SystemKeyAction) await ShowOverlay(c, "→ " + (next.Adapter.Length > 0 ? next.Adapter : next.Name));
        await RenderSystemAll();
    }

    /// <summary>The devices output switching goes through: the ones ticked in the settings, or all of them.</summary>
    private static List<OutputDevice> Cycle(Ctx c, List<OutputDevice> all)
    {
        var chosen = Str(c, "switchDevices", "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var list = all.Where(d => chosen.Contains(d.Id)).ToList();
        return list.Count >= 2 ? list : all;
    }

    private async Task GoToPreset(Ctx c)
    {
        if (!Feature(c, "featurePreset")) return;
        var id = DeviceId(c);
        var level = Math.Min(Preset(c) / 100f, Limit(c, id ?? SystemAudio.DefaultId()));
        SystemAudio.SetVolume(id, level);
        SystemAudio.SetMute(id, false);
        ShowVolumeBriefly(c);
        await ShowOverlay(c, $"Volume {Math.Round(level * 100)}%");
    }

    private async Task ToggleMicFor(Ctx c)
    {
        var muted = Microphone.ToggleMute();
        if (muted == null) { await Alert(c); return; }
        if (c.Encoder) await SendAsync(new JsonObject { ["event"] = "showOk", ["context"] = c.Id });
        await RenderSystemAll();
    }

    private static void OpenSoundSettings()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
        catch (Exception e) { SettingsStore.Log("sound settings: " + e.Message); }
    }

    private Task Alert(Ctx c) => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = c.Id });

    /// <summary>Volume, output and microphone are shared: one change shows on every system dial and key.</summary>
    private async Task RenderSystemAll()
    {
        foreach (var x in _contexts.Values.Where(IsSystem).ToList()) await RenderDial(x);
    }

    // ---------- drawing ----------

    private async Task RenderSystem(Ctx c)
    {
        if (c.Action == OutputKeyAction) { await RenderOutputKey(c); return; }
        if (c.Action == MicKeyAction) { await RenderMicKey(c); return; }
        bool micShown = c.Encoder && DateTime.UtcNow < c.MicUntil;
        if (!micShown && MediaFor(c) is { } media)
        {
            if (c.Encoder) await RenderMedia(c, media);
            else await RenderSystemKeyMedia(c, media);
            return;
        }

        var device = SystemAudio.Device(DeviceId(c));
        var level = SystemAudio.Level(DeviceId(c));
        int volume = (int)Math.Round((level?.Volume ?? 0f) * 100f);
        bool muted = level?.Muted ?? false;
        var deviceIcon = Icons.Get(device?.Headphones == true ? "headphones" : "speakers");
        string? overlay = null;
        if (c.Overlay != null)
        {
            if (DateTime.UtcNow < c.OverlayUntil) overlay = c.Overlay; else c.Overlay = null;
        }

        if (!c.Encoder)
        {
            var svg = KeySvg(overlay ?? KeyName(c, device) ?? "No output", deviceIcon, level != null && !muted, muted,
                level == null ? "—" : muted ? "Mute" : $"{volume}%", level == null ? null : volume, KeyStyle(c));
            await SetKeyImage(c, svg);
            return;
        }

        var style = SystemStyle(c);
        bool split = style == "picture" && DeviceLook.Both(Str(c, DeviceLook.LayoutKey, "one"));
        bool tiles = style == "picture" && DeviceLook.Tiles(Str(c, DeviceLook.LayoutKey, "one"));
        var layout = style switch
        {
            "classic" => "layouts/icon.json",
            "picture" => tiles ? "layouts/device-tiles.json" : split ? "layouts/device-split.json" : "layouts/app-picture.json",
            _ => "layouts/system-player.json",
        };
        if (c.Layout != layout)
        {
            c.Layout = layout; c.ArtId = null; c.LastJson = null; c.MediaSent.Clear();
            await SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = c.Id, ["payload"] = new JsonObject { ["layout"] = layout } });
        }

        // The same device look as Scarlett Switch: your own name (with the kind below it), icon and logo.
        var own = device == null ? null : G.DeviceNames.GetValueOrDefault(device.Id);
        bool hp = device?.Headphones == true;
        var (title, second) = DeviceTitle(device);
        var status = overlay ?? (Feature(c, "showAdapter") ? second : "");
        var percent = level == null ? "—" : muted ? "Mute" : $"{volume}%";
        var mic = micShown ? SystemAudio.Microphone() : null;
        int micLevel = mic == null ? 0 : (int)Math.Round(mic.Value.Volume * 100f);
        string? micIcon = mic == null ? null : Icons.Get(mic.Value.Muted ? "micOff" : "mic");
        var micStatus = Feature(c, "showAdapter") ? SystemAudio.MicrophoneDevice()?.Adapter ?? "" : "";
        var glow = PictureArt.Glow(Str(c, PictureArt.GlowKey, "white"), null);
        var glowLevel = PictureArt.Level(Str(c, PictureArt.GlowLevelKey, "medium"));
        Dictionary<string, JsonObject> items;

        if (style == "classic")
        {
            items = new()
            {
                ["base"] = Base(c),
                ["icon"] = new() { ["value"] = micIcon ?? DeviceLook.ClassicArt(_art, hp, device != null, own?.Icon).IconUrl },
                ["title"] = new() { ["value"] = mic != null ? "Microphone" : overlay ?? title, ["color"] = device != null || mic != null ? Standard : Dim },
                ["value"] = new() { ["value"] = mic is { } m0 ? (m0.Muted ? "Mute" : $"{micLevel}%") : percent, ["color"] = Standard },
                ["indicator"] = new() { ["value"] = mic != null ? micLevel : level == null ? 0 : volume, ["bar_fill_c"] = (mic?.Muted ?? muted) ? MutedBar : Standard },
            };
        }
        else if (tiles)
        {
            // Like Scarlett Switch's Tiles: two tiles like Discord Control's, which slide up while the dial turns.
            var activeId = SystemAudio.DefaultId();
            var (left, right) = SplitDevices(c, activeId);
            DeviceLook.SideInfo Side(OutputDevice? d, bool kind) => d == null ? new DeviceLook.SideInfo(kind, null, null)
                : new DeviceLook.SideInfo(d.Headphones, G.DeviceNames.GetValueOrDefault(d.Id)?.Icon, G.DeviceNames.GetValueOrDefault(d.Id)?.Logo);
            int active = left != null && left.Id == activeId ? 0 : right != null && right.Id == activeId ? 1 : -1;
            // Your name (else Windows'), or on the active tile for a moment what just happened (→ device, Limit 60%).
            string Name(OutputDevice? d, int i, bool kind) => i == active && overlay != null ? overlay : d == null ? DeviceLook.Kind(kind) : DeviceTitle(d).Title;
            var backdrop = DeviceLook.Tiles(_art, "system", Side(left, true), Side(right, false), Name(left, 0, true), Name(right, 1, false),
                active, glow, false, glowLevel, !InPanel(c), c.Up, InPanel(c) ? PanelArt.Seam("com.stan.gamevolume.") : null, RingFor(c).Color);
            bool shown = c.Up >= 1;
            items = new()
            {
                ["backdrop"] = new() { ["value"] = backdrop },
                ["volumeIcon"] = new() { ["value"] = micIcon ?? Icons.Volume(volume, muted), ["opacity"] = !shown ? 0 : level == null && mic == null ? 0.4 : 1 },
                ["volumeLevel"] = new() { ["value"] = mic is { } m2 ? (m2.Muted ? "Mute" : $"{micLevel}%") : percent, ["opacity"] = shown ? 1 : 0 },
                ["volumeBar"] = new() { ["value"] = mic != null ? micLevel : level == null ? 0 : volume, ["bar_fill_c"] = (mic?.Muted ?? muted) ? MutedBar : Standard, ["opacity"] = shown ? 1 : 0 },
            };
        }
        else if (split)
        {
            // Headphones left, speakers right: the one in use bright, in the glow. Tapping a side switches to it.
            var activeId = SystemAudio.DefaultId();
            var (left, right) = SplitDevices(c, activeId);
            DeviceLook.SideInfo? Side(OutputDevice? d) => d == null ? null
                : new DeviceLook.SideInfo(d.Headphones, G.DeviceNames.GetValueOrDefault(d.Id)?.Icon, G.DeviceNames.GetValueOrDefault(d.Id)?.Logo);
            int active = left != null && left.Id == activeId ? 0 : right != null && right.Id == activeId ? 1 : -1;
            var backdrop = DeviceLook.Split(_art, "system", Side(left), Side(right), active, glow, false, glowLevel, !InPanel(c), RingFor(c).Color);
            items = new() { ["backdrop"] = new() { ["value"] = InPanel(c) ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop } };
            foreach (var (side, d, i, kind) in new[] { ("left", left, 0, true), ("right", right, 1, false) })
            {
                // One line under the icon: your name (else Windows'), or for a moment what just happened (→ device, Limit 60%).
                var n = d == null ? DeviceLook.Kind(kind) : DeviceTitle(d).Title;
                items[side + "Name"] = new() { ["value"] = i == active && overlay != null ? overlay : n, ["color"] = i == active ? Standard : "#8C8C8C" };
            }
            items["volumeIcon"] = new() { ["value"] = micIcon ?? Icons.Volume(volume, muted), ["opacity"] = level == null && mic == null ? 0.4 : 1 };
            items["volumeLevel"] = new() { ["value"] = mic is { } m1 ? (m1.Muted ? "Mute" : $"{micLevel}%") : percent };
            items["volumeBar"] = new() { ["value"] = mic != null ? micLevel : level == null ? 0 : volume, ["bar_fill_c"] = (mic?.Muted ?? muted) ? MutedBar : Standard };
        }
        else
        {
            bool picture = style == "picture";
            items = new()
            {
                ["base"] = Base(c),
                ["icon"] = new() { ["value"] = DeviceLook.Cover(_art, hp, device != null, own?.Icon) },
                ["name"] = new() { ["value"] = title },
                ["status"] = new() { ["value"] = status },
                ["volumeIcon"] = new() { ["value"] = Icons.Volume(volume, muted), ["opacity"] = level == null ? 0.4 : 1 },
                ["percent"] = new() { ["value"] = percent, ["color"] = level != null && !muted ? Standard : "#8C8C8C" },
                ["progress"] = new() { ["value"] = level == null ? 0 : volume, ["bar_fill_c"] = Standard, ["opacity"] = muted ? 0.3 : level == null ? 0.4 : picture ? 1 : 0.8 },
            };
            if (picture)
            {
                // Like Scarlett Switch's Picture: the device's icon large and faint at the right, or your logo, in the chosen glow.
                var backdrop = DeviceLook.Picture(_art, "system", hp, own?.Icon, own?.Logo, glow, device == null, glowLevel);
                items.Remove("base");
                items["backdrop"] = new() { ["value"] = InPanel(c) ? PanelArt.Cut(backdrop, FullScreen, PluginDir) : backdrop };
                items["icon"] = new() { ["value"] = "", ["opacity"] = 0 };
            }
            if (mic is { } m)
            {
                // Pressed turn: the same screen, for the microphone.
                items["icon"] = new() { ["value"] = micIcon, ["opacity"] = picture ? 0 : 1 };
                items["name"] = new() { ["value"] = "Microphone" };
                items["status"] = new() { ["value"] = micStatus };
                items["volumeIcon"] = new() { ["value"] = micIcon, ["opacity"] = 1 };
                items["percent"] = new() { ["value"] = m.Muted ? "Mute" : $"{micLevel}%", ["color"] = m.Muted ? "#8C8C8C" : Standard };
                items["progress"] = new() { ["value"] = micLevel, ["bar_fill_c"] = Standard, ["opacity"] = m.Muted ? 0.3 : 0.8 };
            }
        }
        await SendChanged(c, items);
    }

    /// <summary>System Volume with Picture → Tiles, showing the devices (not something that plays).</summary>
    private bool TilesShown(Ctx c) => c.Action == SystemAction && c.Encoder && c.Preview == null && SystemStyle(c) == "picture"
        && DeviceLook.Tiles(Str(c, DeviceLook.LayoutKey, "one")) && MediaFor(c) == null;

    private static readonly TimeSpan TilesUp = TimeSpan.FromMilliseconds(1500);

    /// <summary>Turning: the tiles slide up (when not up already) and stay up until a moment after the last turn.</summary>
    private void RaiseTiles(Ctx c)
    {
        c.UpUntil = DateTime.UtcNow + TilesUp;
        if (c.UpTarget < 1) SlideTiles(c, 1);
        var until = c.UpUntil;
        _ = Task.Delay(TilesUp + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => WithGate(() =>
        {
            if (_contexts.ContainsKey(c.Id) && c.UpUntil == until) SlideTiles(c, 0);
            return Task.CompletedTask;
        }));
    }

    private static readonly TimeSpan SlideTime = TimeSpan.FromMilliseconds(120);

    /// <summary>
    /// The slide itself: a few frames, each one a new picture. Timed by the clock, not by the frames: on a slow PC
    /// (or while the plugin is busy) frames are skipped, so the slide still ends on time and nothing piles up.
    /// </summary>
    private void SlideTiles(Ctx c, float target)
    {
        int seq = ++c.UpSeq;
        c.UpTarget = target;
        float from = c.Up;
        var start = DateTime.UtcNow;
        _ = Task.Run(async () =>
        {
            bool done = false;
            while (!done)
            {
                await Task.Delay(30);
                await WithGate(async () =>
                {
                    if (c.UpSeq != seq || !_contexts.ContainsKey(c.Id)) { done = true; return; }
                    float t = (float)Math.Clamp((DateTime.UtcNow - start) / SlideTime, 0, 1);
                    done = t >= 1;
                    // In quarters, so each step's picture is made once and then comes from the cache.
                    float up = done ? target : MathF.Round((from + (target - from) * t) * 4) / 4;
                    if (up == c.Up && !done) return;
                    c.Up = up;
                    if (TilesShown(c)) await RenderDial(c);
                });
            }
        });
    }

    /// <summary>A device's title and second line, like Scarlett Switch: your own name with its kind below it, else Windows' name with the hardware below it.</summary>
    private static (string Title, string Second) DeviceTitle(OutputDevice? d)
    {
        if (d == null) return ("No output", "");
        var label = G.DeviceNames.GetValueOrDefault(d.Id)?.Label?.Trim() ?? "";
        return label.Length > 0 ? (label, DeviceLook.Kind(d.Headphones)) : (d.Name, d.AutoAdapter);
    }

    /// <summary>The headphones and speakers that were used last, for the side-by-side Picture.</summary>
    private static string? _lastHeadphones, _lastSpeakers;

    /// <summary>
    /// The devices of the side-by-side Picture: the headphones (left) and speakers (right) in use or used last, else the
    /// first of each among the devices output switching goes through.
    /// </summary>
    private static (OutputDevice? Left, OutputDevice? Right) SplitDevices(Ctx c, string? activeId)
    {
        var all = SystemAudio.Outputs();
        if (all.FirstOrDefault(d => d.Id == activeId) is { } now)
        {
            if (now.Headphones) _lastHeadphones = now.Id; else _lastSpeakers = now.Id;
        }
        var pool = Cycle(c, all);
        OutputDevice? Pick(bool hp, string? last) =>
            all.FirstOrDefault(d => d.Id == last && d.Headphones == hp) ?? pool.FirstOrDefault(d => d.Headphones == hp) ?? all.FirstOrDefault(d => d.Headphones == hp);
        return (Pick(true, _lastHeadphones), Pick(false, _lastSpeakers));
    }

    /// <summary>Side by side: a tap on a side makes that device Windows' output device. False when this dial doesn't show it.</summary>
    private async Task<bool> SystemSplitTap(Ctx c, JsonObject? payload)
    {
        if (c.Action != SystemAction || SystemStyle(c) != "picture" || !(DeviceLook.Both(Str(c, DeviceLook.LayoutKey, "one")) || DeviceLook.Tiles(Str(c, DeviceLook.LayoutKey, "one")))) return false;
        if (MediaFor(c) != null || DateTime.UtcNow < c.MicUntil) return false;
        if (payload?["tapPos"] is not JsonArray { Count: > 0 } pos) return false;
        var current = SystemAudio.DefaultId();
        var (left, right) = SplitDevices(c, current);
        var target = pos[0]!.GetValue<int>() < 100 ? left : right;
        if (target == null) { await Alert(c); return true; }
        if (target.Id != current)
        {
            if (!SystemAudio.SetDefault(target.Id)) { await Alert(c); return true; }
            _previousOutput = current;
            SettingsStore.Log("output: " + target.Name);
        }
        await RenderSystemAll();
        return true;
    }

    /// <summary>System Volume while nothing plays: "picture" (the default, like Scarlett Switch), "player" or "classic".</summary>
    private static string SystemStyle(Ctx c) => DeviceLook.Style(Str(c, "systemStyle", "picture"));

    private async Task SendChanged(Ctx c, Dictionary<string, JsonObject> items)
    {
        var payload = new JsonObject();
        foreach (var (key, value) in items)
        {
            var json = value.ToJsonString();
            if (c.MediaSent.GetValueOrDefault(key) == json) continue;
            c.MediaSent[key] = json;
            payload[key] = value;
        }
        if (payload.Count > 0) await SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = c.Id, ["payload"] = payload });
    }

    private async Task RenderSystemKeyMedia(Ctx c, MediaInfo m)
    {
        var app = DialApp(c);
        var exe = _knownAppExe.GetValueOrDefault(app) ?? G.AppExes.GetValueOrDefault(app);
        var art = _art.ForExe("app:" + app.ToLowerInvariant(), exe) ?? _art.NoGame;
        var (color, badge) = AppIdentity(app, m);
        var show = Indicators(c);
        if (!show.Timeline) color = null;
        if (!show.Logo) badge = null;
        bool muted = SystemAudio.Level(DeviceId(c))?.Muted ?? false;
        // Redrawn when the timeline or the time left (in whole seconds) changes.
        int part = m.HasTimeline ? (int)(1000 * m.Position.TotalSeconds / m.Duration.TotalSeconds) : -1;
        var left = KeyMedia.TimeLeft(m);
        var hash = $"media|{m.Title}|{m.Artist}|{m.Playing}|{part}|{left}|{m.Cover?.Length}|{color}|{badge}|{muted}";
        if (hash == c.KeyHash) return;
        c.KeyHash = hash;
        var image = KeyMedia.Render(m, MediaControl.KeyArtFor(m.Cover), art.IconUrl, color, badge, muted);
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    /// <summary>Output Device key: the device in use, or the key's own device (bright when in use, dim with a stroke when not).</summary>
    private async Task RenderOutputKey(Ctx c)
    {
        var all = SystemAudio.Outputs();
        var current = SystemAudio.DefaultId();
        var target = Str(c, "target", "");
        var shown = target.Length > 0 ? all.FirstOrDefault(d => d.Id == target) : all.FirstOrDefault(d => d.Id == current);
        bool active = shown != null && shown.Id == current;
        var name = KeyName(c, shown) ?? (target.Length > 0 ? "Not connected" : "No output");
        var icon = Icons.Get(shown?.Headphones == true ? "headphones" : "speakers");
        // Following the device in use: always bright. One device: bright only while that one is in use.
        bool bright = target.Length == 0 ? shown != null : active;
        // Full: the other name below (Speakers under Focusrite, or the other way round).
        var other = shown == null ? "" : Str(c, "keyName", "device") == "type" ? shown.Adapter : shown.Adapter.Length > 0 ? shown.Name : "";
        await SetKeyImage(c, KeySvg(name, icon, bright, !bright, other, null, KeyStyle(c)));
    }

    /// <summary>Microphone key: bright microphone while it is on, dim with a stroke while muted, and its level.</summary>
    private async Task RenderMicKey(Ctx c)
    {
        var mic = SystemAudio.Microphone();
        bool on = mic is { Muted: false };
        var name = mic == null ? "No mic" : on ? "Mic on" : "Muted";
        var level = mic == null ? "" : $"{Math.Round(mic.Value.Volume * 100)}%";
        await SetKeyImage(c, KeySvg(name, Icons.Get(on ? "mic" : "micOff"), on, false, level, null, KeyStyle(c)));
    }

    private async Task SetKeyImage(Ctx c, string svg)
    {
        if (svg == c.KeyHash) return;
        c.KeyHash = svg;
        var image = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
        await SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = c.Id, ["payload"] = new JsonObject { ["image"] = image, ["target"] = 0 } });
    }

    /// <summary>How a system key looks: "icon" (only the icon, large), "name" (name and icon) or "full" (also the value below).</summary>
    private static string KeyStyle(Ctx c) => Str(c, "keyStyle", c.Action == SystemKeyAction ? "icon" : "full") switch
    {
        "icon" => "icon",
        "name" => "name",
        _ => "full",
    };

    /// <summary>The name on a key: the device's own name (Focusrite, AirPods, …) or its type (Speakers, Headphones).</summary>
    private static string? KeyName(Ctx c, OutputDevice? d) =>
        d == null ? null : Str(c, "keyName", "device") == "type" || d.Adapter.Length == 0 ? d.Name : d.Adapter;

    /// <summary>
    /// A system key, in one of three styles: only the icon, large; the name on top with a large icon; or (full) the
    /// name, the icon and a value below it, with a volume bar on the System Key. Off: dim, with a stroke through the icon.
    /// </summary>
    internal static string KeySvg(string name, string icon, bool bright, bool strike, string value, int? bar, string style = "full")
    {
        var sb = new StringBuilder();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"144\" height=\"144\" viewBox=\"0 0 144 144\"><rect width=\"144\" height=\"144\" fill=\"#000\"/>");
        var main = bright ? "#FFFFFF" : "#777777";
        if (style != "full") { value = ""; bar = null; }
        if (style != "icon") sb.Append(Text(KeyMedia.Fit(name, 19, true), 72, 27, 19, main, 600));
        int size, top;
        if (style == "icon") (size, top) = (92, 26);
        else if (style == "name") (size, top) = (80, 44);
        else if (bar != null) (size, top) = (52, 37);
        else (size, top) = value.Length > 0 ? (62, 38) : (80, 44);
        sb.Append(InlineIcon(icon, (144 - size) / 2, top, size, bright ? 1 : 0.4));
        if (strike)
            sb.Append($"<path d=\"M{72 - size / 2 - 2} {top - 2}L{72 + size / 2 + 2} {top + size + 2}\" stroke=\"#000\" stroke-width=\"9\" stroke-linecap=\"round\"/>")
              .Append($"<path d=\"M{72 - size / 2 - 2} {top - 2}L{72 + size / 2 + 2} {top + size + 2}\" stroke=\"#777777\" stroke-width=\"4\" stroke-linecap=\"round\"/>");
        if (value.Length > 0)
        {
            int y = bar != null ? 119 : 128;
            int fontSize = bar != null ? 26 : 17;
            sb.Append(Text(KeyMedia.Fit(value, fontSize, false), 72, y, fontSize, bright ? "#FFFFFF" : "#8C8C8C", bar != null ? 600 : 400));
        }
        if (bar != null)
        {
            sb.Append("<rect x=\"12\" y=\"129\" width=\"120\" height=\"6\" rx=\"3\" fill=\"#4D4D4D\"/>");
            if (bar > 0)
                sb.Append($"<rect x=\"12\" y=\"129\" width=\"{Math.Max(6, 120 * Math.Clamp(bar.Value, 0, 100) / 100)}\" height=\"6\" rx=\"3\" fill=\"{(bright ? "#FFFFFF" : "#555555")}\"/>");
        }
        sb.Append("</svg>");
        return sb.ToString();
    }

    private static string Text(string value, int x, int y, int size, string fill, int weight) =>
        $"<text x=\"{x}\" y=\"{y}\" text-anchor=\"middle\" font-family=\"Segoe UI\" font-size=\"{size}\" font-weight=\"{weight}\" fill=\"{fill}\">{WebUtility.HtmlEncode(value)}</text>";

    /// <summary>An icon (an SVG data URL from Icons) drawn into the key's SVG at the given place and size.</summary>
    private static string InlineIcon(string dataUrl, int x, int y, int size, double opacity)
    {
        try
        {
            var op0 = opacity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (dataUrl.StartsWith("data:image/png"))
                return $"<image href=\"{dataUrl}\" x=\"{x}\" y=\"{y}\" width=\"{size}\" height=\"{size}\" opacity=\"{op0}\"/>";
            var svg = dataUrl.StartsWith("data:")
                ? Encoding.UTF8.GetString(Convert.FromBase64String(dataUrl[(dataUrl.IndexOf(',') + 1)..]))
                : File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "..", dataUrl));
            var box = Regex.Match(svg, "viewBox=\"[\\d.]+ [\\d.]+ (?<w>[\\d.]+) [\\d.]+\"");
            double w = box.Success ? double.Parse(box.Groups["w"].Value, System.Globalization.CultureInfo.InvariantCulture) : 24;
            var inner = Regex.Match(svg, "<svg[^>]*>(?<i>.*)</svg>", RegexOptions.Singleline).Groups["i"].Value;
            var scale = (size / w).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            var op = opacity.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            return $"<g transform=\"translate({x},{y}) scale({scale})\" opacity=\"{op}\">{inner}</g>";
        }
        catch { return ""; }
    }

    // ---------- settings panel ----------

    private async Task SendSystemPi(Ctx c)
    {
        var outputs = new JsonArray();
        foreach (var d in SystemAudio.Outputs())
            outputs.Add(new JsonObject
            {
                ["id"] = d.Id, ["name"] = d.Name, ["adapter"] = d.Adapter, ["autoName"] = d.AutoName, ["autoAdapter"] = d.AutoAdapter,
                ["ownLabel"] = G.DeviceNames.GetValueOrDefault(d.Id)?.Label ?? "",
                // The Devices section: kind, icon and logo, with small pictures of what the dial shows.
                ["kind"] = d.Headphones ? "headphones" : "speakers",
                ["autoKind"] = d.AutoHeadphones ? "headphones" : "speakers",
                ["icon"] = G.DeviceNames.GetValueOrDefault(d.Id)?.Icon ?? "",
                ["logo"] = G.DeviceNames.GetValueOrDefault(d.Id)?.Logo ?? "",
                ["iconThumb"] = DeviceLook.Cover(_art, d.Headphones, true, G.DeviceNames.GetValueOrDefault(d.Id)?.Icon),
                ["logoThumb"] = DeviceLook.LogoThumb(G.DeviceNames.GetValueOrDefault(d.Id)?.Logo),
            });
        var resolved = DeviceId(c) ?? SystemAudio.DefaultId();
        var payload = new JsonObject
        {
            ["outputs"] = outputs,
            ["device"] = Str(c, "device", ""),
            ["target"] = Str(c, "target", ""),
            ["defaultId"] = SystemAudio.DefaultId(),
            ["limitFor"] = resolved != null && SystemAudio.Device(resolved) is { } limited
                ? limited.Name + (limited.Adapter.Length > 0 ? " – " + limited.Adapter : "") : null,
            ["limit"] = resolved != null && G.DeviceLimits.TryGetValue(resolved, out var max) ? (int)Math.Round(max * 100) : null,
            ["presetLevel"] = Preset(c),
            ["switchDevices"] = Str(c, "switchDevices", ""),
            ["mediaStyle"] = Str(c, "mediaStyle", "player") == "background" ? "background" : "player",
            ["systemStyle"] = SystemStyle(c),
            ["glow"] = Str(c, PictureArt.GlowKey, "white"),
            ["glowLevel"] = Str(c, PictureArt.GlowLevelKey, "medium") is var gl && gl is "low" or "high" ? gl : "medium",
            [PanelArt.RingKey] = Str(c, PanelArt.RingKey, "app"),
            ["pictureLayout"] = Str(c, DeviceLook.LayoutKey, "one") is "both" or "tiles" ? Str(c, DeviceLook.LayoutKey, "one") : "one",
            [PanelArt.SettingKey] = InPanel(c) ? "panel" : "full",
            ["accentPlay"] = Indicators(c).Play,
            ["accentTimeline"] = Indicators(c).Timeline,
            ["accentLogo"] = Indicators(c).Logo,
            ["step"] = Str(c, "step", "5"),
            ["seekStep"] = SeekStep(c).ToString(),
            ["episodeArt"] = G.EpisodeArt,
        };
        foreach (var f in new[] { "featureMedia", "featureSwitch", "featureLimit", "featurePreset", "featureMic", "showAdapter" })
            payload[f] = Feature(c, f);
        payload["keyStyle"] = KeyStyle(c);
        payload["keyName"] = Str(c, "keyName", "device");
        foreach (var g in new[] { "singleAction", "doubleAction", "tripleAction", "holdAction", "tapAction", "touchHoldAction" })
            payload[g] = Gesture(c, g);
        await SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["context"] = c.Id, ["action"] = c.Action, ["payload"] = payload,
        });
    }

    /// <summary>
    /// Your own settings for an output device, from the Devices section: name ("deviceLabel"), kind ("deviceKind":
    /// speakers / headphones), icon and logo files. Empty goes back to Windows' own name and kind, the default icon, no logo.
    /// </summary>
    private static void SetDevice(string id, string what, string value)
    {
        value = value.Trim();
        if (!G.DeviceNames.TryGetValue(id, out var own)) G.DeviceNames[id] = own = new DeviceName();
        switch (what)
        {
            case "deviceLabel": own.Name = null; own.Label = value.Length > 0 ? value : null; break;
            case "deviceKind": own.Kind = value is "speakers" or "headphones" ? value : null; break;
            case "deviceIcon": own.Icon = value.Length > 0 ? value : null; break;
            case "deviceLogo": own.Logo = value.Length > 0 ? value : null; break;
        }
        if (own.IsEmpty) G.DeviceNames.Remove(id);
    }

    /// <summary>The volume limit typed in the settings, for the device the dial controls.</summary>
    private static void SetLimit(Ctx c, string value)
    {
        var id = DeviceId(c) ?? SystemAudio.DefaultId();
        if (id == null) return;
        if (int.TryParse(value, out var pct) && pct is > 0 and < 100) G.DeviceLimits[id] = pct / 100f;
        else G.DeviceLimits.Remove(id);
    }
}
