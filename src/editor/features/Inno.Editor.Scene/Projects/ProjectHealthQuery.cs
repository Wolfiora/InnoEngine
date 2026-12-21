using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorQuery("project/health", description = "Lists import problems, unresolved asset links and missing scripts in open authoring scenes.")]
internal sealed class ProjectHealthQuery(
    EditorContext editor,
    SceneQueries scenes
) : EditorQuery<ProjectIssue[]>
{
    /// <inheritdoc/>
    protected override ProjectIssue[] Capture(EditorQueryContext context)
        => Inspect().Skip(context.offset).Take(context.count).ToArray();

    private IEnumerable<ProjectIssue> Inspect()
    {
        AssetPipeline assets = editor.services.Get<AssetPipeline>();
        IAssetSourceSnapshot catalog = assets;
        foreach (AssetFileEntry entry in assets.GetFileSystemEntries(includeDirectories: false)
            .OrderBy(item => item.assetPath.ToString(), StringComparer.Ordinal)
        ) {
            if (!catalog.TryGetInfo(entry.assetPath, out AssetInfo? info) || info is null) continue;
            if (info.status is AssetImportStatus.Failed or AssetImportStatus.Conflict or AssetImportStatus.Missing)
            {
                yield return new ProjectIssue(
                    info.status.ToString(),
                    entry.assetPath.ToString(),
                    info.persistentID,
                    string.Join("\n", info.diagnostics),
                    null
                );
            }
            foreach (AssetLink link in assets.GetLinks(entry.assetPath, incoming: false))
            {
                if (link.isMissing)
                {
                    yield return new ProjectIssue("MissingAsset", link.source, link.targetID, link.target, null);
                }
            }
        }
        foreach (SceneObjectSnapshot scene in Pages(scenes.GetAuthoringScenes))
        {
            foreach (SceneObjectSnapshot system in Pages((
                offset,
                count
            ) => scenes.GetSystems(scene.reference, offset, count))
            ) {
                if (system.isMissing)
                {
                    yield return new ProjectIssue("MissingSystem", scene.name, system.typeID, system.typeName, system.reference);
                }
            }
            foreach (SceneObjectSnapshot owner in Pages((
                offset,
                count
            ) => scenes.GetObjects(scene.reference, offset, count))
            ) {
                foreach (SceneObjectSnapshot item in Pages((
                    offset,
                    count
                ) => scenes.GetComponents(owner.reference, offset, count))
                ) {
                    if (item.isMissing)
                    {
                        yield return new ProjectIssue(
                            "MissingBehavior",
                            scene.name + "/" + owner.name,
                            item.typeID,
                            item.typeName,
                            item.reference
                        );
                    }
                }
            }
        }
    }

    private static IEnumerable<SceneObjectSnapshot> Pages(Func<int, int, IReadOnlyList<SceneObjectSnapshot>> read)
    {
        const int SIZE = 256;
        for (int offset = 0; ; offset += SIZE)
        {
            IReadOnlyList<SceneObjectSnapshot> page = read(offset, SIZE);
            foreach (SceneObjectSnapshot item in page)
            {
                yield return item;
            }
            if (page.Count < SIZE) yield break;
        }
    }
}

internal sealed record ProjectIssue(
    string kind,
    string source,
    Guid id,
    string detail,
    EditorObjectReference? target
);
