using System;
using System.Collections.Generic;

namespace HyPlayer.Services.AppData;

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
