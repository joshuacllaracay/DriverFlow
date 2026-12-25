using DriverFlow.Core.Catalog;
using DriverFlow.Core.Devices;

namespace DriverFlow.Tests.Fakes;

/// <summary>Invented catalog pages with the same element IDs as the real ones.</summary>
internal static class CatalogSamples
{
    public const string Windows11 = "Windows 11 Client,  version 24H2 and later,  Servicing Drivers";
    public const string Busy = """<span id="ctl00_catalogBody_searchString">"PCI"</span><div id="tableContainer" class="resultsBackGround"> </div>""";
    public static Guid Id(int n) => new(n, 1, 1, new byte[8]);

    public static string Search(params CatalogRow[] rows) => rows.Length == 0
        ? """<span id="ctl00_catalogBody_noResultText">We did not find any results for</span>"""
        : "<table>" + string.Concat(rows.Select((r, i) => $"""
            <tr id="{r.Id:D}_R{i}" style="border-width:0px;">
              <td class="x" id="{r.Id:D}_C0_R{i}"></td><td class="x" id="{r.Id:D}_C1_R{i}"><a id='{r.Id:D}_link'>
                {r.Title}
              </a></td><td id="{r.Id:D}_C2_R{i}">{r.Products}</td><td id="{r.Id:D}_C3_R{i}">Drivers (Other Hardware)</td>
              <td id="{r.Id:D}_C4_R{i}">{r.Date:M/d/yyyy}</td><td id="{r.Id:D}_C5_R{i}"> {r.Version} </td>
              <td id="{r.Id:D}_C6_R{i}"><span id="{r.Id:D}_size">1 MB</span><span class="noDisplay" id="{r.Id:D}_originalSize">{r.Size}</span></td>
            </tr>
            """)) + "</table>";

    public static string Details(CatalogDetails d) => $"""
        <div id="titleDiv"> <span id="ScopedViewHandler_titleText">{d.Title}</span> </div><span id="ScopedViewHandler_UpdateID">{d.Id:D}</span>
        <div id="sizeDiv"> <span>Size:</span> <span id="ScopedViewHandler_size">2.5 MB</span> </div>
        <div id="archDiv"> <span class="labelTitle">Architecture:</span> {d.Architecture} </div>
        <div id="driverProviderDiv"> <span>Driver Provider:</span> <span>{d.Provider}</span> </div>
        <div id="versionDiv"> <span>Version:</span> <span>{d.Version}</span> </div>
        <div id="versionDateDiv" class="y"> <span>Version Date:</span> <span>{d.Date:M/d/yyyy}</span> </div>
        <div class="z" id="driverhwIDs" TABINDEX="1">{string.Concat(d.HardwareIds.Select(i => $"<div style=\"padding-bottom: 0.3em;\">\n {i.Replace("&", "&amp;")}\n </div>"))}</div>
        <div id="driverupdateIDs"><div style="padding-bottom: 0.3em;">{d.Id:D}</div></div>
        <div id="installBox"><div> <span>Restart behavior:</span> <span id="ScopedViewHandler_rebootBehavior">Can request restart</span> </div>
        <div id="userInputDiv"> <span>May request user input:</span> <span>No</span> </div></div>
        """;

    public static CatalogDetails Package(int n, string version, DateOnly date, string title = "Contoso Net Driver Update", string arch = "AMD64", params string[] ids) => new()
    {
        Id = Id(n), Title = $"{title} ({version})", Version = version, Date = date, Architecture = arch, Provider = "Contoso", HardwareIds = ids, MayRequireRestart = true,
    };

    public static CatalogRow Row(CatalogDetails d, string products = Windows11) => new(d.Id, d.Title, products, d.Date?.AddDays(-1), d.Version, 1000);

    /// <summary>A network card with precise and general IDs, on driver 2.0.0.0 of 2025-03-01, chosen by its general ID.</summary>
    public static DeviceRecord Card(string key = "1234") => new()
    {
        InstanceId = $@"PCI\VEN_AAAA&DEV_{key}\SERIAL-{key}",
        Name = $"Card {key}",
        HardwareIds = [$@"PCI\VEN_AAAA&DEV_{key}&SUBSYS_00011025&REV_01", $@"PCI\VEN_AAAA&DEV_{key}&SUBSYS_00011025", $@"PCI\VEN_AAAA&DEV_{key}&CC_0280"],
        CompatibleIds = [$@"PCI\VEN_AAAA&DEV_{key}", @"PCI\CC_0280"],
        MatchingDeviceId = $@"PCI\VEN_AAAA&DEV_{key}",
        ClassName = "Net",
        ClassGuid = Make.NetClass,
        DriverProvider = "Contoso",
        DriverVersion = "2.0.0.0",
        DriverDate = new(2025, 3, 1),
        InfName = "oem9.inf",
        ProblemCode = 0,
    };
}
