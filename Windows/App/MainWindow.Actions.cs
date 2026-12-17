using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private async Task<bool> Update(Action action, long? select = null, bool first = false, double? offset = null,
        long[]? reselect = null)
    {
        try
        {
            var snapshot = await worker.Run(() =>
            {
                action();
                return (history.Items, history.Groups, history.Settings.HideExtraGroups);
            });
            if (exiting) return false;
            // Apply navigation changes only after a successful storage commit.
            if (hideExtraGroups != snapshot.HideExtraGroups)
            {
                pending?.Cancel();
                CancelSelection();
                if (!snapshot.HideExtraGroups || !ActiveGroup.ExtraFilter) offset ??= Scroller?.VerticalOffset;
            }
            ApplySnapshot(snapshot.Items, snapshot.Groups, snapshot.HideExtraGroups);
            Refresh(first ? null : select ?? SelectedId, reselect, offset);
            return true;
        }
        catch (Exception error)
        {
            ShowFailure(error);
            return false;
        }
    }

    private void ApplySnapshot(Clip[] currentItems, ClipGroup[] currentGroups, bool? compactGroups = null)
    {
        items = currentItems;
        FileThumbnails.KeepCurrent(currentItems);
        if (lookups.Count > 0) CheckTitles(currentItems);
        if (Page.Content is DetailPage { Editing: false, DisplayedRow: { } displayed } detail &&
            Array.Find(currentItems, c => c.Id == displayed.Clip.Id) is { } current &&
            current != displayed.Clip && detail.Represents(current))
            detail.UpdateInfo(new Row(current, displayed.Terms, localNow()));
        if (Page.Content is SettingsPage settings) settings.ShowUsage(CurrentUsage);
        database?.Update(currentItems, currentGroups);
        inspector?.CheckHistory(currentItems);
        RefreshPreviews();
        bool hide = compactGroups ?? hideExtraGroups;
        if (groups == currentGroups && hide == hideExtraGroups)
        {
            if (clock.IsEnabled && groups.Any(g => g.Rolling)) ScheduleCalendar();
            return;
        }
        if (hide && !hideExtraGroups && ActiveGroup.ExtraFilter)
        {
            allHidden = false;
            filter = Filter.All;
        }
        hideExtraGroups = hide;
        groups = currentGroups;
        BuildTabs();
        ScheduleCalendar();
    }

    internal static string FailureMessage(Exception error) => error is IOException or InvalidOperationException or InvalidDataException
        ? error.Message : Words.TryAgain;

    private void ShowFailure(Exception error)
    {
        if (exiting || error is OperationCanceledException) return;
        Notice(FailureMessage(error));
    }

    internal CaptureFeedback Feedback { get; set; } = new();
    private uint? capturingSequence, requestedSave;

    private async void Capture(uint sequence, bool manual)
    {
        if (!manual && SystemClipboard.OwnedBy(handle)) return;
        if (preferences.Paused)
        {
            if (manual) Notice(Words.ResumeFirst);
            return;
        }
        if (manual)
        {
            desktop?.Acknowledge(sequence);
            if (capturingSequence == sequence) { requestedSave = sequence; return; }
        }
        capturingSequence = sequence;
        if (++reading == 1) captureIdle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        UpdateActivity();
        if (!manual) ignoredSequence = sequence;
        CancelSelection();
        try
        {
            bool online = !manual && preferences.FetchLinkTitles;
            bool sound = preferences.PlayCaptureSound;
            var (snapshot, count, reason, skipped, link, source, pid) = await worker.Run(() =>
            {
                var capture = SystemClipboard.Read(sequence, history.Settings, handle, out uint sourcePid, captureFiles: true);
                var accepted = history.Accept(capture, countHit: !manual);
                var candidate = online && history.Settings.FetchLinkTitles && accepted.Length == 1 && accepted[0].Kind == Kind.Link
                    ? accepted[0] : null;
                return (accepted.Length == 0 ? null : history.Items, accepted.Length, capture.Reason, capture.Skipped, candidate,
                    accepted.Length == 0 ? "" : accepted[0].Source, sourcePid);
            });
            if (exiting) return;
            diagnostics.Capture(true);
            if (Page.Content is PrivacyPage privacy) InspectHits(privacy);
            if (snapshot == null)
            {
                if (manual || requestedSave == sequence) Notice(reason == "" ? Words.NotSaved : reason);
                return;
            }
            if (ignoredSequence == sequence) ignoredSequence = null;
            if (sound && preferences.PlayCaptureSound && !preferences.Paused) _ = Feedback.Play(preferences.Tone);
            _ = sourceIcons.Observe(source, pid);
            if (link != null) LookupTitle(link);
            ApplySnapshot(snapshot, groups);
            ++revision;
            if (IsVisible && !HistorySuspended) RefreshAfterCopy();
            if (manual || requestedSave == sequence) Notice(string.Format(Words.SavedCount, count) + (skipped > 0 ? string.Format(Words.SkippedCount, skipped) : ""));
        }
        catch (Exception error)
        {
            diagnostics.Capture(false);
            if (manual || requestedSave == sequence || IsVisible) ShowFailure(error);
        }
        finally
        {
            if (capturingSequence == sequence) capturingSequence = null;
            if (requestedSave == sequence) requestedSave = null;
            if (--reading == 0)
            {
                captureIdle?.TrySetResult(true);
                captureIdle = null;
            }
            UpdateActivity();
            UpdatePreviewNavigation();
            ResumeSelection();
        }
    }

    internal PasteKeys PasteKeys => preferences.PasteKeys;

    private void Confirm(Row row, bool copyOnly = false, bool? asText = null, OutputFormat? format = null, long[]? ids = null)
    {
        if (writing || loading || exiting) return;
        copyOnly |= standalone;
        ids ??= SelectionFor(row);
        // Capture what was actually displayed, even when a double-click
        // collapsed a range or a second window has committed a pending edit.
        Clip[] displayed = [row.Clip];
        if (ids.Length > 1)
        {
            var selected = new HashSet<long>(ids);
            displayed = List.Items.Cast<Row>().Where(r => selected.Contains(r.Clip.Id)).Select(r => r.Clip).ToArray();
        }
        if (!ids.SequenceEqual(displayed.Select(c => c.Id)))
        {
            Notice(Words.SelectionChanged);
            return;
        }
        if (editorTarget is { Rich: false } && format == null && displayed.Any(c => c.Kind == Kind.Image))
            copyOnly = true;
        if (!copyOnly && (ids.Length > 1 || row.Clip.IsImageGroup) && format == null && CanPastePictures && target != null &&
            displayed.All(c => c.Kind == Kind.Image))
        {
            _ = PasteImages(displayed, target);
            return;
        }
        bool plain = (ids.Length > 1 || row.Clip.HasFormatting) && (asText ?? preferences.PlainText);
        if (!copyOnly && WordTarget && target != null && WordBatch(displayed, format))
        {
            _ = PasteWord(displayed, target, plain, format);
            return;
        }
        _ = WriteSelection(ids, SystemClipboard.Sequence, copyOnly ? null : target,
            copyOnly, plain, format,
            expected: FilePictures.Embeds(format) ? items : null, displayed: displayed);
    }

    private async Task WriteSelection(long[] ids, uint sequence, Desktop.Destination? destination,
        bool copyOnly, bool plain, OutputFormat? format = null, bool direct = false,
        Func<bool>? interrupted = null, Clip[]? expected = null, Clip[]? displayed = null)
    {
        pending?.Cancel();
        var cancellation = pending = new CancellationTokenSource();
        var token = cancellation.Token;
        bool automatic = preferences.AutoPaste;
        var draft = !direct && !copyOnly && destination == null ? editorTarget : null;
        bool richEditor = draft?.Rich == true;
        int revisionAtOpen = editorRevision;
        bool Cancelled() => token.IsCancellationRequested || interrupted?.Invoke() == true;
        bool wrote = false, pasted = false;
        writing = true;
        UpdateActivity();
        try
        {
            var result = await worker.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                if (displayed != null) history.VerifySelection(displayed, format);
                if (expected != null && !expected.SequenceEqual(history.Items)) throw new OperationCanceledException();
                uint written = SystemClipboard.WriteSelection(handle, history, ids, sequence, plain,
                    draft != null && automatic, Cancelled, token, format, richEditor);
                wrote = true;
                history.Used(ids);
                return (written, history.Items);
            });
            if (exiting) return;
            ApplySnapshot(result.Items, groups);
            if (token.IsCancellationRequested) return;
            if (draft != null)
            {
                handingOff = true;
                var insert = ReturnToEditor(draft, revisionAtOpen, result.written, automatic);
                if (!Topmost)
                {
                    pending = null;
                    Dismiss(ids);
                    pending = cancellation;
                }
                pasted = await insert;
                if (!exiting && IsVisible) Refresh(ids[0], ids);
            }
            else if (!copyOnly && (destination != null || !Topmost))
            {
                var delivery = Handoff(destination, result.written, automatic, cancellation, ids, direct);
                var outcome = delivery == null ? PasteOutcome.Unknown : await delivery;
                if (delivery != null) diagnostics.Delivery(outcome);
                bool delivered = outcome is PasteOutcome.Manual or PasteOutcome.Sent;
                pasted = automatic && outcome == PasteOutcome.Sent;
                if (exiting || token.IsCancellationRequested) return;
                if (Topmost || direct)
                {
                    writing = false;
                    if (IsVisible) Refresh(ids[0], ids, preferences.KeepOrder ? Scroller?.VerticalOffset : null);
                    UpdateStatus();
                    if (!automatic) Notice(Words.CopiedOk);
                }
                if (destination != null && automatic && !delivered)
                    Notice(SystemClipboard.Sequence == result.written && SystemClipboard.OwnedBy(handle)
                        ? Words.PasteManually : Words.PasteInterrupted);
            }
            else
            {
                writing = false;
                if (IsVisible) Refresh(ids[0], ids, preferences.KeepOrder ? Scroller?.VerticalOffset : null);
                Notice(format == OutputFormat.RecordLink ? history.IsDemo ? Words.CopiedDemoLink : Words.CopiedLocalLink :
                    format is OutputFormat style ? Words.CopiedPrefix + TextOutput.Label(style) :
                    ids.Length > 1 ? string.Format(Words.CopiedCount, ids.Length) : plain ? Words.CopiedPlain : Words.CopiedOk);
            }
        }
        catch (Exception error) { ShowFailure(error); }
        finally
        {
            handingOff = false;
            writing = false;
            UpdateActivity();
            if (pending == cancellation) pending = null;
            cancellation.Dispose();
            if (wrote) RecordUse(pasted);
        }
    }

    private void EmptyClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Search.Text)) ClearClicked(sender, e);
        else if (filter != Filter.All) ChangeFilter(Filter.All);
        else if (preferences.Paused) TogglePause();
        else AddSamples();
    }

    internal async void AddSamples()
    {
        if (addingSamples || choosingFile || writing || exiting || !MayDiscard()) return;
        addingSamples = true;
        try
        {
            var origin = Page.Content;
            var examples = Examples.Create(DateTime.Now);
            Clip[] batch = [];
            if (!await Update(() => batch = history.InsertSamples(examples), first: true)) return;
            if (Page.Content == origin && IsVisible)
            {
                ShowHistory();
                Search.Clear();
                ChangeFilter(Filter.All, reset: true);
            }
            if (batch.Length == 0) { Notice(Words.ExistingSamples); return; }
            StartSampleUndo(batch);
        }
        finally { addingSamples = false; }
    }

    internal async void RemoveSamples()
    {
        if (!await Update(history.RemoveSamples)) return;
        ForgetSampleUndo();
        Notice(Words.RemovedSamples);
    }

    private async void TogglePause() => await CaptureRequest(preferences.Paused ? CaptureCommand.Resume : CaptureCommand.Pause);

    internal async Task<CaptureReply> CaptureRequest(CaptureCommand command)
    {
        if (exiting) return CaptureReply.Unavailable;
        if (command == CaptureCommand.Status) return preferences.Paused ? CaptureReply.Paused : CaptureReply.Ok;
        if (command is not (CaptureCommand.Pause or CaptureCommand.Resume)) return CaptureReply.Usage;
        bool stop = command == CaptureCommand.Pause;
        if (preferences.Paused == stop) return CaptureReply.Ok;
        var next = preferences.Clone();
        next.Paused = stop;
        if (!await SavePreferences(next) || preferences.Paused != stop) return CaptureReply.Failed;
        Notice(stop ? Words.Paused : Words.Resumed);
        return CaptureReply.Ok;
    }

    internal async Task<bool> SavePreferences(Preferences next)
    {
        if (applyingPortableRules) { Notice(Words.SavingRules); return false; }
        var old = preferences;
        Clip[]? reviewed = null;
        if (next.HistoryBytes < old.HistoryBytes || next.Limit < old.Limit)
        {
            reviewed = items;
            try
            {
                if (!await ReviewCapacity(reviewed, next) || exiting || applyingPortableRules || old != preferences) return false;
            }
            catch (Exception error) { ShowFailure(error); return false; }
        }
        foreach (var action in HotKeys.Actions)
        {
            var value = HotKeys.Get(next, action);
            if (value != HotKeys.Get(old, action) && HotKeys.Conflict(next, action, value) is string error)
            {
                Notice(error);
                return false;
            }
        }
        foreach (var action in PanelKeys.Actions)
        {
            var value = PanelKeys.Get(next, action);
            if (value != PanelKeys.Get(old, action) && PanelKeys.Conflict(next, action, value) is string error)
            {
                Notice(error);
                return false;
            }
        }
        if (!RegisterShortcuts(next, old))
        {
            Notice(Words.ShortcutTaken);
            return false;
        }
        bool changeRestart = old.OfferRestart != next.OfferRestart;
        bool previousRegistration = restartActive;
        if (changeRestart && !ApplyRestart(next.OfferRestart))
        {
            RegisterShortcuts(old);
            Notice(Words.RestartUnavailable);
            return false;
        }
        if (next.Paused || !next.FetchLinkTitles) CancelTitles();
        double? offset = old.HideFooter != next.HideFooter ? Scroller?.VerticalOffset : null;
        preferences = next;
        UpdateStatus();
        if (old.Theme != next.Theme) Theme.Apply(next.Theme);
        if (await Update(() => history.Save(next, reviewed), offset: offset))
        {
            if (changeRestart && next.OfferRestart) restartSuggestion = false;
            if (old.LoadWebPages && !next.LoadWebPages)
            {
                foreach (var window in previews.Values) window.Detail.StopAutomaticWeb();
                (database?.PreviewContent.Content as DetailPage)?.StopAutomaticWeb();
            }
            return true;
        }
        // Update also stops when the app closes after a successful commit.
        // Do not roll back system registrations during shutdown.
        if (exiting || preferences != next) return false;
        preferences = old;
        if (changeRestart) ApplyRestart(previousRegistration);
        RegisterShortcuts(old);
        UpdateStatus();
        Theme.Apply(old.Theme);
        return false;
    }

    internal async void HandleAction(string action, Row row, Button? anchor = null)
    {
        if (loading || writing) return;
        long id = row.Clip.Id;
        if (Multiple && List.SelectedItems.Contains(row) && action is "Edit" or "Title" or "ExportNative")
        {
            if (action == "Edit") ChoosePicture(OrderedSelection(), this);
            else Notice(Words.SelectOne);
            return;
        }
        switch (action)
        {
            case "Confirm": Confirm(row); break;
            case "Copy": Confirm(row, true); break;
            case "Path": Confirm(row, true, format: OutputFormat.Paths); break;
            case "Plain": Confirm(row, asText: true); break;
            case "Original": Confirm(row, asText: false); break;
            case "CopyPlain": Confirm(row, true, true); break;
            case "CopyOriginal": Confirm(row, true, false); break;
            case "Preview": Detail(row, false); break;
            case "Detach": PinPreview(row); break;
            case "Inspect": ShowInspector(row.Clip); break;
            case "ExportNative":
                if (await ExportNative(this, row.Clip) is string message) Notice(message);
                break;
            case "Save": ExportSelection(row); break;
            case "Share": ShareSelection(row); break;
            case "Title": Rename(row); break;
            case "Groups": PickGroup(SelectionFor(row)); break;
            case "Edit": Detail(row, true); break;
            case "More": ShowMenu(row, anchor); break;
            case "Reveal":
                var revealIds = SelectionFor(row);
                if (await Update(() => history.Reveal(revealIds), id)) Notice(Words.BackInAll);
                break;
            case "Pin":
                var selected = SelectionFor(row);
                bool added = false;
                if (await Update(() => added = history.SetMembership(selected, "Pinned"), id))
                    Notice((added ? Words.PinnedDone : Words.UnpinnedDone) + (selected.Length > 1 ? string.Format(Words.CountSuffix, selected.Length) : ""));
                break;
            case "Delete":
                var ids = SelectionFor(row);
                if (ids.Length == 1) DeleteRecords(ids);
                else
                {
                    int hide = OnHome ? OrderedSelection().Count(r => r.Clip.Groups.Length > 0) : 0;
                    Notice(hide == 0 ? string.Format(Words.DeleteSelected, ids.Length) :
                        hide == ids.Length ? string.Format(Words.HideSelected, hide) : string.Format(Words.HideAndDelete, hide, ids.Length - hide), ConfirmDeletion);
                    UndoButton.Content = hide > 0 ? Words.ConfirmRemove : Words.ConfirmDelete;
                    confirmingDelete = ids;
                }
                break;
        }
    }

    private void ConfirmDeletion()
    {
        var ids = confirmingDelete;
        ClearNotice();
        if (Busy || ids == null || !ids.SequenceEqual(OrderedSelection().Select(r => r.Clip.Id))) return;
        DeleteRecords(ids);
    }

    private bool OnHome => filter == Filter.All && string.IsNullOrWhiteSpace(Search.Text);

    private async void DeleteRecords(long[] ids)
    {
        bool home = OnHome;
        Removal? deleted = null;
        if (!await Update(() => deleted = history.Remove(ids, home), first: true) || deleted == null) return;
        if (Page.Content == null && IsVisible) Search.Focus();
        ForgetUndo();
        removed = deleted;
        undoTimer.Start();
        Notice(deleted.Hidden.Length == 0 ? string.Format(Words.DeletedCount, ids.Length) :
            deleted.Deleted.Length == 0 ? string.Format(Words.HiddenCount, ids.Length) :
            string.Format(Words.HiddenDeleted, deleted.Hidden.Length, deleted.Deleted.Length), Restore);
    }

    private async void Restore()
    {
        var entries = removed;
        ForgetUndo();
        ClearNotice();
        if (entries == null) return;
        int restored = 0;
        if (await Update(() => restored = history.Undo(entries), entries.Ids[0], reselect: entries.Ids))
        {
            Notice(restored == entries.Ids.Length ? string.Format(Words.RestoredCount, restored) : string.Format(Words.RestoredSkip, restored),
                CanUndoSamples ? UndoSamples : null);
            if (CanUndoSamples) UndoButton.Content = Words.UndoSamples;
        }
    }

    private void ShowMenu(Row row, Button? anchor, bool keyboard = false, bool extended = false) =>
        OpenPopup(CreateRowMenu(row, anchor, keyboard, extended || (Keyboard.Modifiers & ModifierKeys.Alt) != 0));

    internal ContextMenu CreateRowMenu(Row row, Button? anchor, bool keyboard, bool extended)
    {
        var valid = MenuValid(row);
        void Run(Action action)
        {
            if (valid()) action();
            else Notice(Words.ReopenMenu);
        }
        var menu = new ContextMenu
        {
            PlacementTarget = keyboard ? (List.ItemContainerGenerator.ContainerFromItem(row) as UIElement ?? List) : (UIElement?)anchor ?? List,
            Placement = keyboard || anchor != null ? PlacementMode.Bottom : PlacementMode.MousePoint
        };
        void Add(string label, string command, string shortcut = "")
        {
            var menuItem = new MenuItem { Header = label, InputGestureText = shortcut };
            if (command == "Delete") menuItem.SetResourceReference(ForegroundProperty, "Danger");
            menuItem.Click += (_, _) => Run(() => HandleAction(command, row));
            menu.Items.Add(menuItem);
        }
        bool group = Multiple && List.SelectedItems.Contains(row);
        if (group)
        {
            var rows = OrderedSelection();
            var suffix = string.Format(Words.CountSuffix, rows.Length);
            bool text = rows.All(r => r.Clip.Editable);
            bool take = text || rows.All(r => r.Clip.Kind == Kind.Files);
            bool images = rows.All(r => r.Clip.Kind == Kind.Image);
            bool illustrated = !take && !images && PictureDocument.Supports(rows.Select(r => r.Clip).ToArray());
            if (images)
            {
                int total = rows.Sum(r => r.Clip.ImageCount);
                if (CanPastePictures) Add(string.Format(Words.PasteSeries, TargetName, total), "Confirm", "Enter");
                else if (CanPasteDocument) Add(Words.PasteToPrefix + TargetName + suffix, "Confirm", "Enter");
                Add(Words.CopyImages, "Copy", "Ctrl+C");
                Add(Words.ChooseImage, "Edit", "Ctrl+E");
                Add(string.Format(Words.SaveImages, total), "Save", "Ctrl+S");
            }
            if (illustrated)
            {
                if (CanPasteDocument) Add(WordTarget ? Words.WordSeries : Words.PasteMixedPrefix + TargetName, "Confirm", "Enter");
                Add(Words.CopyMixed, "Copy", "Ctrl+C");
            }
            if (take && CanPaste) Add((WordTarget ? Words.WordSeries : Words.PasteToPrefix + TargetName) + suffix, "Confirm", "Enter");
            bool rich = (text || illustrated) && rows.Any(r => r.Clip.HasFormatting);
            if (CanPaste && rich && (!illustrated || CanPasteDocument))
            {
                if (illustrated) Add(preferences.PlainText ? Words.PasteMixedStyled : Words.PasteMixedPlain,
                    preferences.PlainText ? "Original" : "Plain", PasteKeys.EnterHint);
                else if (preferences.PlainText) Add(Words.CombinedPasteFormat, "Original", PasteKeys.EnterHint);
                else Add(Words.PastePlain, "Plain", PasteKeys.EnterHint);
            }
            if (take) Add(Words.Copy + suffix, "Copy", "Ctrl+C");
            if (rich)
            {
                if (illustrated) Add(preferences.PlainText ? Words.CopyMixedStyled : Words.CopyMixedPlain,
                    preferences.PlainText ? "CopyOriginal" : "CopyPlain", PasteKeys.CopyHint);
                else if (preferences.PlainText) Add(Words.CombinedCopyFormat, "CopyOriginal", PasteKeys.CopyHint);
                else Add(Words.CopyPlain, "CopyPlain", PasteKeys.CopyHint);
            }
            AddFormats(menu, row, Run);
            if (SharePackage.Supports(rows.Select(r => r.Clip).ToArray()))
                Add(Words.Share + suffix + "…", "Share", ShareHint);
            if (take || images || illustrated || rows.All(r => r.Clip.Binary || r.Clip.Kind == Kind.Files)) menu.Items.Add(new Separator());
            menu.Items.Add(MembershipChoices(rows.Select(r => r.Clip).ToArray(), Run));
            Add((rows.All(r => r.Clip.Pinned) ? Words.Unpin : Words.Pin) + suffix, "Pin", "Ctrl+P");
            if (rows.Any(r => r.Clip.Hidden)) Add(Words.ShowInAll, "Reveal");
            Add((OnHome && rows.Any(r => r.Clip.Groups.Length > 0) ? Words.RemoveFromAll : Words.Delete) + suffix, "Delete", "Del");
        }
        else
        {
            if (row.Clip.IsImageGroup && CanPastePictures)
                Add(string.Format(Words.PasteSeries, TargetName, row.Clip.ImageCount), "Confirm", "Enter");
            else if (CanSend(row.Clip))
            {
                Add(Words.PasteToPrefix + TargetName, "Confirm", "Enter");
                if (row.Clip.HasFormatting)
                {
                    if (preferences.PlainText) Add(Words.PasteOriginal, "Original", PasteKeys.EnterHint);
                    else Add(Words.PastePlain, "Plain", PasteKeys.EnterHint);
                }
            }
            Add(row.Clip.IsImageGroup ? Words.CopyImages : Words.Copy, "Copy", "Ctrl+C");
            if (row.Clip.HasFormatting)
            {
                if (preferences.PlainText) Add(Words.CopyOriginal, "CopyOriginal", PasteKeys.CopyHint);
                else Add(Words.CopyPlain, "CopyPlain", PasteKeys.CopyHint);
            }
            AddFormats(menu, row, Run);
            menu.Items.Add(new Separator());
            Add(Words.Details, "Preview", "Space");
            Add(Words.OpenDetached, "Detach", "Ctrl+Shift+P");
            Add(Words.InspectFormats, "Inspect");
            if (row.Targets is { Count: > 0 } targets)
                TargetCommands.Add(menu, targets, locate => Run(() => ChooseTarget(row, locate)));
            Add(Exports.Label(row.Clip), "Save", "Ctrl+S");
            if (extended) Add(Words.ExportRaw, "ExportNative", "JSON");
            else Add(Words.ShareMore, "Share", ShareHint);
            menu.Items.Add(MembershipChoices([row.Clip], Run));
            Add(row.Clip.Pinned ? Words.Unpin : Words.Pin, "Pin", "Ctrl+P");
            Add(Words.Rename, "Title", "Ctrl+T");
            if (row.Clip.Editable) Add(Words.EditText, "Edit", "Ctrl+E");
            if (row.Clip.Kind == Kind.Image) Add(row.Clip.IsImageGroup ? Words.ChooseImage : Words.Annotate, "Edit", "Ctrl+E");
            AddExclusions(menu, row, Run, extended);
            if (row.Clip.Hidden) Add(Words.ShowInAll, "Reveal");
            Add(OnHome && row.Clip.Groups.Length > 0 ? Words.HideFromAll : Words.Delete, "Delete", "Del");
        }
        return menu;
    }

    private void BeforeListMenu(object sender, MouseButtonEventArgs e)
    {
        if (Multiple && Ancestor<ListBoxItem>(e.OriginalSource) != null) e.Handled = true;
    }

    private void ListMenu(object sender, MouseButtonEventArgs e)
    {
        if (Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is not Row row) return;
        if (Multiple && Selected != null) row = Selected;
        else List.SelectedItem = row;
        ShowMenu(row, null);
        e.Handled = true;
    }

    private void DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Ancestor<Button>(e.OriginalSource) != null ||
            Ancestor<ListBoxItem>(e.OriginalSource)?.DataContext is not Row row || row.Clip.Id != mouseDownId) return;
        e.Handled = true;
        if (doubleSelection != null && doubleSelection.Except(List.Items.Cast<Row>().Select(r => r.Clip.Id)).Any())
        {
            Notice(Words.SelectionChanged);
            return;
        }
        Confirm(row, asText: PasteKeys.ForPointer(Keyboard.Modifiers), ids: doubleSelection);
    }

    private void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (!PasteKeys.Number(Keyboard.Modifiers, out _)) List.Tag = null;
    }

    private bool SettingsFromKeyboard(bool repeat)
    {
        if (!IsActive || !IsVisible || !IsEnabled || !IsKeyboardFocusWithin || exiting || choosingFile || menuOpen ||
            Page.Content != null || TransferHost.Content != null || composingSearch) return false;
        if (!repeat) Settings();
        return true;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed || menuOpen) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (draggingPreview != null)
        {
            if (key == Key.Escape) CancelPreviewDrag();
            e.Handled = true;
            return;
        }
        if (TransferHost.Content is ImageChoicePage images)
        {
            images.HandleKey(e);
            return;
        }
        if (TransferHost.Content is ISheet sheet)
        {
            if (key == Key.Escape) { e.Handled = true; sheet.RequestCancel(); }
            return;
        }
        var mods = Keyboard.Modifiers;
        if (Page.Content is ShortcutPage { Recording: true } shortcut)
        {
            if (!e.IsRepeat) shortcut.CaptureKey(mods, key);
            e.Handled = true;
            return;
        }
        bool ctrl = mods == ModifierKeys.Control;
        bool shift = mods == ModifierKeys.Shift;
        bool ctrlShift = mods == (ModifierKeys.Control | ModifierKeys.Shift);
        if (Page.Content is GroupPicker { ComposingText: true } or
            GroupEditor { Sources.Content: SourcePicker { ComposingText: true } } or
            ExcludedAppsPage { Picker.Content: SourcePicker { ComposingText: true } }) return;
        if (Page.Content is DetailPage page && page.HandleFindKey(e)) return;
        if (Page.Content is DiagnosticsPage report && report.HandleKey(key, mods, e.IsRepeat)) { e.Handled = true; return; }
        if (Page.Content is SettingsPage settings && settings.HandleKey(key, mods)) { e.Handled = true; return; }
        if (key == Key.F1 && mods == ModifierKeys.None && Page.Content is null or SettingsPage or GuidePage)
        {
            if (!e.IsRepeat) Guide(GuideSection.Keys);
            e.Handled = true;
            return;
        }
        if (Page.Content is GuidePage guide && guide.HandleKey(key, mods, e.IsRepeat)) { e.Handled = true; return; }
        if (key == Key.Escape)
        {
            if (deferredAction == Pick.Preview) CancelSelection();
            else if (confirmingDelete != null) ClearNotice();
            else if (Page.Content is GuidePage { First: true }) Dismiss();
            else if (Page.Content != null) Back();
            else if (Search.Text != "") ClearClicked(sender, e);
            else Dismiss();
            e.Handled = true;
            return;
        }
        if (Page.Content != null)
        {
            if (Page.Content is QuickRulePage suggestions && ctrl && key is Key.Enter or Key.S)
            {
                if (!e.IsRepeat) suggestions.Submit();
                e.Handled = true;
            }
            if (Page.Content is ExclusionEditor rule && ctrl && key is Key.Enter or Key.S)
            {
                if (!e.IsRepeat) rule.Submit();
                e.Handled = true;
            }
            if (Page.Content is TitlePage title && key == Key.Enter)
            {
                title.Submit();
                e.Handled = true;
            }
            if (Page.Content is DetailPage detail)
            {
                if (detail.Editing && ctrl && key is Key.S or Key.Enter) { detail.Submit(); e.Handled = true; }
                if (!detail.Editing && key == Key.Enter && PasteKeys.Enter(mods, out var takePlain) &&
                    Keyboard.FocusedElement is not Button)
                {
                    if (!e.IsRepeat) detail.Take(takePlain);
                    e.Handled = true;
                }
                if (!detail.Editing && key == Key.C && PasteKeys.Copy(mods, out var copyText) && (!ctrl || !detail.HasManualSelection))
                {
                    if (!e.IsRepeat) detail.Take(copyText, copy: true);
                    e.Handled = true;
                }
                if (detail.Editing || e.Handled) return;
                if (QuickDivider.IsKeyboardFocusWithin && key is Key.Left or Key.Right or Key.Home) return;
                if (ctrl && key == Key.B && QuickListButton.IsVisible)
                {
                    if (!e.IsRepeat) ToggleQuickList();
                }
                else if (key == Key.F3 && (mods == ModifierKeys.None || shift) || key == Key.G && (ctrl || ctrlShift))
                    detail.Jump(shift || ctrlShift);
                else if (ctrl && key == Key.E) detail.EditItem();
                else if (ctrlShift && key == Key.P) { if (!e.IsRepeat) DetachDetail(); }
                else if ((ctrl || ctrlShift) && key == Key.O)
                { if (!e.IsRepeat) detail.ChooseTarget(open: true, locate: ctrlShift); }
                else if (ctrl && key == Key.S) { if (!e.IsRepeat) detail.ExportItem(); }
                else if (mods != ModifierKeys.None) return;
                else if (key == Key.Space && Keyboard.FocusedElement is not Button)
                {
                    if (!e.IsRepeat) Back();
                }
                else if (key is Key.Up or Key.Down || preferences.Vim && key is Key.J or Key.K)
                    MovePreview(key is Key.Up or Key.K ? -1 : 1);
                else if (detail.Paged && (key is Key.Left or Key.Right || preferences.Vim && key is Key.H or Key.L))
                    detail.Flip(key is Key.Left or Key.H ? -1 : 1);
                else return;
                e.Handled = true;
            }
            return;
        }
        bool bare = mods == ModifierKeys.None;
        bool numberCombo = PasteKeys.Number(mods, out var digitPlain);
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift)
        {
            if (numberCombo && List.Tag == null && !Busy) NumberVisibleRows();
            if (!numberCombo) List.Tag = null;
            return;
        }
        if (numberCombo && HotKeys.NumberIndex(key) is int index && index >= 0)
        {
            if (!e.IsRepeat) SelectOrDefer(Pick.Take, index, digitPlain);
        }
        else if (mods == LayoutModifier && key is >= Key.D1 and <= Key.D3)
        {
            if (!e.IsRepeat) SwitchView((ViewMode)(key - Key.D1));
        }
        else if (DispatchPanelKey(mods, key, e.IsRepeat) || bare && NavigateSidebar(key))
        {
            e.Handled = true;
            return;
        }
        else if (mods == ModifierKeys.Alt && key == Key.K && Selected != null)
        { if (!e.IsRepeat) ShareSelection(Selected); }
        else if (ctrl && key == Key.B) { if (!e.IsRepeat) ToggleSidebar(); }
        else if (ctrlShift && key == Key.Space) { if (!e.IsRepeat) SwitchWindowMode(); }
        else if (ctrl && key == Key.OemQuestion) { if (!e.IsRepeat) ToggleFooter(); }
        else if (ctrl && key == Key.F || bare && key == Key.OemQuestion && !Search.IsFocused)
        { CancelSelection(); pending?.Cancel(); Search.Focus(); Search.SelectAll(); }
        else if (ctrl && key == Key.OemComma) { e.Handled = SettingsFromKeyboard(e.IsRepeat); return; }
        else if (ctrl && key == Key.N) { if (!e.IsRepeat) EditText(null); }
        else if (ctrl && key == Key.D) { if (!e.IsRepeat) ShowDatabase(ActiveGroup.Key); }
        else if (ctrlShift && key == Key.I) { if (!e.IsRepeat) ShowInspector(); }
        else if (ctrl && key == Key.I) { if (!e.IsRepeat) _ = ImportText(this, ActiveGroup); }
        else if (ctrlShift && key == Key.N) EditGroup(null, false);
        else if (bare && key == Key.Apps || (shift || ctrlShift) && key == Key.F10)
        { if (!e.IsRepeat) KeyboardMenu(ctrlShift); }
        else if (ctrl && key == Key.M && Selected != null) HandleAction("Groups", Selected);
        else if ((ctrl || ctrlShift) && key == Key.O && Selected != null && !Multiple)
        { if (!e.IsRepeat) ChooseTarget(Selected, ctrlShift); }
        else if (ctrl && key == Key.S) { if (!e.IsRepeat) SelectOrDefer(Pick.Save); }
        else if (ctrl && key == Key.Z && confirmingDelete == null && (removed != null || CanUndoSamples) &&
            (!Search.IsFocused || !Search.CanUndo && Search.Text == "")) UndoLast();
        else if (ctrl && key is Key.Left or Key.Right && (!Search.IsFocused || Search.Text.Length == 0))
            ChangeFilter(visibleGroups[key == Key.Left ? 0 : visibleGroups.Length - 1].Key);
        else if (bare && key is Key.PageUp or Key.PageDown ||
                 (!Search.IsFocused || Search.Text.Length == 0) && (ctrl && key is Key.Up or Key.Down || bare && key is Key.Home or Key.End))
            BrowsePage(key);
        else if (ctrl && key == Key.A && (List.IsKeyboardFocusWithin || Navigating))
        { if (!e.IsRepeat) SelectAllOrDefer(); }
        else if ((bare || shift && (!Search.IsFocused || Search.Text.Length == 0 || Navigating))
                 && (key is Key.Up or Key.Down || CurrentView == ViewMode.Grid && key is Key.Left or Key.Right &&
                     (!Search.IsFocused || Navigating || Search.Text.Length == 0)))
        {
            NavigateKey(key, shift);
        }
        else if (preferences.Vim && (bare || shift) && !Search.IsFocused && key is Key.J or Key.K)
            NavigateKey(key == Key.J ? Key.Down : Key.Up, shift);
        else if (preferences.Vim && bare && !Search.IsFocused && key is Key.H or Key.L)
            CycleGroup(key == Key.H ? -1 : 1);
        else if (bare && key == Key.Enter && Keyboard.FocusedElement is Button) return;
        else if (key == Key.Enter && PasteKeys.Enter(mods, out var enterPlain))
        {
            if (!e.IsRepeat) SelectOrDefer(Pick.Take, asText: enterPlain);
        }
        else if ((ctrl || ctrlShift) && key == Key.V && (List.IsKeyboardFocusWithin || Navigating))
        {
            if (!e.IsRepeat) SelectOrDefer(Pick.Single, asText: ctrlShift || preferences.PlainText);
        }
        else if (bare && key == Key.Space && (!Search.IsFocused || Search.Text == "" || Navigating)
                 && Keyboard.FocusedElement is not Button)
        {
            if (!e.IsRepeat) SelectOrDefer(Pick.Preview);
        }
        else if (key == Key.C && PasteKeys.Copy(mods, out var copyPlain) && (!Search.IsFocused || Search.SelectionLength == 0 || Navigating))
        {
            if (!e.IsRepeat) SelectOrDefer(Pick.Copy, asText: copyPlain);
        }
        else if (ctrlShift && key == Key.P) { if (!e.IsRepeat) SelectOrDefer(Pick.Detach); }
        else if (ctrl && key == Key.P && Selected != null && !e.IsRepeat) HandleAction("Pin", Selected);
        else if (ctrl && key == Key.T) { if (!e.IsRepeat) SelectOrDefer(Pick.Title); }
        else if (ctrl && key == Key.E) { if (!e.IsRepeat) SelectOrDefer(Pick.Edit); }
        else if (bare && key == Key.Delete && !e.IsRepeat && Selected != null && (!Search.IsFocused || Search.Text.Length == 0))
            HandleAction("Delete", Selected);
        else return;
        e.Handled = true;
    }
}
