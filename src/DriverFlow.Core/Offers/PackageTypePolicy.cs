using DriverFlow.Core.Devices;

namespace DriverFlow.Core.Offers;

/// <summary>
/// Decides whether a package is an ordinary driver. Metadata decides; a title can only add doubt,
/// never remove it. Anything that cannot be identified is excluded.
/// </summary>
public static class PackageTypePolicy
{
    /// <summary>GUID_DEVCLASS_FIRMWARE, the setup class for UEFI firmware resources.</summary>
    public static readonly Guid FirmwareClass = new("f2e7dd72-6468-4e36-b6f1-6488f42c1b52");

    private static readonly string[] FirmwareTitleWords = ["firmware", "bios", "uefi", "capsule"];

    public static OfferEligibility Evaluate(DriverOffer offer, IReadOnlyList<DeviceMatch> targets)
    {
        if (Is(offer.DriverClass, "Firmware")
            || offer.TargetIds.Any(IsFirmwareId)
            || targets.Any(t => t.Device.ClassGuid == FirmwareClass || Is(t.Device.ClassName, "Firmware")))
        {
            return OfferEligibility.Firmware;
        }

        if (string.IsNullOrWhiteSpace(offer.DriverClass) || MentionsFirmware(offer.Title) || MentionsFirmware(offer.Model))
        {
            return OfferEligibility.UncertainType;
        }

        return OfferEligibility.Eligible;
    }

    public static PackageRole RoleOf(DriverOffer offer) =>
        Is(offer.DriverClass, "Extension") ? PackageRole.Extension
        : Is(offer.DriverClass, "SoftwareComponent") ? PackageRole.SoftwareComponent
        : PackageRole.Base;

    private static bool IsFirmwareId(string id) => id.StartsWith(@"UEFI\", StringComparison.OrdinalIgnoreCase);

    private static bool Is(string? value, string expected) =>
        string.Equals(value?.Trim(), expected, StringComparison.OrdinalIgnoreCase);

    private static bool MentionsFirmware(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var word in text.Split([' ', '-', '_', ',', '.', '/', '(', ')', '[', ']'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (FirmwareTitleWords.Contains(word, StringComparer.OrdinalIgnoreCase)) return true;
        }

        return false;
    }
}
