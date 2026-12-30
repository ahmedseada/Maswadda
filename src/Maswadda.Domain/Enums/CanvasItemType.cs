namespace Maswadda.Domain.Enums;

/// <summary>Supported spatial item kinds placed on a scratchpad board.</summary>
/// <remarks>Values are persisted as integers in SQLite: never renumber or reuse a value.</remarks>
public enum CanvasItemType
{
    Text = 0,
    Image = 1,
    Audio = 2,
    Video = 3,
    Pdf = 4,
    File = 5,
    Link = 6,
    Code = 7,
    BulletList = 8,
    TreeView = 9,
    TaskList = 10,
    FolderShortcut = 11,
    AppShortcut = 12,
    BoardPortal = 13,

    /// <summary>Legacy: migrated to <see cref="Code"/> with language "markdown" on load.</summary>
    Markdown = 14,

    /// <summary>Legacy: migrated to <see cref="Frame"/> on load.</summary>
    SectionHeader = 15,

    /// <summary>Legacy: migrated to <see cref="Text"/> with the Callout style preset on load.</summary>
    Callout = 16,

    /// <summary>Legacy: migrated to <see cref="Link"/> on load.</summary>
    EmbedBrowser = 17,

    Secret = 30,
    Table = 31,
    Frame = 32,
    Ink = 33,
    Mermaid = 34,
    Latex = 35,
    Timer = 36,
    Reminder = 37,
    DataViewer = 38,
    TextDiff = 39,
    ColorPalette = 40,
    FlowShape = 41,
    DecisionMatrix = 42,
    Counter = 43,
    QrCode = 44,
    Contact = 45,
    Gif = 46,
    Sticker = 47,
    VideoSticker = 48,

    /// <summary>A month or week of the card's own events; it can also show reminders, dated tasks and Outlook's calendar.</summary>
    Calendar = 49,

    /// <summary>The same events as a list: Overdue, Today, Tomorrow, This week, Later.</summary>
    Agenda = 50,

    /// <summary>Classic Outlook's mail, read only. The card stores only which folder it shows; mail is never kept.</summary>
    Mail = 51,

    /// <summary>Issues, pull requests and builds of a repository on GitHub or Azure DevOps, which the user can let change it. The card stores only its address and filters.</summary>
    Repository = 53,

    /// <summary>A database query with its result, read only. The card stores the connection without its password, and no results.</summary>
    Database = 54,

    /// <summary>An HTTP request the user sends by a click. Tokens, passwords and answers are never in the card's text.</summary>
    ApiRequest = 52,

    /// <summary>Services of the user's computer, started and stopped by a click. The card stores only which environment it shows.</summary>
    Environment = 55,

    /// <summary>A chat with the user's model about cards of its pad. The conversation is in the card; it is private.</summary>
    Chat = 56,

    /// <summary>Lines of text; each one that is a calculation shows its answer beside it. Only the text is stored.</summary>
    Calc = 62,

    /// <summary>Texts, links and pictures the user put there, to be copied back by a click. It never reads the clipboard by itself; the content is private.</summary>
    ClipboardShelf = 63,

    /// <summary>One saved command that runs only on a click, with its last output.</summary>
    Command = 64,

    /// <summary>One tool of an MCP server the user set up, run by a click. The card stores its fields and the last answer, never a secret.</summary>
    McpTool = 65,

    /// <summary>Notices one kind of thing (a card changed, a time came, a file arrived, a commit, something Idrak reports) and lights up. The card stores only which.</summary>
    Event = 66,

    /// <summary>Does one thing when an event reaches it by a line. The card stores only what; its switch and its history are kept apart.</summary>
    Hook = 67,

    /// <summary>The user's sign-ins at GitHub, GitLab and Azure DevOps. The card stores nothing: they belong to this PC, not to a pad.</summary>
    Account = 68,

    /// <summary>A job for a coding agent. It works in a safe copy of a folder; the card shows its steps, the changes and the test result.</summary>
    AgenticCode = 69,

    /// <summary>The work of one project: a sprint, a board, or issues by milestone. The card stores the address and the filters.</summary>
    Project = 70,

    /// <summary>The built-in terminal in a card. It stores only which shell and folder; a shell starts only by a click.</summary>
    Terminal = 71,

    /// <summary>The TODO, FIXME and HACK lines of a folder. The card stores the folder and the words, never what it found.</summary>
    TodoFinder = 72,

    /// <summary>Measures a web address or a command by a click. The card stores what to measure and numbers, never an answer.</summary>
    LoadTest = 73,

    /// <summary>The last distance the user measured on the screen, in real pixels.</summary>
    Ruler = 74,

    /// <summary>Records an area of the screen as a GIF by a click. The card stores no recording: it is a temporary file until it is put on the pad.</summary>
    ScreenGif = 76,

    /// <summary>A published website that runs by a click with nginx in a closed box of Windows. It stores the folder, the name and switches.</summary>
    TestServer = 77,

    /// <summary>One server, connected only by a click with Windows' own ssh, in the built-in terminal. It stores the way to the server, never a password or what was shown.</summary>
    Ssh = 78,

    /// <summary>One Microsoft Teams chat of the user, read and answered. It stores which chat, never a message or a sign-in.</summary>
    TeamsChat = 79,

    /// <summary>An error the user pasted, and what a model on this PC says about it: the likely cause and what to try.</summary>
    ExplainError = 81,

    /// <summary>Several requests in a row, sent by a click. It stores the requests and which parts of an answer go on, never a kept value, a token or an answer.</summary>
    RequestChain = 80,

    /// <summary>Sentences that are taken as true, each open, true or wrong, with what happens if it is wrong.</summary>
    Assumptions = 82,

    /// <summary>Steps in order, shown as connected boxes or as a stepper with the step somebody is at.</summary>
    Steps = 83,

    /// <summary>The stages of a project in order, each with its tasks and days, and the one the project is in.</summary>
    Phases = 84,

    /// <summary>A titled box that holds other cards; each of them says itself in which panel it is.</summary>
    Panel = 85,

    /// <summary>Published projects and where they go in IIS, with their status and logs. It never stores a password.</summary>
    Deploy = 86
}
