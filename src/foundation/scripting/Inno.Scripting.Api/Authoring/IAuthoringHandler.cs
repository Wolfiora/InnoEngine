namespace Inno.Scripting.Api;

/// <summary>
/// Implements a worker-local editor command. The host validates and applies the returned batch.
/// </summary>
public interface IAuthoringHandler
{
    /// <summary>
    /// Gets the immutable command description published during staging.
    /// </summary>
    AuthoringCommand command { get; }

    /// <summary>
    /// Computes edits using one immutable host query.
    /// </summary>
    /// <param name="query">
    /// The observed target and query version.
    /// </param>
    /// <returns>
    /// The ordered edits to apply as a single history operation.
    /// </returns>
    AuthoringEdit[] Execute(AuthoringQuery query);
}
