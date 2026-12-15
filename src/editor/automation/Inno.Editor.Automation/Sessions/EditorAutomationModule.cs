using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

[EditorModule("automation", order = 1000)]
internal sealed class EditorAutomationModule(
    EditorAutomationServerOptions options,
    IEditorInteractionHost interactions
) : EditorModule
{
    private EditorAutomationServer? m_server;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
        => m_server = new EditorAutomationServer(options, interactions);

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => m_server!.Pump();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_server?.Dispose();
        m_server = null;
    }
}
