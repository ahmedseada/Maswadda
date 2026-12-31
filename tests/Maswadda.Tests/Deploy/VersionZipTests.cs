using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Maswadda.Application.Deploy;
using Maswadda.DeployHost;
using Xunit;

namespace Maswadda.Tests.Deploy;

/// <summary>Published files as one zip file, and what the helper does with it over an IIS in memory.</summary>
public sealed class VersionZipTests : IDisposable
{
    private static readonly DeployTarget Target = new("Shop", "/", 8080, "", "P");

    private readonly IisWorkbench _b = new();
    private readonly Guid _id = Guid.NewGuid();
    private string? _link;

    private InstalledProject Installed => _b.Work.Installed().Single(p => p.ProjectId == _id);

    private string Project => Path.GetDirectoryName(_b.LiveFolder("Shop", "/"))!;

    public void Dispose()
    {
        if (_link is not null)
        {
            Directory.Delete(_link);
        }

        _b.Dispose();
    }

    /// <summary>Files of every kind that a publish can have.</summary>
    internal static void Fill(string folder)
    {
        var random = new Random(5);
        byte[] big = new byte[(3 * 1024 * 1024) + 17], exact = new byte[1024 * 1024];
        random.NextBytes(big);
        random.NextBytes(exact);
        Write("assets/big.wasm", big);
        Write("assets/exact.js", exact);
        Write("assets/empty.css", []);
        Write("assets/صورة é.png", exact[..900]);
        Write("assets/deep/er/a.js", Encoding.UTF8.GetBytes("let a = 1;"));
        Write(".well-known/x", [1]);
        Directory.CreateDirectory(Path.Combine(folder, "logs-to-come", "inner"));
        for (int i = 0; i < 300; i++)
        {
            Write($"assets/chunks/{i}.js", Encoding.UTF8.GetBytes($"export const n = {i};"));
        }

        File.SetLastWriteTimeUtc(Path.Combine(folder, "assets", "exact.js"), new DateTime(1970, 1, 2, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(Path.Combine(folder, "assets", "big.wasm"), new DateTime(2024, 2, 29, 23, 59, 59, DateTimeKind.Utc));
        File.SetAttributes(Path.Combine(folder, "assets", "empty.css"), FileAttributes.Hidden);

        void Write(string name, byte[] content)
        {
            string path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, content);
        }
    }

    /// <summary>Each file and folder with its content.</summary>
    internal static Dictionary<string, string> ContentOf(string folder) => new DirectoryInfo(folder).EnumerateFileSystemInfos("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
        .ToDictionary(e => Path.GetRelativePath(folder, e.FullName), e => e is FileInfo ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(e.FullName))) : "folder");

    [Fact]
    public void PackedAndUnpacked_ItIsTheSame_WithDatesAndEmptyFolders()
    {
        string from = _b.Net("App"), to = Directory.CreateDirectory(Path.Combine(_b.Root, "to")).FullName;
        Fill(from);
        long said = 0;
        Dictionary<string, int> seen = [];
        PackResult made = VersionZip.Pack(from, Path.Combine(_b.Root, "a.zip"), (path, content) => seen.Add(path, content.Length), bytes => said += bytes);
        FileInfo[] files = [.. new DirectoryInfo(from).EnumerateFiles("*", SearchOption.AllDirectories)];
        Assert.Equal((files.Length, files.Sum(f => f.Length), files.Sum(f => f.Length), files.Length), (made.Files, made.Bytes, said, seen.Count));
        Assert.Equal((0, 1024 * 1024, 900), (seen[@"assets\big.wasm"], seen[@"assets\exact.js"], seen[@"assets\صورة é.png"]));

        using VersionZip zip = VersionZip.Open(File.OpenRead(Path.Combine(_b.Root, "a.zip")), new DeployVersion("v", default, "", made.Bytes, made.Files, made.Packed));
        said = 0;
        zip.Unpack(to, made.Packed.Hash, bytes => said += bytes);
        Assert.Equal(made.Bytes, said);
        Assert.Equal(ContentOf(from), ContentOf(to));
        Assert.Equal(new DateTime(2024, 2, 29, 23, 59, 58), File.GetLastWriteTimeUtc(Path.Combine(to, "assets", "big.wasm")));
        Assert.Equal(new DateTime(1980, 1, 1), File.GetLastWriteTimeUtc(Path.Combine(to, "assets", "exact.js")));

        // The same files give the same hash, wherever and whenever they are packed.
        Assert.Equal(made.Packed.Hash, VersionZip.Pack(from, Path.Combine(_b.Root, "b.zip")).Packed.Hash);
    }

    [Theory]
    [InlineData("../out.txt")]
    [InlineData("a/../../out.txt")]
    [InlineData("/out.txt")]
    [InlineData("C:/out.txt")]
    [InlineData("C:out.txt")]
    [InlineData("//server/share/out.txt")]
    [InlineData("..\\out.txt")]
    [InlineData("a\\b.txt")]
    [InlineData("a.txt:stream")]
    [InlineData("a//b.txt")]
    [InlineData("./a.txt")]
    [InlineData("a.txt.")]
    [InlineData("a.txt ")]
    [InlineData("NUL")]
    [InlineData("com1.txt")]
    [InlineData("LPT¹.log")]
    [InlineData("CONIN$")]
    [InlineData("a\u0001.txt")]
    [InlineData("a?.txt")]
    [InlineData("folder/")]
    [InlineData("missing/above.txt")]
    [InlineData("web.config", "WEB.CONFIG")]
    [InlineData("web.config", "web.config/", "web.config/x")]
    public async Task ANameThatLeadsElsewhere_IsRefused_BeforeAnythingIsWritten(params string[] names)
    {
        string zip = Crafted(names);
        if (names is ["folder/"])
        {
            using VersionZip fine = VersionZip.Open(File.OpenRead(zip)); // a folder alone is none of them
            Assert.True(Assert.Single(fine.Entries).IsFolder);
        }
        else
        {
            Assert.Throws<DeployException>(() => VersionZip.Open(File.OpenRead(zip)));
        }

        var version = new DeployVersion("v1", new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), "", names.Count(n => !n.EndsWith('/')), names.Count(n => !n.EndsWith('/')), new PackedFiles("00", new FileInfo(zip).Length));
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(new DeployRequest(_id, "Shop", DeployKind.Static, version, zip, Target)));
        Assert.Empty(_b.Work.Installed());
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
        Assert.False(File.Exists(Path.Combine(_b.Root, "out.txt")));
    }

    [Theory]
    [InlineData(0x400)] // a link of Windows
    [InlineData(unchecked((int)0xA1FF0000))] // one of Unix
    public void ALinkInTheZipFile_IsRefused(int attributes) => Assert.Throws<DeployException>(() => VersionZip.Open(File.OpenRead(Crafted(["a.txt"], attributes))));

    [Fact]
    public void ALinkInTheFolder_IsNotPacked()
    {
        string from = _b.Pages(), outside = Directory.CreateDirectory(Path.Combine(_b.Root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "private.txt"), "private");
        _link = Path.Combine(from, "link");
        using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", _link, outside]) { CreateNoWindow = true, RedirectStandardOutput = true })!)
        {
            made.WaitForExit();
        }

        Assert.Contains("“link”", Assert.Throws<DeployException>(() => VersionZip.Pack(from, Path.Combine(_b.Root, "a.zip"))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACancel_StopsPackingAndUnpacking()
    {
        string from = _b.Net("App"), zip = Path.Combine(_b.Root, "a.zip");
        Fill(from);
        using var stop = new CancellationTokenSource();
        Assert.ThrowsAny<OperationCanceledException>(() => VersionZip.Pack(from, zip, packed: _ => stop.Cancel(), ct: stop.Token));
        File.Delete(zip);

        DeployRequest first = Packed(1, out _);
        await _b.DeployAsync(first);
        DeployRequest next = Packed(2, out _);
        string before = _b.Iis.Picture(), live = _b.LiveFolder("Shop", "/");
        using var later = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _b.Work.DeployAsync(next, step =>
        {
            if (step.StartsWith("Unpacking", StringComparison.Ordinal))
            {
                later.Cancel();
            }
        }, later.Token));
        AssertUnchanged(before, live);
        await _b.DeployAsync(next); // and nothing is in the way of the next one
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));
    }

    [Fact]
    public async Task ADeploy_UnpacksIntoIis_AndEverythingAfterwardsIsAsWithAFolder()
    {
        DeployRequest first = Packed(1, out string original);
        List<string> steps = [];
        DeployStatus status = await _b.DeployAsync(first, steps);
        Assert.Equal((DeployState.Running, "v1"), (status.State, status.LiveVersion));
        Assert.Equal(["Unpacking the files, 100%"], steps.Where(s => s.StartsWith("Unpacking", StringComparison.Ordinal)).TakeLast(1));
        Assert.DoesNotContain(steps, s => s.StartsWith("Copying", StringComparison.Ordinal));
        AssertSame(original, _b.LiveFolder("Shop", "/"));
        Assert.DoesNotContain(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories), f => Path.GetFileName(f) == VersionZip.FileName);

        // IIS has files, so what is remembered of the version says nothing of a zip file.
        Assert.Equal(first.Version with { Packed = null }, Assert.Single(Installed.Versions));
        ChangedFiles changed = _b.Work.Changed(_id, CancellationToken.None);
        Assert.Equal((true, 0), (changed.IsKnown, changed.Count));

        // The next one, the same one again, and back.
        await _b.DeployAsync(Packed(2, out string second));
        AssertSame(second, _b.LiveFolder("Shop", "/"));
        await _b.DeployAsync(Packed(2, out second));
        AssertSame(second, _b.LiveFolder("Shop", "/"));
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));
        await _b.Work.SwitchAsync(_id, "v1", CancellationToken.None);
        AssertSame(original, _b.LiveFolder("Shop", "/"));
    }

    public static TheoryData<string> Damages => ["content", "cut", "date", "hash", "size", "bytes", "files", "no zip", "gone"];

    [Theory]
    [MemberData(nameof(Damages))]
    public async Task ADamagedZipFile_ChangesNothing_AndSaysWhy(string damage)
    {
        await _b.DeployAsync(Packed(1, out _));
        await _b.DeployAsync(Packed(2, out _));
        string before = _b.Iis.Picture(), live = _b.LiveFolder("Shop", "/");
        Dictionary<string, string> files = ContentOf(Project);
        DeployRequest next = Packed(3, out _);
        byte[] zip = await File.ReadAllBytesAsync(next.From);
        PackedFiles packed = next.Version.Packed!;
        switch (damage)
        {
            case "content":
                zip[zip.Length / 2] ^= 0x10;
                break;
            case "cut":
                zip = zip[..^2000];
                break;
            case "date": // in the list at the end, the first entry's
                zip[zip.AsSpan().IndexOf("PK\u0001\u0002"u8) + 14] ^= 0x21;
                break;
            case "hash":
                next = next with { Version = next.Version with { Packed = packed with { Hash = new string('0', 64) } } };
                break;
            case "size":
                next = next with { Version = next.Version with { Packed = packed with { Bytes = packed.Bytes + 1 } } };
                break;
            case "bytes":
                next = next with { Version = next.Version with { Bytes = next.Version.Bytes - 1 } };
                break;
            case "files":
                next = next with { Version = next.Version with { Files = next.Version.Files - 1 } };
                break;
            case "no zip":
                Array.Clear(zip);
                break;
        }

        await File.WriteAllBytesAsync(next.From, zip);
        if (damage == "gone")
        {
            File.Delete(next.From);
        }

        DeployException why = await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(next));
        Assert.Contains(damage == "gone" ? "cannot be read" : "damaged", why.Message, StringComparison.Ordinal);
        AssertUnchanged(before, live);
        Assert.Equal(files, ContentOf(Project));
        Assert.Equal(("v2", "v1"), (Installed.LiveVersion, Installed.Backup));
    }

    /// <summary>A zip file can say that a file is small and then not end.</summary>
    [Fact]
    public async Task AFileLongerThanItSays_IsNotUnpacked()
    {
        string from = _b.Pages(), zip = Path.Combine(_b.Root, "long.zip");
        await File.WriteAllBytesAsync(Path.Combine(from, "zeros.txt"), new byte[40 * 1024 * 1024]);
        PackResult made = VersionZip.Pack(from, zip);
        byte[] bytes = await File.ReadAllBytesAsync(zip);
        for (int at = 0; (at = IndexOf(bytes, BitConverter.GetBytes(40 * 1024 * 1024), at)) >= 0; at++)
        {
            BitConverter.GetBytes(1000).CopyTo(bytes, at);
        }

        await File.WriteAllBytesAsync(zip, bytes);
        var version = new DeployVersion("v1", default, "", made.Bytes - (40 * 1024 * 1024) + 1000, made.Files, made.Packed);
        string to = Directory.CreateDirectory(Path.Combine(_b.Root, "to")).FullName;
        using VersionZip opened = VersionZip.Open(File.OpenRead(zip), version);
        Assert.ThrowsAny<Exception>(() => opened.Unpack(to, made.Packed.Hash));
        Assert.True(new DirectoryInfo(to).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) <= version.Bytes);
    }

    [Fact]
    public async Task TooLittleSpace_IsSaidBeforeAnythingIsUnpacked()
    {
        DeployRequest request = Packed(1, out _);
        _b.FreeSpace = 1024 * 1024;
        await Assert.ThrowsAsync<DeployException>(() => _b.DeployAsync(request));
        Assert.Empty(_b.Work.Installed());
        Assert.Empty(Directory.EnumerateFiles(_b.Places.Installed, "*", SearchOption.AllDirectories));
    }

    /// <summary>The card and the helper write it only when it is packed, so older ones can read all other cards.</summary>
    [Fact]
    public void AVersionThatIsNotPacked_IsWrittenAsBefore()
    {
        var version = new DeployVersion("v", DateTimeOffset.UnixEpoch, "Release", 5, 1);
        Assert.Equal("""{"Id":"v","PublishedAt":"1970-01-01T00:00:00+00:00","Environment":"Release","Bytes":5,"Files":1}""", JsonSerializer.Serialize(version));
        DeployVersion packed = version with { Packed = new PackedFiles("AB", 3) };
        Assert.Equal(packed, JsonSerializer.Deserialize<DeployVersion>(JsonSerializer.Serialize(packed)));
        Assert.Equal((5, 3, "x", @"x\files.zip"), (version.StoredBytes, packed.StoredBytes, version.FilesIn("x"), packed.FilesIn("x")));
    }

    private static int IndexOf(byte[] all, byte[] part, int from) => all.AsSpan(from).IndexOf(part) is >= 0 and var at ? from + at : -1;

    private DeployRequest Packed(int number, out string original)
    {
        original = _b.Net("App");
        Fill(original);
        File.WriteAllText(Path.Combine(original, "number.txt"), $"{number}");
        string zip = Path.Combine(Directory.CreateDirectory(Path.Combine(_b.Root, "Cards", Guid.NewGuid().ToString("N"))).FullName, VersionZip.FileName);
        PackResult made = VersionZip.Pack(original, zip);
        return new DeployRequest(_id, "Shop", DeployKind.AspNetCore, new DeployVersion($"v{number}", new DateTimeOffset(2026, 12, number, 0, 0, 0, TimeSpan.Zero), "Release", made.Bytes, made.Files, made.Packed), zip, Target);
    }

    /// <summary>The helper writes its own web.config.</summary>
    internal static void AssertSame(string original, string live)
    {
        Dictionary<string, string> expected = ContentOf(original), there = ContentOf(live);
        expected.Remove("web.config");
        there.Remove("web.config");
        Assert.Equal(expected, there);
    }

    private void AssertUnchanged(string before, string live)
    {
        Assert.Equal(before, _b.Iis.Picture());
        Assert.Equal(live, _b.LiveFolder("Shop", "/"));
        Assert.True(File.Exists(Path.Combine(live, "App.dll")));
    }

    private string Crafted(string[] names, int attributes = 0)
    {
        string path = Path.Combine(_b.Root, Guid.NewGuid().ToString("N") + ".zip");
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (string name in names)
        {
            ZipArchiveEntry entry = zip.CreateEntry(name);
            entry.ExternalAttributes = attributes;
            if (!name.EndsWith('/'))
            {
                using Stream to = entry.Open();
                to.WriteByte(1);
            }
        }

        return path;
    }
}
