using System;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Animation;
using Inno.Core.Mathematics;
using Inno.Core.Serialization;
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
                        typeof(PropertyAnimator).Assembly,
                        typeof(Transform).Assembly,
                        typeof(AnimationMotion).Assembly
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
            maxFrameDeltaTime = 1f
        });
        Guid transformID = host.types.GetTypeRef(typeof(Transform)).stableID;
        var position = new AnimationPropertyBinding(transformID, nameof(Transform.localPosition), "x");
        var rotation = new AnimationPropertyBinding(transformID, nameof(Transform.localRotation), "y");
        var scale = new AnimationPropertyBinding(transformID, nameof(Transform.localScale));
        Guid testTypeID = host.types.GetTypeRef(typeof(AnimatedSettings)).stableID;
        var flag = new AnimationPropertyBinding(testTypeID, nameof(AnimatedSettings.flag));
        var mode = new AnimationPropertyBinding(testTypeID, nameof(AnimatedSettings.mode));
        var catalog = new AnimationPropertyCatalog();
        string transition = Assert.Single(catalog.GetTransitionModes(host.types, typeof(float))).Key;
        string customTransition = Assert.Single(catalog.GetTransitionModes(host.types, typeof(int))).Key;
        Assert.Empty(catalog.GetTransitionModes(host.types, typeof(bool)));
        var internalEuler = new AnimationPropertyBinding(transformID, nameof(Transform.localEulerAnglesXYZDegrees));
        Assert.Null(catalog.Resolve(internalEuler, host.types, host.serialization));

        var motion = new AnimationMotion
        {
            frameCount = 3,
            sampleRate = 10,
            loop = false,
            extensionTracks =
            [
                Track(position, 0f, 2f, transition),
                Track(rotation, 0f, 360f, transition),
                Track(scale, new Vector3(1, 1, 1), new Vector3(3f, 3f, 3f), null),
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
        using (session.EnterExecutionScope())
        {
            owner = SceneManager.LoadNewScene("Animation").CreateObject();
            owner.transform.localPosition = new Vector3(0f, 4f, 5f);
            owner.transform.localEulerAnglesXYZDegrees = new Vector3(15f, 0f, 30f);
            settings = owner.AddComponent<AnimatedSettings>();
            owner.AddComponent<PropertyAnimator>().controller = asset;
        }
        session.Tick(0.1f);
        Assert.Equal(new Vector3(1f, 4f, 5f), owner.transform.localPosition);
        Assert.Equal(new Vector3(15f, 180f, 30f), owner.transform.localEulerAnglesXYZDegrees);
        Assert.Equal(new Vector3(1, 1, 1), owner.transform.localScale);
        Assert.False(settings.flag);
        Assert.Equal(2, settings.mode);
        session.Tick(0.1f);
        Assert.Equal(new Vector3(2f, 4f, 5f), owner.transform.localPosition);
        Assert.Equal(new Vector3(15f, 360f, 30f), owner.transform.localEulerAnglesXYZDegrees);
        Assert.Equal(new Vector3(3f, 3f, 3f), owner.transform.localScale);
        Assert.True(settings.flag);
        Assert.Equal(8, settings.mode);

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
                    outgoingCurve = transitionID is null ? null : new AnimationBezierCurve()
                },
                new AnimationExtensionKey { frame = 2, value = binding.Capture(host.serialization, null, typeof(T), right) }
            ]
        };
    }

    [StableTypeID("336eefee-9c7e-4cbb-bcc1-fbd508d234dc")]
    private sealed class AnimatedSettings : GameComponent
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
