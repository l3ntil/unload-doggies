using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using unload.Properties;
using Point = System.Windows.Point;

namespace unload {
    public partial class MainWindow : Window {
        private enum ProjectState {
            START,
            PICKED_LOADS,
            PREPARED_FRAMES,
            DETECTED_LOADS,
        }

        private readonly Project project;
        private ProjectState projectState;

        private readonly List<PickedLoadFrame> pickedLoadingFrames = new();
        private readonly List<int> sliderTicks = new();

        private readonly bool ready;

        private int selectedPickedLoad = -1;

        private bool shouldOpenStart;

        private bool drawingLoadCrop;
        private Point loadCropStartPoint;
        private Rect loadCropDrawing;

        internal int stepSize = 250;
        internal bool snapToDetectedLoads = true;
        internal bool scrollToCurrentLoad = true;
        private readonly int bridgeGapFrames = 0;
        internal bool autoSave = true;
        internal bool saveLoadDetectionSettings = false;
        private readonly HashSet<string> shownFrameWarnings = new();
        private int highlightedLoadIndex = -1;
        private TimelineContext timelineCtx = null!;

        private bool isPlaying;
        private MpvPlayerHost? mpvHost;
        private bool suppressSliderSync;
        private bool suppressCropSync;
        private bool lastPlaybackLoadState;

        private double gameFps;
        private int gameFrameStep = 1;

        private CancellationTokenSource? decodeCts;
        private VideoFrameReader? frameReader;

        internal float[]? frameDifferences;
        private (byte r, byte g, byte b)[]? frameColors;
        private CancellationTokenSource? diffComputeCts;

        public MainWindow(Project _project) {
            project = _project;

            InitializeComponent();
            Title += $" - {AppVersion.TitleVersion} - {project.videoName} ({project.projectFilePath})";

            timelineCtx = new TimelineContext(
                canvasFrameTicks, canvasStartEndMarkers, canvasDiffGraph, canvasLoadOverlay,
                timelineScrollViewer, timelineScrollBar, gridTimeline,
                sliderTimeline, txtFrameLeft, txtFrameRight, txtZoomPercent,
                project);

            stepSize = Settings.Default.FastForwardStepSize;
            snapToDetectedLoads = Settings.Default.SnapToDetectedLoads;
            scrollToCurrentLoad = Settings.Default.ScrollToCurrentLoad;
            autoSave = Settings.Default.AutoSave;
            saveLoadDetectionSettings = Settings.Default.SaveLoadDetectionSettings;

            if (saveLoadDetectionSettings) {
                bridgeGapFrames = Settings.Default.BridgeGapFrames;
            }

            txtBridgeGapFrames.Text = bridgeGapFrames.ToString();

            UpdateDetectedLoads();

            canvasLoadOverlay.SizeChanged += (s, e) => TimelineRenderer.DrawLoadBars(timelineCtx, highlightedLoadIndex);
            canvasFrameTicks.SizeChanged += (s, e) => { TimelineRenderer.DrawFrameTicks(timelineCtx); DrawStartEndMarkers(); };
            canvasDiffGraph.SizeChanged += (s, e) => TimelineRenderer.DrawDiffGraph(timelineCtx, frameDifferences);
            timelineScrollViewer.SizeChanged += (s, e) => UpdateZoom(timelineCtx.ZoomScale);
            Loaded += (s, e) => UpdateZoom(timelineCtx.ZoomScale);

            sliderTimeline.Maximum = project.totalFrames;
            txtEndFrame.Text = project.totalFrames.ToString();
            gameFps = project.fps;
            txtFPS.Text = gameFps.ToString();

            BindValidationMethods();
            SetProjectState(ProjectState.START);
            UpdateLoadPickerState();

            RestoreProjectState();

            if (Settings.Default.LeftPanelCollapsed) SetLeftPanelCollapsed(true);

            if (Settings.Default.RightPanelCollapsed) SetRightPanelCollapsed(true);

            ready = true;

            btnPlayPause.IsEnabled = project.videoPath != null;

            ContentRendered += OnContentRendered;

            SetVideoFrame(1);

            if (project.videoPath != null && frameDifferences == null)
                ComputeFrameDifferencesAsync();
        }

        private void OnContentRendered(object? sender, EventArgs e) {
            ContentRendered -= OnContentRendered;
            if (project.videoPath == null) return;
            EnsureMpvReady();
            mpvHost?.SeekAsync(0);
            mpvHost?.Pause();
        }

        public void UpdateDetectedLoads(DetectedLoad? scrollTo = null) {
            project.OrderLoads();
            lbxLoads.ItemsSource = new ObservableCollection<DetectedLoad>(project.DetectedLoads);

            sliderTicks.Clear();

            foreach (var load in project.DetectedLoads) {
                sliderTicks.Add(load.StartFrame);
                sliderTicks.Add(load.EndFrame);
            }

            SetTimelineTicks();

            TimelineRenderer.DrawLoadBars(timelineCtx, highlightedLoadIndex);

            if (projectState == ProjectState.DETECTED_LOADS) {
                SetFinalTimes();

                if (ready) AutoSaveProjectState();
            }

            if (scrollTo == null) return;

            int index = project.DetectedLoads.IndexOf(scrollTo);

            if (index < 0) return;

            lbxLoads.UpdateLayout();
            var container = lbxLoads.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            container?.BringIntoView();
        }

        private void ComputeFrameDifferencesAsync() {
            diffComputeCts = CtsHelper.ReplaceCts(diffComputeCts);

            TimelineRenderer.RunFrameDiffAsync(project.videoPath!, project.fps, project.totalFrames, diffComputeCts, (s, c) => {
                frameDifferences = s;
                frameColors = c;
                TimelineRenderer.DrawDiffGraph(timelineCtx, frameDifferences);
            });
        }

        private (int start, int end) GetStartEndFrames() => (
            int.TryParse(txtStartFrame.Text, out int v1) ? v1 : 1,
            int.TryParse(txtEndFrame.Text, out int v2) ? v2 : project.totalFrames);

        private void DrawStartEndMarkers() {
            var (sf, ef) = GetStartEndFrames();
            TimelineRenderer.DrawStartEndMarkers(timelineCtx, sf, ef);
        }

        private bool HighlightCurrentLoad(int frameIndex) {
            int currentLoadIndex = -1;

            for (int i = 0; i < project.DetectedLoads.Count; i++) {
                bool isCurrent = frameIndex >= project.DetectedLoads[i].StartFrame &&
                                 frameIndex <= project.DetectedLoads[i].EndFrame;

                if (isCurrent) currentLoadIndex = i;

                LoadHighlighter.HighlightItem(lbxLoads, i, isCurrent);
            }

            bool shouldScroll = currentLoadIndex >= 0 && currentLoadIndex != highlightedLoadIndex
                && scrollToCurrentLoad;
            highlightedLoadIndex = currentLoadIndex;

            TimelineRenderer.DrawLoadBars(timelineCtx, highlightedLoadIndex);

            if (!shouldScroll) return currentLoadIndex >= 0;

            var scrollContainer = lbxLoads.ItemContainerGenerator.ContainerFromIndex(currentLoadIndex) as FrameworkElement;
            scrollContainer?.BringIntoView();
            return true;
        }

        private async void SetVideoFrame(int frameIndex) {
            if (!ready) return;

            frameIndex = Math.Clamp(frameIndex, 1, project.totalFrames);
            txtVideoFrame.Text = frameIndex.ToString();

            bool isLoad = HighlightCurrentLoad(frameIndex);
            lblLoadOverlay.Visibility = isLoad ? Visibility.Visible : Visibility.Collapsed;

            double seconds = (frameIndex - 1) / (double)project.fps;
            txtCurrentTime.Text = $"{seconds:F2}s";

            TimelineRenderer.ScrollTimelineToThumb(timelineCtx);

            if (project.videoPath == null) return;

            frameReader ??= new VideoFrameReader(project.videoPath, project.fps, project.totalFrames);
            var reader = frameReader;

            var cached = reader.TryGetCachedRaw(frameIndex);

            if (cached != null) {
                var bmp = VideoFrameReader.RawToWriteableBitmap(cached.Value.raw, cached.Value.w, cached.Value.h, cached.Value.stride);
                imageVideo.Source = bmp;
                reader.NotifyPosition(frameIndex);
                return;
            }

            decodeCts = CtsHelper.ReplaceCts(decodeCts);
            var cts = decodeCts;
            int idx = frameIndex;

            try {
                var raw = await Task.Run(() => reader.DecodeFrameRaw(idx));

                if (cts.Token.IsCancellationRequested) return;

                var bmp = VideoFrameReader.RawToWriteableBitmap(raw.raw, raw.w, raw.h, raw.stride);
                imageVideo.Source = bmp;
                reader.NotifyPosition(idx);
            }
            catch {
            }
        }

        private int updatePickedLoadSerial;

        private async void UpdatePickedLoadPreview() {
            if (pickedLoadingFrames.Count < 1) { imageLoadFrame.Source = null; return; }

            int selectedFrame = pickedLoadingFrames[selectedPickedLoad].FrameIndex;
            int serial = ++updatePickedLoadSerial;
            Rectangle cropRect = GetSliderCropRect();

            try {
                Bitmap image = await Task.Run(() => {
                    Bitmap bmp = project.GetFrameAsBitmap(selectedFrame);
                    Bitmap cropped = ImageProcessor.CropImage(bmp, cropRect);
                    bmp.Dispose();
                    return cropped;
                });
                if (serial != updatePickedLoadSerial) { image.Dispose(); return; }

                imageLoadFrame.Source = ImageProcessor.BitmapToImageSource(image);
                image.Dispose();
            }
            catch (Exception ex) {
                if (serial != updatePickedLoadSerial) return;

                imageLoadFrame.Source = null;
                WarnFrameLoadIssue("load preview", selectedFrame, ex);
            }
        }

        private void ApplyDrawnCropping() {
            Mouse.OverrideCursor = null;
            drawingLoadCrop = false;
            rctLoadCrop.Visibility = Visibility.Collapsed;

            double top = rctLoadCrop.Margin.Top;
            double bottom = imageLoadFrame.ActualHeight - (top + rctLoadCrop.Height);
            double left = rctLoadCrop.Margin.Left;
            double right = imageLoadFrame.ActualWidth - (left + rctLoadCrop.Width);

            sliderCropTop.Value = top / imageLoadFrame.ActualHeight * 100;
            sliderCropBottom.Value = bottom / imageLoadFrame.ActualHeight * 100;
            sliderCropLeft.Value = left / imageLoadFrame.ActualWidth * 100;
            sliderCropRight.Value = right / imageLoadFrame.ActualWidth * 100;

            UpdatePickedLoadPreview();
        }

        private void SetFinalTimes() {
            txtLoadFrames.Text = project.GetDetectedLoadFrames().ToString();
            txtTimeOutput.Text = $"Time without loads:{Environment.NewLine}{project.GetLoadlessTime():hh\\:mm\\:ss\\.fff}{Environment.NewLine}";
            txtTimeOutput.Text += $"Time with loads:{Environment.NewLine}{project.GetTotalTime():hh\\:mm\\:ss\\.fff}{Environment.NewLine}";
            txtTimeOutput.Text += $"Time spent loading:{Environment.NewLine}{project.GetTimeSpentLoading():hh\\:mm\\:ss\\.fff}{Environment.NewLine}";
        }

        private void UpdateLoadPickerState() {
            btnNextLoadFrame.IsEnabled = selectedPickedLoad < pickedLoadingFrames.Count - 1;
            btnPreviousLoadFrame.IsEnabled = selectedPickedLoad > 0;

            if (project.HashedFrameSets == null) btnRemoveLoadFrame.IsEnabled = selectedPickedLoad >= 0;

            lblPickedLoadCount.Visibility = pickedLoadingFrames.Count > 1 ? Visibility.Visible : Visibility.Hidden;

            if (pickedLoadingFrames.Count > 1)
                lblPickedLoadCount.Content = $"{selectedPickedLoad + 1} / {pickedLoadingFrames.Count}";

            bool hasLoads = pickedLoadingFrames.Count > 0;

            if (hasLoads && projectState == ProjectState.START) SetProjectState(ProjectState.PICKED_LOADS);

            if (!hasLoads && projectState == ProjectState.PICKED_LOADS) SetProjectState(ProjectState.START);

            if (projectState == ProjectState.PREPARED_FRAMES || projectState == ProjectState.DETECTED_LOADS)
                btnDetectLoadFrames.IsEnabled = hasLoads;

            btnRemoveLoadFrame.IsEnabled = hasLoads;
        }

        private void UpdatePickedLoadCrop() {
            suppressCropSync = true;

            if (!TryGetSelectedPickedLoad(out var load)) {
                sliderCropTop.Value = 0;
                sliderCropBottom.Value = 0;
                sliderCropLeft.Value = 0;
                sliderCropRight.Value = 0;
                suppressCropSync = false;
                return;
            }

            sliderCropTop.Value = load.CropTop;
            sliderCropBottom.Value = load.CropBottom;
            sliderCropLeft.Value = load.CropLeft;
            sliderCropRight.Value = load.CropRight;
            suppressCropSync = false;
        }

        private void WriteSliderCropToPickedLoad() {
            if (!TryGetSelectedPickedLoad(out var load)) return;

            load.CropTop = sliderCropTop.Value;
            load.CropBottom = sliderCropBottom.Value;
            load.CropLeft = sliderCropLeft.Value;
            load.CropRight = sliderCropRight.Value;
        }

        private void UpdatePickedLoadMinMax() {
            if (!TryGetSelectedPickedLoad(out var load)) {
                txtPickedMinFrames.Text = "1";
                txtPickedMaxFrames.Text = "0";
                txtPickedMinFrames.IsEnabled = false;
                txtPickedMaxFrames.IsEnabled = false;
                return;
            }

            txtPickedMinFrames.Text = load.MinFrames.ToString();
            txtPickedMaxFrames.Text = load.MaxFrames.ToString();
            txtPickedMinFrames.IsEnabled = true;
            txtPickedMaxFrames.IsEnabled = true;
        }

        private void UpdatePickedLoadSimilarity() {
            if (!TryGetSelectedPickedLoad(out var load)) {
                txtPickedSimilarity.Text = "0";
                txtPickedSimilarity.IsEnabled = false;
                return;
            }

            txtPickedSimilarity.Text = load.MinSimilarity.ToString();
            txtPickedSimilarity.IsEnabled = true;
        }

        private bool TryGetSelectedPickedLoad(out PickedLoadFrame load) {
            load = default!;
            if (selectedPickedLoad < 0 || selectedPickedLoad >= pickedLoadingFrames.Count) return false;
            load = pickedLoadingFrames[selectedPickedLoad];
            return true;
        }

        private string GetPickedLoadPlaceholder() => $"#{selectedPickedLoad + 1}";

        private void UpdatePickedLoadLabel() {
            if (!TryGetSelectedPickedLoad(out var pickedLoad)) {
                txtPickedLabel.Text = "";
                txtPickedLabel.IsEnabled = false;
                txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource("primaryLight");
                return;
            }

            var label = pickedLoad.Label;
            bool hasLabel = !string.IsNullOrEmpty(label);
            txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource(hasLabel ? "primaryLight" : "secondaryLight");
            txtPickedLabel.Text = hasLabel ? label : GetPickedLoadPlaceholder();
            txtPickedLabel.IsEnabled = true;
        }

        private Rectangle GetSliderCropRect() =>
            PickedLoadFrame.MakeCropRect(sliderCropTop.Value, sliderCropBottom.Value, sliderCropLeft.Value, sliderCropRight.Value);

        private void SetTimelineTicks() {
            sliderTimeline.Ticks.Clear();

            if (!snapToDetectedLoads) return;

            foreach (int tick in sliderTicks)
                sliderTimeline.Ticks.Add(tick);
        }

        private void sliderTimeline_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
            bool wasPlaying = isPlaying;

            if (isPlaying) PausePlayback();

            DependencyObject? hit = e.OriginalSource as DependencyObject;

            while (hit != null) {
                if (hit is Thumb) {
                    if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) {
                        sliderTimeline.Ticks.Clear();
                    }

                    return;
                }

                hit = VisualTreeHelper.GetParent(hit);
            }

            double clickX = e.GetPosition(sliderTimeline).X;
            double sliderWidth = sliderTimeline.ActualWidth;

            if (sliderWidth <= 0) return;

            double margin = 10;
            double trackFraction = Math.Clamp((clickX - margin) / (sliderWidth - 2 * margin), 0, 1);
            double clickedFrame = sliderTimeline.Minimum + trackFraction * (sliderTimeline.Maximum - sliderTimeline.Minimum);

            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) {
                sliderTimeline.Ticks.Clear();
                NavigateToFrame((int)Math.Round(clickedFrame));
                if (wasPlaying) StartPlayback();
                e.Handled = true;
                return;
            }

            if (snapToDetectedLoads && sliderTicks.Count > 0) {
                int snappedFrame = sliderTicks.MinBy(t => Math.Abs(clickedFrame - t));
                NavigateToFrame(snappedFrame);
            } else {
                NavigateToFrame((int)Math.Round(clickedFrame));
            }

            if (wasPlaying) StartPlayback();

            e.Handled = true;
        }

        private void sliderTimeline_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => SetTimelineTicks();

        private void WarnFrameLoadIssue(string context, int frameIndex, Exception ex) {
            if (shownFrameWarnings.Add($"{context}:{frameIndex}"))
                Graceful.ShowWarning($"Failed to load frame {frameIndex} for {context}.", "Warning", ex);
        }

        private bool TryGetFrameTextValue(TextBox textBox, string fieldName, out int value, bool showMessage = true)
            => Graceful.TryGetInt(textBox, fieldName, out value, 1, project.totalFrames, showMessage);

        private int GetStepSizeFrames() {
            double frames = project.fps / (1000d / stepSize);
            return Math.Max(1, (int)Math.Round(frames));
        }

        private void UpdateZoom(double newScale, double? targetFraction = null, double? mouseXInViewport = null) {
            TimelineRenderer.ApplyZoom(timelineCtx, newScale, targetFraction, mouseXInViewport);
            var (sf, ef) = GetStartEndFrames();
            TimelineRenderer.RedrawTimeline(timelineCtx, highlightedLoadIndex, frameDifferences, sf, ef);
        }

        private void timelineScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) {
            var (sf, ef) = GetStartEndFrames();
            TimelineRenderer.RedrawTimeline(timelineCtx, highlightedLoadIndex, frameDifferences, sf, ef);
            TimelineRenderer.SyncScrollBar(timelineCtx);
        }

        private void timelineScrollBar_Scroll(object sender, System.Windows.Controls.Primitives.ScrollEventArgs e) =>
            timelineScrollViewer.ScrollToHorizontalOffset(e.NewValue);

        private void timelineScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e) {
            double mouseXInViewport = e.GetPosition(timelineScrollViewer).X;
            double mouseXInContent = timelineScrollViewer.HorizontalOffset + mouseXInViewport;
            double contentWidth = gridTimeline.Width > 0 ? gridTimeline.Width : gridTimeline.ActualWidth;
            double fraction = contentWidth > 0 ? Math.Clamp(mouseXInContent / contentWidth, 0, 1) : 0.5;

            double newScale = e.Delta > 0 ? timelineCtx.ZoomScale * 1.1 : timelineCtx.ZoomScale / 1.1;
            UpdateZoom(newScale, fraction, mouseXInViewport);
            e.Handled = true;
        }

        private bool HasCropping() => sliderCropTop.Value > 0 || sliderCropBottom.Value > 0 ||
                sliderCropLeft.Value > 0 || sliderCropRight.Value > 0;

        private void AutoSaveProjectState() { if (autoSave) SaveProjectState(); }

        private void SaveProjectStateAndNotify() {
            SaveProjectState();
            MessageBox.Show("Project saved.", "Info", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void SaveProjectState() {
            try {
                var pickedFrameSettings = new List<PickedLoadFrameData>();
                var pickedFrameIndices = new List<int>();

                foreach (var plf in pickedLoadingFrames) {
                    pickedFrameIndices.Add(plf.FrameIndex);
                    pickedFrameSettings.Add(new PickedLoadFrameData {
                        FrameIndex = plf.FrameIndex,
                        MinFrames = plf.MinFrames,
                        MaxFrames = plf.MaxFrames,
                        Label = plf.Label,
                        CropTop = plf.CropTop,
                        CropBottom = plf.CropBottom,
                        CropLeft = plf.CropLeft,
                        CropRight = plf.CropRight,
                        MinSimilarity = plf.MinSimilarity,
                    });
                }

                var state = new SavedProjectState {
                    PickedLoadFrames = pickedFrameIndices,
                    PickedLoadFrameSettings = pickedFrameSettings,
                    CropTop = sliderCropTop.Value,
                    CropBottom = sliderCropBottom.Value,
                    CropLeft = sliderCropLeft.Value,
                    CropRight = sliderCropRight.Value,
                    StartFrame = int.TryParse(txtStartFrame.Text, out int sf) ? sf : 1,
                    EndFrame = int.TryParse(txtEndFrame.Text, out int ef) ? ef : project.totalFrames,
                    ProjectStateName = projectState.ToString(),
                    BridgeGapFrames = int.TryParse(txtBridgeGapFrames.Text, out int bgf) ? bgf : 0,
                };

                if (project.HashedFrameSets != null && project.HashedFrameSets.Count > 0) {
                    state.HashedFrameSets = new Dictionary<string, Dictionary<int, string>>();

                    foreach (var setKvp in project.HashedFrameSets) {
                        string key = Project.RectToCropKey(setKvp.Key);
                        var dict = new Dictionary<int, string>();

                        foreach (var kvp in setKvp.Value) {
                            dict[kvp.Key] = Project.DigestToBase64(kvp.Value);
                        }

                        state.HashedFrameSets[key] = dict;
                    }
                }

                if (project.DetectedLoads != null && project.DetectedLoads.Count > 0) {
                    state.DetectedLoads = new List<DetectedLoadData>();

                    foreach (var load in project.DetectedLoads) {
                        state.DetectedLoads.Add(new DetectedLoadData {
                            Number = load.Number,
                            StartFrame = load.StartFrame,
                            EndFrame = load.EndFrame,
                            MatchedReferences = load.MatchedReferences,
                            Label = load.Label,
                        });
                    }
                }

                if (frameDifferences != null && frameDifferences.Length > 0) {
                    state.FrameStillness = frameDifferences;

                    if (frameColors != null) {
                        byte[] flat = new byte[frameColors.Length * 3];

                        for (int i = 0; i < frameColors.Length; i++) {
                            flat[i * 3] = frameColors[i].r;
                            flat[i * 3 + 1] = frameColors[i].g;
                            flat[i * 3 + 2] = frameColors[i].b;
                        }

                        state.FrameColors = flat;
                    }
                }

                project.SaveState(state);
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to save project state.", "Warning", ex);
            }
        }

        private void RestoreProjectState() {
            SavedProjectState? state = project.LoadState();
            if (state == null) return;

            if (state.PickedLoadFrameSettings != null) {
                foreach (var plf in state.PickedLoadFrameSettings) {
                    pickedLoadingFrames.Add(new PickedLoadFrame(plf.FrameIndex, plf.MinFrames, plf.MaxFrames,
                        plf.Label ?? "", plf.CropTop, plf.CropBottom, plf.CropLeft, plf.CropRight) { MinSimilarity = plf.MinSimilarity });
                }
            } else if (state.PickedLoadFrames != null) {
                foreach (int frame in state.PickedLoadFrames)
                    pickedLoadingFrames.Add(new PickedLoadFrame(frame) {
                        CropTop = state.CropTop,
                        CropBottom = state.CropBottom,
                        CropLeft = state.CropLeft,
                        CropRight = state.CropRight,
                    });
            }

            if (pickedLoadingFrames.Count > 0) {
                selectedPickedLoad = 0;
                UpdatePickedLoadCrop();
            }

            if (state.StartFrame > 0) txtStartFrame.Text = state.StartFrame.ToString();

            if (state.EndFrame > 0) txtEndFrame.Text = state.EndFrame.ToString();

            DrawStartEndMarkers();

            txtBridgeGapFrames.Text = state.BridgeGapFrames.ToString();

            if (state.HashedFrameSets != null && state.HashedFrameSets.Count > 0) {
                project.RestoreState(state.HashedFrameSets, state.DetectedLoads,
                    state.StartFrame, state.EndFrame);
            }

            if (state.DetectedLoads != null && state.DetectedLoads.Count > 0 && project.DetectedLoads.Count == 0) {
                foreach (var d in state.DetectedLoads) {
                    project.DetectedLoads.Add(new DetectedLoad(d.Number, d.StartFrame, d.EndFrame, d.MatchedReferences ?? ""));
                }
            }

            if (!string.IsNullOrEmpty(state.ProjectStateName) &&
                System.Enum.TryParse<ProjectState>(state.ProjectStateName, out var restoredState)) {
                SetProjectState(restoredState);
            }

            if (state.FrameStillness != null && state.FrameStillness.Length > 0) {
                frameDifferences = state.FrameStillness;

                if (state.FrameColors != null && state.FrameColors.Length >= state.FrameStillness.Length * 3) {
                    frameColors = new (byte r, byte g, byte b)[state.FrameStillness.Length];

                    for (int i = 0; i < frameColors.Length; i++) {
                        frameColors[i] = (state.FrameColors[i * 3], state.FrameColors[i * 3 + 1], state.FrameColors[i * 3 + 2]);
                    }
                }

                TimelineRenderer.DrawDiffGraph(timelineCtx, frameDifferences);
            }

            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
            UpdatePickedLoadSimilarity();
            UpdatePickedLoadLabel();
            UpdateDetectedLoads();
        }

        private void BindValidationMethods() {
            txtVideoFrame.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartFrame.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndFrame.PreviewTextInput += TextBoxValidator.ForceInteger;

            txtPickedMinFrames.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtPickedMaxFrames.PreviewTextInput += TextBoxValidator.ForceInteger;

            txtBridgeGapFrames.PreviewTextInput += TextBoxValidator.ForceInteger;

            txtFPS.PreviewTextInput += TextBoxValidator.ForceDouble;
            txtPickedSimilarity.PreviewTextInput += TextBoxValidator.ForceDouble;
        }

        private void SetProjectState(ProjectState state) {
            projectState = state;
            UpdateUIFromState();
        }

        private void UpdateUIFromState() {
            switch (projectState) {
                case ProjectState.START:
                    groupLoadDetection.IsEnabled = false;
                    groupDetectedLoads.IsEnabled = false;

                    btnDetectLoadFrames.IsEnabled = false;
                    btnPrepareFrames.IsEnabled = false;
                    btnResetFrames.IsEnabled = false;
                    btnCheckSimilarity.IsEnabled = false;
                    btnExportTimes.IsEnabled = false;

                    txtTimeOutput.IsEnabled = false;

                    sliderCropTop.IsEnabled = false;
                    sliderCropBottom.IsEnabled = false;
                    sliderCropLeft.IsEnabled = false;
                    sliderCropRight.IsEnabled = false;
                    btnResetCrop.IsEnabled = false;
                    txtPickedMinFrames.IsEnabled = false;
                    txtPickedMaxFrames.IsEnabled = false;
                    txtPickedSimilarity.IsEnabled = false;
                    txtPickedLabel.IsEnabled = false;
                    txtTimeOutput.Text = "";
                    break;

                case ProjectState.PICKED_LOADS:
                    groupLoadDetection.IsEnabled = true;
                    groupDetectedLoads.IsEnabled = false;

                    btnDetectLoadFrames.IsEnabled = false;
                    btnPrepareFrames.IsEnabled = true;
                    btnResetFrames.IsEnabled = false;
                    btnCheckSimilarity.IsEnabled = true;
                    btnSetStart.IsEnabled = true;
                    btnSetEnd.IsEnabled = true;
                    btnExportTimes.IsEnabled = false;

                    txtStartFrame.IsEnabled = true;
                    txtEndFrame.IsEnabled = true;
                    txtTimeOutput.IsEnabled = false;

                    txtBridgeGapFrames.IsEnabled = false;

                    sliderCropTop.IsEnabled = true;
                    sliderCropBottom.IsEnabled = true;
                    sliderCropLeft.IsEnabled = true;
                    sliderCropRight.IsEnabled = true;
                    btnResetCrop.IsEnabled = true;
                    txtTimeOutput.Text = "";
                    break;

                case ProjectState.PREPARED_FRAMES:
                    groupLoadDetection.IsEnabled = true;
                    groupDetectedLoads.IsEnabled = false;

                    btnPrepareFrames.IsEnabled = false;
                    btnResetFrames.IsEnabled = true;
                    btnDetectLoadFrames.IsEnabled = true;
                    btnSetStart.IsEnabled = false;
                    btnSetEnd.IsEnabled = false;
                    btnExportTimes.IsEnabled = false;

                    txtStartFrame.IsEnabled = false;
                    txtEndFrame.IsEnabled = false;
                    txtTimeOutput.IsEnabled = false;

                    txtBridgeGapFrames.IsEnabled = true;

                    sliderCropTop.IsEnabled = true;
                    sliderCropBottom.IsEnabled = true;
                    sliderCropLeft.IsEnabled = true;
                    sliderCropRight.IsEnabled = true;
                    btnResetCrop.IsEnabled = true;
                    txtTimeOutput.Text = "";
                    break;

                case ProjectState.DETECTED_LOADS:
                    groupLoadDetection.IsEnabled = true;
                    groupDetectedLoads.IsEnabled = true;

                    btnPrepareFrames.IsEnabled = false;
                    btnResetFrames.IsEnabled = true;
                    btnDetectLoadFrames.IsEnabled = true;
                    btnSetStart.IsEnabled = false;
                    btnSetEnd.IsEnabled = false;
                    btnExportTimes.IsEnabled = true;

                    txtTimeOutput.IsEnabled = true;

                    txtBridgeGapFrames.IsEnabled = true;

                    sliderCropTop.IsEnabled = true;
                    sliderCropBottom.IsEnabled = true;
                    sliderCropLeft.IsEnabled = true;
                    sliderCropRight.IsEnabled = true;
                    btnResetCrop.IsEnabled = true;
                    break;
            }
        }

        private void EnsureMpvReady() {
            if (mpvHost != null || project.videoPath == null) return;

            mpvHost = new MpvPlayerHost();
            borderMpvHost.Child = mpvHost;
            mpvHost.Load(project.videoPath);
        }

        private void StartPlayback() {
            if (isPlaying || project.videoPath == null) return;

            EnsureMpvReady();

            if (mpvHost == null) return;

            double seconds = ((int)sliderTimeline.Value - 1) / (double)project.fps;
            mpvHost.SeekAsync(seconds);

            borderMpvHost.Visibility = Visibility.Visible;

            lblLoadOverlay.Visibility = Visibility.Collapsed;
            mpvHost.Resume();
            isPlaying = true;
            btnPlayPause.Content = "⏸";
            btnPlayPause.Background = (SolidColorBrush)FindResource("highlight");

            CompositionTarget.Rendering += OnPlaybackSync;
        }

        private void PausePlayback() {
            if (!isPlaying) return;

            CompositionTarget.Rendering -= OnPlaybackSync;
            mpvHost?.HideOsdText();
            lastPlaybackLoadState = false;
            mpvHost?.Pause();
            isPlaying = false;
            btnPlayPause.Content = "⏯";
            btnPlayPause.Background = (SolidColorBrush)FindResource("primaryDark");

            int frame = 1 + (int)(mpvHost!.Position.TotalSeconds * project.fps);
            frame = Math.Clamp(frame, 1, project.totalFrames);
            suppressSliderSync = true;
            sliderTimeline.Value = frame;
            suppressSliderSync = false;
            SetVideoFrame(frame);
            borderMpvHost.Visibility = Visibility.Collapsed;
        }

        private void OnPlaybackSync(object? sender, EventArgs e) {
            if (!isPlaying || mpvHost == null) return;

            int frame = 1 + (int)(mpvHost.Position.TotalSeconds * project.fps);
            frame = Math.Clamp(frame, 1, project.totalFrames);

            suppressSliderSync = true;
            sliderTimeline.Value = frame;
            suppressSliderSync = false;
            txtVideoFrame.Text = frame.ToString();
            double seconds = (frame - 1) / (double)project.fps;
            txtCurrentTime.Text = $"{seconds:F2}s";
            bool isLoad = HighlightCurrentLoad(frame);

            if (isLoad != lastPlaybackLoadState) {
                if (isLoad) mpvHost.ShowOsdText("LOADING"); else mpvHost.HideOsdText();
                lastPlaybackLoadState = isLoad;
            }

            TimelineRenderer.ScrollTimelineToThumb(timelineCtx);
        }

        private void btnPlayPause_Click(object sender, RoutedEventArgs e) {
            if (isPlaying) PausePlayback();
            else StartPlayback();
        }

        private void borderVideoContainer_SizeChanged(object sender, SizeChangedEventArgs e) {
            if (project.frameWidth <= 0 || project.frameHeight <= 0) return;

            double availW = e.NewSize.Width, availH = e.NewSize.Height;

            if (availW <= 0 || availH <= 0) return;

            double frameAR = (double)project.frameWidth / project.frameHeight;
            bool wide = availW / availH > frameAR;
            gridVideoContent.Width = wide ? availH * frameAR : availW;
            gridVideoContent.Height = wide ? availH : availW / frameAR;
            lblLoadOverlay.FontSize = Math.Max(6, gridVideoContent.Height / project.frameHeight * 36);
        }


        private void sliderTimeline_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (suppressSliderSync) return;

            if (isPlaying) PausePlayback();

            SetVideoFrame((int)sliderTimeline.Value);
        }

        private void txtVideoFrame_Submit(object sender, RoutedEventArgs e) {
            if (isPlaying) PausePlayback();

            if (!int.TryParse(txtVideoFrame.Text, out int frameIndex)) return;

            NavigateToFrame(frameIndex);
        }

        private void txtVideoFrame_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Return) return;

            txtVideoFrame_Submit(sender, e);
            e.Handled = true;
        }

        private void txtFPS_LostFocus(object sender, RoutedEventArgs e) => ApplyGameFps();

        private void txtFPS_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Return) return;

            ApplyGameFps();
            e.Handled = true;
        }

        private void ApplyGameFps() {
            if (!double.TryParse(txtFPS.Text, out double newFps) || newFps <= 0) {
                txtFPS.Text = gameFps.ToString();
                return;
            }

            gameFps = newFps;
            gameFrameStep = Math.Max(1, (int)Math.Round(project.fps / gameFps));
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) {
                SaveProjectStateAndNotify();
                e.Handled = true;
                return;
            }

            if (Keyboard.FocusedElement is TextBox) return;

            if (e.Key == Key.Space) {
                if (btnPlayPause.IsEnabled) {
                    if (isPlaying) PausePlayback(); else StartPlayback();
                }

                e.Handled = true;
            } else if (e.Key == Key.Left) {
                StepFrame(-gameFrameStep);
                e.Handled = true;
            } else if (e.Key == Key.Right) {
                StepFrame(gameFrameStep);
                e.Handled = true;
            } else if (e.Key == Key.OemOpenBrackets) {
                SetLeftPanelCollapsed(gridLeft.Visibility == Visibility.Visible);
                e.Handled = true;
            } else if (e.Key == Key.OemCloseBrackets) {
                SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);
                e.Handled = true;
            } else if (e.Key == Key.OemPlus || e.Key == Key.Add) {
                UpdateZoom(timelineCtx.ZoomScale * 1.25);
                e.Handled = true;
            } else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) {
                UpdateZoom(timelineCtx.ZoomScale / 1.25);
                e.Handled = true;
            }
        }

        private void btnToggleLeft_Click(object sender, RoutedEventArgs e) =>
            SetLeftPanelCollapsed(gridLeft.Visibility == Visibility.Visible);

        private void btnToggleRight_Click(object sender, RoutedEventArgs e) =>
            SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);

        private void SetLeftPanelCollapsed(bool collapsed) {
            if (collapsed) {
                gridLeft.Visibility = Visibility.Collapsed;
                colLeft.Width = GridLength.Auto;
                colLeft.MinWidth = 0;
                splitterLeft.Visibility = Visibility.Collapsed;
                colLeftSplitter.Width = new GridLength(0);
                btnToggleLeft.Content = "►";
                Grid.SetColumn(btnToggleLeft, 2);
                btnToggleLeft.HorizontalAlignment = HorizontalAlignment.Left;
                txtVideoHeader.Margin = new Thickness(14, 0, 0, 0);
                return;
            }

            gridLeft.Visibility = Visibility.Visible;
            colLeft.MinWidth = 200;
            colLeft.Width = new GridLength(300);
            splitterLeft.Visibility = Visibility.Visible;
            colLeftSplitter.Width = GridLength.Auto;
            btnToggleLeft.Content = "◄";
            Grid.SetColumn(btnToggleLeft, 0);
            btnToggleLeft.HorizontalAlignment = HorizontalAlignment.Right;
            txtVideoHeader.Margin = new Thickness(0);
        }

        private void SetRightPanelCollapsed(bool collapsed) {
            if (collapsed) {
                gridRight.Visibility = Visibility.Collapsed;
                colRight.Width = GridLength.Auto;
                colRight.MinWidth = 0;
                splitterRight.Visibility = Visibility.Collapsed;
                colRightSplitter.Width = new GridLength(0);
                btnToggleRight.Content = "◄";
                Grid.SetColumn(btnToggleRight, 2);
                btnToggleRight.HorizontalAlignment = HorizontalAlignment.Right;
                txtDetectedLoadsHeader.Margin = new Thickness(0);
                return;
            }

            gridRight.Visibility = Visibility.Visible;
            colRight.MinWidth = 200;
            colRight.Width = new GridLength(350);
            splitterRight.Visibility = Visibility.Visible;
            colRightSplitter.Width = GridLength.Auto;
            btnToggleRight.Content = "►";
            Grid.SetColumn(btnToggleRight, 4);
            btnToggleRight.HorizontalAlignment = HorizontalAlignment.Left;
            txtDetectedLoadsHeader.Margin = new Thickness(14, 0, 0, 0);
        }

        private void NavigateToFrame(int frameIndex) {
            frameIndex = Math.Clamp(frameIndex, 1, project.totalFrames);

            suppressSliderSync = true;
            sliderTimeline.Value = frameIndex;
            suppressSliderSync = false;
            SetVideoFrame(frameIndex);
        }

        private void StepFrame(int delta) {
            if (isPlaying) PausePlayback();
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
            NavigateToFrame(currentFrame + delta);
        }

        private void btnBack_Click(object sender, RoutedEventArgs e) => StepFrame(-gameFrameStep);

        private void btnBackFar_Click(object sender, RoutedEventArgs e) => StepFrame(-GetStepSizeFrames());

        private void btnForwardFar_Click(object sender, RoutedEventArgs e) => StepFrame(gameFrameStep);

        private void btnForward_Click(object sender, RoutedEventArgs e) => StepFrame(GetStepSizeFrames());

        private void btnSetStart_Click(object sender, RoutedEventArgs e) {
            int frame = (int)sliderTimeline.Value;

            if (TryGetFrameTextValue(txtEndFrame, "end frame", out int ef))
                frame = Math.Min(frame, ef);

            txtStartFrame.Text = frame.ToString();
            DrawStartEndMarkers();
        }

        private void btnSetEnd_Click(object sender, RoutedEventArgs e) {
            int frame = (int)sliderTimeline.Value;

            if (TryGetFrameTextValue(txtStartFrame, "start frame", out int sf))
                frame = Math.Max(frame, sf);

            txtEndFrame.Text = frame.ToString();
            DrawStartEndMarkers();
        }

        private void btnExportFrame_Click(object sender, RoutedEventArgs e) {
            int frameIndex = (int)sliderTimeline.Value;

            SaveFileDialog dialog = new() {
                Filter = "PNG Image|*.png",
                FileName = $"{project.videoName}_frame{frameIndex}.png",
            };

            if (dialog.ShowDialog() != true) return;

            try {
                using Bitmap bmp = project.GetFrameAsBitmap(frameIndex);
                bmp.Save(dialog.FileName, System.Drawing.Imaging.ImageFormat.Png);
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to export frame.", "Error", ex);
            }
        }

        private void RefreshPickedLoadUI() {
            UpdatePickedLoadCrop();
            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
            UpdatePickedLoadSimilarity();
            UpdatePickedLoadLabel();
        }

        private void btnPreviousLoadFrame_Click(object sender, RoutedEventArgs e) {
            selectedPickedLoad--;
            RefreshPickedLoadUI();
        }

        private void btnNextLoadFrame_Click(object sender, RoutedEventArgs e) {
            selectedPickedLoad++;
            RefreshPickedLoadUI();
        }

        private void btnAddLoadFrame_Click(object sender, RoutedEventArgs e) {
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int frameIndex)) return;

            var newLoad = new PickedLoadFrame(frameIndex) {
                CropTop = sliderCropTop.Value,
                CropBottom = sliderCropBottom.Value,
                CropLeft = sliderCropLeft.Value,
                CropRight = sliderCropRight.Value,
            };
            pickedLoadingFrames.Add(newLoad);
            selectedPickedLoad++;

            RefreshPickedLoadUI();
            AutoSaveProjectState();
        }

        private void btnRemoveLoadFrame_Click(object sender, RoutedEventArgs e) {
            pickedLoadingFrames.RemoveAt(selectedPickedLoad);
            selectedPickedLoad = Math.Clamp(selectedPickedLoad, -1, pickedLoadingFrames.Count - 1);
            RefreshPickedLoadUI();
            AutoSaveProjectState();
        }

        private void slidersCropping_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (!suppressCropSync) WriteSliderCropToPickedLoad();

            UpdatePickedLoadPreview();
        }

        private void imageLoadFrame_MouseDown(object sender, MouseButtonEventArgs e) {
            if (HasCropping()) return;

            drawingLoadCrop = true;
            loadCropStartPoint = e.GetPosition(imageLoadFrame);

            loadCropDrawing = new Rect(loadCropStartPoint, loadCropStartPoint);
            rctLoadCrop.Margin = new Thickness(loadCropDrawing.Left, loadCropDrawing.Top, 0, 0);
            rctLoadCrop.Width = 10;
            rctLoadCrop.Height = 10;
        }

        private void imageLoadFrame_MouseMove(object sender, MouseEventArgs e) {
            if (!drawingLoadCrop) return;

            rctLoadCrop.Visibility = Visibility.Visible;
            Point point = e.GetPosition(imageLoadFrame);

            loadCropDrawing = new Rect(loadCropStartPoint, point);
            rctLoadCrop.Margin = new Thickness(loadCropDrawing.Left, loadCropDrawing.Top, 0, 0);
            rctLoadCrop.Width = loadCropDrawing.Width;
            rctLoadCrop.Height = loadCropDrawing.Height;
        }

        private void imageLoadFrame_MouseUp(object sender, MouseButtonEventArgs e) {
            if (!drawingLoadCrop) return;

            ApplyDrawnCropping();
        }

        private void imageLoadFrame_MouseEnter(object sender, MouseEventArgs e) {
            if (!HasCropping()) Mouse.OverrideCursor = Cursors.Cross;
        }

        private void imageLoadFrame_MouseLeave(object sender, MouseEventArgs e) {
            Mouse.OverrideCursor = null;

            if (!drawingLoadCrop) return;

            drawingLoadCrop = false;
            rctLoadCrop.Visibility = Visibility.Collapsed;
        }

        private void btnResetCrop_Click(object sender, RoutedEventArgs e) {
            sliderCropTop.Value = 0;
            sliderCropBottom.Value = 0;
            sliderCropRight.Value = 0;
            sliderCropLeft.Value = 0;

            WriteSliderCropToPickedLoad();
            UpdatePickedLoadPreview();
        }

        private void txtPickedMinMaxFrames_LostFocus(object sender, RoutedEventArgs e) {
            if (!TryGetSelectedPickedLoad(out var load)) return;

            if (int.TryParse(txtPickedMinFrames.Text, out int minFramesVal) && minFramesVal >= 0)
                load.MinFrames = minFramesVal;
            else
                txtPickedMinFrames.Text = load.MinFrames.ToString();

            if (int.TryParse(txtPickedMaxFrames.Text, out int maxFramesVal) && maxFramesVal >= 0)
                load.MaxFrames = maxFramesVal;
            else
                txtPickedMaxFrames.Text = load.MaxFrames.ToString();

            AutoSaveProjectState();
        }

        private void txtPickedSimilarity_LostFocus(object sender, RoutedEventArgs e) {
            if (!TryGetSelectedPickedLoad(out var load)) return;

            if (double.TryParse(txtPickedSimilarity.Text, out double val) && val >= 0 && val <= 1)
                load.MinSimilarity = val;
            else
                txtPickedSimilarity.Text = load.MinSimilarity.ToString();

            AutoSaveProjectState();
        }

        private void txtPickedLabel_GotFocus(object sender, RoutedEventArgs e) {
            if (!TryGetSelectedPickedLoad(out var pickedLoad)) return;

            var label = pickedLoad.Label;
            txtPickedLabel.Text = string.IsNullOrEmpty(label) ? "" : label;
            txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource("primaryLight");
        }

        private void txtPickedLabel_LostFocus(object sender, RoutedEventArgs e) {
            if (!TryGetSelectedPickedLoad(out var pickedLoad)) return;

            string text = txtPickedLabel.Text;
            if (text == GetPickedLoadPlaceholder()) text = "";

            pickedLoad.Label = text;

            UpdatePickedLoadLabel();
            AutoSaveProjectState();
        }

        private void btnCheckSimilarity_Click(object sender, RoutedEventArgs e) {
            if (!TryGetSelectedPickedLoad(out var pickedLoad)) {
                Graceful.ShowWarning("Pick a load frame before checking similarity.");
                return;
            }

            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int videoFrame)) return;

            try {
                float similarity = project.GetSimilarity(pickedLoad.FrameIndex, videoFrame, pickedLoad.GetCropRect());
                MessageBox.Show(similarity.ToString());
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to compare frame similarity.", "Error", ex);
            }
        }

        private void btnPrepareFrames_Click(object sender, RoutedEventArgs e) {
            string text = "This will start the long and intense process of preparing every frame from start to end using the specified cropping." + Environment.NewLine + Environment.NewLine +
                "Make sure your start frame and end frame are set properly, and that the load image cropping is correct. To change these after you will have to reset frames first.";
            MessageBoxResult result = MessageBox.Show(text, "Info", MessageBoxButton.YesNo, MessageBoxImage.Information);

            if (result == MessageBoxResult.No) return;

            List<Rectangle> crops = pickedLoadingFrames.Select(p => p.GetCropRect()).ToList();

            if (!TryGetFrameTextValue(txtStartFrame, "start frame", out int startFrame) ||
                !TryGetFrameTextValue(txtEndFrame, "end frame", out int endFrame)) {
                return;
            }

            if (startFrame > endFrame) {
                Graceful.ShowWarning("Start frame cannot be greater than end frame.");
                return;
            }

            ProgressWindow progress = new("Preparing frames", this);
            progress.Show();

            gridContainer.IsEnabled = false;

            void onProgress(double percentage) => progress.percentage = percentage;

            void onFinished() {
                Dispatcher.Invoke(() => {
                    progress.Close();
                    gridContainer.IsEnabled = true;
                    SetProjectState(ProjectState.PREPARED_FRAMES);
                    AutoSaveProjectState();
                });
            }

            Thread thread = new(() => {
                try {
                    project.PrepareFrames(startFrame, endFrame, crops,
                        progress.cts, onProgress, onFinished);
                }
                catch (OperationCanceledException) {
                    Dispatcher.Invoke(() => {
                        if (progress.IsVisible) progress.Close();

                        gridContainer.IsEnabled = true;
                    });
                }
                catch (Exception ex) {
                    Dispatcher.Invoke(() => {
                        if (progress.IsVisible) progress.Close();

                        gridContainer.IsEnabled = true;
                        Graceful.ShowWarning("Failed to prepare frames for load detection.", "Error", ex);
                    });
                }
            });

            thread.IsBackground = true;
            thread.Start();
        }

        private void btnResetFrames_Click(object sender, RoutedEventArgs e) {
            project.ClearFrames();
            project.DetectedLoads.Clear();
            UpdateDetectedLoads();
            SetProjectState(ProjectState.PICKED_LOADS);
            AutoSaveProjectState();
        }

        private void btnDetectLoadFrames_Click(object sender, RoutedEventArgs e) {
            try {
                if (!Graceful.TryGetInt(txtBridgeGapFrames, "gap tolerance", out int bridgeGap, 0)) {
                    return;
                }

                project.DetectLoadFrames(pickedLoadingFrames, bridgeGap);

                if (project.DetectedLoads.Count > 0) {
                    SetProjectState(ProjectState.DETECTED_LOADS);
                    UpdateDetectedLoads();
                    AutoSaveProjectState();
                } else {
                    MessageBox.Show("Failed to detect any load frames." +
                        "Double check your load detection settings",
                        "Warning",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning
                    );
                }
            }
            catch (Exception ex) {
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        internal void ApplySettingsChanged() => SetTimelineTicks();

        private void menuSettings_Click(object sender, RoutedEventArgs e) {
            var settingsWindow = new SettingsWindow(this);
            settingsWindow.ShowDialog();
        }

        private void btnSaveState_Click(object sender, RoutedEventArgs e) => SaveProjectStateAndNotify();

        private void btnLoadState_Click(object sender, RoutedEventArgs e) {
            MessageBoxResult result = MessageBox.Show(
                "Load the last saved project state? This will overwrite your current work.",
                "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result == MessageBoxResult.No) return;

            pickedLoadingFrames.Clear();
            selectedPickedLoad = -1;
            sliderTicks.Clear();
            project.DetectedLoads.Clear();
            project.ClearFrames();

            RestoreProjectState();
        }

        private void btnStartWindow_Click(object sender, RoutedEventArgs e) {
            shouldOpenStart = true;
            Close();
        }

        private void btnDLoadAdd_Click(object sender, RoutedEventArgs e) {
            int currentFrame = (int)sliderTimeline.Value;
            var load = new DetectedLoad(0, currentFrame, currentFrame);
            project.DetectedLoads.Add(load);
            UpdateDetectedLoads(load);
            HighlightCurrentLoad(currentFrame);
            AutoSaveProjectState();
        }

        private void btnDLoadGotoStart_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is DetectedLoad load) NavigateToFrame(load.StartFrame);
        }

        private void btnDLoadGotoEnd_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is DetectedLoad load) NavigateToFrame(load.EndFrame);
        }

        private void txtDLoadStart_LostFocus(object sender, RoutedEventArgs e) {
            var cmd = (TextBox)sender;

            if (cmd.DataContext is not DetectedLoad load) return;

            if (!int.TryParse(cmd.Text, out int value)) { cmd.Text = load.StartFrame.ToString(); return; }

            load.StartFrame = Math.Clamp(value, 1, load.EndFrame);
            UpdateDetectedLoads(load);
            AutoSaveProjectState();
        }

        private void txtDLoadEnd_LostFocus(object sender, RoutedEventArgs e) {
            var cmd = (TextBox)sender;

            if (cmd.DataContext is not DetectedLoad load) return;

            if (!int.TryParse(cmd.Text, out int value)) { cmd.Text = load.EndFrame.ToString(); return; }

            load.EndFrame = Math.Clamp(value, load.StartFrame, project.totalFrames);
            UpdateDetectedLoads(load);
            AutoSaveProjectState();
        }

        private void txtDLoadStart_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Return) txtDLoadStart_LostFocus(sender, e); }

        private void txtDLoadEnd_KeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Return) txtDLoadEnd_LostFocus(sender, e); }

        private void btnDLoadDelete_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is not DetectedLoad load) return;

            project.DetectedLoads.Remove(load);
            UpdateDetectedLoads();
            AutoSaveProjectState();
        }

        private void btnLoadCheckWindow_Click(object sender, RoutedEventArgs e) {
            LoadCheckWindow loadCheckWindow = new(project, this, frameDifferences);
            loadCheckWindow.Show();
            Hide();
        }

        private void btnExportTimes_Click(object sender, RoutedEventArgs e) {
            SaveFileDialog dialog = new() {
                Filter = "Comma Seperated Values (*.csv)|*.csv",
                InitialDirectory = Path.GetDirectoryName(project.projectFilePath) ?? "",
                FileName = Path.GetFileNameWithoutExtension(project.videoName),
                DefaultExt = "csv",
            };

            if (dialog.ShowDialog() != true || dialog.FileName == null) return;

            try {
                project.ExportCSV(dialog.FileName);
            }
            catch (Exception ex) {
                MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) {
            MessageBoxResult result = MessageBox.Show("Are you sure you want to close the project?",
                "Warning", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (result == MessageBoxResult.No) {
                shouldOpenStart = false;
                e.Cancel = true;
                return;
            }

            diffComputeCts?.Cancel();
            diffComputeCts?.Dispose();
            diffComputeCts = null;
            decodeCts?.Cancel();
            decodeCts?.Dispose();
            decodeCts = null;

            if (isPlaying) PausePlayback();

            mpvHost?.Dispose();
            frameReader?.Dispose();
            frameReader = null;

            Settings.Default.SnapToDetectedLoads = snapToDetectedLoads;
            Settings.Default.ScrollToCurrentLoad = scrollToCurrentLoad;
            Settings.Default.LeftPanelCollapsed = gridLeft.Visibility == Visibility.Collapsed;
            Settings.Default.RightPanelCollapsed = gridRight.Visibility == Visibility.Collapsed;
            Settings.Default.FastForwardStepSize = stepSize;
            Settings.Default.AutoSave = autoSave;
            Settings.Default.SaveLoadDetectionSettings = saveLoadDetectionSettings;

            if (saveLoadDetectionSettings) {
                if (!Graceful.TryGetInt(txtBridgeGapFrames, "gap tolerance", out int bgFrames, 0)) {
                    e.Cancel = true;
                    return;
                }

                Settings.Default.BridgeGapFrames = bgFrames;
            }

            try {
                Settings.Default.Save();
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to save application settings.", "Warning", ex);
            }

            if (autoSave || MessageBox.Show("Save project?", "Save", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                SaveProjectState();

            if (shouldOpenStart) new StartWindow().Show();
        }
    }
}
