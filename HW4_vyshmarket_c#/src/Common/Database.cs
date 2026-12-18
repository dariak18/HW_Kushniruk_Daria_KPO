using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace VyshMarket.Common;

public sealed class Database(string path)
{
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            DefaultTimeout = 15
        }.ToString());
        connection.Open();
        return connection;
    }

    public void Initialize(string schema)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            CREATE TABLE IF NOT EXISTS outbox (
                seq INTEGER PRIMARY KEY,
                event_id TEXT NOT NULL UNIQUE,
                payload TEXT NOT NULL,
                sent INTEGER NOT NULL DEFAULT 0
            );
            CREATE INDEX IF NOT EXISTS outbox_pending ON outbox(seq) WHERE sent=0;
            CREATE TABLE IF NOT EXISTS inbox (
                event_id TEXT PRIMARY KEY, order_id TEXT NOT NULL
            );
            """ + "\n" + schema;
        command.ExecuteNonQuery();
    }

    public T Read<T>(Func<Session, T> action)
    {
        using var connection = Open();
        return action(new Session(connection, null));
    }

    public T Write<T>(Func<Session, T> action)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var result = action(new Session(connection, transaction));
        transaction.Commit();
        return result;
    }

    public void Write(Action<Session> action) => Write(db => { action(db); return true; });

    public List<(long Sequence, string Payload)> Pending() => Read(db => db.Query(
        "SELECT seq,payload FROM outbox WHERE sent=0 ORDER BY seq LIMIT 32",
        row => (row.GetInt64(0), row.GetString(1))));

    public void MarkSent(long seq) =>
        Write(db => db.Execute("UPDATE outbox SET sent=1 WHERE seq=$1", seq));
}

public sealed class Session(SqliteConnection connection, SqliteTransaction? transaction)
{
    private SqliteCommand Command(string sql, object?[] values)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        for (int i = 0; i < values.Length; i++)
            command.Parameters.AddWithValue($"${i + 1}", values[i] ?? DBNull.Value);
        return command;
    }

    public int Execute(string sql, params object?[] values)
    {
        using var command = Command(sql, values);
        return command.ExecuteNonQuery();
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params object?[] values)
    {
        using var command = Command(sql, values);
        using var rows = command.ExecuteReader();
        var result = new List<T>();
        while (rows.Read()) result.Add(map(rows));
        return result;
    }

    public bool Receive(IOrderEvent message) => Execute(
        "INSERT INTO inbox(event_id,order_id) VALUES ($1,$2) ON CONFLICT(event_id) DO NOTHING",
        message.EventId.ToString(), message.OrderId.ToString()) == 1;

    public void Enqueue<T>(T message) where T : IOrderEvent => Execute(
        "INSERT INTO outbox(event_id,payload) VALUES ($1,$2)",
        message.EventId.ToString(), JsonSerializer.Serialize(message));
}
