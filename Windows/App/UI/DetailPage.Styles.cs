using System;
using System.Windows;
using System.Windows.Input;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class DetailPage
{
    private StyledText? formatted;
    private bool useStyle = true;
    private int resumeStart, resumeLength;

    internal void BindContent(MainWindow panel, Row row)
    {
        if (!Editing && row.Clip.Kind == Kind.Pdf) { BindDocument(panel, row.Clip); return; }
        if (!Editing && targets is { Files: false, Count: 1 }) BindWeb(panel);
        Local?.Bind(panel, row.Clip);
        if (Editing || !row.Clip.HasFormatting || Paged || targets != null || !row.Clip.Editable ||
            row.Clip.Kind == Kind.Color) return;
        RichBody.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,
            async (_, e) =>
            {
                e.Handled = true;
                if (formatted == null || RichBody.Selection.IsEmpty) return;
                try
                {
                    var (start, length) = RichFlow.Selection(RichBody, formatted.Text.Length);
                    if (length == 0) return;
                    await panel.CopyFragment(formatted.Slice(start, length), () => false);
                    if (IsVisible) Length.Text = $"已复制 {length:N0} 字符";
                }
                catch (Exception error) { if (IsVisible) Length.Text = MainWindow.FailureMessage(error); }
            }, (_, e) => { e.CanExecute = !RichBody.Selection.IsEmpty; e.Handled = true; }));
        Loaded += Load;

        async void Load(object sender, RoutedEventArgs e)
        {
            Loaded -= Load;
            try
            {
                var content = await panel.ReadStyles(row.Clip);
                if (!IsLoaded || !content.Styled || Digest != row.Clip.Digest) return;
                formatted = content.WindowsLines();
                RichFlow.Show(RichBody, formatted);
                ViewChoice.Visibility = Visibility.Visible;
                if (useStyle && terms.Length == 0 && !FindBar.IsVisible && !HasManualSelection)
                {
                    ViewStyles(true);
                    if (resumeLength > 0) new RichFlow.Layout(RichBody).Select(RichBody, resumeStart, resumeLength);
                }
            }
            catch (Exception error) { if (IsVisible) Info.ToolTip = MainWindow.FailureMessage(error); }
        }
    }

    private void SwitchStyle(object sender, RoutedEventArgs e) => ViewStyles(!FormattedView);

    private bool FormattedView => RichCard.Visibility == Visibility.Visible;

    private void ViewStyles(bool display)
    {
        if (formatted == null || display == FormattedView) return;
        bool focus = RichBody.IsKeyboardFocusWithin || Body.IsKeyboardFocusWithin || ViewChoice.IsKeyboardFocusWithin;
        if (display && FindBar.IsVisible) CloseFind();
        if (display) new RichFlow.Layout(RichBody).Select(RichBody, Body.SelectionStart, Body.SelectionLength);
        else
        {
            var (start, length) = RichFlow.Selection(RichBody, Body.Text.Length);
            Body.Select(start, length);
        }
        autoSelected = false;
        Body.Visibility = display ? Visibility.Collapsed : Visibility.Visible;
        RichCard.Visibility = display ? Visibility.Visible : Visibility.Collapsed;
        ViewChoice.Content = display ? "显示纯文本" : "显示格式";
        ViewChoice.ToolTip = display ? "切换为纯文本视图，不会修改记录" : "离线预览常见文字样式";
        if (focus)
        {
            if (display) RichBody.Focus();
            else Body.Focus();
        }
    }
}
