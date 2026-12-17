// Tests for the Tizen-independent parts of tv/service. No test framework on purpose:
// it runs as a plain console app in CI.
//
using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;

namespace Service
{
    static partial class Program
    {
        private static int _failures;

        static int Main(string[] args)
        {
            UdpTests();
            RegressionTests();
            CaptureLoopTests();
            VideoPlaneTests();

            Console.WriteLine(_failures == 0 ? "ALL TESTS PASSED" : $"{_failures} FAILURE(S)");
            return _failures == 0 ? 0 : 1;
        }

        private static void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
            if (!ok) _failures++;
        }

        private sealed class Target : ICommandTarget
        {
            public bool Paused;
            public LumoSettings Settings;
            public void Pause() => Paused = true;
            public void Resume() => Paused = false;
            public void SetOutputs(LumoSettings settings) => Settings = settings;
        }

        private static void RegressionTests()
        {
            var json = @"{""esp32"":{""enabled"":true},""hyperhdr"":{""enabled"":true,""host"":""192.168.1.11"",""port"":19400,""priority"":150}}";
            var settings = LumoSettings.Parse(json);
            var saved = StatusJson.Build(settings.WriteJson);
            Check(!saved.Contains("esp32") && LumoSettings.Parse(saved).Host == "192.168.1.11", "migrate saved target");
            Check(settings.Method == "plane" && settings.Width == 320 && settings.Fps == 30, "legacy capture defaults");
            Check(settings.Fec && !saved.Contains("priority") && !saved.Contains("hyperhdr"), "legacy target migrates to Lumo FEC");
            foreach (var mode in new[] { "tcp", "udp", "udp-fec" })
            {
                var oldTarget = json.Replace("150", $"150,\"transport\":\"{mode}\"");
                var parsed = LumoSettings.Parse(oldTarget, migrate: true);
                Check(parsed.Fec == (mode != "udp") && parsed.Host == settings.Host, $"migrate {mode} settings");
            }
            var tuned = saved.Replace("plane", "screen").Replace("320", "240");
            foreach (int width in new[] { 64, 128, 160, 192, 224 })
            {
                var old = tuned.Replace("240", width.ToString());
                var migrated = LumoSettings.Parse(old, migrate: true);
                Check(migrated.Width == 240 && migrated.Height == 136 && migrated.Method == "screen" &&
                    migrated.Host == settings.Host && migrated.Enabled, $"migrate {width} without losing target");
                var rejected = new Target();
                ServiceCommands.Execute("set-outputs", old, rejected);
                Check(rejected.Settings == null, $"reject new requests below minimum ({width})");
            }
            var restored = LumoSettings.Parse(StatusJson.Build(LumoSettings.Parse(tuned).WriteJson));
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
    }
}
