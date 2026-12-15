using System;
using System.Collections.Generic;
using Inno.Core.Execution;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Selects product-owned services for independently simulated preview sessions.
/// </summary>
/// <remarks>
/// This composition boundary is not a script API. The factory must provide independent input and transient
/// storage; it must never borrow the ordinary game's input queue or persistent sandbox. Resources added to
/// the lifetime retire after the session and its subsystems. Preview simulation is owner-thread driven.
/// </remarks>
public sealed class EditorPreviewOptions
{
    /// <summary>
    /// Gets the shared desktop execution services. Standalone session hosts provide their own simulation subsystems.
    /// </summary>
    public EditorPlayExecutionOptions? execution { get; init; }

    /// <summary>
    /// Gets the factory creating fresh subsystem bindings for each candidate preview.
    /// </summary>
    public required Func<RuntimeSession, LifetimeScope, string, IReadOnlyList<RuntimeModuleRegistration>> createModules { get; init; }

    /// <summary>
    /// Creates the fixed platform objects for each local session.
    /// </summary>
    public Func<RuntimeSession, LifetimeScope, string, IReadOnlyList<object>> createBackends { get; init; } = static (
        _,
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
