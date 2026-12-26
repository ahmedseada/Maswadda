using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace Maswadda.Application.Services;

/// <summary>Why a file has no text to show.</summary>
public enum TextFileProblem
{
    None = 0,
    Binary = 1,
    TooBig = 2,
    Unreadable = 3
}

/// <summary>How a text file is written, so that saving changes only the words.</summary>
/// <param name="CodePage">Its encoding.</param>
/// <param name="HasMark">It starts with a byte order mark.</param>
/// <param name="LineEnd">The one line end it uses, or null when it has none or several kinds.</param>
/// <param name="Hash">Of its bytes: tells whether the file changed since.</param>
public sealed record TextFileFormat(int CodePage, bool HasMark, string? LineEnd, string Hash);

/// <summary>A file read as text, or why that is not possible.</summary>
public sealed record TextFileRead(TextFileProblem Problem, string Text, TextFileFormat? Format, string Message = "");

/// <summary>What became of a save.</summary>
public enum TextFileSaveResult
{
    Saved = 0,

    /// <summary>The file holds something else than when it was read; nothing was written.</summary>
    Changed = 1,

    /// <summary>The file is no longer there; nothing was written.</summary>
    Missing = 2,
    Failed = 3
}

/// <summary>A save, with the file's new state or what went wrong.</summary>
public sealed record TextFileSave(TextFileSaveResult Result, TextFileFormat? Format = null, string Message = "");

/// <summary>Reads text files of any encoding, and writes them the way they were. It can wait long for a disk: never call it on the window's thread.</summary>
public static class TextFile
{
    private const int Beginning = 8192;

    private static readonly Encoding[] WithMark =
    [
        new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true), // before UTF-16, whose mark it starts with
        new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true),
        new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true)
    ];

    /// <summary>Never throws for what a disk can do; a cancelled read throws.</summary>
    public static TextFileRead Read(string path, long maxBytes, CancellationToken ct = default)
    {
        string name = Path.GetFileName(path);
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] start = new byte[(int)Math.Min(Beginning, file.Length)];
            start = start[..file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false)];
            if (Mark(start) is null && start.Contains((byte)0))
            {
                return new TextFileRead(TextFileProblem.Binary, string.Empty, null, $"{name} is not a text file.");
            }

            if (file.Length > maxBytes)
            {
                return new TextFileRead(TextFileProblem.TooBig, string.Empty, null, $"{name} is too big for a card ({file.Length / 1024:N0} KB; the limit in Settings is {maxBytes / 1024:N0} KB).");
            }

            ct.ThrowIfCancellationRequested();
            using var rest = new MemoryStream();
            rest.Write(start);
            file.CopyTo(rest);
            return Decode(rest.ToArray(), name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            string why = ex switch
            {
                FileNotFoundException or DirectoryNotFoundException => "is no longer there",
                UnauthorizedAccessException or SecurityException => "can't be read: no access",
                _ => "can't be read now; another program may be using it"
            };
            return new TextFileRead(TextFileProblem.Unreadable, string.Empty, null, $"{name} {why}.");
        }
    }

    /// <summary>
    /// Writes <paramref name="text"/> to the file the way it was written. Unless <paramref name="replace"/> is set, only while the
    /// file is still what <paramref name="format"/> says; it is open from that look to the last byte, so nobody writes between them.
    /// </summary>
    public static TextFileSave Write(string path, string text, TextFileFormat format, bool replace)
    {
        ArgumentNullException.ThrowIfNull(format);
        string name = Path.GetFileName(path);
        try
        {
            byte[] bytes = Encode(text, format);
            using var file = new FileStream(path, replace ? FileMode.OpenOrCreate : FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
            if (!replace && Convert.ToHexStringLower(SHA256.HashData(file)) != format.Hash)
            {
                return new TextFileSave(TextFileSaveResult.Changed);
            }

            file.Position = 0;
            file.Write(bytes);
            file.SetLength(bytes.Length);
            file.Flush(flushToDisk: true);
            return new TextFileSave(TextFileSaveResult.Saved, format with { Hash = HashOf(bytes) });
        }
        catch (EncoderFallbackException)
        {
            return new TextFileSave(TextFileSaveResult.Failed, Message: $"{name} was not saved: its encoding ({(Ansi(format.CodePage)?.WebName ?? "?")}) has no place for some of the letters.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
        {
            return ex switch
            {
                FileNotFoundException or DirectoryNotFoundException when !replace => new TextFileSave(TextFileSaveResult.Missing),
                UnauthorizedAccessException or SecurityException => new TextFileSave(TextFileSaveResult.Failed, Message: $"{name} was not saved: it is read-only, or you have no access."),
                _ => new TextFileSave(TextFileSaveResult.Failed, Message: $"{name} was not saved. Another program may be using it, or its folder is gone.")
            };
        }
    }

    /// <summary>The bytes of <paramref name="text"/> written the way the file was.</summary>
    /// <exception cref="EncoderFallbackException">The text has letters the file's encoding does not know.</exception>
    public static byte[] Encode(string text, TextFileFormat format)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(format);
        Encoding encoding = WithMark.FirstOrDefault(e => e.CodePage == format.CodePage) ?? Ansi(format.CodePage) ?? WithMark[1];
        byte[] body = encoding.GetBytes(format.LineEnd is { } end ? OneLineEnd(text).Replace("\n", end, StringComparison.Ordinal) : text);
        return format.HasMark ? [.. encoding.GetPreamble(), .. body] : body;
    }

    /// <summary>The text with "\n" for every line end, to compare what a box and a file hold.</summary>
    public static string OneLineEnd(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    public static string HashOf(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static TextFileRead Decode(byte[] bytes, string name)
    {
        Encoding? marked = Mark(bytes);
        Encoding?[] tries = marked is not null ? [marked] : [WithMark[1], Ansi(0), Ansi(1252)];
        foreach (Encoding encoding in tries.OfType<Encoding>())
        {
            try
            {
                string text = encoding.GetString(bytes.AsSpan(marked is null ? 0 : encoding.GetPreamble().Length));
                if (text.Any(c => c < ' ' && c is not ('\t' or '\n' or '\r' or '\f' or '\x1b')))
                {
                    break;
                }

                var format = new TextFileFormat(encoding.CodePage, marked is not null, LineEndOf(text), HashOf(bytes));
                if (bytes.AsSpan().SequenceEqual(Encode(text, format)))
                {
                    return new TextFileRead(TextFileProblem.None, text, format);
                }
            }
            catch (ArgumentException)
            {
                // Not this encoding.
            }
        }

        return new TextFileRead(TextFileProblem.Binary, string.Empty, null, $"{name} is not a text file.");
    }

    private static Encoding? Mark(byte[] bytes) => WithMark.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.GetPreamble()));

    /// <summary>An encoding of before Unicode; 0 is the one of this Windows.</summary>
    private static Encoding? Ansi(int codePage) =>
        CodePagesEncodingProvider.Instance.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    private static string? LineEndOf(string text)
    {
        string[] kinds = ["\r\n", "\n", "\r"];
        string left = text.Replace("\r\n", string.Empty, StringComparison.Ordinal);
        bool[] has = [left.Length != text.Length, left.Contains('\n'), left.Contains('\r')];
        return has.Count(h => h) == 1 ? kinds[Array.IndexOf(has, true)] : null;
    }
}
