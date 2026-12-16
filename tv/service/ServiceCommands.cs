using System;

namespace Service
{
    // What the launcher's commands act on (implemented by App).
    interface ICommandTarget
    {
        void Pause();        // stop capture until Resume; outputs stay connected
        void Resume();       // re-initialise capture right away
        void SetOutputs(HyperHdrSettings outputs);
    }

    static class ServiceCommands
    {
        public const string Pause = "pause";
        public const string Resume = "resume";
        public const string SetOutputs = "set-outputs";
        public const int MaxIdLength = 64;

        private const string Expected = "pause, resume or set-outputs";

        public static (string Result, string Id) Handle(string id, string command, string outputs, ICommandTarget target)
        {
            if (id != null && id.Length > MaxIdLength)
                return (ResultJson($"id is longer than {MaxIdLength} characters; the command was not run"), null);
            return (Execute(command, outputs, target), id);
        }

        public static string Execute(string command, string outputs, ICommandTarget target)
        {
            string error;
            try { error = Dispatch(command, outputs, target); }
            catch (Exception ex) { error = $"{command} failed: {ex.Message}"; }
            return ResultJson(error);
        }

        // Returns null on success, otherwise the error.
        private static string Dispatch(string command, string outputs, ICommandTarget target)
        {
            switch (command)
            {
                case null:
                case "":
                    return $"missing command (expected a string: {Expected})";
                case Pause: target.Pause(); return null;
                case Resume: target.Resume(); return null;
                case SetOutputs:
                {
                    if (outputs == null) return "set-outputs needs \"outputs\": the output settings as a JSON string";
                    target.SetOutputs(HyperHdrSettings.Parse(outputs));
                    return null;
                }
                default: return $"unknown command \"{command}\" (expected {Expected})";
            }
        }

        // {"ok": error == null, "error": error}
        public static string ResultJson(string error) => StatusJson.Build(w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("ok", error == null);
            w.WriteString("error", error);
            w.WriteEndObject();
        });
    }
}
