namespace DriverFlow.Core.Offers;

/// <summary>A driver package as an update source describes it, before matching against this PC.</summary>
public sealed record DriverOffer
{
    public required PackageIdentity Identity { get; init; }
    public required string Title { get; init; }
    public required string Source { get; init; }

    /// <summary>Hardware or compatible IDs the package targets.</summary>
    public IReadOnlyList<string> TargetIds { get; init; } = [];
    public string? DriverClass { get; init; }
    public string? Manufacturer { get; init; }
    public string? Provider { get; init; }
    public string? Model { get; init; }
    public DateOnly? DriverDate { get; init; }

    /// <summary>Null when the source does not publish a version. Windows Update does not.</summary>
    public string? Version { get; init; }

    /// <summary>Upper download bound in bytes. Null when the source reports none.</summary>
    public long? MaxDownloadBytes { get; init; }

    /// <summary>WUA IUpdate3.BrowseOnly. Null when it could not be read.</summary>
    public bool? BrowseOnly { get; init; }

    /// <summary>True when WUA reports the OptionalInstallation deployment action.</summary>
    public bool IsOptionalDeployment { get; init; }
    public bool IsHidden { get; init; }
    public bool RequiresLicense { get; init; }
    public bool MayRequestInput { get; init; }
    public bool MayRequireRestart { get; init; }
    public string? SupportUrl { get; init; }
    public string? Description { get; init; }
}

public enum OfferImportance
{
    Recommended,
    Optional,
}

public enum OfferEligibility
{
    Eligible,
    Ignored,
    HiddenByWindows,
    NoMatchingDevice,
    AmbiguousMatch,
    Firmware,
    UncertainType,

    /// <summary>A catalog package for storage hardware that Windows may start from.</summary>
    StorageDriver,
}

public enum MatchKind
{
    HardwareId,
    CompatibleId,
}

public sealed record DeviceMatch(Devices.DeviceRecord Device, MatchKind Kind);

/// <summary>Which of a device's package slots an offer fills. Two offers for one slot compete.</summary>
public enum PackageRole
{
    Base,
    Extension,
    SoftwareComponent,
}

public sealed record MatchedOffer
{
    public required DriverOffer Offer { get; init; }
    public required OfferEligibility Eligibility { get; init; }
    public required OfferImportance Importance { get; init; }
    public required PackageRole Role { get; init; }
    public IReadOnlyList<DeviceMatch> Targets { get; init; } = [];
    public PackageIdentity Identity => Offer.Identity;
    public bool IsSelectable => Eligibility == OfferEligibility.Eligible;

    /// <summary>The package would fill a slot on a device that has no driver yet.</summary>
    public bool InstallsMissingDriver => Targets.Any(t => t.Device.ProblemCode == 28);

    public bool CompetesWith(MatchedOffer other) =>
        Identity != other.Identity
        && Role == other.Role
        && Targets.Any(t => other.Targets.Any(o =>
            string.Equals(o.Device.InstanceId, t.Device.InstanceId, StringComparison.OrdinalIgnoreCase)));
}
