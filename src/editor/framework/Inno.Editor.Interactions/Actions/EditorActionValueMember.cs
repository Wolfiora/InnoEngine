namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one persistent parameter member using copied neutral metadata.
/// </summary>
public sealed class EditorActionValueMember
{
    internal EditorActionValueMember(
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
