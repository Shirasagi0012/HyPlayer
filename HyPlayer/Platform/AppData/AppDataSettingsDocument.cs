using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace HyPlayer.Platform.AppData;

internal sealed class AppDataSettingsDocument
{
    public int SchemaVersion { get; set; } = 1;

    public Dictionary<string, StoredSettingValue> Values { get; set; } = new(StringComparer.Ordinal);

    public Dictionary<string, Dictionary<string, StoredSettingValue>> Containers { get; set; } =
        new(StringComparer.Ordinal);
}

internal sealed class StoredSettingValue
{
    public required string Type { get; set; }

    public required string Value { get; set; }
}

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppDataSettingsDocument))]
internal sealed partial class AppDataJsonContext : JsonSerializerContext
{
}
