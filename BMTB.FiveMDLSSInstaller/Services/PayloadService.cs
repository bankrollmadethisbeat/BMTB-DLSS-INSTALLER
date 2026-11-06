using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using BMTB.FiveMDLSSInstaller.Models;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Reads the DLSS payload that is embedded in this executable. Nothing is ever
/// downloaded and nothing is extracted to a temporary folder first: files are
/// decompressed as they stream from the assembly straight into FiveM.app\plugins.
///
/// The lookup members are virtual so installer tests can substitute a small payload
/// instead of copying the real ~470 MB one for every case.
public class PayloadService
{
    private const string ResourcePrefix = "payload/";
    private const string HashesResource = ResourcePrefix + "hashes.json";
    private const string CommonFolder = "Common";

    public const string GpuSpecificFileName = "nvngx_dlssnr.dll";

    private readonly Assembly _assembly = typeof(PayloadService).Assembly;
    private readonly Lazy<PayloadManifest> _manifest;

    public PayloadService()
    {
        _manifest = new Lazy<PayloadManifest>(LoadManifest);
    }

    public virtual bool IsAvailable
    {
        get
        {
            try
            {
                return _manifest.Value.Common.Count > 0;
            }
            catch
            {
                return false;
            }
        }
    }

    /// Relative folders that must exist even when they ship empty, because ReShade
    /// expects them (reshade-shaders\Shaders and \Textures).
    public virtual IReadOnlyList<string> Directories => _manifest.Value.Directories;

    /// Everything this installer is allowed to touch, relative to the plugins folder.
    public virtual IReadOnlyList<string> ControlledRelativePaths(DlssPackageType package) =>
        GetEntries(package).Select(e => e.RelativePath).ToArray();

    public virtual IReadOnlyList<PayloadEntry> GetEntries(DlssPackageType package)
    {
        var manifest = _manifest.Value;
        var entries = new List<PayloadEntry>();

        foreach (var (relativePath, hash) in manifest.Common)
        {
            entries.Add(CreateEntry(relativePath, $"{ResourcePrefix}{CommonFolder}/{relativePath}", hash));
        }

        var packageFolder = package.FolderName();
        var packageFiles = package == DlssPackageType.Rtx50 ? manifest.Rtx50 : manifest.Rtx20_30_40;

        foreach (var (relativePath, hash) in packageFiles)
        {
            entries.Add(CreateEntry(relativePath, $"{ResourcePrefix}{packageFolder}/{relativePath}", hash));
        }

        // Order by visible stage so progress messages move forward, never backwards.
        return entries
            .OrderBy(e => Array.IndexOf(InstallStageInfo.Ordered, e.Stage))
            .ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public virtual string? ExpectedHash(DlssPackageType package, string relativePath) =>
        GetEntries(package)
            .FirstOrDefault(e => string.Equals(e.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase))
            ?.Sha256;

    /// The only file that differs between the two packages.
    public virtual string? GpuFileHash(DlssPackageType package)
    {
        var manifest = _manifest.Value;
        var files = package == DlssPackageType.Rtx50 ? manifest.Rtx50 : manifest.Rtx20_30_40;
        return files.TryGetValue(GpuSpecificFileName, out var hash) ? hash : null;
    }

    /// Works out which package an already-installed nvngx_dlssnr.dll belongs to.
    public DlssPackageType? IdentifyPackageFromGpuFileHash(string? hash)
    {
        if (string.IsNullOrWhiteSpace(hash))
        {
            return null;
        }

        if (HashService.HashesMatch(hash, GpuFileHash(DlssPackageType.Rtx50)))
        {
            return DlssPackageType.Rtx50;
        }

        if (HashService.HashesMatch(hash, GpuFileHash(DlssPackageType.Rtx20_30_40)))
        {
            return DlssPackageType.Rtx20_30_40;
        }

        return null;
    }

    /// The decompressed contents of one payload file. Length is the original size.
    public virtual Stream OpenPayloadStream(string resourceName)
    {
        var raw = OpenResource(resourceName);

        try
        {
            var length = ReadCompressedHeader(raw, resourceName);
            return new KnownLengthStream(new DeflateStream(raw, CompressionMode.Decompress), length);
        }
        catch
        {
            raw.Dispose();
            throw;
        }
    }

    public long PayloadLength(string resourceName)
    {
        using var raw = OpenResource(resourceName);
        return ReadCompressedHeader(raw, resourceName);
    }

    private Stream OpenResource(string resourceName) =>
        _assembly.GetManifestResourceStream(resourceName)
        ?? throw new FileNotFoundException(
            $"The embedded payload file '{resourceName}' is missing from this build.");

    /// Layout written by Payload.targets: "BMZ1", Int64 length, Deflate data.
    private static long ReadCompressedHeader(Stream raw, string resourceName)
    {
        Span<byte> header = stackalloc byte[12];
        raw.ReadExactly(header);

        if (!header[..4].SequenceEqual("BMZ1"u8))
        {
            throw new InvalidDataException(
                $"The embedded payload file '{resourceName}' is not in the expected format.");
        }

        return BinaryPrimitives.ReadInt64LittleEndian(header[4..]);
    }

    public long TotalPayloadBytes(DlssPackageType package) =>
        GetEntries(package).Sum(e => e.Length);

    private PayloadEntry CreateEntry(string relativePath, string resourceName, string hash)
    {
        long length = 0;
        try
        {
            length = PayloadLength(resourceName);
        }
        catch (FileNotFoundException)
        {
            // Surfaced later with a clear message when the copy is attempted.
        }

        return new PayloadEntry(relativePath, resourceName, hash, length, StageFor(relativePath));
    }

    private static InstallStage StageFor(string relativePath)
    {
        var name = Path.GetFileName(relativePath);

        if (relativePath.Contains("reshade-shaders", StringComparison.OrdinalIgnoreCase))
        {
            return InstallStage.ReShadeConfig;
        }

        if (name.StartsWith("nvngx_", StringComparison.OrdinalIgnoreCase))
        {
            return InstallStage.DlssFiles;
        }

        if (name.StartsWith("sl.", StringComparison.OrdinalIgnoreCase))
        {
            return InstallStage.Streamline;
        }

        if (name.EndsWith(".addon64", StringComparison.OrdinalIgnoreCase))
        {
            return InstallStage.RenoDx;
        }

        return InstallStage.ReShadeConfig;
    }

    private PayloadManifest LoadManifest()
    {
        using var stream = _assembly.GetManifestResourceStream(HashesResource);
        if (stream is null)
        {
            throw new InvalidOperationException(
                "The embedded DLSS payload is missing. Rebuild with tools\\prepare-payload.ps1.");
        }

        var document = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(stream)
            ?? throw new InvalidOperationException("The embedded payload manifest could not be read.");

        var manifest = new PayloadManifest();

        if (document.TryGetValue(CommonFolder, out var common))
        {
            ReadFileMap(common, manifest.Common);
        }

        if (document.TryGetValue(DlssPackage.Rtx20_30_40FolderName, out var legacy))
        {
            ReadFileMap(legacy, manifest.Rtx20_30_40);
        }

        if (document.TryGetValue(DlssPackage.Rtx50FolderName, out var rtx50))
        {
            ReadFileMap(rtx50, manifest.Rtx50);
        }

        if (document.TryGetValue("directories", out var directories)
            && directories.ValueKind == JsonValueKind.Array)
        {
            foreach (var directory in directories.EnumerateArray())
            {
                var value = directory.GetString();
                if (PathSafety.IsSafeRelativePath(value))
                {
                    manifest.Directories.Add(value!);
                }
            }
        }

        foreach (var relativePath in manifest.Common.Keys
                     .Concat(manifest.Rtx20_30_40.Keys)
                     .Concat(manifest.Rtx50.Keys))
        {
            if (!PathSafety.IsSafeRelativePath(relativePath))
            {
                throw new InvalidOperationException(
                    $"The embedded payload manifest contains an unsafe path: '{relativePath}'.");
            }
        }

        return manifest;
    }

    private static void ReadFileMap(JsonElement element, IDictionary<string, string> target)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var property in element.EnumerateObject())
        {
            var hash = property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(hash))
            {
                target[property.Name] = hash!;
            }
        }
    }

    /// A forward-only read stream that reports the original file size, which
    /// DeflateStream cannot know on its own.
    private sealed class KnownLengthStream(Stream inner, long length) : Stream
    {
        private long _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Advance(inner.Read(buffer, offset, count));

        public override int Read(Span<byte> buffer) => Advance(inner.Read(buffer));

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            Advance(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false));

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            Advance(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private int Advance(int read)
        {
            _position += read;
            return read;
        }
    }

    private sealed class PayloadManifest
    {
        public Dictionary<string, string> Common { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Rtx20_30_40 { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Rtx50 { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Directories { get; } = new();
    }
}
