using System.Threading;

namespace unload {
    internal static class CtsHelper {
        internal static CancellationTokenSource ReplaceCts(CancellationTokenSource? old) {
            old?.Cancel();
            old?.Dispose();
            return new CancellationTokenSource();
        }
    }
}
