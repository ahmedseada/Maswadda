using System.Globalization;
using Maswadda.Application.Variables;

namespace Maswadda.Application.Elements;

public enum CalcLineKind
{
    /// <summary>Empty, a comment, or only words: nothing is shown beside it.</summary>
    Text = 0,
    Answer = 1,

    /// <summary>It looks like a calculation but has no answer, for example because it is still being typed.</summary>
    Hint = 2
}

/// <param name="Shown">The answer as it is shown ("1,368"), or a few quiet words.</param>
/// <param name="Plain">The answer as it is copied ("1368"); empty for a hint.</param>
public readonly record struct CalcLine(CalcLineKind Kind, string Shown = "", string Plain = "")
{
    public static readonly CalcLine OfText = new(CalcLineKind.Text);

    public bool IsAnswer => Kind == CalcLineKind.Answer;
}

/// <summary>
/// Reads lines such as <c>price = 1200</c>, <c>price * 14%</c> and <c>total</c>, and works out each one. It is a small parser over
/// <see cref="decimal"/> and runs no code.
/// </summary>
/// <remarks>
/// Limits: a decimal keeps 28 to 29 digits and ends near ±7.9e28; a bigger result is a hint. Powers with a whole number are worked
/// out in decimal, other powers (<c>2 ^ 0.5</c>) in double, with about 15 correct digits. A line longer than
/// <see cref="MaxLine"/> characters counts as text.
/// </remarks>
public static class CalcSheet
{
    public const int MaxLine = 2_000;

    private const int MaxNesting = 64;
    private const int MaxDecimals = 10;

    private static readonly HashSet<string> TotalWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "sum", "total", "مجموع", "المجموع", "إجمالي", "اجمالي", "الإجمالي", "الاجمالي"
    };

    /// <summary>One result for each line of <paramref name="text"/>.</summary>
    /// <param name="variable">The value of a {{name}}; null when there is none that may be shown.</param>
    public static IReadOnlyList<CalcLine> Compute(string? text, Func<string, string?>? variable = null, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        string[] lines = text.Split('\n');
        var results = new CalcLine[lines.Length];
        var sheet = new Sheet(variable);
        for (int i = 0; i < lines.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            results[i] = sheet.Next(lines[i]);
        }

        return results;
    }

    /// <summary>The text with its answers, for a copy: "price * 14%  = 168".</summary>
    public static string WithAnswers(string? text, IReadOnlyList<CalcLine> answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        string[] lines = (text ?? string.Empty).Split('\n');
        for (int i = 0; i < lines.Length && i < answers.Count; i++)
        {
            string line = lines[i].TrimEnd();
            lines[i] = answers[i].IsAnswer && line != answers[i].Shown && line != answers[i].Plain ? $"{line.TrimEnd('=').TrimEnd()}  = {answers[i].Shown}" : line;
        }

        return string.Join(Environment.NewLine, lines);
    }

    // ---------------------------------------------------------------- numbers

    /// <summary>A percent keeps its sign, so that "200 + tax" with "tax = 10%" adds a tenth of 200.</summary>
    private readonly record struct Value(decimal Number, bool IsPercent = false);

    private static CalcLine Answer(Value value)
    {
        decimal number = value.IsPercent ? value.Number * 100 : value.Number;
        decimal rounded = Math.Round(number, MaxDecimals, MidpointRounding.AwayFromZero);
        rounded = rounded == 0 ? number : rounded; // 0.000000000001 is not 0
        string sign = value.IsPercent ? "%" : string.Empty;
        const string Decimals = "0.############################";
        return new CalcLine(CalcLineKind.Answer,
            rounded.ToString("#,##" + Decimals, CultureInfo.InvariantCulture) + sign,
            rounded.ToString(Decimals, CultureInfo.InvariantCulture) + sign);
    }

    private static CalcLine Hint(string words) => new(CalcLineKind.Hint, words);

    // ---------------------------------------------------------------- lines

    private sealed class Sheet(Func<string, string?>? variable)
    {
        private readonly Dictionary<string, Value> _names = new(StringComparer.OrdinalIgnoreCase);
        private decimal _sum;
        private bool _isSumTooLarge;

        public CalcLine Next(string line)
        {
            string text = line.Length > MaxLine ? string.Empty : WithoutComment(Normalized(line)).Trim();
            if (text.Length == 0 || IsDate(text))
            {
                return CalcLine.OfText;
            }

            string? name = null;
            bool endsOpen = false;
            int equals = text.IndexOf('=');
            if (equals == text.Length - 1 && !IsName(text[..equals].Trim()))
            {
                text = text[..equals].TrimEnd(); // "5 + 5 =", as on a calculator
            }
            else if (equals >= 0)
            {
                name = text[..equals].Trim();
                text = text[(equals + 1)..].Trim();
                if (text.Contains('='))
                {
                    return CalcLine.OfText;
                }

                endsOpen = text.Length == 0;
            }

            List<Token> tokens = [];
            bool isMath = Read(text, tokens) && (tokens.Exists(t => t.Kind is not (TokenKind.Name or TokenKind.Sign) || IsKnown(t)) || (endsOpen && IsName(name!)));
            if (name is { Length: 0 } || !isMath || IsProse(tokens))
            {
                return CalcLine.OfText;
            }

            if (name is not null && !IsName(name))
            {
                return char.IsLetter(name[0]) && !name.Any(char.IsPunctuation) ? Hint("a name is one word") : CalcLine.OfText;
            }

            try
            {
                Value value = new Parser(this, tokens).Whole();
                if (name is not null)
                {
                    _names[name] = value;
                }

                bool isOnlyTotal = tokens is [{ Kind: TokenKind.Name } only] && TotalWords.Contains(only.Text);
                if (!value.IsPercent && !isOnlyTotal)
                {
                    Add(value.Number);
                }

                return Answer(value);
            }
            catch (NoAnswerException ex)
            {
                Forget(name);
                return Hint(ex.Message);
            }
            catch (OverflowException)
            {
                Forget(name);
                return Hint("too large");
            }
        }

        // A name whose line has no answer now must not go on with an older one.
        private void Forget(string? name)
        {
            if (name is not null)
            {
                _names.Remove(name);
            }
        }

        private void Add(decimal number)
        {
            try
            {
                _sum += number;
            }
            catch (OverflowException)
            {
                _isSumTooLarge = true;
            }
        }

        private bool IsKnown(Token token) => token.Kind == TokenKind.Name && (_names.ContainsKey(token.Text) || TotalWords.Contains(token.Text));

        /// <summary>Two words, or a word and a number, with nothing between them: "5 apples", "Rent 2026".</summary>
        private static bool IsProse(List<Token> tokens)
        {
            for (int i = 1; i < tokens.Count; i++)
            {
                if (tokens[i - 1].EndsValue && tokens[i].StartsValue)
                {
                    return true;
                }
            }

            return false;
        }

        public Value ValueOf(string name)
        {
            if (_names.TryGetValue(name, out Value value))
            {
                return value;
            }

            return !TotalWords.Contains(name) ? throw new NoAnswerException($"{Short(name)} is not known")
                : _isSumTooLarge ? throw new OverflowException()
                : new Value(_sum);
        }

        public Value VariableOf(string name)
        {
            if (variable?.Invoke(name) is not { } text)
            {
                throw new NoAnswerException($"{Short(name)} has no number");
            }

            List<Token> tokens = [];
            if (!Read(WithoutComment(Normalized(text)).Trim(), tokens) || tokens.Count == 0 || tokens.Exists(t => t.Kind is TokenKind.Name or TokenKind.Variable) || IsProse(tokens))
            {
                throw new NoAnswerException($"{Short(name)} has no number");
            }

            return new Parser(this, tokens).Whole();
        }

        private static string Short(string name) => name.Length <= 24 ? name : name[..23] + "…";
    }

    // ---------------------------------------------------------------- characters

    /// <summary>Arabic-Indic digits and signs, and × ÷ −, as the plain ones; same length, so that nothing moves.</summary>
    private static string Normalized(string line)
    {
        foreach (char c in line)
        {
            if (c > '~')
            {
                return string.Create(line.Length, line, static (to, from) =>
                {
                    for (int i = 0; i < from.Length; i++)
                    {
                        to[i] = Plain(from[i]);
                    }
                });
            }
        }

        return line;
    }

    private static char Plain(char c) => c switch
    {
        >= '\u0660' and <= '\u0669' => (char)('0' + c - '\u0660'),
        >= '\u06F0' and <= '\u06F9' => (char)('0' + c - '\u06F0'),
        '\u066B' => '.', // ٫
        '\u066C' => ',', // ٬
        '\u066A' => '%', // ٪
        '×' => '*',
        '÷' => '/',
        '\u2212' or '\u2013' => '-', // − –
        '\u00A0' or '\u202F' or '\u200E' or '\u200F' or '\u061C' => ' ',
        _ => c
    };

    private static string WithoutComment(string line)
    {
        int hash = line.IndexOf('#');
        int slashes = line.IndexOf("//", StringComparison.Ordinal);
        int end = hash < 0 ? slashes : slashes < 0 ? hash : Math.Min(hash, slashes);
        return end < 0 ? line : line[..end];
    }

    /// <summary>2026-12-26 is a day and no subtraction.</summary>
    private static bool IsDate(string text) =>
        text.Length == 10 && text[4] == '-' && text[7] == '-' && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static bool IsName(string text)
    {
        if (text.Length == 0 || !StartsName(text[0]))
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!GoesOnName(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool StartsName(char c) => char.IsLetter(c) || c == '_';

    private static bool GoesOnName(char c) => char.IsLetterOrDigit(c) || c == '_' || char.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;

    // ---------------------------------------------------------------- tokens

    private enum TokenKind
    {
        Number,
        Name,
        Variable,
        Sign,
        TooLarge,
        BadNumber
    }

    private readonly record struct Token(TokenKind Kind, string Text, decimal Number = 0)
    {
        public bool IsSign(char sign) => Kind == TokenKind.Sign && Text[0] == sign;

        public bool StartsValue => Kind != TokenKind.Sign || Text[0] == '(';

        public bool EndsValue => Kind != TokenKind.Sign || Text[0] is ')' or '%';
    }

    /// <summary>False when the line has a character that no calculation has.</summary>
    private static bool Read(string text, List<Token> tokens)
    {
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            int start = i;
            if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1])))
            {
                while (i < text.Length && (char.IsAsciiDigit(text[i]) || text[i] is '.' or ','))
                {
                    i++;
                }

                tokens.Add(NumberOf(text[start..i]));
            }
            else if (StartsName(c))
            {
                while (i < text.Length && GoesOnName(text[i]))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Name, text[start..i]));
            }
            else if (c == '{')
            {
                int end = text.IndexOf("}}", i, StringComparison.Ordinal);
                if (end < 0 || text[i + 1] != '{' || !VariableSyntax.IsName(text[(i + 2)..end].Trim()))
                {
                    return false;
                }

                tokens.Add(new Token(TokenKind.Variable, text[(i + 2)..end].Trim()));
                i = end + 2;
            }
            else if (c is '+' or '-' or '*' or '/' or '^' or '(' or ')' or '%')
            {
                tokens.Add(new Token(TokenKind.Sign, c.ToString()));
                i++;
            }
            else
            {
                return false;
            }
        }

        return true;
    }

    private static Token NumberOf(string written)
    {
        string digits = written;
        if (written.Contains(','))
        {
            int point = written.IndexOf('.');
            string whole = point < 0 ? written : written[..point];
            string[] groups = whole.Split(',');
            if (groups[0].Length is 0 or > 3 || groups.Skip(1).Any(g => g.Length != 3) || (point >= 0 && written.IndexOf(',', point) >= 0))
            {
                return new Token(TokenKind.BadNumber, written);
            }

            digits = written.Replace(",", string.Empty, StringComparison.Ordinal);
        }

        return digits.Count(c => c == '.') > 1 ? new Token(TokenKind.BadNumber, written)
            : decimal.TryParse(digits, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal number) ? new Token(TokenKind.Number, written, number)
            : new Token(TokenKind.TooLarge, written);
    }

    // ---------------------------------------------------------------- the parser

    /// <summary>A line without an answer; the message is the hint beside it.</summary>
    private sealed class NoAnswerException(string message) : Exception(message);

    /// <summary>+ − under * / under a sign under ^ under %.</summary>
    private sealed class Parser(Sheet sheet, List<Token> tokens)
    {
        private const string Unfinished = "not finished";

        private int _at;
        private int _depth;

        public Value Whole()
        {
            Value value = Sum();
            return _at == tokens.Count ? value : throw new NoAnswerException(tokens[_at].IsSign(')') ? "one ) too many" : Unfinished);
        }

        private bool Take(char sign)
        {
            if (_at < tokens.Count && tokens[_at].IsSign(sign))
            {
                _at++;
                return true;
            }

            return false;
        }

        private Value Sum()
        {
            Value left = Product();
            while (true)
            {
                int sign = Take('+') ? 1 : Take('-') ? -1 : 0;
                if (sign == 0)
                {
                    return left;
                }

                Value right = Product();
                left = right.IsPercent && !left.IsPercent
                    ? new Value(left.Number + (sign * left.Number * right.Number)) // 200 + 10% = 220
                    : new Value(left.Number + (sign * right.Number), left.IsPercent && right.IsPercent);
            }
        }

        private Value Product()
        {
            Value left = Signed();
            while (true)
            {
                if (Take('*'))
                {
                    left = new Value(left.Number * Signed().Number);
                }
                else if (Take('/'))
                {
                    decimal by = Signed().Number;
                    left = new Value(by == 0 ? throw new NoAnswerException("divided by 0") : left.Number / by);
                }
                else
                {
                    return left;
                }
            }
        }

        private Value Signed()
        {
            bool isNegative = false;
            while (true)
            {
                if (Take('-'))
                {
                    isNegative = !isNegative;
                }
                else if (!Take('+'))
                {
                    break;
                }
            }

            Value value = Power();
            return isNegative ? value with { Number = -value.Number } : value;
        }

        // From right to left, and before a sign in front of it: 2^3^2 = 512, -2^2 = -4.
        private Value Power()
        {
            Value value = Percent();
            if (!Take('^'))
            {
                return value;
            }

            if (++_depth > MaxNesting)
            {
                throw new NoAnswerException("too many levels");
            }

            Value exponent = Signed();
            _depth--;
            return new Value(Raise(value.Number, exponent.Number));
        }

        private Value Percent()
        {
            Value value = Single();
            while (Take('%'))
            {
                value = new Value(value.Number / 100, IsPercent: true);
            }

            return value;
        }

        private Value Single()
        {
            if (_at >= tokens.Count)
            {
                throw new NoAnswerException(Unfinished);
            }

            Token token = tokens[_at++];
            switch (token.Kind)
            {
                case TokenKind.Number:
                    return new Value(token.Number);
                case TokenKind.Name:
                    return sheet.ValueOf(token.Text);
                case TokenKind.Variable:
                    return sheet.VariableOf(token.Text);
                case TokenKind.TooLarge:
                    throw new OverflowException();
                case TokenKind.BadNumber:
                    throw new NoAnswerException("a decimal needs a point: 1.5");
            }

            if (!token.IsSign('('))
            {
                throw new NoAnswerException(Unfinished);
            }

            if (++_depth > MaxNesting)
            {
                throw new NoAnswerException("too many levels");
            }

            Value value = Sum();
            _depth--;
            return Take(')') ? value : throw new NoAnswerException(Unfinished);
        }

        private static decimal Raise(decimal number, decimal exponent)
        {
            if (number == 0 && exponent < 0)
            {
                throw new NoAnswerException("divided by 0");
            }

            if (exponent != decimal.Truncate(exponent) || Math.Abs(exponent) > int.MaxValue)
            {
                double power = Math.Pow((double)number, (double)exponent);
                return double.IsNaN(power) ? throw new NoAnswerException("no real number") : (decimal)power;
            }

            decimal result = 1;
            decimal square = number;
            for (long left = (long)Math.Abs(exponent); left > 0; left >>= 1)
            {
                if ((left & 1) == 1)
                {
                    result *= square;
                }

                if (left > 1)
                {
                    if (Math.Abs(square) < 1 && square * square == 0)
                    {
                        result = exponent > 0 ? 0 : throw new OverflowException();
                        break;
                    }

                    square *= square;
                }
            }

            return exponent < 0 ? result == 0 ? throw new OverflowException() : 1 / result : result;
        }
    }
}
