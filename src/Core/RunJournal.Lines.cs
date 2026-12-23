using Microsoft.Data.Sqlite;

namespace Apap.Core;

/// <summary>
/// Something that happened on one line of a task. A "found" event keeps the line from running again
/// until its window expires, it is resolved or forgotten. A "cleared" event
/// records a clear. A "cooldown" estimate is informational and cannot hold a line.
/// </summary>
public sealed record LineEvent(long Id, DateTimeOffset Time, string Scope, string Line, string Kind, string Note,
    WorldPoint? Position, string Image, string State);

public sealed partial class RunJournal
{
    public const string Found = "found", Cleared = "cleared", Caught = "caught", FalseAlarm = "false";
    public Func<string, long>? HoldSinceMs { get; init; }

    public void NoteCleared(string scope, string line, WorldPoint position) =>
        NoteSpot(scope, line, position, Cleared, "");

    public void NoteCooldown(string scope, string line, WorldPoint position, string note) =>
        NoteSpot(scope, line, position, "cooldown", note);

    private void NoteSpot(string scope, string line, WorldPoint position, string kind, string note)
    {
        long stamp = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        Enqueue(db => Execute(db, """
            INSERT INTO line_events(time,scope,line,kind,note,x,y,image,state) VALUES($0,$1,$2,$3,$4,$5,$6,'','')
            """, stamp, scope, line, kind, note, position.X, position.Y));
    }

    // Finds bypass the lossy telemetry queue. Keep the in-memory hold if storage fails.
    public bool FoundSpecial(string scope, string line, string kind, string note, WorldPoint? position, string image, string mapId)
    {
        long stamp = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        string key = scope + "\u001f" + line;
        lock (_held) (_opening ??= new(StringComparer.Ordinal)).Add(key);
        try
        {
            using var db = Open();
            using var tx = db.BeginTransaction();
            using var insert = Query(db, """
                INSERT INTO line_events(time,scope,line,kind,note,x,y,image,state) VALUES($0,$1,$2,$3,$4,$5,$6,$7,'')
                RETURNING id
                """, stamp, scope, line, Found, note, position?.X, position?.Y, image);
            insert.Transaction = tx;
            long id = (long)insert.ExecuteScalar()!;
            if (position is { } at)
            {
                using var mark = Query(db, """
                    INSERT INTO discoveries(time,kind,x,y,map,origin,note) VALUES($0,$1,$2,$3,$4,$5,$6)
                    """, stamp, kind, at.X, at.Y, mapId, MarkOrigin(scope, line, id), note);
                mark.Transaction = tx;
                mark.ExecuteNonQuery();
            }
            tx.Commit();
            lock (_held) _opening!.Remove(key);
            Interlocked.Increment(ref _revision);
            return true;
        }
        catch (SqliteException error)
        {
            _log.Add("storage.writeFailed", error.SqliteErrorCode.ToString());
            return false;
        }
    }

    /// <summary>The origin of the discovery mark that belongs to one event of a line.</summary>
    public static string MarkOrigin(string scope, string line, long eventId) => $"{scope}:{line}:{eventId}";

    // A false alarm, or an event nobody keeps any more, takes its mark along. A capture keeps it.
    private static void DropMark(SqliteConnection db, SqliteTransaction tx, long id)
    {
        using var command = Query(db, """
            DELETE FROM discoveries WHERE origin =
                (SELECT scope || ':' || line || ':' || id FROM line_events WHERE id=$0 AND kind=$1)
            """, id, Found);
        command.Transaction = tx;
        command.ExecuteNonQuery();
    }

    private readonly Lock _held = new();
    // Lines whose found record is still on its way to the database.
    private HashSet<string>? _opening;

    /// <summary>The newest events of a scope, or of one kind within it.</summary>
    public IReadOnlyList<LineEvent> LineEvents(string scope, string? kind = null, int limit = 200)
    {
        using var db = Open();
        using var command = Query(db, """
            SELECT e.id,e.time,e.scope,e.line,e.kind,e.note,e.x,e.y,e.image,
                CASE WHEN e.state<>'' THEN e.state WHEN v.state='caught' THEN 'caught'
                     WHEN v.state='falsePositive' THEN 'false' WHEN e.kind='found' AND e.time<$3 THEN 'expired' ELSE '' END
            FROM line_events e LEFT JOIN discoveries d ON e.kind='found' AND d.origin=e.scope||':'||e.line||':'||e.id
            LEFT JOIN discovery_review v ON v.id=d.id
            WHERE e.scope=$0 AND ($2 IS NULL OR e.kind=$2)
            ORDER BY e.time DESC,e.id DESC LIMIT $1
            """, scope, Math.Clamp(limit, 1, 2000), kind, HoldSinceMs?.Invoke(scope) ?? 0);
        using var rows = command.ExecuteReader();
        var result = new List<LineEvent>();
        while (rows.Read())
            result.Add(new(rows.GetInt64(0), DateTimeOffset.FromUnixTimeMilliseconds(rows.GetInt64(1)).ToLocalTime(),
                rows.GetString(2), rows.GetString(3), rows.GetString(4), rows.GetString(5),
                rows.IsDBNull(6) || rows.IsDBNull(7) ? null : new WorldPoint(rows.GetDouble(6), rows.GetDouble(7)),
                rows.GetString(8), rows.GetString(9)));
        return result;
    }

    /// <summary>
    /// Closes a found event: the line may run again. Only an open event can be resolved.
    /// A false alarm also removes the mark the find left in the discoveries.
    /// </summary>
    public bool ResolveLine(long id, string state)
    {
        if (state is not (Caught or FalseAlarm)) throw new DataError("error.command");
        using var db = Open();
        using var tx = db.BeginTransaction();
        using var command = Query(db, "UPDATE line_events SET state=$1 WHERE id=$0 AND kind=$2 AND state=''", id, state, Found);
        command.Transaction = tx;
        if (command.ExecuteNonQuery() <= 0) return false;
        if (state == FalseAlarm) DropMark(db, tx, id);
        tx.Commit();
        Interlocked.Increment(ref _revision);
        return true;
    }

    /// <summary>Removes an event and with it whatever it held, its mark included.</summary>
    public bool Forgetline(long id)
    {
        using var db = Open();
        using var tx = db.BeginTransaction();
        DropMark(db, tx, id);
        using var command = Query(db, "DELETE FROM line_events WHERE id=$0", id);
        command.Transaction = tx;
        if (command.ExecuteNonQuery() <= 0) return false;
        tx.Commit();
        Interlocked.Increment(ref _revision);
        return true;
    }

    /// <summary>Every line of the scope that has a found event nobody has resolved yet.</summary>
    public IReadOnlySet<string> OpenLines(string scope)
    {
        using var db = Open();
        using var command = Query(db, """
            SELECT DISTINCT e.line FROM line_events e
            LEFT JOIN discoveries d ON d.origin=e.scope||':'||e.line||':'||e.id
            LEFT JOIN discovery_review v ON v.id=d.id
            WHERE e.scope=$0 AND e.kind=$1 AND e.state='' AND e.time>=$2 AND COALESCE(v.state,'')=''
            """,
            scope, Found, HoldSinceMs?.Invoke(scope) ?? 0);
        using var rows = command.ExecuteReader();
        var result = new HashSet<string>(StringComparer.Ordinal);
        while (rows.Read()) result.Add(rows.GetString(0));
        lock (_held)
            if (_opening is { } opening)
                foreach (string pending in opening)
                    if (pending.StartsWith(scope + "\u001f", StringComparison.Ordinal)) result.Add(pending[(scope.Length + 1)..]);
        return result;
    }
}
