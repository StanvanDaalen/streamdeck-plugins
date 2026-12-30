using System.Drawing;
using GameVolume;

namespace StanSpotify;

/// <summary>What an icon key shows. <paramref name="Framed"/>: with a border, or with <paramref name="Back"/> on a background of that color.</summary>
internal sealed record IconLook(string Glyph, Color Color, string Text = "", Color? TextColor = null, bool Framed = false, bool Dot = false, bool One = false, bool Asleep = false,
    bool On = false, Color? Back = null);

/// <summary>What a key shows: an icon that can move, or a picture. <paramref name="Fade"/>: another value fades from one picture to the next.</summary>
internal sealed record KeyLook(string Sig, Func<Bitmap> Paint, IconLook? Icon = null, string? Fade = null);

/// <summary>
/// The pictures of one key. Like in Spotify the icon dips when you press, play grows into pause, the plus into a green
/// check, and next and previous slide along. It only moves after a press or when something changed; then it stops and sends nothing.
/// Every frame is drawn for the moment it is sent, so a slow device skips frames instead of falling behind.
/// </summary>
internal sealed class KeyMotion(Func<string, Task> send)
{
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(40);
    public const double DipMs = 340, MorphMs = 300, SlideMs = 360, FadeMs = 240;

    private readonly object _lock = new();
    private KeyLook? _look, _from;
    private DateTime _changed = DateTime.MinValue, _pressed = DateTime.MinValue;
    private int _slide; // 1: next, -1: previous
    private bool _running, _gone;

    /// <summary>Off: every change is there at once.</summary>
    public bool Moves = true;
    private string _sent = "";
    private BlockPlace _place = BlockPlace.Alone;

    /// <summary>The key was pressed. <paramref name="slide"/>: 1 next, -1 previous, 0 only the dip.</summary>
    public void Press(int slide = 0)
    {
        lock (_lock)
        {
            if (_look?.Icon == null || !Moves) return; // pictures stay still under a press
            _pressed = DateTime.UtcNow;
            _slide = slide;
        }
        Start();
    }

    /// <param name="place">Where it is in a block of keys, when it is in one.</param>
    public void Show(KeyLook look, BlockPlace? place = null)
    {
        lock (_lock)
        {
            if (_place != (place ?? BlockPlace.Alone)) { _place = place ?? BlockPlace.Alone; _sent = ""; }
            if (_look?.Sig == look.Sig && _sent == look.Sig) return;
            bool moves = Moves && _look != null && (look.Icon is { } to && _look.Icon is { } from
                ? from.Glyph != to.Glyph || from.Color != to.Color || from.Dot != to.Dot || from.One != to.One
                : look.Fade != null && _look.Fade != null && look.Fade != _look.Fade);
            if (moves) { _from = _look; _changed = DateTime.UtcNow; }
            _look = look;
        }
        Start();
    }

    /// <summary>Stream Deck may have put another picture on the key: send it again.</summary>
    public void Forget() { lock (_lock) _sent = ""; }

    public void Stop() { lock (_lock) _gone = true; }

    private void Start()
    {
        lock (_lock)
        {
            if (_running || _gone || _look == null) return;
            _running = true;
        }
        _ = Task.Run(Run);
    }

    private async Task Run()
    {
        while (true)
        {
            KeyLook look;
            KeyLook? from;
            double pressed, changed;
            int slide;
            bool still;
            BlockPlace place;
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                (look, from, slide, place) = (_look!, _from, _slide, _place);
                pressed = (now - _pressed).TotalMilliseconds;
                changed = (now - _changed).TotalMilliseconds;
                double change = look.Icon != null ? MorphMs + 40 : FadeMs;
                if (from != null && changed >= change) from = _from = null;
                still = from == null && (look.Icon == null || pressed >= (slide == 0 ? DipMs : SlideMs));
                if (_gone || still && _sent == look.Sig) { _running = false; return; }
                _sent = still ? look.Sig : "";
            }
            var started = DateTime.UtcNow;
            try
            {
                string url;
                using (Block.Use(place))
                {
                using var picture = still ? look.Paint()
                    : look.Icon is { } icon ? KeyArt.IconFrame(icon, from?.Icon, changed, pressed, slide)
                    : KeyArt.Fade(from!.Paint, look.Paint, changed / FadeMs);
                url = KeyArt.Url(picture);
                }
                await send(url);
            }
            catch (Exception e) { Log.Write("key picture: " + e.Message); lock (_lock) _running = false; return; }
            var rest = Frame - (DateTime.UtcNow - started);
            if (!still && rest > TimeSpan.Zero) await Task.Delay(rest);
        }
    }
}
