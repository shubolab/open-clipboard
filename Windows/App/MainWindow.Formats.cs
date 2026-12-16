using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using OpenClipboard.Core;
using OpenClipboard.UI;

namespace OpenClipboard;

public partial class MainWindow
{
    internal void TakeFormat(Row row, bool copy, OutputFormat style) => Confirm(row, copy, format: style);

    private Func<bool> MenuValid(Row row)
    {
        int version = request;
        string group = filter;
        var selected = SelectionFor(row);
        var content = Page.Content;
        return () => !Busy && !writing && IsVisible && version == request && filter == group && Page.Content == content &&
            selected.SequenceEqual(SelectionFor(row)) && List.Items.Contains(row);
    }

    private void AddFormats(ContextMenu menu, Row row, Action<Action> run)
    {
        var selected = Multiple && List.SelectedItems.Contains(row) ? OrderedSelection().Select(r => r.Clip).ToArray() : [row.Clip];
        bool text = selected.All(c => c.Editable);
        bool files = selected.All(c => c.Kind == Kind.Files);
        if (!text && !files) return;

        MenuItem Submenu(bool copy)
        {
            var sub = new MenuItem { Header = copy ? "复制为" : "粘贴为" };
            void Add(OutputFormat format)
            {
                var option = new MenuItem { Header = TextOutput.Label(format), Tag = format };
                option.Click += (_, _) => run(() => TakeFormat(row, copy, format));
                sub.Items.Add(option);
            }
            void Populate(bool marked)
            {
                sub.Items.Clear();
                if (files) { Add(OutputFormat.Paths); return; }
                if (selected.All(c => c.Kind == Kind.Link)) Add(OutputFormat.Markdown);
                if (selected.All(c => c.Kind == Kind.Color)) { Add(OutputFormat.Hex); Add(OutputFormat.Rgb); }
                if (sub.Items.Count > 0) sub.Items.Add(new Separator());
                if (marked) Add(OutputFormat.RemoveMarkers);
                else { Add(OutputFormat.Numbered); Add(OutputFormat.Dash); Add(OutputFormat.Star); }
            }

            if (files || selected.Sum(c => (long)c.Text.Length) < 16384)
                Populate(!files && TextOutput.Marked(selected));
            else
            {
                sub.Items.Add(new MenuItem { Header = "正在检查列表格式…", IsEnabled = false });
                CancellationTokenSource? work = null;
                bool complete = false;
                sub.SubmenuOpened += async (_, _) =>
                {
                    if (complete || work != null) return;
                    using var source = work = new CancellationTokenSource();
                    var token = source.Token;
                    try
                    {
                        bool marked = await Task.Run(() => TextOutput.Marked(selected, token), token);
                        if (!token.IsCancellationRequested && menu.IsOpen) { Populate(marked); complete = true; }
                    }
                    catch (OperationCanceledException) { }
                    finally { if (work == source) work = null; }
                };
                menu.Closed += (_, _) => work?.Cancel();
            }
            return sub;
        }
        menu.Items.Add(Submenu(true));
        if (CanPaste) menu.Items.Add(Submenu(false));
    }

    private void KeyboardMenu()
    {
        if (Selected is not Row row || Busy || writing) return;
        List.ScrollIntoView(row);
        List.UpdateLayout();
        ShowMenu(row, null, true);
    }
}
