using System;
using System.Collections.Generic;
using System.Threading;

namespace Service
{
    static partial class Program
    {
        private static void VideoPlaneTests()
        {
            ToRgbTests();
            ResolveTests();
            VideoPlaneLoopTests();
        }

        private static byte[] Rgb(double y, double u, double v)
        {
            var o = new byte[3];
            Nv12.ToRgb(y, u, v, o);
            return o;
        }

        private static bool Near(byte[] a, int r, int g, int b, int tol) =>
            Math.Abs(a[0] - r) <= tol && Math.Abs(a[1] - g) <= tol && Math.Abs(a[2] - b) <= tol;

        private static void ToRgbTests()
        {
            Check(Near(Rgb(235, 128, 128), 255, 255, 255, 1), "BT.601 limited: Y 235 is white");
            Check(Near(Rgb(16, 128, 128), 0, 0, 0, 0), "BT.601 limited: Y 16 is black");
            Check(Near(Rgb(81, 90, 240), 255, 0, 0, 3), "BT.601 limited: (81, 90, 240) is red");
            Check(Near(Rgb(145, 54, 34), 0, 255, 0, 3), "BT.601 limited: (145, 54, 34) is green");
            Check(Near(Rgb(41, 240, 110), 0, 0, 255, 3), "BT.601 limited: (41, 240, 110) is blue");
            var nearBlack = Rgb(20, 124, 129);
            Check(Math.Max(nearBlack[0], Math.Max(nearBlack[1], nearBlack[2])) - Math.Min(nearBlack[0], Math.Min(nearBlack[1], nearBlack[2])) <= 1,
                "near black the chroma offset of these planes (U 124, V 129) doesn't tint the color");
        }

        private static void ResolveTests()
        {
            int lw = 0, lh = 0;
            const int big = 518400;
            Check(!Nv12.TryResolve(0, 0, 0, 0, big, big, ref lw, ref lh, out _), "0×0 before any known size: not readable");
            Check(Nv12.TryResolve(960, 540, 960, 960, big, big, ref lw, ref lh, out var g) && g.W == 960 && g.H == 540 && g.YPitch == 960,
                "960×540 pitch 960 is read as is");
            Check(Nv12.TryResolve(0, 0, 0, 0, big, big, ref lw, ref lh, out g) && g.W == 960 && g.H == 540 && g.YPitch == 960 && g.CPitch == 960,
                "0×0 after a known size: the last size (TVs that report 0×0 every other call)");
            Check(Nv12.TryResolve(864, 480, 0, 1024, big, big, ref lw, ref lh, out g) && g.YPitch == 864 && g.CPitch == 1024,
                "a pitch under the width (not reported) is the width; a wider one that fits is used");
            Check(!Nv12.TryResolve(864, 480, 4096, 864, big, big, ref lw, ref lh, out _), "a pitch that doesn't fit the buffer is refused");
            Check(!Nv12.TryResolve(1920, 1080, 1920, 1920, big, big, ref lw, ref lh, out _), "a size larger than 960×540 is refused");
            Check(!Nv12.TryResolve(32, 540, 32, 32, big, big, ref lw, ref lh, out _), "a width under 64 is refused");
            Check(!Nv12.TryResolve(960, 540, 960, 960, 960 * 539, big, ref lw, ref lh, out _), "a frame larger than the Y buffer is refused");
            Check(Nv12.TryResolve(959, 539, 959, 959, big, big, ref lw, ref lh, out g) && g.W == 958 && g.H == 538,
                "odd sizes are rounded down to even (NV12 chroma covers 2×2)");
        }

        // A 960×540 NV12 plane: luma rises left to right (16 → 216), neutral chroma; padding bytes
        // (pitch > width) hold 255 so reading them shows.
        private static (byte[] y, byte[] uv) Plane(int w, int h, int pitch)
        {
            var y = new byte[pitch * h];
            var uv = new byte[pitch * h / 2];
            for (int r = 0; r < h; r++)
                for (int x = 0; x < pitch; x++)
                    y[r * pitch + x] = x < w ? (byte)(16 + x * 200 / w) : (byte)255;
            for (int r = 0; r < h / 2; r++)
                for (int x = 0; x < pitch; x++)
                    uv[r * pitch + x] = x < w ? (byte)128 : (byte)255;
            return (y, uv);
        }

        // Answers a scripted list of codes; the last one repeats. Cancels the token after `cancelAfter` calls.
        private sealed class FakePlane : IVideoPlaneSource
        {
            private readonly int[] _codes;
            private readonly (int w, int h) _size;
            private readonly byte[] _y, _c;
            private readonly CancellationTokenSource _cts;
            private readonly int _cancelAfter;
            public int Calls;
            public readonly List<string> Requests = new List<string>();

            public FakePlane(int[] codes, (int w, int h) size, CancellationTokenSource cts, int cancelAfter)
            {
                _codes = codes; _size = size; _cts = cts; _cancelAfter = cancelAfter;
                (_y, _c) = Plane(960, 540, 960);
            }

            public ReadOnlySpan<byte> Y => _y;
            public ReadOnlySpan<byte> C => _c;

            public int Capture(int width, int height, out int retW, out int retH, out int retYPitch, out int retCPitch)
            {
                int rc = _codes[Math.Min(Calls, _codes.Length - 1)];
                Requests.Add(width + "x" + height);
                Calls++;
                if (Calls >= _cancelAfter) _cts.Cancel();
                retW = _size.w; retH = _size.h; retYPitch = _size.w; retCPitch = _size.w;
                return rc;
            }
        }

        private static readonly VideoPlaneCapture.Timing Fast = new VideoPlaneCapture.Timing { FrameMs = 0, IdleMs = 0, BlankAfterMs = 0, MaxErrors = 5 };

        private sealed class TestSink : IFrameSink
        {
            private readonly byte[] _pixels;
            public readonly List<byte[]> Frames = new List<byte[]>();
            public TestSink(VideoPlaneCapture.Timing t) => _pixels = new byte[t.OutputWidth * t.OutputHeight * 3];
            public Span<byte> Pixels => _pixels;
            public void WriteNv12(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g) => throw new NotSupportedException();
            public void Black() => Pixels.Clear();
            public void Publish() => Frames.Add(Pixels.ToArray());
        }

        private static (bool clean, CaptureStatus status, List<byte[]> frames, FakePlane plane) RunPlane(int[] codes, (int, int) size, int cancelAfter, VideoPlaneCapture.Timing timing = null)
        {
            var cts = new CancellationTokenSource();
            var plane = new FakePlane(codes, size, cts, cancelAfter);
            var status = new CaptureStatus();
            var sink = new TestSink(timing ?? Fast);
            bool clean = VideoPlaneCapture.Run(plane, sink, (e, d) => { }, status, cts.Token, timing ?? Fast);
            return (clean, status, sink.Frames, plane);
        }

        private static bool IsBlack(byte[] f) => f.AsSpan().IndexOfAnyExcept((byte)0) < 0;

        private static void VideoPlaneLoopTests()
        {
            using var stop = new CancellationTokenSource();
            var probe = new FakePlane(new[] { 0 }, (240, 136), stop, 10);
            var timing = new VideoPlaneCapture.Timing { Width = 240, Height = 136 };
            double ms = VideoPlaneCapture.Measure(probe, timing, stop.Token, out string info);
            Check(double.IsFinite(ms) && info.Contains("240×136") && probe.Calls == 6 &&
                probe.Requests.TrueForAll(r => r == "240x136"), "auto measures six frames at chosen size");
            var unavailable = new FakePlane(new[] { -4 }, (240, 136), stop, 10);
            Check(double.IsInfinity(VideoPlaneCapture.Measure(unavailable, timing, stop.Token, out _)),
                "auto excludes protected video");
            var r = RunPlane(new[] { 0, 0, 0 }, (960, 540), 3);
            Check(r.clean && r.frames.Count == 3 && !IsBlack(r.frames[0]), "rc 0: every call gives a frame; a cancelled token is a clean stop");
            Check(StatusJson.Build(r.status.WriteJson).Contains("\"state\":\"running\""), "frames set the state running");

            Check(r.plane.Requests.TrueForAll(size => size == "320x180"), "request 320x180 even when firmware returns 960x540");
            using var report = System.Text.Json.JsonDocument.Parse(StatusJson.Build(r.status.WriteJson));
            var stats = report.RootElement;
            Check(stats.GetProperty("requestWidth").GetInt32() == 320 && stats.GetProperty("requestHeight").GetInt32() == 180
                && stats.GetProperty("width").GetInt32() == 960 && stats.GetProperty("height").GetInt32() == 540,
                "diagnostics distinguish requested and received dimensions");
            r = RunPlane(new[] { -1, 0, -1, -1, -1, 0, -22, 0 }, (320, 180), 8);
            Check(r.plane.Requests.Count == 8 && r.plane.Requests.TrueForAll(size => size == "320x180"),
                "no larger request on startup, menu gaps or errors");

            r = RunPlane(new[] { 0, -1, -1 }, (960, 540), 3);
            Check(r.clean && r.frames.Count == 3 && !IsBlack(r.frames[0]) && IsBlack(r.frames[1]) && IsBlack(r.frames[2]),
                "rc -1 (no picture): send black, it isn't a failure");

            r = RunPlane(new[] { 0, -1 }, (960, 540), 4, new VideoPlaneCapture.Timing { FrameMs = 0, IdleMs = 0, BlankAfterMs = 60_000, MaxErrors = 5 });
            Check(r.clean && r.frames.Count == 1, "rc -1 for less than BlankAfterMs keeps the last picture (short gaps during playback)");

            r = RunPlane(new[] { -1 }, (960, 540), 50);
            Check(r.clean && r.plane.Calls == 50, "rc -1 for a long time (a menu) never fails the run");

            r = RunPlane(new[] { -4 }, (960, 540), 20);
            Check(r.clean && r.frames.Count > 0 && IsBlack(r.frames[r.frames.Count - 1]), "rc -4 (protected video): dark, not a failure");

            r = RunPlane(new[] { -95 }, (960, 540), 100);
            Check(!r.clean && r.status.Failure == CaptureFailure.Library && r.plane.Calls == 1, "rc -95: fails at once as Library (the implementation isn't loaded)");

            r = RunPlane(new[] { -7 }, (960, 540), 100);
            Check(!r.clean && r.status.Failure == CaptureFailure.Hardware && r.plane.Calls == 5, "MaxErrors other errors in a row fail the run as Hardware");

            r = RunPlane(new[] { -7, -7, -7, -7, 0, -7, -7, -7, -7, 0 }, (960, 540), 10);
            Check(r.clean, "a frame resets the error count");

            r = RunPlane(new[] { 0 }, (2000, 2000), 100);
            Check(!r.clean && r.status.Failure == CaptureFailure.Hardware && r.plane.Calls == 5 && r.frames.TrueForAll(IsBlack),
                "rc 0 with a size that can't be read: never read, output stays black, and MaxErrors of them fail the run");
        }
    }
}
