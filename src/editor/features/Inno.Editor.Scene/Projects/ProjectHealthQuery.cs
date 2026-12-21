using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorQuery(
    "project/health",
    description = "Lists import problems, unresolved asset links and missing scripts in saved scenes and open drafts."
)]
internal sealed class ProjectHealthQuery(
    EditorContext editor,
    SceneQueries scenes
) : EditorQuery<ProjectIssue[]>
{
    private readonly SceneElementSerialization m_elements = new();
    private long m_assetRevision = -1;
    private long m_authoringRevision;
    private ProjectIssue[] m_catalog = [];

    /// <inheritdoc/>
    protected override ProjectIssue[] Capture(EditorQueryContext context)
    {
        AssetPipeline assets = editor.services.Get<AssetPipeline>();
        long revision = assets.revision;
        long authoring = scenes.authoringRevision;
        if (context.offset == 0 || revision != m_assetRevision || authoring != m_authoringRevision)
        {
            m_catalog = InspectCatalog(assets).ToArray();
            m_assetRevision = revision;
            m_authoringRevision = authoring;
        }
        SceneObjectSnapshot[] open = Pages(scenes.GetAuthoringScenes).ToArray();
        return m_catalog.Where(item => item.sceneID is null || !open.Any(scene => scene.reference.persistentID == item.sceneID))
            .Concat(InspectOpen(open))
            .Skip(context.offset)
            .Take(context.count)
            .ToArray();
    }

    private IEnumerable<ProjectIssue> InspectCatalog(AssetPipeline assets)
    {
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
            if (info.status == AssetImportStatus.Imported && info.importerID == "inno.engine.scene")
            {
                foreach (ProjectIssue issue in InspectScene(assets, info))
                {
                    yield return issue;
                }
            }
            foreach (AssetLink link in assets.GetLinks(entry.assetPath, incoming: false))
            {
                if (link.isMissing)
                {
                    yield return new ProjectIssue("MissingAsset", link.source, link.targetID, link.target, null);
                }
            }
        }
    }

    private ProjectIssue[] InspectScene(
        AssetPipeline assets,
        AssetInfo info
    ) {
        string path = info.assetPath.ToString();
        try
        {
            using ArtifactLease lease = assets.AcquireArtifact(info.persistentID, "runtime");
            var (sceneID, types) = m_elements.ReadTypes(editor.services.Get<SerializationRegistry>(), lease.ReadAllBytes());
            return types.Distinct()
                .Where(item => !scenes.HasElementType(item.id, item.system))
                .Select(item => new ProjectIssue(
                    item.system ? "MissingSystem" : "MissingBehavior",
                    path,
                    item.id,
                    item.name,
                    null,
                    sceneID
                ))
                .ToArray();
        }
        catch (Exception failure) when (RetirementPendingException.Find(failure) is null)
        {
            return [new ProjectIssue("UnreadableScene", path, info.persistentID, failure.Message, null)];
        }
    }

    private IEnumerable<ProjectIssue> InspectOpen(SceneObjectSnapshot[] open)
    {
        foreach (SceneObjectSnapshot scene in open)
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
    EditorObjectReference? target,
    Guid? sceneID = null
);
