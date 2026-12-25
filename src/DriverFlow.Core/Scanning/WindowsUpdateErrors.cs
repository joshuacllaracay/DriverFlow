namespace DriverFlow.Core.Scanning;

/// <summary>
/// Windows Update Agent HRESULTs this app explains. The values are checked against Microsoft's
/// published Win32 metadata by WindowsUpdateErrorTests.
/// </summary>
public static class WindowsUpdateErrors
{
    public const int NoService = unchecked((int)0x80240001);
    public const int OperationInProgress = unchecked((int)0x80240009);
    public const int CallCancelled = unchecked((int)0x8024000B);
    public const int InstallNotAllowed = unchecked((int)0x80240016);
    public const int NotApplicable = unchecked((int)0x80240017);
    public const int ServiceStop = unchecked((int)0x8024001E);
    public const int NoConnection = unchecked((int)0x8024001F);
    public const int EulasDeclined = unchecked((int)0x80240023);
    public const int UserAccessDisabled = unchecked((int)0x80240025);
    public const int LegacyServer = unchecked((int)0x8024002B);
    public const int WuDisabled = unchecked((int)0x8024002E);
    public const int InvalidCriteria = unchecked((int)0x80240032);
    public const int PerMachineAccessDenied = unchecked((int)0x80240044);
    public const int EndpointUnreachable = unchecked((int)0x80240438);
    public const int HttpServiceUnavailable = unchecked((int)0x80244022);
    public const int NameNotResolved = unchecked((int)0x8024402C);
    public const int RedirectorConnectPolicy = unchecked((int)0x8024500C);
    public const int UnknownService = unchecked((int)0x80248014);

    private const int AccessDenied = unchecked((int)0x80070005);
    private const int ServiceDisabled = unchecked((int)0x80070422);
    private const int ServiceNotActive = unchecked((int)0x80070426);
    private const int DiskFull = unchecked((int)0x80070070);
    private const int InstallRestartRequired = unchecked((int)0x80070BC2);
    private const int SignatureRejected = unchecked((int)0x800B0109);
    private const int NoSignature = unchecked((int)0x800B0100);

    public static SearchStatus Classify(int hresult) => hresult switch
    {
        AccessDenied or PerMachineAccessDenied => SearchStatus.AccessDenied,
        UserAccessDisabled or WuDisabled or RedirectorConnectPolicy => SearchStatus.BlockedByPolicy,
        ServiceDisabled or ServiceNotActive or NoService or ServiceStop or LegacyServer or UnknownService or HttpServiceUnavailable
            => SearchStatus.ServiceUnavailable,
        NoConnection or NameNotResolved or EndpointUnreachable => SearchStatus.Offline,
        CallCancelled => SearchStatus.Cancelled,
        _ when IsWinInetConnectivity(hresult) => SearchStatus.Offline,
        _ => SearchStatus.Failed,
    };

    /// <summary>One actionable sentence for an install or download failure.</summary>
    public static string Describe(int hresult) => hresult switch
    {
        0 => "Completed.",
        AccessDenied or PerMachineAccessDenied => "Windows denied access to this update.",
        UserAccessDisabled or WuDisabled or RedirectorConnectPolicy => "Your organization's policy blocks Windows Update on this PC.",
        ServiceDisabled or ServiceNotActive or NoService or ServiceStop => "The Windows Update service is not running.",
        InstallNotAllowed => "Another installation is running, or Windows needs a restart first.",
        OperationInProgress => "Windows Update is already working on something else. Try again when it finishes.",
        NotApplicable => "Windows says this package no longer applies to this PC.",
        EulasDeclined => "The license terms were not accepted.",
        CallCancelled => "The operation was cancelled.",
        DiskFull => "There is not enough free disk space.",
        InstallRestartRequired => "Restart Windows to finish an earlier installation, then try again.",
        SignatureRejected or NoSignature => "Windows rejected the package because its signature could not be verified.",
        _ when Classify(hresult) == SearchStatus.Offline => "Windows Update could not be reached. Check the internet connection.",
        _ => "Windows Update reported an error.",
    };

    // WININET / WinHTTP transport errors: HRESULT_FROM_WIN32(12000..12175).
    private static bool IsWinInetConnectivity(int hresult) =>
        unchecked((uint)hresult) is >= 0x80072EE0 and <= 0x80072F8F;
}
