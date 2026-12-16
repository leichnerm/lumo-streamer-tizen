using System;

namespace Service
{
    static class VideoImage
    {
        public const int MinSize = 8, MaxSize = 256;

        // Geometry has already passed TryResolve. Finish reading both planes before the
        // next capture overwrites them. Only the resulting RGB array crosses threads.
        public static byte[] Resize(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g, int width, int height)
        {
            var rgb = new byte[width * height * 3];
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
                        int luma = j * g.YPitch;
                        int chroma = (j / 2) * g.CPitch;
                        for (int i = left; i < right; i++)
                        {
                            sy += y[luma + i];
                            // Weight shared chroma by the pixels inside this cell, even
                            // when a boundary splits a 2x2 block (e.g. 15x15 cells).
                            int c = chroma + (i & ~1);
                            su += uv[c];
                            sv += uv[c + 1];
                        }
                    }
                    double count = (right - left) * (bottom - top);
                    Nv12EdgeSampler.ToRgb(sy / count, su / count, sv / count, rgb.AsSpan(offset, 3));
                    offset += 3;
                }
            }
            return rgb;
        }
    }
}
