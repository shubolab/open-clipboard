using System.Windows;
using System.Windows.Controls;

namespace OpenClipboard.UI;

public partial class HistoryList : ResourceDictionary
{
    private void ActionClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: Row row, Tag: string action } button && Window.GetWindow(button) is MainWindow panel)
        {
            args.Handled = true;
            panel.HandleAction(action, row, button);
        }
    }
}
