using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nexus.Core;

namespace Nexus.Persistence;

/// <summary>SQLite state store (WAL mode). One connection, serialised by a lock; every write commits immediately.</summary>
public sealed class SqliteStateStore : IStateStore, IDisposable
{
    private const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public SqliteStateStore(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _connection.Open();
        Execute("PRAGMA journal_mode=WAL;");
        Execute("PRAGMA synchronous=FULL;");
        Migrate();
    }

    public DesktopSnapshot? LoadBaseline()
    {
        lock (_gate)
        {
            using var command = Command("SELECT snapshot_json FROM baseline WHERE id = 1;");
            var json = command.ExecuteScalar() as string;
            return json is null ? null : JsonSerializer.Deserialize<DesktopSnapshot>(json, Json);
        }
    }

    public void SaveBaseline(DesktopSnapshot snapshot)
    {
        lock (_gate)
        {
            using var command = Command(
                "INSERT INTO baseline (id, snapshot_json, updated_at) VALUES (1, $json, $at) " +
                "ON CONFLICT(id) DO UPDATE SET snapshot_json = excluded.snapshot_json, updated_at = excluded.updated_at;");
            command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(snapshot, Json));
            command.Parameters.AddWithValue("$at", Now());
            command.ExecuteNonQuery();
        }
    }

    public long CreateSession(SessionRecord session)
    {
        lock (_gate)
        {
            using var command = Command(
                "INSERT INTO session (state, kind, client_name, client_id, started_at, ended_at, pre_session_json, dirty, failure_reason) " +
                "VALUES ($state, $kind, $clientName, $clientId, $startedAt, $endedAt, $pre, $dirty, $failure); SELECT last_insert_rowid();");
            BindSession(command, session);
            var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            session.Id = id;
            return id;
        }
    }

    public void UpdateSession(SessionRecord session)
    {
        lock (_gate)
        {
            using var command = Command(
                "UPDATE session SET state = $state, kind = $kind, client_name = $clientName, client_id = $clientId, started_at = $startedAt, " +
                "ended_at = $endedAt, pre_session_json = $pre, dirty = $dirty, failure_reason = $failure WHERE id = $id;");
            BindSession(command, session);
            command.Parameters.AddWithValue("$id", session.Id);
            command.ExecuteNonQuery();
        }
    }

    public SessionRecord? LoadLatestDirtySession() =>
        LoadOne("SELECT * FROM session WHERE dirty = 1 ORDER BY id DESC LIMIT 1;");

    public SessionRecord? LoadLatestSession() =>
        LoadOne("SELECT * FROM session ORDER BY id DESC LIMIT 1;");

    public void AppendEvent(long? sessionId, string kind, object? detail = null)
    {
        lock (_gate)
        {
            using var command = Command("INSERT INTO event_log (session_id, at, kind, detail_json) VALUES ($session, $at, $kind, $detail);");
            command.Parameters.AddWithValue("$session", (object?)sessionId ?? DBNull.Value);
            command.Parameters.AddWithValue("$at", Now());
            command.Parameters.AddWithValue("$kind", kind);
            command.Parameters.AddWithValue("$detail", detail is null ? DBNull.Value : (object)JsonSerializer.Serialize(detail, Json));
            command.ExecuteNonQuery();
        }
    }

    public NexusSettings LoadSettings()
    {
        lock (_gate)
        {
            using var command = Command("SELECT value FROM settings WHERE key = 'settings';");
            var json = command.ExecuteScalar() as string;
            return json is null ? new NexusSettings() : JsonSerializer.Deserialize<NexusSettings>(json, Json) ?? new NexusSettings();
        }
    }

    public void SaveSettings(NexusSettings settings)
    {
        lock (_gate)
        {
            using var command = Command(
                "INSERT INTO settings (key, value) VALUES ('settings', $value) ON CONFLICT(key) DO UPDATE SET value = excluded.value;");
            command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(settings, Json));
            command.ExecuteNonQuery();
        }
    }

    /// <summary>Recent events, newest first, for diagnostics export.</summary>
    public IReadOnlyList<(long Id, long? SessionId, string At, string Kind, string? Detail)> LoadEvents(int limit)
    {
        lock (_gate)
        {
            using var command = Command("SELECT id, session_id, at, kind, detail_json FROM event_log ORDER BY id DESC LIMIT $limit;");
            command.Parameters.AddWithValue("$limit", limit);
            using var reader = command.ExecuteReader();
            var events = new List<(long, long?, string, string, string?)>();
            while (reader.Read())
            {
                events.Add((
                    reader.GetInt64(0),
                    reader.IsDBNull(1) ? (long?)null : reader.GetInt64(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? (string?)null : reader.GetString(4)));
            }

            return events;
        }
    }

    public void Dispose() => _connection.Dispose();

    private SessionRecord? LoadOne(string sql)
    {
        lock (_gate)
        {
            using var command = Command(sql);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            string? Text(string column) => reader.IsDBNull(reader.GetOrdinal(column)) ? null : reader.GetString(reader.GetOrdinal(column));

            var pre = Text("pre_session_json");
            var ended = Text("ended_at");
            return new SessionRecord
            {
                Id = reader.GetInt64(reader.GetOrdinal("id")),
                State = Enum.TryParse<SessionState>(Text("state"), out var state) ? state : SessionState.Dirty,
                Kind = Text("kind") ?? "stream",
                ClientName = Text("client_name"),
                ClientId = Text("client_id"),
                StartedAt = DateTimeOffset.Parse(Text("started_at") ?? Now(), CultureInfo.InvariantCulture),
                EndedAt = ended is null ? (DateTimeOffset?)null : DateTimeOffset.Parse(ended, CultureInfo.InvariantCulture),
                PreSession = pre is null ? null : JsonSerializer.Deserialize<DesktopSnapshot>(pre, Json),
                Dirty = reader.GetInt64(reader.GetOrdinal("dirty")) != 0,
                FailureReason = Text("failure_reason"),
            };
        }
    }

    private static void BindSession(SqliteCommand command, SessionRecord session)
    {
        command.Parameters.AddWithValue("$state", session.State.ToString());
        command.Parameters.AddWithValue("$kind", session.Kind);
        command.Parameters.AddWithValue("$clientName", (object?)session.ClientName ?? DBNull.Value);
        command.Parameters.AddWithValue("$clientId", (object?)session.ClientId ?? DBNull.Value);
        command.Parameters.AddWithValue("$startedAt", session.StartedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$endedAt", session.EndedAt is { } ended ? (object)ended.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value);
        command.Parameters.AddWithValue("$pre", session.PreSession is null ? DBNull.Value : (object)JsonSerializer.Serialize(session.PreSession, Json));
        command.Parameters.AddWithValue("$dirty", session.Dirty ? 1 : 0);
        command.Parameters.AddWithValue("$failure", (object?)session.FailureReason ?? DBNull.Value);
    }

    private void Migrate()
    {
        long version;
        using (var command = Command("PRAGMA user_version;"))
        {
            version = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (version < 1)
        {
            using var transaction = _connection.BeginTransaction();
            Execute("""
                CREATE TABLE IF NOT EXISTS baseline (
                    id INTEGER PRIMARY KEY CHECK (id = 1),
                    snapshot_json TEXT NOT NULL,
                    updated_at TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS session (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    state TEXT NOT NULL,
                    kind TEXT NOT NULL DEFAULT 'stream',
                    client_name TEXT,
                    client_id TEXT,
                    started_at TEXT NOT NULL,
                    ended_at TEXT,
                    pre_session_json TEXT,
                    dirty INTEGER NOT NULL DEFAULT 0,
                    failure_reason TEXT);
                CREATE INDEX IF NOT EXISTS ix_session_dirty ON session (dirty, id);
                CREATE TABLE IF NOT EXISTS event_log (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id INTEGER,
                    at TEXT NOT NULL,
                    kind TEXT NOT NULL,
                    detail_json TEXT);
                CREATE TABLE IF NOT EXISTS settings (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL);
                """, transaction);
            Execute($"PRAGMA user_version = {SchemaVersion};", transaction);
            transaction.Commit();
        }
    }

    private SqliteCommand Command(string sql, SqliteTransaction? transaction = null)
    {
        var command = _connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        return command;
    }

    private void Execute(string sql, SqliteTransaction? transaction = null)
    {
        using var command = Command(sql, transaction);
        command.ExecuteNonQuery();
    }

    private static string Now() => DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
}
