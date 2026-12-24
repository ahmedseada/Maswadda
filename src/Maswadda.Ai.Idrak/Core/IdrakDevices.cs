using Idrak.Abstraction;
using Idrak.Abstraction.Devices;
using Idrak.Gpu;

namespace Maswadda.Ai.Idrak;

/// <summary>The device kinds Maswadda hands to Idrak (all it has), and Idrak's own pick as the default device.</summary>
public static class IdrakDevices
{
    private static IDisposable? s_default;

    public static IReadOnlyList<IDeviceKind> Kinds => BuiltInDevices.All.Kinds;

    /// <summary>The device <paramref name="name"/> names ("cuda:0", "cpu"); Idrak's refusal when there is none.</summary>
    public static Device Named(string name)
    {
        (string kind, int ordinal) = DeviceName.Split(name);
        return Kinds.FirstOrDefault(k => k.Name.Equals(kind, StringComparison.OrdinalIgnoreCase)) is { } found && ordinal >= 0 && ordinal < found.Devices.Count
            ? found.Devices[ordinal]
            : throw new InvalidOperationException(DeviceName.Unknown(name, Kinds));
    }

    /// <summary>
    /// Makes <see cref="Device.Default"/> the device Idrak measured to be the fastest (<see cref="DeviceProof.Fastest"/>),
    /// picked when something first reads it.
    /// </summary>
    public static void UseFastestByDefault()
    {
        if (s_default is null && !Device.DefaultSet)
        {
            s_default = Device.PickDefaultWhenRead(() =>
            {
                MeasureNew();
                return DeviceProof.Fastest(Kinds, out _);
            });
        }
    }

    // Idrak picks from the measurements it saves the first time a device is opened, so each is opened once.
    private static void MeasureNew() => global::Idrak.Diagnostics.DeviceListing.All(Kinds);
}
