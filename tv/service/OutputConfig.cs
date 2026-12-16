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
        public string Origin => "Tizen Ambilight";

        public static HyperHdrSettings Load(string saved, string bundled)
        {
            foreach (var path in new[] { saved, bundled })
            {
                if (!File.Exists(path)) continue;
                try { return Parse(File.ReadAllText(path)); }
                catch (Exception e) { Console.Error.WriteLine(e.Message); }
            }
            return new HyperHdrSettings();
        }

        // Older saved files may contain extra sections. Only read the HyperHDR target.
        public static HyperHdrSettings Parse(string json)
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
            w.WriteEndObject();
            w.WriteEndObject();
        }
    }
}
