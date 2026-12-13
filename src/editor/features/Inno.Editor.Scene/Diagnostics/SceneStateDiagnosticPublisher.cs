using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Diagnostics;
using Inno.Scene;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

internal sealed class SceneStateDiagnosticPublisher
{
    private const string MISSING_ELEMENTS = "Missing Scene Scripts";
    private const string RELOAD = "Scene Reload";

    private readonly Guid m_sourceID = Guid.NewGuid();

    internal ScriptAuthoringSession? authoring { get; set; }

    internal void PublishMissingElements(IReadOnlyList<GameScene> scenes)
    {
        ArgumentNullException.ThrowIfNull(scenes);
        AuthoringManifest? manifest = null;
        List<Diagnostic> diagnostics = [];
        foreach (GameScene scene in scenes)
        {
            foreach (GameObject gameObject in scene.GetObjects())
            {
                foreach (MissingGameComponent missing in gameObject.GetComponents().OfType<MissingGameComponent>())
                {
                    manifest ??= authoring?.manifest;
                    if (SceneQueries.FindDeclaration(manifest, missing.missingType, SceneObjectKind.Component) is not null)
                    {
                        continue;
                    }
                    diagnostics.Add(
                        CreateMissingDiagnostic(scene, missing.identity.persistentID, missing.missingTypeName)
                    );
                }
            }
            foreach (MissingGameSystem missing in scene.GetSystems().OfType<MissingGameSystem>())
            {
                manifest ??= authoring?.manifest;
                if (SceneQueries.FindDeclaration(manifest, missing.missingType, SceneObjectKind.System) is not null)
                {
                    continue;
                }
                diagnostics.Add(CreateMissingDiagnostic(scene, missing.identity.persistentID, missing.missingTypeName));
            }
        }
        Diagnostics.Set(m_sourceID, MISSING_ELEMENTS, diagnostics);
    }

    internal void PublishReload(IReadOnlyList<SceneReloadDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Diagnostics.Set(
            m_sourceID,
            RELOAD,
            diagnostics.Select(static diagnostic => diagnostic.severity switch
            {
                DiagnosticSeverity.Warning => Diagnostic.Warning(diagnostic.code, diagnostic.message),
                _ => Diagnostic.Error(diagnostic.code, diagnostic.message)
            })
        );
    }

    internal void ClearAll()
    {
        Diagnostics.Clear(m_sourceID, MISSING_ELEMENTS);
        Diagnostics.Clear(m_sourceID, RELOAD);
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
