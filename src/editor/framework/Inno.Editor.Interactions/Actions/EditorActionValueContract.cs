using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures one parameter declaration as immutable values that remain readable after plugin retirement.
/// </summary>
/// <remarks>
/// Nested declarations are referenced by contract name rather than recursively embedded, so recursive
/// parameter types have finite descriptions. This describes data shape, not action availability or authorization.
/// </remarks>
public sealed class EditorActionValueContract
{
    /// <summary>
    /// Creates a structural declaration from detached metadata.
    /// </summary>
    /// <param name="contract">
    /// The exact value contract identity.
    /// </param>
    /// <param name="kind">
    /// The value shape.
    /// </param>
    /// <param name="elementContract">
    /// The element, contained or map value contract.
    /// </param>
    /// <param name="keyContract">
    /// The map key contract.
    /// </param>
    /// <param name="members">
    /// Copied object members.
    /// </param>
    /// <param name="names">
    /// Copied enum names.
    /// </param>
    /// <param name="reason">
    /// Why the declaration could not be fully described.
    /// </param>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public EditorActionValueContract(
        string contract,
        EditorActionValueKind kind,
        string elementContract = "",
        string keyContract = "",
        IEnumerable<EditorActionValueMember>? members = null,
        IEnumerable<string>? names = null,
        string reason = ""
    ) {
        this.contract = contract;
        this.kind = kind;
        this.elementContract = elementContract;
        this.keyContract = keyContract;
        this.members = Array.AsReadOnly(members?.ToArray() ?? []);
        this.names = Array.AsReadOnly(names?.ToArray() ?? []);
        this.reason = reason;
    }

    /// <summary>
    /// Gets the exact declaration identity used by the action parameter contract.
    /// </summary>
    public string contract { get; }

    /// <summary>
    /// Gets the neutral data shape.
    /// </summary>
    public EditorActionValueKind kind { get; }

    /// <summary>
    /// Gets the sequence or set element, map value or nullable value contract; empty for other shapes.
    /// </summary>
    public string elementContract { get; }

    /// <summary>
    /// Gets the map key contract; empty for other shapes.
    /// </summary>
    public string keyContract { get; }

    /// <summary>
    /// Gets ordered persistent object members without any accessors or live values.
    /// </summary>
    public IReadOnlyList<EditorActionValueMember> members { get; }

    /// <summary>
    /// Gets declared enum names; empty for other shapes.
    /// </summary>
    public IReadOnlyList<string> names { get; }

    /// <summary>
    /// Gets why a structural description is unavailable; empty when the declaration is described.
    /// </summary>
    public string reason { get; }
}
