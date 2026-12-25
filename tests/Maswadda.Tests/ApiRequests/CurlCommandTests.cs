using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.Variables;
using Xunit;

namespace Maswadda.Tests.ApiRequests;

public sealed class CurlCommandTests
{
    private const string Bash = """
        curl -sSL -XPUT 'https://api.example.com/items?page=2&access_token=qs3cret' \
          -H 'Accept: application/json' \
          -H "Authorization: Bearer tok3n" \
          -H 'Content-Type: application/json' \
          --data-raw $'{"a":"it\'s \u0041"}' -m 5 --compressed
        """;

    private const string Cmd = "curl ^\"https://api.example.com/items?page=2^&access_token=qs3cret^\" ^\r\n  -X ^\"PUT^\" ^\r\n  -H ^\"Accept: application/json^\" ^\r\n" +
        "  -H ^\"Authorization: Bearer tok3n^\" ^\r\n  -H ^\"Content-Type: application/json^\" ^\r\n  --data-raw ^\"^{^\\^\"a^\\^\":^\\^\"it's A^\\^\"^}^\" ^\r\n  --max-time 5";

    [Theory]
    [InlineData(Bash)]
    [InlineData(Cmd)]
    public void ABrowsersCommand_FillsTheForm(string command)
    {
        CurlImport import = CurlCommand.Parse(command);
        ApiRequestData data = import.Data;
        Assert.Equal(("PUT", "https://api.example.com/items", ApiBodyKind.Json, """{"a":"it's A"}""", ApiSignIn.Bearer, 5),
            (data.Method, data.Address, data.BodyKind, data.Body, data.SignIn, data.TimeoutSeconds));
        Assert.Equal(["page", "access_token"], data.Query.Select(q => q.Name));
        Assert.Equal("Accept", Assert.Single(data.Headers).Name);
        Assert.Equal("tok3n", import.Secrets[ApiRequestRules.TokenKey]);
        Assert.Equal("qs3cret", import.Secrets[ApiRequestRules.RowKey(data.Query[1].Id)]);
        Assert.Empty(import.Notes);
        AssertNoSecret(new ApiRequestElementCore(data).Save());
    }

    [Fact]
    public void Forms_SignIns_AndUnusedFlags()
    {
        CurlImport import = CurlCommand.Parse("curl.exe -u sara:pa:ss -d \"name=a b\" --data-urlencode \"password=x&y\" -o out.txt -F f=@c:\\x http://localhost:5000/login?a=1&b=2 && rm x");
        Assert.Equal(("POST", ApiBodyKind.Form, "sara", ApiSignIn.Basic), (import.Data.Method, import.Data.BodyKind, import.Data.User, import.Data.SignIn));
        Assert.Equal("pa:ss", import.Secrets[ApiRequestRules.PasswordKey]);
        Assert.Equal(["a b", string.Empty], import.Data.Form.Select(f => f.Value));
        Assert.Equal("x&y", import.Secrets[ApiRequestRules.RowKey(import.Data.Form[1].Id)]);
        Assert.Equal(["a", "b"], import.Data.Query.Select(q => q.Name));
        Assert.Equal(["--output", "--form"], import.Notes);

        CurlImport basic = CurlCommand.Parse("curl -G -d q=1 https://me:pw@example.com -H 'Cookie: a=b'");
        Assert.Equal(("GET", "https://example.com", "me", "q"), (basic.Data.Method, basic.Data.Address, basic.Data.User, basic.Data.Query.Single().Name));
        Assert.Equal(string.Empty, basic.Data.Headers.Single().Value);
    }

    [Theory]
    [InlineData("wget https://example.com")]
    [InlineData("curl 'https://example.com")]
    [InlineData("curl -X")]
    [InlineData("curl -X TRACE https://example.com")]
    [InlineData("curl -s")]
    public void WhatCantBeRead_IsRefused(string command) => Assert.Throws<ApiRequestException>(() => CurlCommand.Parse(command));

    [Fact]
    public async Task ACopy_HasPlaceholders_AndReadsBack()
    {
        ApiRequestData data = ApiRequestRules.Normalize(new ApiRequestData
        {
            Method = "POST", Address = "{{base}}/items", SignIn = ApiSignIn.Basic, User = "sara",
            Query = [new() { Name = "api_key" }, new() { Name = "q", Value = "it's {{secretName}}" }], BodyKind = ApiBodyKind.Json, Body = """{"a":1}"""
        });
        string command = await CurlCommand.WriteAsync(data, text => Task.FromResult(new VariableText(VariableSyntax.Replace(text, n => n == "base" ? "http://localhost:1" : null), [], false)));
        Assert.Contains("api_key=YOUR_API_KEY", command, StringComparison.Ordinal);
        Assert.Contains("-u 'sara:YOUR_PASSWORD'", command, StringComparison.Ordinal);
        CurlImport back = CurlCommand.Parse(command);
        Assert.Equal(("POST", "http://localhost:1/items", """{"a":1}"""), (back.Data.Method, back.Data.Address, back.Data.Body));
        Assert.Equal("it's YOUR_SECRETNAME", back.Data.Query[1].Value);
    }

    private static void AssertNoSecret(string text)
    {
        Assert.DoesNotContain("tok3n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("s3cret", text, StringComparison.Ordinal);
    }
}
