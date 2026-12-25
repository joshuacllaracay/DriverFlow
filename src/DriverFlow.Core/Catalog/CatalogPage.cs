using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace DriverFlow.Core.Catalog;

/// <summary>One line of a search in Microsoft's Update Catalog.</summary>
public sealed record CatalogRow(Guid Id, string Title, string Products, DateOnly? Date, string Version, long? Size);

/// <summary>What the catalog says about one package.</summary>
public sealed record CatalogDetails
{
    public required Guid Id { get; init; }
    public required string Title { get; init; }
    public required string Version { get; init; }
    public DateOnly? Date { get; init; }
    public string Architecture { get; init; } = "";
    public string? Provider { get; init; }
    public IReadOnlyList<string> HardwareIds { get; init; } = [];

    /// <summary>False when the page stops listing IDs, so a missing ID proves nothing.</summary>
    public bool HasAllHardwareIds => HardwareIds.Count < 300;
    public long? Size { get; init; }
    public bool MayRequestInput { get; init; }
    public bool MayRequireRestart { get; init; }
}

public sealed record CatalogFile(Uri Url, byte[] Sha256);

/// <summary>The catalog answered with something this version of DriverFlow does not understand.</summary>
public sealed class CatalogFormatException(string message) : Exception(message);

/// <summary>The catalog sent its usual page without an answer in it, as it does under load. Asking again later helps.</summary>
public sealed class CatalogBusyException() : Exception("Microsoft's Update Catalog is busy.");

/// <summary>
/// Reads the catalog's pages. The catalog has no programming interface, so this looks for a few fixed
/// element IDs and refuses a page without them instead of guessing.
/// </summary>
public static partial class CatalogPage
{
    /// <summary>The site shows this many results at a time.</summary>
    public const int PageSize = 25;
    private const int Timeout = 3000;

    [GeneratedRegex("""<tr id="(?<id>[0-9a-fA-F-]{36})_R(?<n>\d{1,3})".*?</tr>""", RegexOptions.Singleline | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Row();

    [GeneratedRegex("""<td[^>]*id="[0-9a-fA-F-]{36}_C(?<c>\d)_R\d{1,3}"[^>]*>(?<text>.*?)</td>""", RegexOptions.Singleline | RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Cell();

    [GeneratedRegex("""_originalSize">\s*(?<size>\d{1,14})\s*<""", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex OriginalSize();

    [GeneratedRegex("<[^>]*>", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex Space();

    [GeneratedRegex("""<div style="padding-bottom: 0\.3em;">(?<id>[^<]{3,300})</div>""", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex HardwareId();

    [GeneratedRegex("""downloadInformation\[\d+\]\.files\[(?<n>\d+)\]\.(?<key>url|sha256)\s*=\s*'(?<value>[^']*)'""", RegexOptions.CultureInvariant, Timeout)]
    private static partial Regex DownloadField();

    public static IReadOnlyList<CatalogRow> ParseSearch(string html)
    {
        var rows = new List<CatalogRow>();
        foreach (Match row in Row().Matches(html))
        {
            var cells = new Dictionary<int, string>();
            foreach (Match cell in Cell().Matches(row.Value)) cells[cell.Groups["c"].Value[0] - '0'] = cell.Groups["text"].Value;
            if (!Guid.TryParse(row.Groups["id"].Value, out var id) || !cells.TryGetValue(1, out var title) || !cells.TryGetValue(5, out var version)) continue;
            var size = cells.TryGetValue(6, out var sizes) && OriginalSize().Match(sizes) is { Success: true } s ? long.Parse(s.Groups["size"].Value, CultureInfo.InvariantCulture) : (long?)null;
            rows.Add(new(id, Text(title), Text(cells.GetValueOrDefault(2, "")), Date(Text(cells.GetValueOrDefault(4, ""))), Text(version), size));
        }

        if (rows.Count > 0 || html.Contains("catalogBody_noResultText", StringComparison.Ordinal)) return rows;
        // The heading repeats the search text even when the server skipped the search itself.
        throw html.Contains("catalogBody_searchString", StringComparison.Ordinal) && !html.Contains("catalogBody_updateMatches", StringComparison.Ordinal)
            ? new CatalogBusyException() : new CatalogFormatException("The search page was not understood.");
    }

    public static CatalogDetails ParseDetails(Guid id, string html)
    {
        var title = Field(html, "titleDiv");
        var version = Field(html, "versionDiv");
        if (title is null || version is null || !html.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase)) throw new CatalogFormatException("The details page was not understood.");
        var ids = html.IndexOf("""id="driverhwIDs""", StringComparison.Ordinal);
        var end = ids < 0 ? -1 : html.IndexOf("""id="driverupdateIDs""", ids, StringComparison.Ordinal);
        return new()
        {
            Id = id,
            Title = title,
            Version = version,
            Date = Date(Field(html, "versionDateDiv")),
            Architecture = Field(html, "archDiv") ?? "",
            Provider = Field(html, "driverProviderDiv"),
            Size = Size(Field(html, "sizeDiv")),
            HardwareIds = ids < 0 ? [] : [.. HardwareId().Matches(end < 0 ? html[ids..] : html[ids..end]).Select(m => Text(m.Groups["id"].Value)).Distinct(StringComparer.OrdinalIgnoreCase)],
            // Anything other than a clear "no" counts as a yes.
            MayRequestInput = !Is(Field(html, "userInputDiv"), "No"),
            MayRequireRestart = Field(html, "installBox")?.Contains("Never", StringComparison.OrdinalIgnoreCase) != true,
        };
    }

    /// <summary>Only complete entries count: an address without a checksum is left out.</summary>
    public static IReadOnlyList<CatalogFile> ParseDownload(string html)
    {
        var fields = DownloadField().Matches(html).ToLookup(m => m.Groups["n"].Value, m => (Key: m.Groups["key"].Value, Value: m.Groups["value"].Value));
        var files = new List<CatalogFile>();
        foreach (var file in fields)
        {
            var url = file.FirstOrDefault(f => f.Key == "url").Value;
            var hash = new byte[32];
            if (Uri.TryCreate(url, UriKind.Absolute, out var address)
                && Convert.TryFromBase64String(file.FirstOrDefault(f => f.Key == "sha256").Value ?? "", hash, out var length) && length == 32)
            {
                files.Add(new(address, hash));
            }
        }

        return files;
    }

    // Fields look like <div id="versionDiv">...<span>Version:</span> 1.2.3.4 </div>.
    private static string? Field(string html, string id)
    {
        var start = html.IndexOf($"id=\"{id}\"", StringComparison.Ordinal);
        if (start < 0 || (start = html.IndexOf('>', start)) < 0) return null;
        var end = html.IndexOf("</div>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0 || end - start > 8192) return null;
        var text = Text(html[(start + 1)..end]);
        var colon = id == "titleDiv" ? -1 : text.IndexOf(':');
        text = text[(colon + 1)..].Trim();
        return text.Length == 0 || Is(text, "n/a") ? null : text;
    }

    // "1178.7 MB"
    private static long? Size(string? text)
    {
        if (text?.Split(' ') is not [var number, var unit] || !double.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)) return null;
        var factor = unit.ToUpperInvariant() switch { "KB" => 1024.0, "MB" => 1024.0 * 1024, "GB" => 1024.0 * 1024 * 1024, "BYTES" => 1, _ => 0 };
        return factor > 0 && value * factor is > 0 and < 1e13 ? (long)(value * factor) : null;
    }

    private static string Text(string html) => Space().Replace(WebUtility.HtmlDecode(Tag().Replace(html, " ")), " ").Trim();
    private static DateOnly? Date(string? text) => DateOnly.TryParseExact(text, "M/d/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    private static bool Is(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
