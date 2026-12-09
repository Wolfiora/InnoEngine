using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Scene;

namespace Inno.Editor.Scene;

internal static class SceneStateDiagnosticPublisher
{
    private const string MISSING_ELEMENTS = "Missing Scene Scripts";
    private const string RELOAD = "Scene Reload";

    internal static void PublishMissingElements(IReadOnlyList<GameScene> scenes)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        List<Diagnostic> diagnostics = [];
        foreach (GameScene scene in scenes)
        {
            foreach (GameObject gameObject in scene.GetObjects())
            {
                foreach (MissingGameComponent missing in gameObject.GetComponents().OfType<MissingGameComponent>())
                {
                    diagnostics.Add(
                        CreateMissingDiagnostic(scene, missing.identity.persistentID, missing.missingTypeName)
                    );
                }
            }
            foreach (MissingGameSystem missing in scene.GetSystems().OfType<MissingGameSystem>())
            {
                diagnostics.Add(CreateMissingDiagnostic(scene, missing.identity.persistentID, missing.missingTypeName));
            }
        }
        Diagnostics.Set(MISSING_ELEMENTS, diagnostics);
    }

    internal static void PublishReload(IReadOnlyList<SceneReloadDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Diagnostics.Set(
            RELOAD,
            diagnostics.Select(static diagnostic => diagnostic.severity switch
            {
                DiagnosticSeverity.Warning => Diagnostic.Warning(diagnostic.code, diagnostic.message),
                _ => Diagnostic.Error(diagnostic.code, diagnostic.message)
            })
        );
    }

    internal static void ClearAll()
    {
        Diagnostics.Clear(MISSING_ELEMENTS);
        Diagnostics.Clear(RELOAD);
    }

    private static Diagnostic CreateMissingDiagnostic(
        GameScene scene,
        Guid elementID,
        string missingTypeName
    ) => new(
        "INNOHR0002",
        $"'{missingTypeName}' is unavailable in scene '{scene.name}' "
        + $"({scene.identity.persistentID:D}), element {elementID:D}. Its identity and serialized state are preserved.",
        DiagnosticSeverity.Warning,
        objectID: elementID
    );
}
