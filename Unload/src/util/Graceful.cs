using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace unload
{
    public static class Graceful
    {
        public static void ShowWarning(string message, string title = "Warning", Exception? ex = null)
        {
            if (ex != null && !string.IsNullOrWhiteSpace(ex.Message))
            {
                message = $"{message}{Environment.NewLine}{Environment.NewLine}Details: {ex.Message}";
            }
            
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        public static bool TryGetInt(
            TextBox textBox,
            string fieldName,
            out int value,
            int? min = null,
            int? max = null,
            bool showMessage = true)
        {
            value = default;

            if (!int.TryParse(textBox.Text.Trim(), out int parsed))
            {
                if (showMessage)
                    ShowInvalidInput(textBox, $"Please enter a valid whole number for {fieldName}.");
                return false;
            }

            if (!IsInRange(parsed, min, max))
            {
                if (showMessage)
                    ShowInvalidInput(textBox, $"Please enter a value for {fieldName} {FormatRange(min, max)}.");
                return false;
            }

            value = parsed;
            return true;
        }

        public static bool TryGetDouble(
            TextBox textBox,
            string fieldName,
            out double value,
            double? min = null,
            double? max = null,
            bool showMessage = true)
        {
            value = default;

            string normalized = textBox.Text.Trim().Replace(',', '.');
            if (!double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
            {
                if (showMessage)
                {
                    ShowInvalidInput(textBox, $"Please enter a valid number for {fieldName}.");
                }

                return false;
            }

            if (!IsInRange(parsed, min, max))
            {
                if (showMessage) {
                    ShowInvalidInput(textBox, $"Please enter a value for {fieldName} {FormatRange(min, max)}.");
                }
                
                return false;
            }

            value = parsed;
            return true;
        }

        private static void ShowInvalidInput(TextBox textBox, string message)
        {
            ShowWarning(message, "Invalid Input");
            textBox.Focus();
            textBox.SelectAll();
        }

        private static bool IsInRange(double value, double? min, double? max)
        {
            return (!min.HasValue || value >= min.Value) && (!max.HasValue || value <= max.Value);
        }

        private static string FormatRange<T>(T? min, T? max) where T : struct
        {
            if (min.HasValue && max.HasValue)
                return $"between {min} and {max}";

            if (min.HasValue)
                return $"greater than or equal to {min}";

            if (max.HasValue)
                return $"less than or equal to {max}";
            
            return "in the valid range";
        }
    }
}
