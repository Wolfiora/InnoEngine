using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation;

[EditorModule("automation", order: 1000)]
internal sealed class EditorAutomationModule(
    EditorAutomationServerOptions options,
    EditorInteractions interactions,
    SceneQueries scenes
) : EditorModule
{
    private EditorAutomationServer? m_server;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
        => m_server = new EditorAutomationServer(options, interactions, scenes);

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => m_server!.Pump();

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_server?.Dispose();
        m_server = null;
    }
}
