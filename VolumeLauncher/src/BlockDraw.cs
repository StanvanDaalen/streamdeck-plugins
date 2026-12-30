using System.Drawing;
using System.Drawing.Drawing2D;

namespace GameVolume;

/// <summary>Block.cs for keys drawn with System.Drawing.</summary>
internal static partial class Block
{
    /// <summary>A rounded shape that runs off the key where the block goes on, so its edge and corners are only on the outside.</summary>
    public static GraphicsPath Shape(RectangleF r, float radius)
    {
        var at = Now;
        r = RectangleF.FromLTRB(r.Left - (at.Left ? Out : 0), r.Top - (at.Top ? Out : 0), r.Right + (at.Right ? Out : 0), r.Bottom + (at.Bottom ? Out : 0));
        float d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// The color behind the icon, light at the top left of the block and darker at the bottom right, as one: this is what
    /// makes keys belong together. False: not in a block and no color given, the key has its own glow.
    /// </summary>
    /// <param name="strength">1 is usual, less for a key that is off.</param>
    /// <param name="lit">The key is on or chosen.</param>
    public static bool Wash(Graphics g, Color own, double strength = 1, bool lit = false)
    {
        var at = Now;
        if (!at.Joined && at.Tint == null && !at.Bare) return false;
        var c = Tinted(own);
        var (x, y, w, h) = Whole;
        using var shape = Shape(new RectangleF(0, 0, Side, Side), Round);
        using (var dark = new SolidBrush(Ground)) g.FillPath(dark, shape);
        Color A(double a) => Color.FromArgb((int)Math.Clamp(lit ? 255 * Full : a * (.55 + .45 * Math.Min(1, strength)), 0, 255), c.R, c.G, c.B);
        using var brush = new LinearGradientBrush(new PointF(x - 1, y - 1), new PointF(x + w + 1, y + h + 1), A(From), A(To)) { WrapMode = WrapMode.TileFlipXY };
        g.FillPath(brush, shape);
        return true;
    }

    /// <summary>A calmer glow than the wash, for a key that tells something: the full color is for keys with an icon that does something.
    /// False: not in a block.</summary>
    public static bool Glow(Graphics g, Color own)
    {
        if (!Now.Joined && Now.Tint == null && !Now.Bare) return false;
        var (x, y, w, h) = Whole;
        using var shape = Shape(new RectangleF(0, 0, Side, Side), Round);
        FillGlow(g, shape, Tinted(own), new RectangleF(x, y, w, h));
        return true;
    }

    /// <summary>That glow in any shape; <paramref name="whole"/>: what it runs over, from the top left to the bottom right.</summary>
    public static void FillGlow(Graphics g, GraphicsPath shape, Color c, RectangleF whole)
    {
        using (var dark = new SolidBrush(Ground)) g.FillPath(dark, shape);
        using var brush = new LinearGradientBrush(new PointF(whole.X - 1, whole.Y - 1), new PointF(whole.Right + 1, whole.Bottom + 1), Color.FromArgb(CalmFrom, c), Color.FromArgb(CalmTo, c)) { WrapMode = WrapMode.TileFlipXY };
        g.FillPath(brush, shape);
    }

    /// <summary>The rim of a key or of the block it is in; nothing when the rims are off.</summary>
    public static void Rim(Graphics g, Color own, float width = 5)
    {
        if (Now.Bare) return;
        using var brush = new SolidBrush(Now.Joined || Now.Tint != null ? Tinted(own) : own);
        float inner = Edge + width / 2;
        using var path = Shape(new RectangleF(inner, inner, Side - 2 * inner, Side - 2 * inner), Round - 3 - width / 2);
        Around(path, inner);
        g.FillPath(brush, path);
    }

    /// <summary>The rim of a picture over several keys, <paramref name="wide"/> pixels with the gaps.</summary>
    public static void WideRim(Graphics g, Brush brush, float wide, float high = Side, float width = 5)
    {
        if (Now.Bare) return;
        float inner = Edge + width / 2;
        using (Use(BlockPlace.Alone))
        {
            using var path = Shape(new RectangleF(inner, inner, wide - 2 * inner, high - 2 * inner), Round - 3 - width / 2);
            Around(path, inner);
            g.FillPath(brush, path);
        }
    }

    /// <summary>Everything outside the shape up to the edge of the key, corners too: nothing of what is behind shows around the rim.</summary>
    private static void Around(GraphicsPath path, float inner)
    {
        var r = path.GetBounds();
        r.Inflate(inner + 1, inner + 1);
        path.FillMode = FillMode.Alternate;
        path.AddRectangle(r);
    }
}
