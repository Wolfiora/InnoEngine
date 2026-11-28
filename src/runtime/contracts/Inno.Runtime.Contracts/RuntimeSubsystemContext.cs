using System;
using Inno.Core.Diagnostics;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Extensibility.Types;
using Inno.Scripting.Api;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Exposes only foundation services and owner metadata, never a complete RuntimeSession or domain service locator.
/// </summary>
public sealed class RuntimeSubsystemContext
{
    /// <summary>
    /// Creates the explicit construction boundary for a host or session pipeline.
    /// </summary>
    /// <param name="events">
    /// The owner event dispatcher.
    /// </param>
    /// <param name="diagnostics">
    /// The shared diagnostic state owner.
    /// </param>
    /// <param name="identities">
    /// The isolated identity domain.
    /// </param>
    /// <param name="types">
    /// The active extension type catalog.
    /// </param>
    /// <param name="resources">
    /// The pipeline-owned construction lifetime.
    /// </param>
    /// <param name="lifetime">
    /// The scope in which created subsystems will live.
    /// </param>
    /// <param name="isEditMode">
    /// Whether simulation belongs to an authoring session.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A required foundation service is null.
    /// </exception>
    [ScriptingApiIgnore]
    public RuntimeSubsystemContext(
        EventDispatcher events,
        DiagnosticHub diagnostics,
        IdentityAllocator identities,
        TypeCatalog types,
        LifetimeScope resources,
        RuntimeSubsystemLifetime lifetime,
        bool isEditMode = false
    ) {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(resources);
        this.events = events;
        this.diagnostics = diagnostics;
        this.identities = identities;
        this.types = types;
        this.resources = resources;
        this.lifetime = lifetime;
        this.isEditMode = isEditMode;
    }

    /// <summary>
    /// Gets the owner-thread event dispatcher.
    /// </summary>
    public EventDispatcher events { get; }

    /// <summary>
    /// Gets the shared diagnostic state owner.
    /// </summary>
    [ScriptingApiIgnore]
    public DiagnosticHub diagnostics { get; }

    /// <summary>
    /// Gets the isolated live-object identity domain.
    /// </summary>
    [ScriptingApiIgnore]
    public IdentityAllocator identities { get; }

    /// <summary>
    /// Gets the current foundation type catalog.
    /// </summary>
    [ScriptingApiIgnore]
    public TypeCatalog types { get; }

    /// <summary>
    /// Gets resources owned by this pipeline, not by a global container.
    /// </summary>
    [ScriptingApiIgnore]
    public LifetimeScope resources { get; }

    /// <summary>
    /// Gets the owner scope used to validate binding lifetimes.
    /// </summary>
    public RuntimeSubsystemLifetime lifetime { get; }

    /// <summary>
    /// Gets whether scaled simulation should be disabled for authoring.
    /// </summary>
    public bool isEditMode { get; }
}
