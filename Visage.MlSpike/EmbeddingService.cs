using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Visage.MlSpike;

/// <summary>
/// CLIP ViT-B/32 scene embedding service.
/// Input: any JPEG/PNG. Output: 512-dim float vector.
/// </summary>
public sealed class EmbeddingService : IDisposable
{
    private const int InputSize = 224;

    // CLIP normalisation constants (ImageNet mean/std)
    private static readonly float[] Mean = { 0.48145466f, 0.4578275f, 0.40821073f };
    private static readonly float[] Std  = { 0.26862954f, 0.26130258f, 0.27577711f };

    private readonly InferenceSession _session;

    public EmbeddingService(string onnxModelPath)
    {
        if (!File.Exists(onnxModelPath))
            throw new FileNotFoundException($"CLIP model not found: {onnxModelPath}");

        _session = new InferenceSession(onnxModelPath);
    }

    /// <summary>
    /// Generates a 512-dim scene embedding for the given image file.
    /// </summary>
    public float[] GetEmbedding(string imagePath)
    {
        var tensor = PreprocessImage(imagePath);

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("pixel_values", tensor)
        };

        using var results = _session.Run(inputs);

        // CLIP visual output is "image_embeds" or "last_hidden_state" depending on export
        var output = results.FirstOrDefault(r => r.Name == "image_embeds")
                     ?? results.FirstOrDefault(r => r.Name == "pooler_output")
                     ?? results.First();

        return output.AsEnumerable<float>().ToArray();
    }

    private static DenseTensor<float> PreprocessImage(string imagePath)
    {
        using var image = Image.Load<Rgb24>(imagePath);

        // CLIP standard preprocessing:
        // 1. Scale so the shortest side == 224 (preserves aspect ratio)
        // 2. Center-crop to exactly 224×224
        // Stretch-resizing (old behaviour) distorts aspect ratio and hurts quality.
        image.Mutate(x => x.Resize(new ResizeOptions
        {
            Size     = new Size(InputSize, InputSize),
            Mode     = ResizeMode.Crop,
            Position = AnchorPositionMode.Center,
            Sampler  = KnownResamplers.Bicubic,
        }));

        // Shape: [1, 3, 224, 224]
        var tensor = new DenseTensor<float>(new[] { 1, 3, InputSize, InputSize });

        image.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < InputSize; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < InputSize; x++)
                {
                    var pixel = row[x];
                    tensor[0, 0, y, x] = (pixel.R / 255f - Mean[0]) / Std[0];
                    tensor[0, 1, y, x] = (pixel.G / 255f - Mean[1]) / Std[1];
                    tensor[0, 2, y, x] = (pixel.B / 255f - Mean[2]) / Std[2];
                }
            }
        });

        return tensor;
    }

    public void Dispose() => _session.Dispose();
}
