using System.Windows;
using System.Windows.Controls;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

public partial class AiConfigOverlay : UserControl
{
    public AiConfigOverlay()
    {
        InitializeComponent();
        // Al entrar en la sección se vacían los campos de clave (nunca se rellenan con secretos guardados).
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                OpenRouterPasswordBox.Password = string.Empty;
                CustomServerPasswordBox.Password = string.Empty;
            }
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel oldVm) oldVm.PropertyChanged -= OnViewModelPropertyChanged;
            if (e.NewValue is MainViewModel newVm) newVm.PropertyChanged += OnViewModelPropertyChanged;
        };
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel vm) return;

        if (e.PropertyName == nameof(MainViewModel.ApiKeyInput) && string.IsNullOrEmpty(vm.ApiKeyInput)
                 && !string.IsNullOrEmpty(OpenRouterPasswordBox.Password))
        {
            OpenRouterPasswordBox.Password = string.Empty;
        }
        else if (e.PropertyName == nameof(MainViewModel.CustomServerApiKeyInput) && string.IsNullOrEmpty(vm.CustomServerApiKeyInput)
                 && !string.IsNullOrEmpty(CustomServerPasswordBox.Password))
        {
            CustomServerPasswordBox.Password = string.Empty;
        }
    }

    private void CustomServerPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is System.Windows.Controls.PasswordBox pb)
        {
            vm.CustomServerApiKeyInput = pb.Password;
        }
    }

    private void CustomServerRadio_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.SelectedAiConfigProvider = "CustomServer";
        }
    }

    private void OpenRouterPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm && sender is System.Windows.Controls.PasswordBox pb)
        {
            vm.ApiKeyInput = pb.Password;
        }
    }

    private void OpenRouterRadio_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
        {
            vm.SelectedAiConfigProvider = "OpenRouter";
        }
    }
}
