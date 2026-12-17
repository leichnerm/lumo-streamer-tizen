using System;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Threading;

namespace Service
{
    // One instance per geometry on the sender thread. Input is tightly packed NV12.
    sealed class LumoPackets
    {
        public const int Header = 24, BlocksPerPacket = 204;
        public readonly int Width, Height, Count;
        public readonly byte[][] Packets;
        private readonly int[] _luma, _chroma;
        private readonly bool _fec;

        public LumoPackets(int width, int height, bool fec, uint session)
        {
            Width = width;
            Height = height;
            _fec = fec;
            int blocks = width * height / 4;
            Count = (blocks + BlocksPerPacket - 1) / BlocksPerPacket;
            int slots = (blocks + Count - 1) / Count;
            _luma = new int[blocks];
            _chroma = new int[blocks];
            int cols = width / 2;
            for (int k = 0; k < blocks; k++)
            {
                int row = k / cols;
                // Shear successive rows so a lost stripe doesn't erase entire columns.
                int col = (k % cols + 7 * row) % cols;
                _luma[k] = 2 * (row * width + col);
                _chroma[k] = width * height + row * width + 2 * col;
            }
            Packets = new byte[Count + (fec ? 1 : 0)][];
            for (int i = 0; i < Packets.Length; i++)
            {
                var p = Packets[i] = new byte[Header + slots * 6];
                BinaryPrimitives.WriteUInt32BigEndian(p, 0x4c554d31); // LUM1
                BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(4), session);
                BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(12), (ushort)width);
                BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(14), (ushort)height);
                BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(16), (ushort)Count);
                BinaryPrimitives.WriteUInt16BigEndian(p.AsSpan(18), (ushort)i);
                p[20] = (byte)(fec ? 1 : 0);
            }
        }

        public void Encode(byte[] frame, uint sequence)
        {
            var parity = _fec ? Packets[Count] : null;
            if (_fec)
            {
                Array.Clear(parity, Header, parity.Length - Header);
                BinaryPrimitives.WriteUInt32BigEndian(parity.AsSpan(8), sequence);
            }
            for (int i = 0; i < Count; i++)
            {
                var p = Packets[i];
                BinaryPrimitives.WriteUInt32BigEndian(p.AsSpan(8), sequence);
                int dst = Header;
                for (int k = i; k < _luma.Length; k += Count)
                {
                    int y = _luma[k];
                    int c = _chroma[k];
                    p[dst++] = frame[y];
                    p[dst++] = frame[y + 1];
                    p[dst++] = frame[y + Width];
                    p[dst++] = frame[y + Width + 1];
                    p[dst++] = frame[c];
                    p[dst++] = frame[c + 1];
                }
                // Unused trailing slots remain zero across frames.
                if (_fec)
                    for (int b = Header; b < dst; b++) parity[b] ^= p[b];
            }
        }
    }

    sealed class LumoSender
    {
        private readonly uint _session = unchecked((uint)Guid.NewGuid().GetHashCode());
        private uint _sequence;
        private LumoPackets _encoder;
        private long _frames, _errors;
        public long Frames => Interlocked.Read(ref _frames);
        public long Errors => Interlocked.Read(ref _errors);
        public volatile string LastError;

        public void Run(HyperHdrSettings settings, Func<ImageMailbox> mailbox, AutoResetEvent wake, CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    socket.SendTimeout = 100;
                    socket.Connect(settings.Host, settings.Port);
                    while (!token.IsCancellationRequested)
                    {
                        wake.WaitOne();
                        if (token.IsCancellationRequested) return;
                        var source = mailbox();
                        var frame = source?.Take();
                        if (frame == null) continue;
                        if (_encoder == null || _encoder.Width != source.Width || _encoder.Height != source.Height)
                            _encoder = new LumoPackets(source.Width, source.Height, settings.Transport == "udp-fec", _session);
                        _encoder.Encode(frame, unchecked(++_sequence));
                        foreach (var packet in _encoder.Packets)
                        {
                            if (token.IsCancellationRequested) return;
                            if (socket.Send(packet) != packet.Length) throw new SocketException((int)SocketError.MessageSize);
                        }
                        Interlocked.Increment(ref _frames);
                        LastError = null;
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Interlocked.Increment(ref _errors);
                    token.WaitHandle.WaitOne(250);
                }
            }
        }
    }
}
