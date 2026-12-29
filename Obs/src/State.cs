using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ObsControl;

/// <summary>Streaming or recording: whether it runs and for how long.</summary>
internal sealed class Output
{
    public bool Active, Paused, Busy, Reconnecting;
    private DateTime _since;
    private TimeSpan _stopped;

    public void Set(JsonObject? status)
    {
        Active = (bool?)status?["outputActive"] == true;
        Paused = (bool?)status?["outputPaused"] == true;
        Reconnecting = (bool?)status?["outputReconnecting"] == true;
        _stopped = TimeSpan.FromMilliseconds((double?)status?["outputDuration"] ?? 0);
        _since = DateTime.UtcNow - _stopped;
    }

    public string Time
    {
        get
        {
            var t = Paused ? _stopped : DateTime.UtcNow - _since;
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
        }
    }
}

/// <param name="Nested">A scene or group inside a scene. A scene can have the same name as a source.</param>
/// <param name="Picture">Something to switch on and off: a source or a group, not another scene.</param>
internal sealed record Item(string Scene, int Id, string Source, bool Nested, bool Picture) { public bool Enabled { get; set; } }

/// <summary>What OBS is doing, kept up to date by its events. Everything here runs inside the gate of the plugin.</summary>
internal sealed class ObsState(Obs obs, Func<JsonObject> memory, Func<Task> remember)
{
    public bool Ready { get; private set; }
    public string? Scene { get; private set; }
    public List<string> Scenes { get; private set; } = new();
    public Dictionary<string, bool> Muted { get; private set; } = new(); // every input with sound
    public List<Item> Items { get; private set; } = new();
    public readonly Output Stream = new(), Record = new();
    public bool Replay { get; private set; }
    public bool HasReplay { get; private set; } // switched on in the settings of OBS
    private Dictionary<string, string> _kinds = new();
    // A scene and a source can have the same name, and by name OBS may then find the wrong one. So everything goes by id.
    private Dictionary<string, string> _sceneIds = new(), _inputIds = new();
    private bool _changing;
    private DateTime _refreshAt = DateTime.MaxValue, _syncAt = DateTime.MinValue;

    public void Lost() { Ready = false; Scene = null; _changing = false; Stream.Set(null); Record.Set(null); Stream.Busy = Record.Busy = false; Replay = false; }

    /// <summary>Called a few times a second: connects, and reads everything again when something was added or renamed.</summary>
    public async Task Tick()
    {
        if (!obs.Connected)
        {
            if (Ready) Lost();
            await obs.EnsureConnected();
            if (!obs.Connected) return;
        }
        var now = DateTime.UtcNow;
        if (!_changing && (!Ready || now >= _refreshAt)) { _refreshAt = DateTime.MaxValue; await Refresh(); }
        else if (Ready && (Stream.Active || Record.Active) && now >= _syncAt) await Outputs();
    }

    private JsonObject SceneRef(string name) => _sceneIds.GetValueOrDefault(name) is { Length: > 0 } id ? new() { ["sceneUuid"] = id } : new() { ["sceneName"] = name };
    private JsonObject InputRef(string name) => _inputIds.GetValueOrDefault(name) is { Length: > 0 } id ? new() { ["inputUuid"] = id } : new() { ["inputName"] = name };

    public async Task<bool> Choose(string scene)
    {
        if (!Scenes.Contains(scene) || await obs.Request("SetCurrentProgramScene", SceneRef(scene)) == null) return false;
        await SceneChanged(scene);
        return true;
    }

    public async Task<bool> Toggle(string input)
    {
        if (!Muted.ContainsKey(input) || await obs.Request("ToggleInputMute", InputRef(input)) is not { } r) return false;
        Muted[input] = (bool?)r["inputMuted"] == true;
        return true;
    }

    private async Task Outputs()
    {
        _syncAt = DateTime.UtcNow.AddSeconds(10);
        var (s, r) = (obs.Request("GetStreamStatus"), obs.Request("GetRecordStatus"));
        if (await s is { } stream) Stream.Set(stream);
        if (await r is { } record) Record.Set(record);
    }

    private async Task Refresh()
    {
        // Right after its start OBS answers nothing yet: then the next tick tries again.
        if (await obs.Request("GetSceneList") is not { } list || await obs.Request("GetInputList") is not { } inputs) return;
        var scenes = list["scenes"]!.AsArray().Select(s => (string)s!["sceneName"]!).Reverse().ToList(); // OBS counts from the bottom
        _sceneIds = list["scenes"]!.AsArray().ToDictionary(s => (string)s!["sceneName"]!, s => (string?)s!["sceneUuid"] ?? "");
        _inputIds = inputs["inputs"]!.AsArray().ToDictionary(i => (string)i!["inputName"]!, i => (string?)i!["inputUuid"] ?? "");
        var groups = (await obs.Request("GetGroupList"))?["groups"]?.AsArray().Select(g => (string)g!).ToList() ?? new();
        var kinds = inputs["inputs"]!.AsArray().ToDictionary(i => (string)i!["inputName"]!, i => (string?)i!["unversionedInputKind"] ?? "");
        // Only an input with sound answers this.
        var mutes = kinds.Keys.ToDictionary(k => k, k => obs.Request("GetInputMute", InputRef(k)));
        var lists = scenes.Select(s => (s, "GetSceneItemList")).Concat(groups.Select(g => (g, "GetGroupSceneItemList")))
            .Select(x => (Scene: x.Item1, Task: obs.Request(x.Item2, SceneRef(x.Item1)))).ToList();
        await Task.WhenAll(mutes.Values.Concat(lists.Select(l => l.Task)));
        if (!obs.Connected) return;

        _kinds = kinds;
        Muted = mutes.Where(m => m.Value.Result != null).ToDictionary(m => m.Key, m => (bool?)m.Value.Result!["inputMuted"] == true);
        Items = lists.Where(l => l.Task.Result != null).SelectMany(l => l.Task.Result!["sceneItems"]!.AsArray()
            .Select(i => new Item(l.Scene, (int)i!["sceneItemId"]!, (string)i["sourceName"]!, (string?)i["sourceType"] == "OBS_SOURCE_TYPE_SCENE", (string?)i["sourceType"] != "OBS_SOURCE_TYPE_SCENE" || (bool?)i["isGroup"] == true) { Enabled = (bool?)i["sceneItemEnabled"] == true })).ToList();
        Scenes = scenes;
        var replay = await obs.Request("GetReplayBufferStatus");
        (HasReplay, Replay) = (replay != null, (bool?)replay?["outputActive"] == true);
        await Outputs();

        bool first = !Ready;
        Ready = true;
        if (first || Scene == null)
        {
            Scene = (string?)list["currentProgramSceneName"];
            // Somebody left the break while we were not looking: too late to give the microphone back by itself.
            if (Pending != null && Scene != null && !IsBreak(Scene)) { Log.Write("no longer in a break, microphone stays as it is"); await SetPending(null); }
        }
    }

    // ---------- the stream mic goes off once on Starting, Be right back and Ending ----------

    /// <summary>The microphone we switched off and still have to give back. Survives closing OBS or Stream Deck.</summary>
    private string? Pending => (string?)memory()["pendingMic"];
    private async Task SetPending(string? mic)
    {
        if (Pending == mic) return;
        if (mic == null) memory().Remove("pendingMic"); else memory()["pendingMic"] = mic;
        await remember();
    }

    public bool IsBreak(string? scene) => scene != null && memory()["breaks"] is JsonArray a && a.Any(x => (string?)x == scene);

    /// <summary>The chosen microphone, else the first one that looks like it.</summary>
    public string? Mic => (string?)memory()["mic"] is { Length: > 0 } m && Muted.ContainsKey(m) ? m
        : Muted.Keys.FirstOrDefault(k => _kinds.GetValueOrDefault(k, "").Contains("input_capture") && Names.IsMic(k));

    private async Task SceneChanged(string to)
    {
        var from = Scene;
        if (from == to || from == null) return;
        Scene = to;
        if (IsBreak(to))
        {
            if (Mic is not { } mic) return;
            if (await obs.Request("GetInputMute", InputRef(mic)) is not { } r) return;
            bool muted = (bool?)r["inputMuted"] == true;
            // From one break to the next: remember how it was before the first one.
            if (!IsBreak(from)) await SetPending(muted ? null : mic);
            if (!muted) { await Mute(mic, true); Log.Write($"{to}: microphone off"); }
        }
        else if (Pending is { } mic)
        {
            await SetPending(null);
            await Mute(mic, false);
            Log.Write($"{to}: microphone back on");
        }
    }

    private async Task<bool> Mute(string input, bool on)
    {
        var data = InputRef(input);
        data["inputMuted"] = on;
        if (await obs.Request("SetInputMute", data) == null) return false;
        Muted[input] = on;
        return true;
    }

    // ---------- the Be Right Back key of the Setup plugin ----------

    /// <summary>To the break scene, with the microphone and the camera off. Returns how it was, only of what changed here.</summary>
    public async Task<JsonObject> Leave(string scene, string mic, string[] pictures, List<string> say)
    {
        var undo = new JsonObject();
        // Asked now: an event can still be on its way.
        if ((string?)(await obs.Request("GetCurrentProgramScene"))?["sceneName"] is { } now) await SceneChanged(now);
        // Before the scene changes: that can switch the microphone off by itself.
        bool? muted = mic.Length == 0 ? null : (bool?)(await obs.Request("GetInputMute", InputRef(mic)))?["inputMuted"];
        if (mic.Length > 0 && muted == null) say.Add($"{mic} is not in OBS");
        var from = Scene;
        if (scene.Length > 0 && scene != from)
        {
            if (await Choose(scene)) { undo["scene"] = from; undo["away"] = scene; }
            else say.Add($"The scene {scene} did not start");
        }
        if (muted == false)
        {
            if (await Mute(mic, true)) undo["mic"] = mic; else say.Add($"{mic} is still on");
        }
        if (pictures.Length > 0)
        {
            var on = Items.Where(i => i.Picture && i.Enabled && pictures.Contains(i.Source)).ToList();
            if (!Items.Any(i => i.Picture && i.Source == pictures[0])) say.Add($"{pictures[0]} is not in OBS");
            if (!await Show(on, false)) say.Add($"{pictures[0]} is still on");
            var off = on.Where(i => !i.Enabled).Select(i => (JsonNode)new JsonObject { ["scene"] = i.Scene, ["id"] = i.Id, ["source"] = i.Source }).ToArray();
            if (off.Length > 0) undo["pictures"] = new JsonArray(off);
        }
        return undo;
    }

    /// <summary>Back as it was. A scene you chose yourself meanwhile stays, and in a break your microphone stays off.</summary>
    public async Task Return(JsonObject undo, List<string> say)
    {
        // The camera first, so it is there when the scene is.
        if (undo["pictures"] is JsonArray pictures)
        {
            var items = Items.Where(i => pictures.Any(p => (string?)p!["scene"] == i.Scene && (int?)p["id"] == i.Id && (string?)p["source"] == i.Source)).ToList();
            if (!await Show(items, true)) say.Add("The camera did not come back in OBS");
        }
        if ((string?)(await obs.Request("GetCurrentProgramScene"))?["sceneName"] is { } now) await SceneChanged(now);
        bool moved = undo["away"] != null && Scene != (string?)undo["away"];
        if (!moved && (string?)undo["scene"] is { } scene && !await Choose(scene)) { say.Add($"The scene {scene} did not start"); return; }
        if ((string?)undo["mic"] is { } mic && !(moved && IsBreak(Scene)) && !await Mute(mic, false)) say.Add($"{mic} is still off");
    }

    // ---------- events ----------

    /// <summary>Returns what a key may want to show: "saved", "recorded" or "nolive".</summary>
    public async Task<string?> Handle(string type, JsonObject d)
    {
        // While OBS closes or changes to another scene collection, scenes come and go: that is nobody choosing a scene.
        if (type == "ExitStarted") { Ready = false; _changing = true; return null; }
        if (type == "CurrentSceneCollectionChanging") { _changing = true; return null; }
        if (type == "CurrentSceneCollectionChanged") { _changing = false; Scene = null; _refreshAt = DateTime.MinValue; return null; }
        if (_changing || !Ready) return null;
        switch (type)
        {
            // OBS only reports the new scene at the end of a transition, but knows it from the start. Its name in an event can be old news by now.
            case "SceneTransitionStarted" or "CurrentProgramSceneChanged":
                if ((string?)(await obs.Request("GetCurrentProgramScene"))?["sceneName"] is { } now) await SceneChanged(now);
                break;
            case "InputMuteStateChanged": Muted[(string)d["inputName"]!] = (bool?)d["inputMuted"] == true; break;
            case "SceneItemEnableStateChanged":
                foreach (var i in Items.Where(i => i.Scene == (string?)d["sceneName"] && i.Id == (int?)d["sceneItemId"])) i.Enabled = (bool?)d["sceneItemEnabled"] == true;
                break;
            case "StreamStateChanged":
                var stream = (string?)d["outputState"] ?? "";
                bool failed = stream.EndsWith("STOPPED") && Stream.Busy && !Stream.Active;
                Stream.Busy = stream.EndsWith("STARTING") || stream.EndsWith("STOPPING");
                if (!Stream.Busy) await Outputs();
                return failed ? "nolive" : null;
            case "RecordStateChanged":
                var record = (string?)d["outputState"] ?? "";
                Record.Busy = record.EndsWith("STARTING") || record.EndsWith("STOPPING");
                if (!Record.Busy) await Outputs();
                return record.EndsWith("STOPPED") ? "recorded" : null;
            case "ReplayBufferStateChanged": Replay = (bool?)d["outputActive"] == true; HasReplay = true; break;
            case "ReplayBufferSaved": return "saved";
            case "CurrentProfileChanged":
            case "SceneListChanged" or "SceneCreated" or "SceneRemoved" or "SceneNameChanged" or "InputCreated" or "InputRemoved" or "InputNameChanged"
                or "SceneItemCreated" or "SceneItemRemoved":
                if (type == "SceneNameChanged" && (string?)d["oldSceneName"] == Scene) Scene = (string?)d["sceneName"];
                _refreshAt = DateTime.UtcNow.AddMilliseconds(300);
                break;
        }
        return null;
    }

    // ---------- pictures: a source can be in several scenes ----------

    /// <summary>On or off as you see it in the scene that is on now, else in the others. Null when it is in no scene.</summary>
    public bool? Shown(string source)
    {
        var all = Items.Where(i => i.Picture && i.Source == source).ToList();
        if (all.Count == 0) return null;
        var here = new HashSet<string>();
        void Inside(string scene) { if (here.Add(scene)) foreach (var i in Items.Where(i => i.Nested && i.Scene == scene)) Inside(i.Source); }
        if (Scene != null) Inside(Scene);
        var now = all.Where(i => here.Contains(i.Scene)).ToList();
        return (now.Count > 0 ? now : all).Any(i => i.Enabled);
    }

    public Task<bool> Show(IEnumerable<string> sources, bool on) => Show(Items.Where(i => i.Picture && sources.Contains(i.Source)).ToList(), on);

    private async Task<bool> Show(List<Item> items, bool on)
    {
        bool ok = true;
        foreach (var i in items.Where(i => i.Enabled != on))
        {
            var data = SceneRef(i.Scene);
            (data["sceneItemId"], data["sceneItemEnabled"]) = (i.Id, on);
            if (await obs.Request("SetSceneItemEnabled", data) != null) i.Enabled = on; else ok = false;
        }
        return ok;
    }
}

/// <summary>Guesses an icon and a short name from what a scene or source is called in OBS, in English or Dutch.</summary>
internal static class Names
{
    private static bool Is(string s, string pattern) => Regex.IsMatch(s, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool IsMic(string s) => Is(s, @"\bmic|\bmik|broadcast");

    public static string SceneIcon(string s) =>
        Is(s, @"begint|\bstart|\bsoon") ? "soon" : Is(s, @"terug|\bbrb\b|right back|pauze|\bpause|\bbreak") ? "brb" : Is(s, @"\beinde|\bend(ing)?\b") ? "end"
        : Is(s, @"\bps ?[45]|playstation|xbox|switch|console") ? Is(s, "cam") ? "padcam" : "pad"
        : Is(s, @"\bpc\b|desktop|bureaublad|scherm|screen") ? Is(s, "cam") ? "moncam" : "mon"
        : Is(s, "cam") ? "user" : "scene";

    public static bool SceneIsBreak(string s) => SceneIcon(s) is "soon" or "brb" or "end";

    /// <summary>A short English name when the whole name is known, else the name itself.</summary>
    public static string SceneLabel(string s) => First(s,
        (@"ps ?5", "PS5"), (@"ps ?5 ?\+ ?cam(era)?", "PS5 + cam"), (@"pc", "PC"), (@"pc ?\+ ?cam(era)?", "PC + cam"), (@"cam(era)?", "Cam only"),
        (@"begint zo|starting( soon)?", "Starting"), (@"zo terug|brb|be right back", "Be right back"), (@"einde|end(ing)?", "Ending"));

    public static string SourceIcon(string s, bool sound) => sound
        ? IsMic(s) ? "mic" : Is(s, "discord") ? "chat" : Is(s, "spotify|muziek|music") ? "music" : "speaker"
        : Is(s, "cam") ? "video" : Is(s, "chat") ? "chat" : Is(s, "scherm|screen|monitor|desktop") ? "mon" : "image";

    public static string SourceLabel(string s) => First(s,
        (@"mic|microfoon|microphone|mic/aux", "Stream mic"), (@"cam(era)?|webcam", "Facecam"), (@"ps ?5 (geluid|sound|audio)", "PS5 sound"));

    private static string First(string s, params (string Pattern, string Label)[] known) =>
        known.FirstOrDefault(k => Is(s.Trim(), $"^({k.Pattern})$")).Label ?? s;
}
