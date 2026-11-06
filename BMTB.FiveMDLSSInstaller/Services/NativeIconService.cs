using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Reads the icon of a game or launcher executable, and the banner art, for the library cards.
/// Extraction runs with a short timeout because the shell can hang on network or
/// offline paths; a missing icon simply falls back to the card's generated artwork.
public static class NativeIconService
{
    private const uint ShgfiIcon = 0x100;
    private const int IconSize = 128;
    private const uint ExtractFailed = 0xFFFFFFFF;

    private static readonly TimeSpan ExtractTimeout = TimeSpan.FromMilliseconds(600);
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object Sync = new();

    public static ImageSource? Extract(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || IsUnsafeIconPath(path))
        {
            return null;
        }

        string normalized;
        try
        {
            normalized = PathSafety.Normalize(path);
        }
        catch
        {
            return null;
        }

        lock (Sync)
        {
            if (Cache.TryGetValue(normalized, out var cached))
            {
                return cached;
            }
        }

        // Xbox (Game Pass) executables usually carry no icon of their own; the tile art
        // lives next to the package's MicrosoftGame.config.
        var icon = LoadImage(GameArtworkService.FindXboxPackageImage(normalized, "Square150x150Logo"), IconSize)
                   ?? ExtractWithTimeout(normalized);

        lock (Sync)
        {
            Cache[normalized] = icon;
            return icon;
        }
    }

    /// Decodes an image file at a bounded width so large artwork does not sit in memory
    /// at full resolution. Returns null for a missing or unreadable file.
    public static ImageSource? LoadImage(string? path, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = decodeWidth;
            bitmap.UriSource = new Uri(path);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    private static bool IsUnsafeIconPath(string path) =>
        path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\WinSxS\", StringComparison.OrdinalIgnoreCase)
        || path.Contains(@"\System Volume Information\", StringComparison.OrdinalIgnoreCase);

    private static ImageSource? ExtractWithTimeout(string path)
    {
        ImageSource? result = null;
        using var done = new ManualResetEventSlim(false);

        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                result = ExtractUncached(path);
            }
            catch
            {
                result = null;
            }
            finally
            {
                try
                {
                    done.Set();
                }
                catch (ObjectDisposedException)
                {
                    // The caller already gave up waiting.
                }
            }
        });

        return done.Wait(ExtractTimeout) ? result : null;
    }

    private static ImageSource? ExtractUncached(string path)
    {
        // Ask for the icon at card size so Windows picks the largest image in the file
        // (often a 256px PNG) instead of the 32px shell icon scaled up.
        var handles = new nint[1];
        var extracted = PrivateExtractIcons(path, 0, IconSize, IconSize, handles, null, 1, 0);

        if (extracted == 0)
        {
            // The executable has no icon; the shell would hand back the blank default one.
            return null;
        }

        if (extracted != ExtractFailed && handles[0] != IntPtr.Zero)
        {
            try
            {
                return BitmapFromHIcon(handles[0]);
            }
            finally
            {
                DestroyIcon(handles[0]);
            }
        }

        return ExtractWithShell(path);
    }

    private static ImageSource? ExtractWithShell(string path)
    {
        var info = new ShFileInfo { szDisplayName = string.Empty, szTypeName = string.Empty };

        if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon) == IntPtr.Zero
            || info.hIcon == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return BitmapFromHIcon(info.hIcon);
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }

    private static ImageSource? BitmapFromHIcon(nint handle)
    {
        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileInfo
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(
        string pszPath, uint dwFileAttributes, ref ShFileInfo psfi, uint cbFileInfo, uint uFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint PrivateExtractIcons(
        string lpszFile, int nIconIndex, int cxIcon, int cyIcon, nint[] phicon, int[]? piconid, uint nIcons,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);
}
