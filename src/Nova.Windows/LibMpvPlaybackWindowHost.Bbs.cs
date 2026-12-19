using System.Diagnostics;
using System.Runtime.InteropServices;
using PeerCast.Nova.Foundation.Logging;
using PeerCast.Nova.Foundation.Threading;
using PeerCast.Nova.Playback.Bbs;
using static PeerCast.Nova.Windows.Win32WindowNativeMethods;

namespace PeerCast.Nova.Windows;

internal sealed partial class LibMpvPlaybackWindowHost
{
    private void OnBbsStateChanged(BbsSessionSnapshot snapshot)
    {
        nint window;
        lock (_sync)
        {
            window = _window;
        }

        if (window != 0 && IsWindow(window))
        {
            _ = PostMessageW(window, WindowMessageBbsStateChanged, 0, 0);
        }
    }

    private void SyncBbsControls()
    {
        if (!HasBbs)
        {
            return;
        }

        var snapshot = _options.BbsSession!.Snapshot;
        var ngFilter = WindowState.CreateBbsNgFilter();
        _bbsPopup?.UpdatePosts(snapshot.Posts, ngFilter, snapshot.StatusMessage);
        _bbsSidePanel?.UpdatePosts(snapshot.Posts, ngFilter, snapshot.StatusMessage);
        if (snapshot.NextThreadCandidate is { } candidate &&
            !string.Equals(_notifiedNextThreadKey, candidate.Key, StringComparison.Ordinal))
        {
            _notifiedNextThreadKey = candidate.Key;
            OsdMessageRequested?.Invoke($"次スレ候補を検出: {candidate.Title} ({candidate.PostCount})", 4500);
        }

        if (_bbsThreadBar != 0)
        {
            var displayText = FormatThreadBarDisplayText(snapshot);
            if (!string.Equals(_lastBbsThreadBarText, displayText, StringComparison.Ordinal))
            {
                _lastBbsThreadBarText = displayText;
                _ = SetWindowTextW(_bbsThreadBar, displayText);
                _ = InvalidateRect(_bbsThreadBar, 0, false);
            }
        }
    }

    private string FormatThreadBarDisplayText(BbsSessionSnapshot snapshot)
    {
        var postError = Volatile.Read(ref _bbsPostError);
        return !string.IsNullOrWhiteSpace(postError)
            ? $"[ {postError} ]  {snapshot.FormatThreadBarText()}"
            : snapshot.FormatThreadBarText();
    }

    private void ApplyBbsThemeOnUiThread(bool isLightTheme)
    {
        if (_bbsIsLightTheme == isLightTheme)
        {
            return;
        }

        var nextPalette = LibMpvPlaybackBbsThemePalette.For(isLightTheme);
        var nextPanel = CreateSolidBrush(nextPalette.BarPanel);
        var nextInput = CreateSolidBrush(nextPalette.BarInput);
        var nextBorder = CreateSolidBrush(nextPalette.BarBorder);
        var nextSeparator = CreateSolidBrush(nextPalette.BarSeparator);
        var nextSelected = CreateSolidBrush(nextPalette.BarSelected);
        var nextHover = CreateSolidBrush(nextPalette.BarHover);
        var nextAccent = CreateSolidBrush(nextPalette.BarAccent);

        if (OperatingSystem.IsWindows() &&
            (nextPanel == 0 ||
             nextInput == 0 ||
             nextBorder == 0 ||
             nextSeparator == 0 ||
             nextSelected == 0 ||
             nextHover == 0 ||
             nextAccent == 0))
        {
            DeleteBrush(ref nextPanel);
            DeleteBrush(ref nextInput);
            DeleteBrush(ref nextBorder);
            DeleteBrush(ref nextSeparator);
            DeleteBrush(ref nextSelected);
            DeleteBrush(ref nextHover);
            DeleteBrush(ref nextAccent);
            return;
        }

        DeleteBrush(ref _bbsPanelBrush);
        DeleteBrush(ref _bbsInputBrush);
        DeleteBrush(ref _bbsBorderBrush);
        DeleteBrush(ref _bbsSeparatorBrush);
        DeleteBrush(ref _bbsSelectedBrush);
        DeleteBrush(ref _bbsHoverBrush);
        DeleteBrush(ref _bbsAccentBrush);

        _bbsPanelBrush = nextPanel;
        _bbsInputBrush = nextInput;
        _bbsBorderBrush = nextBorder;
        _bbsSeparatorBrush = nextSeparator;
        _bbsSelectedBrush = nextSelected;
        _bbsHoverBrush = nextHover;
        _bbsAccentBrush = nextAccent;
        _bbsIsLightTheme = isLightTheme;
        _bbsPalette = nextPalette;

        _bbsPopup?.SetLightTheme(isLightTheme);
        _bbsSidePanel?.SetLightTheme(isLightTheme);

        if (_bbsThreadBar != 0 && IsWindow(_bbsThreadBar))
        {
            _ = InvalidateRect(_bbsThreadBar, 0, true);
        }

        if (_bbsInputEdit != 0 && IsWindow(_bbsInputEdit))
        {
            _ = InvalidateRect(_bbsInputEdit, 0, true);
        }

        if (_bbsSendButton != 0 && IsWindow(_bbsSendButton))
        {
            _ = InvalidateRect(_bbsSendButton, 0, true);
        }
    }

    private void DrawBbsThreadBar(nint drawItemPointer)
    {
        var item = Marshal.PtrToStructure<DrawItemStruct>(drawItemPointer);
        var pressed = (item.ItemState & OdsSelected) != 0;
        var hovered = _bbsPopup is { IsVisible: true };
        var fillBrush = pressed || hovered ? _bbsHoverBrush : _bbsPanelBrush;
        var rect = item.ItemRect;
        if (fillBrush != 0)
        {
            _ = FillRect(item.DeviceContext, ref rect, fillBrush);
        }

        if (_bbsSeparatorBrush != 0 && rect.Bottom > rect.Top)
        {
            var topLine = new WindowRectangle { Left = rect.Left, Top = rect.Top, Right = rect.Right, Bottom = rect.Top + 1 };
            var bottomLine = new WindowRectangle { Left = rect.Left, Top = rect.Bottom - 1, Right = rect.Right, Bottom = rect.Bottom };
            _ = FillRect(item.DeviceContext, ref topLine, _bbsSeparatorBrush);
            _ = FillRect(item.DeviceContext, ref bottomLine, _bbsSeparatorBrush);
        }

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(item.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(item.DeviceContext, BkModeTransparent);
            _ = SetTextColor(item.DeviceContext, hovered ? _bbsPalette.BarAccent : _bbsPalette.BarText);
            var text = HasBbs ? FormatThreadBarDisplayText(_options.BbsSession!.Snapshot) : string.Empty;
            var textRect = new WindowRectangle
            {
                Left = rect.Left + 8,
                Top = rect.Top,
                Right = rect.Right - 8,
                Bottom = rect.Bottom,
            };
            _ = DrawTextW(item.DeviceContext, text, text.Length, ref textRect, DrawTextSingleLineCenterEllipsis);
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(item.DeviceContext, previousFont);
            }
        }
    }

    private void DrawBbsSendButton(nint drawItemPointer)
    {
        var item = Marshal.PtrToStructure<DrawItemStruct>(drawItemPointer);
        var pressed = (item.ItemState & OdsSelected) != 0;
        var focused = (item.ItemState & OdsFocus) != 0;
        var fillBrush = pressed ? _bbsHoverBrush : _bbsPosting ? _bbsSelectedBrush : _bbsInputBrush;
        var borderBrush = pressed || focused || _bbsPosting ? _bbsAccentBrush : _bbsBorderBrush;

        var rect = item.ItemRect;
        if (fillBrush != 0)
        {
            _ = FillRect(item.DeviceContext, ref rect, fillBrush);
        }

        if (borderBrush != 0)
        {
            _ = FrameRect(item.DeviceContext, ref rect, borderBrush);
        }

        var font = GetStockObject(StockDefaultGuiFont);
        var previousFont = font != 0 ? SelectObject(item.DeviceContext, font) : 0;
        try
        {
            _ = SetBkMode(item.DeviceContext, BkModeTransparent);
            _ = SetTextColor(item.DeviceContext, _bbsPosting ? _bbsPalette.BarSecondaryText : _bbsPalette.BarText);
            var text = _bbsPosting ? "…" : "▶";
            _ = DrawTextW(item.DeviceContext, text, text.Length, ref rect, DrawTextSingleLineCenter);
        }
        finally
        {
            if (previousFont != 0)
            {
                _ = SelectObject(item.DeviceContext, previousFont);
            }
        }
    }

    private void ShowBbsPopup()
    {
        if (!HasBbs || IsBbsSidePanelActive || _bbsPopup is null || _bbsThreadBar == 0 || _videoWindow == 0)
        {
            return;
        }

        if (!GetWindowRect(_bbsThreadBar, out var barRect) || !GetWindowRect(_videoWindow, out var videoRect))
        {
            return;
        }

        var wasVisible = _bbsPopup.IsVisible;
        var videoHeight = Math.Max(180, videoRect.Bottom - videoRect.Top);
        _bbsPopup.ShowAbove(barRect.Left, barRect.Top, Math.Max(320, barRect.Right - barRect.Left), videoHeight);
        if (!_bbsHoverTimerActive && _window != 0)
        {
            _ = SetTimer(_window, BbsHoverTimerId, 120, 0);
            _bbsHoverTimerActive = true;
        }

        if (!wasVisible)
        {
            _ = InvalidateRect(_bbsThreadBar, 0, false);
        }
    }

    private void HideBbsPopup()
    {
        if (_bbsHoverTimerActive && _window != 0 && IsWindow(_window))
        {
            _ = KillTimer(_window, BbsHoverTimerId);
            _bbsHoverTimerActive = false;
        }

        if (_bbsPopup is { IsVisible: true })
        {
            _bbsPopup.Hide();
            if (_bbsThreadBar != 0 && IsWindow(_bbsThreadBar))
            {
                _ = InvalidateRect(_bbsThreadBar, 0, false);
            }
        }
    }

    private void CheckBbsPopupHover()
    {
        if (!GetCursorPos(out var point))
        {
            HideBbsPopup();
            return;
        }

        var overThreadBar = _bbsThreadBar != 0 && IsScreenPointInWindow(_bbsThreadBar, point.X, point.Y);
        var overPopup = _bbsPopup is not null && _bbsPopup.ContainsScreenPoint(point.X, point.Y);
        if (!overThreadBar && !overPopup)
        {
            HideBbsPopup();
        }
    }

    private bool TryHandleBbsMouseWheel(short wheelDelta, out bool passToControl)
    {
        passToControl = false;
        if (!HasBbs || !GetCursorPos(out var point))
        {
            return false;
        }

        if (_bbsInputEdit != 0 && IsScreenPointInWindow(_bbsInputEdit, point.X, point.Y))
        {
            passToControl = true;
            return true;
        }

        if (IsBbsSidePanelActive && _bbsSidePanel is { IsVisible: true })
        {
            var overSidePanel = _bbsSidePanel.ContainsScreenPoint(point.X, point.Y);
            var overThreadBarInSide = _bbsThreadBar != 0 && IsScreenPointInWindow(_bbsThreadBar, point.X, point.Y);
            if (overSidePanel || overThreadBarInSide)
            {
                _bbsSidePanel.ScrollByWheelDelta(wheelDelta);
                return true;
            }

            return false;
        }

        var overPopup = _bbsPopup is { IsVisible: true } && _bbsPopup.ContainsScreenPoint(point.X, point.Y);
        var overThreadBar = _bbsThreadBar != 0 && IsScreenPointInWindow(_bbsThreadBar, point.X, point.Y);
        if (overPopup || overThreadBar)
        {
            if (_bbsPopup is not { IsVisible: true })
            {
                ShowBbsPopup();
            }

            _bbsPopup?.ScrollByWheelDelta(wheelDelta);
            return true;
        }

        return false;
    }

    private void HandleBbsActionButtonClick()
    {
        var text = ReadBbsInputText();
        if (!string.IsNullOrWhiteSpace(text))
        {
            SubmitBbsPost();
            return;
        }

        if (_options.BbsSession is { } bbs)
        {
            BackgroundTaskRunner.Run(() => bbs.RefreshAsync(), "LibMpvPlaybackWindowHost.RefreshBbs");
        }
    }

    private void SubmitBbsPost()
    {
        if (!HasBbs || _bbsPosting)
        {
            return;
        }

        var text = ReadBbsInputText();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _bbsPosting = true;
        Volatile.Write(ref _bbsPostError, null);
        _lastBbsThreadBarText = null;
        if (_bbsSendButton != 0)
        {
            _ = EnableWindow(_bbsSendButton, false);
            _ = InvalidateRect(_bbsSendButton, 0, true);
        }

        if (_bbsThreadBar != 0)
        {
            _ = InvalidateRect(_bbsThreadBar, 0, false);
        }

        var bbs = _options.BbsSession!;
        var mail = _bbsUseSage ? "sage" : string.Empty;
        BackgroundTaskRunner.Run(async () =>
        {
            var succeeded = false;
            try
            {
                var result = await bbs.PostAsync(string.Empty, mail, text).ConfigureAwait(false);
                succeeded = result.Succeeded;
                if (!succeeded)
                {
                    Volatile.Write(ref _bbsPostError, result.ErrorMessage ?? "書き込みに失敗しました");
                }
            }
            catch (Exception exception)
            {
                FileNovaLogger.Default.Log(LogLevel.Warning, "BBS post failed with an unexpected exception.", exception);
                Volatile.Write(ref _bbsPostError, "書き込みに失敗しました");
            }
            finally
            {
                nint window;
                lock (_sync)
                {
                    window = _window;
                }

                if (window != 0 && IsWindow(window))
                {
                    _ = PostMessageW(window, WindowMessageBbsPostCompleted, succeeded ? (nuint)1 : 0, 0);
                }
            }
        }, "LibMpvPlaybackWindowHost.SubmitBbsPost");
    }

    private void CompleteBbsPostOnUiThread(bool succeeded)
    {
        _bbsPosting = false;
        _lastBbsThreadBarText = null;
        if (succeeded)
        {
            Volatile.Write(ref _bbsPostError, null);
            if (_bbsInputEdit != 0)
            {
                _ = SetWindowTextW(_bbsInputEdit, string.Empty);
            }
        }

        if (_bbsSendButton != 0)
        {
            _ = EnableWindow(_bbsSendButton, true);
            _ = InvalidateRect(_bbsSendButton, 0, true);
        }

        if (_bbsThreadBar != 0)
        {
            _ = InvalidateRect(_bbsThreadBar, 0, false);
        }
    }

    private void InsertBbsQuote(int postNumber)
    {
        if (!HasBbs || _bbsInputEdit == 0 || postNumber <= 0)
        {
            return;
        }

        var next = BbsPostTextAnalyzer.FormatQuoteInsertion(ReadBbsInputText(), postNumber);
        _ = SetWindowTextW(_bbsInputEdit, next);
        _ = SetFocus(_bbsInputEdit);
        _ = SendMessageW(_bbsInputEdit, EditSetSelMessage, (nuint)next.Length, next.Length);
    }

    private void OpenExternalBbsUrl(string rawUrl)
    {
        var safeUrl = NormalizeExternalWebUrl(rawUrl);
        if (safeUrl is null)
        {
            return;
        }

        try
        {
            _ = Process.Start(new ProcessStartInfo(safeUrl) { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void ApplyBbsNgMutation(
        Func<LibMpvPlaybackWindowState, LibMpvPlaybackWindowState> mutator,
        string osdMessage)
    {
        UpdateSavedWindowState(mutator);
        SyncBbsControls();
        OsdMessageRequested?.Invoke(osdMessage, 2000);
    }

    internal static WindowPoint ComputeBbsThreadMenuAnchor(WindowRectangle barRect, bool sidePanelActive) =>
        new()
        {
            X = barRect.Left + ((barRect.Right - barRect.Left) / 2),
            Y = sidePanelActive ? barRect.Bottom : barRect.Top,
        };

    internal static uint BuildBbsThreadMenuTrackFlags(bool alignBottom, bool alignCenter) =>
        TrackPopupReturnCmd |
        (alignBottom ? TrackPopupBottomAlign : 0u) |
        (alignCenter ? TrackPopupCenterAlign : 0u);

    private void ShowBbsThreadMenu(nint window)
    {
        if (!HasBbs || _bbsThreadBar == 0)
        {
            return;
        }

        var sidePanelActive = IsBbsSidePanelActive;
        var anchor = GetWindowRect(_bbsThreadBar, out var barRect)
            ? ComputeBbsThreadMenuAnchor(barRect, sidePanelActive)
            : new WindowPoint { X = 0, Y = 0 };
        ShowBbsThreadMenuAt(window, anchor, alignBottom: !sidePanelActive, alignCenter: true);
    }

    private void ShowBbsThreadMenuAtCursor(nint window, BbsPost? targetPost = null)
    {
        if (!HasBbs || !GetCursorPos(out var cursor))
        {
            return;
        }

        ShowBbsThreadMenuAt(window, cursor, alignBottom: false, alignCenter: false, targetPost);
    }

    private void ShowBbsThreadMenuAt(
        nint window,
        WindowPoint anchor,
        bool alignBottom,
        bool alignCenter = false,
        BbsPost? targetPost = null)
    {
        if (!HasBbs)
        {
            return;
        }

        HideBbsPopup();
        var bbs = _options.BbsSession!;
        var snapshot = bbs.Snapshot;
        var menu = CreatePopupMenu();
        if (menu == 0)
        {
            return;
        }

        try
        {
            var postAnchors = targetPost is not null
                ? BbsPostTextAnalyzer.ExtractAnchorNumbers(targetPost.Body)
                : [];
            var postUrls = targetPost is not null
                ? BbsPostTextAnalyzer.ExtractWebUrls(targetPost.Body, maxCount: 6)
                : [];
            var ngSuggestion = targetPost is not null
                ? BbsPostTextAnalyzer.ExtractNgWordSuggestion(targetPost.Body)
                : null;
            var hasValidTargetId = targetPost is not null &&
                !string.IsNullOrWhiteSpace(targetPost.Id) &&
                !string.Equals(targetPost.Id, "???", StringComparison.Ordinal);

            if (targetPost is not null)
            {
                _ = AppendMenuW(menu, MenuFlagString, MenuCmdQuotePost, $">>{targetPost.Number} を引用して返信");
                if (postAnchors.Count > 0)
                {
                    var anchorLabel = string.Join(", ", postAnchors.Take(3).Select(static n => $">>{n}"));
                    _ = AppendMenuW(menu, MenuFlagString, MenuCmdPreviewAnchors, $"アンカー参照を表示 ({anchorLabel})");
                }

                for (var i = 0; i < postUrls.Count; i++)
                {
                    var url = postUrls[i];
                    var displayUrl = url.Length > 48 ? string.Concat(url.AsSpan(0, 45), "...") : url;
                    _ = AppendMenuW(
                        menu,
                        MenuFlagString,
                        MenuCmdOpenPostUrlBase + (uint)i,
                        $"URL を開く: {displayUrl.Replace("&", "&&", StringComparison.Ordinal)}");
                }

                if (hasValidTargetId)
                {
                    _ = AppendMenuW(
                        menu,
                        MenuFlagString,
                        MenuCmdAddNgId,
                        $"ID:{targetPost.Id.Replace("&", "&&", StringComparison.Ordinal)} を NG に追加");
                }

                if (!string.IsNullOrWhiteSpace(ngSuggestion))
                {
                    _ = AppendMenuW(
                        menu,
                        MenuFlagString,
                        MenuCmdAddNgWordFromPost,
                        $"「{ngSuggestion.Replace("&", "&&", StringComparison.Ordinal)}」を NG ワードに追加");
                }

                _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
            }

            if (snapshot.NextThreadCandidate is { } nextThread)
            {
                var nextLabel = $"★ 次スレ候補へ移動: {nextThread.Title} ({nextThread.PostCount})"
                    .Replace("&", "&&", StringComparison.Ordinal);
                _ = AppendMenuW(menu, MenuFlagString, MenuCmdSelectNextThread, nextLabel);
                _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
            }

            var threads = snapshot.Threads.Take(20).ToArray();
            for (var i = 0; i < threads.Length; i++)
            {
                var thread = threads[i];
                var flags = MenuFlagString;
                if (string.Equals(thread.Key, snapshot.ThreadKey, StringComparison.Ordinal))
                {
                    flags |= MenuFlagChecked;
                }

                var label = $"{thread.Title} ({thread.PostCount})".Replace("&", "&&", StringComparison.Ordinal);
                _ = AppendMenuW(menu, flags, MenuCmdThreadBase + (uint)i, label);
            }

            if (threads.Length > 0)
            {
                _ = AppendMenuW(menu, MenuFlagSeparator, 0, string.Empty);
            }

            _ = AppendMenuW(menu, MenuFlagString, MenuCmdRefresh, "掲示板を更新");
            _ = AppendMenuW(menu, MenuFlagString, MenuCmdRefreshThreads, "スレッド一覧・次スレを再検索");
            _ = AppendMenuW(menu, MenuFlagString | (_bbsUseSage ? MenuFlagChecked : 0), MenuCmdToggleSage, "sage で書き込む");
            _ = AppendMenuW(menu, MenuFlagString | (BbsCommentOverlayEnabled ? MenuFlagChecked : 0), MenuCmdToggleBbsCommentOverlay, "新着コメントを映像上に表示");
            _ = AppendMenuW(menu, MenuFlagString | (BbsSidePanelEnabled ? MenuFlagChecked : 0), MenuCmdToggleBbsSidePanel, "掲示板を横に常に表示 (C)");

            var currentState = WindowState;
            var ngWords = (currentState.BbsNgWords ?? []).Take(64).ToArray();
            var ngIds = (currentState.BbsNgIds ?? []).Take(64).ToArray();
            var inputNgCandidate = BbsNgFilter.NormalizeEntry(ReadBbsInputText());
            var ngSubMenu = CreatePopupMenu();
            if (ngSubMenu != 0)
            {
                if (inputNgCandidate is not null)
                {
                    var shortInput = inputNgCandidate.Length > 24
                        ? string.Concat(inputNgCandidate.AsSpan(0, 21), "...")
                        : inputNgCandidate;
                    _ = AppendMenuW(
                        ngSubMenu,
                        MenuFlagString,
                        MenuCmdAddNgWordFromInput,
                        $"入力欄「{shortInput.Replace("&", "&&", StringComparison.Ordinal)}」を NG ワードに追加");
                    if (ngWords.Length > 0 || ngIds.Length > 0)
                    {
                        _ = AppendMenuW(ngSubMenu, MenuFlagSeparator, 0, string.Empty);
                    }
                }

                for (var i = 0; i < ngWords.Length; i++)
                {
                    _ = AppendMenuW(
                        ngSubMenu,
                        MenuFlagString,
                        MenuCmdRemoveNgWordBase + (uint)i,
                        $"解除 (ワード): {ngWords[i].Replace("&", "&&", StringComparison.Ordinal)}");
                }

                for (var i = 0; i < ngIds.Length; i++)
                {
                    _ = AppendMenuW(
                        ngSubMenu,
                        MenuFlagString,
                        MenuCmdRemoveNgIdBase + (uint)i,
                        $"解除 (ID): {ngIds[i].Replace("&", "&&", StringComparison.Ordinal)}");
                }

                if (ngWords.Length > 0 || ngIds.Length > 0)
                {
                    _ = AppendMenuW(ngSubMenu, MenuFlagSeparator, 0, string.Empty);
                    _ = AppendMenuW(ngSubMenu, MenuFlagString, MenuCmdClearAllNg, "すべての NG を解除");
                }
                else if (inputNgCandidate is null)
                {
                    _ = AppendMenuW(ngSubMenu, MenuFlagString | MenuFlagGrayed, 0, "(登録なし)");
                }

                var ngMenuLabel = ngWords.Length + ngIds.Length > 0
                    ? $"NG フィルタ管理 ({ngWords.Length + ngIds.Length})"
                    : "NG フィルタ管理";
                if (!AppendMenuW(menu, MenuFlagString | MenuFlagPopup, (nuint)ngSubMenu, ngMenuLabel))
                {
                    _ = DestroyMenu(ngSubMenu);
                }
            }

            _ = AppendMenuW(menu, MenuFlagString, MenuCmdOpenBrowser, "ブラウザで開く");

            var trackFlags = BuildBbsThreadMenuTrackFlags(alignBottom, alignCenter);
            _ = SetForegroundWindow(window);
            var selected = TrackPopupMenuEx(menu, trackFlags, anchor.X, anchor.Y, window, 0);
            if (selected == MenuCmdRefresh)
            {
                BackgroundTaskRunner.Run(() => bbs.RefreshAsync(), "LibMpvPlaybackWindowHost.RefreshBbsMenu");
            }
            else if (selected == MenuCmdRefreshThreads)
            {
                BackgroundTaskRunner.Run(() => bbs.RefreshThreadsAsync(), "LibMpvPlaybackWindowHost.RefreshBbsThreads");
            }
            else if (selected == MenuCmdSelectNextThread && snapshot.NextThreadCandidate is { } nextCandidate)
            {
                var nextKey = nextCandidate.Key;
                _notifiedNextThreadKey = null;
                BackgroundTaskRunner.Run(() => bbs.SelectThreadAsync(nextKey), "LibMpvPlaybackWindowHost.SelectNextBbsThread");
            }
            else if (selected == MenuCmdQuotePost && targetPost is not null)
            {
                InsertBbsQuote(targetPost.Number);
            }
            else if (selected == MenuCmdPreviewAnchors && targetPost is not null)
            {
                if (IsBbsSidePanelActive && _bbsSidePanel is not null)
                {
                    _bbsSidePanel.ShowAnchorPreview(targetPost);
                }
                else
                {
                    ShowBbsPopup();
                    _bbsPopup?.ShowAnchorPreview(targetPost);
                }
            }
            else if (selected == MenuCmdAddNgId && hasValidTargetId)
            {
                var targetId = targetPost!.Id;
                ApplyBbsNgMutation(s => s.WithAddedBbsNgId(targetId), $"NG ID を追加: {targetId}");
            }
            else if (selected == MenuCmdAddNgWordFromPost && !string.IsNullOrWhiteSpace(ngSuggestion))
            {
                ApplyBbsNgMutation(s => s.WithAddedBbsNgWord(ngSuggestion), $"NG ワードを追加: {ngSuggestion}");
            }
            else if (selected == MenuCmdAddNgWordFromInput && inputNgCandidate is not null)
            {
                if (_bbsInputEdit != 0)
                {
                    _ = SetWindowTextW(_bbsInputEdit, string.Empty);
                }

                ApplyBbsNgMutation(s => s.WithAddedBbsNgWord(inputNgCandidate), $"NG ワードを追加: {inputNgCandidate}");
            }
            else if (selected == MenuCmdClearAllNg)
            {
                ApplyBbsNgMutation(static s => s.WithoutAllBbsNgRules(), "すべての NG 設定を解除しました");
            }
            else if (selected >= MenuCmdOpenPostUrlBase &&
                     selected < MenuCmdOpenPostUrlBase + (uint)postUrls.Count)
            {
                var urlIndex = (int)(selected - MenuCmdOpenPostUrlBase);
                OpenExternalBbsUrl(postUrls[urlIndex]);
            }
            else if (selected >= MenuCmdRemoveNgWordBase &&
                     selected < MenuCmdRemoveNgWordBase + (uint)ngWords.Length)
            {
                var word = ngWords[(int)(selected - MenuCmdRemoveNgWordBase)];
                ApplyBbsNgMutation(s => s.WithoutBbsNgWord(word), $"NG ワードを解除: {word}");
            }
            else if (selected >= MenuCmdRemoveNgIdBase &&
                     selected < MenuCmdRemoveNgIdBase + (uint)ngIds.Length)
            {
                var id = ngIds[(int)(selected - MenuCmdRemoveNgIdBase)];
                ApplyBbsNgMutation(s => s.WithoutBbsNgId(id), $"NG ID を解除: {id}");
            }
            else if (selected == MenuCmdToggleSage)
            {
                _bbsUseSage = !_bbsUseSage;
                UpdateSavedWindowState(s => s with { BbsUseSage = _bbsUseSage });
            }
            else if (selected == MenuCmdToggleBbsCommentOverlay)
            {
                ToggleBbsCommentOverlay();
            }
            else if (selected == MenuCmdToggleBbsSidePanel)
            {
                ToggleBbsSidePanel(window);
            }
            else if (selected == MenuCmdOpenBrowser)
            {
                OpenExternalBbsUrl(snapshot.Target.ThreadUrl ?? snapshot.Target.BoardUrl);
            }
            else if (selected >= MenuCmdThreadBase &&
                     selected < MenuCmdThreadBase + (uint)threads.Length)
            {
                var threadIndex = (int)(selected - MenuCmdThreadBase);
                var key = threads[threadIndex].Key;
                _notifiedNextThreadKey = null;
                BackgroundTaskRunner.Run(() => bbs.SelectThreadAsync(key), "LibMpvPlaybackWindowHost.SelectBbsThread");
            }
        }
        finally
        {
            _ = DestroyMenu(menu);
        }
    }

    private string ReadBbsInputText()
    {
        if (_bbsInputEdit == 0)
        {
            return string.Empty;
        }

        var length = GetWindowTextLengthW(_bbsInputEdit);
        if (length <= 0)
        {
            return string.Empty;
        }

        var buffer = new char[length + 1];
        var copied = GetWindowTextW(_bbsInputEdit, buffer, buffer.Length);
        return copied > 0 ? new string(buffer, 0, copied) : string.Empty;
    }

    private static bool IsScreenPointInWindow(nint hwnd, int screenX, int screenY) =>
        GetWindowRect(hwnd, out var rect) &&
        screenX >= rect.Left && screenX <= rect.Right &&
        screenY >= rect.Top && screenY <= rect.Bottom;

    private bool IsCursorOnBbsSplitter(nint window)
    {
        if (!IsBbsSidePanelActive || _videoWindow == 0 || !GetCursorPos(out var point) ||
            !GetWindowRect(_videoWindow, out var videoRect) || !GetClientRect(window, out var client))
        {
            return false;
        }

        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        var splitterScreenLeft = videoRect.Right;
        var splitterScreenRight = splitterScreenLeft + BbsSidePanelSplitterWidth;
        var splitterScreenTop = videoRect.Top;
        var splitterScreenBottom = videoRect.Top + layout.StatusBarTop;

        return point.X >= splitterScreenLeft - 2 &&
               point.X <= splitterScreenRight + 2 &&
               point.Y >= splitterScreenTop &&
               point.Y < splitterScreenBottom;
    }

    private bool TryHandleBbsSplitterLeftButtonDown(nint window, nint lParam)
    {
        if (!IsBbsSidePanelActive || !GetClientRect(window, out var client))
        {
            return false;
        }

        var x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
        var y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
        var layout = GetCurrentLayout(client.Right - client.Left, client.Bottom - client.Top);
        if (layout.SplitterRect.Right <= layout.SplitterRect.Left)
        {
            return false;
        }

        if (x < layout.SplitterRect.Left - 2 ||
            x > layout.SplitterRect.Right + 2 ||
            y < layout.SplitterRect.Top ||
            y >= layout.SplitterRect.Bottom)
        {
            return false;
        }

        _bbsSplitterDragging = true;
        _ = SetCapture(window);
        _ = InvalidateRect(window, 0, false);
        return true;
    }

    private void ToggleBbsCommentOverlay()
    {
        var next = !Volatile.Read(ref _bbsCommentOverlayEnabled);
        Volatile.Write(ref _bbsCommentOverlayEnabled, next);
        UpdateSavedWindowState(s => s with { BbsCommentOverlayEnabled = next });
        OsdMessageRequested?.Invoke(next ? "コメント表示: ON" : "コメント表示: OFF", 1500);
    }

    private void ToggleBbsSidePanel(nint window)
    {
        if (!HasBbs)
        {
            return;
        }

        HideBbsPopup();

        var currentVideoWidth = WindowState.VideoWidth;
        var currentVideoHeight = WindowState.VideoHeight;
        var currentClientWidth = 0;
        var currentClientHeight = 0;
        if (window != 0 && IsWindow(window) && GetClientRect(window, out var currentClient))
        {
            currentClientWidth = currentClient.Right - currentClient.Left;
            currentClientHeight = currentClient.Bottom - currentClient.Top;
            var currentLayout = GetCurrentLayout(currentClientWidth, currentClientHeight);
            var layoutVideoW = currentLayout.VideoRect.Right - currentLayout.VideoRect.Left;
            var layoutVideoH = currentLayout.VideoRect.Bottom - currentLayout.VideoRect.Top;
            if (layoutVideoW >= LibMpvPlaybackWindowState.MinVideoWidth)
            {
                currentVideoWidth = layoutVideoW;
            }

            if (layoutVideoH >= LibMpvPlaybackWindowState.MinVideoHeight)
            {
                currentVideoHeight = layoutVideoH;
            }
        }

        var next = !Volatile.Read(ref _bbsSidePanelEnabled);
        Volatile.Write(ref _bbsSidePanelEnabled, next);
        UpdateSavedWindowState(s => s with { BbsSidePanelEnabled = next });

        if (window != 0 && IsWindow(window))
        {
            if (!_fullscreen && !_miniPlayer && !_borderlessMaximized && !IsZoomed(window) && GetWindowRect(window, out var currentOuter))
            {
                var targetClientWidth = Math.Max(LibMpvPlaybackWindowState.MinVideoWidth, currentVideoWidth) + EffectiveSidePanelTotalWidth;
                var targetClientHeight = Math.Max(LibMpvPlaybackWindowState.MinVideoHeight, currentVideoHeight) + BottomBarsHeight;
                var monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
                var monitorInfo = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
                if (monitor != 0 && GetMonitorInfoW(monitor, ref monitorInfo))
                {
                    var nextOuter = ComputeToggledSidePanelOuterRect(
                        currentOuter,
                        currentClientWidth,
                        currentClientHeight,
                        targetClientWidth,
                        targetClientHeight,
                        monitorInfo.Work);
                    _ = SetWindowPos(
                        window,
                        0,
                        nextOuter.Left,
                        nextOuter.Top,
                        nextOuter.Right - nextOuter.Left,
                        nextOuter.Bottom - nextOuter.Top,
                        SwpNoZOrder | SwpNoActivate);
                }
            }

            if (GetClientRect(window, out var newClient))
            {
                LayoutControls(newClient.Right - newClient.Left, newClient.Bottom - newClient.Top);
            }

            _ = UpdateWindow(window);
        }

        OsdMessageRequested?.Invoke(next ? "掲示板を横に常に表示: ON" : "掲示板を横に常に表示: OFF", 1500);
    }
}
