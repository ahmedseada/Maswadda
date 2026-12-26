using Maswadda.Application.Elements;
using Maswadda.Application.McpCards;
using Maswadda.Application.Variables;
using Xunit;

namespace Maswadda.Tests.McpCards;

/// <summary>The fields made from a tool's own description, and what is typed in them as its arguments.</summary>
public sealed class McpToolFormTests
{
    private const string Schema = """
        {"type":"object","required":["city","days","sure","unit"],
         "$defs":{"Unit":{"enum":["C","F"],"description":"Unit"}},
         "properties":{
          "city":{"type":"string","description":"Where"},
          "days":{"type":"integer","default":3},
          "sure":{"type":"boolean"},
          "unit":{"$ref":"#/$defs/Unit"},
          "note":{"anyOf":[{"type":"string"},{"type":"null"}]},
          "level":{"enum":[1,2,null]},
          "loud":{"type":["boolean","null"]},
          "extra":{"type":"object"},
          "mixed":{"type":["string","number"]},
          "list":{"type":"array","items":{"type":"string"}}}}
        """;

    [Fact]
    public void FieldsFollowTheToolsDescription()
    {
        IReadOnlyList<McpField> fields = McpToolForm.Read(Schema);
        Assert.Equal("city:Text! days:Number! sure:YesNo! unit:Choice! note:Text level:Choice loud:YesNo extra:Json mixed:Json list:Json",
            string.Join(' ', fields.Select(f => $"{f.Name}:{f.Kind}{(f.IsRequired ? "!" : "")}")));
        Assert.Equal("Where", fields[0].Description);
        Assert.Equal("3", fields[1].Default);
        Assert.Equal(["C", "F"], fields[3].Options);
        Assert.Equal(["1", "2"], fields[5].Options);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("{}", 0)]
    [InlineData("""{"type":"object","properties":{}}""", 0)]
    [InlineData("not json", 0)]
    [InlineData("[1]", 0)]
    [InlineData("""{"type":"object","additionalProperties":true}""", 1)]
    [InlineData("""{"properties":{"a":{"$ref":"#/properties/a"}}}""", 1)]
    [InlineData("""{"properties":{"a":7}}""", 1)]
    [InlineData("""{"properties":{"a":{},"a":{}}}""", 0)]
    public void OddDescriptions_MakeNoError(string schema, int fields) => Assert.Equal(fields, McpToolForm.Read(schema).Count);

    [Fact]
    public async Task TypedValues_BecomeTheRightKindsOfJson()
    {
        McpArguments sent = await Fill(new() { ["city"] = "Köln \"x\"", ["days"] = " 2.5 ", ["unit"] = "F", ["level"] = "2", ["loud"] = "true", ["extra"] = "{\"a\":[1,\"{{who}}\"]}" }, values: new() { ["who"] = "Sara\", \"b\":\"c" });
        Assert.Equal("""{"city":"Köln \"x\"","days":2.5,"sure":false,"unit":"F","level":2,"loud":true,"extra":{"a":[1,"Sara\", \"b\":\"c"]}}""", sent.ToSend.ToJsonString(new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    [Fact]
    public async Task WhatIsMissingOrWrong_IsNamed()
    {
        Assert.Equal("Not sent. Fill in: city, days, unit.", await Error(new()));
        Dictionary<string, string> good = new() { ["city"] = "x", ["days"] = "1", ["unit"] = "C" };
        Assert.Contains("“days” is not a number", await Error(new(good) { ["days"] = "two" }), StringComparison.Ordinal);
        Assert.Contains("no choice “K”", await Error(new(good) { ["unit"] = "K" }), StringComparison.Ordinal);
        Assert.Contains("“extra” is not valid JSON (line 1)", await Error(new(good) { ["extra"] = "{{{x}}}" }), StringComparison.Ordinal);
        Assert.Contains("“extra” is not valid JSON", await Error(new(good) { ["extra"] = "{\"a\":1,\"a\":2}" }), StringComparison.Ordinal);
        Assert.Equal("Not sent. No value for: nobody.", await Error(new(good) { ["city"] = "{{nobody}}", ["days"] = "{{nobody}}" }));
    }

    [Fact]
    public async Task ASecret_IsSentButNeverShown_AlsoWhenTheServerRepeatsIt()
    {
        McpArguments sent = await Fill(new() { ["city"] = "k={{key}}", ["days"] = "{{pin}}", ["unit"] = "C" }, secrets: new() { ["key"] = "p\"w/é", ["pin"] = "9041" });
        Assert.Equal("k=p\"w/é", (string?)sent.ToSend["city"]);
        Assert.Equal(9041, (decimal)sent.ToSend["days"]!);
        Assert.Equal(["key", "pin"], sent.SecretNames);
        Assert.Contains("k={{key}}", sent.ToShow, StringComparison.Ordinal);
        Assert.DoesNotContain("9041", sent.ToShow, StringComparison.Ordinal);
        Assert.Equal("a {{key}} b {{key}} c {{key}} d {{key}} {{pin}}", sent.Hide("a p\"w/é b p\\\"w/é c p\\u0022w/\\u00E9 d p%22w%2F%C3%A9 9041"));
    }

    [Fact]
    public async Task AnInput_GoesWhereItsNameIs_ElseIntoTheFirstEmptyText_AndCanAskForNothing()
    {
        Dictionary<string, string> secrets = new() { ["key"] = "s3cret" };
        McpArguments named = await Fill(new() { ["city"] = "<{{input}}>", ["days"] = "1", ["unit"] = "C" }, "{{key}}", secrets: secrets);
        Assert.Equal("<{{key}}>", (string?)named.ToSend["city"]);
        Assert.Empty(named.SecretNames);

        McpArguments free = await Fill(new() { ["days"] = "1", ["unit"] = "C" }, "{{key}}", secrets: secrets);
        Assert.Equal("{{key}}", (string?)free.ToSend["city"]);

        McpArguments second = await Fill(new() { ["city"] = "x", ["days"] = "1", ["unit"] = "C" }, "more");
        Assert.Equal("more", (string?)second.ToSend["note"]);
    }

    [Fact]
    public async Task AFreeTool_TakesOneJsonObject()
    {
        var data = new McpToolData { Tool = "t", Schema = """{"type":"object","additionalProperties":true}""", Values = new Dictionary<string, string> { [""] = "{\"a\":\"{{who}}\"}" } };
        Assert.Equal("""{"a":"Sara"}""", (await McpToolForm.FillAsync(data, null, Resolve(new() { ["who"] = "Sara" }, []))).ToSend.ToJsonString());
        await Assert.ThrowsAsync<McpToolException>(() => McpToolForm.FillAsync(data with { Values = new Dictionary<string, string> { [""] = "[1]" } }, null, Resolve([], [])));
    }

    [Fact]
    public void StoredData_FromElsewhere_IsPutRight()
    {
        McpToolElementCore core = McpToolElementCore.Load("""{"server":null,"tool":"t","schema":null,"values":null,"timeoutSeconds":-4,"answer":{"text":null}}""");
        Assert.Equal((string.Empty, "t", 1), (core.Data.Server, core.Data.Tool, core.Data.TimeoutSeconds));
        Assert.Null(core.Data.Answer);
        Assert.Empty(core.Data.Values);
        Assert.False(McpToolElementCore.Load("plain text").Data.HasTool);
        core.Set(core.Data with { Answer = new McpToolAnswer(default, new string('x', 80_000), 80_000, 1) });
        Assert.Equal((McpToolData.MaxKept, true), (core.Data.Answer!.Text.Length, core.Data.Answer.IsCut));
    }

    private static Task<McpArguments> Fill(Dictionary<string, string> typed, string? input = null, Dictionary<string, string>? values = null, Dictionary<string, string>? secrets = null) =>
        McpToolForm.FillAsync(new McpToolData { Tool = "t", Schema = Schema, Values = typed }, input, Resolve(values ?? [], secrets ?? []));

    private static async Task<string> Error(Dictionary<string, string> typed) => (await Assert.ThrowsAsync<McpToolException>(() => Fill(typed))).Message;

    private static Func<string, Task<VariableText>> Resolve(Dictionary<string, string> values, Dictionary<string, string> secrets) => text =>
    {
        string name = VariableSyntax.Names(text).Single();
        return Task.FromResult(secrets.TryGetValue(name, out string? secret) ? new VariableText(secret, [], true)
            : values.TryGetValue(name, out string? value) ? new VariableText(value, [], false) : new VariableText(text, [name], false));
    };
}
