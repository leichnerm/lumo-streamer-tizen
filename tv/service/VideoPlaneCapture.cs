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

    static class VideoPlaneCapture
    {
        public const int RequestWidth = 320, RequestHeight = 180;
        public const int NoPicture = -1, Protected = -4, NotImplemented = -95;

        public sealed class Timing
        {
            public int FrameMs = 33;       // target ~30 fps including capture and conversion
            public int IdleMs = 300;       // poll while there is no picture
            public int BlankAfterMs = 700; // without a frame for this long send black
            public int MaxErrors = 50;     // errors in a row that end the run
        }

        public static bool Run(IVideoPlaneSource source, Action<byte[]> onFrame,
            Action<string, string> log, CaptureStatus status, CancellationToken token, Timing timing = null)
        {
            timing ??= new Timing();
            int lastW = 0, lastH = 0;
            int errors = 0, lastRc = 0;
            var black = new byte[VideoImage.Bytes];
            long lastPictureTicks = Environment.TickCount64;
            int misses = 0;

            while (!token.IsCancellationRequested)
            {
                long start = Environment.TickCount64;
                int rc = source.Capture(RequestWidth, RequestHeight,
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
                    var rgb = VideoImage.Resize(source.Y, source.C, g);
                    status.Frame(g, callMs, (int)(Environment.TickCount64 - lastPictureTicks));
                    onFrame(rgb);
                    Wait(token, timing.FrameMs - (int)(Environment.TickCount64 - start));
                    continue;
                }

                if (rc == NotImplemented)
                {
                    status.Failed(CaptureFailure.Library, "video capture is not available on this TV (secvideo_api_capture_video_main returned -95)");
                    return false;
                }

                misses++;
                status.Missed();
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
                    onFrame(black);
                }
                // Short gaps during playback should cost a frame, not 300 ms.
                int interval = misses <= 3 && rc != Protected ? timing.FrameMs : timing.IdleMs;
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
