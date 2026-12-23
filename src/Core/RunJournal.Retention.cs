using System.Text.Json;

namespace Apap.Core;

public sealed partial class RunJournal
{
    private long _retentionRevision;
    public long RetentionRevision => Volatile.Read(ref _retentionRevision);

    // Serialize with Begin/Finish and discovery writes. A queue can contain several plugins
    // sharing a batch id, and even unstarted jobs have a saved plan at their own slot.
    public void ExpireHistory(string plugin, IReadOnlyList<string> kinds, int days, DateTimeOffset now)
    {
        if (days <= 0) return;
        long cutoff = now.AddDays(-days).ToUnixTimeMilliseconds();
        Enqueue(db =>
        {
            using var tx = db.BeginTransaction();
            // ExecuteNonQuery can carry the last DML count into a CREATE/DROP statement.
            // Compare this writer's total before and after the transaction instead.
            using var changes = Query(db, "SELECT total_changes()");
            changes.Transaction = tx;
            long before = (long)changes.ExecuteScalar()!;
            using var cmd = Query(db, """
                CREATE TEMP TABLE expired_batches(id INTEGER PRIMARY KEY);
                INSERT INTO expired_batches
                SELECT b.id FROM batches b
                WHERE b.plugin=$0 AND b.closed<>0 AND b.started<$1
                  AND NOT EXISTS (
                    SELECT 1 FROM runs r WHERE r.plugin=b.plugin AND r.batch=b.id
                      AND (r.status='task.running' OR r.started+max(r.duration,0)>=$1));

                CREATE TEMP TABLE expired_runs(id INTEGER PRIMARY KEY);
                INSERT INTO expired_runs
                SELECT r.id FROM runs r
                WHERE r.plugin=$0 AND r.status<>'task.running' AND r.started+max(r.duration,0)<$1
                  AND (r.batch=0 OR r.batch IN expired_batches OR NOT EXISTS (
                    SELECT 1 FROM batches b WHERE b.id=r.batch AND b.plugin=r.plugin));

                -- Legacy observations may have no surviving run. Require an exact numeric
                -- origin and protect other plugins that shared the scanner's origin prefix.
                DELETE FROM discoveries
                WHERE time<$1 AND kind IN (SELECT value FROM json_each($2))
                  AND origin=$0||':'||CAST(substr(origin,length($0)+2) AS INTEGER)
                  AND NOT EXISTS (
                    SELECT 1 FROM runs r WHERE r.id=CAST(substr(origin,length($0)+2) AS INTEGER)
                      AND (r.plugin<>$0 OR r.status='task.running'));

                DELETE FROM samples WHERE run IN expired_runs;
                DELETE FROM completions WHERE run IN expired_runs;
                DELETE FROM module_log WHERE attempt IN expired_runs;
                DELETE FROM runs WHERE id IN expired_runs;
                DELETE FROM batch_plans WHERE (batch,slot) IN (
                    SELECT b.id, json_extract(job.value,'$.Index')
                    FROM batches b, json_each(b.selection) job
                    WHERE b.plugin=$0 AND b.id IN expired_batches);
                DELETE FROM batches WHERE plugin=$0 AND id IN expired_batches;
                DROP TABLE expired_runs;
                DROP TABLE expired_batches;
                """, plugin, cutoff, JsonSerializer.Serialize(kinds));
            cmd.Transaction = tx;
            cmd.ExecuteNonQuery();
            bool changed = (long)changes.ExecuteScalar()! != before;
            tx.Commit();
            if (!changed) return;
            Interlocked.Increment(ref _revision);
            Interlocked.Increment(ref _retentionRevision);
            _log.Add("storage.historyExpired", days.ToString());
        });
    }
}
