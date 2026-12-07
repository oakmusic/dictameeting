using System.Windows;
using System.Windows.Controls;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

public partial class ImportTranscriptDialog : UserControl
{
    public ImportTranscriptDialog()
    {
        InitializeComponent();
    }

    private void TranscriptDropZone_DragLeave(object sender, DragEventArgs e)
    {
        if (TranscriptDropBorder != null)
        {
            TranscriptDropBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
            TranscriptDropBorder.Background = (System.Windows.Media.Brush)FindResource("BgInputBrush");
        }
    }

    private void TranscriptDropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            if (TranscriptDropBorder != null)
            {
                TranscriptDropBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderFocusBrush");
                TranscriptDropBorder.Background = (System.Windows.Media.Brush)FindResource("AccentLightBrush");
            }
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void TranscriptDropZone_Drop(object sender, DragEventArgs e)
    {
        if (TranscriptDropBorder != null)
        {
            TranscriptDropBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
            TranscriptDropBorder.Background = (System.Windows.Media.Brush)FindResource("BgInputBrush");
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                if (DataContext is MainViewModel vm)
                {
                    vm.HandleDroppedTranscriptFile(files[0]);
                }
            }
            e.Handled = true;
        }
    }

    private void TranscriptDropZone_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.HasSelectedImportTranscriptFile)
        {
            vm.BrowseTranscriptFileCommand.Execute(null);
        }
    }
}
