using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;
using Inno.Editor.Scripting;
using Inno.Scene;
using Inno.Scripting.Api;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private const string PROPERTY_COMMAND_PREFIX = "property/";

    private PendingAuthoringCommand? m_authoringCommand;
    private AssetSourceStore? m_editorSources;

    /// <summary>
    /// Tests whether the active script generation provides a custom inspector for this scene element.
    /// </summary>
    /// <param name="typeID">
    /// Stable component or system type identity.
    /// </param>
    /// <returns>
    /// Whether a detached inspector can present this type.
    /// </returns>
    public bool HasElementEditor(Guid typeID)
        => authoring?.manifest?.types.Any(item => item.id == typeID && item.editorSections is { Length: 0 }) == true;

    /// <summary>
    /// Finds assets referenced by the selected script element or the inspected components of an object.
    /// </summary>
    /// <param name="target">
    /// Current object, component or system selection.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels discovery when the selection changes.
    /// </param>
    /// <returns>
    /// Direct asset identities in component order, without duplicates.
    /// </returns>
    public async Task<Guid[]> GetElementAssetsAsync(
        EditorObjectReference target,
        CancellationToken cancellationToken
    ) {
        EditorObjectReference[] targets;
        using (m_workspace.EnterSceneExecutionScope())
        {
            if (m_workspace.localWorld?.FindCommitted<EngineObject>(target.runtimeIdentity) is not { } instance
                || instance.identity.persistentID != target.persistentID
            ) {
                return [];
            }
            targets = instance is GameObject owner
                      ? owner.GetComponents().OfType<MissingGameBehavior>().Select(item => EditorObjectReference.Capture(item)).ToArray()
                      : [target];
        }
        m_editorSources ??= m_workspace.pipeline.CreateSourceStore();
        List<Guid> references = [];
        foreach (EditorObjectReference current in targets)
        {
            if (m_queries.CaptureAuthoringTarget(current)?.element is { } element && HasElementEditor(element.typeID))
            {
                Guid revision = GetElementRevision(current);
                Guid[] assets = await m_editorSources.GetElementAssetsAsync(element.typeID, element.properties, cancellationToken);
                if (revision != GetElementRevision(current))
                {
                    throw new InvalidOperationException("The selected element changed during reference discovery.");
                }
                references.AddRange(assets);
            }
        }
        return references.Distinct().ToArray();
    }

    /// <summary>
    /// Captures the current scene element revision without retaining the instance.
    /// </summary>
    /// <param name="target">
    /// Identity of the inspected element.
    /// </param>
    /// <returns>
    /// The active generation and document fingerprint.
    /// </returns>
    public Guid GetElementRevision(EditorObjectReference target)
    {
        if (authoring?.manifest is not { } manifest || m_queries.CaptureAuthoringTarget(target) is not { } current)
        {
            throw new InvalidOperationException("The scene element is no longer available.");
        }
        Span<byte> revision = stackalloc byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(revision, manifest.revision);
        BinaryPrimitives.WriteInt64LittleEndian(revision[8..], current.revision);
        return new Guid(revision);
    }

    /// <summary>
    /// Presents a detached scene inspector and commits only to the exact target and generation it inspected.
    /// </summary>
    /// <param name="target">
    /// Stable scene selection.
    /// </param>
    /// <param name="input">
    /// Control interaction or refresh.
    /// </param>
    /// <param name="cancellationToken">
    /// Signals retirement of the requesting view.
    /// </param>
    /// <returns>
    /// Neutral controls for the selected scene element.
    /// </returns>
    public async Task<AssetEditorPage> PresentElementAsync(
        EditorObjectReference target,
        AssetEditorInput input,
        CancellationToken cancellationToken
    ) {
        if (m_queries.CaptureAuthoringTarget(target)?.element is not { } element || !HasElementEditor(element.typeID))
        {
            throw new InvalidOperationException("The selected scene element has no active editor.");
        }
        Guid revision = GetElementRevision(target);
        m_editorSources ??= m_workspace.pipeline.CreateSourceStore();
        AssetEditorPage page = await m_editorSources.EditElementAsync(
            target.persistentID,
            element.typeID,
            revision,
            element.properties,
            false,
            input,
            siblings: CaptureComponentTypes(target),
            cancellationToken: cancellationToken
        );
        cancellationToken.ThrowIfCancellationRequested();
        if (revision != GetElementRevision(target))
        {
            throw new InvalidOperationException("The scene element changed while its editor was running.");
        }
        if (page.replacement is { } replacement)
        {
            if (input.control.Length == 0)
            {
                throw new InvalidOperationException("Only an explicit interaction can change a scene element.");
            }
            EngineObject instance = ResolveLocalTarget<EngineObject>(m_workspace.world, target);
            ApplySerializedProperties(instance, element with { properties = replacement });
        }
        if (page.selection != Guid.Empty && input.control.Length > 0
            && m_workspace.pipeline.TryLoad(page.selection, out AssetObject? selected) && selected is { isMissing: false }
        ) {
            m_interactions.SetSelection(selected);
        }
        return page;
    }

    internal SceneEditResult? CheckAuthoringCommand(
        EditorObjectReference target,
        AuthoringInvocation invocation
    ) => PrepareAuthoringCommand(target, invocation, out _, out _);

    internal ValueTask<SceneEditResult> InvokeAuthoringCommandAsync(
        EditorObjectReference target,
        AuthoringInvocation invocation,
        CancellationToken cancellationToken
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (PrepareAuthoringCommand(target, invocation, out var session, out var snapshot) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        var query = new AuthoringQuery(
            invocation.generation,
            invocation.revision,
            target.persistentID,
            snapshot!.document,
            invocation.input
        );
        CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var completion = new TaskCompletionSource<SceneEditResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        m_authoringCommand = new(
            target,
            session!,
            query,
            cancellation,
            completion,
            PrepareAuthoringResultAsync(session!, invocation.id, query, snapshot.element, cancellation.Token)
        );
        return new(completion.Task);
    }

    private ScriptAuthoringSession? authoring
        => m_interactions.TryGetModule(out IEditorAuthoring? module) ? module?.authoring : null;

    private Guid[]? CaptureComponentTypes(EditorObjectReference target)
    {
        using IDisposable execution = m_workspace.EnterSceneExecutionScope();
        if (ResolveLocalTarget<EngineObject>(m_workspace.world, target) is not MissingGameBehavior component)
        {
            return null;
        }
        return component.gameObject.GetComponents().Select(item => GetElementType(item).stableID).ToArray();
    }

    private SceneEditResult? PrepareAuthoringCommand(
        EditorObjectReference target,
        AuthoringInvocation invocation,
        out ScriptAuthoringSession? session,
        out SceneQueries.AuthoringTargetSnapshot? snapshot
    ) {
        session = authoring;
        snapshot = null;
        if (m_authoringCommand is not null)
        {
            return new(SceneEditStatus.Rejected, "An authoring command is already running.");
        }
        if (session?.manifest is not { } manifest || manifest.revision != invocation.generation)
        {
            return new(SceneEditStatus.Conflict, "The authoring command generation is no longer current.");
        }
        snapshot = m_queries.CaptureAuthoringTarget(target);
        if (snapshot is null)
        {
            return new(SceneEditStatus.TargetUnavailable, "The target is not in the editable authoring world.");
        }
        if (snapshot.revision != invocation.revision)
        {
            return new(SceneEditStatus.Conflict, "The queried target has changed.");
        }
        if (snapshot.element is null)
        {
            return manifest.commands.Any(command => command.id == invocation.id)
                   ? null
                   : new SceneEditResult(SceneEditStatus.Rejected, "The command is not declared for this target.");
        }
        if (!invocation.id.StartsWith(PROPERTY_COMMAND_PREFIX, StringComparison.Ordinal))
        {
            return new SceneEditResult(SceneEditStatus.Rejected, "Expected a property command.");
        }
        try
        {
            EngineObject owner = ResolveLocalTarget<EngineObject>(m_workspace.world, target);
            string name = invocation.id[PROPERTY_COMMAND_PREFIX.Length..];
            Type type = ResolveDetachedType(owner, name, out var inspection);
            if (type == typeof(GameObject) || typeof(AssetObject).IsAssignableFrom(type)
                || !inspection.AllowsValue(JsonSerializer.Deserialize(invocation.input, type))
            ) {
                return new SceneEditResult(SceneEditStatus.Rejected, "The property does not accept this value.");
            }
            return null;
        }
        catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or JsonException)
        {
            return new SceneEditResult(SceneEditStatus.Rejected, failure.Message);
        }
    }

    private void AdvanceAuthoringCommand()
    {
        if (m_authoringCommand is not { preparation.IsCompleted: true } command)
        {
            return;
        }
        using CancellationTokenSource cancellation = command.cancellation;
        try
        {
            cancellation.Token.ThrowIfCancellationRequested();
            command.completion.SetResult(ApplyAuthoringResult(command, cancellation.Token));
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            command.completion.TrySetResult(Canceled());
        }
        catch (Exception exception)
        {
            command.completion.TrySetResult(new SceneEditResult(SceneEditStatus.Fault, exception.Message));
        }
        finally
        {
            _ = command.preparation.Exception;
            m_authoringCommand = null;
        }
    }

    private SceneEditResult ApplyAuthoringResult(
        PendingAuthoringCommand command,
        CancellationToken cancellationToken
    ) {
        if (!ReferenceEquals(authoring, command.session)
            || command.session.manifest?.revision != command.query.generation
            || m_queries.CaptureAuthoringTarget(command.target) is not { } snapshot
            || snapshot.document != command.query.document
        ) {
            return new(SceneEditStatus.Conflict, "The authoring command is stale.");
        }
        PreparedAuthoringResult prepared = command.preparation.GetAwaiter().GetResult();
        cancellationToken.ThrowIfCancellationRequested();
        EngineObject target = ResolveLocalTarget<EngineObject>(m_workspace.world, command.target);
        if (prepared.element is { } candidate)
        {
            return new SceneEditResult(ApplySerializedProperties(target, candidate) ? SceneEditStatus.Applied : SceneEditStatus.NoChange);
        }
        if (prepared.edits.Length == 0)
        {
            return new(SceneEditStatus.NoChange);
        }
        var assignments = new List<ScenePropertyAssignment>(prepared.edits.Length);
        foreach (AuthoringEdit edit in prepared.edits)
        {
            if (!snapshot.properties.TryGetValue(edit.path, out ScenePropertySnapshot? property)
                || property.contracts.FirstOrDefault() is not { } contract
            ) {
                return new(SceneEditStatus.Rejected, "The command addresses a property outside the queried target document.");
            }
            assignments.Add(new ScenePropertyAssignment
            {
                property = edit.path,
                valueContract = contract.contract,
                json = edit.value
            });
        }
        return ApplyLocalProperties([target], assignments, mergeKey: null, cancellationToken);
    }

    private void CancelAuthoringCommand()
    {
        if (m_authoringCommand is { } command)
        {
            m_authoringCommand = null;
            command.completion.TrySetResult(Canceled());
            _ = ReleaseCanceledAuthoringCommandAsync(command);
        }
    }

    private static async Task<PreparedAuthoringResult> PrepareAuthoringResultAsync(
        ScriptAuthoringSession session,
        string id,
        AuthoringQuery query,
        AuthoringElement? element,
        CancellationToken cancellationToken
    ) {
        if (element is null)
        {
            AuthoringEdit[] edits = await session.ExecuteAsync(id, query, cancellationToken).ConfigureAwait(false);
            return new(edits, null);
        }
        var edit = new AuthoringEdit(id[PROPERTY_COMMAND_PREFIX.Length..], query.input);
        AuthoringElement result = await session.PrepareElementAsync(query.generation, element, [edit], cancellationToken)
            .ConfigureAwait(false);
        return new([], result);
    }

    private static async Task ReleaseCanceledAuthoringCommandAsync(PendingAuthoringCommand command)
    {
        using CancellationTokenSource cancellation = command.cancellation;
        Task retired = Task.WhenAll(cancellation.CancelAsync(), command.preparation);
        await retired.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private sealed record PreparedAuthoringResult(
        AuthoringEdit[] edits,
        AuthoringElement? element
    );

    private sealed record PendingAuthoringCommand(
        EditorObjectReference target,
        ScriptAuthoringSession session,
        AuthoringQuery query,
        CancellationTokenSource cancellation,
        TaskCompletionSource<SceneEditResult> completion,
        Task<PreparedAuthoringResult> preparation
    );
}
