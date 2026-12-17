using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Tooling.Documentation.Indexing;

namespace Inno.Tooling.Documentation;

/// <summary>
/// Adapts the shared documentation contracts to the existing Build command line.
/// </summary>
public sealed class DocumentationCommand
{
    private readonly string m_operation;
    private readonly IReadOnlyDictionary<string, string> m_options;

    private DocumentationCommand(
        string operation,
        IReadOnlyDictionary<string, string> options
    ) {
        m_operation = operation;
        m_options = options;
    }

    /// <summary>
    /// Explicitly indexes a selected checkout or queries an already prepared immutable snapshot.
    /// </summary>
    /// <param name="arguments">
    /// index, search, read, symbol, resource, status or catalog followed by engine-root, cache-root, docs-root,
    /// snapshot, source-tree, query, page, project, surface, scope, section, id, offset, limit and format as applicable.
    /// Index requires docs-root. Read-only commands reject docs-root rather than implicitly refreshing mutable content.
    /// Reads optionally accept evidence-file and evidence-sha256 selected by an authenticated preparation boundary.
    /// api-plan, api-check and api-sync accept only docs-root; they validate captured facts and plan, audit or synchronize registered
    /// API prose. Manual prose is preserved, while XML-managed fragments follow the captured XML documentation.
    /// api-package and api-import accept docs-root and package, explicitly transferring complete hashed API facts.
    /// Import runs only in a publisher-owned checkout; remote origin, branch ancestry and atomic Git publication
    /// are the protected workflow's responsibility. Ordinary queries never import or synchronize content.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels preparation or reading while preserving the previous complete generation.
    /// </param>
    /// <returns>
    /// Zero for valid results including empty searches; two for missing, ambiguous or mismatched targets.
    /// Partial results have explicit continuations and do not assert contract completeness.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Options are absent, duplicated or invalid for the operation.
    /// </exception>
    /// <exception cref="IOException">
    /// The selected source or snapshot cannot be safely read or published.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The caller cancels the operation.
    /// </exception>
    public static async Task<int> ExecuteAsync(
        string[] arguments,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length > 0 && arguments[0] is "api-package" or "api-import")
        {
            return await new DocumentationApiPackage().ExecuteAsync(arguments[0], arguments[1..], cancellationToken).ConfigureAwait(false);
        }
        if (arguments.Length > 0 && arguments[0] is "api-plan" or "api-check" or "api-sync")
        {
            return await new DocumentationApiSynchronization().ExecuteAsync(
                arguments[0],
                arguments[1..],
                cancellationToken
            ).ConfigureAwait(false);
        }
        if (arguments.Length == 0 || arguments[0] is not ("index" or "search" or "read" or "symbol" or "resource" or "status" or "catalog"))
        {
            throw new ArgumentException(
                "Usage: docs <index|search|read|symbol|resource|status|catalog> --engine-root ROOT [--cache-root PATH] [--format text|json]. Index requires --docs-root CHECKOUT; reads require a prepared snapshot."
            );
        }
        string operation = arguments[0];
        string[] specific = operation switch
        {
            "index" => ["--docs-root"],
            "search" => ["--query", "--project", "--surface", "--scope", "--limit", "--offset"],
            "read" => ["--page", "--project", "--section", "--offset"],
            "symbol" => ["--id", "--project", "--surface", "--scope", "--limit", "--offset"],
            "resource" => ["--uri", "--offset"],
            _ => []
        };
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int index = 1; index < arguments.Length; index += 2)
        {
            string key = arguments[index];
            if ((key is not ("--engine-root"
                             or "--cache-root"
                             or "--format"
                             or "--snapshot"
                             or "--source-tree"
                             or "--evidence-file"
                             or "--evidence-sha256")
                 && Array.IndexOf(specific, key) < 0)
                || index + 1 >= arguments.Length || !options.TryAdd(key, arguments[index + 1])
            ) {
                throw new ArgumentException("Unknown, duplicate or incomplete documentation option: " + key);
            }
        }
        var command = new DocumentationCommand(operation, options);
        return await command.RunAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        string format = m_options.GetValueOrDefault("--format", "text");
        if (format is not ("text" or "json"))
        {
            throw new ArgumentException("Documentation format must be text or json.");
        }
        string root = Path.GetFullPath(m_options.GetValueOrDefault("--engine-root", Directory.GetCurrentDirectory()));
        string defaultCache = Path.Combine(root, "artifacts", "documentation-query");
        string cache = Path.GetFullPath(m_options.GetValueOrDefault("--cache-root", defaultCache));
        bool evidence = m_options.ContainsKey("--evidence-file");
        if (evidence != m_options.ContainsKey("--evidence-sha256") || m_operation == "index" && evidence)
        {
            throw new ArgumentException(
                "Source evidence requires both a certificate file and independently trusted SHA-256 on a prepared-snapshot read."
            );
        }
        DocumentationResult result;
        if (m_operation == "index")
        {
            if (m_options.ContainsKey("--snapshot") || m_options.ContainsKey("--source-tree"))
            {
                throw new ArgumentException("Index establishes its binding from engine.lock.json; snapshot selectors apply only to reads.");
            }
            result = await DocumentationStore.IndexAsync(root, Required("--docs-root"), cache, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            DocumentationEvidence? sourceEvidence = evidence
                                                    ? await DocumentationEvidence.ReadAsync(
                                                        Required("--evidence-file"),
                                                        Required("--evidence-sha256"),
                                                        cancellationToken
                                                    ).ConfigureAwait(false)
                                                    : null;
            using DocumentationSnapshot snapshot = await DocumentationStore.OpenAsync(
                cache,
                m_options.GetValueOrDefault("--snapshot"),
                m_options.GetValueOrDefault("--source-tree"),
                sourceEvidence,
                cancellationToken
            ).ConfigureAwait(false);
            if (m_operation == "catalog")
            {
                DocumentationCatalogReport catalog = await snapshot.ExportCatalogAsync(cancellationToken).ConfigureAwait(false);
                if (format == "json")
                {
                    Console.WriteLine(JsonSerializer.Serialize(catalog));
                }
                else
                {
                    Console.WriteLine(
                        $"Snapshot: {catalog.snapshot}; content: {catalog.contentIdentity}; source API: {catalog.sourceApiStatus}"
                    );
                    foreach (DocumentationPageInfo page in catalog.pages)
                    {
                        Console.WriteLine($"{page.id}: {page.path} ({page.kind}; {page.sections.Count} sections)");
                    }
                    foreach (KeyValuePair<string, string?> project in catalog.projects)
                    {
                        if (project.Value is null)
                        {
                            Console.WriteLine("Missing project entry: " + project.Key);
                        }
                    }
                }
                return 0;
            }
            string? value = m_operation switch
            {
                "search" => Required("--query"),
                "symbol" => Required("--id"),
                "resource" => Required("--uri"),
                _ => m_options.GetValueOrDefault("--page")
            };
            result = await snapshot.QueryAsync(
                new DocumentationRequest(
                    m_operation,
                    value,
                    m_options.GetValueOrDefault("--project"),
                    m_options.GetValueOrDefault("--surface"),
                    m_options.GetValueOrDefault("--section"),
                    int.Parse(m_options.GetValueOrDefault("--offset", "0"), CultureInfo.InvariantCulture),
                    int.Parse(m_options.GetValueOrDefault("--limit", "5"), CultureInfo.InvariantCulture),
                    m_options.GetValueOrDefault("--scope")
                ),
                cancellationToken
            ).ConfigureAwait(false);
        }
        if (format == "json")
        {
            Console.WriteLine(JsonSerializer.Serialize(result));
        }
        else
        {
            Console.WriteLine($"{result.status}; snapshot: {result.snapshot}; source API: {result.sourceApiStatus}");
            Console.WriteLine(result.message);
            foreach (DocumentationHit hit in result.hits)
            {
                Console.WriteLine($"\n{hit.resource} ({hit.page}:{hit.line}; {hit.completeness}; {hit.reason})");
                Console.WriteLine(hit.text);
            }
            foreach (DocumentationContinuation next in result.continuations)
            {
                Console.WriteLine(
                    $"Continue: docs read --page {next.pageId}" + (next.section is null ? string.Empty : " --section " + next.section)
                    + $" --offset {next.offset} — {next.reason}"
                );
            }
            if (result.nextRequest is not null)
            {
                Console.WriteLine("Next request: " + JsonSerializer.Serialize(result.nextRequest));
            }
        }
        return result.status is "Missing" or "Ambiguous" or "Mismatched" ? 2 : 0;

        string Required(string option)
            => m_options.TryGetValue(option, out string? value) && !string.IsNullOrWhiteSpace(value)
               ? value
               : throw new ArgumentException("Missing documentation option: " + option);
    }
}
