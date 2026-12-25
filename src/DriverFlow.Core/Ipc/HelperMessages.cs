using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using DriverFlow.Core.Backup;
using DriverFlow.Core.Installation;
using DriverFlow.Core.Offers;

namespace DriverFlow.Core.Ipc;

/// <summary>
/// Everything that may cross between the app and the elevated helper. There is deliberately no
/// message that carries a path, URL, command line or search expression.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(HelloMessage), "hello")]
[JsonDerivedType(typeof(InstallMessage), "install")]
[JsonDerivedType(typeof(BackupMessage), "backup")]
[JsonDerivedType(typeof(RestoreMessage), "restore")]
[JsonDerivedType(typeof(CancelMessage), "cancel")]
[JsonDerivedType(typeof(StageMessage), "stage")]
[JsonDerivedType(typeof(ProgressMessage), "progress")]
[JsonDerivedType(typeof(InstallResultMessage), "installResult")]
[JsonDerivedType(typeof(BackupResultMessage), "backupResult")]
[JsonDerivedType(typeof(RestoreResultMessage), "restoreResult")]
public abstract record HelperMessage
{
    /// <summary>Explains what is wrong with the content, or null when it is acceptable.</summary>
    public virtual string? Validate() => null;
}

public sealed record HelloMessage(int Protocol, string Nonce) : HelperMessage
{
    public const int CurrentProtocol = 2;
    public override string? Validate() => Nonce is { Length: 64 } && Nonce.All(char.IsAsciiHexDigitLower) ? null : "Bad nonce.";
}

public sealed record InstallMessage(InstallRequest Request) : HelperMessage
{
    public override string? Validate() => Request.Validate();
}

public sealed record BackupMessage(bool AllThirdParty, IReadOnlyList<string> PublishedNames) : HelperMessage
{
    public override string? Validate() =>
        AllThirdParty ? PublishedNames.Count == 0 ? null : "Choose either all packages or named ones."
        : PublishedNames.Count is 0 or > BackupRules.MaxPackages ? "The number of packages is out of range."
        : PublishedNames.All(BackupRules.IsPublishedInfName) ? null : "A package name is not valid.";
}

public sealed record RestoreMessage(Guid BackupId, IReadOnlyList<string> PublishedNames) : HelperMessage
{
    public override string? Validate() =>
        BackupId == Guid.Empty ? "The backup is not valid."
        : PublishedNames.Count is 0 or > BackupRules.MaxPackages ? "The number of packages is out of range."
        : PublishedNames.All(BackupRules.IsPublishedInfName) ? null : "A package name is not valid.";
}

public sealed record CancelMessage : HelperMessage;
public sealed record StageMessage(InstallStage Stage) : HelperMessage;
public sealed record ProgressMessage(PackageProgress Progress) : HelperMessage;
public sealed record InstallResultMessage(InstallOutcome Outcome) : HelperMessage;
public sealed record BackupResultMessage(BackupOutcome Outcome) : HelperMessage;
public sealed record RestoreResultMessage(RestoreOutcome Outcome) : HelperMessage;

public sealed class ProtocolException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed class PackageIdentityConverter : JsonConverter<PackageIdentity>
{
    public override PackageIdentity Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && PackageIdentity.TryParse(reader.GetString(), out var id)
            ? id : throw new JsonException("Package identity expected.");

    public override void Write(Utf8JsonWriter writer, PackageIdentity value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

/// <summary>Length-prefixed JSON frames with a hard size limit and no tolerance for unknown content.</summary>
public sealed class MessageChannel(Stream stream) : IDisposable
{
    public const int MaxFrame = 1024 * 1024;
    private readonly SemaphoreSlim _writing = new(1, 1);

    private static readonly JsonSerializerOptions Json = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 12,
        Converters = { new PackageIdentityConverter(), new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    public async Task WriteAsync(HelperMessage message, CancellationToken token)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        if (body.Length > MaxFrame) throw new ProtocolException("The message is too large.");
        var frame = new byte[body.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await _writing.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await stream.WriteAsync(frame, token).ConfigureAwait(false);
            await stream.FlushAsync(token).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Returns null when the other side closed the connection between messages.</summary>
    public async Task<HelperMessage?> ReadAsync(CancellationToken token)
    {
        var header = new byte[4];
        var got = await stream.ReadAtLeastAsync(header, 4, throwOnEndOfStream: false, token).ConfigureAwait(false);
        if (got == 0) return null;
        if (got < 4) throw new ProtocolException("The connection closed in the middle of a message.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is <= 0 or > MaxFrame) throw new ProtocolException("The message size is not valid.");

        var body = new byte[length];
        try
        {
            await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
            var message = JsonSerializer.Deserialize<HelperMessage>(body, Json) ?? throw new ProtocolException("The message is empty.");
            return message.Validate() is { } problem ? throw new ProtocolException(problem) : message;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or EndOfStreamException)
        {
            throw new ProtocolException("The message could not be understood.", ex);
        }
    }

    public void Dispose() => _writing.Dispose();
}
