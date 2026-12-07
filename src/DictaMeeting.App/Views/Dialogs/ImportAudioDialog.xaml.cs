using System.Windows;
using System.Windows.Controls;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

public partial class ImportAudioDialog : UserControl
{
    public ImportAudioDialog()
    {
        InitializeComponent();
    }

    private void AudioDropZone_DragLeave(object sender, DragEventArgs e)
    {
        if (AudioDropBorder != null)
        {
            AudioDropBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
            AudioDropBorder.Background = (System.Windows.Media.Brush)FindResource("BgInputBrush");
        }
    }

    private void AudioDropZone_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            if (AudioDropBorder != null)
            {
                AudioDropBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderFocusBrush");
                AudioDropBorder.Background = (System.Windows.Media.Brush)FindResource("AccentLightBrush");
            }
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void AudioDropZone_Drop(object sender, DragEventArgs e)
    {
        if (AudioDropBorder != null)
        {
            AudioDropBorder.BorderBrush = (System.Windows.Media.Brush)FindResource("BorderSubtleBrush");
            AudioDropBorder.Background = (System.Windows.Media.Brush)FindResource("BgInputBrush");
        }

        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            var files = (string[])e.Data.GetData(DataFormats.FileDrop);
            if (files != null && files.Length > 0)
            {
                if (DataContext is MainViewModel vm)
                {
                    vm.HandleDroppedAudioFile(files[0]);
                }
            }
            e.Handled = true;
        }
    }

    private void AudioDropZone_MouseLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is MainViewModel vm && !vm.HasSelectedImportAudioFile)
        {
            vm.BrowseAudioFileCommand.Execute(null);
        }
    }
}
