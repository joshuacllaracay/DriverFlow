using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using DriverFlow.Core.Devices;
using DriverFlow.Core.Scanning;
using Windows.Win32;
using Windows.Win32.Devices.DeviceAndDriverInstallation;
using Windows.Win32.Devices.Properties;
using Windows.Win32.Foundation;

namespace DriverFlow.Windows.Devices;

/// <summary>
/// Reads every present device in one SetupAPI pass. The unified device property store supplies all
/// fields the app shows, so no WMI query per device is needed.
/// </summary>
public sealed class SetupApiDeviceInventory : IDeviceInventory
{
    public Task<InventoryResult> ReadAsync(CancellationToken cancellationToken) =>
        Task.Run(() => Read(cancellationToken), cancellationToken);

    private static InventoryResult Read(CancellationToken token)
    {
        using var set = PInvoke.SetupDiGetClassDevs(null, null, default,
            SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_ALLCLASSES | SETUP_DI_GET_CLASS_DEVS_FLAGS.DIGCF_PRESENT);
        if (set.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());

        var devices = new List<DeviceRecord>(256);
        var unreadable = 0;
        var reader = new PropertyReader(set);
        for (uint index = 0; ; index++)
        {
            token.ThrowIfCancellationRequested();
            var info = new SP_DEVINFO_DATA { cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>() };
            if (!PInvoke.SetupDiEnumDeviceInfo(set, index, ref info))
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == (int)WIN32_ERROR.ERROR_NO_MORE_ITEMS) break;
                throw new Win32Exception(error);
            }

            // A device can be unplugged between enumeration and reading. That loses one row, not the scan.
            if (ReadDevice(set, reader, in info) is { } device) devices.Add(device);
            else unreadable++;
        }

        return new InventoryResult(devices, unreadable);
    }

    private static DeviceRecord? ReadDevice(SafeHandle set, PropertyReader reader, in SP_DEVINFO_DATA info)
    {
        Span<char> buffer = stackalloc char[512];
        if (!PInvoke.SetupDiGetDeviceInstanceId(set, in info, buffer, out var length) || length < 2) return null;

        return new DeviceRecord
        {
            InstanceId = new string(buffer[..(int)(length - 1)]),
            Name = reader.String(in info, in PInvoke.DEVPKEY_Device_FriendlyName)
                ?? reader.String(in info, in PInvoke.DEVPKEY_Device_DeviceDesc)
                ?? "Unnamed device",
            HardwareIds = reader.StringList(in info, in PInvoke.DEVPKEY_Device_HardwareIds),
            CompatibleIds = reader.StringList(in info, in PInvoke.DEVPKEY_Device_CompatibleIds),
            ClassName = reader.String(in info, in PInvoke.DEVPKEY_Device_Class),
            ClassGuid = reader.Guid(in info, in PInvoke.DEVPKEY_Device_ClassGuid),
            Manufacturer = reader.String(in info, in PInvoke.DEVPKEY_Device_Manufacturer),
            DriverProvider = reader.String(in info, in PInvoke.DEVPKEY_Device_DriverProvider),
            DriverVersion = reader.String(in info, in PInvoke.DEVPKEY_Device_DriverVersion),
            DriverDate = reader.Date(in info, in PInvoke.DEVPKEY_Device_DriverDate),
            InfName = reader.String(in info, in PInvoke.DEVPKEY_Device_DriverInfPath),
            MatchingDeviceId = reader.String(in info, in PInvoke.DEVPKEY_Device_MatchingDeviceId),
            ProblemCode = ReadProblem(info.DevInst),
        };
    }

    private static int? ReadProblem(uint devInst)
    {
        if (PInvoke.CM_Get_DevNode_Status(out var status, out var problem, devInst, 0) != CONFIGRET.CR_SUCCESS) return null;
        return status.HasFlag(CM_DEVNODE_STATUS_FLAGS.DN_HAS_PROBLEM) ? (int)problem : 0;
    }

    private sealed class PropertyReader(SafeHandle set)
    {
        private byte[] _buffer = new byte[4096];

        public string? String(in SP_DEVINFO_DATA info, in DEVPROPKEY key)
        {
            var value = Read(in info, in key, DEVPROPTYPE.DEVPROP_TYPE_STRING);
            if (value.IsEmpty) return null;
            var text = MemoryMarshal.Cast<byte, char>(value).TrimEnd('\0').Trim().ToString();
            return text.Length == 0 ? null : text;
        }

        public IReadOnlyList<string> StringList(in SP_DEVINFO_DATA info, in DEVPROPKEY key)
        {
            var value = Read(in info, in key, DEVPROPTYPE.DEVPROP_TYPE_STRING_LIST);
            return value.IsEmpty ? [] : Encoding.Unicode.GetString(value).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        }

        public Guid? Guid(in SP_DEVINFO_DATA info, in DEVPROPKEY key)
        {
            var value = Read(in info, in key, DEVPROPTYPE.DEVPROP_TYPE_GUID);
            return value.Length == 16 ? new Guid(value) : null;
        }

        public DateOnly? Date(in SP_DEVINFO_DATA info, in DEVPROPKEY key)
        {
            var value = Read(in info, in key, DEVPROPTYPE.DEVPROP_TYPE_FILETIME);
            if (value.Length != 8) return null;
            var ticks = BinaryPrimitives.ReadInt64LittleEndian(value);
            // Driver dates are calendar dates stored as UTC midnight. Local time would shift the day.
            return ticks is > 0 and < 2650467744000000000 ? DateOnly.FromDateTime(DateTime.FromFileTimeUtc(ticks)) : null;
        }

        private ReadOnlySpan<byte> Read(in SP_DEVINFO_DATA info, in DEVPROPKEY key, DEVPROPTYPE expected)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                if (PInvoke.SetupDiGetDeviceProperty(set, in info, in key, out var type, _buffer, out var size, 0))
                    return type == expected ? _buffer.AsSpan(0, (int)size) : default;
                if (Marshal.GetLastPInvokeError() != (int)WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER) return default;
                _buffer = new byte[Math.Max(size, (uint)_buffer.Length * 2)];
            }

            return default;
        }
    }
}
