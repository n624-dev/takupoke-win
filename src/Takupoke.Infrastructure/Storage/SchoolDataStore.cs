using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Storage;

/// <summary>Every private read/write is period- and generation-checked; SQLite stores encrypted payloads only.</summary>
public sealed class SchoolDataStore(string root, IKeyProtector protector, TimeProvider? timeProvider = null) : IAsyncDisposable
{
    // Distinguish decoded cache content from database, key and filesystem failures.
    public sealed class RetentionStateException(bool canRecover, Exception? inner = null)
        : Exception(canRecover ? "保存期間の管理情報が破損しています。学校データの利用を停止しています。" : "保存期間の管理情報を読み込めません。保存先を確認して再試行してください。", inner)
    { public bool CanRecover { get; } = canRecover; }
    public sealed class InvalidPayloadException(Exception inner) : Exception("保存内容の形式を確認できません。", inner);
    private readonly SemaphoreSlim _gate = new(1, 1);
    internal SchoolDataPeriod CurrentPeriod => SchoolDataPeriod.FromInstant(_clock.GetUtcNow());
    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly string _root = Path.GetFullPath(root);
    private string PrivateRoot => Path.Combine(_root, "school");
    private string MarkerFile => Path.Combine(_root, "school-data-period.json");
    private string RecoveryRoot => Path.Combine(_root, "school-data-period-recovery");
    // Damaged school data the user chose to replace. It expires with the retention period like the data itself.
    private string QuarantineRoot => Path.Combine(_root, "school-quarantine");
    private string DatabaseFile => Path.Combine(PrivateRoot, "school.sqlite");
    private SchoolDataPeriod? _period;
    private EnvelopeCipher? _cipher;
    private long _generation;
    private bool _available = true;
    private bool _damaged;
    /// <summary>The database or its key was found unusable. A file that is only busy or unreachable is not damaged.
    /// Nothing is replaced until <see cref="RecoverDamagedAsync"/> is called on the user's confirmation.</summary>
    public bool Damaged => Volatile.Read(ref _damaged);
    public event Action? RetentionChanged;
    public event Action<bool>? RetentionUnavailable;
    public bool ProtectedDataAvailable => Volatile.Read(ref _available);

    public async Task SetProtectedDataAvailableAsync(bool available)
    {
        Volatile.Write(ref _available, available);
        Interlocked.Increment(ref _generation);
        await _gate.WaitAsync();
        try { _cipher?.Dispose(); _cipher = null; }
        finally { _gate.Release(); }
    }
    public async Task<SchoolLease> BeginAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try { await EnsurePeriodAsync(token); return new(Interlocked.Read(ref _generation), _period!.Value); }
        finally { _gate.Release(); }
    }
    private void Verify(SchoolLease lease)
    {
        if (!ProtectedDataAvailable || lease.Generation != Interlocked.Read(ref _generation) || lease.Period != SchoolDataPeriod.FromInstant(_clock.GetUtcNow()) || _period != lease.Period)
            throw new OperationCanceledException("学校データの保存期間または利用状態が変わりました。");
    }
    private async Task<RetentionMarker?> ReadRetentionMarkerAsync(CancellationToken token)
    {
        byte[] bytes;
        try
        {
            if (Directory.Exists(MarkerFile)) throw new IOException("Period marker is not a file.");
            bytes = await File.ReadAllBytesAsync(MarkerFile, token);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new RetentionStateException(false, error); }
        try
        {
            var marker = DataCodec.Decode<RetentionMarker>(bytes);
            if (marker.SchemaVersion != 1 || marker.SchoolYear is < 1900 or > 9998 || marker.Half is < 1 or > 2) throw new InvalidDataException();
            return marker;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException or NotSupportedException)
        { throw new RetentionStateException(true, error); }
    }
    /// Explicitly confirmed reset: preserve a malformed readable marker before
    /// starting private cleanup, and remove its quarantine only after commit.
    public async Task RecoverRetentionAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (!ProtectedDataAvailable) throw new OperationCanceledException("Windowsのロック中は復旧しません。");
            try { _ = await ReadRetentionMarkerAsync(token); throw new InvalidOperationException("破損した管理情報ではありません。"); }
            catch (RetentionStateException error) when (error.CanRecover) { }
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(RecoveryRoot);
            File.Move(MarkerFile, Path.Combine(RecoveryRoot, Guid.NewGuid().ToString("N") + ".json"));
            await EnsurePeriodAsync(CancellationToken.None);
        }
        finally { _gate.Release(); }
    }
    /// <summary>Explicitly confirmed reset of a damaged database or key. The unreadable files are kept aside until the
    /// period ends. Returns false without a change when the data can be read after all; an interrupted reset can be repeated.</summary>
    public async Task<bool> RecoverDamagedAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (!ProtectedDataAvailable) throw new OperationCanceledException("Windowsのロック中は復旧しません。");
            Volatile.Write(ref _damaged, false);
            try
            {
                _cipher?.Dispose(); _cipher = null; // Check the saved key as well, not the one in memory.
                await EnsurePeriodAsync(token);
                await using var connection = await OpenAsync(token);
                return false;
            }
            catch (Exception error) when (Damaged && error is not OperationCanceledException) { }
            token.ThrowIfCancellationRequested();
            if (Directory.Exists(PrivateRoot))
            {
                Directory.CreateDirectory(QuarantineRoot);
                Directory.Move(PrivateRoot, Path.Combine(QuarantineRoot, Guid.NewGuid().ToString("N")));
            }
            Interlocked.Increment(ref _generation); _period = null;
            _cipher?.Dispose(); _cipher = null;
            RetentionChanged?.Invoke();
            await CreateDatabaseAsync(SchoolDataPeriod.FromInstant(_clock.GetUtcNow()), CancellationToken.None);
            await EnsurePeriodAsync(CancellationToken.None);
            Volatile.Write(ref _damaged, false);
            return true;
        }
        finally { _gate.Release(); }
    }

    private async Task EnsurePeriodAsync(CancellationToken token)
    {
        if (!ProtectedDataAvailable) throw new OperationCanceledException("端末のロック中は学校データを読み取りません。");
        Directory.CreateDirectory(_root);
        var current = SchoolDataPeriod.FromInstant(_clock.GetUtcNow());
        RetentionMarker? marker;
        try { marker = await ReadRetentionMarkerAsync(token); }
        catch (RetentionStateException error)
        {
            Interlocked.Increment(ref _generation); _period = null;
            _cipher?.Dispose(); _cipher = null;
            RetentionUnavailable?.Invoke(error.CanRecover);
            throw;
        }
        var matches = marker is not null && marker.SchoolYear == current.SchoolYear && marker.Half == current.Half;
        if (!matches)
        {
            Interlocked.Increment(ref _generation);
            _period = null;
            _cipher?.Dispose(); _cipher = null;
            RetentionChanged?.Invoke();
            // Deletion failure leaves the old marker and blocks all school-data access until retry.
            await Task.Run(() =>
            {
                RemoveDatabaseFiles(PrivateRoot);
                if (OwnedDirectory(QuarantineRoot))
                {
                    foreach (var folder in Directory.EnumerateDirectories(QuarantineRoot))
                        if (Guid.TryParseExact(Path.GetFileName(folder), "N", out _)) RemoveDatabaseFiles(folder);
                    DeleteIfEmpty(QuarantineRoot);
                }
            });
            await CreateDatabaseAsync(current, token);
            Volatile.Write(ref _damaged, false);
        }
        if (OwnedDirectory(RecoveryRoot)) await Task.Run(() =>
        {
            foreach (var file in Directory.EnumerateFiles(RecoveryRoot, "*.json"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) File.Delete(file);
            DeleteIfEmpty(RecoveryRoot);
        });
        if (!File.Exists(DatabaseFile) || !File.Exists(Path.Combine(PrivateRoot, "key.dpapi")))
        {
            Volatile.Write(ref _damaged, true);
            throw new InvalidDataException("保存情報の一部がありません。既存データを保護するため更新を停止しました。");
        }
        _period = current;
        if (_cipher is null)
        {
            var saved = await File.ReadAllBytesAsync(Path.Combine(PrivateRoot, "key.dpapi"), token);
            try
            {
                var key = protector.Unprotect(saved);
                try { if (key.Length != 32) throw new InvalidDataException("学校データの鍵を確認できません。"); _cipher = new(key); }
                finally { CryptographicOperations.ZeroMemory(key); }
            }
            catch (Exception error) when (error is CryptographicException or InvalidDataException) { Volatile.Write(ref _damaged, true); throw; }
        }
    }
    private static bool OwnedDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException();
        return true;
    }
    private static void DeleteIfEmpty(string directory)
    {
        if (!Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }
    private static void RemoveDatabaseFiles(string directory)
    {
        if (!OwnedDirectory(directory)) return;
        foreach (var name in new[] { "school.sqlite", "school.sqlite-journal", "school.sqlite-wal", "school.sqlite-shm", "key.dpapi" })
            File.Delete(Path.Combine(directory, name));
        foreach (var file in Directory.EnumerateFiles(directory, "key.dpapi.*.tmp"))
            if (Path.GetFileName(file).Split('.') is ["key", "dpapi", var id, "tmp"] && Guid.TryParseExact(id, "N", out _)) File.Delete(file);
        DeleteIfEmpty(directory);
    }

    private async Task CreateDatabaseAsync(SchoolDataPeriod current, CancellationToken token)
    {
        var initializing = PrivateRoot + ".initializing";
        await Task.Run(() => RemoveDatabaseFiles(initializing));
        Directory.CreateDirectory(initializing);
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            try { await DataCodec.AtomicWriteAsync(Path.Combine(initializing, "key.dpapi"), protector.Protect(key), token); }
            finally { CryptographicOperations.ZeroMemory(key); }
            await using (var connection = NewConnection(Path.Combine(initializing, "school.sqlite"), create: true))
            {
                await connection.OpenAsync(token);
                await ExecuteAsync(connection, "PRAGMA journal_mode=DELETE; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON; PRAGMA application_id=1414221899; PRAGMA user_version=1; CREATE TABLE entry(key TEXT PRIMARY KEY NOT NULL, payload BLOB NOT NULL); CREATE TABLE original(id TEXT PRIMARY KEY NOT NULL, payload BLOB NOT NULL, content BLOB NOT NULL);", token);
            }
            await using (var check = NewConnection(Path.Combine(initializing, "school.sqlite"))) { await check.OpenAsync(token); await ValidateDatabaseAsync(check, token); }
            // Install just the database files. An unrelated file in either folder stays where it was.
            Directory.CreateDirectory(PrivateRoot);
            File.Move(Path.Combine(initializing, "key.dpapi"), Path.Combine(PrivateRoot, "key.dpapi"));
            File.Move(Path.Combine(initializing, "school.sqlite"), DatabaseFile);
            await DataCodec.AtomicWriteAsync(MarkerFile, DataCodec.Encode(new RetentionMarker(1, current.SchoolYear, current.Half)), token);
        }
        finally { await Task.Run(() => RemoveDatabaseFiles(initializing)); }
    }
    /// <summary>Opens the database for use, or records that it is damaged. The caller holds the gate.</summary>
    private async Task<SqliteConnection> OpenAsync(CancellationToken token)
    {
        var connection = NewConnection(DatabaseFile);
        try
        {
            await connection.OpenAsync(token); await ValidateDatabaseAsync(connection, token);
            Volatile.Write(ref _damaged, false);
            return connection;
        }
        catch (Exception error)
        {
            if (error is InvalidDataException || IsDamage(error)) Volatile.Write(ref _damaged, true);
            await connection.DisposeAsync();
            throw;
        }
    }
    // SQLITE_CORRUPT and SQLITE_NOTADB. Busy, unreachable and read-only files keep their data.
    private static bool IsDamage(Exception error) => error is SqliteException { SqliteErrorCode: 11 or 26 };
    private static SqliteConnection NewConnection(string file, bool create = false) => new(new SqliteConnectionStringBuilder
    { DataSource = file, Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite, Cache = SqliteCacheMode.Private, Pooling = false, DefaultTimeout = 5 }.ToString());
    private static async Task ExecuteAsync(SqliteConnection connection, string sql, CancellationToken token)
    { using var command = connection.CreateCommand(); command.CommandText = sql; await command.ExecuteNonQueryAsync(token); }
    private static async Task ValidateDatabaseAsync(SqliteConnection connection, CancellationToken token)
    {
        async Task<object?> Scalar(string sql) { using var command = connection.CreateCommand(); command.CommandText = sql; return await command.ExecuteScalarAsync(token); }
        // Written by a newer version: kept for it, and never offered for a reset.
        if (Convert.ToInt64(await Scalar("PRAGMA application_id")) == 1414221899 && Convert.ToInt64(await Scalar("PRAGMA user_version")) > 1)
            throw new NotSupportedException("新しい版のアプリの保存情報です。アプリを更新してください。");
        if (Convert.ToInt64(await Scalar("PRAGMA application_id")) != 1414221899 || Convert.ToInt64(await Scalar("PRAGMA user_version")) != 1
            || !string.Equals((string?)await Scalar("PRAGMA journal_mode"), "delete", StringComparison.OrdinalIgnoreCase)
            || (string?)await Scalar("PRAGMA quick_check") != "ok") throw new InvalidDataException("端末内の保存情報を確認できません。更新を停止しました。");
        await ExecuteAsync(connection, "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON;", token);
    }
    private async Task<T> WithConnectionAsync<T>(SchoolLease lease, Func<SqliteConnection, Task<T>> action, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            await EnsurePeriodAsync(token); Verify(lease);
            await using var connection = await OpenAsync(token);
            T result;
            try { result = await action(connection); }
            catch (SqliteException error) when (IsDamage(error)) { Volatile.Write(ref _damaged, true); throw; }
            try { Verify(lease); }
            catch { if (result is byte[] bytes) CryptographicOperations.ZeroMemory(bytes); throw; }
            return result;
        }
        finally { _gate.Release(); }
    }
    /// <summary>One entry that cannot be decrypted is that entry's damage, not the database's.</summary>
    private byte[] Decrypt(byte[] bytes, string purpose)
    {
        try { return _cipher!.Decrypt(bytes, purpose); }
        catch (Exception error) when (error is CryptographicException or InvalidDataException) { throw new InvalidPayloadException(error); }
    }
    public Task<bool> ContainsAsync(SchoolLease lease, string key, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT 1 FROM entry WHERE key=$key"; command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteScalarAsync(token) is not null;
    }, token);
    /// <summary>Copies an unreadable entry before its replacement is written. The copy expires with the period.</summary>
    public Task KeepDamagedAsync(SchoolLease lease, string key, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO entry(key,payload) SELECT $copy,payload FROM entry WHERE key=$key";
        command.Parameters.AddWithValue("$copy", "damaged." + key + "." + Guid.NewGuid().ToString("N")); command.Parameters.AddWithValue("$key", key);
        return await command.ExecuteNonQueryAsync(token);
    }, token);
    public Task<T?> ReadAsync<T>(SchoolLease lease, string key, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT payload FROM entry WHERE key=$key"; command.Parameters.AddWithValue("$key", key);
        var bytes = await command.ExecuteScalarAsync(token) as byte[];
        if (bytes is null) return default(T);
        var plain = Decrypt(bytes, key);
        try { return DataCodec.Decode<T>(plain); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException or NotSupportedException)
        { throw new InvalidPayloadException(error); }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }, token);
    internal Task RemoveObsoleteNamesAsync(SchoolLease lease, CancellationToken token) => WithConnectionAsync(lease, async connection =>
    {
        await ExecuteAsync(connection, "DELETE FROM entry WHERE key='api.mapping' OR key LIKE 'damaged.api.mapping.%'", token);
        return true;
    }, token);

    internal Task RemoveOldSyllabusAsync(SchoolLease lease, CancellationToken token) => WithConnectionAsync(lease, async connection =>
    {
        const string key = "api.syllabus";
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload FROM entry WHERE key=$key";
        command.Parameters.AddWithValue("$key", key);
        if (await command.ExecuteScalarAsync(token) is not byte[] bytes) return false;
        var plain = Decrypt(bytes, key);
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(plain);
            var envelope = document.RootElement;
            DataCodec.RejectDuplicates(envelope);
            if (envelope.ValueKind != System.Text.Json.JsonValueKind.Object || !envelope.TryGetProperty("data", out var data)
                || data.ValueKind != System.Text.Json.JsonValueKind.Object || !data.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != System.Text.Json.JsonValueKind.Number || !version.TryGetInt32(out var number) || number != 1) return false;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException) { return false; }
        finally { CryptographicOperations.ZeroMemory(plain); }
        Verify(lease);
        command.CommandText = "DELETE FROM entry WHERE key=$key AND payload=$old";
        command.Parameters.AddWithValue("$old", bytes);
        return await command.ExecuteNonQueryAsync(token) == 1;
    }, token);

    public Task WriteAsync<T>(SchoolLease lease, string key, T value, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        var plain = DataCodec.Encode(value);
        try
        {
            var cipher = _cipher!.Encrypt(plain, key); Verify(lease);
            using var command = connection.CreateCommand(); command.CommandText = "INSERT INTO entry(key,payload) VALUES($key,$payload) ON CONFLICT(key) DO UPDATE SET payload=excluded.payload";
            command.Parameters.AddWithValue("$key", key); command.Parameters.AddWithValue("$payload", cipher); await command.ExecuteNonQueryAsync(token);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
        return true;
    }, token);
    public Task SaveOriginalAsync(SchoolLease lease, SourceRecord source, byte[] content, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        using var transaction = connection.BeginTransaction();
        await InsertOriginalAsync(connection, transaction, source, content, token);
        token.ThrowIfCancellationRequested(); Verify(lease); await transaction.CommitAsync(token);
        return true;
    }, token);

    private async Task PutAsync<T>(SqliteConnection connection, SqliteTransaction transaction, string key, T value, CancellationToken token)
    {
        var plain = DataCodec.Encode(value);
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT INTO entry(key,payload) VALUES($key,$payload) ON CONFLICT(key) DO UPDATE SET payload=excluded.payload";
            command.Parameters.AddWithValue("$key", key); command.Parameters.AddWithValue("$payload", _cipher!.Encrypt(plain, key));
            await command.ExecuteNonQueryAsync(token);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    // A digest check is also performed immediately before saving workbook edits.
    // Commit the check once, including the successful attempt when it can be reused.
    internal Task SaveCheckAsync(SchoolLease lease, SourceRecord source, MaterialAttempt? reused, CancellationToken token) =>
        WithConnectionAsync(lease, async connection =>
        {
            using var transaction = connection.BeginTransaction();
            await PutAsync(connection, transaction, "selection." + source.Kind, source, token);
            await PutAsync(connection, transaction, "acquisition." + source.Kind,
                new MaterialAttempt(source.LastCheckedAt, null, false, source.Digest), token);
            if (reused is not null) await PutAsync(connection, transaction, "attempt." + source.Kind, reused, token);
            token.ThrowIfCancellationRequested(); Verify(lease); await transaction.CommitAsync(token);
            return true;
        }, token);

    internal Task SaveFailureAsync(SchoolLease lease, SourceRecord source, byte[]? original, MaterialAttempt failure, CancellationToken token) =>
        WithConnectionAsync(lease, async connection =>
        {
            using var transaction = connection.BeginTransaction();
            if (original is not null) await InsertOriginalAsync(connection, transaction, source, original, token);
            else await PutAsync(connection, transaction, "selection." + source.Kind, source, token);
            await PutAsync(connection, transaction, "attempt." + source.Kind, failure, token);
            token.ThrowIfCancellationRequested(); Verify(lease); await transaction.CommitAsync(token);
            return true;
        }, token);

    private async Task InsertOriginalAsync(SqliteConnection connection, SqliteTransaction transaction, SourceRecord source, byte[] content, CancellationToken token)
    {
        if (content.Length != source.ByteCount || NotificationDiff.Digest(content) != source.Digest) throw new InvalidDataException("原本と保存情報の対応を確認できません。");
        var plain = DataCodec.Encode(source);
        try
        {
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction; command.CommandText = "INSERT INTO original(id,payload,content) VALUES($id,$payload,$content)";
                command.Parameters.AddWithValue("$id", source.Id);
                command.Parameters.AddWithValue("$payload", _cipher!.Encrypt(plain, "original:" + source.Id));
                command.Parameters.AddWithValue("$content", _cipher.Encrypt(content, "content:" + source.Id));
                await command.ExecuteNonQueryAsync(token);
            }
            await PutAsync(connection, transaction, "selection." + source.Kind, source, token);
            await PutAsync(connection, transaction, "acquisition." + source.Kind, new MaterialAttempt(source.AcquiredAt, null, false, source.Digest), token);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    public Task<byte[]> ReadOriginalAsync(SchoolLease lease, string id, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        using var command = connection.CreateCommand(); command.CommandText = "SELECT content FROM original WHERE id=$id"; command.Parameters.AddWithValue("$id", id);
        if (await command.ExecuteScalarAsync(token) is not byte[] cipher) throw new InvalidDataException("保存した原本を読み取れません。");
        return Decrypt(cipher, "content:" + id);
    }, token);
    public Task SaveAnalysisAsync(SchoolLease lease, MaterialAnalysis analysis,
        CancellationToken token = default, PersonalChangeSettings? personal = null, SourceRecord? candidate = null, byte[]? original = null) => WithConnectionAsync(lease, async connection =>
    {
        if (analysis.Kind is MaterialKind.Exam or MaterialKind.ExamReturn && analysis.ParserVersion >= 9
            && (analysis.Special is null || !analysis.Special.ValidScopes() || analysis.Kind == MaterialKind.ExamReturn &&
                (analysis.Special.CoveredClasses.Count != 17 || analysis.Special.CoveredDates.Count != 5))) throw new InvalidDataException("解析結果の適用範囲を確認できません。");
        var selectionKey = "selection." + analysis.Kind;
        using var transaction = connection.BeginTransaction();
        if (candidate is not null && original is not null) await InsertOriginalAsync(connection, transaction, candidate, original, token);
        SourceRecord source;
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction; read.CommandText = "SELECT payload FROM entry WHERE key=$key"; read.Parameters.AddWithValue("$key", selectionKey);
            if (await read.ExecuteScalarAsync(token) is not byte[] payload) throw new InvalidDataException("解析元の選択情報がありません。");
            var bytes = Decrypt(payload, selectionKey);
            try
            {
                source = DataCodec.Decode<SourceRecord>(bytes);
                if (source.Id != analysis.OriginalId || source.Digest != analysis.SourceDigest) throw new OperationCanceledException("解析中に選択資料が変わりました。");
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        // A result must never silently leave out, or add, the corrections the selection holds.
        if (personal is not null ? !analysis.Personal || analysis.Changes is null || personal.Year != analysis.SchoolYear || personal.ReviewedDigest != source.Digest
                || personal.Rows is { } rows && (rows.Digest != source.Digest || rows.SourceIdentity != analysis.SourceIdentity || rows.SchoolYear != personal.Year)
            : analysis.Personal || analysis.Kind == MaterialKind.Changes && (source.RowSkipConsent is not null || source.PersonalChanges?.Year == analysis.SchoolYear))
            throw new InvalidDataException("修正内容と解析元の対応を確認できません。");
        await PutAsync(connection, transaction, "analysis." + analysis.Kind, analysis, token);
        await PutAsync(connection, transaction, "attempt." + analysis.Kind,
            new MaterialAttempt(analysis.ParsedAt, null, true, analysis.SourceDigest, analysis.SchoolYear, ParserVersion: analysis.ParserVersion), token);
        if (personal is not null) await PutAsync(connection, transaction, selectionKey, source with { RowSkipConsent = null, PersonalChanges = personal }, token);
        token.ThrowIfCancellationRequested(); Verify(lease); await transaction.CommitAsync(token);
        return true;
    }, token);
    /// <summary>Deletes one kind's selection, results and originals, with any copy kept of a damaged entry.</summary>
    public Task RemoveMaterialAsync(SchoolLease lease, MaterialKind kind, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        var originals = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in new[] { "selection." + kind, "analysis." + kind })
        {
            using var read = connection.CreateCommand(); read.CommandText = "SELECT payload FROM entry WHERE key=$key"; read.Parameters.AddWithValue("$key", key);
            if (await read.ExecuteScalarAsync(token) is not byte[] payload) continue;
            try
            {
                var bytes = Decrypt(payload, key);
                try { originals.Add(key.StartsWith("selection.", StringComparison.Ordinal) ? DataCodec.Decode<SourceRecord>(bytes).Id : DataCodec.Decode<MaterialAnalysis>(bytes).OriginalId); }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            // An unreadable entry does not name its original, which is collected later as unused.
            catch (Exception error) when (error is InvalidPayloadException or System.Text.Json.JsonException or InvalidDataException or NotSupportedException) { }
        }
        using var transaction = connection.BeginTransaction();
        async Task Delete(string sql, string value)
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = sql; command.Parameters.AddWithValue("$value", value); await command.ExecuteNonQueryAsync(token);
        }
        foreach (var name in new[] { "selection.", "analysis.", "attempt.", "acquisition." })
        {
            await Delete("DELETE FROM entry WHERE key=$value", name + kind);
            await Delete("DELETE FROM entry WHERE key LIKE $value", "damaged." + name + kind + ".%");
        }
        foreach (var id in originals) await Delete("DELETE FROM original WHERE id=$value", id);
        Verify(lease); await transaction.CommitAsync(token);
        return true;
    }, token);
    public Task CollectOriginalsAsync(SchoolLease lease, CancellationToken token = default) => WithConnectionAsync(lease, async connection =>
    {
        var retained = new HashSet<string>(StringComparer.Ordinal);
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT key,payload FROM entry WHERE key LIKE 'selection.%' OR key LIKE 'analysis.%'";
            await using var reader = await read.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
            {
                var key = reader.GetString(0);
                byte[] bytes;
                // An unreadable entry may refer to any original, so nothing is collected until it is replaced.
                try { bytes = Decrypt((byte[])reader.GetValue(1), key); }
                catch (InvalidPayloadException) { return false; }
                try { retained.Add(key.StartsWith("selection.", StringComparison.Ordinal) ? DataCodec.Decode<SourceRecord>(bytes).Id : DataCodec.Decode<MaterialAnalysis>(bytes).OriginalId); }
                catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException or NotSupportedException) { return false; }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
        }
        var ids = new List<string>();
        using (var read = connection.CreateCommand())
        {
            read.CommandText = "SELECT id FROM original";
            await using var reader = await read.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token)) ids.Add(reader.GetString(0));
        }
        if (!retained.IsSubsetOf(ids.ToHashSet())) throw new InvalidDataException("保存資料の参照を確認できません。回収を停止しました。");
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids.Where(id => !retained.Contains(id)))
        {
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "DELETE FROM original WHERE id=$id"; command.Parameters.AddWithValue("$id", id); await command.ExecuteNonQueryAsync(token);
        }
        Verify(lease); await transaction.CommitAsync(token);
        return true;
    }, token);
    public async ValueTask DisposeAsync()
    {
        Volatile.Write(ref _available, false); Interlocked.Increment(ref _generation);
        await _gate.WaitAsync();
        try { _cipher?.Dispose(); _cipher = null; }
        finally { _gate.Release(); _gate.Dispose(); }
    }
}
