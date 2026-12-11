namespace Inno.Editor.Interactions;

/// <summary>
/// Identifies the neutral shape of a declared action parameter without retaining its CLR type.
/// </summary>
public enum EditorActionValueKind
{
    /// <summary>
    /// The declaration requires an explicit converter and has no structural parameter representation.
    /// </summary>
    Opaque,
    /// <summary>
    /// A Boolean value.
    /// </summary>
    Boolean,
    /// <summary>
    /// An integer whose signedness and width are specified by the exact contract.
    /// </summary>
    Integer,
    /// <summary>
    /// A floating-point or decimal number specified by the exact contract.
    /// </summary>
    Number,
    /// <summary>
    /// A string or single character specified by the exact contract.
    /// </summary>
    Text,
    /// <summary>
    /// A universally unique identifier.
    /// </summary>
    Guid,
    /// <summary>
    /// A stable Core type identifier, never an assembly-qualified CLR activation name.
    /// </summary>
    TypeReference,
    /// <summary>
    /// A named enum declaration; its names are captured in the contract.
    /// </summary>
    Enum,
    /// <summary>
    /// A nullable value whose nonnull contract is identified by elementContract.
    /// </summary>
    Nullable,
    /// <summary>
    /// An ordered sequence whose element contract is explicit.
    /// </summary>
    Sequence,
    /// <summary>
    /// A map whose key and value contracts are explicit.
    /// </summary>
    Map,
    /// <summary>
    /// An object described exclusively by registered Core serialization members.
    /// </summary>
    Object,
    /// <summary>
    /// Independently owned byte data, represented by a Base64 string in structured requests.
    /// </summary>
    Binary,
    /// <summary>
    /// An identity reference represented and resolved by the value's explicit domain owner.
    /// </summary>
    Reference,
    /// <summary>
    /// An unordered collection of unique values whose element contract is explicit.
    /// </summary>
    Set
}
