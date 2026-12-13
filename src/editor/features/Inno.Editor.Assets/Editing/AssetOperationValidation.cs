namespace Inno.Editor.Assets;

/// <summary>
/// Describes whether an editor asset operation may proceed.
/// </summary>
public readonly record struct AssetOperationValidation
{
    /// <summary>
    /// Creates a failed asset-operation validation result.
    /// </summary>
    /// <param name="message">
    /// The user-facing diagnostic explaining why the operation was rejected.
    /// </param>
    public AssetOperationValidation(string message)
        : this(false, message ?? string.Empty) {}

    /// <summary>
    /// Creates the validation result returned before an asset transaction begins.
    /// </summary>
    /// <param name="isValid">
    /// Whether the requested asset operation may proceed.
    /// </param>
    /// <param name="message">
    /// The user-facing rejection diagnostic, or an empty string for a valid result.
    /// </param>
    public AssetOperationValidation(
        bool isValid,
        string message
    ) {
        this.isValid = isValid;
        this.message = message ?? string.Empty;
    }

    /// <summary>
    /// Gets whether the operation may proceed.
    /// </summary>
    public bool isValid { get; }

    /// <summary>
    /// Gets the validation diagnostic.
    /// </summary>
    public string message { get; }
}
