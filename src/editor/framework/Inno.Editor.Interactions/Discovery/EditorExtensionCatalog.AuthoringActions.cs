using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Inno.Core.Serialization;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    private ActionRegistration[] ProjectActions(
        Snapshot snapshot,
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    ) {
        List<ActionRegistration> actions = [.. snapshot.localActions];
        var ids = new HashSet<string>(actions.Select(static value => value.id), StringComparer.Ordinal);
        foreach (AuthoringAction declaration in manifest.actions)
        {
            if (!ids.Add(declaration.id))
            {
                throw new InvalidOperationException($"Editor action '{declaration.id}' is declared more than once.");
            }
            var attribute = new EditorActionAttribute(declaration.id, declaration.area)
            {
                transactional = declaration.transactional,
                description = declaration.description
            };
            EditorMenuAttribute[] menus = declaration.menu is null
                                          ? []
                                          : [new EditorMenuAttribute(declaration.id, declaration.area, declaration.menu)];
            var action = new ProjectAction(session, manifest.revision, declaration);
            actions.Add(new ActionRegistration(attribute, typeof(ProjectAction), action, null, action.argumentType, menus, [], []));
        }
        return actions.ToArray();
    }

    private QueryRegistration[] ProjectQueries(
        Snapshot snapshot,
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    ) {
        List<QueryRegistration> queries = [.. snapshot.localQueries];
        var ids = new HashSet<string>(queries.Select(static value => value.id), StringComparer.Ordinal);
        foreach (AuthoringTextQuery declaration in manifest.queries)
        {
            if (!ids.Add(declaration.id))
            {
                throw new InvalidOperationException($"Editor query '{declaration.id}' is declared more than once.");
            }
            var query = new ProjectTextQuery(session, manifest.revision, declaration.id);
            queries.Add(new QueryRegistration(declaration.id, declaration.description, typeof(ProjectTextQuery), query));
        }
        return queries.ToArray();
    }

    private sealed class ProjectTextQuery(
        ScriptAuthoringSession session,
        long revision,
        string id
    ) : EditorQuery
    {
        internal override Type? argumentType => null;
        internal override Type resultType => typeof(string);

        /// <inheritdoc/>
        private protected override object CaptureCore(
            EditorQueryContext context,
            object? argument
        ) => EditorQueryResult.FromTask(session.CaptureTextAsync(revision, id));
    }

    private sealed class ProjectAction(
        ScriptAuthoringSession session,
        long revision,
        AuthoringAction declaration
    ) : EditorAction
    {
        internal override Type? argumentType => declaration.acceptsLabel ? typeof(LabelArgument) : null;

        /// <inheritdoc/>
        protected override EditorActionPresentation Describe(EditorActionContext context) => new(true, false, declaration.title);

        /// <inheritdoc/>
        protected override EditorActionResult Execute(EditorActionContext context)
        {
            var input = new AuthoringActionInput(
                context.interactions.GetSelection().references.Count,
                context.interactions.GetHistory().isFaulted,
                (context.argument as LabelArgument)?.label
            );
            Task<EditorActionResult> result = InvokeAsync(input);
            return declaration.transactional ? result.GetAwaiter().GetResult() : EditorActionResult.Pending(result);
        }

        private async Task<EditorActionResult> InvokeAsync(AuthoringActionInput input)
        {
            string reason = await session.InvokeAsync(revision, declaration.id, input).ConfigureAwait(false);
            return reason.Length == 0 ? EditorActionResult.Success() : EditorActionResult.Failure(EditorActionStatus.Unavailable, reason);
        }
    }

    [GenerateSerializationConverter]
    internal sealed partial class LabelArgument : ISerializable
    {
        /// <summary>
        /// Gets or sets the caller-supplied action label.
        /// </summary>
        [SerializableProperty]
        public string label { get; set; } = string.Empty;
    }
}
