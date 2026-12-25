namespace DriverFlow.Core.SystemInfo;

public sealed record SupportLink(string Vendor, Uri Url);

/// <summary>Official support pages for manual help. DriverFlow opens them; it never downloads from them.</summary>
public static class OemSupport
{
    private static readonly (string[] Names, string Vendor, string Url)[] Known =
    [
        (["acer"], "Acer", "https://www.acer.com/us-en/support/drivers-and-manuals"),
        (["asustek", "asus"], "ASUS", "https://www.asus.com/support/download-center/"),
        (["dell", "alienware"], "Dell", "https://www.dell.com/support/home/"),
        (["hewlett-packard", "hp"], "HP", "https://support.hp.com/us-en/drivers"),
        (["lenovo"], "Lenovo", "https://support.lenovo.com/"),
        (["micro-star", "msi"], "MSI", "https://www.msi.com/support/download"),
        (["microsoft"], "Microsoft", "https://support.microsoft.com/surface"),
        (["samsung"], "Samsung", "https://www.samsung.com/us/support/downloads/"),
        (["gigabyte"], "GIGABYTE", "https://www.gigabyte.com/Support"),
        (["razer"], "Razer", "https://mysupport.razer.com/"),
        (["framework"], "Framework", "https://knowledgebase.frame.work/"),
        (["asrock"], "ASRock", "https://www.asrock.com/support/index.asp"),
        (["dynabook", "toshiba"], "Dynabook", "https://support.dynabook.com/"),
        (["fujitsu"], "Fujitsu", "https://support.ts.fujitsu.com/"),
        (["huawei"], "Huawei", "https://consumer.huawei.com/en/support/"),
        (["lg electronics", "lg"], "LG", "https://www.lg.com/us/support/software-firmware-drivers"),
        // Intel owns the Killer network brand and publishes its drivers.
        (["intel", "killer", "rivet networks"], "Intel", "https://www.intel.com/content/www/us/en/download-center/home.html"),
        (["nvidia"], "NVIDIA", "https://www.nvidia.com/en-us/drivers/"),
        (["advanced micro devices", "amd"], "AMD", "https://www.amd.com/en/support/download/drivers.html"),
        (["realtek"], "Realtek", "https://www.realtek.com/Download/Index"),
        (["logitech", "logi"], "Logitech", "https://support.logi.com/"),
        (["brother"], "Brother", "https://support.brother.com/"),
        (["canon"], "Canon", "https://www.usa.canon.com/support"),
        (["epson"], "Epson", "https://epson.com/Support/sl/s"),
        (["asmedia"], "ASMedia", "https://www.asmedia.com.tw/"),
        (["broadcom"], "Broadcom", "https://www.broadcom.com/support/download-search"),
        (["corsair"], "Corsair", "https://www.corsair.com/us/en/s/downloads"),
        (["creative"], "Creative", "https://support.creative.com/"),
        (["elgato"], "Elgato", "https://www.elgato.com/us/en/s/downloads"),
        (["focusrite"], "Focusrite", "https://downloads.focusrite.com/"),
        (["netgear"], "NETGEAR", "https://www.netgear.com/support/"),
        (["tp-link"], "TP-Link", "https://www.tp-link.com/us/support/download/"),
        (["wacom"], "Wacom", "https://www.wacom.com/en-us/support/product-support/drivers"),
    ];

    public static IReadOnlyList<SupportLink> All => [.. Known.Select(k => new SupportLink(k.Vendor, new Uri(k.Url)))];

    /// <summary>
    /// The maker of one part. Windows' own drivers name Microsoft, whose page is about Surface PCs, so
    /// that name helps only when it is the maker of the whole PC.
    /// </summary>
    public static SupportLink? FindForDevice(string? provider, string? manufacturer) =>
        new[] { provider, manufacturer }.Select(Find).FirstOrDefault(l => l is not null && l.Vendor != "Microsoft");

    public static SupportLink? FindForPc(SystemSummary system) => Find(system.Manufacturer) ?? Find(system.BoardManufacturer);

    /// <summary>Matches a whole leading name, so "Intel Corporation" matches but "Intelligent" does not.</summary>
    public static SupportLink? Find(string? manufacturer)
    {
        if (string.IsNullOrWhiteSpace(manufacturer)) return null;
        var name = manufacturer.Trim();
        foreach (var (names, vendor, url) in Known)
        {
            if (names.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase) && (name.Length == n.Length || !char.IsLetterOrDigit(name[n.Length]))))
                return new SupportLink(vendor, new Uri(url));
        }

        return null;
    }
}
