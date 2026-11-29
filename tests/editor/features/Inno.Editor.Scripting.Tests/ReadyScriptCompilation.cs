using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting.Tests;

internal sealed class ReadyScriptCompilation : IEditorScriptCompilation
{
    private readonly ReadyCompilationTicket m_ticket = new();

    public bool requiresExclusiveProgress => false;
    public EditorScriptCompilationProgress progress => new(0, 0f, "Test script status.", false);

    public IScriptCompilationTicket? currentTicket => m_ticket;
    public EditorScriptCompilationState state => EditorScriptCompilationState.Ready;
    public ScriptCompilationResult? lastCompilation => null;

    public void CancelCompilation(long operationID) {}

    public IScriptCompilationTicket RequestCompilation() => m_ticket;

    private sealed class ReadyCompilationTicket : IScriptCompilationTicket
    {
        public long requestID => 1;
        public ScriptCompilationTicketState state => ScriptCompilationTicketState.Succeeded;
        public string status => "The test compilation ticket succeeded.";
        public ScriptCompilationResult? result => null;
        public bool isCompleted => true;
    }
}
