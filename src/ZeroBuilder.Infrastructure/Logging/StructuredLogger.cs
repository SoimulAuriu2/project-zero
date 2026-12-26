using System.Text.Json;

namespace ZeroBuilder.Infrastructure.Logging;

public enum LogLevel
{
    Debug,
    Info,
    Warning,
    Error
}

public sealed record LogEntry(
    DateTimeOffset TimestampUtc,
    LogLevel Level,
    string Category,
    string Message)
{
    public string FormattedLine =>
        $"[{TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss}] [{Level,-7}] [{Category}] {Message}";
}

/// <summary>
/// Thread-safe session logger writing both human-readable .log and structured .jsonl files.
/// </summary>
public sealed class StructuredLogger : IDisposable
{
    private readonly object _sync = new();
    private readonly List<LogEntry> _entries = [];
    private readonly StreamWriter _textWriter;
    private readonly StreamWriter _jsonlWriter;
    private readonly int _maxBufferedEntries;
    private bool _disposed;

    public StructuredLogger(string logsDirectory, int maxBufferedEntries = 2000)
    {
        Directory.CreateDirectory(logsDirectory);
        LogsDirectory = logsDirectory;
        _maxBufferedEntries = maxBufferedEntries;

        var stamp = $"{DateTimeOffset.Now:yyyyMMdd-HHmmss}-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..4]}";
        TextLogPath = Path.Combine(logsDirectory, $"session-{stamp}.log");
        JsonlLogPath = Path.Combine(logsDirectory, $"session-{stamp}.jsonl");

        _textWriter = new StreamWriter(new FileStream(TextLogPath, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true
        };
        _jsonlWriter = new StreamWriter(new FileStream(JsonlLogPath, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            AutoFlush = true
        };
    }

    public string LogsDirectory { get; }
    public string TextLogPath { get; }
    public string JsonlLogPath { get; }

    public event Action<LogEntry>? EntryLogged;

    public IReadOnlyList<LogEntry> GetSnapshot()
    {
        lock (_sync)
        {
            return _entries.ToList();
        }
    }

    public void Info(string category, string message) => Log(LogLevel.Info, category, message);
    public void Warning(string category, string message) => Log(LogLevel.Warning, category, message);
    public void Error(string category, string message) => Log(LogLevel.Error, category, message);
    public void Debug(string category, string message) => Log(LogLevel.Debug, category, message);

    public void Log(LogLevel level, string category, string message)
    {
        var entry = new LogEntry(DateTimeOffset.UtcNow, level, category, message);
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _entries.Add(entry);
            if (_entries.Count > _maxBufferedEntries)
            {
                _entries.RemoveAt(0);
            }

            _textWriter.WriteLine(entry.FormattedLine);
            _jsonlWriter.WriteLine(JsonSerializer.Serialize(entry));
        }

        EntryLogged?.Invoke(entry);
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _textWriter.Dispose();
            _jsonlWriter.Dispose();
        }
    }
}
