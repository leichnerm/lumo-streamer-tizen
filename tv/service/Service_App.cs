using System;
using System.IO;
using System.Threading.Tasks;
using Tizen.Applications;

namespace Service
{
    class App : ServiceApplication, ICommandTarget
    {
        private readonly long _startedAt = Environment.TickCount64;
        private volatile HyperHdrOutput _hyperHdr;
        private HyperHdrSettings _config;
        private CaptureLoop _capture;

        private SecVideoPlane _videoPlane;
        private ScreenCapture _screen;
        private CaptureFailure _videoPlaneFailure;
        private string _videoPlaneError;
        private readonly CaptureStatus _captureStatus = new CaptureStatus();
        private StatusPort _statusPort;
        private string SavedPath => Path.Combine(DirectoryInfo.Data, "outputs.json");

        private static void SendLog(string name, string detail) => Console.WriteLine($"[{name}] {detail}");

        protected override void OnCreate()
        {
            base.OnCreate();
            Apply(HyperHdrSettings.Load(SavedPath, Path.Combine(DirectoryInfo.Resource, "ambilight.json")));
            _capture = new CaptureLoop(RunVideoPlane, _captureStatus, SendLog, 2000,
                new[] { 1000, 2000, 3000, 5000, 10000, 30000 });
            _statusPort = StatusPort.TryStart(BuildStatusJson, this, SendLog);
            _capture.Start();
        }

        private string BuildStatusJson() => StatusJson.Build(w =>
        {
            w.WriteStartObject();
            w.WriteNumber("serviceSeconds", (Environment.TickCount64 - _startedAt) / 1000);
            w.WritePropertyName("outputs");
            _config.WriteJson(w);
            w.WritePropertyName("capture");
            _captureStatus.WriteJson(w);
            w.WritePropertyName("hyperhdr");
            if (_hyperHdr == null) w.WriteNullValue();
            else _hyperHdr.WriteStatus(w);
            w.WriteEndObject();
        });

        private bool RunVideoPlane(System.Threading.CancellationToken token)
        {
            var output = _hyperHdr;
            if (output == null)
            {
                _captureStatus.NoVideo(false);
                token.WaitHandle.WaitOne();
                return true;
            }
            var settings = output.Settings;
            var timing = new VideoPlaneCapture.Timing {
                Width = settings.Width, Height = settings.Height,
                Nv12Output = settings.Udp || settings.Nv12Output, OutputWidth = settings.OutputWidth, OutputHeight = settings.OutputHeight,
                FrameMs = settings.Fps == 0 ? 0 : (int)Math.Round(1000.0 / settings.Fps),
                IdleMs = settings.IdleMs, BlankAfterMs = settings.BlankMs
            };
            _captureStatus.Starting();
            bool auto = settings.Method == "auto";
            bool screen = settings.Method == "screen";
            _captureStatus.Source(auto ? "Авто" : screen ? "Capture Screen" : "Video Plane", timing.Width, timing.Height);

            if (!screen && _videoPlane == null && _videoPlaneError == null)
                _videoPlane = SecVideoPlane.Load(DirectoryInfo.Resource, SendLog, out _videoPlaneFailure, out _videoPlaneError);
            string screenError = null;
            if (auto || screen)
            {
                try { _screen ??= ScreenCapture.Load(); }
                catch (Exception ex) { screenError = ex.Message; }
            }
            if (!auto && screen && _screen == null)
            {
                _captureStatus.Failed(CaptureFailure.Library, screenError);
                return false;
            }
            if (!screen && _videoPlane == null && (!auto || _screen == null))
            {
                _captureStatus.Failed(_videoPlaneFailure, _videoPlaneError);
                return false;
            }

            if (auto)
            {
                while (!token.IsCancellationRequested)
                {
                    var planeMs = VideoPlaneCapture.Measure(_videoPlane, timing, token, out string a);
                    double screenMs;
                    string b;
                    try { screenMs = VideoPlaneCapture.Measure(_screen, timing, token, out b); }
                    catch (Exception ex) { b = ex.Message; screenMs = double.PositiveInfinity; }
                    if (token.IsCancellationRequested) return true;
                    string report = $"Plane: {(_videoPlane == null ? "недоступен" : a)} · Screen: {screenError ?? b}";
                    if (!double.IsInfinity(planeMs) || !double.IsInfinity(screenMs))
                    {
                        screen = screenMs < planeMs;
                        _captureStatus.Source(screen ? "Capture Screen" : "Video Plane", timing.Width, timing.Height, report);
                        break;
                    }
                    _captureStatus.Source("Авто", timing.Width, timing.Height, report);
                    _captureStatus.NoVideo(false);
                    token.WaitHandle.WaitOne(Math.Max(300, timing.IdleMs));
                }
            }
            return VideoPlaneCapture.Run(screen ? _screen : _videoPlane, output, SendLog, _captureStatus, token, timing);
        }

        private void Apply(HyperHdrSettings settings)
        {
            var old = _hyperHdr;
            var next = settings.Enabled ? new HyperHdrOutput(settings, SendLog) : null;
            next?.Start();
            _config = settings;
            _hyperHdr = next;
            if (_capture != null && !_capture.IsPaused) _capture.Restart();
            if (old != null)
            {
                old.Stop();
                Task.Run(old.Dispose);
            }
        }

        void ICommandTarget.SetOutputs(HyperHdrSettings settings)
        {
            SettingsFile.WriteAtomic(SavedPath, StatusJson.Build(settings.WriteJson));
            Apply(settings);
        }

        void ICommandTarget.Pause() => (_capture ?? throw new InvalidOperationException("capture is not set up")).Pause();
        void ICommandTarget.Resume() => (_capture ?? throw new InvalidOperationException("capture is not set up")).Restart();

        protected override void OnAppControlReceived(AppControlReceivedEventArgs e)
        {
            base.OnAppControlReceived(e);
            string command = "unknown";
            try { if (e.ReceivedAppControl.ExtraData.TryGet("command", out string c)) command = c; } catch { }

            if (command == "stop") { _capture?.Dispose(); Exit(); }
            else if (command == "start")
            {
                _hyperHdr?.ReconnectNow();
                _capture?.Restart();
            }
        }

        protected override void OnTerminate()
        {
            _capture?.Dispose();
            _statusPort?.Dispose();
            _hyperHdr?.Dispose();
            base.OnTerminate();
        }

        static void Main(string[] args)
        {
            new App().Run(args);
        }
    }
}
