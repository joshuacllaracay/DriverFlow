using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using DriverFlow.Core.Installation;
using Windows.Win32;
using Windows.Win32.System.Restore;

namespace DriverFlow.Windows.Security;

/// <summary>
/// Creates a restore point. Needs elevation. Windows' own function returns the number of the point it made
/// or reused. The list of points must not be used for that, because a new one shows up there only later.
/// </summary>
public sealed class RestorePointService
{
    private const uint ServiceDisabled = 1058;
    private const uint DiskFull = 112;
    private long? _open;

    public SafetyResult Create()
    {
        var before = Newest();
        try
        {
            var done = Call(RESTOREPOINTINFO_EVENT_TYPE.BEGIN_SYSTEM_CHANGE, 0, out var status, out var number);
            if (done) _open = number;
            return Judge(done, status, number, before);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return new(false, "This version of Windows has no System Restore.");
        }
    }

    /// <summary>
    /// Windows makes a new point, or by default reuses one from the last 24 hours. Both give a way back, so
    /// neither needs a question.
    /// </summary>
    internal static SafetyResult Judge(bool done, uint status, long number, (long Number, DateTimeOffset? Created) before)
    {
        if (done && status == 0)
        {
            return number > before.Number || before.Created is not { } when ? new(true)
                : new(true, Note: $"Windows reused the restore point from {when.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)}. Going back to it also undoes changes made since then.");
        }

        return new(false, status switch
        {
            ServiceDisabled => "System protection is turned off for the Windows drive.",
            DiskFull => "There is not enough disk space for one.",
            _ => $"Windows returned error {status}.",
        });
    }

    /// <summary>Closes the change that <see cref="Create"/> opened, as Windows requires.</summary>
    public void Complete()
    {
        if (_open is not { } number) return;
        _open = null;
        // The point itself exists whatever this returns.
        Call(RESTOREPOINTINFO_EVENT_TYPE.END_SYSTEM_CHANGE, number, out _, out _);
    }

    private static bool Call(RESTOREPOINTINFO_EVENT_TYPE type, long number, out uint status, out long sequence)
    {
        var info = new RESTOREPOINTINFOW
        {
            dwEventType = type,
            dwRestorePtType = RESTOREPOINTINFO_TYPE.DEVICE_DRIVER_INSTALL,
            llSequenceNumber = number,
            szDescription = "DriverFlow driver update",
        };
        var done = PInvoke.SRSetRestorePoint(in info, out var result);
        (status, sequence) = ((uint)result.nStatus, result.llSequenceNumber);
        return done;
    }

    // Used only to say from when a reused point is. Nothing depends on it.
    private static (long Number, DateTimeOffset? Created) Newest()
    {
        try
        {
            using var type = new ManagementClass(@"\\.\root\default", "SystemRestore", null);
            using var points = type.GetInstances();
            (long Number, DateTimeOffset? Created) newest = (0, null);
            foreach (var point in points.Cast<ManagementObject>())
            {
                using (point)
                {
                    var number = Convert.ToInt64(point["SequenceNumber"], CultureInfo.InvariantCulture);
                    if (number > newest.Number) newest = (number, ManagementDateTimeConverter.ToDateTime((string)point["CreationTime"]));
                }
            }

            return newest;
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            return (0, null);
        }
    }
}
