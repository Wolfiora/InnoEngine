using System;
using Xunit;
using Inno.Core.Mathematics;
using Inno.Editor.Rendering;

namespace Inno.Editor.Features.Tests;

public sealed class EditorViewportNavigationTests
{
    [Fact]
    public void DetachedPickTestsTheSampledCameraAndHalfOpenBounds()
    {
        var region = new EditorViewportPickRegion(default, 1f, 2f, 3f, 4f)
        {
            sampleOrigin = new Vector2(4f, 1f),
            sampleHorizontal = new Vector2(0f, 4f),
            sampleVertical = new Vector2(-4f, 0f)
        };

        Assert.True(region.Contains(0.25f, 0.75f));
        Assert.False(region.Contains(0.5f, 0.25f));
        Assert.False(region.Contains(0.75f, 0.5f));
    }

    [Fact]
    public void ProfileRejectsDefaultModeMissingFromCapabilities()
    {
        Assert.Throws<ArgumentException>(() => new EditorViewportNavigationProfile(
            new EditorViewportNavigationProfileID("tests.navigation.invalid-default"),
            EditorViewportNavigationCapabilities.Pan,
            EditorViewportNavigationMode.Fly
        ));

        _ = new EditorViewportNavigationProfile(
            new EditorViewportNavigationProfileID("tests.navigation.pan-only"),
            EditorViewportNavigationCapabilities.Pan,
            EditorViewportNavigationMode.Planar
        );
    }

    [Fact]
    public void ConfigurePerspectiveIsAtomicWhenValidationFails()
    {
        var state = new EditorViewportNavigationState();
        state.ConfigureOrthographic(new Vector3(2f, 3f, 4f), Quaternion.identity, 8f);

        Assert.Throws<ArgumentOutOfRangeException>(() => state.ConfigurePerspective(
            new Vector3(40f, 50f, 60f),
            Quaternion.FromEulerAnglesXYZDegrees(new Vector3(10f, 20f, 30f)),
            200f,
            0.1f,
            1000f
        ));

        Assert.Equal(EditorViewportProjection.Orthographic, state.projection);
        Assert.Equal(new Vector3(2f, 3f, 4f), state.position);
        Assert.Equal(Quaternion.identity, state.rotation);
        Assert.Equal(8f, state.orthographicSize);
    }

    [Fact]
    public void StateRejectsUndefinedProjectionAndMode()
    {
        var state = new EditorViewportNavigationState();

        Assert.Throws<ArgumentOutOfRangeException>(() => state.projection = (EditorViewportProjection)100);
        Assert.Throws<ArgumentOutOfRangeException>(() => state.mode = (EditorViewportNavigationMode)100);
    }
}
