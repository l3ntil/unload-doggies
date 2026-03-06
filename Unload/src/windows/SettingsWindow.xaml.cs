using System;
using System.Windows;

namespace unload {
    public partial class SettingsWindow : Window {
        private readonly MainWindow mainWindow;

        public SettingsWindow(MainWindow _mainWindow) {
            Owner = _mainWindow;
            mainWindow = _mainWindow;

            InitializeComponent();

            txtStepSize.Text = mainWindow.stepSize.ToString();
            txtStepSize.PreviewTextInput += TextBoxValidator.ForceInteger;
            cbxSnapLoads.IsChecked = mainWindow.snapToDetectedLoads;
            cbxScrollToCurrentLoad.IsChecked = mainWindow.scrollToCurrentLoad;
            cbxSaveLoadDetectionSettings.IsChecked = mainWindow.saveLoadDetectionSettings;

            Owner.LocationChanged += new EventHandler(OnOwnerMoves);
        }

        private void OnOwnerMoves(object? sender, EventArgs e) {
            Left = Owner.Left + (Owner.Width - ActualWidth) / 2;
            Top = Owner.Top + (Owner.Height - ActualHeight) / 2;
        }

        private void btnApply_Click(object sender, RoutedEventArgs e) {
            if (!Graceful.TryGetInt(txtStepSize, "fast forward step size", out int newStepSize, 1)) {
                return;
            }

            mainWindow.stepSize = newStepSize;
            mainWindow.snapToDetectedLoads = cbxSnapLoads.IsChecked ?? true;
            mainWindow.scrollToCurrentLoad = cbxScrollToCurrentLoad.IsChecked ?? true;
            mainWindow.saveLoadDetectionSettings = cbxSaveLoadDetectionSettings.IsChecked ?? false;
            mainWindow.ApplySettingsChanged();

            Close();
        }

        private void btnCancel_Click(object sender, RoutedEventArgs e) {
            Close();
        }
    }
}
