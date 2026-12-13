using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Inno.Assets;
using Inno.Core.Diagnostics;

namespace Inno.Assets.Pipeline;

internal sealed class AssetDiagnosticPublisher : IDisposable
{
    private const string BUILD_GROUP = "Asset Build";
    private const string CATALOG_GROUP = "Asset Catalog";
    private const string IMPORT_GROUP = "Asset Import";
    private const string REFERENCE_GROUP = "Asset Reference";

    private readonly Dictionary<Guid, string> m_buildStates = [];
    private readonly DiagnosticHub m_diagnostics;
    private readonly Dictionary<Guid, string> m_importStates = [];
    private readonly Dictionary<Guid, string> m_referenceStates = [];
    private readonly Dictionary<string, Report> m_reports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DiagnosticReporter> m_reporters = new(StringComparer.Ordinal);
    private bool m_active = true;
    private string m_catalogState = string.Empty;

    internal AssetDiagnosticPublisher(DiagnosticHub diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        m_diagnostics = diagnostics;
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose()
    {
        SetActive(false);
        m_reports.Clear();
        m_catalogState = string.Empty;
        m_importStates.Clear();
        m_buildStates.Clear();
        m_referenceStates.Clear();
    }

    internal void SynchronizeImports(IReadOnlyList<AssetMeta> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var currentIDs = new HashSet<Guid>();
        for (int i = 0; i < entries.Count; i++)
        {
            AssetMeta entry = entries[i];
            if (entry.persistentId == Guid.Empty || entry.isDirectory)
            {
                continue;
            }

            if (entry.importStatus != (int)AssetImportStatus.Missing)
            {
                ResolveReference(entry.persistentId);
            }

            Diagnostic[] diagnostics = CreateImportDiagnostics(entry);
            if (diagnostics.Length == 0)
            {
                continue;
            }

            currentIDs.Add(entry.persistentId);
            string state = CreateState(entry, diagnostics);
            if (m_importStates.TryGetValue(entry.persistentId, out string? previous)
                && string.Equals(previous, state, StringComparison.Ordinal)
            ) {
                continue;
            }

            Set(CreateSource(IMPORT_GROUP, entry.persistentId, entry.relativePath), diagnostics);
            m_importStates[entry.persistentId] = state;
        }

        Guid[] resolved = m_importStates.Keys
            .Where(id => !currentIDs.Contains(id))
            .ToArray();
        for (int i = 0; i < resolved.Length; i++)
        {
            Clear(CreateSource(IMPORT_GROUP, resolved[i]));
            m_importStates.Remove(resolved[i]);
        }
    }

    internal void PublishBuild(
        Guid targetID,
        string displayName,
        IReadOnlyList<string> messages
    ) {
        ArgumentNullException.ThrowIfNull(messages);
        if (targetID == Guid.Empty)
        {
            return;
        }
        if (messages.Count == 0)
        {
            ResolveBuild(targetID);
            return;
        }

        Diagnostic[] diagnostics = messages
            .Where(static message => !string.IsNullOrWhiteSpace(message))
            .Select(static message => new Diagnostic(DiagnosticSeverity.Warning, "ASSET-BUILD", message))
            .ToArray();
        if (diagnostics.Length == 0)
        {
            ResolveBuild(targetID);
            return;
        }

        string state = string.Join('\n', diagnostics.Select(static diagnostic => diagnostic.message));
        if (m_buildStates.TryGetValue(targetID, out string? previous)
            && string.Equals(previous, state, StringComparison.Ordinal)
        ) {
            return;
        }
        Set(CreateSource(BUILD_GROUP, targetID, displayName), diagnostics);
        m_buildStates[targetID] = state;
    }

    internal void PublishBuildFailure(
        Guid targetID,
        string displayName,
        Exception exception
    ) {
        ArgumentNullException.ThrowIfNull(exception);
        if (targetID == Guid.Empty)
        {
            return;
        }
        string state = exception.ToString();
        if (m_buildStates.TryGetValue(targetID, out string? previous)
            && string.Equals(previous, state, StringComparison.Ordinal)
        ) {
            return;
        }
        Set(CreateSource(BUILD_GROUP, targetID, displayName), [new Diagnostic(DiagnosticSeverity.Error, "ASSET-BUILD", exception.Message)]);
        m_buildStates[targetID] = state;
    }

    internal bool PublishCatalogFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        string state = exception.ToString();
        if (string.Equals(m_catalogState, state, StringComparison.Ordinal))
        {
            return false;
        }
        Set(CreateSource(CATALOG_GROUP), [new Diagnostic(DiagnosticSeverity.Error, "ASSET-CATALOG", exception.Message)]);
        m_catalogState = state;
        return true;
    }

    internal void PublishMissingReference(
        Guid targetID,
        string displayName,
        Type expectedType
    ) {
        if (targetID == Guid.Empty)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(expectedType);
        string resolvedDisplayName = string.IsNullOrWhiteSpace(displayName)
                                     ? targetID.ToString()
                                     : displayName;
        string state = $"{resolvedDisplayName}:{expectedType.FullName}";
        if (m_referenceStates.TryGetValue(targetID, out string? previous)
            && string.Equals(previous, state, StringComparison.Ordinal)
        ) {
            return;
        }
        Set(
            CreateSource(REFERENCE_GROUP, targetID, resolvedDisplayName),
            [new Diagnostic(
                DiagnosticSeverity.Warning,
                "ASSET-REFERENCE",
                $"Asset '{resolvedDisplayName}' required as '{expectedType.FullName}' is missing."
            )]
        );
        m_referenceStates[targetID] = state;
    }

    internal void ResolveCatalog()
    {
        if (string.IsNullOrEmpty(m_catalogState))
        {
            return;
        }
        Clear(CreateSource(CATALOG_GROUP));
        m_catalogState = string.Empty;
    }

    internal void SetActive(bool active)
    {
        if (m_active == active)
        {
            return;
        }
        m_active = active;
        if (active)
        {
            foreach (Report report in m_reports.Values)
            {
                Publish(report);
            }
        }
        else
        {
            foreach (DiagnosticReporter reporter in m_reporters.Values)
            {
                reporter.Dispose();
            }
            m_reporters.Clear();
        }
    }

    private void Set(
        DiagnosticSource source,
        IReadOnlyList<Diagnostic> diagnostics
    ) {
        if (m_reporters.Remove(source.id, out DiagnosticReporter? previous))
        {
            previous.Dispose();
        }
        var report = new Report(source, diagnostics.ToArray());
        m_reports[source.id] = report;
        if (m_active)
        {
            Publish(report);
        }
    }

    private void Clear(DiagnosticSource source)
    {
        m_reports.Remove(source.id);
        if (m_reporters.Remove(source.id, out DiagnosticReporter? reporter))
        {
            reporter.Dispose();
        }
    }

    private void Publish(Report report)
    {
        DiagnosticReporter reporter = m_diagnostics.CreateReporter(report.source);
        m_reporters.Add(report.source.id, reporter);
        reporter.Replace(
            report.diagnostics.Select(static (
                issue,
                index
            ) => new Diagnostic(
                issue.code,
                issue.message,
                issue.severity,
                index.ToString(CultureInfo.InvariantCulture),
                issue.objectID,
                issue.location
            ))
        );
    }

    private void ResolveBuild(Guid targetID)
    {
        if (!m_buildStates.Remove(targetID))
        {
            return;
        }
        Clear(CreateSource(BUILD_GROUP, targetID));
    }

    private void ResolveReference(Guid targetID)
    {
        if (!m_referenceStates.Remove(targetID))
        {
            return;
        }
        Clear(CreateSource(REFERENCE_GROUP, targetID));
    }

    private DiagnosticSource CreateSource(
        string group,
        Guid? targetID = null,
        string? displayName = null
    ) {
        string id = targetID.HasValue
                    ? $"inno.assets.pipeline/{group}/{targetID.Value:N}"
                    : $"inno.assets.pipeline/{group}";
        return new DiagnosticSource(id, string.IsNullOrWhiteSpace(displayName) ? group : displayName);
    }

    private Diagnostic[] CreateImportDiagnostics(AssetMeta entry)
    {
        AssetImportStatus status = Enum.IsDefined(typeof(AssetImportStatus), entry.importStatus)
                                   ? (AssetImportStatus)entry.importStatus
                                   : AssetImportStatus.Failed;
        DiagnosticLocation? location = string.IsNullOrWhiteSpace(entry.relativePath)
                                       ? null
                                       : new DiagnosticLocation(entry.relativePath);
        string[] messages = entry.diagnostics
            .Where(static message => !string.IsNullOrWhiteSpace(message))
            .ToArray();
        if (messages.Length == 0 || status == AssetImportStatus.Missing)
        {
            return [];
        }
        return messages.Select(message => status switch
        {
            AssetImportStatus.Pending => new Diagnostic(DiagnosticSeverity.Info, "ASSET-IMPORT-PENDING", message, location),
            AssetImportStatus.Failed => new Diagnostic(DiagnosticSeverity.Error, "ASSET-IMPORT", message, location),
            AssetImportStatus.Conflict => new Diagnostic(DiagnosticSeverity.Error, "ASSET-CONFLICT", message, location),
            _ => new Diagnostic(DiagnosticSeverity.Warning, "ASSET-IMPORT", message, location)
        }).ToArray();
    }

    private string CreateState(
        AssetMeta entry,
        IReadOnlyList<Diagnostic> diagnostics
    ) => $"{entry.importStatus}:{entry.relativePath}:{string.Join('\n', diagnostics.Select(static value => value.message))}";

    private sealed record Report(
        DiagnosticSource source,
        Diagnostic[] diagnostics
    );
}
