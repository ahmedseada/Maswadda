using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Elements;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Voice;

/// <summary>What the narrated tour says for one card, and in which voice.</summary>
/// <param name="Text">The words to speak (digits already spelled out; no markup or code symbols).</param>
/// <param name="Language">"ar" or "en": the voice that reads it.</param>
/// <param name="SourceCharacters">The length of the card's readable text, used to decide whether it is "long".</param>
public sealed record CardSpeech(string Text, string Language, int SourceCharacters);

/// <summary>
/// Turns a card into the sentence the narrated tour reads (S-B7): its plain text for notes, a spoken description for
/// code (never the symbols), counts and rows for lists, tasks and tables, a short label for media and shortcuts.
/// Phrases follow the card's language (Arabic or English). Secret cards produce nothing.
/// </summary>
public static partial class CardSpeechText
{
    /// <summary>At most this many list, task, outline or table rows are read; the rest are summarised as "and N more".</summary>
    public const int MaxRows = 8;

    /// <summary>Titles that carry no meaning and are not read aloud.</summary>
    private static readonly HashSet<string> GenericTitles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Untitled", "Text Note", "Note", "New Note", "Text", "Bullet List", "List", "Task List", "Checklist", "Tree View",
        "Code", "Code Snippet", "Table", "Frame", "Section", "Callout", "Markdown", "Image", "Link", "Assumptions", "Steps", "Process", "Stepper", "Phases", "Panel"
    };

    /// <summary>The speech for <paramref name="card"/>, or null when there is nothing to say (Secret, empty card).</summary>
    /// <param name="card">The card.</param>
    /// <param name="forcedLanguage">"ar" or "en" to override the detected voice; null to detect from the card.</param>
    public static CardSpeech? Build(CardContent card, string? forcedLanguage = null)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (card.IsSecret)
        {
            return null;
        }

        string plain = CardStructure.PlainText(card);
        if (WordsOf(card) is { Length: > 0 } words)
        {
            forcedLanguage ??= SpokenLanguage.Detect(words);
        }

        string language = forcedLanguage
            ?? SpokenLanguage.Detect(card.Type == CanvasItemType.Code && !CardStructure.IsMarkdownLanguage(card.CodeLanguage)
                ? card.Title
                : $"{card.Title}\n{plain}");
        bool ar = SpokenLanguage.IsArabic(language);
        string title = MeaningfulTitle(card.Title, plain);

        string raw = card.Type switch
        {
            CanvasItemType.Code when !CardStructure.IsMarkdownLanguage(card.CodeLanguage) => DescribeCode(card.Title, card.Text, card.CodeLanguage, ar),
            CanvasItemType.BulletList => DescribeBullets(title, CardStructure.BulletRows(card.Text), ar),
            CanvasItemType.TaskList => DescribeTasks(title, CardStructure.TaskRows(card.Text), ar),
            CanvasItemType.TreeView => DescribeOutline(title, CardStructure.OutlineNodes(card.Text), ar),
            CanvasItemType.Assumptions => DescribeAssumptions(title, AssumptionsElementCore.Load(card.Text), ar),
            CanvasItemType.Steps => DescribeSteps(title, StepsElementCore.Load(card.Text), ar),
            CanvasItemType.Phases => DescribePhases(title, PhasesElementCore.Load(card.Text), ar),
            CanvasItemType.Panel => DescribePanel(card.Title, CardStructure.Lines(plain), ar),
            CanvasItemType.Table => DescribeTable(title, CardStructure.Table(card.Text), ar),
            CanvasItemType.Link or CanvasItemType.EmbedBrowser => DescribeLink(card, ar),
            CanvasItemType.Image => Join(Label(ar ? "صورة" : "Image", card.Title), plain),
            CanvasItemType.Video => Join(Label(ar ? "فيديو" : "Video", card.Title), plain),
            CanvasItemType.Audio => Join(Label(ar ? "ملاحظة صوتية" : "Voice note", card.Title), plain),
            CanvasItemType.Pdf => Join(Label(ar ? "مستند" : "PDF document", card.Title), plain),
            CanvasItemType.File => Label(ar ? "ملف" : "File", card.Title),
            CanvasItemType.Gif or CanvasItemType.Sticker or CanvasItemType.VideoSticker => Label(ar ? "ملصق" : "Sticker", card.Title),
            CanvasItemType.FolderShortcut => Label(ar ? "اختصار مجلد" : "Folder shortcut", card.Title),
            CanvasItemType.AppShortcut => Label(ar ? "اختصار تطبيق" : "App shortcut", card.Title),
            CanvasItemType.BoardPortal => Label(ar ? "رابط إلى لوحة" : "Link to the pad", card.Title.Replace("Pad: ", string.Empty, StringComparison.Ordinal)),
            CanvasItemType.Mermaid => Label(ar ? "مخطط" : "Diagram", card.Title),
            CanvasItemType.Latex => Label(ar ? "معادلة" : "Formula", card.Title),
            CanvasItemType.Ink => Label(ar ? "رسم" : "Sketch", card.Title),
            CanvasItemType.Timer => Label(ar ? "مؤقت" : "Timer", card.Title),
            CanvasItemType.Reminder => Label(ar ? "تذكير" : "Reminder", card.Title),
            CanvasItemType.Calendar => Label(ar ? "تقويم" : "Calendar", card.Title),
            CanvasItemType.Mail => Label(ar ? "بريد" : "Mail", card.Title),
            CanvasItemType.Repository => Label(ar ? "مستودع" : "Repository", card.Title),
            CanvasItemType.Project => Label(ar ? "مشروع" : "Project", card.Title),
            CanvasItemType.Database => Label(ar ? "قاعدة بيانات" : "Database", card.Title),
            CanvasItemType.Environment => Label(ar ? "بيئة" : "Environment", card.Title),
            CanvasItemType.Account => Label(ar ? "حساب" : "Account", card.Title),
            CanvasItemType.Chat => Label(ar ? "محادثة" : "Chat", card.Title),
            CanvasItemType.Calc => Join(Label(ar ? "حاسبة" : "Calculation", card.Title), plain),
            CanvasItemType.ClipboardShelf => Label(ar ? "رف الحافظة" : "Clipboard shelf", card.Title),
            CanvasItemType.Command => Label(ar ? "أمر" : "Command", card.Title),
            CanvasItemType.ExplainError => Join(Label(ar ? "خطأ" : "Error", card.Title), plain),
            CanvasItemType.Ruler => Join(Label(ar ? "مسطرة" : "Ruler", card.Title), plain),
            CanvasItemType.ScreenGif => Label(ar ? "تسجيل الشاشة" : "Screen to GIF", card.Title),
            CanvasItemType.Terminal => Label(ar ? "طرفية" : "Terminal", card.Title),
            CanvasItemType.TestServer => Label(ar ? "خادم تجربة" : "Test server", card.Title),
            CanvasItemType.Ssh => Label(ar ? "خادم" : "Server", card.Title),
            CanvasItemType.TeamsChat => Label(ar ? "محادثة تيمز" : "Teams chat", card.Title),
            CanvasItemType.TodoFinder => Label(ar ? "باحث المهام" : "TODO finder", card.Title),
            CanvasItemType.Deploy => Label(ar ? "نشر" : "Deploy", card.Title),
            CanvasItemType.LoadTest => Label(ar ? "اختبار الحمل" : "Load test", card.Title),
            CanvasItemType.Event => Label(ar ? "حدث" : "Event", card.Title),
            CanvasItemType.Hook => Label(ar ? "خطّاف" : "Hook", card.Title),
            CanvasItemType.AgenticCode => Label(ar ? "مهمة برمجة" : "Coding job", card.Title),
            CanvasItemType.ApiRequest => Label(ar ? "طلب API" : "API request", card.Title),
            CanvasItemType.RequestChain => Label(ar ? "سلسلة طلبات" : "Request chain", card.Title),
            CanvasItemType.McpTool => Label(ar ? "أداة MCP" : "MCP tool", card.Title),
            CanvasItemType.Agenda => Label(ar ? "جدول المواعيد" : "Agenda", card.Title),
            CanvasItemType.DataViewer => Label(ar ? "بيانات" : "Data", card.Title),
            CanvasItemType.TextDiff => Label(ar ? "مقارنة نصوص" : "Text comparison", card.Title),
            CanvasItemType.ColorPalette => Label(ar ? "لوحة ألوان" : "Colour palette", card.Title),
            CanvasItemType.Counter => Label(ar ? "عداد" : "Counter", card.Title),
            CanvasItemType.QrCode => Label(ar ? "رمز QR" : "QR code", card.Title),
            CanvasItemType.Contact => Label(ar ? "جهة اتصال" : "Contact", card.Title),
            _ => Join(title, plain)
        };

        string spoken = SpeechTextNormalizer.Normalize(raw, language);
        return spoken.Length == 0 ? null : new CardSpeech(spoken, language, plain.Length);
    }

    /// <summary>A spoken description of code: what it is, how long, and the names it defines (never the symbols).</summary>
    public static string DescribeCode(string title, string? code, string? language, bool arabic)
    {
        string lang = string.IsNullOrWhiteSpace(language) ? (arabic ? "غير محددة" : "code") : PrettyLanguage(language);
        int lines = CardStructure.Lines(code).Count;
        List<string> names = DefinedNames(code).Take(4).ToList();
        string named = names.Count == 0
            ? string.Empty
            : arabic ? $" يعرّف {string.Join("، ", names.Select(SplitIdentifier))}." : $" It defines {JoinList(names.Select(SplitIdentifier).ToList(), "and")}.";

        return arabic
            ? $"شيفرة برمجية: {title}. {lines} سطر بلغة {lang}.{named}"
            : $"Code: {title}. {lines} {(lines == 1 ? "line" : "lines")} of {lang}.{named}";
    }

    /// <summary>Type, function and class names the code defines, in order of appearance.</summary>
    public static IEnumerable<string> DefinedNames(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in Definition().Matches(code))
        {
            string name = m.Groups["name"].Value;
            if (name.Length > 1 && seen.Add(name))
            {
                yield return name;
            }
        }
    }

    /// <summary>"parseUserName" → "parse user name", "load_board" → "load board".</summary>
    public static string SplitIdentifier(string identifier)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(identifier.Length + 8);
        for (int i = 0; i < identifier.Length; i++)
        {
            char ch = identifier[i];
            if (ch is '_' or '-')
            {
                sb.Append(' ');
                continue;
            }

            if (i > 0 && char.IsUpper(ch) && (char.IsLower(identifier[i - 1]) || (i + 1 < identifier.Length && char.IsLower(identifier[i + 1]) && char.IsUpper(identifier[i - 1]))))
            {
                sb.Append(' ');
            }

            sb.Append(char.ToLowerInvariant(ch));
        }

        return Regex.Replace(sb.ToString(), @"\s+", " ").Trim();
    }

    private static string DescribeBullets(string title, IReadOnlyList<string> rows, bool ar)
    {
        if (rows.Count == 0)
        {
            return title;
        }

        string count = ar ? $"{rows.Count} نقاط." : $"{rows.Count} {(rows.Count == 1 ? "point" : "points")}.";
        return Join(title, count, ReadRows(rows, ar));
    }

    private static string DescribeTasks(string title, IReadOnlyList<TaskRow> rows, bool ar)
    {
        if (rows.Count == 0)
        {
            return title;
        }

        int done = rows.Count(r => r.IsDone);
        List<string> open = rows.Where(r => !r.IsDone).Select(r => r.Text).ToList();
        List<string> finished = rows.Where(r => r.IsDone).Select(r => r.Text).ToList();
        string status = ar
            ? $"أُنجزت {done} من {rows.Count} مهام."
            : $"{done} of {rows.Count} tasks done.";
        string todo = open.Count == 0 ? string.Empty : (ar ? "المتبقي: " : "To do: ") + ReadRows(open, ar);
        string completed = finished.Count == 0 ? string.Empty : (ar ? "المنجز: " : "Done: ") + ReadRows(finished, ar);
        return Join(title, status, todo, completed);
    }

    /// <summary>The words of a card whose plain text has English marks between them, which say nothing about its language.</summary>
    private static string? WordsOf(CardContent card) => card.Type switch
    {
        CanvasItemType.Assumptions => string.Join('\n', AssumptionsElementCore.Load(card.Text).Filled.Select(r => Sentence(r.Text, r.Note))),
        CanvasItemType.Steps => string.Join('\n', StepsElementCore.Load(card.Text).Filled.Select(r => Sentence(r.Text, r.Note))),
        CanvasItemType.Phases => string.Join('\n', PhasesElementCore.Load(card.Text).Filled.SelectMany(p => p.SavedTasks.Select(t => t.Text).Prepend(p.Text))),
        _ => null
    };

    /// <summary>The cards in it are told by their titles; what they hold is read card by card.</summary>
    private static string DescribePanel(string title, IReadOnlyList<string> cards, bool ar) =>
        Join(
            Label(ar ? "لوح" : "Panel", title),
            cards.Count == 0 ? string.Empty : ar ? $"فيه {cards.Count} بطاقات." : $"{cards.Count} {(cards.Count == 1 ? "card" : "cards")}.",
            cards.Count == 0 ? string.Empty : ReadRows(cards, ar));

    private static string DescribeAssumptions(string title, AssumptionsElementCore core, bool ar) =>
        Join([title, .. new[] { (AssumptionState.Open, ar ? "افتراضات مفتوحة: " : "Open assumptions: "), (AssumptionState.True, ar ? "صحيحة: " : "True: "), (AssumptionState.Wrong, ar ? "خاطئة: " : "Wrong: ") }
            .Select(s => (Label: s.Item2, Rows: core.Filled.Where(r => r.State == s.Item1).Select(r => Sentence(r.Text, r.State == AssumptionState.Wrong ? r.Note : null)).ToList()))
            .Where(s => s.Rows.Count > 0)
            .Select(s => s.Label + ReadRows(s.Rows, ar))]);

    private static string DescribeSteps(string title, StepsElementCore core, bool ar)
    {
        IReadOnlyList<Step> steps = core.Filled;
        if (steps.Count == 0)
        {
            return title;
        }

        string count = ar ? $"{steps.Count} خطوات." : $"{steps.Count} {(steps.Count == 1 ? "step" : "steps")}.";
        string place = core.Mode == StepsMode.Process ? string.Empty
            : core.Current is not { } now ? (ar ? "كلها منجزة." : "All done.")
            : (ar ? "الآن: " : "Now: ") + Sentence(now.Text, null);
        return Join(title, count, place, ReadRows([.. steps.Select(s => Sentence(s.Text, s.Note))], ar));
    }

    private static string DescribePhases(string title, PhasesElementCore core, bool ar)
    {
        IReadOnlyList<Phase> phases = core.Filled;
        if (phases.Count == 0)
        {
            return title;
        }

        string names = ReadRows([.. phases.Select(p => p.Text)], ar);
        if (core.Current is not { } now)
        {
            return Join(title, ar ? "كل المراحل منجزة." : "All phases are done.", names);
        }

        int at = phases.Count(core.IsDone) + 1;
        string place = ar ? $"المرحلة {at} من {phases.Count}، {now.Text}." : $"Phase {at} of {phases.Count}, {now.Text}.";
        return Join(title, place, DescribeTasks(string.Empty, [.. now.SavedTasks.Select(t => new TaskRow(t.Text, t.Done))], ar), (ar ? "كل المراحل: " : "All phases: ") + names);
    }

    private static string Sentence(string text, string? note) => note is null ? text : $"{text}: {note}";

    private static string DescribeOutline(string title, IReadOnlyList<OutlineNode> nodes, bool ar)
    {
        if (nodes.Count == 0)
        {
            return title;
        }

        return Join(title, ReadRows(nodes.Select(n => n.Text).ToList(), ar));
    }

    private static string DescribeTable(string title, TableGrid? grid, bool ar)
    {
        if (grid is null || (grid.Rows.Count == 0 && grid.Header is null))
        {
            return title;
        }

        int rows = grid.Rows.Count;
        int columns = grid.ColumnCount;
        var sb = new StringBuilder();
        sb.Append(ar ? $"جدول: {title}. {rows} صفوف و{columns} أعمدة." : $"Table: {title}. {rows} {(rows == 1 ? "row" : "rows")} and {columns} {(columns == 1 ? "column" : "columns")}.");
        if (grid.Header is { Count: > 0 } header && header.Any(h => h.Length > 0))
        {
            sb.Append(ar ? " الأعمدة: " : " Columns: ").Append(string.Join(ar ? "، " : ", ", header.Where(h => h.Length > 0))).Append('.');
        }

        foreach (IReadOnlyList<string> row in grid.Rows.Take(MaxRows))
        {
            var cells = new List<string>();
            for (int c = 0; c < row.Count; c++)
            {
                if (row[c].Length == 0)
                {
                    continue;
                }

                string? head = grid.Header is not null && c < grid.Header.Count && grid.Header[c].Length > 0 ? grid.Header[c] : null;
                cells.Add(head is null || c == 0 ? row[c] : $"{head}: {row[c]}");
            }

            if (cells.Count > 0)
            {
                sb.Append(' ').Append(string.Join(ar ? "، " : ", ", cells)).Append('.');
            }
        }

        if (grid.Rows.Count > MaxRows)
        {
            sb.Append(ar ? $" و{grid.Rows.Count - MaxRows} صفوف أخرى." : $" And {grid.Rows.Count - MaxRows} more rows.");
        }

        return sb.ToString();
    }

    private static string DescribeLink(CardContent card, bool ar)
    {
        string? url = card.Text?.Trim();
        string host = string.Empty;
        if (!string.IsNullOrEmpty(url) && Uri.TryCreate(url.Contains("://", StringComparison.Ordinal) ? url : "https://" + url, UriKind.Absolute, out Uri? uri))
        {
            host = uri.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? uri.Host[4..] : uri.Host;
            host = host.Replace(".", ar ? " نقطة " : " dot ", StringComparison.Ordinal);
        }

        string label = Label(ar ? "رابط" : "Link", card.Title.Equals(url, StringComparison.OrdinalIgnoreCase) ? string.Empty : card.Title);
        return host.Length == 0 ? label : Join(label, ar ? $"على {host}." : $"On {host}.");
    }

    private static string ReadRows(IReadOnlyList<string> rows, bool ar)
    {
        var sb = new StringBuilder();
        foreach (string row in rows.Take(MaxRows))
        {
            string text = row.Trim().TrimEnd('.', '،', ',', ';');
            if (text.Length > 0)
            {
                sb.Append(text).Append(". ");
            }
        }

        if (rows.Count > MaxRows)
        {
            sb.Append(ar ? $"و{rows.Count - MaxRows} أخرى." : $"And {rows.Count - MaxRows} more.");
        }

        return sb.ToString().Trim();
    }

    private static string MeaningfulTitle(string title, string plain)
    {
        string t = title.Trim();
        if (t.Length == 0 || GenericTitles.Contains(t))
        {
            return string.Empty;
        }

        string firstLine = CardStructure.Lines(plain).FirstOrDefault()?.Trim() ?? string.Empty;
        return firstLine.StartsWith(t, StringComparison.OrdinalIgnoreCase) ? string.Empty : t;
    }

    private static string Label(string kind, string title) =>
        string.IsNullOrWhiteSpace(title) || GenericTitles.Contains(title.Trim()) ? $"{kind}." : $"{kind}: {title.Trim()}.";

    private static string Join(params string?[] parts)
    {
        var sb = new StringBuilder();
        foreach (string? part in parts)
        {
            if (string.IsNullOrWhiteSpace(part))
            {
                continue;
            }

            string p = part.Trim();
            if (sb.Length > 0)
            {
                char last = sb[^1];
                if (last is not ('.' or '!' or '?' or '؟' or ':' or '،'))
                {
                    sb.Append('.');
                }

                sb.Append(' ');
            }

            sb.Append(p);
        }

        return sb.ToString();
    }

    private static string JoinList(IReadOnlyList<string> items, string conjunction) => items.Count switch
    {
        0 => string.Empty,
        1 => items[0],
        _ => string.Join(", ", items.Take(items.Count - 1)) + $" {conjunction} " + items[^1]
    };

    private static string PrettyLanguage(string language) => language.Trim().ToLowerInvariant() switch
    {
        "cs" or "csharp" or "c#" => "C sharp",
        "js" or "javascript" => "JavaScript",
        "ts" or "typescript" => "TypeScript",
        "py" or "python" => "Python",
        "cpp" or "c++" => "C plus plus",
        "fs" or "fsharp" or "f#" => "F sharp",
        "sql" => "SQL",
        "json" => "JSON",
        "xml" or "xaml" => language.ToUpperInvariant(),
        "html" => "HTML",
        "css" => "CSS",
        "sh" or "bash" or "shell" => "shell script",
        "ps1" or "powershell" => "PowerShell",
        "yaml" or "yml" => "YAML",
        _ => language.Trim()
    };

    [GeneratedRegex(@"\b(?:class|interface|struct|record|enum|def|function|func|fn|module|namespace|trait|type)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)|\b(?:public|private|protected|internal|static|async)\s+(?:[\w<>\[\],?]+\s+)+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\(|\b(?:const|let|var)\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?:async\s*)?(?:function|\()")]
    private static partial Regex Definition();
}
