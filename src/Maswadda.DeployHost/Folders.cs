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
    T Run<T>(Func<T> read);
}

/// <summary>The places on the disk: <c>C:\inetpub\Maswadda</c> for what is installed, <c>C:\ProgramData\Maswadda\Deploy</c> for the list of it.</summary>
internal sealed record DeployPlaces(string Installed, string List)
{
    public static DeployPlaces OfThisComputer() => new(
        Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "inetpub", "Maswadda"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Maswadda", "Deploy"));
}

internal static class VersionCopy
{
    /// <summary>The longest path that IIS and older programs can open.</summary>
    private const int LongestPath = 259;

    public static async Task RunAsync(string from, string to, IAsCaller caller, Action<string> step, CancellationToken ct)
    {
        List<(string Relative, bool IsFolder, long Bytes)> all;
        try
        {
            all = caller.Run(() => List(from, ct));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException("The files of this version cannot be read.", ex);
        }

        if (!all.Any(e => !e.IsFolder))
        {
            throw new DeployException("This version has no files. Publish it again.");
        }

        if (all.MaxBy(e => e.Relative.Length).Relative is { } longest && to.Length + 1 + longest.Length > LongestPath)
        {
            throw new DeployException($"The path of this file is too long for IIS: {longest}");
        }

        long total = Math.Max(1, all.Sum(e => e.Bytes)), done = 0;
        int said = 0;
        foreach ((string relative, bool isFolder, long bytes) in all)
        {
            ct.ThrowIfCancellationRequested();
            string target = Path.Combine(to, relative);
            if (isFolder)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            await using (FileStream source = caller.Run(() => new FileStream(Path.Combine(from, relative), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan)))
            await using (var copy = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await source.CopyToAsync(copy, ct).ConfigureAwait(false);
            }

            done += bytes;
            if (done * 10 / total > said)
            {
                said = (int)(done * 10 / total);
                step($"Copying the files, {said * 10}%");
            }
        }
    }

    /// <summary>Folders before what is in them.</summary>
    private static List<(string, bool, long)> List(string from, CancellationToken ct)
    {
        List<(string, bool, long)> all = [];
        var root = new DirectoryInfo(from);
        if (!root.Exists)
        {
            throw new DeployException("The files of this version are not there any more. Publish it again.");
        }

        Add(root);
        return all;

        void Add(DirectoryInfo folder)
        {
            ct.ThrowIfCancellationRequested();
            foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
                {
                    throw new DeployException($"“{entry.Name}” is a link to another place. A version may hold only files of its own.");
                }

                string relative = Path.GetRelativePath(from, entry.FullName);
                all.Add((relative, entry is DirectoryInfo, (entry as FileInfo)?.Length ?? 0));
                if (entry is DirectoryInfo inner)
                {
                    Add(inner);
                }
            }
        }
    }
}
