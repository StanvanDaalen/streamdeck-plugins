using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// For the Away key of the Setup plugin: "away" mutes and deafens you, turns your camera off and stops sharing; "back" puts back
/// what "away" changed. Always sets a fixed state and never toggles, so what you changed yourself in the meantime stays. Setup
/// keeps what to put back. What did not work goes along as "say", so the rest is still put back later.
/// </summary>
internal static partial class Program
{
    /// <summary>Another name for tests, so they never reach the installed plugin.</summary>
    private static string RemoteName => Environment.GetEnvironmentVariable("STAN_DISCORD_REMOTE") is { Length: > 0 } s ? s : "discord";

    // Setup waits 12 seconds for "away" and 19 for "back", where Discord's share window has to open.
    private static readonly TimeSpan AwayConnect = TimeSpan.FromSeconds(2.5), AwayRequest = TimeSpan.FromSeconds(1.1), AwayMedia = TimeSpan.FromSeconds(2), AwayBack = TimeSpan.FromSeconds(17);

    private static async Task<JsonObject> OnRemote(JsonObject ask)
    {
        switch ((string?)ask["cmd"])
        {
            case "away":
                var parts = (ask["parts"] as JsonArray ?? []).Select(x => (string?)x).ToHashSet();
                if (!DiscordRunning()) return new JsonObject { ["ok"] = true, ["undo"] = new JsonObject() };
                if (await AwayReady() is { } no) return no;
                var undoing = await GoAway(parts.Contains("mic"), parts.Contains("deafen"));
                return Said(new JsonObject { ["ok"] = true, ["undo"] = undoing }, await StopMedia(undoing, parts.Contains("video"), parts.Contains("share")));
            case "back":
                if (ask["undo"] is not JsonObject { Count: > 0 } undo) return new JsonObject { ["ok"] = true };
                var clock = System.Diagnostics.Stopwatch.StartNew();
                if (!DiscordRunning()) return Error("Discord is not running");
                if (await AwayReady() is { } not) return not;
                await ComeBack(undo);
                return Said(new JsonObject { ["ok"] = true }, await StartMedia(undo, clock));
            // Hold the Soundboard key of Pages: your own microphone in Discord, and no more sounds.
            case "normal": return await SoundsOff() is { } problem ? Error(problem) : new JsonObject { ["ok"] = true };
            // How Discord hears you; with "set" (such as noise_suppression) it is changed first.
            case "voice":
                if (!DiscordRunning() || !await DiscordRpc.EnsureAsync()) return Error("Discord is not connected");
                if (ask["set"] is JsonObject set) { await DiscordRpc.SetVoice((JsonObject)set.DeepClone()); }
                else await DiscordRpc.ReadVoice(AwayRequest);
                return new JsonObject { ["ok"] = true, ["call"] = DiscordRpc.ChannelId != null, ["voice"] = DiscordRpc.Voice?.DeepClone() };
            default: return Error("Unknown question");
        }
    }

    private static JsonObject Said(JsonObject reply, List<string> say)
    {
        if (say.Count > 0) { reply["say"] = string.Join(". ", say); Store.Log("away: " + reply["say"]); }
        return reply;
    }

    private static JsonObject Error(string text) => new() { ["error"] = text };

    /// <summary>Connected, with the settings as they are now; otherwise what is wrong.</summary>
    private static async Task<JsonObject?> AwayReady()
    {
        if (UsesKeybinds) return Error("Log in to Discord first; keybinds can only switch");
        try { if (!await DiscordRpc.EnsureAsync().WaitAsync(AwayConnect)) return Error(DiscordRpc.Status); }
        catch (TimeoutException) { return Error("Discord did not answer"); }
        await DiscordRpc.ReadVoice(AwayRequest);
        return null;
    }

    private static async Task<JsonObject> GoAway(bool mic, bool deafen)
    {
        // A mute from "Mute me while Claude listens" is not your own: Away takes it over, so you stay muted until you are back.
        bool muted = DiscordRpc.SelfMute && !((mic || deafen) && AutoMute.HandOver()), deaf = DiscordRpc.SelfDeaf;
        var set = new JsonObject();
        var undo = new JsonObject();
        // While deafened the microphone is off already.
        if (mic && !muted && !deaf) { set["mute"] = true; undo["mute"] = false; }
        // Undeafening can turn the microphone on, so what it was goes along.
        if (deafen && !deaf) { set["deaf"] = true; undo["deaf"] = false; undo["mute"] = muted; }
        if (set.Count > 0) await DiscordRpc.SetVoice(set, AwayRequest);
        return undo;
    }

    private static async Task ComeBack(JsonObject undo)
    {
        bool deafened = (bool?)undo["deaf"] == false, unmute = (bool?)undo["mute"] == false;
        JsonObject set;
        if (deafened && DiscordRpc.SelfDeaf) set = new() { ["deaf"] = false, ["mute"] = !unmute };
        // Deafened by yourself since then: turning the microphone on would undo that.
        else if (unmute && DiscordRpc.SelfMute && !DiscordRpc.SelfDeaf) set = new() { ["mute"] = false };
        else return;
        await DiscordRpc.SetVoice(set, AwayRequest);
    }

    // ---------- camera and screen share ----------

    private static async Task<List<string>> StopMedia(JsonObject undo, bool video, bool share)
    {
        var say = new List<string>();
        if (!(video || share) || DiscordRpc.ChannelId is not { } call) return say;
        if (!DiscordRpc.MediaAllowed) { say.Add("Press a Share or Camera key once, so Discord lets this app switch them"); return say; }
        // Written down before it stops: afterwards Discord no longer knows it.
        if (video && DiscordRpc.Camera)
        {
            undo["video"] = true;
            undo["call"] = call;
            if (!await Try(() => DiscordRpc.SetMedia(true, false, AwayMedia))) say.Add("Your camera is still on");
        }
        if (share && DiscordRpc.Sharing)
        {
            undo["share"] = SharedSource.Now(DiscordRpc.SharePid);
            undo["call"] = call;
            if (!await Try(() => DiscordRpc.SetMedia(false, false, AwayMedia))) say.Add("You are still sharing your screen");
        }
        return say;
    }

    private static async Task<List<string>> StartMedia(JsonObject undo, System.Diagnostics.Stopwatch clock)
    {
        var say = new List<string>();
        // Only in the same call: other people never see your camera or screen by surprise.
        if ((string?)undo["call"] is not { } call || DiscordRpc.ChannelId != call || !DiscordRpc.MediaAllowed) return say;
        // Discord can show its camera preview first; then it waits for you.
        if ((bool?)undo["video"] == true && !await Try(() => DiscordRpc.SetMedia(true, true, AwayMedia))) say.Add("Turn your camera on in Discord");
        if (undo["share"] is JsonObject what && !DiscordRpc.Sharing)
            try { if (await DiscordRpc.ShareAgain(what, AwayBack - clock.Elapsed, () => ShowForPicker(null)) is { } problem) say.Add(problem); }
            catch (Exception e) { Store.Log("away: " + e.Message); say.Add("Share your screen again yourself"); }
        return say;
    }

    private static async Task<bool> Try(Func<Task<bool>> change)
    {
        try { return await change(); }
        catch (Exception e) { Store.Log("away: " + e.Message); return false; }
    }
}
