using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace unload {
    public static class LoadHighlighter {
        public static readonly SolidColorBrush HighlightBrush =
            new(Color.FromArgb(40, 233, 163, 23));

        public static void HighlightItem(ItemsControl list, int index, bool highlight) {
            var container = list.ItemContainerGenerator.ContainerFromIndex(index) as ContentPresenter;
            if (container == null) return;

            if (VisualTreeHelper.GetChildrenCount(container) > 0 &&
                VisualTreeHelper.GetChild(container, 0) is Border border) {
                border.Background = highlight ? HighlightBrush : null;
            }
        }
    }
}
