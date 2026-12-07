using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DictaMeeting.ScreenCapture.Models;

namespace DictaMeeting.App.ViewModels;

/// <summary>Elemento de la lista de ventanas que se pueden capturar (título, proceso e icono).</summary>
public sealed class CaptureWindowItemViewModel
{
    public CaptureWindowItemViewModel(WindowInfo window, ImageSource? icon)
    {
        Window = window;
        Icon = icon;
    }

    public WindowInfo Window { get; }
    public IntPtr Handle => Window.Handle;
    public string Title => Window.Title;
    public string ProcessName => Window.ProcessName;
    public ImageSource? Icon { get; }
    public bool HasIcon => Icon != null;

    /// <summary>Texto accesible y de búsqueda por teclado en el ComboBox.</summary>
    public override string ToString() => string.IsNullOrWhiteSpace(ProcessName) ? Title : $"{Title} ({ProcessName})";

    /// <summary>Convierte el HICON de la ventana en una imagen WPF congelada. El icono pertenece a la ventana y no se destruye.</summary>
    public static ImageSource? CreateIcon(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        try
        {
            var source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(16, 16));
            source.Freeze();
            return source;
        }
        catch
        {
            return null;
        }
    }
}

/// <summary>Opción localizada de un ComboBox (intervalo o sensibilidad) que se refresca al cambiar de idioma.</summary>
public sealed class ScreenCaptureOption<T> : ObservableObject
{
    private readonly Func<string> _displayName;

    public ScreenCaptureOption(T value, Func<string> displayName)
    {
        Value = value;
        _displayName = displayName;
    }

    public T Value { get; }
    public string DisplayName => _displayName();
    public void Refresh() => OnPropertyChanged(nameof(DisplayName));
    public override string ToString() => DisplayName;
}

/// <summary>Variante visual del indicador de estado en la vista de grabación.</summary>
public enum ScreenCaptureIndicatorKind
{
    Normal,
    Active,
    Warning,
    Danger
}
