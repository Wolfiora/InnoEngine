using System;
using Inno.Editor.Rendering;
using Inno.Input;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Bridges the editor host frame clock to the active Play Mode session.
/// </summary>
public sealed class EditorPlayModeLoop
{
    private static readonly IDisposable EMPTY_SCOPE = new EmptyScope();

    private EditorPlayModeController? m_owner;

    /// <summary>
    /// Gets the isolated execution services provided by the desktop product.
    /// </summary>
    public EditorPlayExecutionOptions? execution { get; init; }

    /// <summary>
    /// Gets the last completed Play input frame, or an empty frame outside Play.
    /// </summary>
    public InputSnapshot inputSnapshot => m_owner?.inputSnapshot ?? InputSnapshot.empty;

    /// <summary>
    /// Gets the immutable action results from in-process Play. Isolated workers do not publish these results.
    /// </summary>
    public InputActionFrame inputActions => m_owner?.inputActions ?? InputActionFrame.empty;

    /// <summary>
    /// Requests one Game View frame at the visible viewport size.
    /// </summary>
    /// <param name="width">
    /// Visible width in device pixels.
    /// </param>
    /// <param name="height">
    /// Visible height in device pixels.
    /// </param>
    /// <returns>
    /// The published worker output, unready until its first image, or null outside worker Play.
    /// </returns>
    public EditorViewportOutput? RequestGameOutput(
        int width,
        int height
    ) => m_owner?.RequestGameOutput(width, height);

    /// <summary>
    /// Advances the active simulation by one complete frame when Play Mode is running.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds.
    /// </param>
    public void Tick(float deltaTime) => m_owner?.Tick(deltaTime);

    /// <summary>
    /// Binds editor presentation and interaction work to the isolated Play session while simulation is
    /// active, or returns an inert scope while the editor is not presenting runtime copies.
    /// </summary>
    /// <returns>
    /// A scope that must be disposed after the current editor presentation phase completes.
    /// </returns>
    public IDisposable EnterPresentationScope() => m_owner?.EnterPresentationScope() ?? EMPTY_SCOPE;

    /// <summary>
    /// Drains the active Play session before the product tears down editor modules, history or presentation.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The session cannot retire within its deadline; the host is faulted and its dependencies must remain alive.
    /// </exception>
    public void Quiesce() => m_owner?.Quiesce();

    internal void Attach(EditorPlayModeController owner)
    {
        if (m_owner is not null && !ReferenceEquals(m_owner, owner))
        {
            throw new InvalidOperationException("The editor host already owns an active Play Mode module.");
        }
        m_owner = owner;
    }

    internal void Detach(EditorPlayModeController owner)
    {
        if (ReferenceEquals(m_owner, owner))
        {
            m_owner = null;
        }
    }

    private sealed class EmptyScope : IDisposable
    {
        /// <summary>
        /// Completes the inert presentation scope.
        /// </summary>
        public void Dispose() {}
    }
}
