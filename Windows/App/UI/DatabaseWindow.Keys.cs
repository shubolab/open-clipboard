using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenClipboard.UI;

public partial class DatabaseWindow
{
    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.ImeProcessed or Key.DeadCharProcessed) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (TransferHost.Content is GroupChoiceSheet picker)
        {
            if (key == Key.Escape && !picker.Picker.ComposingText) { picker.RequestCancel(); e.Handled = true; }
            return;
        }
        if (TransferHost.Content is ImageChoicePage images)
        {
            images.HandleKey(e);
            return;
        }
        if (TransferHost.Content is TransferSheet sheet)
        {
            if (key == Key.Escape) { e.Handled = true; sheet.RequestCancel(); }
            return;
        }
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        bool shift = Keyboard.Modifiers == ModifierKeys.Shift;
        bool ctrlShift = Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift);
        bool bare = Keyboard.Modifiers == ModifierKeys.None;
        var detail = PreviewContent.Content as DetailPage;
        if (detail != null && detail.HandleFindKey(e)) return;
        if (key == Key.Escape)
        {
            if (confirming != null) CancelDelete(sender, e);
            else if (detail != null) { HidePreview(); Table.Focus(); }
            else if (Search.Text.Length > 0) ClearClicked(sender, e);
            else if (!e.IsRepeat) Close();
        }
        else if (ctrl && key == Key.F) { Search.Focus(); Search.SelectAll(); }
        else if (ctrl && key == Key.I) { if (!e.IsRepeat) Lines(); }
        else if (bare && key == Key.Down && Search.IsKeyboardFocusWithin && Ready && Table.Items.Count > 0)
        {
            Table.SelectedIndex = 0;
            Table.CurrentCell = new DataGridCellInfo(Table.Items[0], Table.Columns[1]);
            Table.ScrollIntoView(Table.Items[0]);
            Table.Focus();
        }
        else if (Search.IsKeyboardFocusWithin || !Ready) return;
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.K && SelectedOrMany())
        { if (!e.IsRepeat) ShareRecords(); }
        else if (ctrl && key == Key.Z && removed != null && confirming == null)
        { if (!e.IsRepeat) ActionClicked(sender, e); }
        else if (ctrl && key == Key.P && SelectedOrMany()) { if (!e.IsRepeat) SetMembership(Filter.Pinned); }
        else if (ctrlShift && key == Key.P && Selected != null)
        { if (!e.IsRepeat) DetachClicked(sender, e); }
        else if (ctrl && key == Key.M && SelectedOrMany()) { if (!e.IsRepeat) MembersClicked(sender, e); }
        else if (key == Key.C && (!ctrl || detail?.HasManualSelection != true) && panel.PasteKeys.Copy(Keyboard.Modifiers, out var plain))
        { if (!e.IsRepeat) Copy(plain); }
        else if (key == Key.O && (ctrl || ctrlShift) &&
            Selected?.Row.Targets != null) { if (!e.IsRepeat) OpenSelectedTarget(!ctrl); }
        else if (ctrl && key == Key.S && SelectedOrMany())
        {
            if (!e.IsRepeat)
            {
                if (Selected != null) panel.ExportItem(Selected.Row, this);
                else panel.ExportPictures(Chosen().Select(r => r.Row).ToArray(), this);
            }
        }
        else if (ctrl && key == Key.E && Selected?.Clip.Editable == true) { if (!e.IsRepeat) panel.EditText(Selected.Row, this); }
        else if (ctrl && key == Key.E && Selected?.Clip.Kind == Core.Kind.Image)
        { if (!e.IsRepeat) panel.EditImage(Selected.Row, this, detail?.ImageIndex); }
        else if (ctrl && key == Key.E && Table.SelectedItems.Count > 1)
        { if (!e.IsRepeat) panel.ChoosePicture(Chosen().Select(r => r.Row).ToArray(), this); }
        else if (bare && key == Key.Delete && SelectedOrMany()) { if (!e.IsRepeat) RequestDelete(); }
        else if (bare && key == Key.Apps || (shift || ctrlShift) && key == Key.F10)
        { if (!e.IsRepeat) OpenRowMenu(ctrlShift, keyboard: true); }
        else if (bare && key is Key.Space or Key.Enter && Keyboard.FocusedElement is not Button)
        {
            if (!e.IsRepeat)
            {
                if (detail == null) ShowPreview();
                else { HidePreview(); Table.Focus(); }
            }
        }
        else if (detail != null && (key == Key.F3 && (bare || shift) || key == Key.G &&
            (ctrl || ctrlShift)))
            detail.Jump(shift || !bare && !ctrl);
        else if (detail != null && bare && key is Key.Left or Key.Right && detail.Paged) detail.Flip(key == Key.Left ? -1 : 1);
        else if (detail != null && bare && key is Key.Up or Key.Down && Selected != null)
        {
            int index = Table.SelectedIndex + (key == Key.Up ? -1 : 1);
            if (index >= 0 && index < Table.Items.Count)
            {
                Table.SelectedIndex = index;
                Table.ScrollIntoView(Table.Items[index]);
            }
        }
        else return;
        e.Handled = true;
    }

    private bool SelectedOrMany() => Table.SelectedItems.Count != 0;
}
