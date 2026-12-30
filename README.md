<div align="center">

<img src="docs/images/maswadda.png" alt="Maswadda icon" width="128">

# Maswadda • مسودة

**One endless canvas for your notes, tasks, code and tools**<br>
**لوحة واحدة بلا حدود لملاحظاتك ومهامك وأكوادك وأدواتك**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Windows](https://img.shields.io/badge/Windows-WPF-0078D4)
![License](https://img.shields.io/badge/License-Apache_2.0-green)

</div>

Maswadda (Arabic for *draft*) is a Windows app for thinking and building in one place. Put anything on a pad as a card, move it where it makes sense, and connect it to the rest. Pads are saved on your computer, and the AI models run there too.

<div dir="rtl">

مسودة تطبيق لنظام ويندوز يجمع التفكير والعمل في مكان واحد. ضع أي شيء على اللوحة في بطاقة، وحرّكها إلى مكانها المناسب، واربطها بغيرها. تُحفظ لوحاتك على جهازك، وتعمل نماذج الذكاء الاصطناعي عليه أيضًا.

</div>

## What you can do

| | |
|---|---|
| **Write and plan** | Notes, task lists, assumptions, the steps of a process, the phases of a project, panels that hold other cards, tables, drawings, reminders, calendar and agenda |
| **Develop** | Code, Mermaid, LaTeX, text diff, API requests and chains of them, databases, repositories, Git changes, a terminal, and a TODO finder for the TODO, FIXME and HACK lines of a folder |
| **Use your screen** | Measure in real pixels, record a part of the screen as a GIF, and pin any card on top of all windows |
| **Run your services** | An Environment card starts, stops and watches the services of a project; a Load Test card measures an address or a command; a Deploy card puts published projects on IIS, also from an exported copy on a server ([how](docs/DEPLOY-TO-IIS.md)) |
| **Use local AI** | Press ✦ on a card and type or say what it should hold; write, search, transcribe, read images and documents, and work on code with models you choose. In a chat, the gear shows which smaller format of a model fits and how it answers |
| **Call your agent** | Send a card or a task to Claude Code or another command-line agent; with "When…" on the card, the tasks it worked on are ticked when it finishes |
| **Let things happen** | "When…" on any card or task: choose what happens (a card, a time, a file, Git, an agent, Idrak) and what it does then, such as tick, add a line, colour, notify, run, or summarize with your model |
| **Share live** | Teammates on your network can watch a pad in their own Maswadda, with your permission |

## Technologies

- **App:** C#, .NET 10, WPF, WebView2
- **Data:** SQLite
- **AI:** [Idrak](docs/IDRAK-FEATURES-APPLICATIONS.md), a .NET AI library that finds, loads and runs every model
- **Content:** Markdig, Mermaid, WpfMath, DiffPlex, QRCoder
- **Tests:** xUnit

## Build and run

You need Windows, the .NET 10 SDK and the Idrak packages. **Idrak is not public**, so the build works only when its packages are in the folder named in `nuget.config`.

```powershell
git clone https://github.com/ahmedseada/Maswadda.git
cd Maswadda
dotnet build Maswadda.slnx
dotnet run --project src/Maswadda.App
```

## Project structure

```text
src/
  Maswadda.Domain           Pads, cards and connections
  Maswadda.Application      Features and rules, without UI or AI library
  Maswadda.Infrastructure   SQLite, files, Git, network
  Maswadda.Ai.Idrak         Connects the AI features to Idrak
  Maswadda.App              The Windows app
  Maswadda.LauncherHost     Runs the services of an Environment card
  Maswadda.DeployHost       Publishes to IIS for a Deploy card, as administrator
  Maswadda.McpBridge        Connects MCP clients to Maswadda
tests/                      Automated tests
docs/                       AI features and Idrak notes
```

All AI features, with their state: [docs/MASWADDA-AI-FEATURES.md](docs/MASWADDA-AI-FEATURES.md)

## License

[Apache 2.0](LICENSE) © 2026 Ahmed Seada
