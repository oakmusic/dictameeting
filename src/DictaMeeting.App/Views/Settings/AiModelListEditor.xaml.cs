using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

/// <summary>Editor de la lista de modelos de un servidor de IA (DataContext = <see cref="AiModelListViewModel"/>).</summary>
public partial class AiModelListEditor : UserControl
{
    public static readonly DependencyProperty HintTextProperty =
        DependencyProperty.Register(nameof(HintText), typeof(string), typeof(AiModelListEditor), new PropertyMetadata(string.Empty));

    public AiModelListEditor()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is AiModelListViewModel oldList) oldList.PropertyChanged -= OnListPropertyChanged;
            if (e.NewValue is AiModelListViewModel newList) newList.PropertyChanged += OnListPropertyChanged;
        };
    }

    public string HintText
    {
        get => (string)GetValue(HintTextProperty);
        set => SetValue(HintTextProperty, value);
    }

    // Al pulsar Editar, el foco pasa a la caja con el texto seleccionado para escribir encima.
    private void OnListPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AiModelListViewModel.EditingModel) && sender is AiModelListViewModel { IsEditing: true })
        {
            Dispatcher.BeginInvoke(() =>
            {
                InputBox.Focus();
                InputBox.SelectAll();
            });
        }
    }

    // Tras pulsar Añadir/Guardar el foco vuelve a la caja para seguir escribiendo modelos.
    private void SubmitButton_Click(object sender, RoutedEventArgs e) => InputBox.Focus();

    // La lista no tiene scroll propio: la rueda desplaza la página de Ajustes.
    private void List_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled) return;
        e.Handled = true;
        var forwarded = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent, Source = sender };
        ((UIElement)((FrameworkElement)sender).Parent).RaiseEvent(forwarded);
    }
}
