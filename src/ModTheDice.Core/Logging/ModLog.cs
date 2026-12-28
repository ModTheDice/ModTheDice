using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace ModTheDice.Logging
{
    public readonly struct LogEntry
    {
        public DateTime Timestamp { get; }
        public string Level { get; }
        public string Source { get; }
        public string Message { get; }

        public LogEntry(DateTime timestamp, string level, string source, string message)
        {
            Timestamp = timestamp;
            Level = level;
            Source = source;
            Message = message;
        }

        public override string ToString() => $"[{Timestamp:HH:mm:ss}][{Level}][{Source}] {Message}";
    }

    public static class ModLog
    {
        private const int MaxEntries = 500;
        private static readonly object Sync = new object();
        private static readonly Queue<LogEntry> History = new Queue<LogEntry>(MaxEntries);
        private static ManualLogSource? _bepInExLogger;
        public static bool VerboseEnabled { get; set; }

        internal static void Initialize(ManualLogSource logger, bool verbose)
        {
            _bepInExLogger = logger;
            VerboseEnabled = verbose;
        }

        public static void Info(string message, string source = "ModTheDice")
        {
            Record("INFO", source, message);
            _bepInExLogger?.LogInfo($"[{source}] {message}");
        }

        public static void Debug(string message, string source = "ModTheDice")
        {
            if (!VerboseEnabled) return;
            Record("DEBUG", source, message);
            _bepInExLogger?.LogDebug($"[{source}] {message}");
        }

        public static void Warn(string message, string source = "ModTheDice")
        {
            Record("WARN", source, message);
            _bepInExLogger?.LogWarning($"[{source}] {message}");
        }

        public static void Error(string message, string source = "ModTheDice")
        {
            Record("ERROR", source, message);
            _bepInExLogger?.LogError($"[{source}] {message}");
        }

        public static void Error(Exception ex, string context, string source = "ModTheDice")
        {
            Error($"{context}: {ex}", source);
        }

        public static LogEntry[] GetSnapshot()
        {
            lock (Sync)
            {
                return History.ToArray();
            }
        }

        public static void ClearHistory()
        {
            lock (Sync)
            {
                History.Clear();
            }
        }

        private static void Record(string level, string source, string message)
        {
            lock (Sync)
            {
                if (History.Count >= MaxEntries)
                {
                    History.Dequeue();
                }
                History.Enqueue(new LogEntry(DateTime.Now, level, source, message));
            }
        }
    }

    public sealed class ScopedModLogger
    {
        private readonly string _modId;

        public ScopedModLogger(string modId)
        {
            _modId = modId;
        }

        public void Info(string message) => ModLog.Info(message, _modId);
        public void Debug(string message) => ModLog.Debug(message, _modId);
        public void Warn(string message) => ModLog.Warn(message, _modId);
        public void Error(string message) => ModLog.Error(message, _modId);
        public void Error(Exception ex, string context) => ModLog.Error(ex, context, _modId);
    }
}
