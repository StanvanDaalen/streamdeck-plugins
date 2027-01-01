using System.Collections.Concurrent;
using System.Drawing;
using GameVolume;

namespace DiscordControl;

/// <summary>Someone in the call as the Bold dial shows them.</summary>
internal sealed record Talker(string Id, string Name, Bitmap? Picture, string Mark, bool Talking);

/// <summary>The people in the call: who you control is larger, and while you turn the whole box is their volume.</summary>
internal static class BoldPeople
{
    public static readonly Color Blurple = BoldArt.Hex("#5865F2");
    private static readonly Color Disc = BoldArt.Hex("#1E1F22");

    /// <summary>Where the people are on a dial, for taps.</summary>
    public static readonly ConcurrentDictionary<string, List<(double X, double Size, string Id)>> Shown = new();

    /// <summary>Discord's mark on a picture: a red microphone or headphones with a stroke, or, when you muted them yourself, a grey microphone with a "blocked" sign at its top right.</summary>
    private static void Mark(BoldDial d, string mark, double x, double y, double r)
    {
        var k = d.Tone == BoldDial.Tones.None ? Color.White : mark == "local" ? BoldArt.Hex("#B5BAC1") : BoldDial.Red;
        d.A.Circle(x, y, r, Disc);
        d.A.At(x - r * .69, y - r * .69, r * 1.38 / 24, () =>
        {
            foreach (var (path, w, _) in (mark == "deaf" ? Glyph.Headphones : Glyph.Microphone).Parts) d.A.Path(path, k, w);
            if (mark == "local")
            {
                d.A.Circle(18.5, 4.5, 8, Disc);
                d.A.Path(Glyph.Ring(18.5f, 4.5f, 4.8f), k, 2.2f); d.A.Path("M15.3 1.3L21.700 7.700", k, 2.2f);
                return;
            }
            d.A.Path("M2 22L22 2", Disc, 5); d.A.Path("M2 22L22 2", k, 2.4f);
        });
    }

    /// <param name="at">Who you control; -1: everyone.</param>
    /// <param name="volume">While you turn: what is set, from 0 to 1, and how that is written.</param>
    public static BoldModel Call(string dial, IReadOnlyList<Talker> people, int at, string name, Bitmap? logo, Bitmap? backdrop, string note, bool quiet, Color talk, (double Part, string Text)? volume) => new()
    {
        Kind = BoldModel.Kinds.Free, Color = quiet ? BoldDial.Red : Blurple, Fill = volume?.Part, Key = "call",
        Behind = d =>
        {
            double a = d.To("backdrop", volume == null && backdrop != null, 300);
            if (a < .01 || backdrop == null) return;
            d.A.Faded(a, () =>
            {
                d.Swap("server", System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(backdrop).ToString(), () => d.A.Image(backdrop, 6, -44, 188, 188), over: true);
                d.A.Rect(6, 8, 188, 84, 0, BoldArt.Mix(quiet ? BoldDial.Red : Blurple, BoldArt.Hex("#08090C"), d.Tone == BoldDial.Tones.Full ? .3 : .06), .88);
                d.A.Fade(6, 46, 188, 46, Color.Black, 0, .6);
            });
        },
        Draw = d => Draw(d, dial, people, at, name, logo, note, talk, volume),
    };

    private static void Draw(BoldDial d, string dial, IReadOnlyList<Talker> people, int at, string name, Bitmap? logo, string note, Color talk, (double Part, string Text)? volume)
    {
        const int most = 5; const double middle = 100, cy = 51, large = 33, small = 27;
        int n = people.Count, all = at < 0 ? n / 2 : at; bool one = at >= 0;
        double z = d.To("who", all, 240), f = d.To("from", Math.Clamp(all - most / 2, 0, Math.Max(0, n - most)), 240), space = 8 + d.To("wide", n < 4, 260) * 22;
        // Everyone has a size and a part (0: not in sight); the row is added up and then put around the middle, so it grows to both sides.
        var row = new List<(Talker Who, int I, double Part, double Size)>();
        for (int i = 0; i < n; i++)
        {
            double part = Math.Clamp(Math.Min(i - f + 1, f + most - i), 0, 1);
            if (part >= .01) row.Add((people[i], i, part, one ? small + (large - small) * Math.Max(0, 1 - Math.Abs(i - z)) : n < 4 ? large : small + 2));
        }
        double x = middle - (row.Sum(p => (p.Size + space) * p.Part) - space) / 2;
        var hits = new List<(double, double, string)>(); var names = new List<(double X, Talker Who, double W)>();
        foreach (var (who, i, part, size) in row)
        {
            double r = size * part / 2, w = one ? (size - small) / (large - small) : 1, cx = x + r, q = d.To("talk" + who.Id, who.Talking, 160), b = Math.Max(7, r * .5), bx = cx + r * .74, by = cy + r * .74;
            x += (size + space) * part;
            if (part > .5) { hits.Add((cx - r, 2 * r, who.Id)); names.Add((cx, who, one ? Math.Max(0, 1 - Math.Abs(i - z)) : n < 4 ? 1 : 0)); }
            d.A.Faded(part, () =>
            {
                d.A.Layer(cx - r - 1, cy - r - 1, 2 * r + 2, 2 * r + 2, a =>
                {
                    if (who.Picture != null) a.Image(who.Picture, cx - r, cy - r, 2 * r, 2 * r, r, who.Mark == "local" ? .45 : 1);
                    else { a.Circle(cx, cy, r, Blurple); a.Text(cx, cy + r * .34, r * .96, who.Name.Length > 0 ? who.Name[..1].ToUpperInvariant() : "?", 600, 1); }
                    if (q > .01) a.CircleLine(cx, cy, Math.Max(0, r - 1.2), d.Tone == BoldDial.Tones.None ? Color.White : talk, 3 * q);
                    if (who.Mark != "") a.Hole(bx, by, b + 1.8);
                });
                d.Swap("mark" + who.Id, who.Mark, () => { if (who.Mark != "") Mark(d, who.Mark, bx, by, b); }, pop: (bx, by));
            });
        }
        Shown[dial] = hits;
        d.Swap("head", (volume != null) + "|" + (volume != null ? all : name), () =>
        {
            if (volume is var (_, text))
            {
                double tw = BoldArt.Width(text, 15, 600);
                d.A.Text(16, 28, 15, BoldArt.Fit(one && n > 0 ? people[all].Name : "All of Discord", 15, 600, 160 - tw), 600); d.A.Text(184, 28, 15, text, 600, 2);
                return;
            }
            double pill = BoldArt.Width(note, 12, 600) + (one ? 24 : 12), left = logo != null ? 39 : 16;
            if (logo != null) d.A.Image(logo, 15, 14, 18, 18, 5);
            d.A.Fitted(left, 28, 14.5, name, 184 - pill - 6 - left);
            d.A.Rect(184 - pill, 14.5, pill, 17, 8.5, Color.White, .16);
            if (one) { d.A.Circle(193 - pill, 20.5, 2.5, Color.White, .8); d.A.At(184 - pill, 0, 1, () => d.A.Path("M4.5 28a4.5 4.5 0 0 1 9 0z", Color.White, 0, .8)); }
            d.A.Text(178, 27.5, 12, note, 600, 2);
        }, up: true, w: 10);
        foreach (var (cx, who, w) in names)
            if (n < 4 || w > .5)
            {
                double room = n < 4 ? 180.0 / n - 4 : 130; var t = BoldArt.Fit(who.Name, 12, 600, room); double half = BoldArt.Width(t, 12, 600) / 2;
                d.A.Text(Math.Clamp(cx, 14 + half, 186 - half), 84, 12, t, 600, 1, .65 + .35 * w);
            }
    }

    /// <summary>Two calls: the picture of each server fills its box, the chosen one bright.</summary>
    public static BoldModel Two(IReadOnlyList<(string Name, Bitmap? Logo, int Count)> calls, int at) => new()
    {
        Whole = true, Color = Blurple,
        Draw = d =>
        {
            for (int j = 0; j < 2; j++)
            {
                var (name, logo, count) = calls[j]; double x = j == 0 ? 6 : 106, v = d.To("server" + j, j == at);
                d.Box("t" + j, BoldArt.Mix(Blurple, BoldArt.Hex("#3A3D46"), v), x, 88, () =>
                {
                    if (logo != null) d.A.Image(logo, x, 8, 88, 88, 0, .45 + .55 * v); else d.A.Text(x + 44, 56, 34, name.Length > 0 ? name[..1].ToUpperInvariant() : "#", 600, 1, .5 + .5 * v);
                    d.A.Fade(x, 44, 88, 48, Color.Black, 0, .85);
                    var t = BoldArt.Shrink(name, 13.5, 600, 74); d.A.Text(x + 44, 83, t, BoldArt.Fit(name, t, 600, 74), 600, 1, .7 + .3 * v);
                    if (count > 0) { double w = BoldArt.Width($"{count}", 11.5, 600) + 20; d.A.Rect(x + 81 - w, 14, w, 16, 8, BoldArt.Hex("#141414"), .8); d.A.Circle(x + 89 - w, 22, 3, BoldArt.Hex("#23A55A")); d.A.Text(x + 75, 26, 11.5, $"{count}", 600, 2); }
                });
            }
        },
    };
}

internal static partial class Program
{
    private static Talker TalkerOf(string id)
    {
        bool me = id == DiscordRpc.UserId; var m = DiscordRpc.Member(id);
        string? avatar = me ? DiscordRpc.UserAvatar : m?.Avatar; bool local = !me && m?.Muted == true;
        string mark = local ? "local" : (me ? DiscordRpc.SelfDeaf : m?.SelfDeaf == true) ? "deaf" : (me ? DiscordRpc.SelfMute : m?.SelfMute == true) ? "mute" : "";
        return new(id, me ? "You" : CleanName(m?.Name ?? "?"), BoldArt.Load(Avatars.Get(id, avatar)), mark, (DiscordRpc.Speaking(id) || id == _previewTalker) && !local);
    }

    private static BoldModel BoldOf(Ctx c, string? overlay)
    {
        var blurple = BoldPeople.Blurple;
        if (Closed(c)) return BoldDial.Closed("Discord", _boldLogo ??= DiscordLogo() is { } l ? BoldArt.Copy(l) : null, or: Glyph.Headphones);
        bool keys = UsesKeybinds, connected = DiscordRpc.Connected, quiet = DiscordRpc.SelfDeaf || DiscordRpc.SelfMute;
        bool focus = c.Focus != null && DateTime.UtcNow < c.FocusUntil && connected && !keys;
        if (!focus) c.Focus = null;
        if (DateTime.UtcNow >= c.MicUntil || focus)
        {
            if (!focus && Lobby(c)) return BoldLobby(c, overlay);
            if (!focus && CallView(c) && Picking(c)) return BoldPicker(c);
            if (CallView(c)) return BoldCall(c, overlay, focus ? c.Focus : null, quiet);
            if (focus) return BoldLevel(c, c.Focus!);
        }
        var turn = keys ? "none" : DateTime.UtcNow < c.MicUntil ? "input" : Turn(c);
        var where = DiscordRpc.ChannelName is { } channel ? CleanName(channel) : "Not in a call";
        if (!connected || turn == "none")
            return new() { Kind = BoldModel.Kinds.Media, Color = quiet ? BoldDial.Red : blurple, Off = !connected && !keys, Title = "Discord", Below = overlay ?? (keys ? "Keybinds" : !connected ? DiscordRpc.Status : where), PictureKey = quiet + "", Picture = BoldDial.Tile(DiscordRpc.SelfDeaf ? Glyph.Headphones : Glyph.Microphone, quiet ? BoldDial.Red : blurple) };
        if (turn == "output") return BoldLevel(c, AllOfDiscord, overlay);
        if (turn == "input") return BoldLevel(c, DiscordRpc.UserId ?? "", overlay, true);
        if (PersonFor(c) is not { } person)
            return new() { Kind = BoldModel.Kinds.Media, Color = blurple, Title = DiscordRpc.ChannelId == null && Str(c, "voiceChannelName", "") is { Length: > 0 } linked ? CleanName(linked) : turn == "call" ? "Nobody here" : "Choose a person",
                Below = overlay ?? (DiscordRpc.ChannelId == null ? JoinHint(c) : where), PictureKey = "none", Picture = BoldDial.Tile(Glyph.Headphones, blurple) };
        bool here = DiscordRpc.Member(person.Id) != null;
        var photo = BoldArt.Load(Avatars.Get(person.Id, person.Avatar)); var name = CleanName(person.Name);
        if (!here) return new() { Kind = BoldModel.Kinds.Media, Color = BoldDial.Grey, Off = true, Title = name, Below = overlay ?? "Not in your call", PictureKey = person.Id, Picture = (d, x, y, s, r) => d.A.Image(photo, x, y, s, s, s / 2, .5) };
        var m = BoldModel.Volume(person.Muted ? BoldDial.Red : blurple, name, person.Volume, person.Muted, 200);
        m.IconKey = person.Id; m.DrawIcon = Round(photo); m.Rim = DiscordRpc.Speaking(person.Id) ? Talk(c) : null; if (overlay != null) m.Sub = overlay;
        return m;
    }
    private static Bitmap? _boldLogo;

    private static Color Talk(Ctx c) => TalkColor(c) == Green ? BoldArt.Hex("#23D366") : BoldArt.Hex(TalkColor(c));
    private static Action<BoldDial, double, double, double> Round(Bitmap? photo) => (d, x, y, s) => { if (photo != null) d.A.Image(photo, x, y, s, s, s / 2); else d.A.Icon(Glyph.Microphone, x, y, s); };

    private static BoldModel BoldLevel(Ctx c, string id, string? sub = null, bool me = false)
    {
        BoldModel m;
        if (id == AllOfDiscord)
        {
            var level = DiscordLevel(c) ?? (0, 100, true);
            m = BoldModel.Volume(level.Off ? BoldDial.Red : BoldPeople.Blurple, "All of Discord", level.Value, level.Off, level.Max); m.Icon = Glyph.Headphones;
        }
        else if (me || IsMe(id))
        {
            bool off = DiscordRpc.SelfMute || DiscordRpc.SelfDeaf;
            m = BoldModel.Volume(off ? BoldDial.Red : BoldPeople.Blurple, "Microphone", DiscordRpc.InputVolume, off); m.Icon = Glyph.Microphone;
        }
        else
        {
            var who = DiscordRpc.Member(id);
            m = BoldModel.Volume(who?.Muted == true ? BoldDial.Red : BoldPeople.Blurple, CleanName(who?.Name ?? "Someone"), who?.Volume ?? 100, who?.Muted == true, 200);
            m.DrawIcon = Round(BoldArt.Load(Avatars.Get(id, who?.Avatar)));
        }
        m.Sub = sub ?? "";
        return m;
    }

    private static BoldModel BoldCall(Ctx c, string? overlay, string? focus, bool quiet)
    {
        var order = CallOrder(); bool everyone = EveryoneView(c);
        if (focus != null && (focus == AllOfDiscord || !order.Contains(focus))) return BoldLevel(c, focus);
        var people = order.Select(TalkerOf).ToList();
        int at = everyone ? -1 : Math.Max(0, order.IndexOf(focus ?? Selected(c) ?? ""));
        (double, string)? volume = null;
        if (focus != null)
        {
            bool me = IsMe(focus); var m = DiscordRpc.Member(focus); at = order.IndexOf(focus);
            bool off = me ? quiet : m?.Muted == true; int value = me ? DiscordRpc.InputVolume : m?.Volume ?? 100;
            volume = (off ? 0 : value / (me ? 100.0 : 200), off ? "Mute" : value + "%");
        }
        var style = ServerLogo(c);
        var logo = DiscordRpc.GuildId is { } guild ? BoldArt.Copy(ServerLogos.Get(guild, DiscordRpc.GuildIcon)) : null;
        var note = !everyone ? order.Count.ToString() : DiscordLevel(c) is { } all ? all.Off ? "Mute" : all.Value + "%" : "–";
        return BoldPeople.Call(c.Id, people, at, overlay ?? CleanName(DiscordRpc.ChannelName ?? "Call"), style is "both" or "logo" ? logo : null, style is "both" or "backdrop" ? logo : null, note, quiet, Talk(c), volume);
    }

    /// <summary>Not in a call: one call, two beside each other, or a list to turn through.</summary>
    private static BoldModel BoldLobby(Ctx c, string? overlay)
    {
        var rows = new List<(string Name, Bitmap? Logo, int Count, string Server)>(); string empty;
        Bitmap? Logo(string? guild) => BoldArt.Copy(LogoOf(guild));
        switch (Level(c))
        {
            case "servers":
                empty = _servers == null ? "Loading your servers…" : "No servers";
                if (_servers != null) rows.AddRange(_servers.Select(s => (CleanName(s.Name), Logo(s.Id), CallsOf(s.Id)?.Sum(x => x.People.Count) ?? 0, "")));
                break;
            case "calls":
                var guild = LobbyGuild(c); var calls = CallsOf(guild);
                empty = guild == null ? "Choose a server in the settings" : calls == null ? "Loading the calls…" : "No calls in this server";
                if (calls != null) rows.AddRange(calls.Select(x => (CleanName(x.Name), Logo(guild), x.People.Count, CleanName(ServerOf(guild)?.Name ?? ""))));
                break;
            default:
                empty = ChosenCalls(c).Count > 0 ? "Loading the calls…" : "Choose calls in the settings";
                rows.AddRange(SelectedCalls(c).Select(s => (CallName(s), Logo(s.Guild), PeopleIn(s).Count, CleanName(ServerOf(s.Guild)?.Name ?? s.GuildName))));
                break;
        }
        var k = BoldPeople.Blurple; c.TileSplit = false; c.BandTop = 0; c.BandBottom = 100;
        if (rows.Count == 0) return new() { Kind = BoldModel.Kinds.Media, Color = k, Title = "Discord", Below = overlay ?? empty, PictureKey = "none", Picture = BoldDial.Tile(Glyph.Headphones, k) };
        int at = c.BrowseAt = Math.Clamp(c.BrowseAt, 0, rows.Count - 1);
        static string People(int n) => n == 0 ? "Empty" : n == 1 ? "1 person" : n + " people";
        if (rows.Count == 1 || Level(c) == "call")
        {
            var (name, logo, count, server) = rows[0];
            return new() { Kind = BoldModel.Kinds.Media, Color = k, Title = name, Below = overlay ?? server, Left = People(count), PictureKey = name, Picture = BoldDial.Photo(logo, k, Glyph.Headphones) };
        }
        if (rows.Count == 2 && Level(c) != "servers") { c.TileSplit = true; return BoldPeople.Two(rows.Select(r => (r.Name, r.Logo, r.Count)).ToList(), at); }
        Band(c, at, rows.Count);
        return new() { Kind = BoldModel.Kinds.List, Color = k, At = at, PictureKey = Level(c), Lines = rows.Select(r => new BoldLine(r.Name, r.Count > 0 ? r.Count.ToString() : "", Picture: Small(r.Logo))).ToList() };
    }
    /// <summary>Where the chosen line of a list is, for taps above and below it.</summary>
    private static void Band(Ctx c, int at, int count) { c.BandTop = at == 0 ? 0 : count > 2 && at == count - 1 ? 50 : 32; c.BandBottom = at == 0 ? 51 : count > 2 && at == count - 1 ? 100 : 69; }
    private static Action<BoldDial, double, double, double> Small(Bitmap? logo) => (d, x, y, s) => { if (logo != null) d.A.Image(logo, x, y, s, s, s * .25); else d.A.Icon(Glyph.Headphones, x, y, s); };

    private static BoldModel BoldPicker(Ctx c)
    {
        var calls = SelectedCalls(c); int at = c.PickAt = Math.Clamp(c.PickAt, 0, calls.Count);
        var lines = calls.Select(s => new BoldLine(CallName(s), s.Id == DiscordRpc.ChannelId ? "Here" : PeopleIn(s).Count is > 0 and var n ? n.ToString() : "", Picture: Small(BoldArt.Copy(LogoOf(s.Guild))))).ToList();
        lines.Add(new("Leave call", Picture: (d, x, y, s) => d.A.Icon(Glyph.Power, x, y, s)));
        return new() { Kind = BoldModel.Kinds.List, Color = at == calls.Count ? BoldDial.Red : BoldPeople.Blurple, At = at, PictureKey = "pick", Lines = lines };
    }

    /// <summary>"--bold folder": a made-up call in the Bold look, with the movement between two moments.</summary>
    private static int BoldSheet(string dir)
    {
        const System.Reflection.BindingFlags any = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        void Put(string name, object value) => typeof(DiscordRpc).GetProperty(name, any)!.SetValue(null, value);
        var members = (ConcurrentDictionary<string, DiscordMember>)typeof(DiscordRpc).GetField("MembersById", any)!.GetValue(null)!;
        Put("UserId", "p0"); Put("UserName", "You"); Put("ChannelName", "Late Night Gaming");
        var names = new[] { "You", "Alexander", "Robin", "Drew", "Taylor", "Casey", "Jordan", "Charlie" };
        var logo = new Bitmap(128, 128); using (var g = Graphics.FromImage(logo)) { g.Clear(Color.DarkOrange); g.FillEllipse(Brushes.Teal, 20, 20, 88, 88); }
        void Save(string name, Bitmap b) { b.Save(Path.Combine(dir, name + ".png")); b.Dispose(); }
        var c = new Ctx { Id = "x", Action = "x", Encoder = true };
        foreach (int n in new[] { 1, 2, 3, 5, 8 })
        {
            members.Clear(); for (int i = 1; i < n; i++) members["p" + i] = new DiscordMember("p" + i, names[i], null, 100, i == 3, i == 2, i == 1);
            _previewTalker = "p0"; var people = CallOrder().Select(TalkerOf).ToList();
            Save("call" + n, BoldDial.Still(c.Settings, BoldPeople.Call("x", people, n > 5 ? 6 : n - 1, "Late Night Gaming", logo, n == 2 ? logo : null, n + "", n == 3, Talk(c), null)));
            if (n == 5) Save("volume", BoldDial.Still(c.Settings, BoldPeople.Call("x", people, 2, "x", logo, null, "5", false, Talk(c), (.6, "120%"))));
            if (n == 5) foreach (var (b, i) in BoldDial.Steps(c.Settings, new[] { 0, 1, 1, 4 }.Select((at, i) => (BoldPeople.Call("x", people, at, "Late Night Gaming", logo, logo, "5", i == 3, Talk(c), i > 1 ? (.5, "100%") : null), 90))).Select((b, i) => (b, i))) Save("step" + i, b);
        }
        Save("two", BoldDial.Still(c.Settings, BoldPeople.Two([("General", logo, 3), ("Late Night Gaming", null, 0)], 0)));
        Save("closed", BoldDial.Still(c.Settings, BoldDial.Closed("Discord", null, or: Glyph.Headphones)));
        Save("level", BoldDial.Still(c.Settings, BoldLevel(c, "p1")));
        return 0;
    }
}
