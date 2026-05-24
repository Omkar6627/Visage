using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Visage.MlSpike;

/// <summary>
/// ArcFace ResNet-50 face identity embedding service.
/// Input: face crop (any size). Output: 512-dim float vector.
/// Preprocess: resize to 112×112, normalise to [-1, 1].
/// </summary>
public sealed class FaceEmbeddingService : IDisposable
{
    private const int FaceSize = 112;

    private readonly InferenceSession _session;

    public FaceEmbeddingService(string onnxModelPath)
    {
        if (!File.Exists(onnxModelPath))
            throw new FileNotFoundException($"ArcFace model not found: {onnxModelPath}");

        _session = new InferenceSession(onnxModelPath);
    }

    /// <summary>
    /// Generates a 512-dim face identity embedding for the given face crop image.
    /// Pass the full image if no detector is available — service resizes to 112×112.
    /// </summary>
    public float[] GetEmbedding(string imagePath)
    {
        var tensor = PreprocessFace(imagePath);

        // ArcFace InsightFace ONNX input name is typically "input.1" or "data"
        var inputName = _session.InputMetadata.Keys.First();

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor(inputName, tensor)
        };

        using var results = _session.Run(inputs);
        return results.First().AsEnumerable<float>().ToArray();
    }

    private static DenseTensor<float> PreprocessFace(string imagePath)
    {
        using var image = Image.Load<Rgb24>(imagePath);
        image.Mutate(x => x.Resize(new ResizeOptions
        {
            Size     = new Size(FaceSize, FaceSize),
            Mode     = ResizeMode.Stretch,
            Sampler  = KnownResamplers.Bicubic,
        }));

        // Shape: [1, 3, 112, 112]
        var tensor = new DenseTensor<float>(new[] { 1, 3, FaceSize, FaceSize });

        // ArcFace normalisation: pixel/127.5 - 1.0  → range [-1, 1]
        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < FaceSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < FaceSize; x++)
                {
                    var pixel = row[x];
                    tensor[0, 0, y, x] = pixel.R / 127.5f - 1f;
                    tensor[0, 1, y, x] = pixel.G / 127.5f - 1f;
                    tensor[0, 2, y, x] = pixel.B / 127.5f - 1f;
                }
            }
        });

        return tensor;
    }

    public void Dispose() => _session.Dispose();
}
