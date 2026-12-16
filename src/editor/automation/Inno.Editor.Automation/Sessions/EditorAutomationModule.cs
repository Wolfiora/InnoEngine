using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

[EditorModule("automation", order = 1000)]
internal sealed class EditorAutomationModule : EditorModule
{
    private EditorAutomationServerOptions m_options = null!;
    private IEditorInteractionHost m_interactions = null!;
    private EditorAutomationServer? m_server;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_options = context.services.Get<EditorAutomationServerOptions>();
        m_interactions = context.services.Get<IEditorInteractionHost>();
        m_server = new EditorAutomationServer(m_options, m_interactions);
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => m_server!.Pump();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_server?.Dispose();
        m_server = null;
    }
}
