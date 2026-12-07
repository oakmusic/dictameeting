using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

/// <summary>
/// Pantalla de inicio «Reuniones»: lista agrupada por fecha, búsqueda y botón «Nueva reunión ▾».
/// </summary>
public partial class MeetingsHomeView : UserControl
{
    public MeetingsHomeView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private static MeetingHistoryItemViewModel? RowOf(object sender) =>
        (sender as FrameworkElement)?.DataContext as MeetingHistoryItemViewModel;

    private void NewMeetingMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.ContextMenu != null)
        {
            element.ContextMenu.PlacementTarget = element;
            element.ContextMenu.Placement = PlacementMode.Bottom;
            element.ContextMenu.DataContext = DataContext;
            element.ContextMenu.IsOpen = true;
        }
    }

    private void MoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement button) return;

        var menu = (ContextMenu)FindResource("MeetingRowMenu");
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.DataContext = button.DataContext;
        menu.IsOpen = true;
    }

    private void SearchBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel != null)
        {
            ViewModel.HistorySearchQuery = string.Empty;
            e.Handled = true;
        }
    }

    private void OpenRow_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.OpenMeetingCommand.Execute(row);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.OpenHistoricalMeetingFolderCommand.Execute(row);
    }

    private void ExportMarkdown_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.ExportHistoricalMarkdownCommand.Execute(row);
    }

    private void ExportText_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.ExportHistoricalPlainTextCommand.Execute(row);
    }

    private void ExportJson_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.ExportHistoricalJsonCommand.Execute(row);
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) ViewModel?.PromptDeleteMeetingCommand.Execute(row);
    }
}
