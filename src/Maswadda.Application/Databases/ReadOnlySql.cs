using System.Globalization;
using System.Text;
using Maswadda.Application.Variables;

namespace Maswadda.Application.Databases;

/// <summary>A {{name}} of a query and the database parameter that takes its place.</summary>
public sealed record SqlVariable(string Parameter, string Name);

/// <summary>The outcome of the check: the text to send with its variables as parameters, or why it was refused.</summary>
public sealed record ReadOnlySqlResult(string Sql, string? Refusal, IReadOnlyList<SqlVariable> Variables)
{
    public bool IsAllowed => Refusal is null;
}

/// <summary>
/// The first of the read-only layers: it lets through one statement that starts with SELECT or WITH and holds no word that
/// can write, run code or wait. It splits the text as the database does, so a comment, a string or a [name] neither hides
/// such a word nor causes a false alarm. Comments are taken out of the text that is sent, so the database can't read
/// something this check took for a comment. A {{name}} becomes a parameter, so its value can never become a part of the statement.
/// <para>What it does not promise: a function inside the database can still have effects of its own. That is what the
/// rolled back transaction, the read-only file and above all a login that may only read are for.</para>
/// </summary>
public static class ReadOnlySql
{
    public const int MaxLength = 100_000;

    /// <summary>
    /// SQL Server starts a new statement without a semicolon, so its words are refused anywhere. Nearly all are reserved
    /// there: a column with such a name needs brackets already.
    /// </summary>
    private static readonly HashSet<string> SqlServerWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "MERGE", "INTO", "TRUNCATE", "CREATE", "ALTER", "DROP", "GRANT", "REVOKE", "DENY",
        "EXEC", "EXECUTE", "ADD", "DUMP", "LOAD", "OPENROWSET", "OPENQUERY", "OPENDATASOURCE", "BULK", "BACKUP", "RESTORE", "DBCC", "WAITFOR",
        "KILL", "SHUTDOWN", "RECONFIGURE", "CHECKPOINT", "USE", "SET", "DECLARE", "BEGIN", "COMMIT", "ROLLBACK", "SAVE",
        "TRAN", "TRANSACTION", "IF", "WHILE", "RETURN", "GOTO", "PRINT", "RAISERROR", "READTEXT", "WRITETEXT", "UPDATETEXT",
        "OPEN", "CLOSE", "DEALLOCATE", "CURSOR", "SETUSER", "REVERT", "TRIGGER", "PROCEDURE", "PROC", "RECEIVE", "CONVERSATION",
        "UPDLOCK", "XLOCK", "TABLOCKX"
    };

    /// <summary>SQLite needs a semicolon between statements, so only words that can follow WITH or name a command matter.</summary>
    private static readonly HashSet<string> SqliteWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "INSERT", "UPDATE", "DELETE", "INTO", "CREATE", "ALTER", "DROP", "ATTACH", "DETACH", "PRAGMA", "VACUUM", "REINDEX", "LOAD_EXTENSION"
    };

    public static ReadOnlySqlResult Check(string? sql, DatabaseKind kind)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return Refuse("Write a SELECT first.");
        }

        if (sql.Length > MaxLength)
        {
            return Refuse($"The query is longer than {MaxLength:N0} characters.");
        }

        var tokens = new List<Token>();
        var clean = new StringBuilder(sql.Length);
        var variables = new List<SqlVariable>();
        string? broken = Split(sql, kind == DatabaseKind.SqlServer, tokens, clean, variables);
        string? refusal = broken ?? Judge(tokens, kind);
        return refusal is null ? new ReadOnlySqlResult(clean.ToString().Trim(), null, variables) : Refuse(refusal);
    }

    /// <summary>The check takes this name for a command unless it is written in quotes.</summary>
    internal static bool IsCommandWord(string name) => SqlServerWords.Contains(name) || SqliteWords.Contains(name);

    private static ReadOnlySqlResult Refuse(string why) => new(string.Empty, why, []);

    private static string? Judge(List<Token> tokens, DatabaseKind kind)
    {
        while (tokens.Count > 0 && tokens[^1].IsMark(';'))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        if (tokens.Count == 0)
        {
            return "Write a SELECT first.";
        }

        bool startsWithWith = tokens[0].IsWord("WITH");
        if (!startsWithWith && !tokens[0].IsWord("SELECT"))
        {
            return "Only a query that starts with SELECT or WITH can run here.";
        }

        HashSet<string> words = kind == DatabaseKind.SqlServer ? SqlServerWords : SqliteWords;
        int depth = 0;
        bool sawSelect = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            Token previous = i == 0 ? default : tokens[i - 1];
            if (token.IsMark(';'))
            {
                return "Only one statement can run at a time.";
            }

            if (token.IsMark('('))
            {
                depth++;
            }
            else if (token.IsMark(')') && --depth < 0)
            {
                return "A closing bracket has no opening one.";
            }

            // SQLite also calls a function by its quoted name.
            if (token.Kind == TokenKind.Quoted && kind == DatabaseKind.Sqlite && token.Text.Equals("LOAD_EXTENSION", StringComparison.OrdinalIgnoreCase))
            {
                return Forbidden(token.Text, kind);
            }

            if (token.Kind != TokenKind.Word)
            {
                continue;
            }

            if (words.Contains(token.Text))
            {
                return Forbidden(token.Text, kind);
            }

            // Takes a number from a sequence for good: no rollback gives it back.
            if (token.IsWord("VALUE") && previous.IsWord("NEXT"))
            {
                return "NEXT VALUE FOR changes a sequence, so it can't run here.";
            }

            if (depth == 0 && token.IsWord("SELECT"))
            {
                bool joins = previous.IsWord("UNION") || previous.IsWord("ALL") || previous.IsWord("EXCEPT") || previous.IsWord("INTERSECT");
                bool endsWith = startsWithWith && !sawSelect && previous.IsMark(')');
                if (i > 0 && !joins && !endsWith)
                {
                    return "Only one statement can run at a time.";
                }

                sawSelect = true;
            }
        }

        return depth > 0 ? "An opening bracket has no closing one." : null;
    }

    private static string Forbidden(string word, DatabaseKind kind) =>
        $"{word.ToUpperInvariant()} can't run here: this card only reads. If it is a name, write {(kind == DatabaseKind.SqlServer ? $"[{word}]" : $"\"{word}\"")}.";

    /// <summary>Fills <paramref name="tokens"/> and the text without comments; returns what is wrong with the text, if anything.</summary>
    private static string? Split(string sql, bool isSqlServer, List<Token> tokens, StringBuilder clean, List<SqlVariable> variables)
    {
        int i = 0;
        while (i < sql.Length)
        {
            char c = sql[i];
            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (char.IsWhiteSpace(c))
            {
                clean.Append(c is '\n' or '\r' ? c : ' ');
                i++;
            }
            else if (c == '-' && next == '-')
            {
                while (i < sql.Length && sql[i] is not ('\n' or '\r'))
                {
                    i++;
                }

                clean.Append(' ');
            }
            else if (c == '/' && next == '*')
            {
                int end = EndOfComment(sql, i, nests: isSqlServer);
                if (end < 0)
                {
                    return "A comment is not closed.";
                }

                // Line breaks stay, so the line numbers in the database's errors stay right.
                clean.Append(' ').Append('\n', sql.AsSpan(i, end - i).Count('\n'));
                i = end;
            }
            else if (c is '\'' or '"' or '[' || (c == '`' && !isSqlServer))
            {
                // In SQLite a ] always ends the name; everywhere else the closing mark is written twice to mean itself.
                char close = c == '[' ? ']' : c;
                int end = EndOfQuote(sql, i + 1, close, doubles: c != '[' || isSqlServer);
                if (end < 0)
                {
                    return c == '\'' ? "A text in quotes is not closed." : "A quoted name is not closed.";
                }

                string inside = sql[(i + 1)..(end - 1)];
                if (inside.Contains('\0', StringComparison.Ordinal))
                {
                    return HiddenCharacter;
                }

                if (VariableSyntax.Names(inside) is [var used, ..])
                {
                    return c == '\'' ? $"Write {{{{{used}}}}} without the quotes: = {{{{{used}}}}}, not = '{{{{{used}}}}}'." : $"{{{{{used}}}}} can stand for a value only, not for a name.";
                }

                tokens.Add(new Token(c == '\'' ? TokenKind.Text : TokenKind.Quoted, inside));
                clean.Append(sql, i, end - i);
                i = end;
            }
            else if (c == '{' && next == '{')
            {
                int end = sql.IndexOf("}}", i, StringComparison.Ordinal);
                string name = end < 0 ? string.Empty : sql[(i + 2)..end].Trim(' ', '\t');
                if (!VariableSyntax.IsName(name))
                {
                    return "A variable is written {{name}}.";
                }

                SqlVariable? variable = variables.Find(v => v.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (variable is null)
                {
                    variables.Add(variable = new SqlVariable($"@maswadda_{variables.Count + 1}", name));
                }

                // The spaces keep a word that touches the braces out of the parameter's name.
                tokens.Add(new Token(TokenKind.Variable, name));
                clean.Append(' ').Append(variable.Parameter).Append(' ');
                i = end + 2;
            }
            else if (char.IsAsciiDigit(c))
            {
                int end = EndOfNumber(sql, i);
                if (end < sql.Length && IsNamePart(sql, end))
                {
                    // SQL Server reads "1INTO" as a number and the word INTO.
                    return "Put a space between a number and the word after it.";
                }

                tokens.Add(new Token(TokenKind.Number, string.Empty));
                clean.Append(sql, i, end - i);
                i = end;
            }
            else if (IsNamePart(sql, i) && c != '$')
            {
                int end = i;
                while (end < sql.Length && IsNamePart(sql, end))
                {
                    end += char.IsHighSurrogate(sql[end]) ? 2 : 1;
                }

                // Wide and other odd forms of Latin letters count as the plain ones.
                tokens.Add(new Token(TokenKind.Word, sql[i..end].Normalize(NormalizationForm.FormKC)));
                clean.Append(sql, i, end - i);
                i = end;
            }
            else if ("()*,.;=<>!+-/%&|^~:?".Contains(c, StringComparison.Ordinal))
            {
                tokens.Add(new Token(TokenKind.Mark, c.ToString()));
                clean.Append(c);
                i++;
            }
            else
            {
                return char.IsControl(c) || char.GetUnicodeCategory(c) == UnicodeCategory.Format ? HiddenCharacter : $"The character {c} can't be used here.";
            }
        }

        return null;
    }

    private const string HiddenCharacter = "The query holds a hidden character. Type it again without it.";

    private static int EndOfComment(string sql, int start, bool nests)
    {
        int depth = 1;
        for (int i = start + 2; i + 1 < sql.Length; i++)
        {
            if (sql[i] == '*' && sql[i + 1] == '/')
            {
                i++;
                if (--depth == 0)
                {
                    return i + 1;
                }
            }
            else if (nests && sql[i] == '/' && sql[i + 1] == '*')
            {
                i++;
                depth++;
            }
        }

        return -1;
    }

    private static int EndOfQuote(string sql, int start, char close, bool doubles)
    {
        for (int i = start; i < sql.Length; i++)
        {
            if (sql[i] == close)
            {
                if (!doubles || i + 1 >= sql.Length || sql[i + 1] != close)
                {
                    return i + 1;
                }

                i++;
            }
        }

        return -1;
    }

    private static int EndOfNumber(string sql, int start)
    {
        int i = start;
        if (sql[i] == '0' && i + 1 < sql.Length && sql[i + 1] is 'x' or 'X')
        {
            for (i += 2; i < sql.Length && char.IsAsciiHexDigit(sql[i]); i++)
            {
            }

            return i;
        }

        while (i < sql.Length && (char.IsAsciiDigit(sql[i]) || sql[i] == '.'))
        {
            i++;
        }

        if (i < sql.Length && sql[i] is 'e' or 'E')
        {
            int power = i + 1 < sql.Length && sql[i + 1] is '+' or '-' ? i + 2 : i + 1;
            if (power < sql.Length && char.IsAsciiDigit(sql[power]))
            {
                for (i = power; i < sql.Length && char.IsAsciiDigit(sql[i]); i++)
                {
                }
            }
        }

        return i;
    }

    private static bool IsNamePart(string sql, int i)
    {
        char c = sql[i];
        if (c is '_' or '@' or '#' or '$')
        {
            return true;
        }

        return CharUnicodeInfo.GetUnicodeCategory(sql, i) is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.LetterNumber or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    private enum TokenKind
    {
        None = 0,
        Word,
        Quoted,
        Text,
        Number,
        Variable,
        Mark
    }

    private readonly record struct Token(TokenKind Kind, string Text)
    {
        public bool IsWord(string word) => Kind == TokenKind.Word && Text.Equals(word, StringComparison.OrdinalIgnoreCase);

        public bool IsMark(char mark) => Kind == TokenKind.Mark && Text[0] == mark;
    }
}
