using System.Security.Cryptography;
using System.Text.Json;
using Takupoke.Core;

namespace Takupoke.Infrastructure.Storage;

/// <summary>The last content read from one calendar.</summary>
public sealed record SavedCalendar(DateTimeOffset FetchedAt, byte[] Content, string? ETag, DateTimeOffset? LastModified);

/// <summary>Registered calendars and their last content, all encrypted with a key of their own.
/// They belong to the user and not to the school, so they outlive the school data.</summary>
public sealed class PersonalCalendarStore(string root, IKeyProtector protector)
{
    public sealed class ReadException(Exception? inner = null) : Exception("保存した個人予定の設定を読み込めません。", inner);
    private readonly string _root = Path.Combine(Path.GetFullPath(root), "personal-calendars");
    private string KeyFile => Path.Combine(_root, "key.bin");
    private string ResetPending => Path.Combine(_root, "reset.pending");
    private string SettingsFile => Path.Combine(_root, "settings.bin");
    private string ContentFile(Guid id) => Path.Combine(_root, id.ToString("N") + ".calendar");
    private static string Purpose(Guid id) => "personal-calendar-content-" + id.ToString("N");
    private const string SettingsPurpose = "personal-calendar-settings";

    /// <exception cref="ReadException">There are settings, but they cannot be read now. Nothing is changed.</exception>
    public async Task<PersonalCalendarSettings> LoadAsync(CancellationToken token = default)
    {
        try
        {
            if (File.Exists(ResetPending)) Reset();
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(SettingsFile, token); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return new(); }
            using var cipher = await CipherAsync(create: false, token);
            var settings = DataCodec.Decode<PersonalCalendarSettings>(cipher.Decrypt(bytes, SettingsPurpose));
            return settings.Valid ? settings : throw new ReadException();
        }
        catch (Exception error) when (Unreadable(error)) { throw new ReadException(error); }
    }
    public async Task SaveAsync(PersonalCalendarSettings settings, CancellationToken token = default)
    {
        if (!settings.Valid) throw new InvalidDataException("個人予定の設定を確認できません。");
        using var cipher = await CipherAsync(create: true, token);
        await DataCodec.AtomicWriteAsync(SettingsFile, cipher.Encrypt(DataCodec.Encode(settings), SettingsPurpose), token);
    }
    /// <summary>The last content; null when there is none or it can no longer be read. It can be fetched again.</summary>
    public async Task<SavedCalendar?> LoadContentAsync(Guid id, CancellationToken token = default)
    {
        try
        {
            if (!File.Exists(ContentFile(id))) return null;
            using var cipher = await CipherAsync(create: false, token);
            return DataCodec.Decode<SavedCalendar>(cipher.Decrypt(await File.ReadAllBytesAsync(ContentFile(id), token), Purpose(id)));
        }
        catch (Exception error) when (Unreadable(error)) { return null; }
    }
    public async Task SaveContentAsync(Guid id, SavedCalendar content, CancellationToken token = default)
    {
        using var cipher = await CipherAsync(create: true, token);
        await DataCodec.AtomicWriteAsync(ContentFile(id), cipher.Encrypt(DataCodec.Encode(content), Purpose(id)), token);
    }
    // The settings are the commit point. An interruption before that leaves only unregistered content.
    public async Task RegisterAsync(PersonalCalendarSettings settings, Guid id, SavedCalendar content, CancellationToken token)
    {
        await SaveContentAsync(id, content, token);
        try { await SaveAsync(settings, token); }
        catch
        {
            TryDelete(ContentFile(id));
            throw;
        }
    }

    private static bool TryDelete(string path)
    {
        try { File.Delete(path); return true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>After a successful settings read or write, any unreferenced file is still pending deletion.</summary>
    public bool DeleteContents(IEnumerable<Guid> kept)
    {
        var names = kept.Select(id => Path.GetFileName(ContentFile(id))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var complete = true;
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root))
            {
                var name = Path.GetFileName(file);
                if (names.Contains(name)) continue;
                var parts = name.Split('.');
                if (parts is [_, _, var temporary, "tmp"] && Guid.TryParseExact(temporary, "N", out _))
                    parts = parts[..2];
                if (parts is [var id, "calendar"] && Guid.TryParseExact(id, "N", out _)
                    || parts is ["settings" or "key", "bin"] && name.EndsWith(".tmp", StringComparison.Ordinal))
                    complete &= TryDelete(file);
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        return complete;
    }
    /// <summary>Forgets every registered calendar, also when the settings can no longer be read.</summary>
    public void Reset()
    {
        // A reset can also fail to delete the settings themselves. Retry it before reading any registration.
        using (File.Create(ResetPending)) { }
        var complete = TryDelete(SettingsFile);
        complete &= DeleteContents([]);
        complete &= TryDelete(KeyFile);
        if (!complete) throw new IOException("Incomplete calendar reset.");
        File.Delete(ResetPending);
    }

    private async Task<EnvelopeCipher> CipherAsync(bool create, CancellationToken token)
    {
        byte[] key;
        if (File.Exists(KeyFile)) key = protector.Unprotect(await File.ReadAllBytesAsync(KeyFile, token));
        else
        {
            // A new key would make what is already saved unreadable for good.
            if (!create || File.Exists(SettingsFile)) throw new InvalidDataException("個人予定の鍵がありません。");
            key = RandomNumberGenerator.GetBytes(32);
            await DataCodec.AtomicWriteAsync(KeyFile, protector.Protect(key), token);
        }
        try { return key.Length == 32 ? new EnvelopeCipher(key) : throw new InvalidDataException("個人予定の鍵を確認できません。"); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
    private static bool Unreadable(Exception error) => error is IOException or UnauthorizedAccessException or CryptographicException or JsonException
        or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException;
}
