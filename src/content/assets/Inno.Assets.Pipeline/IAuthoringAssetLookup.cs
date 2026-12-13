namespace Inno.Assets.Pipeline;

internal interface IAuthoringAssetLookup
{
    /// <summary>
    /// Gets the pipeline when the active deployment scope permits authoring.
    /// </summary>
    /// <exception cref="System.InvalidOperationException">
    /// The lookup belongs to a runtime-only deployment.
    /// </exception>
    AssetPipeline authoringPipeline { get; }
}
