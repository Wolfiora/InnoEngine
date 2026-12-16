using Inno.Core.Events;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorModule("tests.automation.client-retirement")]
public sealed class AutomationClientRetirementModule : EditorModule
{
    private IEditorInteractionHost m_interactions = null!;
    private EventHub? m_events;

    protected override void OnStart(EditorContext context)
    {
        m_interactions = context.services.Get<IEditorInteractionHost>();
        _ = context;
        m_events = m_interactions.events.CreateHub();
        m_events.Listen<EditorActionClientRetiringEvent>(
            message => AutomationClientRetirementProbe.Retire(message.clientID)
        );
    }

    protected override void OnStop(EditorContext context)
    {
        _ = context;
        m_events?.Dispose();
        m_events = null;
    }
}
