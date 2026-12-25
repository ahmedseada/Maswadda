using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Maswadda.Application.Calendar;
using Maswadda.Application.Databases;
using Microsoft.Data.Sqlite;

namespace Maswadda.Infrastructure.Databases;

/// <summary>What both kinds of database share: the time limit, the caps on a result, cells as text and clean errors.</summary>
internal static class DatabaseReading
{
    private const int MaxError = 2_000;

    /// <summary>The value of each parameter that the check put in the place of a {{name}}.</summary>
    public static IReadOnlyDictionary<string, string> Parameters(ReadOnlySqlResult check, IReadOnlyDictionary<string, string> values) =>
        check.Variables.ToDictionary(v => v.Parameter, v => values.TryGetValue(v.Name, out string? value) ? value : throw new DatabaseException($"{{{{{v.Name}}}}} has no value."));

    /// <summary>
    /// Runs <paramref name="work"/> off the UI thread. Every failure leaves as a <see cref="DatabaseException"/> without the
    /// password and without the original exception, whose text could hold data and would reach the log.
    /// </summary>
    public static async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> work, TimeSpan timeout, string? password, CancellationToken ct)
    {
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limited.CancelAfter(timeout);
        try
        {
            return await Task.Run(() => work(limited.Token), limited.Token).ConfigureAwait(false);
        }
        catch (DatabaseException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The providers report a cancelled query as an error of their own.
            ct.ThrowIfCancellationRequested();
            throw new DatabaseException(limited.IsCancellationRequested
                ? $"Stopped after {timeout.TotalSeconds:0} seconds."
                : CleanError(ex, password));
        }
    }

    public static string CleanError(Exception error, string? password)
    {
        string text = error is DbException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException
            ? error.Message
            : "The database could not be read.";
        if (!string.IsNullOrEmpty(password))
        {
            text = text.Replace(password, "•••", StringComparison.OrdinalIgnoreCase);
        }

        return OutsideText.Clean(text, MaxError, keepLines: true);
    }

    /// <summary>Reads the first result up to the limits. <paramref name="stop"/> ends the query when more rows wait.</summary>
    public static async Task<DatabaseResult> ReadAsync(DbDataReader reader, DatabaseLimits limits, Stopwatch clock, Action? stop, CancellationToken ct)
    {
        int count = Math.Min(reader.FieldCount, DatabaseLimits.MaxColumns);
        DatabaseColumn[] columns = [.. Enumerable.Range(0, count).Select(i => new DatabaseColumn(OutsideText.Clean(reader.GetName(i), 200), OutsideText.Clean(reader.GetDataTypeName(i), 100)))];
        List<string?[]> rows = [];
        int total = 0;
        int cut = 0;
        bool more = false;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (rows.Count == limits.MaxRows || total >= DatabaseLimits.MaxTotalLength)
            {
                more = true;
                stop?.Invoke();
                break;
            }

            var row = new string?[count];
            for (int i = 0; i < count; i++)
            {
                (row[i], bool wasCut) = reader is SqliteDataReader ? ReadWholeCell(reader, i) : ReadCell(reader, i);
                total += row[i]?.Length ?? 0;
                cut += wasCut ? 1 : 0;
            }

            rows.Add(row);
        }

        return new DatabaseResult(columns, rows, clock.Elapsed) { RowsWereCut = more, ColumnsWereCut = reader.FieldCount > count, CutCells = cut };
    }

    /// <summary>One cell. Long texts and binaries are read only up to the limit, so one huge value does not fill the memory.</summary>
    private static (string? Text, bool WasCut) ReadCell(DbDataReader reader, int column)
    {
        const int max = DatabaseLimits.MaxCellLength;
        if (reader.IsDBNull(column))
        {
            return (null, false);
        }

        // SQL Server's geography, geometry and hierarchyid have no .NET type here: their bytes are shown.
        Type? type = FieldType(reader, column);
        if (type is null || type == typeof(byte[]))
        {
            byte[] bytes = new byte[(max / 2) + 1];
            int read = (int)reader.GetBytes(column, 0, bytes, 0, bytes.Length);
            return ($"0x{Convert.ToHexString(bytes, 0, Math.Min(read, max / 2))}", read > max / 2);
        }

        if (type == typeof(string))
        {
            char[] chars = new char[max + 1];
            int read = (int)reader.GetChars(column, 0, chars, 0, chars.Length);
            return Clean(new string(chars, 0, read), max);
        }

        return Clean(Format(reader.GetValue(column)), max);
    }

    /// <summary>
    /// SQLite's provider reads a part of a value through a call that ends the whole app for some queries (an access violation
    /// on an expression), so the value is read whole and then cut. SQLite holds it in memory in any case.
    /// </summary>
    private static (string? Text, bool WasCut) ReadWholeCell(DbDataReader reader, int column) =>
        reader.IsDBNull(column) ? (null, false) : Clean(Format(reader.GetValue(column)), DatabaseLimits.MaxCellLength);

    private static Type? FieldType(DbDataReader reader, int column)
    {
        try
        {
            return reader.GetFieldType(column);
        }
        catch (Exception ex) when (ex is IOException or TypeLoadException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string Format(object value) => value switch
    {
        byte[] bytes => $"0x{Convert.ToHexString(bytes)}",
        bool flag => flag ? "1" : "0",
        DateTime time => time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture),
        DateTimeOffset time => time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF zzz", CultureInfo.InvariantCulture),
        IFormattable other => other.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private static (string Text, bool WasCut) Clean(string text, int max)
    {
        // The marks keep the spaces at both ends, which a developer may be looking for: the cleaner trims.
        string kept = text.Length > max ? text[..max] : text;
        string clean = OutsideText.Clean($"|{kept}|", max + 2, keepLines: true);
        return (clean[1..^1], text.Length > max);
    }
}
