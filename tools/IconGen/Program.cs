using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

// Draws the SupOCR application icon and packs a multi-resolution .ico.
//
// The geometry is a real vector description, not a downscaled screenshot: two heavy cue
// bars for the bitmap subtitle, a conversion mark, then thin text lines for the result.
// Small sizes get a thicker arrangement of the same idea, because at 16 px the faithful
// version collapses into sub-pixel slivers and reads as mud in the taskbar.

const float Canvas = 256f;

string outDir = args.Length > 0
    ? args[0]
    : Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "SupOCR.App", "Assets");

outDir = Path.GetFullPath(outDir);
Directory.CreateDirectory(outDir);

int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
var frames = new List<byte[]>();

foreach (int size in sizes)
{
    using var bmp = Draw(size);
    bmp.Save(Path.Combine(outDir, $"supocr-{size:000}.png"), ImageFormat.Png);

    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    frames.Add(ms.ToArray());
}

string icoPath = Path.Combine(outDir, "supocr.ico");

using (var fs = File.Create(icoPath))
using (var bw = new BinaryWriter(fs))
{
    // PNG-compressed frames inside the icon container: Vista and later read them directly,
    // and every size stays lossless instead of being resampled from one bitmap.
    bw.Write((ushort)0);
    bw.Write((ushort)1);
    bw.Write((ushort)sizes.Length);

    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
        bw.Write(dim);
        bw.Write(dim);
        bw.Write((byte)0);
        bw.Write((byte)0);
        bw.Write((ushort)1);
        bw.Write((ushort)32);
        bw.Write((uint)frames[i].Length);
        bw.Write((uint)offset);
        offset += frames[i].Length;
    }

    foreach (var frame in frames) bw.Write(frame);
}

Console.WriteLine($"ico: {new FileInfo(icoPath).Length} bytes, {sizes.Length} frames");
Console.WriteLine(icoPath);

static Bitmap Draw(int size)
{
    var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);

    using (var g = Graphics.FromImage(bmp))
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        float k = size / Canvas;

        // Ground. Composed OCR pages are #1A1A1A, so the icon belongs to the same family.
        var groundRect = new RectangleF(8 * k, 8 * k, 240 * k, 240 * k);
        using (var ground = new LinearGradientBrush(
            groundRect, Color.FromArgb(255, 36, 44, 59), Color.FromArgb(255, 13, 16, 22), 52f))
        {
            Fill(g, ground, 8 * k, 8 * k, 240 * k, 240 * k, 54 * k);
        }

        // Three shapes and nothing else. The earlier drafts packed a label column, a
        // conversion arrow and three text weights into 256 px, which at taskbar size read
        // as noise. A subtitle is just stacked bars; that is the whole mark.
        var ink = Color.FromArgb(255, 248, 250, 252);
        var accent = Color.FromArgb(255, 90, 209, 244);

        // Two cue bars: a long line over a shorter one, the way dialogue is set.
        using (var b = new SolidBrush(ink))
        {
            Fill(g, b, 44 * k, 68 * k, 168 * k, 40 * k, 10 * k);
            Fill(g, b, 44 * k, 124 * k, 112 * k, 40 * k, 10 * k);
        }

        // One accent rule underneath, standing for the text that comes out of the picture.
        using (var b = new SolidBrush(accent))
        {
            Fill(g, b, 44 * k, 190 * k, 168 * k, 16 * k, 8 * k);
        }
    }

    return bmp;
}

static GraphicsPath Round(float x, float y, float w, float h, float r)
{
    var p = new GraphicsPath();
    if (r <= 0f)
    {
        p.AddRectangle(new RectangleF(x, y, w, h));
        return p;
    }

    float d = r * 2f;
    p.AddArc(x, y, d, d, 180, 90);
    p.AddArc(x + w - d, y, d, d, 270, 90);
    p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
    p.AddArc(x, y + h - d, d, d, 90, 90);
    p.CloseFigure();
    return p;
}

static void Fill(Graphics g, Brush brush, float x, float y, float w, float h, float r)
{
    using var path = Round(x, y, w, h, r);
    g.FillPath(brush, path);
}

