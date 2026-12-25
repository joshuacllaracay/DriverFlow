using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using DriverFlow.Core.Offers;
using DriverFlow.Core.Storage;
using Microsoft.Data.Sqlite;

namespace DriverFlow.Windows.Storage;

/// <summary>Settings, ignored revisions and history in one per-user SQLite file.</summary>
public sealed class SqliteUserStore(string path) : IUserStore
{
    private const int HistoryLimit = 2000;
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _connection = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _ready;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DriverFlow", "driverflow.db");

    public Task<AppSettings> LoadSettingsAsync() => RunAsync(db =>
    {
        if (GetValue(db, "settings") is not { } json) return new AppSettings();
        try { return JsonSerializer.Deserialize<AppSettings>(json, Json) ?? new AppSettings(); }
        catch (JsonException) { return new AppSettings(); }
    });

    public Task SaveSettingsAsync(AppSettings settings) => RunAsync(db => SetValue(db, "settings", JsonSerializer.Serialize(settings, Json)));

    public Task<IReadOnlyList<IgnoredPackage>> LoadIgnoredAsync() => RunAsync<IReadOnlyList<IgnoredPackage>>(db =>
    {
        using var command = Command(db, "SELECT identity, title, since FROM ignored ORDER BY since DESC");
        using var reader = command.ExecuteReader();
        var result = new List<IgnoredPackage>();
        while (reader.Read())
        {
            if (PackageIdentity.TryParse(reader.GetString(0), out var id)) result.Add(new(id, reader.GetString(1), ParseTime(reader.GetString(2))));
        }

        return result;
    });

    public Task IgnoreAsync(IgnoredPackage package) => RunAsync(db =>
        Execute(db, "INSERT OR REPLACE INTO ignored(identity, title, since) VALUES($a, $b, $c)", package.Identity.ToString(), package.Title, Time(package.Since)));

    public Task RestoreIgnoredAsync(PackageIdentity identity) => RunAsync(db => Execute(db, "DELETE FROM ignored WHERE identity = $a", identity.ToString()));

    public Task AddHistoryAsync(HistoryEntry entry) => RunAsync(db =>
    {
        using var transaction = db.BeginTransaction();
        Execute(db, "INSERT INTO history(at, kind, title, result, detail) VALUES($a, $b, $c, $d, $e)",
            Time(entry.When), entry.Kind.ToString(), entry.Title, entry.Result, entry.Detail);
        Execute(db, $"DELETE FROM history WHERE id <= (SELECT MAX(id) FROM history) - {HistoryLimit}");
        transaction.Commit();
    });

    public Task<IReadOnlyList<HistoryEntry>> LoadHistoryAsync(int limit) => RunAsync<IReadOnlyList<HistoryEntry>>(db =>
    {
        using var command = Command(db, "SELECT at, kind, title, result, detail FROM history ORDER BY id DESC LIMIT $a", limit);
        using var reader = command.ExecuteReader();
        var result = new List<HistoryEntry>();
        while (reader.Read())
        {
            if (Enum.TryParse<HistoryKind>(reader.GetString(1), out var kind))
                result.Add(new(ParseTime(reader.GetString(0)), kind, reader.GetString(2), reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4)));
        }

        return result;
    });

    public Task ClearHistoryAsync() => RunAsync(db =>
    {
        Execute(db, "DELETE FROM history");
        // Without these the deleted text would stay readable in the file and in its write-ahead log.
        Execute(db, "VACUUM");
        Execute(db, "PRAGMA wal_checkpoint(TRUNCATE)");
    });

    public Task<DateTimeOffset?> LoadLastSuccessfulScanAsync() => RunAsync<DateTimeOffset?>(db => GetValue(db, "lastScan") is { } text ? ParseTime(text) : null);
    public Task SaveLastSuccessfulScanAsync(DateTimeOffset when) => RunAsync(db => SetValue(db, "lastScan", Time(when)));

    private Task RunAsync(Action<SqliteConnection> work) => RunAsync<object?>(db => { work(db); return null; });

    private Task<T> RunAsync<T>(Func<SqliteConnection, T> work) => Task.Run(async () =>
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_ready) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var db = new SqliteConnection(_connection);
            db.Open();
            if (!_ready) Prepare(db);
            _ready = true;
            return work(db);
        }
        finally
        {
            _gate.Release();
        }
    });

    private static void Prepare(SqliteConnection db) => Execute(db, """
        PRAGMA journal_mode = WAL;
        CREATE TABLE IF NOT EXISTS value(key TEXT PRIMARY KEY, content TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS ignored(identity TEXT PRIMARY KEY, title TEXT NOT NULL, since TEXT NOT NULL) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS history(id INTEGER PRIMARY KEY AUTOINCREMENT, at TEXT NOT NULL, kind TEXT NOT NULL, title TEXT NOT NULL, result TEXT NOT NULL, detail TEXT);
        """);

    private static string? GetValue(SqliteConnection db, string key)
    {
        using var command = Command(db, "SELECT content FROM value WHERE key = $a", key);
        return command.ExecuteScalar() as string;
    }

    private static void SetValue(SqliteConnection db, string key, string content) =>
        Execute(db, "INSERT OR REPLACE INTO value(key, content) VALUES($a, $b)", key, content);

    private static void Execute(SqliteConnection db, string sql, params object?[] values)
    {
        using var command = Command(db, sql, values);
        command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object?[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + (char)('a' + i), values[i] ?? DBNull.Value);
        return command;
    }

    private static string Time(DateTimeOffset value) => value.ToString("O", CultureInfo.InvariantCulture);
    private static DateTimeOffset ParseTime(string value) => DateTimeOffset.ParseExact(value, "O", CultureInfo.InvariantCulture);
}
