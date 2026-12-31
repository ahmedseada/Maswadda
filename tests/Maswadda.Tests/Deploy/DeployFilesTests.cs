using Maswadda.Application.Deploy;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Infrastructure.Deploy;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Deploy;

public sealed class DeployFilesTests : IDisposable
{
    private readonly string _data = Directory.CreateTempSubdirectory("MaswaddaDeploy_").FullName;
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
    private readonly Guid _card = Guid.NewGuid();
    private readonly Guid _project = Guid.NewGuid();
    private readonly DeployFiles _files;

    public DeployFilesTests() => _files = new DeployFiles(new MaswaddaStorageOptions { DataDirectory = _data }, _clock);

    public void Dispose() => Directory.Delete(_data, recursive: true);

    [Fact]
    public async Task OnlyTheNewestStays_AndIdsSortByDate_AlsoWhenTheClockGoesBack()
    {
        List<DeployVersion> versions = [await AddAsync(), await AddAsync()];
        _clock.UtcNow -= TimeSpan.FromHours(1);
        versions.Add(await AddAsync());
        _clock.UtcNow += TimeSpan.FromDays(1);
        versions.Add(await AddAsync());
        Assert.Equal(versions.Select(v => v.Id), versions.Select(v => v.Id).Distinct().Order(StringComparer.Ordinal));
        Assert.Equal((2, 3L, "staging"), (versions[0].Files, versions[0].Bytes, versions[0].Environment));
        Assert.Equal([false, false, false, true], versions.Select(v => Directory.Exists(_files.FolderOf(_card, _project, v.Id))));

        // Versions from a time when the card kept more go with the next one.
        Directory.CreateDirectory(_files.FolderOf(_card, _project, versions[1].Id));
        Assert.Equal(2, Directory.GetDirectories(Path.GetDirectoryName(_files.FolderOf(_card, _project, versions[1].Id))!).Length);
        versions.Add(await AddAsync());
        Assert.Equal([_files.FolderOf(_card, _project, versions[^1].Id)], Directory.GetDirectories(Path.GetDirectoryName(_files.FolderOf(_card, _project, versions[1].Id))!));
        await _files.DeleteAsync(_card, _project, versions[^1].Id);
        await _files.DeleteAsync(_card, _project, versions[^1].Id); // gone already
        await _files.DeleteCardAsync(_card);
        Assert.Empty(Directory.GetDirectories(Path.Combine(_data, "Deploy")));
    }

    [Fact]
    public async Task AVersionThatIsBeingRead_GoesOnlyAfterwards()
    {
        DeployVersion first = await AddAsync();
        string folder = _files.FolderOf(_card, _project, first.Id);
        using (IDisposable one = _files.Hold(_card, _project, first.Id))
        {
            IDisposable two = _files.Hold(_card, _project, first.Id);
            _clock.UtcNow += TimeSpan.FromMinutes(1);
            await AddAsync();
            two.Dispose();
            two.Dispose();
            Assert.True(Directory.Exists(folder));
        }

        await Eventually.TrueAsync(() => !Directory.Exists(folder));
        Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(folder)!));
    }

    [Fact]
    public async Task AFailureOrACancel_LeavesNothing_AndNoOtherVersionIsTouched()
    {
        await Assert.ThrowsAsync<DeployException>(() => _files.AddAsync(_card, _project, "", (folder, _) =>
        {
            File.WriteAllText(Path.Combine(folder, "half"), "x");
            throw new DeployException("no");
        }));
        Assert.Empty(Directory.GetDirectories(Path.Combine(_data, "Deploy")));

        DeployVersion first = await AddAsync();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _files.AddAsync(_card, _project, "", async (folder, ct) =>
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "half"), "x", ct);
            await cancel.CancelAsync();
        }, cancel.Token));
        await Assert.ThrowsAsync<DeployException>(() => _files.AddAsync(_card, _project, "", (_, _) => Task.CompletedTask));
        Assert.Equal([_files.FolderOf(_card, _project, first.Id)], Directory.GetDirectories(Path.GetDirectoryName(_files.FolderOf(_card, _project, first.Id))!));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("")]
    [InlineData(@"20261230-100000-000\..\..")]
    public void OnlyAVersion_HasAFolder(string id) => Assert.Throws<ArgumentException>(() => _files.FolderOf(_card, _project, id));

    private Task<DeployVersion> AddAsync() => _files.AddAsync(_card, _project, "staging", async (folder, ct) =>
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "a"), "x", ct);
        Directory.CreateDirectory(Path.Combine(folder, "b"));
        await File.WriteAllTextAsync(Path.Combine(folder, "b", "c"), "yz", ct);
    });
}
