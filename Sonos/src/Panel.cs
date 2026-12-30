using System.Text.Json.Nodes;
using StanDialCover;

namespace SonosControl;

/// <summary>
/// All dials become your speakers, on the page you are on: everything together, each room, the setups and what plays.
/// Opened by its key, closed by the same key. Everything here runs inside the gate.
/// </summary>
internal sealed partial class Plugin
{
    private const string OpenAction = "com.stan.sonos.open";

    private enum Part { All, Room, Rooms, Setup, Now }

    private sealed class Panel(Cover cover, string device, int step, string room)
    {
        public readonly Cover Cover = cover;
        public readonly string Device = device;
        public readonly int Step = step;
        /// <summary>A room of the group this is about. It stays the same while the speakers are on the dials: a TV that goes on takes nothing over.</summary>
        public string Room = room;
        public readonly List<string> Dials = cover.Dials.Select(d => d.Context).ToList();
        public readonly Dictionary<string, string> Drawn = new();
        public readonly HashSet<string> Turned = new();
        /// <summary>Rooms just switched on or off, until the speakers say so too.</summary>
        public readonly Dictionary<string, bool> Wish = new();
        public int Setup = -1, RoomAt;
        public bool Busy;
        public DateTime SkippedAt = DateTime.MinValue;
    }

    private Panel? _panel;

    /// <summary>
    /// What is on which dial. Six dials and three rooms: everything has its own. With fewer dials the setups go first (the rooms
    /// make those too), then what plays (its title goes to All, and pressing and turning All goes through the songs). More rooms
    /// than dials: the last dial goes through the rest.
    /// </summary>
    private static List<(Part Part, int Room)> LayOut(int dials, int rooms)
    {
        var list = new List<(Part, int)> { (Part.All, 0) };
        int room = Math.Min(rooms, dials - 1);
        bool rest = rooms > room && room > 0;
        for (int i = 0; i < (rest ? room - 1 : room); i++) list.Add((Part.Room, i));
        if (rest) list.Add((Part.Rooms, room - 1));
        int left = dials - list.Count;
        if (left >= 2 && rooms > 1) list.Add((Part.Setup, 0));
        if (left >= 1) list.Add((Part.Now, 0));
        return list;
    }

    /// <summary>The soundbar first, then the others by name.</summary>
    private static List<Room> InOrder(Snapshot now) => now.Rooms.OrderByDescending(r => r.Tv).ThenBy(r => Names.Of(r, now), StringComparer.OrdinalIgnoreCase).ToList();

    private static List<(string Name, HashSet<string> Rooms)> Setups(Snapshot now)
    {
        var rooms = InOrder(now);
        var list = new List<(string, HashSet<string>)> { ("All together", rooms.Select(r => r.Id).ToHashSet()) };
        if (rooms.Count < 2) return list;
        if (rooms.Where(r => r.Tv).ToList() is [var tv])
        {
            var others = rooms.Where(r => r != tv).ToList();
            list.Add((Names.Of(tv, now) + " only", [tv.Id]));
            list.Add((others.Count > 2 ? $"All but {Names.Of(tv, now)}" : string.Join(" + ", others.Select(r => Names.Of(r, now))) + (others.Count == 1 ? " only" : ""), others.Select(r => r.Id).ToHashSet()));
        }
        else foreach (var r in rooms.Take(6)) list.Add((Names.Of(r, now) + " only", [r.Id]));
        return list;
    }

    private async Task TogglePanel(Ctx c)
    {
        if (_panel?.Device == c.Device) { ClosePanel(); await RenderAll(); return; }
        ClosePanel();
        if (!_home.Online || Automatic(null) is not { } g) { await Alert(c); return; }
        var cover = await Cover.Open(c.Device, Log.Write, TimeSpan.FromSeconds(8));
        if (cover.Dials.Count == 0) { cover.Dispose(); await Alert(c); return; } // no dials here, or none that are lent
        var p = _panel = new Panel(cover, c.Device, Step(c), g.Lead.Id);
        cover.Event += (id, m) => WithGate(() => PanelEvent(p, id, m));
        cover.Start(cover.Dials);
        await RenderAll();
        Wake();
        if (Str(c, "bring", "on") == "on") BringAll(c);
    }

    /// <summary>
    /// What Spotify plays somewhere else goes to every speaker; on the dials you then choose which ones. Music that plays on the
    /// speakers already stays as it is.
    /// </summary>
    private void BringAll(Ctx c)
    {
        if (c.Busy) return;
        c.Busy = true;
        _ = Task.Run(async () =>
        {
            await _work.WaitAsync();
            try
            {
                var all = _home.Now.Rooms.Select(r => r.Id).ToHashSet();
                if (all.Count > 0 && await Follow.Elsewhere(HasMusic(all))) await TogetherWithMusic(all);
            }
            catch (Exception e) { Log.Write("bring: " + (e is SpotifyException || Soap.Expected(e) ? e.Message : e.ToString())); await WithGate(() => Alert(c)); }
            finally { _work.Release(); c.Busy = false; }
            await _home.Refresh(true);
            await Update();
        });
    }

    /// <summary>A press opens or closes the dials; holding the key brings the music back to this PC.</summary>
    private void OnOpenDown(Ctx c)
    {
        c.Pressed = true;
        c.HoldFired = false;
        int seq = ++c.Seq;
        if (Str(c, "holdKey", "pc") != "pc") return;
        _ = Task.Delay(HoldTime).ContinueWith(_ => WithGate(() =>
        {
            if (c.Seq != seq || !c.Pressed) return Task.CompletedTask;
            c.HoldFired = true;
            ToPc(c.Device);
            return Task.CompletedTask;
        }));
    }

    /// <summary>The music goes back to this PC, and your own dials come back with it.</summary>
    private void ToPc(string device)
    {
        if (_panel is { } open && open.Device == device) open.Busy = true;
        _ = Task.Run(async () =>
        {
            string? wrong;
            await _work.WaitAsync();
            try { wrong = await Follow.ToPc(); }
            catch (Exception e) { wrong = e.Message; }
            finally { _work.Release(); }
            Log.Write("to the PC: " + (wrong ?? "ok"));
            await _home.Refresh(true);
            await WithGate(async () =>
            {
                if (_panel is { } p && p.Device == device) { p.Busy = false; p.Setup = -1; if (wrong == null) ClosePanel(); }
                if (wrong != null) foreach (var c in _contexts.Values.Where(c => c.Device == device && c.Action == OpenAction).ToList()) await Alert(c);
                await RenderAll();
            });
        });
        RenderPanel();
    }

    private void ClosePanel()
    {
        _panel?.Cover.Dispose();
        _panel = null;
    }

    private async Task PanelEvent(Panel p, string id, JsonObject m)
    {
        if (_panel != p) return;
        switch ((string?)m["event"])
        {
            case "idle":
                // Without its key in view nothing says how to go back: then it goes by itself.
                if (p.Busy || _contexts.Values.Any(c => c.Device == p.Device && c.Action == OpenAction)) return;
                ClosePanel(); await RenderAll(); return;
            case "gone": ClosePanel(); await RenderAll(); return; // another page, or another plugin has the dials
        }
        var now = _home.Now;
        var rooms = InOrder(now);
        var layout = LayOut(p.Dials.Count, rooms.Count);
        if (p.Dials.IndexOf(id) is not (>= 0 and var at) || at >= layout.Count || !_home.Online) return;
        var (part, index) = layout[at];
        var g = now.GroupOf(p.Room) ?? Automatic(null);
        if (g == null) return;
        var room = part == Part.Room ? rooms[index] : part == Part.Rooms ? rooms[index + p.RoomAt % (rooms.Count - index)] : null;
        switch ((string?)m["event"])
        {
            case "dialDown": p.Turned.Remove(id); break;
            case "dialUp" when !p.Turned.Remove(id): case "touchTap": Press(); break;
            case "dialRotate" when Number(m["ticks"]) is { } ticks and not 0:
                bool pressed = m["pressed"] is JsonValue v && v.TryGetValue<bool>(out var held) && held;
                if (pressed) p.Turned.Add(id);
                if (part == Part.Now || (part == Part.All && pressed)) PanelSkip(p, g, ticks > 0);
                else if (part == Part.All) TurnVolume(g, null, ticks * p.Step, null);
                else if (part == Part.Setup) { int n = Setups(now).Count + 1; p.Setup = ((SetupOf(p, now, g) + Math.Sign(ticks)) % n + n) % n; }
                // Turning goes through the rest of the rooms; the volume of the one you see is pressing and turning.
                else if (part == Part.Rooms && !pressed) { int n = rooms.Count - index; p.RoomAt = ((p.RoomAt + Math.Sign(ticks)) % n + n) % n; }
                else if (room != null && On(p, g, room)) TurnVolume(g, room, ticks * p.Step, null);
                RenderPanel();
                break;
        }

        void Press()
        {
            if (part is Part.All or Part.Now) PanelDo(p, "play/pause", async () => await PlayPause(g, _home.Now.PlayOf(g)), order: false);
            else if (part == Part.Setup)
            {
                int chosen = SetupOf(p, now, g);
                if (chosen == Setups(now).Count) { if (!p.Busy) ToPc(p.Device); return; }
                var wanted = Setups(now)[chosen].Rooms;
                foreach (var r in rooms) p.Wish[r.Id] = wanted.Contains(r.Id);
                PanelDo(p, "setup", async () => { var lead = await TogetherWithMusic(wanted); p.Room = lead.Id; });
            }
            else if (room != null) PanelToggle(p, room);
            RenderPanel();
        }
    }

    private static bool On(Panel p, Group g, Room r) => p.Wish.TryGetValue(r.Id, out var on) ? on : g.Rooms.Any(x => x.Id == r.Id);

    /// <summary>The setup you turned to, or one further: back to this PC; before you turn the one that is on now.</summary>
    private static int SetupOf(Panel p, Snapshot now, Group g)
    {
        var all = Setups(now);
        return p.Setup >= 0 ? Math.Min(p.Setup, all.Count) : Math.Max(0, all.FindIndex(s => g.Is(s.Rooms)));
    }

    /// <summary>A room takes part or not. The last one that is left cannot leave: that pauses it.</summary>
    private void PanelToggle(Panel p, Room room)
    {
        if (_home.Now.GroupOf(p.Room) is not { } g) return;
        bool on = !On(p, g, room);
        if (on || _home.Now.Rooms.Count(r => On(p, g, r)) > 1) p.Wish[room.Id] = on;
        PanelDo(p, "room", async () =>
        {
            // As it is by now: an earlier press may have changed it.
            var now = _home.Now;
            if (now.GroupOf(p.Room) is not { } main || now.Rooms.FirstOrDefault(r => r.Id == room.Id) is not { } r) return;
            bool isOn = main.Rooms.Any(x => x.Id == r.Id);
            if (isOn == on) return;
            if (on) { await _home.Add(r, main.Lead); return; }
            if (main.Rooms.FirstOrDefault(x => x.Id != r.Id) is not { } stays) { if (now.PlayOf(main).Now) await PlayPause(main, now.PlayOf(main)); return; }
            if (p.Room == r.Id || main.Lead.Id == r.Id) p.Room = stays.Id;
            // Spotify holds on to the speaker that leaves: it is sent to the ones that stay.
            if (main.Lead.Id == r.Id && now.PlayOf(main) is { Now: true, Connect: true }) p.Room = (await TogetherWithMusic(main.Rooms.Where(x => x.Id != r.Id).Select(x => x.Id).ToHashSet(), volumes: false)).Id;
            else await _home.Drop(r);
        });
    }

    private void PanelSkip(Panel p, Group g, bool next)
    {
        // One song for a turn, not one for every click of the dial. The TV has no next.
        if (_home.Now.PlayOf(g).OnTv || DateTime.UtcNow - p.SkippedAt < TimeSpan.FromMilliseconds(500)) return;
        p.SkippedAt = DateTime.UtcNow;
        PanelDo(p, "skip", () => Home.Skip(g.Lead, next), order: false);
    }

    /// <summary>Asks the speakers for something and shows how it turned out.</summary>
    /// <param name="order">Changes who plays together: one after the other.</param>
    private void PanelDo(Panel p, string what, Func<Task> work, bool order = true)
    {
        p.Busy |= order;
        _ = Task.Run(async () =>
        {
            bool failed = false;
            if (order) await _work.WaitAsync();
            try
            {
                if (order) await _home.Refresh(true);
                await work();
                if (order) await Task.Delay(350); // the speakers need a moment to tell each other
            }
            catch (Exception e) { failed = true; Log.Write($"{what}: {(Soap.Expected(e) ? e.Message : e)}"); }
            finally { if (order) _work.Release(); }
            await _home.Refresh(true);
            await WithGate(async () =>
            {
                if (order && _work.CurrentCount > 0) { p.Wish.Clear(); p.Setup = -1; p.Busy = false; }
                // A borrowed dial cannot show a warning: the key does.
                if (failed) foreach (var c in _contexts.Values.Where(c => c.Device == p.Device && c.Action == OpenAction).ToList()) await Alert(c);
                await RenderAll();
            });
        });
    }

    private void RenderPanel()
    {
        if (_panel is not { } p) return;
        var now = _home.Now;
        var rooms = InOrder(now);
        var layout = LayOut(p.Dials.Count, rooms.Count);
        var g = now.GroupOf(p.Room) ?? Automatic(null);
        for (int i = 0; i < p.Dials.Count; i++)
        {
            string signature;
            Func<string> draw;
            if (!_home.Online || g == null || i >= layout.Count)
            {
                var text = i == 0 ? "No speakers found" : "";
                (signature, draw) = ("empty" + text, () => PanelTiles.Now(null, text, "", null, false));
            }
            else
            {
                var play = now.PlayOf(g);
                var (part, index) = layout[i];
                string title = play.OnTv ? "TV sound" : play.Title, state = play.Now ? "Playing" : play.State == "PAUSED_PLAYBACK" ? "Paused" : "Stopped";
                switch (part)
                {
                    case Part.All:
                        bool? bar = rooms.FirstOrDefault(r => r.Tv) is { } tv ? On(p, g, tv) : null;
                        var others = rooms.Where(r => !r.Tv).Select(r => On(p, g, r)).ToArray();
                        var level = LevelOf(g, null);
                        int? volume = VolumeOf(g, null);
                        bool sounds = play.Now && level?.Muted != true;
                        var line = play.Now && level?.Muted == true ? "Muted" : sounds && layout.All(x => x.Part != Part.Now) && title.Length > 0 ? title : state;
                        (signature, draw) = ($"all {bar} {string.Join(',', others)} {volume} {line}", () => PanelTiles.All(bar, others, volume, line));
                        break;
                    case Part.Room or Part.Rooms:
                        bool list = part == Part.Rooms;
                        var r = rooms[list ? index + p.RoomAt % (rooms.Count - index) : index];
                        bool on = On(p, g, r);
                        int? own = VolumeOf(g, r);
                        var name = Names.Of(r, now);
                        var model = list ? $"{p.RoomAt % (rooms.Count - index) + 1} / {rooms.Count - index}" : _home.Model(r);
                        (signature, draw) = ($"room {r.Tv} {r.Sub} {name} {model} {on} {own}", () => PanelTiles.Room(r.Tv, r.Sub, name, model, on, own));
                        break;
                    case Part.Setup:
                        var all = Setups(now);
                        int at = SetupOf(p, now, g);
                        bool active = at < all.Count && g.Is(all[at].Rooms);
                        var choice = at < all.Count ? all[at].Name : "Back to this PC";
                        (signature, draw) = ($"setup {choice} {at} {all.Count} {active} {p.Busy}", () => PanelTiles.Choose("Setup", choice, at, all.Count + 1, active, p.Busy));
                        break;
                    default:
                        bool shown = play.Now || play.State == "PAUSED_PLAYBACK";
                        var cover = shown && !play.OnTv ? CoverOf(play) : null;
                        double? done = shown ? play.Part : null;
                        var (head, below) = !shown || title.Length == 0 ? (state, "") : (title, play.OnTv ? "" : play.Artist);
                        (signature, draw) = ($"now {head}|{below}|{(cover == null ? "" : play.Cover)}|{(done is { } d ? (int)(d * 164) : -1)}|{play.Now}", () => PanelTiles.Now(cover, head, below, done, play.Now));
                        break;
                }
            }
            // Drawn only when something changed: this comes by with every look at the speakers.
            if (p.Drawn.GetValueOrDefault(p.Dials[i]) == signature) continue;
            p.Drawn[p.Dials[i]] = signature;
            p.Cover.Show(p.Dials[i], draw());
        }
    }
}
