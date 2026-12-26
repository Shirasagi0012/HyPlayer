#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Platform.Storage;

public static class FolderAccess
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly AsyncFolderAccessCache AccessCache = new(CheckAsync, ProbeTimeout);

    public static bool IsUsable(string? path)
    {
        return AccessCache.IsUsable(path);
    }

    public static Task<bool> ProbeAsync(string? path) => AccessCache.ProbeAsync(path);

    public static void Forget(string? path)
    {
        AccessCache.Forget(path);
    }

    public static event Action<string>? AccessLost;

    public static async Task<string?> OpenPathAsync(string? path)
    {
        if (string.IsNullOrEmpty(path) || !await ProbeAsync(path).ConfigureAwait(false)) return null;
        try
        {
            if (Directory.Exists(path))
                return Path.GetFullPath(path);
        }
        catch
        {
        }

        if (AccessCache.MarkUnusable(path)) NotifyLost(path);
        return null;
    }

    private static void NotifyLost(string path)
    {
        try
        {
            AccessLost?.Invoke(path);
        }
        catch
        {
        }
    }

    public static bool IsSamePath(string? a, string? b)
    {
        if (a is null || b is null) return false;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            comparison);
    }

    private static Task<bool> CheckAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return Task.FromResult(Directory.Exists(path));
        }
        catch
        {
            return Task.FromResult(false);
        }
    }
}
