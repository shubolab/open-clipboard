using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using OpenClipboard.Core;

namespace OpenClipboard.UI;

public partial class DetailPage : UserControl
{
    private readonly string initial;
    private readonly string[] terms;
    private readonly string fullText;
    private readonly TextSections sections;
    private readonly TargetList? targets;
    private int current;
    private bool autoSelected;
    internal FilePane? Local => FileHost.Content as FilePane;
    internal LinkPane? Overview => FileHost.Content as LinkPane;
    internal bool HasManualSelection => Local is { Document.IsKeyboardFocusWithin: true } pane
        ? pane.Document.SelectionLength > 0 : FormattedView ? !RichBody.Selection.IsEmpty : !autoSelected && Body.SelectionLength > 0;
    internal long? ItemId { get; }
    internal string? Digest { get; private set; }
    internal bool Paged => sections.Count > 1;
    internal bool Editing { get; }
    internal bool Dirty => Editing && Body.Text != initial;
    internal event Action<string>? Save;
    internal event Action? EditRequested;
    internal event Action<bool, bool>? TakeRequested;
    internal event Action? PasteRequested;
    internal event Action<OutputFormat>? ConvertRequested;
    internal event Action? ExportRequested;
    internal event Action? ShareRequested;
    internal event Action<string, bool>? OpenRequested;
    internal string? CurrentTarget => targets?.Values[current];

    internal void UpdateInfo(Row? row)
    {
        Summary.Visibility = row == null || (Local != null && ActualHeight < 376) ? Visibility.Collapsed : Visibility.Visible;
        Info.Text = row == null ? "" : row.Clip.Title == "" ? row.Meta : row.Clip.Title + "  ·  " + row.Meta;
        Info.ToolTip = Info.Text;
        When.Text = row?.Date ?? "";
        if (row != null) Local?.UpdateClip(row.Clip);
    }

    internal DetailPage(Row? row, bool editing, DetailPage? from = null)
    {
        InitializeComponent();
        ItemId = row?.Clip.Id;
        Digest = row?.Clip.Digest;
        Editing = editing;
        UpdateInfo(row);
        Body.IsReadOnly = !editing;
        if (!editing && row?.Targets is { Count: > 0 }) targets = row.Targets;
        sections = targets == null ? new TextSections(row?.Clip.Text ?? "", !editing) : new TextSections(targets.Preview());
        fullText = sections.Text;
        Paging.Visibility = Paged ? Visibility.Visible : Visibility.Collapsed;
        if (targets != null)
        {
            Address.Visibility = Visibility.Visible;
            AddressIcon.Kind = targets.Files ? "Files" : "Link";
            Open.Content = targets.Files ? "定位文件" : "浏览器打开";
        }
        else
        {
            PickerSymbol.Visibility = Visibility.Collapsed;
            PageChoice.IsHitTestVisible = false;
        }
        // Copy only view coordinates. A pinned window must not hold onto the
        // original inspector or its parent after it has been closed.
        bool resume = !editing && from != null && from.ItemId == ItemId && from.Digest == Digest;
        if (targets is { Files: true } or { Count: > 1 })
        {
            FileHost.Content = targets.Files ? new FilePane(resume && from!.Local?.EnabledForGroup == true,
                resume && from!.Local?.SnapshotOnly == true, resume ? from!.Local?.Pdf.Position ?? 0 : 0) :
                new LinkPane(targets, index => Display(index));
            FileHost.Visibility = Visibility.Visible;
            FileRow.Height = new GridLength(1, GridUnitType.Star);
            PathRow.Height = GridLength.Auto;
            SizeChanged += (_, _) => FitFileView();
            FindBar.IsVisibleChanged += (_, _) => FitFileView();
            Body.MaxHeight = 64;
            Body.FontSize = 13;
            Body.Padding = new Thickness(11, 8, 11, 8);
            FindHint.Text = targets.Files ? "在路径中查找" : "在标题和网址中查找";
            FindButton.ToolTip = FindHint.Text + "  Ctrl+F";
        }
        int start = resume ? from!.Body.SelectionStart : 0;
        int length = resume ? from!.Body.SelectionLength : 0;
        double offset = resume ? from!.Body.VerticalOffset : 0;
        bool automatic = resume && from!.autoSelected;
        if (resume)
        {
            useStyle = from!.formatted == null || from.FormattedView;
            if (from.FormattedView)
                (resumeStart, resumeLength) = RichFlow.Selection(from.RichBody, from.formatted!.Text.Length);
            int page = from.current;
            Display(page, sections.Start(page) + start + length);
            Matches.Visibility = from.Matches.Visibility;
        }
        else Display(targets?.Best ?? 0);
        Body.SelectionChanged += (_, _) => autoSelected = false;
        initial = Body.Text;
        terms = !editing && row != null ? row.Terms : [];
        Commit.Content = editing ? "保存" : "复制";
        Commit.ToolTip = editing ? "Ctrl + Enter" : "按原格式复制整条记录";
        if (editing && row?.Clip.HasFormatting == true) Info.Text = "修改后将保存为纯文本";
        Edit.Visibility = !editing && row?.Clip.Editable == true ? Visibility.Visible : Visibility.Collapsed;
        Share.Visibility = Export.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        UpdateLength();
        if (!editing && row?.Clip.Kind == Kind.Color)
        {
            ColorContainer.Visibility = Visibility.Visible;
            Swatch.Background = row.Swatch;
            HexCode.Text = TextOutput.Hex(row.Clip.Text);
            RgbCode.Text = TextOutput.Rgb(row.Clip.Text);
            Body.Visibility = Visibility.Collapsed;
            Length.Text = "原文  " + row.Clip.Text.Trim();
        }
        if (row?.Thumbnail != null)
        {
            ImageContainer.Visibility = Visibility.Visible;
            Edit.Visibility = Visibility.Visible;
            Edit.Content = "标记";
            Edit.ToolTip = "标记图片  Ctrl+E";
            UpdateImage(row);
            Body.Visibility = Visibility.Collapsed;
        }
        if (!editing && row?.Clip.Kind == Kind.Pdf)
            SetDocument(row.Clip, resume ? from!.Pdf?.Position ?? 0 : 0);
        FindButton.Visibility = Body.Visibility;
        if (editing)
        {
            FindHint.Text = "查找（区分大小写）";
            FindBox.ToolTip = "查找及替换区分大小写";
            FindButton.ToolTip = "查找与替换  Ctrl+H";
        }
        if (resume && from!.FindBar.IsVisible)
        {
            FindBox.Text = from.FindBox.Text;
            FindBar.Visibility = Visibility.Visible;
            FindStatus.Text = from.FindStatus.Text;
        }
        SizeChanged += (_, _) => FitActions();
        // Keep the residual column in layout so growing the window can bring
        // the count back without an ellipsis squeezed between two buttons.
        Length.SizeChanged += (_, _) => Length.Visibility = Length.ActualWidth < 48 ? Visibility.Hidden : Visibility.Visible;
        Matches.IsVisibleChanged += (_, _) => FitActions();
        Unloaded += (_, _) => ++findVersion;
        Loaded += (_, _) =>
        {
            if (Body.IsVisible) Body.Focus();
            else { Focusable = true; Focus(); }
            if (Editing) Body.CaretIndex = Body.Text.Length;
            else if (resume)
            {
                Body.Select(start, length);
                autoSelected = automatic;
                Body.ScrollToVerticalOffset(offset);
            }
            else Jump(false);
        };
    }

    // Only the temporary history panel has a destination. Detached previews
    // and database details always keep their original single copy button.
    private string? targetName;

    internal void SetDestination(string? name)
    {
        if (Editing) return;
        targetName = name;
        bool paste = name != null;
        PasteRecord.Visibility = CopyRecord.Visibility = paste ? Visibility.Visible : Visibility.Collapsed;
        Commit.Visibility = paste ? Visibility.Collapsed : Visibility.Visible;
        PasteRecord.ToolTip = paste ? "粘贴至 " + name + "  Enter" : null;
        System.Windows.Automation.AutomationProperties.SetName(PasteRecord, paste ? "粘贴至 " + name : "");
        FitActions();
    }

    private void ShareClicked(object sender, RoutedEventArgs e) => ShareRequested?.Invoke();

    private void FitActions()
    {
        // In a compact window favor actions over metadata. The arrows for
        // search hits can coexist with both paste and share at minimum width.
        if (Editing) return;
        bool tight = ActualWidth < 414 && Matches.IsVisible;
        var gap = new Thickness(0, 0, tight ? 4 : 8, 0);
        Edit.Margin = Matches.Margin = gap;
        Edit.Padding = new Thickness(tight ? 8 : 13, 0, tight ? 8 : 13, 0);
        foreach (var button in new[] { CopyRecord, Share, Export, FindButton })
        {
            button.Margin = gap;
            button.Width = tight ? 32 : 35;
            button.Padding = new Thickness(tight ? 6 : 9, 0, tight ? 6 : 9, 0);
        }
        if (targetName == null) { Destination.Text = ""; return; }
        double icon = tight ? 36 : 43;
        double available = ActualWidth - 32 - (Matches.IsVisible ? 66 + gap.Right : 0) -
            (Edit.Visibility == Visibility.Visible ? tight ? 48 : 60 : 0) -
            (FindButton.Visibility == Visibility.Visible ? icon : 0) - 3 * icon;
        Destination.MaxWidth = Math.Max(46, Math.Min(174, available - 25));
        Destination.Text = Destination.MaxWidth < 85 ? "粘贴" : "粘贴至 " + targetName;
    }

    private void PasteClicked(object sender, RoutedEventArgs e)
    {
        if (targetName != null) PasteRequested?.Invoke();
    }

    private void FitFileView()
    {
        bool small = ActualHeight < 376;
        bool tiny = ActualHeight < (FindBar.IsVisible ? 312 : 262);
        Summary.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
        Paging.Margin = Address.Margin = new Thickness(0, 0, 0, small ? 4 : 10);
        Address.Padding = small ? new Thickness(8, 3, 8, 3) : new Thickness(12);
        Address.Visibility = tiny ? Visibility.Collapsed : Visibility.Visible;
        Body.MaxHeight = Overview != null ? (small ? 58 : 84) : small ? 36 : 64;
        Body.ToolTip = small ? CurrentTarget : null;
        FileHost.Margin = new Thickness(0, small ? 4 : 9, 0, 0);
    }

    internal void ShowImage(ImageSource image) => Picture.Source = image;

    internal void UpdateImage(Row row)
    {
        Digest = row.Clip.Digest;
        Length.Text = row.Original;
        Picture.Source = row.Thumbnail;
    }

    private void Previous(object sender, RoutedEventArgs e) => Jump(true);
    private void Next(object sender, RoutedEventArgs e) => Jump(false);

    internal void Jump(bool previous)
    {
        if (FindBar.IsVisible) { FindLocal(previous, false); return; }
        if (terms.Length == 0) return;
        ViewStyles(false);
        if (!Body.IsVisible) return;
        int start = sections.Start(current) + (previous ? Body.SelectionStart - 1 : Body.SelectionStart + Body.SelectionLength);
        ShowHit(Results.Match(fullText, terms, start, previous));
    }

    private void ShowHit((int Start, int Length) match)
    {
        if (match.Start < 0) return;
        int page = Editing ? 0 : sections.SectionAt(match.Start);
        if (!Editing && (page != current || match.Start + match.Length > sections.Start(current) + Body.Text.Length))
            Display(page, match.Start + match.Length);
        if (!FindBar.IsVisible) { Matches.Visibility = Visibility.Visible; Body.Focus(); }
        var local = match.Start - sections.Start(current);
        Body.Select(local, match.Length);
        autoSelected = true;
        Body.UpdateLayout();
        int line = Body.GetLineIndexFromCharacterIndex(local);
        if (line >= 0) Body.ScrollToLine(Math.Max(0, line - 2));
    }

    private void Display(int page, int through = 0)
    {
        current = Math.Max(0, Math.Min(page, sections.Count - 1));
        Position.Text = $"第 {current + 1} / {sections.Count} " + (targets == null ? "段" : "项");
        if (targets != null)
        {
            ResourceName.Text = targets.Files ? targets.Names[current] : new Uri(targets.Values[current]).Host;
            ResourceName.ToolTip = FileLabel.Tip(sections.Slice(current, 0));
            Overview?.Highlight(current);
            Local?.Target(targets.Values[current], current);
            if (Local != null && ActualHeight < 376) Body.ToolTip = CurrentTarget;
        }
        Body.Text = sections.Slice(current, through);
        Body.Select(0, 0);
        Body.ScrollToHome();
    }
    internal void Flip(int delta)
    {
        if (current + delta >= 0 && current + delta < sections.Count) Display(current + delta);
    }
    private void GoToStart(object sender, RoutedEventArgs e) => Display(0);
    private void GoBack(object sender, RoutedEventArgs e) => Flip(-1);
    private void GoNext(object sender, RoutedEventArgs e) => Flip(1);
    private void GoToEnd(object sender, RoutedEventArgs e) => Display(sections.Count - 1);

    private void ChoosePage(object sender, RoutedEventArgs e) => ChooseTarget();
    internal void ChooseTarget(bool open = false, int? page = null)
    {
        if (targets == null) return;
        if (targets.Count == 1) { if (open) OpenTarget(); return; }
        int start = page ?? current / 50 * 50;
        var menu = new ContextMenu { PlacementTarget = PageChoice, Placement = PlacementMode.Bottom };
        void More(string label, int offset)
        {
            var item = new MenuItem { Header = label };
            item.Click += (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsVisible) ChooseTarget(open, offset);
            }));
            menu.Items.Add(item);
        }
        if (start > 0) More("上一页", start - 50);
        for (int i = start; i < Math.Min(start + 50, targets.Count); ++i)
        {
            int index = i;
            var block = new StackPanel { Width = 254 };
            block.Children.Add(new TextBlock { Text = $"{i + 1}.   {targets.Names[i]}", TextTrimming = TextTrimming.CharacterEllipsis });
            var context = targets.Files ? FileLabel.Trim(TargetList.Parent(targets.Values[i], targets.Names[i]), terms, 32, tail: true)
                : targets.Values[i];
            var sub = new TextBlock { Text = context, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
            sub.SetResourceReference(ForegroundProperty, "Muted");
            block.Children.Add(sub);
            var item = new MenuItem { Header = block, InputGestureText = i == current ? "✓" : "", ToolTip = FileLabel.Tip(targets.Values[i]) };
            item.Click += (_, _) => { Display(index); if (open) OpenTarget(); };
            if (current == i || (current < start || current >= start + 50) && i == start)
                menu.Opened += (_, _) => item.Focus();
            menu.Items.Add(item);
        }
        if (start + 50 < targets.Count) More("下一页", start + 50);
        menu.IsOpen = true;
    }

    internal void OpenTarget()
    {
        if (targets != null) OpenRequested?.Invoke(targets.Values[current], targets.Files);
    }
    internal void ExportItem() => ExportRequested?.Invoke();
    private void OpenClicked(object sender, RoutedEventArgs e) => OpenTarget();
    private void ExportClicked(object sender, RoutedEventArgs e) => ExportItem();
    private void HexClicked(object sender, RoutedEventArgs e) => ConvertRequested?.Invoke(OutputFormat.Hex);
    private void RgbClicked(object sender, RoutedEventArgs e) => ConvertRequested?.Invoke(OutputFormat.Rgb);

    private void Changed(object sender, TextChangedEventArgs e)
    {
        if (Editing && FindBar.IsVisible) { ++findVersion; FindStatus.Text = ""; }
        if (IsInitialized) UpdateLength();
    }

    private void UpdateLength()
    {
        Hint.Visibility = Editing && Body.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Length.Text = targets is { Count: > 1 } ? "整组复制" :
            $"{(Editing ? Body.Text.Length : fullText.Length):N0} 字符" + (Editing ? "   ·   Ctrl + Enter 保存" : "");
        Commit.IsEnabled = !Editing || !string.IsNullOrWhiteSpace(Body.Text);
    }

    private void EditClicked(object sender, RoutedEventArgs e) => EditRequested?.Invoke();
    private void SubmitClicked(object sender, RoutedEventArgs e)
    {
        if (Editing) Submit();
        else Take(false, copy: true);
    }
    internal void Submit() { if (Commit.IsEnabled) Save?.Invoke(Body.Text); }
    internal void Take(bool plain, bool copy = false) => TakeRequested?.Invoke(plain, copy);
    internal void EditItem() => EditRequested?.Invoke();
}
