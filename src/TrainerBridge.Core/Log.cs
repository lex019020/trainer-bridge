using System.Collections.Concurrent;
using System.Text;

namespace TrainerBridge.Core;

/// <summary>Tiny thread-safe logger: console and/or a daily file, plus a ring of recent lines for the status endpoint.</summary>
public static class Log
{
    static readonly object Gate = new();
    static StreamWriter? _file;
    static bool _console;
    static readonly ConcurrentQueue<string> Recent = new();

    public static string? FilePath { get; private set; }

    public static void Init(string? directory, string prefix, bool console)
    {
        _console = console;
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        FilePath = Path.Combine(directory, $"{prefix}-{DateTime.Now:yyyy-MM-dd}.log");
        var stream = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _file = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        Cleanup(directory, prefix, keepDays: 14);
    }

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERR", ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}");

    public static IReadOnlyList<string> Tail(int count) => Recent.ToArray().TakeLast(count).ToArray();

    static void Write(string level, string message)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {message}";
        lock (Gate)
        {
            if (_console) Console.WriteLine(line);
            try { _file?.WriteLine(line); } catch (IOException) { }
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
