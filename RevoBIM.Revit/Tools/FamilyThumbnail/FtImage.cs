using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace RevoBIM.Tools.FamilyThumbnail
{
    /// <summary>Post-processing of the exported view image: crop to content, resize or square canvas, save. Port of ft_image.py.</summary>
    public static class FtImage
    {
        /// <summary>BGRA bytes of a small copy of the image, for content detection.</summary>
        private static byte[] AnalysisBuffer(Bitmap src, int aw, int ah, out int stride)
        {
            using (var small = new Bitmap(src, aw, ah))
            {
                BitmapData data = small.LockBits(new Rectangle(0, 0, aw, ah), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try
                {
                    stride = Math.Abs(data.Stride);
                    var raw = new byte[stride * ah];
                    Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                    return raw;
                }
                finally
                {
                    small.UnlockBits(data);
                }
            }
        }

        /// <summary>
        /// Brings a line drawing down to size x size keeping its thin lines: each pixel takes the darkest pixel of the
        /// part of the picture it covers, and of half a pixel around it, where ordinary scaling would fade a one-pixel
        /// line to grey. A one-pixel line comes out solid, about two pixels wide. Never throws: the picture stays as it is.
        /// </summary>
        public static void KeepLines(string path, int size)
        {
            try
            {
                Bitmap output;
                using (var loaded = new Bitmap(path))
                using (var src = new Bitmap(loaded.Width, loaded.Height, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(src)) g.DrawImage(loaded, 0, 0, loaded.Width, loaded.Height);
                    int w = src.Width, h = src.Height;
                    if (w <= size && h <= size) return;
                    BitmapData data = src.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    var from = new byte[data.Stride * h];
                    int stride = data.Stride;
                    Marshal.Copy(data.Scan0, from, 0, from.Length);
                    src.UnlockBits(data);

                    var to = new byte[size * size * 4];
                    double fx = (double)w / size, fy = (double)h / size;
                    for (int y = 0; y < size; y++)
                    {
                        int y0 = Math.Max(0, (int)Math.Floor((y - 0.5) * fy)), y1 = Math.Min(h, (int)Math.Ceiling((y + 1.5) * fy));
                        for (int x = 0; x < size; x++)
                        {
                            int x0 = Math.Max(0, (int)Math.Floor((x - 0.5) * fx)), x1 = Math.Min(w, (int)Math.Ceiling((x + 1.5) * fx));
                            int best = -1, bestLight = int.MaxValue;
                            for (int sy = y0; sy < y1; sy++)
                                for (int sx = x0; sx < x1; sx++)
                                {
                                    int i = sy * stride + sx * 4;
                                    int light = from[i] * 11 + from[i + 1] * 59 + from[i + 2] * 30;
                                    if (light < bestLight) { bestLight = light; best = i; }
                                }
                            int o = (y * size + x) * 4;
                            if (best < 0) { to[o] = to[o + 1] = to[o + 2] = to[o + 3] = 255; continue; }
                            to[o] = from[best]; to[o + 1] = from[best + 1]; to[o + 2] = from[best + 2]; to[o + 3] = 255;
                        }
                    }
                    output = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                    BitmapData put = output.LockBits(new Rectangle(0, 0, size, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
                    for (int y = 0; y < size; y++) Marshal.Copy(to, y * size * 4, IntPtr.Add(put.Scan0, y * put.Stride), size * 4);
                    output.UnlockBits(put);
                }
                using (output) output.Save(path, ImageFormat.Png);
            }
            catch (Exception err)
            {
                FtCore.Swallowed("image.keep_lines", err);
            }
        }

        private static void Quality(Graphics g)
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        }

        /// <summary>
        /// Crops the exported image to its content and writes the final thumbnail. mode "resize": the crop keeps its own
        /// aspect ratio, long side = size. mode "square": a size x size canvas, content centred, the background continued
        /// row by row so a gradient background has no seams. False when the image has no content (nothing but background).
        /// </summary>
        public static bool Process(string srcPath, string dstPath, int size, string mode, string format)
        {
            using (var src = new Bitmap(srcPath))
            {
                int w = src.Width, h = src.Height;
                int aw, ah;
                FtLogic.AnalysisSize(w, h, 256, out aw, out ah);
                int stride;
                byte[] buf = AnalysisBuffer(src, aw, ah, out stride);
                List<int[]> refs;
                int[] bbox = FtLogic.ContentBBox(buf, aw, ah, stride, out refs, 14);
                int[] crop = FtLogic.CropRect(bbox, aw, ah, w, h);
                int cx = crop[0], cy = crop[1], cw = crop[2], ch = crop[3];
                FtCore.Log("image " + w + "x" + h + " bbox=" + (bbox == null ? "none" : bbox[0] + "," + bbox[1] + "," + bbox[2] + "," + bbox[3])
                           + " crop=" + cx + "," + cy + "," + cw + "," + ch);

                Bitmap output;
                if (mode == "square")
                {
                    int side = FtLogic.SquareSide(cw, ch);
                    using (var canvas = new Bitmap(side, side, PixelFormat.Format32bppArgb))
                    {
                        using (Graphics g = Graphics.FromImage(canvas))
                        {
                            int ox = (side - cw) / 2;
                            int oy = (side - ch) / 2;
                            for (int y = 0; y < side; y++)
                            {
                                int srcRow = Math.Max(0, Math.Min(h - 1, cy + (y - oy)));
                                int[] c = FtLogic.RowBackground(refs, srcRow, h);
                                using (var brush = new SolidBrush(Color.FromArgb(255, c[0], c[1], c[2])))
                                    g.FillRectangle(brush, 0, y, side, 1);
                            }
                            g.DrawImage(src, new Rectangle(ox, oy, cw, ch), cx, cy, cw, ch, GraphicsUnit.Pixel);
                        }
                        output = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                        using (Graphics g2 = Graphics.FromImage(output))
                        {
                            Quality(g2);
                            g2.DrawImage(canvas, new Rectangle(0, 0, size, size), 0, 0, side, side, GraphicsUnit.Pixel);
                        }
                    }
                }
                else
                {
                    int ow, oh;
                    FtLogic.ResizeDims(cw, ch, size, out ow, out oh);
                    output = new Bitmap(ow, oh, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(output))
                    {
                        Quality(g);
                        g.DrawImage(src, new Rectangle(0, 0, ow, oh), cx, cy, cw, ch, GraphicsUnit.Pixel);
                    }
                }
                using (output)
                {
                    output.Save(dstPath, string.Equals(format, "JPG", StringComparison.OrdinalIgnoreCase) ? ImageFormat.Jpeg : ImageFormat.Png);
                }
                return bbox != null;
            }
        }
    }
}
