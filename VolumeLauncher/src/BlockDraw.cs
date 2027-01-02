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
    /// <param name="full">As strong as the wash, for a key that belongs with the icons around it.</param>
    public static void FillGlow(Graphics g, GraphicsPath shape, Color c, RectangleF whole, bool full = false)
    {
        using (var dark = new SolidBrush(Ground)) g.FillPath(dark, shape);
        using var brush = new LinearGradientBrush(new PointF(whole.X - 1, whole.Y - 1), new PointF(whole.Right + 1, whole.Bottom + 1), Color.FromArgb(full ? From : CalmFrom, c), Color.FromArgb(full ? To : CalmTo, c)) { WrapMode = WrapMode.TileFlipXY };
        g.FillPath(brush, shape);
    }

    /// <summary>The rim of a key or of the block it is in; nothing when the rims are off.</summary>
    public static void Rim(Graphics g, Color own, float width = 5)
    {
        if (Now.Bare) return;
        using var brush = new SolidBrush(Now.Frame ?? (Now.Joined || Now.Tint != null ? Tinted(own) : own));
        var offset = g.PixelOffsetMode;
        g.PixelOffsetMode = PixelOffsetMode.Half; // else the rim is a pixel wider at the left and the top
        try { Rim(g, brush, width); } finally { g.PixelOffsetMode = offset; }
    }
    private static void Rim(Graphics g, Brush brush, float width)
    {
        if (Now.Thin) { ThinLine(g, brush, Side, Side); return; }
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
        var offset = g.PixelOffsetMode;
        g.PixelOffsetMode = PixelOffsetMode.Half; // as in Rim
        using (Use(BlockPlace.Alone with { Thin = Now.Thin }))
        {
            if (Now.Thin) ThinLine(g, brush, wide, high);
            else
            {
                using var path = Shape(new RectangleF(inner, inner, wide - 2 * inner, high - 2 * inner), Round - 3 - width / 2);
                Around(path, inner);
                g.FillPath(brush, path);
            }
        }
        g.PixelOffsetMode = offset;
    }

    private static void ThinLine(Graphics g, Brush brush, float wide, float high)
    {
        using var outside = Shape(new RectangleF(0, 0, wide, high), Round);
        using var line = (GraphicsPath)outside.Clone();
        using (var inside = Shape(new RectangleF(Line, Line, wide - 2 * Line, high - 2 * Line), Round - Line)) line.AddPath(inside, false);
        line.FillMode = FillMode.Alternate;
        Around(outside, 0);
        g.FillPath(Brushes.Black, outside);
        g.FillPath(brush, line);
    }

    static partial void InkPng(ref string png, Color ink, bool rim)
    {
        using var from = new Bitmap(new MemoryStream(Convert.FromBase64String(png)));
        using var b = new Bitmap(from.Width, from.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(b)) g.DrawImage(from, 0, 0, from.Width, from.Height);
        // Not the rim itself: that is grey, and it would get some of the color.
        int skip = rim ? 11 * b.Width / Side : 0;
        var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), System.Drawing.Imaging.ImageLockMode.ReadWrite, b.PixelFormat);
        var points = new byte[data.Stride * data.Height];
        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, points, 0, points.Length);
        double[] to = [ink.B * .8 + 51, ink.G * .8 + 51, ink.R * .8 + 51];
        for (int y = skip; y < b.Height - skip; y++)
            for (int x = skip; x < b.Width - skip; x++)
            {
                int at = y * data.Stride + x * 4;
                int low = Math.Min(points[at], Math.Min(points[at + 1], points[at + 2])), high = Math.Max(points[at], Math.Max(points[at + 1], points[at + 2]));
                if (points[at + 3] == 0 || high - low > 48) continue;
                double white = rim ? Math.Clamp((low - 90) / 165.0, 0, 1) : low / 255.0;
                for (int i = 0; i < 3 && white > 0; i++) points[at + i] = (byte)(points[at + i] * (1 - white) + to[i] * low / 255 * white);
            }
        System.Runtime.InteropServices.Marshal.Copy(points, 0, data.Scan0, points.Length);
        b.UnlockBits(data);
        using var ms = new MemoryStream();
        b.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        png = Convert.ToBase64String(ms.ToArray());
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
