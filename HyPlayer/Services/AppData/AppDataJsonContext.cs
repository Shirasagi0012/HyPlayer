using System.Text.Json.Serialization;

namespace HyPlayer.Services.AppData;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppDataSettingsDocument))]
internal sealed partial class AppDataJsonContext : JsonSerializerContext
{
}
