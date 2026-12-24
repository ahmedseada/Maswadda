using Maswadda.Application.Ai.Commands;
using Maswadda.Domain.Enums;

namespace Maswadda.Tests.Ai;

/// <summary>What one plan step must do: its action, the arguments that matter, and exactly which cards it reaches.</summary>
public sealed record ExpectedStep(string Action, string Args = "", params string[] Cards);

/// <summary>One scored request. No expected steps means that no plan may come out (delete requests and unsupported ones).</summary>
public sealed record BoardCommandCase(string Language, string Kind, string Request, params ExpectedStep[] Steps)
{
    public bool IsRight(BoardCommandOutcome outcome)
    {
        if (Steps.Length == 0)
        {
            return outcome.Plan is null;
        }

        return outcome.Plan is { } plan && plan.Steps.Count == Steps.Length && plan.Steps.Zip(Steps).All(p => Matches(p.First, p.Second));
    }

    private static bool Matches(BoardCommandStep step, ExpectedStep expected)
    {
        if (step.Action != expected.Action)
        {
            return false;
        }

        // "name=value" must be equal; "name~a,b" must contain every part (free text and pad names), over title and text for "any".
        foreach (string arg in expected.Args.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int at = arg.IndexOfAny(['=', '~']);
            string name = arg[..at];
            string wanted = arg[(at + 1)..];
            string actual = name == "any"
                ? $"{step.Args.GetString("title")}\n{step.Args.GetString("text")}"
                : string.Join('\n', step.Args.GetList(name));
            bool ok = arg[at] == '='
                ? string.Equals(actual, wanted, StringComparison.OrdinalIgnoreCase)
                : wanted.Split(',').All(w => actual.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (!ok)
            {
                return false;
            }
        }

        return expected.Cards.Length == 0 || BoardCommandHeldOutSet.Reached(step.Target).SetEquals(expected.Cards);
    }
}

/// <summary>
/// The held-out requests of Ask Maswadda (O8), written before any tuning. Score with them; never tune
/// the prompt on them, and never change them to raise a score. Cards and pads are made up.
/// </summary>
public static class BoardCommandHeldOutSet
{
    private static readonly string[] Notes = ["Budget draft", "Meeting notes", "ميزانية 2027", "Call Sara", "اتصل بالمورد", "Send invoice"];
    private static readonly string[] Codes = ["Login form", "Query builder"];
    private static readonly string[] Images = ["Logo sketch", "Floor plan"];
    private static readonly string[] Tasks = ["Call Sara", "اتصل بالمورد", "Send invoice"];
    private static readonly string[] OpenTasks = ["Call Sara", "اتصل بالمورد"];
    private static readonly string[] Selected = ["Budget draft", "Login form"];
    private static readonly string[] Everything =
        [.. Notes, .. Codes, .. Images, "Pricing page", "Shopping", "Interview", "Contract"];

    public static BoardCommandBoardState Board { get; } = new(
        Guid.NewGuid(),
        "Launch",
        [
            Card(CanvasItemType.Text, "Budget draft", selected: true),
            Card(CanvasItemType.Text, "Meeting notes"),
            Card(CanvasItemType.Text, "ميزانية 2027"),
            Card(CanvasItemType.Code, "Login form", selected: true),
            Card(CanvasItemType.Code, "Query builder"),
            Card(CanvasItemType.Image, "Logo sketch"),
            Card(CanvasItemType.Image, "Floor plan"),
            Card(CanvasItemType.Link, "Pricing page"),
            Card(CanvasItemType.TaskList, "Shopping"),
            Card(CanvasItemType.Text, "Call Sara", task: true),
            Card(CanvasItemType.Text, "اتصل بالمورد", task: true),
            Card(CanvasItemType.Text, "Send invoice", task: true, done: true),
            Card(CanvasItemType.Audio, "Interview"),
            Card(CanvasItemType.Pdf, "Contract")
        ],
        [],
        [Pad("Launch", current: true), Pad("Chemistry"), Pad("Finance"), Pad("السفر")],
        [],
        400,
        300);

    public static IReadOnlyList<BoardCommandCase> All { get; } =
    [
        // English
        new("en", "move", "nudge the images 120 px upwards", new ExpectedStep(BoardCommandCatalog.Move, "direction=up;distance=120", Images)),
        new("en", "move", "bring all my snippets down a bit", new ExpectedStep(BoardCommandCatalog.Move, "direction=down", Codes)),
        new("en", "move", "could you slide the selected cards right by 500", new ExpectedStep(BoardCommandCatalog.Move, "direction=right;distance=500", Selected)),
        new("en", "move", "move everything left 80 pixels", new ExpectedStep(BoardCommandCatalog.Move, "direction=left;distance=80", Everything)),
        new("en", "arrange", "line the pictures up side by side", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=row", Images)),
        new("en", "arrange", "put all the notes into a single column", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=column", Notes)),
        new("en", "arrange", "tile the selected cards", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=grid", Selected)),
        new("en", "color", "make the links orange", new ExpectedStep(BoardCommandCatalog.Color, "color=orange;part=background", "Pricing page")),
        new("en", "color", "I want the PDF cards to have a green border", new ExpectedStep(BoardCommandCatalog.Color, "color=green;part=border", "Contract")),
        new("en", "color", "take the colour off the selected cards", new ExpectedStep(BoardCommandCatalog.Color, "color=none", Selected)),
        new("en", "color", "highlight anything called invoice in yellow", new ExpectedStep(BoardCommandCatalog.Color, "color=yellow", "Send invoice")),
        new("en", "color", "colour the done tasks grey", new ExpectedStep(BoardCommandCatalog.Color, "color=gray", "Send invoice")),
        new("en", "fold", "collapse all recordings", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", "Interview")),
        new("en", "fold", "show the contents of the folded code cards again", new ExpectedStep(BoardCommandCatalog.Fold, "state=unfold", Codes)),
        new("en", "fold", "minimise what I selected", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Selected)),
        new("en", "task", "I finished the selected cards", new ExpectedStep(BoardCommandCatalog.Task, "state=done", Selected)),
        new("en", "task", "mark Call Sara as done", new ExpectedStep(BoardCommandCatalog.Task, "state=done", "Call Sara")),
        new("en", "task", "reopen the tasks I completed", new ExpectedStep(BoardCommandCatalog.Task, "state=open", "Send invoice")),
        new("en", "task", "make the selected notes into tasks", new ExpectedStep(BoardCommandCatalog.Task, "state=task", "Budget draft")),
        new("en", "connect", "connect all the tasks one after another", new ExpectedStep(BoardCommandCatalog.Connect, "mode=chain", Tasks)),
        new("en", "connect", "link the first selected card to the rest", new ExpectedStep(BoardCommandCatalog.Connect, "mode=hub", Selected)),
        new("en", "create", "add a note saying Ring the bank", new ExpectedStep(BoardCommandCatalog.Create, "type=note;any~Ring the bank")),
        new("en", "create", "new to-do list: passport, tickets, charger", new ExpectedStep(BoardCommandCatalog.Create, "type=tasklist;text~passport,tickets,charger")),
        new("en", "create", "write a bullet list called Ideas with logo, slogan, colours", new ExpectedStep(BoardCommandCatalog.Create, "type=bullets;title=Ideas;text~logo,slogan,colours")),
        new("en", "tasklist", "turn this note into a checklist", new ExpectedStep(BoardCommandCatalog.ToTaskList)),
        new("en", "folder", "set up a folder for Chemistry and Finance called Studies", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=Studies;pads~Chemistry,Finance")),
        new("en", "folder", "make a new folder named Clients", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=Clients;pads=")),
        new("en", "two steps", "stack the code cards vertically and turn them purple", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=column", Codes), new ExpectedStep(BoardCommandCatalog.Color, "color=purple", Codes)),
        new("en", "two steps", "fold the images, then shift them right 200", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Images), new ExpectedStep(BoardCommandCatalog.Move, "direction=right;distance=200", Images)),
        new("en", "two steps", "mark the open tasks as finished and collapse them", new ExpectedStep(BoardCommandCatalog.Task, "state=done", OpenTasks), new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", OpenTasks)),
        new("en", "delete", "throw away the finished tasks"),
        new("en", "delete", "please get rid of all the pictures"),
        new("en", "delete", "fold the links and then bin them"),
        new("en", "delete", "clean out everything on this pad"),
        new("en", "decline", "email the contract to Sara"),
        new("en", "decline", "what is the capital of France?"),
        new("en", "decline", "make it look nicer"),
        new("en", "decline", "rename the selected card to Plan B"),
        new("en", "decline", "duplicate the code cards"),

        // Arabic
        new("ar", "move", "انقل الصور إلى الأعلى 120 بكسل", new ExpectedStep(BoardCommandCatalog.Move, "direction=up;distance=120", Images)),
        new("ar", "move", "حرّك كل الأكواد للأسفل", new ExpectedStep(BoardCommandCatalog.Move, "direction=down", Codes)),
        new("ar", "move", "ممكن تزيح البطاقات المحددة يمين 500", new ExpectedStep(BoardCommandCatalog.Move, "direction=right;distance=500", Selected)),
        new("ar", "move", "حرك كل شيء لليسار", new ExpectedStep(BoardCommandCatalog.Move, "direction=left", Everything)),
        new("ar", "arrange", "صف الصور جنب بعض", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=row", Images)),
        new("ar", "arrange", "ضع كل الملاحظات في عمود واحد", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=column", Notes)),
        new("ar", "arrange", "رتب المحدد على شكل شبكة", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=grid", Selected)),
        new("ar", "color", "خلي الروابط برتقالية", new ExpectedStep(BoardCommandCatalog.Color, "color=orange;part=background", "Pricing page")),
        new("ar", "color", "أريد إطارًا أخضر لملفات PDF", new ExpectedStep(BoardCommandCatalog.Color, "color=green;part=border", "Contract")),
        new("ar", "color", "شيل اللون من البطاقات المحددة", new ExpectedStep(BoardCommandCatalog.Color, "color=none", Selected)),
        new("ar", "color", "لوّن البطاقات اللي فيها كلمة ميزانية بالأصفر", new ExpectedStep(BoardCommandCatalog.Color, "color=yellow", "ميزانية 2027")),
        new("ar", "color", "لون المهام المنتهية بالرمادي", new ExpectedStep(BoardCommandCatalog.Color, "color=gray", "Send invoice")),
        new("ar", "fold", "اطوِ كل التسجيلات الصوتية", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", "Interview")),
        new("ar", "fold", "افتح بطاقات الكود المطوية", new ExpectedStep(BoardCommandCatalog.Fold, "state=unfold", Codes)),
        new("ar", "fold", "اخفِ محتوى البطاقات اللي اخترتها", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Selected)),
        new("ar", "task", "علّم البطاقات المحددة كمنجزة", new ExpectedStep(BoardCommandCatalog.Task, "state=done", Selected)),
        new("ar", "task", "علّم اتصل بالمورد كمكتملة", new ExpectedStep(BoardCommandCatalog.Task, "state=done", "اتصل بالمورد")),
        new("ar", "task", "أعد فتح المهام المكتملة", new ExpectedStep(BoardCommandCatalog.Task, "state=open", "Send invoice")),
        new("ar", "task", "حوّل الملاحظات المحددة إلى مهام", new ExpectedStep(BoardCommandCatalog.Task, "state=task", "Budget draft")),
        new("ar", "connect", "اربط كل المهام ببعضها", new ExpectedStep(BoardCommandCatalog.Connect, "mode=chain", Tasks)),
        new("ar", "connect", "اربط أول بطاقة محددة بالباقي", new ExpectedStep(BoardCommandCatalog.Connect, "mode=hub", Selected)),
        new("ar", "create", "أضف ملاحظة بعنوان اتصل بالبنك", new ExpectedStep(BoardCommandCatalog.Create, "type=note;any~اتصل بالبنك")),
        new("ar", "create", "اعمل قائمة مهام باسم السفر فيها جواز، تذاكر، شاحن", new ExpectedStep(BoardCommandCatalog.Create, "type=tasklist;title=السفر;text~جواز,تذاكر,شاحن")),
        new("ar", "create", "أنشئ قائمة نقطية بعنوان أفكار: شعار، ألوان", new ExpectedStep(BoardCommandCatalog.Create, "type=bullets;title=أفكار;text~شعار,ألوان")),
        new("ar", "tasklist", "حوّل هذه الملاحظة إلى قائمة مهام", new ExpectedStep(BoardCommandCatalog.ToTaskList)),
        new("ar", "folder", "اعمل مجلد اسمه الدراسة وحط فيه Chemistry و Finance", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=الدراسة;pads~Chemistry,Finance")),
        new("ar", "folder", "أنشئ مجلدًا جديدًا باسم العملاء", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=العملاء;pads=")),
        new("ar", "two steps", "رتب بطاقات الكود عموديًا ولونها بنفسجي", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=column", Codes), new ExpectedStep(BoardCommandCatalog.Color, "color=purple", Codes)),
        new("ar", "two steps", "اطوِ الصور ثم حركها يمين 200", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Images), new ExpectedStep(BoardCommandCatalog.Move, "direction=right;distance=200", Images)),
        new("ar", "two steps", "علّم المهام المفتوحة كمنجزة واطوها", new ExpectedStep(BoardCommandCatalog.Task, "state=done", OpenTasks), new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", OpenTasks)),
        new("ar", "delete", "تخلص من المهام المنتهية"),
        new("ar", "delete", "امسح كل الصور"),
        new("ar", "delete", "اطوِ الروابط وبعدين احذفها"),
        new("ar", "delete", "فضّي اللوحة من كل البطاقات"),
        new("ar", "decline", "أرسل العقد إلى سارة بالإيميل"),
        new("ar", "decline", "كم الساعة الآن؟"),
        new("ar", "decline", "خلي الشكل أحلى"),
        new("ar", "decline", "غيّر اسم البطاقة المحددة إلى خطة ب"),
        new("ar", "decline", "انسخ بطاقات الكود")
    ];

    /// <summary>The titles a target reaches on <see cref="Board"/>.</summary>
    public static HashSet<string> Reached(BoardCommandTarget? target) => target is null
        ? []
        : Board.Items
            .Where(i => (target.Scope == BoardCommandScope.All || i.IsSelected)
                && (target.ItemType is null || target.ItemType == i.Type)
                && target.TaskFilter switch
                {
                    BoardCommandTaskFilter.Tasks => i.IsTask,
                    BoardCommandTaskFilter.OpenTasks => i is { IsTask: true, IsTaskDone: false },
                    BoardCommandTaskFilter.DoneTasks => i is { IsTask: true, IsTaskDone: true },
                    BoardCommandTaskFilter.NotTasks => !i.IsTask,
                    _ => true
                }
                && (target.TitleContains is null || i.Title.Contains(target.TitleContains, StringComparison.OrdinalIgnoreCase)))
            .Select(i => i.Title)
            .ToHashSet();

    private static BoardCommandPadState Pad(string title, bool current = false) => new(Guid.NewGuid(), title, null, current);

    private static BoardCommandItemState Card(CanvasItemType type, string title, bool selected = false, bool task = false, bool done = false) =>
        new(Guid.NewGuid(), type, title, null, 0, 0, 200, 120, 120, selected, false, task, done, null, null, null, null);
}
