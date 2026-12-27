#nullable enable
using Avalonia.Input;
using HyPlayer.LyricRenderer.Skia;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

public interface IExpandedCanvasHost
{
    void AddLayer(IExpandedCanvasLayer layer);
    void RemoveLayer(IExpandedCanvasLayer layer);
    void CreateResources(ISkiaCanvasHost sender, CanvasDevice device);
    void Update(ISkiaCanvasHost sender, CanvasTimingInformation timing);
    void Draw(ISkiaCanvasHost sender, CanvasDrawingSession session, CanvasTimingInformation timing);
    bool TryHandlePointer(PointerEventArgs args);
    bool NeedsFrames { get; }
}

public interface IExpandedCanvasLayer
{
    string LayerName { get; }
    int Order { get; }
    bool NeedsFrames { get; }

    void CreateResources(ISkiaCanvasHost sender, CanvasDevice device);
    void Update(ISkiaCanvasHost sender, CanvasTimingInformation timing);
    void Draw(ISkiaCanvasHost sender, CanvasDrawingSession session, CanvasTimingInformation timing);

    bool TryHandlePointer(PointerEventArgs args) => false;
}
