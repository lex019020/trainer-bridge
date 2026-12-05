using System.Text;

namespace TrainerBridge.Core;

/// <summary>
/// Another program's log file as it grows, looked at often (the Zwift app's <c>Log.txt</c> twice a second while the
/// bridge waits for it): each look reads only what was added since the last one, whole lines only (a line still being
/// written waits for the next look). When the program has begun a new file (the old one moved aside), the first bytes
/// differ or the file is shorter, and the lines start over.
/// </summary>
public sealed class LogTail
{
    const int HeadBytes = 64;
    readonly Func<Stream> _open;
    readonly List<string> _lines = [];
    long _pos;
    byte[]? _head;

    public LogTail(string path) : this(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { }

    /// <summary>For tests: a stream that changes under the reader the way a file can.</summary>
    internal LogTail(Func<Stream> open) => _open = open;

    /// <summary>The file's whole lines so far.</summary>
    public IReadOnlyList<string> Lines => _lines;

    /// <summary>Reads what was added; true when there are new lines. A missing or locked file is left for the next look.</summary>
    public bool Read()
    {
        try
        {
            using var fs = _open();
            long length = fs.Length;
            if (_pos > 0 && (length < _pos || !SameHead(fs))) { _lines.Clear(); _pos = 0; _head = null; }
            if (length <= _pos) return false;
            fs.Seek(_pos, SeekOrigin.Begin);
            var added = new byte[length - _pos];
            int got = 0;
            while (got < added.Length && fs.Read(added, got, added.Length - got) is var n and > 0) got += n;
            if (got == 0) return false;   // cut short after the length was read: the next look starts over
            int end = Array.LastIndexOf(added, (byte)'\n', got - 1);   // (a '\n' is never part of a longer UTF-8 character)
            if (end < 0) return false;
            int start = 0;
            if (_pos == 0)
            {
                _head = added[..Math.Min(HeadBytes, end + 1)];
                if (end >= 2 && added[0] == 0xEF && added[1] == 0xBB && added[2] == 0xBF) start = 3;   // a UTF-8 mark is no text
            }
            var parts = Encoding.UTF8.GetString(added, start, end + 1 - start).Split('\n');
            for (int i = 0; i < parts.Length - 1; i++) _lines.Add(parts[i].TrimEnd('\r'));   // (the last part: after the last '\n')
            _pos += end + 1;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    bool SameHead(Stream fs)
    {
        if (_head is null) return true;
        var now = new byte[_head.Length];
        fs.Seek(0, SeekOrigin.Begin);
        int got = 0;
        while (got < now.Length && fs.Read(now, got, now.Length - got) is var n and > 0) got += n;
        return got == now.Length && now.AsSpan().SequenceEqual(_head);
    }
}
