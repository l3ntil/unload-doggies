using System.Diagnostics;
using System.Reflection;

namespace unload {
    internal static class AppVersion {
        public static string TitleVersion { get; } = GetTitleVersion();

        private static string GetTitleVersion() {
            Assembly assembly = Assembly.GetExecutingAssembly();
            string? informationalVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;

            if (!string.IsNullOrWhiteSpace(informationalVersion)) {
                return informationalVersion;
            }

            string? productVersion = FileVersionInfo.GetVersionInfo(assembly.Location).ProductVersion;
            if (!string.IsNullOrWhiteSpace(productVersion)) {
                return productVersion;
            }

            return assembly.GetName().Version?.ToString() ?? "unknown";
        }
    }
}
