using System.Text.Json;

namespace Visage.Api.Services;

/// <summary>
/// Persists user-configurable thresholds to %LOCALAPPDATA%/Visage/settings.json.
/// Spec §9 / §4.1 / §8.3: VIP threshold (default 0.6) and blur threshold (default 80)
/// must be tunable from the Settings screen.
/// </summary>
public class AppSettingsService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Visage", "settings.json");

    private static readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true };

    private AppSettingsData _data;

    public AppSettingsService()
    {
        _data = Load();
    }

    public AppSettingsData Current => _data;

    public void Update(AppSettingsData updated)
    {
        // Clamp values to sensible ranges
        updated = updated with
        {
            VipSimilarityThreshold    = Math.Clamp(updated.VipSimilarityThreshold,    0.1f,  1.0f),
            IdentityThreshold         = Math.Clamp(updated.IdentityThreshold,          0.20f, 0.70f),
            BlurThreshold             = Math.Clamp(updated.BlurThreshold,              1.0,   500.0),
            DuplicateHammingThreshold = Math.Clamp(updated.DuplicateHammingThreshold,  1,     32),
        };

        _data = updated;
        Save(updated);
    }

    private static AppSettingsData Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<AppSettingsData>(json) ?? Defaults();
            }
        }
        catch { /* corrupt file — fall through to defaults */ }

        return Defaults();
    }

    private void Save(AppSettingsData data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(data, _jsonOpts));
        }
        catch { /* non-fatal — settings just won't persist across restarts */ }
    }

    private static AppSettingsData Defaults() => new(
        VipSimilarityThreshold:    0.60f,
        IdentityThreshold:         0.38f,
        BlurThreshold:             80.0,
        DuplicateHammingThreshold: 8
    );
}

public record AppSettingsData(
    /// <summary>Cosine similarity threshold for VIP face matching. Spec §4.1 default 0.6.</summary>
    float VipSimilarityThreshold,
    /// <summary>ArcFace cosine threshold for person identity clustering. Lower = more tolerant of pose/angle variation. Default 0.38.</summary>
    float IdentityThreshold,
    /// <summary>Laplacian variance below this = blurry. Spec §8.3 default 80.</summary>
    double BlurThreshold,
    /// <summary>Hamming distance at or below this = near-duplicate. Spec §8.3 default 8.</summary>
    int DuplicateHammingThreshold
);
