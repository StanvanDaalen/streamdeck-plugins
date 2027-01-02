using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using PluginInstaller;

namespace PluginStore
{
    /// <summary>The key: how many plugins have an update. It asks GitHub for the list once in six hours, and looks at what is installed every half minute.</summary>
    internal sealed class Key
    {
        private static readonly TimeSpan Often = TimeSpan.FromHours(6), Again = TimeSpan.FromMinutes(5);
        private const int Hold = 600;

        private readonly int _port;
        private readonly string _uuid, _register;
        private readonly ClientWebSocket _ws = new ClientWebSocket();
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1), _look = new SemaphoreSlim(1, 1);
        private readonly Dictionary<string, string> _shown = new Dictionary<string, string>();
        private readonly Dictionary<string, Place> _places = new Dictionary<string, Place>();
        private Catalog _list;
        private DateTime _next = DateTime.MinValue;
        private bool _offline, _checking;
        private DateTime _down;
        private bool _pressed;

        public Key(int port, string uuid, string register) { _port = port; _uuid = uuid; _register = register; }

        public async Task Run()
        {
            await _ws.ConnectAsync(new Uri("ws://127.0.0.1:" + _port), CancellationToken.None);
            await Send(new Dictionary<string, object> { ["event"] = _register, ["uuid"] = _uuid });
            _list = Catalog.Last();
            using (new System.Threading.Timer(_ => { var t = Look(false); }, null, 1000, 30000))
            {
                var buffer = new byte[1 << 14];
                var text = new MemoryStream();
                while (_ws.State == WebSocketState.Open)
                {
                    text.SetLength(0);
                    WebSocketReceiveResult r;
                    do
                    {
                        try { r = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None); } catch (WebSocketException) { return; }
                        if (r.MessageType == WebSocketMessageType.Close) return;
                        text.Write(buffer, 0, r.Count);
                    } while (!r.EndOfMessage);
                    await Handle(Json.Parse(Encoding.UTF8.GetString(text.ToArray())));
                }
            }
        }

        private async Task Handle(object m)
        {
            if (!(Json.Text(m, "context") is string id)) return;
            switch (Json.Text(m, "event"))
            {
                case "willAppear":
                case "didReceiveSettings":
                    lock (_shown) { _shown[id] = null; _places[id] = Place.Of(m); }
                    await Draw();
                    break;
                case "willDisappear": lock (_shown) { _shown.Remove(id); _places.Remove(id); } break;
                case "keyDown":
                    _pressed = true;
                    var down = _down = DateTime.UtcNow;
                    var t = Task.Delay(Hold).ContinueWith(async _ =>
                    {
                        if (!_pressed || _down != down) return;
                        _pressed = false;
                        await Look(true);
                    });
                    break;
                case "keyUp" when _pressed:
                    _pressed = false;
                    try { Start.Open(_list?.Updates > 0); }
                    catch (Exception) { await Send(new Dictionary<string, object> { ["event"] = "showAlert", ["context"] = id }); }
                    break;
            }
        }

        /// <param name="now">Ask GitHub, also when that is not due yet.</param>
        private async Task Look(bool now)
        {
            if (!await _look.WaitAsync(now ? 30000 : 0)) return;
            try
            {
                lock (_shown) if (_shown.Count == 0 && !now) return; // nobody looks
                if (now || DateTime.UtcNow >= _next)
                {
                    _checking = now;
                    await Draw();
                    try { _list = await Task.Run(() => Catalog.Load()); _offline = false; _next = DateTime.UtcNow + Often; }
                    catch (Exception) { _offline = true; _next = DateTime.UtcNow + Again; }
                    _checking = false;
                }
                else if (_list != null) await Task.Run(() => _list.Look());
                await Draw();
            }
            catch (Exception) { } // Stream Deck is closing
            finally { _look.Release(); }
        }

        private async Task Draw()
        {
            int? count = _list?.Updates;
            var looks = _checking ? "checking" : count is int n ? n.ToString() : _offline ? "offline" : "checking";
            var todo = new List<KeyValuePair<string, Place>>();
            lock (_shown) foreach (var id in new List<string>(_shown.Keys)) if (_shown[id] != looks) { _shown[id] = looks; todo.Add(new KeyValuePair<string, Place>(id, _places[id])); }
            foreach (var key in todo) await Send(new Dictionary<string, object> { ["event"] = "setImage", ["context"] = key.Key, ["payload"] = new Dictionary<string, object> { ["image"] = KeyArt.Url(looks, key.Value), ["target"] = 0 } });
        }

        private async Task Send(object m)
        {
            var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(m));
            await _one.WaitAsync();
            try { if (_ws.State == WebSocketState.Open) await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, CancellationToken.None); }
            finally { _one.Release(); }
        }
    }

    /// <summary>
    /// Where the key is in a block of keys that share one rim and glow, as in Block.cs of the other plugins (that file needs a newer .NET):
    /// "blockAt" is column,row,columns,rows@column,row, "blockColor" the color and "rim": "off" leaves the rim out.
    /// </summary>
    internal sealed class Place
    {
        public int Column, Row, Columns = 1, Rows = 1;
        public Color Tint = Color.FromArgb(0x9a, 0xa3, 0xb2);
        public bool Bare;

        /// <summary>Null: a key by itself.</summary>
        public static Place Of(object message)
        {
            var payload = Json.Get(message, "payload");
            var s = Json.Get(payload, "settings");
            string block = Json.Text(s, "block"), color = Json.Text(s, "blockColor"), at = Json.Text(s, "blockAt") ?? "";
            bool bare = Json.Text(s, "rim") == "off";
            if (!bare && (string.IsNullOrEmpty(block) || block == "off")) return null;
            var p = new Place { Bare = bare };
            if (color?.Length == 7 && color[0] == '#' && int.TryParse(color.Substring(1), System.Globalization.NumberStyles.HexNumber, null, out var c)) p.Tint = Color.FromArgb(255, c >> 16, c >> 8 & 255, c & 255);
            var where = Json.Get(payload, "coordinates");
            var parts = at.Split('@');
            var n = parts[0].Split(',');
            // Only while the key is where that was written for.
            if (parts.Length == 2 && n.Length == 4 && parts[1] == Json.Get(where, "column") + "," + Json.Get(where, "row")
                && int.TryParse(n[0], out var x) && int.TryParse(n[1], out var y) && int.TryParse(n[2], out var w) && int.TryParse(n[3], out var h) && x >= 0 && y >= 0 && x < w && y < h)
            { p.Column = x; p.Row = y; p.Columns = w; p.Rows = h; }
            return p;
        }
    }

    /// <summary>An arrow into a tray. Bright with a number when there is something to get, calm with a check mark when there is not.</summary>
    internal static class KeyArt
    {
        private static readonly Color Orange = Color.FromArgb(255, 159, 28), Green = Color.FromArgb(76, 194, 108), Calm = Color.FromArgb(150, 154, 163);

        public static string Url(string looks, Place place = null)
        {
            using (var b = place == null ? Draw(looks, 144) : InBlock(looks, place)) using (var s = new MemoryStream()) { b.Save(s, ImageFormat.Png); return "data:image/png;base64," + Convert.ToBase64String(s.ToArray()); }
        }

        /// <summary>In the look of the keys around it: their glow and rim, a white icon and a word. Dim while it does not know.</summary>
        public static Bitmap InBlock(string looks, Place at)
        {
            const int side = 144, step = 184, gap = 40, past = 60;
            GraphicsPath Shape(float inset, float radius)
            {
                float l = at.Column > 0 ? -past : inset, t = at.Row > 0 ? -past : inset, r = at.Column < at.Columns - 1 ? side + past : side - inset, d = at.Row < at.Rows - 1 ? side + past : side - inset;
                return Round(l, t, r - l, d - t, radius);
            }
            var b = new Bitmap(side, side, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float x = -at.Column * step, y = -at.Row * step, w = at.Columns * step - gap, h = at.Rows * step - gap;
                using (var shape = Shape(0, 20))
                using (var dark = new SolidBrush(Color.FromArgb(0x11, 0x12, 0x16)))
                using (var glow = new LinearGradientBrush(new PointF(x - 1, y - 1), new PointF(x + w + 1, y + h + 1), Color.FromArgb(128, at.Tint), Color.FromArgb(34, at.Tint)) { WrapMode = WrapMode.TileFlipXY })
                { g.FillPath(dark, shape); g.FillPath(glow, shape); }
                if (!at.Bare)
                    using (var rim = Shape(9.5f, 14.5f)) using (var brush = new SolidBrush(at.Tint))
                    {
                        var all = rim.GetBounds();
                        all.Inflate(10.5f, 10.5f);
                        rim.FillMode = FillMode.Alternate;
                        rim.AddRectangle(all);
                        g.FillPath(brush, rim);
                    }
                int count = int.TryParse(looks, out var n) ? n : 0;
                var ink = Color.FromArgb(looks == "checking" || looks == "offline" ? 128 : 255, Color.White);
                var before = g.Save();
                g.TranslateTransform(72 - 12 * 2.35f, 26);
                g.ScaleTransform(2.35f, 2.35f);
                using (var pen = new Pen(ink, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                using (var turn = new GraphicsPath()) // round and round: an arrow down is Downloads
                {
                    turn.AddArc(3, 3, 18, 18, 180, 135); turn.AddLine(18.36f, 5.64f, 21, 8);
                    turn.StartFigure(); turn.AddLines(new[] { new PointF(21, 3), new PointF(21, 8), new PointF(16, 8) });
                    turn.StartFigure(); turn.AddArc(3, 3, 18, 18, 0, 135); turn.AddLine(5.64f, 18.36f, 3, 16);
                    turn.StartFigure(); turn.AddLines(new[] { new PointF(3, 21), new PointF(3, 16), new PointF(8, 16) });
                    g.DrawPath(pen, turn);
                }
                g.Restore(before);
                Word(g, "Updates", "Segoe UI Semibold", 21, 72, 118, ink);
                if (count > 0)
                {
                    using (var full = new SolidBrush(Orange)) g.FillEllipse(full, 86, 17, 34, 34);
                    Word(g, count > 99 ? "99" : looks, "Segoe UI", count > 9 ? 19 : 23, 103, count > 9 ? 40.8f : 42.2f, Color.Black, FontStyle.Bold);
                }
            }
            return b;
        }

        /// <summary>Drawn as shapes, standing on y: letters of Windows itself come out thinner on a picture.</summary>
        private static void Word(Graphics g, string text, string font, float size, float x, float y, Color color, FontStyle style = FontStyle.Regular)
        {
            using (var family = new FontFamily(font)) using (var path = new GraphicsPath()) using (var brush = new SolidBrush(color))
            {
                path.AddString(text, family, (int)style, size, PointF.Empty, StringFormat.GenericTypographic);
                var box = path.GetBounds();
                float ascent = size * family.GetCellAscent(style) / family.GetEmHeight(style);
                using (var move = new Matrix()) { move.Translate(x - box.X - box.Width / 2, y - ascent); path.Transform(move); }
                g.FillPath(brush, path);
            }
        }

        private static Bitmap Draw(string looks, int size, Color? only = null, bool tile = true)
        {
            var b = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(b))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.ScaleTransform(size / 144f, size / 144f);
                int count = int.TryParse(looks, out var n) ? n : 0;
                if (tile)
                {
                    g.Clear(Color.Black);
                    using (var path = Round(0, 0, 144, 144, 24)) using (var back = new LinearGradientBrush(new Rectangle(0, 0, 144, 145), count > 0 ? Color.FromArgb(74, 44, 8) : Color.FromArgb(38, 40, 46), count > 0 ? Color.FromArgb(34, 20, 4) : Color.FromArgb(20, 21, 25), 90f)) g.FillPath(back, path);
                }
                var color = only ?? (count > 0 ? Orange : Calm);
                using (var pen = new Pen(color, 9) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    g.DrawLine(pen, 72, 32, 72, 80);
                    g.DrawLines(pen, new[] { new PointF(52, 62), new PointF(72, 82), new PointF(92, 62) });
                    g.DrawLines(pen, new[] { new PointF(38, 88), new PointF(38, 108), new PointF(106, 108), new PointF(106, 88) });
                }
                if (!tile) return b;
                if (looks == "checking") using (var dot = new SolidBrush(Calm)) for (int i = 0; i < 3; i++) g.FillEllipse(dot, 98 + i * 11, 24, 7, 7);
                else if (looks == "offline") Mark(g, Calm, "!");
                else if (looks == "key") return b;
                else if (count > 0) Mark(g, Orange, count > 99 ? "99" : looks);
                else
                {
                    using (var full = new SolidBrush(Green)) g.FillEllipse(full, 92, 14, 38, 38);
                    using (var pen = new Pen(Color.Black, 5) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round }) g.DrawLines(pen, new[] { new PointF(102, 34), new PointF(109, 41), new PointF(121, 26) });
                }
            }
            return b;
        }

        private static void Mark(Graphics g, Color color, string text)
        {
            using (var full = new SolidBrush(color)) g.FillEllipse(full, 88, 10, 46, 46);
            using (var font = new Font("Segoe UI", text.Length > 1 ? 24 : 29, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, Brushes.Black, new RectangleF(81, 10, 61, 47), middle);
        }

        private static GraphicsPath Round(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            p.AddArc(x, y, 2 * r, 2 * r, 180, 90); p.AddArc(x + w - 2 * r, y, 2 * r, 2 * r, 270, 90); p.AddArc(x + w - 2 * r, y + h - 2 * r, 2 * r, 2 * r, 0, 90); p.AddArc(x, y + h - 2 * r, 2 * r, 2 * r, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Write(string folder)
        {
            Directory.CreateDirectory(folder);
            void Save(string name, int size, string looks, Color? only, bool tile) { foreach (var two in new[] { false, true }) using (var b = Draw(looks, two ? size * 2 : size, only, tile)) b.Save(Path.Combine(folder, name + (two ? "@2x" : "") + ".png")); }
            Save("key", 72, "key", null, true);
            Save("action", 20, "key", Color.White, false);
            foreach (var looks in new[] { "0", "3", "12", "offline", "checking" }) using (var b = Draw(looks, 144)) { Directory.CreateDirectory(Path.Combine(folder, "..", "..", "out", "shots")); b.Save(Path.Combine(folder, "..", "..", "out", "shots", looks + ".png")); }
            foreach (var bare in new[] { false, true }) foreach (var looks in new[] { "0", "3", "12", "checking" })
                using (var b = InBlock(looks, new Place { Column = 1, Columns = 3, Bare = bare })) b.Save(Path.Combine(folder, "..", "..", "out", "shots", (bare ? "bare-" : "block-") + looks + ".png"));
        }
    }

    internal static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string c, string title);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr w);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr w, int how);
        public static void Front(string title)
        {
            var w = FindWindow(null, title);
            if (w == IntPtr.Zero) return;
            ShowWindow(w, 9);
            SetForegroundWindow(w);
        }
    }
}
