using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json.Nodes;
using StanDialCover;

namespace DiscordControl;

/// <summary>
/// The dial that opens up: in a call it shows who is in it and turning sets everyone's volume. Press or tap and the dials
/// of the whole Stream Deck become the people, on the same page: Everyone always on the far left, then the others, then you.
/// Turn for how loud you hear someone, press to mute them for you. Press Everyone to close; it closes by itself after 12 seconds.
/// </summary>
internal static partial class Program
{
    private static readonly TimeSpan PeopleTime = TimeSpan.FromSeconds(12);

    /// <summary>Our dials, for whichever plugin opens up, ourselves included.</summary>
    private static readonly CoverHost Lend = new("com.stan.discord", Send, Store.Log);

    /// <summary>The dials while they are the people. Closes by itself after a while without turning, pressing or touching.</summary>
    private sealed class PeopleLoan
    {
        private readonly Cover _cover;
        private readonly List<string> _dials;
        private readonly CancellationTokenSource _stop = new();
        private long _last = Environment.TickCount64;

        public int Count => _dials.Count;
        public bool Closed => _stop.IsCancellationRequested;

        public PeopleLoan(Cover cover)
        {
            _cover = cover;
            _dials = cover.Dials.Select(d => d.Context).ToList();
            cover.Event += async (id, m) =>
            {
                var ev = (string?)m["event"] ?? "";
                if (ev == "gone") { Close(); return; } // another page, or another plugin opened up
                Interlocked.Exchange(ref _last, Environment.TickCount64);
                int dial = _dials.IndexOf(id);
                if (dial >= 0) await Locked(() => Closed ? Task.CompletedTask : OnPeople(this, dial, ev, m));
            };
            cover.Start(cover.Dials);
            _ = Task.Run(async () =>
            {
                try
                {
                    while (PeopleTime - TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _last)) is var left && left > TimeSpan.Zero)
                        await Task.Delay(left, _stop.Token);
                }
                catch (OperationCanceledException) { }
                Close();
            });
        }

        public void Draw(int dial, string image) => _cover.Show(_dials[dial], image);

        public void Close()
        {
            if (Closed) return;
            _stop.Cancel();
            _cover.Dispose();
        }
    }

    private static PeopleLoan? _people;
    private static bool _peopleOpening;
    /// <summary>The dial you opened it on (for its size and settings), and the first person shown when there are more than dials.</summary>
    private static Ctx? _peopleFrom;
    private static int _peopleAt;
    private static readonly HashSet<int> _peopleTurned = new();
    /// <summary>What each dial shows, so a picture is only drawn when something on it changed.</summary>
    private static readonly Dictionary<int, string> _peopleShown = new();

    /// <summary>Controls → Everyone: turning is for everyone, pressing opens the people.</summary>
    // Only the saved choice, never ControlsMode: that one compares with the default gestures, which ask this.
    private static bool PeopleDial(Ctx c) => c.Encoder && Str(c, "controls", "") == "everyone";

    /// <summary>With only one dial to use (nothing to open up to): the dial itself is about one person at a time for a while.</summary>
    private static bool PeopleHere(Ctx c) => DateTime.UtcNow < c.PeopleUntil && CallView(c);

    /// <summary>The dial shows everyone, with nobody selected.</summary>
    private static bool EveryoneView(Ctx c) => PeopleDial(c) && !PeopleHere(c);

    private static void KeepPeopleHere(Ctx c)
    {
        if (!PeopleHere(c)) return;
        var until = c.PeopleUntil = DateTime.UtcNow + PeopleTime;
        _ = Task.Delay(PeopleTime + TimeSpan.FromMilliseconds(60)).ContinueWith(_ => Locked(() =>
            Contexts.ContainsKey(c.Id) && c.PeopleUntil == until ? Render(c) : Task.CompletedTask));
    }

    private static async Task OpenPeople(Ctx c)
    {
        if (!c.Encoder) { await Alert(c); return; }
        if (PeopleHere(c)) { c.PeopleUntil = default; await Render(c); return; }
        if (!CallView(c)) { await Say(c, "Not in a call"); return; }
        if (_peopleOpening) return;
        _peopleOpening = true;
        // Outside the gate: our own dials answer through it too.
        _ = Task.Run(async () =>
        {
            Cover? cover = null;
            try { cover = await Cover.Open(c.Device, Store.Log); }
            catch (Exception e) { Store.Log("people: " + e.Message); }
            await Locked(async () =>
            {
                _peopleOpening = false;
                if (cover == null || cover.Dials.Count < 2 || !CallView(c))
                {
                    cover?.Dispose();
                    c.PeopleUntil = DateTime.UtcNow + PeopleTime;
                    KeepPeopleHere(c);
                    await Render(c);
                    return;
                }
                _people?.Close();
                var loan = new PeopleLoan(cover);
                Store.Log($"people: on {loan.Count} dials");
                _people = loan;
                _peopleFrom = c;
                _peopleAt = 0;
                _peopleTurned.Clear();
                _peopleShown.Clear();
                RenderPeople();
            });
        });
    }

    /// <summary>The others in the order they joined, and you at the end.</summary>
    private static List<string> PeopleOrder()
    {
        var list = DiscordRpc.Members.Select(m => m.Id).ToList();
        if (DiscordRpc.UserId is { } me) list.Add(me);
        return list;
    }

    private static async Task OnPeople(PeopleLoan loan, int dial, string ev, JsonObject? p)
    {
        if (loan != _people || _peopleFrom is not { } from) return;
        var order = PeopleOrder();
        int slots = loan.Count - 1, extra = Math.Max(0, order.Count - slots);
        _peopleAt = Math.Clamp(_peopleAt, 0, extra);
        int ticks = ev == "dialRotate" ? (int?)p?["ticks"] ?? 0 : 0;
        bool pressed = (bool?)p?["pressed"] ?? false;
        if (ev == "dialDown") { _peopleTurned.Remove(dial); return; }
        if (ev == "dialRotate" && pressed)
        {
            // Press and turn: through the people, when there are more than dials.
            _peopleTurned.Add(dial);
            _peopleAt = Math.Clamp(_peopleAt + ticks, 0, extra);
            RenderPeople();
            return;
        }
        bool press = ev == "dialUp" && !_peopleTurned.Remove(dial) || ev == "touchTap";
        if (dial == 0)
        {
            if (ev == "dialRotate") await ChangeDiscordVolume(from, ticks);
            else if (press) { loan.Close(); return; }
            RenderPeople();
            return;
        }
        // A tap on "+2" goes on to the next people.
        if (ev == "touchTap" && extra > 0 && dial == loan.Count - 1 && p?["tapPos"] is JsonArray { Count: 2 } at && (int)at[0]! > 140 && (int)at[1]! < 45)
        {
            _peopleAt = _peopleAt >= extra ? 0 : Math.Min(extra, _peopleAt + slots);
            RenderPeople();
            return;
        }
        int who = _peopleAt + dial - 1;
        if (who >= order.Count) return;
        var id = order[who];
        if (IsMe(id))
        {
            if (ticks != 0) await DiscordRpc.SetInputVolume(DiscordRpc.InputVolume + ticks * Step(from));
            else if (press) await DiscordRpc.ToggleMute();
        }
        else if (DiscordRpc.Member(id) is { } m)
        {
            if (ticks != 0)
            {
                if (m.Muted) await DiscordRpc.ToggleUserMute(id);
                await DiscordRpc.SetUserVolume(id, m.Volume + ticks * Step(from));
            }
            else if (press) await DiscordRpc.ToggleUserMute(id);
        }
        RenderPeople();
    }

    private static void RenderPeople()
    {
        if (_people is not { Closed: false } loan || _peopleFrom is not { } from) return;
        if (!DiscordRpc.Connected || DiscordRpc.ChannelId == null) { loan.Close(); return; }
        var order = PeopleOrder();
        int slots = loan.Count - 1, extra = Math.Max(0, order.Count - slots);
        _peopleAt = Math.Clamp(_peopleAt, 0, extra);
        bool panel = PanelSize(from);
        for (int i = 0; i < loan.Count; i++)
        {
            int who = _peopleAt + i - 1;
            string key;
            Func<Bitmap> draw;
            if (i == 0)
            {
                var (value, max, off) = DiscordLevel(from) ?? (0, 100, true);
                key = $"all {value} {max} {off}";
                draw = () => EveryoneTile(panel, value, max, off);
            }
            else if (who >= order.Count) { key = "empty"; draw = () => EmptyTile(panel); }
            else
            {
                var id = order[who];
                int hidden = i == slots && extra > 0 ? order.Count - who - 1 : -1;
                var m = DiscordRpc.Member(id);
                bool me = IsMe(id), off = me ? DiscordRpc.SelfMute || DiscordRpc.SelfDeaf : m?.Muted == true, talking = DiscordRpc.Speaking(id);
                var avatar = me ? DiscordRpc.UserAvatar : m?.Avatar;
                var name = me ? "You" : CleanName(m?.Name ?? "Someone");
                var why = !me ? "Muted for you" : DiscordRpc.SelfDeaf ? "Deafened" : "Mic off";
                int value = me ? DiscordRpc.InputVolume : m?.Volume ?? 100;
                key = $"{id} {name} {value} {off} {why} {talking} {hidden} {Avatars.Get(id, avatar) != null}";
                draw = () => PersonTile(panel, id, avatar, name, value, me ? 100 : 200, off, why, talking, TalkColor(from), hidden);
            }
            if (_peopleShown.GetValueOrDefault(i) == key) continue;
            _peopleShown[i] = key;
            using var tile = draw();
            loan.Draw(i, DataUrl(tile));
        }
    }

    // ---------- drawing ----------

    /// <summary>One dial: a panel with a rim, in Panel size inside the panel of your touch strip background.</summary>
    private static Bitmap Tile(bool panel, Color back, Color rim, Action<Graphics> draw)
    {
        var bmp = new Bitmap(200 * CanvasScale, 100 * CanvasScale, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.ScaleTransform(CanvasScale, CanvasScale);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(panel ? Color.Transparent : Color.Black);
        var r = panel ? OnePanel : new RectangleF(0, 0, 200, 100);
        using (var path = RoundRect(r.X, r.Y, r.Width, r.Height, panel ? PanelRadius : 8))
        using (var b = new SolidBrush(back)) g.FillPath(b, path);
        draw(g);
        using (var path = RoundRect(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2, panel ? PanelRadius - 1 : 7))
        using (var pen = new Pen(rim, 2)) g.DrawPath(pen, path);
        return bmp;
    }

    private static Bitmap EmptyTile(bool panel) => Tile(panel, Color.FromArgb(0x10, 0x11, 0x15), Color.FromArgb(0x2A, 0x2D, 0x48), _ => { });

    private static void TileText(Graphics g, string s, string font, float size, Color color, RectangleF r, StringAlignment align = StringAlignment.Near)
    {
        using var f = new Font(font, size, FontStyle.Regular, GraphicsUnit.Pixel);
        using var b = new SolidBrush(color);
        using var fmt = new StringFormat { Alignment = align, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap };
        g.DrawString(s, f, b, r, fmt);
    }

    private static void TileBar(Graphics g, float part, Color color)
    {
        using (var track = new SolidBrush(Color.FromArgb(0x4D, 0x4D, 0x4D)))
        using (var path = Pill(16, 77, 168, 5)) g.FillPath(track, path);
        float w = 168 * Math.Clamp(part, 0, 1);
        if (w < 1) return;
        using var fill = new SolidBrush(color);
        using var full = Pill(16, 77, Math.Max(5, w), 5);
        g.FillPath(fill, full);
    }

    private static Bitmap EveryoneTile(bool panel, int value, int max, bool off) => Tile(panel, Color.FromArgb(0x2B, 0x2F, 0x63), Color.White, g =>
    {
        // Two people behind each other.
        using (var white = new SolidBrush(Color.White))
        using (var soft = new SolidBrush(Color.FromArgb(150, Color.White)))
        {
            g.FillEllipse(soft, 41, 25, 12, 12);
            using (var back = RoundRect(36, 40, 22, 16, 8)) g.FillPath(soft, back);
            using (var gap = new SolidBrush(Color.FromArgb(0x2B, 0x2F, 0x63)))
            {
                g.FillEllipse(gap, 22, 19, 20, 20);
                using var cut = RoundRect(14, 38, 35, 22, 11);
                g.FillPath(gap, cut);
            }
            g.FillEllipse(white, 24, 21, 16, 16);
            using var front = RoundRect(17, 41, 30, 17, 8);
            g.FillPath(white, front);
        }
        TileText(g, "Everyone", "Segoe UI Semibold", 16, Color.White, new RectangleF(63, 18, 80, 24));
        TileText(g, off ? "Mute" : value + "%", "Segoe UI", 14, Color.White, new RectangleF(130, 18, 56, 24), StringAlignment.Far);
        TileText(g, "Press to close", "Segoe UI", 13, Color.FromArgb(0xAE, 0xB4, 0xFF), new RectangleF(63, 41, 122, 20));
        TileBar(g, off ? 0 : (float)value / max, Color.White);
    });

    private static Bitmap PersonTile(bool panel, string id, string? avatar, string name, int value, int max, bool off, string offText, bool speaking, string talk, int hidden)
    {
        bool talking = speaking && !off;
        var green = ColorTranslator.FromHtml(talk);
        return Tile(panel, Color.FromArgb(0x16, 0x17, 0x1D), talking ? green : Color.FromArgb(0x4C, 0x52, 0x96), g =>
        {
            var box = new Rectangle(17, 22, 44, 44);
            DrawAvatar(g, id, avatar, name, box);
            if (off)
            {
                using var shade = new SolidBrush(Color.FromArgb(150, 0x16, 0x17, 0x1D));
                g.FillEllipse(shade, box);
            }
            if (talking)
            {
                using var pen = new Pen(green, 2.5f);
                g.DrawEllipse(pen, box.X - 3, box.Y - 3, box.Width + 6, box.Height + 6);
            }
            float right = hidden >= 0 ? 152 : 186;
            TileText(g, name, "Segoe UI Semibold", 17, Color.White, new RectangleF(70, 20, right - 70, 24));
            TileText(g, off ? offText : value + "%", "Segoe UI", 14, off ? Red : Color.FromArgb(0xAE, 0xB0, 0xB8), new RectangleF(70, 43, 116, 20));
            if (hidden >= 0)
            {
                using (var chip = new SolidBrush(Color.FromArgb(44, 255, 255, 255)))
                using (var path = Pill(155, 21, 30, 18)) g.FillPath(chip, path);
                TileText(g, hidden > 0 ? "+" + hidden : "1st", "Segoe UI Semibold", 12, Color.White, new RectangleF(155, 20, 30, 19), StringAlignment.Center);
            }
            TileBar(g, off ? 0 : (float)value / max, Color.White);
        });
    }
}
