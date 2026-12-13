using System;
using Xunit;
using Inno.Core.Mathematics;
using Inno.Editor.Rendering;

namespace Inno.Editor.Features.Tests;

public sealed class EditorViewportNavigationTests
{
    private readonly RotationFactory m_rotations = new();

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
        state.ConfigureOrthographic(new Vector3(2f, 3f, 4f), new Quaternion(0, 0, 0, 1), 8f);

        Assert.Throws<ArgumentOutOfRangeException>(() => state.ConfigurePerspective(
            new Vector3(40f, 50f, 60f),
            m_rotations.FromEulerAnglesXYZDegrees(new Vector3(10f, 20f, 30f)),
            200f,
            0.1f,
            1000f
        ));

        Assert.Equal(EditorViewportProjection.Orthographic, state.projection);
        Assert.Equal(new Vector3(2f, 3f, 4f), state.position);
        Assert.Equal(new Quaternion(0, 0, 0, 1), state.rotation);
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
