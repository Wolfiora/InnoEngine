using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;
using Inno.Scene.Components;
using Inno.Scripting.Api;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    /// <summary>
    /// Reads the exact Transform component for a current Play pick.
    /// </summary>
    /// <param name="pick">
    /// The detached hit captured from a Scene image.
    /// </param>
    /// <returns>
    /// The current component snapshot, or null after retirement or a miss.
    /// </returns>
    [ScriptingApiIgnore]
    public SceneObjectSnapshot? FindPickedTransform(ScenePickResult pick)
    {
        EnsureActive();
        return pick is { stale: false, target: { } target }
               ? m_workspace.playHierarchy?.GetMembers(target, SceneObjectKind.Object)?
                   .FirstOrDefault(static item => item.typeName == typeof(Transform).FullName)
               : null;
    }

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
    public async ValueTask<ScenePickResult> PickSceneAsync(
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
            return new ScenePickResult(true, null, default, default, default);
        }
        IdentityDomainID domain = hierarchy.domain;
        var pick = new ScriptExecutionScenePick(resourceEpoch, sequence, x, y);
        if (hierarchy.session.TryPickScene(identity, pick) is not { } read
            || await read.WaitAsync(cancellationToken).ConfigureAwait(false) is not { } hit
        ) {
            return new ScenePickResult(true, null, default, default, default);
        }
        if (hit == default)
        {
            return new ScenePickResult(false, null, default, default, default);
        }
        var target = new EditorObjectReference(new RuntimeIdentity(domain, hit.owner.runtimeID), hit.owner.persistentID);
        return new ScenePickResult(false, target, hit.origin, hit.horizontal, hit.vertical);
    }
}

/// <summary>
/// A detached Scene hit with optional local translation axes from the displayed image.
/// </summary>
/// <param name="stale">
/// Whether the image is unavailable and current selection must be preserved.
/// </param>
/// <param name="target">
/// The selected GameObject or null for empty space or an unavailable image.
/// </param>
/// <param name="origin">
/// The local translation of the sampled handle.
/// </param>
/// <param name="horizontal">
/// Local displacement per normalized horizontal unit.
/// </param>
/// <param name="vertical">
/// Local displacement per normalized vertical unit.
/// </param>
public readonly record struct ScenePickResult(
    bool stale,
    EditorObjectReference? target,
    Vector3 origin,
    Vector3 horizontal,
    Vector3 vertical
);
