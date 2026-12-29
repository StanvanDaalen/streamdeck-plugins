using System.Text.Json.Nodes;

namespace DiscordControl;

/// <summary>
/// For the Away key of the Setup plugin: "away" mutes and deafens you, "back" puts back what "away" changed. Always sets a
/// fixed state and never toggles, so what you changed yourself in the meantime stays. Setup keeps what to put back.
/// </summary>
internal static partial class Program
{
    /// <summary>Another name for tests, so they never reach the installed plugin.</summary>
    private static string RemoteName => Environment.GetEnvironmentVariable("STAN_DISCORD_REMOTE") is { Length: > 0 } s ? s : "discord";

    // Setup waits 5 seconds in total.
    private static readonly TimeSpan AwayConnect = TimeSpan.FromSeconds(2.5), AwayRequest = TimeSpan.FromSeconds(1.1);

    private static async Task<JsonObject> OnRemote(JsonObject ask)
    {
        switch ((string?)ask["cmd"])
        {
            case "away":
                var parts = (ask["parts"] as JsonArray ?? []).Select(x => (string?)x).ToHashSet();
                if (!DiscordRunning()) return new JsonObject { ["ok"] = true, ["undo"] = new JsonObject() };
                return await AwayReady() is { } no ? no : new JsonObject { ["ok"] = true, ["undo"] = await GoAway(parts.Contains("mic"), parts.Contains("deafen")) };
            case "back":
                if (ask["undo"] is not JsonObject { Count: > 0 } undo) return new JsonObject { ["ok"] = true };
                if (!DiscordRunning()) return Error("Discord is not running");
                if (await AwayReady() is { } not) return not;
                await ComeBack(undo);
                return new JsonObject { ["ok"] = true };
            default: return Error("Unknown question");
        }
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
}
