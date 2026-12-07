using System.Windows;
using System.Windows.Controls;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

public partial class VocabularyOverlay : UserControl
{
    public VocabularyOverlay()
    {
        InitializeComponent();
        IsVisibleChanged += VocabularyModal_IsVisibleChanged;
    }

    private void VocabularyModal_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                VocabularyNewWordTextBox.Focus();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void VocabularyTextBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter && DataContext is MainViewModel vm)
        {
            if (vm.VocabularyManager.AddOrUpdateTermCommand.CanExecute(null))
            {
                vm.VocabularyManager.AddOrUpdateTermCommand.Execute(null);
            }
            VocabularyNewWordTextBox.Focus();
            e.Handled = true;
        }
    }
}
