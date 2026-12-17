using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace Service
{
    static partial class Program
    {
        private static void PaddedPlaneTest()
        {
            var padded = new ImageMailbox(240, 136);
            var y = new byte[256 * 136];
            var uv = new byte[248 * 68];
            new Random(11).NextBytes(y);
            new Random(12).NextBytes(uv);
            padded.WriteNv12(y, uv, new PlaneGeometry(240, 136, 256, 248));
            padded.Publish();
            var packed = padded.Take();
            bool matches = true;
            for (int row = 0; row < 136; row++)
                matches &= y.AsSpan(row * 256, 240).SequenceEqual(packed.AsSpan(row * 240, 240));
            for (int row = 0; row < 68; row++)
                matches &= uv.AsSpan(row * 248, 240).SequenceEqual(packed.AsSpan((136 + row) * 240, 240));
            Check(matches && packed.Length == 48960, "strip independent NV12 pitches without resampling");
        }

        private static void UdpTests()
        {
            PaddedPlaneTest();
            Directory.CreateDirectory("out");
            foreach (var (w,h) in new[] { (240,136), (320,180), (480,270), (720,540), (960,540) })
            {
                var raw = new byte[w*h*3/2];
                new Random(7).NextBytes(raw);
                var encoder = new LumoPackets(w,h,true,123);
                encoder.Encode(raw, 42);
                var decoded = new byte[raw.Length];
                bool parity = true;
                var xor = (byte[])encoder.Packets[encoder.Count].Clone();
                for (int i = 0; i < encoder.Count; i++)
                {
                    var p = encoder.Packets[i];
                    for (int j = 24; j < p.Length; j++) xor[j] ^= p[j];
                    for (int k = i, b = 24; k < w*h/4; k += encoder.Count, b += 6)
                    {
                        int row = k / (w/2), col = (k + 7 * row) % (w/2);
                        int y = row*2*w + col*2, uv = w*h + row*w + col*2;
                        Array.Copy(p,b,decoded,y,2);
                        Array.Copy(p,b+2,decoded,y+w,2);
                        Array.Copy(p,b+4,decoded,uv,2);
                    }
                }
                for (int j = 24; j < xor.Length; j++) parity &= xor[j] == 0;
                Check(parity && raw.AsSpan().SequenceEqual(decoded), $"UDP {w}x{h} round trip and parity");
                if (w != 240) continue;
                File.WriteAllBytes("out/lumo.nv12", raw);
                using (var file = File.Create("out/lumo.udp"))
                    foreach (var packet in encoder.Packets) file.Write(packet);
                foreach (bool fec in new[] { false, true })
                {
                    var bench = new LumoPackets(w,h,fec,1);
                    for (uint n = 0; n < 100; n++) bench.Encode(raw,n);
                    var timer = Stopwatch.StartNew();
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (uint n = 0; n < 500; n++) bench.Encode(raw,n);
                    long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                    Check(delta == 0, $"UDP FEC={fec} {timer.Elapsed.TotalMilliseconds/500:F4} ms/encode, {delta} allocated bytes");
                    UdpLoopback(raw, fec);
                }
            }
        }

        private static void UdpLoopback(byte[] raw, bool fec)
        {
            using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
            server.Client.ReceiveBufferSize = 512 * 1024;
            server.Client.ReceiveTimeout = 3000;
            int port = ((IPEndPoint)server.Client.LocalEndPoint).Port;
            string mode = fec ? "udp-fec" : "udp";
            var settings = LumoSettings.Parse($@"{{""lumo"":{{""enabled"":true,""host"":""127.0.0.1"",""port"":{port},""fec"":{(fec ? "true" : "false")}}}}}");
            Check(LumoSettings.Parse(StatusJson.Build(settings.WriteJson)).Fec == fec, "UDP FEC setting round trip");
            using var sender = new LumoOutput(settings);
            sender.Start();
            sender.WriteNv12(raw,raw.AsSpan(240*136),new PlaneGeometry(240,136,240,240));
            sender.Publish();
            IPEndPoint ep = null;
            var first = server.Receive(ref ep);
            var expected = new LumoPackets(240,136,fec,BinaryPrimitives.ReadUInt32BigEndian(first.AsSpan(4)));
            expected.Encode(raw,1);
            bool valid = expected.Packets.Length == (fec ? 41 : 40);
            foreach (var p in expected.Packets)
            {
                var received = first ?? server.Receive(ref ep);
                first = null;
                valid &= received.Length == 1248 && received.AsSpan().SequenceEqual(p);
            }
            Check(valid && WaitFor(() => StatusJson.Build(sender.WriteStatus).Contains("\"framesSent\":1")), $"UDP {mode} real socket without ACK");
        }
    }
}
