using System;
using System.Drawing;

namespace unload {
    public class PickedLoadFrame {
        public int FrameIndex { get; set; }
        public int MinFrames { get; set; } = 1;
        public int MaxFrames { get; set; } = 0; // 0 = unlimited
        public string Label { get; set; } = "";
        public double CropTop { get; set; }
        public double CropBottom { get; set; }
        public double CropLeft { get; set; }
        public double CropRight { get; set; }
        public double MinSimilarity { get; set; } = 0.95;

        public PickedLoadFrame(int frameIndex) {
            FrameIndex = frameIndex;
        }

        public PickedLoadFrame(int frameIndex, int minFrames, int maxFrames) {
            FrameIndex = frameIndex;
            MinFrames = minFrames;
            MaxFrames = maxFrames;
        }

        public PickedLoadFrame(int frameIndex, int minFrames, int maxFrames, string label) {
            FrameIndex = frameIndex;
            MinFrames = minFrames;
            MaxFrames = maxFrames;
            Label = label;
        }

        public PickedLoadFrame(int frameIndex, int minFrames, int maxFrames, string label,
            double cropTop, double cropBottom, double cropLeft, double cropRight) {
            FrameIndex = frameIndex;
            MinFrames = minFrames;
            MaxFrames = maxFrames;
            Label = label;
            CropTop = cropTop;
            CropBottom = cropBottom;
            CropLeft = cropLeft;
            CropRight = cropRight;
        }

        public static Rectangle MakeCropRect(double cropTop, double cropBottom, double cropLeft, double cropRight) {
            int top = (int)Math.Round(cropTop);
            int bottom = 100 - (int)Math.Round(cropBottom);
            int left = (int)Math.Round(cropLeft);
            int right = 100 - (int)Math.Round(cropRight);

            int width = Math.Clamp(right - left, 1, 100);
            int height = Math.Clamp(bottom - top, 1, 100);

            return new Rectangle(left, top, width, height);
        }

        public Rectangle GetCropRect() => MakeCropRect(CropTop, CropBottom, CropLeft, CropRight);

        public bool HasCrop() => CropTop > 0 || CropBottom > 0 || CropLeft > 0 || CropRight > 0;
    }
}
