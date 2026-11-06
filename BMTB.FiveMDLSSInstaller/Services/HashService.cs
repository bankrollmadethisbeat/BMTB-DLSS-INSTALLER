using System.IO;
using System.Security.Cryptography;

namespace BMTB.FiveMDLSSInstaller.Services;

public sealed class HashService
{
    private const int BufferSize = 1024 * 1024;

    public async Task<string> ComputeFileHashAsync(
        string path,
        IProgress<long>? bytesRead = null,
        CancellationToken cancellationToken = default)
    {
        await using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);

        return await ComputeHashAsync(stream, bytesRead, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> ComputeHashAsync(
        Stream stream,
        IProgress<long>? bytesRead = null,
        CancellationToken cancellationToken = default)
    {
        using var sha = SHA256.Create();
        var buffer = new byte[BufferSize];
        long total = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)
                .ConfigureAwait(false);

            if (read <= 0)
            {
                break;
            }

            sha.TransformBlock(buffer, 0, read, null, 0);
            total += read;
            bytesRead?.Report(total);
        }

        sha.TransformFinalBlock(buffer, 0, 0);
        return Convert.ToHexString(sha.Hash!);
    }

    public static bool HashesMatch(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left)
        && !string.IsNullOrWhiteSpace(right)
        && string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    /// Accepts both "sha256:ABCD..." (GitHub asset digest) and a bare hex digest.
    public static string? NormalizeDigest(string? digest)
    {
        if (string.IsNullOrWhiteSpace(digest))
        {
            return null;
        }

        var value = digest.Trim();
        var separator = value.IndexOf(':');
        if (separator >= 0)
        {
            var algorithm = value[..separator];
            if (!algorithm.Equals("sha256", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            value = value[(separator + 1)..];
        }

        return value.Length == 64 ? value : null;
    }
}
