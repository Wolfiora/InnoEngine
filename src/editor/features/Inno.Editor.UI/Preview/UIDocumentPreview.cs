using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Inno.Adapter.UI;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Text;
using Inno.UI;
using Inno.UI.Assets;
using Inno.UI.Runtime;

namespace Inno.Editor.UI;

/// <summary>
/// Captures an open UI source draft through an independent backend and context on the Editor owner thread.
/// </summary>
[EditorModule("ui.document-preview", order = 175)]
public sealed class UIDocumentPreview : EditorModule
{
    private static readonly UTF8Encoding UTF8 = new(false, true);

    private UIDocumentDrafts m_documents = null!;
    private TypeCatalog m_types = null!;
    private AssetPipeline m_assets = null!;
    private AssetSourceStore m_sources = null!;
    private IUIBackendFactory m_backends = null!;

    /// <summary>
    /// Tests whether the open document is served by the built-in UI source provider.
    /// </summary>
    /// <param name="document">
    /// The live document borrowed from the current workspace.
    /// </param>
    /// <returns>
    /// True when the shared provider can supply the draft to this preview.
    /// </returns>
    public bool CanCapture(EditorDocumentContext document)
        => document.isProviderAvailable && document.providerID == m_documents.providerID;

    /// <summary>
    /// Analyzes the current draft and captures a detached first frame. The backend is disposed before this call returns.
    /// </summary>
    /// <param name="document">
    /// The live document borrowed from the current workspace.
    /// </param>
    /// <param name="options">
    /// The requested viewport size, density and context name.
    /// </param>
    /// <returns>
    /// A complete frame and diagnostics. A failed candidate leaves any previously displayed frame with its caller.
    /// </returns>
    public (UIRenderFrame? frame, IReadOnlyList<UIDocumentDiagnostic> diagnostics) Capture(
        EditorDocumentContext document,
        UIContextOptions options
    ) {
        try
        {
            using IDisposable operation = m_types.AcquireOperation("Capture UI document preview");
            if (!CanCapture(document) || !m_documents.TryRead(document, out EditorTextSnapshot? snapshot))
            {
                return Failure("ui.preview.source", "The UI source draft is unavailable.");
            }
            AssetPath path = AssetPath.Parse(snapshot.assetPath);
            if (!UIDocumentDrafts.TryReadSelection(m_assets, path, out UIDocumentLanguageID language, out string backend))
            {
                return Failure("ui.preview.selection", $"No valid language and backend are available for '{path}'.");
            }
            using var frontends = new UIDocumentFrontendRegistry(m_types);
            UIDocumentAnalysis analysis = frontends.Analyze(
                language,
                new UIDocumentSourceFile(path.ToString(), snapshot.text, ReadSource)
            );
            if (!analysis.succeeded)
            {
                return (null, analysis.diagnostics);
            }
            IReadOnlyList<UIDocumentFontFace> fonts = UIDocumentImportPipeline.ResolveFonts(analysis, m_assets.Load<FontAsset>);
            IUIBackend device = m_backends.CreateBackend(new UIBackendID(backend));
            using var resources = new UIDocumentResources(device, m_assets.ForScope(AssetDeploymentScope.AuthoringOnly));
            UIContextHandle context = device.CreateContext(options);
            try
            {
                var source = new UIDocumentSource(language, analysis.text!, $"innoasset://{path.source.value}/{path.localPath}");
                UIDocumentHandle handle = resources.LoadDocument(context, source, backend, fonts);
                device.ShowDocument(context, handle);
                device.Update(context, new UIInputSnapshot(InputSnapshot.empty));
                return (device.Render(context), analysis.diagnostics);
            }
            finally
            {
                resources.DestroyContext(context);
            }
        }
        catch (Exception error) when (IsPreviewFailure(error))
        {
            return Failure("ui.preview.capture", error.Message);
        }
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_documents = context.modules.Get<UIDocumentDrafts>();
        m_types = context.services.Get<TypeCatalog>();
        m_assets = context.services.Get<AssetPipeline>();
        m_sources = m_assets.CreateSourceStore();
        m_backends = context.services.Get<IUIBackendFactory>();
    }

    private string ReadSource(AssetPath path) => UTF8.GetString(m_sources.Read(path).bytes);

    private static bool IsPreviewFailure(Exception error)
        => error is (ArgumentException or FormatException or InvalidDataException or IOException or UnauthorizedAccessException
                     or InvalidOperationException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
           && RetirementPendingException.Find(error) is null;

    private static (UIRenderFrame?, IReadOnlyList<UIDocumentDiagnostic>) Failure(
        string code,
        string message
    ) => (null, Array.AsReadOnly(new[] { new UIDocumentDiagnostic(code, message, 1, 1) }));
}
