namespace Inno.Scripting.Execution;

/// <summary>
/// Identifies an operation addressed to an execution worker's scene world.
/// </summary>
public enum ScriptExecutionWorldCommand
{
    /// <summary>
    /// Advances an admitted simulation frame.
    /// </summary>
    Advance,
    /// <summary>
    /// Captures the scene set at the current frame boundary.
    /// </summary>
    Capture,
    /// <summary>
    /// Replaces the scene set of a worker that has yet to advance a frame.
    /// </summary>
    RestorePreparation,
    /// <summary>
    /// Reads the current simulation counters and scene identities without serializing scene contents.
    /// </summary>
    ReadState,
    /// <summary>
    /// Advances a simulation frame and requests the next available rendered image.
    /// </summary>
    AdvanceWithOutput,
    /// <summary>
    /// Reads a serialized property on a persistent scene object between frames.
    /// </summary>
    ReadProperty,
    /// <summary>
    /// Captures or updates one object's serialized Inspector fields without advancing simulation.
    /// </summary>
    InspectObject,
    /// <summary>
    /// Restores an independent preview in the current generation.
    /// </summary>
    OpenPreview,
    /// <summary>
    /// Addresses only the next operation to an existing preview.
    /// </summary>
    AddressPreview,
    /// <summary>
    /// Retires one preview without retiring sibling worlds.
    /// </summary>
    ClosePreview,
    /// <summary>
    /// Controls the autonomous Play clock or samples the published surface.
    /// </summary>
    Control,
    /// <summary>
    /// Renders the addressed preview without advancing its clock or consuming input.
    /// </summary>
    RenderPreview,
    /// <summary>
    /// Inspects, edits or explicitly starts one Animation controller playback without advancing simulation.
    /// </summary>
    InspectAnimation
}
