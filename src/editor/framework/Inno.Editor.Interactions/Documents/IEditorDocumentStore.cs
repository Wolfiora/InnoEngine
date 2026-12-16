namespace Inno.Editor.Interactions;

/// <summary>
/// Identifies engine-owned document state shared by overlapping module generations of one editor host.
/// </summary>
/// <remarks>
/// The host creates one instance per concrete store type. Implementations must provide a public
/// parameterless constructor. Modules release their documents when their last attachment stops.
/// </remarks>
public interface IEditorDocumentStore;
