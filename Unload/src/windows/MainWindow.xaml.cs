using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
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
        private readonly double minSimilarity = 0.95;
        private readonly int minFrames = 1;
        private readonly int bridgeGapFrames = 0;
        internal bool saveLoadDetectionSettings = false;
        private readonly HashSet<string> shownFrameWarnings = new();
        private int highlightedLoadIndex = -1;
        private double zoomScale = 1.0;

        public MainWindow(Project _project) {
            project = _project;

            InitializeComponent();
            Title += $" - {AppVersion.TitleVersion} - {project.videoName} ({project.projectDirectory})";

            stepSize = Settings.Default.FastForwardStepSize;
            snapToDetectedLoads = Settings.Default.SnapToDetectedLoads;
            scrollToCurrentLoad = Settings.Default.ScrollToCurrentLoad;
            saveLoadDetectionSettings = Settings.Default.SaveLoadDetectionSettings;

            if (saveLoadDetectionSettings) {
                minSimilarity = Settings.Default.MinimumSimilarity;
                minFrames = Settings.Default.MinimumFrames;
                bridgeGapFrames = Settings.Default.BridgeGapFrames;
            }

            txtMinSimilarity.Text = minSimilarity.ToString();
            txtMinFrames.Text = minFrames.ToString();
            txtBridgeGapFrames.Text = bridgeGapFrames.ToString();

            UpdateDetectedLoads();

            canvasLoadOverlay.SizeChanged += (s, e) => UpdateLoadOverlay();
            timelineScrollViewer.SizeChanged += (s, e) => UpdateZoom(zoomScale);

            sliderTimeline.Maximum = project.totalFrames;
            txtEndFrame.Text = project.totalFrames.ToString();
            txtFPS.Text = project.fps.ToString();

            BindValidationMethods();
            SetProjectState(ProjectState.START);
            UpdateLoadPickerState();

            RestoreProjectState();

            if (Settings.Default.LeftPanelCollapsed) SetLeftPanelCollapsed(true);
            if (Settings.Default.RightPanelCollapsed) SetRightPanelCollapsed(true);

            ready = true;

            SetVideoFrame(1);
        }

        // Sorts and gives proper indexes to detected loads
        public void UpdateDetectedLoads(DetectedLoad? scrollTo = null) {
            project.OrderLoads();
            lbxLoads.ItemsSource = new ObservableCollection<DetectedLoad>(project.DetectedLoads);

            UpdateLoadOverlay();

            if (projectState == ProjectState.DETECTED_LOADS) {
                SetFinalTimes();
                if (ready) SaveProjectState();
            }

            if (scrollTo == null) return;

            int index = project.DetectedLoads.IndexOf(scrollTo);
            if (index < 0) return;

            lbxLoads.UpdateLayout();
            var container = lbxLoads.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            container?.BringIntoView();
        }

        private void UpdateLoadOverlay() {
            canvasLoadOverlay.Children.Clear();

            if (project.DetectedLoads.Count == 0 || project.totalFrames <= 0)
                return;

            double canvasWidth = canvasLoadOverlay.ActualWidth;
            if (canvasWidth <= 0) return;

            double contentWidth = gridTimeline.Width > 0 ? gridTimeline.Width : gridTimeline.ActualWidth;
            if (contentWidth <= 0) return;

            double scrollOffset = timelineScrollViewer.HorizontalOffset;
            double viewportWidth = timelineScrollViewer.ViewportWidth;

            var brush = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#E8A317")
            );

            foreach (var load in project.DetectedLoads) {
                double loadLeft = (double)load.StartFrame / project.totalFrames * contentWidth;
                double loadRight = (double)load.EndFrame / project.totalFrames * contentWidth;

                if (loadRight < scrollOffset || loadLeft > scrollOffset + viewportWidth) continue;

                double left = (loadLeft - scrollOffset) / viewportWidth * canvasWidth;
                double right = (loadRight - scrollOffset) / viewportWidth * canvasWidth;
                left = Math.Max(left, 0);
                right = Math.Min(right, canvasWidth);
                double width = Math.Max(right - left, 2);

                var rect = new System.Windows.Shapes.Rectangle {
                    Fill = brush,
                    Height = 18,
                    Width = width,
                };
                Canvas.SetLeft(rect, left);
                canvasLoadOverlay.Children.Add(rect);
            }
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

            if (!shouldScroll) return currentLoadIndex >= 0;

            var scrollContainer = lbxLoads.ItemContainerGenerator.ContainerFromIndex(currentLoadIndex) as FrameworkElement;
            scrollContainer?.BringIntoView();
            return true;
        }

        private void SetVideoFrame(int frameIndex) {
            if (!ready) return;

            frameIndex = Math.Clamp(frameIndex, 1, project.totalFrames);
            txtVideoFrame.Text = frameIndex.ToString();

            try {
                // Set the video frame and update the interface
                Uri image = new(Path.Join(project.framesDirectory, $"{frameIndex}.jpg"));
                imageVideo.Source = new BitmapImage(image);
            }
            catch (Exception ex) {
                imageVideo.Source = null;
                WarnFrameLoadIssue("timeline preview", frameIndex, ex);
            }

            bool isLoad = HighlightCurrentLoad(frameIndex);
            lblLoadOverlay.Visibility = isLoad ? Visibility.Visible : Visibility.Collapsed;

            double seconds = (frameIndex - 1) / (double)project.fps;
            txtCurrentTime.Text = $"{seconds:F2}s";

            ScrollTimelineToThumb();
        }

        private void ScrollTimelineToThumb() {
            if (zoomScale <= 1.0) return;

            double fraction = (sliderTimeline.Value - sliderTimeline.Minimum) /
                              (sliderTimeline.Maximum - sliderTimeline.Minimum);
            double thumbX = fraction * gridTimeline.ActualWidth;

            double viewLeft = timelineScrollViewer.HorizontalOffset;
            double viewRight = viewLeft + timelineScrollViewer.ViewportWidth;

            const double margin = 20;
            if (thumbX < viewLeft + margin) {
                timelineScrollViewer.ScrollToHorizontalOffset(thumbX - margin);
            } else if (thumbX > viewRight - margin) {
                timelineScrollViewer.ScrollToHorizontalOffset(thumbX - timelineScrollViewer.ViewportWidth + margin);
            }
        }

        private void UpdatePickedLoadPreview() {
            if (pickedLoadingFrames.Count >= 1) {
                int selectedFrame = pickedLoadingFrames[selectedPickedLoad].FrameIndex;
                try {
                    Bitmap image = new(Path.Join(project.framesDirectory, $"{selectedFrame}.jpg"));
                    image = ImageProcessor.CropImage(image, GetSliderCropRect());

                    imageLoadFrame.Source = ImageProcessor.BitmapToBitmapImage(image);
                }
                catch (Exception ex) {
                    imageLoadFrame.Source = null;
                    WarnFrameLoadIssue("load preview", selectedFrame, ex);
                }

                return;
            }

            imageLoadFrame.Source = null;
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
            txtTimeOutput.Text = $"Time without loads:{Environment.NewLine}{project.GetLoadlessTime():hh\\:mm\\:ss\\.fff}{Environment.NewLine}";
            txtTimeOutput.Text += $"Time with loads:{Environment.NewLine}{project.GetTotalTime():hh\\:mm\\:ss\\.fff}{Environment.NewLine}";
            txtTimeOutput.Text += $"Time spent loading:{Environment.NewLine}{project.GetTimeSpentLoading():hh\\:mm\\:ss\\.fff}{Environment.NewLine}";
        }

        // Checks which buttons for picking loading frames should be enabled/disabled and applies that action
        private void UpdateLoadPickerState() {
            btnNextLoadFrame.IsEnabled = selectedPickedLoad < pickedLoadingFrames.Count - 1;
            btnPreviousLoadFrame.IsEnabled = selectedPickedLoad > 0;

            if (project.HashedFrames == null) btnRemoveLoadFrame.IsEnabled = selectedPickedLoad >= 0;

            if (pickedLoadingFrames.Count > 1) {
                lblPickedLoadCount.Visibility = Visibility.Visible;
                lblPickedLoadCount.Content = $"{selectedPickedLoad + 1} / {pickedLoadingFrames.Count}";
            } else {
                lblPickedLoadCount.Visibility = Visibility.Hidden;
            }

            if (pickedLoadingFrames.Count > 0) {
                if (projectState == ProjectState.START) SetProjectState(ProjectState.PICKED_LOADS);

                if (projectState == ProjectState.PREPARED_FRAMES || projectState == ProjectState.DETECTED_LOADS)
                    btnDetectLoadFrames.IsEnabled = true;

                btnRemoveLoadFrame.IsEnabled = true;
            } else {
                if (projectState == ProjectState.PICKED_LOADS) SetProjectState(ProjectState.START);

                if (projectState == ProjectState.PREPARED_FRAMES || projectState == ProjectState.DETECTED_LOADS)
                    btnDetectLoadFrames.IsEnabled = false;

                btnRemoveLoadFrame.IsEnabled = false;
            }
        }

        private void UpdatePickedLoadMinMax() {
            if (selectedPickedLoad >= 0 && selectedPickedLoad < pickedLoadingFrames.Count) {
                var load = pickedLoadingFrames[selectedPickedLoad];
                txtPickedMinFrames.Text = load.MinFrames.ToString();
                txtPickedMaxFrames.Text = load.MaxFrames.ToString();
                txtPickedMinFrames.IsEnabled = true;
                txtPickedMaxFrames.IsEnabled = true;
            } else {
                txtPickedMinFrames.Text = "1";
                txtPickedMaxFrames.Text = "0";
                txtPickedMinFrames.IsEnabled = false;
                txtPickedMaxFrames.IsEnabled = false;
            }
        }

        private string GetPickedLoadPlaceholder() => $"#{selectedPickedLoad + 1}";

        private void UpdatePickedLoadLabel() {
            if (selectedPickedLoad < 0 || selectedPickedLoad >= pickedLoadingFrames.Count) {
                txtPickedLabel.Text = "";
                txtPickedLabel.IsEnabled = false;
                txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource("primaryLight");
                return;
            }

            var label = pickedLoadingFrames[selectedPickedLoad].Label;
            if (string.IsNullOrEmpty(label)) {
                txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource("secondaryLight");
                txtPickedLabel.Text = GetPickedLoadPlaceholder();
            } else {
                txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource("primaryLight");
                txtPickedLabel.Text = label;
            }
            txtPickedLabel.IsEnabled = true;
        }

        // Reads cropping slider values and returns them in a rectangle class
        private Rectangle GetSliderCropRect() {
            int top = (int)Math.Round(sliderCropTop.Value);
            int bottom = 100 - (int)Math.Round(sliderCropBottom.Value);
            int left = (int)Math.Round(sliderCropLeft.Value);
            int right = 100 - (int)Math.Round(sliderCropRight.Value);

            int width = Math.Clamp(right - left, 1, 100);
            int height = Math.Clamp(bottom - top, 1, 100);

            return new Rectangle(left, top, width, height);
        }

        // Checks if the user wants the timeline to snap to loads and makes it happen
        private void SetTimelineTicks() {
            sliderTimeline.Ticks.Clear();

            if (snapToDetectedLoads) {
                foreach (int tick in sliderTicks) {
                    sliderTimeline.Ticks.Add(tick);
                }
            }
        }

        private void WarnFrameLoadIssue(string context, int frameIndex, Exception ex) {
            string warningKey = $"{context}:{frameIndex}";
            if (shownFrameWarnings.Add(warningKey)) {
                Graceful.ShowWarning(
                    $"Failed to load frame {frameIndex} for {context}.",
                    "Warning",
                    ex);
            }
        }

        private bool TryGetFrameTextValue(TextBox textBox, string fieldName, out int value, bool showMessage = true)
            => Graceful.TryGetInt(textBox, fieldName, out value, 1, project.totalFrames, showMessage);

        private int GetStepSizeFrames() {
            double frames = project.fps / (1000d / stepSize);
            return Math.Max(1, (int)Math.Round(frames));
        }

        private void UpdateZoom(double newScale, double? targetFraction = null, double? mouseXInViewport = null) {
            zoomScale = Math.Clamp(newScale, 1.0, 20000.0);
            txtZoomPercent.Text = $"{(int)Math.Round(zoomScale * 100)}%";

            double baseWidth = timelineScrollViewer.ActualWidth;
            if (baseWidth > 0) {
                double newWidth = baseWidth * zoomScale;
                gridTimeline.Width = newWidth;
                gridTimeline.UpdateLayout();

                if (targetFraction.HasValue && mouseXInViewport.HasValue) {
                    double newOffset = targetFraction.Value * newWidth - mouseXInViewport.Value;
                    timelineScrollViewer.ScrollToHorizontalOffset(newOffset);
                } else {
                    double fraction = (sliderTimeline.Value - sliderTimeline.Minimum) /
                                      (sliderTimeline.Maximum - sliderTimeline.Minimum);
                    double thumbOffset = fraction * newWidth;
                    double viewportHalf = timelineScrollViewer.ViewportWidth / 2;
                    timelineScrollViewer.ScrollToHorizontalOffset(thumbOffset - viewportHalf);
                }
            }

            UpdateLoadOverlay();
        }

        private void timelineScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateLoadOverlay();

        private void timelineScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e) {
            double mouseXInViewport = e.GetPosition(timelineScrollViewer).X;
            double mouseXInContent = timelineScrollViewer.HorizontalOffset + mouseXInViewport;
            double contentWidth = gridTimeline.Width > 0 ? gridTimeline.Width : gridTimeline.ActualWidth;
            double fraction = contentWidth > 0 ? Math.Clamp(mouseXInContent / contentWidth, 0, 1) : 0.5;

            double newScale = e.Delta > 0 ? zoomScale * 1.1 : zoomScale / 1.1;
            UpdateZoom(newScale, fraction, mouseXInViewport);
            e.Handled = true;
        }

        private bool HasCropping() => sliderCropTop.Value > 0 || sliderCropBottom.Value > 0 ||
                sliderCropLeft.Value > 0 || sliderCropRight.Value > 0;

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
                    MinSimilarity = double.TryParse(txtMinSimilarity.Text, out double ms) ? ms : 0.95,
                    MinLoadFrames = int.TryParse(txtMinFrames.Text, out int mf) ? mf : 1,
                    BridgeGapFrames = int.TryParse(txtBridgeGapFrames.Text, out int bgf) ? bgf : 0,
                };

                // Save hashed frames
                if (project.HashedFrames != null && project.HashedFrames.Count > 0) {
                    state.HashedFrames = new Dictionary<int, string>();
                    foreach (var kvp in project.HashedFrames) {
                        state.HashedFrames[kvp.Key] = Project.DigestToBase64(kvp.Value);
                    }
                }

                // Save detected loads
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

                project.SaveState(state);
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to save project state.", "Warning", ex);
            }
        }

        private void RestoreProjectState() {
            SavedProjectState? state = project.LoadState();
            if (state == null) return;

            // Restore crop sliders
            sliderCropTop.Value = state.CropTop;
            sliderCropBottom.Value = state.CropBottom;
            sliderCropLeft.Value = state.CropLeft;
            sliderCropRight.Value = state.CropRight;

            // Restore picked load frames (prefer new format, fall back to old)
            if (state.PickedLoadFrameSettings != null) {
                foreach (var plf in state.PickedLoadFrameSettings) {
                    pickedLoadingFrames.Add(new PickedLoadFrame(plf.FrameIndex, plf.MinFrames, plf.MaxFrames, plf.Label ?? ""));
                }
            } else if (state.PickedLoadFrames != null) {
                foreach (int frame in state.PickedLoadFrames) {
                    pickedLoadingFrames.Add(new PickedLoadFrame(frame));
                }
            }

            if (pickedLoadingFrames.Count > 0) {
                selectedPickedLoad = 0;
            }

            // Restore start/end frame
            if (state.StartFrame > 0) txtStartFrame.Text = state.StartFrame.ToString();
            if (state.EndFrame > 0) txtEndFrame.Text = state.EndFrame.ToString();

            // Restore min similarity / min frames / bridge gap
            txtMinSimilarity.Text = state.MinSimilarity.ToString();
            txtMinFrames.Text = state.MinLoadFrames.ToString();
            txtBridgeGapFrames.Text = state.BridgeGapFrames.ToString();

            // Restore hashed frames and detection parameters
            if (state.HashedFrames != null && state.HashedFrames.Count > 0) {
                project.RestoreState(state.HashedFrames, state.DetectedLoads,
                    state.StartFrame, state.EndFrame, state.MinSimilarity, state.MinLoadFrames);
            }

            // Restore detected loads (if hashes weren't saved but loads were edited manually)
            if (state.DetectedLoads != null && state.DetectedLoads.Count > 0 && project.DetectedLoads.Count == 0) {
                foreach (var d in state.DetectedLoads) {
                    project.DetectedLoads.Add(new DetectedLoad(d.Number, d.StartFrame, d.EndFrame, d.MatchedReferences ?? ""));
                }
            }

            // Restore project state enum
            if (!string.IsNullOrEmpty(state.ProjectStateName) &&
                System.Enum.TryParse<ProjectState>(state.ProjectStateName, out var restoredState)) {
                SetProjectState(restoredState);
            }

            // Restore timeline ticks for detected loads
            if (projectState == ProjectState.DETECTED_LOADS) {
                foreach (DetectedLoad load in project.DetectedLoads) {
                    sliderTicks.Add(load.StartFrame);
                    sliderTicks.Add(load.EndFrame);
                }
                SetTimelineTicks();
            }

            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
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
            txtMinSimilarity.PreviewTextInput += TextBoxValidator.ForceDouble;
        }

        private void SetProjectState(ProjectState _projectState) {
            projectState = _projectState;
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

                    sliderCropTop.IsEnabled = true;
                    sliderCropBottom.IsEnabled = true;
                    sliderCropLeft.IsEnabled = true;
                    sliderCropRight.IsEnabled = true;
                    btnResetCrop.IsEnabled = true;
                    break;
            }
        }

        // UI Events
        // Video Navigation
        private void sliderTimeline_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) =>
            SetVideoFrame((int)sliderTimeline.Value);

        private void txtVideoFrame_TextChanged(object sender, EventArgs e) {
            if (!int.TryParse(txtVideoFrame.Text, out int frameIndex)) {
                return;
            }

            frameIndex = Math.Clamp(frameIndex, 1, project.totalFrames);

            if (txtVideoFrame.Text != frameIndex.ToString()) {
                txtVideoFrame.Text = frameIndex.ToString();
                return;
            }

            sliderTimeline.Value = frameIndex;
            SetVideoFrame(frameIndex);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control) {
                SaveProjectStateAndNotify();
                e.Handled = true;
                return;
            }

            if (Keyboard.FocusedElement is TextBox) return;

            if (e.Key == Key.Left) {
                if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
                txtVideoFrame.Text = (currentFrame - 1).ToString();
                e.Handled = true;
            } else if (e.Key == Key.Right) {
                if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
                txtVideoFrame.Text = (currentFrame + 1).ToString();
                e.Handled = true;
            } else if (e.Key == Key.OemOpenBrackets) {
                SetLeftPanelCollapsed(gridLeft.Visibility == Visibility.Visible);
                e.Handled = true;
            } else if (e.Key == Key.OemCloseBrackets) {
                SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);
                e.Handled = true;
            } else if (e.Key == Key.OemPlus || e.Key == Key.Add) {
                UpdateZoom(zoomScale * 1.25);
                e.Handled = true;
            } else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) {
                UpdateZoom(zoomScale / 1.25);
                e.Handled = true;
            }
        }

        private void btnToggleLeft_Click(object sender, RoutedEventArgs e) {
            SetLeftPanelCollapsed(gridLeft.Visibility == Visibility.Visible);
        }

        private void btnToggleRight_Click(object sender, RoutedEventArgs e) {
            SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);
        }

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
            colRight.Width = new GridLength(300);
            splitterRight.Visibility = Visibility.Visible;
            colRightSplitter.Width = GridLength.Auto;
            btnToggleRight.Content = "►";
            Grid.SetColumn(btnToggleRight, 4);
            btnToggleRight.HorizontalAlignment = HorizontalAlignment.Left;
            txtDetectedLoadsHeader.Margin = new Thickness(14, 0, 0, 0);
        }

        private void btnBack_Click(object sender, RoutedEventArgs e) {
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
            txtVideoFrame.Text = (currentFrame - 1).ToString();
        }

        private void btnBackFar_Click(object sender, RoutedEventArgs e) {
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
            txtVideoFrame.Text = (currentFrame - GetStepSizeFrames()).ToString();
        }

        private void btnForwardFar_Click(object sender, RoutedEventArgs e) {
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
            txtVideoFrame.Text = (currentFrame + 1).ToString();
        }

        private void btnForward_Click(object sender, RoutedEventArgs e) {
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int currentFrame)) return;
            txtVideoFrame.Text = (currentFrame + GetStepSizeFrames()).ToString();
        }

        // Range selection
        private void btnSetStart_Click(object sender, RoutedEventArgs e) => txtStartFrame.Text = ((int)sliderTimeline.Value).ToString();

        private void btnSetEnd_Click(object sender, RoutedEventArgs e) => txtEndFrame.Text = ((int)sliderTimeline.Value).ToString();

        // Load picking
        private void btnPreviousLoadFrame_Click(object sender, RoutedEventArgs e) {
            selectedPickedLoad--;
            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
            UpdatePickedLoadLabel();
        }

        private void btnNextLoadFrame_Click(object sender, RoutedEventArgs e) {
            selectedPickedLoad++;
            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
            UpdatePickedLoadLabel();
        }

        private void btnAddLoadFrame_Click(object sender, RoutedEventArgs e) {
            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int frameIndex)) return;

            pickedLoadingFrames.Add(new PickedLoadFrame(frameIndex));
            selectedPickedLoad++;

            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
            UpdatePickedLoadLabel();
            SaveProjectState();
        }

        private void btnRemoveLoadFrame_Click(object sender, RoutedEventArgs e) {
            pickedLoadingFrames.RemoveAt(selectedPickedLoad);
            selectedPickedLoad = Math.Clamp(selectedPickedLoad, -1, pickedLoadingFrames.Count - 1);
            UpdatePickedLoadPreview();
            UpdateLoadPickerState();
            UpdatePickedLoadMinMax();
            UpdatePickedLoadLabel();
            SaveProjectState();
        }

        private void slidersCropping_OnValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) => UpdatePickedLoadPreview();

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

            if (drawingLoadCrop) {
                drawingLoadCrop = false;
                rctLoadCrop.Visibility = Visibility.Collapsed;
            }
        }

        private void btnResetCrop_Click(object sender, RoutedEventArgs e) {
            sliderCropTop.Value = 0;
            sliderCropBottom.Value = 0;
            sliderCropRight.Value = 0;
            sliderCropLeft.Value = 0;

            UpdatePickedLoadPreview();
        }

        private void txtPickedMinMaxFrames_LostFocus(object sender, RoutedEventArgs e) {
            if (selectedPickedLoad < 0 || selectedPickedLoad >= pickedLoadingFrames.Count) return;

            var load = pickedLoadingFrames[selectedPickedLoad];

            if (int.TryParse(txtPickedMinFrames.Text, out int minFramesVal) && minFramesVal >= 0)
                load.MinFrames = minFramesVal;
            else
                txtPickedMinFrames.Text = load.MinFrames.ToString();

            if (int.TryParse(txtPickedMaxFrames.Text, out int maxFramesVal) && maxFramesVal >= 0)
                load.MaxFrames = maxFramesVal;
            else
                txtPickedMaxFrames.Text = load.MaxFrames.ToString();

            SaveProjectState();
        }

        private void txtPickedLabel_GotFocus(object sender, RoutedEventArgs e) {
            if (selectedPickedLoad < 0 || selectedPickedLoad >= pickedLoadingFrames.Count) return;
            var label = pickedLoadingFrames[selectedPickedLoad].Label;
            txtPickedLabel.Text = string.IsNullOrEmpty(label) ? "" : label;
            txtPickedLabel.Foreground = (System.Windows.Media.Brush)FindResource("primaryLight");
        }

        private void txtPickedLabel_LostFocus(object sender, RoutedEventArgs e) {
            if (selectedPickedLoad < 0 || selectedPickedLoad >= pickedLoadingFrames.Count) return;

            // Don't save if text matches the placeholder
            string text = txtPickedLabel.Text;
            if (text == GetPickedLoadPlaceholder()) text = "";

            pickedLoadingFrames[selectedPickedLoad].Label = text;

            UpdatePickedLoadLabel();
            SaveProjectState();
        }

        private void btnCheckSimilarity_Click(object sender, RoutedEventArgs e) {
            if (selectedPickedLoad < 0 || selectedPickedLoad >= pickedLoadingFrames.Count) {
                Graceful.ShowWarning("Pick a load frame before checking similarity.");
                return;
            }

            if (!TryGetFrameTextValue(txtVideoFrame, "video frame", out int videoFrame)) return;

            int loadIndex = pickedLoadingFrames[selectedPickedLoad].FrameIndex;

            try {
                float similarity = project.GetSimilarity(loadIndex, videoFrame, GetSliderCropRect());
                MessageBox.Show(similarity.ToString());
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to compare frame similarity.", "Error", ex);
            }
        }

        // Load detection
        private void btnPrepareFrames_Click(object sender, RoutedEventArgs e) {
            // Warn the user on the length of this process
            string text = "This will start the long and intense process of preparing every frame from start to end using the specified cropping." + Environment.NewLine + Environment.NewLine +
                "Make sure your start frame and end frame are set properly, and that the load image cropping is correct. To change these after you will have to reset frames first.";
            MessageBoxResult result = MessageBox.Show(text, "Info", MessageBoxButton.YesNo, MessageBoxImage.Information);

            if (result == MessageBoxResult.No) return;

            Rectangle crop = GetSliderCropRect();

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
                    SaveProjectState();
                });
            }

            Thread thread = new(() => {
                try {
                    project.PrepareFrames(startFrame, endFrame, crop,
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
            SaveProjectState();
        }

        private void btnDetectLoadFrames_Click(object sender, RoutedEventArgs e) {
            try {
                if (!Graceful.TryGetDouble(txtMinSimilarity, "minimum similarity", out double minSimilarity, 0, 1)) {
                    return;
                }

                if (!Graceful.TryGetInt(txtBridgeGapFrames, "gap tolerance", out int bridgeGap, 0)) {
                    return;
                }

                project.DetectLoadFrames(minSimilarity, pickedLoadingFrames, GetSliderCropRect(), bridgeGap);

                if (project.DetectedLoads.Count > 0) {
                    SetProjectState(ProjectState.DETECTED_LOADS);

                    foreach (DetectedLoad load in project.DetectedLoads) {
                        sliderTicks.Add(load.StartFrame);
                        sliderTicks.Add(load.EndFrame);
                    }
                    SetTimelineTicks();

                    UpdateDetectedLoads();
                    SaveProjectState();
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

        // Settings
        internal void ApplySettingsChanged() {
            SetTimelineTicks();
        }

        private void menuSettings_Click(object sender, RoutedEventArgs e) {
            var settingsWindow = new SettingsWindow(this);
            settingsWindow.ShowDialog();
        }

        private void btnSaveState_Click(object sender, RoutedEventArgs e) {
            SaveProjectStateAndNotify();
        }

        private void btnLoadState_Click(object sender, RoutedEventArgs e) {
            MessageBoxResult result = MessageBox.Show(
                "Load the last saved project state? This will overwrite your current work.",
                "Confirm", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (result == MessageBoxResult.No) return;

            // Clear current state
            pickedLoadingFrames.Clear();
            selectedPickedLoad = -1;
            sliderTicks.Clear();
            project.DetectedLoads.Clear();
            project.ClearFrames();

            // Restore from saved state
            RestoreProjectState();
        }

        private void btnStartWindow_Click(object sender, RoutedEventArgs e) {
            shouldOpenStart = true;
            Close();
        }

        // Detected load frame controls
        private void btnDLoadAdd_Click(object sender, RoutedEventArgs e) {
            int currentFrame = (int)sliderTimeline.Value;
            var load = new DetectedLoad(0, currentFrame, currentFrame);
            project.DetectedLoads.Add(load);
            UpdateDetectedLoads(load);
            HighlightCurrentLoad(currentFrame);
            SaveProjectState();
        }

        private void btnDLoadGotoStart_Click(object sender, RoutedEventArgs e) {
            Button cmd = (Button)sender;
            if (cmd.DataContext is DetectedLoad load) txtVideoFrame.Text = load.StartFrame.ToString();
        }

        private void btnDLoadGotoEnd_Click(object sender, RoutedEventArgs e) {
            Button cmd = (Button)sender;
            if (cmd.DataContext is DetectedLoad load) txtVideoFrame.Text = load.EndFrame.ToString();
        }

        private void txtDLoadStart_LostFocus(object sender, RoutedEventArgs e) {
            TextBox cmd = (TextBox)sender;
            if (cmd.DataContext is DetectedLoad load) {
                if (int.TryParse(cmd.Text, out int value)) {
                    load.StartFrame = value;
                    UpdateDetectedLoads(load);
                    SaveProjectState();
                } else {
                    cmd.Text = load.StartFrame.ToString();
                }
            }
        }

        private void txtDLoadEnd_LostFocus(object sender, RoutedEventArgs e) {
            TextBox cmd = (TextBox)sender;
            if (cmd.DataContext is DetectedLoad load) {
                if (int.TryParse(cmd.Text, out int value)) {
                    int index = project.DetectedLoads.IndexOf(load);
                    load.EndFrame = project.ClampEndFrame(index, value);
                    UpdateDetectedLoads(load);
                    SaveProjectState();
                } else {
                    cmd.Text = load.EndFrame.ToString();
                }
            }
        }

        private void txtDLoadStart_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Return) txtDLoadStart_LostFocus(sender, e);
        }

        private void txtDLoadEnd_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key == Key.Return) txtDLoadEnd_LostFocus(sender, e);
        }

        private void btnDLoadDelete_Click(object sender, RoutedEventArgs e) {
            Button cmd = (Button)sender;
            if (cmd.DataContext is DetectedLoad load) {
                project.DetectedLoads.Remove(load);
                UpdateDetectedLoads();
                SaveProjectState();
            }
        }

        private void btnLoadCheckWindow_Click(object sender, RoutedEventArgs e) {
            LoadCheckWindow loadCheckWindow = new(project, this);
            loadCheckWindow.Show();
            Hide();
        }

        // Exports the frame count and load times ranges to a CSV file
        private void btnExportTimes_Click(object sender, RoutedEventArgs e) {
            SaveFileDialog dialog = new() {
                Filter = "Comma Seperated Values (*.csv)|*.csv",
                InitialDirectory = Directory.GetParent(project.projectDirectory)?.FullName ?? project.projectDirectory,
                FileName = Path.GetFileNameWithoutExtension(project.videoName),
                DefaultExt = "csv",
            };

            if (dialog.ShowDialog() == true && dialog.FileName != null) {
                try {
                    project.ExportCSV(dialog.FileName);
                }
                catch (Exception ex) {
                    MessageBox.Show(ex.Message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        // Window events
        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e) {
            MessageBoxResult result = MessageBox.Show("Are you sure you want to close the project?",
                "Warning", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (result == MessageBoxResult.No) {
                shouldOpenStart = false;
                e.Cancel = true;
                return;
            }

            Settings.Default.SnapToDetectedLoads = snapToDetectedLoads;
            Settings.Default.ScrollToCurrentLoad = scrollToCurrentLoad;
            Settings.Default.LeftPanelCollapsed = gridLeft.Visibility == Visibility.Collapsed;
            Settings.Default.RightPanelCollapsed = gridRight.Visibility == Visibility.Collapsed;
            Settings.Default.FastForwardStepSize = stepSize;
            Settings.Default.SaveLoadDetectionSettings = saveLoadDetectionSettings;

            if (saveLoadDetectionSettings) {
                if (!Graceful.TryGetInt(txtMinFrames, "minimum frames", out int minimumFrames, 1) ||
                    !Graceful.TryGetDouble(txtMinSimilarity, "minimum similarity", out double minimumSimilarity, 0, 1) ||
                    !Graceful.TryGetInt(txtBridgeGapFrames, "gap tolerance", out int bgFrames, 0)) {
                    e.Cancel = true;
                    return;
                }

                Settings.Default.MinimumFrames = minimumFrames;
                Settings.Default.MinimumSimilarity = minimumSimilarity;
                Settings.Default.BridgeGapFrames = bgFrames;
            }
            try {
                Settings.Default.Save();
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to save application settings.", "Warning", ex);
            }

            SaveProjectState();

            if (shouldOpenStart) {
                StartWindow startWindow = new();
                startWindow.Show();
            }
        }
    }
}
