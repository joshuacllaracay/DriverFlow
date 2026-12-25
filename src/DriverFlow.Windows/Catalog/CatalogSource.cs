using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;
using DriverFlow.Windows.Storage;
using Microsoft.Win32;

namespace DriverFlow.Windows.Catalog;

/// <summary>Compares this PC's drivers with the catalog, unless an organization manages its updates.</summary>
public sealed class CatalogSource : ICatalogSource
{
    private readonly Lazy<CatalogClient> _client = new(() => new CatalogClient(new CatalogCache(CatalogCache.DefaultPath)));

    public string? BlockedReason => FindPolicy();

    public Task<CatalogResult> FindAsync(IReadOnlyList<DeviceRecord> devices, Action<CatalogProgress> progress, CancellationToken token) =>
        new CatalogFinder(_client.Value, Environment.OSVersion.Version.Build).FindAsync(devices, progress, token);

    /// <summary>A managed PC gets its drivers where its organization decides, so the catalog must not be a way around that.</summary>
    internal static string? FindPolicy()
    {
        const string Key = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
        using var policy = Registry.LocalMachine.OpenSubKey(Key);
        if (policy is null) return null;
        using var au = policy.OpenSubKey("AU");
        var ownServer = policy.GetValue("WUServer") is string { Length: > 0 } && au?.GetValue("UseWUServer") is 1;
        return ownServer
            || policy.GetValue("DoNotConnectToWindowsUpdateInternetLocations") is 1
            || policy.GetValue("SetPolicyDrivenUpdateSourceForDriverUpdates") is 1
            || policy.GetValue("ExcludeWUDriversInQualityUpdate") is 1
                ? "An organization manages updates on this PC, so DriverFlow does not use Microsoft's Update Catalog." : null;
    }
}
