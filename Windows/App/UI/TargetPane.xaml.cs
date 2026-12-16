using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OpenClipboard.UI;

internal sealed class TargetRow(string name, string address, string description, int index, string[] terms)
{
    public string Name { get; } = name;
    public string Address { get; } = address;
    public string Number { get; } = (index + 1).ToString("00");
    public string Description { get; } = description;
    public string[] Terms { get; } = terms;
}

public sealed class TargetCaption : TextBlock
{
    private bool subtitle;
    public bool Subtitle
    {
        get => subtitle;
        set { subtitle = value; Render(DataContext as TargetRow); }
    }

    // Recycled templates can inherit a row before XAML sets Subtitle.
    public TargetCaption() => DataContextChanged += (_, e) => Render(e.NewValue as TargetRow);

    private void Render(TargetRow? row)
    {
        Inlines.Clear();
        if (row != null) CaptionBlock.HighlightText(this, Subtitle ? row.Address : row.Name, row.Terms);
    }
}

// Shared by the offline bookmark overview and the paged target chooser.
public partial class TargetPane : UserControl
{
    private readonly Action<int> display;
    private bool moving;
    private bool pending;

    internal TargetPane(TargetList targets, Action<int> change, bool picker = false)
    {
        display = change;
        InitializeComponent();
        if (picker)
        {
            System.Windows.Automation.AutomationProperties.SetName(Links, targets.Files ? Words.GroupFiles : Words.LinksInGroup);
            Links.IsTextSearchEnabled = false;
        }
        else Populate(targets, Enumerable.Range(0, targets.Count).ToArray(), []);
        Loaded += (_, _) => Reveal();
        // The selected item may have been fully on screen when the window
        // was wider, or just before the in-preview search bar appeared.
        Links.SizeChanged += (_, _) =>
        {
            if (pending) return;
            pending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                pending = false;
                if (IsVisible) Reveal();
            }));
        };
    }

    internal void Populate(TargetList targets, int[] indices, string[] terms)
    {
        moving = true;
        try
        {
            Links.ItemsSource = indices.Select(i =>
            {
                string name = targets.Label(i, terms), path = targets.Values[i];
                string note = targets.Description(i);
                string parent = targets.Files ? TargetList.Parent(path, name) : path;
                return new TargetRow(
                    targets.Files || terms.Length != 0 ? FileLabel.Trim(name, terms, 78, false) : name,
                    targets.Files || terms.Length != 0 ? FileLabel.Trim(parent.Length == 0 ? path : parent, terms, 88, true) : parent,
                    targets.Files ? $"{i + 1}. {path}" : $"{i + 1}. {targets.Names[i]}  ·  " +
                        (note == "" ? "" : note + "  ·  ") + path, i, terms);
            }).ToArray();
        }
        finally { moving = false; }
    }

    private void Reveal()
    {
        if (Links.SelectedItem == null) return;
        Links.ScrollIntoView(Links.SelectedItem);
        if (Links.IsKeyboardFocusWithin &&
            Links.ItemContainerGenerator.ContainerFromIndex(Links.SelectedIndex) is ListBoxItem row)
            row.Focus();
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (!moving && Links.SelectedIndex >= 0) display(Links.SelectedIndex);
    }

    internal void Highlight(int index)
    {
        moving = true;
        try
        {
            Links.SelectedIndex = index;
            Reveal();
        }
        finally { moving = false; }
    }
}
