using System;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Input;

namespace unload {
    public static class TextBoxValidator {
        private static readonly Regex IntegerRegex = new("[^0-9]+");
        private static readonly Regex DoubleRegex = new("[^0-9.,]+");

        public static void ClampInteger(TextBox textBox, int minValue, int maxValue, string formatting = "") {
            if (!string.IsNullOrEmpty(textBox.Text)) {
                int value = Math.Clamp(int.Parse(textBox.Text), minValue, maxValue);
                textBox.Text = value.ToString(formatting);
            }
        }

        public static void ClampDouble(TextBox textBox, double minValue, double maxValue, string formatting = "") {
            if (!string.IsNullOrEmpty(textBox.Text)) {
                double value = Math.Clamp(double.Parse(textBox.Text), minValue, maxValue);
                textBox.Text = value.ToString(formatting);
            }
        }

        public static void ForceInteger(object sender, TextCompositionEventArgs e) =>
            e.Handled = IntegerRegex.IsMatch(e.Text);

        public static void ForceDouble(object sender, TextCompositionEventArgs e) =>
            e.Handled = DoubleRegex.IsMatch(e.Text);
    }
}
