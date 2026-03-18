using System;
using System.IO;
using System.Runtime.InteropServices;
using FFMediaToolkit;

namespace unload {
    public static class VideoProcessor {
        private const string FFMPEG_PATH = "ffmpeg";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int AddDllDirectory(string newDirectory);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetDefaultDllDirectories(int directoryFlags);

        private const int LOAD_LIBRARY_SEARCH_DEFAULT_DIRS = 0x00001000;

        private static bool _initialized;

        public static void SetFFMpegPath() {
            if (_initialized) return;

            string fullPath = Path.Combine(AppContext.BaseDirectory, FFMPEG_PATH);

            // Add the ffmpeg subdirectory to the DLL search path.
            SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
            AddDllDirectory(fullPath);

            FFmpegLoader.FFmpegPath = fullPath;

            // Load native libraries eagerly to surface missing-DLL errors early.
            try {
                FFmpegLoader.LoadFFmpeg();
                _initialized = true;
            }
            catch (Exception ex) {
                string[] dlls = Directory.Exists(fullPath)
                    ? Directory.GetFiles(fullPath, "*.dll")
                    : Array.Empty<string>();
                string found = dlls.Length > 0
                    ? string.Join(", ", Array.ConvertAll(dlls, Path.GetFileName))
                    : "(none)";

                throw new DllNotFoundException(
                    $"FFmpeg load failed.\n\nPath: {fullPath}\nExists: {Directory.Exists(fullPath)}\nDLLs found: {found}\n\nError: {ex.GetType().Name}: {ex.Message}",
                    ex);
            }
        }
    }
}
