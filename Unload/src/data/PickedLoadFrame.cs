namespace unload {
    public class PickedLoadFrame {
        public int FrameIndex { get; set; }
        public int MinFrames { get; set; } = 1;
        public int MaxFrames { get; set; } = 0; // 0 = unlimited
        public string Label { get; set; } = "";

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
    }
}
