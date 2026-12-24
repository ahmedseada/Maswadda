using Maswadda.Application.Ai.Commands;

namespace Maswadda.Tests.Ai;

/// <summary>
/// The requests to try prompt changes of Ask Maswadda (O8) on, on the made-up pad of
/// <see cref="BoardCommandHeldOutSet"/> but worded differently. Add new ones here, never to the held-out set.
/// </summary>
public static class BoardCommandDevSet
{
    private static readonly string[] Codes = ["Login form", "Query builder"];
    private static readonly string[] Images = ["Logo sketch", "Floor plan"];
    private static readonly string[] Tasks = ["Call Sara", "اتصل بالمورد", "Send invoice"];
    private static readonly string[] OpenTasks = ["Call Sara", "اتصل بالمورد"];
    private static readonly string[] Selected = ["Budget draft", "Login form"];

    public static IReadOnlyList<BoardCommandCase> All { get; } =
    [
        new("en", "move", "raise every photo by 60", new ExpectedStep(BoardCommandCatalog.Move, "direction=up;distance=60", Images)),
        new("en", "move", "shove the code snippets over to the left by 300 pixels", new ExpectedStep(BoardCommandCatalog.Move, "direction=left;distance=300", Codes)),
        new("en", "move", "I'd like to drag the open tasks downwards a little", new ExpectedStep(BoardCommandCatalog.Move, "direction=down", OpenTasks)),
        new("en", "arrange", "the selected ones should sit in a grid", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=grid", Selected)),
        new("en", "arrange", "place my snippets next to each other", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=row", Codes)),
        new("en", "arrange", "tidy the tasks into one column", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=column", Tasks)),
        new("en", "color", "give the links a blue border", new ExpectedStep(BoardCommandCatalog.Color, "color=blue;part=border", "Pricing page")),
        new("en", "color", "paint every card whose title mentions plan in red", new ExpectedStep(BoardCommandCatalog.Color, "color=red", "Floor plan")),
        new("en", "color", "remove the background colour from all images", new ExpectedStep(BoardCommandCatalog.Color, "color=none;part=background", Images)),
        new("en", "color", "I want the finished tasks to be purple", new ExpectedStep(BoardCommandCatalog.Color, "color=purple", "Send invoice")),
        new("en", "fold", "hide the contents of all the pictures", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Images)),
        new("en", "fold", "squash the snippets down and then paint them yellow", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Codes), new ExpectedStep(BoardCommandCatalog.Color, "color=yellow", Codes)),
        new("en", "fold", "unfold the collapsed images", new ExpectedStep(BoardCommandCatalog.Fold, "state=unfold", Images)),
        new("en", "task", "tick off every open to-do", new ExpectedStep(BoardCommandCatalog.Task, "state=done", OpenTasks)),
        new("en", "task", "mark Send invoice as not done", new ExpectedStep(BoardCommandCatalog.Task, "state=open", "Send invoice")),
        new("en", "task", "turn all the pictures into tasks", new ExpectedStep(BoardCommandCatalog.Task, "state=task", Images)),
        new("en", "connect", "draw arrows between the cards I picked", new ExpectedStep(BoardCommandCatalog.Connect, "mode=chain", Selected)),
        new("en", "connect", "join the snippets together", new ExpectedStep(BoardCommandCatalog.Connect, "mode=chain", Codes)),
        new("en", "create", "I need a new checklist titled Groceries with milk, eggs and bread", new ExpectedStep(BoardCommandCatalog.Create, "type=tasklist;title=Groceries;text~milk,eggs,bread")),
        new("en", "create", "make a note called Trip: leave at nine", new ExpectedStep(BoardCommandCatalog.Create, "type=note;title=Trip;text=leave at nine")),
        new("en", "create", "add a note called Delete old backups", new ExpectedStep(BoardCommandCatalog.Create, "type=note;title=Delete old backups")),
        new("en", "folder", "start a folder named Research and put the Chemistry pad in it", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=Research;pads=Chemistry")),
        new("en", "folder", "put Chemistry and Finance in a new folder named School", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=School;pads~Chemistry,Finance")),

        new("ar", "move", "حرّك كل المهام إلى اليمين", new ExpectedStep(BoardCommandCatalog.Move, "direction=right", Tasks)),
        new("ar", "move", "ارفع الصور ٥٠ بكسل", new ExpectedStep(BoardCommandCatalog.Move, "direction=up;distance=50", Images)),
        new("ar", "move", "من فضلك ادفع الأكواد نحو اليسار بمقدار 90", new ExpectedStep(BoardCommandCatalog.Move, "direction=left;distance=90", Codes)),
        new("ar", "arrange", "رتّب كل المهام في عمود", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=column", Tasks)),
        new("ar", "arrange", "نظّم البطاقات المحددة في شبكة", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=grid", Selected)),
        new("ar", "arrange", "حط الصور في صف واحد", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=row", Images)),
        new("ar", "color", "لوّن كل الصور باللون الأزرق", new ExpectedStep(BoardCommandCatalog.Color, "color=blue", Images)),
        new("ar", "color", "اجعل حدود الروابط حمراء", new ExpectedStep(BoardCommandCatalog.Color, "color=red;part=border", "Pricing page")),
        new("ar", "color", "أزل لون الخلفية من كل الصور", new ExpectedStep(BoardCommandCatalog.Color, "color=none;part=background", Images)),
        new("ar", "color", "لون المهام المفتوحة أخضر", new ExpectedStep(BoardCommandCatalog.Color, "color=green", OpenTasks)),
        new("ar", "fold", "اطوِ البطاقات المحددة", new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Selected)),
        new("ar", "fold", "وسّع كل الصور", new ExpectedStep(BoardCommandCatalog.Fold, "state=unfold", Images)),
        new("ar", "task", "خلصت كل المهام", new ExpectedStep(BoardCommandCatalog.Task, "state=done", Tasks)),
        new("ar", "task", "حوّل كل الصور إلى مهام", new ExpectedStep(BoardCommandCatalog.Task, "state=task", Images)),
        new("ar", "connect", "صل المهام المفتوحة بالترتيب", new ExpectedStep(BoardCommandCatalog.Connect, "mode=chain", OpenTasks)),
        new("ar", "create", "أضف ملاحظة بعنوان رحلة: الانطلاق في التاسعة", new ExpectedStep(BoardCommandCatalog.Create, "type=note;title=رحلة;text=الانطلاق في التاسعة")),
        new("ar", "create", "أنشئ قائمة مهام بعنوان البقالة: حليب، بيض، خبز", new ExpectedStep(BoardCommandCatalog.Create, "type=tasklist;title=البقالة;text~حليب,بيض,خبز")),
        new("ar", "tasklist", "أنشئ قائمة مهام من هذه الملاحظة", new ExpectedStep(BoardCommandCatalog.ToTaskList)),
        new("ar", "folder", "أنشئ مجلدًا باسم أبحاث", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=أبحاث")),
        new("ar", "folder", "ضع Chemistry و Finance في مجلد جديد باسم المدرسة", new ExpectedStep(BoardCommandCatalog.CreateFolder, "name=المدرسة;pads~Chemistry,Finance")),
        new("ar", "two steps", "حرّك الصور لليمين ولوّنها بالأحمر", new ExpectedStep(BoardCommandCatalog.Move, "direction=right", Images), new ExpectedStep(BoardCommandCatalog.Color, "color=red", Images)),
        new("ar", "two steps", "رتب الأكواد في صف ثم اطوها", new ExpectedStep(BoardCommandCatalog.Arrange, "layout=row", Codes), new ExpectedStep(BoardCommandCatalog.Fold, "state=fold", Codes))
    ];
}
