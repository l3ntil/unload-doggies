using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FFMediaToolkit.Decoding;
using FFMediaToolkit.Graphics;

namespace unload {
    public sealed class VideoFrameReader : IDisposable {
        private readonly string videoPath;
        private readonly double fps;
        private readonly int totalFrames;

        private readonly object scrubGate = new();
        private MediaFile? scrubFile;
        private TimeSpan lastScrubSeek = TimeSpan.MinValue;

        private const int CacheCapacity = 150;
        private readonly object cacheLock = new();
        private readonly Dictionary<int, LinkedListNode<(int frameIndex, byte[] raw, int w, int h, int stride)>> cacheMap = new();
        private readonly LinkedList<(int frameIndex, byte[] raw, int w, int h, int stride)> cacheOrder = new();

        private CancellationTokenSource? prefetchCts;
        private bool disposed;

        private static MediaOptions PixelOptions => VideoFrameDecoder.SharedPixelOptions;

        public VideoFrameReader(string videoPath, double fps, int totalFrames) {
            this.videoPath = videoPath;
            this.fps = fps;
            this.totalFrames = totalFrames;
        }

        private static (byte[] raw, int w, int h, int stride) CopyFrameData(ImageData frame) {
            int w = frame.ImageSize.Width;
            int h = frame.ImageSize.Height;
            int stride = frame.Stride;
            byte[] raw = new byte[frame.Data.Length];
            frame.Data.CopyTo(raw);
            return (raw, w, h, stride);
        }

        public static WriteableBitmap RawToWriteableBitmap(byte[] raw, int w, int h, int stride) {
            var wb = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
            wb.WritePixels(new Int32Rect(0, 0, w, h), raw, stride, 0);
            wb.Freeze();
            return wb;
        }

        private (byte[] raw, int w, int h, int stride) ScrubReadFrame(int frameIndex) {
            lock (scrubGate) {
                if (disposed) throw new ObjectDisposedException(nameof(VideoFrameReader));

                double time = (frameIndex - 1) / fps;
                var target = TimeSpan.FromSeconds(time);

                if (scrubFile == null || target < lastScrubSeek) {
                    scrubFile?.Dispose();
                    scrubFile = MediaFile.Open(videoPath, PixelOptions);
                }

                var frame = scrubFile.Video.GetFrame(target);
                lastScrubSeek = target;
                return CopyFrameData(frame);
            }
        }

        public (byte[] raw, int w, int h, int stride)? TryGetCachedRaw(int frameIndex) {
            lock (cacheLock) {
                if (cacheMap.TryGetValue(frameIndex, out var node)) {
                    cacheOrder.Remove(node);
                    cacheOrder.AddFirst(node);
                    return (node.Value.raw, node.Value.w, node.Value.h, node.Value.stride);
                }
                return null;
            }
        }

        private void InsertCache(int frameIndex, byte[] raw, int w, int h, int stride) {
            lock (cacheLock) {
                if (cacheMap.ContainsKey(frameIndex)) return;

                var node = cacheOrder.AddFirst((frameIndex, raw, w, h, stride));
                cacheMap[frameIndex] = node;

                while (cacheMap.Count > CacheCapacity) {
                    var last = cacheOrder.Last!;
                    cacheMap.Remove(last.Value.frameIndex);
                    cacheOrder.RemoveLast();
                }
            }
        }

        public (byte[] raw, int w, int h, int stride) DecodeFrameRaw(int frameIndex) {
            var cached = TryGetCachedRaw(frameIndex);

            if (cached != null) return cached.Value;

            var result = ScrubReadFrame(frameIndex);
            InsertCache(frameIndex, result.raw, result.w, result.h, result.stride);
            return result;
        }

        public Bitmap DecodeFrameAsBitmap(int frameIndex) {
            var (raw, w, h, stride) = ScrubReadFrame(frameIndex);
            return VideoFrameDecoder.RawToBitmapStatic(raw, w, h, stride);
        }

        public void NotifyPosition(int frameIndex) {
            var cts = prefetchCts = CtsHelper.ReplaceCts(prefetchCts);
            int end = Math.Min(frameIndex + 30, totalFrames);

            Task.Run(() => {
                using var localFile = MediaFile.Open(videoPath, PixelOptions);
                var video = localFile.Video;

                double startTime = (frameIndex - 1) / fps;
                video.GetFrame(TimeSpan.FromSeconds(startTime));

                for (int i = frameIndex + 1; i <= end; i++) {
                    if (cts.Token.IsCancellationRequested) return;

                    try {
                        var frame = video.GetNextFrame();
                        lock (cacheLock) { if (cacheMap.ContainsKey(i)) continue; }
                        var (raw, w, h, stride) = CopyFrameData(frame);
                        if (cts.Token.IsCancellationRequested) return;
                        InsertCache(i, raw, w, h, stride);
                    }
                    catch { break; }
                }
            }, cts.Token);
        }

        public void Dispose() {
            disposed = true;
            prefetchCts?.Cancel();
            prefetchCts?.Dispose();
            lock (scrubGate) {
                scrubFile?.Dispose();
                scrubFile = null;
            }
            lock (cacheLock) {
                cacheMap.Clear();
                cacheOrder.Clear();
            }
        }
    }
}
