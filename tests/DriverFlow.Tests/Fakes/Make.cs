using DriverFlow.Core.Devices;
using DriverFlow.Core.Offers;

namespace DriverFlow.Tests.Fakes;

/// <summary>Synthetic devices and packages. Every ID here is invented.</summary>
internal static class Make
{
    public static readonly Guid NetClass = new("4d36e972-e325-11ce-bfc1-08002be10318");
    public static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

    public static PackageIdentity Id(int n, int revision = 1) => new(new Guid(n, 0, 0, new byte[8]), revision);

    public static DeviceRecord Device(string key, int problem = 0, Guid? classGuid = null, string? className = "Net", string[]? compatible = null) => new()
    {
        InstanceId = $@"TEST\{key}\0",
        Name = $"Device {key}",
        HardwareIds = [$@"TEST\VEN_{key}"],
        CompatibleIds = compatible ?? [],
        ClassGuid = classGuid ?? NetClass,
        ClassName = className,
        ProblemCode = problem,
        DriverProvider = "Contoso",
        DriverVersion = problem == 28 ? null : "1.0.0.0",
        DriverDate = problem == 28 ? null : new DateOnly(2023, 1, 1),
        InfName = problem == 28 ? null : "oem1.inf",
    };

    public static DriverOffer Offer(int n, string deviceKey, bool? optional = false, string driverClass = "Net", int revision = 1, string? title = null) => new()
    {
        Identity = Id(n, revision),
        Title = title ?? $"Contoso - Net - package {n}",
        Source = "Test",
        TargetIds = [$@"TEST\VEN_{deviceKey}"],
        DriverClass = driverClass,
        BrowseOnly = optional,
        DriverDate = new DateOnly(2024, 1, 1),
    };

    public static IReadOnlyList<MatchedOffer> Catalog(IEnumerable<DeviceRecord> devices, IEnumerable<DriverOffer> offers, params PackageIdentity[] ignored) =>
        new OfferMatcher(devices).Match(offers, ignored.ToHashSet());

    public static HashSet<PackageIdentity> Set(params PackageIdentity[] ids) => [.. ids];
}
