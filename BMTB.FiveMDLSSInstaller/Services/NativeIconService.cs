using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace BMTB.FiveMDLSSInstaller.Services;

/// Reads the shell icon of a game or launcher executable for the library tiles.
/// Extraction runs with a short timeout because the shell can hang on network or
/// offline paths; a missing icon simply falls back to the placeholder.
public static class NativeIconService
{
    private const uint ShgfiIcon = 0x100;

    private static readonly TimeSpan ExtractTimeout = TimeSpan.FromMilliseconds(250);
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

        var icon = ExtractWithTimeout(normalized);

        lock (Sync)
        {
            Cache[normalized] = icon;
            return icon;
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
        var info = new ShFileInfo { szDisplayName = string.Empty, szTypeName = string.Empty };

        if (SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<ShFileInfo>(), ShgfiIcon) == IntPtr.Zero
            || info.hIcon == IntPtr.Zero)
        {
            return ExtractWithExtractIconEx(path);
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

    private static ImageSource? ExtractWithExtractIconEx(string path)
    {
        var large = new nint[1];
        var small = new nint[1];

        if (ExtractIconEx(path, 0, large, small, 1) < 1 || large[0] == IntPtr.Zero)
        {
            if (small[0] != IntPtr.Zero)
            {
                DestroyIcon(small[0]);
            }

            return null;
        }

        try
        {
            if (small[0] != IntPtr.Zero)
            {
                DestroyIcon(small[0]);
            }

            return BitmapFromHIcon(large[0]);
        }
        finally
        {
            DestroyIcon(large[0]);
        }
    }

    private static ImageSource? BitmapFromHIcon(nint handle)
    {
        try
        {
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(
                handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(64, 64));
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

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(
        string lpszFile, int nIconIndex, nint[] phiconLarge, nint[] phiconSmall, int nIcons);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);
}
