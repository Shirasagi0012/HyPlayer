using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.Platform.Xaml;

public sealed class AppearanceCustomizer
{
    private const string FontResourceKey = "ContentControlThemeFontFamily";
    private static readonly string[] BackgroundFilePatterns = ["*.jpg", "*.jpeg", "*.png", "*.bmp", "*.gif", "*.webp"];

    private readonly UISettings _settings;
    private object? _defaultFont;

    public AppearanceCustomizer(UISettings settings)
    {
        _settings = settings;
    }

    public void ApplyFont()
    {
        var app = Avalonia.Application.Current;
        if (app is null) return;

        var name = _settings.CustomUiFontFamily;
        var resources = app.Resources;
        if (_defaultFont is null && resources.TryGetValue(FontResourceKey, out var original))
            _defaultFont = original;

        var mainWindow = (app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

        if (string.IsNullOrWhiteSpace(name))
        {
            if (_defaultFont is not null)
                resources[FontResourceKey] = _defaultFont;
            else
                resources.Remove(FontResourceKey);
            mainWindow?.ClearValue(TemplatedControl.FontFamilyProperty);
            return;
        }

        var font = new FontFamily(name);
        resources[FontResourceKey] = font;
        if (mainWindow is not null)
            mainWindow.FontFamily = font;
    }

    public void ApplyBackground(Image image)
    {
        var file = _settings.BackgroundImagePath;
        if (string.IsNullOrEmpty(file))
        {
            image.Source = null;
            image.Effect = null;
            image.IsVisible = false;
            return;
        }

        var fullPath = AppData.AppData.Current.GetPath(AppDataArea.Local, file);
        if (!File.Exists(fullPath))
        {
            image.Source = null;
            image.Effect = null;
            image.IsVisible = false;
            return;
        }

        if (image.Tag as string != file || image.Source is null)
        {
            image.Tag = file;
            using var stream = File.OpenRead(fullPath);
            image.Source = Bitmap.DecodeToWidth(stream, 1920);
        }

        image.Opacity = Math.Clamp(_settings.BackgroundImageOpacity, 0, 100) / 100d;
        image.Stretch = _settings.BackgroundImageStretch switch
        {
            0 => Stretch.UniformToFill,
            1 => Stretch.Uniform,
            2 => Stretch.Fill,
            _ => Stretch.None
        };
        var blurRadius = Math.Clamp(_settings.BackgroundImageBlur, 0, 60);
        image.Effect = blurRadius > 0 ? new BlurEffect { Radius = blurRadius } : null;
        image.IsVisible = true;
    }

    public async Task<bool> PickBackgroundAsync()
    {
        var storageProvider = AvaloniaPlatformBridge.TryGetMainTopLevel()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanOpen)
            return false;

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择背景图片",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("图片文件") { Patterns = BackgroundFilePatterns }
            ]
        });

        var picked = files.Count > 0 ? files[0] : null;
        var sourcePath = picked?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            return false;

        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = ".png";
        var name = $"ui_background_{DateTime.Now.Ticks}{ext}";
        var destPath = AppData.AppData.Current.GetPath(AppDataArea.Local, name);
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        await Task.Run(() => File.Copy(sourcePath, destPath, overwrite: true));

        var previous = _settings.BackgroundImagePath;
        _settings.BackgroundImagePath = name;
        DeleteLocalFile(previous);
        return true;
    }

    public Task RemoveBackgroundAsync()
    {
        var previous = _settings.BackgroundImagePath;
        _settings.BackgroundImagePath = string.Empty;
        DeleteLocalFile(previous);
        return Task.CompletedTask;
    }

    private static void DeleteLocalFile(string? name)
    {
        if (string.IsNullOrEmpty(name)) return;

        try
        {
            var fullPath = AppData.AppData.Current.GetPath(AppDataArea.Local, name);
            if (File.Exists(fullPath))
                File.Delete(fullPath);
        }
        catch
        {
        }
    }
}
