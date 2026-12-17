using System;
using System.Text.Json;
using System.Threading;

namespace Service
{
    // A single producer writes directly into a packed NV12 buffer.
    // The consumer holds its packet through the entire socket write, even on a
    // slow connection. Only the middle slot can be replaced by a newer frame.
    sealed class ImageMailbox
    {
        private readonly int _uvOffset;
        public readonly int Width, Height;
        private readonly object _gate = new object();
        private byte[] _writing, _pending, _sending;
        private bool _ready;

        public ImageMailbox(int width, int height)
        {
            Width = width;
            Height = height;
            _uvOffset = width * height;
            _writing = new byte[_uvOffset * 3 / 2];
            _pending = (byte[])_writing.Clone();
            _sending = (byte[])_writing.Clone();
        }

        public void WriteNv12(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g)
        {
            if (Width != g.W || Height != g.H) throw new ArgumentException("NV12 geometry");
            CopyPlane(y, g.YPitch, 0, Height);
            CopyPlane(uv, g.CPitch, _uvOffset, Height / 2);
        }

        private void CopyPlane(ReadOnlySpan<byte> data, int pitch, int offset, int rows)
        {
            var target = _writing.AsSpan(offset, Width * rows);
            if (pitch == Width) data.Slice(0, target.Length).CopyTo(target);
            else for (int row = 0; row < rows; row++)
                data.Slice(row * pitch, Width).CopyTo(target.Slice(row * Width, Width));
        }

        public void Black()
        {
            _writing.AsSpan(0, Width * Height).Fill(16);
            _writing.AsSpan(_uvOffset, Width * Height / 2).Fill(128);
        }

        public void Publish()
        {
            lock (_gate)
            {
                (_writing, _pending) = (_pending, _writing);
                _ready = true;
            }
        }

        public byte[] Take()
        {
            lock (_gate)
            {
                if (!_ready) return null;
                (_sending, _pending) = (_pending, _sending);
                _ready = false;
                return _sending;
            }
        }
    }

    sealed class LumoOutput : IDisposable, IFrameSink
    {
        private readonly LumoSender _sender = new LumoSender();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private volatile ImageMailbox _images;
        private readonly Thread _thread;

        public LumoSettings Settings { get; }

        public LumoOutput(LumoSettings settings)
        {
            Settings = settings;
            _thread = new Thread(() => _sender.Run(Settings, () => _images, _wake, _cts.Token))
                { IsBackground = true, Name = "Lumo UDP" };
        }

        public void Start() => _thread.Start();

        public void WriteStatus(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteNumber("framesSent", _sender.Frames);
            w.WriteNumber("sendErrors", _sender.Errors);
            w.WriteString("lastError", _sender.LastError);
            w.WriteEndObject();
        }

        public void WriteNv12(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g)
        {
            if (_images == null || _images.Width != g.W || _images.Height != g.H)
                _images = new ImageMailbox(g.W, g.H);
            _images.WriteNv12(y, uv, g);
        }

        public void Black()
        {
            _images ??= new ImageMailbox(Settings.Width, Settings.Height);
            _images.Black();
        }

        public void Publish()
        {
            _images.Publish();
            _wake.Set();
        }

        public void Stop()
        {
            _cts.Cancel();
            _wake.Set();
        }

        public void Dispose()
        {
            Stop();
            _thread.Join(4000);
        }
    }
}
