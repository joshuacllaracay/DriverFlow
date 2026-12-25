using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DriverFlow.Windows.Security;
using Windows.Win32.System.Restore;

namespace DriverFlow.Helper.Tests;

/// <summary>Checks how answers from Windows are read. No restore point is made here.</summary>
public class RestorePointTests
{
    private static readonly (long, DateTimeOffset?) Before = (410, new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero));

    [Fact]
    public void A_new_number_is_a_new_point_even_when_the_list_does_not_show_it_yet()
    {
        Assert.Equal((true, null), ((RestorePointService.Judge(true, 0, 411, Before)) is var r && r.Succeeded, r.Note));
        Assert.True(RestorePointService.Judge(true, 0, 411, (0, null)).Succeeded);
    }

    [Fact]
    public void A_reused_point_counts_and_is_named()
    {
        var reused = RestorePointService.Judge(true, 0, 410, Before);
        Assert.True(reused.Succeeded);
        Assert.Contains("reused", reused.Note);
        Assert.Null(reused.Problem);
    }

    [Theory]
    [InlineData(false, 1058u, "turned off")]
    [InlineData(false, 112u, "disk space")]
    [InlineData(false, 5u, "error 5")]
    [InlineData(true, 13u, "error 13")]
    public void Only_a_real_failure_asks_the_person(bool done, uint status, string text)
    {
        var failed = RestorePointService.Judge(done, status, 411, Before);
        Assert.False(failed.Succeeded);
        Assert.Contains(text, failed.Problem);
    }

    // Windows declares both structures without padding. A wrong layout would send it garbage.
    [Fact]
    public void The_structures_have_the_layout_windows_expects()
    {
        Assert.Equal(528, Unsafe.SizeOf<RESTOREPOINTINFOW>());
        Assert.Equal(12, Unsafe.SizeOf<STATEMGRSTATUS>());
        Assert.Equal(4, (int)Marshal.OffsetOf<STATEMGRSTATUS>(nameof(STATEMGRSTATUS.llSequenceNumber)));
        Assert.Equal((100u, 101u, 10u), ((uint)RESTOREPOINTINFO_EVENT_TYPE.BEGIN_SYSTEM_CHANGE, (uint)RESTOREPOINTINFO_EVENT_TYPE.END_SYSTEM_CHANGE, (uint)RESTOREPOINTINFO_TYPE.DEVICE_DRIVER_INSTALL));
    }
}
