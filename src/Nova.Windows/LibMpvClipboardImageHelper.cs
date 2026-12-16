using System.Buffers.Binary;
using System.Runtime.InteropServices;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

/// <summary>
/// BMP 形式のスナップショットから Win32 CF_DIB データを抽出し、クリップボードへコピーする。
/// </summary>
internal static class LibMpvClipboardImageHelper
{
    internal const int MaximumBmpBytes = 128 * 1024 * 1024;
    private const int BmpFileHeaderSize = 14;
    private const int MinimumDibHeaderSize = 40;
    private const uint CfDib = 8;
    private const uint GmemMoveable = 0x0002;

    internal static bool TryExtractDibBytes(ReadOnlySpan<byte> bmpBytes, out byte[] dibBytes)
    {
        dibBytes = [];
        if (bmpBytes.Length is < BmpFileHeaderSize + MinimumDibHeaderSize or > MaximumBmpBytes)
        {
            return false;
        }

        if (bmpBytes[0] != (byte)'B' || bmpBytes[1] != (byte)'M')
        {
            return false;
        }

        var declaredFileSize = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[2..]);
        if (declaredFileSize > (uint)bmpBytes.Length)
        {
            return false;
        }

        var pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[10..]);
        var dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[BmpFileHeaderSize..]);
        if (dibHeaderSize < MinimumDibHeaderSize ||
            BmpFileHeaderSize + (long)dibHeaderSize > bmpBytes.Length ||
            pixelOffset < BmpFileHeaderSize + dibHeaderSize ||
            pixelOffset >= (uint)bmpBytes.Length)
        {
            return false;
        }

        dibBytes = bmpBytes[BmpFileHeaderSize..].ToArray();
        return true;
    }

    internal static bool TryCopyBmpFileToClipboard(string bmpFilePath)
    {
        if (!OperatingSystem.IsWindows() ||
            string.IsNullOrWhiteSpace(bmpFilePath) ||
            !File.Exists(bmpFilePath))
        {
            return false;
        }

        try
        {
            var info = new FileInfo(bmpFilePath);
            if (info.Length is < BmpFileHeaderSize + MinimumDibHeaderSize or > MaximumBmpBytes)
            {
                return false;
            }

            var bmpBytes = File.ReadAllBytes(bmpFilePath);
            if (!TryExtractDibBytes(bmpBytes, out var dibBytes))
            {
                return false;
            }

            var opened = false;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                if (OpenClipboard(0))
                {
                    opened = true;
                    break;
                }

                Thread.Sleep(10);
            }

            if (!opened)
            {
                return false;
            }

            nint globalMemory = 0;
            try
            {
                _ = EmptyClipboard();
                globalMemory = GlobalAlloc(GmemMoveable, (nuint)dibBytes.Length);
                if (globalMemory == 0)
                {
                    return false;
                }

                var locked = GlobalLock(globalMemory);
                if (locked == 0)
                {
                    return false;
                }

                try
                {
                    Marshal.Copy(dibBytes, 0, locked, dibBytes.Length);
                }
                finally
                {
                    _ = GlobalUnlock(globalMemory);
                }

                if (SetClipboardData(CfDib, globalMemory) == 0)
                {
                    return false;
                }

                // SetClipboardData 成功時は OS がメモリ所有権を引き取るため解放しない。
                globalMemory = 0;
                return true;
            }
            finally
            {
                if (globalMemory != 0)
                {
                    _ = GlobalFree(globalMemory);
                }

                _ = CloseClipboard();
            }
        }
        catch
        {
            return false;
        }
    }
}
