// Tests for the Tizen-independent parts of tv/service. No test framework on purpose:
// it runs as a plain console app in CI.
//
//   dotnet run                          unit tests; writes FlatBuffers samples to ./out
//   dotnet run -- -e2e HOST PORT HTTP   live session against a running HyperHDR
using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using Google.FlatBuffers;

namespace Service
{
    static partial class Program
    {
        private static int _failures;

        static int Main(string[] args)
        {
            if (args.Length >= 1 && args[0] == "-e2e")
                return EndToEnd(args[1], int.Parse(args[2]), int.Parse(args[3]));

            VideoImageTests();
            FramePerformanceTests();
            ProtocolTests();
            RegressionTests();
            CaptureLoopTests();
            VideoPlaneTests();
            WriteSamples("out");

            Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} FAILURE(S)");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
            if (!ok) _failures++;
        }

        private static void VideoImageTests()
        {
            var g = new PlaneGeometry(128, 72, 132, 136);
            var y = new byte[g.YPitch * g.H];
            var uv = new byte[g.CPitch * g.H / 2];
            Array.Fill(y, (byte)16);
            Array.Fill(uv, (byte)128);
            int center = 36 * g.YPitch + 64;
            y[center] = y[center + 1] = 235;
            y[71 * g.YPitch + 127] = 235;
            uv[18 * g.CPitch + 65] = 160;
            var image = VideoImage.Resize(y, uv, g, 64, 36);
            int i = (18 * 64 + 32) * 3;
            Check(image.Length == 6912 && image[0] == 0 && image[^1] == 64, "64x36 RGB includes last pixel");
            Check(image[i] == 179 && image[i + 1] == 101 && image[i + 2] == 127,
                "interior cell averages luma and uses NV12 chroma with independent pitches");
        }

        // ---------------------------------------------------------------- Protocol

        // Reads a Request with a hand-written table walk (separate from flatc, which CI also runs).
        private static (byte type, Table cmd) ReadRequest(byte[] buf)
        {
            var bb = new ByteBuffer(buf);
            var req = new Table(bb.GetInt(0), bb);
            int o = req.__offset(4);
            byte type = o != 0 ? bb.Get(req.bb_pos + o) : (byte)0;
            o = req.__offset(6);
            return (type, new Table(req.__indirect(req.bb_pos + o), bb));
        }

        private static void ProtocolTests()
        {
            var reg = HyperHdrProtocol.EncodeRegister("Tizen Ambilight", 150);
            var (type, cmd) = ReadRequest(reg);
            Check(type == 4, "Register request has command_type 4");
            int o = cmd.__offset(4);
            Check(o != 0 && cmd.__string(cmd.bb_pos + o) == "Tizen Ambilight", "Register origin round-trips");
            o = cmd.__offset(6);
            Check(o != 0 && cmd.bb.GetInt(cmd.bb_pos + o) == 150, "Register priority round-trips");

            var rgb = new byte[8 * 8 * 3];
            for (int i = 0; i < rgb.Length; i++) rgb[i] = (byte)i;
            var img = HyperHdrProtocol.EncodeRawImage(rgb, 8, 8);
            (type, cmd) = ReadRequest(img);
            Check(type == 2, "Image request has command_type 2");
            o = cmd.__offset(4);
            Check(o != 0 && cmd.bb.Get(cmd.bb_pos + o) == 1, "Image data_type is RawImage (1)");
            Check(cmd.__offset(8) == 0, "Image duration left at default (-1)");
            var raw = new Table(cmd.__indirect(cmd.bb_pos + cmd.__offset(6)), cmd.bb);
            Check(raw.bb.GetInt(raw.bb_pos + raw.__offset(6)) == 8 && raw.bb.GetInt(raw.bb_pos + raw.__offset(8)) == 8, "RawImage width/height round-trip");
            var data = raw.__vector_as_array<byte>(4);
            Check(data != null && data.Length == rgb.Length && data[5] == 5 && data[rgb.Length - 1] == (byte)(rgb.Length - 1), "RawImage data round-trips");

            var framed = HyperHdrProtocol.Frame(new byte[0x010203]);
            Check(framed[0] == 0 && framed[1] == 1 && framed[2] == 2 && framed[3] == 3 && framed.Length == 4 + 0x010203, "length prefix is 4-byte big-endian");
            Check(HyperHdrProtocol.ReadLength(new byte[] { 0, 0, 1, 0 }) == 256, "ReadLength parses big-endian");

            // Reply decoding, built the way HyperHDR's reply.fbs lays it out.
            var b = new FlatBufferBuilder(64);
            var err = b.CreateString("bad image");
            b.StartTable(3); b.AddOffset(0, err.Value, 0); b.AddInt(2, 150, -1); b.Finish(b.EndTable());
            var r = HyperHdrProtocol.DecodeReply(b.SizedByteArray());
            Check(r.Error == "bad image" && r.Registered == 150 && r.Video == -1, "Reply decodes error/registered and defaults video to -1");
        }

        private sealed class Target : ICommandTarget
        {
            public bool Paused;
            public HyperHdrSettings Settings;
            public void Pause() => Paused = true;
            public void Resume() => Paused = false;
            public void SetOutputs(HyperHdrSettings settings) => Settings = settings;
        }

        private static void RegressionTests()
        {
            var random = new Random(42);
            foreach (var g in new[] { new PlaneGeometry(960, 540, 960, 960),
                new PlaneGeometry(864, 480, 896, 1024), new PlaneGeometry(64, 64, 64, 64),
                new PlaneGeometry(64, 36, 64, 64), new PlaneGeometry(160, 90, 160, 160),
                new PlaneGeometry(192, 108, 192, 192), new PlaneGeometry(224, 126, 224, 224),
                new PlaneGeometry(240, 136, 240, 240) })
            {
                var y = new byte[g.YPitch * g.H];
                var c = new byte[g.CPitch * g.H / 2];
                random.NextBytes(y);
                random.NextBytes(c);
                var actual = VideoImage.Resize(y, c, g, 64, 36);
                Check(actual.AsSpan().SequenceEqual(Reference(y, c, g)), $"pixel parity {g.W}x{g.H}");
                var packet = HyperHdrProtocol.CreateImagePacket(64, 36);
                actual.CopyTo(packet, packet.Length - actual.Length);
                Check(packet.AsSpan().SequenceEqual(HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRawImage(actual, 64, 36))),
                    "reused wire packet matches fresh FlatBuffer");
                if (g.W == 960 && Environment.GetEnvironmentVariable("BENCH") == "1")
                {
                    foreach (var convert in new Func<byte[], byte[], PlaneGeometry, byte[]>[] {
                        (a, b, geometry) => Reference(a, b, geometry), (a, b, geometry) => VideoImage.Resize(a, b, geometry, 64, 36) })
                    {
                        for (int i = 0; i < 50; i++) convert(y, c, g);
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        for (int i = 0; i < 500; i++) convert(y, c, g);
                        Console.WriteLine($"500 frames: {clock.ElapsedMilliseconds} ms");
                    }
                }
            }

            var json = @"{""esp32"":{""enabled"":true},""hyperhdr"":{""enabled"":true,""host"":""192.168.1.11"",""port"":19400,""priority"":150}}";
            var settings = HyperHdrSettings.Parse(json);
            var saved = StatusJson.Build(settings.WriteJson);
            Check(!saved.Contains("esp32") && HyperHdrSettings.Parse(saved).Host == "192.168.1.11", "migrate saved target");
            Check(settings.Method == "plane" && settings.Width == 320 && settings.Fps == 30, "legacy capture defaults");
            Check(settings.OutputWidth == 64 && settings.OutputHeight == 36, "legacy RGB defaults");
            var geometry = new PlaneGeometry(240, 136, 256, 256);
            var luma = new byte[256 * 136];
            var chroma = new byte[256 * 68];
            random.NextBytes(luma);
            random.NextBytes(chroma);
            foreach (int width in new[] { 16, 32, 48, 64, 80, 96, 128, 160, 192, 240 })
            {
                var config = HyperHdrSettings.Parse(saved.Replace("\"outputWidth\":64", $"\"outputWidth\":{width}"));
                int height = width * 9 / 16;
                Check(config.OutputWidth == width && config.OutputHeight == height && config.Width == 320, "independent output size");
                var pixels = VideoImage.Resize(luma, chroma, geometry, width, height);
                Check(pixels.AsSpan().SequenceEqual(Reference(luma, chroma, geometry, width, height)), $"RGB {width}x{height}");
                var wire = HyperHdrProtocol.CreateImagePacket(width, height);
                pixels.CopyTo(wire, wire.Length - config.OutputBytes);
                Check(wire.AsSpan().SequenceEqual(HyperHdrProtocol.Frame(HyperHdrProtocol.EncodeRawImage(pixels, width, height))),
                    $"wire {width}x{height}");
            }
            var invalid = new Target();
            ServiceCommands.Execute("set-outputs", saved.Replace("\"outputWidth\":64", "\"outputWidth\":0"), invalid);
            Check(invalid.Settings == null, "reject unsupported output size");
            var tuned = saved.Replace("plane", "screen").Replace("320", "240");
            foreach (int width in new[] { 64, 128, 160, 192, 224 })
            {
                var old = tuned.Replace("240", width.ToString());
                var migrated = HyperHdrSettings.Parse(old, migrate: true);
                Check(migrated.Width == 240 && migrated.Height == 136 && migrated.Method == "screen" &&
                    migrated.Host == settings.Host && migrated.Enabled, $"migrate {width} without losing target");
                var rejected = new Target();
                ServiceCommands.Execute("set-outputs", old, rejected);
                Check(rejected.Settings == null, $"reject new requests below minimum ({width})");
            }
            var restored = HyperHdrSettings.Parse(StatusJson.Build(HyperHdrSettings.Parse(tuned).WriteJson));
            Check(restored.Method == "screen" && restored.Width == 240 && restored.Height == 136, "screen settings round trip");
            var target = new Target();
            Check(JsonDocument.Parse(ServiceCommands.Execute("set-outputs", tuned.Replace("240", "241"), target)).RootElement.GetProperty("error").GetString().Contains("Разрешение")
                && target.Settings == null, "reject unsupported capture size");
            Check(JsonDocument.Parse(ServiceCommands.Execute("set-outputs", tuned.Replace("screen", "unknown"), target)).RootElement.GetProperty("error").GetString().Contains("Метод")
                && target.Settings == null, "reject unknown method");
            var reply = ServiceCommands.Handle("42", "set-outputs", saved, target);
            Check(reply.Id == "42" && JsonDocument.Parse(reply.Result).RootElement.GetProperty("ok").GetBoolean()
                && target.Settings.Port == 19400, "set-outputs echoes id and applies the saved target");
            Check(ServiceCommands.Execute("set-outputs", json.Replace("19400", "65536"), target).Contains("65535")
                && target.Settings.Port == 19400, "invalid port rejected without changing target");
            ServiceCommands.Execute("pause", null, target);
            Check(target.Paused, "pause command");
            ServiceCommands.Execute("resume", null, target);
            Check(!target.Paused, "resume command");
            Check(ServiceCommands.Execute("rediscover", null, target).Contains("unknown command"), "no controller discovery");
        }

        // Per-pixel box filter from the original capture implementation.
        private static byte[] Reference(byte[] y, byte[] c, PlaneGeometry g, int width = 64, int height = 36)
        {
            var rgb = new byte[width * height * 3];
            for (int row = 0; row < height; row++)
            for (int col = 0; col < width; col++)
            {
                int sy = 0, su = 0, sv = 0;
                int left = col * g.W / width, right = (col + 1) * g.W / width;
                int top = row * g.H / height, bottom = (row + 1) * g.H / height;
                for (int j = top; j < bottom; j++)
                for (int i = left; i < right; i++)
                {
                    sy += y[j * g.YPitch + i];
                    int k = j / 2 * g.CPitch + (i & ~1);
                    su += c[k];
                    sv += c[k + 1];
                }
                double n = (bottom - top) * (right - left);
                Nv12.ToRgb(sy / n, su / n, sv / n, rgb.AsSpan((row * width + col) * 3, 3));
            }
            return rgb;
        }

        private static bool WaitFor(Func<bool> condition, int timeoutMs = 3000)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                if (condition()) return true;
                Thread.Sleep(10);
            }
            return condition();
        }

        private static void CaptureLoopTests()
        {
            var logs = new List<string>();
            Action<string, string> log = (e, d) => { lock (logs) logs.Add(e); };

            // A fake capture: runs until cancelled, or fails right away while fail != 0.
            var status = new CaptureStatus();
            string State() => JsonDocument.Parse(StatusJson.Build(status.WriteJson)).RootElement.GetProperty("state").GetString();
            int runs = 0, active = 0, fail = 0;
            CaptureLoop.RunCapture run = token =>
            {
                Interlocked.Increment(ref runs);
                status.Starting();
                if (Volatile.Read(ref fail) != 0) { status.Failed(CaptureFailure.Library, "no library"); return false; }
                Interlocked.Increment(ref active);
                token.WaitHandle.WaitOne();
                Interlocked.Decrement(ref active);
                return true;
            };

            using (var loop = new CaptureLoop(run, status, log, 50, new[] { 100 }))
            {
                loop.Start();
                Check(WaitFor(() => Volatile.Read(ref active) == 1) && Volatile.Read(ref runs) == 1, "capture starts after the start delay");

                loop.Pause();
                Check(loop.IsPaused && State() == "paused", "pause → state paused right away");
                Check(WaitFor(() => Volatile.Read(ref active) == 0), "pause stops the running capture");
                Thread.Sleep(300);
                Check(Volatile.Read(ref runs) == 1, "paused capture is not started again");

                loop.Restart();
                Check(WaitFor(() => Volatile.Read(ref active) == 1) && Volatile.Read(ref runs) == 2 && !loop.IsPaused && State() == "starting",
                    "resume starts capture again right away");

                Volatile.Write(ref fail, 1);
                loop.Restart();   // re-init: this run fails, then retries every 100 ms
                Check(WaitFor(() => Volatile.Read(ref runs) >= 5), "a failed capture is retried after the backoff");
                lock (logs) Check(logs.Contains("CaptureRetry"), "retries are logged");

                loop.Pause();
                Thread.Sleep(50);   // a retry that was already running finishes
                int pausedRuns = Volatile.Read(ref runs);
                Thread.Sleep(400);
                Check(Volatile.Read(ref runs) == pausedRuns && State() == "paused", "no retries while paused");

                Volatile.Write(ref fail, 0);
                loop.Restart();
                Check(WaitFor(() => Volatile.Read(ref active) == 1), "resume after failures starts capture");
            }
            Check(WaitFor(() => Volatile.Read(ref active) == 0), "Dispose stops capture");
            int disposedRuns = Volatile.Read(ref runs);
            Thread.Sleep(200);
            Check(Volatile.Read(ref runs) == disposedRuns, "nothing runs after Dispose");

            // Restart (AppControl start / resume) skips a pending retry delay.
            var status2 = new CaptureStatus();
            int runs2 = 0;
            using (var loop = new CaptureLoop(token => { Interlocked.Increment(ref runs2); return false; }, status2, log, 0, new[] { 60_000 }))
            {
                loop.Start();
                Check(WaitFor(() => Volatile.Read(ref runs2) == 1), "first run without start delay");
                Thread.Sleep(100);
                Check(Volatile.Read(ref runs2) == 1, "next retry waits for the backoff");
                loop.Restart();
                Check(WaitFor(() => Volatile.Read(ref runs2) == 2, 1000), "restart skips the retry delay");
            }

            // An exception from capture is treated like a failure: reported and retried.
            var status3 = new CaptureStatus();
            int runs3 = 0;
            using (var loop = new CaptureLoop(token =>
            {
                if (Interlocked.Increment(ref runs3) == 1) throw new InvalidOperationException("boom");
                token.WaitHandle.WaitOne();
                return true;
            }, status3, log, 0, new[] { 50 }))
            {
                loop.Start();
                Check(WaitFor(() => Volatile.Read(ref runs3) == 2), "a capture that throws is retried");
                var j = JsonDocument.Parse(StatusJson.Build(status3.WriteJson)).RootElement;
                Check(j.GetProperty("state").GetString() == "failed" && j.GetProperty("failure").ValueKind == JsonValueKind.Null
                      && j.GetProperty("error").GetString().Contains("boom"), "…and reported as failed with no failure kind");
            }
        }

        // ---------------------------------------------------------------- Samples for flatc

        private static void WriteSamples(string dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "register.bin"), HyperHdrProtocol.EncodeRegister("Tizen Ambilight", 150));
            var rgb = VideoImage.Resize(new byte[4096], new byte[2048], new PlaneGeometry(64, 64, 64, 64), 64, 36);
            File.WriteAllBytes(Path.Combine(dir, "image.bin"), HyperHdrProtocol.EncodeRawImage(rgb, 64, 36));
            Console.WriteLine($"wrote {dir}/register.bin and {dir}/image.bin");
        }

        private static int EndToEnd(string host, int port, int httpPort)
        {
            var settings = HyperHdrSettings.Parse($@"{{ ""hyperhdr"": {{ ""enabled"": true, ""host"": ""{host}"", ""port"": {port}, ""priority"": 150 }} }}");
            var log = new List<string>();
            using var output = new HyperHdrOutput(settings, (e, d) => { lock (log) log.Add($"{e}: {d}"); Console.WriteLine($"[log] {e}: {d}"); });
            output.Start();

            // ~7 fps for 6 s, colors cycling so HyperHDR sees changing input.
            for (int i = 0; i < 42; i++)
            {
                var rgb = new byte[64 * 36 * 3];
                for (int k = 0; k < rgb.Length; k += 3) { rgb[k] = (byte)(i * 6); rgb[k + 1] = 80; rgb[k + 2] = (byte)(255 - i * 6); }
                rgb.AsSpan().CopyTo(output.Pixels);
                output.Publish();
                Thread.Sleep(140);
            }

            Check(output.IsConnected, "still connected after 6 s of streaming");
            Check(output.RepliesReceived >= 30, $"HyperHDR replied to the register + images (replies={output.RepliesReceived})");
            lock (log) Check(!log.Exists(l => l.StartsWith("HyperHdrReplyError")), "no error replies from HyperHDR");

            // Ask HyperHDR whether our source is registered, while still connected.
            string info = "";
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
                var resp = http.PostAsync($"http://{host}:{httpPort}/json-rpc",
                    new StringContent(@"{""command"":""serverinfo""}", Encoding.UTF8, "application/json")).Result;
                info = resp.Content.ReadAsStringAsync().Result;
            }
            catch (Exception ex) { info = "request failed: " + ex.Message; }
            bool listed = info.Contains("Tizen Ambilight");
            Check(listed, "serverinfo lists the 'Tizen Ambilight' source");
            if (!listed) Console.WriteLine(info.Length > 2000 ? info.Substring(0, 2000) : info);

            // Failure handling, driven by shell commands from CI (skipped when not set).
            string pause = Environment.GetEnvironmentVariable("HH_PAUSE");
            string resume = Environment.GetEnvironmentVariable("HH_RESUME");
            string kill = Environment.GetEnvironmentVariable("HH_KILL");
            string start = Environment.GetEnvironmentVariable("HH_START");
            if (pause != null && resume != null && kill != null && start != null)
            {
                // Frozen server: the socket stays open but nothing answers — like a host that
                // lost power. Only the reply-based liveness check can notice this.
                Shell(pause);
                bool dropped = StreamUntil(output, () => !output.IsConnected, 10_000);
                Check(dropped, "frozen server is detected by the liveness check");
                lock (log) Check(log.Exists(l => l.StartsWith("HyperHdrDisconnected") && l.Contains("no reply")), "disconnect reason is 'no reply'");
                Shell(resume);
                Check(StreamUntil(output, () => output.IsConnected && output.RepliesReceived > 3, 20_000), "reconnects and gets replies after the server resumes");

                // Server restart: the connection closes; the output must reconnect on its own.
                Shell(kill);
                Check(StreamUntil(output, () => !output.IsConnected, 10_000), "closed connection is detected");
                Shell(start);
                Check(StreamUntil(output, () => output.IsConnected && output.RepliesReceived > 3, 40_000), "reconnects after the server restarts");
            }

            Console.WriteLine(_failures == 0 ? "E2E PASSED" : $"E2E: {_failures} FAILURE(S)");
            return _failures == 0 ? 0 : 1;
        }

        // Keeps offering frames at ~7 fps until the condition holds or the timeout expires.
        private static bool StreamUntil(HyperHdrOutput output, Func<bool> condition, int timeoutMs)
        {
            long deadline = Environment.TickCount64 + timeoutMs;
            var rgb = new byte[64 * 36 * 3];
            while (Environment.TickCount64 < deadline)
            {
                if (condition()) return true;
                rgb.AsSpan().CopyTo(output.Pixels);
                output.Publish();
                Thread.Sleep(140);
            }
            return condition();
        }

        private static void Shell(string command)
        {
            Console.WriteLine($"$ {command}");
            using var p = System.Diagnostics.Process.Start("bash", new[] { "-c", command });
            p.WaitForExit();
        }
    }
}
