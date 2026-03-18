using System;
using System.Threading;
using FFMediaToolkit.Decoding;
using FFMediaToolkit.Graphics;

namespace unload {
    public static class FrameDifferenceAnalyzer {
        private static MediaOptions PixelOptions => VideoFrameDecoder.SharedPixelOptions;

        // Computes per-frame stillness and average color.
        public static (float[] stillness, (byte r, byte g, byte b)[] colors) ComputeFrameDifferences(
            string videoPath, double fps, int totalFrames,
            int windowRadius, int subsampleStep,
            CancellationToken ct, Action<double>? onProgress = null, int frameStep = 3) {

            var rawDiffs = new float[totalFrames];
            var colors = new (byte r, byte g, byte b)[totalFrames];

            using var file = MediaFile.Open(videoPath, PixelOptions);
            var video = file.Video;

            int frameW = video.Info.FrameSize.Width;
            int frameH = video.Info.FrameSize.Height;
            int sampledPixels = ((frameH + subsampleStep - 1) / subsampleStep) *
                                ((frameW + subsampleStep - 1) / subsampleStep);

            int bufferSize = sampledPixels * 3;
            var bufA = new byte[bufferSize];
            var bufB = new byte[bufferSize];
            bool useA = true;

            int sampledCount = (totalFrames + frameStep - 1) / frameStep;
            int sampledDone = 0;

            // Decode only sampled frames via direct seek.
            for (int f = 0; f < totalFrames; f += frameStep) {
                ct.ThrowIfCancellationRequested();

                var frame = video.GetFrame(TimeSpan.FromSeconds((double)f / fps));
                var data = frame.Data;
                int stride = frame.Stride;

                var snapshot = useA ? bufA : bufB;
                int idx = 0;
                long sumR = 0, sumG = 0, sumB = 0;

                for (int y = 0; y < frameH; y += subsampleStep) {
                    int rowOffset = y * stride;

                    for (int x = 0; x < frameW; x += subsampleStep) {
                        int px = rowOffset + x * 4;
                        byte b = data[px];
                        byte g = data[px + 1];
                        byte r = data[px + 2];
                        snapshot[idx++] = b;
                        snapshot[idx++] = g;
                        snapshot[idx++] = r;
                        sumB += b;
                        sumG += g;
                        sumR += r;
                    }
                }

                colors[f] = ((byte)(sumR / sampledPixels), (byte)(sumG / sampledPixels), (byte)(sumB / sampledPixels));

                if (sampledDone > 0) {
                    var prev = useA ? bufB : bufA;
                    long sum = 0;

                    for (int i = 0; i < bufferSize; i++)
                        sum += Math.Abs(snapshot[i] - prev[i]);

                    rawDiffs[f] = (float)sum / bufferSize;
                }

                useA = !useA;
                sampledDone++;

                if (sampledDone % 50 == 0)
                    onProgress?.Invoke((double)sampledDone / sampledCount * 0.8);
            }

            // Interpolate skipped frames.
            int prevSampled = 0;

            for (int f = frameStep; f < totalFrames; f += frameStep) {
                int next = f;

                for (int g = prevSampled + 1; g < next && g < totalFrames; g++) {
                    float t = (float)(g - prevSampled) / (next - prevSampled);
                    rawDiffs[g] = rawDiffs[prevSampled] * (1 - t) + rawDiffs[next] * t;
                    var c0 = colors[prevSampled];
                    var c1 = colors[next];
                    colors[g] = (
                        (byte)(c0.r + (c1.r - c0.r) * t),
                        (byte)(c0.g + (c1.g - c0.g) * t),
                        (byte)(c0.b + (c1.b - c0.b) * t)
                    );
                }

                prevSampled = f;
            }

            // Fill trailing frames after the last sampled frame.
            int lastSampled = (totalFrames - 1) / frameStep * frameStep;

            for (int f = lastSampled + 1; f < totalFrames; f++) {
                rawDiffs[f] = rawDiffs[lastSampled];
                colors[f] = colors[lastSampled];
            }

            // Smooth with a box filter, then invert.
            var smoothed = new float[totalFrames];

            for (int f = 0; f < totalFrames; f++) {
                int lo = Math.Max(0, f - windowRadius);
                int hi = Math.Min(totalFrames - 1, f + windowRadius);
                float sum = 0;

                for (int j = lo; j <= hi; j++)
                    sum += rawDiffs[j];

                smoothed[f] = sum / (hi - lo + 1);
            }

            float max = 0;

            for (int i = 0; i < smoothed.Length; i++)
                if (smoothed[i] > max) max = smoothed[i];

            var stillness = new float[totalFrames];

            if (max > 0) {
                for (int i = 0; i < totalFrames; i++) {
                    float v = 1f - smoothed[i] / max;
                    stillness[i] = v * v * v;
                }
            } else {
                for (int i = 0; i < totalFrames; i++)
                    stillness[i] = 1f;
            }

            onProgress?.Invoke(1.0);
            return (stillness, colors);
        }
    }
}
