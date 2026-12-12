namespace Inno.Editor.Avalonia;

internal sealed class PanelSelectionLock<T>
    where T : class
{
    internal T? target { get; private set; }

    internal void Lock(T selection) => target = selection;

    internal void Unlock() => target = null;
}
