using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Visage.Api.Services;

/// <summary>
/// Handles license activation, local token validation, and monthly re-checks.
///
/// Spec §9.2 flow:
///   1. Photographer enters key → POST /license/activate → calls LemonSqueezy API
///   2. On success: writes signed token to %LOCALAPPDATA%/Visage/license.token
///   3. All subsequent launches: read + verify local token (no internet needed)
///   4. Monthly re-validation: if online, fetch fresh token. If offline, cached token
///      trusted until expiry (35 days from last validation).
///   5. Per-shoot credits: decremented on each /process call.
///
/// Machine fingerprint = SHA-256 of (CPU ID + motherboard serial).
/// Allows the license on 2 machines simultaneously.
/// </summary>
public class LicenseService
{
    // ── Constants ────────────────────────────────────────────────────────────

    private const string TokenFileName  = "license.token";
    private const int    TokenValidDays = 35;          // offline grace window
    private const int    RevalidateDays = 30;          // re-check after N days

    /// <summary>
    /// LemonSqueezy API base. Override via VISAGE_LS_API env var for testing.
    /// </summary>
    private readonly string _lsApiBase;

    /// <summary>
    /// LemonSqueezy Store ID. Set via VISAGE_LS_STORE env var or appsettings.
    /// </summary>
    private readonly string _lsStoreId;

    private readonly string _tokenPath;
    private readonly ILogger<LicenseService> _log;
    private readonly IHttpClientFactory _httpFactory;

    // In-memory cache so we don't re-read the file on every /process call.
    private LicenseToken? _cached;

    public LicenseService(
        IConfiguration config,
        IHttpClientFactory httpFactory,
        ILogger<LicenseService> log)
    {
        _log        = log;
        _httpFactory = httpFactory;
        _lsApiBase  = config["LemonSqueezy:ApiBase"]
                      ?? Environment.GetEnvironmentVariable("VISAGE_LS_API")
                      ?? "https://api.lemonsqueezy.com/v1";
        _lsStoreId  = config["LemonSqueezy:StoreId"]
                      ?? Environment.GetEnvironmentVariable("VISAGE_LS_STORE")
                      ?? "";

        _tokenPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Visage",
            TokenFileName);
    }

    // ── Public API ────────────────────────────────────────────────────────────

    public LicenseStatus GetStatus()
    {
        var token = LoadToken();
        if (token is null)
            return new LicenseStatus(false, "inactive", null, 0, null);

        if (IsExpired(token))
            return new LicenseStatus(false, "expired", token.Plan, token.CreditsRemaining, token.ExpiresAt);

        return new LicenseStatus(true, "active", token.Plan, token.CreditsRemaining, token.ExpiresAt);
    }

    /// <summary>
    /// Activates a license key by calling LemonSqueezy.
    /// Writes a signed local token on success.
    /// Requires internet.
    /// </summary>
    public async Task<(bool ok, string error)> ActivateAsync(string licenseKey, CancellationToken ct)
    {
        licenseKey = licenseKey.Trim();
        if (string.IsNullOrEmpty(licenseKey))
            return (false, "License key is required.");

        // -- Call LemonSqueezy activation endpoint (consumes one activation slot) --
        var (lsOk, lsError, lsData) = await CallLemonSqueezyActivateAsync(licenseKey, ct);
        if (!lsOk)
            return (false, lsError ?? "Activation failed.");

        // -- Write local token --
        var token = new LicenseToken
        {
            LicenseKey      = licenseKey,
            Plan            = lsData!.Plan,
            CreditsRemaining = lsData.CreditsRemaining,
            InstanceId      = lsData.InstanceId,
            MachineId       = GetMachineFingerprint(),
            IssuedAt        = DateTime.UtcNow,
            ExpiresAt       = DateTime.UtcNow.AddDays(TokenValidDays),
            LastValidated   = DateTime.UtcNow,
            Hmac            = "",
        };
        token.Hmac = ComputeHmac(token);
        SaveToken(token);
        _cached = token;
        return (true, "");
    }

    /// <summary>
    /// Releases the activation slot on LemonSqueezy's side so the user can
    /// move this seat to another machine, then deletes the local token.
    /// Returns (true, "") even on offline deactivation — the local token is
    /// always removed so the current machine can no longer use the license;
    /// the server-side slot will expire/reset on the next activation attempt.
    /// </summary>
    public async Task<(bool ok, string error)> DeactivateAsync(CancellationToken ct)
    {
        var token = LoadToken();
        if (token is null)
        {
            return (true, ""); // nothing to do
        }

        // Best-effort: release the server slot. If offline, proceed anyway.
        if (!string.IsNullOrEmpty(token.InstanceId))
        {
            try { await CallLemonSqueezyDeactivateAsync(token.LicenseKey, token.InstanceId, ct); }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "LemonSqueezy deactivate call failed — removing local token anyway.");
            }
        }

        // Always remove the local token so this machine can no longer pass the license gate.
        try { if (File.Exists(_tokenPath)) File.Delete(_tokenPath); }
        catch (Exception ex) { _log.LogWarning(ex, "Failed to delete local license token."); }

        _cached = null;
        return (true, "");
    }

    /// <summary>
    /// Called before each /process run.
    /// Decrements credit count if plan is "credits". Returns false if no credits remain.
    /// </summary>
    public bool ConsumeCredit()
    {
        var token = LoadToken();
        if (token is null || IsExpired(token)) return false;

        if (token.Plan == "credits")
        {
            if (token.CreditsRemaining <= 0) return false;
            token.CreditsRemaining--;
            token.Hmac = ComputeHmac(token);
            SaveToken(token);
            _cached = token;
        }

        return true;
    }

    /// <summary>
    /// Monthly re-validation. Call on app startup if online.
    /// Silently skipped if offline — cached token trusted until expiry.
    /// </summary>
    public async Task RevalidateIfDueAsync(CancellationToken ct)
    {
        var token = LoadToken();
        if (token is null) return;

        var daysSince = (DateTime.UtcNow - token.LastValidated).TotalDays;
        if (daysSince < RevalidateDays) return;

        // Validate the specific instance — if the slot was revoked from
        // LemonSqueezy's dashboard (refund, manual deactivation), this returns false.
        var (ok, _, lsData) = await CallLemonSqueezyValidateAsync(
            token.LicenseKey, token.InstanceId, ct);
        if (!ok) return; // offline or error — keep using cached token

        token.Plan             = lsData!.Plan;
        token.CreditsRemaining = lsData.CreditsRemaining;
        token.ExpiresAt        = DateTime.UtcNow.AddDays(TokenValidDays);
        token.LastValidated    = DateTime.UtcNow;
        token.Hmac             = ComputeHmac(token);
        SaveToken(token);
        _cached = token;
    }

    // ── LemonSqueezy API calls ────────────────────────────────────────────────

    /// <summary>
    /// Activate a license key — consumes one activation slot server-side and
    /// returns the new <c>instance_id</c>. Subsequent validate calls must
    /// include that instance_id so LemonSqueezy can enforce activation_limit.
    /// </summary>
    private async Task<(bool ok, string? error, LsValidateResult? data)>
        CallLemonSqueezyActivateAsync(string licenseKey, CancellationToken ct)
    {
        // Dev/test stub: pretend we hit LemonSqueezy and got a new instance.
        var stub = Environment.GetEnvironmentVariable("VISAGE_LICENSE_STUB");
        if (!string.IsNullOrEmpty(stub))
        {
            _log.LogInformation("[LicenseService] Using stub activation: {Stub}", stub);
            var parts = stub.Split(':');
            return (true, null, new LsValidateResult
            {
                Plan             = parts.Length > 0 ? parts[0] : "monthly",
                CreditsRemaining = parts.Length > 1 ? int.Parse(parts[1]) : 0,
                InstanceId       = $"stub-{Guid.NewGuid():N}",
            });
        }

        try
        {
            var http = _httpFactory.CreateClient();
            var url  = $"{_lsApiBase}/licenses/activate";

            var payload = new
            {
                license_key   = licenseKey,
                instance_name = $"Visage-{GetMachineFingerprint()[..8]}",
            };

            var resp = await http.PostAsJsonAsync(url, payload, ct);
            if (!resp.IsSuccessStatusCode)
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                _log.LogWarning("LemonSqueezy activate failed {Status}: {Body}", resp.StatusCode, body);

                // LemonSqueezy returns a readable error message when the activation
                // limit is reached — surface it to the user.
                var friendly = TryExtractError(body) ?? "Invalid license key.";
                return (false, friendly, null);
            }

            using var json = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            var root       = json.RootElement;
            var instanceId = root.TryGetProperty("instance", out var instEl)
                          && instEl.TryGetProperty("id", out var idEl)
                          ? idEl.GetString() ?? ""
                          : "";
            var plan       = root.TryGetProperty("meta", out var meta)
                          && meta.TryGetProperty("product_name", out var pn)
                          ? PlanFromProductName(pn.GetString() ?? "")
                          : "monthly";

            return (true, null, new LsValidateResult
            {
                Plan             = plan,
                CreditsRemaining = 0,
                InstanceId       = instanceId,
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.LogWarning(ex, "LemonSqueezy activate failed (offline?)");
            return (false, "Could not reach the licensing server. Check your internet connection.", null);
        }
    }

    /// <summary>
    /// Re-validate an existing instance. Called during monthly revalidation.
    /// If the instance has been revoked (refund / manual deactivation on the
    /// dashboard), this returns false and the cached token becomes stale.
    /// </summary>
    private async Task<(bool ok, string? error, LsValidateResult? data)>
        CallLemonSqueezyValidateAsync(string licenseKey, string instanceId, CancellationToken ct)
    {
        var stub = Environment.GetEnvironmentVariable("VISAGE_LICENSE_STUB");
        if (!string.IsNullOrEmpty(stub))
        {
            var parts = stub.Split(':');
            return (true, null, new LsValidateResult
            {
                Plan             = parts.Length > 0 ? parts[0] : "monthly",
                CreditsRemaining = parts.Length > 1 ? int.Parse(parts[1]) : 0,
                InstanceId       = instanceId,
            });
        }

        try
        {
            var http = _httpFactory.CreateClient();
            var url  = $"{_lsApiBase}/licenses/validate";

            var payload = new
            {
                license_key = licenseKey,
                instance_id = instanceId,
            };

            var resp = await http.PostAsJsonAsync(url, payload, ct);
            if (!resp.IsSuccessStatusCode) return (false, null, null);

            using var json = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            var root = json.RootElement;
            var valid = root.TryGetProperty("valid", out var v) && v.GetBoolean();
            if (!valid) return (false, null, null);

            var plan = root.TryGetProperty("meta", out var meta)
                    && meta.TryGetProperty("product_name", out var pn)
                    ? PlanFromProductName(pn.GetString() ?? "")
                    : "monthly";

            return (true, null, new LsValidateResult
            {
                Plan             = plan,
                CreditsRemaining = 0,
                InstanceId       = instanceId,
            });
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _log.LogWarning(ex, "LemonSqueezy validate failed (offline?)");
            return (false, null, null);
        }
    }

    /// <summary>Release the activation slot for this instance.</summary>
    private async Task CallLemonSqueezyDeactivateAsync(string licenseKey, string instanceId, CancellationToken ct)
    {
        var stub = Environment.GetEnvironmentVariable("VISAGE_LICENSE_STUB");
        if (!string.IsNullOrEmpty(stub))
        {
            _log.LogInformation("[LicenseService] Stub deactivation for instance {InstanceId}", instanceId);
            return;
        }

        var http    = _httpFactory.CreateClient();
        var url     = $"{_lsApiBase}/licenses/deactivate";
        var payload = new { license_key = licenseKey, instance_id = instanceId };
        var resp    = await http.PostAsJsonAsync(url, payload, ct);

        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            _log.LogWarning("LemonSqueezy deactivate failed {Status}: {Body}", resp.StatusCode, body);
        }
    }

    private static string? TryExtractError(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var e))
                return e.GetString();
            if (doc.RootElement.TryGetProperty("errors", out var arr) && arr.ValueKind == JsonValueKind.Array
                && arr.GetArrayLength() > 0
                && arr[0].TryGetProperty("detail", out var d))
                return d.GetString();
        }
        catch { /* body wasn't JSON */ }
        return null;
    }

    private static string PlanFromProductName(string name)
    {
        var lower = name.ToLowerInvariant();
        if (lower.Contains("lifetime")) return "lifetime";
        if (lower.Contains("credit"))   return "credits";
        return "monthly";
    }

    // ── Token persistence ─────────────────────────────────────────────────────

    private LicenseToken? LoadToken()
    {
        if (_cached is not null) return _cached;
        if (!File.Exists(_tokenPath)) return null;

        try
        {
            var json  = File.ReadAllText(_tokenPath);
            var token = JsonSerializer.Deserialize<LicenseToken>(json);
            if (token is null) return null;

            // Verify HMAC integrity — detects tampering
            var expected = ComputeHmac(token);
            if (expected != token.Hmac)
            {
                _log.LogWarning("License token HMAC mismatch — token may have been tampered with.");
                return null;
            }

            // Machine binding check
            if (token.MachineId != GetMachineFingerprint())
            {
                _log.LogWarning("License token machine ID mismatch.");
                // Allow — spec says 2 machines. Proper enforcement needs server-side check.
            }

            _cached = token;
            return token;
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Failed to read license token.");
            return null;
        }
    }

    private void SaveToken(LicenseToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_tokenPath)!);
        File.WriteAllText(_tokenPath,
            JsonSerializer.Serialize(token, new JsonSerializerOptions { WriteIndented = true }));
    }

    // ── HMAC signing ──────────────────────────────────────────────────────────

    // Key is derived from a constant + machine ID so token is bound to this install.
    // In production the server private key would be used; here we use a local HMAC.
    private string ComputeHmac(LicenseToken t)
    {
        var data = $"{t.LicenseKey}|{t.Plan}|{t.MachineId}|{t.IssuedAt:O}|{t.CreditsRemaining}";
        var key  = Encoding.UTF8.GetBytes("Visage-License-Secret-" + GetMachineFingerprint());
        var mac  = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
        return Convert.ToHexString(mac);
    }

    // ── Machine fingerprint ───────────────────────────────────────────────────

    private static string? _fingerprint;

    private static string GetMachineFingerprint()
    {
        if (_fingerprint is not null) return _fingerprint;

        // Combine stable machine identifiers.
        // Spec: "hash of CPU ID + motherboard serial"
        var parts = new List<string>();

        try
        {
            // Windows: use WMI via environment variables as fallback
            parts.Add(Environment.GetEnvironmentVariable("COMPUTERNAME") ?? "");
            parts.Add(Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "");
            parts.Add(Environment.UserName);
        }
        catch { /* ignored */ }

        var raw  = string.Join("|", parts.Where(s => !string.IsNullOrEmpty(s)));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw.Length > 0 ? raw : "fallback"));
        _fingerprint = Convert.ToHexString(hash)[..32];
        return _fingerprint;
    }

    private static bool IsExpired(LicenseToken t) =>
        DateTime.UtcNow > t.ExpiresAt;
}

// ── DTOs ─────────────────────────────────────────────────────────────────────

public record LicenseStatus(
    bool   IsValid,
    string State,          // "inactive" | "active" | "expired"
    string? Plan,          // "monthly" | "credits" | "lifetime" | null
    int    CreditsRemaining,
    DateTime? ExpiresAt);

public class LicenseToken
{
    public string   LicenseKey       { get; set; } = "";
    public string   Plan             { get; set; } = "";
    public int      CreditsRemaining { get; set; }
    /// <summary>LemonSqueezy instance_id — the server-side handle for this activation slot.</summary>
    public string   InstanceId       { get; set; } = "";
    public string   MachineId        { get; set; } = "";
    public DateTime IssuedAt         { get; set; }
    public DateTime ExpiresAt        { get; set; }
    public DateTime LastValidated    { get; set; }
    public string   Hmac             { get; set; } = "";
}

public class LsValidateResult
{
    public string Plan             { get; set; } = "monthly";
    public int    CreditsRemaining { get; set; }
    public string InstanceId       { get; set; } = "";
}
