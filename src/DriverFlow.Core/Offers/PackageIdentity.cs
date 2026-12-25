using System.Globalization;

namespace DriverFlow.Core.Offers;

/// <summary>
/// The exact Windows Update package a decision was made about. A different revision is a different
/// package: it is never substituted for the one a person approved.
/// </summary>
public readonly record struct PackageIdentity(Guid UpdateId, int Revision) : IComparable<PackageIdentity>
{
    /// <summary>An entry of Microsoft's Update Catalog. The catalog shows no revision number, and Windows Update starts at 1.</summary>
    public static PackageIdentity ForCatalog(Guid id) => new(id, 0);
    public bool IsCatalog => Revision == 0;
    public bool IsValid => UpdateId != Guid.Empty && Revision >= 0;

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{UpdateId:D}/{Revision}");

    public static bool TryParse(string? text, out PackageIdentity identity)
    {
        identity = default;
        if (text is null) return false;
        var slash = text.IndexOf('/');
        if (slash != 36
            || !Guid.TryParseExact(text.AsSpan(0, slash), "D", out var id)
            || !int.TryParse(text.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
        {
            return false;
        }

        identity = new PackageIdentity(id, revision);
        return identity.IsValid;
    }

    public int CompareTo(PackageIdentity other)
    {
        var byId = UpdateId.CompareTo(other.UpdateId);
        return byId != 0 ? byId : Revision.CompareTo(other.Revision);
    }
}
