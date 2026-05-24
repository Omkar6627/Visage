using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Visage.MlSpike;

/// <summary>
/// Prepares TestAssets images from the raw downloads the user dropped in the folder.
///
/// Expected inputs in the folder:
///   OIP.jpg                                          → ceremony1.jpg  (face grid)
///   diverse-of-human-faces-in-a-row-43694850.webp    → ceremony2.jpg  (face grid, similar scene)
///   OIP (1).jpg                                      → food1.jpg      (single portrait, different scene)
///                                                      + person_b_1.jpg  (different person's face)
///   OIP (2).jpg                                      → person_a_1.jpg (left half: before)
///                                                      + person_a_2.jpg (right half: after — same person)
/// </summary>
public static class GenerateTestImages
{
    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);

        // 1. Face-grid scene pair — should have HIGH CLIP similarity (> 0.8)
        CopyAsJpeg(Path.Combine(dir, "OIP.jpg"),
                   Path.Combine(dir, "ceremony1.jpg"));

        CopyAsJpeg(Path.Combine(dir, "diverse-of-human-faces-in-a-row-43694850.webp"),
                   Path.Combine(dir, "ceremony2.jpg"));

        // 2. Different scene — single portrait vs grid should have LOWER CLIP similarity (< 0.4 is the target)
        CopyAsJpeg(Path.Combine(dir, "OIP (1).jpg"),
                   Path.Combine(dir, "food1.jpg"));

        // 3. ArcFace: same-person pair by splitting the before/after image in half
        SplitHorizontally(
            Path.Combine(dir, "OIP (2).jpg"),
            Path.Combine(dir, "person_a_1.jpg"),
            Path.Combine(dir, "person_a_2.jpg"));

        // 4. ArcFace: different person = the single portrait
        CopyAsJpeg(Path.Combine(dir, "OIP (1).jpg"),
                   Path.Combine(dir, "person_b_1.jpg"));

        Console.WriteLine($"Prepared test images in: {dir}");
        Console.WriteLine("  ceremony1.jpg, ceremony2.jpg  (similar scene pair)");
        Console.WriteLine("  food1.jpg                     (dissimilar scene)");
        Console.WriteLine("  person_a_1.jpg, person_a_2.jpg (same-person face pair)");
        Console.WriteLine("  person_b_1.jpg                (different person)");
    }

    private static void CopyAsJpeg(string src, string dst)
    {
        if (!File.Exists(src))
        {
            Console.WriteLine($"  [skip] missing: {src}");
            return;
        }
        using var img = Image.Load<Rgb24>(src);
        img.SaveAsJpeg(dst);
    }

    private static void SplitHorizontally(string src, string leftDst, string rightDst)
    {
        if (!File.Exists(src))
        {
            Console.WriteLine($"  [skip] missing: {src}");
            return;
        }

        using var img = Image.Load<Rgb24>(src);
        int halfW = img.Width / 2;

        using var left = img.Clone(x => x.Crop(new Rectangle(0, 0, halfW, img.Height)));
        left.SaveAsJpeg(leftDst);

        using var right = img.Clone(x => x.Crop(new Rectangle(halfW, 0, img.Width - halfW, img.Height)));
        right.SaveAsJpeg(rightDst);
    }
}
