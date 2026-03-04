using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Windows;
using Xabe.FFmpeg;

namespace unload
{
    public partial class ConvertWindow : Window
    {
        private readonly StartWindow startWindow;
        private readonly string filePath;
        private readonly string targetDirectory;

        private TimeSpan fileDuration;
        private double fileFramerate;
        private readonly Action onFinished;

        public ConvertWindow(StartWindow _startWindow, string _filePath, string _targetDirectory, Action _onFinished)
        {
            // Remember file info
            Owner = _startWindow;
            Owner.LocationChanged += new EventHandler(OnOwnerMoves);

            startWindow = _startWindow;
            filePath = _filePath;
            targetDirectory = _targetDirectory;
            onFinished = _onFinished;

            InitializeComponent();

            // Bind text validation methods to text boxes
            txtEndTimeH.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndTimeM.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndTimeS.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndTimeMS.PreviewTextInput += TextBoxValidator.ForceInteger;

            txtStartTimeH.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartTimeM.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartTimeS.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartTimeMS.PreviewTextInput += TextBoxValidator.ForceInteger;

            txtFrameWidth.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtFrameHeight.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtFramesPerSecond.PreviewTextInput += TextBoxValidator.ForceDouble;
        }

        // Sets default values from video and shows the window
        public async void GetVideoInfoAndShow()
        {
            try
            {
                tblFilePath.Text = filePath;
                tblOutputFolderPath.Text = targetDirectory;

                // Reads video file info
                IMediaInfo info = await FFmpeg.GetMediaInfo(filePath);
                IVideoStream? stream = info.VideoStreams.FirstOrDefault();
                if (stream == null) throw new InvalidOperationException("The selected file contains no video streams.");

                fileFramerate = stream.Framerate;
                txtFramesPerSecond.Text = fileFramerate.ToString();

                fileDuration = stream.Duration;

                // Shows and formats times
                txtEndTimeH.Text = $"{fileDuration.Hours:00}";
                txtEndTimeM.Text = $"{fileDuration.Minutes:00}";
                txtEndTimeS.Text = $"{fileDuration.Seconds:00}";
                txtEndTimeMS.Text = $"{fileDuration.Milliseconds:000}";

                Show();
            }
            catch (Exception ex)
            {
                startWindow.gridContainer.IsEnabled = true;
                Graceful.ShowWarning(
                    "Failed to read video information. Make sure the file is valid and FFmpeg is configured correctly.",
                    "Error",
                    ex);
                Close();
            }
        }

        // Reads user start time values and returns it as a timespan
        private bool TryGetStartTime(out TimeSpan value, bool showMessage = true)
        {
            value = TimeSpan.Zero;

            if (!Graceful.TryGetInt(txtStartTimeH, "start time hours", out int hours, 0, null, showMessage) ||
                !Graceful.TryGetInt(txtStartTimeM, "start time minutes", out int minutes, 0, 59, showMessage) ||
                !Graceful.TryGetInt(txtStartTimeS, "start time seconds", out int seconds, 0, 59, showMessage) ||
                !Graceful.TryGetInt(txtStartTimeMS, "start time milliseconds", out int milliseconds, 0, 999, showMessage))
            {
                return false;
            }

            value = new TimeSpan(0, hours, minutes, seconds, milliseconds);
            return true;
        }

        // Reads user end time values and returns it as a timespan
        private bool TryGetEndTime(out TimeSpan value, bool showMessage = true)
        {
            value = TimeSpan.Zero;

            if (!Graceful.TryGetInt(txtEndTimeH, "end time hours", out int hours, 0, null, showMessage) ||
                !Graceful.TryGetInt(txtEndTimeM, "end time minutes", out int minutes, 0, 59, showMessage) ||
                !Graceful.TryGetInt(txtEndTimeS, "end time seconds", out int seconds, 0, 59, showMessage) ||
                !Graceful.TryGetInt(txtEndTimeMS, "end time milliseconds", out int milliseconds, 0, 999, showMessage))
            {
                return false;
            }

            value = new TimeSpan(0, hours, minutes, seconds, milliseconds);
            return true;
        }

        // Ensures start time textbox values are in the right range and format
        private void ClampStartTimeValues()
        {
            if (!IsLoaded)
            {
                return;
            }

            TextBoxValidator.ClampInteger(txtStartTimeM, 0, 59, "00");
            TextBoxValidator.ClampInteger(txtStartTimeS, 0, 59, "00");
            TextBoxValidator.ClampInteger(txtStartTimeMS, 0, 999, "000");

            if (!TryGetStartTime(out TimeSpan startTime, false) || !TryGetEndTime(out TimeSpan endTime, false))
            {
                return;
            }

            // Ensure start time is not later than the total video time
            if (startTime > fileDuration)
            {
                TextBoxValidator.ClampInteger(txtStartTimeH, 0, fileDuration.Hours, "00");
                TextBoxValidator.ClampInteger(txtStartTimeM, 0, fileDuration.Minutes, "00");
                TextBoxValidator.ClampInteger(txtStartTimeS, 0, fileDuration.Seconds, "00");
                TextBoxValidator.ClampInteger(txtStartTimeMS, 0, fileDuration.Milliseconds, "000");
            }

            // Ensure start time is not later than the end time
            if (startTime > endTime)
            {
                TextBoxValidator.ClampInteger(txtStartTimeH, 0, endTime.Hours, "00");
                TextBoxValidator.ClampInteger(txtStartTimeM, 0, endTime.Minutes, "00");
                TextBoxValidator.ClampInteger(txtStartTimeS, 0, endTime.Seconds, "00");
                TextBoxValidator.ClampInteger(txtStartTimeMS, 0, endTime.Milliseconds, "000");
            }
        }

        // Ensures end time textbox values are in the right range and format
        private void ClampEndTimeValues()
        {
            if (!IsLoaded)
            {
                return;
            }

            TextBoxValidator.ClampInteger(txtEndTimeM, 0, 59);
            TextBoxValidator.ClampInteger(txtEndTimeS, 0, 59);
            TextBoxValidator.ClampInteger(txtEndTimeMS, 0, 999, "000");

            if (!TryGetStartTime(out TimeSpan startTime, false) || !TryGetEndTime(out TimeSpan endTime, false))
            {
                return;
            }

            // Ensure end time is not later than the total video time
            if (endTime > fileDuration)
            {
                TextBoxValidator.ClampInteger(txtEndTimeH, 0, fileDuration.Hours, "00");
                TextBoxValidator.ClampInteger(txtEndTimeM, 0, fileDuration.Minutes, "00");
                TextBoxValidator.ClampInteger(txtEndTimeS, 0, fileDuration.Seconds, "00");
                TextBoxValidator.ClampInteger(txtEndTimeMS, 0, fileDuration.Milliseconds, "000");
            }

            // Ensure end time is not later than start time
            if (endTime < startTime)
            {
                TextBoxValidator.ClampInteger(txtEndTimeH, startTime.Hours, fileDuration.Hours, "00");
                TextBoxValidator.ClampInteger(txtEndTimeM, startTime.Minutes, fileDuration.Minutes, "00");
                TextBoxValidator.ClampInteger(txtEndTimeS, startTime.Seconds, fileDuration.Seconds, "00");
                TextBoxValidator.ClampInteger(txtEndTimeMS, startTime.Milliseconds, fileDuration.Milliseconds, "000");
            }
        }

        private void OnOwnerMoves(object? sender, EventArgs e)
        {
            Left = Owner.Left + (Owner.Width - ActualWidth) / 2;
            Top = Owner.Top + (Owner.Height - ActualHeight) / 2;
        }

        private void btnConvert_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Check if _frames directory exists, otherwise create it
                if (Directory.Exists(targetDirectory))
                {
                    Directory.Delete(targetDirectory, true);
                }

                Directory.CreateDirectory(targetDirectory);

                // Get user conversion settings
                if (!TryGetStartTime(out TimeSpan startTime) ||
                    !TryGetEndTime(out TimeSpan endTime) ||
                    !Graceful.TryGetInt(txtFrameWidth, "frame width", out int width, 1) ||
                    !Graceful.TryGetInt(txtFrameHeight, "frame height", out int height, 1) ||
                    !Graceful.TryGetDouble(txtFramesPerSecond, "frames per second", out double fps, 0.0001))
                {
                    return;
                }

                int expectedFrames = (int)(fps * (endTime - startTime).TotalSeconds);
                ProjectInfo info = new(Path.GetFileName(filePath), fps, expectedFrames);

                // Save project info into a file in json format
                string jsonString = JsonSerializer.Serialize(info);
                File.WriteAllText(Path.Join(targetDirectory, "project.json"), jsonString);

                // Create frames subdirectory
                string framesDirectory = Path.Join(targetDirectory, "frames");
                Directory.CreateDirectory(framesDirectory);

                // Show a progress window and hide this window
                ProgressWindow progress = new("Converting video to images", startWindow);

                progress.Show();
                Visibility = Visibility.Hidden;

                void onProgress(double percentage) => progress.percentage = percentage;

                Thread thread = new(async () =>
                {
                    bool conversionSucceeded = false;
                    bool conversionCanceled = false;
                    Exception? conversionException = null;

                    try
                    {
                        await VideoProcessor.ConvertToImageSequence(filePath, framesDirectory, startTime, endTime, width,
                            height, fps, progress.cts, onProgress);
                        conversionSucceeded = true;
                    }
                    catch (OperationCanceledException)
                    {
                        conversionCanceled = true;
                    }
                    catch (Exception ex)
                    {
                        conversionException = ex;
                    }

                    Dispatcher.Invoke(() =>
                    {
                        progress.cts.Dispose();
                        if (progress.IsVisible)
                        {
                            progress.Close();
                        }

                        if (conversionSucceeded)
                        {
                            Close();
                            onFinished();
                            return;
                        }

                        Visibility = Visibility.Visible;

                        if (!conversionCanceled && conversionException != null)
                        {
                            Graceful.ShowWarning(
                                "Failed to convert the video to frames. Please adjust settings and try again.",
                                "Error",
                                conversionException);
                        }
                    });
                });

                thread.IsBackground = true;
                thread.Start();
            }
            catch (Exception ex)
            {
                Graceful.ShowWarning(
                    "Couldn't start conversion. Please verify the selected settings and output directory.",
                    "Error",
                    ex);
            }
        }

        // Closes the conversion window and re-enables the main window
        private void btnCancel_Click(object sender, RoutedEventArgs e)
        {
            startWindow.gridContainer.IsEnabled = true;
            Close();
        }

        // Ensure end time hours isn't empty and that the values are in the proper range
        private void txtEndTimeH_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtEndTimeH.Text))
            {
                txtEndTimeH.Text = "00";
            }
            ClampEndTimeValues();
        }

        // Ensure end time minutes isn't empty and that the values are in the proper range
        private void txtEndTimeM_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtEndTimeM.Text))
            {
                txtEndTimeM.Text = "00";
            }
            ClampEndTimeValues();
        }

        // Ensure end time seconds isn't empty and that the values are in the proper range
        private void txtEndTimeS_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtEndTimeS.Text))
            {
                txtEndTimeS.Text = "00";
            }
            ClampEndTimeValues();
        }

        // Ensure end time milliseconds isn't empty and that the values are in the proper range
        private void txtEndTimeMS_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtEndTimeMS.Text))
            {
                txtEndTimeMS.Text = "000";
            }
            ClampStartTimeValues();
        }

        // Ensure start time hours isn't empty and that the values are in the proper range
        private void txtStartTimeH_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtStartTimeH.Text))
            {
                txtStartTimeH.Text = "00";
            }
            ClampStartTimeValues();
        }

        // Ensure start time minutes isn't empty and that the values are in the proper range
        private void txtStartTimeM_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtStartTimeM.Text))
            {
                txtStartTimeM.Text = "00";
            }
            ClampStartTimeValues();
        }

        // Ensure start time seconds isn't empty and that the values are in the proper range
        private void txtStartTimeS_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtStartTimeS.Text))
            {
                txtStartTimeS.Text = "00";
            }
            ClampStartTimeValues();
        }

        // Ensure start milliseconds isn't empty and that the values are in the proper range
        private void txtStartTimeMS_LostFocus(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(txtStartTimeMS.Text))
            {
                txtStartTimeMS.Text = "000";
            }
            ClampStartTimeValues();
        }

        // Ensure picked framerate isn't higher than the video framerate
        private void txtFramesPerSecond_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!Graceful.TryGetDouble(txtFramesPerSecond, "frames per second", out double fps, 0.0001))
            {
                return;
            }

            if (fps > fileFramerate)
            {
                txtFramesPerSecond.Text = fileFramerate.ToString();
            }
        }
    }
}
