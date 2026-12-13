using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using Inno.Core.Execution;
using Inno.Core.Jobs;
using Inno.Editor.Core;

namespace Inno.Editor.Scripting;

/// <summary>
/// Owns the Roslyn solution for one editor project. The language module drains revision queries
/// through its lifetime before releasing the workspace.
/// </summary>
internal sealed class CSharpScriptWorkspace(
    string directory,
    LifetimeScope lifetime
) : IDisposable
{
    private readonly object m_gate = new();
    private AdhocWorkspace? m_workspace;
    private Solution? m_solution;
    private (long assets, long projection) m_inputs;
    private long m_revision;
    private long m_solutionRevision;

    /// <inheritdoc/>
    public void Dispose()
    {
        m_solution = null;
        m_workspace?.Dispose();
        m_workspace = null;
    }

    internal long GetRevision(long assetRevision)
    {
        (long, long) inputs = (assetRevision, File.GetLastWriteTimeUtc(Path.Combine(directory, "InnoProject.sln")).Ticks);
        if (m_inputs != inputs)
        {
            m_inputs = inputs;
            m_revision++;
        }
        return m_revision;
    }

    internal Task<IEditorTextSemanticRevision?> OpenAsync(
        EditorTextSnapshot snapshot,
        string source,
        long revision,
        CancellationToken cancellationToken
    ) => RunAsync<IEditorTextSemanticRevision?>(token => new ValueTask<IEditorTextSemanticRevision?>(
        JobResourceManager.instance.RunAsync(() => Open(snapshot, source, revision, token), token)
    ), cancellationToken);

    internal async Task<TResult> RunAsync<TResult>(
        Func<CancellationToken, ValueTask<TResult>> query,
        CancellationToken cancellationToken
    ) {
        // A failed language query belongs to its caller. Only retirement failures block project shutdown.
        (TResult result, ExceptionDispatchInfo? failure) = await lifetime.RunAsync<(TResult, ExceptionDispatchInfo?)>(
            async token =>
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    return (await query(token).ConfigureAwait(false), null);
                }
                catch (Exception exception) when (exception is not OperationCanceledException
                                                  && RetirementPendingException.Find(exception) is null
                )
                {
                    return (default!, ExceptionDispatchInfo.Capture(exception));
                }
            },
            cancellationToken
        ).ConfigureAwait(false);
        failure?.Throw();
        return result;
    }

    private IEditorTextSemanticRevision? Open(
        EditorTextSnapshot snapshot,
        string source,
        long revision,
        CancellationToken cancellationToken
    ) {
        lock (m_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AdhocWorkspace workspace = m_workspace ??= CreateWorkspace();
            if (m_solution is null || m_solutionRevision != revision)
            {
                m_solution = Read(workspace.CurrentSolution, cancellationToken);
                m_solutionRevision = revision;
            }
            cancellationToken.ThrowIfCancellationRequested();
            DocumentId? document = m_solution.GetDocumentIdsWithFilePath(source).FirstOrDefault();
            return document is null ? null : new CSharpSemanticRevision(
                m_solution.WithDocumentText(document, SourceText.From(snapshot.text)).GetDocument(document)!,
                snapshot,
                this
            );
        }
    }

    private Solution Read(
        Solution solution,
        CancellationToken cancellationToken
    ) {
        var projects = new Dictionary<string, (ProjectId id, XElement xml)>(StringComparer.OrdinalIgnoreCase);
        foreach (string path in Directory.EnumerateFiles(directory, "*.csproj"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            XElement? xml = XDocument.Load(path).Root;
            if (xml is not null && Items(xml, "AdditionalFiles").Any(static item => (
                ((string?)item.Attribute("Include"))?.EndsWith(".i-script-api", StringComparison.Ordinal) == true
            ))) {
                projects.Add(path, (ProjectId.CreateNewId(), xml));
            }
        }
        foreach ((string path, (ProjectId id, XElement xml)) in projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileNameWithoutExtension(path);
            string[] defines = Property(xml, "DefineConstants")?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? [];
            _ = LanguageVersionFacts.TryParse(Property(xml, "LangVersion"), out LanguageVersion version);
            var parse = new CSharpParseOptions(version, DocumentationMode.Parse, preprocessorSymbols: defines);
            var options = new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: Property(xml, "AllowUnsafeBlocks") == "true",
                nullableContextOptions: Property(xml, "Nullable") == "enable"
                                        ? NullableContextOptions.Enable
                                        : NullableContextOptions.Disable
            );
            ProjectInfo project = ProjectInfo.Create(
                id,
                VersionStamp.Create(),
                name,
                name,
                LanguageNames.CSharp,
                filePath: path,
                compilationOptions: options,
                parseOptions: parse,
                metadataReferences: Items(xml, "Reference").Select(reference => ReadReference(reference, directory))
            );
            solution = solution.AddProject(project);
            foreach (XElement item in Items(xml, "Compile"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string source = Path.GetFullPath((string)item.Attribute("Include")!, directory);
                DocumentInfo document = DocumentInfo.Create(
                    DocumentId.CreateNewId(id),
                    Path.GetFileName(source),
                    loader: new FileTextLoader(source, defaultEncoding: null),
                    filePath: source
                );
                solution = solution.AddDocument(document);
            }
        }
        foreach ((_, (ProjectId id, XElement xml)) in projects)
        {
            foreach (XElement item in Items(xml, "ProjectReference"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Path.GetFullPath((string)item.Attribute("Include")!, directory);
                if (projects.TryGetValue(path, out (ProjectId id, XElement xml) dependency))
                {
                    solution = solution.AddProjectReference(id, new ProjectReference(dependency.id));
                }
            }
        }
        return solution;
    }

    private static AdhocWorkspace CreateWorkspace()
    {
        Assembly[] assemblies =
        [
            Assembly.Load("Microsoft.CodeAnalysis.Features"),
            Assembly.Load("Microsoft.CodeAnalysis.CSharp.Features"),
            Assembly.Load("Microsoft.CodeAnalysis.CSharp.Workspaces")
        ];
        return new AdhocWorkspace(MefHostServices.Create(MefHostServices.DefaultAssemblies.Concat(assemblies).Distinct()));
    }

    private static IEnumerable<XElement> Items(
        XElement project,
        string name
    ) => project.Elements("ItemGroup").Elements(name);

    private static string? Property(
        XElement project,
        string name
    ) => project.Elements("PropertyGroup").Elements(name).LastOrDefault()?.Value;

    private static MetadataReference ReadReference(
        XElement reference,
        string directory
    ) {
        string path = Path.GetFullPath(reference.Element("HintPath")!.Value, directory);
        string? documentation = reference.Element("DocumentationFile")?.Value;
        return MetadataReference.CreateFromFile(
            path,
            documentation: documentation is null ? null : XmlDocumentationProvider.CreateFromFile(
                Path.GetFullPath(documentation, directory)
            )
        );
    }
}
