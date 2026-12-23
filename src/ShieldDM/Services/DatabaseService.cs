using Microsoft.Data.Sqlite;
using ShieldDM.Models;

namespace ShieldDM.Services;

/// <summary>
/// Persists downloads, segment offsets, and security logs into hidden .shielddm\shielddm.db (SQLite WAL).
/// </summary>
public sealed class DatabaseService
{
    private readonly string _connectionString;
    private readonly object _dbLock = new();

    public DatabaseService(AppPathsService paths)
    {
        _connectionString = $"Data Source={paths.DatabaseFilePath};Mode=ReadWriteCreate;Cache=Shared";
        InitializeSchema();
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    private void InitializeSchema()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;

                CREATE TABLE IF NOT EXISTS app_meta (
                    key TEXT PRIMARY KEY,
                    value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS downloads (
                    id TEXT PRIMARY KEY,
                    file_name TEXT NOT NULL,
                    url TEXT NOT NULL,
                    save_path TEXT NOT NULL,
                    category TEXT NOT NULL,
                    file_type_code TEXT NOT NULL,
                    queue_name TEXT NOT NULL,
                    total_bytes INTEGER NOT NULL,
                    downloaded_bytes INTEGER NOT NULL,
                    state INTEGER NOT NULL,
                    av_state INTEGER NOT NULL,
                    motw_applied INTEGER NOT NULL,
                    sha256 TEXT NOT NULL,
                    vt_summary TEXT NOT NULL,
                    threat_name TEXT NOT NULL,
                    etag TEXT NOT NULL,
                    last_modified TEXT NOT NULL,
                    expected_checksum TEXT NOT NULL,
                    resume_supported INTEGER NOT NULL,
                    is_torrent INTEGER NOT NULL,
                    seeds INTEGER NOT NULL,
                    peers INTEGER NOT NULL,
                    latest_log TEXT NOT NULL,
                    created_utc TEXT NOT NULL,
                    referrer TEXT NOT NULL DEFAULT '',
                    user_agent TEXT NOT NULL DEFAULT '',
                    cookies_header TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS download_segments (
                    download_id TEXT NOT NULL,
                    segment_index INTEGER NOT NULL,
                    start_byte INTEGER NOT NULL,
                    end_byte INTEGER NOT NULL,
                    downloaded_bytes INTEGER NOT NULL,
                    state_text TEXT NOT NULL,
                    PRIMARY KEY (download_id, segment_index),
                    FOREIGN KEY (download_id) REFERENCES downloads(id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS security_logs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    download_id TEXT NOT NULL,
                    message TEXT NOT NULL,
                    FOREIGN KEY (download_id) REFERENCES downloads(id) ON DELETE CASCADE
                );
                """;
            cmd.ExecuteNonQuery();

            // Non-destructive migration for existing databases missing browser header columns
            foreach (var col in new[] { "referrer", "user_agent", "cookies_header" })
            {
                try
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = $"ALTER TABLE downloads ADD COLUMN {col} TEXT NOT NULL DEFAULT ''";
                    alter.ExecuteNonQuery();
                }
                catch { /* Column already exists */ }
            }
        }
    }

    public bool IsSeeded()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM app_meta WHERE key = 'seeded_v1'";
            return cmd.ExecuteScalar() is not null;
        }
    }

    public void MarkSeeded()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO app_meta (key, value) VALUES ('seeded_v1', '1')";
            cmd.ExecuteNonQuery();

            // Non-destructive migration for existing databases missing browser header columns
            foreach (var col in new[] { "referrer", "user_agent", "cookies_header" })
            {
                try
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = $"ALTER TABLE downloads ADD COLUMN {col} TEXT NOT NULL DEFAULT ''";
                    alter.ExecuteNonQuery();
                }
                catch { /* Column already exists */ }
            }
        }
    }

    public List<DownloadItem> LoadAllDownloads()
    {
        var result = new List<DownloadItem>();
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM downloads ORDER BY created_utc DESC";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var state = (DownloadState)reader.GetInt32(reader.GetOrdinal("state"));
                    if (state == DownloadState.Downloading)
                    {
                        // Crash-safe recovery: active downloads resume as Paused until user/queue starts
                        state = DownloadState.Paused;
                    }

                    var item = new DownloadItem
                    {
                        Id = Guid.Parse(reader.GetString(reader.GetOrdinal("id"))),
                        FileName = reader.GetString(reader.GetOrdinal("file_name")),
                        Url = reader.GetString(reader.GetOrdinal("url")),
                        SavePath = reader.GetString(reader.GetOrdinal("save_path")),
                        Category = reader.GetString(reader.GetOrdinal("category")),
                        FileTypeCode = reader.GetString(reader.GetOrdinal("file_type_code")),
                        QueueName = reader.GetString(reader.GetOrdinal("queue_name")),
                        TotalBytes = reader.GetInt64(reader.GetOrdinal("total_bytes")),
                        DownloadedBytes = reader.GetInt64(reader.GetOrdinal("downloaded_bytes")),
                        State = state,
                        AvState = (AvSecurityState)reader.GetInt32(reader.GetOrdinal("av_state")),
                        MotWApplied = reader.GetInt32(reader.GetOrdinal("motw_applied")) == 1,
                        Sha256 = reader.GetString(reader.GetOrdinal("sha256")),
                        VirusTotalSummary = reader.GetString(reader.GetOrdinal("vt_summary")),
                        ThreatName = reader.GetString(reader.GetOrdinal("threat_name")),
                        ETag = reader.GetString(reader.GetOrdinal("etag")),
                        LastModified = reader.GetString(reader.GetOrdinal("last_modified")),
                        ExpectedChecksum = reader.GetString(reader.GetOrdinal("expected_checksum")),
                        ResumeSupported = reader.GetInt32(reader.GetOrdinal("resume_supported")) == 1,
                        IsTorrent = reader.GetInt32(reader.GetOrdinal("is_torrent")) == 1,
                        Seeds = reader.GetInt32(reader.GetOrdinal("seeds")),
                        Peers = reader.GetInt32(reader.GetOrdinal("peers")),
                        LatestLog = reader.GetString(reader.GetOrdinal("latest_log")),
                        Referrer = reader.GetString(reader.GetOrdinal("referrer")),
                        UserAgent = reader.GetString(reader.GetOrdinal("user_agent")),
                        CookiesHeader = reader.GetString(reader.GetOrdinal("cookies_header")),
                        TimeLeftDisplay = "-",
                        TransferRateDisplay = "-"
                    };
                    result.Add(item);
                }
            }

            foreach (var item in result)
            {
                using var segCmd = conn.CreateCommand();
                segCmd.CommandText = "SELECT * FROM download_segments WHERE download_id = $id ORDER BY segment_index";
                segCmd.Parameters.AddWithValue("$id", item.Id.ToString());
                using var segReader = segCmd.ExecuteReader();
                while (segReader.Read())
                {
                    item.Segments.Add(new DownloadSegment
                    {
                        Index = segReader.GetInt32(segReader.GetOrdinal("segment_index")),
                        StartByte = segReader.GetInt64(segReader.GetOrdinal("start_byte")),
                        EndByte = segReader.GetInt64(segReader.GetOrdinal("end_byte")),
                        DownloadedBytes = segReader.GetInt64(segReader.GetOrdinal("downloaded_bytes")),
                        StateText = segReader.GetString(segReader.GetOrdinal("state_text"))
                    });
                }

                using var logCmd = conn.CreateCommand();
                logCmd.CommandText = "SELECT message FROM security_logs WHERE download_id = $id ORDER BY id";
                logCmd.Parameters.AddWithValue("$id", item.Id.ToString());
                using var logReader = logCmd.ExecuteReader();
                while (logReader.Read())
                {
                    item.SecurityLogs.Add(logReader.GetString(0));
                }
            }
        }
        return result;
    }

    public void UpsertDownload(DownloadItem item, IReadOnlyList<DownloadSegment>? segmentsSnapshot = null)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var tx = conn.BeginTransaction();

            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR REPLACE INTO downloads (
                        id, file_name, url, save_path, category, file_type_code, queue_name,
                        total_bytes, downloaded_bytes, state, av_state, motw_applied,
                        sha256, vt_summary, threat_name, etag, last_modified, expected_checksum,
                        resume_supported, is_torrent, seeds, peers, latest_log, created_utc,
                        referrer, user_agent, cookies_header
                    ) VALUES (
                        $id, $fn, $url, $sp, $cat, $ftc, $qn,
                        $tb, $db, $st, $avs, $motw,
                        $sha, $vt, $thr, $etag, $lm, $exp,
                        $res, $tor, $seeds, $peers, $log,
                        COALESCE((SELECT created_utc FROM downloads WHERE id = $id), $now),
                        $ref, $ua, $ck
                    );
                    """;
                cmd.Parameters.AddWithValue("$id", item.Id.ToString());
                cmd.Parameters.AddWithValue("$fn", item.FileName);
                cmd.Parameters.AddWithValue("$url", item.Url);
                cmd.Parameters.AddWithValue("$sp", item.SavePath);
                cmd.Parameters.AddWithValue("$cat", item.Category);
                cmd.Parameters.AddWithValue("$ftc", item.FileTypeCode);
                cmd.Parameters.AddWithValue("$qn", item.QueueName);
                cmd.Parameters.AddWithValue("$tb", item.TotalBytes);
                cmd.Parameters.AddWithValue("$db", item.DownloadedBytes);
                cmd.Parameters.AddWithValue("$st", (int)item.State);
                cmd.Parameters.AddWithValue("$avs", (int)item.AvState);
                cmd.Parameters.AddWithValue("$motw", item.MotWApplied ? 1 : 0);
                cmd.Parameters.AddWithValue("$sha", item.Sha256);
                cmd.Parameters.AddWithValue("$vt", item.VirusTotalSummary);
                cmd.Parameters.AddWithValue("$thr", item.ThreatName);
                cmd.Parameters.AddWithValue("$etag", item.ETag);
                cmd.Parameters.AddWithValue("$lm", item.LastModified);
                cmd.Parameters.AddWithValue("$exp", item.ExpectedChecksum);
                cmd.Parameters.AddWithValue("$res", item.ResumeSupported ? 1 : 0);
                cmd.Parameters.AddWithValue("$tor", item.IsTorrent ? 1 : 0);
                cmd.Parameters.AddWithValue("$seeds", item.Seeds);
                cmd.Parameters.AddWithValue("$peers", item.Peers);
                cmd.Parameters.AddWithValue("$log", item.LatestLog);
                cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
                cmd.Parameters.AddWithValue("$ref", item.Referrer);
                cmd.Parameters.AddWithValue("$ua", item.UserAgent);
                cmd.Parameters.AddWithValue("$ck", item.CookiesHeader);
                cmd.ExecuteNonQuery();
            }

            using (var delSeg = conn.CreateCommand())
            {
                delSeg.Transaction = tx;
                delSeg.CommandText = "DELETE FROM download_segments WHERE download_id = $id";
                delSeg.Parameters.AddWithValue("$id", item.Id.ToString());
                delSeg.ExecuteNonQuery();
            }

            var segmentsToSave = segmentsSnapshot ?? item.Segments.ToList();
            foreach (var seg in segmentsToSave)
            {
                using var insSeg = conn.CreateCommand();
                insSeg.Transaction = tx;
                insSeg.CommandText = """
                    INSERT INTO download_segments (download_id, segment_index, start_byte, end_byte, downloaded_bytes, state_text)
                    VALUES ($id, $idx, $sb, $eb, $db, $st)
                    """;
                insSeg.Parameters.AddWithValue("$id", item.Id.ToString());
                insSeg.Parameters.AddWithValue("$idx", seg.Index);
                insSeg.Parameters.AddWithValue("$sb", seg.StartByte);
                insSeg.Parameters.AddWithValue("$eb", seg.EndByte);
                insSeg.Parameters.AddWithValue("$db", seg.DownloadedBytes);
                insSeg.Parameters.AddWithValue("$st", seg.StateText);
                insSeg.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    public void AddSecurityLog(Guid downloadId, string message)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO security_logs (download_id, message) VALUES ($id, $msg)";
            cmd.Parameters.AddWithValue("$id", downloadId.ToString());
            cmd.Parameters.AddWithValue("$msg", message);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteDownload(Guid id)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                DELETE FROM security_logs WHERE download_id = $id;
                DELETE FROM download_segments WHERE download_id = $id;
                DELETE FROM downloads WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$id", id.ToString());
            cmd.ExecuteNonQuery();
        }
    }

    public (string FileName, string SavePath, string Sha256)? FindCompletedByUrl(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_name, save_path, sha256 FROM downloads WHERE url = $url AND state = $st ORDER BY created_utc DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$url", url);
            cmd.Parameters.AddWithValue("$st", (int)DownloadState.Complete);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                string savePath = reader.GetString(1);
                if (File.Exists(savePath))
                    return (reader.GetString(0), savePath, reader.GetString(2));
            }
        }
        return null;
    }

    public (string FileName, string SavePath)? FindCompletedBySha256(string sha256)
    {
        if (string.IsNullOrWhiteSpace(sha256)) return null;
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_name, save_path FROM downloads WHERE LOWER(sha256) = LOWER($sha) AND state = $st ORDER BY created_utc DESC LIMIT 1";
            cmd.Parameters.AddWithValue("$sha", sha256.Trim());
            cmd.Parameters.AddWithValue("$st", (int)DownloadState.Complete);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                string savePath = reader.GetString(1);
                if (File.Exists(savePath))
                    return (reader.GetString(0), savePath);
            }
        }
        return null;
    }

    public void DeleteCompleted()
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM downloads WHERE state = $complete";
            cmd.Parameters.AddWithValue("$complete", (int)DownloadState.Complete);
            cmd.ExecuteNonQuery();

            // Non-destructive migration for existing databases missing browser header columns
            foreach (var col in new[] { "referrer", "user_agent", "cookies_header" })
            {
                try
                {
                    using var alter = conn.CreateCommand();
                    alter.CommandText = $"ALTER TABLE downloads ADD COLUMN {col} TEXT NOT NULL DEFAULT ''";
                    alter.ExecuteNonQuery();
                }
                catch { /* Column already exists */ }
            }
        }
    }

    public int TrimOldSecurityLogs(int maxRows = 5000, int keepRows = 2000)
    {
        lock (_dbLock)
        {
            using var conn = OpenConnection();
            using var countCmd = conn.CreateCommand();
            countCmd.CommandText = "SELECT COUNT(*) FROM security_logs";
            long count = Convert.ToInt64(countCmd.ExecuteScalar() ?? 0);
            if (count <= maxRows) return 0;

            using var delCmd = conn.CreateCommand();
            delCmd.CommandText = """
                DELETE FROM security_logs
                WHERE id NOT IN (
                    SELECT id FROM security_logs ORDER BY id DESC LIMIT $keep
                );
                """;
            delCmd.Parameters.AddWithValue("$keep", keepRows);
            return delCmd.ExecuteNonQuery();
        }
    }
}
