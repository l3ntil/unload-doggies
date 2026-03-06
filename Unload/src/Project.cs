using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using Shipwreck.Phash;

namespace unload {
    public class Project {
        public readonly string projectDirectory;
        public readonly string framesDirectory;
        public readonly string videoName;

        public readonly int totalFrames;
        public readonly double fps;

        public Dictionary<int, Digest> HashedFrames { get; private set; }
        public List<DetectedLoad> DetectedLoads { get; private set; }

        public int UsedStartFrame { get; private set; }
        public int UsedEndFrame { get; private set; }
        public double UsedMinSimilarity { get; private set; }
        public int UsedMinLoadFrames { get; private set; }
        public int UsedBridgeGapFrames { get; private set; }

        public Project(string _projectDirectory, string _videoName, int _totalFrames, double _fps) {
            projectDirectory = _projectDirectory;
            framesDirectory = Path.Join(_projectDirectory, "frames");
            videoName = _videoName;
            totalFrames = _totalFrames;
            fps = _fps;

            HashedFrames = new();
            DetectedLoads = new();
        }

        // Returns the similarity of 2 frames ranging from 0 to 1
        public float GetSimilarity(int frame1Index, int frame2Index, Rectangle crop) {
            Bitmap frame1 = new(Path.Join(framesDirectory, $"{frame1Index}.jpg"));
            Bitmap frame2 = new(Path.Join(framesDirectory, $"{frame2Index}.jpg"));

            frame1 = ImageProcessor.CropImage(frame1, crop);
            frame2 = ImageProcessor.CropImage(frame2, crop);

            return ImageProcessor.CompareBitmapPhash(frame1, frame2);
        }

        // Crops and hashes every video frame in the selected range and stores it for later comparisons
        public void PrepareFrames(int startFrame, int endFrame, Rectangle crop,
            CancellationTokenSource cts, Action<double> onProgress, Action onFinished) {
            HashedFrames = ImageProcessor.CropAndPhashFolder(framesDirectory, crop, startFrame,
                 endFrame, cts, onProgress, onFinished);

            UsedStartFrame = startFrame;
            UsedEndFrame = endFrame;
        }

        // Clears the prepared frames
        public void ClearFrames() {
            HashedFrames.Clear();
        }

        // Compares every frame hash against the picked loads hashes and stores them
        public void DetectLoadFrames(double minSimilarity,
            List<PickedLoadFrame> pickedLoads, Rectangle crop, int bridgeGapFrames = 0) {
            DetectedLoads.Clear();

            Bitmap[] loadFrames = new Bitmap[pickedLoads.Count];

            for (int i = 0; i < pickedLoads.Count; i++) {
                Bitmap loadFrame = new(Path.Join(framesDirectory, $"{pickedLoads[i].FrameIndex}.jpg"));
                loadFrames[i] = ImageProcessor.CropImage(loadFrame, crop);
            }

            // Store the similarity of all frames and store this in another dictionary
            Dictionary<int, float[]> frameSimilarities = ImageProcessor.GetHashDictSimilarity(HashedFrames, loadFrames);

            int loadScreenCounter = 0;
            int loadFrameCounter = 0;

            int currentLoadStartFrame = 0;
            bool subsequentLoadFrame = false;

            // Track cumulative similarity per picked load during a consecutive run
            double[] cumulativeSimilarity = new double[pickedLoads.Count];

            void TryAddLoad(int endFrame) {
                int totalFrames = endFrame - currentLoadStartFrame + 1;

                int bestMatchIndex = 0;
                for (int j = 1; j < pickedLoads.Count; j++) {
                    if (cumulativeSimilarity[j] > cumulativeSimilarity[bestMatchIndex])
                        bestMatchIndex = j;
                }

                int minFrames = pickedLoads[bestMatchIndex].MinFrames;
                int maxFrames = pickedLoads[bestMatchIndex].MaxFrames;

                if (totalFrames >= minFrames && (maxFrames == 0 || totalFrames <= maxFrames)) {
                    // Collect labels from all picked loads whose average similarity exceeds the threshold
                    var matchedLabels = new List<string>();
                    for (int j = 0; j < pickedLoads.Count; j++) {
                        if (cumulativeSimilarity[j] / totalFrames > minSimilarity) {
                            string label = !string.IsNullOrEmpty(pickedLoads[j].Label) ? pickedLoads[j].Label : $"#{j + 1}";
                            matchedLabels.Add(label);
                        }
                    }

                    DetectedLoads.Add(new DetectedLoad(loadScreenCounter, currentLoadStartFrame, endFrame,
                        string.Join(", ", matchedLabels)));
                }
            }

            // Check every frame similarities to the load images against the minimum similarity and list them as loads
            for (int i = UsedStartFrame; i < UsedEndFrame; i++) {
                bool isLoadFrame = false;

                for (int j = 0; j < frameSimilarities[i].Length; j++) {
                    if (frameSimilarities[i][j] > minSimilarity) {
                        isLoadFrame = true;
                        break;
                    }
                }

                if (isLoadFrame && i < UsedEndFrame) {
                    loadFrameCounter += 1;

                    // Accumulate similarity for each picked load
                    for (int j = 0; j < pickedLoads.Count; j++) {
                        cumulativeSimilarity[j] += frameSimilarities[i][j];
                    }

                    // If the previous frame wasn't a load frame then mark this as a new loading screen
                    if (!subsequentLoadFrame) {
                        loadScreenCounter += 1;
                        currentLoadStartFrame = i;
                        subsequentLoadFrame = true;
                    }
                } else if (subsequentLoadFrame) {
                    TryAddLoad(i - 1);
                    subsequentLoadFrame = false;
                    currentLoadStartFrame = 0;
                    Array.Clear(cumulativeSimilarity, 0, cumulativeSimilarity.Length);
                }
            }

            // Finalize any load that extends to the end of the range
            if (subsequentLoadFrame) {
                TryAddLoad(UsedEndFrame - 1);
            }

            // Merge loads that are separated by the gap tolerance or fewer frames
            if (bridgeGapFrames > 0) {
                bool merged = true;
                while (merged) {
                    merged = false;
                    for (int i = 0; i < DetectedLoads.Count - 1; i++) {
                        int gap = DetectedLoads[i + 1].StartFrame - DetectedLoads[i].EndFrame - 1;
                        if (gap <= bridgeGapFrames) {
                            DetectedLoads[i].EndFrame = DetectedLoads[i + 1].EndFrame;
                            DetectedLoads.RemoveAt(i + 1);
                            merged = true;
                            break;
                        }
                    }
                }
            }

            UsedMinSimilarity = minSimilarity;
            UsedMinLoadFrames = 0;
            UsedBridgeGapFrames = bridgeGapFrames;
        }

        // Orders loads and updates their load numbers
        // Loads with StartFrame or EndFrame <= 0 sort to the beginning
        public void OrderLoads() {
            DetectedLoads = DetectedLoads.OrderBy(i =>
                i.StartFrame <= 0 || i.EndFrame <= 0 ? double.MinValue : (i.StartFrame + i.EndFrame) / 2.0
            ).ToList();

            for (int i = 0; i < DetectedLoads.Count; i++) {
                DetectedLoads[i].Number = i + 1;
            }
        }

        // Clamps an end frame value so it doesn't overlap with adjacent loads
        public int ClampEndFrame(int loadIndex, int value) {
            int min = loadIndex > 0 ? DetectedLoads[loadIndex - 1].EndFrame + 1 : 1;
            int max = loadIndex < DetectedLoads.Count - 1 ? DetectedLoads[loadIndex + 1].StartFrame : totalFrames;
            min = Math.Min(min, max);
            return Math.Clamp(value, min, max);
        }

        // Returns the total detected load frames
        public int GetDetectedLoadFrames() {
            int frames = 0;

            foreach (DetectedLoad load in DetectedLoads) {
                frames += load.EndFrame - load.StartFrame + 1;
            }

            return frames;
        }

        public TimeSpan GetTotalTime() {
            double totalSecondsDouble = (UsedEndFrame - UsedStartFrame + 1) / fps;
            return TimeSpan.FromSeconds(Math.Round(totalSecondsDouble, 3));
        }

        public TimeSpan GetLoadlessTime() {
            int loadlessFrames = (UsedEndFrame - UsedStartFrame + 1) - GetDetectedLoadFrames();
            double loadlessSecondsDouble = loadlessFrames / fps;
            return TimeSpan.FromSeconds(Math.Round(loadlessSecondsDouble, 3));
        }

        public TimeSpan GetTimeSpentLoading() {
            double loadlessSecondsDouble = GetDetectedLoadFrames() / fps;
            return TimeSpan.FromSeconds(Math.Round(loadlessSecondsDouble, 3));
        }

        public void ExportCSV(string path) {
            List<string> lines = new()
            {
                "Loading Screens",
                "#,First,Last,Total,Match,Label"
            };

            foreach (DetectedLoad load in DetectedLoads) {
                lines.Add($"{load.Number},{load.StartFrame},{load.EndFrame},{load.EndFrame - load.StartFrame + 1},\"{load.MatchedReferences}\",\"{load.Label}\"");
            }

            lines.Add("");
            lines.Add("Final Times");
            lines.Add($"Time without loads,\"{GetLoadlessTime():hh\\:mm\\:ss\\.fff}\"");
            lines.Add($"Time with loads,\"{GetTotalTime():hh\\:mm\\:ss\\.fff}\"");
            lines.Add($"Time spent loading,\"{GetTimeSpentLoading():hh\\:mm\\:ss\\.fff}\"");

            lines.Add("");
            lines.Add("Unload Settings");
            lines.Add($"Minimum similarity,\"{UsedMinSimilarity}\"");
            lines.Add($"Minimum frames,{UsedMinLoadFrames}");
            lines.Add($"Gap tolerance (frames),{UsedBridgeGapFrames}");
            lines.Add($"Start frame,{UsedStartFrame}");
            lines.Add($"End frame,{UsedEndFrame}");

            File.WriteAllLines(path, lines);
        }

        public void SaveState(SavedProjectState state) {
            string infoPath = Path.Join(projectDirectory, "project.json");
            ProjectInfo info;

            if (File.Exists(infoPath)) {
                string existing = File.ReadAllText(infoPath);
                info = JsonConvert.DeserializeObject<ProjectInfo>(existing) ?? new ProjectInfo(videoName, fps, totalFrames);
            } else {
                info = new ProjectInfo(videoName, fps, totalFrames);
            }

            info.State = state;
            string json = JsonConvert.SerializeObject(info, Formatting.Indented);
            File.WriteAllText(infoPath, json);
        }

        public SavedProjectState? LoadState() {
            try {
                string infoPath = Path.Join(projectDirectory, "project.json");
                if (!File.Exists(infoPath)) return null;

                string json = File.ReadAllText(infoPath);
                ProjectInfo info = JsonConvert.DeserializeObject<ProjectInfo>(json);
                return info?.State;
            }
            catch {
                return null;
            }
        }

        public void RestoreState(Dictionary<int, string> hashedFramesBase64, List<DetectedLoadData>? detectedLoads,
            int startFrame, int endFrame, double minSimilarity, int minLoadFrames) {
            HashedFrames = new Dictionary<int, Digest>();
            foreach (var kvp in hashedFramesBase64) {
                HashedFrames[kvp.Key] = Base64ToDigest(kvp.Value);
            }

            DetectedLoads = new List<DetectedLoad>();
            if (detectedLoads != null) {
                foreach (var d in detectedLoads) {
                    var load = new DetectedLoad(d.Number, d.StartFrame, d.EndFrame, d.MatchedReferences ?? "");
                    load.Label = d.Label ?? "";
                    DetectedLoads.Add(load);
                }
            }

            UsedStartFrame = startFrame;
            UsedEndFrame = endFrame;
            UsedMinSimilarity = minSimilarity;
            UsedMinLoadFrames = minLoadFrames;
        }

        public static string DigestToBase64(Digest d) {
            return Convert.ToBase64String(d.Coefficients);
        }

        public static Digest Base64ToDigest(string b64) {
            return new Digest { Coefficients = Convert.FromBase64String(b64) };
        }
    }
}
