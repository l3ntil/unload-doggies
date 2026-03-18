using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Shipwreck.Phash;

namespace unload {
    public class Project {
        public readonly string projectFilePath;
        public readonly string videoName;
        public readonly string? videoPath;

        public readonly int totalFrames;
        public readonly double fps;
        public readonly int frameWidth;
        public readonly int frameHeight;
        public readonly bool hasEmbeddedVideo;

        public Dictionary<Rectangle, Dictionary<int, Digest>> HashedFrameSets { get; private set; }
        public List<DetectedLoad> DetectedLoads { get; private set; }

        public int UsedStartFrame { get; private set; }
        public int UsedEndFrame { get; private set; }
        public int UsedBridgeGapFrames { get; private set; }

        private static readonly byte[] UnloadMagic = Encoding.ASCII.GetBytes("UNLD");
        private static readonly byte[] FreeAtomTag = Encoding.ASCII.GetBytes("free");
        private const int FreeAtomHeaderSize = 8;
        // The footer is an 8-byte offset plus 4-byte magic.
        private const int FooterSize = 12;

        public Project(string _projectFilePath, string _videoName, int _totalFrames, double _fps, string? _videoPath = null, int _frameWidth = 0, int _frameHeight = 0, bool _hasEmbeddedVideo = false) {
            projectFilePath = _projectFilePath;
            videoName = _videoName;
            videoPath = _videoPath;
            totalFrames = _totalFrames;
            fps = _fps;
            frameWidth = _frameWidth;
            frameHeight = _frameHeight;
            hasEmbeddedVideo = _hasEmbeddedVideo;

            HashedFrameSets = new();
            DetectedLoads = new();
        }

        public Bitmap GetFrameAsBitmap(int frameIndex) {
            if (videoPath == null)
                throw new InvalidOperationException("No video path available for frame decoding.");

            return VideoFrameDecoder.DecodeFrameAsBitmap(videoPath, frameIndex, fps);
        }

        public float GetSimilarity(int frame1Index, int frame2Index, Rectangle crop) {
            Bitmap bmp1 = GetFrameAsBitmap(frame1Index);
            Bitmap frame1 = ImageProcessor.CropImage(bmp1, crop);
            bmp1.Dispose();
            Bitmap bmp2 = GetFrameAsBitmap(frame2Index);
            Bitmap frame2 = ImageProcessor.CropImage(bmp2, crop);
            bmp2.Dispose();
            float result = ImageProcessor.CompareBitmapPhash(frame1, frame2);
            frame1.Dispose();
            frame2.Dispose();
            return result;
        }

        public void PrepareFrames(int startFrame, int endFrame, List<Rectangle> crops,
            CancellationTokenSource cts, Action<double> onProgress, Action onFinished) {
            var uniqueCrops = crops.Distinct().ToList();
            int totalCrops = uniqueCrops.Count;
            double[] cropProgress = new double[totalCrops];
            var results = new ConcurrentDictionary<Rectangle, Dictionary<int, Digest>>();

            Parallel.For(0, totalCrops, i => {
                void cropProgressCallback(double pct) {
                    cropProgress[i] = pct;
                    double overall = 0;
                    for (int j = 0; j < totalCrops; j++) overall += cropProgress[j];
                    onProgress(overall / totalCrops);
                };

                var hashes = ImageProcessor.CropAndPhashFolder(videoPath!, fps,
                        uniqueCrops[i], startFrame, endFrame, cts, cropProgressCallback, () => { });
                results[uniqueCrops[i]] = hashes;
            });

            HashedFrameSets = new(results);
            UsedStartFrame = startFrame;
            UsedEndFrame = endFrame;
            onFinished();
        }

        public void ClearFrames() => HashedFrameSets.Clear();

        public void DetectLoadFrames(List<PickedLoadFrame> pickedLoads, int bridgeGapFrames = 0) {
            DetectedLoads.Clear();

            Dictionary<int, float[]> frameSimilarities = new();

            for (int i = 0; i < pickedLoads.Count; i++) {
                Rectangle crop = pickedLoads[i].GetCropRect();

                if (!HashedFrameSets.TryGetValue(crop, out var hashDict))
                    throw new InvalidOperationException($"No prepared hashes for crop {crop}. Re-prepare frames.");

                Bitmap loadFrame = GetFrameAsBitmap(pickedLoads[i].FrameIndex);
                Bitmap croppedLoad = ImageProcessor.CropImage(loadFrame, crop);
                loadFrame.Dispose();

                var singleSimilarities = ImageProcessor.GetHashDictSimilarity(hashDict, new[] { croppedLoad });

                foreach (var kvp in singleSimilarities) {
                    if (!frameSimilarities.TryGetValue(kvp.Key, out var sims))
                        frameSimilarities[kvp.Key] = sims = new float[pickedLoads.Count];
                    sims[i] = kvp.Value[0];
                }
            }

            int loadScreenCounter = 0;
            int loadFrameCounter = 0;

            int currentLoadStartFrame = 0;
            bool subsequentLoadFrame = false;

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

                if (totalFrames < minFrames || (maxFrames != 0 && totalFrames > maxFrames)) return;

                var matchedLabels = new List<string>();

                for (int j = 0; j < pickedLoads.Count; j++) {
                    if (cumulativeSimilarity[j] / totalFrames > pickedLoads[j].MinSimilarity)
                        matchedLabels.Add(!string.IsNullOrEmpty(pickedLoads[j].Label) ? pickedLoads[j].Label : $"#{j + 1}");
                }

                if (matchedLabels.Count == 0) {
                    matchedLabels.Add(!string.IsNullOrEmpty(pickedLoads[bestMatchIndex].Label)
                        ? pickedLoads[bestMatchIndex].Label
                        : $"#{bestMatchIndex + 1}");
                }

                DetectedLoads.Add(new DetectedLoad(loadScreenCounter, currentLoadStartFrame, endFrame,
                    string.Join(", ", matchedLabels)));
            }

            for (int i = UsedStartFrame; i < UsedEndFrame; i++) {
                bool isLoadFrame = false;

                for (int j = 0; j < pickedLoads.Count; j++) {
                    if (frameSimilarities[i][j] > pickedLoads[j].MinSimilarity) {
                        isLoadFrame = true;
                        break;
                    }
                }

                if (isLoadFrame && i < UsedEndFrame) {
                    loadFrameCounter++;

                    for (int j = 0; j < pickedLoads.Count; j++) {
                        cumulativeSimilarity[j] += frameSimilarities[i][j];
                    }

                    if (!subsequentLoadFrame) {
                        loadScreenCounter++;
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

            if (subsequentLoadFrame)
                TryAddLoad(UsedEndFrame - 1);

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

            UsedBridgeGapFrames = bridgeGapFrames;
        }

        public void OrderLoads() {
            DetectedLoads = DetectedLoads
                .OrderBy(i => i.StartFrame <= 0 ? int.MinValue : i.StartFrame)
                .ThenBy(i => i.EndFrame <= 0 ? int.MinValue : i.EndFrame)
                .ToList();

            for (int i = 0; i < DetectedLoads.Count; i++) {
                DetectedLoads[i].Number = i + 1;
            }
        }


        public int GetDetectedLoadFrames() => DetectedLoads.Sum(l => l.EndFrame - l.StartFrame + 1);

        public TimeSpan GetTotalTime() =>
            TimeSpan.FromSeconds(Math.Round((UsedEndFrame - UsedStartFrame + 1) / fps, 3));

        public TimeSpan GetLoadlessTime() =>
            TimeSpan.FromSeconds(Math.Round(((UsedEndFrame - UsedStartFrame + 1) - GetDetectedLoadFrames()) / fps, 3));

        public TimeSpan GetTimeSpentLoading() =>
            TimeSpan.FromSeconds(Math.Round(GetDetectedLoadFrames() / fps, 3));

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
            lines.Add($"Gap tolerance (frames),{UsedBridgeGapFrames}");
            lines.Add($"Start frame,{UsedStartFrame}");
            lines.Add($"End frame,{UsedEndFrame}");

            File.WriteAllLines(path, lines);
        }

        public void SaveState(SavedProjectState state) {
            var proto = BuildProto(videoName, fps, totalFrames, videoPath, frameWidth, frameHeight, hasEmbeddedVideo, state);

            using var stream = new FileStream(projectFilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

            long metadataOffset = ReadMetadataOffset(stream);
            stream.SetLength(metadataOffset);
            stream.Seek(metadataOffset, SeekOrigin.Begin);
            WriteMetadataAndFooter(stream, proto);
        }

        public SavedProjectState? LoadState() {
            try {
                if (!File.Exists(projectFilePath)) return null;

                using var stream = new FileStream(projectFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                long metadataOffset = ReadMetadataOffset(stream);
                long protobufStart = FindProtobufStart(stream, metadataOffset);

                stream.Seek(protobufStart, SeekOrigin.Begin);
                int metadataLength = (int)(stream.Length - FooterSize - protobufStart);
                byte[] metadataBytes = new byte[metadataLength];
                stream.ReadExactly(metadataBytes, 0, metadataLength);

                var proto = UnloadProject.Parser.ParseFrom(metadataBytes);
                return FromProto(proto.State);
            }
            catch {
                return null;
            }
        }

        public static bool HasUnloadFooter(string path) {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length < FooterSize) return false;

            stream.Seek(-4, SeekOrigin.End);
            byte[] magic = new byte[4];
            stream.ReadExactly(magic, 0, 4);
            return magic.AsSpan().SequenceEqual(UnloadMagic);
        }

        public static UnloadProject ReadProjectFromFooter(string path) {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long metadataOffset = ReadMetadataOffset(stream);
            long protobufStart = FindProtobufStart(stream, metadataOffset);

            stream.Seek(protobufStart, SeekOrigin.Begin);
            int metadataLength = (int)(stream.Length - FooterSize - protobufStart);
            byte[] metadataBytes = new byte[metadataLength];
            stream.ReadExactly(metadataBytes, 0, metadataLength);

            return UnloadProject.Parser.ParseFrom(metadataBytes);
        }

        public static void WriteMetadataAndFooter(FileStream stream, UnloadProject proto) {
            long metadataOffset = stream.Position;
            byte[] metadataBytes = proto.ToByteArray();

            // Wrap trailing data in an MP4 "free" atom so demuxers skip it.
            int freeAtomSize = FreeAtomHeaderSize + metadataBytes.Length + FooterSize;
            WriteBigEndianInt32(stream, freeAtomSize);
            stream.Write(FreeAtomTag);

            stream.Write(metadataBytes);
            stream.Write(BitConverter.GetBytes(metadataOffset));
            stream.Write(UnloadMagic);
        }

        private static long ReadMetadataOffset(FileStream stream) {
            stream.Seek(-FooterSize, SeekOrigin.End);
            byte[] footer = new byte[FooterSize];
            stream.ReadExactly(footer, 0, FooterSize);

            if (!footer.AsSpan(8, 4).SequenceEqual(UnloadMagic))
                throw new InvalidDataException("Not a valid merged .unload file (missing UNLD magic).");

            return BitConverter.ToInt64(footer, 0);
        }

        private static long FindProtobufStart(FileStream stream, long metadataOffset) {
            if (stream.Length < metadataOffset + FreeAtomHeaderSize) return metadataOffset;

            stream.Seek(metadataOffset + 4, SeekOrigin.Begin);
            byte[] tag = new byte[4];
            stream.ReadExactly(tag, 0, 4);

            return tag.AsSpan().SequenceEqual(FreeAtomTag)
                ? metadataOffset + FreeAtomHeaderSize
                : metadataOffset;
        }

        private static void WriteBigEndianInt32(FileStream stream, int value) {
            stream.WriteByte((byte)(value >> 24));
            stream.WriteByte((byte)(value >> 16));
            stream.WriteByte((byte)(value >> 8));
            stream.WriteByte((byte)value);
        }

        public void RestoreState(Dictionary<string, Dictionary<int, string>> hashedFrameSetsBase64,
            List<DetectedLoadData>? detectedLoads,
            int startFrame, int endFrame) {
            HashedFrameSets = new Dictionary<Rectangle, Dictionary<int, Digest>>();

            foreach (var setKvp in hashedFrameSetsBase64) {
                Rectangle crop = CropKeyToRect(setKvp.Key);
                var dict = new Dictionary<int, Digest>();

                foreach (var kvp in setKvp.Value) {
                    dict[kvp.Key] = Base64ToDigest(kvp.Value);
                }

                HashedFrameSets[crop] = dict;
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
        }

        public static string RectToCropKey(Rectangle r) => $"{r.X},{r.Y},{r.Width},{r.Height}";

        public static Rectangle CropKeyToRect(string key) {
            int[] p = key.Split(',').Select(int.Parse).ToArray();
            return new Rectangle(p[0], p[1], p[2], p[3]);
        }

        public static string DigestToBase64(Digest d) => Convert.ToBase64String(d.Coefficients);

        public static Digest Base64ToDigest(string b64) => new Digest { Coefficients = Convert.FromBase64String(b64) };

        private static UnloadProject BuildProto(string fileName, double fps, int expectedFrames,
            string? videoPath, int frameWidth, int frameHeight, bool hasEmbeddedVideo, SavedProjectState? state) {
            var proto = new UnloadProject {
                FileName = fileName,
                Fps = fps,
                ExpectedFrames = expectedFrames,
                VideoPath = videoPath ?? "",
                FrameWidth = frameWidth,
                FrameHeight = frameHeight,
                HasEmbeddedVideo = hasEmbeddedVideo,
            };

            if (state == null) return proto;

            var protoState = new UnloadProjectState {
                CropTop = state.CropTop,
                CropBottom = state.CropBottom,
                CropLeft = state.CropLeft,
                CropRight = state.CropRight,
                StartFrame = state.StartFrame,
                EndFrame = state.EndFrame,
                ProjectStateName = state.ProjectStateName ?? "",
                BridgeGapFrames = state.BridgeGapFrames,
            };

            if (state.PickedLoadFrames != null)
                protoState.PickedLoadFrames.AddRange(state.PickedLoadFrames);

            if (state.PickedLoadFrameSettings != null) {
                foreach (var plf in state.PickedLoadFrameSettings) {
                    protoState.PickedLoadFrameSettings.Add(new UnloadPickedLoadFrame {
                        FrameIndex = plf.FrameIndex,
                        MinFrames = plf.MinFrames,
                        MaxFrames = plf.MaxFrames,
                        Label = plf.Label ?? "",
                        CropTop = plf.CropTop,
                        CropBottom = plf.CropBottom,
                        CropLeft = plf.CropLeft,
                        CropRight = plf.CropRight,
                        MinSimilarity = plf.MinSimilarity,
                    });
                }
            }

            if (state.DetectedLoads != null) {
                foreach (var d in state.DetectedLoads) {
                    protoState.DetectedLoads.Add(new UnloadDetectedLoad {
                        Number = d.Number,
                        StartFrame = d.StartFrame,
                        EndFrame = d.EndFrame,
                        MatchedReferences = d.MatchedReferences ?? "",
                        Label = d.Label ?? "",
                    });
                }
            }

            if (state.HashedFrameSets != null) {
                foreach (var setKvp in state.HashedFrameSets) {
                    var rect = CropKeyToRect(setKvp.Key);
                    var frameSet = new UnloadHashedFrameSet {
                        CropLeft = rect.X,
                        CropTop = rect.Y,
                        CropWidth = rect.Width,
                        CropHeight = rect.Height,
                    };

                    foreach (var kvp in setKvp.Value) {
                        frameSet.Frames[kvp.Key] = ByteString.CopyFrom(Convert.FromBase64String(kvp.Value));
                    }

                    protoState.HashedFrameSets.Add(frameSet);
                }
            }

            if (state.FrameStillness != null && state.FrameStillness.Length > 0) {
                byte[] stillnessBytes = new byte[state.FrameStillness.Length * 4];
                Buffer.BlockCopy(state.FrameStillness, 0, stillnessBytes, 0, stillnessBytes.Length);
                protoState.FrameStillness = ByteString.CopyFrom(stillnessBytes);
            }

            if (state.FrameColors != null && state.FrameColors.Length > 0) {
                protoState.FrameColors = ByteString.CopyFrom(state.FrameColors);
            }

            proto.State = protoState;
            return proto;
        }

        private static SavedProjectState? FromProto(UnloadProjectState? proto) {
            if (proto == null) return null;

            var state = new SavedProjectState {
                CropTop = proto.CropTop,
                CropBottom = proto.CropBottom,
                CropLeft = proto.CropLeft,
                CropRight = proto.CropRight,
                StartFrame = proto.StartFrame,
                EndFrame = proto.EndFrame,
                ProjectStateName = proto.ProjectStateName,
                BridgeGapFrames = proto.BridgeGapFrames,
            };

            if (proto.PickedLoadFrames.Count > 0)
                state.PickedLoadFrames = proto.PickedLoadFrames.ToList();

            if (proto.PickedLoadFrameSettings.Count > 0) {
                state.PickedLoadFrameSettings = new List<PickedLoadFrameData>();

                foreach (var plf in proto.PickedLoadFrameSettings) {
                    state.PickedLoadFrameSettings.Add(new PickedLoadFrameData {
                        FrameIndex = plf.FrameIndex,
                        MinFrames = plf.MinFrames,
                        MaxFrames = plf.MaxFrames,
                        Label = plf.Label,
                        CropTop = plf.CropTop,
                        CropBottom = plf.CropBottom,
                        CropLeft = plf.CropLeft,
                        CropRight = plf.CropRight,
                        MinSimilarity = plf.MinSimilarity,
                    });
                }

                // Global crop is migrated to per-load when individual crops are unset.
                bool allZeroCrop = state.PickedLoadFrameSettings.All(p =>
                    p.CropTop == 0 && p.CropBottom == 0 && p.CropLeft == 0 && p.CropRight == 0);
                bool hasGlobalCrop = proto.CropTop != 0 || proto.CropBottom != 0 ||
                    proto.CropLeft != 0 || proto.CropRight != 0;

                if (allZeroCrop && hasGlobalCrop) {
                    foreach (var plf in state.PickedLoadFrameSettings) {
                        plf.CropTop = proto.CropTop;
                        plf.CropBottom = proto.CropBottom;
                        plf.CropLeft = proto.CropLeft;
                        plf.CropRight = proto.CropRight;
                    }
                }
            }

            if (proto.DetectedLoads.Count > 0) {
                state.DetectedLoads = new List<DetectedLoadData>();

                foreach (var d in proto.DetectedLoads) {
                    state.DetectedLoads.Add(new DetectedLoadData {
                        Number = d.Number,
                        StartFrame = d.StartFrame,
                        EndFrame = d.EndFrame,
                        MatchedReferences = d.MatchedReferences,
                        Label = d.Label,
                    });
                }
            }

            if (proto.HashedFrameSets.Count > 0) {
                state.HashedFrameSets = new Dictionary<string, Dictionary<int, string>>();

                foreach (var frameSet in proto.HashedFrameSets) {
                    var rect = new Rectangle((int)frameSet.CropLeft, (int)frameSet.CropTop,
                        (int)frameSet.CropWidth, (int)frameSet.CropHeight);
                    string key = RectToCropKey(rect);
                    var dict = new Dictionary<int, string>();

                    foreach (var kvp in frameSet.Frames) {
                        dict[kvp.Key] = Convert.ToBase64String(kvp.Value.ToByteArray());
                    }

                    state.HashedFrameSets[key] = dict;
                }
            } else if (proto.HashedFrames.Count > 0) {
                // This is the legacy path for a single hash dict with a global crop.
                var rect = new Rectangle(
                    (int)proto.CropLeft, (int)proto.CropTop,
                    Math.Clamp(100 - (int)proto.CropRight - (int)proto.CropLeft, 1, 100),
                    Math.Clamp(100 - (int)proto.CropBottom - (int)proto.CropTop, 1, 100));
                string key = RectToCropKey(rect);
                var dict = new Dictionary<int, string>();

                foreach (var kvp in proto.HashedFrames) {
                    dict[kvp.Key] = Convert.ToBase64String(kvp.Value.ToByteArray());
                }

                state.HashedFrameSets = new Dictionary<string, Dictionary<int, string>> { [key] = dict };
            }

            if (proto.FrameStillness != null && proto.FrameStillness.Length > 0) {
                byte[] raw = proto.FrameStillness.ToByteArray();
                state.FrameStillness = new float[raw.Length / 4];
                Buffer.BlockCopy(raw, 0, state.FrameStillness, 0, raw.Length);
            }

            if (proto.FrameColors != null && proto.FrameColors.Length > 0) {
                state.FrameColors = proto.FrameColors.ToByteArray();
            }

            return state;
        }
    }
}
