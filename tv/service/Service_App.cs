using System;
using System.IO;
using System.Threading.Tasks;
using Tizen.Applications;

namespace Service
{
    class App : ServiceApplication, ICommandTarget
    {
        private volatile HyperHdrOutput _hyperHdr;
        private HyperHdrSettings _config;
        private CaptureLoop _capture;

        private SecVideoPlane _videoPlane;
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
            _captureStatus.Starting();
            if (_videoPlane == null && _videoPlaneError == null)
                _videoPlane = SecVideoPlane.Load(DirectoryInfo.Resource, SendLog, out _videoPlaneFailure, out _videoPlaneError);
            if (_videoPlane == null)
            {
                _captureStatus.Failed(_videoPlaneFailure, _videoPlaneError);
                return false;
            }
            return VideoPlaneCapture.Run(_videoPlane, output.Offer, SendLog, _captureStatus, token);
        }

        private void Apply(HyperHdrSettings settings)
        {
            var old = _hyperHdr;
            var next = settings.Enabled ? new HyperHdrOutput(settings, SendLog) : null;
            next?.Start();
            _config = settings;
            _hyperHdr = next;
            if (_capture != null && !_capture.IsPaused) _capture.Restart();
            if (old != null) Task.Run(old.Dispose);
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
