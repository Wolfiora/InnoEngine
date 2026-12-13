namespace Inno.Scripting.Api;

/// <summary>
/// Provides a versioned read-only string query.
/// </summary>
public interface IAuthoringTextQuery
{
    /// <summary>
    /// Gets the published query identity.
    /// </summary>
    AuthoringTextQuery query { get; }

    /// <summary>
    /// Reads the current value in this worker generation.
    /// </summary>
    /// <returns>
    /// A detached value suitable for presentation.
    /// </returns>
    string Capture();
}
