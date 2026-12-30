using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.StagedWriting;
using Maswadda.Domain.Enums;
using Xunit;

namespace Maswadda.Tests.AppExport;

/// <summary>What may leave this PC in an exported app: which cards, and what is taken out of their texts.</summary>
public sealed class ExportTextTests
{
    private static ExportText New() => new(["mona.k", "MONA-PC", "Mona Kamal", "user", "ab", null], [@"C:\Users\mona.k", @"D:\My Work\Maswadda Data", null], ["orange-lamp-77", "ab"]);

    public static TheoryData<CanvasItemType> Types => [.. Enum.GetValues<CanvasItemType>()];

    [Theory]
    [MemberData(nameof(Types))]
    public void EveryType_GoesOrHasAReason(CanvasItemType type)
    {
        Assert.Equal(ExportRules.Goes(type), ExportRules.WhyNot(type) is null);
        if (PrivateCards.Has(type) && type is not (CanvasItemType.Chat or CanvasItemType.Deploy)) // these two go with less
        {
            Assert.False(ExportRules.Goes(type));
        }
    }

    [Fact]
    public void WhatStays_IsNamedByTheOwner()
    {
        CanvasItemType[] stay =
        [
            CanvasItemType.Secret, CanvasItemType.Account, CanvasItemType.Mail, CanvasItemType.Database, CanvasItemType.McpTool, CanvasItemType.Command, CanvasItemType.Environment, CanvasItemType.Event,
            CanvasItemType.Hook, CanvasItemType.ClipboardShelf, CanvasItemType.Terminal, CanvasItemType.TestServer, CanvasItemType.Ssh, CanvasItemType.TeamsChat, CanvasItemType.RequestChain, CanvasItemType.AgenticCode, CanvasItemType.FolderShortcut, CanvasItemType.AppShortcut, CanvasItemType.Ruler, CanvasItemType.ScreenGif
        ];
        Assert.All(stay, t => Assert.False(ExportRules.Goes(t)));
        Assert.Equal([CanvasItemType.BoardPortal, CanvasItemType.ApiRequest, CanvasItemType.Repository, CanvasItemType.Chat, CanvasItemType.Project, CanvasItemType.Deploy], Enum.GetValues<CanvasItemType>().Where(t => ExportRules.WhatGoes(t) is not null).OrderBy(t => (int)t));
        Assert.False(ExportRules.Goes((CanvasItemType)9999)); // a type nobody thought about
    }

    [Theory]
    [InlineData("Ask mona.k about it", "Ask [left out] about it")]
    [InlineData("MONA KAMAL wrote it", "[left out] wrote it")]
    [InlineData("harmonam.kind and mona.kitchen", "harmonam.kind and mona.kitchen")]
    [InlineData("a user of abacus", "a user of abacus")]
    [InlineData(@"open C:\Users\mona.k\Desktop\plan.txt now", "open [left out] now")]
    [InlineData(@"see D:\My Work\Maswadda Data\Vault\a.png, then", "see [left out], then")]
    [InlineData("in E:/src/app/main.cs:12", "in [left out]:12")]
    [InlineData(@"var p = ""E:\\src\\app"";", @"var p = ""[left out]"";")]
    [InlineData(@"copy \\server\share\folder x", "copy [left out] x")]
    [InlineData("the lamp is orange-lamp-77.", "the lamp is [left out].")]
    [InlineData("Password: hunter2!", "Password: [left out]")]
    [InlineData("Server=db;User=x;Pwd=tea4two;", "Server=db;User=x;Pwd=[left out];")]
    [InlineData("api_key = \"k-123\"", "api_key = \"[left out]\"")]
    [InlineData("https://a.example/x?page=2&access_token=zz9&b=1", "https://a.example/x?page=2&access_token=[left out]&b=1")]
    [InlineData("Authorization: Bearer abcDEF0123456789abcd", "Authorization: Bearer [left out]")]
    [InlineData("password = GetPassword();", "password = GetPassword();")]
    [InlineData("password = {{Db Password}}", "password = {{Db Password}}")]
    [InlineData("ratio 3:4, at 10:30, https://example.com/a/b", "ratio 3:4, at 10:30, https://example.com/a/b")]
    [InlineData("كلمة السر: قمر123", "كلمة السر: [left out]")]
    [InlineData("متى نلتقي؟", "متى نلتقي؟")]
    public void Texts_LoseWhatIsPrivate_AndNothingElse(string text, string expected)
    {
        ExportText cleaner = New();
        Assert.Equal(expected, cleaner.Clean(text));
        Assert.Equal(text == expected ? 0 : 1, cleaner.Gaps);
        Assert.Equal(expected, cleaner.Clean(expected));
    }

    [Fact]
    public void Keys_AreReplaced()
    {
        // Put together here, so that no scanner takes this file for a leak.
        string[] keys =
        [
            "AKIA" + "ABCDEFGHIJKLMNOP", "ghp_" + new string('a', 36), "sk-" + new string('b', 40), "glpat-" + new string('c', 20), "xoxb-" + "1234567890-abcdefghij",
            "-----BEGIN RSA " + "PRIVATE KEY-----\nMIIabc\n-----END RSA " + "PRIVATE KEY-----"
        ];
        Assert.All(keys, key => Assert.Equal("a <gap> b", CredentialFileDetector.Replace($"a {key} b", () => "<gap>")));
    }

    [Fact]
    public void Json_StaysJson()
    {
        string json = New().CleanJson("""{"source":"C:\\Users\\mona.k\\a.txt says \"hi\"","rows":[["mona.k",3,true,null]],"size":4}""");
        Assert.Equal("""{"source":"[left out] says \u0022hi\u0022","rows":[["[left out]",3,true,null]],"size":4}""", json.Replace("\\\"", "\\u0022", StringComparison.Ordinal));
    }
}
