using System.Collections.Generic;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Captures a readable scene property as neutral metadata and a bounded structured value.
/// </summary>
public sealed class ScenePropertySnapshot
{
    internal ScenePropertySnapshot(
        EditorObjectReference target,
        InspectionPropertyState inspection,
        IReadOnlyList<EditorActionValueContract> contracts,
        string? json,
        string unavailableReason,
        EditorValueInspection? captured = null,
        string readOnlyReason = "",
        bool requiresPausedPlay = false
    ) {
        this.target = target;
        this.inspection = inspection;
        this.contracts = contracts;
        this.json = json;
        this.unavailableReason = unavailableReason;
        this.captured = captured;
        this.readOnlyReason = readOnlyReason;
        this.requiresPausedPlay = requiresPausedPlay;
    }

    /// <summary>
    /// Gets the exact owner of the captured value.
    /// </summary>
    public EditorObjectReference target { get; }

    /// <summary>
    /// Gets the declaration's reason for not allowing changes, if applicable.
    /// </summary>
    public string readOnlyReason { get; }

    /// <summary>
    /// Gets whether an otherwise writable value can only be edited while Play is paused.
    /// </summary>
    public bool requiresPausedPlay { get; }

    /// <summary>
    /// Gets the property key, display metadata, current editability and declared numeric bounds.
    /// </summary>
    public InspectionPropertyState inspection { get; }

    /// <summary>
    /// Gets the root value contract followed by its nested declarations; no types or accessors are retained.
    /// </summary>
    public IReadOnlyList<EditorActionValueContract> contracts { get; }

    /// <summary>
    /// Gets the captured structured value, or null when capture was unavailable. A null property value is the text "null".
    /// References use owner-defined scene or asset tokens and must not be saved as persistent game content.
    /// </summary>
    public string? json { get; }

    /// <summary>
    /// Gets why this value could not be captured, or an empty string after successful capture.
    /// A failed property does not prevent reading other properties.
    /// </summary>
    public string unavailableReason { get; }

    /// <summary>
    /// Gets detached display metadata for a captured value.
    /// </summary>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public EditorValueInspection? captured { get; }
}
