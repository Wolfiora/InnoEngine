using System;
using Inno.Input;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Bridges the editor host frame clock to the active Play Mode session.
/// </summary>
public sealed class EditorPlayModeLoop
{
    private readonly IDisposable m_emptyScope = new EmptyScope();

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
    /// Gets the current Play identity or the empty identity outside isolated Play.
    /// </summary>
    public Guid sessionID => m_owner?.world?.active?.sessionID ?? Guid.Empty;

    /// <summary>
    /// Gets the current generation of the Play worker or zero outside isolated Play.
    /// </summary>
    public long generation => m_owner?.world?.active?.generation ?? 0;

    /// <summary>
    /// Gets the last completed frame observed by the Editor.
    /// </summary>
    public long acknowledgedFrame => m_owner?.world?.acknowledgedFrame ?? 0;

    /// <summary>
    /// Gets the worker's ready surface extent, or null until a visible frame is ready.
    /// </summary>
    public (int width, int height)? presentedSize => m_owner?.world?.presentedSize;

    /// <summary>
    /// Requests a worker surface at the visible viewport size. Zero hides the surface.
    /// </summary>
    /// <param name="width">
    /// Visible width in device pixels.
    /// </param>
    /// <param name="height">
    /// Visible height in device pixels.
    /// </param>
    public void RequestGameOutput(
        int width,
        int height
    ) => m_owner?.RequestGameOutput(width, height);

    /// <summary>
    /// Pumps detached input and presentation receipts, or ticks the local world.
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
    public IDisposable EnterPresentationScope() => m_owner?.EnterPresentationScope() ?? m_emptyScope;

    /// <summary>
    /// Drains the active Play session before the product tears down editor modules, history or presentation.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The session cannot retire within its deadline; the host is faulted and its dependencies must remain alive.
    /// </exception>
    public void Quiesce() => m_owner?.Quiesce();

    internal void Attach(EditorPlayModeController owner)
    {
        if (m_owner is not null)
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
