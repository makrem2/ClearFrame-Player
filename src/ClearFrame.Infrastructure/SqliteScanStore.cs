using System.Globalization;
using ClearFrame.Application;
using ClearFrame.Domain;
using Microsoft.Data.Sqlite;

namespace ClearFrame.Infrastructure;

/// <summary>
/// SQLite persistence (raw ADO.NET; EF Core decision C-06 deferred to an ADR —
/// schema is small and interval queries are explicit). All SQL is parameterized,
/// window results are saved in one transaction, WAL + busy_timeout allow the
/// player to read coverage while the scanner writes. No frame, transcript, or
/// subtitle text is ever stored. Paths are stored because the library needs
/// them; they must never be logged or exported in timelines.
/// </summary>
public sealed class SqliteScanStore(string databasePath) : IScanStore, IAsyncDisposable
{
    // One connection, serialized access: SqliteConnection is not thread-safe,
    // and the player reads coverage while the scanner writes checkpoints.
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private SqliteConnection? _connection;

    private async Task<IDisposable> EnterAsync(CancellationToken ct)
    {
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        return new GateReleaser(_writeGate);
    }
    private sealed class GateReleaser(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }

    private async Task<SqliteConnection> ConnectionAsync(CancellationToken ct)
    {
        if (_connection is not null) return _connection;
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (directory is not null) Directory.CreateDirectory(directory);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath, Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            // Single owned connection: pooling only keeps the file locked
            // after Dispose on Windows (found on owner's machine 2026-12-16).
            Pooling = false,
        }.ToString());
        await _connection.OpenAsync(ct).ConfigureAwait(false);
        await ExecAsync(_connection, null,
            "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;", ct)
            .ConfigureAwait(false);
        return _connection;
    }

    public async Task InitializeAsync(CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(connection, null, """
            CREATE TABLE IF NOT EXISTS schema_migrations(version INTEGER PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS assets(
              id TEXT PRIMARY KEY, path TEXT NOT NULL, fingerprint TEXT NOT NULL UNIQUE,
              size_bytes INTEGER NOT NULL, duration_us INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS scan_jobs(
              id TEXT PRIMARY KEY, asset_id TEXT NOT NULL REFERENCES assets(id),
              state TEXT NOT NULL, quality TEXT NOT NULL, profile_id TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS coverage(
              job_id TEXT NOT NULL REFERENCES scan_jobs(id), modality TEXT NOT NULL,
              start_us INTEGER NOT NULL, end_us INTEGER NOT NULL,
              quality TEXT NOT NULL, state TEXT NOT NULL,
              PRIMARY KEY(job_id, modality, start_us, end_us));
            CREATE INDEX IF NOT EXISTS ix_coverage_job ON coverage(job_id, start_us);
            CREATE TABLE IF NOT EXISTS events(
              id TEXT NOT NULL, job_id TEXT NOT NULL REFERENCES scan_jobs(id),
              category TEXT NOT NULL, start_us INTEGER NOT NULL, end_us INTEGER NOT NULL,
              confidence REAL NOT NULL, evidence TEXT NOT NULL, review_state TEXT NOT NULL,
              model_id TEXT NOT NULL, model_version TEXT NOT NULL,
              PRIMARY KEY(job_id, id));
            CREATE INDEX IF NOT EXISTS ix_events_job_start ON events(job_id, start_us);
            CREATE TABLE IF NOT EXISTS profiles(
              id TEXT PRIMARY KEY, name TEXT NOT NULL, categories TEXT NOT NULL,
              mode TEXT NOT NULL, quality TEXT NOT NULL,
              pre_padding_ms INTEGER NOT NULL, post_padding_ms INTEGER NOT NULL);
            CREATE TABLE IF NOT EXISTS decisions(
              job_id TEXT NOT NULL, event_id TEXT NOT NULL, decision TEXT NOT NULL,
              decided_utc TEXT NOT NULL, PRIMARY KEY(job_id, event_id),
              FOREIGN KEY(job_id, event_id) REFERENCES events(job_id, id));
            INSERT OR IGNORE INTO schema_migrations(version) VALUES(1);
            """, ct).ConfigureAwait(false);
    }

    public async Task<string> UpsertAssetAsync(MediaAssetRecord asset, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(connection, null, """
            INSERT INTO assets(id,path,fingerprint,size_bytes,duration_us) VALUES($id,$path,$fp,$size,$dur)
            ON CONFLICT(fingerprint) DO UPDATE SET path=$path, size_bytes=$size, duration_us=$dur;
            """, ct,
            ("$id", asset.Id), ("$path", asset.Path), ("$fp", asset.Fingerprint),
            ("$size", asset.SizeBytes), ("$dur", asset.Duration.Microseconds)).ConfigureAwait(false);
        await using var cmd = Command(connection, null,
            "SELECT id FROM assets WHERE fingerprint=$fp", ("$fp", asset.Fingerprint));
        return (string)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }

    public async Task<ScanJobRecord?> GetJobAsync(string jobId, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(connection, null,
            "SELECT asset_id,state,quality,profile_id FROM scan_jobs WHERE id=$id", ("$id", jobId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new ScanJobRecord(jobId, reader.GetString(0),
                Enum.Parse<ScanJobState>(reader.GetString(1)),
                Enum.Parse<ScanQuality>(reader.GetString(2)), reader.GetString(3))
            : null;
    }

    public async Task<MediaAssetRecord?> GetAssetByFingerprintAsync(string fingerprint, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(connection, null,
            "SELECT id,path,size_bytes,duration_us FROM assets WHERE fingerprint=$fp", ("$fp", fingerprint));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false)
            ? new MediaAssetRecord(reader.GetString(0), reader.GetString(1), fingerprint,
                reader.GetInt64(2), new MediaTimestamp(reader.GetInt64(3)))
            : null;
    }

    public async Task CreateJobAsync(ScanJobRecord job, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(connection, null,
            "INSERT INTO scan_jobs(id,asset_id,state,quality,profile_id) VALUES($id,$asset,$state,$quality,$profile)",
            ct, ("$id", job.Id), ("$asset", job.AssetId), ("$state", job.State.ToString()),
            ("$quality", job.Quality.ToString()), ("$profile", job.ProfileId)).ConfigureAwait(false);
    }

    public async Task UpdateJobStateAsync(string jobId, ScanJobState state, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(connection, null,
            "UPDATE scan_jobs SET state=$state WHERE id=$id", ct,
            ("$state", state.ToString()), ("$id", jobId)).ConfigureAwait(false);
    }

    public async Task SaveWindowResultAsync(string jobId, WindowResult result, CancellationToken ct)
    {
        // Serialize writers: one connection, one transaction per window checkpoint.
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var connection = await ConnectionAsync(ct).ConfigureAwait(false);
            await using var transaction = (SqliteTransaction)await connection
                .BeginTransactionAsync(ct).ConfigureAwait(false);
            var c = result.Coverage;
            await ExecAsync(connection, transaction, """
                INSERT INTO coverage(job_id,modality,start_us,end_us,quality,state)
                VALUES($job,$modality,$start,$end,$quality,$state)
                ON CONFLICT(job_id,modality,start_us,end_us) DO UPDATE SET quality=$quality,state=$state;
                """, ct, ("$job", jobId), ("$modality", c.Modality.ToString()),
                ("$start", c.Interval.Start.Microseconds), ("$end", c.Interval.End.Microseconds),
                ("$quality", c.Quality.ToString()), ("$state", c.State.ToString())).ConfigureAwait(false);
            foreach (var e in result.Events)
            {
                e.Validate();
                await ExecAsync(connection, transaction, """
                    INSERT INTO events(id,job_id,category,start_us,end_us,confidence,evidence,review_state,model_id,model_version)
                    VALUES($id,$job,$cat,$start,$end,$conf,$ev,$review,$model,$version)
                    ON CONFLICT(job_id,id) DO UPDATE SET review_state=$review, confidence=$conf;
                    """, ct, ("$id", e.Id), ("$job", jobId), ("$cat", e.Category.ToString()),
                    ("$start", e.Interval.Start.Microseconds), ("$end", e.Interval.End.Microseconds),
                    ("$conf", e.Confidence),
                    ("$ev", string.Join(",", e.Evidence.Select(m => m.ToString()))),
                    ("$review", e.ReviewState.ToString()), ("$model", e.ModelId),
                    ("$version", e.ModelVersion)).ConfigureAwait(false);
            }
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    public async Task<IReadOnlyList<CoverageSegment>> GetCoverageAsync(string jobId, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(connection, null,
            "SELECT modality,start_us,end_us,quality,state FROM coverage WHERE job_id=$job ORDER BY start_us",
            ("$job", jobId));
        var results = new List<CoverageSegment>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            results.Add(new CoverageSegment(
                new(new(reader.GetInt64(1)), new(reader.GetInt64(2))),
                Enum.Parse<EvidenceModality>(reader.GetString(0)),
                Enum.Parse<ScanQuality>(reader.GetString(3)),
                Enum.Parse<CoverageState>(reader.GetString(4))));
        return results;
    }

    public async Task<IReadOnlyList<DetectedEvent>> GetEventsAsync(string jobId, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(connection, null, """
            SELECT e.id,e.category,e.start_us,e.end_us,e.confidence,e.evidence,
                   COALESCE(d.decision,e.review_state),e.model_id,e.model_version
            FROM events e LEFT JOIN decisions d ON d.event_id=e.id AND d.job_id=e.job_id
            WHERE e.job_id=$job ORDER BY e.start_us
            """, ("$job", jobId));
        var results = new List<DetectedEvent>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            results.Add(new DetectedEvent(
                reader.GetString(0), Enum.Parse<ContentCategory>(reader.GetString(1)),
                new(new(reader.GetInt64(2)), new(reader.GetInt64(3))), reader.GetDouble(4),
                reader.GetString(5).Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(Enum.Parse<EvidenceModality>).ToHashSet(),
                Enum.Parse<ReviewState>(reader.GetString(6)),
                reader.GetString(7), reader.GetString(8)));
        return results;
    }

    public async Task SaveProfileAsync(FilterProfile profile, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        profile.Validate();
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(connection, null, """
            INSERT INTO profiles(id,name,categories,mode,quality,pre_padding_ms,post_padding_ms)
            VALUES($id,$name,$cats,$mode,$quality,$pre,$post)
            ON CONFLICT(id) DO UPDATE SET name=$name,categories=$cats,mode=$mode,
              quality=$quality,pre_padding_ms=$pre,post_padding_ms=$post;
            """, ct, ("$id", profile.Id), ("$name", profile.Name),
            ("$cats", string.Join(",", profile.EnabledCategories.Select(c => c.ToString()))),
            ("$mode", profile.Mode.ToString()), ("$quality", profile.Quality.ToString()),
            ("$pre", profile.PrePaddingMs), ("$post", profile.PostPaddingMs)).ConfigureAwait(false);
    }

    public async Task<FilterProfile?> GetProfileAsync(string profileId, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = Command(connection, null,
            "SELECT name,categories,mode,quality,pre_padding_ms,post_padding_ms FROM profiles WHERE id=$id",
            ("$id", profileId));
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
        return new FilterProfile(profileId, reader.GetString(0),
            reader.GetString(1).Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(Enum.Parse<ContentCategory>).ToHashSet(),
            Enum.Parse<FilteringMode>(reader.GetString(2)),
            Enum.Parse<ScanQuality>(reader.GetString(3)),
            reader.GetInt32(4), reader.GetInt32(5));
    }

    public async Task SaveDecisionAsync(string jobId, string eventId, ReviewState decision, CancellationToken ct)
    {
        using var gate = await EnterAsync(ct).ConfigureAwait(false);
        var connection = await ConnectionAsync(ct).ConfigureAwait(false);
        await ExecAsync(connection, null, """
            INSERT INTO decisions(job_id,event_id,decision,decided_utc) VALUES($job,$id,$decision,$utc)
            ON CONFLICT(job_id,event_id) DO UPDATE SET decision=$decision,decided_utc=$utc;
            """, ct, ("$job", jobId), ("$id", eventId), ("$decision", decision.ToString()),
            ("$utc", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture))).ConfigureAwait(false);
    }

    private static SqliteCommand Command(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, params (string Name, object Value)[] parameters)
    {
        var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private static async Task ExecAsync(SqliteConnection connection, SqliteTransaction? transaction,
        string sql, CancellationToken ct, params (string Name, object Value)[] parameters)
    {
        await using var cmd = Command(connection, transaction, sql, parameters);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.CloseAsync().ConfigureAwait(false);
            await _connection.DisposeAsync().ConfigureAwait(false);
            SqliteConnection.ClearPool(_connection);
            _connection = null;
        }
        _writeGate.Dispose();
    }
}
