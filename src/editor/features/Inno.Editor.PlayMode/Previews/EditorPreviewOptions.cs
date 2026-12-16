using System;
using System.Collections.Generic;
using Inno.Core.Execution;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Selects product-owned services for independently simulated preview sessions.
/// </summary>
/// <remarks>
/// This composition boundary is not a script API. The factory must provide independent input and transient
/// storage. Preview resources retire after the modules stop, including failed startup. Preview simulation runs
/// on the owner thread.
/// </remarks>
public sealed class EditorPreviewOptions
{
    /// <summary>
    /// Gets the shared desktop execution services. Standalone session hosts provide their own simulation modules.
    /// </summary>
    public EditorPlayExecutionOptions? execution { get; init; }

    /// <summary>
    /// Opens the viewport input source before creating a preview session. The preview owns
    /// the source and its focus registration until the session retires.
    /// </summary>
    public Func<string, LifetimeScope, InputBackend>? openInput { get; init; }

    /// <summary>
    /// Creates the local session services using the selected input configuration, or null
    /// for previews that do not need an input connection.
    /// </summary>
    public Func<RuntimeSession, InputBackend?, IReadOnlyList<object>> createServices { get; init; } = static (
        _,
        _
    ) => [];

    /// <summary>
    /// Gets the borrowed product input owner, or null for a host without interactive preview surfaces.
    /// </summary>
    public EditorViewportInputs? inputs { get; init; }

    /// <summary>
    /// Gets the maximum number of simultaneously owned previews, including candidates awaiting retirement.
    /// </summary>
    public int maxSessions { get; init; } = 8;
}
