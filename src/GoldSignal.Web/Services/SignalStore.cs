using System.Text.Json;
using System.Text.Json.Serialization;
using GoldSignal.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace GoldSignal.Web.Services;

/// <summary>Keeps every signal in a small SQLite file (data/goldsignal.db).</summary>
public sealed class SignalStore
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _connectionString;

    public SignalStore(IOptions<AppOptions> options)
    {
        Directory.CreateDirectory(options.Value.DataFolder);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(options.Value.DataFolder, "goldsignal.db"),
        }.ToString();

        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS signals (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                setup_key TEXT NOT NULL UNIQUE,
                created_utc TEXT NOT NULL,
                is_open INTEGER NOT NULL,
                json TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS ix_signals_open ON signals(is_open);
            """;
        cmd.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(_connectionString);
        db.Open();
        return db;
    }

    /// <summary>Saves a new signal. Returns false if this setup was already sent.</summary>
    public bool TryInsert(Signal s)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT OR IGNORE INTO signals (setup_key, created_utc, is_open, json) VALUES ($key, $created, $open, '{}');
            SELECT changes(), last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$key", s.SetupKey);
        cmd.Parameters.AddWithValue("$created", s.CreatedUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$open", s.IsOpen ? 1 : 0);
        using (var r = cmd.ExecuteReader())
        {
            r.Read();
            if (r.GetInt64(0) == 0) return false;
            s.Id = r.GetInt64(1);
        }
        Update(s);
        return true;
    }

    public void Update(Signal s)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "UPDATE signals SET is_open = $open, json = $json WHERE id = $id";
        cmd.Parameters.AddWithValue("$open", s.IsOpen ? 1 : 0);
        cmd.Parameters.AddWithValue("$json", JsonSerializer.Serialize(s, Json));
        cmd.Parameters.AddWithValue("$id", s.Id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Writes a consistent copy of the database to <paramref name="path"/> (safe while the bot is running).</summary>
    public void BackupTo(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "VACUUM INTO $path";
        cmd.Parameters.AddWithValue("$path", path);
        cmd.ExecuteNonQuery();
    }

    public List<Signal> GetOpen() => Query("SELECT json FROM signals WHERE is_open = 1 ORDER BY id");

    public List<Signal> GetRecent(int limit) => Query("SELECT json FROM signals ORDER BY id DESC LIMIT " + Math.Clamp(limit, 1, 1000));

    public Signal? Get(long id) => Query("SELECT json FROM signals WHERE id = " + id).FirstOrDefault();

    public List<Signal> GetAll() => Query("SELECT json FROM signals ORDER BY id");

    private List<Signal> Query(string sql)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var list = new List<Signal>();
        while (r.Read()) list.Add(JsonSerializer.Deserialize<Signal>(r.GetString(0), Json)!);
        return list;
    }
}
