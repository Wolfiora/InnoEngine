using Inno.Core.Input;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

// The viewport owns a local text session. Worker tokens only distinguish controls within one execution world.
internal sealed class EditorExecutionInputBridge
{
    private TextInputSession? m_session;
    private ScriptExecutionTextInput? m_request;
    private long m_generation;

    internal void Apply(
        InputRuntime input,
        ScriptExecutionTextInput? request,
        long generation
    ) {
        if (m_request == request && m_generation == generation)
        {
            return;
        }
        if (m_generation != generation || m_request?.control != request?.control)
        {
            m_session?.Dispose();
            m_session = null;
        }
        if (request is not null)
        {
            var area = new TextInputArea(request.x, request.y, request.width, request.height);
            if (m_session is null)
            {
                m_session = input.BeginTextInput(area);
            }
            else
            {
                m_session.Update(area);
            }
        }
        m_generation = generation;
        m_request = request;
    }

    internal static InputSnapshot Capture(
        InputRuntime input,
        long frameIndex,
        float deltaTime
    ) {
        var frame = new RuntimeFrame(frameIndex, 0, 0, deltaTime, deltaTime, 1, false);
        input.BeginFrame(frame);
        input.EndFrame(frame);
        return input.snapshot;
    }
}
