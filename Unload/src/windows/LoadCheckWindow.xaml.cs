using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using unload.Properties;
using Rectangle = System.Windows.Shapes.Rectangle;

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

        private readonly int largeStepSize = 100;
        private readonly HashSet<string> shownFrameWarnings = new();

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
                startFrame = Math.Clamp(value, 1, project.totalFrames);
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
                endFrame = project.ClampEndFrame(loadIndex, value);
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

        public LoadCheckWindow(Project _project, MainWindow _mainWindow) {
            project = _project;
            mainWindow = _mainWindow;

            Owner = _mainWindow;

            InitializeComponent();
            DataContext = this;
            Title += $" - {AppVersion.TitleVersion} - Load Checking";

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

            canvasLoadBars.SizeChanged += (s, e) => UpdateLoadBars();

            EnsureAtLeastOneDetectedLoad(true);
            UpdateDetectedLoads();

            DetectedLoad firstLoad = project.DetectedLoads[0];
            LoadNumber = 1;
            StartFrame = firstLoad.StartFrame;
            EndFrame = firstLoad.EndFrame;
        }

        private void EnsureAtLeastOneDetectedLoad(bool showWarning) {
            if (project.DetectedLoads.Count > 0) {
                return;
            }

            project.DetectedLoads.Add(new DetectedLoad(1, 1, 1));
            loadIndex = 0;

            if (showWarning) {
                Graceful.ShowWarning(
                    "No detected loads were available. A placeholder load was created so you can continue.",
                    "Warning");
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

        private async void SetFrameImage(Image imageControl, int frameIndex, string context) {
            try {
                string path = Path.Join(project.framesDirectory, $"{frameIndex}.jpg");

                BitmapImage bitmap = await Task.Run(() => {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.UriSource = new Uri(path);
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                });

                imageControl.Source = bitmap;
            }
            catch (Exception ex) {
                imageControl.Source = null;
                WarnFrameLoadIssue(context, frameIndex, ex);
            }
        }

        private void ShowLoadScreen(int loadIndex) {
            DetectedLoad load = project.DetectedLoads[loadIndex];
            StartFrame = load.StartFrame;
            EndFrame = load.EndFrame;
        }

        private void ShowStartFrame(int frameIndex) {
            SetFrameImage(imgStartFrame, frameIndex, "load start");

            if (frameIndex > 1) {
                SetFrameImage(imgStartFrameBefore, frameIndex - 1, "frame before load start");
            } else {
                imgStartFrameBefore.Source = null;
            }
        }

        private void ShowEndFrame(int frameIndex) {
            SetFrameImage(imgEndFrame, frameIndex, "load end");

            if (frameIndex < project.totalFrames) {
                SetFrameImage(imgEndFrameAfter, frameIndex + 1, "frame after load end");
            } else {
                imgEndFrameAfter.Source = null;
            }
        }

        private void ShowLoadInfo(int frameIndex) {
            DetectedLoad load = project.DetectedLoads[frameIndex];
            int frames = load.EndFrame - load.StartFrame + 1;
            TimeSpan loadTime = TimeSpan.FromSeconds(Math.Round(frames / project.fps, 3));
            txtLoadInfo.Text = $"Frames: {frames}, Duration: {loadTime:mm\\:ss\\.fff}";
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
            UpdateLoadBars();
        }

        private static readonly SolidColorBrush loadBarBrush = new(
            (Color)ColorConverter.ConvertFromString("#E8A317"));

        private static readonly SolidColorBrush loadBarActiveBrush = new(
            (Color)ColorConverter.ConvertFromString("#FFB829"));

        private void UpdateLoadBars() {
            canvasLoadBars.Children.Clear();

            if (project.DetectedLoads.Count == 0 || project.totalFrames <= 0) return;

            double canvasWidth = canvasLoadBars.ActualWidth;
            double canvasHeight = canvasLoadBars.ActualHeight;

            if (canvasWidth <= 0 || canvasHeight <= 0) return;

            Point sliderOffset = sliderTimeline.TranslatePoint(new Point(0, 0), canvasLoadBars);

            double overlayMargin = 10;
            double overlayLeft = sliderOffset.X + overlayMargin;
            double overlayWidth = sliderTimeline.ActualWidth - 2 * overlayMargin;

            if (overlayWidth <= 0) return;

            for (int i = 0; i < project.DetectedLoads.Count; i++) {
                DetectedLoad load = project.DetectedLoads[i];

                double left = overlayLeft + (double)load.StartFrame / project.totalFrames * overlayWidth;
                double width = (double)(load.EndFrame - load.StartFrame) / project.totalFrames * overlayWidth;
                width = Math.Max(width, 2);

                var bar = new Rectangle {
                    Width = width,
                    Height = 18,
                    Fill = i == loadIndex ? loadBarActiveBrush : loadBarBrush
                };

                Canvas.SetLeft(bar, left);
                Canvas.SetTop(bar, 0);
                canvasLoadBars.Children.Add(bar);
            }
        }

        private void UpdateVideoTime(DetectedLoad load) {
            double midFrame = (load.StartFrame + load.EndFrame) / 2.0;
            TimeSpan time = TimeSpan.FromSeconds(midFrame / project.fps);
            
            txtVideoTime.Text = time.ToString(@"mm\:ss\.fff");
        }

        private void SyncSliderToCurrentLoad() {
            if (loadIndex < 0 || loadIndex >= project.DetectedLoads.Count) return;

            DetectedLoad load = project.DetectedLoads[loadIndex];
            sliderTimeline.Value = load.StartFrame;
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

            if (closestIndex != loadIndex) {
                LoadNumber = closestIndex + 1;
            }
        }

        private int GetStepSizeFrames() {
            if (!Graceful.TryGetInt(txtStepSize, "adjustment step size", out int milliseconds, 1, null, false)) {
                return 1;
            }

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
            var load = new DetectedLoad(0, 1, 1);
            project.DetectedLoads.Add(load);
            UpdateDetectedLoads(load);
        }

        private void btnDLoadNumber_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is DetectedLoad load) LoadNumber = load.Number;
        }

        private void btnDLoadDelete_Click(object sender, RoutedEventArgs e) {
            Button cmd = (Button)sender;
            if (cmd.DataContext is DetectedLoad load) {
                project.DetectedLoads.Remove(load);

                if (project.DetectedLoads.Count == 0) project.DetectedLoads.Add(new DetectedLoad(0, 1, 1));
                if (load.Number == LoadNumber) LoadNumber--;

                UpdateDetectedLoads();
            }
        }

        private void btnRemoveLoad_Click(object sender, RoutedEventArgs e) {
            project.DetectedLoads.RemoveAt(loadIndex);

            if (project.DetectedLoads.Count == 0) project.DetectedLoads.Add(new DetectedLoad(0, 1, 1));
            LoadNumber--;

            UpdateDetectedLoads();
        }

        private void btnToggleRight_Click(object sender, RoutedEventArgs e) {
            SetRightPanelCollapsed(gridRight.Visibility == Visibility.Visible);
        }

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
            colRight.Width = new GridLength(300);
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
            if (!Graceful.TryGetInt(txtStepSize, "adjustment step size", out int stepSize, 1)) {
                return;
            }

            Settings.Default.LargeAdjustmentStepSize = stepSize;

            try {
                Settings.Default.Save();
            }
            catch (Exception ex) {
                Graceful.ShowWarning("Failed to save load-check settings.", "Warning", ex);
            }
        }

        private void Window_Closing(object sender, CancelEventArgs e) {
            if (returningToMainWindow) return;

            mainWindow.Close();

            if (mainWindow.IsVisible) e.Cancel = true;
            SaveSettings();
        }

        private void TextBox_KeyDown(object sender, KeyEventArgs e) {
            if (e.Key != Key.Enter || sender is not TextBox textBox) return;

            BindingExpression binding = textBox.GetBindingExpression(TextBox.TextProperty);
            binding?.UpdateSource();
            e.Handled = true;
        }

        protected void OnPropertyChanged(string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
