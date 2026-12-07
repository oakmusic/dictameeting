using System.Windows;
using DictaMeeting.App.Common;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private bool _closeAfterRecordingStopped;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = viewModel;
        _viewModel.ConfirmHandler = Views.ConfirmDialogWindow.Ask;

        CommandBindings.Add(new System.Windows.Input.CommandBinding(Markdig.Wpf.Commands.Hyperlink, OnMarkdownHyperlinkExecuted));

        PreviewKeyDown += OnPlayerShortcutKeyDown;

        Loaded += async (_, _) =>
        {
            // La app arranca en «Reuniones»: cargar la lista nada más abrir
            _viewModel.LoadSavedMeetingsAsync().SafeFireAndForget(null, "MainWindow_InitialHistoryLoad");
            _viewModel.EnsureRecommendedQualityAsync().SafeFireAndForget(null, "MainWindow_RecommendedQuality");
            await _viewModel.CheckFirstRunExperienceAsync();
        };
    }

    /// <summary>Espacio y ←/→ controlan el reproductor, salvo que se esté escribiendo o haya un control que use esas teclas.</summary>
    private void OnPlayerShortcutKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Handled || e.KeyboardDevice.Modifiers != System.Windows.Input.ModifierKeys.None) return;
        if (e.Key is not (System.Windows.Input.Key.Space or System.Windows.Input.Key.Left or System.Windows.Input.Key.Right)) return;

        var focused = System.Windows.Input.Keyboard.FocusedElement;
        if (focused is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.PasswordBox or
            System.Windows.Controls.ComboBox or System.Windows.Controls.Primitives.Selector or
            System.Windows.Controls.Slider or System.Windows.Controls.Primitives.ScrollBar) return;
        // Un botón enfocado usa Espacio para activarse
        if (e.Key == System.Windows.Input.Key.Space && focused is System.Windows.Controls.Primitives.ButtonBase) return;
        if (focused is System.Windows.Controls.RichTextBox) return;

        if (_viewModel.TryHandlePlayerShortcut(e.Key))
        {
            e.Handled = true;
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _closeAfterRecordingStopped || _viewModel == null) return;

        // Ya se está deteniendo y guardando: cerrar en cuanto termine
        if (_viewModel.IsStoppingMeeting)
        {
            e.Cancel = true;
            _closeAfterRecordingStopped = true;
            CloseWhenRecordingStoppedAsync().SafeFireAndForget(null, "MainWindow_CloseAfterStop");
            return;
        }

        if (!_viewModel.IsRecording) return;

        var loc = Services.LocalizationManager.Instance;
        var answer = Views.ConfirmDialogWindow.Ask(new ConfirmRequest(
            loc.GetString("Confirm_CloseApp_Title"),
            loc.GetString("Confirm_CloseApp_Message"),
            loc.GetString("Confirm_StopAndExit"),
            loc.GetString("Confirm_KeepRecording")));

        // Se cancela el cierre en ambos casos: con «Detener y salir» se cierra cuando la reunión esté guardada
        e.Cancel = true;
        if (answer == ConfirmResult.Confirm)
        {
            _closeAfterRecordingStopped = true;
            StopRecordingAndCloseAsync().SafeFireAndForget(null, "MainWindow_StopRecordingAndClose");
        }
    }

    private async Task StopRecordingAndCloseAsync()
    {
        try
        {
            await _viewModel.StopMeetingCommand.ExecuteAsync(null);
        }
        finally
        {
            await CloseWhenRecordingStoppedAsync();
        }
    }

    private async Task CloseWhenRecordingStoppedAsync()
    {
        while (_viewModel.IsStoppingMeeting)
        {
            await Task.Delay(200);
        }

        if (_viewModel.IsRecording)
        {
            // La parada ha fallado: la ventana sigue abierta para no perder la grabación
            _closeAfterRecordingStopped = false;
            return;
        }

        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
    }

    private void OnMarkdownHyperlinkExecuted(object sender, System.Windows.Input.ExecutedRoutedEventArgs e)
    {
        if (e.Parameter is string urlStr && Uri.TryCreate(urlStr, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = uri.AbsoluteUri,
                        UseShellExecute = true
                    });
                }
                catch
                {
                    // Ignore process launch exceptions
                }
            }
        }
    }
}