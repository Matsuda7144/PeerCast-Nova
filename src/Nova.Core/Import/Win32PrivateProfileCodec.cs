using System.Globalization;
using System.Text;

namespace PeerCast.Nova.Core.Import;

/// <summary>
/// Win32 <c>WritePrivateProfileStruct</c> 形式のデコード失敗理由。
/// </summary>
public enum Win32StructDecodeFailure
{
    None = 0,
    Empty,
    InvalidLength,
    InvalidHexCharacter,
    ChecksumMismatch,
}

/// <summary>
/// Win32 <c>WritePrivateProfileStruct</c> の 16 進文字列デコーダおよび <c>COLORREF</c> 変換ユーティリティ。
/// </summary>
public static class Win32PrivateProfileStructCodec
{
    /// <summary>
    /// 16 進文字列をバイト列へ変換し、末尾 1 バイトの加算チェックサム（<c>sum(payload) &amp; 0xFF</c>）を検証する。
    /// </summary>
    public static bool TryDecode(
        string? hex,
        out byte[] payload,
        out Win32StructDecodeFailure failure)
    {
        payload = [];
        if (string.IsNullOrWhiteSpace(hex))
        {
            failure = Win32StructDecodeFailure.Empty;
            return false;
        }

        var trimmed = hex.Trim();
        if (trimmed.Length < 4 || (trimmed.Length & 1) != 0)
        {
            failure = Win32StructDecodeFailure.InvalidLength;
            return false;
        }

        var totalBytes = trimmed.Length / 2;
        var decoded = new byte[totalBytes];
        for (var i = 0; i < totalBytes; i++)
        {
            if (!byte.TryParse(
                    trimmed.AsSpan(i * 2, 2),
                    NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture,
                    out decoded[i]))
            {
                failure = Win32StructDecodeFailure.InvalidHexCharacter;
                return false;
            }
        }

        var payloadLength = totalBytes - 1;
        var checksum = 0;
        for (var i = 0; i < payloadLength; i++)
        {
            checksum = (checksum + decoded[i]) & 0xFF;
        }

        if (checksum != decoded[payloadLength])
        {
            failure = Win32StructDecodeFailure.ChecksumMismatch;
            return false;
        }

        payload = decoded[..payloadLength];
        failure = Win32StructDecodeFailure.None;
        return true;
    }
}

/// <summary>
/// Win32 <c>COLORREF</c> (<c>0x00BBGGRR</c>) を HTML 16 進カラー (<c>#RRGGBB</c>) へ変換する。
/// </summary>
public static class Win32ColorRefConverter
{
    public static string ToHex(uint colorRef)
    {
        var r = colorRef & 0xFF;
        var g = (colorRef >> 8) & 0xFF;
        var b = (colorRef >> 16) & 0xFF;
        return string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");
    }
}

/// <summary>
/// PeCaRecorder INI ファイル用の安全なテキストデコーダ（BOM → 厳密 UTF-8 → CP932）。
/// </summary>
public static class PeCaRecorderTextDecoder
{
    public const long DefaultMaxFileBytes = 4 * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly Lazy<Encoding> ShiftJis = new(CreateShiftJis);

    public static string DecodeBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return StrictUtf8.GetString(bytes[3..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return ShiftJis.Value.GetString(bytes);
        }
    }

    public static bool TryReadTextFile(
        string filePath,
        long maxFileBytes,
        out string text,
        out string? errorMessage)
    {
        text = string.Empty;
        errorMessage = null;

        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                errorMessage = $"ファイルが見つかりません: {filePath}";
                return false;
            }

            if (info.Length > maxFileBytes)
            {
                errorMessage = $"ファイルサイズが上限 ({maxFileBytes / (1024 * 1024)} MB) を超えているため拒否しました: {filePath}";
                return false;
            }

            var bytes = File.ReadAllBytes(filePath);
            if (bytes.Length > maxFileBytes)
            {
                errorMessage = $"ファイルサイズが上限 ({maxFileBytes / (1024 * 1024)} MB) を超えているため拒否しました: {filePath}";
                return false;
            }

            text = DecodeBytes(bytes);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or DecoderFallbackException)
        {
            errorMessage = $"ファイルを読み込めませんでした ({filePath}): {exception.Message}";
            return false;
        }
    }

    private static Encoding CreateShiftJis()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    }
}
