using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPlayModeModule
{
    private readonly Dictionary<Guid, Simulation> m_simulations = [];

    internal EditorActionResult AdvanceFrames(
        int frames,
        Guid client,
        CancellationToken cancellationToken
    ) {
        if (world?.active is not { } identity || !isPaused)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "Pause Play Mode before stepping.");
        }
        long end = checked(frameCount + frames);
        long waiting = frameCount;
        return Schedule(identity.sessionID, client, () =>
        {
            if (world?.active != identity || !isPaused || frameCount > waiting)
            {
                return EditorActionResult.Failure(EditorActionStatus.Conflict, "The paused Play world changed.");
            }
            if (waiting > frameCount) return null;
            if (waiting == end) return EditorActionResult.Success();
            int chunk = (int)Math.Min(8, end - frameCount);
            if (m_controller.TrySubmitStep(chunk)) waiting += chunk;
            return null;
        }, cancellationToken);
    }

    internal bool TrySubmitStep() => m_controller.TrySubmitStep(1);

    internal EditorActionResult Schedule(
        Guid worldID,
        Guid client,
        Func<EditorActionResult?> advance,
        CancellationToken cancellationToken
    ) {
        if (m_simulations.ContainsKey(worldID))
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "This world already has a scheduled simulation.");
        }
        var completion = new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        m_simulations.Add(worldID, new Simulation(client, advance, completion, cancellationToken));
        return EditorActionResult.Pending(completion.Task);
    }

    private void PumpSimulations()
    {
        if (m_simulations.Count == 0) return;
        foreach ((Guid id, Simulation job) in m_simulations.ToArray())
        {
            EditorActionResult? result;
            try
            {
                job.cancellationToken.ThrowIfCancellationRequested();
                result = job.advance();
                if (result is null) continue;
            }
            catch (OperationCanceledException)
            {
                result = EditorActionResult.Failure(EditorActionStatus.Canceled, "Simulation canceled.");
            }
            catch (Exception error) when (RetirementPendingException.Find(error) is null)
            {
                result = EditorActionResult.Failure(EditorActionStatus.Failed, error.Message);
            }
            m_simulations.Remove(id);
            job.completion.TrySetResult(result);
        }
    }

    private void CancelSimulation(Guid? client)
    {
        foreach ((Guid id, Simulation job) in m_simulations.ToArray())
        {
            if (client.HasValue && job.client != client) continue;
            m_simulations.Remove(id);
            job.completion.TrySetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "The simulation owner retired."));
        }
    }

    private sealed record Simulation(
        Guid client,
        Func<EditorActionResult?> advance,
        TaskCompletionSource<EditorActionResult> completion,
        CancellationToken cancellationToken
    );
}
