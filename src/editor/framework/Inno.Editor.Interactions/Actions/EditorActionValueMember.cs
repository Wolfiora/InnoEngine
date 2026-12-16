namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one persistent parameter member using copied neutral metadata.
/// </summary>
public sealed class EditorActionValueMember
{
    /// <summary>
    /// Creates a structural member from detached metadata.
    /// </summary>
    /// <param name="name">
    /// The exact member key.
    /// </param>
    /// <param name="contract">
    /// The exact member value contract.
    /// </param>
    /// <param name="canEncode">
    /// Whether encoding reads the member.
    /// </param>
    /// <param name="canDecode">
    /// Whether decoding restores the member.
    /// </param>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public EditorActionValueMember(
        string name,
        string contract,
        bool canEncode,
        bool canDecode
    ) {
        this.name = name;
        this.contract = contract;
        this.canEncode = canEncode;
        this.canDecode = canDecode;
    }

    /// <summary>
    /// Gets the exact persistent member key, including case.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Gets the value declaration identified in the enclosing descriptor's parameter contracts.
    /// </summary>
    public string contract { get; }

    /// <summary>
    /// Gets whether Core includes the member when capturing a typed argument.
    /// </summary>
    public bool canEncode { get; }

    /// <summary>
    /// Gets whether Core restores the member when decoding an argument.
    /// </summary>
    public bool canDecode { get; }
}
