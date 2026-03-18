using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace unload {
    internal static class TimelineRenderer {
        private static readonly SolidColorBrush LoadBarBrush = new(
            (Color)ColorConverter.ConvertFromString("#99E8A317"));

        private static readonly SolidColorBrush LoadBarActiveBrush = new(
            (Color)ColorConverter.ConvertFromString("#99FF2020"));

        private static readonly int[] NiceNumbers =
            { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000 };

        private static bool TryGetTrackDimensions(TimelineContext ctx, out double contentWidth, out double trackLength) {
            contentWidth = ctx.GridTimeline.Width > 0 ? ctx.GridTimeline.Width : ctx.GridTimeline.ActualWidth;
            trackLength = contentWidth - 20;
            return contentWidth > 0 && trackLength > 0;
        }

        internal static void DrawFrameTicks(TimelineContext ctx) {
            if (ctx.IsDrawingFrameTicks) return;

            ctx.IsDrawingFrameTicks = true;

            try {
                ctx.CanvasFrameTicks.Children.Clear();

                int totalFrames = ctx.Project.totalFrames;

                if (totalFrames <= 0) return;

                if (!TryGetTrackDimensions(ctx, out _, out double trackLength)) return;

                double pixelsPerFrame = trackLength / Math.Max(totalFrames - 1, 1);

                int interval = 1;

                foreach (int mult in NiceNumbers) {
                    if (pixelsPerFrame * mult >= 4) { interval = mult; break; }
                }

                if (pixelsPerFrame * interval < 4) return;

                double scrollOffset = ctx.TimelineScrollViewer.HorizontalOffset;
                double viewportWidth = ctx.TimelineScrollViewer.ViewportWidth;
                double visibleLeft = scrollOffset - 1;
                double visibleRight = scrollOffset + viewportWidth + 1;

                double trackCenter = ctx.SliderTimeline.ActualHeight / 2;
                double tickHeight = 10;
                double tickTop = trackCenter - tickHeight / 2;
                double tickBottom = trackCenter + tickHeight / 2;

                var geometry = new StreamGeometry();
                using (var gc = geometry.Open()) {
                    for (int f = 0; f < totalFrames; f += interval) {
                        double x = 10 + (double)f / Math.Max(totalFrames - 1, 1) * trackLength;

                        if (x < visibleLeft) continue;

                        if (x > visibleRight) break;

                        gc.BeginFigure(new Point(x, tickTop), false, false);
                        gc.LineTo(new Point(x, tickBottom), true, false);
                    }
                }

                geometry.Freeze();

                var strokeBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255));
                strokeBrush.Freeze();
                var path = new Path {
                    Data = geometry,
                    Stroke = strokeBrush,
                    StrokeThickness = 1,
                    SnapsToDevicePixels = true
                };
                ctx.CanvasFrameTicks.Children.Add(path);

                var labelBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                labelBrush.Freeze();
                var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                double dpi = VisualTreeHelper.GetDpi(ctx.CanvasFrameTicks).PixelsPerDip;
                double minLabelSpacing = viewportWidth / 5;
                int labelInterval = 1;

                foreach (int mult in NiceNumbers) {
                    if (pixelsPerFrame * mult >= minLabelSpacing) { labelInterval = mult; break; }
                }

                labelInterval = Math.Max(labelInterval, interval);

                for (int f = 0; f < totalFrames; f += labelInterval) {
                    double x = 10 + (double)f / Math.Max(totalFrames - 1, 1) * trackLength;

                    if (x < visibleLeft) continue;

                    if (x > visibleRight) break;

                    var text = new FormattedText(f.ToString(), System.Globalization.CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight, typeface, 9, labelBrush, dpi);
                    var label = new TextBlock {
                        Text = f.ToString(),
                        FontSize = 9,
                        Foreground = labelBrush
                    };
                    Canvas.SetLeft(label, x - text.Width / 2);
                    Canvas.SetTop(label, tickBottom + 4);
                    ctx.CanvasFrameTicks.Children.Add(label);
                }
            }
            finally { ctx.IsDrawingFrameTicks = false; }
        }

        internal static void DrawStartEndMarkers(TimelineContext ctx, int usedStartFrame, int usedEndFrame) {
            ctx.CanvasStartEndMarkers.Children.Clear();

            int totalFrames = ctx.Project.totalFrames;

            if (totalFrames <= 0) return;

            if (!TryGetTrackDimensions(ctx, out double contentWidth, out double trackLength)) return;

            double fullHeight = ctx.GridTimeline.ActualHeight > 0 ? ctx.GridTimeline.ActualHeight : 65;
            var overlayBrush = new SolidColorBrush(Color.FromArgb(120, 0, 0, 0));
            overlayBrush.Freeze();

            if (usedStartFrame > 1) {
                double startX = 10 + (double)(usedStartFrame - 1) / Math.Max(totalFrames - 1, 1) * trackLength;
                if (startX > 0) {
                    var rect = new Rectangle { Width = startX, Height = fullHeight, Fill = overlayBrush };
                    Canvas.SetLeft(rect, 0);
                    Canvas.SetTop(rect, 0);
                    ctx.CanvasStartEndMarkers.Children.Add(rect);
                }
            }

            if (usedEndFrame < totalFrames) {
                double endX = 10 + (double)(usedEndFrame - 1) / Math.Max(totalFrames - 1, 1) * trackLength;

                if (endX < contentWidth) {
                    var rect = new Rectangle { Width = contentWidth - endX, Height = fullHeight, Fill = overlayBrush };
                    Canvas.SetLeft(rect, endX);
                    Canvas.SetTop(rect, 0);
                    ctx.CanvasStartEndMarkers.Children.Add(rect);
                }
            }
        }

        internal static void DrawDiffGraph(TimelineContext ctx, float[]? frameDifferences) {
            ctx.CanvasDiffGraph.Children.Clear();

            if (frameDifferences == null || frameDifferences.Length == 0 || ctx.Project.totalFrames <= 0)
                return;

            if (!TryGetTrackDimensions(ctx, out _, out double trackLength)) return;

            double graphHeight = ctx.CanvasDiffGraph.ActualHeight > 0 ? ctx.CanvasDiffGraph.ActualHeight : 25;
            int totalFrames = frameDifferences.Length;

            var gradient = new LinearGradientBrush {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(0, 0),
                EndPoint = new Point(trackLength, 0)
            };

            double sliderRange = ctx.SliderTimeline.Maximum - ctx.SliderTimeline.Minimum;
            int stopCount = Math.Clamp((int)trackLength, 2, totalFrames);

            for (int i = 0; i < stopCount; i++) {
                int f = (int)((double)i / (stopCount - 1) * (totalFrames - 1));
                double t = Math.Clamp((f + 1 - ctx.SliderTimeline.Minimum) / sliderRange, 0, 1);
                double val = Math.Clamp(frameDifferences[f], 0, 1);
                double v2 = val * val;
                double v4 = v2 * v2;
                double v8 = v4 * v4;
                double v16 = v8 * v8;
                double v32 = v16 * v16;
                byte alpha = (byte)(v32 * 255);

                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 255, 0, 0), t));
            }

            gradient.Freeze();

            var rect = new Rectangle {
                Width = trackLength,
                Height = graphHeight,
                Fill = gradient,
            };

            Canvas.SetLeft(rect, 10);
            Canvas.SetTop(rect, 0);

            ctx.CanvasDiffGraph.Children.Add(rect);
        }

        internal static void DrawLoadBars(TimelineContext ctx, int activeLoadIndex) {
            ctx.CanvasLoadBars.Children.Clear();

            if (ctx.Project.DetectedLoads.Count == 0 || ctx.Project.totalFrames <= 0) return;

            if (!TryGetTrackDimensions(ctx, out _, out double trackLength)) return;

            for (int i = 0; i < ctx.Project.DetectedLoads.Count; i++) {
                DetectedLoad load = ctx.Project.DetectedLoads[i];

                double left = 10 + (double)(load.StartFrame - ctx.SliderTimeline.Minimum) / (ctx.SliderTimeline.Maximum - ctx.SliderTimeline.Minimum) * trackLength;
                double right = 10 + (double)(load.EndFrame - ctx.SliderTimeline.Minimum) / (ctx.SliderTimeline.Maximum - ctx.SliderTimeline.Minimum) * trackLength;
                double width = Math.Max(right - left, 2);

                var bar = new Rectangle {
                    Width = width,
                    Height = 18,
                    Fill = i == activeLoadIndex ? LoadBarActiveBrush : LoadBarBrush
                };

                Canvas.SetLeft(bar, left);

                ctx.CanvasLoadBars.Children.Add(bar);

                var label = new TextBlock {
                    Text = string.IsNullOrWhiteSpace(load.Label) ? load.NumberPlaceholder : load.Label,
                    FontSize = 11,
                    Foreground = Brushes.White,
                    Height = 18,
                    TextAlignment = TextAlignment.Center,
                    TextTrimming = TextTrimming.None,
                    Padding = new Thickness(0, 1, 0, 0),
                    IsHitTestVisible = false,
                };

                label.Measure(new Size(double.PositiveInfinity, 18));

                double labelWidth = Math.Max(label.DesiredSize.Width, width);
                label.Width = labelWidth;

                Canvas.SetLeft(label, left + (width - labelWidth) / 2);

                ctx.CanvasLoadBars.Children.Add(label);
            }
        }

        internal static void UpdateFrameLabels(TimelineContext ctx) {
            int totalFrames = ctx.Project.totalFrames;

            if (totalFrames <= 0) return;

            if (!TryGetTrackDimensions(ctx, out _, out double trackLength)) return;

            double scrollOffset = ctx.TimelineScrollViewer.HorizontalOffset;
            double viewportWidth = ctx.TimelineScrollViewer.ViewportWidth;

            int leftFrame = (int)Math.Ceiling((scrollOffset - 10) / trackLength * (totalFrames - 1)) + 1;
            int rightFrame = (int)Math.Floor((scrollOffset + viewportWidth - 10) / trackLength * (totalFrames - 1)) + 1;

            ctx.TxtFrameLeft.Text = Math.Clamp(leftFrame, 1, totalFrames).ToString();
            ctx.TxtFrameRight.Text = Math.Clamp(rightFrame, 1, totalFrames).ToString();
        }

        internal static void ScrollTimelineToThumb(TimelineContext ctx) {
            if (ctx.ZoomScale <= 1.0) return;

            double fraction = (ctx.SliderTimeline.Value - ctx.SliderTimeline.Minimum) /
                              (ctx.SliderTimeline.Maximum - ctx.SliderTimeline.Minimum);
            double thumbX = fraction * ctx.GridTimeline.ActualWidth;
            double viewLeft = ctx.TimelineScrollViewer.HorizontalOffset;
            double viewRight = viewLeft + ctx.TimelineScrollViewer.ViewportWidth;

            if (thumbX >= viewLeft && thumbX <= viewRight) return;

            double target = thumbX < viewLeft ? thumbX : thumbX - ctx.TimelineScrollViewer.ViewportWidth;
            ctx.TimelineScrollViewer.ScrollToHorizontalOffset(Math.Clamp(target, 0, ctx.TimelineScrollViewer.ScrollableWidth));
        }

        internal static void ApplyZoom(TimelineContext ctx, double newScale, double? targetFraction = null, double? mouseXInViewport = null) {
            ctx.ZoomScale = Math.Clamp(newScale, 1.0, 20000.0);
            ctx.TxtZoomPercent.Text = $"{(int)Math.Round(ctx.ZoomScale * 100)}%";

            double baseWidth = ctx.TimelineScrollViewer.ActualWidth;

            if (baseWidth <= 0) return;

            double newWidth = baseWidth * ctx.ZoomScale;
            ctx.GridTimeline.Width = newWidth;
            ctx.GridTimeline.UpdateLayout();

            if (targetFraction.HasValue && mouseXInViewport.HasValue) {
                double newOffset = targetFraction.Value * newWidth - mouseXInViewport.Value;
                ctx.TimelineScrollViewer.ScrollToHorizontalOffset(newOffset);
                return;
            }

            double fraction = (ctx.SliderTimeline.Value - ctx.SliderTimeline.Minimum) /
                              (ctx.SliderTimeline.Maximum - ctx.SliderTimeline.Minimum);
            double thumbOffset = fraction * newWidth;
            double viewportHalf = ctx.TimelineScrollViewer.ViewportWidth / 2;
            ctx.TimelineScrollViewer.ScrollToHorizontalOffset(thumbOffset - viewportHalf);
        }

        internal static void RedrawTimeline(TimelineContext ctx, int activeLoadIndex, float[]? frameDifferences, int startFrame, int endFrame) {
            DrawLoadBars(ctx, activeLoadIndex);
            DrawFrameTicks(ctx);
            DrawStartEndMarkers(ctx, startFrame, endFrame);
            DrawDiffGraph(ctx, frameDifferences);
            UpdateFrameLabels(ctx);
        }

        internal static void SyncScrollBar(TimelineContext ctx) {
            ctx.TimelineScrollBar.Maximum = ctx.TimelineScrollViewer.ScrollableWidth;
            ctx.TimelineScrollBar.ViewportSize = ctx.TimelineScrollViewer.ViewportWidth;
            ctx.TimelineScrollBar.Value = ctx.TimelineScrollViewer.HorizontalOffset;
            ctx.TimelineScrollBar.Visibility = ctx.TimelineScrollViewer.ScrollableWidth > 0
                ? Visibility.Visible : Visibility.Hidden;
        }

        internal static async void RunFrameDiffAsync(
            string videoPath, double fps, int totalFrames,
            CancellationTokenSource cts,
            Action<float[], (byte r, byte g, byte b)[]> onSuccess) {
            try {
                var result = await Task.Run(() =>
                    FrameDifferenceAnalyzer.ComputeFrameDifferences(
                        videoPath, fps, totalFrames,
                        windowRadius: 10, subsampleStep: 8,
                        cts.Token), cts.Token);

                if (!cts.Token.IsCancellationRequested)
                    onSuccess(result.stillness, result.colors);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) {
                System.Diagnostics.Debug.WriteLine($"Frame diff computation failed: {ex.Message}");
            }
        }
    }
}
