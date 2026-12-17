using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    private readonly List<TextEditorWindow> editors = [];
    private TextEditorWindow? editorTarget;
    private int editorRevision, opening;
    private bool requestingExit;

    internal TextEditorWindow CreateTextEditor(Clip? source, StyledText value, bool rich = false,
        ClipGroup? group = null, InlinePreview? pictures = null)
    {
        var view = new TextEditorWindow(this, source, value, rich, group, history.IsDemo, pictures);
        editors.Add(view);
        view.Closed += (_, _) =>
        {
            editors.Remove(view);
            if (view == editorTarget) { editorTarget = null; UpdateStatus(); }
        };
        return view;
    }

    internal async void EditText(Row? row, Window? origin = null, bool rich = false)
    {
        if (exiting || requestingExit || choosingFile || writing || row?.Clip.Editable == false) return;
        pending?.Cancel();
        CancelSelection();
        var source = row?.Clip;
        var destination = ActiveGroup;
        var current = Page.Content;
        var selection = SelectedId;
        int query = request, ticket = ++opening;
        try
        {
            var preview = source?.HasFormatting == true ? await ReadPreview(source, default) : null;
            var text = preview?.Document.Value ?? StyledText.Plain(source?.Text ?? "");
            if (exiting || requestingExit || choosingFile || writing || ticket != opening ||
                source != null && !items.Any(c => c.Id == source.Id && c.Digest == source.Digest)) return;
            // Independent previews have their own selection. A background read
            // from the history list stops when the user has moved elsewhere.
            if (origin == null && (!IsVisible || current != Page.Content || selection != SelectedId ||
                query != request || destination.Key != ActiveGroup.Key) || origin?.IsVisible == false) return;
            var view = CreateTextEditor(source, text, rich, source == null ? destination : null, preview);
            if (source?.LongText == true)
            {
                var reading = origin switch
                {
                    PinnedPreview pinned => pinned.Detail,
                    DatabaseWindow database => database.PreviewContent.Content as DetailPage,
                    _ => current as DetailPage
                };
                if (reading?.Represents(source) == true) view.ResumeAt = reading.TextPosition;
            }
            var anchor = new WindowInteropHelper(origin ?? this).Handle;
            if (origin is PinnedPreview { Topmost: true } || Topmost) view.Topmost = true;
            PanelPlacement.PlacePreview(new WindowInteropHelper(view).EnsureHandle(), anchor,
                layout.WithPreview(view.Width, view.Height), editors.Count - 1);
            view.Show();
            view.Activate();
            if (transient && IsVisible && !Topmost && Page.Content == null) Dismiss();
        }
        catch (Exception error) { if (!exiting) ReportExport(origin, FailureMessage(error)); }
    }

    internal async Task SaveDraft(Clip? source, InlineDocument value, string? group, int? caret = null)
    {
        var saved = await ModifyLibrary(store =>
        {
            if (source != null) return store.EditText(source.Id, source.Digest, value);
            var entry = value.Encode("Open Clipboard");
            if (store.Settings.ItemMiB != 0 && entry.Item.Cost > store.Settings.ItemMiB * 1024L * 1024L)
                throw new InvalidDataException(Words.TextLimit);
            return store.Add(entry, group);
        });
        if (exiting) return;
        // In the default resume mode, a new clip saved while browsing from
        // the editor should be visible on the next invocation, just like a copy.
        if (source == null) ++revision;
        if (Page.Content is DetailPage { Editing: false } preview && preview.ItemId == saved.Id)
            Detail(new Row(saved, Results.Terms(Search.Text), DateTime.Now), false, textOffset: caret);
        if (IsVisible)
        {
            if (Page.Content == null && source == null && Search.Text.Length == 0 && (group == null || group == ActiveGroup.Key))
                Refresh(saved.Id);
            Notice(Words.TextInHistory);
        }
    }

    private void CaptureDestination(IntPtr previous, bool remember)
    {
        target = remember ? Desktop.Destination.Capture(previous, handle) : null;
        editorTarget = remember && target == null ? editors.FirstOrDefault(view =>
            view.CanInsert && new WindowInteropHelper(view).Handle == previous) : null;
        editorRevision = editorTarget?.Revision ?? 0;
    }

    private async Task<bool> ReturnToEditor(TextEditorWindow destination, int revisionAtOpen, uint sequence, bool automatic)
    {
        if (!destination.CanInsert || Desktop.Foreground != handle && !IsActive) return false;
        if (!destination.Activate()) return false;
        if (!automatic || !destination.CanInsert || destination.Revision != revisionAtOpen ||
            !SystemClipboard.OwnedBy(handle) || SystemClipboard.Sequence != sequence) return false;
        await destination.Paste(false);
        return revisionAtOpen != destination.Revision;
    }
}
