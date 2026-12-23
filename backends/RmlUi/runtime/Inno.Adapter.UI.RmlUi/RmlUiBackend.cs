using System;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Native.UI;
using Inno.Text;
using Inno.UI;

namespace Inno.Adapter.UI.RmlUi;

/// <summary>
/// Implements retained-mode UI document processing through the pinned RmlUi native bridge.
/// </summary>
/// <remarks>
/// Use and dispose the backend on the thread that created it. Other backends on that
/// thread can share the native process host while retaining independent sessions.
/// </remarks>
public sealed unsafe partial class RmlUiBackend : IUIBackend, IUIInspection
{
    /// <summary>
    /// Identifies the RML source language shared by the importer and runtime.
    /// </summary>
    public static UIDocumentLanguageID documentLanguage { get; } = new("inno.ui-language.rml");

    private readonly int m_ownerThreadID = Environment.CurrentManagedThreadId;
    private readonly ulong m_generation = (ulong)IdentityDomainManager.instance.Allocate().value << 32;

    private static readonly UIBackendCapabilities CAPABILITIES = new(
        [documentLanguage],
        supportsFontCollectionFaces: false
    );

    private static readonly Regex FONT_FAMILY = new(
        @"(?im)(font-family\s*:\s*)([^;}]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private readonly Dictionary<string, string> m_fontAliases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ulong, InputState> m_inputStates = [];
    private readonly UiNativeModule m_module;
    private InnoUIRmlUiAdapterRuntime* m_runtime;
    private bool m_disposed;

    /// <summary>
    /// Creates and validates one isolated native UI engine.
    /// </summary>
    public RmlUiBackend()
    {
        m_module = new UiNativeModule();
        try
        {
            m_runtime = InvokeCreateSession();
            if (m_runtime is null)
            {
                throw CreateNativeException("create UI runtime", Result.UnknownError);
            }
        }
        catch
        {
            m_module.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Gets the implementation id text used by the current instance.
    /// </summary>
    public string implementationID => UIBackendID.rmlUI.value;

    /// <summary>
    /// Gets the immutable feature and limit set reported by the active graphics backend.
    /// </summary>
    public UIBackendCapabilities capabilities => CAPABILITIES;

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
        ulong value = 0;
        ThrowIfFailed(
            InvokeCreateContext(options.name, options.width, options.height, options.density, ref value),
            "create UI context"
        );
        if (value > uint.MaxValue)
        {
            ThrowIfFailed(InvokeDestroyContext(value), "destroy unrepresentable UI context");
            throw new InvalidOperationException("The UI backend exhausted its context handles.");
        }
        m_inputStates.Add(value, new InputState());
        return new UIContextHandle(m_generation | value);
    }

    /// <summary>
    /// Destroys the context after its in-flight references retire.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    public void DestroyContext(UIContextHandle context)
    {
        EnsureActive();
        ulong handle = Require(context);
        ThrowIfFailed(InvokeDestroyContext(handle), "destroy UI context");
        m_inputStates.Remove(handle);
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
        float density
    ) {
        EnsureActive();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!float.IsFinite(density) || density <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(density));
        }
        ThrowIfFailed(InvokeSetViewport(Require(context), width, height, density), "set UI viewport");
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
        EnsureActive();
        ArgumentNullException.ThrowIfNull(source);
        EnsureRml(source.language);
        ulong handle = Require(context);
        ulong document = 0;
        ThrowIfFailed(
            InvokeLoadDocument(handle, RewriteFontFamilies(source.text), source.sourceUri, ref document),
            "load UI document"
        );
        if (document > uint.MaxValue)
        {
            ThrowIfFailed(InvokeCloseDocument(handle, document), "close unrepresentable UI document");
            throw new InvalidOperationException("The UI backend exhausted its document handles.");
        }
        return new UIDocumentHandle(m_generation | document);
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
        ThrowIfFailed(InvokeShowDocument(Require(context), Require(document)), "show UI document");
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
        ThrowIfFailed(InvokeHideDocument(Require(context), Require(document)), "hide UI document");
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
        EnsureActive();
        ThrowIfFailed(InvokeCloseDocument(Require(context), Require(document)), "close UI document");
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
        ArgumentException.ThrowIfNullOrWhiteSpace(elementID);
        ArgumentNullException.ThrowIfNull(text);
        byte changed = 0;
        ThrowIfFailed(
            InvokeSetInnerMarkup(
                Require(context),
                Require(document),
                elementID,
                WebUtility.HtmlEncode(text),
                ref changed
            ),
            "set UI text"
        );
        return changed != 0;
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
        ArgumentException.ThrowIfNullOrWhiteSpace(elementID);
        EnsureRml(content.language);
        byte changed = 0;
        ThrowIfFailed(
            InvokeSetInnerMarkup(
                Require(context),
                Require(document),
                elementID,
                RewriteFontFamilies(content.text),
                ref changed
            ),
            "set UI content"
        );
        return changed != 0;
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
        ArgumentException.ThrowIfNullOrWhiteSpace(elementID);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(value);
        byte changed = 0;
        ThrowIfFailed(
            InvokeSetAttribute(Require(context), Require(document), elementID, name, value, ref changed),
            "set UI attribute"
        );
        return changed != 0;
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
        ArgumentException.ThrowIfNullOrWhiteSpace(elementID);
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        byte changed = 0;
        ThrowIfFailed(
            InvokeSetClass(
                Require(context),
                Require(document),
                elementID,
                className,
                active ? (byte)1 : (byte)0,
                ref changed
            ),
            "set UI class"
        );
        return changed != 0;
    }

    /// <summary>
    /// Registers a font face for document text rendering.
    /// </summary>
    /// <param name="registration">
    /// The registration consumed by register font; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    public void RegisterFont(UIFontRegistration registration)
    {
        EnsureActive();
        if (registration.faceIndex != 0)
        {
            throw new UICapabilityUnavailableException(UIBackendCapability.FontCollectionFaceSelection);
        }
        // All weights and styles of one declared family must share one native family.
        // Document imports give each family a private name before it reaches this backend.
        string familyHash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(registration.family.ToLowerInvariant()))
        ).ToLowerInvariant();
        string physicalFamily = $"__inno_{familyHash[..24]}";
        ReadOnlySpan<byte> data = registration.data.Span;
        using var family = new RmlUiUtf8String(physicalFamily);
        fixed (byte* bytes = data)
        {
            ThrowIfFailed(
                InvokeLoadFont(
                    bytes,
                    checked((uint)data.Length),
                    family.pointer,
                    (int)registration.style,
                    registration.weight,
                    0
                ),
                "register UI font"
            );
        }
        m_fontAliases[registration.family] = physicalFamily;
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
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(texture);
        ReadOnlySpan<byte> pixels = texture.pixels.Span;
        using var nativeSource = new RmlUiUtf8String(source);
        fixed (byte* pixelPointer = pixels)
        {
            ThrowIfFailed(
                InvokeRegisterTexture(
                    Require(context),
                    document.isValid ? Require(document) : 0,
                    nativeSource.pointer,
                    texture.width,
                    texture.height,
                    pixelPointer,
                    checked((uint)pixels.Length)
                ),
                "register UI texture"
            );
        }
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
        byte hit = 0;
        ThrowIfFailed(
            InvokeHasElementAtPoint(Require(context), (int)position.x, (int)position.y, ref hit),
            "query UI element hit"
        );
        return hit != 0;
    }

    /// <summary>
    /// Recomputes owned state from the current validated inputs.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <param name="input">
    /// The input consumed by update; ownership remains with the caller unless explicitly stated otherwise.
    /// </param>
    /// <param name="consume">
    /// Receives handled transition indices before the input frame closes.
    /// </param>
    public void Update(
        UIContextHandle context,
        UIInputSnapshot input,
        Action<int>? consume = null
    ) {
        EnsureActive();
        ArgumentNullException.ThrowIfNull(input);
        ProcessInput(context, input, consume);
        ThrowIfFailed(InvokeUpdate(Require(context)), "update UI context");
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
        ulong handle = Require(context);
        InnoUIRmlUiAdapterFrameInfo info = default;
        ThrowIfFailed(InvokeRender(handle, ref info), "render UI context");

        var builder = new UIRenderFrameBuilder();
        try
        {
            for (int meshIndex = 0; meshIndex < checked((int)info.MeshUpdateCount); ++meshIndex)
            {
                InnoUIRmlUiAdapterMeshInfo mesh = default;
                ThrowIfFailed(InvokeGetMeshInfo(handle, checked((ulong)meshIndex), ref mesh), "query UI mesh");
                var nativeVertices = new InnoUIRmlUiAdapterVertex[checked((int)mesh.VertexCount)];
                var indices = new uint[checked((int)mesh.IndexCount)];
                CopyMeshVertices(handle, mesh.Id, nativeVertices);
                CopyMeshIndices(handle, mesh.Id, indices);
                var vertices = new UIVertex[nativeVertices.Length];
                for (int vertexIndex = 0; vertexIndex < vertices.Length; ++vertexIndex)
                {
                    InnoUIRmlUiAdapterVertex value = nativeVertices[vertexIndex];
                    vertices[vertexIndex] = new(value.X, value.Y, value.U, value.V, value.Color);
                }
                builder.AddMeshUpdate(new UIMeshHandle(mesh.Id), mesh.Revision, vertices, indices);
            }
            foreach (ulong mesh in CopyReleasedMeshes(handle, info.ReleasedMeshCount))
            {
                builder.AddReleasedMesh(new UIMeshHandle(mesh));
            }

            var nativeCommands = new InnoUIRmlUiAdapterDrawCommand[checked((int)info.CommandCount)];
            CopyCommands(handle, nativeCommands);
            foreach (InnoUIRmlUiAdapterDrawCommand value in nativeCommands)
            {
                builder.AddCommand(
                    new UIDrawCommand(
                        new UIMeshHandle(value.MeshId),
                        new UITextureHandle(value.TextureId),
                        value.ScissorEnabled != 0,
                        new UIClipRectangle(value.ScissorX, value.ScissorY, value.ScissorWidth, value.ScissorHeight)
                    )
                );
            }

            for (int index = 0; index < checked((int)info.TextureUpdateCount); index++)
            {
                InnoUIRmlUiAdapterTextureInfo texture = default;
                ThrowIfFailed(InvokeGetTextureInfo(handle, checked((ulong)index), ref texture), "query UI texture");
                var pixels = new byte[checked((int)texture.ByteLength)];
                if (pixels.Length > 0)
                {
                    ThrowIfFailed(InvokeCopyTexturePixels(handle, texture.Id, pixels.AsSpan()), "copy UI texture");
                }
                builder.AddTextureUpdate(new UITextureHandle(texture.Id), texture.Revision, texture.Width, texture.Height, pixels);
            }
            foreach (ulong texture in CopyReleasedTextures(handle, info.ReleasedTextureCount))
            {
                builder.AddReleasedTexture(new UITextureHandle(texture));
            }

            UIRenderFrame frame = builder.Build();
            ThrowIfFailed(InvokeFinishFrame(handle), "finish UI frame transfer");
            return frame;
        }
        catch
        {
            // Native deltas remain pending, so a failed transfer can be retried without losing resources.
            throw;
        }
    }

    /// <summary>
    /// Returns and clears events emitted by this UI context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// An immutable snapshot of the values selected by the operation.
    /// </returns>
    public IReadOnlyList<UIEvent> DrainEvents(UIContextHandle context)
    {
        EnsureActive();
        ulong handle = Require(context);
        ulong eventCount = 0;
        ThrowIfFailed(InvokeGetEventCount(handle, ref eventCount), "query UI events");
        var events = new UIEvent[checked((int)eventCount)];
        try
        {
            for (int index = 0; index < events.Length; index++)
            {
                InnoUIRmlUiAdapterEventInfo info = default;
                ThrowIfFailed(InvokeGetEventInfo(handle, checked((ulong)index), ref info), "query UI event");
                var targetBytes = new byte[checked((int)info.TargetIdLength + 1)];
                ThrowIfFailed(
                    InvokeCopyEventTargetID(handle, checked((ulong)index), targetBytes.AsSpan()),
                    "copy UI event target"
                );
                events[index] = new UIEvent(
                    (UIEventType)info.Type,
                    info.Document == 0 ? default : new UIDocumentHandle(m_generation | info.Document),
                    Encoding.UTF8.GetString(targetBytes, 0, checked((int)info.TargetIdLength))
                );
            }
            return events;
        }
        finally
        {
            ThrowIfFailed(InvokeClearEvents(handle), "clear UI events");
        }
    }

    /// <summary>
    /// Releases every native context and document owned by this backend.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        EnsureOwnerThread();
        m_disposed = true;
        InvokeDestroySession();
        m_runtime = null;
        m_module.Dispose();
        m_inputStates.Clear();
        m_fontAliases.Clear();
    }

    private void CopyMeshVertices(
        ulong context,
        ulong mesh,
        InnoUIRmlUiAdapterVertex[] values
    ) {
        if (values.Length == 0)
        {
            return;
        }
        ThrowIfFailed(InvokeCopyMeshVertices(context, mesh, values), "copy UI mesh vertices");
    }

    private void CopyMeshIndices(
        ulong context,
        ulong mesh,
        uint[] values
    ) {
        if (values.Length == 0)
        {
            return;
        }
        ThrowIfFailed(InvokeCopyMeshIndices(context, mesh, values.AsSpan()), "copy UI mesh indices");
    }

    private void CopyCommands(
        ulong context,
        InnoUIRmlUiAdapterDrawCommand[] values
    ) {
        if (values.Length == 0)
        {
            return;
        }
        ThrowIfFailed(InvokeCopyCommands(context, values), "copy UI commands");
    }

    private ulong[] CopyReleasedMeshes(
        ulong context,
        ulong count
    ) {
        var values = new ulong[checked((int)count)];
        if (values.Length > 0)
        {
            ThrowIfFailed(InvokeCopyReleasedMeshes(context, values.AsSpan()), "copy released UI meshes");
        }
        return values;
    }

    private ulong[] CopyReleasedTextures(
        ulong context,
        ulong count
    ) {
        var values = new ulong[checked((int)count)];
        if (values.Length > 0)
        {
            ThrowIfFailed(InvokeCopyReleasedTextures(context, values.AsSpan()), "copy released UI textures");
        }
        return values;
    }

    private string RewriteFontFamilies(string source)
        => FONT_FAMILY.Replace(source, match =>
        {
            string[] requested = match.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var resolved = new List<string>(requested.Length);
            foreach (string item in requested)
            {
                string logical = item.Trim('\'', '"');
                resolved.Add(m_fontAliases.TryGetValue(logical, out string? alias) ? alias : item);
            }
            return match.Groups[1].Value + string.Join(", ", resolved);
        });

    private void EnsureActive()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        EnsureOwnerThread();
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != m_ownerThreadID)
        {
            throw new InvalidOperationException("The UI backend requires its creating thread.");
        }
    }

    private static void EnsureRml(UIDocumentLanguageID language)
    {
        if (!CAPABILITIES.Supports(language))
        {
            throw new NotSupportedException($"RmlUi adapter cannot decode UI language '{language}'.");
        }
    }

    private ulong Require(UIContextHandle context)
        => context.isValid
           ? RequireGeneration(context.value)
           : throw new ArgumentException("A valid UI context handle is required.", nameof(context));

    private ulong Require(UIDocumentHandle document)
        => document.isValid
           ? RequireGeneration(document.value)
           : throw new ArgumentException("A valid UI document handle is required.", nameof(document));

    private ulong RequireGeneration(ulong value)
    {
        // Native counters can restart once the last module reference has been released.
        if ((value & ~(ulong)uint.MaxValue) != m_generation)
        {
            throw new InvalidOperationException("The handle does not belong to this UI backend.");
        }
        return value & uint.MaxValue;
    }

    private static void ThrowIfFailed(
        Result result,
        string operation
    ) {
        if (result != Result.Success)
        {
            throw CreateNativeException(operation, result);
        }
    }

    private static InvalidOperationException CreateNativeException(
        string operation,
        Result result
    ) {
        string message = result switch
            {
                Result.InvalidArgument => "invalid argument",
                Result.OutOfMemory => "native allocation failed",
                Result.InvalidHandle => "invalid or stale handle",
                Result.BackendError => "backend operation failed",
                Result.BufferTooSmall => "transfer buffer is too small",
                Result.NotFound => "requested resource was not found",
                _ => "unknown native error"
            };
        return new InvalidOperationException($"Failed to {operation}: {message}.");
    }
}
