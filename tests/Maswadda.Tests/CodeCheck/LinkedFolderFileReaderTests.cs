using Maswadda.Application.CodeCheck;
using Maswadda.Infrastructure.CodeCheck;
using Xunit;

namespace Maswadda.Tests.CodeCheck;

[Trait("Category", "CodeCheck")]
public sealed class LinkedFolderFileReaderTests : IDisposable
{
    private readonly string _root;
    private readonly string _repo;
    private readonly string _outside;
    private readonly LinkedFolderFileReader _reader = new();

    public LinkedFolderFileReaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"MaswaddaCheckerFs_{Guid.NewGuid():N}");
        _repo = Path.Combine(_root, "repo");
        _outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(Path.Combine(_repo, "src", "Shop", "Orders"));
        Directory.CreateDirectory(Path.Combine(_repo, "src", "main", "java", "com", "shop"));
        Directory.CreateDirectory(Path.Combine(_repo, "bin", "Debug"));
        Directory.CreateDirectory(_outside);

        File.WriteAllLines(Path.Combine(_repo, "src", "Shop", "Orders", "OrderService.cs"),
            Enumerable.Range(1, 60).Select(i => i == 42 ? "        var name = order.Customer.Name; // line 42" : $"// line {i}"));
        File.WriteAllText(Path.Combine(_repo, "src", "main", "java", "com", "shop", "Cart.java"), "class Cart {}\n");
        File.WriteAllText(Path.Combine(_repo, "bin", "Debug", "OrderService.cs"), "// build output copy\n");
        File.WriteAllText(Path.Combine(_outside, "secret.txt"), "TOP SECRET");
        File.WriteAllBytes(Path.Combine(_repo, "logo.bin"), [0x89, 0x50, 0x00, 0x00, 0x01]);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private IReadOnlyList<string> Roots => [_repo];

    [Fact]
    public void Resolve_RelativePathInsideRepo_IsFound()
    {
        RepoPathResolution r = _reader.Resolve("src/Shop/Orders/OrderService.cs", Roots);

        Assert.True(r.Found, r.Problem);
        Assert.Equal("src/Shop/Orders/OrderService.cs", r.RelativePath);
    }

    [Fact]
    public void Resolve_PathFromAnotherMachine_IsMatchedByTrailingSegments()
    {
        RepoPathResolution r = _reader.Resolve(@"C:\agent\_work\1\s\src\Shop\Orders\OrderService.cs", Roots);

        Assert.True(r.Found, r.Problem);
        Assert.Equal("src/Shop/Orders/OrderService.cs", r.RelativePath);
    }

    [Fact]
    public void Resolve_ContainerPath_IsMatchedAndBuildOutputIsIgnored()
    {
        RepoPathResolution r = _reader.Resolve("/app/Orders/OrderService.cs", Roots);

        Assert.True(r.Found, r.Problem);
        Assert.Equal("src/Shop/Orders/OrderService.cs", r.RelativePath);
    }

    [Fact]
    public void Resolve_JavaPackagePath_IsFoundUnderSourceRoot()
    {
        RepoPathResolution r = _reader.Resolve("com/shop/Cart.java", Roots);

        Assert.True(r.Found, r.Problem);
        Assert.Equal("src/main/java/com/shop/Cart.java", r.RelativePath);
    }

    [Fact]
    public void Resolve_DotDotEscape_IsRefused()
    {
        RepoPathResolution r = _reader.Resolve("../outside/secret.txt", Roots);

        Assert.False(r.Found);
        Assert.Contains("Refused", r.Problem);
    }

    [Fact]
    public void Resolve_AbsolutePathOutsideRepo_IsNeverOpened()
    {
        string secret = Path.Combine(_outside, "secret.txt");

        RepoPathResolution r = _reader.Resolve(secret, Roots);

        Assert.False(r.Found);
        Assert.Null(r.FullPath);
    }

    [Theory]
    [InlineData(@"\\?\C:\Windows\win.ini")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData("src/Shop/Orders/OrderService.cs:secret")]
    [InlineData("https://example.com/a.cs")]
    public void Resolve_DevicePathsStreamsAndUrls_AreRefused(string path)
    {
        RepoPathResolution r = _reader.Resolve(path, Roots);

        Assert.False(r.Found);
        Assert.Contains("Refused", r.Problem);
    }

    [Fact]
    public void Resolve_WithoutLinkedFolders_ExplainsHowToLinkOne()
    {
        RepoPathResolution r = _reader.Resolve("src/Shop/Orders/OrderService.cs", []);

        Assert.False(r.Found);
        Assert.Contains("Folder shortcut", r.Problem);
    }

    [Fact]
    public void ReadExcerpt_ReturnsWindowAroundFocusLine()
    {
        string file = Path.Combine(_repo, "src", "Shop", "Orders", "OrderService.cs");

        RepoFileExcerpt excerpt = _reader.ReadExcerpt(file, Roots, focusLine: 42, contextLines: 3);

        Assert.True(excerpt.Succeeded, excerpt.Problem);
        Assert.Equal(39, excerpt.StartLine);
        Assert.Equal(7, excerpt.Lines.Count);
        Assert.Contains("order.Customer.Name", excerpt.Lines[3]);
        Assert.Equal(60, excerpt.TotalLines);
    }

    [Fact]
    public void ReadExcerpt_OutsideRepo_IsRefused()
    {
        RepoFileExcerpt excerpt = _reader.ReadExcerpt(Path.Combine(_outside, "secret.txt"), Roots, null);

        Assert.False(excerpt.Succeeded);
        Assert.Contains("outside the linked folders", excerpt.Problem);
        Assert.Empty(excerpt.Lines);
    }

    [Fact]
    public void ReadExcerpt_TraversalInsideAbsolutePath_IsRefused()
    {
        string sneaky = Path.Combine(_repo, "src", "..", "..", "outside", "secret.txt");

        RepoFileExcerpt excerpt = _reader.ReadExcerpt(sneaky, Roots, null);

        Assert.False(excerpt.Succeeded);
        Assert.DoesNotContain(excerpt.Lines, l => l.Contains("SECRET", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadExcerpt_BinaryFile_IsNotRead()
    {
        RepoFileExcerpt excerpt = _reader.ReadExcerpt(Path.Combine(_repo, "logo.bin"), Roots, null);

        Assert.False(excerpt.Succeeded);
        Assert.Contains("Binary", excerpt.Problem);
    }

    [Fact]
    public void ReadExcerpt_DoesNotLockOrModifyTheFile()
    {
        string file = Path.Combine(_repo, "src", "Shop", "Orders", "OrderService.cs");
        DateTime before = File.GetLastWriteTimeUtc(file);
        string content = File.ReadAllText(file);

        using (var writer = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            RepoFileExcerpt excerpt = _reader.ReadExcerpt(file, Roots, 1);
            Assert.True(excerpt.Succeeded, excerpt.Problem);
        }

        Assert.Equal(before, File.GetLastWriteTimeUtc(file));
        Assert.Equal(content, File.ReadAllText(file));
    }

    [Fact]
    public void SymbolicLinkPointingOutside_IsRefused()
    {
        string link = Path.Combine(_repo, "src", "leak");
        try
        {
            Directory.CreateSymbolicLink(link, _outside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Creating symbolic links needs Developer Mode or admin on Windows; nothing to verify without one.
            return;
        }

        RepoPathResolution resolved = _reader.Resolve("src/leak/secret.txt", Roots);
        RepoFileExcerpt excerpt = _reader.ReadExcerpt(Path.Combine(link, "secret.txt"), Roots, null);

        Assert.False(resolved.Found);
        Assert.False(excerpt.Succeeded);
        Assert.Contains("link", excerpt.Problem, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void IsInside_DoesNotConfuseSiblingPrefixes()
    {
        Assert.True(LinkedFolderFileReader.IsInside(@"C:\repo\src\a.cs", @"C:\repo"));
        Assert.False(LinkedFolderFileReader.IsInside(@"C:\repo-other\a.cs", @"C:\repo"));
    }
}
