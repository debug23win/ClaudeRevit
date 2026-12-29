using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ClaudeRevit.Services;

// Disk only. A new session key on reopen prevents reuse of a stale document.
internal sealed record IndexRow(long Id, string Uid, string Category, string Name, long TypeId, long LevelId,
    string Mark, double? Length, double? Area, double? Volume);
internal sealed record IndexQuery(string Action, string Source = "live", string Other = "", string Category = "",
    string Search = "", string Group = "", string Measure = "volume_m3", int Offset = 0, int Limit = 100,
    long? LevelId = null, long? TypeId = null);

internal sealed class ProjectIndex : IDisposable
{
    private readonly SqliteConnection db;
    private const string Fields = "id,uid,category,name,type_id,level_id,mark,length_m,area_m2,volume_m3";
    static ProjectIndex()
    {
#if !WINDOWS
        if (!OperatingSystem.IsWindows()) SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_sqlite3());
        else
#endif
            SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
    }
    internal ProjectIndex(string path)
    {
        db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 3 }.ToString());
        try
        {
            db.Open();
            using var setup = Sql("""
                PRAGMA cache_size=-2048; PRAGMA temp_store=FILE; PRAGMA mmap_size=0;
                PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL;
                CREATE TABLE IF NOT EXISTS rows_data(
                 src TEXT,id INTEGER,uid TEXT,category TEXT,name TEXT,type_id INTEGER,level_id INTEGER,
                 mark TEXT,length_m REAL,area_m2 REAL,volume_m3 REAL,PRIMARY KEY(src,id)) WITHOUT ROWID;
                CREATE TABLE IF NOT EXISTS versions(src TEXT PRIMARY KEY,rev INTEGER);
                """);
            setup.ExecuteNonQuery();
        }
        catch { db.Dispose(); throw; }
    }
    public void Dispose() => db.Dispose();
    private SqliteCommand Sql(string text, SqliteTransaction? tx = null)
    {
        var cmd = db.CreateCommand();
        cmd.CommandText = text;
        cmd.Transaction = tx;
        return cmd;
    }
    internal long Revision(string src)
    {
        using var q = Sql("SELECT rev FROM versions WHERE src=$src");
        q.Parameters.AddWithValue("$src", src);
        return q.ExecuteScalar() is long rev ? rev : -1;
    }
    internal void Sync(IEnumerable<IndexRow> rows, IEnumerable<long>? dirty, long revision, CancellationToken ct)
    {
        using var tx = db.BeginTransaction();
        using var remove = Sql("DELETE FROM rows_data WHERE src='live'" + (dirty == null ? "" : " AND id=$id"), tx);
        if (dirty == null) remove.ExecuteNonQuery();
        else
        {
            var id = remove.Parameters.Add("$id", SqliteType.Integer);
            foreach (var key in dirty) { ct.ThrowIfCancellationRequested(); id.Value = key; remove.ExecuteNonQuery(); }
        }
        using var insert = Sql("INSERT INTO rows_data VALUES('live',$id,$uid,$cat,$name,$type,$level,$mark,$len,$area,$vol)", tx);
        foreach (var field in new[] { "id", "uid", "cat", "name", "type", "level", "mark", "len", "area", "vol" })
            insert.Parameters.AddWithValue("$" + field, DBNull.Value);
        insert.Prepare();
        foreach (var r in rows)
        {
            ct.ThrowIfCancellationRequested();
            var p = insert.Parameters;
            p[0].Value = r.Id; p[1].Value = r.Uid; p[2].Value = r.Category; p[3].Value = r.Name;
            p[4].Value = r.TypeId; p[5].Value = r.LevelId; p[6].Value = r.Mark;
            p[7].Value = (object?)r.Length ?? DBNull.Value; p[8].Value = (object?)r.Area ?? DBNull.Value;
            p[9].Value = (object?)r.Volume ?? DBNull.Value;
            insert.ExecuteNonQuery();
        }
        using var version = Sql("INSERT OR REPLACE INTO versions VALUES('live',$r)", tx);
        version.Parameters.AddWithValue("$r", revision);
        version.ExecuteNonQuery();
        ct.ThrowIfCancellationRequested();
        tx.Commit();
    }
    internal string Read(IndexQuery q, long current, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rev = Revision(q.Source);
        if (rev < 0 || (q.Source == "live" && rev != current)) throw new InvalidOperationException("Index unavailable or stale. Sync first.");
        using var cmd = Sql("");
        void Bind(string key, object val) => cmd.Parameters.AddWithValue("$" + key, val);
        Bind("src", q.Source);
        string where = "src=$src";
        if (q.Category.Length > 0) { where += " AND category=$cat"; Bind("cat", q.Category); }
        if (q.Search.Length > 0) { where += " AND (instr(name,$s)>0 OR instr(mark,$s)>0)"; Bind("s", q.Search); }
        if (q.LevelId.HasValue) { where += " AND level_id=$l"; Bind("l", q.LevelId.Value); }
        if (q.TypeId.HasValue) { where += " AND type_id=$t"; Bind("t", q.TypeId.Value); }
        var source = $"SELECT {Fields} FROM rows_data WHERE {where}";
        string sql;
        long? otherRev = null;
        switch (q.Action)
        {
            case "save":
                var key = Guid.NewGuid().ToString("N");
                using (var tx = db.BeginTransaction())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT COUNT(*) FROM versions";
                    if ((long)cmd.ExecuteScalar()! >= 9) throw new InvalidOperationException("Eight snapshots retained. Drop an old one first.");
                    Bind("key", key); Bind("rev", rev);
                    cmd.CommandText = $"INSERT INTO rows_data SELECT $key,t.* FROM ({source}) t";
                    int count = cmd.ExecuteNonQuery();
                    cmd.CommandText = "INSERT INTO versions VALUES($key,$rev)";
                    cmd.ExecuteNonQuery();
                    ct.ThrowIfCancellationRequested();
                    tx.Commit();
                    return JsonSerializer.Serialize(new { result_id = key, count, revision = rev, stale = rev != current });
                }
            case "drop" when q.Source != "live":
                using (var tx = db.BeginTransaction())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM rows_data WHERE src=$src;DELETE FROM versions WHERE src=$src";
                    cmd.ExecuteNonQuery(); tx.Commit();
                    return JsonSerializer.Serialize(new { dropped = q.Source });
                }
            case "list": sql = "SELECT src,rev FROM versions ORDER BY rev,src"; break;
            case "query": case "export": sql = source + " ORDER BY id"; break;
            case "aggregate":
                if (q.Measure is not ("volume_m3" or "length_m" or "area_m2")) throw new ArgumentException("Unknown measure.");
                var groups = q.Group.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().ToArray();
                if (groups.Any(g => g is not ("category" or "level_id" or "type_id" or "mark" or "name"))) throw new ArgumentException("Unknown group.");
                var g = string.Join(",", groups);
                sql = $"SELECT {(g.Length == 0 ? "" : g + ",")}count(*) AS elements,count({q.Measure}) AS measured,sum({q.Measure}) AS total,avg({q.Measure}) AS mean,min({q.Measure}) AS minimum,max({q.Measure}) AS maximum FROM ({source})";
                if (g.Length > 0) sql += " GROUP BY " + g + " ORDER BY " + g;
                break;
            case "join":
            case "compare":
                otherRev = Revision(q.Other);
                if (otherRev < 0 || (q.Other == "live" && otherRev != current)) throw new InvalidOperationException("Second selection unavailable.");
                Bind("other", q.Other);
                var prefix = $"WITH a AS ({source}), b AS (SELECT {Fields} FROM rows_data WHERE src=$other) ";
                var changed = string.Join(" OR ", Fields.Split(',').Select(f => $"a.{f} IS NOT b.{f}"));
                sql = prefix + (q.Action == "join" ?
                    "SELECT a.*,b.mark AS other_mark,b.type_id AS other_type,b.volume_m3 AS other_volume FROM a JOIN b USING(id,uid) ORDER BY a.id" :
                    $"SELECT a.id,a.uid,CASE WHEN b.uid IS NULL THEN 'removed' ELSE 'modified' END AS change,a.mark AS old_mark,b.mark AS new_mark FROM a LEFT JOIN b USING(id,uid) WHERE {changed} UNION ALL SELECT b.id,b.uid,'added',NULL,b.mark FROM b LEFT JOIN a USING(id,uid) WHERE a.uid IS NULL ORDER BY 1");
                break;
            default: throw new ArgumentException("Unsupported action.");
        }
        int limit = Math.Clamp(q.Limit, 1, 200);
        int offset = Math.Clamp(q.Offset, 0, int.MaxValue - 201);
        cmd.CommandText = sql + (q.Action == "export" ? "" : $" LIMIT {limit + 1} OFFSET {offset}");
        using var reader = cmd.ExecuteReader();
        var keys = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        if (q.Action == "export")
        {
            var path = Path.Combine(Path.GetDirectoryName(db.DataSource)!, Guid.NewGuid().ToString("N") + ".csv");
            static string Cell(string s)
            {
                if (s.TrimStart().FirstOrDefault() is '=' or '-' or '+' or '@') s = "'" + s;
                return "\"" + s.Replace("\"", "\"\"") + "\"";
            }
            try
            {
                using var file = new StreamWriter(path, false, new UTF8Encoding(true));
                file.WriteLine(string.Join(";", keys));
                while (reader.Read())
                {
                    ct.ThrowIfCancellationRequested();
                    file.WriteLine(string.Join(";", keys.Select(k => Cell(Convert.ToString(reader[k], System.Globalization.CultureInfo.InvariantCulture) ?? ""))));
                }
                return JsonSerializer.Serialize(new { csv = path, revision = rev, stale = rev != current });
            }
            catch { File.Delete(path); throw; }
        }
        var rows = new List<object>();
        bool more = false;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (rows.Count == limit) { more = true; break; }
            rows.Add(keys.ToDictionary(k => k, k => reader[k] is DBNull ? null : reader[k]));
        }
        return JsonSerializer.Serialize(new
        {
            rows,
            revision = rev,
            current_revision = current,
            other_revision = otherRev,
            stale = rev != current || otherRev.HasValue && otherRev != current,
            next_offset = more ? (int?)(offset + limit) : null
        });
    }
}
