using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Execution.Contracts.Tests;

public sealed class ScriptExecutionFrameTests
{
    private readonly ScriptExecutionFrame m_frames = new();

    [Fact]
    public async Task DocumentRenderingPairsTheAuthoringSnapshotWithItsMetadataAndPixels()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 1);
        var scenes = new ScriptExecutionSceneSet(Guid.NewGuid(), [new byte[] { 14 }]);
        var document = new ScriptExecutionDocument(1, 1, new byte[] { 9 }, scenes);
        var sender = new ScriptExecutionSceneJournal();
        var receiver = new ScriptExecutionSceneJournal();
        var frame = new ScriptExecutionRenderedFrame(identity, 1, 1, 1, new byte[] { 1, 2, 3, 255 });
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        await m_frames.ReplyDocumentAsync(worker, new byte[] { 5 }, CancellationToken.None);
        await m_frames.ReplyWithOutputAsync(worker, frame, null, false, CancellationToken.None);
        response.Position = 0;

        (ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image) = await m_frames.RenderDocumentAsync(
            editor,
            identity,
            document,
            sender,
            CancellationToken.None
        );
        Assert.Equal(new byte[] { 5 }, metadata.ToArray());
        Assert.Equal(frame.pixels.ToArray(), image!.pixels.ToArray());

        request.Position = 0;
        (
            ScriptExecutionWorldCommand command,
            _,
            ReadOnlyMemory<byte> input,
            (int width, int height) size
        ) = await m_frames.ReceiveAsync(worker, CancellationToken.None) ?? throw new InvalidDataException();
        Assert.Equal(ScriptExecutionWorldCommand.RenderDocument, command);
        Assert.Equal((1, 1), size);
        Assert.Equal(document.description.ToArray(), input.ToArray());
        ScriptExecutionSceneSet? captured = await ScriptExecutionSceneSet.ReceiveAsync(worker, receiver, CancellationToken.None);
        Assert.Equal(scenes.activeSceneID, captured!.activeSceneID);
        Assert.Equal(scenes.scenes[0].ToArray(), Assert.Single(captured.scenes).ToArray());

        response.Position = 0;
        long next = request.Position;
        await m_frames.RenderDocumentAsync(editor, identity, document, sender, CancellationToken.None);
        request.Position = next;
        _ = await m_frames.ReceiveAsync(worker, CancellationToken.None);
        ScriptExecutionSceneSet? repeated = await ScriptExecutionSceneSet.ReceiveAsync(worker, receiver, CancellationToken.None);
        Assert.True(captured.scenes[0].Equals(Assert.Single(repeated!.scenes)));
    }

    [Fact]
    public async Task DocumentInputsStreamOnlyRequestedPropertiesBeforeCompletingTheView()
    {
        string name = Guid.NewGuid().ToString("N");
        const PipeOptions OPTIONS = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
        using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, OPTIONS);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, OPTIONS);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        CancellationToken token = timeout.Token;
        await Task.WhenAll(server.WaitForConnectionAsync(token), client.ConnectAsync(token));
        var editor = new ScriptExecutionChannel(server, server);
        var worker = new ScriptExecutionChannel(client, client);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 1);
        Guid key = Guid.NewGuid();
        var properties = new byte[4 * 1024 * 1024 + 1];
        properties[^1] = 23;
        var document = new ScriptExecutionDocument(1, 1, new byte[] { 9 }, new ScriptExecutionSceneSet(null, []))
        {
            readInput = (
                id,
                path
            ) =>
            {
                if (id == key) return properties;
                return path == "example::节点" ? key.ToByteArray() : default;
            }
        };
        ValueTask<(ReadOnlyMemory<byte> metadata, ScriptExecutionRenderedFrame? image)> result = m_frames.RenderDocumentAsync(
            editor,
            identity,
            document,
            new ScriptExecutionSceneJournal(),
            token
        );
        _ = await m_frames.ReceiveAsync(worker, token);
        _ = await ScriptExecutionSceneSet.ReceiveAsync(worker, new ScriptExecutionSceneJournal(), token);
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, token);
        Assert.True((await m_frames.ReadDocumentInputAsync(worker, Guid.Empty, "absent", token)).IsEmpty);
        Assert.Equal(key.ToByteArray(), (await m_frames.ReadDocumentInputAsync(worker, Guid.Empty, "example::节点", token)).ToArray());
        Assert.True((await m_frames.ReadDocumentInputAsync(worker, key, string.Empty, token)).Span.SequenceEqual(properties));
        await m_frames.ReplyDocumentAsync(worker, new byte[] { 7 }, token);
        await m_frames.ReplyWithOutputAsync(worker, null, null, false, token);
        Assert.Equal(new byte[] { 7 }, (await result).metadata.ToArray());
    }

    [Fact]
    public async Task AuditionUsesAFixedRequestAndRejectsAnOversizedReply()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await worker.WriteAsync(new byte[32 * 1024 + 1]);
        response.Position = 0;
        var command = new byte[17];
        command[0] = 1;
        Assert.True(Guid.NewGuid().TryWriteBytes(command.AsSpan(1)));
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ExchangeAudioAsync(editor, command, CancellationToken.None).AsTask()
        );
        request.Position = 0;
        (ScriptExecutionWorldCommand received, _, ReadOnlyMemory<byte> input, _) = await m_frames.ReceiveAsync(
            worker,
            CancellationToken.None
        ) ?? throw new InvalidDataException();
        Assert.Equal(ScriptExecutionWorldCommand.AuditionAudio, received);
        Assert.Equal(command, input.ToArray());
    }

    [Fact]
    public async Task HierarchySendsSparseChangesAndResynchronizesAfterAMissedPublication()
    {
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 1);
        var scene = new ScriptExecutionSceneTarget(Guid.NewGuid(), 1);
        var first = new ScriptExecutionHierarchyObject(
            new ScriptExecutionSceneTarget(Guid.NewGuid(), 2),
            null,
            "Lamp",
            0,
            true,
            "Untagged",
            0,
            []
        );
        var second = new ScriptExecutionHierarchyObject(
            new ScriptExecutionSceneTarget(Guid.NewGuid(), 3),
            null,
            "Rig",
            1,
            true,
            "Untagged",
            0,
            []
        );
        var baseline = new ScriptExecutionHierarchy(
            identity,
            1,
            scene.persistentID,
            [new ScriptExecutionHierarchyScene(new ScriptExecutionSceneRevision(scene, 0), "Room", [first, second], [], 1)]
        );
        ScriptExecutionHierarchy renamed = baseline with
        {
            sequence = 2,
            scenes = [baseline.scenes[0] with { objects = [first with { name = "Key Light" }, second] }]
        };
        ScriptExecutionHierarchy deleted = renamed with
        {
            sequence = 3,
            scenes = [renamed.scenes[0] with { objects = [second with { index = 0 }], elementRevision = 2 }]
        };
        var system = new ScriptExecutionHierarchyMember(
            new ScriptExecutionSceneTarget(Guid.NewGuid(), 4),
            Guid.NewGuid(),
            "Lights",
            false,
            true
        );
        var otherScene = new ScriptExecutionSceneTarget(Guid.NewGuid(), 5);
        ScriptExecutionHierarchy expanded = deleted with
        {
            sequence = 4,
            activeSceneID = otherScene.persistentID,
            scenes =
            [
                new ScriptExecutionHierarchyScene(new ScriptExecutionSceneRevision(otherScene, 1), "Set", [], [], 0),
                deleted.scenes[0] with
                {
                    objects = [first with { parent = second.target }, second with { index = 0 }],
                    systems = [system],
                    elementRevision = 3
                }
            ]
        };
        ScriptExecutionHierarchy collapsed = expanded with
        {
            sequence = 5,
            activeSceneID = scene.persistentID,
            scenes = [expanded.scenes[1] with { elementRevision = 4 }]
        };

        (ScriptExecutionHierarchy updated, byte[] delta) = await ExchangeAsync(baseline, baseline, renamed);
        (ScriptExecutionHierarchy removed, byte[] removal) = await ExchangeAsync(renamed, renamed, deleted);
        (ScriptExecutionHierarchy recovered, byte[] resync) = await ExchangeAsync(baseline, renamed, deleted);
        (ScriptExecutionHierarchy added, byte[] expansion) = await ExchangeAsync(deleted, deleted, expanded);
        (ScriptExecutionHierarchy remaining, _) = await ExchangeAsync(expanded, expanded, collapsed);

        Assert.Equal(2, updated.sequence);
        Assert.Equal("Key Light", updated.scenes[0].objects[0].name);
        Assert.Equal("Lamp", baseline.scenes[0].objects[0].name);
        Assert.Equal(second.target, updated.scenes[0].objects[1].target);
        Assert.DoesNotContain(second.target.persistentID.ToString(), System.Text.Encoding.UTF8.GetString(delta));
        Assert.Equal((byte)1, delta[0]);
        Assert.Equal((byte)1, removal[0]);
        Assert.Equal(second.target, Assert.Single(removed.scenes[0].objects).target);
        Assert.Equal((byte)'{', resync[0]);
        Assert.Equal(3, recovered.sequence);
        Assert.Equal(second.target, Assert.Single(recovered.scenes[0].objects).target);
        Assert.Equal((byte)1, expansion[0]);
        Assert.Equal(otherScene.persistentID, added.activeSceneID);
        Assert.Equal(second.target, added.scenes[1].objects[0].parent);
        Assert.Equal(system, Assert.Single(added.scenes[1].systems));
        Assert.Equal(scene, Assert.Single(remaining.scenes).scene.scene);
        Assert.Equal(4UL, remaining.scenes[0].elementRevision);

        using var publications = new MemoryStream();
        using var acknowledgements = new MemoryStream();
        var worker = new ScriptExecutionChannel(Stream.Null, publications);
        await worker.WriteAsync(removal, CancellationToken.None);
        await m_frames.ReplyHierarchyAsync(worker, deleted, renamed, 0, CancellationToken.None);
        publications.Position = 0;
        var editor = new ScriptExecutionChannel(publications, acknowledgements);
        ScriptExecutionHierarchy? afterGap = await m_frames.ReadHierarchyAsync(editor, identity, baseline, CancellationToken.None);
        Assert.Equal(deleted.sequence, afterGap?.sequence);
        acknowledgements.Position = 0;
        var observer = new ScriptExecutionChannel(acknowledgements, Stream.Null);
        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int width, int height) size
        ) initial = (await m_frames.ReceiveAsync(observer, CancellationToken.None))!.Value;
        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int width, int height) size
        ) retry = (await m_frames.ReceiveAsync(observer, CancellationToken.None))!.Value;
        Assert.Equal(baseline.sequence, m_frames.DecodeHierarchySequence(initial.input.Span));
        Assert.Equal(0, m_frames.DecodeHierarchySequence(retry.input.Span));

        publications.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => m_frames.ReadHierarchyAsync(
            editor,
            identity,
            deleted,
            CancellationToken.None
        ).AsTask());

        publications.Position = 0;
        ScriptExecutionIdentity nextGeneration = identity with { generation = identity.generation + 1 };
        await Assert.ThrowsAsync<InvalidDataException>(() => m_frames.ReadHierarchyAsync(
            editor,
            nextGeneration,
            baseline with { identity = nextGeneration },
            CancellationToken.None
        ).AsTask());

        async Task<(ScriptExecutionHierarchy snapshot, byte[] payload)> ExchangeAsync(
            ScriptExecutionHierarchy acknowledged,
            ScriptExecutionHierarchy previouslySent,
            ScriptExecutionHierarchy current
        ) {
            using var request = new MemoryStream();
            using var response = new MemoryStream();
            await m_frames.ReplyHierarchyAsync(
                new ScriptExecutionChannel(Stream.Null, response),
                current,
                previouslySent,
                acknowledged.sequence,
                CancellationToken.None
            );
            response.Position = 0;
            byte[] payload = (await new ScriptExecutionChannel(response, Stream.Null).ReadAsync(CancellationToken.None))!;
            response.Position = 0;
            ScriptExecutionHierarchy? snapshot = await m_frames.ReadHierarchyAsync(
                new ScriptExecutionChannel(response, request),
                identity,
                acknowledged,
                CancellationToken.None
            );
            request.Position = 0;
            (
                ScriptExecutionWorldCommand command,
                float deltaTime,
                ReadOnlyMemory<byte> input,
                (int width, int height) size
            ) command = (await m_frames.ReceiveAsync(
                new ScriptExecutionChannel(request, Stream.Null),
                CancellationToken.None
            ))!.Value;
            Assert.Equal(ScriptExecutionWorldCommand.ReadHierarchy, command.command);
            Assert.Equal(acknowledged.sequence, m_frames.DecodeHierarchySequence(command.input.Span));
            return (Assert.IsType<ScriptExecutionHierarchy>(snapshot), payload);
        }
    }

    [Fact]
    public async Task SegmentedHierarchyResynchronizesAfterRejectionOnTheSameChannel()
    {
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 1);
        var scene = new ScriptExecutionSceneTarget(Guid.NewGuid(), 1);
        var name = new string('x', 4 * 1024 * 1024);
        var baseline = new ScriptExecutionHierarchy(
            identity,
            1,
            scene.persistentID,
            [new ScriptExecutionHierarchyScene(new ScriptExecutionSceneRevision(scene, 0), name, [], [], 0)]
        );
        using var replies = new MemoryStream();
        var worker = new ScriptExecutionChannel(Stream.Null, replies);
        await m_frames.RejectSnapshotAsync(worker, "The object limit was exceeded.", CancellationToken.None);
        await m_frames.ReplyHierarchyAsync(worker, baseline, null, 0, CancellationToken.None);
        replies.Position = 0;
        var editor = new ScriptExecutionChannel(replies, Stream.Null);

        Assert.Null(await m_frames.ReadHierarchyAsync(editor, identity, null, CancellationToken.None));
        Assert.Equal("The object limit was exceeded.", editor.snapshotRejection);
        ScriptExecutionHierarchy? recovered = await m_frames.ReadHierarchyAsync(editor, identity, null, CancellationToken.None);

        Assert.Equal(name, Assert.Single(Assert.IsType<ScriptExecutionHierarchy>(recovered).scenes).name);
        Assert.Null(editor.snapshotRejection);
    }

    [Fact]
    public async Task PropertyBatchRoundTripsAndEnforcesLimits()
    {
        var target = new ScriptExecutionSceneTarget(Guid.NewGuid(), 1);
        var change = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(1),
            1,
            ScriptExecutionSceneEditOperation.SetProperties,
            [],
            [],
            properties: [
                new ScriptExecutionScenePropertyEdit(target, new ScriptExecutionPropertyChange("intensity", "int32", "1", "2")),
                new ScriptExecutionScenePropertyEdit(target, new ScriptExecutionPropertyChange("range", "int32", "4", "5"))
            ]
        );
        ScriptExecutionSceneEdit decoded = ScriptExecutionSceneEdit.Decode(change.Encode());
        Assert.Equal<ScriptExecutionScenePropertyEdit>(change.properties, decoded.properties);
        Assert.Throws<InvalidDataException>(() => ScriptExecutionSceneEdit.Decode(
            (change with { properties = [change.properties[0], change.properties[0]] }).Encode()
        ));
        ScriptExecutionSceneEdit overCount = change with
        {
            properties = Enumerable.Range(0, ScriptExecutionSceneEdit.PROPERTY_LIMIT + 1)
                .Select(
                    index => new ScriptExecutionScenePropertyEdit(
                        target,
                        new ScriptExecutionPropertyChange($"member{index}", "int32", "1", "2")
                    )
                )
                .ToImmutableArray()
        };
        Assert.Throws<InvalidDataException>(() => ScriptExecutionSceneEdit.Decode(overCount.Encode()));

        string value = "\"" + new string('x', ScriptExecutionPropertyChange.VALUE_LIMIT - 2) + "\"";
        ScriptExecutionSceneEdit overBytes = overCount with
        {
            properties = overCount.properties.Take(ScriptExecutionSceneEdit.PROPERTY_LIMIT)
                .Select(entry => entry with { change = entry.change with { contract = "string", json = value } })
                .ToImmutableArray()
        };
        using var output = new MemoryStream();
        var channel = new ScriptExecutionChannel(Stream.Null, output);
        var control = new ScriptExecutionControl(new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 1));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => m_frames.ExchangeSceneEditAsync(channel, overBytes.Encode(), control, CancellationToken.None).AsTask()
        );
        Assert.Equal(0, output.Length);
    }

    [Fact]
    public void PropertyReceiptRequiresTheSubmittedTargetAndAnAuthoritativeChange()
    {
        var target = new ScriptExecutionSceneTarget(Guid.NewGuid(), 1);
        Guid requestID = ScriptExecutionSceneEdit.CreateRequestID(1);
        var property = new ScriptExecutionScenePropertyEdit(target, new ScriptExecutionPropertyChange("intensity", "int32", "1", "10"));
        var request = new ScriptExecutionSceneEdit(
            requestID,
            1,
            ScriptExecutionSceneEditOperation.SetProperties,
            [],
            [],
            properties: [property]
        );
        var normalized = new ScriptExecutionSceneEditReceipt(
            requestID,
            ScriptExecutionSceneEditState.Applied,
            [],
            properties: [property with { change = property.change with { json = "8" } }]
        );

        Assert.Equal("8", Assert.Single(ScriptExecutionSceneEditReceipt.Decode(normalized.Encode(), request).properties).change.json);
        Assert.Throws<InvalidDataException>(() => ScriptExecutionSceneEditReceipt.Decode(
            normalized.Encode(),
            request with { requireExactProperties = true }
        ));
        ScriptExecutionScenePropertyEdit otherTarget = property with { target = target with { runtimeID = 2 } };
        Assert.Throws<InvalidDataException>(() => ScriptExecutionSceneEditReceipt.Decode(
            (normalized with { properties = [otherTarget] }).Encode(),
            request
        ));
        Assert.Throws<InvalidDataException>(() => ScriptExecutionSceneEditReceipt.Decode(
            (normalized with { properties = [] }).Encode(),
            request
        ));
        Assert.Throws<InvalidDataException>(() => ScriptExecutionSceneEditReceipt.Decode(
            (normalized with { state = ScriptExecutionSceneEditState.OutcomeUnknown }).Encode(),
            request
        ));
    }

    [Fact]
    public async Task SceneEditsShareTheWorkerBarrierSequenceAndRejectReplays()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var sender = new ScriptExecutionChannel(Stream.Null, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 4);
        var editor = new ScriptExecutionControl(identity);
        var receiver = new ScriptExecutionControl(identity);
        Guid target = Guid.NewGuid();
        var change = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(1),
            1,
            ScriptExecutionSceneEditOperation.SetMetadata,
            [],
            [],
            metadata: [new ScriptExecutionSceneMetadataEdit(
                new ScriptExecutionSceneTarget(target, 1),
                new ScriptExecutionSceneMetadataChange(null, null, null, null, "Light", "Lamp")
            )]
        );

        // Simulate a lost receipt. The completed write must still be fenced against another delivery.
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ExchangeSceneEditAsync(sender, change.Encode(), editor, CancellationToken.None).AsTask()
        );
        request.Position = 0;
        if (await m_frames.ReceiveAsync(worker, CancellationToken.None) is not { } pending)
        {
            throw new InvalidDataException("The expected operation was missing.");
        }
        Assert.Equal(ScriptExecutionWorldCommand.SceneEdit, pending.command);
        ReadOnlyMemory<byte> stamp = pending.input;
        var replaced = new ScriptExecutionControl(identity with { generation = 5 });
        var unrelated = new ScriptExecutionControl(identity with { sessionID = Guid.NewGuid() });
        Assert.Throws<InvalidDataException>(() => replaced.AdmitSceneEdit(stamp));
        Assert.Throws<InvalidDataException>(() => unrelated.AdmitSceneEdit(stamp));
        ScriptExecutionSceneEdit admitted = ScriptExecutionSceneEdit.Decode(receiver.AdmitSceneEdit(stamp).Span);
        Assert.Equal(change.requestID, admitted.requestID);
        Assert.Equal(Assert.Single(change.metadata), Assert.Single(admitted.metadata));
        Assert.Throws<InvalidDataException>(() => receiver.AdmitSceneEdit(stamp));

        await receiver.ReplyAsync(worker, new ScriptExecutionReceipt(6, false, default, null, false), CancellationToken.None);
        response.Position = 0;
        long boundary = request.Position;
        var late = new ScriptExecutionChannel(response, request);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => editor.ExchangeAsync(late, ScriptExecutionOperation.Step, 4, default, default, default, CancellationToken.None).AsTask()
        );
        request.Position = boundary;
        if (await m_frames.ReceiveAsync(worker, CancellationToken.None) is not { } step)
        {
            throw new InvalidDataException("The expected operation was missing.");
        }
        Assert.Equal(ScriptExecutionWorldCommand.Control, step.command);
        Assert.Equal(4, receiver.Admit(step.input).frames);
        Assert.Throws<InvalidDataException>(() => receiver.Admit(step.input));
    }

    [Fact]
    public async Task ScenePickingPreservesImageIdentityAndDistinguishesStaleFromEmpty()
    {
        var pick = new ScriptExecutionScenePick(3, 7_000_000_000, 0.25f, 0.75f);
        Assert.Throws<ArgumentOutOfRangeException>(() => m_frames.CreatePickRequest(pick with { x = float.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => m_frames.CreatePickRequest(pick with { y = 1 }));
        var hit = new ScriptExecutionSceneHit(
            new ScriptExecutionSceneTarget(Guid.NewGuid(), 9),
            new System.Numerics.Vector3(1, 2, 3),
            new System.Numerics.Vector3(4, 5, 6),
            new System.Numerics.Vector3(7, 8, 9)
        );
        ScriptExecutionSceneHit?[] replies = [null, default(ScriptExecutionSceneHit), hit];
        foreach (ScriptExecutionSceneHit? reply in replies)
        {
            using var request = new MemoryStream();
            using var response = new MemoryStream();
            var worker = new ScriptExecutionChannel(request, response);
            var editor = new ScriptExecutionChannel(response, request);
            await m_frames.ReplyPickAsync(worker, reply, CancellationToken.None);
            response.Position = 0;
            Assert.Equal(reply, await m_frames.PickSceneAsync(editor, m_frames.CreatePickRequest(pick), CancellationToken.None));
            request.Position = 0;
            (
                ScriptExecutionWorldCommand command,
                float deltaTime,
                ReadOnlyMemory<byte> input,
                (int width, int height) size
            )? command = await m_frames.ReceiveAsync(worker, CancellationToken.None);
            Assert.NotNull(command);
            Assert.Equal(ScriptExecutionWorldCommand.PickScene, command.Value.command);
            Assert.Equal(pick, m_frames.DecodePick(command.Value.input.Span));
        }
    }

    [Fact]
    public async Task PausedPresentationKeepsRequestsAndReceiptsSeparatePerViewport()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 4);
        var sender = new ScriptExecutionControl(identity);
        var receiver = new ScriptExecutionControl(identity);
        var requested = new ScriptExecutionViewports((640, 360), (500, 400));
        var completed = new ScriptExecutionViewports(null, requested.scene);
        var gesture = new ScriptExecutionSceneNavigation(
            0.125f,
            -0.25f,
            2f,
            0.2f,
            0.9f,
            new ScriptExecutionSceneTarget(Guid.NewGuid(), 7)
        );
        await Assert.ThrowsAsync<InvalidDataException>(
            () => sender
                .ExchangeAsync(editor, ScriptExecutionOperation.Present, 0, new byte[] { 1 }, requested, default, CancellationToken.None)
                .AsTask()
        );
        await Assert.ThrowsAsync<InvalidDataException>(
            () => sender.ExchangeAsync(
                editor,
                ScriptExecutionOperation.Present,
                0,
                default,
                requested with { scene = null },
                gesture,
                CancellationToken.None
            ).AsTask()
        );
        Assert.Equal(0, request.Length);

        var sendOnly = new ScriptExecutionChannel(Stream.Null, request);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => sender.ExchangeAsync(
                sendOnly,
                ScriptExecutionOperation.Present,
                0,
                default,
                requested,
                gesture,
                CancellationToken.None
            ).AsTask()
        );
        request.Position = 0;
        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int width, int height) size
        )? command = await m_frames.ReceiveAsync(worker, CancellationToken.None);
        Assert.NotNull(command);
        Assert.Equal(ScriptExecutionWorldCommand.Control, command.Value.command);
        (
            ScriptExecutionOperation operation,
            int frames,
            ReadOnlyMemory<byte> input,
            ScriptExecutionViewports viewports,
            ScriptExecutionSceneNavigation sceneNavigation
        ) admitted = receiver.Admit(command.Value.input);
        Assert.Equal((ScriptExecutionOperation.Present, 0, requested), (admitted.operation, admitted.frames, admitted.viewports));
        Assert.True(admitted.input.IsEmpty);
        Assert.Equal(gesture, admitted.sceneNavigation);
        var presentation = new ScriptExecutionReceipt(7, true, completed, null, presentationPending: true);
        await receiver.ReplyAsync(worker, presentation, CancellationToken.None);
        response.Position = 0;
        var replay = new ScriptExecutionControl(identity);
        ScriptExecutionReceipt receipt = await replay.ExchangeAsync(
            editor,
            ScriptExecutionOperation.Present,
            0,
            default,
            requested,
            gesture,
            CancellationToken.None
        );
        Assert.Equal(presentation, receipt);
    }

    [Fact]
    public async Task RenderedOutputCarriesTheAuthenticatedIdentityAndDoesNotRequireASecondRequest()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        byte[] pixels = [5, 10, 250, 255, 33, 99, 166, 255];
        var caret = new ScriptExecutionTextInput(7, 1, 2, 3, 4);
        await m_frames.ReplyWithOutputAsync(worker, null, null, changed: false, CancellationToken.None);
        await m_frames.ReplyWithOutputAsync(
            worker,
            new ScriptExecutionRenderedFrame(identity, 1, 2, 1, pixels),
            caret,
            changed: true,
            CancellationToken.None
        );
        response.Position = 0;

        Assert.Equal(
            (false, null, null),
            await m_frames.AdvanceWithOutputAsync(editor, identity, 0.125f, (2, 1), default, CancellationToken.None)
        );
        (
            bool changed,
            ScriptExecutionRenderedFrame? image,
            ScriptExecutionTextInput? textInput
        ) = await m_frames.AdvanceWithOutputAsync(
            editor,
            identity,
            0.25f,
            (2, 1),
            new byte[] { 42 },
            CancellationToken.None
        );
        Assert.True(changed);
        Assert.Equal(caret, textInput);
        ScriptExecutionRenderedFrame output = Assert.IsType<ScriptExecutionRenderedFrame>(image);
        Assert.Equal((identity, 1L, 2, 1), (output.identity, output.frameNumber, output.width, output.height));
        Assert.Equal(pixels, output.pixels.ToArray());

        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.AdvanceWithOutput, 0.125f, default(ReadOnlyMemory<byte>), (2, 1)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int, int) size
        )? received = await m_frames.ReceiveAsync(worker, CancellationToken.None);
        Assert.NotNull(received);
        Assert.Equal(ScriptExecutionWorldCommand.AdvanceWithOutput, received.Value.command);
        Assert.Equal(0.25f, received.Value.deltaTime);
        Assert.Equal(42, Assert.Single(received.Value.input.ToArray()));
        Assert.Null(await m_frames.ReceiveAsync(worker, CancellationToken.None));
    }

    [Fact]
    public async Task PreviewRenderTransfersMultipleChunksWithoutTimeOrInputAndKeepsTheNextReplyAligned()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        var pixels = new byte[1025 * 1024 * 4];
        const int FOUR_MIB = 4 * 1024 * 1024;
        pixels[FOUR_MIB - 1] = 17;
        pixels[FOUR_MIB] = 31;
        pixels[^1] = 42;
        var frame = new ScriptExecutionRenderedFrame(identity, 7, 1025, 1024, pixels);
        await m_frames.ReplyWithOutputAsync(worker, frame, null, false, CancellationToken.None);
        await m_frames.ReplyWithOutputAsync(worker, null, null, false, CancellationToken.None);
        response.Position = 0;

        ScriptExecutionRenderedFrame? result = await m_frames.RenderPreviewAsync(
            editor,
            identity,
            (1025, 1024),
            CancellationToken.None
        );
        Assert.NotNull(result);
        Assert.Equal(identity, result.identity);
        Assert.Equal(7, result.frameNumber);
        Assert.True(result.pixels.Span.SequenceEqual(pixels));
        Assert.Null(await m_frames.RenderPreviewAsync(editor, identity, (1, 1), CancellationToken.None));
        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.RenderPreview, 0f, default(ReadOnlyMemory<byte>), (1025, 1024)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(
            (ScriptExecutionWorldCommand.RenderPreview, 0f, default(ReadOnlyMemory<byte>), (1, 1)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
    }

    [Theory]
    [InlineData(0, 1, 1, 4)]
    [InlineData(1, int.MaxValue, int.MaxValue, 4)]
    [InlineData(1, 1025, 1024, 4)]
    [InlineData(1, 2, 1, 8)]
    [InlineData(1, 1, 1, 3)]
    public async Task RejectsInvalidRenderedFrameMetadataOrPayloadLength(
        long frameNumber,
        int width,
        int height,
        int bytes
    ) {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        var header = new byte[1 + sizeof(long) + sizeof(int) + sizeof(int)];
        header[0] = 15;
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(1), frameNumber);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1 + sizeof(long)), width);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1 + sizeof(long) + sizeof(int)), height);
        await worker.WriteAsync(header);
        await worker.WriteAsync(new byte[bytes]);
        response.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.AdvanceWithOutputAsync(editor, identity, 0.125f, (1, 1), default, CancellationToken.None).AsTask()
        );
        long headerLength = sizeof(int) + header.Length;
        Assert.Equal(headerLength + (bytes == 3 ? sizeof(int) : 0), response.Position);
    }

    [Fact]
    public async Task PreviewRenderingRejectsSimulationChangesAndHonorsCancellationBeforeSending()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        var identity = new ScriptExecutionIdentity(Guid.NewGuid(), Guid.NewGuid(), 2);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => m_frames.RenderPreviewAsync(editor, identity, (1, 1), new CancellationToken(true)).AsTask()
        );
        Assert.Equal(0, request.Length);
        await m_frames.ReplyWithOutputAsync(worker, null, null, changed: true, CancellationToken.None);
        response.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.RenderPreviewAsync(editor, identity, (1, 1), CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task PropertyReadsAreBoundedAndDistinguishJsonNullFromMissing()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid target = Guid.NewGuid();
        byte[] address = m_frames.CreatePropertyRequest(target, "health");
        Assert.Throws<ArgumentException>(() => m_frames.CreatePropertyRequest(Guid.Empty, "health"));
        Assert.Throws<ArgumentException>(() => m_frames.CreatePropertyRequest(target, new string('é', 513)));
        Assert.Throws<InvalidDataException>(() => m_frames.DecodePropertyRequest(address.AsMemory(0, 16)));
        await m_frames.ReplyWithJsonAsync(worker, "null", CancellationToken.None);
        await m_frames.ReplyWithJsonAsync(worker, null, CancellationToken.None);
        response.Position = 0;
        Assert.Equal("null", await m_frames.ReadJsonAsync(editor, address, CancellationToken.None));
        Assert.Null(await m_frames.ReadJsonAsync(editor, address, CancellationToken.None));
        request.Position = 0;
        for (int index = 0; index < 2; index++)
        {
            (
                ScriptExecutionWorldCommand command,
                float deltaTime,
                ReadOnlyMemory<byte> input,
                (int, int) size
            )? command = await m_frames.ReceiveAsync(worker, CancellationToken.None);
            Assert.NotNull(command);
            Assert.Equal(ScriptExecutionWorldCommand.ReadProperty, command.Value.command);
            Assert.Equal((target, "health"), m_frames.DecodePropertyRequest(command.Value.input));
        }
        Assert.Null(await m_frames.ReceiveAsync(worker, CancellationToken.None));
    }

    [Fact]
    public async Task WorldStateRoundTripsInSceneOrderAndCanDeclineWithoutClosingTheChannel()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid first = Guid.NewGuid();
        Guid active = Guid.NewGuid();
        await m_frames.ReplyToStateAsync(worker, null, CancellationToken.None);
        var world = new ScriptExecutionWorldState(7, -3, true, active, [first, active]);
        await m_frames.ReplyToStateAsync(worker, world, CancellationToken.None);
        response.Position = 0;

        Assert.Null(await m_frames.ReadStateAsync(editor, CancellationToken.None));
        ScriptExecutionWorldState state = Assert.IsType<ScriptExecutionWorldState>(
            await m_frames.ReadStateAsync(editor, CancellationToken.None)
        );
        Assert.Equal(7, state.frameCount);
        Assert.Equal(-3, state.randomSeed);
        Assert.True(state.isPaused);
        Assert.Equal(active, state.activeSceneID);
        Assert.Equal([first, active], state.sceneIDs);

        request.Position = 0;
        Assert.Equal(
            (ScriptExecutionWorldCommand.ReadState, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
    }

    [Fact]
    public async Task RejectsInvalidWorldStateOnReceive()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await m_frames.ReplyToStateAsync(worker, new ScriptExecutionWorldState(0, 0, false, null, []), CancellationToken.None);
        byte[] bytes = response.ToArray();
        const int FRAME_COUNT_OFFSET = sizeof(int) + 1;
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(FRAME_COUNT_OFFSET), -1);
        response.Position = 0;
        await response.WriteAsync(bytes);
        response.Position = 0;

        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ReadStateAsync(editor, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task RoundTripsOneBoundedInputAndAcknowledgesCompletion()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await m_frames.AcknowledgeAsync(worker, changed: false, CancellationToken.None);
        response.Position = 0;
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT];
        input[0] = 42;
        input[^1] = 13;
        await m_frames.AdvanceAsync(editor, 0.125f, input, CancellationToken.None);
        request.Position = 0;

        (
            ScriptExecutionWorldCommand command,
            float deltaTime,
            ReadOnlyMemory<byte> input,
            (int, int) size
        )? frame = await m_frames.ReceiveAsync(worker, CancellationToken.None);
        Assert.NotNull(frame);
        Assert.Equal(ScriptExecutionWorldCommand.Advance, frame.Value.command);
        Assert.Equal(0.125f, frame.Value.deltaTime);
        Assert.Equal(input, frame.Value.input.ToArray());
        Assert.Null(await m_frames.ReceiveAsync(worker, CancellationToken.None));
    }

    [Fact]
    public async Task CheckpointCarriesSceneIdentitiesFromTheSameFrameAndRejectsMismatchedState()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        Guid active = Guid.NewGuid();
        var state = new ScriptExecutionWorldState(82, 43, false, active, [Guid.NewGuid(), active]);
        var scenes = new ScriptExecutionSceneSet(active, [new byte[] { 1 }, new byte[] { 2 }]) { capturedState = state };
        await m_frames.ReplyToCaptureAsync(worker, scenes, null, CancellationToken.None);
        ScriptExecutionSceneSet mismatch = scenes with { capturedState = state with { sceneIDs = [active] } };
        await m_frames.ReplyToCaptureAsync(worker, mismatch, null, CancellationToken.None);
        response.Position = 0;
        ScriptExecutionSceneSet? captured = await m_frames.CaptureAsync(editor, null, false, CancellationToken.None);
        Assert.NotNull(captured?.capturedState);
        Assert.Equal(82, captured.capturedState.frameCount);
        Assert.Equal(state.sceneIDs, captured.capturedState.sceneIDs);
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.CaptureAsync(editor, null, false, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task DeclinedCaptureLeavesTheChannelReadyForTheNextFrame()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await m_frames.ReplyToCaptureAsync(worker, null, null, CancellationToken.None);
        await m_frames.AcknowledgeAsync(worker, changed: false, CancellationToken.None);
        response.Position = 0;
        Assert.Null(await m_frames.CaptureAsync(editor, null, false, CancellationToken.None));
        await m_frames.AdvanceAsync(editor, 0.125f, default, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.Capture, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        Assert.Equal(
            (ScriptExecutionWorldCommand.Advance, 0.125f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
    }

    [Fact]
    public async Task PreparedSceneReplacementCarriesAnOrderedSceneSet()
    {
        using var request = new MemoryStream();
        using var response = new MemoryStream();
        var worker = new ScriptExecutionChannel(request, response);
        var editor = new ScriptExecutionChannel(response, request);
        await ScriptExecutionSceneSet.AcknowledgeAsync(worker, CancellationToken.None);
        response.Position = 0;
        var scenes = new ScriptExecutionSceneSet(Guid.NewGuid(), [new byte[] { 1 }, new byte[] { 2 }]);
        await m_frames.RestorePreparationAsync(editor, scenes, null, CancellationToken.None);
        request.Position = 0;

        Assert.Equal(
            (ScriptExecutionWorldCommand.RestorePreparation, 0f, default(ReadOnlyMemory<byte>), (0, 0)),
            await m_frames.ReceiveAsync(worker, CancellationToken.None)
        );
        ScriptExecutionSceneSet received = Assert.IsType<ScriptExecutionSceneSet>(
            await ScriptExecutionSceneSet.ReceiveAsync(worker, null, CancellationToken.None)
        );
        Assert.Equal(scenes.activeSceneID, received.activeSceneID);
        Assert.Collection(
            received.scenes,
            scene => Assert.Equal(1, Assert.Single(scene.ToArray())),
            scene => Assert.Equal(2, Assert.Single(scene.ToArray()))
        );
    }

    [Theory]
    [InlineData(-0.125f)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NaN)]
    public async Task RejectsInvalidElapsedTimeOnBothSides(float deltaTime)
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => m_frames.AdvanceAsync(channel, deltaTime, default, CancellationToken.None)
        );
        Assert.Equal(0, request.Length);

        var payload = new byte[1 + sizeof(float) + 2 * sizeof(int)];
        payload[0] = 5;
        BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(1), deltaTime);
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
    }

    [Fact]
    public async Task RejectsOversizedInputOnBothSides()
    {
        using var request = new MemoryStream();
        var channel = new ScriptExecutionChannel(request, request);
        var input = new byte[ScriptExecutionFrame.INPUT_BYTES_LIMIT + 1];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => m_frames.AdvanceAsync(channel, 0.125f, input, CancellationToken.None)
        );
        Assert.Equal(0, request.Length);

        var payload = new byte[1 + sizeof(float) + 2 * sizeof(int) + input.Length];
        payload[0] = 5;
        await channel.WriteAsync(payload);
        request.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            () => m_frames.ReceiveAsync(channel, CancellationToken.None).AsTask()
        );
        Assert.Equal(sizeof(int), request.Position);
    }
}
