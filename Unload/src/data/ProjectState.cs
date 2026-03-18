using System.Collections.Generic;

namespace unload {
    public class PickedLoadFrameData {
        public int FrameIndex { get; set; }
        public int MinFrames { get; set; } = 1;
        public int MaxFrames { get; set; } = 0;
        public string Label { get; set; } = "";
        public double CropTop { get; set; }
        public double CropBottom { get; set; }
        public double CropLeft { get; set; }
        public double CropRight { get; set; }
        public double MinSimilarity { get; set; }
    }

    public class SavedProjectState {
        public List<int>? PickedLoadFrames { get; set; }
        public List<PickedLoadFrameData>? PickedLoadFrameSettings { get; set; }
        public double CropTop { get; set; }
        public double CropBottom { get; set; }
        public double CropLeft { get; set; }
        public double CropRight { get; set; }
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }
        public string? ProjectStateName { get; set; }
        public List<DetectedLoadData>? DetectedLoads { get; set; }
        public Dictionary<string, Dictionary<int, string>>? HashedFrameSets { get; set; }
        public int BridgeGapFrames { get; set; }
        public float[]? FrameStillness { get; set; }
        public byte[]? FrameColors { get; set; }
    }

    public class DetectedLoadData {
        public int Number { get; set; }
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }
        public string MatchedReferences { get; set; } = "";
        public string Label { get; set; } = "";
    }
}
