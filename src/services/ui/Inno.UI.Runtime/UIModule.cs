using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Core.Mathematics;
using Inno.Input;
using Inno.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.UI.Runtime;

/// <summary>
/// Owns retained UI contexts, imported font leases, and current-frame input for one runtime session.
/// </summary>
[RuntimeModule("inno.runtime.ui", order = -700, dependencies = ["inno.runtime.input"])]
public sealed class UIModule : RuntimeModule, IUIService, IUIInspection
{
    private readonly UIExecutionContext m_uiExecutionContext = new();
    private readonly Dictionary<UIContextHandle, Func<Vector2, Vector2?>> m_projections = [];
    private readonly Dictionary<UIContextHandle, List<UIEvent>> m_pendingEvents = [];
    private UIRenderSurface? m_hud;
    private long m_revision;
    private IUIBackend m_backend = null!;
    private UIDocumentResources m_documents = null!;
    private InputSnapshot m_input = InputSnapshot.empty;
    private bool m_backendRetired;

    /// <inheritdoc/>
    public UIContextHandle hud
    {
        get
        {
            EnsureActive();
            m_hud ??= new UIRenderSurface(this, new UIContextOptions("HUD", 1, 1));
            return m_hud.context;
        }
    }

    /// <summary>
    /// Gets the allocated game overlay without creating a document context for games that use none.
    /// </summary>
    public UIRenderSurface? hudSurface => m_hud;

    /// <summary>
    /// Delivers ordered input to the game overlay before evaluating gameplay bindings.
    /// </summary>
    /// <param name="input">
    /// The current frame mapped to the presentation viewport.
    /// </param>
    /// <param name="consume">
    /// Marks one transition handled during this call.
    /// </param>
    public void UpdateHud(
        UIInputSnapshot input,
        Action<int> consume
    ) {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(consume);
        EnsureActive();
        if (m_hud is null) return;
        m_revision++;
        m_backend.Update(m_hud.context, input, consume);
        // Pull one ordered batch for the surface, regardless of the number of displayed documents.
        IReadOnlyList<UIEvent> incoming = m_backend.DrainEvents(m_hud.context);
        if (incoming.Count == 0) return;
        if (!m_pendingEvents.TryGetValue(m_hud.context, out List<UIEvent>? pending))
        {
            pending = [];
            m_pendingEvents.Add(m_hud.context, pending);
        }
        pending.AddRange(incoming);
    }

    /// <summary>
    /// Binds this runtime to the current asynchronous execution context.
    /// </summary>
    /// <returns>
    /// The caller-owned binding scope.
    /// </returns>
    public IDisposable EnterExecutionScope()
    {
        EnsureActive();
        return m_uiExecutionContext.EnterScope(this);
    }

    /// <summary>
    /// Creates a context using this implementation's validated inputs.
    /// </summary>
    /// <param name="options">
    /// The validated configuration that controls this operation.
    /// </param>
    /// <returns>
    /// The validated ui context handle that represents the completed operation.
    /// </returns>
    public UIContextHandle CreateContext(UIContextOptions options)
    {
        EnsureActive();
        return m_backend.CreateContext(options);
    }

    /// <summary>
    /// Destroys the context after its in-flight references retire.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    public void DestroyContext(UIContextHandle context)
    {
        if (m_hud?.context == context)
        {
            throw new InvalidOperationException("The session owns the HUD context.");
        }
        m_pendingEvents.Remove(context);
        m_projections.Remove(context);
        m_revision++;
        m_documents.DestroyContext(context);
    }

    /// <inheritdoc/>
    public void SetInputProjection(
        UIContextHandle context,
        Func<Vector2, Vector2?>? project
    ) {
        EnsureActive();
        if (project is null)
        {
            m_projections.Remove(context);
        }
        else
        {
            m_projections[context] = project;
        }
        m_revision++;
    }

    /// <summary>
    /// Updates the viewport state and applies the resulting invariants.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="width">
    /// The width in logical units or pixels required by this operation.
    /// </param>
    /// <param name="height">
    /// The height in logical units or pixels required by this operation.
    /// </param>
    /// <param name="density">
    /// The density consumed by set viewport; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void SetViewport(
        UIContextHandle context,
        int width,
        int height,
        float density = 1f
    ) {
        EnsureActive();
        m_backend.SetViewport(context, width, height, density);
    }

    /// <summary>
    /// Loads a document into the specified independent UI context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="source">
    /// The source value or location read by this operation.
    /// </param>
    /// <returns>
    /// The validated ui document handle that represents the completed operation.
    /// </returns>
    public UIDocumentHandle LoadDocument(
        UIContextHandle context,
        UIDocumentSource source
    ) {
        ArgumentNullException.ThrowIfNull(source);
        EnsureActive();
        m_documents.EnsureLanguageSupported(source.language);
        return m_backend.LoadDocument(context, source);
    }

    /// <summary>
    /// Loads a document into the specified independent UI context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by load document; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// The validated ui document handle that represents the completed operation.
    /// </returns>
    public UIDocumentHandle LoadDocument(
        UIContextHandle context,
        UIDocumentAsset document
    ) {
        ArgumentNullException.ThrowIfNull(document);
        EnsureActive();
        if (document.isMissing)
        {
            throw new InvalidOperationException("The UI document asset is missing.");
        }
        UIDocumentSource source = document.source
                                  ?? throw new InvalidOperationException("The UI document has no imported runtime payload.");
        return m_documents.LoadDocument(context, source, document.implementationID, document.fonts);
    }

    /// <summary>
    /// Makes the selected document visible in its owning UI context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by show document; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void ShowDocument(
        UIContextHandle context,
        UIDocumentHandle document
    ) {
        EnsureActive();
        m_backend.ShowDocument(context, document);
    }

    /// <summary>
    /// Hides the selected document while retaining its state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by hide document; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void HideDocument(
        UIContextHandle context,
        UIDocumentHandle document
    ) {
        EnsureActive();
        m_backend.HideDocument(context, document);
    }

    /// <summary>
    /// Closes the selected document and releases its retained state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by close document; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void CloseDocument(
        UIContextHandle context,
        UIDocumentHandle document
    ) {
        m_documents.CloseDocument(context, document);
        if (m_pendingEvents.TryGetValue(context, out List<UIEvent>? pending))
        {
            pending.RemoveAll(item => item.document == document);
        }
    }

    /// <summary>
    /// Updates the text state and applies the resulting invariants.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by set text; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="elementID">
    /// The element id text validated by the set text operation.
    /// </param>
    /// <param name="text">
    /// The text text validated by the set text operation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool SetText(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        string text
    ) {
        EnsureActive();
        return m_backend.SetText(context, document, elementID, text);
    }

    /// <summary>
    /// Updates the content state and applies the resulting invariants.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by set content; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="elementID">
    /// The element id text validated by the set content operation.
    /// </param>
    /// <param name="content">
    /// The content consumed by set content; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool SetContent(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        UIDocumentFragment content
    ) {
        EnsureActive();
        m_documents.EnsureLanguageSupported(content.language);
        return m_backend.SetContent(context, document, elementID, content);
    }

    /// <summary>
    /// Updates the attribute state and applies the resulting invariants.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by set attribute; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="elementID">
    /// The element id text validated by the set attribute operation.
    /// </param>
    /// <param name="name">
    /// The human-readable name used for presentation and diagnostics.
    /// </param>
    /// <param name="value">
    /// The concrete value read or transformed by this operation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool SetAttribute(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        string name,
        string value
    ) {
        EnsureActive();
        return m_backend.SetAttribute(context, document, elementID, name, value);
    }

    /// <summary>
    /// Updates the class state and applies the resulting invariants.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// The document consumed by set class; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="elementID">
    /// The element id text validated by the set class operation.
    /// </param>
    /// <param name="className">
    /// The class name text validated by the set class operation.
    /// </param>
    /// <param name="active">
    /// Whether active behavior is enabled while set class executes.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool SetClass(
        UIContextHandle context,
        UIDocumentHandle document,
        string elementID,
        string className,
        bool active
    ) {
        EnsureActive();
        return m_backend.SetClass(context, document, elementID, className, active);
    }

    /// <summary>
    /// Registers a named RGBA texture source for UI document drawing.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="source">
    /// The source value or location read by this operation.
    /// </param>
    /// <param name="texture">
    /// The texture consumed by register texture; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="document">
    /// Optional owner of a relative image source. Omit to share the source across the context.
    /// </param>
    public void RegisterTexture(
        UIContextHandle context,
        string source,
        UITextureData texture,
        UIDocumentHandle document = default
    ) {
        EnsureActive();
        m_backend.RegisterTexture(context, source, texture, document);
    }

    /// <summary>
    /// Tests whether an interactive document element occupies the supplied point.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="position">
    /// The position consumed by has element at point; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the operation succeeds or its condition is satisfied; otherwise, <see langword="false"/>.
    /// </returns>
    public bool HasElementAtPoint(
        UIContextHandle context,
        Vector2 position
    ) {
        EnsureActive();
        return m_backend.HasElementAtPoint(context, position);
    }

    /// <summary>
    /// Recomputes owned state from the current validated inputs.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    public void Update(UIContextHandle context)
    {
        EnsureActive();
        m_revision++;
        m_backend.Update(context, new UIInputSnapshot(m_input));
    }

    /// <summary>
    /// Advances one UI context with input routed from its rendered view.
    /// </summary>
    /// <param name="context">
    /// The context that owns the active document.
    /// </param>
    /// <param name="input">
    /// Input mapped into the context's local pixel coordinates.
    /// </param>
    public void Update(
        UIContextHandle context,
        UIInputSnapshot input
    ) {
        ArgumentNullException.ThrowIfNull(input);
        EnsureActive();
        m_revision++;
        m_backend.Update(context, input);
    }

    /// <summary>
    /// Records value rendering for the current frame.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The validated ui render frame that represents the completed operation.
    /// </returns>
    public UIRenderFrame Render(UIContextHandle context)
    {
        EnsureActive();
        return m_backend.Render(context);
    }

    /// <summary>
    /// Returns and clears events emitted by this UI context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="document">
    /// When specified, consume only this document's events and leave other documents' events pending.
    /// </param>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public IReadOnlyList<UIEvent> DrainEvents(
        UIContextHandle context,
        UIDocumentHandle document = default
    ) {
        EnsureActive();
        IReadOnlyList<UIEvent> incoming = m_hud?.context == context ? [] : m_backend.DrainEvents(context);
        if (!m_pendingEvents.TryGetValue(context, out List<UIEvent>? pending))
        {
            if (!document.isValid || incoming.Count == 0) return incoming;
            pending = [];
            m_pendingEvents.Add(context, pending);
        }
        if (incoming.Count != 0) pending.AddRange(incoming);
        if (pending.Count == 0) return [];
        if (!document.isValid)
        {
            m_pendingEvents.Remove(context);
            return pending.AsReadOnly();
        }

        List<UIEvent> selected = pending.FindAll(item => item.document == document);
        pending.RemoveAll(item => item.document == document);
        return selected.AsReadOnly();
    }

    /// <inheritdoc/>
    public UIElementSnapshot[]? ReadElements(
        int offset,
        int count
    ) {
        EnsureActive();
        UIElementSnapshot[]? rows = (m_backend as IUIInspection)?.ReadElements(offset, count);
        if (rows is null) return null;
        for (int i = 0; i < rows.Length; i++)
        {
            UIElementSnapshot item = rows[i];
            Vector2? point = null;
            if (item.hit && m_projections.TryGetValue(new UIContextHandle(item.contextID), out var project))
            {
                point = project(new Vector2(item.left + item.width * 0.5f, item.top + item.height * 0.5f));
            }
            rows[i] = item with { inputX = point?.x, inputY = point?.y, revision = m_revision };
        }
        return rows;
    }

    /// <param name="context">
    /// The active module owner.
    /// </param>
    /// <inheritdoc/>
    protected override void OnStart(RuntimeContext context)
    {
        m_backend = context.services.Get<IUIBackend>();
        m_documents = new UIDocumentResources(m_backend, context.content.artifacts);
    }

    /// <summary>
    /// Captures the input service snapshot and binds script-facing UI for the complete runtime frame.
    /// </summary>
    /// <param name="context">
    /// The current runtime context.frame.
    /// </param>
    protected override void OnBeginFrame(RuntimeContext context) => m_input = InputExecutionContext.current.snapshot;

    /// <inheritdoc/>
    protected override IDisposable EnterFrameScope() => EnterExecutionScope();

    /// <summary>
    /// Releases native UI state before releasing retained font artifacts.
    /// </summary>
    /// <param name="context">
    /// The active module owner.
    /// </param>
    protected override void OnStop(RuntimeContext context)
    {
        UIRenderSurface? surface = m_hud;
        m_hud = null;
        surface?.Close();
        m_pendingEvents.Clear();
        m_projections.Clear();
        m_documents?.Dispose();
        m_input = InputSnapshot.empty;
        m_backendRetired = true;
    }

    private void EnsureActive() => ObjectDisposedException.ThrowIf(m_backendRetired, this);
}
