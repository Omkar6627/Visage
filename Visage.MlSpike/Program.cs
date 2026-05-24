using Visage.MlSpike;

// Quick smoke-test runner — use the test project for assertions.
// Usage: dotnet run -- <clip_model.onnx> <image1.jpg> [image2.jpg]
//        dotnet run -- <arcface_model.onnx> <face1.jpg> [face2.jpg] --face

if (args.Length == 2 && args[0] == "--gen-images")
{
    GenerateTestImages.Run(args[1]);
    return;
}

if (args.Length < 2)
{
    Console.WriteLine("Usage:");
    Console.WriteLine("  dotnet run -- --gen-images <outputDir>");
    Console.WriteLine("  dotnet run -- <model.onnx> <image1> [image2]");
    Console.WriteLine("  dotnet run -- <model.onnx> <face1> [face2] --face");
    return;
}

string modelPath = args[0];
string image1    = args[1];
string? image2   = args.Length >= 3 && !args[2].StartsWith("--") ? args[2] : null;
bool faceMode    = args.Contains("--face");

if (faceMode)
{
    Console.WriteLine("[ArcFace] Loading model...");
    using var svc = new FaceEmbeddingService(modelPath);

    var emb1 = svc.GetEmbedding(image1);
    Console.WriteLine($"[ArcFace] Embedding dim: {emb1.Length}");

    if (image2 != null)
    {
        var emb2 = svc.GetEmbedding(image2);
        float sim = EmbeddingMath.CosineSimilarity(emb1, emb2);
        Console.WriteLine($"[ArcFace] Cosine similarity: {sim:F4}");
    }
}
else
{
    Console.WriteLine("[CLIP] Loading model...");
    using var svc = new EmbeddingService(modelPath);

    var emb1 = svc.GetEmbedding(image1);
    Console.WriteLine($"[CLIP] Embedding dim: {emb1.Length}");

    if (image2 != null)
    {
        var emb2 = svc.GetEmbedding(image2);
        float sim = EmbeddingMath.CosineSimilarity(emb1, emb2);
        Console.WriteLine($"[CLIP] Cosine similarity: {sim:F4}");
    }
}
