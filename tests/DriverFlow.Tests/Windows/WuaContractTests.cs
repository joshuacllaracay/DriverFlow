using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using DriverFlow.Core.Scanning;
using DriverFlow.Windows.WindowsUpdate;
using Windows.Win32.Foundation;
using Windows.Win32.System.UpdateAgent;

namespace DriverFlow.Tests.Windows;

/// <summary>
/// Compares the generated COM interfaces with the type library inside this PC's wuapi.dll. Nothing
/// is searched, downloaded or installed.
/// </summary>
public partial class WuaContractTests
{
    [LibraryImport("oleaut32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int LoadTypeLibEx(string file, int regKind, out nint typeLib);

    [Fact]
    public void Every_generated_interface_matches_the_vtable_in_wuapi_dll()
    {
        const int RegKindNone = 2;
        Marshal.ThrowExceptionForHR(LoadTypeLibEx(Path.Combine(Environment.SystemDirectory, "wuapi.dll"), RegKindNone, out var pointer));
        var library = (ITypeLib)Marshal.GetObjectForIUnknown(pointer);
        Marshal.Release(pointer);

        var interfaces = typeof(IUpdateSession3).Assembly.GetTypes()
            .Where(t => t is { IsInterface: true, IsImport: true } && t.Namespace == typeof(IUpdateSession3).Namespace).ToList();
        Assert.True(interfaces.Count > 30);

        var compared = 0;
        var problems = new List<string>();
        foreach (var type in interfaces)
        {
            var guid = type.GUID;
            library.GetTypeInfoOfGuid(ref guid, out var info);
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).OrderBy(m => m.MetadataToken).ToList();
            var first = Marshal.GetStartComSlot(type);
            foreach (var (name, slot) in Slots(info))
            {
                // The runtime lays out a ComImport vtable in declaration order after IUnknown or IDispatch.
                var method = methods.ElementAtOrDefault(slot - first);
                if (method is null) problems.Add($"{type.Name}: nothing at slot {slot} ({name})");
                else if (!SameName(method.Name, name)) problems.Add($"{type.Name}: slot {slot} is {name}, generated {method.Name}");
                compared++;
            }
        }

        Assert.Empty(problems);
        Assert.True(compared > 200, $"Only {compared} members were compared.");
    }

    // Lists the interface's own members; inherited ones are checked on the interface that declares them.
    private static List<(string Name, int Slot)> Slots(ITypeInfo info)
    {
        info.GetTypeAttr(out var p);
        var attr = Marshal.PtrToStructure<TYPEATTR>(p);
        info.ReleaseTypeAttr(p);
        if (attr.typekind == TYPEKIND.TKIND_DISPATCH)
        {
            info.GetRefTypeOfImplType(-1, out var handle);
            info.GetRefTypeInfo(handle, out info);
            info.GetTypeAttr(out p);
            attr = Marshal.PtrToStructure<TYPEATTR>(p);
            info.ReleaseTypeAttr(p);
        }

        var result = new List<(string, int)>();
        for (var i = 0; i < attr.cFuncs; i++)
        {
            info.GetFuncDesc(i, out p);
            var function = Marshal.PtrToStructure<FUNCDESC>(p);
            info.ReleaseFuncDesc(p);
            info.GetDocumentation(function.memid, out var name, out _, out _, out _);
            var prefix = function.invkind switch { INVOKEKIND.INVOKE_PROPERTYGET => "get_", INVOKEKIND.INVOKE_PROPERTYPUT or INVOKEKIND.INVOKE_PROPERTYPUTREF => "set_", _ => "" };
            result.Add((prefix + name, function.oVft / nint.Size));
        }

        return result;
    }

    private static bool SameName(string generated, string native) =>
        string.Equals(generated.Replace("put_", "set_"), native, StringComparison.OrdinalIgnoreCase);

    [Fact]
    public async Task A_session_and_searcher_can_be_created_without_searching() => await Task.Run(() =>
    {
        var session = WuaInterop.CreateSession();
        Assert.Equal(WuaInterop.ClientId, WuaInterop.Take(session.ClientApplicationID));
        var searcher = session.CreateUpdateSearcher();
        Assert.False(searcher.IncludePotentiallySupersededUpdates);
        var collection = (IUpdateCollection)new UpdateCollection();
        Assert.Equal(0, collection.Count);
    }, TestContext.Current.CancellationToken);

    [Fact]
    public void Error_constants_match_the_published_win32_metadata()
    {
        (int Ours, int Published)[] pairs =
        [
            (WindowsUpdateErrors.NoService, HRESULT.WU_E_NO_SERVICE.Value),
            (WindowsUpdateErrors.OperationInProgress, HRESULT.WU_E_OPERATIONINPROGRESS.Value),
            (WindowsUpdateErrors.CallCancelled, HRESULT.WU_E_CALL_CANCELLED.Value),
            (WindowsUpdateErrors.InstallNotAllowed, HRESULT.WU_E_INSTALL_NOT_ALLOWED.Value),
            (WindowsUpdateErrors.NotApplicable, HRESULT.WU_E_NOT_APPLICABLE.Value),
            (WindowsUpdateErrors.ServiceStop, HRESULT.WU_E_SERVICE_STOP.Value),
            (WindowsUpdateErrors.NoConnection, HRESULT.WU_E_NO_CONNECTION.Value),
            (WindowsUpdateErrors.EulasDeclined, HRESULT.WU_E_EULAS_DECLINED.Value),
            (WindowsUpdateErrors.UserAccessDisabled, HRESULT.WU_E_USER_ACCESS_DISABLED.Value),
            (WindowsUpdateErrors.LegacyServer, HRESULT.WU_E_LEGACYSERVER.Value),
            (WindowsUpdateErrors.WuDisabled, HRESULT.WU_E_WU_DISABLED.Value),
            (WindowsUpdateErrors.InvalidCriteria, HRESULT.WU_E_INVALID_CRITERIA.Value),
            (WindowsUpdateErrors.PerMachineAccessDenied, HRESULT.WU_E_PER_MACHINE_UPDATE_ACCESS_DENIED.Value),
            (WindowsUpdateErrors.EndpointUnreachable, HRESULT.WU_E_PT_ENDPOINT_UNREACHABLE.Value),
            (WindowsUpdateErrors.HttpServiceUnavailable, HRESULT.WU_E_PT_HTTP_STATUS_SERVICE_UNAVAIL.Value),
            (WindowsUpdateErrors.NameNotResolved, HRESULT.WU_E_PT_WINHTTP_NAME_NOT_RESOLVED.Value),
            (WindowsUpdateErrors.RedirectorConnectPolicy, HRESULT.WU_E_REDIRECTOR_CONNECT_POLICY.Value),
            (WindowsUpdateErrors.UnknownService, HRESULT.WU_E_DS_UNKNOWNSERVICE.Value),
        ];
        Assert.All(pairs, p => Assert.Equal($"0x{p.Published:X8}", $"0x{p.Ours:X8}"));
    }

    [Fact]
    public void Unreadable_progress_is_unknown_and_not_an_error()
    {
        Assert.Equal(40, WuaPackageGateway.TryRead(() => 40));
        Assert.Null(WuaPackageGateway.TryRead(() => throw new System.Runtime.InteropServices.COMException()));
    }

    [Theory]
    [InlineData(0x80072EE7u, SearchStatus.Offline)]
    [InlineData(0x80072EFDu, SearchStatus.Offline)]
    [InlineData(0x8024402Cu, SearchStatus.Offline)]
    [InlineData(0x80070005u, SearchStatus.AccessDenied)]
    [InlineData(0x80240044u, SearchStatus.AccessDenied)]
    [InlineData(0x8024002Eu, SearchStatus.BlockedByPolicy)]
    [InlineData(0x80070422u, SearchStatus.ServiceUnavailable)]
    [InlineData(0x80240FFFu, SearchStatus.Failed)]
    public void Search_errors_are_classified(uint code, SearchStatus expected) =>
        Assert.Equal(expected, WindowsUpdateErrors.Classify(unchecked((int)code)));
}
