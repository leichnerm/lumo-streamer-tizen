using System;

namespace Service
{
    static class VideoImage
    {
        public const int Width = 64, Height = 36, Bytes = Width * Height * 3;

        // Geometry has already passed TryResolve. Finish reading both planes before the
        // next capture overwrites them. Only the resulting RGB array crosses threads.
        public static byte[] Resize(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g)
        {
            var rgb = new byte[Bytes];
            int offset = 0;
            for (int row = 0; row < Height; row++)
            {
                int top = row * g.H / Height;
                int bottom = Math.Max(top + 1, (row + 1) * g.H / Height);
                for (int col = 0; col < Width; col++)
                {
                    int left = col * g.W / Width;
                    int right = Math.Max(left + 1, (col + 1) * g.W / Width);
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
                    Nv12.ToRgb(sy / count, su / count, sv / count, rgb.AsSpan(offset, 3));
                    offset += 3;
                }
            }
            return rgb;
        }
    }
}
