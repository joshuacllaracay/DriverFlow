using System.Buffers.Binary;
using System.IO;
using System.Text;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Ipc;
using DriverFlow.Tests.Fakes;

namespace DriverFlow.Tests.Core;

public class MessageChannelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<HelperMessage?> ReadRaw(string json, int? length = null)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, length ?? body.Length);
        body.CopyTo(frame, 4);
        return await new MessageChannel(new MemoryStream(frame)).ReadAsync(Ct);
    }

    [Fact]
    public async Task Every_message_type_survives_a_round_trip()
    {
        HelperMessage[] messages =
        [
            new HelloMessage(1, new string('a', 64)),
            new InstallMessage(new() { Packages = [Make.Id(1), Make.Id(2, 7)], Ignored = [Make.Id(3)], CreateRestorePoint = true }),
            new BackupMessage(false, ["oem1.inf"]), new BackupMessage(true, []),
            new RestoreMessage(Guid.NewGuid(), ["oem1.inf"]),
            new CancelMessage(), new StageMessage(InstallStage.Downloading),
            new ProgressMessage(new(Make.Id(1), PackageState.Installing, 40)),
            new InstallResultMessage(new() { End = SessionEnd.Completed, Packages = [new(Make.Id(1), "t", PackageState.Failed, -1, "m")] }),
            new BackupResultMessage(new(true, Guid.NewGuid(), 2, [])),
            new RestoreResultMessage(new(SessionEnd.Completed, [new("oem1.inf", RestoreState.Added)])),
        ];
        var stream = new MemoryStream();
        var channel = new MessageChannel(stream);
        foreach (var message in messages) await channel.WriteAsync(message, Ct);
        stream.Position = 0;
        foreach (var message in messages) Assert.Equivalent(message, await channel.ReadAsync(Ct), strict: true);
        Assert.Null(await channel.ReadAsync(Ct));
    }

    [Theory]
    [InlineData("""{"type":"run","command":"cmd.exe"}""")]
    [InlineData("""{"command":"cmd.exe"}""")]
    [InlineData("""{"type":"cancel","path":"C:\\x"}""")]
    [InlineData("""{"type":"install","Request":{"Packages":["00000001-0000-0000-0000-000000000000/1"],"Url":"https://x"}}""")]
    [InlineData("""{"type":"install","Request":{"Packages":["1' or IsInstalled=1"]}}""")]
    [InlineData("""{"type":"install","Request":{"Packages":[]}}""")]
    [InlineData("""{"type":"install","Request":{}}""")]
    [InlineData("""{"type":"install","Request":null}""")]
    [InlineData("""{"type":"install"}""")]
    [InlineData("""{"type":"backup","AllThirdParty":false,"PublishedNames":["..\\oem1.inf"]}""")]
    [InlineData("""{"type":"backup","AllThirdParty":false,"PublishedNames":["oem1.inf /reboot"]}""")]
    [InlineData("""{"type":"backup","AllThirdParty":false,"PublishedNames":["oem1.inf\n"]}""")]
    [InlineData("""{"type":"backup","AllThirdParty":false,"PublishedNames":[null]}""")]
    [InlineData("""{"type":"restore","BackupId":"00000000-0000-0000-0000-000000000000","PublishedNames":["oem1.inf"]}""")]
    [InlineData("""{"type":"stage","Stage":3}""")]
    [InlineData("""{"type":"hello","Protocol":1,"Nonce":"short"}""")]
    [InlineData("""{"type":"cancel","type":"cancel"}""")]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task Unknown_or_malformed_content_is_refused(string json) =>
        await Assert.ThrowsAsync<ProtocolException>(() => ReadRaw(json));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MaxValue)]
    [InlineData(500)]
    public async Task Bad_or_truncated_frames_are_refused(int length) =>
        await Assert.ThrowsAsync<ProtocolException>(() => ReadRaw("""{"type":"cancel"}""", length));
}
