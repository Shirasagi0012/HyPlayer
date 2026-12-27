#nullable enable
using System;
using System.Collections.Generic;
using Avalonia.Input;
using HyPlayer.LyricRenderer.Skia;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

public class ExpandedCanvasHost : IExpandedCanvasHost
{
    private readonly List<IExpandedCanvasLayer> _layers = new();

    public void AddLayer(IExpandedCanvasLayer layer)
    {
        if (layer is null) throw new ArgumentNullException(nameof(layer));
        if (_layers.Contains(layer)) return;

        _layers.Add(layer);
        _layers.Sort((a, b) => a.Order.CompareTo(b.Order));
    }

    public void RemoveLayer(IExpandedCanvasLayer layer) => _layers.Remove(layer);

    public void CreateResources(SkiaCanvasControl sender, CanvasDevice device)
    {
        foreach (var layer in _layers)
            layer.CreateResources(sender, device);
    }

    public void Update(SkiaCanvasControl sender, CanvasTimingInformation timing)
    {
        foreach (var layer in _layers)
            layer.Update(sender, timing);
    }

    public void Draw(SkiaCanvasControl sender, CanvasDrawingSession session, CanvasTimingInformation timing)
    {
        foreach (var layer in _layers)
            layer.Draw(sender, session, timing);
    }

    public bool NeedsFrames
    {
        get
        {
            foreach (var layer in _layers)
                if (layer.NeedsFrames)
                    return true;
            return false;
        }
    }

    public bool TryHandlePointer(PointerEventArgs args)
    {
        if (args is null) return false;
        for (var i = _layers.Count - 1; i >= 0; i--)
            if (_layers[i].TryHandlePointer(args))
                return true;
        return false;
    }
}
