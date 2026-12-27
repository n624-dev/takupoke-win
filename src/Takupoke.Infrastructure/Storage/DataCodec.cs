using System.Collections;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Takupoke.Infrastructure.Storage;

public static class DataCodec
{
    public static JsonSerializerOptions Options { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        MaxDepth = 64,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };
    // Older files can omit optional constructor arguments and properties with defaults.
    // Required record fields and the elements of stored collections must be usable on load.
    private static readonly JsonSerializerOptions Stored = new(Options)
    {
        RespectNullableAnnotations = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { RequireStoredFields } }
    };
    private static void RequireStoredFields(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object) return;
        var required = type.Type.GetConstructors().SelectMany(ctor => ctor.GetParameters())
            .Where(parameter => !parameter.HasDefaultValue).Select(parameter => parameter.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var property in type.Properties)
            if (property.Set is not null && !property.IsSetNullable && required.Contains(property.Name))
                property.IsRequired = true;

        var collections = type.Properties.Where(p => p.Get is not null && p.Set is not null && p.PropertyType != typeof(string)
            && p.PropertyType != typeof(byte[]) && typeof(IEnumerable).IsAssignableFrom(p.PropertyType)).ToArray();
        if (collections.Length == 0) return;
        var previous = type.OnDeserialized;
        type.OnDeserialized = value =>
        {
            previous?.Invoke(value);
            foreach (var property in collections) CheckItems(property.Get!(value));
        };
    }
    private static void CheckItems(object? value)
    {
        if (value is string or byte[] || value is not IEnumerable items) return;
        if (value is IDictionary dictionary) items = dictionary.Values;
        foreach (var item in items)
        {
            if (item is null) throw new JsonException();
            CheckItems(item);
        }
    }
    public static byte[] Encode<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    public static T Decode<T>(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        RejectDuplicates(document.RootElement);
        return document.RootElement.Deserialize<T>(Stored) ?? throw new InvalidDataException("保存情報の形式を確認できません。");
    }
    public static void RejectDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("データに重複する項目があります。");
                RejectDuplicates(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicates(item);
    }
    public static async Task AtomicWriteAsync(string file, byte[] bytes, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(bytes, token);
                await stream.FlushAsync(token);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            if (File.Exists(file)) File.Replace(temporary, file, null);
            else File.Move(temporary, file);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
