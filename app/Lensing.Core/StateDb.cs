using System.IO;
using Microsoft.Data.Sqlite;

namespace Lensing.App;

/// <summary>tasks 表的一行：可查询的常用列 + data 列（完整任务 JSON，敏感字段仍是 DPAPI 密文）。</summary>
public sealed class TaskRow
{
    public int Id { get; set; }
    public int Pos { get; set; }
    public string State { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string OutputPath { get; set; } = "";
    public double Done { get; set; }
    public double Total { get; set; }
    public string Sha256 { get; set; } = "";
    public double Seconds { get; set; }
    public string Message { get; set; } = "";
    public string Data { get; set; } = "";
}

/// <summary>
/// SQLite 状态库（程序目录的 Lensing.db）：settings（键值，令牌/Cookie 等仍是 DPAPI 密文）、
/// tasks（一行一个任务）、meta（一次迁移标记等）。WAL + synchronous=NORMAL + busy_timeout，
/// 界面/API/后台计时器可并发读写；schema 版本记在 PRAGMA user_version，按版本逐级迁移。
/// </summary>
public static class StateDb
{
    public const int SchemaVersion = 1;
    public const string SettingsMigratedKey = "migrated.settings";
    public const string TasksMigratedKey = "migrated.tasks";

    public static string DbPath => Path.Combine(CoreEnv.AppDir, "Lensing.db");

    private static readonly object InitGate = new();
    private static string _readyPath = "";

    private static string ConnectionString => new SqliteConnectionStringBuilder
    {
        DataSource = DbPath,
        Mode = SqliteOpenMode.ReadWriteCreate,
        Cache = SqliteCacheMode.Private,
        Pooling = true,
        DefaultTimeout = 5
    }.ToString();

    private static SqliteConnection Open()
    {
        var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    private static void Exec(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static object? Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private sealed class StateCorruptException : Exception
    {
        public StateCorruptException(string message) : base(message) { }
    }

    private static bool IsCorruption(Exception ex)
    {
        if (ex is StateCorruptException) return true;
        if (ex is SqliteException se)
        {
            int code = se.SqliteErrorCode & 0xFF;
            return code == 11 || code == 26; // SQLITE_CORRUPT / SQLITE_NOTADB
        }
        return false;
    }

    /// <summary>把损坏的库（含 WAL/SHM）改名成 Lensing.db.bad[-时间] 留作取证/排查，再重建新库。</summary>
    private static string BackupCorruptDb(string path)
    {
        string backup = path + ".bad";
        if (File.Exists(backup) || File.Exists(backup + "-wal") || File.Exists(backup + "-shm"))
            backup = path + ".bad-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                string src = path + suffix;
                if (File.Exists(src)) File.Move(src, backup + suffix, false);
            }
            catch
            {
                // If the corrupt file cannot be moved, make sure a fresh DB can still be created.
                try { if (File.Exists(path + suffix)) File.Delete(path + suffix); } catch { }
            }
        }
        return backup;
    }

    public static void EnsureInitialized()
    {
        string path = DbPath;
        if (Volatile.Read(ref _readyPath) == path && File.Exists(path)) return;
        lock (InitGate)
        {
            if (Volatile.Read(ref _readyPath) == path && File.Exists(path)) return;
            try
            {
                InitializeCore(path);
            }
            catch (Exception ex) when (IsCorruption(ex))
            {
                // 状态库损坏：先备份原文件（绝不静默删掉），再重建一个新库，免得任务/设置从此打不开。
                SqliteConnection.ClearAllPools();
                string backup = BackupCorruptDb(path);
                string note = "state db corrupt: " + ex.Message + "; backed up to " +
                              Path.GetFileName(backup) + ", recreating";
                CoreEnv.Log(note);
                AppLog.Error("storage", note, ex);
                InitializeCore(path);
            }
            Volatile.Write(ref _readyPath, path);
        }
    }

    private static void InitializeCore(string path)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        using var conn = new SqliteConnection(ConnectionString);
        conn.Open();
        Exec(conn, "PRAGMA journal_mode=WAL;");
        Exec(conn, "PRAGMA synchronous=NORMAL;");
        Exec(conn, "PRAGMA busy_timeout=5000;");
        int version = Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"));
        if (version > SchemaVersion)
            throw new InvalidOperationException(
                "Lensing.db 的 schema 版本 v" + version + " 比当前程序支持的 v" + SchemaVersion + " 新");
        if (version >= 1)
        {
            string quick = Convert.ToString(Scalar(conn, "PRAGMA quick_check;")) ?? "";
            if (!quick.Equals("ok", StringComparison.OrdinalIgnoreCase))
                throw new StateCorruptException("PRAGMA quick_check: " + quick);
        }
        if (version < 1)
        {
            using (var tx = conn.BeginTransaction())
            {
                Exec(conn, "CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);", tx);
                Exec(conn, "CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);", tx);
                Exec(conn, @"CREATE TABLE IF NOT EXISTS tasks(
                    id INTEGER PRIMARY KEY,
                    pos INTEGER NOT NULL,
                    state TEXT NOT NULL,
                    name TEXT NOT NULL,
                    url TEXT NOT NULL,
                    output_path TEXT NOT NULL DEFAULT '',
                    done REAL NOT NULL DEFAULT 0,
                    total REAL NOT NULL DEFAULT 0,
                    sha256 TEXT NOT NULL DEFAULT '',
                    seconds REAL NOT NULL DEFAULT 0,
                    message TEXT NOT NULL DEFAULT '',
                    data TEXT NOT NULL,
                    updated_at TEXT NOT NULL);", tx);
                Exec(conn, "CREATE INDEX IF NOT EXISTS idx_tasks_pos ON tasks(pos);", tx);
                Exec(conn, "INSERT OR REPLACE INTO meta(key, value) VALUES('created_with', '" +
                    CoreEnv.Version.Replace("'", "") + "');", tx);
                tx.Commit();
            }
            Exec(conn, "PRAGMA user_version=" + SchemaVersion + ";");
        }
    }

    // ----- meta -----------------------------------------------------------

    public static string? GetMeta(string key)
    {
        EnsureInitialized();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM meta WHERE key=$k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public static void SetMeta(string key, string value)
    {
        EnsureInitialized();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value ?? "");
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // ----- settings -------------------------------------------------------

    public static Dictionary<string, string> LoadSettings()
    {
        EnsureInitialized();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT key, value FROM settings;";
        using var r = cmd.ExecuteReader();
        while (r.Read()) map[r.GetString(0)] = r.GetString(1);
        return map;
    }

    /// <summary>按 key 写入/更新；不在 values 里的旧 key（CLI 专用选项、未来版本字段）原样保留。</summary>
    public static void SaveSettings(IReadOnlyDictionary<string, string> values)
    {
        EnsureInitialized();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        foreach (var pair in values)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value;";
            cmd.Parameters.AddWithValue("$k", pair.Key);
            cmd.Parameters.AddWithValue("$v", pair.Value ?? "");
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ----- tasks ----------------------------------------------------------

    public static List<TaskRow> LoadTaskRows()
    {
        EnsureInitialized();
        var list = new List<TaskRow>();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, pos, state, name, url, output_path, done, total, sha256, seconds, message, data " +
                          "FROM tasks ORDER BY pos, id;";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new TaskRow
            {
                Id = r.GetInt32(0),
                Pos = r.GetInt32(1),
                State = r.GetString(2),
                Name = r.GetString(3),
                Url = r.GetString(4),
                OutputPath = r.GetString(5),
                Done = r.GetDouble(6),
                Total = r.GetDouble(7),
                Sha256 = r.GetString(8),
                Seconds = r.GetDouble(9),
                Message = r.GetString(10),
                Data = r.GetString(11)
            });
        }
        return list;
    }

    /// <summary>整体替换任务表（单事务，崩溃不会留下半份列表）。</summary>
    public static void SaveTaskRows(IEnumerable<TaskRow> rows)
    {
        EnsureInitialized();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM tasks;";
            del.ExecuteNonQuery();
        }
        string stamp = DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");
        foreach (var row in rows)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO tasks(id, pos, state, name, url, output_path, done, total, sha256, seconds, message, data, updated_at) " +
                              "VALUES($id, $pos, $state, $name, $url, $out, $done, $total, $sha, $sec, $msg, $data, $at);";
            cmd.Parameters.AddWithValue("$id", row.Id);
            cmd.Parameters.AddWithValue("$pos", row.Pos);
            cmd.Parameters.AddWithValue("$state", row.State);
            cmd.Parameters.AddWithValue("$name", row.Name);
            cmd.Parameters.AddWithValue("$url", row.Url);
            cmd.Parameters.AddWithValue("$out", row.OutputPath);
            cmd.Parameters.AddWithValue("$done", row.Done);
            cmd.Parameters.AddWithValue("$total", row.Total);
            cmd.Parameters.AddWithValue("$sha", row.Sha256);
            cmd.Parameters.AddWithValue("$sec", row.Seconds);
            cmd.Parameters.AddWithValue("$msg", row.Message);
            cmd.Parameters.AddWithValue("$data", row.Data);
            cmd.Parameters.AddWithValue("$at", stamp);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // ----- diagnostics helpers -------------------------------------------

    public static int GetSchemaVersion()
    {
        EnsureInitialized();
        using var conn = Open();
        return Convert.ToInt32(Scalar(conn, "PRAGMA user_version;"));
    }

    public static string JournalMode()
    {
        EnsureInitialized();
        using var conn = Open();
        return Convert.ToString(Scalar(conn, "PRAGMA journal_mode;")) ?? "";
    }

    public static string IntegrityCheck()
    {
        EnsureInitialized();
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        using var r = cmd.ExecuteReader();
        var parts = new List<string>();
        while (r.Read() && parts.Count < 5) parts.Add(r.GetString(0));
        return string.Join("; ", parts);
    }

    public static Dictionary<string, long> TableCounts()
    {
        EnsureInitialized();
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        using var conn = Open();
        foreach (string table in new[] { "meta", "settings", "tasks" })
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM " + table + ";";
            counts[table] = Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }
        return counts;
    }

    /// <summary>主库 + WAL/SHM 的总字节数。</summary>
    public static long DbSizeBytes()
    {
        long total = 0;
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                var fi = new FileInfo(DbPath + suffix);
                if (fi.Exists) total += fi.Length;
            }
            catch
            {
                // size is informational only
            }
        }
        return total;
    }
}
