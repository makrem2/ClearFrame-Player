using System.Security.Cryptography;

namespace ClearFrame.Infrastructure;

/// <summary>
/// Sampled-hash asset identity (SAD section 10): file size + SHA-256 over the
/// head, middle and tail megabyte. A path alone is not identity (files move and
/// get replaced); a full hash of a multi-GB film on every open is too slow.
/// Trade-off, stated plainly: an edit confined to unsampled regions with the
/// same size would not change the fingerprint. Callers that need certainty can
/// request the full hash. The file is opened read-only and never modified.
/// </summary>
public static class AssetFingerprint
{
    private const int SampleBytes = 1024 * 1024;

    public static async Task<string> ComputeSampledAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, bufferSize: 81920, useAsync: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> lengthBytes = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(lengthBytes, stream.Length);
        hash.AppendData(lengthBytes);
        foreach (var offset in SampleOffsets(stream.Length))
        {
            stream.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[Math.Min(SampleBytes, stream.Length - offset)];
            await stream.ReadExactlyAsync(buffer, ct).ConfigureAwait(false);
            hash.AppendData(buffer);
        }
        return "sha256-sampled:" + Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    public static async Task<string> ComputeFullAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read, bufferSize: 81920, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
        return "sha256:" + Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static IEnumerable<long> SampleOffsets(long length)
    {
        if (length <= SampleBytes) { yield return 0; yield break; }
        yield return 0;
        yield return Math.Max(0, length / 2 - SampleBytes / 2);
        yield return length - SampleBytes;
    }
}
