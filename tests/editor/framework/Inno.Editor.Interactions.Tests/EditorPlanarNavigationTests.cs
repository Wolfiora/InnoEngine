using System;
using System.Numerics;
using Xunit;

namespace Inno.Editor.Interactions.Tests;

public sealed class EditorPlanarNavigationTests
{
    private readonly EditorPlanarNavigation m_editorPlanarNavigation = new();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PanOwnsPointerOutsideCanvasAndReleasesWithoutLocalReleaseEvent(bool primary)
    {
        var navigation = new EditorPlanarNavigation();
        Assert.True(navigation.Update(true, primary, !primary, primary, !primary, primary));
        Assert.True(navigation.Update(false, false, false, primary, !primary, false));
        Assert.False(navigation.Update(false, false, false, false, false, false));
    }

    [Fact]
    public void AltOrbitDoesNotStealPanAndCancelReleasesCapture()
    {
        var navigation = new EditorPlanarNavigation();
        Assert.False(navigation.Update(true, true, false, true, false, true, allowAltPrimary: false));
        Assert.True(navigation.Update(true, false, true, false, true, false));
        navigation.Cancel();
        Assert.False(navigation.isPanning);
    }

    [Fact]
    public void ZoomPreservesPointerAnchorAndIsIndependentOfDisplayDensity()
    {
        var origin = new Vector2(50, 30);
        var pivot = new Vector2(110, 150);
        float scale = m_editorPlanarNavigation.WheelFactor(3);
        Vector2 updated = m_editorPlanarNavigation.ZoomOrigin(origin, pivot, 1, scale);
        Assert.True(Vector2.Distance(pivot - origin, (pivot - updated) / scale) < 0.0001f);
        Vector2 highDpi = m_editorPlanarNavigation.ZoomOrigin(origin * 2, pivot * 2, 1, scale);
        Assert.True(Vector2.Distance(updated, highDpi / 2) < 0.0001f);
        Assert.InRange(scale * m_editorPlanarNavigation.WheelFactor(-3), 0.999999f, 1.000001f);
        Assert.Throws<ArgumentOutOfRangeException>(() => m_editorPlanarNavigation.WheelFactor(float.NaN));
    }
}
