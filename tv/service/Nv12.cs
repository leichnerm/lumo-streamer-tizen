using System;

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

        private static byte Byte(double x) => (byte)Math.Max(0, Math.Min(255, Math.Round(x)));

    }
}
