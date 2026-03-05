using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xabe.FFmpeg;
using Xabe.FFmpeg.Downloader;

namespace unload {
    public static class VideoProcessor {
        private const string FFMPEG_PATH = "./ffmpeg";

        public static void SetFFMpegPath() {
            FFmpeg.SetExecutablesPath(FFMPEG_PATH);
#if DEBUG
            FFmpegDownloader.GetLatestVersion(FFmpegVersion.Official, FFmpeg.ExecutablesPath);
#endif
        }

        public static async Task<IConversionResult> ConvertToImageSequence(string inputPath, string outputPath, TimeSpan startTime,
            TimeSpan endTime, int frameWidth, int frameHeight, double fps, CancellationTokenSource cts, Action<double> onProgress) {
            IMediaInfo info = await FFmpeg.GetMediaInfo(inputPath).ConfigureAwait(false);
            IVideoStream videoStream = info.VideoStreams.FirstOrDefault()
                ?? throw new InvalidOperationException("The selected file contains no video streams.");

            int segmentCount = Math.Clamp(Environment.ProcessorCount, 1, 8);
            double totalDuration = (endTime - startTime).TotalSeconds;
            double segmentDuration = totalDuration / segmentCount;
            string[] segmentDirs = Enumerable.Range(0, segmentCount)
                .Select(i => Path.Join(outputPath, $"_seg{i}"))
                .ToArray();
            double[] segmentProgress = new double[segmentCount];

            foreach (string dir in segmentDirs) Directory.CreateDirectory(dir);

            try {
                const double conversionWeight = 0.9;

                var tasks = Enumerable.Range(0, segmentCount).Select(seg => {
                    TimeSpan segStart = startTime + TimeSpan.FromSeconds(seg * segmentDuration);
                    TimeSpan segEnd = seg == segmentCount - 1 ? endTime : startTime + TimeSpan.FromSeconds((seg + 1) * segmentDuration);
                    double segDur = (segEnd - segStart).TotalSeconds;

                    IConversion conversion = BuildConversion(videoStream, segStart, segEnd, frameWidth, frameHeight, fps,
                        Path.Join(segmentDirs[seg], "%d.jpg"));

                    conversion.OnProgress += (_, args) => {
                        segmentProgress[seg] = Math.Min(args.Duration.TotalSeconds / segDur, 1.0);
                        onProgress(Math.Round(segmentProgress.Sum() / segmentCount * conversionWeight * 100, 2));
                    };

                    return conversion.Start(cts.Token);
                }).ToArray();

                IConversionResult[] results = await Task.WhenAll(tasks);

                // Renumber and move all segment frames into sequential output
                int totalFiles = segmentDirs.Sum(dir => Directory.GetFiles(dir, "*.jpg").Length);
                int movedFiles = 0;
                int frameOffset = 0;
                foreach (string dir in segmentDirs) {
                    var files = Directory.GetFiles(dir, "*.jpg")
                        .OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f)))
                        .ToArray();

                    for (int j = 0; j < files.Length; j++) {
                        File.Move(files[j], Path.Join(outputPath, $"{frameOffset + j + 1}.jpg"));
                        movedFiles++;
                    }

                    onProgress(Math.Round((conversionWeight + (1 - conversionWeight) * movedFiles / totalFiles) * 100, 2));
                    frameOffset += files.Length;
                }

                return results[0];
            }
            finally {
                foreach (string dir in segmentDirs)
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private static IConversion BuildConversion(IVideoStream videoStream, TimeSpan start, TimeSpan end,
            int width, int height, double fps, string output) {
            return FFmpeg.Conversions.New()
                .AddStream(videoStream)
                .AddParameter("-hwaccel auto", ParameterPosition.PreInput)
                .AddParameter($"-ss {start}", ParameterPosition.PreInput)
                .AddParameter($"-to {end}")
                .AddParameter($"-s {width}x{height}")
                .AddParameter("-an -sn -dn")
                .AddParameter("-threads 0")
                .AddParameter("-q:v 3")
                .SetFrameRate(fps)
                .SetVideoSyncMethod(VideoSyncMethod.cfr)
                .SetOutput(output);
        }
    }
}
