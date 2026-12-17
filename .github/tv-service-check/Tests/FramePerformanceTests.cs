using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Google.FlatBuffers;

namespace Service
{
    static partial class Program
    {
        private static void PacketStreamTest(bool nv12 = false)
        {
            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            int port = ((IPEndPoint)server.LocalEndpoint).Port;
            var settings = HyperHdrSettings.Parse(@"{""hyperhdr"":{""host"":""127.0.0.1"",""port"":" + port +
                @",""priority"":150,""enabled"":true,""outputWidth"":240,""nv12"":" + (nv12 ? "true" : "false") + "}}");
            Check(HyperHdrSettings.Parse(StatusJson.Build(settings.WriteJson)).Nv12Output == nv12, "output format round trip");
            using var output = new HyperHdrOutput(settings, (name, message) => { });
            output.Start();
            var connection = server.AcceptTcpClientAsync();
            if (!connection.Wait(5000)) { Check(false, "loopback connection"); return; }
            using var client = connection.Result;
            var stream = client.GetStream();
            stream.ReadTimeout = 5000;
            var builder = new FlatBufferBuilder(64);
            builder.StartTable(3);
            builder.AddInt(2, 150, -1);
            builder.Finish(builder.EndTable());
            var reply = HyperHdrProtocol.Frame(builder.SizedByteArray());
            void Receive(byte[] expected)
            {
                var received = new byte[expected.Length];
                stream.ReadExactly(received);
                Check(received.AsSpan().SequenceEqual(expected), "loopback packet matches original encoder");
                stream.Write(reply);
            }
            Receive(HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRegister(settings.Origin, settings.Priority)));
            if (nv12)
            {
                foreach (var size in new[] { (240,136), (960,540), (240,136) })
                {
                    using var cts = new System.Threading.CancellationTokenSource();
                    var source = new FakePlane(new[] { 0 }, size, cts, 1);
                    VideoPlaneCapture.Run(source, output, (_, _) => { }, new CaptureStatus(), cts.Token,
                        new VideoPlaneCapture.Timing { Nv12Output = true, FrameMs = 0 });
                    int bytes = size.Item1 * size.Item2;
                    VerifyNv12(ReceiveImage(), size.Item1, size.Item2,
                        source.Y.Slice(0,bytes).ToArray(), source.C.Slice(0,bytes / 2).ToArray());
                }
                output.Black();
                output.Publish();
                byte[] black = new byte[240*136], neutral = new byte[240*68];
                Array.Fill(black,(byte)16);
                Array.Fill(neutral,(byte)128);
                VerifyNv12(ReceiveImage(), 240, 136, black, neutral);
                Check(WaitFor(() => output.RepliesReceived == 5), "NV12 loopback replies received");
                if (Environment.GetEnvironmentVariable("NV12_SOAK") == "1")
                {
                    for (int i = 0; i < 700; i++)
                    {
                        output.Black();
                        output.Publish();
                        ReceiveImage();
                        System.Threading.Thread.Sleep(100);
                    }
                    Check(output.IsConnected && output.RepliesReceived == 705 && !server.Pending(), "70s NV12 without reconnect");
                }
                client.Close();
                Check(WaitFor(() => !output.IsConnected), "sender detects remote close");
                var retry = server.AcceptTcpClientAsync();
                if (!retry.Wait(5000)) { Check(false, "loopback reconnect"); return; }
                using var second = retry.Result;
                var next = second.GetStream();
                next.ReadTimeout = 3000;
                next.ReadExactly(new byte[HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRegister(settings.Origin, settings.Priority)).Length]);
                next.Write(reply);
                Check(WaitFor(() => output.RepliesReceived == 1), "server acknowledged reconnect");
                var status = StatusJson.Build(output.WriteStatus);
                Check(status.Contains("\"drops\":1") && status.Contains("EOF"), "last disconnect survives reconnect");
                return;
            }
            byte[] ReceiveImage()
            {
                var prefix = new byte[4];
                stream.ReadExactly(prefix);
                var body = new byte[HyperHdrProtocol.ReadLength(prefix)];
                stream.ReadExactly(body);
                stream.Write(reply);
                return body;
            }
            foreach (byte value in new byte[] { 1, 200, 15, 255, 0 })
            {
                output.Pixels.Fill(value);
                byte[] expected = HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRawImage(output.Pixels.ToArray(), 240, 135));
                output.Publish();
                Receive(expected);
            }
            Check(WaitFor(() => output.RepliesReceived == 6), "all loopback replies received");
        }

        private static void VerifyNv12(byte[] body, int w, int h, byte[] y, byte[] uv)
        {
            var (type, image) = ReadRequest(body);
            var data = new Table(image.__indirect(image.bb_pos + image.__offset(6)), image.bb);
            int Field(int offset) => data.bb.GetInt(data.bb_pos + data.__offset(offset));
            Check(type == 2 && image.bb.Get(image.bb_pos + image.__offset(4)) == 2 &&
                Field(8) == w && Field(10) == h && Field(12) == w && Field(14) == w &&
                y.AsSpan().SequenceEqual(data.__vector_as_array<byte>(4)) &&
                uv.AsSpan().SequenceEqual(data.__vector_as_array<byte>(6)), $"NV12 {w}x{h} dimensions, strides and planes");
        }

        private static void FramePerformanceTests()
        {
            PacketStreamTest();
            PacketStreamTest(true);
            UdpTests();
            var random = new Random(87);
            var g = new PlaneGeometry(240, 136, 248, 256);
            var y = new byte[g.YPitch * g.H];
            var uv = new byte[g.CPitch * g.H / 2];
            random.NextBytes(y);
            random.NextBytes(uv);
            var nv = new ImageMailbox(240, 136, true);
            void Pack() { nv.WriteNv12(y, uv, g); nv.Publish(); }
            Pack();
            var sample = nv.Take();
            byte[] Tight(byte[] src, int pitch)
            {
                var bytes = new byte[src.Length / pitch * 240];
                for (int i = 0; i < src.Length / pitch; i++) Array.Copy(src, i*pitch, bytes, i*240, 240);
                return bytes;
            }
            VerifyNv12(sample[4..], 240, 136, Tight(y, g.YPitch), Tight(uv, g.CPitch));
            System.IO.Directory.CreateDirectory("out");
            System.IO.File.WriteAllBytes("out/nv12.bin", sample[4..]);
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 0; n < 100; n++) { Pack(); nv.Take(); }
            Check(GC.GetAllocatedBytesForCurrentThread() == start, "NV12 packing allocates zero bytes after warmup");
            var box = new ImageMailbox(240, 135);
            var reference = Reference(y, uv, g, 240, 135);
            VideoImage.ResizeInto(y, uv, g, 240, 135, box.Pixels);
            box.Publish();
            var sent = box.Take();
            var expected = HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRawImage(reference, 240, 135));
            Check(sent.AsSpan().SequenceEqual(expected), "direct packet matches reference including padded final rows");
            for (int i = 1; i <= 30; i++)
            {
                box.Pixels.Fill((byte)i);
                box.Publish();
            }
            Check(sent.AsSpan().SequenceEqual(expected), "in-flight frame untouched during sender stall");
            var latest = box.Take();
            Array.Fill(reference, (byte)30);
            Check(latest.AsSpan().SequenceEqual(HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRawImage(reference, 240, 135))) &&
                  box.Take() == null, "only latest frame survives a stall, header intact");
            var pixel = new byte[3];
            var baseline = new byte[3];
            int mismatches = 0;
            for (int l = 0; l < 256; l++)
                for (int u = 0; u < 256; u++)
                    for (int v = 0; v < 256; v++)
                    {
                        Nv12.ToRgb(l, u, v, baseline);
                        Nv12.WritePixel(l, u - 128, v - 128, pixel, 0);
                        if (!pixel.AsSpan().SequenceEqual(baseline)) mismatches++;
                    }
            Check(mismatches == 0, $"all 16,777,216 YUV triples match original, mismatches={mismatches}");
            void Render()
            {
                VideoImage.ResizeInto(y, uv, g, 240, 135, box.Pixels);
                box.Publish();
                box.Take();
            }
            Render();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int n = 0; n < 100; n++) Render();
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            Check(delta == 0, $"100 conversions and packet exchanges allocate {delta} bytes");
            if (Environment.GetEnvironmentVariable("BENCH") != "1") return;
            foreach (bool fast in new[] { false, true, false, true })
            {
                var timer = Stopwatch.StartNew();
                for (int n = 0; n < 500; n++)
                {
                    if (fast) VideoImage.ResizeInto(y, uv, g, 240, 135, box.Pixels);
                    else VideoImage.ResizeArea(y, uv, g, 240, 135, box.Pixels);
                }
                Console.WriteLine($"240x136 -> 240x135 fast={fast} {timer.Elapsed.TotalMilliseconds / 500:F4} ms/frame");
            }
        }
    }
}
