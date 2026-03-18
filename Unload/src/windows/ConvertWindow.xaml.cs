using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using FFMediaToolkit.Decoding;

namespace unload {
    public partial class ConvertWindow : Window {
        private readonly StartWindow startWindow;
        private readonly string filePath;
        private readonly string projectFilePath;

        private TimeSpan fileDuration;
        private readonly Action onFinished;

        public ConvertWindow(StartWindow _startWindow, string _filePath, string _projectFilePath, Action _onFinished) {
            Owner = _startWindow;
            Owner.LocationChanged += OnOwnerMoves;
            Closed += (s, e) => Owner.LocationChanged -= OnOwnerMoves;

            startWindow = _startWindow;
            filePath = _filePath;
            projectFilePath = _projectFilePath;
            onFinished = _onFinished;

            InitializeComponent();

            txtEndTimeH.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndTimeM.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndTimeS.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtEndTimeMS.PreviewTextInput += TextBoxValidator.ForceInteger;

            txtStartTimeH.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartTimeM.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartTimeS.PreviewTextInput += TextBoxValidator.ForceInteger;
            txtStartTimeMS.PreviewTextInput += TextBoxValidator.ForceInteger;

        }

        public async void GetVideoInfoAndShow() {
            try {
                tblFilePath.Text = filePath;
                tblOutputFolderPath.Text = projectFilePath;

                fileDuration = await Task.Run(() => {
                    using var file = MediaFile.Open(filePath);
                    return file.Video.Info.Duration;
                });

                txtEndTimeH.Text = $"{fileDuration.Hours:00}";
                txtEndTimeM.Text = $"{fileDuration.Minutes:00}";
                txtEndTimeS.Text = $"{fileDuration.Seconds:00}";
                txtEndTimeMS.Text = $"{fileDuration.Milliseconds:000}";

                Show();
            }
            catch (Exception ex) {
                startWindow.gridContainer.IsEnabled = true;
                Graceful.ShowWarning(
                    "Failed to read video information. Make sure the file is valid and FFmpeg is configured correctly.",
                    "Error",
                    ex);
                Close();
            }
        }

        private bool TryGetTime(TextBox h, TextBox m, TextBox s, TextBox ms, string label, out TimeSpan value, bool showMessage = true) {
            value = TimeSpan.Zero;

            if (!Graceful.TryGetInt(h, $"{label} hours", out int hours, 0, null, showMessage) ||
                !Graceful.TryGetInt(m, $"{label} minutes", out int minutes, 0, 59, showMessage) ||
                !Graceful.TryGetInt(s, $"{label} seconds", out int seconds, 0, 59, showMessage) ||
                !Graceful.TryGetInt(ms, $"{label} milliseconds", out int milliseconds, 0, 999, showMessage)) {
                return false;
            }

            value = new TimeSpan(0, hours, minutes, seconds, milliseconds);
            return true;
        }

        private bool TryGetStartTime(out TimeSpan value, bool showMessage = true) =>
            TryGetTime(txtStartTimeH, txtStartTimeM, txtStartTimeS, txtStartTimeMS, "start time", out value, showMessage);

        private bool TryGetEndTime(out TimeSpan value, bool showMessage = true) =>
            TryGetTime(txtEndTimeH, txtEndTimeM, txtEndTimeS, txtEndTimeMS, "end time", out value, showMessage);

        private void ClampStartTimeValues() {
            if (!IsLoaded) return;

            TextBoxValidator.ClampInteger(txtStartTimeM, 0, 59, "00");
            TextBoxValidator.ClampInteger(txtStartTimeS, 0, 59, "00");
            TextBoxValidator.ClampInteger(txtStartTimeMS, 0, 999, "000");

            if (!TryGetStartTime(out TimeSpan startTime, false) || !TryGetEndTime(out TimeSpan endTime, false)) return;

            if (startTime > fileDuration) {
                TextBoxValidator.ClampInteger(txtStartTimeH, 0, fileDuration.Hours, "00");
                TextBoxValidator.ClampInteger(txtStartTimeM, 0, fileDuration.Minutes, "00");
                TextBoxValidator.ClampInteger(txtStartTimeS, 0, fileDuration.Seconds, "00");
                TextBoxValidator.ClampInteger(txtStartTimeMS, 0, fileDuration.Milliseconds, "000");
            }

            if (startTime > endTime) {
                TextBoxValidator.ClampInteger(txtStartTimeH, 0, endTime.Hours, "00");
                TextBoxValidator.ClampInteger(txtStartTimeM, 0, endTime.Minutes, "00");
                TextBoxValidator.ClampInteger(txtStartTimeS, 0, endTime.Seconds, "00");
                TextBoxValidator.ClampInteger(txtStartTimeMS, 0, endTime.Milliseconds, "000");
            }
        }

        private void ClampEndTimeValues() {
            if (!IsLoaded) return;

            TextBoxValidator.ClampInteger(txtEndTimeM, 0, 59);
            TextBoxValidator.ClampInteger(txtEndTimeS, 0, 59);
            TextBoxValidator.ClampInteger(txtEndTimeMS, 0, 999, "000");

            if (!TryGetStartTime(out TimeSpan startTime, false) || !TryGetEndTime(out TimeSpan endTime, false)) return;

            if (endTime > fileDuration) {
                TextBoxValidator.ClampInteger(txtEndTimeH, 0, fileDuration.Hours, "00");
                TextBoxValidator.ClampInteger(txtEndTimeM, 0, fileDuration.Minutes, "00");
                TextBoxValidator.ClampInteger(txtEndTimeS, 0, fileDuration.Seconds, "00");
                TextBoxValidator.ClampInteger(txtEndTimeMS, 0, fileDuration.Milliseconds, "000");
            }

            if (endTime < startTime) {
                TextBoxValidator.ClampInteger(txtEndTimeH, startTime.Hours, fileDuration.Hours, "00");
                TextBoxValidator.ClampInteger(txtEndTimeM, startTime.Minutes, fileDuration.Minutes, "00");
                TextBoxValidator.ClampInteger(txtEndTimeS, startTime.Seconds, fileDuration.Seconds, "00");
                TextBoxValidator.ClampInteger(txtEndTimeMS, startTime.Milliseconds, fileDuration.Milliseconds, "000");
            }
        }

        private void OnOwnerMoves(object? sender, EventArgs e) => WindowHelper.CenterOnOwner(this);

        private int GetTargetWidth() => cmbResolution.SelectedIndex switch {
            1 => 1280,
            2 => 854,
            3 => 640,
            _ => 0,
        };

        private int GetTargetFps() => cmbFps.SelectedIndex switch {
            1 => 30,
            2 => 15,
            _ => 0,
        };

        private void SetInputsEnabled(bool enabled) {
            gridStartTime.IsEnabled = enabled;
            gridEndTime.IsEnabled = enabled;
            cmbResolution.IsEnabled = enabled;
            cmbFps.IsEnabled = enabled;
            btnConvert.IsEnabled = enabled;
            btnCancel.IsEnabled = enabled;
        }

        private async void btnConvert_Click(object sender, RoutedEventArgs e) {
            try {
                if (!TryGetStartTime(out TimeSpan startTime) ||
                    !TryGetEndTime(out TimeSpan endTime)) {
                    return;
                }

                int targetWidth = GetTargetWidth();
                int targetFps = GetTargetFps();

                SetInputsEnabled(false);
                pnlProgress.Visibility = Visibility.Visible;

                string tempPath = Path.Combine(Path.GetTempPath(), $"unload_{Guid.NewGuid()}.avi");

                // Encode video.
                lblConvertStatus.Content = "Encoding video...";
                var encodeProgress = new Progress<double>(pct => prgConvert.Value = pct);
                await VideoEncoder.EncodeAsync(filePath, tempPath, startTime, endTime,
                    targetFps, targetWidth, encodeProgress, CancellationToken.None);

                // Read info from encoded temp file.
                var (fps, width, height) = await Task.Run(() => {
                    using var file = MediaFile.Open(tempPath);
                    var info = file.Video.Info;
                    return (info.AvgFrameRate, info.FrameSize.Width, info.FrameSize.Height);
                });

                int expectedFrames = (int)(fps * (endTime - startTime).TotalSeconds);

                if (File.Exists(projectFilePath)) File.Delete(projectFilePath);

                lblConvertStatus.Content = "Writing project file...";

                using (var outStream = new FileStream(projectFilePath, FileMode.Create, FileAccess.Write, FileShare.None)) {
                    using var tempStream = new FileStream(tempPath, FileMode.Open, FileAccess.Read);
                    await tempStream.CopyToAsync(outStream);

                    var proto = new UnloadProject {
                        FileName = Path.GetFileName(filePath),
                        Fps = fps,
                        ExpectedFrames = expectedFrames,
                        VideoPath = "",
                        FrameWidth = width,
                        FrameHeight = height,
                        HasEmbeddedVideo = true,
                    };

                    Project.WriteMetadataAndFooter(outStream, proto);
                }

                File.Delete(tempPath);
                Close();
                onFinished();
            }
            catch (Exception ex) {
                SetInputsEnabled(true);
                pnlProgress.Visibility = Visibility.Collapsed;
                Graceful.ShowWarning(
                    "Couldn't open the video. Please verify the selected settings and output directory.",
                    "Error",
                    ex);
            }
        }

        private void btnCancel_Click(object sender, RoutedEventArgs e) {
            startWindow.gridContainer.IsEnabled = true;
            Close();
        }

        private void txtEndTimeH_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtEndTimeH.Text)) txtEndTimeH.Text = "00";

            ClampEndTimeValues();
        }

        private void txtEndTimeM_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtEndTimeM.Text)) txtEndTimeM.Text = "00";

            ClampEndTimeValues();
        }

        private void txtEndTimeS_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtEndTimeS.Text)) txtEndTimeS.Text = "00";

            ClampEndTimeValues();
        }

        private void txtEndTimeMS_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtEndTimeMS.Text)) txtEndTimeMS.Text = "000";

            ClampStartTimeValues();
        }

        private void txtStartTimeH_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtStartTimeH.Text)) txtStartTimeH.Text = "00";

            ClampStartTimeValues();
        }

        private void txtStartTimeM_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtStartTimeM.Text)) txtStartTimeM.Text = "00";

            ClampStartTimeValues();
        }

        private void txtStartTimeS_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtStartTimeS.Text)) txtStartTimeS.Text = "00";

            ClampStartTimeValues();
        }

        private void txtStartTimeMS_LostFocus(object sender, RoutedEventArgs e) {
            if (string.IsNullOrEmpty(txtStartTimeMS.Text)) txtStartTimeMS.Text = "000";

            ClampStartTimeValues();
        }

    }
}
