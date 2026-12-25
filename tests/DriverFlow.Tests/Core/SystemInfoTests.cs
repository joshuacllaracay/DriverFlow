using DriverFlow.Core.Offers;
using DriverFlow.Core.Scanning;
using DriverFlow.Core.SystemInfo;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class SystemInfoTests
{
    [Fact]
    public async Task The_report_holds_no_ids_and_no_names_a_person_can_choose()
    {
        var pc = new FakePc
        {
            Devices =
            [
                Make.Device("SECRET1") with { Name = "Contoso Adapter" },
                Make.Device("SECRET2", problem: 43) with { InstanceId = @"BTHENUM\DEV_SECRET", Name = "Ana's headphones", ClassName = "Bluetooth" },
                Make.Device("SECRET3") with { InstanceId = @"SWD\PRINTENUM\SECRET", Name = "Ana's printer", ClassName = "PrintQueue" },
                Make.Device("SECRET4") with { InstanceId = @"USB\VID_SECRET", Name = "Ana's phone", ClassName = "WPD" },
            ],
        };
        pc.Search = pc.Search with { Offers = [Make.Offer(1, "SECRET1")] };
        var devices = await pc.ReadAsync(TestContext.Current.CancellationToken);
        var offers = Make.Catalog(devices.Devices, pc.Search.Offers);
        var scan = new ScanSnapshot { ScanId = 1, Stage = ScanStage.Finished, Devices = devices.Devices, Offers = offers, Search = pc.Search };
        var report = SystemReport.Build(await ((DriverFlow.Windows.SystemInfo.ISystemSummaryReader)pc).ReadAsync(), scan, "1.0", DateTimeOffset.UnixEpoch);
        Assert.DoesNotContain("SECRET", report, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Ana's", report);
        Assert.DoesNotContain(Make.Id(1).ToString(), report);
        Assert.Contains("Contoso Adapter", report);
        Assert.Contains("Packages offered (1)", report);
        Assert.Contains("needs attention", report.Replace("need attention", "needs attention"));
    }

    [Theory]
    [InlineData("ASUSTeK COMPUTER INC.", "ASUS")]
    [InlineData("Acer", "Acer")]
    [InlineData("HP", "HP")]
    [InlineData("Hewlett-Packard", "HP")]
    [InlineData("Micro-Star International Co., Ltd.", "MSI")]
    [InlineData("Intelligent Devices", null)]
    [InlineData("Unknown maker", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Makers_are_matched_by_their_whole_name(string? maker, string? vendor) => Assert.Equal(vendor, OemSupport.Find(maker)?.Vendor);

    [Fact]
    public void Support_links_are_secure_and_unique()
    {
        Assert.All(OemSupport.All, l => Assert.Equal("https", l.Url.Scheme));
        Assert.Equal(OemSupport.All.Count, OemSupport.All.Select(l => l.Vendor).Distinct().Count());
    }
}
