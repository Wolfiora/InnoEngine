using System;
using System.Threading.Tasks;

namespace Inno.Editor.Scene;

/// <summary>
/// A single isolated property gesture. Await samples in order and finish with CommitAsync or CancelAsync.
/// </summary>
public sealed class SceneFieldEdit : IDisposable
{
    private readonly Guid m_id = Guid.NewGuid();
    private readonly SceneAuthoringClient m_client;
    private readonly SceneField m_field;
    private bool m_started;
    private bool m_finished;

    internal SceneFieldEdit(
        SceneAuthoringClient client,
        SceneField field
    ) {
        m_client = client;
        m_field = field;
    }

    /// <summary>
    /// Sends an absolute replacement through the shared live editing path.
    /// </summary>
    /// <typeparam name="T">
    /// Exact field type.
    /// </typeparam>
    /// <param name="value">
    /// Current drag value.
    /// </param>
    /// <returns>
    /// Admission result. Commit confirms the final value.
    /// </returns>
    public Task<SceneEditReceipt> UpdateAsync<T>(T value)
    {
        ObjectDisposedException.ThrowIf(m_finished, this);
        ScenePropertyAssignment assignment = m_client.Assign(m_field, value);
        if (m_started && !m_field.projected) assignment.expectedJson = null;
        string argument = m_client.Encode(assignment, typeof(ScenePropertyAssignment));
        m_started = true;
        return m_client.RequestAsync<SceneEditReceipt>(
            new SceneCall(SceneActionIDs.SET_PROPERTY, [m_field.target], argument, gesture: m_id, selection: m_field.selection)
        );
    }

    /// <summary>
    /// Ends the gesture with one history entry if the value changed.
    /// </summary>
    /// <returns>
    /// The confirmed result.
    /// </returns>
    public Task<SceneEditReceipt> CommitAsync() => Finish(SceneCall.COMMIT);

    /// <summary>
    /// Restores the original value.
    /// </summary>
    /// <returns>
    /// The rollback result.
    /// </returns>
    public Task<SceneEditReceipt> CancelAsync() => Finish(SceneCall.CANCEL);

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!m_finished && m_started) _ = CancelAsync();
        m_finished = true;
    }

    private Task<SceneEditReceipt> Finish(string id)
    {
        ObjectDisposedException.ThrowIf(m_finished, this);
        m_finished = true;
        if (!m_started)
        {
            return Task.FromResult(new SceneEditReceipt(Inno.Editor.Interactions.EditorActionStatus.Succeeded, string.Empty, []));
        }
        SceneSelectionMatch? selection = id == SceneCall.COMMIT ? m_field.selection : null;
        return m_client.RequestAsync<SceneEditReceipt>(
            new SceneCall(id, selection is null ? [] : [m_field.target], gesture: m_id, selection: selection)
        );
    }
}
