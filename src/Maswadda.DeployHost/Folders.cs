using System.Security.AccessControl;
using System.Security.Principal;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <summary>Who may do what in the folders of the helper.</summary>
internal interface IRights
{
    /// <summary>Makes the folder when it is missing. It belongs to administrators, and only they can change it.</summary>
    /// <param name="everyoneReads">All users of the computer may read it too; it holds no secrets.</param>
    /// <returns>False when it was there and belonged to somebody else, so what is in it cannot be trusted.</returns>
    bool Secure(string folder, bool everyoneReads);

    /// <summary>Exactly these may read the version, besides administrators.</summary>
    void LetRead(string folder, IReadOnlyCollection<SecurityIdentifier> readers);

    void LetReadFile(string file, IReadOnlyCollection<SecurityIdentifier> readers);

    /// <summary>These may read it too; nobody loses anything.</summary>
    void LetReadToo(string folder, IReadOnlyCollection<SecurityIdentifier> readers);

    /// <summary>Who may do what in a copy is as it is in the original. Administrators may always do everything.</summary>
    /// <param name="isRoot">It takes nothing from the folder above it, and gets what the original has from there.</param>
    void LetAsThere(string original, string copy, bool isRoot);

    /// <summary>Exactly these may write files here, besides administrators. They can make no folders, and so no links to elsewhere.</summary>
    void LetLog(string folder, IReadOnlyCollection<SecurityIdentifier> writers);
}

internal sealed class WindowsRights : IRights
{
    private const InheritanceFlags All = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;

    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Installer = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    /// <summary>IIS' group of all accounts that its pools run as.</summary>
    private static readonly SecurityIdentifier IisUsers = new("S-1-5-32-568");

    public bool Secure(string folder, bool everyoneReads)
    {
        var info = new DirectoryInfo(folder);
        bool trusted = true;
        DirectorySecurity rules = Own();
        if (everyoneReads)
        {
            rules.AddAccessRule(new FileSystemAccessRule(Users, FileSystemRights.ReadAndExecute, All, PropagationFlags.None, AccessControlType.Allow));
        }
        else
        {
            // Only the folder itself: a pool passes through it, and sees nothing of the others.
            rules.AddAccessRule(new FileSystemAccessRule(IisUsers, FileSystemRights.ReadAndExecute, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
        }

        rules.SetOwner(Admins);
        if (info.Exists)
        {
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new DeployException($"{folder} is a link to another folder. Remove it first.");
            }

            var owner = (SecurityIdentifier?)info.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            trusted = owner == Admins || owner == System || owner == Installer;
            info.SetAccessControl(rules);
        }
        else
        {
            info.Create(rules);
        }

        return trusted;
    }

    public void LetRead(string folder, IReadOnlyCollection<SecurityIdentifier> readers) => new DirectoryInfo(folder).SetAccessControl(ForVersion(readers));

    public void LetReadFile(string file, IReadOnlyCollection<SecurityIdentifier> readers)
    {
        var rules = new FileSecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rules.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, AccessControlType.Allow));
        rules.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, AccessControlType.Allow));
        foreach (SecurityIdentifier reader in readers)
        {
            rules.AddAccessRule(new FileSystemAccessRule(reader, FileSystemRights.ReadAndExecute, AccessControlType.Allow));
        }

        new FileInfo(file).SetAccessControl(rules);
    }

    public void LetReadToo(string folder, IReadOnlyCollection<SecurityIdentifier> readers)
    {
        var info = new DirectoryInfo(folder);
        DirectorySecurity rules = info.GetAccessControl(AccessControlSections.Access);
        foreach (SecurityIdentifier reader in readers)
        {
            rules.AddAccessRule(new FileSystemAccessRule(reader, FileSystemRights.ReadAndExecute, All, PropagationFlags.None, AccessControlType.Allow));
        }

        info.SetAccessControl(rules);
    }

    public void LetAsThere(string original, string copy, bool isRoot)
    {
        bool isFolder = Directory.Exists(original);
        FileSystemSecurity there = isFolder ? new DirectoryInfo(original).GetAccessControl(AccessControlSections.Access) : new FileInfo(original).GetAccessControl(AccessControlSections.Access);
        FileSystemAccessRule[] given = [.. there.GetAccessRules(includeExplicit: true, includeInherited: isRoot, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()];
        if (!isRoot && given.Length == 0 && !there.AreAccessRulesProtected)
        {
            return; // it has everything from the folder above, as in most cases
        }

        bool isAlone = isRoot || there.AreAccessRulesProtected;
        InheritanceFlags flags = isFolder ? All : InheritanceFlags.None;
        FileSystemSecurity rules = isFolder ? new DirectorySecurity() : new FileSecurity();
        rules.SetAccessRuleProtection(isAlone, preserveInheritance: false);
        rules.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        rules.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, flags, PropagationFlags.None, AccessControlType.Allow));
        foreach (FileSystemAccessRule rule in given.Where(r => !(r.IdentityReference == Admins || r.IdentityReference == System)))
        {
            rules.AddAccessRule(rule);
        }

        if (isFolder)
        {
            new DirectoryInfo(copy).SetAccessControl((DirectorySecurity)rules);
        }
        else
        {
            new FileInfo(copy).SetAccessControl((FileSecurity)rules);
        }
    }

    public void LetLog(string folder, IReadOnlyCollection<SecurityIdentifier> writers) => new DirectoryInfo(folder).SetAccessControl(ForLogs(writers));

    internal static DirectorySecurity ForVersion(IReadOnlyCollection<SecurityIdentifier> readers)
    {
        DirectorySecurity rules = Own();
        foreach (SecurityIdentifier reader in readers)
        {
            rules.AddAccessRule(new FileSystemAccessRule(reader, FileSystemRights.ReadAndExecute, All, PropagationFlags.None, AccessControlType.Allow));
        }

        return rules;
    }

    internal static DirectorySecurity ForLogs(IReadOnlyCollection<SecurityIdentifier> writers)
    {
        DirectorySecurity rules = Own();
        foreach (SecurityIdentifier writer in writers)
        {
            rules.AddAccessRule(new FileSystemAccessRule(writer, FileSystemRights.ReadAndExecute | FileSystemRights.CreateFiles, InheritanceFlags.None, PropagationFlags.None, AccessControlType.Allow));
            rules.AddAccessRule(new FileSystemAccessRule(writer, FileSystemRights.Modify, InheritanceFlags.ObjectInherit, PropagationFlags.InheritOnly, AccessControlType.Allow));
        }

        return rules;
    }

    private static DirectorySecurity Own()
    {
        var rules = new DirectorySecurity();
        rules.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rules.AddAccessRule(new FileSystemAccessRule(Admins, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
        rules.AddAccessRule(new FileSystemAccessRule(System, FileSystemRights.FullControl, All, PropagationFlags.None, AccessControlType.Allow));
        return rules;
    }
}

/// <summary>Reads the files to install with the rights of the user who asked, not with those of the helper.</summary>
internal interface IAsCaller
{
    SecurityIdentifier User { get; }

    T Run<T>(Func<T> read);
}

/// <summary>The places on the disk: <c>C:\inetpub\Maswadda</c> for what is installed, <c>C:\ProgramData\Maswadda\Deploy</c> for the list of it.</summary>
internal sealed record DeployPlaces(string Installed, string List)
{
    public static DeployPlaces OfThisComputer() => new(
        Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "inetpub", "Maswadda"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Maswadda", "Deploy"));
}

/// <param name="Relative">Folders are before what is in them.</param>
internal readonly record struct CopyEntry(string Relative, bool IsFolder, long Bytes, DateTime Written);

/// <summary>What is to be copied, read once.</summary>
internal sealed class CopyList(string from, IReadOnlyList<CopyEntry> entries, int links = 0)
{
    /// <summary>The longest path that IIS and older programs can open.</summary>
    private const int LongestPath = 259;

    public IReadOnlyList<CopyEntry> Entries => entries;

    public int Files { get; } = entries.Count(e => !e.IsFolder);

    public long Bytes { get; } = entries.Sum(e => e.Bytes);

    /// <summary>Links to other places that were left out.</summary>
    public int Links => links;

    /// <summary>The newest date of a file, which is the date of the whole.</summary>
    public DateTime Newest { get; } = entries.Where(e => !e.IsFolder).Select(e => e.Written).DefaultIfEmpty().Max();

    /// <param name="without">Folders to leave out, with everything in them; null when all belongs to it and a link is an error.</param>
    public static CopyList Of(string from, IReadOnlyCollection<string>? without, CancellationToken ct)
    {
        var root = new DirectoryInfo(from);
        if (!root.Exists)
        {
            throw new DeployException("The files of this version are not there any more. Publish it again.");
        }

        List<CopyEntry> all = [];
        int links = 0;
        Add(root);
        return new CopyList(from, all, links);

        void Add(DirectoryInfo folder)
        {
            ct.ThrowIfCancellationRequested();
            foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
                {
                    if (without is null)
                    {
                        throw new DeployException($"“{entry.Name}” is a link to another place. A version may hold only files of its own.");
                    }

                    links++;
                    continue;
                }

                if (entry is DirectoryInfo && without?.Any(w => Names.Same(w, entry.FullName)) == true)
                {
                    continue;
                }

                all.Add(new CopyEntry(Path.GetRelativePath(from, entry.FullName), entry is DirectoryInfo, (entry as FileInfo)?.Length ?? 0, entry.LastWriteTimeUtc));
                if (entry is DirectoryInfo inner)
                {
                    Add(inner);
                }
            }
        }
    }

    /// <summary>The first path that is too long in this folder; null when IIS can open all.</summary>
    public string? TooLongIn(string to) => entries.Count > 0 && entries.MaxBy(e => e.Relative.Length).Relative is { } longest && to.Length + 1 + longest.Length > LongestPath ? longest : null;

    /// <param name="open">Opens a file of the source; null when it is not there any more and may be left out.</param>
    /// <param name="what">"Copying the files"</param>
    /// <param name="keepsDates">Each file keeps the date it has.</param>
    public async Task CopyAsync(string to, Func<string, FileStream?> open, string what, bool keepsDates, Action<string> step, CancellationToken ct)
    {
        long total = Math.Max(1, Bytes), done = 0;
        int said = 0;
        foreach (CopyEntry entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            string target = Path.Combine(to, entry.Relative);
            if (entry.IsFolder)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            FileStream? source = open(Path.Combine(from, entry.Relative));
            if (source is null)
            {
                continue;
            }

            await using (source)
            await using (var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await source.CopyToAsync(copy, ct).ConfigureAwait(false);
            }

            if (keepsDates)
            {
                File.SetLastWriteTimeUtc(target, entry.Written);
            }

            done += entry.Bytes;
            if (Math.Min(done, total) * 10 / total > said)
            {
                said = (int)(Math.Min(done, total) * 10 / total);
                step($"{what}, {said * 10}%");
            }
        }
    }
}

/// <summary>The published files, a folder or a zip file, as the user who asked can read them.</summary>
internal sealed class VersionCopy : IDisposable
{
    private readonly VersionZip? _zip;
    private readonly string _hash;
    private readonly IAsCaller _caller;

    private VersionCopy(CopyList files, VersionZip? zip, string hash, IAsCaller caller) => (Files, _zip, _hash, _caller) = (files, zip, hash, caller);

    public CopyList Files { get; }

    /// <summary>Looks at all names and sizes. Nothing is written yet.</summary>
    /// <param name="from">See <see cref="DeployVersion.FilesIn"/>. Nobody can change a zip file until this is disposed.</param>
    public static VersionCopy Read(DeployVersion version, string from, string to, IAsCaller caller, CancellationToken ct)
    {
        VersionZip? zip = null;
        try
        {
            CopyList all;
            if (version.Packed is not null)
            {
                zip = VersionZip.Open(caller.Run(() => new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read)), version);
                all = new CopyList(from, [.. zip.Entries.Select(e => new CopyEntry(e.Path, e.IsFolder, e.Bytes, e.Written))]);
            }
            else
            {
                all = caller.Run(() => CopyList.Of(from, without: null, ct));
            }

            if (all.Files == 0)
            {
                throw new DeployException("This version has no files. Publish it again.");
            }

            return all.TooLongIn(to) is { } longest ? throw new DeployException($"The path of this file is too long for IIS: {longest}") : new VersionCopy(all, zip, version.Packed?.Hash ?? string.Empty, caller);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            zip?.Dispose();
            throw new DeployException("The files of this version cannot be read.", ex);
        }
        catch
        {
            zip?.Dispose();
            throw;
        }
    }

    /// <summary>Puts them into the folder. When this throws, what is there must not be used.</summary>
    public Task RunAsync(string to, Action<string> step, CancellationToken ct)
    {
        if (_zip is null)
        {
            return Files.CopyAsync(to, file => _caller.Run(() => new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan)), "Copying the files", keepsDates: false, step, ct);
        }

        long total = Math.Max(1, Files.Bytes), done = 0;
        int said = 0;
        return Task.Run(() => _zip.Unpack(to, _hash, bytes =>
        {
            done += bytes;
            if (done * 10 / total > said)
            {
                said = (int)(done * 10 / total);
                step($"Unpacking the files, {said * 10}%");
            }
        }, ct), ct);
    }

    public void Dispose() => _zip?.Dispose();
}
