using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using unload.Properties;

namespace unload {
    public partial class LoadCheckWindow : Window, INotifyPropertyChanged {
        public event PropertyChangedEventHandler? PropertyChanged;

        private readonly Project project;
        private readonly MainWindow mainWindow;

        private int loadIndex;
        private int startFrame;
        private int endFrame;

        private bool returningToMainWindow;
        private bool updatingLoad;
        private TimelineContext timelineCtx = null!;

        private readonly int largeStepSize = 100;

        private VideoFrameReader? frameReader;

        private float[]? frameDifferences;
        private CancellationTokenSource? diffComputeCts;

        public int LoadNumber {
            get => loadIndex + 1;
            set {
                EnsureAtLeastOneDetectedLoad(false);
                loadIndex = Math.Clamp(value, 1, project.DetectedLoads.Count) - 1;
                updatingLoad = true;
                ShowLoadScreen(loadIndex);
                SyncSliderToCurrentLoad();
                updatingLoad = false;
                ShowLoadInfo(loadIndex);
                HighlightCurrentLoads();
                OnPropertyChanged();
            }
        }

        public int StartFrame {
            get => startFrame;
            set {
                EnsureAtLeastOneDetectedLoad(false);
                startFrame = Math.Clamp(value, 1, endFrame);
                ShowStartFrame(startFrame);

                DetectedLoad load = project.DetectedLoads[loadIndex];
                load.StartFrame = startFrame;

                if (!updatingLoad) {
                    UpdateDetectedLoads();

                    if (LoadNumber != load.Number) LoadNumber = load.Number;

                    ShowLoadInfo(loadIndex);
                }

                OnPropertyChanged();
            }
        }

        public int EndFrame {
            get => endFrame;
            set {
                EnsureAtLeastOneDetectedLoad(false);
                endFrame = Math.Clamp(value, startFrame, project.totalFrames);
                ShowEndFrame(endFrame);

                DetectedLoad load = project.DetectedLoads[loadIndex];
                load.EndFrame = endFrame;

                if (!updatingLoad) {
                    UpdateDetectedLoads();

                    if (LoadNumber != load.Number) LoadNumber = load.Number;

                    ShowLoadInfo(loadIndex);
                }

                OnPropertyChanged();
            }
        }

        public LoadCheckWindow(Project _project, MainWindow _mainWindow, float[]? precomputedDiffs = null) {
            project = _project;
            mainWindow = _mainWindow;
            frameDifferences = precomputedDiffs;

            Owner = _mainWindow;

            InitializeComponent();
            DataContext = this;
            Title += $" - {AppVersion.TitleVersion} - Load Checking";

            timelineCtx = new TimelineContext(
                canvasFrameTicks, canvasStartEndMarkers, canvasDiffGraph, canvasLoadBars,
                timelineScrollViewer, timelineScrollBar, gridTimeline,
                sliderTimeline, txtFrameLeft, txtFrameRight, txtZoomPercent,
                project);

            largeStepSize = Settings.Default.LargeAdjustmentStepSize;

            txtStepSize.Text = largeStepSize.ToString();

            Left = mainWindow.Left;
            Top = mainWindow.Top;
            Height = mainWindow.Height;
            Width = mainWindow.Width;
            WindowState = mainWindow.WindowState;

            txtLoadNumber.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartFrame.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndFrame.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStepSize.PreviewTextInput += TextBoxValidator.ForceInteger;

            Loaded += (s, e) => {
                InitializeFrameReader();
                ShowStartFrame(startFrame);
                ShowEndFrame(endFrame);

                if (frameDifferences != null)
                    TimelineRenderer.DrawDiffGraph(timelineCtx, frameDifferences);
                else
                    ComputeFrameDifferencesAsync();
            };

            canvasLoadBars.SizeChanged += (s, e) => TimelineRenderer.DrawLoadBars(timelineCtx, loadIndex);
            canvasFrameTicks.SizeChanged += (s, e) => { TimelineRenderer.DrawFrameTicks(timelineCtx); TimelineRenderer.DrawStartEndMarkers(timelineCtx, project.UsedStartFrame, project.UsedEndFrame); };
            canvasDiffGraph.SizeChanged += (s, e) => TimelineRenderer.DrawDiffGraph(timelineCtx, frameDifferences);
            timelineScrollViewer.SizeChanged += (s, e) => UpdateZoom(timelineCtx.ZoomScale);

            EnsureAtLeastOneDetectedLoad(true);
            UpdateDetectedLoads();

            DetectedLoad firstLoad = project.DetectedLoads[0];
            LoadNumber = 1;
            StartFrame = firstLoad.StartFrame;
            EndFrame = firstLoad.EndFrame;
        }

        private void EnsureAtLeastOneDetectedLoad(bool showWarning) {
            if (project.DetectedLoads.Count > 0) return;

            project.DetectedLoads.Add(new DetectedLoad(1, 1, 1));
            loadIndex = 0;

            if (showWarning)
                Graceful.ShowWarning("No detected loads were available, so a placeholder was created.", "Warning");
        }

        private void InitializeFrameReader() {
            if (project.videoPath == null || !File.Exists(project.videoPath)) return;

            frameReader = new VideoFrameReader(project.videoPath, project.fps, project.totalFrames);
        }

        private void ShowFrameOnImage(System.Windows.Controls.Image target, int frameIndex) {
            if (frameReader == null) return;

            frameIndex = Math.Clamp(frameIndex, 1, project.totalFrames);

            try {
                var raw = frameReader.DecodeFrameRaw(frameIndex);
                target.Source = VideoFrameReader.RawToWriteableBitmap(raw.raw, raw.w, raw.h, raw.stride);
            }
            catch { }
        }

        private void ShowLoadScreen(int loadIndex) {
            DetectedLoad load = project.DetectedLoads[loadIndex];
            startFrame = load.StartFrame;
            endFrame = load.EndFrame;
            ShowStartFrame(startFrame);
            ShowEndFrame(endFrame);
            OnPropertyChanged(nameof(StartFrame));
            OnPropertyChanged(nameof(EndFrame));
        }

        private void ShowStartFrame(int frameIndex) {
            ShowFrameOnImage(imageStartFrame, frameIndex);
            ShowFrameOnImage(imageStartFrameBefore, frameIndex - 1);
        }

        private void ShowEndFrame(int frameIndex) {
            ShowFrameOnImage(imageEndFrame, frameIndex);
            ShowFrameOnImage(imageEndFrameAfter, frameIndex + 1);
        }

        private void ShowLoadInfo(int frameIndex) {
            DetectedLoad load = project.DetectedLoads[frameIndex];
            int frames = load.EndFrame - load.StartFrame + 1;
            TimeSpan loadTime = TimeSpan.FromSeconds(Math.Round(frames / project.fps, 3));
            txtCurrentFrame.Text = $"{load.StartFrame} - {load.EndFrame}";
            txtLoadInfo.Text = $"Frames: {frames} | Duration: {loadTime:mm\\:ss\\.fff}";
            UpdateVideoTime(load);
        }

        private void UpdateDetectedLoads(DetectedLoad? scrollTo = null) {
            EnsureAtLeastOneDetectedLoad(false);
            project.OrderLoads();
            lbxLoads.ItemsSource = new ObservableCollection<DetectedLoad>(project.DetectedLoads);
            loadIndex = Math.Clamp(loadIndex, 0, project.DetectedLoads.Count - 1);

            sliderTimeline.Minimum = 1;
            sliderTimeline.Maximum = project.totalFrames;

            var ticks = new DoubleCollection();

            foreach (var load in project.DetectedLoads) {
                ticks.Add(load.StartFrame);
                ticks.Add(load.EndFrame);
            }

            sliderTimeline.Ticks = ticks;

            lbxLoads.UpdateLayout();
            HighlightCurrentLoads();

            if (scrollTo == null) return;

            int index = project.DetectedLoads.IndexOf(scrollTo);
            if (index < 0) return;

            var container = lbxLoads.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
            container?.BringIntoView();
        }

        private void HighlightCurrentLoads() {
            for (int i = 0; i < project.DetectedLoads.Count; i++) {
                LoadHighlighter.HighlightItem(lbxLoads, i, i == loadIndex);
            }

            TimelineRenderer.DrawLoadBars(timelineCtx, loadIndex);
        }

        private void UpdateZoom(double newScale, double? targetFraction = null, double? mouseXInViewport = null) {
            TimelineRenderer.ApplyZoom(timelineCtx, newScale, targetFraction, mouseXInViewport);
            TimelineRenderer.RedrawTimeline(timelineCtx, loadIndex, frameDifferences, project.UsedStartFrame, project.UsedEndFrame);
        }

        private void timelineScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e) {
            TimelineRenderer.RedrawTimeline(timelineCtx, loadIndex, frameDifferences, project.UsedStartFrame, project.UsedEndFrame);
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

        private void UpdateVideoTime(DetectedLoad load) {
            TimeSpan startTime = TimeSpan.FromSeconds(load.StartFrame / project.fps);
            TimeSpan endTime = TimeSpan.FromSeconds(load.EndFrame / project.fps);
            txtVideoTime.Text = $"{startTime:mm\\:ss\\.fff} - {endTime:mm\\:ss\\.fff}";
        }

        private void SyncSliderToCurrentLoad() {
            if (loadIndex < 0 || loadIndex >= project.DetectedLoads.Count) return;

            DetectedLoad load = project.DetectedLoads[loadIndex];
            sliderTimeline.Value = load.StartFrame;
            TimelineRenderer.ScrollTimelineToThumb(timelineCtx);
        }

        private void sliderTimeline_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e) {
            DependencyObject? hit = e.OriginalSource as DependencyObject;

            while (hit != null) {
                if (hit is Thumb) return;
                hit = VisualTreeHelper.GetParent(hit);
            }

            double clickX = e.GetPosition(sliderTimeline).X;
            double sliderWidth = sliderTimeline.ActualWidth;

            if (sliderWidth <= 0) return;

            double margin = 10;
            double trackFraction = Math.Clamp((clickX - margin) / (sliderWidth - 2 * margin), 0, 1);
            double clickedFrame = sliderTimeline.Minimum + trackFraction * (sliderTimeline.Maximum - sliderTimeline.Minimum);

            int closestIndex = 0;
            double closestDistance = double.MaxValue;

            for (int i = 0; i < project.DetectedLoads.Count; i++) {
                DetectedLoad load = project.DetectedLoads[i];
                double midFrame = (load.StartFrame + load.EndFrame) / 2.0;
                double distance = Math.Abs(clickedFrame - midFrame);

                if (distance < closestDistance) {
                    closestDistance = distance;
                    closestIndex = i;
                }
            }

            LoadNumber = closestIndex + 1;
            e.Handled = true;
        }

        private void sliderTimeline_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e) {
            if (updatingLoad) return;

            double sliderValue = sliderTimeline.Value;
            int closestIndex = 0;
            double closestDistance = double.MaxValue;

            for (int i = 0; i < project.DetectedLoads.Count; i++) {
                DetectedLoad load = project.DetectedLoads[i];
                double distStart = Math.Abs(sliderValue - load.StartFrame);
                double distEnd = Math.Abs(sliderValue - load.EndFrame);
                double distance = Math.Min(distStart, distEnd);

                if (distance < closestDistance) {
                    closestDistance = distance;
                    closestIndex = i;
                }
            }

            if (closestIndex != loadIndex) LoadNumber = closestIndex + 1;
        }

        private int GetStepSizeFrames() {
            if (!Graceful.TryGetInt(txtStepSize, "adjustment step size", out int milliseconds, 1, null, false)) return 1;
            double frames = project.fps / (1000d / milliseconds);
            return Math.Max(1, (int)Math.Round(frames));
        }

        private void btnBack_Click(object sender, RoutedEventArgs e) => LoadNumber--;

        private void btnForward_Click(object sender, RoutedEventArgs e) => LoadNumber++;

        private void btnStartFrameBackFar_Click(object sender, RoutedEventArgs e) => StartFrame -= GetStepSizeFrames();

        private void btnStartFrameBack_Click(object sender, RoutedEventArgs e) => StartFrame--;

        private void btnStartFrameForward_Click(object sender, RoutedEventArgs e) => StartFrame++;

        private void btnStartFrameForwardFar_Click(object sender, RoutedEventArgs e) => StartFrame += GetStepSizeFrames();

        private void btnEndFrameBackFar_Click(object sender, RoutedEventArgs e) => EndFrame -= GetStepSizeFrames();

        private void btnEndFrameBack_Click(object sender, RoutedEventArgs e) => EndFrame--;

        private void btnEndFrameForward_Click(object sender, RoutedEventArgs e) => EndFrame++;

        private void btnEndFrameForwardFar_Click(object sender, RoutedEventArgs e) => EndFrame += GetStepSizeFrames();

        private void btnDLoadAdd_Click(object sender, RoutedEventArgs e) {
            int activeStart = project.DetectedLoads[loadIndex].StartFrame;
            var load = new DetectedLoad(0, activeStart, activeStart);
            project.DetectedLoads.Add(load);
            UpdateDetectedLoads(load);
        }

        private void btnDLoadNumber_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is DetectedLoad load) LoadNumber = load.Number;
        }

        private void btnDLoadDelete_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is not DetectedLoad load) return;

            project.DetectedLoads.Remove(load);

            if (project.DetectedLoads.Count == 0) project.DetectedLoads.Add(new DetectedLoad(0, 1, 1));

            if (load.Number == LoadNumber) LoadNumber--;

            UpdateDetectedLoads();
        }

        private void btnRemoveLoad_Click(object sender, RoutedEventArgs e) {
            project.DetectedLoads.RemoveAt(loadIndex);

            if (project.DetectedLoads.Count == 0) project.DetectedLoads.Add(new DetectedLoad(0, 1, 1));

            LoadNumber--;

            UpdateDetectedLoads();
        }

        private void btnToggleRight_Click(object sender, RoutedEventArgs e) =>
            SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);

        private void SetRightPanelCollapsed(bool collapsed) {
            if (collapsed) {
                gridRight.Visibility = Visibility.Collapsed;
                colRight.Width = GridLength.Auto;
                colRight.MinWidth = 0;
                splitterRight.Visibility = Visibility.Collapsed;
                colSplitter.Width = new GridLength(0);
                btnToggleRight.Content = "◄";
                Grid.SetColumn(btnToggleRight, 0);
                btnToggleRight.HorizontalAlignment = HorizontalAlignment.Right;
                txtDetectedLoadsHeader.Margin = new Thickness(0);
                return;
            }

            gridRight.Visibility = Visibility.Visible;
            colRight.MinWidth = 200;
            colRight.Width = new GridLength(350);
            splitterRight.Visibility = Visibility.Visible;
            colSplitter.Width = GridLength.Auto;
            btnToggleRight.Content = "►";
            Grid.SetColumn(btnToggleRight, 2);
            btnToggleRight.HorizontalAlignment = HorizontalAlignment.Left;
            txtDetectedLoadsHeader.Margin = new Thickness(14, 0, 0, 0);
        }

        private void btnMainWindow_Click(object sender, RoutedEventArgs e) {
            returningToMainWindow = true;
            SaveSettings();
            mainWindow.UpdateDetectedLoads();
            mainWindow.Left = Left;
            mainWindow.Top = Top;
            mainWindow.Height = Height;
            mainWindow.Width = Width;
            mainWindow.WindowState = WindowState;
            mainWindow.Show();
            Close();
        }

        private void SaveSettings() {
            if (!Graceful.TryGetInt(txtStepSize, "adjustment step size", out int stepSize, 1)) return;

            Settings.Default.LargeAdjustmentStepSize = stepSize;

            try {
                Settings.Default.Save();
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to save load-check settings.", "Warning", ex);
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e) {
            diffComputeCts?.Cancel();
            diffComputeCts?.Dispose();
            diffComputeCts = null;

            if (returningToMainWindow) {
                frameReader?.Dispose();
                frameReader = null;
                return;
            }

            mainWindow.Close();

            if (mainWindow.IsVisible) { e.Cancel = true; return; }

            frameReader?.Dispose();
            frameReader = null;
            SaveSettings();
        }

        private void TextBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Enter || sender is not TextBox textBox) return;

            BindingExpression binding = textBox.GetBindingExpression(TextBox.TextProperty);
            binding?.UpdateSource();
            e.Handled = true;
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e) {
            if (e.OriginalSource is TextBox) return;

            switch (e.Key) {
                case Key.OemCloseBrackets:
                    SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);
                    e.Handled = true;
                    break;
            }
        }

        private void ComputeFrameDifferencesAsync() {
            if (project.videoPath == null) return;

            diffComputeCts = CtsHelper.ReplaceCts(diffComputeCts);

            TimelineRenderer.RunFrameDiffAsync(project.videoPath, project.fps, project.totalFrames, diffComputeCts, (s, _) => {
                frameDifferences = s;
                TimelineRenderer.DrawDiffGraph(timelineCtx, frameDifferences);
            });
        }

        protected void OnPropertyChanged(string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
