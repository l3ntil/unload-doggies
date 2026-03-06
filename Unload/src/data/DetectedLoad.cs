namespace unload {
    // Class holding data of a single detected loading screen
    public class DetectedLoad {
        public int Number { get; set; }
        public int StartFrame { get; set; }
        public int EndFrame { get; set; }
        public string MatchedReferences { get; set; } = "";
        public string Label { get; set; } = "";
        public string NumberPlaceholder => $"#{Number}";

        public DetectedLoad(int _index, int _startFrame, int _endFrame) {
            Number = _index;
            StartFrame = _startFrame;
            EndFrame = _endFrame;
        }

        public DetectedLoad(int _index, int _startFrame, int _endFrame, string matchedReferences) {
            Number = _index;
            StartFrame = _startFrame;
            EndFrame = _endFrame;
            MatchedReferences = matchedReferences;
        }
    }
}
