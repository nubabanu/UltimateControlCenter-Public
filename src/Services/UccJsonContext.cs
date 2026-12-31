using System.IO.Pipelines;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace UltimateControlCenter.Services;

/// <summary>
/// Pre-warmed, immutable <see cref="JsonSerializerOptions"/> singletons and .NET 11
/// <see cref="PipeReader"/> / NDJSON streaming helpers so reflection metadata caches are
/// never rebuilt per call.
/// </summary>
public static class UccJson
{
    public static JsonSerializerOptions Web { get; } = CreateReadOnly(new JsonSerializerOptions(JsonSerializerDefaults.Web));

    public static JsonSerializerOptions WebIndented { get; } = CreateReadOnly(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    });

    public static JsonSerializerOptions Default { get; } = CreateReadOnly(new JsonSerializerOptions());

    public static JsonSerializerOptions Indented { get; } = CreateReadOnly(new JsonSerializerOptions
    {
        WriteIndented = true
    });

    public static JsonSerializerOptions CaseInsensitive { get; } = CreateReadOnly(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true
    });

    public static JsonSerializerOptions CaseInsensitiveIndented { get; } = CreateReadOnly(new JsonSerializerOptions
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    });

    public static JsonSerializerOptions CamelCase { get; } = CreateReadOnly(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    });

    public static JsonSerializerOptions CamelCaseIndented { get; } = CreateReadOnly(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    });

    public static ValueTask<T?> DeserializeFromPipeAsync<T>(
        PipeReader reader,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return JsonSerializer.DeserializeAsync<T>(reader, Web, ct);
    }

    public static ValueTask<T?> DeserializeFromPipeAsync<T>(
        PipeReader reader,
        JsonSerializerOptions? options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return JsonSerializer.DeserializeAsync<T>(reader, options ?? Web, ct);
    }

    public static Task SerializeJsonLinesAsync<T>(
        Stream stream,
        IAsyncEnumerable<T> items,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(items);
        return JsonSerializer.SerializeAsyncEnumerable(stream, items, topLevelValues: true, Web, ct);
    }

    public static Task SerializeJsonLinesAsync<T>(
        Stream stream,
        IAsyncEnumerable<T> items,
        JsonSerializerOptions? options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(items);
        return JsonSerializer.SerializeAsyncEnumerable(stream, items, topLevelValues: true, options ?? Web, ct);
    }

    private static JsonSerializerOptions CreateReadOnly(JsonSerializerOptions options)
    {
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>
/// Compile-time <see cref="JsonSerializerContext"/> for high-frequency UCC event bus,
/// profile, and key-value dictionary payloads.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(LiveAppEvent))]
[JsonSerializable(typeof(LiveEventJumpTarget))]
[JsonSerializable(typeof(LiveEventUndoAction))]
[JsonSerializable(typeof(List<LiveAppEvent>))]
[JsonSerializable(typeof(PcProfile))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, object?>))]
public partial class UccJsonContext : JsonSerializerContext
{
    public JsonTypeInfo<LiveAppEvent> LiveEventItem => LiveAppEvent;
    public JsonTypeInfo<List<LiveAppEvent>> ListLiveEventItem => ListLiveAppEvent;
}
