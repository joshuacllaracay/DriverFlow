using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Installation;

public enum VerificationState
{
    /// <summary>A target device now runs a different driver than before.</summary>
    DriverChanged,

    /// <summary>Windows reported success, yet every target still uses the driver it had.</summary>
    Unchanged,
    AwaitingRestart,
    DeviceNotPresent,

    /// <summary>Extension and component packages add to a driver; the active driver stays the same.</summary>
    NotMeasurable,
    NotInstalled,
}

public sealed record VerificationResult(PackageIdentity Identity, VerificationState State, string? VersionBefore, string? VersionAfter);

/// <summary>Compares device state before and after, because a successful install call alone proves little.</summary>
public static class InstallVerifier
{
    public static IReadOnlyList<VerificationResult> Verify(InstallOutcome outcome, IReadOnlyList<MatchedOffer> packages, IReadOnlyList<DeviceRecord> after)
    {
        var current = new Dictionary<string, DeviceRecord>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in after) current.TryAdd(device.InstanceId, device);
        var byId = packages.ToDictionary(p => p.Identity);
        return [.. outcome.Packages.Select(p => byId.TryGetValue(p.Identity, out var match)
            ? VerifyOne(p, match, current)
            : new VerificationResult(p.Identity, VerificationState.NotInstalled, null, null))];
    }

    private static VerificationResult VerifyOne(PackageOutcome outcome, MatchedOffer match, Dictionary<string, DeviceRecord> current)
    {
        var first = match.Targets.FirstOrDefault()?.Device;
        VerificationResult Result(VerificationState state, DeviceRecord? now = null, DeviceRecord? was = null) =>
            new(outcome.Identity, state, (was ?? first)?.DriverVersion, now?.DriverVersion);

        if (!outcome.WindowsReportedSuccess) return Result(VerificationState.NotInstalled);

        DeviceRecord? seen = null;
        foreach (var target in match.Targets)
        {
            if (!current.TryGetValue(target.Device.InstanceId, out var now)) continue;
            seen ??= now;
            if (Changed(target.Device, now)) return Result(VerificationState.DriverChanged, now, target.Device);
        }

        if (outcome.State == PackageState.RestartRequired) return Result(VerificationState.AwaitingRestart, seen);
        if (seen is null) return Result(VerificationState.DeviceNotPresent);
        return Result(match.Role == PackageRole.Base ? VerificationState.Unchanged : VerificationState.NotMeasurable, seen);
    }

    private static bool Changed(DeviceRecord before, DeviceRecord after) =>
        !string.Equals(before.InfName, after.InfName, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(before.DriverVersion, after.DriverVersion, StringComparison.OrdinalIgnoreCase)
        || before.DriverDate != after.DriverDate;
}
