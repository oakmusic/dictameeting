using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Avisos al usuario (Fase 2 · paso 7). Tres patrones, ningún MessageBox:
/// banner en la página (estados y problemas, con acción), toast breve (resultados) y
/// diálogo de confirmación con verbos explícitos propiedad de la ventana principal.
/// </summary>
public partial class MainViewModel
{
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(4);

    private CancellationTokenSource? _toastCts;

    // ---------------------------------------------------------------- Banner

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasBanner))]
    private NoticeBanner? _banner;

    [ObservableProperty]
    private bool _isBannerDetailsVisible;

    public bool HasBanner => Banner != null;

    /// <summary>Muestra un aviso en la página. Sustituye al anterior.</summary>
    public void ShowBanner(NoticeSeverity severity, string message, string? details = null,
        string? actionLabel = null, Action? action = null)
    {
        IsBannerDetailsVisible = false;
        Banner = new NoticeBanner(severity, message, details, actionLabel, action);
    }

    [RelayCommand]
    private void DismissBanner()
    {
        Banner = null;
        IsBannerDetailsVisible = false;
    }

    [RelayCommand]
    private void ToggleBannerDetails() => IsBannerDetailsVisible = !IsBannerDetailsVisible;

    [RelayCommand]
    private void RunBannerAction()
    {
        var action = Banner?.Action;
        DismissBanner();
        action?.Invoke();
    }

    // ----------------------------------------------------------------- Toast

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasToast))]
    private string _toastMessage = string.Empty;

    public bool HasToast => !string.IsNullOrEmpty(ToastMessage);

    /// <summary>Confirmación breve (≈ 4 s) de algo que ya ha ocurrido: «Copiado», «Guardado»…</summary>
    public void ShowToast(string message)
    {
        _toastCts?.Cancel();
        _toastCts?.Dispose();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        ToastMessage = message;

        Task.Delay(ToastDuration, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null) dispatcher.BeginInvoke(new Action(() => ClearToast(cts)));
            else ClearToast(cts);
        }, TaskScheduler.Default);
    }

    private void ClearToast(CancellationTokenSource owner)
    {
        if (ReferenceEquals(_toastCts, owner)) ToastMessage = string.Empty;
    }

    [RelayCommand]
    private void DismissToast()
    {
        _toastCts?.Cancel();
        ToastMessage = string.Empty;
    }

    // ---------------------------------------------------------- Confirmación

    /// <summary>
    /// Muestra una confirmación y devuelve la elección. La vista lo sustituye por un diálogo propiedad de
    /// la ventana principal; las pruebas lo sustituyen por una respuesta fija.
    /// </summary>
    public Func<ConfirmRequest, ConfirmResult> ConfirmHandler { get; set; } = _ => ConfirmResult.Cancel;

    private bool Confirm(string title, string message, string confirmText, string cancelText, bool destructive = false)
        => ConfirmHandler(new ConfirmRequest(title, message, confirmText, cancelText, destructive)) == ConfirmResult.Confirm;

    // ------------------------------------------------------ Atajos habituales

    /// <summary>Resultado correcto: actualiza el estado interno y avisa con un toast.</summary>
    private void Notify(string message)
    {
        StatusMessage = message;
        ShowToast(message);
    }

    /// <summary>Problema: aviso en la página; el detalle técnico queda bajo «Ver detalles».</summary>
    private void NotifyProblem(string message, string? details = null, NoticeSeverity severity = NoticeSeverity.Error,
        string? actionLabel = null, Action? action = null)
    {
        StatusMessage = message;
        ShowBanner(severity, message, details, actionLabel, action);
    }

    private void NotifyWarning(string message, string? actionLabel = null, Action? action = null)
        => NotifyProblem(message, null, NoticeSeverity.Warning, actionLabel, action);

    /// <summary>«Hay una reunión en curso»: aviso con salto directo a la reunión.</summary>
    private void NotifyMeetingActive(string message)
        => NotifyWarning(message, Loc("Banner_GoToMeeting"), () => ShowMeetingPage());

    /// <summary>«Falta un modelo»: aviso con salto a la lista de modelos de Ajustes.</summary>
    private void NotifyModelMissing(string message)
        => NotifyWarning(message, Loc("Banner_OpenModels"),
            () => ShowSettingsSection(SettingsSectionTranscription));
}
