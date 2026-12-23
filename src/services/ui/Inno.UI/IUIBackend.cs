using System;
using System.Collections.Generic;
using Inno.Core.Mathematics;

namespace Inno.UI;

/// <summary>
/// Defines the replaceable document, layout, input, and draw-geometry backend boundary.
/// </summary>
public interface IUIBackend : IDisposable
{
    /// <summary>
    /// Gets the stable implementation identity used by imported document artifacts.
    /// </summary>
    string implementationID { get; }

    /// <summary>
    /// Gets optional behavior and accepted document languages for this generation.
    /// </summary>
    UIBackendCapabilities capabilities { get; }

    /// <summary>
    /// Creates one independent UI context.
    /// </summary>
    /// <param name="options">
    /// Initial layout and density for the new context.
    /// </param>
    /// <returns>
    /// A handle owned by the caller until destruction.
    /// </returns>
    UIContextHandle CreateContext(UIContextOptions options);

    /// <summary>
    /// Destroys one UI context and all of its documents.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    void DestroyContext(UIContextHandle context);

    /// <summary>
    /// Changes one UI context's pixel dimensions and density.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="width">
    /// New viewport width in physical pixels.
    /// </param>
    /// <param name="height">
    /// New viewport height in physical pixels.
    /// </param>
    /// <param name="density">
    /// Physical pixels per logical layout pixel.
    /// </param>
    void SetViewport(
        UIContextHandle context,
        int width,
        int height,
        float density
    );

    /// <summary>
    /// Loads one explicitly tagged in-memory document.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="source">
    /// Tagged source or named texture source for this operation.
    /// </param>
    /// <returns>
    /// A document handle owned by the supplied context.
    /// </returns>
    UIDocumentHandle LoadDocument(
        UIContextHandle context,
        UIDocumentSource source
    );

    /// <summary>
    /// Shows one document.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    void ShowDocument(
        UIContextHandle context,
        UIDocumentHandle document
    );

    /// <summary>
    /// Hides one document.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    void HideDocument(
        UIContextHandle context,
        UIDocumentHandle document
    );

    /// <summary>
    /// Closes one document.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    void CloseDocument(
        UIContextHandle context,
        UIDocumentHandle document
    );

    /// <summary>
    /// Replaces an element's children with plain Unicode text.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    /// <param name="elementID">
    /// The target document element ID.
    /// </param>
    /// <param name="text">
    /// Plain Unicode replacement text; the implementation escapes it for its source language.
    /// </param>
    /// <returns>
    /// True when the element exists and the replacement was applied; false when the element is absent.
    /// This is not a comparison with the preceding text.
    /// </returns>
    bool SetText(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        string text
    );

    /// <summary>
    /// Replaces an element's children with an explicitly tagged source-language fragment.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    /// <param name="elementID">
    /// The target document element ID.
    /// </param>
    /// <param name="fragment">
    /// Explicitly tagged replacement document fragment.
    /// </param>
    /// <returns>
    /// True when the element exists and the fragment was applied; false when the element is absent.
    /// This is not a comparison with the preceding content.
    /// </returns>
    bool SetContent(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        UIDocumentFragment fragment
    );

    /// <summary>
    /// Sets one element attribute.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    /// <param name="elementID">
    /// The target document element ID.
    /// </param>
    /// <param name="name">
    /// Attribute name to change.
    /// </param>
    /// <param name="value">
    /// New attribute value.
    /// </param>
    /// <returns>
    /// True when the element exists and the attribute was assigned; false when the element is absent.
    /// This is not a comparison with the preceding value.
    /// </returns>
    bool SetAttribute(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        string name,
        string value
    );

    /// <summary>
    /// Activates or deactivates one element class.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="document">
    /// The document owned by the supplied context.
    /// </param>
    /// <param name="elementID">
    /// The target document element ID.
    /// </param>
    /// <param name="className">
    /// CSS class name to toggle.
    /// </param>
    /// <param name="active">
    /// Whether the CSS class is enabled.
    /// </param>
    /// <returns>
    /// True when the element exists and its class state was assigned; false when the element is absent.
    /// This is not a comparison with the preceding state.
    /// </returns>
    bool SetClass(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        string className,
        bool active
    );

    /// <summary>
    /// Registers an encoded font face in the document engine.
    /// </summary>
    /// <param name="registration">
    /// Font bytes and family metadata to register.
    /// </param>
    void RegisterFont(UIFontRegistration registration);

    /// <summary>
    /// Registers a named RGBA8 texture source.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="source">
    /// Tagged source or named texture source for this operation.
    /// </param>
    /// <param name="texture">
    /// Immutable RGBA texture data.
    /// </param>
    /// <param name="document">
    /// Optional owner of a relative image source. Omit to share the source across the context.
    /// </param>
    void RegisterTexture(
        UIContextHandle context,
        string source,
        UITextureData texture,
        UIDocumentHandle document = default
    );

    /// <summary>
    /// Tests whether a visible document element receives pointer events at a pixel location.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="position">
    /// Pointer position in context pixels.
    /// </param>
    /// <returns>
    /// True when an interactive visible element occupies the location.
    /// </returns>
    bool HasElementAtPoint(
        UIContextHandle context,
        Vector2 position
    );

    /// <summary>
    /// Processes input and advances document state.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <param name="input">
    /// The input snapshot routed to this context.
    /// </param>
    /// <param name="consume">
    /// Optional callback for the index of each handled change. Valid only during this call.
    /// </param>
    void Update(
        UIContextHandle context,
        UIInputSnapshot input,
        Action<int>? consume = null
    );

    /// <summary>
    /// Builds an immutable frame of incremental resources and ordered draws.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <returns>
    /// An immutable frame of ordered UI draws and resources.
    /// </returns>
    UIRenderFrame Render(UIContextHandle context);

    /// <summary>
    /// Drains document events queued by the preceding updates.
    /// </summary>
    /// <param name="context">
    /// The context that owns the requested document or state.
    /// </param>
    /// <returns>
    /// Events emitted since the preceding drain, in dispatch order.
    /// </returns>
    IReadOnlyList<UIEvent> DrainEvents(UIContextHandle context);
}
