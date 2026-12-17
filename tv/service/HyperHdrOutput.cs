using System;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using static System.FormattableString;

namespace Service
{
    // A single producer writes directly into the pixel vectors of a framed packet.
    // The consumer holds its packet through the entire socket write, even on a
    // slow connection. Only the middle slot can be replaced by a newer frame.
    sealed class ImageMailbox
    {
        private readonly int _offset, _uvOffset;
        public readonly int Width, Height;
        private readonly object _gate = new object();
        private byte[] _writing, _pending, _sending;
        private bool _ready;

        public ImageMailbox(int width, int height, bool nv12 = false, bool raw = false)
        {
            Width = width;
            Height = height;
            if (raw)
            {
                _uvOffset = width * height;
                _writing = new byte[_uvOffset * 3 / 2];
            }
            else if (nv12)
                _writing = HyperHdrProtocol.CreateNv12Packet(width, height, out _offset, out _uvOffset);
            else
            {
                _writing = HyperHdrProtocol.CreateImagePacket(width, height);
                _offset = _writing.Length - width * height * 3;
            }
            _pending = (byte[])_writing.Clone();
            _sending = (byte[])_writing.Clone();
        }

        public Span<byte> Pixels => _writing.AsSpan(_offset);

        public void WriteNv12(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g)
        {
            if (_uvOffset == 0 || Width != g.W || Height != g.H) throw new ArgumentException("NV12 geometry");
            CopyPlane(y, g.YPitch, _offset, Height);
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
            if (_uvOffset == 0) { Pixels.Clear(); return; }
            _writing.AsSpan(_offset, Width * Height).Fill(16);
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

    // Streams frames to a HyperHDR server as images over its FlatBuffers TCP input.
    //
    // Threading: Publish() only swaps the newest frame into a one-slot mailbox and never
    // blocks, so a slow or dead server cannot stall capture. A sender thread connects,
    // registers and sends; a reader thread per connection consumes HyperHDR's
    // replies (it answers every message, and unread replies would pile up on the server).
    //
    // Liveness: a message that gets no reply within LivenessMs means the connection is dead
    // (e.g. the HyperHDR host lost power and TCP would keep "sending" into the kernel buffer
    // for minutes). Reconnects back off 1 s → 2 s → 4 s → 5 s (cap) and reset once a reply
    // arrives. Closing the socket is enough to release our priority in HyperHDR.
    sealed class HyperHdrOutput : IDisposable, IFrameSink
    {
        private const int ConnectTimeoutMs = 3000;
        private const int SendTimeoutMs = 2000;
        private const int LivenessMs = 3000;
        private const int MaxBackoffMs = 5000;
        private const int MaxReplyBytes = 64 * 1024;

        private readonly HyperHdrSettings _settings;
        private readonly Action<string, string> _log;
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private Thread _sender;
        private readonly LumoSender _udp;

        private volatile ImageMailbox _images;
        private Socket _socket;              // owned by the sender thread
        private int _generation;             // bumps on every (re)connect; stale readers ignore themselves
        private long _sent, _replied;        // messages awaiting a reply = _sent - _replied
        private long _waitingSinceTicks;     // when the oldest unanswered message was sent (or last reply)
        private long _connectedAtTicks;
        private long _nextConnectTicks;
        private int _backoffMs = 1000;
        private volatile string _dropReason;  // set by the reader thread
        private long _replyErrors;
        private int _drops;
        private string _lastDrop;
        private int _consecutiveFailures;     // reset by the first reply of a connection
        private volatile string _lastError;   // why the last connection failed or dropped

        // Guards the per-connection state (_generation, counters, _dropReason) so a reader
        // of an old connection can't update it after the sender has moved to a new one.
        private readonly object _stateLock = new object();

        public HyperHdrOutput(HyperHdrSettings settings, Action<string, string> log)
        {
            _settings = settings;
            if (settings.Udp) _udp = new LumoSender();
            else if (!settings.Nv12Output) _images = new ImageMailbox(settings.OutputWidth, settings.OutputHeight);
            _log = log;
        }

        public HyperHdrSettings Settings => _settings;
        public string Endpoint => Invariant($"{_settings.Host}:{_settings.Port}");

        // Number of replies received so far (for tests and diagnostics).
        public long RepliesReceived { get { lock (_stateLock) return _replied; } }
        public bool IsConnected => Volatile.Read(ref _socket) != null;

        // Status panel section. "connected" with replies > 0 means HyperHDR is answering.
        public void WriteStatus(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteBoolean("enabled", true);
            w.WriteString("endpoint", Endpoint);
            if (_udp != null)
            {
                w.WriteBoolean("connected", false);
                w.WriteNumber("replies", 0);
                w.WriteNumber("framesSent", _udp.Frames);
                w.WriteNumber("sendErrors", _udp.Errors);
                w.WriteString("lastError", _udp.LastError);
                w.WriteEndObject();
                return;
            }
            w.WriteBoolean("connected", IsConnected);
            lock (_stateLock)
            {
                long now = Environment.TickCount64;
                w.WriteNumber("replies", _replied);
                w.WriteNumber("connectedSeconds", IsConnected ? (now - _connectedAtTicks) / 1000 : 0);
                w.WriteNumber("drops", _drops);
                w.WriteString("lastDrop", _lastDrop);
            }
            w.WriteString("lastError", _lastError);
            w.WriteEndObject();
        }

        public void Start()
        {
            _sender = new Thread(SenderLoop) { IsBackground = true, Name = "HyperHDR sender" };
            _sender.Start();
        }

        public Span<byte> Pixels => _images.Pixels;

        // Only the capture thread replaces the mailbox. A send in progress
        // keeps its previous packet alive even when the TV changes resolution.
        public void WriteNv12(ReadOnlySpan<byte> y, ReadOnlySpan<byte> uv, PlaneGeometry g)
        {
            if (_images == null || _images.Width != g.W || _images.Height != g.H)
                _images = new ImageMailbox(g.W, g.H, true, _settings.Udp);
            _images.WriteNv12(y, uv, g);
        }

        public void Black()
        {
            if (_images == null) _images = new ImageMailbox(_settings.Width, _settings.Height, true, _settings.Udp);
            _images.Black();
        }

        public void Publish()
        {
            _images.Publish();
            _wake.Set();
        }

        // Skip the current backoff and try to connect right away (e.g. user pressed Start).
        public void ReconnectNow()
        {
            Interlocked.Exchange(ref _nextConnectTicks, 0);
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
            _sender?.Join(ConnectTimeoutMs + 1000);
            CloseSocket();
        }

        private void SenderLoop()
        {
            var token = _cts.Token;
            if (_udp != null)
            {
                _udp.Run(_settings, () => _images, _wake, token);
                return;
            }
            var wakeOrStop = new[] { _wake, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_socket == null)
                    {
                        long wait = Interlocked.Read(ref _nextConnectTicks) - Environment.TickCount64;
                        if (wait > 0) { WaitHandle.WaitAny(wakeOrStop, (int)Math.Min(wait, 1000)); continue; }
                        Connect();
                        continue;
                    }

                    WaitHandle.WaitAny(wakeOrStop, 500);
                    if (token.IsCancellationRequested) break;

                    string reason;
                    bool stale;
                    lock (_stateLock)
                    {
                        reason = _dropReason;
                        stale = _sent > _replied && Environment.TickCount64 - _waitingSinceTicks > LivenessMs;
                    }
                    if (reason != null) { Drop(reason); continue; }
                    if (stale) { Drop(Invariant($"no reply for {LivenessMs} ms")); continue; }

                    var packet = _images?.Take();
                    if (packet != null) Send(packet);
                }
                catch (Exception ex)
                {
                    // After Dispose() the socket is closed under us — just leave.
                    if (token.IsCancellationRequested) break;
                    Drop(Explain(ex));
                }
            }
        }

        private static string Explain(Exception ex) => ex is SocketException socket
            ? Invariant($"{socket.SocketErrorCode} ({socket.NativeErrorCode}) · {socket.Message}")
            : ex.Message;

        private void Connect()
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true,   // one small message per frame — don't let Nagle hold it back
                SendTimeout = SendTimeoutMs,
            };
            try
            {
                var connect = socket.ConnectAsync(_settings.Host, _settings.Port);
                if (!connect.Wait(ConnectTimeoutMs))
                    throw new TimeoutException(Invariant($"connect timed out after {ConnectTimeoutMs} ms"));
            }
            catch (Exception ex)
            {
                socket.Dispose();
                ScheduleReconnect($"Подключение к {Endpoint} · {Explain((ex as AggregateException)?.InnerException ?? ex)}");
                return;
            }

            int generation;
            lock (_stateLock)
            {
                generation = ++_generation;
                _sent = 0;
                _replied = 0;
                _dropReason = null;
                _connectedAtTicks = Environment.TickCount64;
                Volatile.Write(ref _socket, socket);
            }
            new Thread(() => ReaderLoop(socket, generation)) { IsBackground = true, Name = "HyperHDR reader" }.Start();

            Send(HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRegister(_settings.Origin, _settings.Priority)));
            _log("HyperHdrConnected", Invariant($"{Endpoint} priority={_settings.Priority} format={(_settings.Nv12Output ? "NV12" : "RGB")}"));
        }

        private void Send(byte[] message)
        {
            var socket = Volatile.Read(ref _socket) ?? throw new ObjectDisposedException("socket");
            lock (_stateLock)
            {
                if (_sent == _replied) _waitingSinceTicks = Environment.TickCount64;   // first unanswered message starts the clock
                _sent++;
            }
            int offset = 0;
            long started = Environment.TickCount64;
            try
            {
                while (offset < message.Length)
                {
                    int n = socket.Send(message, offset, message.Length - offset, SocketFlags.None);
                    if (n == 0) throw new SocketException((int)SocketError.ConnectionReset);
                    offset += n;
                }
            }
            catch (SocketException ex)
            {
                throw new System.IO.IOException(Invariant($"Отправка {offset}/{message.Length} Б за {Environment.TickCount64 - started} мс · {Explain(ex)}"), ex);
            }
        }

        private void ReaderLoop(Socket socket, int generation)
        {
            var prefix = new byte[4];
            byte[] body = null;
            try
            {
                while (true)
                {
                    ReadExactly(socket, prefix);
                    int length = HyperHdrProtocol.ReadLength(prefix);
                    if (length <= 0 || length > MaxReplyBytes) throw new InvalidOperationException(Invariant($"bad reply length {length}"));
                    if (body == null || body.Length != length) body = new byte[length];
                    ReadExactly(socket, body);

                    var reply = HyperHdrProtocol.DecodeReply(body);
                    lock (_stateLock)
                    {
                        if (generation != _generation) return;
                        _replied++;
                        _waitingSinceTicks = Environment.TickCount64;
                    }
                    // The server is really talking to us: reset backoff and failure count
                    // (not on connect — a server that accepts and then drops us must still
                    // back off and keep its logging throttled).
                    Interlocked.Exchange(ref _backoffMs, 1000);
                    Interlocked.Exchange(ref _consecutiveFailures, 0);

                    if (!string.IsNullOrEmpty(reply.Error))
                    {
                        long n = Interlocked.Increment(ref _replyErrors);
                        if (n == 1 || n % 100 == 0) _log("HyperHdrReplyError", Invariant($"{reply.Error} (#{n})"));
                    }
                }
            }
            catch (Exception ex)
            {
                lock (_stateLock)
                {
                    if (generation != _generation) return;
                    bool closedRightAway = _replied == 0 && Environment.TickCount64 - _connectedAtTicks < 2000;
                    _dropReason = closedRightAway
                        ? "closed by the server right after connecting — if the TV is in another subnet, allow its IP in HyperHDR's network settings"
                        : $"Чтение · {Explain(ex)}";
                }
                _wake.Set();
            }
        }

        private static void ReadExactly(Socket socket, byte[] buffer)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int n = socket.Receive(buffer, read, buffer.Length - read, SocketFlags.None);
                if (n == 0) throw new System.IO.EndOfStreamException("EOF · сервер закрыл соединение");
                read += n;
            }
        }

        private void Drop(string reason)
        {
            lock (_stateLock)
            {
                _generation++;
                _drops++;
                long elapsed = (Environment.TickCount64 - _connectedAtTicks) / 1000;
                _lastDrop = Invariant($"{DateTime.Now:HH:mm:ss} · через {elapsed} с · ответов {_replied}/{_sent} · {reason}");
            }
            CloseSocket();
            ScheduleReconnect(reason);
        }

        private void ScheduleReconnect(string reason)
        {
            _lastError = reason;
            int backoff = Volatile.Read(ref _backoffMs);
            Interlocked.Exchange(ref _nextConnectTicks, Environment.TickCount64 + backoff);
            Interlocked.Exchange(ref _backoffMs, Math.Min(backoff * 2, MaxBackoffMs));
            // While the server stays down this repeats every 5 s — log the first failure
            // and then about once a minute.
            int n = Interlocked.Increment(ref _consecutiveFailures);
            if (n == 1 || n % 12 == 0)
                _log("HyperHdrDisconnected", Invariant($"{Endpoint}: {reason}; retry in {backoff} ms (failure #{n})"));
        }

        private void CloseSocket()
        {
            var socket = Interlocked.Exchange(ref _socket, null);
            if (socket == null) return;
            try { socket.Shutdown(SocketShutdown.Both); } catch { }
            socket.Dispose();
        }
    }
}
