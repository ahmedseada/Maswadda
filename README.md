<div align="center">

<img src="docs/images/maswadda.png" alt="Maswadda icon" width="128">

# Maswadda • مسودة

**One endless canvas for your notes, tasks, code and tools**<br>
**لوحة واحدة بلا حدود لملاحظاتك ومهامك وأكوادك وأدواتك**

![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Windows](https://img.shields.io/badge/Windows-WPF-0078D4)
![License](https://img.shields.io/badge/License-Apache_2.0-green)

[English](#english) · [العربية](#arabic)

</div>

---

<a id="english"></a>

## English

Maswadda (Arabic for *draft*) is a Windows app for thinking and building in one place. Put anything on a pad as a card, move it where it makes sense, and connect it to the rest. Pads are saved on your computer, and the AI models run there too.

### What you can do

| | |
|---|---|
| **Write and plan** | Notes, task lists, tables, frames, drawings, reminders, calendar and agenda |
| **Develop** | Code, Mermaid, LaTeX, text diff, API requests, databases, repositories, Git changes and a terminal |
| **Run your services** | An Environment card starts, stops and watches the services of a project |
| **Use local AI** | Write, search, transcribe, read images and documents, and work on code with models you choose |
| **Call your agent** | Send a card or a task to Claude Code or another command-line agent |
| **Share live** | Teammates on your network can watch a pad in their own Maswadda, with your permission |

### Technologies

- **App:** C#, .NET 10, WPF, WebView2
- **Data:** SQLite
- **AI:** [Idrak](docs/IDRAK-FEATURES-APPLICATIONS.md), a .NET AI library that finds, loads and runs every model
- **Content:** Markdig, Mermaid, WpfMath, DiffPlex, QRCoder
- **Tests:** xUnit

### Build and run

You need Windows, the .NET 10 SDK and the Idrak packages. **Idrak is not public**, so the build works only when its packages are in the folder named in `nuget.config`.

```powershell
git clone https://github.com/ahmedseada/Maswadda.git
cd Maswadda
dotnet build Maswadda.slnx
dotnet run --project src/Maswadda.App
```

### Project structure

```text
src/
  Maswadda.Domain           Pads, cards and connections
  Maswadda.Application      Features and rules, without UI or AI library
  Maswadda.Infrastructure   SQLite, files, Git, network
  Maswadda.Ai.Idrak         Connects the AI features to Idrak
  Maswadda.App              The Windows app
  Maswadda.LauncherHost     Runs the services of an Environment card
  Maswadda.McpBridge        Connects MCP clients to Maswadda
tests/                      Automated tests
docs/                       AI features and Idrak notes
```

All AI features, with their state: [docs/MASWADDA-AI-FEATURES.md](docs/MASWADDA-AI-FEATURES.md)

---

<a id="arabic"></a>

<div dir="rtl">

## العربية

مسودة تطبيق لنظام ويندوز يجمع التفكير والعمل في مكان واحد. ضع أي شيء على اللوحة في بطاقة، وحرّكها إلى مكانها المناسب، واربطها بغيرها. تُحفظ لوحاتك على جهازك، وتعمل نماذج الذكاء الاصطناعي عليه أيضًا.

### ماذا يمكنك أن تفعل؟

| | |
|---|---|
| **اكتب وخطّط** | ملاحظات وقوائم مهام وجداول وإطارات ورسم وتذكيرات وتقويم وجدول أعمال |
| **طوّر** | أكواد ومخططات Mermaid ومعادلات LaTeX ومقارنة نصوص وطلبات API وقواعد بيانات ومستودعات وتغييرات Git وطرفية |
| **شغّل خدماتك** | بطاقة البيئة تشغّل خدمات مشروعك وتوقفها وتراقبها |
| **استخدم الذكاء الاصطناعي محليًا** | اكتب وابحث وحوّل الصوت إلى نص واقرأ الصور والمستندات واعمل على الأكواد بنماذج تختارها أنت |
| **استعن بوكيلك** | أرسل بطاقة أو مهمة إلى Claude Code أو أي وكيل آخر يعمل من سطر الأوامر |
| **شارك مباشرة** | يشاهد زملاؤك على شبكتك اللوحة في تطبيق مسودة لديهم، بعد إذنك |

### التقنيات

- **التطبيق:** ‏C#‎ و‎.NET 10 وWPF وWebView2
- **البيانات:** ‏SQLite
- **الذكاء الاصطناعي:** [إدراك (Idrak)](docs/IDRAK-FEATURES-APPLICATIONS.md)، مكتبة ‎.NET تبحث عن كل النماذج وتحمّلها وتشغّلها
- **المحتوى:** ‏Markdig وMermaid وWpfMath وDiffPlex وQRCoder
- **الاختبارات:** ‏xUnit

### البناء والتشغيل

تحتاج إلى ويندوز وحزمة ‎.NET 10 SDK وحزم إدراك. **مكتبة إدراك ليست متاحة للعموم**، لذلك لا يكتمل البناء إلا إذا كانت حزمها في المجلد المذكور في `nuget.config`. الأوامر موجودة في [القسم الإنجليزي](#build-and-run)، وكذلك [بنية المشروع](#project-structure).

</div>

---

## License • الرخصة

[Apache 2.0](LICENSE) © 2026 Ahmed Seada
