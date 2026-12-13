using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Inno.Animation;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;

namespace Inno.Editor.Animation;

/// <summary>
/// Resolves the active animation controller from the live editor selection.
/// </summary>
public sealed class AnimationSelection
{
    /// <summary>
    /// Resolves a selected controller playing the open animation in the current simulation.
    /// </summary>
    /// <param name="context">
    /// The editor workspace supplying the active scenes and selection.
    /// </param>
    /// <param name="assetID">
    /// The persistent identity of the open animation.
    /// </param>
    /// <returns>
    /// The live controller only for the duration of the current editor update, or null if none is selected.
    /// </returns>
    [ScriptingApiIgnore]
    public IAnimationControllerPlayer? FindSelectedPlayer(
        EditorContext context,
        Guid assetID
    ) {
        if (!context.modules.TryGet(out IEditorSceneWorkspace? workspace) || workspace.canPersist
            || !context.modules.TryGet(out SceneEdits? edits)
        ) {
            return null;
        }

        List<object> targets = [];
        context.queries.GetSelection().CopyTargets(context, targets);
        object? selected = targets.LastOrDefault();
        if (selected is GameComponent { isDestroyed: false } component
            && selected is IAnimationControllerPlayer player && UsesAsset(player)
            && workspace.scenes.Contains(component.gameObject.scene)
        ) {
            return player;
        }
        return selected is GameObject { isDestroyed: false } owner && workspace.scenes.Contains(owner.scene)
               ? owner.GetComponents().OfType<IAnimationControllerPlayer>().FirstOrDefault(UsesAsset)
               : null;

        bool UsesAsset(IAnimationControllerPlayer candidate)
            => candidate is GameComponent component && edits.AccessPlayComponent(component.identity.persistentID) == component
               && candidate.controller is { isMissing: false } asset && asset.identity.persistentID == assetID;
    }
}
