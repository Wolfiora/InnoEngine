using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using Xunit;
using Inno.Adapter.Input;
using Inno.Adapter.Storage.FileSystem;
using Inno.Animation.Runtime;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Serialization;
using Inno.Engine.Default;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Input.Runtime;
using Inno.Runtime;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;
using Inno.Storage.Runtime;

namespace Inno.Editor.Scripting.Tests;

internal sealed class PluginExecutionWorker(
    string project,
    string scenario,
    Func<EngineHost> createHost,
    Func<ScriptExecutionModule, string, IModuleSource> createSource
) {
    private readonly ScriptExecutionWorker m_worker = new();
    private readonly ScriptExecutionFrame m_frames = new();
    private readonly ScriptExecutionSceneJournal m_journal = new();
    private int m_exitCode;
    private InputDeviceState? m_controller;
    private InputDeviceState? m_consumer;

    internal int Run()
    {
        m_worker.Run(typeof(PluginExecutionWorker).Module.ModuleVersionId, Serve);
        return m_exitCode;
    }

    private void Serve(
        ScriptExecutionIdentity identity,
        ScriptExecutionChannel channel,
        ScriptExecutionChannel recovery,
        CancellationToken cancellationToken
    ) {
        string trace = Path.Combine(project, $"plugin-{identity.generation}");
        File.WriteAllText(trace, Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        try
        {
            using (EngineHost host = createHost())
            {
                if (RunWorld(host, channel, trace, cancellationToken) is string failure)
                {
                    File.WriteAllText(trace + ".failure", failure);
                    m_exitCode = 1;
                    return;
                }
            }
            File.WriteAllText(trace + ".retired", string.Empty);
        }
        catch (Exception failure)
        {
            File.WriteAllText(trace + ".failure", failure.ToString());
            m_exitCode = 1;
        }
    }

    // Release collectible exception frames before EngineHost waits for generation retirement.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private string? RunWorld(
        EngineHost host,
        ScriptExecutionChannel channel,
        string trace,
        CancellationToken cancellationToken
    ) {
        try
        {
            ServeWorld(host, channel, trace, cancellationToken);
            return null;
        }
        catch (Exception failure)
        {
            return failure.ToString();
        }
    }

    private void ServeWorld(
        EngineHost host,
        ScriptExecutionChannel channel,
        string trace,
        CancellationToken cancellationToken
    ) {
        using var input = new EventInputSource(1, supportsTextInput: true);
        using RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
        {
            kind = scenario is "input" or "scene" ? RuntimeSessionKind.Play : RuntimeSessionKind.Edit,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createServices = _ =>
            [
                RuntimeModuleFactory.For<InputModule>(),
                new InputBackend(input.CreateBackend)
            ]
        });
        List<IModuleSource> sources = [];
        m_worker.LoadCompilation(channel, project, host.modules, Bind, cancellationToken);
        ScriptExecutionSceneSet? initial = ScriptExecutionSceneSet.ReceiveAsync(
            channel,
            new ScriptExecutionSceneJournal(),
            cancellationToken
        ).AsTask().GetAwaiter().GetResult();
        Assert.NotNull(initial);
        Assert.Empty(initial.scenes);

        if (!initial.simulationState.IsEmpty)
        {
            session.RestoreSimulationState(initial.simulationState.Span);
        }
        if (scenario == "controller")
        {
            // Device identities are local to one world. Exercise a live module swap before admission.
            CheckDevices(session, 0.016f, trace);
            InputDeviceState original = m_controller!;
            InputDeviceState consumer = m_consumer!;
            using (AssemblyReloadSession replacement = host.modules.BeginReload(sources))
            {
                replacement.Activate();
                replacement.Complete();
            }
            m_controller = null;
            CheckDevices(session, 0.016f, trace);
            Assert.NotEqual(original.instance, m_controller!.instance);
            Assert.NotEqual(consumer.instance, m_consumer!.instance);
            Assert.Equal(original.controls["left"], m_controller.controls["left"]);
        }
        ScriptExecutionSceneSet.AcknowledgeAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult();

        while (m_frames.ReceiveAsync(channel, cancellationToken).AsTask().GetAwaiter().GetResult() is { } request)
        {
            if (request.command is ScriptExecutionWorldCommand.Capture or ScriptExecutionWorldCommand.CaptureRecovery)
            {
                using IDisposable scope = session.EnterExecutionScope();
                Assert.Empty(session.scenes.loadedScenes);
                var checkpoint = new ScriptExecutionSceneSet(null, [])
                {
                    isRecovery = request.command == ScriptExecutionWorldCommand.CaptureRecovery,
                    simulationState = session.CaptureSimulationState(),
                    capturedState = new ScriptExecutionWorldState(Time.frameCount, session.randomSeed, session.isPaused, null, [])
                };
                m_frames.ReplyToCaptureAsync(channel, checkpoint, m_journal, cancellationToken).AsTask().GetAwaiter().GetResult();
                continue;
            }

            Assert.Equal(ScriptExecutionWorldCommand.Advance, request.command);
            if (scenario is "snapshots" or "storage")
            {
                RunSnapshots(host, trace);
            }
            else if (scenario == "input")
            {
                CheckInput(host, session, input);
            }
            else if (scenario == "scene")
            {
                CheckScene(host, session, request.deltaTime);
            }
            else if (scenario == "animation")
            {
                RunAnimation(host, trace);
            }
            else
            {
                CheckDevices(session, request.deltaTime, trace);
            }
            m_frames.AcknowledgeAsync(channel, changed: false, cancellationToken).AsTask().GetAwaiter().GetResult();
        }

        if (m_controller is not null)
        {
            double previous = m_controller.controls["left"];
            host.modules.generations.Wait(cancellationToken);
            using AssemblyReloadSession removal = host.modules.BeginReload([], sources.Select(source => source.moduleName).ToArray());
            removal.Activate();
            removal.Complete();
            session.Tick(0.016f);
            CheckRemoved(session);
            Assert.Equal(previous, m_controller.controls["left"]);
        }

        IModuleSource Bind(
            ScriptExecutionModule module,
            string directory
        ) {
            IModuleSource source = createSource(module, directory);
            sources.Add(source);
            return source;
        }
    }

    private void CheckScene(
        EngineHost host,
        RuntimeSession session,
        float deltaTime
    ) {
        using IDisposable scope = session.EnterExecutionScope();
        TypeCacheSnapshot catalog = host.types.current;
        Type[] pluginTypes = [.. catalog.types.Select(reference => reference.Resolve(catalog))];
        GameScene scene = World.LoadNewScene("Plugin scene");
        GameObject owner = scene.CreateObject("Plugin owner");
        GameBehavior component = owner.AddComponent(Assert.Single(pluginTypes, type => type.Name == "FixtureSceneComponent"));
        GameSystem system = scene.AddSystem(Assert.Single(pluginTypes, type => type.Name == "FixtureSceneSystem"));

        session.Tick(deltaTime);

        Assert.Same(system, World.FindCommitted<GameSystem>(system.identity.persistentID));
        SerializedProperty value = Assert.Single(host.serialization.GetProperties(component), property => property.name == "value");
        Assert.Equal(1, Assert.IsType<int>(value.GetValue()));
    }

    private void RunSnapshots(
        EngineHost host,
        string trace
    ) {
        string[] commands = File.ReadAllLines(Path.Combine(project, "commands"));
        string[] stores = ["first", "second"];
        var identities = new IdentityAllocator();
        using IDisposable identityScope = identities.EnterScope();
        using IDisposable diagnostics = host.diagnostics.EnterScope();
        using var assets = new AssetPipeline(
            host.modules,
            host.types,
            host.serialization,
            identities,
            host.diagnostics,
            host.logs,
            AssetPipelineOptions.Create(Path.Combine(project, "Assets"), Path.Combine(project, "SnapshotLibrary")) with
            {
                enableFileSystemWatcher = false
            }
        );
        string systemName = scenario == "snapshots" ? "SnapshotSystem" : "StoredSnapshotSystem";
        Assert.Equal(scenario == "snapshots" ? 1 : stores.Length, commands.Length);
        TypeCacheSnapshot types = host.types.current;
        Type system = types.types.Select(reference => reference.Resolve(types)).Single(type => type.Name == systemName);
        var assetContext = new AssetExecutionContext();
        List<RuntimeSession> sessions = [];
        try
        {
            foreach (string store in stores.Take(commands.Length))
            {
                string storage = Path.Combine(project, "PlayerData", store);
                sessions.Add(
                    host.CreateSession(new RuntimeSessionOptions
                    {
                        kind = RuntimeSessionKind.Play,
                        jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                        referenceResolvers = [assets],
                        createServices = _ => [RuntimeModuleFactory.For<StorageModule>(), new FileSystemApplicationStorage(storage)]
                    })
                );
            }
            for (int index = 0; index < sessions.Count; index++)
            {
                using IDisposable scope = sessions[index].EnterExecutionScope();
                using IDisposable lookup = assetContext.EnterScope(assets);
                GameScene scene = World.LoadNewScene(commands[index]);
                scene.AddSystem(system);
                sessions[index].Tick(0.01f);
                commands[index] = scene.name;
            }
            File.WriteAllLines(trace + ".results", commands);
        }
        finally
        {
            foreach (RuntimeSession session in sessions)
            {
                session.Dispose();
            }
        }
    }

    private void CheckDevices(
        RuntimeSession session,
        float deltaTime,
        string trace
    ) {
        InputModule input = session.modules.Get<InputModule>();
        session.Tick(deltaTime);
        if (scenario == "removed")
        {
            CheckRemoved(session);
            return;
        }

        Assert.Contains(session.modules.descriptors, static descriptor => descriptor.id.value == "fixture.controller");
        Assert.Contains(session.modules.descriptors, static descriptor => descriptor.id.value == "fixture.consumer");
        if (m_controller is null)
        {
            session.Tick(deltaTime);
            m_controller = Device("fixture.two-knob");
            m_consumer = Device("fixture.consumer");
            Assert.NotEqual(m_controller.instance, m_consumer.instance);
        }
        Assert.Equal(m_controller.instance, Device("fixture.two-knob").instance);
        Assert.Equal(m_consumer!.instance, Device("fixture.consumer").instance);
        Assert.Equal(m_controller.controls["left"], Device("fixture.two-knob").controls["left"]);
        File.WriteAllText(trace + ".left", m_controller.controls["left"].ToString(CultureInfo.InvariantCulture));

        InputDeviceState Device(string typeID) => Assert.Single(input.snapshot.devices, device => device.typeID == typeID);
    }

    private void CheckRemoved(RuntimeSession session)
    {
        Assert.Empty(session.modules.Get<InputModule>().snapshot.devices);
        Assert.DoesNotContain(session.modules.descriptors, static descriptor => descriptor.id.value == "fixture.controller");
        Assert.DoesNotContain(session.modules.descriptors, static descriptor => descriptor.id.value == "fixture.consumer");
    }

    private void CheckInput(
        EngineHost host,
        RuntimeSession session,
        EventInputSource input
    ) {
        using IDisposable scope = session.EnterExecutionScope();
        GameScene scene = World.LoadNewScene("input");
        TypeCacheSnapshot types = host.types.current;
        Type system = types.types.Select(reference => reference.Resolve(types)).Single(static type => type.Name == "InputSystem");
        scene.AddSystem(system);
        input.ProcessEvent(new TextCompositionEvent(1, new TextComposition("ni")));
        input.ProcessEvent(new TextInputEvent(1, "你好"));
        input.ProcessEvent(new TextCompositionEvent(1, new TextComposition("later")));
        input.ProcessEvent(new KeyPressedEvent(1, KeyCode.Enter, isTextInput: true));
        Guid gamepad = Guid.NewGuid();
        input.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.Connected));
        input.ProcessEvent(new GamepadEvent(gamepad, GamepadEventKind.ValueChanged, GamepadControl.South, 1));
        session.Tick(0.01f);

        Assert.Equal(new TextInputArea(6f, 8f, 1f, 18f), input.textInputRequest!.area);
        Assert.Equal("input ready", scene.name);
    }

    private static void RunAnimation(
        EngineHost host,
        string trace
    ) {
        using RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createServices = owner =>
            [
                RuntimeModuleFactory.For<AnimationModule>(),
                DefaultEngine.CreateAnimationOptions(owner, host)
            ]
        });
        using IDisposable scope = session.EnterExecutionScope();
        TypeCacheSnapshot types = host.types.current;
        Type driver = types.types.Select(reference => reference.Resolve(types)).Single(static type => type.Name == "AnimationDriver");
        GameObject owner = World.LoadNewScene("Animation").CreateObject("Before");
        owner.AddComponent(driver);
        session.Tick(0.1f);
        File.WriteAllLines(trace + ".results", [owner.name]);
    }
}
