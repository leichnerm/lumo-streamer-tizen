using System;
using System.IO;
using System.Text.Json;

namespace Service
{
    sealed class HyperHdrSettings
    {
        public bool Enabled { get; private set; }
        public string Host { get; private set; } = "";
        public int Port { get; private set; } = 19400;
        public int Priority { get; private set; } = 150;
        public string Method { get; private set; } = "plane";
        public int Width { get; private set; } = 320;
        public int Height { get; private set; } = 180;
        public string Transport { get; private set; } = "tcp";
        public bool Udp => Transport != "tcp";
        public bool Nv12Output { get; private set; }
        public int OutputWidth { get; private set; } = 64;
        public int OutputHeight => OutputWidth * 9 / 16;
        public int OutputBytes => OutputWidth * OutputHeight * 3;
        public int Fps { get; private set; } = 30;
        public int IdleMs { get; private set; } = 300;
        public int BlankMs { get; private set; } = 700;
        public string Origin => "Tizen Ambilight";

        public static HyperHdrSettings Load(string saved, string bundled)
        {
            foreach (var path in new[] { saved, bundled })
            {
                if (!File.Exists(path)) continue;
                try { return Parse(File.ReadAllText(path), migrate: true); }
                catch (Exception e) { Console.Error.WriteLine(e.Message); }
            }
            return new HyperHdrSettings();
        }

        // Older saved files may contain extra sections. Only read the HyperHDR target.
        public static HyperHdrSettings Parse(string json, bool migrate = false)
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions {
                CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
            });
            var h = doc.RootElement.GetProperty("hyperhdr");
            var settings = new HyperHdrSettings {
                Enabled = h.GetProperty("enabled").GetBoolean(),
                Host = h.GetProperty("host").GetString()?.Trim() ?? "",
                Port = h.GetProperty("port").GetInt32(),
                Priority = h.GetProperty("priority").GetInt32()
            };
            if (settings.Enabled && Uri.CheckHostName(settings.Host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))
                throw new FormatException("Укажите IPv4 или имя сервера");
            if (settings.Port < 1 || settings.Port > 65535) throw new FormatException("Порт от 1 до 65535");
            if (settings.Priority < HyperHdrProtocol.MinPriority || settings.Priority > HyperHdrProtocol.MaxPriority)
                throw new FormatException("Приоритет от 50 до 250");
            if (h.TryGetProperty("transport", out var transport))
            {
                settings.Transport = transport.GetString();
                if (settings.Transport is not ("tcp" or "udp" or "udp-fec")) throw new FormatException("Протокол передачи");
            }
            if (h.TryGetProperty("nv12", out var nv12)) settings.Nv12Output = nv12.GetBoolean();
            if (h.TryGetProperty("outputWidth", out var outputWidth))
            {
                settings.OutputWidth = outputWidth.GetInt32();
                if (settings.OutputWidth is not (16 or 32 or 48 or 64 or 80 or 96 or 128 or 160 or 192 or 240))
                    throw new FormatException("Разрешение вывода в HyperHDR");
            }
            if (h.TryGetProperty("method", out var method))
            {
                settings.Method = method.GetString();
                if (settings.Method is not ("screen" or "plane" or "auto")) throw new FormatException("Метод захвата");
                settings.Width = h.GetProperty("width").GetInt32();
                // Preserve the server and capture method from older TV settings.
                if (migrate && settings.Width is 64 or 128 or 160 or 192 or 224) settings.Width = 240;
                settings.Height = settings.Width switch {
                    240 => 136, 320 => 180, 480 => 270, 960 => 540,
                    _ => throw new FormatException("Разрешение захвата")
                };
                settings.Fps = h.GetProperty("fps").GetInt32();
                settings.IdleMs = h.GetProperty("idleMs").GetInt32();
                settings.BlankMs = h.GetProperty("blankMs").GetInt32();
                if (settings.Fps < 0 || settings.Fps > 60 || settings.IdleMs < 50 || settings.IdleMs > 1000 ||
                    settings.BlankMs < 0 || settings.BlankMs > 5000) throw new FormatException("Недопустимый интервал");
            }
            return settings;
        }

        public void WriteJson(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteStartObject("hyperhdr");
            w.WriteBoolean("enabled", Enabled);
            w.WriteString("host", Host);
            w.WriteNumber("port", Port);
            w.WriteNumber("priority", Priority);
            w.WriteString("method", Method);
            w.WriteNumber("width", Width);
            w.WriteString("transport", Transport);
            w.WriteBoolean("nv12", Nv12Output);
            w.WriteNumber("outputWidth", OutputWidth);
            w.WriteNumber("fps", Fps);
            w.WriteNumber("idleMs", IdleMs);
            w.WriteNumber("blankMs", BlankMs);
            w.WriteEndObject();
            w.WriteEndObject();
        }
    }
}
