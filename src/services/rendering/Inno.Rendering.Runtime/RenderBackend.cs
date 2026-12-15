using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.References;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Runtime.Contracts;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Creates a render runtime without installing any concrete pipeline.
/// </summary>
/// <param name="device">
/// Active backend-neutral device.
/// </param>
/// <param name="diagnostics">
/// Owner-bound structured diagnostic producer.
/// </param>
/// <param name="contributors">
/// Optional frame-final contributors.
/// </param>
/// <param name="targetArtifacts">
/// Provider of immutable target artifacts. Editor hosts may provide an asynchronous authoring-backed
/// implementation, while Player hosts provide a source-free deployment implementation.
/// </param>
/// <param name="contentScopeProvider">
/// Optional host callback that supplies explicit current-frame content without coupling Rendering to Scene or documents.
/// </param>
/// <param name="primaryPresentationViewportProvider">
/// Optional host callback that selects the content region within the primary presentation surface.
/// The complete surface is used when omitted.
/// </param>
/// <param name="resourceLimits">
/// Finite native cache and asynchronous readback limits; omitted values use the engine defaults.
/// </param>
/// <param name="inputSnapshotProvider">
/// Optional host callback that reads the completed session input snapshot when output is collected.
/// </param>
/// <param name="primaryInputSurfaceSizeProvider">
/// Optional logical input extent used for pointer scaling; returns null while input has no surface.
/// </param>
/// <param name="compositionProgramProvider">
/// Backend-specific program provider used when the host composites multiple render layers.
/// </param>
/// <param name="modelOutputTarget">
/// Optional persistent color target for the host's model output. The host controls its extent at frame boundaries.
/// When omitted, models use the device's primary presentation surface.
/// </param>
/// <exception cref="ArgumentException">
/// The contributor sequence contains a null entry or the same contributor more than once.
/// No rendering generation is registered in this case.
/// </exception>
public sealed record RenderBackend(
    IRenderDevice device,
    IDiagnosticReporter diagnostics,
    IEnumerable<IRenderFrameGraphContributor>? contributors = null,
    IRenderTargetArtifactProvider? targetArtifacts = null,
    Func<ContentReadScope>? contentScopeProvider = null,
    Func<RenderPresentationSize, RenderViewport>? primaryPresentationViewportProvider = null,
    RenderResourceLimits? resourceLimits = null,
    Func<InputSnapshot>? inputSnapshotProvider = null,
    Func<RenderPresentationSize?>? primaryInputSurfaceSizeProvider = null,
    IRenderLayerCompositionProgramProvider? compositionProgramProvider = null,
    RenderTexture? modelOutputTarget = null
);
