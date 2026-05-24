using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Visage.Api.Services;

/// <summary>
/// SCRFD face detector (InsightFace model zoo).
/// Spec §8.2: "Run first to get bounding boxes, then crop, then ArcFace."
///
/// SCRFD outputs stride-8/16/32 feature maps. Each stride has:
///   - scores  : (1, H*W*2, 1)   face confidence per anchor
///   - boxes   : (1, H*W*2, 4)   (x1,y1,x2,y2) delta encoded
///   - kps     : (1, H*W*2, 10)  5 facial landmarks (optional, used here for crop alignment)
///
/// Model file: scrfd_10g_bnkps.onnx  (~16 MB)
///   Available from: InsightFace model zoo buffalo_l.zip
/// </summary>
public sealed class ScrfdDetectorService : IDisposable
{
    private const int InputSize  = 640;
    private const float NmsThreshold   = 0.45f;
    private const float ScoreThreshold = 0.50f;

    // SCRFD uses 2 anchors per spatial location, 3 strides
    private static readonly int[]   Strides  = { 8, 16, 32 };
    private static readonly int[]   NumAnchors = { 2, 2, 2 };

    private readonly InferenceSession _session;

    public ScrfdDetectorService(string onnxModelPath)
    {
        if (!File.Exists(onnxModelPath))
            throw new FileNotFoundException($"SCRFD model not found: {onnxModelPath}");
        _session = new InferenceSession(onnxModelPath);
    }

    /// <summary>
    /// Detect faces in an image file. Returns bounding boxes in original image coordinates.
    /// </summary>
    public List<FaceBox> Detect(string imagePath)
    {
        using var img = Image.Load<Rgb24>(imagePath);
        return Detect(img);
    }

    public List<FaceBox> Detect(Image<Rgb24> original)
    {
        int origW = original.Width, origH = original.Height;

        // Scale to fit 640×640 preserving aspect ratio
        float scale = Math.Min((float)InputSize / origW, (float)InputSize / origH);
        int newW = (int)(origW * scale);
        int newH = (int)(origH * scale);

        using var resized = original.Clone(ctx =>
            ctx.Resize(new ResizeOptions
            {
                Size = new Size(newW, newH),
                Mode = ResizeMode.Stretch,
            }));

        // Pad to 640×640 with (0,0,0)
        using var padded = new Image<Rgb24>(InputSize, InputSize);
        padded.Mutate(ctx => ctx.DrawImage(resized, new Point(0, 0), 1f));

        var tensor = ImageToTensor(padded);
        var inputName = _session.InputMetadata.Keys.First();
        var inputs = new[] { NamedOnnxValue.CreateFromTensor(inputName, tensor) };

        using var outputs = _session.Run(inputs);
        var outputList = outputs.ToList();

        // buffalo_l det_10g.onnx output layout (9 tensors):
        //   [0..2]  scores for stride 8, 16, 32  — shape [total, 1]
        //   [3..5]  boxes  for stride 8, 16, 32  — shape [total, 4]
        //   [6..8]  kps    for stride 8, 16, 32  — shape [total, 10]  (unused here)
        // Indices within each group follow the same stride order as Strides[].

        // Collect all candidate boxes across strides
        var boxes  = new List<float[]>();
        var scores = new List<float>();

        for (int si = 0; si < Strides.Length; si++)
        {
            int stride = Strides[si];
            int na     = NumAnchors[si];
            int featH  = InputSize / stride;
            int featW  = InputSize / stride;
            int total  = featH * featW * na;

            var scoreArr = outputList[si].AsEnumerable<float>().ToArray();           // group 0
            var boxArr   = outputList[si + Strides.Length].AsEnumerable<float>().ToArray(); // group 1

            var centers = GenerateAnchors(featH, featW, stride, na);

            for (int i = 0; i < total; i++)
            {
                float score = scoreArr[i];
                if (score < ScoreThreshold) continue;

                float cx = centers[i, 0];
                float cy = centers[i, 1];

                // Box delta decoding: x1 = cx - dx1*stride, etc.
                float x1 = cx - boxArr[i * 4 + 0] * stride;
                float y1 = cy - boxArr[i * 4 + 1] * stride;
                float x2 = cx + boxArr[i * 4 + 2] * stride;
                float y2 = cy + boxArr[i * 4 + 3] * stride;

                boxes.Add(new[] { x1, y1, x2, y2 });
                scores.Add(score);
            }
        }

        // NMS
        var kept = NMS(boxes, scores);

        // Scale back to original image coordinates
        var result = new List<FaceBox>(kept.Count);
        foreach (var idx in kept)
        {
            float x1 = Math.Clamp(boxes[idx][0] / scale, 0, origW);
            float y1 = Math.Clamp(boxes[idx][1] / scale, 0, origH);
            float x2 = Math.Clamp(boxes[idx][2] / scale, 0, origW);
            float y2 = Math.Clamp(boxes[idx][3] / scale, 0, origH);

            if (x2 - x1 < 8 || y2 - y1 < 8) continue; // discard tiny boxes

            result.Add(new FaceBox(x1, y1, x2, y2, scores[idx]));
        }

        return result;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static DenseTensor<float> ImageToTensor(Image<Rgb24> img)
    {
        int h = img.Height, w = img.Width;
        var tensor = new DenseTensor<float>(new[] { 1, 3, h, w });

        img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = acc.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    // SCRFD normalisation: subtract mean (127.5,127.5,127.5), divide by 128
                    tensor[0, 0, y, x] = (row[x].R - 127.5f) / 128f;
                    tensor[0, 1, y, x] = (row[x].G - 127.5f) / 128f;
                    tensor[0, 2, y, x] = (row[x].B - 127.5f) / 128f;
                }
            }
        });

        return tensor;
    }

    /// <summary>
    /// Generate anchor center coordinates for a given feature map size and stride.
    /// Returns float[total, 2] where each row is (cx, cy) in input-image pixels.
    /// </summary>
    private static float[,] GenerateAnchors(int featH, int featW, int stride, int na)
    {
        int total = featH * featW * na;
        var centers = new float[total, 2];
        int k = 0;

        for (int y = 0; y < featH; y++)
        {
            for (int x = 0; x < featW; x++)
            {
                float cx = (x + 0.5f) * stride;
                float cy = (y + 0.5f) * stride;
                for (int a = 0; a < na; a++)
                {
                    centers[k, 0] = cx;
                    centers[k, 1] = cy;
                    k++;
                }
            }
        }

        return centers;
    }

    /// <summary>
    /// Non-maximum suppression. Returns indices of kept boxes.
    /// </summary>
    private static List<int> NMS(List<float[]> boxes, List<float> scores)
    {
        var order = Enumerable.Range(0, scores.Count)
                              .OrderByDescending(i => scores[i])
                              .ToList();
        var kept      = new List<int>();
        var suppressed = new bool[boxes.Count];

        foreach (int i in order)
        {
            if (suppressed[i]) continue;
            kept.Add(i);

            for (int j = 0; j < order.Count; j++)
            {
                int jj = order[j];
                if (suppressed[jj] || jj == i) continue;
                if (IoU(boxes[i], boxes[jj]) > NmsThreshold)
                    suppressed[jj] = true;
            }
        }

        return kept;
    }

    private static float IoU(float[] a, float[] b)
    {
        float ix1 = Math.Max(a[0], b[0]);
        float iy1 = Math.Max(a[1], b[1]);
        float ix2 = Math.Min(a[2], b[2]);
        float iy2 = Math.Min(a[3], b[3]);

        float interArea = Math.Max(0, ix2 - ix1) * Math.Max(0, iy2 - iy1);
        float aArea     = (a[2] - a[0]) * (a[3] - a[1]);
        float bArea     = (b[2] - b[0]) * (b[3] - b[1]);
        float union     = aArea + bArea - interArea;

        return union <= 0 ? 0 : interArea / union;
    }

    public void Dispose() => _session.Dispose();
}

/// <summary>A detected face bounding box in original image coordinates.</summary>
public record FaceBox(float X1, float Y1, float X2, float Y2, float Score);
