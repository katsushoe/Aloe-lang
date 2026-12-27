using System;
using System.Globalization;
using System.IO;
using System.Threading;

namespace Aloe.CommonLib
{
    public enum AloeLogLevel
    {
        // Decision 0074: Trace and Fatal surround the original levels; existing values are unchanged.
        Trace = -1,
        Debug = 0,
        Info = 1,
        Warning = 2,
        Error = 3,
        Fatal = 4,
    }

    public sealed class AloeLoggingSettings
    {
        public bool Enabled { get; set; } = true;
        public bool ConsoleEnabled { get; set; } = true;
        public bool FileEnabled { get; set; } = true;
        public string Directory { get; set; } = "logs";
        public string FileName { get; set; } = "aloe.log";
        public bool IncludeTimestamp { get; set; } = true;
        public AloeLogLevel MinimumLevel { get; set; } = AloeLogLevel.Debug;
    }

    public sealed class AloeLogger
    {
        private const int FileAttempts = 50;
        private static readonly TimeSpan FileRetryDelay = TimeSpan.FromMilliseconds(20);

        private readonly object _sync = new();
        private bool _fileFailed;
        private readonly string _baseDirectory;

        public AloeLogger(AloeLoggingSettings settings, string? baseDirectory = null)
        {
            Settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
                ? Environment.CurrentDirectory
                : Path.GetFullPath(baseDirectory);
        }

        public AloeLoggingSettings Settings { get; }

        /// <summary>Optional extra destination that receives every written line (embedding hosts, tests).</summary>
        public Action<string>? LineWriter { get; set; }

        public string LogDirectoryPath => Path.GetFullPath(
            Path.IsPathRooted(Settings.Directory)
                ? Settings.Directory
                : Path.Combine(_baseDirectory, Settings.Directory));

        public string LogFilePath => Path.Combine(LogDirectoryPath, Settings.FileName);

        public void Debug(string message) => Write(AloeLogLevel.Debug, message);
        public void Info(string message) => Write(AloeLogLevel.Info, message);
        public void Warning(string message) => Write(AloeLogLevel.Warning, message);
        public void Error(string message) => Write(AloeLogLevel.Error, message);

        public void Write(AloeLogLevel level, string message)
        {
            if (!Settings.Enabled || level < Settings.MinimumLevel)
                return;

            var line = FormatLine(level, message ?? string.Empty);
            lock (_sync)
            {
                LineWriter?.Invoke(line);
                if (Settings.ConsoleEnabled)
                    Console.WriteLine(line);

                if (Settings.FileEnabled && !_fileFailed)
                    AppendToFile(line);
            }
        }

        // Another process may hold the log file for a moment. A log that stays unwritable must not
        // stop the compiler or the VM: it is reported once and the file is left out from then on.
        private void AppendToFile(string line)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.CreateDirectory(LogDirectoryPath);
                    File.AppendAllText(LogFilePath, line + Environment.NewLine);
                    return;
                }
                catch (IOException) when (attempt < FileAttempts)
                {
                    Thread.Sleep(FileRetryDelay);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _fileFailed = true;
                    Console.Error.WriteLine($"Cannot write the log file '{Settings.FileName}': {exception.GetType().Name}. File logging is off for this run.");
                    return;
                }
            }
        }

        private string FormatLine(AloeLogLevel level, string message)
        {
            var prefix = Settings.IncludeTimestamp
                ? $"[{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture)}] "
                : string.Empty;
            return $"{prefix}[{level.ToString().ToUpperInvariant()}] {message}";
        }
    }
}
