using Maswadda.Application.CodeCheck;
using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.CodeCheck;

/// <summary>The language of a Code card on Auto: real pieces of every listed language, unclear text, and no flicker while typing.</summary>
public sealed class CodeLanguageDetectionTests
{
    public static TheoryData<string, string> Samples => new()
    {
        { "csharp", "using System.Linq;\n\nnamespace Shop;\n\npublic sealed class Cart(IClock clock)\n{\n    private readonly List<Item> _items = [];\n\n    public decimal Total => _items.Sum(i => i.Price);\n\n    public async Task<bool> AddAsync(Item item)\n    {\n        var known = await Find<Item>(item.Id);\n        return known is null;\n    }\n}" },
        { "csharp", "app.MapGet(\"/orders/{id}\", async (int id, ShopContext db) =>\n{\n    var order = await db.Orders.FindAsync(id);\n    return order is null ? Results.NotFound() : Results.Ok(order);\n});\nstring name = $\"order {id}\";\nforeach (var line in order.Lines)\n{\n    Console.WriteLine(line);\n}" },
        { "csharp", "services.AddScoped<IOrders, Orders>();\nservices.AddSingleton<IClock>();\nvar options = new List<string>();\nstring name = nameof(Order);" },
        { "java", "public class User {\n    private String name;\n    private final int age;\n\n    public String getName() {\n        return name;\n    }\n}" },
        { "java", "package com.shop;\n\nimport java.util.List;\n\npublic class Main {\n    public static void main(String[] args) {\n        System.out.println(\"Hello\");\n    }\n}" },
        { "javascript", "const express = require('express');\nconst app = express();\n\napp.get('/', (req, res) => {\n  res.send('ok');\n});" },
        { "javascript", "document.querySelector('#save').addEventListener('click', async function (event) {\n  let answer = await fetch('/save');\n  console.log(answer.status);\n});" },
        { "typescript", "export interface User {\n  id: number;\n  name?: string;\n}\n\nexport const greet = (user: User): string => `Hello ${user.name}`;" },
        { "typescript", "@Component({ selector: 'app-cart' })\nexport class CartComponent implements OnInit {\n  total: number = 0;\n  constructor(private http: HttpClient) {}\n  ngOnInit(): void {\n    this.load();\n  }\n}" },
        { "python", "import os\nfrom pathlib import Path\n\n# every text file\nfor name in os.listdir('.'):\n    if name.endswith('.txt'):\n        print(Path(name).read_text())" },
        { "python", "class Dog:\n    def __init__(self, name):\n        self.name = name\n\n    def bark(self) -> str:\n        return None" },
        { "go", "package main\n\nimport \"fmt\"\n\nfunc main() {\n\tname, err := read()\n\tif err != nil {\n\t\treturn\n\t}\n\tfmt.Println(name)\n}" },
        { "rust", "use std::fs;\n\nfn main() -> Result<(), std::io::Error> {\n    let mut text = fs::read_to_string(\"a.txt\")?;\n    println!(\"{}\", text);\n    Ok(())\n}" },
        { "cpp", "#include <iostream>\n#include <vector>\n\nint main() {\n    std::vector<int> v{1, 2};\n    std::cout << v.size() << std::endl;\n    return 0;\n}" },
        { "cpp", "#include <stdio.h>\n\nint main(void) {\n    char *name = \"x\";\n    printf(\"%s\\n\", name);\n    return 0;\n}" },
        { "sql", "SELECT o.Id,\n       c.Name\nFROM Orders o\nINNER JOIN Customers c ON c.Id = o.CustomerId\nWHERE o.Total > 100;" },
        { "sql", "select * from users where active = 1 order by name" },
        { "sql", "create table Users (\n  Id int primary key,\n  Name nvarchar(50)\n);" },
        { "json", "{ \"name\": \"Maswadda\", \"tags\": [1, 2] }" },
        { "json", "{\n  \"name\": \"Maswadda\",\n  \"tags\": [1, 2,],\n}" },
        { "yaml", "services:\n  web:\n    image: nginx:1.27\n    ports:\n      - \"80:80\"\n  db:\n    image: postgres" },
        { "yaml", "name: build\non:\n  push:\n    branches: [main]\njobs:\n  test:\n    runs-on: ubuntu-latest\n    steps:\n      - uses: actions/checkout@v4\n      - run: npm test" },
        { "yaml", "components:\n  schemas:\n    User:\n      type: object\n      properties:\n        id:\n          type: string\n        age:\n          type: number" },
        { "xml", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup>\n    <TargetFramework>net10.0</TargetFramework>\n  </PropertyGroup>\n</Project>" },
        { "xml", "<?xml version=\"1.0\"?>\n<note><to>Bob</to></note>" },
        { "html", "<!DOCTYPE html>\n<html>\n<body>\n  <h1>Hello</h1>\n  <script>const a = 1;</script>\n</body>\n</html>" },
        { "html", "<div class=\"card\">\n  <p>Hello</p>\n</div>" },
        { "css", ".card {\n  color: #333;\n  padding: 8px 12px;\n}\n\n.card:hover > a {\n  color: red;\n}" },
        { "css", ":root {\n  --accent: #6d28d9;\n}\n@media (max-width: 600px) {\n  body { margin: 0; }\n}" },
        { "powershell", "$files = Get-ChildItem -Path . -Recurse\nforeach ($file in $files) {\n    Write-Host $file.FullName\n}" },
        { "powershell", "param([string]$Name)\n\nif ($Name -eq 'x') { exit 1 }\n$env:PATH" },
        { "bash", "#!/usr/bin/env bash\nset -e\nfor f in *.txt; do\n  echo \"$f\"\ndone" },
        { "bash", "git pull\ngit checkout main\nnpm install\nnpm run build" },
        { "bash", "if [ -f .env ]; then\n  export $(cat .env | xargs)\nfi" },
        { "jinja", "{% for card in cards %}\n## {{ card.title }}\n{% endfor %}" },
        { "jinja", "<ul>\n{% for item in items %}<li>{{ item }}</li>{% endfor %}\n</ul>" },
        { "markdown", "# Release notes\n\nSome **bold** text and a [link](https://example.com).\n\n- one\n- two" },
        { "markdown", "## Setup\n\nRun this:\n\n```csharp\npublic class A\n{\n    public int B { get; set; }\n}\n```\n\nThen:\n\n```bash\nnpm install\n```" },
        { "markdown", "- [ ] buy milk\n- [x] call Omar" },
        { "markdown", "| Name | Price |\n|---|---|\n| Tea | 5 |" },
        { "markdown", "# خطة الأسبوع\n\n- مراجعة العقد\n- كتابة التقرير" }
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void EveryListedLanguage_IsFound(string expected, string text)
    {
        Assert.Equal(expected, AutoCodeLanguage.Find(text, null));
        Assert.Equal(expected, AutoCodeLanguage.Find(text.ReplaceLineEndings("\r\n"), null));

        // A card that already has it keeps it.
        Assert.Equal(expected, AutoCodeLanguage.Find(text, expected));
    }

    [Fact]
    public void EveryLanguageToChooseFrom_HasASample() =>
        Assert.Equal(CodeLanguages.All.Select(l => l.Id).Where(id => id != CodeLanguages.PlainText).Order(), Samples.Select(s => (string)s[0]).Distinct().Order());

    [Theory]
    [InlineData("")]
    [InlineData("   \n ")]
    [InlineData("x")]
    [InlineData("x = 1")]
    [InlineData("var x = 5;")]
    [InlineData("int x = 5;")]
    [InlineData("hello world")]
    [InlineData("Select one from the list and send it to me.")]
    [InlineData("None of this is True, but import the data anyway.")]
    [InlineData("A class for beginners: public speaking, private lessons, and a function room.")]
    [InlineData("Dear Omar,\nplease let me know if you can come.\nThanks")]
    [InlineData("اجتماع يوم الأحد الساعة العاشرة")]
    [InlineData("12:30 lunch\n14:00 call")]
    public void UnclearText_IsPlainText(string text) => Assert.Equal(CodeLanguages.PlainText, AutoCodeLanguage.Find(text, null));

    /// <summary>Types every sample letter by letter. Once a language shows, it may be corrected, but it never goes and comes back.</summary>
    [Theory]
    [MemberData(nameof(Samples))]
    public void WhileTyping_TheLanguageDoesNotFlicker(string expected, string text)
    {
        var shown = new List<string>();
        string current = CodeLanguages.PlainText;
        for (int length = 1; length <= text.Length; length++)
        {
            string found = AutoCodeLanguage.Find(text[..length], current);
            if (found != current)
            {
                shown.Add(found);
                current = found;
            }
        }

        Assert.Equal(expected, current);
        Assert.True(shown.Count == shown.Distinct().Count() && shown.Count <= 3, string.Join(" > ", shown));
    }

    [Fact]
    public void AnotherText_ChangesTheLanguage_AndAnEmptyCardForgetsIt()
    {
        Assert.Equal("sql", AutoCodeLanguage.Find("SELECT id FROM users WHERE id = 1", "python"));
        Assert.Equal(CodeLanguages.PlainText, AutoCodeLanguage.Find("Just a sentence.", "python"));
        Assert.Equal(CodeLanguages.PlainText, AutoCodeLanguage.Find("", "python"));
    }

    [Theory]
    [InlineData("C#", "csharp")]
    [InlineData("cs", "csharp")]
    [InlineData("JS", "javascript")]
    [InlineData("C++", "cpp")]
    [InlineData("C/C++", "cpp")]
    [InlineData("Plain text", "plaintext")]
    [InlineData("text", "plaintext")]
    [InlineData("md", "markdown")]
    [InlineData("Kotlin", "kotlin")]
    [InlineData("Cobol", "Cobol")]
    [InlineData("C", "c")]
    [InlineData("R", "R")]
    [InlineData("Terraform", "Terraform")]
    [InlineData(".kt", "kotlin")]
    [InlineData("Main.kt", "kotlin")]
    [InlineData(".csproj", "xml")]
    [InlineData("app.tsx", "tsx")]
    [InlineData("notes.txt", "plaintext")]
    [InlineData("main.tf", "main.tf")]
    [InlineData(".proto", ".proto")]
    [InlineData("Dockerfile", "Dockerfile")]
    [InlineData(".env", ".env")]
    [InlineData("nginx.conf", "nginx.conf")]
    [InlineData("ASP.NET", "ASP.NET")]
    public void ANameOrAnAlias_GivesTheStoredId(string typed, string id) => Assert.Equal(id, CodeLanguages.IdOf(typed));

    [Theory]
    [InlineData("csharp", "C#")]
    [InlineData("cs", "C#")]
    [InlineData(null, "C#")]
    [InlineData("js", "JavaScript")]
    [InlineData("plaintext", "Plain text")]
    [InlineData("text", "Plain text")]
    [InlineData("Cobol", "Cobol")]
    public void AStoredLanguage_ShowsTheNamePeopleWrite(string? stored, string name) => Assert.Equal(name, CodeLanguages.NameOf(stored));

    [Fact]
    public void ALongText_IsJudgedByItsBeginning()
    {
        string text = string.Concat(Enumerable.Repeat("public class A { public int B { get; set; } }\n", 40_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal("csharp", CodeLanguageDetector.Detect(text));
        Assert.True(watch.ElapsedMilliseconds < 2_000, $"{watch.ElapsedMilliseconds} ms");
    }
}
