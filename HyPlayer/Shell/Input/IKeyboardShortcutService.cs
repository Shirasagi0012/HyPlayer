using System;
using System.Collections.ObjectModel;
using Avalonia.Controls;

namespace HyPlayer.Shell.Input;

public interface IKeyboardShortcutService
{
    ObservableCollection<KeyboardShortcutEntry> Entries { get; }

    event EventHandler? MuteChanged;

    void Attach(Window window);

    void Detach(Window window);

    void BeginCapture(KeyboardShortcutEntry entry);

    void CancelCapture();

    void Clear(KeyboardShortcutEntry entry);

    void ResetAll();
}
