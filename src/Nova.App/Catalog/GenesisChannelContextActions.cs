using System.Diagnostics;
using PeerCast.Nova.Core.Channels;
using PeerCast.Nova.Core.Recording;

namespace PeerCast.Nova.App;

internal static class GenesisContactUrl
{
    internal const int MaximumCharacters = 2048;

    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaximumCharacters ||
            value.Any(char.IsControl) || value.Contains('\\')) return null;
        var text = value.Trim();
        if (text.Any(char.IsWhiteSpace) || !Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || string.IsNullOrEmpty(uri.Host) ||
            uri.UserInfo.Length != 0 || uri.AbsoluteUri.Length > MaximumCharacters ||
            Uri.UnescapeDataString(text).Any(char.IsControl)) return null;
        return uri.AbsoluteUri;
    }
}

/// <summary>Immutable targets captured before TrackPopupMenu enters its message loop.</summary>
internal sealed record GenesisChannelContextTarget(
    string? ContactUrl, GenesisChannelItem? RecordingChannel, bool StopRecording,
    bool CanRecord, ChannelId? ChannelId, RecordingSessionId? SessionId, string? RecordingDirectory)
{
    public string? DetailsText { get; init; }
    public string SourceToCopy { get; init; } = string.Empty;
    public bool CanTimeshift { get; init; }
    public ChannelId? TimeshiftChannelId { get; init; }
    public string? TimeshiftChannelName { get; init; }
    public string RecordingLabel => StopRecording ? "録画停止" : "録画開始";
}

internal interface IGenesisChannelContextEffects
{
    void OpenContact(string url);
    void CopyContact(string url);
    void CopyDetails(string text);
    bool DirectoryExists(string path);
    void OpenDirectory(string path);
    void Report(GenesisGuiNextChannelContextFailure failure);
    void ReportTimeshiftError(string message) { }
}

internal static class GenesisChannelContextActions
{
    public static GenesisChannelContextTarget Capture(GenesisMainViewModel viewModel, GenesisGuiNextNativeTabRow row)
    {
        var channel = row.IsInteractive ? row.InteractiveChannel : null;
        var presentation = viewModel.GetManualRecordingPresentation(channel);
        var manual = channel is null ? null : viewModel.ActiveManualRecordings.FirstOrDefault(recording =>
            GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var id) && recording.ChannelId == id);
        var stop = presentation.IsRecording && (manual is not null || presentation.CanStop);
        var details = GenesisGuiNextChannelDetailsProjection.FromRow(row);
        ChannelId? timeshiftChannelId = row.ActiveRecording?.ChannelId;
        if (timeshiftChannelId is null && channel is not null &&
            GenesisRecordingCandidateAdapter.TryGetChannelId(channel, out var resolvedChannelId))
        {
            timeshiftChannelId = resolvedChannelId;
        }
        var canTimeshift = timeshiftChannelId is not null &&
            viewModel.CanStartTimeshiftPlayback(timeshiftChannelId);
        return new(GenesisContactUrl.Normalize(channel?.ContactUrl), channel, stop,
            stop ? presentation.CanStop && manual is not null : presentation.CanRecord,
            manual?.ChannelId, manual?.SessionId,
            viewModel.RecordingOutputSettings?.CurrentRuntimeDirectory)
        {
            DetailsText = viewModel.UsesModernAppearance ? details.CopyText : null,
            SourceToCopy = details.Source,
            CanTimeshift = canTimeshift,
            TimeshiftChannelId = timeshiftChannelId,
            TimeshiftChannelName = row.ActiveRecording?.ChannelName ?? channel?.Name,
        };
    }

    public static bool IsAction(GenesisChannelContextMenuCommand command) => command is
        GenesisChannelContextMenuCommand.OpenContact or GenesisChannelContextMenuCommand.CopyContact or
        GenesisChannelContextMenuCommand.Recording or GenesisChannelContextMenuCommand.TimeshiftPlayback or
        GenesisChannelContextMenuCommand.OpenRecordingDirectory or GenesisChannelContextMenuCommand.CopyDetails;

    public static async Task ExecuteAsync(GenesisMainViewModel viewModel, GenesisChannelContextTarget target,
        GenesisChannelContextMenuCommand command, IGenesisChannelContextEffects effects)
    {
        try
        {
            switch (command)
            {
                case GenesisChannelContextMenuCommand.OpenContact:
                    if (GenesisContactUrl.Normalize(target.ContactUrl) is { } openUrl) effects.OpenContact(openUrl);
                    break;
                case GenesisChannelContextMenuCommand.CopyContact:
                    if (GenesisContactUrl.Normalize(target.ContactUrl) is { } copyUrl) effects.CopyContact(copyUrl);
                    break;
                case GenesisChannelContextMenuCommand.CopyDetails when !string.IsNullOrEmpty(target.DetailsText):
                    effects.CopyDetails(target.DetailsText);
                    break;
                case GenesisChannelContextMenuCommand.Recording when target.CanRecord:
                    if (target.StopRecording && target.ChannelId is { } channelId && target.SessionId is { } sessionId)
                        await viewModel.StopManualRecordingAsync(channelId, sessionId).ConfigureAwait(false);
                    else if (!target.StopRecording && target.RecordingChannel is { } channel)
                        await viewModel.StartManualRecordingAsync(channel).ConfigureAwait(false);
                    break;
                case GenesisChannelContextMenuCommand.TimeshiftPlayback
                    when target.CanTimeshift && target.TimeshiftChannelId is { } tsChannelId:
                    var outcome = await viewModel
                        .StartTimeshiftPlaybackAsync(tsChannelId, target.TimeshiftChannelName, target.ContactUrl)
                        .ConfigureAwait(false);
                    if (outcome.Kind != GenesisTimeshiftPlaybackCommandKind.Started &&
                        !string.IsNullOrWhiteSpace(outcome.ErrorMessage))
                    {
                        effects.ReportTimeshiftError(outcome.ErrorMessage);
                    }
                    break;
                case GenesisChannelContextMenuCommand.OpenRecordingDirectory:
                    if (!GenesisRecordingOutputDirectorySettings.TryNormalize(target.RecordingDirectory, out var directory) ||
                        !effects.DirectoryExists(directory!))
                        effects.Report(GenesisGuiNextChannelContextFailure.RecordingDirectoryMissing);
                    else effects.OpenDirectory(directory!);
                    break;
            }
        }
        catch
        {
            effects.Report(command switch
            {
                GenesisChannelContextMenuCommand.Recording => GenesisGuiNextChannelContextFailure.RecordingCommand,
                GenesisChannelContextMenuCommand.CopyDetails => GenesisGuiNextChannelContextFailure.DetailsClipboardCopy,
                GenesisChannelContextMenuCommand.CopyContact => GenesisGuiNextChannelContextFailure.ContactClipboardCopy,
                _ => GenesisGuiNextChannelContextFailure.ExternalOpen,
            });
        }
    }
}

internal sealed class SystemGenesisChannelContextEffects(nint owner) : IGenesisChannelContextEffects
{
    public void OpenContact(string url) => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    public void CopyContact(string url) => GenesisChannelContextMenuNative.CopySourceToClipboard(owner, url,
        reportFailure: () => Report(GenesisGuiNextChannelContextFailure.ContactClipboardCopy));
    public void CopyDetails(string text) => GenesisChannelContextMenuNative.CopySourceToClipboard(owner, text,
        reportFailure: () => Report(GenesisGuiNextChannelContextFailure.DetailsClipboardCopy));
    public bool DirectoryExists(string path) => Directory.Exists(path);
    public void OpenDirectory(string path)
    {
        var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
        start.ArgumentList.Add(path);
        _ = Process.Start(start);
    }
    public void Report(GenesisGuiNextChannelContextFailure failure) =>
        SystemGenesisGuiNextChannelContextFeedback.Report(owner, failure);
    public void ReportTimeshiftError(string message) =>
        _ = Win32NativeMethods.MessageBoxW(owner, message, "追っかけ再生", 0x00000030);
}
