using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Microsoft.Win32;
using Newtonsoft.Json;
using unload.Properties;

namespace unload
{
    public partial class StartWindow : Window
    {
        private class PreviousVideo
        {
            public string FileName { get; set; }
            public string ProjectDirectory { get; set; }
            public DateTime LastOpened { get; set; }

            public PreviousVideo(string fileName, string projectDirectory, DateTime lastOpened)
            {
                FileName = fileName;
                ProjectDirectory = projectDirectory;
                LastOpened = lastOpened;
            }
        }

        public string? workingDirectory;

        private ObservableCollection<PreviousVideo> previousVideos = new();

        public StartWindow()
        {
            InitializeComponent();

            Title += $" {FileVersionInfo.GetVersionInfo(Assembly.GetExecutingAssembly().Location).ProductVersion}";

            try
            {
                VideoProcessor.SetFFMpegPath();
            }
            catch
            {
                string message = "Failed to initialize FFMpeg. Make sure ffmpeg.exe and ffprobe.exe are located in the ffmpeg folder of this application.";
                MessageBox.Show(message, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                Application.Current.Shutdown();
                return;
            }

            try
            {
                PreviousVideo[]? previousVideosArray = JsonConvert.DeserializeObject<PreviousVideo[]>(Settings.Default.PreviousVideos);
                previousVideos = new(previousVideosArray ?? Array.Empty<PreviousVideo>());
            }
            catch (Exception ex)
            {
                previousVideos = new();
                try
                {
                    Settings.Default.PreviousVideos = "[]";
                    Settings.Default.Save();
                }
                catch
                {
                    // Keep running with an empty in-memory list even if settings persistence fails.
                }

                Graceful.ShowWarning(
                    "Your recent videos list was corrupted and has been reset.",
                    "Warning",
                    ex);
            }

            if (previousVideos.Count > 0)
            {
                lbxPreviousVideos.ItemsSource = previousVideos;
            }
            else
            {
                lbxPreviousVideos.Visibility = Visibility.Hidden;
                lblNoPreviousVideos.Visibility = Visibility.Visible;
            }

            workingDirectory = string.IsNullOrWhiteSpace(Settings.Default.WorkingDirectory)
                ? null
                : Settings.Default.WorkingDirectory;
        }

        public void LoadProject(string projectDirectory)
        {
            string infoPath = Path.Join(projectDirectory, "project.json");

            // Check if project info file can be found
            if (!File.Exists(infoPath))
            {
                string message = "Couldn't find \"project.json\" in project folder. Please convert the video again.";
                MessageBox.Show(message, "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);

                return;
            }

            ProjectInfo? info;
            try
            {
                string jsonString = File.ReadAllText(infoPath);
                info = JsonConvert.DeserializeObject<ProjectInfo>(jsonString);
            }
            catch (Exception ex)
            {
                Graceful.ShowWarning(
                    "Couldn't read \"project.json\" in the project folder. Please convert the video again.",
                    "Warning",
                    ex);
                return;
            }

            // Check if project info contains data
            if (info == null)
            {
                string message = "Couldn't read \"project.json\" in project folder. The file might be corrupted. Please convert the video again.";
                MessageBox.Show(message, "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);

                return;
            }

            string fileName = info.FileName;
            double fps = info.FPS;
            int totalFrames = info.ExpectedFrames;

            string framesDirectory = Path.Join(projectDirectory, "frames");

            // Check if the same amount of converted images are found as the video has frames (1 missing or 1 extra seems normal)
            if (!File.Exists(Path.Join(framesDirectory, (totalFrames - 1).ToString() + ".jpg")))
            {
                string message = "Warning, fewer converted frames are found than expected. This could mean that the video has dropped frames.";
                MessageBox.Show(message, "Warning", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            try
            {
                totalFrames = Directory.GetFiles(framesDirectory, "*.jpg").Length;
            }
            catch (Exception ex)
            {
                Graceful.ShowWarning(
                    "Couldn't read frame images in the project's frames folder.",
                    "Warning",
                    ex);
                return;
            }

            if (fileName != null)
            {
                // Add to previously opened videos then sort and save them
                PreviousVideo? existing = previousVideos.FirstOrDefault(i => i.FileName == fileName);

                if (existing != null)
                {
                    existing.LastOpened = DateTime.Now;
                }
                else
                {
                    PreviousVideo previousVideo = new(fileName, projectDirectory, DateTime.Now);
                    previousVideos.Add(previousVideo);
                }

                previousVideos = new(previousVideos.OrderByDescending(i => i.LastOpened).Take(5).ToList());

                try
                {
                    Settings.Default.PreviousVideos = JsonConvert.SerializeObject(previousVideos);
                    Settings.Default.Save();
                }
                catch (Exception ex)
                {
                    Graceful.ShowWarning(
                        "Project opened, but the recent videos list couldn't be updated.",
                        "Warning",
                        ex);
                }
            }

            // Create the project and start the main window
            Project project = new(projectDirectory, fileName ?? "Unkown", totalFrames, fps);

            MainWindow mainWindow = new(project);
            mainWindow.Show();
            Close();
        }

        private void btnLoad_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dialog = new();
            dialog.Filter = "Unload Supported Formats|*.3g2;*.3gp;*.3gp2;*.asf;*.avi;*.dvrms;*.flv;*.h261;*.h263;*.h264;*.m2t;" +
                "*.m2ts;*.m4v;*.mkv;*.mod;*.mov;*.mp4;*.mpg;*.mxf;*.webm;*.wmv;*.xmv;project.json;";

            if (dialog.ShowDialog() == true)
            {
                string? projectDirectory;

                if (dialog.SafeFileName == "project.json")
                {
                    projectDirectory = Path.GetDirectoryName(dialog.FileName);
                }
                else
                {
                    string? fileDirectory = Path.GetDirectoryName(dialog.FileName);
                    projectDirectory = Path.Join(workingDirectory ?? fileDirectory,
                        RemoveSymbols(dialog.SafeFileName));
                }

                if (projectDirectory == null || !Directory.Exists(projectDirectory))
                {
                    MessageBox.Show(
                        "No project folder accompanying this video found. Convert the video first.",
                        "Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                LoadProject(projectDirectory);
            }
        }

        private void btnConvert_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dialog = new();
            dialog.Filter = "Unload Supported Formats|*.3g2;*.3gp;*.3gp2;*.asf;*.avi;*.dvrms;*.flv;*.h261;*.h263;*.h264;*.m2t;" +
                "*.m2ts;*.m4v;*.mkv;*.mod;*.mov;*.mp4;*.mpg;*.mxf;*.webm;*.wmv;*.xmv;";

            if (dialog.ShowDialog() == true)
            {
                // Create project folder to store the image sequence, omitting illegal symbols
                string? fileDirectory = Path.GetDirectoryName(dialog.FileName);

                string projectDirectory = Path.Join(workingDirectory ?? fileDirectory,
                    RemoveSymbols(dialog.SafeFileName));

                if (!Directory.Exists(projectDirectory))
                {
                    try
                    {
                        Directory.CreateDirectory(projectDirectory);
                    }
                    catch (Exception ex)
                    {
                        Graceful.ShowWarning(
                            "Couldn't create the project directory. Check permissions and path settings.",
                            "Error",
                            ex);
                        return;
                    }
                }

                void onFinished()
                {
                    gridContainer.IsEnabled = true;
                    LoadProject(projectDirectory);
                }

                gridContainer.IsEnabled = false;
                ConvertWindow convertWindow = new(this, dialog.FileName, projectDirectory, onFinished);
                convertWindow.GetVideoInfoAndShow();
            }
        }

        private void btnStartSettings_Click(object sender, RoutedEventArgs e)
        {
            StartSettingsWindow startSettingsWindow = new(this, workingDirectory);
            startSettingsWindow.Show();
            gridContainer.IsEnabled = false;
        }

        private void btnPreviousVideoLoad_Click(object sender, RoutedEventArgs e)
        {
            Button cmd = (Button)sender;
            if (cmd.DataContext is PreviousVideo previousVideo)
            {
                if (!Directory.Exists(previousVideo.ProjectDirectory))
                {
                    MessageBox.Show(
                        $"{previousVideo.ProjectDirectory} not found. The working directory might have changed or the project folder " +
                        $"could have been moved or deleted.",
                        "Error",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                LoadProject(previousVideo.ProjectDirectory);
            }
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo("cmd", $"/c start {e.Uri.AbsoluteUri}") { CreateNoWindow = true });
            }
            catch (Exception ex)
            {
                Graceful.ShowWarning(
                    $"Couldn't open this link automatically:{Environment.NewLine}{e.Uri.AbsoluteUri}",
                    "Warning",
                    ex);
            }

            e.Handled = true;
        }

        // Removes symbols that conflict with FFmpeg arguments
        private static string RemoveSymbols(string path)
        {
            return Regex.Replace(path, @"[^0-9a-zA-Z\/\\:]+", "");
        }
    }
}
