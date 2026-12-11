using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Animation;
using Inno.Animation.Runtime;
using Inno.Core.Diagnostics;
using Inno.Core.Identity;
using Inno.Core.Mathematics;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Scene.Components;

namespace Inno.Runtime.Tests;

public sealed class TransformAnimationTests
{
    [Fact]
    public void DiscoveredProvidersAnimateOneAxisAndPreserveTheOtherAxes()
    {
        using var modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(TransformAnimator).Assembly) }
        );
        using var types = new TypeCatalog(modules, new ReflectionTypeCatalogSource());
        var diagnostics = new DiagnosticHub();
        using DiagnosticReporter reporter = diagnostics.CreateReporter(new DiagnosticSource("test.animation", "Animation"));
        using var bindings = new AnimationBindingRuntime(types, reporter);
        var owner = new IdentityAllocator();
        var transform = new Transform
        {
            localPosition = new Vector3(1f, 2f, 3f),
            localEulerAnglesXYZDegrees = new Vector3(15f, 20f, 30f),
            localScale = new Vector3(2f, 3f, 4f)
        };
        owner.Register(transform);
        try
        {
            var target = new AnimationTarget(transform.identity);
            var track = new AnimationTrack(
                TransformAnimationBindings.ROTATION_Y,
                AnimationInterpolation.Linear,
                [new AnimationKeyframe(0f, Scalar(0f)), new AnimationKeyframe(1f, Scalar(360f))]
            );
            bindings.Apply(
                [
                    new AnimationSample(target, new AnimationBindingID(TransformAnimationBindings.POSITION_Y), Scalar(5f)),
                    new AnimationSample(target, new AnimationBindingID(TransformAnimationBindings.SCALE_Z), Scalar(7f)),
                    new AnimationSample(target, new AnimationBindingID(track.bindingId), AnimationSampling.SampleTrack(track, 0.75f))
                ]
            );
            Assert.Equal(new Vector3(1f, 5f, 3f), transform.localPosition);
            Assert.Equal(new Vector3(2f, 3f, 7f), transform.localScale);
            Assert.Equal(new Vector3(15f, 270f, 30f), transform.localEulerAnglesXYZDegrees);
            Assert.Equal(Quaternion.FromEulerAnglesXYZDegrees(new Vector3(15f, 270f, 30f)), transform.localRotation);

            AnimationValue finalValue = AnimationSampling.SampleTrack(track, 1f);
            bindings.Apply([new AnimationSample(target, new AnimationBindingID(track.bindingId), finalValue)]);
            Assert.Equal(new Vector3(15f, 360f, 30f), transform.localEulerAnglesXYZDegrees);
        }
        finally
        {
            owner.Unregister(transform);
        }
    }

    private static AnimationValue Scalar(float value) => new(AnimationValueKind.Scalar, value);
}
