using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace BMTB.FiveMDLSSInstaller.Services;

public sealed record VerificationResult(bool Success, string? Message)
{
    public static readonly VerificationResult Ok = new(true, null);
}

/// Gatekeeper for downloaded updates. A SHA-256 digest reported by GitHub is
/// mandatory: an update that cannot be compared against one is never installed.
/// Authenticode checking is wired up but stays optional until BMTB has a
/// code-signing certificate, so enabling it later needs no updater rewrite.
public sealed class UpdateVerificationService
{
    public const string NoDigestMessage =
        "The update does not publish a checksum, so it cannot be verified and will not be installed.";

    private readonly LoggingService _log;
    private readonly HashService _hash;

    public UpdateVerificationService(LoggingService log, HashService hash)
    {
        _log = log;
        _hash = hash;
    }

    /// Turn on once release EXEs are signed, together with ExpectedPublisher.
    public bool RequireAuthenticodeSignature { get; set; }

    /// The exact certificate subject, e.g. "CN=BMTB, O=BMTB, C=US", once a certificate exists.
    public string? ExpectedPublisher { get; set; }

    public async Task<VerificationResult> VerifyAsync(
        string filePath,
        string? expectedSha256,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(filePath))
        {
            return new VerificationResult(false, "The downloaded update could not be found.");
        }

        var expected = HashService.NormalizeDigest(expectedSha256);
        if (expected is null)
        {
            _log.Error("Update rejected: GitHub did not report a SHA-256 digest for this asset.");
            return new VerificationResult(false, NoDigestMessage);
        }

        var actual = await _hash.ComputeFileHashAsync(filePath, null, cancellationToken).ConfigureAwait(false);

        if (!HashService.HashesMatch(actual, expected))
        {
            _log.Error($"Update hash mismatch. Expected {expected}, calculated {actual}.");
            return new VerificationResult(false,
                "The downloaded update failed its integrity check. The update will not be installed.");
        }

        _log.Info("Update SHA-256 verification passed.");

        if (RequireAuthenticodeSignature)
        {
            var signature = VerifySignature(filePath);
            if (!signature.Success)
            {
                return signature;
            }
        }

        return VerificationResult.Ok;
    }

    private VerificationResult VerifySignature(string filePath)
    {
        try
        {
            var trust = WinTrust.Verify(filePath);
            if (trust != 0)
            {
                _log.Error($"Update Authenticode check failed (WinVerifyTrust 0x{trust:X8}).");
                return new VerificationResult(false, "The downloaded update has an invalid signature.");
            }

#pragma warning disable SYSLIB0057
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(filePath));
#pragma warning restore SYSLIB0057

            if (string.IsNullOrWhiteSpace(ExpectedPublisher))
            {
                _log.Error("Update signature checking is enabled but no expected publisher is configured.");
                return new VerificationResult(false, "The downloaded update was not signed by BMTB.");
            }

            if (!string.Equals(certificate.Subject, ExpectedPublisher, StringComparison.OrdinalIgnoreCase))
            {
                _log.Error($"Update publisher mismatch: {certificate.Subject}");
                return new VerificationResult(false, "The downloaded update was not signed by BMTB.");
            }

            _log.Info($"Update signature verified: {certificate.Subject}");
            return VerificationResult.Ok;
        }
        catch (Exception ex)
        {
            _log.Error("Update signature verification failed.", ex);
            return new VerificationResult(false, "The downloaded update is not signed.");
        }
    }

    /// Asks Windows to validate the Authenticode signature: the file hash must match
    /// the signed hash and the certificate must chain to a trusted root.
    private static class WinTrust
    {
        private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        private const uint UiNone = 2;
        private const uint RevokeWholeChain = 1;
        private const uint ChoiceFile = 1;
        private const uint StateActionVerify = 1;
        private const uint StateActionClose = 2;

        public static int Verify(string filePath)
        {
            var fileInfo = new WINTRUST_FILE_INFO
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
                pcwszFilePath = filePath
            };

            var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
            try
            {
                Marshal.StructureToPtr(fileInfo, filePointer, false);

                var data = new WINTRUST_DATA
                {
                    cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                    dwUIChoice = UiNone,
                    fdwRevocationChecks = RevokeWholeChain,
                    dwUnionChoice = ChoiceFile,
                    pFile = filePointer,
                    dwStateAction = StateActionVerify
                };

                var action = GenericVerifyV2;
                var result = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

                data.dwStateAction = StateActionClose;
                WinVerifyTrust(IntPtr.Zero, ref action, ref data);

                return result;
            }
            finally
            {
                Marshal.DestroyStructure<WINTRUST_FILE_INFO>(filePointer);
                Marshal.FreeHGlobal(filePointer);
            }
        }

        [DllImport("wintrust.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_FILE_INFO
        {
            public uint cbStruct;
            [MarshalAs(UnmanagedType.LPWStr)] public string pcwszFilePath;
            public IntPtr hFile;
            public IntPtr pgKnownSubject;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WINTRUST_DATA
        {
            public uint cbStruct;
            public IntPtr pPolicyCallbackData;
            public IntPtr pSIPClientData;
            public uint dwUIChoice;
            public uint fdwRevocationChecks;
            public uint dwUnionChoice;
            public IntPtr pFile;
            public uint dwStateAction;
            public IntPtr hWVTStateData;
            public IntPtr pwszURLReference;
            public uint dwProvFlags;
            public uint dwUIContext;
            public IntPtr pSignatureSettings;
        }
    }
}
