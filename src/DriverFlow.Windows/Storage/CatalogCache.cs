using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace DriverFlow.Windows.Storage;

public interface ICatalogCache
{
    T? Get<T>(string address, TimeSpan maxAge) where T : class;
    void Put<T>(string address, T answer) where T : class;
}

/// <summary>
/// Remembers what the catalog answered, so that later scans ask only for the rest. It holds public package
/// data. Addresses are stored as hashes because they name this PC's hardware models. Losing it costs nothing,
/// so every error counts as "not remembered".
/// </summary>
public sealed class CatalogCache(string path) : ICatalogCache
{
    private static readonly TimeSpan KeepAtMost = TimeSpan.FromDays(30);
    private readonly string _connection = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
    private readonly Lock _gate = new();
    private bool _ready;

    public static string DefaultPath => Path.Combine(Path.GetDirectoryName(SqliteUserStore.DefaultPath)!, "catalog.db");

    public T? Get<T>(string address, TimeSpan maxAge) where T : class => Try(db =>
    {
        using var command = Command(db, "SELECT content FROM answer WHERE key = $a AND at > $b", Key<T>(address), Seconds(DateTimeOffset.UtcNow - maxAge));
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json) : null;
    });

    public void Put<T>(string address, T answer) where T : class => Try<object>(db =>
    {
        using var command = Command(db, "INSERT OR REPLACE INTO answer(key, at, content) VALUES($a, $b, $c)", Key<T>(address), Seconds(DateTimeOffset.UtcNow), JsonSerializer.Serialize(answer));
        command.ExecuteNonQuery();
        return null;
    });

    private T? Try<T>(Func<SqliteConnection, T?> work) where T : class
    {
        try
        {
            lock (_gate)
            {
                if (!_ready) Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                using var db = new SqliteConnection(_connection);
                db.Open();
                if (!_ready)
                {
                    using var prepare = Command(db, "PRAGMA journal_mode = WAL; CREATE TABLE IF NOT EXISTS answer(key TEXT PRIMARY KEY, at INTEGER NOT NULL, content TEXT NOT NULL) WITHOUT ROWID; DELETE FROM answer WHERE at < $a;", Seconds(DateTimeOffset.UtcNow - KeepAtMost));
                    prepare.ExecuteNonQuery();
                    _ready = true;
                }

                return work(db);
            }
        }
        catch (Exception ex) when (ex is SqliteException or IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private static SqliteCommand Command(SqliteConnection db, string sql, params object[] values)
    {
        var command = db.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue("$" + (char)('a' + i), values[i]);
        return command;
    }

    private static string Key<T>(string address) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"1|{typeof(T).Name}|{address.ToUpperInvariant()}")));
    private static long Seconds(DateTimeOffset time) => time.ToUnixTimeSeconds();
}
