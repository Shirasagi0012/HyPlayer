using HyPlayer.Services.Abstractions;
using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace HyPlayer.Services.AppData;

internal sealed class JsonSettingsStore : ISettingsStore
{
    private const int CurrentSchemaVersion = 1;

    private readonly object syncRoot;
    private readonly string settingsPath;
    private readonly string backupPath;
    private readonly AppDataSettingsDocument document;
    private readonly string? containerName;
    private readonly List<string> startupDiagnostics;

    private JsonSettingsStore(
        object syncRoot,
        string settingsPath,
        AppDataSettingsDocument document,
        List<string> startupDiagnostics,
        string? containerName = null)
    {
        this.syncRoot = syncRoot;
        this.settingsPath = settingsPath;
        backupPath = Path.ChangeExtension(settingsPath, ".backup.json");
        this.document = document;
        this.containerName = containerName;
        this.startupDiagnostics = startupDiagnostics;
    }

    public IReadOnlyList<string> StartupDiagnostics => startupDiagnostics;

    public IReadOnlyCollection<string> Keys
    {
        get
        {
            lock (syncRoot)
                return [.. GetValuesLocked().Keys];
        }
    }

    public static JsonSettingsStore Load(string settingsPath)
    {
        var fullPath = Path.GetFullPath(settingsPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        var diagnostics = new List<string>();
        var backupPath = Path.ChangeExtension(fullPath, ".backup.json");
        var document = TryLoadDocument(fullPath, diagnostics);

        if (document is null && File.Exists(fullPath))
            PreserveCorruptFile(fullPath, diagnostics);

        document ??= TryLoadDocument(backupPath, diagnostics);
        document ??= new AppDataSettingsDocument();

        if (document.SchemaVersion > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Settings schema version {document.SchemaVersion} is newer than supported version {CurrentSchemaVersion}.");
        }

        document.Values ??= new Dictionary<string, StoredSettingValue>(StringComparer.Ordinal);
        document.Containers ??=
            new Dictionary<string, Dictionary<string, StoredSettingValue>>(StringComparer.Ordinal);

        return new JsonSettingsStore(new object(), fullPath, document, diagnostics);
    }

    public T Get<T>(string key, T defaultValue) => TryGet<T>(key, out var value) ? value : defaultValue;

    public bool TryGet<T>(string key, [MaybeNullWhen(false)] out T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (syncRoot)
        {
            if (GetValuesLocked().TryGetValue(key, out var storedValue) &&
                TryConvert(storedValue, out value))
            {
                return true;
            }
        }

        value = default;
        return false;
    }

    public void Set<T>(string key, T value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);

        var storedValue = ConvertToStoredValue(value);
        lock (syncRoot)
        {
            GetValuesLocked()[key] = storedValue;
            PersistLocked();
        }
    }

    public bool Remove(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        lock (syncRoot)
        {
            if (!GetValuesLocked().Remove(key))
                return false;

            PersistLocked();
            return true;
        }
    }

    public void Clear()
    {
        lock (syncRoot)
        {
            var values = GetValuesLocked();
            if (values.Count == 0)
                return;

            values.Clear();
            PersistLocked();
        }
    }

    public ISettingsStore GetOrCreateContainer(string name)
    {
        EnsureRootStore();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (syncRoot)
        {
            if (!document.Containers.ContainsKey(name))
            {
                document.Containers[name] = new Dictionary<string, StoredSettingValue>(StringComparer.Ordinal);
                PersistLocked();
            }

            return CreateContainerStore(name);
        }
    }

    public bool TryGetContainer(string name, [NotNullWhen(true)] out ISettingsStore? container)
    {
        EnsureRootStore();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (syncRoot)
        {
            if (document.Containers.ContainsKey(name))
            {
                container = CreateContainerStore(name);
                return true;
            }
        }

        container = null;
        return false;
    }

    public bool DeleteContainer(string name)
    {
        EnsureRootStore();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        lock (syncRoot)
        {
            if (!document.Containers.Remove(name))
                return false;

            PersistLocked();
            return true;
        }
    }

    private JsonSettingsStore CreateContainerStore(string name) =>
        new(syncRoot, settingsPath, document, startupDiagnostics, name);

    private Dictionary<string, StoredSettingValue> GetValuesLocked()
    {
        if (containerName is null)
            return document.Values;

        if (!document.Containers.TryGetValue(containerName, out var container))
            throw new InvalidOperationException($"Settings container '{containerName}' no longer exists.");

        return container;
    }

    private void EnsureRootStore()
    {
        if (containerName is not null)
            throw new InvalidOperationException("Nested settings containers are not supported.");
    }

    private void PersistLocked()
    {
        document.SchemaVersion = CurrentSchemaVersion;
        var temporaryPath = $"{settingsPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 4096,
                       FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(stream, document, AppDataJsonContext.Default.AppDataSettingsDocument);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(settingsPath))
                File.Copy(settingsPath, backupPath, overwrite: true);

            File.Move(temporaryPath, settingsPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static AppDataSettingsDocument? TryLoadDocument(string path, List<string> diagnostics)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize(stream, AppDataJsonContext.Default.AppDataSettingsDocument);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            diagnostics.Add($"Could not read settings file '{path}': {exception.Message}");
            return null;
        }
    }

    private static void PreserveCorruptFile(string path, List<string> diagnostics)
    {
        try
        {
            var corruptPath = $"{path}.corrupt-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            File.Move(path, corruptPath, overwrite: true);
            diagnostics.Add($"The unreadable settings file was preserved as '{corruptPath}'.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            diagnostics.Add($"Could not preserve unreadable settings file '{path}': {exception.Message}");
        }
    }

    private static StoredSettingValue ConvertToStoredValue<T>(T value)
    {
        object boxedValue = value!;
        var type = boxedValue.GetType();

        if (type.IsEnum)
        {
            return new StoredSettingValue
            {
                Type = "Enum",
                Value = Convert.ToInt64(boxedValue, CultureInfo.InvariantCulture)
                    .ToString(CultureInfo.InvariantCulture)
            };
        }

        return boxedValue switch
        {
            bool boolean => Create("Boolean", boolean ? "true" : "false"),
            byte number => Create("Byte", number.ToString(CultureInfo.InvariantCulture)),
            short number => Create("Int16", number.ToString(CultureInfo.InvariantCulture)),
            int number => Create("Int32", number.ToString(CultureInfo.InvariantCulture)),
            long number => Create("Int64", number.ToString(CultureInfo.InvariantCulture)),
            float number => Create("Single", number.ToString("R", CultureInfo.InvariantCulture)),
            double number => Create("Double", number.ToString("R", CultureInfo.InvariantCulture)),
            string text => Create("String", text),
            byte[] bytes => Create("ByteArray", Convert.ToBase64String(bytes)),
            _ => throw new NotSupportedException($"Settings values of type '{type.FullName}' are not supported.")
        };
    }

    private static StoredSettingValue Create(string type, string value) => new()
    {
        Type = type,
        Value = value
    };

    private static bool TryConvert<T>(StoredSettingValue storedValue, [MaybeNullWhen(false)] out T value)
    {
        try
        {
            var targetType = typeof(T);
            var nullableType = Nullable.GetUnderlyingType(targetType);
            targetType = nullableType ?? targetType;

            object converted;
            if (targetType.IsEnum)
            {
                if (!long.TryParse(storedValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var enumValue))
                {
                    value = default;
                    return false;
                }

                converted = Enum.ToObject(targetType, enumValue);
            }
            else if (targetType == typeof(bool))
            {
                converted = bool.Parse(storedValue.Value);
            }
            else if (targetType == typeof(byte))
            {
                converted = byte.Parse(storedValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            else if (targetType == typeof(short))
            {
                converted = short.Parse(storedValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            else if (targetType == typeof(int))
            {
                converted = int.Parse(storedValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            else if (targetType == typeof(long))
            {
                converted = long.Parse(storedValue.Value, NumberStyles.Integer, CultureInfo.InvariantCulture);
            }
            else if (targetType == typeof(float))
            {
                converted = float.Parse(storedValue.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            else if (targetType == typeof(double))
            {
                converted = double.Parse(storedValue.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            }
            else if (targetType == typeof(string))
            {
                converted = storedValue.Value;
            }
            else if (targetType == typeof(byte[]))
            {
                converted = Convert.FromBase64String(storedValue.Value);
            }
            else
            {
                value = default;
                return false;
            }

            value = (T)converted;
            return true;
        }
        catch (Exception exception) when (exception is FormatException or OverflowException or InvalidCastException)
        {
            value = default;
            return false;
        }
    }
}
