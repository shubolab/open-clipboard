using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenClipboard.UI;

internal enum EditorTool { History, Mode, Gap, Font, Styles, Color, Spring, Find, Save }

internal sealed class ToolChoice(EditorTool tool) : INotifyPropertyChanged
{
    internal EditorTool Tool { get; } = tool;
    private bool shown = tool != EditorTool.Gap, inTitle = tool == EditorTool.Save;
    public event PropertyChangedEventHandler? PropertyChanged;
    public bool Shown
    {
        get => shown;
        set { shown = value; PropertyChanged?.Invoke(this, new(nameof(Shown))); }
    }
    public bool InTitle
    {
        get => inTitle;
        set { inTitle = value; PropertyChanged?.Invoke(this, new(nameof(InTitle))); }
    }
    public Visibility IsSave => Tool == EditorTool.Save ? Visibility.Visible : Visibility.Collapsed;
    public string Help => Tool == EditorTool.Save ? Words.MoveTitleSave : Words.ArrangeTools;
    public string Caption => Tool switch
    {
        EditorTool.History => Words.UndoControls, EditorTool.Mode => Words.FormatSwitch,
        EditorTool.Font => Words.FontControls, EditorTool.Styles => Words.EmphasisControls,
        EditorTool.Color => Words.ColorControls, EditorTool.Find => Words.ToolFind,
        EditorTool.Gap => Words.FixedSpacing, EditorTool.Spring => Words.FlexibleSpacing,
        _ => Words.Save
    };
    public string Hint => Tool switch
    {
        EditorTool.History => "Ctrl + Z / Y", EditorTool.Find => "Ctrl + F", EditorTool.Save => "Ctrl + S",
        EditorTool.Styles or EditorTool.Color => Words.ToolRichOnly, _ => ""
    };
    internal ToolChoice Copy() => new(Tool) { Shown = Shown, InTitle = InTitle };
}

public partial class EditorToolPalette : UserControl
{
    private static ToolChoice[] Defaults() => Enum.GetValues(typeof(EditorTool)).Cast<EditorTool>()
        .Select(tool => new ToolChoice(tool)).ToArray();
    private ToolChoice[] saved = Defaults();
    private ToolChoice? dragged;
    internal ObservableCollection<ToolChoice> Items { get; } = [];
    internal event Action? Changed;
    internal event Action<bool>? Finished;

    public EditorToolPalette()
    {
        InitializeComponent();
        Order.ItemsSource = Items;
        LoadChoices(saved);
    }

    internal void Begin()
    {
        saved = Items.Select(item => item.Copy()).ToArray();
        FocusRow(0);
    }

    internal void Finish(bool keep)
    {
        if (dragged != null) Order.ReleaseMouseCapture();
        if (!keep) LoadChoices(saved);
        Finished?.Invoke(keep);
    }

    private void LoadChoices(ToolChoice[] choices)
    {
        Items.Clear();
        foreach (var item in choices) Items.Add(item.Copy());
        Changed?.Invoke();
    }

    private void FocusRow(int index)
    {
        Order.SelectedIndex = index;
        Order.ScrollIntoView(Items[index]);
        Order.UpdateLayout();
        if (Order.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem row) row.Focus();
    }

    private void OptionClicked(object sender, RoutedEventArgs e)
    {
        FocusRow(Items.IndexOf((ToolChoice)((FrameworkElement)sender).DataContext));
        Changed?.Invoke();
    }

    internal void Move(int from, int to)
    {
        if (from < 0 || to < 0 || to >= Items.Count || from == to) return;
        var item = Items[from];
        if (item.Tool == EditorTool.Save) item.InTitle = false;
        Items.Move(from, to);
        Changed?.Invoke();
        FocusRow(to);
    }

    private void MoveClicked(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        int index = Items.IndexOf((ToolChoice)button.DataContext);
        Move(index, index + (button.Tag as string == "1" ? 1 : -1));
    }

    private void StartGrip(object sender, MouseButtonEventArgs e)
    {
        var item = (ToolChoice)((FrameworkElement)sender).DataContext;
        FocusRow(Items.IndexOf(item));
        if (Order.CaptureMouse()) dragged = item;
        e.Handled = true;
    }

    private void MoveGrip(object sender, MouseEventArgs e)
    {
        if (dragged == null || !Order.IsMouseCaptured) return;
        if (e.LeftButton != MouseButtonState.Pressed) { Order.ReleaseMouseCapture(); return; }
        int from = Items.IndexOf(dragged);
        if (Order.ItemContainerGenerator.ContainerFromIndex(from) is not ListBoxItem row || row.ActualHeight <= 0) return;
        double cursor = e.GetPosition(row).Y;
        int delta = (int)Math.Floor(cursor / row.ActualHeight);
        Move(from, Math.Max(0, Math.Min(Items.Count - 1, from + delta)));
        e.Handled = true;
    }

    private void EndGrip(object sender, MouseButtonEventArgs e)
    {
        if (dragged == null) return;
        Order.ReleaseMouseCapture();
        e.Handled = true;
    }

    private void LostGrip(object sender, MouseEventArgs e)
    {
        if (!Order.IsMouseCaptured) dragged = null;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        int index = Order.SelectedIndex;
        if (key == Key.Escape) Finish(false);
        else if (!Order.IsKeyboardFocusWithin || index < 0) return;
        else if (key == Key.Enter) Finish(true);
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
            Move(index, index + (key == Key.Up ? -1 : 1));
        else if (Keyboard.Modifiers == ModifierKeys.None && key == Key.Space)
        {
            Items[index].Shown = !Items[index].Shown;
            Changed?.Invoke();
        }
        else if (Keyboard.Modifiers == ModifierKeys.None && key is Key.Left or Key.Right && Items[index].Tool == EditorTool.Save)
        {
            Items[index].InTitle = !Items[index].InTitle;
            Changed?.Invoke();
        }
        else return;
        e.Handled = true;
    }

    private void ResetClicked(object sender, RoutedEventArgs e) { LoadChoices(Defaults()); FocusRow(0); }
    private void DoneClicked(object sender, RoutedEventArgs e) => Finish(true);
    private void CancelClicked(object sender, RoutedEventArgs e) => Finish(false);
}
