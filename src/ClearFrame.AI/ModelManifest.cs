using System.Security.Cryptography;
using ClearFrame.Domain;

namespace ClearFrame.AI;

/// <summary>
/// Official model package manifest. Every official model must permit local use
/// and redistribution including commercial use (master instruction section 8):
/// the license gate is an allowlist, so unknown/NC/ND terms fail closed.
/// Weights are verified by SHA-256 before any native session loads them —
/// an ONNX file is untrusted input until its hash matches the manifest.
/// </summary>
public sealed record ModelManifest(
    string ModelId, string Version, string FileName, string Sha256,
    string LicenseSpdx, IReadOnlyList<ContentCategory> Categories,
    int InputWidth, int InputHeight, bool OutputIsLogits,
    string DatasetLicenseSpdx = "", string TrainingDataProvenance = "")
{
    private static readonly HashSet<string> AllowedLicenses = new(StringComparer.OrdinalIgnoreCase)
    {
        "MIT", "Apache-2.0", "BSD-2-Clause", "BSD-3-Clause", "CC-BY-4.0",
        "CC0-1.0", "LGPL-2.1-or-later", "GPL-3.0-or-later",
    };

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(ModelId)) errors.Add("modelId is required.");
        if (string.IsNullOrWhiteSpace(Version)) errors.Add("version is required.");
        if (string.IsNullOrWhiteSpace(FileName) || Path.GetFileName(FileName) != FileName)
            errors.Add("fileName must be a plain file name inside the model package.");
        if (Sha256.Length != 64 || !Sha256.All(Uri.IsHexDigit))
            errors.Add("sha256 must be 64 hex characters.");
        if (!AllowedLicenses.Contains(LicenseSpdx))
            errors.Add($"License '{LicenseSpdx}' is not on the commercial-redistribution allowlist.");
        // Weights are only as clean as their training data: dataset terms and
        // provenance are mandatory, not metadata niceties.
        if (!AllowedLicenses.Contains(DatasetLicenseSpdx))
            errors.Add($"Dataset license '{DatasetLicenseSpdx}' is not on the allowlist.");
        if (string.IsNullOrWhiteSpace(TrainingDataProvenance))
            errors.Add("Training data provenance is required.");
        if (Categories.Count == 0) errors.Add("At least one category is required.");
        if (Categories.Distinct().Count() != Categories.Count) errors.Add("Categories must be unique.");
        if (InputWidth is < 32 or > 1024 || InputHeight is < 32 or > 1024)
            errors.Add("Input size must be within 32..1024.");
        return errors;
    }
}

public static class ModelPackageVerifier
{
    public static async Task<string> VerifyAsync(
        ModelManifest manifest, string packageDirectory, CancellationToken ct)
    {
        var errors = manifest.Validate();
        if (errors.Count > 0)
            throw new InvalidOperationException("Invalid model manifest: " + string.Join(" ", errors));
        var packageRoot = Path.GetFullPath(packageDirectory);
        var path = Path.GetFullPath(Path.Combine(packageRoot, manifest.FileName));
        if (!path.StartsWith(packageRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Model file escapes the package directory.");
        if (!File.Exists(path)) throw new FileNotFoundException("Model file not found in package.", manifest.FileName);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, 81920, useAsync: true);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        if (!string.Equals(hash, manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "Model file hash does not match the manifest; refusing to load untrusted weights.");
        return path;
    }
}
