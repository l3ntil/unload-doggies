using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace unload {
    internal record TimelineContext(
        Canvas CanvasFrameTicks,
        Canvas CanvasStartEndMarkers,
        Canvas CanvasDiffGraph,
        Canvas CanvasLoadBars,
        ScrollViewer TimelineScrollViewer,
        ScrollBar TimelineScrollBar,
        Grid GridTimeline,
        Slider SliderTimeline,
        TextBlock TxtFrameLeft,
        TextBlock TxtFrameRight,
        TextBlock TxtZoomPercent,
        Project Project
    ) {
        internal bool IsDrawingFrameTicks;
        internal double ZoomScale = 1.0;
    }
}
