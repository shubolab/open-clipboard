using System;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Threading;

namespace OpenClipboard.UI;

// An offline list of addresses. Selection only changes the local preview.
public partial class LinkPane : UserControl
{
    private readonly Action<int> display;
    private bool moving;
    private bool pending;

    internal LinkPane(TargetList targets, Action<int> change)
    {
        display = change;
        InitializeComponent();
        Links.ItemsSource = targets.Values.Select((address, index) => new
        {
            Name = targets.Names[index], Number = (index + 1).ToString("00"), Address = address,
            Description = $"{index + 1}. {targets.Names[index]}  ·  {address}"
        }).ToArray();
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
