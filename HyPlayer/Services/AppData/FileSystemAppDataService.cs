using HyPlayer.Services.Abstractions;
using System;
using System.Collections.Generic;
using System.IO;

namespace HyPlayer.Services.AppData;

public sealed class FileSystemAppDataService : IAppDataService
{
    private const string InstallationIdSettingKey = "AppInstallationId";

    private readonly string localPath;
    private readonly string cachePath;
    private readonly string temporaryPath;

    private FileSystemAppDataService(
        string settingsPath,
        string localPath,
        string cachePath,
        string temporaryPath)
    {
        this.localPath = EnsureDirectory(localPath);
        this.cachePath = EnsureDirectory(cachePath);
        this.temporaryPath = EnsureDirectory(temporaryPath);

        var settings = JsonSettingsStore.Load(settingsPath);
        LocalSettings = settings;
        InstallationId = GetOrCreateInstallationId(settings);
        StartupDiagnostics = settings.StartupDiagnostics;
    }

    public Guid InstallationId { get; }

    public ISettingsStore LocalSettings { get; }

    public IReadOnlyList<string> StartupDiagnostics { get; }

    public static FileSystemAppDataService CreateDefault(string applicationName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(applicationName);
        if (applicationName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException("The application name contains invalid path characters.", nameof(applicationName));

        var applicationRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            applicationName);

        return new FileSystemAppDataService(
            Path.Combine(applicationRoot, "settings.json"),
            Path.Combine(applicationRoot, "Data"),
            Path.Combine(applicationRoot, "Cache"),
            Path.Combine(Path.GetTempPath(), applicationName));
    }

    internal static FileSystemAppDataService Create(
        string settingsPath,
        string localPath,
        string cachePath,
        string temporaryPath) =>
        new(settingsPath, localPath, cachePath, temporaryPath);

    public string GetRootPath(AppDataArea area) => area switch
    {
        AppDataArea.Local => localPath,
        AppDataArea.Cache => cachePath,
        AppDataArea.Temporary => temporaryPath,
        _ => throw new ArgumentOutOfRangeException(nameof(area), area, null)
    };

    public string GetPath(AppDataArea area, params string[] segments)
    {
        ArgumentNullException.ThrowIfNull(segments);

        var root = GetRootPath(area);
        var path = root;
        foreach (var segment in segments)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(segment);
            if (Path.IsPathRooted(segment))
                throw new ArgumentException("Application data path segments must be relative.", nameof(segments));

            path = Path.Combine(path, segment);
        }

        var fullPath = Path.GetFullPath(path);
        var relativePath = Path.GetRelativePath(root, fullPath);
        if (Path.IsPathRooted(relativePath) ||
            relativePath.Equals("..", StringComparison.Ordinal) ||
            relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new ArgumentException("Application data paths cannot escape their root directory.", nameof(segments));
        }

        return fullPath;
    }

    private static string EnsureDirectory(string path)
    {
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    private static Guid GetOrCreateInstallationId(ISettingsStore settings)
    {
        if (settings.TryGet<string>(InstallationIdSettingKey, out var value) &&
            Guid.TryParse(value, out var installationId))
        {
            return installationId;
        }

        installationId = Guid.NewGuid();
        settings.Set(InstallationIdSettingKey, installationId.ToString("D"));
        return installationId;
    }
}
