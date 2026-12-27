namespace StrataGraph.Engine.Presentation;

/// <summary>
/// The pure policy deciding whether a node's resize grips (the right-edge width handle, the bottom
/// height handle, the input/output centre divider) should engage at the current view state.
/// Kept UI-free (no WPF) so it can be unit-tested headlessly.
/// </summary>
public static class GripEngagement
{
    // Two complementary guards (the user-facing rule is ZoomLevelAllowsResize || GripScreenSizeBigEnough):
    //   1. A zoom floor, so resizing is ALWAYS available at sane zoom levels — this future-proofs high
    //      DPI screens, where a fixed physical pixel budget would otherwise silently disable grips.
    //   2. A screen-space size floor, so resizing only engages when the target area is actually big
    //      enough to see and aim at — this covers zoomed-out views regardless of the zoom numbers.
    // Both measures are in the same unit (physical pixels), so mixing them is safe.
    private const double MinScaleForAlwaysOn = 0.5;  // at/above this zoom the grips always engage
    private const double MinGripScreenPx = 12.0;     // the grip area must occupy this many physical pixels

    /// <summary>True when resize grips engage at a given zoom level.</summary>
    public static bool ZoomLevelAllowsResize(double scale) => scale >= MinScaleForAlwaysOn;

    /// <summary>The grip's on-screen size in *physical* pixels: the canvas's visual scale already
    /// includes WPF's DPI scaling (a 12px logical grip measures ~12*scale physical pixels), so a
    /// fixed budget stays meaningful on high-DPI displays.</summary>
    public static double GripScreenPixels(double scale, double gripLogicalSize)
        => gripLogicalSize * scale;

    /// <summary>True when the area being resized is big enough on screen to be worth resizing.</summary>
    public static bool GripScreenSizeBigEnough(double gripScreenSizePx)
        => gripScreenSizePx >= MinGripScreenPx;

    /// <summary>The combined rule: ZoomLevelAllowsResize || GripScreenSizeBigEnough.</summary>
    public static bool AllowsResize(double scale, double gripScreenSizePx)
        => ZoomLevelAllowsResize(scale) || GripScreenSizeBigEnough(gripScreenSizePx);
}