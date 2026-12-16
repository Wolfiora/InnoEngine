using System;
using Inno.Rendering;

namespace Inno.Adapter.Presentation;

/// <summary>
/// Binds one worker's renderer to its independently owned presentation outputs.
/// </summary>
/// <param name="device">
/// The device transferred to the worker render host.
/// </param>
/// <param name="programs">
/// The device's layer composition programs.
/// </param>
/// <param name="openOutput">
/// Opens a logical output, or returns null when that output is unsupported.
/// </param>
public sealed record ExecutionPresentationDevice(
    IRenderDevice device,
    IRenderLayerCompositionProgramProvider programs,
    Func<string, ExecutionPresentationOutput?> openOutput
);
