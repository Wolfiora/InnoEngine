using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Scripting.Execution;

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
        bool isProjected = false,
        bool requiresPause = false
    ) {
        this.target = target;
        this.inspection = inspection;
        this.contracts = contracts;
        this.json = json;
        this.unavailableReason = unavailableReason;
        this.captured = captured;
        this.readOnlyReason = readOnlyReason;
        this.isProjected = isProjected;
        this.requiresPause = requiresPause;
    }

    /// <summary>
    /// Gets whether the captured declaration and mode permit a write, subject to owner revalidation.
    /// </summary>
    public bool canWrite
        => !inspection.isReadOnly && json is not null && contracts.Count != 0 && readOnlyReason.Length == 0;

    /// <summary>
    /// Gets the exact owner of the captured value.
    /// </summary>
    public EditorObjectReference target { get; }

    /// <summary>
    /// Gets the declaration's reason for not allowing changes, if applicable.
    /// </summary>
    public string readOnlyReason { get; }

    /// <summary>
    /// Gets whether this row belongs to a detached Play target.
    /// </summary>
    public bool isProjected { get; }

    /// <summary>
    /// Gets whether a detached Edit property requires asynchronous validation by its script owner.
    /// </summary>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public bool requiresAuthoring { get; internal init; }

    /// <summary>
    /// Gets ordered section titles and descriptions supplied by the active script declaration.
    /// </summary>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public IReadOnlyList<KeyValuePair<string, string>> headers { get; internal init; } = [];

    /// <summary>
    /// Gets whether an otherwise writable field requires a paused world.
    /// </summary>
    public bool requiresPause { get; }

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

    internal ScenePropertySnapshot ForMode(bool running)
    {
        if (!running || !requiresPause || !canWrite)
        {
            return this;
        }
        return new ScenePropertySnapshot(
            target,
            inspection,
            contracts,
            json,
            unavailableReason,
            captured,
            "Pause Play to edit this property.",
            isProjected,
            requiresPause
        );
    }

    internal static IReadOnlyList<EditorActionValueContract> ReadContracts(ScriptExecutionProperty property)
        => Array.AsReadOnly(
            property.contracts.Select(static contract => new EditorActionValueContract(
                contract.contract,
                Enum.Parse<EditorActionValueKind>(contract.kind),
                contract.elementContract,
                contract.keyContract,
                contract.members.Select(
                    static member => new EditorActionValueMember(member.name, member.contract, member.canEncode, member.canDecode)
                ),
                contract.names,
                contract.reason
            )).ToArray()
        );
}
