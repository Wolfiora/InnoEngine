using Inno.Editor.Interactions;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

[EditorModal("workspace.settings", "Settings")]
internal sealed class AvaloniaSettingsExtension(
    SettingsWindowModule module,
    IEditorInteractionHost interactions
) : AvaloniaWindowExtension
{
    /// <inheritdoc/>
    public override bool isVisible => module.isVisible;

    /// <inheritdoc/>
    public override bool blocksInteraction => false;

    internal override WindowSession? Open(EditorWorkbench workbench)
    {
        module.RefreshIfCatalogChanged();
        if (module.session is not { } session)
        {
            return null;
        }
        long revision = module.sessionRevision;
        var window = new AvaloniaSettingsWindow(session, interactions, workbench.fileBrowser.ResolveDraggedAsset, workbench.Enqueue);
        return new WindowSession(window, Advance, Close, window.Close, module.FailPresentation, window.SetAssetDragActive);

        bool Advance()
        {
            module.RefreshIfCatalogChanged();
            return module.sessionRevision == revision && module.isVisible;
        }

        void Close()
        {
            if (module.sessionRevision == revision && module.isVisible)
            {
                module.Close();
            }
        }
    }
}
