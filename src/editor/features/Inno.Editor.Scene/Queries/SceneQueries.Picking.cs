using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    /// <summary>
    /// Asks the active Play worker to pick a displayed Scene image. Revalidate the returned
    /// reference against the current hierarchy on the Editor thread before applying selection.
    /// </summary>
    /// <param name="sessionID">
    /// The displayed image's execution session.
    /// </param>
    /// <param name="generation">
    /// The worker that produced the image.
    /// </param>
    /// <param name="viewportID">
    /// The logical Scene output.
    /// </param>
    /// <param name="resourceEpoch">
    /// The image resource generation.
    /// </param>
    /// <param name="sequence">
    /// The transferred image sequence.
    /// </param>
    /// <param name="x">
    /// Horizontal fraction from the content's left edge.
    /// </param>
    /// <param name="y">
    /// Vertical fraction from the content's top edge.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels waiting without interrupting an admitted exchange.
    /// </param>
    /// <returns>
    /// A stale result preserves selection. A current image returns the exact hit or null for empty space.
    /// </returns>
    [ScriptingApiIgnore]
    public async ValueTask<(bool stale, EditorObjectReference? target)> PickSceneAsync(
        Guid sessionID,
        long generation,
        string viewportID,
        ulong resourceEpoch,
        ulong sequence,
        float x,
        float y,
        CancellationToken cancellationToken = default
    ) {
        EnsureActive();
        cancellationToken.ThrowIfCancellationRequested();
        if (viewportID != ScriptExecutionViewports.SCENE || resourceEpoch == 0 || sequence == 0
            || x is not (>= 0 and < 1) || y is not (>= 0 and < 1)
            || m_workspace.playHierarchy is not { } hierarchy || hierarchy.session.active is not { } identity
            || identity.sessionID != sessionID || identity.generation != generation
        ) {
            return (true, null);
        }
        IdentityDomainID domain = hierarchy.domain;
        var pick = new ScriptExecutionScenePick(resourceEpoch, sequence, x, y);
        if (hierarchy.session.TryPickScene(identity, pick) is not { } read
            || await read.WaitAsync(cancellationToken).ConfigureAwait(false) is not { } hit
        ) {
            return (true, null);
        }
        return hit == default
               ? (false, null)
               : (false, new EditorObjectReference(new RuntimeIdentity(domain, hit.runtimeID), hit.persistentID));
    }
}
