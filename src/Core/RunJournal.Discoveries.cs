namespace Apap.Core;

public sealed record DiscoveryMeasurement(Discovery Item, int Quality, DiscoveryProof? Proof, bool Cleared = false);
public sealed record DiscoveryKey(long Id, long Stamp);
public sealed record DiscoveryContext(Discovery Item, long? RunId, string RouteName, string? Track);

public sealed partial class RunJournal
{
    private long _revision;
    public long DiscoveryRevision => Volatile.Read(ref _revision);

    public IEnumerable<DiscoveryMeasurement> ReadDiscoveries()
    {
        using var db = Open();
        var caught = new HashSet<string>(StringComparer.Ordinal);
        using (var lines = Query(db, "SELECT scope,line,id FROM line_events WHERE kind=$0 AND state=$1", Found, Caught))
        using (var rows = lines.ExecuteReader())
            while (rows.Read()) caught.Add(MarkOrigin(rows.GetString(0), rows.GetString(1), rows.GetInt64(2)));
        using var cmd = Query(db, """
            SELECT d.id,d.time,d.kind,d.x,d.y,d.map,d.origin,d.note,COALESCE(q.rank,0),p.proof,v.state,r.plugin,c.id FROM discoveries d
            LEFT JOIN discovery_cleared c ON c.id=d.id
            LEFT JOIN runs r ON r.id=CAST(substr(d.origin,instr(d.origin,':')+1) AS INTEGER)
              AND instr(d.origin,':')>0 AND (r.map_id=d.map OR r.map_id='')
            LEFT JOIN discovery_quality q ON q.id=d.id LEFT JOIN discovery_proof p ON p.id=d.id
            LEFT JOIN discovery_review v ON v.id=d.id
            ORDER BY COALESCE(q.rank,0) DESC,d.id
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var d = new Discovery(r.GetInt64(0), Local(r.GetInt64(1)), r.GetString(2),
                new(r.GetDouble(3), r.GetDouble(4)), r.GetString(5), r.GetString(6), r.GetString(7),
                r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? "" : r.GetString(11));
            if (d.Review == null && caught.Contains(d.Source)) d = d with { Review = Caught };
            var proof = r.IsDBNull(9) ? null : DiscoveryProof.Decode(r.GetString(9));
            yield return new(d, r.GetInt32(8), proof, !r.IsDBNull(12));
        }
    }

    // Keep the raw evidence and reviews used by deduplication, line holds and task selection.
    // Match the timestamp too, since SQLite may reuse an id after retention or a manual deletion.
    public int ClearDiscoveries(string map, DiscoveryKey[] keys, bool manual)
    {
        if (keys.Length == 0) return 0;
        using var db = Open();
        using var tx = db.BeginTransaction();
        var action = manual
            ? "DELETE FROM discoveries WHERE kind='discovery.manual' AND id IN targets"
            : "INSERT OR IGNORE INTO discovery_cleared SELECT id FROM discoveries WHERE kind<>'discovery.manual' AND id IN targets";
        using var cmd = Query(db, $"""
            WITH targets AS (
              SELECT d.id FROM json_each($0) k JOIN discoveries d ON d.id=json_extract(k.value,'$.Id')
              WHERE d.map=$1 AND d.time=json_extract(k.value,'$.Stamp')
            )
            {action};
            SELECT changes();
            """, System.Text.Json.JsonSerializer.Serialize(keys), map);
        cmd.Transaction = tx;
        int count = (int)(long)cmd.ExecuteScalar()!;
        if (count != keys.Length) throw new DataError("find.reviewFailed");
        tx.Commit();
        Interlocked.Increment(ref _revision);
        return count;
    }

    public bool ReviewDiscovery(long id, string map, string state)
    {
        if (state is not ("" or "falsePositive" or "caught")) return false;
        using var db = Open();
        using var cmd = Query(db, """
            INSERT INTO discovery_review(id,state)
            SELECT id,$2 FROM discoveries WHERE id=$0 AND map=$1
              AND kind IN ('discovery.special','discovery.egg','discovery.suspectSpecial','discovery.suspectEgg')
            ON CONFLICT(id) DO UPDATE SET state=excluded.state
            """, id, map, state);
        if (cmd.ExecuteNonQuery() != 1) return false;
        Interlocked.Increment(ref _revision);
        return true;
    }

    public DiscoveryContext? LookupDiscovery(Discovery item, long run)
    {
        using var db = Open();
        using var query = Query(db, """
            SELECT p.track, r.label FROM discoveries d
            LEFT JOIN discovery_proof p ON p.id=d.id
            LEFT JOIN runs r ON r.id=$2 AND (r.map_id=d.map OR r.map_id='')
            WHERE d.id=$0 AND d.map=$1 AND d.origin=$3
            """, item.Id, item.MapId, run, item.Source);
        using var row = query.ExecuteReader();
        if (!row.Read()) return null;
        return new(item, run, row.IsDBNull(1) ? "" : row.GetString(1), row.IsDBNull(0) ? null : row.GetString(0));
    }
}
