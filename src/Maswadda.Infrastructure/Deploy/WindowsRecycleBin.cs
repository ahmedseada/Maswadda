using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// Windows deletes for good where it has no Recycle Bin, such as on network drives. It says so just before it does, and is stopped then.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsRecycleBin : IRecycleBin
{
    // Tests put nothing into the user's bin: with this it stops every time.
    internal bool StopsAlways { get; init; }

    /// <summary>What Windows was about to delete, and whether into the bin.</summary>
    internal (string Path, bool IsForBin)? Asked { get; private set; }

    public void Put(string folder)
    {
        ArgumentNullException.ThrowIfNull(folder);
        Exception? failed = null;
        var thread = new Thread(() => // the shell wants an apartment of its own
        {
            try
            {
                Delete(folder);
            }
            catch (Exception ex)
            {
                failed = ex;
            }
        })
        { IsBackground = true, Name = "Recycle Bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null)
        {
            throw failed as DeployException ?? new DeployException($"{folder} could not be put into the Recycle Bin: {failed.Message}", failed);
        }
    }

    private void Delete(string folder)
    {
        Guid kind = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(folder, 0, ref kind, out IShellItem item));
        var work = (IFileOperation)new FileOperation();
        var watch = new Watch(StopsAlways);
        try
        {
            Marshal.ThrowExceptionForHR(work.SetOperationFlags(Silent | NoConfirmation | NoErrorWindow | WarnsBeforeDestroying | AllowUndo | RecycleOnDelete | EndsAtFirstError));
            Marshal.ThrowExceptionForHR(work.DeleteItem(item, watch));
            int result = work.PerformOperations();
            Asked = watch.Asked;
            if (watch.Asked is { IsForBin: false })
            {
                throw new DeployException($"Windows has no Recycle Bin for {folder}, so it stays. Delete it yourself when you don't need it.");
            }

            if (result < 0 || watch.Result < 0 || work.GetAnyOperationsAborted(out bool isStopped) < 0 || isStopped || Directory.Exists(folder))
            {
                int code = result < 0 ? result : watch.Result;
                throw new DeployException($"{folder} could not be put into the Recycle Bin. {(code < 0 && Marshal.GetExceptionForHR(code) is { } why ? why.Message : "Another program may use it.")}");
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(work);
            Marshal.FinalReleaseComObject(item);
        }
    }

    private const int Stop = unchecked((int)0x80004004); // E_ABORT
    private const uint ForBin = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
    private const uint Silent = 0x4, NoConfirmation = 0x10, AllowUndo = 0x40, NoErrorWindow = 0x400, WarnsBeforeDestroying = 0x4000, RecycleOnDelete = 0x8_0000, EndsAtFirstError = 0x10_0000;

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid kind, out IShellItem item);

    private sealed class Watch(bool stopsAlways) : IFileOperationProgressSink
    {
        public (string Path, bool IsForBin)? Asked { get; private set; }

        public int Result { get; private set; }

        public int PreDeleteItem(uint flags, IShellItem item)
        {
            bool isForBin = (flags & ForBin) != 0;
            Asked = (item.GetDisplayName(FilePath, out string path) < 0 ? string.Empty : path, isForBin);
            return isForBin && !stopsAlways ? 0 : Stop;
        }

        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? made)
        {
            Result = result;
            return 0;
        }

        public int StartOperations() => 0;

        public int FinishOperations(int result) => 0;

        public int PreRenameItem(uint flags, IShellItem item, string? name) => 0;

        public int PostRenameItem(uint flags, IShellItem item, string? name, int result, IShellItem? made) => 0;

        public int PreMoveItem(uint flags, IShellItem item, IShellItem to, string? name) => 0;

        public int PostMoveItem(uint flags, IShellItem item, IShellItem to, string? name, int result, IShellItem? made) => 0;

        public int PreCopyItem(uint flags, IShellItem item, IShellItem to, string? name) => 0;

        public int PostCopyItem(uint flags, IShellItem item, IShellItem to, string? name, int result, IShellItem? made) => 0;

        public int PreNewItem(uint flags, IShellItem to, string? name) => 0;

        public int PostNewItem(uint flags, IShellItem to, string? name, string? template, uint attributes, int result, IShellItem? made) => 0;

        public int UpdateProgress(uint total, uint done) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }

    private const uint FilePath = 0x8005_8000; // SIGDN_FILESYSPATH

    [ComImport, Guid("3AD05575-8857-4850-9277-11B85BDB8E09")]
    private class FileOperation;

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(nint context, ref Guid handler, ref Guid kind, out nint made);

        [PreserveSig]
        int GetParent(out IShellItem parent);

        [PreserveSig]
        int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string name);
    }

    // The order of the methods is that of Windows; those that are not called have no parameters here.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();

        void Unadvise();

        [PreserveSig]
        int SetOperationFlags(uint flags);

        void SetProgressMessage();

        void SetProgressDialog();

        void SetProperties();

        void SetOwnerWindow();

        void ApplyPropertiesToItem();

        void ApplyPropertiesToItems();

        void RenameItem();

        void RenameItems();

        void MoveItem();

        void MoveItems();

        void CopyItem();

        void CopyItems();

        [PreserveSig]
        int DeleteItem(IShellItem item, IFileOperationProgressSink watch);

        void DeleteItems();

        void NewItem();

        [PreserveSig]
        int PerformOperations();

        [PreserveSig]
        int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool isStopped);
    }

    [ComImport, Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        [PreserveSig]
        int StartOperations();

        [PreserveSig]
        int FinishOperations(int result);

        [PreserveSig]
        int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? name);

        [PreserveSig]
        int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? made);

        [PreserveSig]
        int PreMoveItem(uint flags, IShellItem item, IShellItem to, [MarshalAs(UnmanagedType.LPWStr)] string? name);

        [PreserveSig]
        int PostMoveItem(uint flags, IShellItem item, IShellItem to, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? made);

        [PreserveSig]
        int PreCopyItem(uint flags, IShellItem item, IShellItem to, [MarshalAs(UnmanagedType.LPWStr)] string? name);

        [PreserveSig]
        int PostCopyItem(uint flags, IShellItem item, IShellItem to, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? made);

        [PreserveSig]
        int PreDeleteItem(uint flags, IShellItem item);

        [PreserveSig]
        int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? made);

        [PreserveSig]
        int PreNewItem(uint flags, IShellItem to, [MarshalAs(UnmanagedType.LPWStr)] string? name);

        [PreserveSig]
        int PostNewItem(uint flags, IShellItem to, [MarshalAs(UnmanagedType.LPWStr)] string? name, [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? made);

        [PreserveSig]
        int UpdateProgress(uint total, uint done);

        [PreserveSig]
        int ResetTimer();

        [PreserveSig]
        int PauseTimer();

        [PreserveSig]
        int ResumeTimer();
    }
}
