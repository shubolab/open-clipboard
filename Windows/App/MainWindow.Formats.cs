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
        var active = SelectedId;
        var content = Page.Content;
        return () => !Busy && !writing && IsVisible && version == request && filter == group && Page.Content == content &&
            active == SelectedId && selected.SequenceEqual(SelectionFor(row)) && List.Items.Contains(row);
    }

    private void AddFormats(ContextMenu menu, Row row, Action<Action> run)
    {
        var selected = Multiple && List.SelectedItems.Contains(row) ? OrderedSelection().Select(r => r.Clip).ToArray() : [row.Clip];
        bool text = selected.All(c => c.Editable);
        bool files = selected.All(c => c.Kind == Kind.Files);
        if (!text && !files && selected.Length != 1) return;

        MenuItem Submenu(bool copy)
        {
            var sub = new MenuItem { Header = copy ? "复制为" : "粘贴为" };
            void Add(OutputFormat format)
            {
                var option = new MenuItem { Header = TextOutput.Label(format), Tag = format };
                if (format == OutputFormat.RecordLink)
                    option.ToolTip = history.IsDemo ? "只在示例空间中定位" : "仅供本机使用，打开后定位这条记录";
                option.Click += (_, _) => run(() => TakeFormat(row, copy, format));
                sub.Items.Add(option);
            }
            void Populate(bool marked)
            {
                sub.Items.Clear();
                if (copy && selected.Length == 1)
                {
                    Add(OutputFormat.RecordLink);
                    var share = new MenuItem { Header = "共享条目链接…", ToolTip = "链接只在这台电脑和当前空间有效" };
                    share.Click += (_, _) => run(() => ShareSelection(row, true));
                    sub.Items.Add(share);
                    if (text || files) sub.Items.Add(new Separator());
                }
                if (!text && !files) return;
                if (files) { Add(OutputFormat.Paths); return; }
                int initial = sub.Items.Count;
                if (selected.All(c => c.Kind == Kind.Link))
                {
                    Add(OutputFormat.Markdown);
                    if (selected.Any(c => c.Bookmarks.Length > 0)) Add(OutputFormat.WebAddresses);
                    if (selected.Any(c => c.Title.Length > 0 || c.Bookmarks.Any(b => b.Title.Length > 0))) Add(OutputFormat.WebTitles);
                }
                if (selected.All(c => c.Kind == Kind.Color)) { Add(OutputFormat.Hex); Add(OutputFormat.Rgb); }
                if (sub.Items.Count > initial) sub.Items.Add(new Separator());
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
        if (CanPaste && (text || files)) menu.Items.Add(Submenu(false));
    }

    private void KeyboardMenu()
    {
        if (Keyboard.FocusedElement is Button { Tag: string key } tab &&
            (tab.Parent == Tabs || tab.Parent == SideTabs) && visibleGroups.FirstOrDefault(g => g.Key == key) is { } group)
        {
            TabMenu(tab, group, true);
            return;
        }
        if (Selected is not Row row || Busy || writing) return;
        List.ScrollIntoView(row);
        List.UpdateLayout();
        ShowMenu(row, null, true);
    }
}
