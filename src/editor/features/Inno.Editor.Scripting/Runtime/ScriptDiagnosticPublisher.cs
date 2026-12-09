using System;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Scripting.Compiler;

namespace Inno.Editor.Scripting;

internal static class ScriptDiagnosticPublisher
{
    private const string COMPILER_DIAGNOSTICS = "Script Compiler";
    private const string IDE_PROJECTION_DIAGNOSTICS = "Script IDE Projection";
    private const string RELOAD_DIAGNOSTICS = "Script Reload";
    private const string UNLOAD_DIAGNOSTICS = "Script Unload";

    internal static void PublishCompilation(ScriptCompilationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Diagnostics.Set(COMPILER_DIAGNOSTICS, result.diagnostics.Select(CreateCompilationDiagnostic));
    }

    internal static void PublishReloadFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Diagnostics.Set(RELOAD_DIAGNOSTICS, Diagnostic.Error("INNO-RELOAD", exception.ToString()));
    }

    internal static void PublishIdeProjectionFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Diagnostics.Set(IDE_PROJECTION_DIAGNOSTICS, Diagnostic.Warning("INNO-IDE-PROJECTION", exception.ToString()));
    }

    internal static void PublishUnloadFailure(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Diagnostics.Set(UNLOAD_DIAGNOSTICS, Diagnostic.Error("INNO-ALC-UNLOAD", exception.Message));
    }

    internal static void ClearReload() => Diagnostics.Clear(RELOAD_DIAGNOSTICS);

    internal static void ClearIdeProjection() => Diagnostics.Clear(IDE_PROJECTION_DIAGNOSTICS);

    internal static void ClearUnload() => Diagnostics.Clear(UNLOAD_DIAGNOSTICS);

    internal static void ClearAll()
    {
        Diagnostics.Clear(COMPILER_DIAGNOSTICS);
        Diagnostics.Clear(IDE_PROJECTION_DIAGNOSTICS);
        Diagnostics.Clear(RELOAD_DIAGNOSTICS);
        Diagnostics.Clear(UNLOAD_DIAGNOSTICS);
    }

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
