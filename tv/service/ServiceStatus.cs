using System;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Service
{
    enum CaptureFailure { None, Library, Symbols, Hardware }

    sealed class CaptureStatus
    {
        private readonly object _lock = new object();
        private string _state = "waiting", _error;
        private CaptureFailure _failure;
        private bool _paused;
        private long _window, _last;
        private int _frames;
        private double _fps;
        private long _captureMs, _resizeMs;
        private int _misses, _lastCode;
        private string _sample;
        private int _width, _height, _requestWidth = 320, _requestHeight = 180;
        private string _method, _comparison;

        public void Source(string method, int width, int height, string comparison = null)
        {
            lock (_lock)
            {
                _method = method;
                _requestWidth = width;
                _requestHeight = height;
                _comparison = comparison;
                _sample = null;
                _lastCode = 0;
                _width = _height = 0;
                ResetRate();
            }
        }

        public CaptureFailure Failure { get { lock (_lock) return _failure; } }

        public void Starting()
        {
            lock (_lock)
            {
                _state = "starting";
                _failure = CaptureFailure.None;
                _error = null;
                ResetRate();
            }
        }

        private void ResetRate()
        {
            _captureMs = _resizeMs = _misses = 0;
            _frames = 0;
            _fps = 0;
            _window = Environment.TickCount64;
        }

        public void SetPaused(bool paused)
        {
            lock (_lock) { _paused = paused; ResetRate(); }
        }

        public void Failed(CaptureFailure kind, string reason)
        {
            lock (_lock) { _state = "failed"; _failure = kind; _error = reason; ResetRate(); }
        }

        public void NoVideo(bool restricted)
        {
            lock (_lock) { _state = restricted ? "protected" : "waiting"; ResetRate(); }
        }

        public void Missed(int code)
        {
            lock (_lock) { _misses++; _lastCode = code; }
        }

        public void Frame(PlaneGeometry g, int captureMs, int resizeMs, bool nv12 = false)
        {
            lock (_lock)
            {
                _state = "running";
                _lastCode = 0;
                _last = Environment.TickCount64;
                _width = g.W;
                _height = g.H;
                _frames++;
                _captureMs += captureMs;
                _resizeMs += resizeMs;
                long elapsed = _last - _window;
                if (elapsed < 1000) return;
                _fps = Math.Round(1000.0 * _frames / elapsed, 1);
                _sample = FormattableString.Invariant($"{_fps:0.#} FPS · захват {(double)_captureMs / _frames:0.#} мс · {(nv12 ? "NV12" : "RGB")} {(double)_resizeMs / _frames:0.#} мс · пропуски {_misses}");
                _captureMs = _resizeMs = _misses = 0;
                _window = _last;
                _frames = 0;
            }
        }

        public void WriteJson(Utf8JsonWriter w)
        {
            lock (_lock)
            {
                w.WriteStartObject();
                w.WriteString("state", _paused ? "paused" : _state);
                w.WriteString("failure", _failure == CaptureFailure.None ? null : _failure.ToString());
                w.WriteString("error", _error);
                w.WriteNumber("requestWidth", _requestWidth);
                w.WriteNumber("requestHeight", _requestHeight);
                w.WriteNumber("width", _width);
                w.WriteNumber("height", _height);
                w.WriteNumber("code", _lastCode);
                w.WriteString("method", _method);
                w.WriteString("comparison", _comparison);
                w.WriteString("sample", _sample);
                w.WriteNumber("fps", _paused || Environment.TickCount64 - _last > 1000 ? 0 : _fps);
                w.WriteEndObject();
            }
        }
    }

    static class StatusJson
    {
        public static string Build(Action<Utf8JsonWriter> write)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) write(w);
            return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
    }
}
