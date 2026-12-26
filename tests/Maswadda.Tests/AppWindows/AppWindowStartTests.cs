using System.IO.Pipes;
using System.Text;
using Maswadda.App.AppWindows;
using Xunit;

namespace Maswadda.Tests.AppWindows;

/// <summary>What a shortcut or another program can ask of Maswadda: only to show an existing card or pad.</summary>
public sealed class AppWindowStartTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("MaswaddaPipe_").FullName;

    public void Dispose() => Directory.Delete(_data);

    [Theory]
    [InlineData("card:3f2504e0-4f89-41d3-9a0c-0305e82c3301", true)]
    [InlineData("pad:3f2504e0-4f89-41d3-9a0c-0305e82c3301", true)]
    [InlineData("card:3f2504e04f8941d39a0c0305e82c3301", false)]
    [InlineData("card:{3f2504e0-4f89-41d3-9a0c-0305e82c3301}", false)]
    [InlineData("card: 3f2504e0-4f89-41d3-9a0c-0305e82c330", false)]
    [InlineData("CARD:3f2504e0-4f89-41d3-9a0c-0305e82c3301", false)]
    [InlineData("card:00000000-0000-0000-0000-000000000000", false)]
    [InlineData("card:3f2504e0-4f89-41d3-9a0c-0305e82c3301;calc", false)]
    [InlineData("cmd:3f2504e0-4f89-41d3-9a0c-0305e82c3301", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ATarget_IsReadStrictly(string? text, bool isOne)
    {
        AppTarget? target = AppTarget.Parse(text);
        Assert.Equal(isOne, target is not null);
        if (isOne)
        {
            Assert.Equal(text, target.ToString());
            Assert.Equal(target, AppTarget.FromArguments(["--app", text!]));
        }

        Assert.Null(AppTarget.FromArguments(["--app"]));
        Assert.Null(AppTarget.FromArguments(["--app", text ?? "x", "--run"]));
    }

    [Fact]
    public async Task ASecondStart_HandsItsWishOver_AndBadInputIsRefused()
    {
        using EventWaitHandle? first = AppWindowPipe.TryBeFirst(_data);
        Assert.NotNull(first);
        Assert.Null(AppWindowPipe.TryBeFirst(_data));
        Assert.Null(AppWindowPipe.TryBeFirst(_data.ToUpperInvariant() + Path.DirectorySeparatorChar));

        List<AppTarget?> asked = [];
        AppTarget known = AppTarget.Card(Guid.NewGuid());
        using var end = new CancellationTokenSource();
        Task listening = AppWindowPipe.ListenAsync(_data, target =>
        {
            asked.Add(target);
            return Task.FromResult(target is null || target == known);
        }, end.Token);
        TimeSpan patience = TimeSpan.FromSeconds(10);
        Assert.True(await AppWindowPipe.HandOverAsync(known, _data, patience));
        Assert.False(await AppWindowPipe.HandOverAsync(AppTarget.Pad(Guid.NewGuid()), _data, patience));
        Assert.True(await AppWindowPipe.HandOverAsync(null, _data, patience));
        Assert.Equal(3, asked.Count);

        foreach (string bad in (string[])["\n", "full \n", "run calc.exe\n", "card:x\n", known + " --run\n", "{\"card\":1}\n", "مسودة\n", new string('a', 5000) + "\n"])
        {
            Assert.Equal("n", await SendAsync(bad));
        }

        Assert.Equal(3, asked.Count); // none of them reached the app
        Assert.True(await AppWindowPipe.HandOverAsync(known, _data, patience)); // and it still answers
        await end.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task NobodyAnswers_ForAnotherDataFolder()
    {
        using var end = new CancellationTokenSource();
        Task listening = AppWindowPipe.ListenAsync(_data, _ => Task.FromResult(true), end.Token);
        Assert.False(await AppWindowPipe.HandOverAsync(null, _data + "2", TimeSpan.FromMilliseconds(400)));
        await end.CancelAsync();
        await listening;
    }

    [Theory]
    [InlineData("a/b:c*?", "a b c")]
    [InlineData("..", "Maswadda card")]
    [InlineData("CON", "Maswadda CON")]
    [InlineData("com1.txt", "Maswadda com1.txt")]
    [InlineData("مهام اليوم", "مهام اليوم")]
    public void AShortcutsFileName_IsOneWindowsTakes(string name, string file) => Assert.Equal(file, AppShortcuts.FileNameOf(name));

    private async Task<string> SendAsync(string text)
    {
        await using var pipe = new NamedPipeClientStream(".", AppWindowPipe.NameFor("App", _data), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await pipe.ConnectAsync(limit.Token);
        await pipe.WriteAsync(Encoding.UTF8.GetBytes(text), limit.Token);
        byte[] answer = new byte[1];
        return await pipe.ReadAsync(answer, limit.Token) == 1 ? Encoding.ASCII.GetString(answer) : "nothing";
    }
}
