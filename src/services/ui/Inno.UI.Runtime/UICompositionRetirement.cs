using System;

namespace Inno.UI.Runtime;

/// <summary>
/// Describes deterministic retirement of one UI composition stream and all remaining owned resources.
/// </summary>
public sealed class UICompositionRetirement
{
    /// <summary>
    /// Creates one validated terminal retirement payload.
    /// </summary>
    /// <param name="viewID">
    /// The stable view or output identifier being retired.
    /// </param>
    /// <param name="version">
    /// The strictly positive, monotonic per-view version assigned to this retirement.
    /// </param>
    /// <param name="frame">
    /// The command-free retirement delta releasing all remaining meshes and textures.
    /// </param>
    /// <exception cref="ArgumentException">
    /// <paramref name="frame"/> contains draw commands or new resource allocations.
    /// </exception>
    public UICompositionRetirement(
        string viewID,
        ulong version,
        UIRenderFrame frame
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewID);
        ArgumentOutOfRangeException.ThrowIfZero(version);
        ArgumentNullException.ThrowIfNull(frame);
        if (frame.commands.Count > 0 || frame.meshUpdates.Count > 0 || frame.textureUpdates.Count > 0)
        {
            throw new ArgumentException("Composition retirement frame must be command-free and allocation-free.", nameof(frame));
        }

        this.viewID = viewID.Trim();
        this.version = version;
        this.frame = frame;
    }

    /// <summary>
    /// Gets the stable view or output identifier being retired.
    /// </summary>
    public string viewID { get; }

    /// <summary>
    /// Gets the monotonic per-view retirement version.
    /// </summary>
    public ulong version { get; }

    /// <summary>
    /// Gets the command-free terminal resource retirement frame.
    /// </summary>
    public UIRenderFrame frame { get; }
}
