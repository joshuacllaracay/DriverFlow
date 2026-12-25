using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Ipc;
using DriverFlow.Core.Offers;
using DriverFlow.Windows.Helper;

namespace DriverFlow.Helper.Tests;

/// <summary>Runs both real ends of the conversation in this process, over a real pipe, with invented work.</summary>
public sealed class HelperConversationTests : IAsyncLifetime
{
    private static readonly string Nonce = new('a', 64);
    private static readonly PackageIdentity A = new(new Guid(1, 0, 0, new byte[8]), 3);
    private readonly string _name = $"DriverFlow-{Guid.NewGuid():N}";
    private NamedPipeServerStream _app = null!;
    private NamedPipeClientStream _helper = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _app = HelperClient.CreatePipe(_name);
        var connected = _app.WaitForConnectionAsync(Ct);
        _helper = (await HelperConnection.OpenAsync(new(_name, Environment.ProcessId), Environment.ProcessPath!, Ct))!;
        Assert.NotNull(_helper);
        await connected;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        await _helper.DisposeAsync();
    }

    private sealed class Work : IHelperOperations
    {
        public int Calls;
        public InstallRequest? Request;
        public Func<IInstallProgressSink, CancellationToken, Task<InstallOutcome>> Install = (_, _) => Task.FromResult(InstallOutcome.Ended(SessionEnd.Completed));
        public Task<InstallOutcome> InstallAsync(InstallRequest request, IInstallProgressSink progress, CancellationToken token) { Calls++; Request = request; return Install(progress, token); }
        public Task<BackupOutcome> BackUpAsync(bool all, IReadOnlyList<string> names, CancellationToken token) { Calls++; return Task.FromResult(new BackupOutcome(true, Guid.NewGuid(), names.Count, [])); }
        public Task<RestoreOutcome> RestoreAsync(Guid id, IReadOnlyList<string> names, CancellationToken token) { Calls++; return Task.FromResult(new RestoreOutcome(SessionEnd.Completed, [new(names[0], RestoreState.Added)])); }
    }

    private sealed class Sink : IInstallProgressSink
    {
        public List<string> Seen = [];
        public void Stage(InstallStage stage) => Seen.Add(stage.ToString());
        public void Package(PackageProgress p) => Seen.Add($"{p.State} {p.Percent}");
    }

    private static InstallMessage Install => new(new() { Packages = [A], CreateRestorePoint = true });
    private Task<(HelperMessage? Reply, SessionEnd End, string? Message)> AppSide(HelperMessage request, Sink? sink = null, CancellationToken? token = null) =>
        HelperClient.ConverseAsync(new(_app), Nonce, request, sink, token ?? Ct);

    [Fact]
    public async Task Progress_arrives_in_order_and_before_the_result()
    {
        var work = new Work
        {
            Install = (p, _) =>
            {
                p.Stage(InstallStage.Downloading);
                foreach (var percent in new[] { 10, 10, 90 }) p.Package(new(A, PackageState.Downloading, percent));
                p.Stage(InstallStage.Installing);
                return Task.FromResult(new InstallOutcome { End = SessionEnd.Completed, Packages = [new(A, "t", PackageState.RestartRequired)] });
            },
        };
        var sink = new Sink();
        var session = new HelperSession(new(_helper), work).RunAsync();
        var (reply, _, _) = await AppSide(Install, sink);
        await session;
        Assert.Equal(["Downloading", "Downloading 10", "Downloading 90", "Installing"], sink.Seen);
        Assert.True(Assert.IsType<InstallResultMessage>(reply).Outcome.RestartRequired);
        Assert.Equivalent(Install.Request, work.Request, strict: true);
    }

    [Fact]
    public async Task Backup_and_restore_use_the_same_route()
    {
        var session = new HelperSession(new(_helper), new Work()).RunAsync();
        var (reply, _, _) = await AppSide(new RestoreMessage(Guid.NewGuid(), ["oem1.inf"]));
        await session;
        Assert.Equal(RestoreState.Added, Assert.IsType<RestoreResultMessage>(reply).Outcome.Packages[0].State);
    }

    [Fact]
    public async Task Cancel_reaches_the_helper_and_the_real_outcome_still_comes_back()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var work = new Work
        {
            Install = async (_, token) =>
            {
                await cancel.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(TimeSpan.FromSeconds(20), token));
                return new() { End = SessionEnd.Cancelled, Packages = [new(A, "t", PackageState.Succeeded)] };
            },
        };
        var session = new HelperSession(new(_helper), work).RunAsync();
        var (reply, _, _) = await AppSide(Install, null, cancel.Token);
        await session;
        var outcome = Assert.IsType<InstallResultMessage>(reply).Outcome;
        Assert.Equal((SessionEnd.Cancelled, PackageState.Succeeded), (outcome.End, outcome.Packages[0].State));
    }

    [Fact]
    public async Task The_helper_stops_when_the_app_disappears()
    {
        var stopped = false;
        var work = new Work
        {
            Install = async (_, token) =>
            {
                await _app.DisposeAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.Delay(TimeSpan.FromSeconds(20), token));
                stopped = true;
                return InstallOutcome.Ended(SessionEnd.Cancelled);
            },
        };
        var session = new HelperSession(new(_helper), work).RunAsync();
        Assert.Equal(SessionEnd.HelperLost, (await AppSide(Install)).End);
        await session;
        Assert.True(stopped);
    }

    [Fact]
    public async Task The_app_notices_when_the_helper_disappears()
    {
        var work = new Work { Install = async (_, _) => { await _helper.DisposeAsync(); return InstallOutcome.Ended(SessionEnd.Completed); } };
        var session = new HelperSession(new(_helper), work).RunAsync();
        var (reply, end, message) = await AppSide(Install);
        Assert.Null(reply);
        Assert.Equal(SessionEnd.HelperLost, end);
        Assert.Contains("Scan again", message);
        await Record.ExceptionAsync(() => session);
    }

    [Theory]
    [InlineData(99, 'a')]
    [InlineData(HelloMessage.CurrentProtocol, 'b')]
    public async Task The_app_sends_no_request_to_a_helper_it_does_not_recognize(int protocol, char nonce)
    {
        var channel = new MessageChannel(_helper);
        var app = AppSide(Install);
        Assert.IsType<HelloMessage>(await channel.ReadAsync(Ct));
        await channel.WriteAsync(new HelloMessage(protocol, new string(nonce, 64)), Ct);
        Assert.Equal(SessionEnd.HelperUnavailable, (await app).End);
        await _app.DisposeAsync();
        Assert.Null(await channel.ReadAsync(Ct));
    }

    [Fact]
    public async Task The_helper_does_nothing_for_another_protocol_version()
    {
        var work = new Work();
        var channel = new MessageChannel(_app);
        await channel.WriteAsync(new HelloMessage(99, Nonce), Ct);
        await channel.WriteAsync(Install, Ct);
        await new HelperSession(new(_helper), work).RunAsync();
        Assert.Equal(0, work.Calls);
    }

    [Fact]
    public async Task The_helper_refuses_a_missing_greeting_and_messages_that_are_not_requests()
    {
        var work = new Work();
        var channel = new MessageChannel(_app);
        await channel.WriteAsync(Install, Ct);
        await Assert.ThrowsAsync<ProtocolException>(() => new HelperSession(new(_helper), work).RunAsync());
        await channel.WriteAsync(new HelloMessage(HelloMessage.CurrentProtocol, Nonce), Ct);
        await channel.WriteAsync(new StageMessage(InstallStage.Installing), Ct);
        await Assert.ThrowsAsync<ProtocolException>(() => new HelperSession(new(_helper), work).RunAsync());
        Assert.Equal(0, work.Calls);
    }

    [Fact]
    public async Task The_helper_refuses_a_pipe_from_the_wrong_process_or_program()
    {
        foreach (var (parent, path) in new[] { (Environment.ProcessId + 1, Environment.ProcessPath!), (Environment.ProcessId, @"C:\Program Files\DriverFlow\DriverFlow.App.exe") })
        {
            var name = $"DriverFlow-{Guid.NewGuid():N}";
            await using var server = HelperClient.CreatePipe(name);
            var connected = server.WaitForConnectionAsync(Ct);
            Assert.Null(await HelperConnection.OpenAsync(new(name, parent), path, Ct));
            await connected;
        }
    }

    [Fact]
    public void The_pipe_name_cannot_be_shared_and_only_this_user_and_administrators_may_connect()
    {
        Assert.ThrowsAny<Exception>(() => HelperClient.CreatePipe(_name));
        using var user = WindowsIdentity.GetCurrent();
        var allowed = _app.GetAccessControl().GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference).ToHashSet();
        Assert.True(allowed.SetEquals([user.User!, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null)]));
    }
}

public class HelperArgumentsTests
{
    private const string Pipe = "DriverFlow-0123456789abcdef0123456789abcdef";

    [Fact]
    public void Only_the_exact_form_is_accepted()
    {
        Assert.Equal(new HelperArguments(Pipe, 42), HelperArguments.Parse(["--pipe", Pipe, "--parent", "42"]));
        string[][] bad =
        [
            [], ["--pipe", Pipe], ["--parent", "42", "--pipe", Pipe], ["--pipe", Pipe, "--parent", "42", "--install", "x"],
            ["--pipe", "other", "--parent", "42"], ["--pipe", Pipe + "\n", "--parent", "42"], ["--pipe", @"..\" + Pipe, "--parent", "42"],
            ["--pipe", Pipe.ToUpperInvariant(), "--parent", "42"], ["--pipe", Pipe, "--parent", "0"], ["--pipe", Pipe, "--parent", "-1"],
            ["--pipe", Pipe, "--parent", " 42"], ["--pipe", Pipe, "--parent", "99999999999"],
        ];
        Assert.All(bad, args => Assert.Null(HelperArguments.Parse(args)));
    }
}

public sealed class HelperClientTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("driverflow-test-").FullName;
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task A_copy_outside_program_files_is_scan_only_and_never_starts_a_helper()
    {
        Assert.Contains("portable", new HelperClient(_folder).Availability.Reason);
        File.WriteAllText(Path.Combine(_folder, HelperClient.HelperFileName), "not a program");
        var client = new HelperClient(_folder);
        Assert.False(client.Availability.IsAvailable);
        Assert.Contains("Program Files", client.Availability.Reason);
        var outcome = await client.InstallAsync(new() { Packages = [new(Guid.NewGuid(), 1)] }, new Quiet(), TestContext.Current.CancellationToken);
        Assert.Equal(SessionEnd.HelperUnavailable, outcome.End);
    }

    private sealed class Quiet : IInstallProgressSink
    {
        public void Stage(InstallStage stage) { }
        public void Package(PackageProgress progress) { }
    }
}
