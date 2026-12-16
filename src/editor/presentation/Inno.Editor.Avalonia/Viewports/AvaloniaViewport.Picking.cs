using System.Threading.Tasks;
using Avalonia;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaViewport
{
    private Task<ScenePickResult>? m_pick;
    private ulong m_pickSelectionVersion;
    private ScenePropertyProjectionInterest? m_handleInterest;
    private (ScenePickResult hit, SceneObjectSnapshot transform)? m_handle;
    private bool m_handleDown;
    private Point m_handleStart;
    private Rect m_handleRegion;
    private ulong m_handleEpoch;
    private Task<EditorActionResult>? m_translation;

    private void UpdatePick()
    {
        if (m_translation is { IsCompleted: true } edit)
        {
            m_translation = null;
            if (!edit.IsCompletedSuccessfully)
            {
                ShowStatus(edit.Exception?.GetBaseException().Message ?? "Translation canceled.");
            }
            else if (!edit.Result.succeeded)
            {
                ShowStatus(edit.Result.message);
            }
        }
        if (m_handleDown && (imageRegion != m_handleRegion || GetPlaySceneSession() is not { paused: true }))
        {
            CancelPick();
        }
        if (m_pickSelectionVersion != m_interactions.selection.version)
        {
            CancelPick();
            ClearHandleInterest();
            return;
        }
        if (m_pick is not { IsCompleted: true } pick)
        {
            return;
        }
        m_pick = null;
        if (!pick.IsCompletedSuccessfully || !IsFocused || pick.Result is not { stale: false } result
            || !m_interactions.TrySetSelection(result.target is { } hit ? [hit] : [], result.target)
        ) {
            return;
        }
        m_pickSelectionVersion = m_interactions.selection.version;
        if (!m_interactions.TryGetModule(out SceneQueries? queries) || queries?.FindPickedTransform(result) is not { } transform)
        {
            ClearHandleInterest();
            return;
        }
        m_handleInterest ??= queries.TrackPropertyProjection();
        m_handleInterest.SetTargets([transform.reference]);
        if (m_handleDown && (result.horizontal != default || result.vertical != default))
        {
            m_handle = (result, transform);
        }
    }

    private void FinishHandle(AvaloniaViewportSession session)
    {
        Vector delta = m_pointer - m_handleStart;
        if (m_handle is { } handle && delta.Length >= 3 && session.paused && IsFocused
            && m_pickSelectionVersion == m_interactions.selection.version && m_handleRegion == imageRegion
            && m_presentation.GetPresentedFrame(id)?.resourceEpoch == m_handleEpoch && m_translation is null
        ) {
            ScenePickResult hit = handle.hit;
            var assignment = new SceneTransformAssignment
            {
                expectedHierarchyRevision = handle.transform.hierarchyRevision,
                expectedLocalPosition = hit.origin,
                position = hit.origin + hit.horizontal * (float)(delta.X / imageRegion.Width)
                           + hit.vertical * (float)(delta.Y / imageRegion.Height)
            };
            EditorActionRequest request = m_interactions.CreateRequest(
                SceneActionIDs.SET_TRANSFORM,
                assignment,
                [handle.transform.reference]
            );
            EditorActionResult result = m_interactions.Execute(request);
            m_translation = result.completion ?? Task.FromResult(result);
        }
        ReleaseHandle();
    }

    private void ReleaseHandle()
    {
        if (m_handleDown)
        {
            m_handleDown = false;
            m_handle = null;
            m_sceneOverlay?.ShowDrag(default, default);
            ReleasePointer();
        }
    }

    private void CancelPick()
    {
        m_pick = null;
        ReleaseHandle();
    }

    private void ClearHandleInterest()
    {
        m_handleInterest?.Dispose();
        m_handleInterest = null;
    }
}
