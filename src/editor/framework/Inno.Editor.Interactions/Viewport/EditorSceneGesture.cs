using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Applies Editor actions through the one History gesture owned by a Scene viewport.
/// </summary>
public sealed class EditorSceneGesture
{
    private readonly IEditorActions m_actions;
    private EditorEditGesture? m_gesture;
    private bool m_handling;
    private bool m_canBegin;

    internal EditorSceneGesture(IEditorActions actions)
    {
        this.m_actions = actions;
    }

    /// <summary>
    /// Begins a reversible drag during pointer down or while the handler owns pointer capture.
    /// </summary>
    /// <param name="name">
    /// User-facing Undo operation name.
    /// </param>
    public void Begin(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!m_canBegin || m_gesture is not null)
        {
            throw new InvalidOperationException("A Scene drag requires pointer capture and has only one History gesture.");
        }
        m_gesture = new EditorEditGesture(m_actions, name);
    }

    /// <summary>
    /// Applies an Editor action in the current gesture, or as a discrete operation.
    /// </summary>
    /// <param name="request">
    /// The shared action request and neutral targets.
    /// </param>
    /// <returns>
    /// The result reported by the action router.
    /// </returns>
    public EditorActionResult Execute(EditorActionRequest request)
    {
        if (!m_handling)
        {
            throw new InvalidOperationException("Scene viewport edits must occur while processing input.");
        }
        return m_gesture is null ? m_actions.Execute(request) : m_gesture.Execute(request);
    }

    internal bool isActive => m_gesture is not null;

    internal EditorSceneInputResult Dispatch(
        Func<EditorSceneInput, EditorSceneInputResult> handler,
        EditorSceneInput input,
        bool canBegin
    ) {
        if (m_handling)
        {
            throw new InvalidOperationException("Scene viewport input cannot be dispatched recursively.");
        }
        m_handling = true;
        m_canBegin = canBegin;
        try
        {
            return handler(input);
        }
        finally
        {
            m_canBegin = false;
            m_handling = false;
        }
    }

    internal void Complete(bool commit)
    {
        if (m_gesture is not { } gesture)
        {
            return;
        }
        if (gesture.isActive)
        {
            if (commit)
            {
                gesture.Commit();
            }
            else
            {
                EditorActionResult result = gesture.Cancel();
                if (!result.succeeded)
                {
                    throw new InvalidOperationException($"The Scene gesture could not roll back: {result.message}");
                }
            }
        }
        m_gesture = null;
        gesture.Dispose();
    }
}
