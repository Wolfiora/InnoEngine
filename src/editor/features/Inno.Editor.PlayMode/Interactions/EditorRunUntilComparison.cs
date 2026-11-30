namespace Inno.Editor.PlayMode;

/// <summary>
/// Compares a runtime property value with the expected value of a <c>runtime/run-until</c> condition.
/// </summary>
public enum EditorRunUntilComparison
{
    /// <summary>
    /// The property JSON equals the expected JSON.
    /// </summary>
    Equal,

    /// <summary>
    /// The property JSON differs from the expected JSON.
    /// </summary>
    NotEqual,

    /// <summary>
    /// The numeric property is greater than the expected number.
    /// </summary>
    Greater,

    /// <summary>
    /// The numeric property is greater than or equal to the expected number.
    /// </summary>
    GreaterOrEqual,

    /// <summary>
    /// The numeric property is less than the expected number.
    /// </summary>
    Less,

    /// <summary>
    /// The numeric property is less than or equal to the expected number.
    /// </summary>
    LessOrEqual
}
