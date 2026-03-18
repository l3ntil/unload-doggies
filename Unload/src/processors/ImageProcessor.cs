using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shipwreck.Phash;
using Shipwreck.Phash.Bitmaps;

namespace unload {
    public static class ImageProcessor {
        public static float CompareBitmapPhash(Bitmap image1, Bitmap image2) {
            Digest hash1 = ImagePhash.ComputeDigest(image1.ToLuminanceImage());
            Digest hash2 = ImagePhash.ComputeDigest(image2.ToLuminanceImage());
            return ImagePhash.GetCrossCorrelation(hash1, hash2);
        }

        public static Dictionary<int, Digest> CropAndPhashFolder(string videoPath, double fps,
            Rectangle cropPercentage, int startFrame, int endFrame,
            CancellationTokenSource cts, Action<double> onProgress, Action onFinished) {
            ConcurrentDictionary<int, Digest> frameHashes = new();
            int doneFrames = 0;

            var options = VideoFrameDecoder.SharedPixelOptions;

            Parallel.For(startFrame, endFrame, new ParallelOptions { CancellationToken = cts.Token },
                () => FFMediaToolkit.Decoding.MediaFile.Open(videoPath, options),
                (i, state, mediaFile) => {
                    double time = (i - 1) / fps;
                    var frame = mediaFile.Video.GetFrame(TimeSpan.FromSeconds(time));
                    int w = frame.ImageSize.Width;
                    int h = frame.ImageSize.Height;
                    int stride = frame.Stride;
                    byte[] raw = new byte[frame.Data.Length];
                    frame.Data.CopyTo(raw);

                    Bitmap originalFrame = VideoFrameDecoder.RawToBitmapStatic(raw, w, h, stride);
                    Bitmap currentFrame = CropImage(originalFrame, cropPercentage);
                    originalFrame.Dispose();
                    Digest currentFrameHash = ImagePhash.ComputeDigest(currentFrame.ToLuminanceImage());

                    frameHashes[i] = currentFrameHash;

                    currentFrame.Dispose();
                    int done = Interlocked.Increment(ref doneFrames);
                    double percentage = done / (double)(endFrame - startFrame) * 100d;

                    onProgress(percentage);
                    return mediaFile;
                },
                mediaFile => mediaFile.Dispose());

            onFinished();

            return new Dictionary<int, Digest>(frameHashes);
        }

        public static Dictionary<int, float[]> GetHashDictSimilarity(Dictionary<int, Digest> hashDict, Bitmap[] references) {
            Digest[] referenceHashes = new Digest[references.Length];

            for (int i = 0; i < references.Length; i++) {
                referenceHashes[i] = ImagePhash.ComputeDigest(references[i].ToLuminanceImage());
            }

            ConcurrentDictionary<int, float[]> frameSimilarities = new();
            Parallel.ForEach(hashDict, hash => {
                frameSimilarities[hash.Key] = new float[referenceHashes.Length];

                for (int i = 0; i < referenceHashes.Length; i++) {
                    float score = ImagePhash.GetCrossCorrelation(hash.Value, referenceHashes[i]);
                    frameSimilarities[hash.Key][i] = score;
                }
            });

            return new Dictionary<int, float[]>(frameSimilarities);
        }

        public static Bitmap CropImage(Image source, Rectangle cropPercentages) {
            Rectangle crop = new() {
                X = (int)Math.Round(cropPercentages.X / 100d * source.Width),
                Y = (int)Math.Round(cropPercentages.Y / 100d * source.Height),
                Width = (int)Math.Round(cropPercentages.Width / 100d * source.Width),
                Height = (int)Math.Round(cropPercentages.Height / 100d * source.Height)
            };

            Bitmap bitmap = new(crop.Width, crop.Height);
            using (Graphics graphics = Graphics.FromImage(bitmap)) {
                graphics.DrawImage(source, new Rectangle(0, 0, bitmap.Width, bitmap.Height), crop, GraphicsUnit.Pixel);
            }

            return bitmap;
        }

        // Must be called on the UI thread.
        public static WriteableBitmap BitmapToImageSource(Bitmap bitmap) {
            BitmapData data = bitmap.LockBits(
                new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try {
                var wb = new WriteableBitmap(bitmap.Width, bitmap.Height, 96, 96, PixelFormats.Bgr24, null);
                wb.WritePixels(
                    new Int32Rect(0, 0, bitmap.Width, bitmap.Height),
                    data.Scan0,
                    data.Stride * data.Height,
                    data.Stride);
                wb.Freeze();
                return wb;
            }
            finally {
                bitmap.UnlockBits(data);
            }
        }
    }
}
