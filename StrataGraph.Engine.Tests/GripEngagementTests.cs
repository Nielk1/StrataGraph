using StrataGraph.Engine.Presentation;
using Xunit;

namespace StrataGraph.Engine.Tests;

/// <summary>
/// The grip-engagement policy: the resize handles only engage when the user can actually see what
/// they're resizing — either the zoom is high enough, or the grip's on-screen area is big enough.
/// </summary>
public class GripEngagementTests
{
    [Theory]
    [InlineData(1.0)]   // default zoom
    [InlineData(0.5)]   // exactly the floor: forced enabled
    [InlineData(0.75)]
    [InlineData(4.0)]   // max zoom
    public void ZoomLevelAllowsResize_AboveFloor(double scale)
        => Assert.True(GripEngagement.ZoomLevelAllowsResize(scale));

    [Theory]
    [InlineData(0.1)]    // min zoom
    [InlineData(0.25)]
    [InlineData(0.49)]
    public void ZoomLevelAllowsResize_BelowFloor(double scale)
        => Assert.False(GripEngagement.ZoomLevelAllowsResize(scale));

    [Theory]
    [InlineData(12.0)]  // exactly at the floor
    [InlineData(200.0)] // way above it
    public void GripScreenSizeBigEnough_AtOrAboveFloor(double sizePx)
        => Assert.True(GripEngagement.GripScreenSizeBigEnough(sizePx));

    [Theory]
    [InlineData(6.0)]
    [InlineData(1.0)]
    public void GripScreenSizeBigEnough_BelowFloor(double sizePx)
        => Assert.False(GripEngagement.GripScreenSizeBigEnough(sizePx));

    [Theory]
    [InlineData(0.1, 20.0)]   // zoomed out but the area is big on screen -> size check carries it
    [InlineData(0.6, 1.0)]    // zoomed in past the floor -> zoom check carries it, size irrelevant
    [InlineData(1.0, 0.0)]
    [InlineData(0.5, 12.0)]
    public void AllowsResize_CombinedRule(double scale, double sizePx)
        => Assert.True(GripEngagement.AllowsResize(scale, sizePx));

    [Fact]
    public void AllowsResize_DisengagedWhenBothChecksFail()
        => Assert.False(GripEngagement.AllowsResize(0.2, 8.0));

    [Fact]
    public void AllowsResize_DisengagedAtMinimumZoomForTinyNode()
        => Assert.False(GripEngagement.AllowsResize(0.1, 2.0));
}