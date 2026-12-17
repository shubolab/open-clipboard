using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenClipboard.Core;
using OpenClipboard.Platform;
using OpenClipboard.UI;

namespace OpenClipboard.Tests;

internal static partial class Program
{
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void CheckUi(string path, SerialWorker worker, string[] options)
    {
        bool screenshots = options.Contains("--screenshots");
        var screen = new System.Drawing.Rectangle(-1920, -50, 1920, 1040);
        var size = new System.Drawing.Size(545, 920);
        var topLeft = new System.Drawing.Point(-1910, -40);
        var bottomRight = new System.Drawing.Point(-10, 980);
        var a = PanelPlacement.Calculate(screen, size, topLeft, true);
        var b = PanelPlacement.Calculate(screen, size, bottomRight, true);
        Check(screen.Contains(a) && a.Left > topLeft.X && a.Top > topLeft.Y, "mouse at left monitor origin");
        Check(screen.Contains(b) && b.Right < bottomRight.X && b.Bottom < bottomRight.Y, "flip near bottom right");
        Check(screen.Contains(PanelPlacement.Calculate(screen, new System.Drawing.Size(2500, 1500), topLeft, false)),
            "fit a smaller work area");
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/OpenClipboard;component/UI/HistoryList.xaml", UriKind.Relative)
        });
        Theme.Apply("Light");
        if (options.Contains("--keyboard"))
        {
            using var sandbox = History.Demo(Examples.Create(DateTime.Now));
            sandbox.Save(new Preferences { QuickKey = "Ctrl + Alt + Shift + V", QuickFromView = true, Paused = true });
            var host = new MainWindow(sandbox, worker)
            {
                Left = -22000, Top = -22000, ShowActivated = false, ShowInTaskbar = false,
                Width = 436, Height = 736, WindowStartupLocation = WindowStartupLocation.Manual
            };
            host.Show();
            WaitFor(() => host.List.Items.Count == 8 && host.List.IsHitTestVisible, "open keyboard panel");
            host.Shortcuts();
            CheckPanelRecording(host, (ShortcutPage)host.Page.Content, sandbox,
                name => RenderExample(host, name + (Words.IsChinese ? "" : "-en"), screenshots));
            host.Disconnect();
            host.Close();
            return;
        }
        if (options.Contains("--mac"))
        {
            CheckMacPanel(Path.Combine(path, "mac"), worker, screenshots);
            return;
        }
        if (options.Contains("--memory"))
        {
            CheckMemoryPanel(Path.Combine(path, "memory"), worker, screenshots);
            return;
        }
        if (options.Contains("--tray"))
        {
            CheckTrayOptions(Path.Combine(path, "tray"), worker, screenshots);
            return;
        }
        if (options.Contains("--recovery"))
        {
            CheckRecoveryPanel(Path.Combine(path, "recovery"), worker, screenshots);
            return;
        }
        if (options.Contains("--long"))
        {
            CheckLongPanel(worker, screenshots);
            return;
        }
        if (options.Contains("--word"))
        {
            CheckWordPaste(worker);
            return;
        }
        if (options.Contains("--inline"))
        {
            CheckInlinePanel(worker, screenshots);
            return;
        }
        if (options.Contains("--images"))
        {
            CheckImageGroupPanel(Path.Combine(path, "多页图片"), worker, screenshots);
            CheckImageSetPanel(Path.Combine(path, "图片组"), screenshots);
            return;
        }
        if (options.Contains("--selection"))
        {
            CheckSelectionStatus(worker, screenshots);
            return;
        }
        if (options.Contains("--pick-groups"))
        {
            CheckGroupPicker(worker, screenshots);
            if (!options.Contains("--english")) CheckBulkGroups(worker, screenshots);
            return;
        }
        if (options.Contains("--english"))
        {
            CheckEnglishUi(worker, screenshots);
            CheckGroupPicker(worker, screenshots);
            return;
        }
        if (options.Contains("--plist") || options.Contains("--colors"))
        {
            using var sandbox = History.Demo(Examples.Create(DateTime.Now));
            var host = new MainWindow(sandbox, worker)
            {
                Left = -22000, Top = -22000, ShowActivated = false, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            host.Show();
            if (options.Contains("--colors")) CheckAlphaPreview(host, screenshots);
            else CheckInspectorWindow(host, sandbox, screenshots, path);
            host.Hide();
            host.Disconnect();
            host.Close();
            return;
        }
        if (options.Contains("--thumbnails"))
        {
            CheckFileThumbnails(worker, screenshots);
            return;
        }
        if (options.Contains("--raster"))
        {
            CheckTiffPanel(Path.Combine(path, "tiff"), worker, screenshots);
            return;
        }
        if (options.Contains("--svg"))
        {
            CheckVectorPanel(Path.Combine(path, "vector"), worker, screenshots);
            return;
        }
        if (options.Contains("--raw"))
        {
            CheckRawExport(Path.Combine(path, "raw"), worker, screenshots);
            return;
        }
        if (options.Contains("--smart"))
        {
            CheckSmartEditor(worker, screenshots);
            CheckCalendar(worker);
            return;
        }
        if (options.Contains("--targets"))
        {
            CheckTargetOpener(path, worker);
            return;
        }
        if (options.Contains("--portable-ui"))
        {
            CheckPortableEditor(worker, screenshots);
            CheckPortableSheets(path, worker, screenshots);
            return;
        }
        if (options.Contains("--sources"))
        {
            CheckSourcePicker(worker, screenshots);
            return;
        }
        if (options.Contains("--metadata"))
        {
            CheckLiveMetadata(worker);
            return;
        }
        if (options.Contains("--transfers"))
        {
            CheckCoordinatedTransfers(path, worker, screenshots);
            return;
        }
        if (options.Contains("--quick-list"))
        {
            CheckQuickList(worker, screenshots);
            return;
        }
        if (options.Contains("--fonts"))
        {
            CheckDisplayFonts(worker, screenshots);
            return;
        }
        if (options.Contains("--layout-menu"))
        {
            CheckLayoutMenu(worker);
            return;
        }
        if (options.Contains("--grid-resize"))
        {
            CheckGridResize(worker);
            return;
        }
        if (options.Contains("--calendar"))
        {
            CheckCalendar(worker);
            return;
        }
        if (options.Contains("--groups"))
        {
            CheckExtraGroups(path, worker, screenshots);
            return;
        }
        if (options.Contains("--suspend"))
        {
            CheckSuspendedHistory(worker);
            CheckRecall(worker, screenshots);
            return;
        }
        if (options.Contains("--side"))
        {
            CheckFloatingSidebar(worker, screenshots);
            return;
        }
        if (options.Contains("--captions"))
        {
            CheckSearchCaptions(worker, screenshots);
            return;
        }
        if (options.Contains("--restart"))
        {
            CheckRestartPanel(path, worker, screenshots);
            return;
        }
        if (options.Contains("--cards"))
        {
            if (screenshots) Directory.CreateDirectory(".build/previews");
            CheckSourceIcons(worker, screenshots);
            return;
        }
        using (var demo = History.Demo(Examples.Demo(DateTime.Now)))
        {
            Check(demo.IsDemo && demo.Items.Length == 9 && demo.Settings.Paused, "memory-only example profile starts paused");
            Check(demo.Items.Last().Text.Length > TextSections.Size, "demo includes a multi-section note");
            demo.Clear();
        }
        using (var demo = History.Demo([])) Check(demo.Items.Length == 0, "fresh demo has no prior history");
        using var history = new History(path);
        var login = new LoginFixture();
        var panel = new MainWindow(history, worker, login: login)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();

        void Render(string name)
        {
            Pump();
            panel.UpdateLayout();
            if (!screenshots) return;
            var surface = panel.Surface;
            var bitmap = new RenderTargetBitmap((int)surface.ActualWidth, (int)surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            Directory.CreateDirectory(".build/previews");
            File.WriteAllBytes(".build/previews/" + name + ".png", Pictures.AsPng(bitmap));
        }

        Render("empty");
        Check(panel.Empty.IsVisible && panel.EmptyButton.IsVisible, "first launch");
        CheckIntroductionUi(panel, history, worker, Render);
        panel.AddSamples();
        WaitFor(() => panel.CanUndoSamples && panel.List.Items.Count == 8, "sample batch undo offered");
        if (options.Contains("--rich"))
        {
            CheckRichView(panel, history, worker, Render);
            CheckTextEditor(panel, history, screenshots);
            panel.Hide();
            panel.Disconnect();
            panel.Close();
            return;
        }
        panel.HandleAction("Delete", (Row)panel.List.Items[1]);
        WaitFor(() => panel.List.Items.Count == 7 && panel.ToastText.Text.Contains("已删除"), "separate deletion alongside sample undo");
        panel.UndoLast();
        WaitFor(() => panel.List.Items.Count == 8 && panel.ToastText.Text.Contains("已恢复") && panel.CanUndoSamples,
            "restore deletion before undoing a sample batch");
        panel.Settings();
        panel.ShowHistory();
        Check(panel.CanUndoSamples, "switching away from toast does not forget recently created samples");
        panel.UndoLast();
        WaitFor(() => panel.List.Items.Count == 0 && !panel.CanUndoSamples, "second undo removes this batch only");
        panel.AddSamples();
        worker.Run(() => true).Wait();
        Pump();
        panel.ShowHistory();
        Render("history");
        Check(panel.List.Items.Count == 8, "sample count");
        CheckExcludedAppsUi(panel, history, Render);
        Check(history.Settings.HideExtraGroups && panel.Tabs.Children.Count == 6, "first launch offers six tabs");
        ShowExtraGroups(panel, history, true);
        CheckSidebar(panel, history, worker, Render);
        CheckTransfer(panel, Render);
        CheckInspectorWindow(panel, history, screenshots, path);
        var first = (Row)panel.List.Items[0];
        Check(first.Clip.Pinned, "pinned sample");
        panel.MoveSelection(1, true);
        Render("multiple");
        Check(panel.Count.Text == "已选 2" && panel.List.SelectedItems.Count == 2, "keyboard range and selection status");
        var pair = panel.SelectionFor(first);
        Check(pair.Length == 2 && pair[0] == first.Clip.Id, "obtain visible order");
        panel.MoveSelection(-1, true);
        Check(panel.List.SelectedItems.Count == 1 && panel.List.SelectedIndex == 0, "contract range");
        panel.MoveSelection(1, false);
        panel.MoveSelection(-1, true);
        Check(panel.SelectionFor(first).SequenceEqual(pair), "bottom-up selection retains display order");
        if (((Row)panel.List.Items[2]).Clip.Kind == Kind.Image)
        {
            panel.MoveSelection(2, true);
            Render("picture-document");
            Check(!panel.MixedTools.IsVisible && panel.ImageTools.IsVisible && !panel.TakeTools.IsVisible &&
                panel.PastePictures.IsVisible && panel.PicturesVerb.Text == "合并复制图文" &&
                !panel.SavePictures.IsVisible && !panel.ChooseImage.IsVisible, "mixed selection offers document only");
            panel.MoveSelection(-2, true);
            Check(panel.TakeTools.IsVisible && !panel.MixedTools.IsVisible, "text range restores normal footer");
        }
        Check(panel.SelectionFor((Row)panel.List.Items[2]).Length == 1, "unselected quick action targets one item");
        panel.Refresh(first.Clip.Id);
        Check(panel.SelectionFor((Row)panel.List.Items[0]).SequenceEqual(pair), "restore group on refresh");
        panel.MoveSelection(-1, false);
        Check(panel.List.SelectedIndex == 0 && panel.List.SelectedItems.Count == 1, "bare arrow collapses range");
        panel.Refresh(pair[0], pair);
        Check(panel.List.SelectedItems.Count == 2 && panel.SelectionFor((Row)panel.List.Items[1]).SequenceEqual(pair),
            "restore the delivered range even if a double click collapsed the live selection");
        panel.Refresh(pair[0], [pair[0]]);
        Check(panel.List.SelectedItems.Count == 1, "numeric pick restores just the single delivered item");
        panel.UpdateLayout();
        first = (Row)panel.List.Items[0];
        Check(panel.List.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem, "visible row");
        panel.NumberVisibleRows();
        Render("quick");
        Check(first.Position == "1" && ((Row)panel.List.Items[7]).Position == "", "visible quick picks");
        panel.List.ScrollIntoView(panel.List.Items[7]);
        Render("scrolled");
        Check(first.Position == "" && ((Row)panel.List.Items[7]).Position != "", "quick picks after scroll");
        panel.List.Tag = null;
        panel.SwitchView(ViewMode.Grid);
        Render("grid");
        Check(panel.List.SelectedIndex == 0 && panel.CurrentView == ViewMode.Grid, "grid starts on first result");
        panel.Search.Focus();
        KeyDown(panel, Key.Down);
        Check(panel.List.SelectedIndex == 1, "first down enters the next item from search");
        KeyDown(panel, Key.Right);
        Check(panel.List.SelectedIndex == 2, "enter grid and advance right");
        KeyDown(panel, Key.Up);
        Check(panel.List.SelectedIndex == 0, "grid up advances a visual row");
        KeyDown(panel, Key.Down);
        Check(panel.List.SelectedIndex == 2, "grid down advances a visual row");
        KeyDown(panel, Key.Right);
        Check(panel.List.SelectedIndex == 3, "grid right advances a single cell");
        panel.NumberVisibleRows();
        Render("grid-quick");
        Check(((Row)panel.List.Items[0]).Position == "1" && ((Row)panel.List.Items[1]).Position == "2", "row-major grid quick pick numbers");
        panel.SwitchView(ViewMode.Compact);
        Render("compact");
        Check(((ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0)).ActualHeight < 62,
            "compact list uses shorter rows");
        var picture = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(2);
        var tile = (Border)picture.Template.FindName("Tile", picture);
        Check(tile.IsVisible && tile.ActualHeight <= 37 && tile.ActualWidth > 40, "compact keeps scaled thumbnail");
        Check(panel.List.SelectedIndex == 0 && panel.LayoutIcon.Kind == "Compact", "compact resets selection");
        panel.SwitchView(ViewMode.Rich);
        worker.Run(() => true).Wait();
        Pump();
        Check(history.Settings.ViewFor("All") == ViewMode.Rich && history.Settings.ViewFor("Image") == ViewMode.Grid &&
            history.Settings.ViewFor("Text") == ViewMode.Compact, "group-specific view choices");
        panel.Search.Text = "设计";
        Render("search");
        Check(panel.List.Items.Count == 1 && ((Row)panel.List.SelectedItem).Caption.Contains("设计"), "search");
        var longNote = string.Join("\r\n", Enumerable.Repeat("前面是第一段文字。", 60)) + "\r\n设计与视觉\r\n第二处设计稿";
        var row = new Row(Text(longNote).Item, ["设计"], DateTime.Now);
        panel.Detail(row, false);
        Render("match");
        var detail = (DetailPage)panel.Page.Content;
        Check(detail.Body.SelectedText == "设计" && detail.Body.VerticalOffset > 0, "preview scrolls to first match");
        Check(!detail.PasteRecord.IsVisible && detail.Commit.IsVisible, "no phantom paste in a standalone preview");
        detail.SetDestination("企业浏览器 · 编辑器窗口");
        panel.Width = 366;
        Render("paste-compact");
        Check(detail.Matches.IsVisible && !detail.Commit.IsVisible && detail.CopyRecord.IsVisible &&
            detail.PasteRecord.IsVisible && detail.PasteRecord.ActualWidth >= 64 &&
            detail.PasteRecord.ToolTip.ToString().Contains("企业浏览器") && detail.FindButton.ActualWidth > 30 &&
            detail.Matches.ActualWidth >= 65 && !detail.Length.IsVisible, "compact preview keeps controls without a lone ellipsis");
        bool Hit(Button button)
        {
            var point = button.TranslatePoint(new Point(button.ActualWidth * .75, button.ActualHeight / 2), detail);
            for (var hit = detail.InputHitTest(point) as Visual; hit != null; hit = VisualTreeHelper.GetParent(hit) as Visual)
                if (hit == button) return true;
            return false;
        }
        Check(detail.Matches.Children.OfType<Button>().All(Hit) && Hit(detail.Export) && Hit(detail.Share) &&
            Hit(detail.CopyRecord) && Hit(detail.FindButton), "compact preview tools and both match arrows accept clicks");
        detail.SetDestination(null);
        panel.Width = 436;
        Pump();
        Check(detail.Commit.IsVisible && !detail.PasteRecord.IsVisible && !detail.CopyRecord.IsVisible && detail.Length.IsVisible &&
            detail.Destination.Text.Length == 0, "drop stale destination and restore standalone copy");
        var actions = new DetailPage(row, false);
        int pasteClicks = 0, copyClicks = 0, shares = 0;
        actions.ShareRequested += () => ++shares;
        actions.Share.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        actions.PasteRequested += () => ++pasteClicks;
        actions.TakeRequested += (plain, copy) => { if (copy && !plain) ++copyClicks; };
        actions.SetDestination("记事本");
        actions.PasteRecord.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        actions.CopyRecord.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        actions.SetDestination(null);
        actions.PasteRecord.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(pasteClicks == 1 && copyClicks == 1 && shares == 1, "paste, share and original copy are distinct actions");
        var start = detail.Body.SelectionStart;
        KeyDown(panel, Key.F3);
        Check(detail.Body.SelectionStart > start && detail.Body.SelectedText == "设计", "preview next match");
        KeyDown(panel, Key.F3);
        Check(detail.Body.SelectionStart == start, "wrap next match");
        detail.Jump(true);
        Check(detail.Body.SelectionStart > start, "wrap previous match");
        Check(!detail.HasManualSelection, "auto-highlight does not hijack copy");
        detail.Body.Select(0, 1);
        Check(detail.HasManualSelection, "respect manually selected text");
        var boundary = new string('A', TextSections.Size - 1);
        foreach (string between in new[] { "\r\n", "🎨" })
        {
            string content = boundary + between + "尾";
            var parts = new TextSections(content, true);
            Check(parts.Count == 2 && parts.Slice(1) == between + "尾" && parts.Slice(0) + parts.Slice(1) == content,
                "no partial CRLF or surrogate between pages");
            Check(new TextSections(content, false).Slice(0) == content, "editor remains complete");
        }
        panel.Detail(new Row(Text(boundary + "设计" + boundary + "第二处设计").Item, ["设计"], DateTime.Now), false);
        Pump();
        detail = (DetailPage)panel.Page.Content;
        Check(detail.Body.SelectedText == "设计" && detail.Body.Text.Length == TextSections.Size + 1,
            "cross-boundary search extends page to contain the full match");
        KeyDown(panel, Key.F3);
        Check(detail.Body.SelectedText == "设计" && detail.Position.Text == "第 3 / 3 段", "skip page without a match");
        KeyDown(panel, Key.Left);
        Check(detail.Position.Text == "第 2 / 3 段", "left previews preceding segment");
        KeyDown(panel, Key.Right);
        Check(detail.Position.Text == "第 3 / 3 段", "right previews next segment");
        detail.Jump(true);
        Check(detail.Body.SelectedText == "设计" && detail.Position.Text == "第 1 / 3 段", "previous match crosses pages");
        detail.OpenFind();
        detail.FindBox.Text = "第二处";
        WaitFor(() => detail.Position.Text == "第 3 / 3 段" && detail.Body.SelectedText == "第二处",
            "local search crosses sections without changing history search");
        Check(panel.Search.Text == "设计" && detail.FindBox.IsKeyboardFocused, "local search keeps focus and outer terms");
        detail.FindBox.Text = "第二";
        detail.FindBox.Text = "不存在";
        WaitFor(() => detail.FindStatus.Text == "无匹配" && detail.Body.SelectionLength == 0, "stale matches cannot overwrite new search");
        detail.FindBox.Text = "设计";
        WaitFor(() => detail.Body.SelectedText == "设计" && detail.Position.Text == "第 1 / 3 段", "local match across segment boundary");
        KeyDown(panel, Key.Enter);
        WaitFor(() => detail.Position.Text == "第 3 / 3 段", "enter in local search advances without copying");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == detail && !detail.FindBar.IsVisible && panel.Search.Text == "设计",
            "first Escape closes only local find");
        detail.OpenFind();
        Render("find");
        panel.Detail(new Row(Text(string.Concat(Enumerable.Repeat("先收集灵感，再整理设计笔记。\r\n", 1200))).Item, ["设计"], DateTime.Now), false);
        Render("long-preview");
        panel.ShowHistory();
        panel.Search.Clear();
        var image = (Row)panel.List.Items[2];
        panel.Detail(image, false);
        worker.Run(() => true).Wait();
        Render("image");
        Check(panel.Page.Content is DetailPage { Picture.Source: not null }, "preview");
        KeyDown(panel, Key.Up);
        Pump();
        Check(panel.List.SelectedIndex == 1 && ((DetailPage)panel.Page.Content).ItemId ==
            ((Row)panel.List.SelectedItem).Clip.Id, "preview up follows results");
        KeyDown(panel, Key.Down);
        Pump();
        Check(panel.List.SelectedIndex == 2 && ((DetailPage)panel.Page.Content).ItemId == image.Clip.Id, "preview down to image");
        KeyDown(panel, Key.Space);
        Check(panel.Page.Content == null && panel.List.SelectedIndex == 2, "space toggles back on current row");
        panel.List.SelectedIndex = 0;
        var files = Clip.FromFiles([@"C:\设计\2026\日程.md", @"D:\草稿\2026 设计.pdf", @"D:\设计\2026\内容.pdf"], "explorer");
        var matched = new Row(files, ["设计", "2026"], DateTime.Now);
        Check(matched.Original.Contains("2026 设计.pdf"), "prefer filename match among paths with the same terms");
        panel.Detail(matched, false);
        Render("files");
        detail = (DetailPage)panel.Page.Content!;
        Check(detail.CurrentTarget == files.Paths[1] && detail.Body.Text == files.Paths[1] && detail.Position.Text.Contains("2 / 3"),
            "preview starts at best file");
        KeyDown(panel, Key.Right);
        Check(detail.CurrentTarget == files.Paths[2] && detail.Body.Text == files.Paths[2], "next file in original order");
        KeyDown(panel, Key.Left);
        Check(detail.CurrentTarget == files.Paths[1], "previous file");
        CheckTargetPicker(panel, Render);
        CheckFileUi(panel, path, history, worker, Render);
        panel.Detail(new Row(Text("https://example.org/docs\r\nhttps://example.org/notes").Item, ["notes"], DateTime.Now), false);
        Render("links");
        Check(((DetailPage)panel.Page.Content!).Body.Text.EndsWith("/notes"), "link group starts on matching URL");
        panel.Detail(new Row(Text("#7164E8").Item, [], DateTime.Now), false);
        Render("color");
        Check(panel.Page.Content is DetailPage { RgbCode.Text: "rgb(113, 100, 232)", ColorContainer.IsVisible: true }, "color values");
        var literal = Text("  06cEBa ").Item.WithColors(HexRecognition.IncludeBare);
        panel.Detail(new Row(literal, [], DateTime.Now), false);
        Render("color-bare");
        Check(panel.Page.Content is DetailPage { HexCode.Text: "#06CEBA", RgbCode.Text: "rgb(6, 206, 186)",
            Swatch.Background: SolidColorBrush { Color.R: 6, Color.G: 206, Color.B: 186 } } hex &&
            hex.Length.Text.Contains("06cEBa"), "bare hex displays a matching swatch and retains original spelling");
        CheckAlphaPreview(panel, screenshots);
        panel.ShowHistory();
        Theme.Apply("Dark");
        Render("dark");
        panel.Width = 366;
        panel.Height = 500;
        Render("narrow");
        var container = (ListBoxItem)panel.List.ItemContainerGenerator.ContainerFromIndex(0);
        Check(container.ActualWidth <= panel.List.ActualWidth - 30 && container.ActualWidth > 300, "fit narrow viewport");
        panel.Width = 436;
        panel.Height = 736;
        Theme.Apply("Light");
        CheckLoginUi(panel, login, Render);
        var settings = CheckSections(panel, history, Render);
        Check(panel.Page.Content == settings, "settings");
        WaitFor(() => settings.Locate.IsEnabled && settings.Added.Text == "0", "storage size and per-device usage");
        settings.Shortcut.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(panel.Page.Content is ShortcutPage, "open keyboard preferences");
        var keys = (ShortcutPage)panel.Page.Content;
        Render("shortcuts");
        var bind = keys.Actions.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<Button>())
            .Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "BindPlain");
        bind.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        keys.CaptureKey(ModifierKeys.Control, Key.C);
        Check(keys.Recording && keys.Tip.Text.Contains("受保护"), "recording refuses edit combinations");
        keys.CaptureBinding(HotKeys.Default);
        Check(keys.Recording && keys.Tip.Text.Contains("已用于"), "prevent assigned hotkey firing while recording");
        KeyDown(panel, Key.Escape);
        Check(!keys.Recording && panel.Page.Content == keys, "escape only cancels recording");
        bind.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        keys.CaptureKey(ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Shift, Key.V);
        WaitFor(() => history.Settings.QuickKey == "Ctrl + Alt + Shift + V", "save recorded keys");
        Pump();
        keys.Current.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => history.Settings.QuickFromView, "choose current group");
        Pump();
        keys = CheckPanelRecording(panel, keys, history, Render);
        keys.Ctrl.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => history.Settings.Numbers == NumberModifier.Control, "bind Ctrl to digits");
        Pump();
        panel.Width = 366;
        Render("shortcuts-small");
        panel.Width = 436;
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content is SettingsPage && ((SettingsPage)panel.Page.Content).KeyHelp.Text.Contains("Ctrl + 数字"),
            "settings reflect new shortcut");
        settings = (SettingsPage)panel.Page.Content;
        Pump();
        settings.SelectSection(SettingsSection.Privacy);
        Pump();
        settings.Exclusions.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var privacy = (PrivacyPage)panel.Page.Content;
        Render("privacy-empty");
        Check(privacy.Empty.IsVisible && privacy.Rules.Items.Count == 0, "empty rule list");
        privacy.Add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var exclusion = (ExclusionEditor)panel.Page.Content;
        Pump();
        Check(!exclusion.Commit.IsEnabled && !exclusion.Dirty, "empty pattern disabled");
        exclusion.Pattern.Text = new string('字', 342);
        Check(!exclusion.Commit.IsEnabled, "invalid UTF-8 length disabled");
        exclusion.TitleBox.Text = "内部资料";
        exclusion.Pattern.Text = "仅供团队";
        Render("exclusion");
        exclusion.Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules.Length == 1, "save keyword rule");
        panel.EditExclusion(Exclusion.Presets()[0]);
        ((ExclusionEditor)panel.Page.Content).Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules.Length == 2, "save suggested rule");
        panel.EditExclusion(Exclusion.Presets()[2].Toggle());
        ((ExclusionEditor)panel.Page.Content).Submit();
        WaitFor(() => panel.Page.Content is PrivacyPage && history.Settings.Rules.Length == 3, "save disabled rule");
        privacy = (PrivacyPage)panel.Page.Content;
        Render("privacy");
        Theme.Apply("Dark");
        panel.Workspace.IsEnabled = false;
        Render("privacy-dark-inactive");
        Check(privacy.Rules.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem { IsVisible: true, IsEnabled: false },
            "privacy rows remain visible behind a confirmation");
        panel.Workspace.IsEnabled = true;
        Theme.Apply("Light");
        Check(privacy.Count.Text == "已启用 2 / 3" && privacy.Rules.Items.Count == 3, "enabled summary");
        panel.Width = 366;
        panel.Height = 418;
        Render("privacy-small");
        Check(privacy.Rules.ActualHeight >= 100 && privacy.Test.IsVisible, "rule list fits minimum window");
        panel.Width = 436;
        panel.Height = 736;
        KeyDown(panel, Key.Escape);
        settings = (SettingsPage)panel.Page.Content;
        Check(settings.Privacy.Visibility == Visibility.Visible, "return to privacy after editing a rule");
        Pump();
        Check(settings.RuleCount.Text == "已启用 2 条" &&
            System.Windows.Automation.AutomationProperties.GetName(settings.Exclusions) == "内容排除规则" &&
            System.Windows.Automation.AutomationProperties.GetHelpText(settings.Exclusions) == "已启用 2 条",
            "rule summary is accessible in settings");
        settings.SelectSection(SettingsSection.Data);
        Pump();
        settings.Scroll.ScrollToEnd();
        Pump();
        settings.ResetData.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        WaitFor(() => panel.TransferHost.Content is TransferSheet { Apply.IsVisible: true }, "reset asks before clearing");
        KeyDown(panel, Key.Escape);
        WaitFor(() => panel.TransferHost.Content == null && panel.Page.Content == settings && history.Items.Length == 8,
            "cancel reset leaves history and page intact");
        panel.ShowHistory();
        panel.Detail(null, true);
        Render("editor");
        Check(panel.Page.Content is DetailPage { Editing: true }, "new text");
        var edit = (DetailPage)panel.Page.Content;
        const string draft = "第一版设计 • Draft\r\n第二版设计 • DRAFT\r\n🎯 第三版设计";
        edit.Body.Text = draft;
        edit.Body.Select(draft.IndexOf("设计", StringComparison.Ordinal), 2);
        edit.OpenFind(true);
        edit.ReplaceBox.Text = "草稿";
        Render("replace");
        Check(edit.ReplaceBox.IsKeyboardFocused && edit.FindBox.Text == "设计" && edit.ReplaceAll.IsEnabled, "use editor selection to find");
        edit.ReplaceAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(edit.Body.Text == draft.Replace("设计", "草稿") && edit.FindStatus.Text.Contains("3 处"), "replace all in editor");
        edit.Body.Undo();
        Check(edit.Body.Text == draft, "one undo reverses an entire replace-all");
        edit.FindBox.Text = "Draft";
        edit.ReplaceBox.Text = "初稿";
        edit.Replace.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(edit.Body.Text == draft.Replace("Draft", "初稿") && edit.Body.Text.Contains("DRAFT"), "exact single replace");
        edit.Body.Undo();
        Check(edit.Body.Text == draft, "single replacement can be undone");
        KeyDown(panel, Key.Escape);
        Check(panel.Page.Content == edit && !edit.ReplaceBar.IsVisible && edit.Body.Text == draft, "escape ends find without discarding edit");
        edit.Body.Clear();
        Check(TextEdits.ReplaceAll(new string('x', 513), "x", new string('y', 1024)).Count == -1, "oversized expansion rejected");
        Check(TextEdits.ReplaceAll("aabb", "a", "aa") == ("aaaabb", 2) &&
            TextEdits.ReplaceAll("🎯🎯Aa", "🎯", "") == ("Aa", 2), "literal substitution does not rescan inserted text");
        panel.ShowHistory();
        var original = ((Row)panel.List.Items[0]).Clip;
        panel.HandleAction("Title", (Row)panel.List.Items[0]);
        var titlePage = panel.Page.Content as TitlePage ?? throw new Exception("Title editor did not open");
        titlePage.Input.Text = "湖边见面时间";
        Render("title");
        KeyDown(panel, Key.Enter);
        WaitFor(() => panel.Page.Content == null && history.Get(original.Id).Item.Title == "湖边见面时间", "rename from keyboard");
        panel.Search.Text = "见面时间";
        Check(panel.List.Items.Count == 1 && ((Row)panel.List.SelectedItem).Clip.Text == original.Text,
            "title search leaves body unchanged");
        panel.Search.Clear();
        CheckGroupUi(panel, history, Render);
        CheckSmartEditor(worker, screenshots);
        CheckDatabaseUi(panel, history, screenshots);
        CheckPreviews(panel, history, screenshots);
        CheckRichView(panel, history, worker, Render);
        CheckTextEditor(panel, history, screenshots);
        panel.Hide();
        panel.Disconnect();
        panel.Close();
        var longText = Text(new string('a', 200) + "Café４２");
        Check(Results.Find([longText.Item], Filter.Text, "cafe42", DateTime.Now).Single().Caption.Contains("Café"), "match snippet");
        Check(Results.Find(history.Items, Filter.Pinned, "记事本", DateTime.Now).Length == 1, "pin and app search");
        Check(Results.Find(history.Items, Filter.Link, "github Edge", DateTime.Now).Length == 1, "multi-term search");
        CheckSourceIcons(worker, screenshots);
        CheckDemoLogin(worker);
        CheckRestartPanel(Path.Combine(path, "restart"), worker, screenshots);
        CheckQuickRules(worker, screenshots);
        CheckCapacityPanel(worker, screenshots);
        CheckBookmarkPanel(worker, screenshots);
        CheckTitlePanel(worker);
        CheckLiveMetadata(worker);
        CheckSourcePicker(worker, screenshots);
        CheckPortableEditor(worker, screenshots);
        CheckPortableSheets(path, worker, screenshots);
        CheckTargetOpener(path, worker);
        CheckFileLabels(worker, screenshots);
        CheckFileThumbnails(worker, screenshots);
        CheckFloatingSidebar(worker, screenshots);
        CheckSelectionStatus(worker, screenshots);
        CheckExtraGroups(Path.Combine(path, "groups"), worker, screenshots);
        CheckCalendar(worker);
        CheckGridResize(worker);
        CheckLayoutMenu(worker);
        CheckDisplayFonts(worker, screenshots);
        CheckQuickList(worker, screenshots);
        CheckCoordinatedTransfers(Path.Combine(path, "transfers"), worker, screenshots);
        CheckRawExport(Path.Combine(path, "raw"), worker, screenshots);
        CheckVectorPanel(Path.Combine(path, "vector"), worker, screenshots);
        CheckTiffPanel(Path.Combine(path, "tiff"), worker, screenshots);
        CheckSuspendedHistory(worker);
        CheckRecall(worker, screenshots);
        CheckSearchCaptions(worker, screenshots);
        CheckBulkGroups(worker, screenshots);
        CheckGroupPicker(worker, screenshots);
        CheckMany(history, worker);
        CheckLongPanel(worker, screenshots);
        CheckTrayOptions(Path.Combine(path, "tray"), worker, screenshots);
        CheckMemoryPanel(Path.Combine(path, "memory"), worker, screenshots);
        CheckMacPanel(Path.Combine(path, "mac"), worker, screenshots);
        CheckRecoveryPanel(Path.Combine(path, "recovery"), worker, screenshots);
        CheckInlinePanel(worker, screenshots);
        CheckImageGroupPanel(Path.Combine(path, "多页图片"), worker, screenshots);
        CheckImageSetPanel(Path.Combine(path, "图片组"), screenshots);
        CheckLinkPanel(Path.Combine(path, "条目链接"), screenshots);
    }

    private static void WaitFor(Func<bool> condition, string label)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < 4000)
        {
            Pump();
            System.Threading.Thread.Sleep(5);
        }
        Check(condition(), label);
    }

    private static void KeyDown(UIElement panel, Key key)
    {
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(panel), 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        panel.RaiseEvent(e);
        Check(e.Handled, "handled " + key + " with " + Keyboard.Modifiers + " by " + panel.GetType().Name);
    }

    private static void CheckMany(History history, SerialWorker worker)
    {
        history.AddSamples(Enumerable.Range(0, 290).Select(i => Text("设计稿第 " + i + " 版")));
        var panel = new MainWindow(history, worker)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -24000, Top = -24000, ShowActivated = false, ShowInTaskbar = false
        };
        panel.Show();
        WaitFor(() => panel.List.Items.Count == 298, "load history asynchronously");
        CheckLargeDatabase(panel, history);
        panel.SwitchView(ViewMode.Grid);
        WaitFor(() => panel.List.IsHitTestVisible && panel.List.Items.Count == 298, "large virtualized grid");
        panel.UpdateLayout();
        Check(panel.List.ItemContainerGenerator.ContainerFromIndex(0) != null &&
            panel.List.ItemContainerGenerator.ContainerFromIndex(250) == null, "only materialize nearby tiles");
        panel.MoveSelection(250, false);
        WaitFor(() => panel.List.ItemContainerGenerator.ContainerFromIndex(250) != null, "scroll far down grid");
        panel.Width = 815;
        Pump();
        Check(panel.List.SelectedIndex == 250 && panel.List.ItemContainerGenerator.ContainerFromIndex(250) != null,
            "resizing grid keeps selection visible");
        panel.NumberVisibleRows();
        Check(((Row)panel.List.Items[0]).Position == "", "offscreen grid item never gets a quick pick");
        panel.Height = 936;
        Pump();
        panel.NumberVisibleRows();
        var visible = panel.List.Items.Cast<Row>().Where(r => r.Position.Length > 0).ToArray();
        Check(visible.Length == 10 && visible[9].Position == "0" && visible[0].Position == "1",
            "ten quick picks with zero for the last visible cell");
        panel.Height = 736;
        panel.Search.Text = "github";
        WaitFor(() => panel.List.Items.Count == 1, "reduce virtualized grid to one");
        panel.Search.Clear();
        panel.SwitchView(ViewMode.Rich);
        WaitFor(() => panel.List.Items.Count == 298 && panel.List.IsHitTestVisible, "restore list virtualization");
        panel.List.Focus();
        KeyDown(panel, Key.End);
        Pump();
        Check(panel.List.SelectedIndex == 0, "end scrolls without moving selection");
        KeyDown(panel, Key.Home);
        Pump();
        Check(panel.List.SelectedIndex == 0, "home does not reselect");
        panel.Search.Text = "设计稿第";
        panel.MoveOrDefer(1);
        panel.MoveOrDefer(1, true);
        panel.MoveOrDefer(1, true);
        WaitFor(() => panel.List.SelectedItems.Count == 3, "shift selection while query is pending");
        var second = (Row)panel.List.Items[1];
        Check(panel.SelectionFor(second).SequenceEqual(panel.List.Items.Cast<Row>().Skip(1).Take(3).Select(r => r.Clip.Id)),
            "pending move and range anchor applied to fresh query");
        panel.Search.Text = "no match";
        panel.Search.Text = "设计稿第";
        KeyDown(panel, Key.Down);
        KeyDown(panel, Key.Space);
        WaitFor(() => panel.Page.Content is DetailPage, "preview after rapid query and down");
        Check(panel.List.SelectedIndex == 1 && ((DetailPage)panel.Page.Content).Body.Text == ((Row)panel.List.Items[1]).Clip.Text,
            "queued preview is new selection");
        panel.ShowHistory();
        panel.Search.Text = "设计稿第 6";
        KeyDown(panel, Key.Down);
        KeyDown(panel, Key.Space);
        panel.Search.Text = "github";
        WaitFor(() => panel.List.Items.Count == 1, "replacement query");
        Check(panel.Page.Content == null && panel.List.SelectedIndex == 0, "changed search cancels queued confirmation");
        KeyDown(panel, Key.Escape);
        WaitFor(() => panel.List.Items.Count == 298, "reset query");
        KeyDown(panel, Key.Escape);
        Check(!panel.IsVisible && panel.List.Items.Count == 0, "release rows while hidden");
        panel.Disconnect();
        panel.Close();
    }
}
