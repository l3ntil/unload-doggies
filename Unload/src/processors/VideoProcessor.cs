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

            IConversion conversion = FFmpeg.Conversions.New()
                .AddStream(videoStream)
                .AddParameter("-hwaccel auto", ParameterPosition.PreInput)
                .AddParameter($"-ss {startTime}", ParameterPosition.PreInput)
                .AddParameter($"-to {endTime}")
                .AddParameter($"-s {frameWidth}x{frameHeight}")
                .AddParameter("-an -sn -dn")
                .AddParameter("-threads 0")
                .AddParameter("-q:v 5")
                .SetFrameRate(fps)
                .SetVideoSyncMethod(VideoSyncMethod.cfr)
                .SetOutput(Path.Join(outputPath, "%d.jpg"));

            conversion.OnProgress += (_, args) => {
                onProgress(Math.Round(args.Duration.TotalSeconds / endTime.TotalSeconds * 100, 2));
            };

            return await conversion.Start(cts.Token);
        }
    }
}
