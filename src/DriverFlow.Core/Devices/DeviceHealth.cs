namespace DriverFlow.Core.Devices;

public enum DeviceHealthKind
{
    Working,
    MissingDriver,
    Disabled,
    NeedsRestart,
    Problem,
    Unknown,
}

/// <summary>Plain-language description of a Configuration Manager problem code.</summary>
public sealed record DeviceHealth(DeviceHealthKind Kind, int? Code, string Label, string Explanation)
{
    public bool NeedsAttention => Kind is DeviceHealthKind.MissingDriver or DeviceHealthKind.Problem or DeviceHealthKind.NeedsRestart;

    // Wording follows Microsoft's "Error codes in Device Manager". A code describes what Windows
    // observed; none of these texts claims that a driver is corrupt.
    public static DeviceHealth FromProblemCode(int? code) => code switch
    {
        null => new(DeviceHealthKind.Unknown, null, "Status unavailable", "Windows did not report a status for this device."),
        0 => new(DeviceHealthKind.Working, 0, "Working", "Windows reports no problem with this device."),
        28 => new(DeviceHealthKind.MissingDriver, 28, "Driver missing", "No driver is installed for this device (Code 28)."),
        22 => new(DeviceHealthKind.Disabled, 22, "Disabled", "This device is turned off in Device Manager (Code 22). That is a setting, not a driver fault."),
        29 => new(DeviceHealthKind.Disabled, 29, "Disabled by firmware", "The PC's firmware did not give this device the resources it needs (Code 29). Check the BIOS or UEFI settings."),
        14 => new(DeviceHealthKind.NeedsRestart, 14, "Restart needed", "This device cannot work properly until the PC restarts (Code 14)."),
        1 => Problem(1, "The device is not configured correctly."),
        3 => Problem(3, "The driver could not load, or the PC may be low on memory or other resources."),
        9 => Problem(9, "Windows cannot identify this hardware because it does not have a valid hardware ID."),
        10 => Problem(10, "The device cannot start."),
        12 => Problem(12, "The device cannot find enough free resources to use."),
        16 => Problem(16, "Windows cannot identify all the resources the device uses."),
        18 => Problem(18, "Windows asks for the device's drivers to be reinstalled."),
        19 => Problem(19, "The device's configuration information in the registry is incomplete or damaged."),
        21 => Problem(21, "Windows is removing this device."),
        24 => Problem(24, "The device is not present, is not working properly, or does not have all its drivers installed."),
        31 => Problem(31, "Windows cannot load the drivers this device requires."),
        32 => Problem(32, "The start type for this driver is set to disabled in the registry."),
        33 => Problem(33, "Windows cannot determine which resources the device requires."),
        34 => Problem(34, "Windows cannot determine the settings for this device."),
        35 => Problem(35, "The PC's firmware does not include enough information to configure this device."),
        36 => Problem(36, "The device requests a PCI interrupt but is configured for an ISA interrupt, or the reverse."),
        37 => Problem(37, "The driver returned a failure when it initialized."),
        38 => Problem(38, "A previous instance of the driver is still in memory."),
        39 => Problem(39, "Windows cannot load the driver. The file may be missing, blocked or unreadable."),
        40 => Problem(40, "The driver's service key information in the registry is missing or recorded incorrectly."),
        41 => Problem(41, "Windows loaded the driver but cannot find the hardware."),
        42 => Problem(42, "A duplicate device is already running."),
        43 => Problem(43, "Windows stopped this device because it reported problems."),
        44 => Problem(44, "An application or service has shut down this device."),
        45 => new(DeviceHealthKind.Unknown, 45, "Not connected", "This device is not currently connected (Code 45)."),
        46 => Problem(46, "Windows cannot access this device because the system is shutting down."),
        47 => Problem(47, "The device was prepared for safe removal but has not been removed."),
        48 => Problem(48, "The driver has been blocked from starting because it is known to have problems with Windows."),
        49 => Problem(49, "The registry's system hive is too large."),
        50 => Problem(50, "Windows cannot apply all of the properties for this device."),
        51 => Problem(51, "This device is waiting on another device."),
        52 => Problem(52, "Windows cannot verify the digital signature for the drivers this device requires."),
        53 => Problem(53, "This device is reserved for use by the Windows kernel debugger."),
        54 => Problem(54, "This device has failed and is being reset."),
        var other => Problem(other.Value, "Windows reports a problem with this device."),
    };

    private static DeviceHealth Problem(int code, string text) =>
        new(DeviceHealthKind.Problem, code, $"Problem (Code {code})", $"{text} (Code {code})");
}
