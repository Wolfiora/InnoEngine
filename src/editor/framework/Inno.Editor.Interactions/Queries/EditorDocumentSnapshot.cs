using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures one open document using immutable identities and values, independently of its provider.
/// </summary>
public sealed class EditorDocumentSnapshot
{
    internal EditorDocumentSnapshot(EditorDocumentContext document)
    {
        this.documentID = document.documentID;
        this.assetID = document.assetID;
        this.assetPath = document.assetPath;
        this.providerID = document.providerID;
        this.title = document.title;
        this.isDirty = document.isDirty;
        this.isProviderAvailable = document.isProviderAvailable;
        this.viewParameters = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(document.viewParameters, StringComparer.Ordinal)
        );
    }

    /// <summary>
    /// Gets the identity of the captured open document.
    /// </summary>
    public Guid documentID { get; }

    /// <summary>
    /// Gets the persistent asset identity, or empty before allocation.
    /// </summary>
    public Guid assetID { get; }

    /// <summary>
    /// Gets the captured normalized asset path.
    /// </summary>
    public string assetPath { get; }

    /// <summary>
    /// Gets the stable provider identity.
    /// </summary>
    public string providerID { get; }

    /// <summary>
    /// Gets the captured document title.
    /// </summary>
    public string title { get; }

    /// <summary>
    /// Gets whether unsaved changes existed at capture time.
    /// </summary>
    public bool isDirty { get; }

    /// <summary>
    /// Gets whether the provider was available at capture time.
    /// </summary>
    public bool isProviderAvailable { get; }

    /// <summary>
    /// Gets an independently owned read-only copy of neutral view parameters.
    /// </summary>
    public IReadOnlyDictionary<string, string> viewParameters { get; }
}
