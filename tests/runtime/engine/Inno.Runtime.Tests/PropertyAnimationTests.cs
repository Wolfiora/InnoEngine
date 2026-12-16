using System;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
using Inno.Engine.Default;
using Inno.Extensibility.Types;
using Inno.Runtime.Contracts;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Runtime.Tests;

public sealed class PropertyAnimationTests
{
    [Fact]
    public void PlaysSerializedPropertiesThroughDiscoveredTypeTransitionsAndStep()
    {
        using EngineHost host = new EngineHostBuilder()
            .UseMetadataSources(
                new StaticAssemblyCatalogSource(
                    [
                        typeof(PropertyAnimationTests).Assembly,
                        typeof(AnimationPropertyBinding).Assembly,
                        typeof(Transform).Assembly,
                        typeof(AnimationMotion).Assembly,
                        typeof(AnimationModule).Assembly
                    ],
                    []
                ),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
        using RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Play,
            applicationID = "tests.serialized-animation",
            maxFrameDeltaTime = 1f,
            createServices = owner =>
            [
                RuntimeModuleFactory.For<AnimationModule>(),
                DefaultEngine.CreateAnimationOptions(owner, host)
            ]
        });
        Guid transformID = host.types.GetTypeRef(typeof(Transform)).stableID;
        var position = new AnimationPropertyBinding(transformID, nameof(Transform.localPosition), "x");
        var rotation = new AnimationPropertyBinding(transformID, nameof(Transform.localRotation), "y");
        var scale = new AnimationPropertyBinding(transformID, nameof(Transform.localScale));
        Guid testTypeID = host.types.GetTypeRef(typeof(AnimatedSettings)).stableID;
        var flag = new AnimationPropertyBinding(testTypeID, nameof(AnimatedSettings.flag));
        var mode = new AnimationPropertyBinding(testTypeID, nameof(AnimatedSettings.mode));
        string transition = Assert.Single(AnimationPropertyBinding.GetTransitionModes(host.types, typeof(float))).Key;
        string customTransition = Assert.Single(AnimationPropertyBinding.GetTransitionModes(host.types, typeof(int))).Key;
        Assert.Empty(AnimationPropertyBinding.GetTransitionModes(host.types, typeof(bool)));
        var internalEuler = new AnimationPropertyBinding(transformID, nameof(Transform.localEulerAnglesXYZDegrees));
        Assert.Null(internalEuler.Resolve(host.types, host.serialization));

        var motion = new AnimationMotion
        {
            frameCount = 3,
            sampleRate = 10,
            loop = false,
            extensionTracks =
            [
                Track(position, 0f, 2f, transition),
                Track(rotation, 0f, 360f, transition),
                Track(scale, Vector3.ONE, new Vector3(3f, 3f, 3f), null),
                Track(flag, false, true, null),
                Track(mode, 0, 8, customTransition)
            ]
        };
        var state = new AnimationState { motionID = motion.id };
        byte[] data = host.serialization.Encode(writer => writer.Write("motion", motion));
        AnimationMotion restored = host.serialization.Decode(data, reader => reader.Read<AnimationMotion>("motion"));
        var asset = new AnimationAsset { motions = [restored], states = [state], defaultState = state.id };
        GameObject owner;
        AnimatedSettings settings;
        PlaybackDriver driver;
        GameObject clipTarget;
        AnimationPlaybackHandle clipHandle;
        using (session.EnterExecutionScope())
        {
            GameScene scene = SceneManager.LoadNewScene("Animation");
            owner = scene.CreateObject();
            owner.transform.localPosition = new Vector3(0f, 4f, 5f);
            owner.transform.localEulerAnglesXYZDegrees = new Vector3(15f, 0f, 30f);
            settings = owner.AddComponent<AnimatedSettings>();
            driver = owner.AddComponent<PlaybackDriver>();
            driver.controller = asset;
            clipTarget = scene.CreateObject();
            Assert.True(session.modules.TryGet(out AnimationModule? runtime));
            clipHandle = runtime!.Play(new AnimationClipAsset
            {
                duration = 1f,
                tracks = [new AnimationTrack(position.id, [new AnimationKeyframe(0f, new AnimationValue(AnimationValueKind.Scalar, 9f))])]
            }, new AnimationTarget(clipTarget.identity));
        }
        session.Tick(0.1f);
        Assert.Equal(new Vector3(1f, 4f, 5f), owner.transform.localPosition);
        Assert.Equal(owner.transform.localPosition, driver.latePosition);
        Assert.Equal(9f, clipTarget.transform.localPosition.x);
        Assert.Equal(new Vector3(15f, 180f, 30f), owner.transform.localEulerAnglesXYZDegrees);
        Assert.Equal(Vector3.ONE, owner.transform.localScale);
        Assert.False(settings.flag);
        Assert.Equal(2, settings.mode);
        session.Tick(0.1f);
        Assert.Equal(new Vector3(2f, 4f, 5f), owner.transform.localPosition);
        Assert.Equal(new Vector3(15f, 360f, 30f), owner.transform.localEulerAnglesXYZDegrees);
        Assert.Equal(new Vector3(3f, 3f, 3f), owner.transform.localScale);
        Assert.True(settings.flag);
        Assert.Equal(8, settings.mode);
        Assert.True(session.modules.TryGet(out AnimationModule? animation));
        Assert.True(animation!.TryGetControllerStatus(driver.handle, out _));

        host.types.Rebuild();
        session.Tick(0.1f);
        Assert.False(animation.TryGetControllerStatus(driver.handle, out _));
        Assert.True(animation.TryGetState(clipHandle, out _, out _));

        AnimationExtensionTrack Track<T>(
            AnimationPropertyBinding binding,
            T left,
            T right,
            string? transitionID
        ) => new()
        {
            bindingId = binding.id,
            keys =
            [
                new AnimationExtensionKey
                {
                    frame = 0,
                    value = binding.Capture(host.serialization, null, typeof(T), left),
                    outgoingTransitionID = transitionID,
                    outgoingCurve = transitionID is null ? null : AnimationBezierCurve.linear
                },
                new AnimationExtensionKey { frame = 2, value = binding.Capture(host.serialization, null, typeof(T), right) }
            ]
        };
    }

    [StableTypeID("f49454c1-88eb-41d2-93ae-4fd0fa020c43")]
    private sealed class PlaybackDriver : GameBehavior
    {
        internal AnimationAsset controller { get; set; } = null!;

        internal AnimationPlaybackHandle handle { get; private set; }

        internal Vector3 latePosition { get; private set; }

        protected override void Start() => handle = Animation.Animation.Play(controller, new AnimationTarget(gameObject.identity));

        protected override void LateUpdate() => latePosition = gameObject.transform.localPosition;
    }

    [StableTypeID("336eefee-9c7e-4cbb-bcc1-fbd508d234dc")]
    private sealed class AnimatedSettings : GameBehavior
    {
        [SerializableProperty]
        public bool flag { get; set; }

        [SerializableProperty]
        public int mode { get; set; }
    }

    [StableTypeID("455a4f7a-e890-43c0-9031-3c30bb4593e4")]
    private sealed class ModeTransition : AnimationPropertyTransition<int>
    {
        public override string label => "Test Curve";

        protected override int EvaluateValue(
            int left,
            int right,
            float progress
        ) => (int)float.Lerp(left, right, progress * progress);
    }
}
