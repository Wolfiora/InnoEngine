using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorDocumentStatus : UserControl
{
    /// <summary>
    /// Initializes the shared document status indicator.
    /// </summary>
    public EditorDocumentStatus()
    {
        InitializeComponent();
    }

    internal string status
    {
        set => StatusText.Text = value;
    }

    internal void Present(
        string status,
        bool isDirty = false
    ) {
        this.status = status;
        UnsavedIndicator.IsVisible = isDirty;
    }
}
