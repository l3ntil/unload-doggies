using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using FFMediaToolkit.Decoding;
using FFMediaToolkit.Graphics;

namespace unload {
    public static class VideoFrameDecoder {
        internal static readonly MediaOptions SharedPixelOptions = new() {
            VideoPixelFormat = ImagePixelFormat.Bgra32,
        };

        public static (byte[] data, int width, int height, int stride) DecodeFrame(string videoPath, int frameIndex, double fps) {
            double time = (frameIndex - 1) / fps;

            using var file = MediaFile.Open(videoPath, SharedPixelOptions);
            var frame = file.Video.GetFrame(TimeSpan.FromSeconds(time));

            int actualW = frame.ImageSize.Width;
            int actualH = frame.ImageSize.Height;
            int stride = frame.Stride;

            byte[] raw = new byte[frame.Data.Length];
            frame.Data.CopyTo(raw);

            return (raw, actualW, actualH, stride);
        }

        public static Bitmap RawToBitmapStatic(byte[] raw, int w, int h, int srcStride) {
            Bitmap bmp = new(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h),
                ImageLockMode.WriteOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            int copyWidth = w * 4;

            for (int y = 0; y < h; y++) {
                Marshal.Copy(raw, y * srcStride, data.Scan0 + y * data.Stride, copyWidth);
            }

            bmp.UnlockBits(data);
            return bmp;
        }

        public static Bitmap DecodeFrameAsBitmap(string videoPath, int frameIndex, double fps) {
            var (raw, w, h, stride) = DecodeFrame(videoPath, frameIndex, fps);
            return RawToBitmapStatic(raw, w, h, stride);
        }
    }
}
