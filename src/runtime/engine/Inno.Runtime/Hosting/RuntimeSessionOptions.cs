using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Content;
using Inno.Core.Logging;
using Inno.Core.Settings;
using Inno.References;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Defines storage, scheduling, and timing policy for one runtime session.
/// </summary>
public sealed record RuntimeSessionOptions
{
    /// <summary>
    /// Gets or initializes the session role.
    /// </summary>
    public RuntimeSessionKind kind { get; init; } = RuntimeSessionKind.Edit;

    /// <summary>
    /// Gets or initializes the stable application identifier used to isolate persistent data.
    /// </summary>
    public string applicationID { get; init; } = "inno.application";

    /// <summary>
    /// Gets or initializes the immutable content store borrowed for the session lifetime.
    /// </summary>
    /// <remarks>
    /// Player sessions require this store. Edit and Play sessions may omit it when an authoring asset
    /// service is composed by the Editor.
    /// </remarks>
    public IRuntimeContentStore? contentStore { get; init; }

    /// <summary>
    /// Gets or initializes the asset lookup borrowed by a session with no deployed content store.
    /// </summary>
    public IAssetLookup? assetLookup { get; init; }

    /// <summary>
    /// Gets or initializes the project settings borrowed only while this session is executing.
    /// </summary>
    public IProjectSettingsLookup? projectSettings { get; init; }

    /// <summary>
    /// Gets or initializes the factory that composes session-owned project settings after the runtime
    /// asset database is available. It cannot be combined with borrowed <see cref="projectSettings"/>.
    /// The session disposes the returned store after retiring its modules and scenes.
    /// </summary>
    public Func<RuntimeSession, ProjectSettingsStore>? createProjectSettings { get; init; }

    /// <summary>
    /// Gets or initializes the optional factory that transfers one session log sink to this session.
    /// </summary>
    /// <remarks>
    /// The factory receives the session identity. The returned sink receives only this session's entries
    /// and is disposed during retirement when it implements <c>IDisposable</c>.
    /// A null factory leaves logging to the host router's existing sinks.
    /// </remarks>
    public Func<LogSessionID, ILogSink>? createLogSink { get; init; }

    /// <summary>
    /// Gets or initializes the runtime asset payload residency budget in bytes.
    /// </summary>
    public long assetResidencyBudgetBytes { get; init; } = 256L * 1024L * 1024L;

    /// <summary>
    /// Gets or initializes the maximum simultaneous cold asset payload preparation bytes before admission is rejected.
    /// </summary>
    public long assetPreparationBudgetBytes { get; init; } = 64L * 1024L * 1024L;

    /// <summary>
    /// Gets or initializes an explicit simulation interval in seconds. Without an override, games use the project frequency.
    /// </summary>
    public float fixedDeltaTime
    {
        get => fixedInterval ?? 1f / GameTimeSettings.DEFAULT_RATE;
        init => fixedInterval = value;
    }

    /// <summary>
    /// Gets or initializes the maximum accepted variable frame interval in seconds.
    /// </summary>
    public float maxFrameDeltaTime { get; init; } = 0.25f;

    /// <summary>
    /// Gets or initializes the maximum number of fixed updates performed by one frame tick.
    /// </summary>
    public int maxFixedStepsPerFrame { get; init; } = 8;

    /// <summary>
    /// Gets or initializes the job execution strategy owned by this session.
    /// </summary>
    public RuntimeJobExecutionMode jobExecutionMode { get; init; } = RuntimeJobExecutionMode.WorkerPool;

    /// <summary>
    /// Gets or initializes the worker count used by the work-stealing scheduler; zero selects the default.
    /// </summary>
    public int jobWorkerCount { get; init; }

    /// <summary>
    /// Provides built-in module factories and services for one session.
    /// </summary>
    public Func<RuntimeSession, IReadOnlyList<object>> createServices { get; init; } = static _ => [];

    /// <summary>
    /// Gets a value indicating whether the session activates external Runtime modules.
    /// Disable for presentation mirrors and audition workers. Explicit built-in module factories remain active.
    /// </summary>
    public bool discoverModules { get; init; } = true;

    /// <summary>
    /// Gets or initializes the seed of the session's <see cref="Random"/> stream, or null to draw one from operating
    /// system entropy.
    /// </summary>
    /// <remarks>
    /// The selected seed is reported by <see cref="RuntimeSession.randomSeed"/> so any run can be reproduced.
    /// </remarks>
    public int? randomSeed { get; init; }

    /// <summary>
    /// Gets or initializes owner-provided resolvers included in this session's immutable reference catalog.
    /// </summary>
    /// <remarks>
    /// A deployed <c>AssetDatabase</c> automatically contributes its asset resolver and must not be repeated here.
    /// </remarks>
    public IReadOnlyList<IReferenceResolver> referenceResolvers { get; init; } = [];

    internal float? fixedInterval { get; init; }
}
