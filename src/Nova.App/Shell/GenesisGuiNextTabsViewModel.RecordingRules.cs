namespace PeerCast.Nova.App;

internal sealed partial class GenesisGuiNextTabsViewModel
{
    public GenesisRecordingRuleEditor RuleEditor { get; }
    public GenesisRecordingRuleMutationController RuleMutations { get; }
    public bool RecordingRuleMutationAvailable => RuleMutations.IsAvailable;

    public bool CanQuickMutateRecordingRule(Guid? id) => CanCreateRecordingRule &&
        id is { } selected && RecordingRulesSnapshot!.Rules!.Rules.Any(rule => rule.Id == selected);

    public bool CanMoveRecordingRule(Guid? id, GenesisRecordingRuleQuickAction action) =>
        CanQuickMutateRecordingRule(id) &&
        GenesisRecordingRuleMutationController.GetMoveTarget(RecordingRulesSnapshot!.Rules!, id!.Value, action) is not null;

    public string RecordingRuleToggleLabel(Guid? id) =>
        RecordingRulesSnapshot?.Rules?.Rules.FirstOrDefault(rule => rule.Id == id)?.IsEnabled == true
            ? "無効化" : "有効化";

    public async Task<GenesisRecordingRuleEditorResult> QuickMutateRecordingRuleAsync(Guid? id,
        GenesisRecordingRuleQuickAction action,
        Func<GenesisRecordingRuleConfirmation, CancellationToken, ValueTask<bool>> confirm)
    {
        if (!CanQuickMutateRecordingRule(id) ||
            (action is GenesisRecordingRuleQuickAction.MoveUp or GenesisRecordingRuleQuickAction.MoveDown &&
                !CanMoveRecordingRule(id, action))) return new(null, "現在は操作できません。");
        GenesisRecordingRuleRepositorySnapshot snapshot;
        lock (_recordingRulesLifecycleGate)
        {
            if (_disposed || _isRecordingRulesLoading || _recordingRulesSnapshot is null)
                return new(null, "現在は操作できません。");
            snapshot = RecordingRulesSnapshot!;
        }
        var result = await RuleMutations.ExecuteAsync(snapshot, id!.Value, action, confirm).ConfigureAwait(false);
        lock (_recordingRulesLifecycleGate)
        {
            if (_disposed) return result;
            _recordingRuleMutationMessage = result.Message;
        }
        OnPropertyChanged(nameof(RecordingRulesStatusText));
        return result;
    }

    private void OnRuleMutationAvailabilityChanged()
    {
        lock (_recordingRulesLifecycleGate) { if (_disposed) return; }
        OnPropertyChanged(nameof(RecordingRuleMutationAvailable));
    }

    public bool CanCreateRecordingRule => CanReloadRecordingRules && RuleMutations.IsAvailable &&
        SelectedTab == GenesisGuiNextTab.Recording &&
        RecordingPageMode == GenesisGuiNextRecordingPageMode.Rules &&
        !IsRecordingRulesLoading && RecordingRulesSnapshot is
        { IsAvailable: true, Rules: not null, Revision: not null };

    public bool CanEditRecordingRule(Guid? id) => CanCreateRecordingRule &&
        id is { } selected && RecordingRulesSnapshot!.Rules!.Rules.Any(
            rule => rule.Id == selected && GenesisRecordingRuleEditor.CanEdit(rule));

    public GenesisRecordingRuleDraft? CreateRecordingRule() => CanCreateRecordingRule
        ? RuleEditor.BeginCreate(RecordingRulesSnapshot) : null;

    public GenesisRecordingRuleDraft? EditRecordingRule(Guid? id) =>
        CanEditRecordingRule(id) ? RuleEditor.BeginEdit(RecordingRulesSnapshot, id!.Value) : null;

    private void PublishRecordingRulesSnapshot(GenesisRecordingRuleRepositorySnapshot snapshot, Guid? selectedId)
    {
        lock (_recordingRulesLifecycleGate)
        {
            if (_disposed) return;
            _recordingRulesLoadCancellation?.Cancel();
            ++_recordingRulesLoadRevision;
            _recordingRulesSnapshot = snapshot;
            _recordingRuleMutationMessage = string.Empty;
            _recordingRuleRows = snapshot.IsAvailable && snapshot.Rules is { } rules
                ? GenesisGuiNextRecordingRuleProjection.CreateRows(rules)
                : Array.AsReadOnly(Array.Empty<GenesisGuiNextRecordingRuleRow>());
            _isRecordingRulesLoading = false;
            RecordingRuleSelectionAfterSave = selectedId;
        }
        OnPropertyChanged(nameof(RecordingRuleRows));
        OnPropertyChanged(nameof(RecordingRulesSnapshot));
        OnPropertyChanged(nameof(RecordingRulesStatus));
        OnPropertyChanged(nameof(RecordingRulesRevision));
        OnPropertyChanged(nameof(RecordingRulesFailureKind));
        OnPropertyChanged(nameof(IsRecordingRulesLoading));
        OnPropertyChanged(nameof(RecordingRulesStatusText));
    }

    internal void PublishRestoredRecordingRulesSnapshot(GenesisRecordingRuleRepositorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        PublishRecordingRulesSnapshot(snapshot, selectedId: null);
    }

    // Consumed once by the existing native RuleId selection restoration boundary.
    public Guid? RecordingRuleSelectionAfterSave { get; private set; }
    public void ClearRecordingRuleSelectionAfterSave() => RecordingRuleSelectionAfterSave = null;

    public GenesisGuiNextRecordingPageMode RecordingPageMode
    {
        get => _recordingPageMode;
        private set
        {
            if (_recordingPageMode == value)
            {
                return;
            }

            _recordingPageMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanRefreshRecordingLibrary));
            RecordingHistoryPageChanged();
        }
    }

    public IReadOnlyList<GenesisGuiNextRecordingRuleRow> RecordingRuleRows =>
        _recordingRuleRows;

    public GenesisRecordingRuleRepositorySnapshot? RecordingRulesSnapshot =>
        _recordingRulesSnapshot;

    public bool IsRecordingRulesLoading => _isRecordingRulesLoading;

    public bool CanReloadRecordingRules
    {
        get
        {
            lock (_recordingRulesLifecycleGate)
            {
                return !_disposed;
            }
        }
    }

    public GenesisRecordingRuleSnapshotStatus? RecordingRulesStatus =>
        _recordingRulesSnapshot?.Status;

    public GenesisRecordingRuleRevision? RecordingRulesRevision =>
        _recordingRulesSnapshot?.Revision;

    public GenesisRecordingRuleRepositoryFailureKind? RecordingRulesFailureKind =>
        _recordingRulesSnapshot?.FailureKind;

    public string RecordingRulesStatusText => _isRecordingRulesLoading
        ? "録画ルールを読み込み中…"
        : _recordingRuleMutationMessage.Length != 0 ? _recordingRuleMutationMessage
        : _recordingRulesSnapshot is { } snapshot
            ? GenesisGuiNextRecordingRuleProjection.StatusText(
                snapshot.Status,
                snapshot.FailureKind,
                _recordingRuleRows.Count)
            : "録画ルールを確認できません";

    public async Task SelectRecordingPageModeAsync(
        GenesisGuiNextRecordingPageMode mode)
    {
        lock (_recordingRulesLifecycleGate) { if (_disposed) return; }
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var modeChanged = RecordingPageMode != mode; RecordingPageMode = mode;
        if (mode == GenesisGuiNextRecordingPageMode.History)
            await (modeChanged ? _recordingHistoryDrained.Task : RefreshRecordingHistoryAsync()).ConfigureAwait(false);
        if (mode == GenesisGuiNextRecordingPageMode.Library &&
            RecordingLibrarySnapshot.State == GenesisRecordingLibraryObservationState.NotObservedYet)
        {
            await RefreshRecordingLibraryAsync().ConfigureAwait(false);
        }
        if (mode == GenesisGuiNextRecordingPageMode.Rules &&
            SelectedTab == GenesisGuiNextTab.Recording)
        {
            await ReloadRecordingRulesAsync().ConfigureAwait(false);
        }
    }

    public Task ReloadRecordingRulesAsync()
    {
        CancellationTokenSource cancellation;
        long loadRevision;
        lock (_recordingRulesLifecycleGate)
        {
            if (_disposed)
            {
                return Task.CompletedTask;
            }

            _recordingRulesLoadCancellation?.Cancel();
            cancellation = new CancellationTokenSource();
            _recordingRulesLoadCancellation = cancellation;
            loadRevision = ++_recordingRulesLoadRevision;
            if (_activeRecordingRulesLoads == 0)
            {
                _recordingRulesLoadsDrained = new(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _activeRecordingRulesLoads++;
        }

        _recordingRuleMutationMessage = string.Empty;
        _isRecordingRulesLoading = true;
        _recordingRulesSnapshot = null;
        _recordingRuleRows = Array.AsReadOnly(
            Array.Empty<GenesisGuiNextRecordingRuleRow>());
        OnPropertyChanged(nameof(IsRecordingRulesLoading));
        OnPropertyChanged(nameof(RecordingRulesSnapshot));
        OnPropertyChanged(nameof(RecordingRulesStatus));
        OnPropertyChanged(nameof(RecordingRulesRevision));
        OnPropertyChanged(nameof(RecordingRulesFailureKind));
        OnPropertyChanged(nameof(RecordingRuleRows));
        OnPropertyChanged(nameof(RecordingRulesStatusText));
        return LoadRecordingRulesCoreAsync(loadRevision, cancellation);
    }

    private async Task LoadRecordingRulesCoreAsync(
        long loadRevision,
        CancellationTokenSource cancellation)
    {
        try
        {
            GenesisRecordingRuleRepositorySnapshot snapshot;
            try
            {
                snapshot = await _recordingRuleRepository
                    .GetSnapshotAsync(cancellation.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                snapshot = new(
                    GenesisRecordingRuleSnapshotStatus.Cancelled,
                    Rules: null,
                    Revision: null,
                    GenesisRecordingRuleRepositoryFailureKind.Cancelled);
            }
            catch
            {
                snapshot = new(
                    GenesisRecordingRuleSnapshotStatus.Unavailable,
                    Rules: null,
                    Revision: null,
                    GenesisRecordingRuleRepositoryFailureKind.Io);
            }

            lock (_recordingRulesLifecycleGate)
            {
                if (_disposed || loadRevision != _recordingRulesLoadRevision)
                {
                    return;
                }

                _recordingRulesSnapshot = snapshot;
                _recordingRuleRows = snapshot.IsAvailable && snapshot.Rules is { } rules
                    ? GenesisGuiNextRecordingRuleProjection.CreateRows(rules)
                    : Array.AsReadOnly(
                        Array.Empty<GenesisGuiNextRecordingRuleRow>());
                _isRecordingRulesLoading = false;
            }

            OnPropertyChanged(nameof(IsRecordingRulesLoading));
            OnPropertyChanged(nameof(RecordingRulesSnapshot));
            OnPropertyChanged(nameof(RecordingRulesStatus));
            OnPropertyChanged(nameof(RecordingRulesRevision));
            OnPropertyChanged(nameof(RecordingRulesFailureKind));
            OnPropertyChanged(nameof(RecordingRuleRows));
            OnPropertyChanged(nameof(RecordingRulesStatusText));
        }
        finally
        {
            cancellation.Dispose();
            TaskCompletionSource? drained = null;
            lock (_recordingRulesLifecycleGate)
            {
                if (ReferenceEquals(_recordingRulesLoadCancellation, cancellation))
                {
                    _recordingRulesLoadCancellation = null;
                }

                _activeRecordingRulesLoads--;
                if (_activeRecordingRulesLoads == 0)
                {
                    drained = _recordingRulesLoadsDrained;
                }
            }

            drained?.TrySetResult();
        }
    }
}
