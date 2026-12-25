namespace DriverFlow.Core.Devices;

/// <summary>One present device as Windows reports it. Null means Windows did not supply the value.</summary>
public sealed record DeviceRecord
{
    public required string InstanceId { get; init; }
    public required string Name { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];
    public IReadOnlyList<string> CompatibleIds { get; init; } = [];
    public string? ClassName { get; init; }
    public Guid? ClassGuid { get; init; }
    public string? Manufacturer { get; init; }
    public string? DriverProvider { get; init; }
    public string? DriverVersion { get; init; }
    public DateOnly? DriverDate { get; init; }
    public string? InfName { get; init; }

    /// <summary>The hardware or compatible ID through which Windows chose the current driver.</summary>
    public string? MatchingDeviceId { get; init; }

    /// <summary>Configuration Manager problem code. Null when the status could not be read.</summary>
    public int? ProblemCode { get; init; }

    public bool HasInstalledDriver => !string.IsNullOrEmpty(InfName);

    /// <summary>Third-party packages are published to the driver store as oemNN.inf.</summary>
    public bool UsesThirdPartyPackage =>
        InfName is { } inf && inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase);
}
