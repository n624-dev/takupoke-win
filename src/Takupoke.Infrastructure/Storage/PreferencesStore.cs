using Takupoke.Core;
using System.Text.Json.Nodes;

namespace Takupoke.Infrastructure.Storage;

public sealed class PreferencesStore(string root)
{
    /// <param name="damaged">True when the file was read but its content cannot be used; false when it could not be read now.</param>
    public sealed class ReadException(bool damaged, Exception? inner = null) : Exception("個人設定を読み込めません。", inner)
    { public bool Damaged { get; } = damaged; }
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _file = Path.Combine(root, "preferences.json");
    /// <summary>The saved display language, read before the first screen is drawn. Any problem is reported later, when the settings are loaded.</summary>
    public static string SavedLanguage(string root)
    {
        try { return Decode(File.ReadAllBytes(Path.Combine(root, "preferences.json"))).Language; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ReadException) { return "system"; }
    }
    public async Task<UserPreferences> LoadAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try { return await ReadAsync(token) is { } bytes ? Decode(bytes) : new(); }
        finally { _gate.Release(); }
    }
    private async Task<byte[]?> ReadAsync(CancellationToken token)
    {
        try
        {
            if (!File.Exists(_file)) return Directory.Exists(_file) ? throw new ReadException(false) : null;
            return await File.ReadAllBytesAsync(_file, token);
        }
        catch (FileNotFoundException) { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new ReadException(false, error); }
    }
    private static UserPreferences Decode(byte[] bytes)
    {
        try { return DataCodec.Decode<UserPreferences>(bytes).Validated(); }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidDataException or NotSupportedException) { throw new ReadException(true, error); }
    }
    /// <summary>Keeps the unreadable original next to the new default settings. Returns false when the file can be read after all.</summary>
    public async Task<bool> PreserveCorruptFileAndResetAsync(CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (await ReadAsync(token) is not { } bytes) return false;
            try { Decode(bytes); return false; }
            catch (ReadException error) when (error.Damaged) { }
            var backup = Path.Combine(root, "preferences-recovery-" + Guid.NewGuid().ToString("N") + ".json");
            await DataCodec.AtomicWriteAsync(backup, bytes, token);
            try { await WriteAsync(new(), token); }
            catch { File.Delete(backup); throw; }
            return true;
        }
        finally { _gate.Release(); }
    }
    public async Task SaveAsync(UserPreferences preferences, CancellationToken token = default)
    {
        await _gate.WaitAsync(token);
        try { await WriteAsync(preferences, token); }
        finally { _gate.Release(); }
    }
    private async Task WriteAsync(UserPreferences preferences, CancellationToken token)
    {
        var saved = JsonNode.Parse(DataCodec.Encode(preferences.Validated()))!.AsObject();
        if (string.IsNullOrEmpty(preferences.SetupStep)) saved.Remove("setupStep");
        if (preferences.MainColor == "default") saved.Remove("mainColor");
        if (preferences.Language == "system") saved.Remove("language");
        if (preferences.SyllabusDepartment.Length == 0) saved.Remove("syllabusDepartment");
        if (preferences.ArtElective.Length == 0) saved.Remove("artElective");
        await DataCodec.AtomicWriteAsync(_file, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(saved, DataCodec.Options), token);
    }
}
