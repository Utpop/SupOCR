<#
    Draws the SupOCR icon at every size Windows asks for and packs a multi-resolution .ico.
    The drawing is C# rather than PowerShell because PowerShell's argument-mode parsing turns
    `New-Object Type(8 * $k, ...)` into an array and every constructor call fails silently
    enough to still emit a plausible-looking file. Compiled once, run once.
#>
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class SupOcrIcon
{
    const float W = 256f;

    static GraphicsPath Round(float x, float y, float w, float h, float r)
    {
        var p = new GraphicsPath();
        if (r <= 0f) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
        float d = r * 2f;
        p.AddArc(x, y, d, d, 180, 90);
        p.AddArc(x + w - d, y, d, d, 270, 90);
        p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
        p.AddArc(x, y + h - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static void Fill(Graphics g, Brush b, float x, float y, float w, float h, float r)
    {
        using (var p = Round(x, y, w, h, r)) g.FillPath(b, p);
    }

    static void Triangle(Graphics g, Brush b, PointF a, PointF c, PointF d)
    {
        using (var p = new GraphicsPath())
        {
            p.AddPolygon(new[] { a, c, d });
            g.FillPath(b, p);
        }
    }

    public static Bitmap Draw(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.Clear(Color.Transparent);

            float k = size / W;

            // Ground: the composed pages are #1A1A1A, so the icon belongs to the same family.
            using (var groundRect = new RectangleF(8 * k, 8 * k, 240 * k, 240 * k))
            using (var ground = new LinearGradientBrush(groundRect,
                       Color.FromArgb(255, 36, 44, 59), Color.FromArgb(255, 13, 16, 22), 52f))
            {
                Fill(g, ground, 8 * k, 8 * k, 240 * k, 240 * k, 54 * k);
            }

            Color flowTop = Color.FromArgb(255, 111, 230, 255);
            Color flowBottom = Color.FromArgb(255, 42, 166, 216);
            Color ink = Color.FromArgb(255, 244, 247, 251);

            // Below 32 px the real geometry collapses into sub-pixel slivers, so the small
            // sizes use a thicker arrangement of the same idea: one bitmap bar, a fat arrow,
            // one text line. Icon slots are 16 and 24 px; a faithful downscale is mud there.
            bool small = size <= 32;

            if (small)
            {
                using (var b = new SolidBrush(ink))
                {
                    Fill(g, b, 40 * k, 52 * k, 176 * k, 46 * k, 10 * k);
                }

                using (var flowRect = new RectangleF(0, 108 * k, size, 90 * k))
                using (var flow = new LinearGradientBrush(flowRect, flowTop, flowBottom, 90f))
                {
                    Fill(g, flow, 114 * k, 114 * k, 28 * k, 34 * k, 6 * k);
                    Triangle(g, flow,
                        new PointF(92 * k, 140 * k),
                        new PointF(164 * k, 140 * k),
                        new PointF(128 * k, 184 * k));
                }

                using (var b = new SolidBrush(ink))
                {
                    Fill(g, b, 70 * k, 198 * k, 116 * k, 24 * k, 12 * k);
                }
            }
            else
            {
                using (var b = new SolidBrush(ink))
                {
                    // Two cue bars, the way a PGS cue actually renders: heavy, tight blocks.
                    Fill(g, b, 48 * k, 44 * k, 160 * k, 30 * k, 6 * k);
                    Fill(g, b, 84 * k, 84 * k, 88 * k, 30 * k, 6 * k);
                }

                // The conversion mark: picture above, text below.
                using (var flowRect = new RectangleF(0, 128 * k, size, 54 * k))
                using (var flow = new LinearGradientBrush(flowRect, flowTop, flowBottom, 90f))
                {
                    Fill(g, flow, 121 * k, 128 * k, 14 * k, 20 * k, 0);
                    Triangle(g, flow,
                        new PointF(100 * k, 146 * k),
                        new PointF(156 * k, 146 * k),
                        new PointF(128 * k, 182 * k));
                }

                using (var b = new SolidBrush(Color.FromArgb(235, ink)))
                {
                    Fill(g, b, 58 * k, 194 * k, 140 * k, 14 * k, 7 * k);
                }

                using (var b = new SolidBrush(Color.FromArgb(140, ink)))
                {
                    Fill(g, b, 98 * k, 218 * k, 60 * k, 14 * k, 7 * k);
                }
            }
        }
        return bmp;
    }

    public static string Build(string outDir)
    {
        Directory.CreateDirectory(outDir);

        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
        var frames = new List<byte[]>();

        foreach (int s in sizes)
        {
            using (var bmp = Draw(s))
            {
                bmp.Save(Path.Combine(outDir, "supocr-" + s.ToString("000") + ".png"), ImageFormat.Png);
                using (var ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    frames.Add(ms.ToArray());
                }
            }
        }

        // PNG-compressed frames inside the container: Vista and later read them directly and
        // every size stays lossless instead of being resampled from one bitmap.
        string icoPath = Path.Combine(outDir, "supocr.ico");
        using (var fs = File.Create(icoPath))
        using (var bw = new BinaryWriter(fs))
        {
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

            foreach (var f in frames) bw.Write(f);
        }

        return icoPath + "|" + new FileInfo(icoPath).Length + "|" + sizes.Length;
    }
}
'@ -ReferencedAssemblies System.Drawing

$out = Join-Path $PSScriptRoot "..\src\SupOCR.App\Assets"
$result = [SupOcrIcon]::Build($out)
$parts = $result -split '\|'
Write-Output ("ico: {0} bytes, {1} frames -> {2}" -f $parts[1], $parts[2], $parts[0])
