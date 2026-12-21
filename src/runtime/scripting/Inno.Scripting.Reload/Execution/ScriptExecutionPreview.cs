using System;
using System.Threading;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Owns one preview in a published generation. Use on the Editor owner thread between frame exchanges.
/// The preview shares the worker process with its siblings but has its own clock, input and scene identities.
/// </summary>
public sealed class ScriptExecutionPreview : IDisposable
{
    private readonly ScriptExecutionSupervisor m_supervisor;
    private readonly ScriptExecutionIdentity m_identity;
    private readonly Guid m_id = Guid.NewGuid();
    private long m_lastImage;
    private bool m_disposed;

    internal ScriptExecutionPreview(
        ScriptExecutionSupervisor supervisor,
        ScriptExecutionIdentity identity,
        ScriptExecutionPreviewStart start
    ) {
        m_supervisor = supervisor;
        m_identity = identity;
        this.initialState = supervisor.ExchangePreviewAsync(identity, m_id, ScriptExecutionWorldCommand.OpenPreview, start)
            .AsTask()
            .GetAwaiter()
            .GetResult() ?? throw new InvalidOperationException("The worker rejected the preview scene or reached its preview limit.");
    }

    /// <summary>
    /// Gets the most recent frame's text control request, scoped to this world.
    /// </summary>
    public ScriptExecutionTextInput? textInput { get; private set; }

    /// <summary>
    /// Gets the initial seed and scene identities accepted by the worker.
    /// </summary>
    public ScriptExecutionWorldState initialState { get; }

    /// <summary>
    /// Reads this preview's current clock and scene identities without advancing simulation.
    /// </summary>
    /// <returns>
    /// A detached snapshot of this preview.
    /// </returns>
    public ScriptExecutionWorldState ReadState()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_supervisor.ExchangePreviewAsync(m_identity, m_id, ScriptExecutionWorldCommand.ReadState)
            .AsTask()
            .GetAwaiter()
            .GetResult() ?? throw new InvalidOperationException("The preview state is unavailable.");
    }

    /// <summary>
    /// Captures the original preview scene for read-only presentation between simulation frames.
    /// </summary>
    /// <returns>
    /// The bounded serialized scene, scoped to this preview's generation.
    /// </returns>
    public ReadOnlyMemory<byte> CaptureScene()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ScriptExecutionSceneSet? snapshot = m_supervisor.CapturePreviewAsync(m_identity, m_id).AsTask().GetAwaiter().GetResult();
        if (snapshot is null || snapshot.scenes.Count != 1 || snapshot.activeSceneID != initialState.activeSceneID)
        {
            throw new InvalidOperationException("The original preview scene is unavailable.");
        }
        return snapshot.scenes[0];
    }

    /// <summary>
    /// Reads a detached inspection page between simulation frames.
    /// </summary>
    /// <param name="page">
    /// World collection to inspect.
    /// </param>
    /// <param name="offset">
    /// Number of rows to skip.
    /// </param>
    /// <param name="count">
    /// Maximum number of rows to return.
    /// </param>
    /// <returns>
    /// Bounded JSON or null when the requested information is unavailable.
    /// </returns>
    public string? ReadPage(
        ScriptExecutionPage page,
        int offset,
        int count
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_supervisor.ReadPageAsync(m_identity, page, offset, count, m_id).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Reads a serialized property from the object in this preview's identity domain.
    /// </summary>
    /// <param name="target">
    /// Stable object identity, scoped to this preview.
    /// </param>
    /// <param name="name">
    /// Name of the serialized member.
    /// </param>
    /// <returns>
    /// The detached JSON value, or null if the generation, object or property is unavailable.
    /// </returns>
    public string? ReadProperty(
        Guid target,
        string name
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        return m_supervisor.ReadPropertyAsync(m_identity, target, name, m_id).AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Advances only this preview by one frame.
    /// </summary>
    /// <param name="deltaTime">
    /// A finite, non-negative interval in seconds.
    /// </param>
    /// <param name="input">
    /// A bounded snapshot consumed by this frame alone.
    /// </param>
    public void Advance(
        float deltaTime,
        ReadOnlyMemory<byte> input
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        (bool admitted, _, _, ScriptExecutionTextInput? request) = m_supervisor.AdvanceCoreAsync(
            m_identity,
            deltaTime,
            null,
            input,
            m_id,
            default
        ).AsTask().GetAwaiter().GetResult();
        if (!admitted)
        {
            throw new InvalidOperationException("The preview generation is no longer available.");
        }
        textInput = request;
    }

    /// <summary>
    /// Renders the current scene without advancing the preview or changing text input ownership.
    /// </summary>
    /// <param name="width">
    /// Physical width from one through 4096.
    /// </param>
    /// <param name="height">
    /// Physical height from one through 4096.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels this request. An interrupted exchange retires the shared worker.
    /// </param>
    /// <returns>
    /// A new image of this world or null if the renderer has no output.
    /// </returns>
    public ScriptExecutionRenderedFrame? Render(
        int width,
        int height,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (width is < 1 or > 4096 || height is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Preview dimensions must be between one and 4096.");
        }
        ScriptExecutionRenderedFrame? image = m_supervisor.RenderPreviewAsync(m_identity, m_id, (width, height), cancellationToken)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        if (image is not null)
        {
            if (image.frameNumber <= m_lastImage)
            {
                throw new InvalidOperationException("The preview renderer returned a stale image.");
            }
            m_lastImage = image.frameNumber;
        }
        return image;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        _ = m_supervisor.ExchangePreviewAsync(m_identity, m_id, ScriptExecutionWorldCommand.ClosePreview)
            .AsTask()
            .GetAwaiter()
            .GetResult();
        m_disposed = true;
    }
}
