using System;

namespace Service
{
    static class VideoImage
    {
        public static byte[] Resize(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g, int width, int height)
        {
            var rgb = new byte[width * height * 3];
            ResizeInto(y, uv, g, width, height, rgb);
            return rgb;
        }

        // Finish reading both native planes before the next capture overwrites them.
        public static void ResizeInto(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g,
            int width, int height, Span<byte> rgb)
        {
            if (rgb.Length != width * height * 3) throw new ArgumentException("RGB buffer size");
            if (width == g.W && height == g.H - 1)
            {
                ConvertAligned(y, uv, g, rgb);
                return;
            }
            ResizeArea(y, uv, g, width, height, rgb);
        }

        // For 240x136 -> 240x135 the area filter maps every row to itself except
        // the last two, which share chroma and contribute equal luma to row 134.
        private static void ConvertAligned(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g, Span<byte> rgb)
        {
            int dst = 0;
            for (int row = 0; row < g.H - 2; row++)
            {
                int src = row * g.YPitch, chroma = (row / 2) * g.CPitch;
                for (int x = 0; x < g.W; x += 2)
                {
                    int u = uv[chroma + x] - 128, v = uv[chroma + x + 1] - 128;
                    Nv12.WritePixel(y[src + x], u, v, rgb, dst);
                    Nv12.WritePixel(y[src + x + 1], u, v, rgb, dst + 3);
                    dst += 6;
                }
            }
            int last = (g.H - 2) * g.YPitch, pair = (g.H / 2 - 1) * g.CPitch;
            for (int x = 0; x < g.W; x++)
            {
                double luma = (y[last + x] + y[last + g.YPitch + x]) * 0.5;
                Nv12.ToRgb(luma, uv[pair + (x & ~1)], uv[pair + (x | 1)], rgb.Slice(dst, 3));
                dst += 3;
            }
        }

        internal static void ResizeArea(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g,
            int width, int height, Span<byte> rgb)
        {
            int offset = 0;
            for (int row = 0; row < height; row++)
            {
                int top = row * g.H / height;
                int bottom = Math.Max(top + 1, (row + 1) * g.H / height);
                for (int col = 0; col < width; col++)
                {
                    int left = col * g.W / width;
                    int right = Math.Max(left + 1, (col + 1) * g.W / width);
                    int sy = 0, su = 0, sv = 0;
                    for (int j = top; j < bottom; j++)
                    {
                        var line = y.Slice(j * g.YPitch + left, right - left);
                        int i = 0;
                        for (; i <= line.Length - 4; i += 4)
                            sy += line[i] + line[i + 1] + line[i + 2] + line[i + 3];
                        for (; i < line.Length; i++) sy += line[i];
                    }

                    // Read each NV12 pair once per cell. At odd cell boundaries only
                    // part of its 2x2 area belongs to this pixel (15x15 at 960x540).
                    for (int j = top & ~1; j < bottom; j += 2)
                    {
                        int rows = Math.Min(bottom, j + 2) - Math.Max(top, j);
                        int start = (j / 2) * g.CPitch;
                        int u = 0, v = 0;
                        int first = start + (left & ~1);
                        int end = start + right;
                        for (int i = first; i < end; i += 2)
                        {
                            u += uv[i];
                            v += uv[i + 1];
                        }
                        // Double the full pairs, subtract the uncovered columns.
                        u *= 2;
                        v *= 2;
                        if ((left & 1) != 0) { u -= uv[first]; v -= uv[first + 1]; }
                        if ((right & 1) != 0) { u -= uv[end - 1]; v -= uv[end]; }
                        su += rows * u;
                        sv += rows * v;
                    }
                    double count = (right - left) * (bottom - top);
                    Nv12.ToRgb(sy / count, su / count, sv / count, rgb.Slice(offset, 3));
                    offset += 3;
                }
            }
        }
    }
}
