using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneQueries
{
    private PendingCommand? m_command;

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context) => AdvanceAuthoringCommand(context);

    internal AuthoringType? FindDeclaration(
        TypeRef reference,
        SceneObjectKind kind
    ) => FindDeclaration(authoring?.manifest, reference, kind);

    internal IEnumerable<AuthoringCommandSnapshot> Commands(EditorObjectReference target)
    {
        AuthoringManifest? manifest = authoring?.manifest;
        if (manifest is null)
        {
            return [];
        }
        TargetSnapshot snapshot = CaptureTarget(target);
        if (snapshot.element is { } element)
        {
            AuthoringType? declaration = manifest.types.SingleOrDefault(item => item.id == element.typeID);
            Dictionary<string, string> labels = manifest.inspectors.Where(item => item.typeID == element.typeID)
                .ToDictionary(static item => item.property, static item => item.label, StringComparer.Ordinal);
            return declaration?.properties
                .Where(
                    pair => (
                        DetachedType(pair.Value) is { } type
                        && type != typeof(GameObject)
                        && !typeof(AssetObject).IsAssignableFrom(type)
                    )
                )
                .Select(pair => new AuthoringCommandSnapshot(
                    "property/" + pair.Key,
                    labels.GetValueOrDefault(pair.Key) ?? $"Set {pair.Key} ({pair.Value})",
                    manifest.revision,
                    snapshot.revision
                )) ?? [];
        }
        return manifest.commands.Select(command => new AuthoringCommandSnapshot(
            command.id,
            command.title,
            manifest.revision,
            snapshot.revision
        ));
    }

    internal bool CanInvoke(AuthoringInvocation invocation)
        => m_command is null && authoring?.manifest is { } manifest && manifest.revision == invocation.generation
           && (invocation.id.StartsWith("property/", StringComparison.Ordinal)
               || manifest.commands.Any(command => command.id == invocation.id));

    internal EditorActionResult Invoke(
        EditorObjectReference target,
        AuthoringInvocation invocation,
        CancellationToken cancellationToken
    ) {
        TargetSnapshot snapshot = CaptureTarget(target);
        if (invocation.revision != snapshot.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The queried target has changed.");
        }
        var query = new AuthoringQuery(
            invocation.generation,
            invocation.revision,
            target.persistentID,
            snapshot.document,
            invocation.input
        );
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completion = new TaskCompletionSource<EditorActionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        m_command = new PendingCommand(
            target,
            query,
            cancellation,
            completion,
            PrepareAsync(authoring!, invocation.id, query, snapshot.element, cancellation.Token)
        );
        return EditorActionResult.Pending(completion.Task);
    }

    internal static AuthoringType? FindDeclaration(
        AuthoringManifest? manifest,
        TypeRef reference,
        SceneObjectKind kind
    ) {
        AuthoringElementKind role = kind == SceneObjectKind.Component ? AuthoringElementKind.Component : AuthoringElementKind.System;
        return manifest?.types.SingleOrDefault(item => item.id == reference.stableID && item.kind == role);
    }

    private ScriptAuthoringSession? authoring
        => m_interactions.TryGetModule(out Inno.Editor.Scripting.IEditorAuthoring? module) ? module?.authoring : null;

    private async Task<PreparedBatch> PrepareAsync(
        ScriptAuthoringSession session,
        string id,
        AuthoringQuery query,
        AuthoringElement? element,
        CancellationToken cancellationToken
    ) {
        if (element is null)
        {
            AuthoringEdit[] edits = await session.ExecuteAsync(id, query, cancellationToken).ConfigureAwait(false);
            return new PreparedBatch(edits, null);
        }
        if (!id.StartsWith("property/", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Expected a declared property command.");
        }
        var edit = new AuthoringEdit(id["property/".Length..], query.input);
        AuthoringElement result = await session.PrepareElementAsync(query.generation, element, [edit], cancellationToken)
            .ConfigureAwait(false);
        return new PreparedBatch([], result);
    }

    private void AdvanceAuthoringCommand(EditorContext context)
    {
        if (m_command is not { edits.IsCompleted: true } command)
        {
            return;
        }
        m_command = null;
        using CancellationTokenSource cancellation = command.cancellation;
        try
        {
            PreparedBatch prepared = command.edits.GetAwaiter().GetResult();
            cancellation.Token.ThrowIfCancellationRequested();
            TargetSnapshot snapshot = CaptureTarget(command.target);
            if (authoring?.manifest?.revision != command.query.generation || snapshot.document != command.query.document)
            {
                command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Conflict, "The command is stale."));
                return;
            }
            if (prepared.element is { } candidate)
            {
                EngineObject target = Resolve<EngineObject>(command.target);
                context.modules.Get<SceneEdits>().ApplySerializedProperties(target, candidate);
                command.completion.SetResult(EditorActionResult.Success(command.target));
                return;
            }
            AuthoringEdit[] edits = prepared.edits;
            if (edits.Length == 0)
            {
                command.completion.SetResult(EditorActionResult.Success(command.target));
                return;
            }
            var batch = new ScenePropertyAssignments
            {
                assignments = edits.Select(edit => new ScenePropertyAssignment
                {
                    property = edit.path,
                    valueContract = snapshot.properties[edit.path].contracts[0].contract,
                    json = edit.value
                }).ToArray()
            };
            EditorActionRequest request = context.actions.CreateRequest(SceneActionIDs.SET_PROPERTIES, batch, [command.target]);
            command.completion.SetResult(context.actions.Execute(request, cancellation.Token));
        }
        catch (OperationCanceledException)
        {
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "Authoring command canceled."));
        }
        catch (Exception exception)
        {
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Failed, exception.Message));
        }
    }

    private void CancelAuthoringCommand()
    {
        if (m_command is { } command)
        {
            m_command = null;
            command.cancellation.Cancel();
            command.cancellation.Dispose();
            command.completion.SetResult(EditorActionResult.Failure(EditorActionStatus.Canceled, "The project closed."));
        }
    }

    private TargetSnapshot CaptureTarget(EditorObjectReference target)
    {
        EngineObject instance = Resolve<EngineObject>(target);
        AuthoringElement? element = instance switch
        {
            MissingGameComponent component => new AuthoringElement(
                component.missingType.stableID,
                component.CaptureSerializedState(),
                new Dictionary<string, string>()
            ),
            MissingGameSystem system => new AuthoringElement(
                system.missingType.stableID,
                system.CaptureSerializedState(),
                new Dictionary<string, string>()
            ),
            _ => null
        };
        if (element is not null)
        {
            string state = JsonSerializer.Serialize(element);
            return new TargetSnapshot(Revision(state), state, [], element);
        }
        IReadOnlyList<ScenePropertySnapshot> properties = GetProperties(target);
        string document = JsonSerializer.Serialize(
            properties.Select(
                static property => new
                {
                    property.inspection.name,
                    property.inspection.isReadOnly,
                    property.inspection.isVisible,
                    contract = property.contracts.FirstOrDefault()?.contract,
                    property.json
                }
            )
        );
        return new TargetSnapshot(
            Revision(document),
            document,
            properties.ToDictionary(static property => property.inspection.name, StringComparer.Ordinal),
            null
        );
    }

    private long Revision(string document)
        => BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(document))) & long.MaxValue;

    private sealed record PreparedBatch(
        AuthoringEdit[] edits,
        AuthoringElement? element
    );

    private sealed record TargetSnapshot(
        long revision,
        string document,
        Dictionary<string, ScenePropertySnapshot> properties,
        AuthoringElement? element
    );

    private sealed record PendingCommand(
        EditorObjectReference target,
        AuthoringQuery query,
        CancellationTokenSource cancellation,
        TaskCompletionSource<EditorActionResult> completion,
        Task<PreparedBatch> edits
    );
}
