using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scripting;

[EditorModule("scripting.csharp-text-language")]
[EditorTextLanguage("inno.csharp", "C#")]
internal sealed class CSharpTextLanguage(AssetPipeline assets) : EditorModule, IEditorTextLanguage, IEditorTextSemanticLanguage
{
    private LifetimeScope? m_lifetime;
    private CSharpScriptWorkspace? m_workspace;

    /// <inheritdoc/>
    public long inputRevision => workspace.GetRevision(assets.revision);

    /// <inheritdoc/>
    public Task<IEditorTextSemanticRevision?> OpenAsync(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);

        CSharpScriptWorkspace current = workspace;
        var path = new AssetPath(snapshot.assetPath);
        string? source = assets.sourceMounts.FirstOrDefault(mount => mount.id == path.source)?.Resolve(path.localPath);
        return source is null
               ? Task.FromResult<IEditorTextSemanticRevision?>(null)
               : current.OpenAsync(snapshot, source, current.GetRevision(assets.revision), cancellationToken);
    }

    /// <inheritdoc/>
    public EditorTextAnalysis Analyze(
        EditorTextSnapshot snapshot,
        CancellationToken cancellationToken
    ) => workspace.syntax.Analyze(snapshot, cancellationToken);

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_lifetime = new LifetimeScope();
        m_workspace = m_lifetime.Own(new CSharpScriptWorkspace(context.projectDirectory, m_lifetime));
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_workspace = null;
        m_lifetime?.Dispose();
        m_lifetime = null;
    }

    private CSharpScriptWorkspace workspace => m_workspace ?? throw new ObjectDisposedException(nameof(CSharpTextLanguage));
}
