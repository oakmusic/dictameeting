using System.Windows;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

/// <summary>
/// Diálogo de confirmación propio de la aplicación: los botones llevan el verbo de lo que hacen
/// y el diálogo pertenece a la ventana principal (se centra en ella y se cierra con ella).
/// </summary>
public partial class ConfirmDialogWindow : Window
{
    private ConfirmResult _result = ConfirmResult.Cancel;

    private ConfirmDialogWindow(ConfirmRequest request)
    {
        InitializeComponent();
        Title = request.Title;
        TitleText.Text = request.Title;
        MessageText.Text = request.Message;
        ConfirmButton.Content = request.ConfirmText;
        CancelButton.Content = request.CancelText;

        if (!string.IsNullOrWhiteSpace(request.AlternativeText))
        {
            AlternativeButton.Content = request.AlternativeText;
            AlternativeButton.Visibility = Visibility.Visible;
        }

        if (request.Destructive)
        {
            ConfirmButton.Style = (Style)FindResource("DangerButton");
            // En acciones que no se pueden deshacer, el foco empieza en «Cancelar»
            CancelButton.IsDefault = true;
            Loaded += (_, _) => CancelButton.Focus();
        }
        else
        {
            ConfirmButton.IsDefault = true;
            Loaded += (_, _) => ConfirmButton.Focus();
        }
    }

    /// <summary>Muestra la confirmación sobre la ventana principal y devuelve la elección.</summary>
    public static ConfirmResult Ask(ConfirmRequest request)
    {
        var app = Application.Current;
        if (app == null) return ConfirmResult.Cancel;

        var dialog = new ConfirmDialogWindow(request);
        var owner = app.MainWindow;
        if (owner is { IsLoaded: true } && !ReferenceEquals(owner, dialog))
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.ShowDialog();
        return dialog._result;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        _result = ConfirmResult.Confirm;
        DialogResult = true;
    }

    private void Alternative_Click(object sender, RoutedEventArgs e)
    {
        _result = ConfirmResult.Alternative;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _result = ConfirmResult.Cancel;
        DialogResult = false;
    }
}
