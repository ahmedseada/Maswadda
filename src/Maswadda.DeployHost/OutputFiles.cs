using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <param name="Process">The process that wrote it.</param>
internal sealed record OutputFile(string Path, DateTimeOffset Started, DateTimeOffset Written, int Process, long Bytes);

/// <summary>The files that the ASP.NET Core module writes the output of an app to: <c>stdout_20261230131104_4711.log</c>, one per start.</summary>
internal static partial class OutputFiles
{
    private const long MostBytes = 50 * 1024 * 1024;
    private const int MostRead = 512 * 1024;
    private static readonly TimeSpan MostAge = TimeSpan.FromDays(14);

    /// <summary>Newest first. Links are left out: the app can write in this folder.</summary>
    public static IReadOnlyList<OutputFile> In(string folder)
    {
        try
        {
            return [.. new DirectoryInfo(folder).EnumerateFiles("stdout*.log").Where(f => !f.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(f =>
            {
                Match name = Name().Match(f.Name);
                return new OutputFile(f.FullName, new DateTimeOffset(f.CreationTimeUtc), new DateTimeOffset(f.LastWriteTimeUtc),
                    int.TryParse(name.Groups["process"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int id) ? id : 0, f.Length);
            }).OrderByDescending(f => f.Written)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Deletes what is too old, and the oldest when all together are too large. The newest stays: the app may write to it.</summary>
    public static void Trim(string folder, DateTimeOffset now)
    {
        long bytes = 0;
        bool isNewest = true;
        foreach (OutputFile file in In(folder))
        {
            bytes += file.Bytes;
            if (!isNewest && (bytes > MostBytes || now - file.Written > MostAge))
            {
                try
                {
                    File.Delete(file.Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An app still writes to it.
                }
            }

            isNewest = false;
        }
    }

    /// <summary>The last lines, oldest first, reading only the ends of as many files as that takes.</summary>
    public static List<DeployLogLine> Tail(IReadOnlyList<OutputFile> newestFirst, int limit)
    {
        List<DeployLogLine[]> parts = [];
        int count = 0;
        foreach (OutputFile file in newestFirst.TakeWhile(_ => count < limit))
        {
            DeployLogLine[] lines = [.. LinesOf(file).TakeLast(limit - count)];
            parts.Add(lines);
            count += lines.Length;
        }

        parts.Reverse();
        return [.. parts.SelectMany(p => p)];
    }

    private static List<DeployLogLine> LinesOf(OutputFile file)
    {
        string text;
        bool isCut;
        try
        {
            using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            isCut = stream.Length > MostRead;
            stream.Seek(-Math.Min(stream.Length, MostRead), SeekOrigin.End);
            byte[] end = new byte[MostRead];
            text = Encoding.UTF8.GetString(end, 0, stream.ReadAtLeast(end, MostRead, throwOnEndOfStream: false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        List<DeployLogLine> lines = [];
        bool isError = false;
        foreach (string raw in text.Split('\n').Skip(isCut ? 1 : 0))
        {
            string line = Colour().Replace(raw, string.Empty).TrimEnd().TrimStart('\uFEFF');
            if (line.Length == 0)
            {
                continue;
            }

            // The lines below an error are indented and belong to it.
            isError = Error().IsMatch(line) || (isError && char.IsWhiteSpace(line[0]));

            // The files hold no times of their own. The last writing is right for the newest lines, and keeps an event after what led to it.
            lines.Add(new DeployLogLine(file.Written, DeployLogSource.Project, isError, line.Length > 4000 ? line[..4000] : line));
        }

        return lines;
    }

    [GeneratedRegex(@"_(?<process>\d+)\.log\z")]
    private static partial Regex Name();

    [GeneratedRegex(@"^(fail|crit):|^Unhandled exception|^\[?\S*\s?\S*\s?(ERR|FTL|ERROR|FATAL)\]|^\s*at .+\) in |^[\w.]+Exception:")]
    private static partial Regex Error();

    [GeneratedRegex(@"\x1B\[[0-9;]*m")]
    private static partial Regex Colour();
}
