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
        var effectiveLength = bmpBytes.Length;
        if (declaredFileSize > 0)
        {
            if (declaredFileSize > (uint)bmpBytes.Length || declaredFileSize < BmpFileHeaderSize + MinimumDibHeaderSize)
            {
                return false;
            }

            effectiveLength = (int)declaredFileSize;
        }

        var pixelOffset = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[10..]);
        var dibHeaderSize = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[BmpFileHeaderSize..]);
        if (dibHeaderSize < MinimumDibHeaderSize ||
            BmpFileHeaderSize + (long)dibHeaderSize > effectiveLength ||
            pixelOffset < BmpFileHeaderSize + dibHeaderSize ||
            pixelOffset >= (uint)effectiveLength)
        {
            return false;
        }

        var width = BinaryPrimitives.ReadInt32LittleEndian(bmpBytes[(BmpFileHeaderSize + 4)..]);
        var height = BinaryPrimitives.ReadInt32LittleEndian(bmpBytes[(BmpFileHeaderSize + 8)..]);
        var bitCount = BinaryPrimitives.ReadUInt16LittleEndian(bmpBytes[(BmpFileHeaderSize + 14)..]);
        var compression = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[(BmpFileHeaderSize + 16)..]);
        var colorsUsed = BinaryPrimitives.ReadUInt32LittleEndian(bmpBytes[(BmpFileHeaderSize + 32)..]);
        if (width <= 0 || height == 0 || height == int.MinValue || bitCount is not (1 or 4 or 8 or 16 or 24 or 32))
        {
            return false;
        }

        // BITMAPINFOHEADER (40B) + BI_BITFIELDS (3) では直後にカラーマスク 12B が続く。
        var maskBytes = dibHeaderSize == MinimumDibHeaderSize && compression == 3 ? 12L : 0L;
        var paletteEntries = colorsUsed > 0
            ? colorsUsed
            : bitCount <= 8
                ? 1u << bitCount
                : 0u;
        var headerAndPaletteBytes = (long)dibHeaderSize + maskBytes + (paletteEntries * 4L);
        if (BmpFileHeaderSize + headerAndPaletteBytes > pixelOffset)
        {
            return false;
        }

        var pixelBytesLength = effectiveLength - (int)pixelOffset;
        if (compression is 0 or 3)
        {
            var stride = ((((long)width * bitCount) + 31L) / 32L) * 4L;
            var requiredPixelBytes = stride * Math.Abs((long)height);
            if (pixelBytesLength < requiredPixelBytes)
            {
                return false;
            }
        }

        var headerAndPaletteEnd = BmpFileHeaderSize + (int)headerAndPaletteBytes;
        if (headerAndPaletteEnd == (int)pixelOffset)
        {
            dibBytes = bmpBytes[BmpFileHeaderSize..effectiveLength].ToArray();
            return true;
        }

        // bfOffBits とヘッダ／パレット末尾にギャップがある場合、CF_DIB 契約に合わせてギャップを詰める。
        var packed = new byte[(int)headerAndPaletteBytes + pixelBytesLength];
        bmpBytes.Slice(BmpFileHeaderSize, (int)headerAndPaletteBytes).CopyTo(packed);
        bmpBytes.Slice((int)pixelOffset, pixelBytesLength).CopyTo(packed.AsSpan((int)headerAndPaletteBytes));
        dibBytes = packed;
        return true;
    }

    internal static bool TryCopyBmpFileToClipboard(string bmpFilePath, nint ownerWindow = 0)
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
                if (OpenClipboard(ownerWindow))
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
                if (!EmptyClipboard())
                {
                    return false;
                }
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
