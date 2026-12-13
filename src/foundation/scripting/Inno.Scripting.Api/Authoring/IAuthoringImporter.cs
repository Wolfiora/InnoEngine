namespace Inno.Scripting.Api;

/// <summary>
/// Produces a binary runtime artifact in the Authoring worker.
/// </summary>
public interface IAuthoringImporter
{
    /// <summary>
    /// Gets the importer identity and supported source extensions.
    /// </summary>
    AuthoringImporter importer { get; }

    /// <summary>
    /// Converts detached source data into a candidate artifact.
    /// </summary>
    /// <param name="source">
    /// The immutable input of this import operation.
    /// </param>
    /// <returns>
    /// The bytes to publish through the host asset pipeline.
    /// </returns>
    byte[] Import(AuthoringSource source);
}
