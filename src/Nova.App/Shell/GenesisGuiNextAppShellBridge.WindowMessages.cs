using static PeerCast.Nova.App.Win32NativeMethods;

namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextAppShellBridge
{
    private static nint ProcessWindowMessage(
        nint window,
        uint message,
        nuint wParam,
        nint lParam)
    {
        if (message == WindowMessageNcDestroy)
        {
            if (StatesByContainer.TryRemove(window, out var removedState))
            {
                removedState.Detach();
            }

            return DefWindowProcW(window, message, wParam, lParam);
        }

        if (!StatesByContainer.TryGetValue(window, out var state))
        {
            return DefWindowProcW(window, message, wParam, lParam);
        }

        if (message == NetworkSettingsSaveCompleted)
        {
            state.Settings.CompleteNetworkSave(wParam);
            return 0;
        }
        if (message == NatSettingsSaveCompleted)
        {
            state.Settings.CompleteNatSave(wParam, (long)lParam);
            return 0;
        }
        if (message == LivePublicSettingsApplied)
        {
            state.Settings.CompleteLivePublicApply(wParam);
            return 0;
        }
        if (message == PublishingExternalProbeCompleted)
        {
            state.Publishing.CompleteExternalProbe(wParam);
            return 0;
        }
        if (message == PortReachabilityCheckCompleted)
        {
            state.Settings.CompletePortCheck(wParam);
            state.RefreshTopStatus();
            return 0;
        }
        if (message == WindowMessageCommand)
        {
            state.ProcessCommand(wParam, lParam);
        }
        else if (message == 0x0014 && state.PaintPaneBackground(window, (nint)wParam))
        {
            return 1;
        }
        else if (message == WindowMessageDrawItem &&
            state.DrawNavigationItem(lParam))
        {
            return 1;
        }
        else if (message == WindowMessageNotify &&
            state.HandleListViewCustomDraw(lParam, out var customDrawResult))
        {
            return customDrawResult;
        }
        else if (message == 0x0135) // WM_CTLCOLORBTN: ボタン系子コントロールの既定白・明灰背景を抑止する
        {
            return state.PrepareButtonControl(wParam, window);
        }
        else if (message == WindowMessageControlColorStatic)
        {
            if (state.RelayTree.IsTreeControl(lParam)) return state.RelayTree.PrepareControl(wParam);
            // Win32 read-only EDIT controls send WM_CTLCOLORSTATIC too. Their
            // text and scroll repaints need the same opaque fill as other edits.
            if (state.IsReadOnlyDetailsEdit(window, lParam)) return state.PrepareDarkControl(wParam, window);
            return state.PrepareStaticControl(wParam, window);
        }
        else if (message == WindowMessageControlColorEdit ||
            message == WindowMessageControlColorListBox)
        {
            return state.PrepareDarkControl(wParam, window);
        }
        else if (message == WindowMessageSynchronizeYellowPageFilter)
        {
            state.SynchronizeYellowPageFilter();
            return 0;
        }
        else if (message == WindowMessagePublishingDispatch)
        {
            state.DrainPublishingUi();
            return 0;
        }
        else if (message == WindowMessageSynchronizeSelection)
        {
            state.SynchronizeNativeSelection();
            return 0;
        }
        else if ((message is 0x0005 or 0x02E3) && state.IsDetailsPane(window) && !state.LayoutInProgress) // WM_SIZE / WM_DPICHANGED_AFTERPARENT
        {
            state.ResetDetailsPresentation();
            state.SynchronizeNativeSelection();
        }
        else if (state.IsDetailsPane(window) && message is (0x0200 or 0x02A3))
        {
            state.TrackDetailsPaneTooltip(message, lParam);
        }
        else if (state.IsDetailsPane(window) && message is (0x0201 or 0x0204 or 0x020A))
        {
            state.HideHoverTooltip();
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private static nint ProcessListViewMessage(
        nint window,
        uint message,
        nuint wParam,
        nint lParam,
        nuint subclassIdentifier,
        nuint referenceData)
    {
        _ = subclassIdentifier;
        _ = referenceData;
        // Release the row image list before the native list's WM_DESTROY owns cleanup.
        if (message == 0x0002 && StatesByListView.TryGetValue(window, out var destroyingState))
        {
            destroyingState.HideHoverTooltip();
            destroyingState.DetachVisuals();
        }
        if (message == WindowMessageNotify && StatesByListView.TryGetValue(window, out var headerState) &&
            headerState.DrawListHeader(lParam, out var headerResult)) return headerResult;
        if (message == WindowMessageNcDestroy)
        {
            if (StatesByListView.TryRemove(window, out var removedState))
            {
                removedState.Detach();
            }

            _ = RemoveWindowSubclass(
                window,
                ListViewSubclassProcedureDelegate,
                ListViewSubclassIdentifier);
            return DefSubclassProc(window, message, wParam, lParam);
        }

        var result = DefSubclassProc(window, message, wParam, lParam);
        if (StatesByListView.TryGetValue(window, out var state))
        {
            if (message is (0x0200 or 0x02A3)) state.TrackListHover(message, lParam);
            if (message is (0x0200 or 0x02A3)) state.TrackListCellTooltip(message, lParam);
            else if (message is (0x0201 or 0x0204 or 0x0207 or 0x020A or 0x020E or 0x0114 or 0x0115 or 0x0100 or 0x0008)) state.HideHoverTooltip();
            if (message == WindowMessagePaint)
            {
                state.PaintSelectedRowAccent();
            }

            if (RequiresFavoriteButtonSynchronization(message))
            {
                state.SynchronizeFavoriteButtonPresentation();
            }
        }

        return result;
    }

    internal static void DestroyWindowIfPresent(nint window)
    {
        if (window != 0 && IsWindow(window))
        {
            _ = DestroyWindow(window);
        }
    }

    private static void FillRectangle(
        nint deviceContext,
        Win32Rect rectangle,
        int color)
    {
        var brush = CreateSolidBrush((uint)color);
        if (brush != 0)
        {
            _ = FillRect(deviceContext, ref rectangle, brush);
            _ = DeleteObject(brush);
        }
    }
}
