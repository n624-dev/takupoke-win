using System.Text.Json;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Storage;

public enum CountdownStorageState { Unloaded, Ready, Unavailable, Corrupt }

/// <summary>Countdown settings chosen by the user. They outlive the school data and hold nothing taken from private materials.</summary>
public sealed class CountdownStore(string root)
{
    public sealed class ReadException(CountdownStorageState state) : Exception("保存したカウントダウンを読み込めません。")
    { public CountdownStorageState State { get; } = state; }
    private const int MaximumBytes = 2_000_000;
    private readonly string _file = Path.Combine(Path.GetFullPath(root), "countdown.json");

    public async Task<CountdownLibrary> LoadAsync(CancellationToken token = default) =>
        await ReadAsync(token) is { } bytes ? Decode(bytes) : new();

    public Task SaveAsync(CountdownLibrary library, CancellationToken token = default)
    {
        if (!library.Valid) throw new InvalidDataException("カウントダウンの内容を確認できません。");
        var bytes = DataCodec.Encode(library);
        if (bytes.Length > MaximumBytes) throw new InvalidDataException("カウントダウンの登録が多すぎます。");
        return DataCodec.AtomicWriteAsync(_file, bytes, token);
    }

    /// <summary>Keeps the unreadable original next to the new empty settings. Returns false when the file can be read after all.</summary>
    public async Task<bool> PreserveCorruptFileAndResetAsync(CancellationToken token = default)
    {
        if (await ReadAsync(token) is not { } bytes) return false;
        try { Decode(bytes); return false; }
        catch (ReadException error) when (error.State == CountdownStorageState.Corrupt) { }
        var backup = Path.Combine(Path.GetDirectoryName(_file)!, "countdown-recovery-" + Guid.NewGuid().ToString("N") + ".json");
        await DataCodec.AtomicWriteAsync(backup, bytes, token);
        try { await SaveAsync(new(), token); }
        catch { File.Delete(backup); throw; }
        return true;
    }

    private async Task<byte[]?> ReadAsync(CancellationToken token)
    {
        try
        {
            var info = new FileInfo(_file);
            if (!info.Exists) return Directory.Exists(_file) ? throw new ReadException(CountdownStorageState.Unavailable) : null;
            if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 || info.Length > MaximumBytes)
                throw new ReadException(CountdownStorageState.Unavailable);
            return await File.ReadAllBytesAsync(_file, token);
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new ReadException(CountdownStorageState.Unavailable); }
    }
    private static CountdownLibrary Decode(byte[] bytes)
    {
        try
        {
            // Settings written by a newer version are kept for it, never offered for a reset.
            using (var document = JsonDocument.Parse(bytes))
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("version", out var version)
                    && version.TryGetInt32(out var number) && number > CountdownLibrary.CurrentVersion) throw new ReadException(CountdownStorageState.Unavailable);
            var library = DataCodec.Decode<CountdownLibrary>(bytes);
            return library.Valid ? library : throw new ReadException(CountdownStorageState.Corrupt);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        { throw new ReadException(CountdownStorageState.Corrupt); }
    }
}

/// <summary>Progress origins of class exams. Stored with the encrypted school data, so they expire with it.</summary>
public sealed record CountdownClassOrigins(IReadOnlyList<CountdownCustomOrigin> Entries, Guid? Revision = null,
    IReadOnlyList<CountdownCustomOrigin>? Pending = null)
{
    public const string Key = "countdown.origins";
    /// <summary>The readable entries; null when the stored value cannot be used at all.</summary>
    public static async Task<IReadOnlyList<CountdownCustomOrigin>?> LoadAsync(SchoolDataStore store, SchoolLease lease, CancellationToken token, Guid? committed = null)
    {
        try
        {
            var saved = await store.ReadAsync<CountdownClassOrigins>(lease, Key, token);
            if (saved is null) return [];
            var entries = saved.Revision is not null && saved.Revision == committed ? saved.Pending : saved.Entries;
            return entries is not null && CountdownCustomOrigin.AllValid(entries, isPrivate: true) ? entries : null;
        }
        catch (SchoolDataStore.InvalidPayloadException) { return null; }
    }
}
