using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Google.Protobuf;
using Microsoft.Win32;
using Newtonsoft.Json;
using unload.Properties;

namespace unload {
    public partial class StartWindow : Window {
        private class PreviousVideo {
            public string FileName { get; set; }
            public string ProjectFilePath { get; set; }
            public DateTime LastOpened { get; set; }

            public PreviousVideo(string fileName, string projectFilePath, DateTime lastOpened) {
                FileName = fileName;
                ProjectFilePath = projectFilePath;
                LastOpened = lastOpened;
            }
        }

        private ObservableCollection<PreviousVideo> previousVideos = new();

        public StartWindow() {
            InitializeComponent();

            Title += $" - {AppVersion.TitleVersion}";

            try {
                VideoProcessor.SetFFMpegPath();
            }
            catch (Exception ex) {
                string message = $"Failed to initialize FFmpeg.\n\n{ex.Message}";
                MessageBox.Show(message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                Application.Current.Shutdown();
                return;
            }

            try {
                PreviousVideo[]? previousVideosArray = JsonConvert.DeserializeObject<PreviousVideo[]>(Settings.Default.PreviousVideos);
                previousVideos = new(previousVideosArray ?? Array.Empty<PreviousVideo>());
            }
            catch (Exception ex) {
                previousVideos = new();
                Settings.Default.PreviousVideos = "[]";
                Settings.Default.Save();

                Graceful.ShowWarning(
                    "Your recent videos list was corrupted and has been reset.",
                    "Warning",
                    ex);
            }

            if (previousVideos.Count > 0) {
                lbxPreviousVideos.ItemsSource = previousVideos;
            } else {
                lbxPreviousVideos.Visibility = Visibility.Hidden;
                lblNoPreviousVideos.Visibility = Visibility.Visible;
            }

        }

        public void LoadProject(string projectFilePath) {
            if (!File.Exists(projectFilePath)) {
                MessageBox.Show(
                    "Couldn't find the project file. Please convert the video again.",
                    "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            
            UnloadProject? info;
            bool isMergedFormat = false;

            try {
                isMergedFormat = Project.HasUnloadFooter(projectFilePath);
            }
            catch { }

            if (isMergedFormat) {
                try {
                    info = Project.ReadProjectFromFooter(projectFilePath);
                }
                catch (Exception ex) {
                    Graceful.ShowWarning(
                        "Couldn't read the project file. Please convert the video again.",
                        "Warning",
                        ex);
                    return;
                }
            } else {
                try {
                    var bytes = File.ReadAllBytes(projectFilePath);
                    info = UnloadProject.Parser.ParseFrom(bytes);
                }
                catch (Exception ex) {
                    Graceful.ShowWarning(
                        "Couldn't read the project file. Please convert the video again.",
                        "Warning",
                        ex);
                    return;
                }
            }

            if (info == null) {
                MessageBox.Show(
                    "Couldn't read the project file. The file might be corrupted. Please convert the video again.",
                    "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string fileName = info.FileName;
            double fps = info.Fps;
            int totalFrames = info.ExpectedFrames;

            if (fileName != null) {
                PreviousVideo? existing = previousVideos.FirstOrDefault(i => i.FileName == fileName);

                if (existing != null) existing.LastOpened = DateTime.Now;
                else previousVideos.Add(new(fileName, projectFilePath, DateTime.Now));

                previousVideos = new(previousVideos.OrderByDescending(i => i.LastOpened).Take(5).ToList());

                try {
                    Settings.Default.PreviousVideos = JsonConvert.SerializeObject(previousVideos);
                    Settings.Default.Save();
                }
                catch (Exception ex) {
                    Graceful.ShowWarning(
                        "Project opened, but the recent videos list couldn't be updated.",
                        "Warning",
                        ex);
                }
            }

            string? videoPath;

            if (info.HasEmbeddedVideo) {
                videoPath = projectFilePath;
            } else {
                videoPath = info.VideoPath is { Length: > 0 } && File.Exists(info.VideoPath)
                    ? info.VideoPath
                    : null;

                if (videoPath == null) {
                    MessageBox.Show(
                        "The source video file is missing or unavailable. Please make sure the video exists at its original path.",
                        "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            int frameWidth = info.FrameWidth;
            int frameHeight = info.FrameHeight;

            Project project = new(projectFilePath, fileName ?? "Unknown", totalFrames, fps, videoPath, frameWidth, frameHeight, info.HasEmbeddedVideo);

            MainWindow mainWindow = new(project);
            mainWindow.Show();
            Close();
        }

        private void btnLoadVideo_Click(object sender, RoutedEventArgs e) {
            OpenFileDialog openDialog = new();
            openDialog.Filter = "Video Files|*.3g2;*.3gp;*.3gp2;*.asf;*.avi;*.dvrms;*.flv;*.h261;*.h263;*.h264;*.m2t;" +
                "*.m2ts;*.m4v;*.mkv;*.mod;*.mov;*.mp4;*.mpg;*.mxf;*.webm;*.wmv;*.xmv";

            if (openDialog.ShowDialog() != true) return;

            string videoFileName = Path.GetFileName(openDialog.FileName);
            string videoDir = Path.GetDirectoryName(openDialog.FileName)!;

            SaveFileDialog saveDialog = new();
            saveDialog.Filter = "Unload Project|*.unload";
            saveDialog.InitialDirectory = videoDir;
            saveDialog.FileName = videoFileName + ".unload";

            if (saveDialog.ShowDialog() != true) return;

            string projectFilePath = saveDialog.FileName;

            if (File.Exists(projectFilePath)) {
                LoadProject(projectFilePath);
                return;
            }

            void onFinished() {
                gridContainer.IsEnabled = true;
                LoadProject(projectFilePath);
            }

            gridContainer.IsEnabled = false;
            ConvertWindow convertWindow = new(this, openDialog.FileName, projectFilePath, onFinished);
            convertWindow.GetVideoInfoAndShow();
        }

        private void btnOpenProject_Click(object sender, RoutedEventArgs e) {
            OpenFileDialog dialog = new();
            dialog.Filter = "Unload Project|*.unload";

            if (dialog.ShowDialog() != true) return;

            LoadProject(dialog.FileName);
        }

        private void btnPreviousVideoLoad_Click(object sender, RoutedEventArgs e) {
            if (((Button)sender).DataContext is not PreviousVideo previousVideo) return;

            if (!File.Exists(previousVideo.ProjectFilePath)) {
                MessageBox.Show(
                    $"{previousVideo.ProjectFilePath} not found. The project file could have been moved or deleted.",
                    "Error",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            LoadProject(previousVideo.ProjectFilePath);
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e) {
            try {
                Process.Start(new ProcessStartInfo("cmd", $"/c start {e.Uri.AbsoluteUri}") { CreateNoWindow = true });
            }
            catch (Exception ex) {
                Graceful.ShowWarning(
                    $"Couldn't open this link automatically:{Environment.NewLine}{e.Uri.AbsoluteUri}",
                    "Warning",
                    ex);
            }

            e.Handled = true;
        }
    }
}
