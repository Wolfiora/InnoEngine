using Inno.Core.Events;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorModule("tests.automation.client-retirement")]
public sealed class AutomationClientRetirementModule : EditorModule
{
    private EventHub? m_events;

    protected override void OnStart(EditorContext context)
    {
        AutomationClientRetirementProbe retirement = context.services.Get<AutomationClientRetirementProbe>();
        m_events = context.services.Get<IEditorInteractionHost>().events.CreateHub();
        m_events.Listen<EditorActionClientRetiringEvent>(message => retirement.Retire(message.clientID));
    }

    protected override void OnStop(EditorContext context)
    {
        _ = context;
        m_events?.Dispose();
        m_events = null;
    }
}
