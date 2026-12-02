namespace PeerCast.Nova.Core.Recording;

/// <summary>
/// 録画ファイルの保管方法（永久保存または自動削除対象のタイムシフト保管）。
/// </summary>
public enum RecordingRetentionMode
{
    Permanent = 0,
    Timeshift = 1,
}
