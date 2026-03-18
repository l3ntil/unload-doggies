using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace unload {
    public static class VideoEncoder {
        public static async Task EncodeAsync(string src, string dst,
            TimeSpan start, TimeSpan end, int targetFps, int targetWidth,
            IProgress<double>? progress, CancellationToken ct) {

            string ffmpegExe = FindFfmpeg();
            double duration = (end - start).TotalSeconds;

            var filters = new System.Collections.Generic.List<string>();

            if (targetFps > 0) filters.Add($"fps={targetFps}");

            if (targetWidth > 0) filters.Add($"scale={targetWidth}:-2");

            string vf = filters.Count > 0 ? $"-vf \"{string.Join(",", filters)}\"" : "";

            string args = string.Join(" ",
                "-hide_banner",
                $"-ss {start.TotalSeconds.ToString(CultureInfo.InvariantCulture)}",
                $"-i \"{src}\"",
                $"-t {duration.ToString(CultureInfo.InvariantCulture)}",
                vf,
                "-c:v mjpeg -q:v 5 -c:a pcm_s16le",
                "-progress pipe:1",
                "-y",
                $"\"{dst}\"");

            using var proc = new Process();
            proc.StartInfo = new ProcessStartInfo {
                FileName = ffmpegExe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            proc.Start();
            _ = proc.StandardError.ReadToEndAsync();

            double totalUs = duration * 1_000_000;
            string? line;

            while ((line = await proc.StandardOutput.ReadLineAsync()) != null) {
                if (ct.IsCancellationRequested) break;

                if (line.StartsWith("out_time_us=", StringComparison.Ordinal)) {
                    if (long.TryParse(line.AsSpan(12), out long us) && totalUs > 0) {
                        progress?.Report(Math.Min(us / totalUs * 100.0, 100.0));
                    }
                }
            }

            await proc.WaitForExitAsync(ct);

            if (ct.IsCancellationRequested) {
                try { proc.Kill(); } catch { }
                ct.ThrowIfCancellationRequested();
            }

            if (proc.ExitCode != 0) {
                throw new InvalidOperationException(
                    $"ffmpeg encode exited with code {proc.ExitCode}.");
            }
        }

        public static string FindFfmpeg() {
            string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "ffmpeg.exe"
                : "ffmpeg";

            string bundledExe = Path.Combine(AppContext.BaseDirectory, "ffmpeg", exeName);

            if (File.Exists(bundledExe)) return bundledExe;

            return "ffmpeg";
        }
    }
}
