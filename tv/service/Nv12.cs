using System;
using System.Runtime.CompilerServices;

namespace Service
{
    // Where a video-plane frame sits in its buffers. Width and height are in pixels, the pitches
    // in bytes per row; the chroma plane is NV12 (interleaved U, V at half resolution).
    readonly struct PlaneGeometry
    {
        public readonly int W, H, YPitch, CPitch;
        public PlaneGeometry(int w, int h, int yPitch, int cPitch) { W = w; H = h; YPitch = yPitch; CPitch = cPitch; }
    }

    static class Nv12
    {
        // The largest plane the capture library writes (960×540), as Samsung's own code sizes it.
        public const int MaxW = 960, MaxH = 540;
        // Smaller than this is not a picture but a misread size.
        public const int MinW = 64, MinH = 36;

        public static bool TryResolve(int retW, int retH, int retYPitch, int retCPitch, int yBytes, int cBytes,
            ref int lastW, ref int lastH, out PlaneGeometry g)
        {
            g = default;
            int w = retW, h = retH;
            if (w == 0 && h == 0) { w = lastW; h = lastH; }
            if (w < MinW || w > MaxW || h < MinH || h > MaxH) return false;
            w &= ~1; h &= ~1;   // NV12 chroma covers 2×2 pixels
            int yPitch = retYPitch >= w ? retYPitch : w;
            int cPitch = retCPitch >= w ? retCPitch : w;
            if ((long)yPitch * h > yBytes || (long)cPitch * (h / 2) > cBytes) return false;
            lastW = w; lastH = h;
            g = new PlaneGeometry(w, h, yPitch, cPitch);
            return true;
        }

        public static void ToRgb(double yv, double u, double v, Span<byte> rgb)
        {
            double c = (yv - 16) * 1.164;
            double d = u - 128, e = v - 128;
            if (yv < 40)
            {
                double f = Math.Max(0, (yv - 16) / 24);
                d *= f * f; e *= f * f;
            }
            rgb[0] = Byte(c + 1.596 * e);
            rgb[1] = Byte(c - 0.392 * d - 0.813 * e);
            rgb[2] = Byte(c + 2.017 * d);
        }

        // R and B each depend on just two bytes. Generate their exact values
        // once, including the dark-pixel correction and rounding in ToRgb.
        private static class Channels
        {
            public static readonly byte[] Red = new byte[65536], Blue = new byte[65536];

            static Channels()
            {
                Span<byte> pixel = stackalloc byte[3];
                for (int y = 0; y < 256; y++)
                    for (int chroma = 0; chroma < 256; chroma++)
                    {
                        ToRgb(y, chroma, chroma, pixel);
                        Red[(y << 8) | chroma] = pixel[0];
                        Blue[(y << 8) | chroma] = pixel[2];
                    }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void WritePixel(int y, int u, int v, Span<byte> rgb, int offset)
        {
            int luma = y << 8;
            rgb[offset] = Channels.Red[luma | (v + 128)];
            rgb[offset + 2] = Channels.Blue[luma | (u + 128)];

            // Green uses both chroma components. Keep the coefficients in
            // thousandths and the dark correction in units of 1/24 squared.
            int c = y - 16;
            int fade = c >= 24 ? 576 : c <= 0 ? 0 : c * c;
            int green = (1164 * c + 500) * 576 - (392 * u + 813 * v) * fade;
            int g = green / 576000;
            if (green == g * 576000)
            {
                // Floating-point evaluation can round ties in either direction.
                ToRgb(y, u + 128, v + 128, rgb.Slice(offset, 3));
                return;
            }
            rgb[offset + 1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g);
        }

        private static byte Byte(double x) => (byte)Math.Max(0, Math.Min(255, Math.Round(x)));

    }
}
