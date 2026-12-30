using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.McpCards;
using Maswadda.Application.Calendar;
using Maswadda.Application.Databases;
using Maswadda.Application.Elements;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Application.Repositories;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>
/// One filled card per element type, for tests that draw every registered type. A type without an entry here gets the
/// sample of its core, so a new element is drawn without any change to this file.
/// </summary>
public static class ElementSamples
{
    private static readonly FakeDateTimeProvider Clock = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));

    public static async Task<CanvasItemViewModel> CreateAsync(ElementDefinition definition, string folder, string? metadata = null, string? backgroundColor = null,
        PadVariables? variables = null, string? text = null)
    {
        CanvasItemType type = definition.Type;
        string? file = FileFor(type, folder);
        var item = CanvasItem.Create(
            Guid.NewGuid(), type, definition.DisplayName, CanvasRect.Create(0, 0, definition.DefaultSize.Width, definition.DefaultSize.Height),
            file is null ? StorageMode.Inline : StorageMode.ExternalLinked, Clock.UtcNow, text ?? TextFor(type) ?? definition.LoadCore(null)?.Save(),
            filePath: file, originalFileName: file is null ? null : Path.GetFileName(file), fileSizeBytes: 184_320, backgroundColor: backgroundColor,
            codeLanguage: type == CanvasItemType.Code ? "csharp" : null, metadata: metadata);

        DictionaryServiceProvider services = new DictionaryServiceProvider()
            .Add<IDateTimeProvider>(Clock)
            .Add<IEnumerable<IDatabasePort>>([new SampleDatabase()])
            .Add<IEnumerable<IRepositoryPort>>([new SampleRepository()])
            .Add<IEnumerable<IProjectPort>>([new SampleProject()])
            .Add<IApiRequestPort>(new SampleServer());
        if (variables is not null)
        {
            services.Add(variables);
        }

        CanvasItemViewModel card = ElementRegistry.Default.CreateViewModel(item, new ElementServices(
            new FakeVaultStorageService(Path.Combine(folder, "Vault")), new InlineUiDeliveryBus(), new RecordingNotificationCenter(), NullLogger.Instance, services));

        switch (card)
        {
            case CalendarCardViewModel calendar:
                calendar.UseClock(Clock, TimeZoneInfo.Utc);
                break;
            case ApiRequestElementViewModel request:
                await ((AsyncRelayCommand)request.SendCommand).ExecuteAsync(null);
                break;
            case DatabaseElementViewModel database:
                await ((AsyncRelayCommand)database.RunCommand).ExecuteAsync(null);
                break;
            case RepositoryElementViewModel repository:
                await ((AsyncRelayCommand)repository.LoadCommand).ExecuteAsync(null);
                break;
            case ProjectElementViewModel project:
                await ((AsyncRelayCommand)project.LoadCommand).ExecuteAsync(null);
                break;
            case LinkElementViewModel or MermaidElementViewModel:
                // These pictures come from the web or from a browser; here they are drawn.
                SetPrivately(card, "PreviewImage", Picture(480, 240));
                break;
            case VideoElementViewModel:
                SetPrivately(card, "ThumbnailSource", Picture(480, 270));
                break;
        }

        return card;
    }

    private static void SetPrivately(object target, string property, object value)
    {
        for (Type? type = target.GetType(); type is not null; type = type.BaseType)
        {
            if (type.GetProperty(property, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)?.GetSetMethod(nonPublic: true) is { } set)
            {
                set.Invoke(target, [value]);
                return;
            }
        }

        throw new MissingMemberException(target.GetType().Name, property);
    }

    public static string? TextFor(CanvasItemType type) => type switch
    {
        CanvasItemType.Text => "Release plan\n\n1. Freeze the branch on Sunday\n2. Test the installer\nمراجعة النسخة قبل النشر",
        CanvasItemType.Code => "public int Sum(IEnumerable<int> numbers)\n{\n    int total = 0;\n    foreach (int n in numbers)\n    {\n        total += n;\n    }\n\n    return total;\n}",
        CanvasItemType.Link => "https://example.com/articles/rivers",
        CanvasItemType.ClipboardShelf => """{"entries":[{"id":"a","kind":"Link","text":"https://example.com/plan"},{"id":"b","kind":"Text","text":"The meeting moved to Tuesday"},{"id":"c","kind":"Text","text":"شكرا، سأرسل الملف غدا"}]}""",
        CanvasItemType.Command => """{"command":"git status"}""",
        CanvasItemType.AgenticCode => """{"job":"Fix the login page"}""",
        CanvasItemType.Terminal => """{"shell":"Cmd"}""",
        CanvasItemType.Ruler => """{"width":640,"height":480}""",
        CanvasItemType.TestServer => """{"folder":"C:\\Sites\\shop","name":"shop"}""",
        CanvasItemType.Ssh => """{"host":"web.example.com","user":"deploy"}""",
        CanvasItemType.RequestChain => """{"steps":[{"id":"a","request":{"method":"POST","address":"http://localhost:5000/login"},"keep":[{"name":"token","path":"$.token"}]},{"id":"b","request":{"address":"http://localhost:5000/orders"}}]}""",
        CanvasItemType.TeamsChat => """{"chatId":"19:made-up@thread.v2","name":"Release team"}""",
        CanvasItemType.TodoFinder => """{"folder":"D:\\Work\\Shop"}""",
        CanvasItemType.LoadTest => """{"target":{"address":"localhost:5000/api/items"},"load":{"at":"2026-12-25T08:00:00Z","mark":"","numbers":{"count":100,"failed":2,"typical":12.4,"high":31,"slowest":88,"perSecond":640,"seconds":0.16,"reasons":[{"reason":"Status 500","count":2}]}}}""",
        CanvasItemType.ExplainError => new ExplainErrorElementCore(new ExplainErrorElementData
        {
            ErrorText = "TypeError: Cannot read properties of undefined (reading 'total')\n    at sumCart (/app/cart.js:12:18)",
            Answer = "`cart` is undefined when `sumCart` runs.\n\n- Check that the cart is loaded first."
        }).Save(),
        CanvasItemType.Calc => "price = 1200\nprice * 14%\ntotal",
        CanvasItemType.BulletList => "Buy a cable\n  USB-C, two metres\nCall the office\nاتصل بالمكتب",
        CanvasItemType.TaskList => "[x] Write the tests\n[ ] Review the change\n[ ] Update the notes",
        CanvasItemType.Assumptions => """{"items":[{"text":"Users have a mail address","state":"True"},{"text":"The old API stays until May","note":"We move the import first","state":"Open"},{"text":"One server is enough","state":"Wrong"}]}""",
        CanvasItemType.Steps => """{"steps":[{"text":"Collect the orders"},{"text":"Check the stock","note":"Ask the shop when it is low"},{"text":"Send the parcel"}],"mode":"Process","current":1}""",
        CanvasItemType.Phases => """{"phases":[{"id":"a","text":"Plan","tasks":[{"text":"Ask the users","done":true}],"start":"2026-01-05","end":"2026-01-16"},{"id":"b","text":"Build","tasks":[{"text":"Draw the screens","done":true},{"text":"Write the code"}]},{"id":"c","text":"Launch","tasks":[]}],"current":1,"view":"Auto"}""",
        CanvasItemType.Deploy => """{"projects":[{"id":"6f1c4c1e-3f0e-4a57-9a52-0c8f5a1c9d11","name":"shop","source":"C:\\Sites\\shop","versions":[]}]}""",
        CanvasItemType.Panel => """{"arrange":"columns"}""",
        CanvasItemType.TreeView => "src\n  App\n    Elements\n  Domain\ntests",
        CanvasItemType.Table => new TableElementCore(new TableElementData { Cells = [["Item", "Price"], ["Cable", "12"], ["Screen", "240"], ["Desk", "310"]] }).Save(),
        CanvasItemType.TextDiff => new TextDiffElementCore(new TextDiffElementData { Left = "one\ntwo\nthree", Right = "one\n2\nthree\nfour" }).Save(),
        CanvasItemType.Contact => new ContactElementCore(new ContactElementData { Name = "Sample Person", Role = "Engineer", Company = "Example", Phone = "+1 555 0100", Email = "person@example.com" }).Save(),
        CanvasItemType.Ink => new InkElementCore(new InkElementData
        {
            Strokes = [new InkStrokeData { Color = "#2563EB", Thickness = 4, Points = [20, 30, 60, 70, 110, 40, 160, 90, 210, 50] }]
        }).Save(),
        CanvasItemType.Calendar or CanvasItemType.Agenda => new CalendarElementCore(new CalendarElementData
        {
            Events =
            [
                new CalendarEvent { Title = "Review", StartUtc = Clock.UtcNow.AddHours(2), DurationMinutes = 60, Place = "Room 2" },
                new CalendarEvent { Title = "اجتماع الفريق", StartUtc = Clock.UtcNow.AddDays(1), DurationMinutes = 30 }
            ]
        }, TimeZoneInfo.Utc).Save(),
        CanvasItemType.Reminder => ReminderElementCore.CreateNew("Call the office", Clock, TimeZoneInfo.Utc).Save(),
        CanvasItemType.Database => new DatabaseElementCore(new DatabaseElementData
        {
            Connection = new DatabaseConnection { Server = "localhost", Database = "Shop" },
            Query = "SELECT Id, Name, Total\nFROM Orders"
        }).Save(),
        CanvasItemType.Repository => new RepositoryElementCore(new RepositoryElementData { Address = "https://github.com/octo/tools" }).Save(),
        CanvasItemType.Project => new ProjectElementCore(new ProjectElementData { Address = "https://dev.azure.com/octo/tools" }).Save(),
        CanvasItemType.ApiRequest => new ApiRequestElementCore(new ApiRequestData { Address = "http://localhost:5000/api/items" }).Save(),
        CanvasItemType.McpTool => new McpToolElementCore(new McpToolData
        {
            Server = "files", Tool = "search", Description = "Finds files by name",
            Schema = """{"type":"object","required":["name"],"properties":{"name":{"type":"string","description":"Part of the name"},"kind":{"enum":["file","folder"]},"hidden":{"type":"boolean"},"filter":{"type":"object"}}}""",
            Values = new Dictionary<string, string> { ["name"] = "report" },
            Answer = new McpToolAnswer(Clock.UtcNow, "## Found 2 files\n- report.pdf\n- **report-2.pdf**", 47, 120)
        }).Save(),
        CanvasItemType.Event => new EventElementCore(new EventElementData { Kind = EventKind.FileNew, Folder = @"D:\Scans", Filter = "*.pdf" }).Save(),
        CanvasItemType.Hook => new HookElementCore(new HookElementData { Action = HookAction.AddLine, Check = HookCheck.Contains, CheckText = "invoice" }).Save(),
        CanvasItemType.Chat => new ChatElementCore(new ChatElementData
        {
            Turns =
            [
                new ChatTurnData { Id = Guid.NewGuid(), Question = "Where does the shop move?", Answer = "It moves to the server in Frankfurt on 12 May [1]." },
                new ChatTurnData { Id = Guid.NewGuid(), Question = "ومن يختبر النسخة الاحتياطية؟", Answer = "سارة تختبرها قبل النقل [1].", Notice = "The model cannot hold the whole conversation: it no longer saw the oldest messages." }
            ]
        }).Save(),
        CanvasItemType.Pdf or CanvasItemType.Image or CanvasItemType.Video or CanvasItemType.Audio or CanvasItemType.File => "A caption",
        _ => null
    };

    private static string? FileFor(CanvasItemType type, string folder)
    {
        string? name = type switch
        {
            CanvasItemType.Image => "picture.png",
            CanvasItemType.Gif or CanvasItemType.Sticker or CanvasItemType.VideoSticker => "moving.gif",
            CanvasItemType.Audio => "voice.wav",
            CanvasItemType.Video => "clip.mp4",
            CanvasItemType.Pdf => "report.pdf",
            CanvasItemType.File => "notes.zip",
            CanvasItemType.AppShortcut => "tool.exe",
            CanvasItemType.FolderShortcut => string.Empty,
            _ => null
        };
        if (string.IsNullOrEmpty(name))
        {
            return name is null ? null : folder;
        }

        string path = Path.Combine(folder, name);
        if (!File.Exists(path))
        {
            BitmapEncoder? encoder = Path.GetExtension(name) switch { ".png" => new PngBitmapEncoder(), ".gif" => new GifBitmapEncoder(), _ => null };
            using FileStream stream = File.Create(path);
            if (encoder is null)
            {
                stream.Write([1, 2, 3, 4]);
            }
            else
            {
                encoder.Frames.Add(BitmapFrame.Create(Picture(320, 200)));
                encoder.Save(stream);
            }
        }

        return path;
    }

    /// <summary>A disc on a transparent ground: a box behind it would show.</summary>
    private static BitmapSource Picture(int width, int height)
    {
        var drawing = new DrawingVisual();
        using (DrawingContext context = drawing.RenderOpen())
        {
            context.DrawEllipse(Brushes.SteelBlue, null, new System.Windows.Point(width / 2.0, height / 2.0), width / 3.0, height / 3.0);
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        return bitmap;
    }

    private sealed class SampleDatabase : IDatabasePort
    {
        public DatabaseKind Kind => DatabaseKind.SqlServer;

        public Task TestAsync(DatabaseConnection connection, string? password, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<DatabaseTable>> GetTablesAsync(DatabaseConnection connection, string? password, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<DatabaseTable>>([]);

        public Task<DatabaseResult> QueryAsync(DatabaseConnection connection, string? password, string sql, IReadOnlyDictionary<string, string> variables, DatabaseLimits limits, CancellationToken ct) =>
            Task.FromResult(new DatabaseResult(
                [new("Id", "int"), new("Name", "nvarchar"), new("Total", "decimal")],
                [["1", "Sample Trading", "120.50"], ["2", "شركة النور", "80.00"]],
                TimeSpan.FromMilliseconds(12)));
    }

    private sealed class SampleRepository : IRepositoryPort
    {
        public RepositoryService Service => RepositoryService.GitHub;

        public bool CanShowMine(RepositoryTab tab) => true;

        public Task<RepositoryResult<RepositoryPage>> GetPageAsync(RepositoryAddress repository, RepositoryQuery query, CancellationToken ct) =>
            Task.FromResult(new RepositoryResult<RepositoryPage>(new RepositoryPage(
                [
                    new("42", "#42", "Issue", "Read long files faster", "Open", RepositoryTone.Good, "sample-user", Clock.UtcNow, ["enhancement"], "https://github.com/octo/tools/issues/42"),
                    new("41", "#41", "Issue", "إصلاح الخطأ عند البدء", "Open", RepositoryTone.Neutral, "sample-user", Clock.UtcNow, [], "https://github.com/octo/tools/issues/41")
                ],
                null)));

        public Task<RepositoryResult<RepositoryDetails>> GetDetailsAsync(RepositoryAddress repository, RepositoryTab tab, string id, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class SampleProject : IProjectPort
    {
        private const string Address = "https://dev.azure.com/octo/tools/_workitems/edit";

        public RepositoryService Service => RepositoryService.AzureDevOps;

        public bool CanListMine => false;

        public Task<RepositoryResult<IReadOnlyList<ProjectAddress>>> GetMineAsync(RepositorySite site, CancellationToken ct) => throw new NotSupportedException();

        public Task<RepositoryResult<ProjectBoard>> GetBoardAsync(ProjectAddress project, CancellationToken ct) =>
            Task.FromResult(new RepositoryResult<ProjectBoard>(new ProjectBoard("Sprint 12", "state", [new("s:New", "New"), new("s:Doing", "Doing")])));

        public Task<RepositoryResult<RepositoryPage>> GetPageAsync(ProjectAddress project, ProjectBoard board, ProjectQuery query, CancellationToken ct) =>
            Task.FromResult(new RepositoryResult<RepositoryPage>(new RepositoryPage(
                [
                    new("42", "#42", "User Story", "Read long files faster", "Doing", RepositoryTone.Active, "Sample Person", null, [], $"{Address}/42"),
                    new("41", "#41", "Bug", "إصلاح الخطأ عند البدء", "New", RepositoryTone.Neutral, string.Empty, null, [], $"{Address}/41")
                ],
                null)));

        public Task<RepositoryResult<ProjectDetails>> GetDetailsAsync(ProjectAddress project, ProjectBoard board, string id, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class SampleServer : IApiRequestPort
    {
        public Task<ApiAnswer> SendAsync(ApiCall call, CancellationToken ct) =>
            Task.FromResult(new ApiAnswer { Status = 200, Reason = "OK", Milliseconds = 42, Size = 40, MediaType = "application/json", IsJson = true, Body = "{\n  \"name\": \"Cable\",\n  \"price\": 12\n}" });
    }
}
