using System;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting;

/// <summary>
/// Publishes and clears the active scripting module's reports in its project's borrowed diagnostic hub.
/// </summary>
internal sealed class ScriptDiagnosticPublisher
{
    private readonly DiagnosticHub m_hub;
    private readonly Guid m_moduleID = Guid.NewGuid();
    private readonly DiagnosticSource m_compiler;
    private readonly DiagnosticSource m_projection;
    private readonly DiagnosticSource m_reload;
    private readonly DiagnosticSource m_unload;

    internal ScriptDiagnosticPublisher(DiagnosticHub hub)
    {
        ArgumentNullException.ThrowIfNull(hub);

        m_hub = hub;
        m_compiler = CreateSource("Script Compiler");
        m_projection = CreateSource("Script IDE Projection");
        m_reload = CreateSource("Script Reload");
        m_unload = CreateSource("Script Unload");
    }

    internal void PublishCompilation(ScriptCompilationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        // The same compiler code can occur at multiple locations in a single report.
        m_hub.Set(m_compiler, result.diagnostics.Select(CreateCompilationDiagnostic));
    }

    internal void PublishReloadFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        m_hub.Set(m_reload, [Diagnostic.Error("INNO-RELOAD", exception.ToString())]);
    }

    internal void PublishIdeProjectionFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        m_hub.Set(m_projection, [Diagnostic.Warning("INNO-IDE-PROJECTION", exception.ToString())]);
    }

    internal void PublishUnloadFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        m_hub.Set(m_unload, [Diagnostic.Error("INNO-ALC-UNLOAD", exception.Message)]);
    }

    internal void ClearReload() => m_hub.Clear(m_reload);

    internal void ClearIdeProjection() => m_hub.Clear(m_projection);

    internal void ClearAll()
    {
        m_hub.Clear(m_compiler);
        m_hub.Clear(m_projection);
        m_hub.Clear(m_reload);
        m_hub.Clear(m_unload);
    }

    private DiagnosticSource CreateSource(string group) => new($"Inno.Editor.Scripting/{group}/{m_moduleID:N}", group);

    private static Diagnostic CreateCompilationDiagnostic(ScriptDiagnostic diagnostic)
    {
        DiagnosticLocation? location = string.IsNullOrWhiteSpace(diagnostic.filePath)
                                       ? null
                                       : new DiagnosticLocation(diagnostic.filePath, diagnostic.line, diagnostic.column);
        return diagnostic.severity switch
        {
            DiagnosticSeverity.Info => Diagnostic.Info(diagnostic.id, diagnostic.message, location),
            DiagnosticSeverity.Warning => Diagnostic.Warning(diagnostic.id, diagnostic.message, location),
            DiagnosticSeverity.Error => Diagnostic.Error(diagnostic.id, diagnostic.message, location),
            _ => Diagnostic.Error(diagnostic.id, diagnostic.message, location)
        };
    }
}
