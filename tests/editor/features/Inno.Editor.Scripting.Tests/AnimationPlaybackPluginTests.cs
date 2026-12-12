using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using Inno.Core.Serialization;
using Inno.Engine.Default;
using Inno.Plugins;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;
using Xunit;

namespace Inno.Editor.Scripting.Tests;

public sealed class AnimationPlaybackPluginTests : ScriptingPipelineFixture
{
    [Fact]
    public void ProjectsControllerAndExtensionBindingIntoDeploymentAndRetiresReloadedProvider()
    {
        int revision = 1;
        Guid sourceID = Guid.NewGuid();
        void Install(
            string root,
            SerializationRegistry serialization
        ) => WritePluginPackage(
            root,
            "animation-playback.iplugin",
            serialization,
            new PluginManifest { pluginId = "tests.animation-playback", displayName = "Animation playback" },
            new Dictionary<string, byte[]>
            {
                ["Assets/AnimationDriver.cs"] = Encoding.UTF8.GetBytes(Source(revision)),
                ["Assets/AnimationDriver.cs.imeta"] = CreateScriptSourceMeta(serialization, sourceID)
            }
        );

        using var fixture = new ScriptingFixture(Install);
        ScriptCompilationResult deployment = fixture.CompileRuntimeDeployment();
        Assert.True(deployment.success, FormatDiagnostics(deployment));
        using ScriptReloadHost reload = fixture.CreateReloadHost();
        ScriptCompilationResult compiled = fixture.CompilePending(reload);
        Assert.True(compiled.success, FormatDiagnostics(compiled));
        Assert.True(reload.ApplyPendingReload());
        WeakReference previous = RunPlayback(fixture, "tag:7:1");

        revision = 2;
        Install(fixture.projectRoot, fixture.host.serialization);
        Assert.True(fixture.RefreshPlugins());
        ScriptCompilationResult updated = fixture.CompilePendingPluginReload(reload);
        Assert.True(updated.success, FormatDiagnostics(updated));
        Assert.True(reload.ApplyPendingReload());
        CompleteUnloadVerification(reload);
        Assert.False(previous.IsAlive);
        _ = RunPlayback(fixture, "tag:7:2");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference RunPlayback(
        ScriptingFixture fixture,
        string expected
    ) {
        using RuntimeSession session = fixture.host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            createSubsystems = owner => [AnimationSubsystem.Create(owner, fixture.host.serialization)]
        });
        using IDisposable scope = session.EnterExecutionScope();
        GameObject owner = SceneManager.LoadNewScene("Animation").CreateObject("Before");
        owner.AddComponent(fixture.ResolveActiveType("AnimationDriver"));
        session.Tick(0.1f);
        Assert.Equal(expected, owner.name);
        return new WeakReference(fixture.ResolveActiveType("TagBinding"));
    }

    private static string Source(int revision) => $$"""
        using System;
        using InnoEngine.Animation;
        using InnoEngine.Reflection;
        using InnoEngine.Scene;

        [AnimationBindingProvider("tests.animation.binding", "tests.tag")]
        public sealed class TagBinding : AnimationBindingProvider
        {
            public override bool TryApplyExtension(AnimationTarget target, AnimationExtensionSegment segment)
            {
                GameObject? owner = target.Resolve<GameObject>();
                if (owner is null || segment.left?.value is not { } value)
                {
                    return false;
                }
                owner.name = "tag:" + value.data[0] + ":{{revision}}";
                return true;
            }
        }

        [StableTypeID("24a57cf3-76c0-461d-93f4-0a39d07848e5")]
        public sealed class AnimationDriver : GameBehavior
        {
            protected override void Start()
            {
                var input = new AnimationParameter { name = "Speed", isFloat = true, defaultFloat = 1f };
                var motion = new AnimationMotion
                {
                    frameCount = 10,
                    sampleRate = 10,
                    extensionTracks =
                    [
                        new AnimationExtensionTrack
                        {
                            bindingId = "tests.tag",
                            keys =
                            [
                                new AnimationExtensionKey
                                {
                                    value = new AnimationExtensionValue
                                    {
                                        stableTypeID = new Guid("35d12a2f-53af-412e-afa1-2519af792298"),
                                        data = [7]
                                    }
                                }
                            ]
                        }
                    ]
                };
                var state = new AnimationState { motionID = motion.id };
                var controller = new AnimationAsset
                {
                    parameters = [input], states = [state], motions = [motion], defaultState = state.id
                };
                AnimationPlaybackHandle handle = Animation.Play(controller, new AnimationTarget(gameObject.identity));
                if (!Animation.SetFloat(handle, input.id, 2f)
                    || !Animation.TryGetFloat(handle, input.id, out float value)
                    || value != 2f)
                {
                    throw new InvalidOperationException("The controller did not accept its typed parameter.");
                }
            }
        }
        """;
}
