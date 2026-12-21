using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Input;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Bridges the editor host frame clock to the active Play Mode session.
/// </summary>
public sealed class EditorPlayModeLoop
{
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
    /// Describes the active Play worker's modules and services.
    /// </summary>
    /// <returns>
    /// Detached schedule entries, or an empty list when the worker has no published hierarchy.
    /// </returns>
    public IReadOnlyList<EditorModuleInfo> DescribeModules()
        => m_owner?.world?.hierarchy?.modules.Select(static row => new EditorModuleInfo(
            row.id,
            row.name,
            row.typeName,
            row.assembly,
            row.source,
            row.status,
            row.owner,
            row.position,
            row.dependencies,
            row.isModule
        )).ToArray() ?? [];

    /// <summary>
    /// Gets the last ready size of a Play viewport in device pixels.
    /// </summary>
    /// <param name="viewportID">
    /// The logical viewport ID used to request output.
    /// </param>
    /// <returns>
    /// The presented width and height, or null when the viewport has no ready output.
    /// </returns>
    public (int width, int height)? GetPresentedSize(string viewportID)
        => viewportID switch
    {
        ScriptExecutionViewports.SCENE => m_owner?.world?.presentedViewports.scene,
        ScriptExecutionViewports.GAME => m_owner?.world?.presentedViewports.game,
        _ => null
    };

    /// <summary>
    /// Requests a worker surface at the visible viewport size. Zero hides the surface.
    /// </summary>
    /// <param name="viewportID">
    /// The logical viewport requesting an output.
    /// </param>
    /// <param name="width">
    /// Visible width in device pixels.
    /// </param>
    /// <param name="height">
    /// Visible height in device pixels.
    /// </param>
    public void RequestOutput(
        string viewportID,
        int width,
        int height
    ) => m_owner?.RequestOutput(viewportID, width, height);

    /// <summary>
    /// Queues a gesture for the current worker's Scene camera, not its gameplay input.
    /// </summary>
    /// <param name="panX">
    /// Horizontal drag relative to viewport height.
    /// </param>
    /// <param name="panY">
    /// Vertical drag relative to viewport height.
    /// </param>
    /// <param name="zoom">
    /// Logical wheel steps.
    /// </param>
    /// <param name="anchorX">
    /// Normalized horizontal position of the zoom anchor.
    /// </param>
    /// <param name="anchorY">
    /// Normalized vertical position of the zoom anchor.
    /// </param>
    /// <param name="focus">
    /// Optional current Play selection to frame.
    /// </param>
    /// <returns>
    /// Whether the gesture was admitted by the live worker controller.
    /// </returns>
    public bool NavigateScene(
        float panX,
        float panY,
        float zoom,
        float anchorX = 0.5f,
        float anchorY = 0.5f,
        EditorObjectReference? focus = null
    ) => m_owner?.NavigateScene(panX, panY, zoom, anchorX, anchorY, focus) == true;

    /// <summary>
    /// Pumps detached input and presentation receipts from the Play worker.
    /// </summary>
    /// <param name="deltaTime">
    /// The elapsed frame time in seconds.
    /// </param>
    public void Tick(float deltaTime) => m_owner?.Tick(deltaTime);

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
}
