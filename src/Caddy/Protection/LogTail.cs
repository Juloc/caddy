using System.Security.Cryptography;
using System.Text;

namespace Caddy.Protection;

/// <summary>Where a reader stopped: the hash of the first bytes of the file (its identity), how many bytes that was, and the offset.</summary>
public sealed record TailCheckpoint(byte[] HeadHash, int HeadLen, long Offset);

public sealed record TailResult(IReadOnlyList<string> Lines, TailCheckpoint Checkpoint, bool Gap, int Skipped, bool More);

/// <summary>
/// A bounded reader of a growing log file (ARCHITECTURE.md, sections 6 and 10): it looks at the length first and does nothing when there is nothing new, reads at most
/// <see cref="MaxBytes"/> per cycle, takes only complete lines, skips a line longer than 64 KiB (counted), and knows a rotated or truncated file by the hash of its first
/// bytes. When the file is another one it starts at the beginning and says there was a gap. Used by the guard's event file now and by the statistics of milestone 5.
/// </summary>
public static class LogTail
{
    public const int MaxBytes = 8 << 20, MaxLine = 64 << 10, HeadBytes = 4096, HeadChars = 4096, TailChars = 2048;
    /// <summary>Between the kept beginning and the kept end of a line that was too long (a control character: it cannot occur in a JSON line).</summary>
    public const string TruncatedMarker = "\u0001";

    private static byte[] Head(FileStream fs, int length)
    {
        var buffer = new byte[length]; fs.Position = 0;
        var read = 0; int n;
        while (read < length && (n = fs.Read(buffer, read, length - read)) > 0) read += n;
        return SHA256.HashData(buffer.AsSpan(0, read));
    }

    /// <param name="startFromEnd">With no checkpoint: begin this many bytes before the end (null: at the beginning).</param>
    public static TailResult Read(string path, TailCheckpoint? checkpoint, long? startFromEnd = null, int maxBytes = MaxBytes)
    {
        if (!File.Exists(path)) return new TailResult([], checkpoint ?? new TailCheckpoint([], 0, 0), false, 0, false);
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var length = fs.Length;
        var gap = false; long offset;
        if (checkpoint is null)
        {
            offset = startFromEnd is { } back ? Math.Max(0, length - back) : 0;
            if (offset > 0) { fs.Position = offset - 1; if (fs.ReadByte() != '\n') { while (fs.Position < length && fs.ReadByte() != '\n') { } offset = fs.Position; } }   // begin at a line
        }
        else
        {
            var sameFile = checkpoint.HeadLen <= length && checkpoint.HeadLen > 0 && Head(fs, checkpoint.HeadLen).AsSpan().SequenceEqual(checkpoint.HeadHash);
            if (!sameFile || length < checkpoint.Offset) { offset = 0; gap = checkpoint.HeadLen > 0; } else offset = checkpoint.Offset;   // another file, or one that was cut short
        }
        if (length - offset <= 0)
        {
            var hl0 = (int)Math.Min(HeadBytes, length);
            return new TailResult([], new TailCheckpoint(hl0 == 0 ? [] : Head(fs, hl0), hl0, offset), gap, 0, false);
        }
        var toRead = (int)Math.Min(length - offset, maxBytes);
        var buffer = new byte[toRead]; fs.Position = offset;
        var got = 0; int r;
        while (got < toRead && (r = fs.Read(buffer, got, toRead - got)) > 0) got += r;
        var lastNewline = Array.LastIndexOf(buffer, (byte)'\n', got - 1);
        var consumed = lastNewline + 1;
        var lines = new List<string>(); var skipped = 0; var start = 0;
        if (consumed == 0 && got >= MaxLine) { consumed = got; skipped++; }                                   // a line with no end within the limit: given up, not waited for
        else for (var i = 0; i < consumed; i++)
            if (buffer[i] == '\n')
            {
                var len = i - start;
                // a line longer than the limit is not read whole and not dropped: its beginning (who, what) and its end (the answer) are kept, joined by a marker, so a client cannot hide from the
                // rating by padding its headers (review of milestone 4, point 9); it is counted as skipped too
                if (len > MaxLine) { skipped++; lines.Add(Encoding.UTF8.GetString(buffer, start, HeadChars) + TruncatedMarker + Encoding.UTF8.GetString(buffer, start + len - TailChars, TailChars)); }
                else if (len > 0) lines.Add(Encoding.UTF8.GetString(buffer, start, len).TrimEnd('\r'));
                start = i + 1;
            }
        var hl = (int)Math.Min(HeadBytes, length);
        return new TailResult(lines, new TailCheckpoint(Head(fs, hl), hl, offset + consumed), gap, skipped, offset + consumed < length && consumed > 0 && (length - offset) > maxBytes);
    }
}
