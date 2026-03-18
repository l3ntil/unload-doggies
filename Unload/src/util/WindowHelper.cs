using System.Windows;

namespace unload {
    internal static class WindowHelper {
        internal static void CenterOnOwner(Window child) {
            if (child.Owner == null) return;
            child.Left = child.Owner.Left + (child.Owner.Width - child.ActualWidth) / 2;
            child.Top = child.Owner.Top + (child.Owner.Height - child.ActualHeight) / 2;
        }
    }
}
