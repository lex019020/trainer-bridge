using System.Collections.Concurrent;
using System.Text;

namespace TrainerBridge.Core;

/// <summary>
/// Tiny thread-safe logger: console and/or a file per day, plus a ring of recent lines for the status endpoint. The tray
/// app runs for days: the first line after midnight begins the new day's file, and files older than two weeks go then
/// (and at the start).
/// </summary>
public static class Log
{
    const int KeepDays = 14;
    static readonly object Gate = new();
    static StreamWriter? _file;
    static string _directory = "", _prefix = "";
    static DateTime _fileDay;
    static bool _console;
    static readonly ConcurrentQueue<string> Recent = new();

    /// <summary>Today's file (it changes at midnight).</summary>
    public static string? FilePath { get; private set; }

    public static void Init(string? directory, string prefix, bool console)
    {
        lock (Gate)
        {
            _console = console;
            if (directory is null) return;
            Directory.CreateDirectory(directory);
            (_directory, _prefix) = (directory, prefix);
            Open(DateTime.Now.Date);
        }
    }

    /// <summary>Switches to the file of <paramref name="day"/> (under <see cref="Gate"/>).</summary>
    static void Open(DateTime day)
    {
        _fileDay = day;   // also when the open fails: the old file goes on, and the next day tries again
        var path = Path.Combine(_directory, $"{_prefix}-{day:yyyy-MM-dd}.log");
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _file?.Dispose();
        _file = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        FilePath = path;
        Cleanup(_directory, _prefix, KeepDays);
    }

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    public static IReadOnlyList<string> Tail(int count) => Recent.ToArray().TakeLast(count).ToArray();

    static void Write(string level, string message)
    {
        var now = DateTime.Now;
        var line = $"{now:HH:mm:ss.fff} {level} {message}";
        lock (Gate)
        {
            if (_console) Console.WriteLine(line);
            try
            {
                if (_file is not null && now.Date != _fileDay) Open(now.Date);
                _file?.WriteLine(line);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Recent.Enqueue(line);
        while (Recent.Count > 200) Recent.TryDequeue(out _);
    }

    static void Cleanup(string directory, string prefix, int keepDays)
    {
        try
        {
            foreach (var f in Directory.GetFiles(directory, $"{prefix}-*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static string Hex(ReadOnlySpan<byte> b)
    {
        var sb = new StringBuilder(b.Length * 3);
        foreach (var x in b) sb.Append(sb.Length > 0 ? " " : "").Append(x.ToString("X2"));
        return sb.ToString();
    }
}
