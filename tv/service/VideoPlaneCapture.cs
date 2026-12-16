using System;
using System.Threading;
using static System.FormattableString;

namespace Service
{
    // One capture of the TV's video plane (SecVideoPlane on a TV, a fake in the tests).
    interface IVideoPlaneSource
    {
        // Captures a frame into Y / C. Returns the library's code (see VideoPlaneCapture) and the
        // geometry fields it filled in; on an error they are whatever it left there.
        int Capture(int width, int height, out int retW, out int retH, out int retYPitch, out int retCPitch);
        ReadOnlySpan<byte> Y { get; }
        ReadOnlySpan<byte> C { get; }
    }

    interface IFrameSink
    {
        // Writable until Publish transfers ownership to the sender.
        Span<byte> Pixels { get; }
        void WriteNv12(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g);
        void Black();
        void Publish();
    }

    static class VideoPlaneCapture
    {
        public const int NoPicture = -1, Protected = -4, NotImplemented = -95;

        public sealed class Timing
        {
            public int Width = 320, Height = 180;
            public bool Nv12Output;
            public int OutputWidth = 64, OutputHeight = 36;
            public int FrameMs = 33;       // target ~30 fps including capture and conversion
            public int IdleMs = 300;       // poll while there is no picture
            public int BlankAfterMs = 700; // without a frame for this long send black
            public int MaxErrors = 50;     // errors in a row that end the run
        }

        // Probe sequentially. Never call two native scalers at the same time.
        public static double Measure(IVideoPlaneSource source, Timing timing, CancellationToken token, out string result)
        {
            result = "нет видео";
            if (source == null) return double.PositiveInfinity;
            int w = 0, h = 0, valid = 0;
            var scratch = timing.Nv12Output ? null : new byte[timing.OutputWidth * timing.OutputHeight * 3];
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < 6 && !token.IsCancellationRequested; i++)
            {
                int rc = source.Capture(timing.Width, timing.Height, out int rw, out int rh, out int yp, out int cp);
                if (rc != 0)
                {
                    result = $"код {rc}";
                    if (rc == NoPicture && valid > 0) continue;
                    return double.PositiveInfinity;
                }
                if (!Nv12.TryResolve(rw, rh, yp, cp, source.Y.Length, source.C.Length, ref w, ref h, out var g))
                {
                    result = "формат недоступен";
                    return double.PositiveInfinity;
                }
                if (scratch != null) VideoImage.ResizeInto(source.Y, source.C, g, timing.OutputWidth, timing.OutputHeight, scratch);
                valid++;
            }
            if (valid < 4) return double.PositiveInfinity;
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 /
                System.Diagnostics.Stopwatch.Frequency / valid;
            result = Invariant($"{w}×{h} · {ms:0.#} мс");
            return ms;
        }

        public static bool Run(IVideoPlaneSource source, IFrameSink sink,
            Action<string, string> log, CaptureStatus status, CancellationToken token, Timing timing = null)
        {
            timing ??= new Timing();
            int lastW = 0, lastH = 0;
            int errors = 0, lastRc = 0;
            long lastPictureTicks = Environment.TickCount64;
            int misses = 0;

            while (!token.IsCancellationRequested)
            {
                long start = Environment.TickCount64;
                int rc = source.Capture(timing.Width, timing.Height,
                    out int retW, out int retH, out int yPitch, out int cPitch);
                int callMs = (int)(Environment.TickCount64 - start);

                if (rc != lastRc)
                {
                    log("VideoPlaneRc", Invariant($"{lastRc} -> {rc} ({retW}x{retH} pitch {yPitch}/{cPitch}, {callMs} ms)"));
                    lastRc = rc;
                }

                if (rc == 0
                    && Nv12.TryResolve(retW, retH, yPitch, cPitch, source.Y.Length, source.C.Length, ref lastW, ref lastH, out var g))
                {
                    errors = 0;
                    lastPictureTicks = Environment.TickCount64;
                    misses = 0;
                    if (timing.Nv12Output) sink.WriteNv12(source.Y, source.C, g);
                    else VideoImage.ResizeInto(source.Y, source.C, g, timing.OutputWidth, timing.OutputHeight, sink.Pixels);
                    status.Frame(g, callMs, (int)(Environment.TickCount64 - lastPictureTicks), timing.Nv12Output);
                    sink.Publish();
                    Wait(token, timing.FrameMs - (int)(Environment.TickCount64 - start));
                    continue;
                }

                if (rc == NotImplemented)
                {
                    status.Failed(CaptureFailure.Library, "video capture is not available on this TV (код -95)");
                    return false;
                }

                misses++;
                status.Missed(rc);
                if (rc == NoPicture || rc == Protected)
                {
                    errors = 0;
                }
                else if (++errors >= timing.MaxErrors)
                {
                    // rc 0 here: a frame whose size or pitch can't be read (retW × retH, pitches).
                    status.Failed(CaptureFailure.Hardware, rc == 0
                        ? Invariant($"video capture returns frames it can't read: {retW}x{retH}, pitch {yPitch}/{cPitch}")
                        : Invariant($"video capture failed {errors} times in a row (last code {rc})"));
                    return false;
                }

                if (Environment.TickCount64 - lastPictureTicks >= timing.BlankAfterMs)
                {
                    status.NoVideo(rc == Protected);
                    sink.Black();
                    sink.Publish();
                }
                // Short gaps during playback should cost a frame, not 300 ms.
                int interval = misses <= 3 && rc != Protected ? Math.Max(16, timing.FrameMs) : timing.IdleMs;
                Wait(token, interval - callMs);
            }
            return true;
        }

        private static void Wait(CancellationToken token, int ms)
        {
            if (ms > 0) token.WaitHandle.WaitOne(ms);
        }
    }
}
