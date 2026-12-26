using System.Runtime.InteropServices;

namespace Maswadda.App.AppWindows;

/// <summary>
/// Gives a window a taskbar button of its own: its identity, and how Windows starts it again when the user pins it.
/// </summary>
public static class TaskbarIdentity
{
    private static readonly Guid AppUserModel = new("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
    private static readonly PropertyKey RelaunchCommand = new(AppUserModel, 2);
    private static readonly PropertyKey RelaunchIcon = new(AppUserModel, 3);
    private static readonly PropertyKey RelaunchName = new(AppUserModel, 4);
    private static readonly PropertyKey Id = new(AppUserModel, 5);

    public static string IdOf(AppTarget target) => $"Maswadda.{target.Kind}.{target.Id:N}";

    internal static void SetId(IPropertyStore store, AppTarget target)
    {
        Set(store, Id, IdOf(target));
        store.Commit();
    }

    /// <summary>The id alone, or with all that a pinned button needs. False when Windows does not take it.</summary>
    public static bool Apply(IntPtr window, AppTarget target, string? program = null, string? name = null, string? icon = null)
    {
        Guid kind = typeof(IPropertyStore).GUID;
        if (window == IntPtr.Zero || SHGetPropertyStoreForWindow(window, ref kind, out IPropertyStore? store) != 0 || store is null)
        {
            return false;
        }

        try
        {
            if (program is not null && name is not null)
            {
                Set(store, RelaunchCommand, $"\"{program}\" {AppTarget.Argument} {target}");
                Set(store, RelaunchName, name);
                if (icon is not null)
                {
                    Set(store, RelaunchIcon, icon + ",0");
                }
            }

            Set(store, Id, IdOf(target));
            return true;
        }
        catch (COMException)
        {
            return false;
        }
        finally
        {
            _ = Marshal.FinalReleaseComObject(store);
        }
    }

    /// <summary>Windows asks for this before the window is gone.</summary>
    public static void Clear(IntPtr window)
    {
        Guid kind = typeof(IPropertyStore).GUID;
        if (window == IntPtr.Zero || SHGetPropertyStoreForWindow(window, ref kind, out IPropertyStore? store) != 0 || store is null)
        {
            return;
        }

        foreach (PropertyKey key in new[] { RelaunchCommand, RelaunchIcon, RelaunchName, Id })
        {
            PropertyKey one = key;
            var empty = default(PropVariant);
            _ = store.SetValue(ref one, ref empty);
        }

        _ = Marshal.FinalReleaseComObject(store);
    }

    public static string? IdOf(IntPtr window)
    {
        Guid kind = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref kind, out IPropertyStore? store) != 0 || store is null)
        {
            return null;
        }

        PropertyKey key = Id;
        store.GetValue(ref key, out PropVariant value);
        string? id = null;
        if (value.Type == PropVariant.Text)
        {
            id = Marshal.PtrToStringUni(value.Pointer);
            Marshal.FreeCoTaskMem(value.Pointer);
        }

        _ = Marshal.FinalReleaseComObject(store);
        return id;
    }

    private static void Set(IPropertyStore store, PropertyKey key, string text)
    {
        var value = new PropVariant { Type = PropVariant.Text, Pointer = Marshal.StringToCoTaskMemUni(text) };
        try
        {
            Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value));
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Pointer);
        }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(IntPtr window, ref Guid kind, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore? store);
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal struct PropertyKey(Guid format, int id)
{
    public Guid Format = format;
    public int Id = id;
}

[StructLayout(LayoutKind.Sequential)]
internal struct PropVariant
{
    public const ushort Text = 31;

    public ushort Type;
    private readonly ushort _reserved1;
    private readonly ushort _reserved2;
    private readonly ushort _reserved3;
    public IntPtr Pointer;
    private readonly IntPtr _second;
}

[ComImport]
[Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPropertyStore
{
    void GetCount(out uint count);

    void GetAt(uint index, out PropertyKey key);

    void GetValue(ref PropertyKey key, out PropVariant value);

    [PreserveSig]
    int SetValue(ref PropertyKey key, ref PropVariant value);

    void Commit();
}
