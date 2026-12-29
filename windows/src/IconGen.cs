using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace AudioForgeTools
{
    internal static class IconGen
    {
        private static int Main(string[] args)
        {
            if (args == null || args.Length < 1)
            {
                Console.Error.WriteLine("Usage: IconGen.exe <out.ico> [out.png]");
                return 1;
            }
            string outPath = args[0];
            string dir = Path.GetDirectoryName(outPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            int[] sizes = new int[] { 16, 32, 48, 256 };
            List<byte[]> pngFrames = new List<byte[]>();
            for (int i = 0; i < sizes.Length; i++)
            {
                pngFrames.Add(RenderIconPng(sizes[i]));
            }

            WriteIcoFile(outPath, sizes, pngFrames);

            if (args.Length >= 2 && !string.IsNullOrWhiteSpace(args[1]))
            {
                string pngOut = args[1];
                string pngDir = Path.GetDirectoryName(pngOut);
                if (!string.IsNullOrEmpty(pngDir) && !Directory.Exists(pngDir))
                {
                    Directory.CreateDirectory(pngDir);
                }
                File.WriteAllBytes(pngOut, pngFrames[pngFrames.Count - 1]);
            }
            return 0;
        }

        private static byte[] RenderIconPng(int size)
        {
            using (Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);

                float pad = Math.Max(1f, size * 0.055f);
                float w = size - pad * 2f;
                float r = Math.Max(3f, w * 0.24f);

                using (GraphicsPath bgPath = CreateRoundedRect(pad, pad, w, w, r))
                using (LinearGradientBrush bgBrush = new LinearGradientBrush(
                    new PointF(0, 0),
                    new PointF(size, size),
                    Color.FromArgb(255, 19, 30, 52),
                    Color.FromArgb(255, 10, 14, 22)))
                using (Pen borderPen = new Pen(Color.FromArgb(255, 45, 72, 114), Math.Max(1f, size * 0.032f)))
                {
                    g.FillPath(bgBrush, bgPath);
                    g.DrawPath(borderPen, bgPath);
                }

                // Subtle radial cyan aura behind waveform
                if (size >= 32)
                {
                    float gPad = size * 0.18f;
                    using (SolidBrush aura = new SolidBrush(Color.FromArgb(34, 14, 165, 233)))
                    {
                        g.FillEllipse(aura, gPad, gPad, size - gPad * 2f, size - gPad * 2f);
                    }
                }

                // 7 stylized audio waveform equalizer bars (cyan -> electric blue -> emerald)
                float[] heights = new float[] { 0.24f, 0.48f, 0.34f, 0.66f, 0.42f, 0.56f, 0.26f };
                float barCount = heights.Length;
                float innerLeft = size * 0.19f;
                float innerW = size * 0.62f;
                float slot = innerW / barCount;
                float barW = Math.Max(1.4f, slot * 0.58f);
                float cy = size * 0.54f;

                for (int i = 0; i < heights.Length; i++)
                {
                    float bh = Math.Max(2f, size * heights[i]);
                    float bx = innerLeft + i * slot + (slot - barW) * 0.5f;
                    float by = cy - bh * 0.5f;
                    float br = Math.Max(0.8f, barW * 0.48f);

                    Color c1 = (i % 2 == 0)
                        ? Color.FromArgb(255, 14, 165, 233)
                        : Color.FromArgb(255, 16, 185, 129);
                    Color c2 = Color.FromArgb(255, 59, 130, 246);

                    using (GraphicsPath bp = CreateRoundedRect(bx, by, barW, bh, br))
                    using (LinearGradientBrush bb = new LinearGradientBrush(
                        new PointF(bx, by),
                        new PointF(bx, by + bh),
                        c1, c2))
                    {
                        g.FillPath(bb, bp);
                    }
                }

                // Top compression inward chevrons (represents multi-target audio shrinking)
                if (size >= 32)
                {
                    float y = size * 0.18f;
                    float mid = size * 0.50f;
                    float span = size * 0.16f;
                    float tip = size * 0.055f;
                    using (Pen cp = new Pen(Color.FromArgb(230, 56, 189, 248), Math.Max(1.4f, size * 0.032f)))
                    {
                        cp.StartCap = LineCap.Round;
                        cp.EndCap = LineCap.Round;
                        cp.LineJoin = LineJoin.Round;
                        // Left inward arrow ->
                        g.DrawLine(cp, mid - span - tip, y, mid - tip * 0.8f, y);
                        g.DrawLine(cp, mid - tip * 1.9f, y - tip * 0.85f, mid - tip * 0.8f, y);
                        g.DrawLine(cp, mid - tip * 1.9f, y + tip * 0.85f, mid - tip * 0.8f, y);
                        // Right inward arrow <-
                        g.DrawLine(cp, mid + span + tip, y, mid + tip * 0.8f, y);
                        g.DrawLine(cp, mid + tip * 1.9f, y - tip * 0.85f, mid + tip * 0.8f, y);
                        g.DrawLine(cp, mid + tip * 1.9f, y + tip * 0.85f, mid + tip * 0.8f, y);
                    }
                }

                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        private static GraphicsPath CreateRoundedRect(float x, float y, float w, float h, float r)
        {
            GraphicsPath path = new GraphicsPath();
            float d = Math.Min(r * 2f, Math.Min(w, h));
            if (d <= 0.1f)
            {
                path.AddRectangle(new RectangleF(x, y, w, h));
                return path;
            }
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + w - d, y, d, d, 270, 90);
            path.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            path.AddArc(x, y + h - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static void WriteIcoFile(string path, int[] sizes, List<byte[]> pngFrames)
        {
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            using (BinaryWriter bw = new BinaryWriter(fs))
            {
                bw.Write((ushort)0);
                bw.Write((ushort)1);
                bw.Write((ushort)sizes.Length);

                int offset = 6 + (16 * sizes.Length);
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte dim = sizes[i] >= 256 ? (byte)0 : (byte)sizes[i];
                    bw.Write(dim);
                    bw.Write(dim);
                    bw.Write((byte)0);
                    bw.Write((byte)0);
                    bw.Write((ushort)1);
                    bw.Write((ushort)32);
                    bw.Write((uint)pngFrames[i].Length);
                    bw.Write((uint)offset);
                    offset += pngFrames[i].Length;
                }

                for (int i = 0; i < pngFrames.Count; i++)
                {
                    bw.Write(pngFrames[i]);
                }
            }
        }
    }
}
