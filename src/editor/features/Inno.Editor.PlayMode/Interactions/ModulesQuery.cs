using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Runtime;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

[EditorQuery("modules/list", description = "Lists modules for editor, edit, the active Play session ID or an explicit preview ID.")]
internal sealed class ModulesQuery(
    EditorContext editor,
    EditorPreviewModule previews
) : EditorAsyncQuery<string, IReadOnlyList<EditorModuleInfo>>
{
    /// <inheritdoc/>
    protected override async Task<IReadOnlyList<EditorModuleInfo>> CaptureAsync(EditorQueryContext<string> context)
    {
        if (Guid.TryParse(context.argument, out Guid id) && id != Guid.Empty)
        {
            if (editor.services.TryGet(out EditorPlayModeLoop? play) && play.sessionID == id)
            {
                return play.DescribeModules().Skip(context.offset).Take(context.count).ToArray();
            }
            var (session, worker) = previews.GetSession(id);
            if (worker is not null)
            {
                string json = await worker.ReadPageAsync(ScriptExecutionPage.Modules, context.offset, context.count).ConfigureAwait(false)
                              ?? throw new InvalidOperationException("Preview module inspection is unavailable.");
                return JsonSerializer.Deserialize<EditorModuleInfo[]>(json)!;
            }
            return Describe(session).Skip(context.offset).Take(context.count).ToArray();
        }
        return Read(context.argument).Skip(context.offset).Take(context.count).ToArray();
    }

    private IEnumerable<EditorModuleInfo> Read(string scope)
    {
        if (scope == "editor")
        {
            return editor.services.Get<IEditorInteractionHost>().DescribeModules();
        }
        if (scope == "edit") return Describe(editor.services.Get<RuntimeSession>());
        throw new ArgumentException("Specify editor, edit, a Play session ID or a preview ID.");
    }

    private static IEnumerable<EditorModuleInfo> Describe(RuntimeSession session)
        => session.DescribeModules().Select(row => new EditorModuleInfo(
            row.id,
            row.name,
            row.typeName,
            row.assembly,
            row.source,
            row.status,
            row.owner,
            row.position,
            row.dependencies,
            row.isModule
        ));
}
