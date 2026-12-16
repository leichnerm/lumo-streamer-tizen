using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Google.FlatBuffers;

namespace Service
{
    static partial class Program
    {
        private static void PacketStreamTest()
        {
            using var server = new TcpListener(IPAddress.Loopback, 0);
            server.Start();
            int port = ((IPEndPoint)server.LocalEndpoint).Port;
            var settings = HyperHdrSettings.Parse(@"{""hyperhdr"":{""host"":""127.0.0.1"",""port"":" + port +
                @",""priority"":150,""enabled"":true,""outputWidth"":240}}");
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
            foreach (byte value in new byte[] { 1, 200, 15, 255, 0 })
            {
                output.Pixels.Fill(value);
                byte[] expected = HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRawImage(output.Pixels.ToArray(), 240, 135));
                output.Publish();
                Receive(expected);
            }
            Check(WaitFor(() => output.RepliesReceived == 6), "all loopback replies received");
        }

        private static void FramePerformanceTests()
        {
            PacketStreamTest();
            var random = new Random(87);
            var g = new PlaneGeometry(240, 136, 248, 256);
            var y = new byte[g.YPitch * g.H];
            var uv = new byte[g.CPitch * g.H / 2];
            random.NextBytes(y);
            random.NextBytes(uv);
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
