using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DictaMeeting.App.Common;
using DictaMeeting.App.Services;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;
using DictaMeeting.ScreenCapture.Storage;
using Microsoft.Extensions.Logging;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Ajustes y estado de la captura periódica de pantallazos de una ventana durante la grabación.
/// No contiene lógica de captura: delega en <see cref="IScreenshotSessionService"/> y solo traduce
/// el estado a textos e indicadores para la interfaz.
/// </summary>
public partial class ScreenCaptureViewModel : ObservableObject, IDisposable
{
    public const double RoiPreviewWidth = 168;
    public const double RoiPreviewHeight = 104;
    private const int MaxIndicatorTitleLength = 32;

    private readonly IScreenshotSessionService _session;
    private readonly IWindowEnumerationService _windows;
    private readonly IUserSettingsService _settingsService;
    private readonly ILogger<ScreenCaptureViewModel>? _logger;
    private bool _isLoading;
    private bool _isRebuildingWindowList;
    private IntPtr _appliedTargetHandle;
    private ScreenshotSessionContext? _recordingContext;
    private string? _savedWindowProcessName;
    private string? _savedWindowTitle;

    public ScreenCaptureViewModel(
        IScreenshotSessionService session,
        IWindowEnumerationService windows,
        IUserSettingsService settingsService,
        ILogger<ScreenCaptureViewModel>? logger = null)
    {
        _session = session;
        _windows = windows;
        _settingsService = settingsService;
        _logger = logger;

        IntervalOptions = ScreenshotCaptureSettings.AllowedIntervalsSeconds
            .Select(s => new ScreenCaptureOption<int>(s, () => Loc(s switch
            {
                30 => "ScreenCapture_Interval_30",
                120 => "ScreenCapture_Interval_120",
                _ => "ScreenCapture_Interval_60"
            })))
            .ToList();

        SensitivityOptions = new List<ScreenCaptureOption<double>>
        {
            new(2.0, () => Loc("ScreenCapture_Sensitivity_High")),
            new(ScreenshotCaptureSettings.DefaultChangeThresholdPercent, () => Loc("ScreenCapture_Sensitivity_Medium")),
            new(8.0, () => Loc("ScreenCapture_Sensitivity_Low"))
        };

        _selectedInterval = IntervalOptions.First(o => o.Value == ScreenshotCaptureSettings.DefaultIntervalSeconds);
        _selectedSensitivity = SensitivityOptions[1];
        var roi = RegionOfInterest.Default;
        _marginLeftPercent = roi.LeftPercent;
        _marginTopPercent = roi.TopPercent;
        _marginRightPercent = roi.RightPercent;
        _marginBottomPercent = roi.BottomPercent;

        _session.StatusChanged += OnSessionStatusChanged;
        _session.UpdateSettings(BuildSettings());
        LocalizationManager.Instance.CultureChanged += OnCultureChanged;
    }

    private static string Loc(string key) => LocalizationManager.Instance.GetString(key);
    private static string LocFmt(string key, params object[] args) => LocalizationManager.Instance.GetString(key, args);

    public bool IsSupported => _session.IsSupported;
    public bool IsUnsupported => !IsSupported;

    public ObservableCollection<CaptureWindowItemViewModel> AvailableWindows { get; } = new();
    public IReadOnlyList<ScreenCaptureOption<int>> IntervalOptions { get; }
    public IReadOnlyList<ScreenCaptureOption<double>> SensitivityOptions { get; }

    [ObservableProperty]
    private bool _isEnabled;

    [ObservableProperty]
    private CaptureWindowItemViewModel? _selectedWindow;

    [ObservableProperty]
    private ScreenCaptureOption<int> _selectedInterval;

    [ObservableProperty]
    private ScreenCaptureOption<double> _selectedSensitivity;

    [ObservableProperty]
    private double _marginLeftPercent;

    [ObservableProperty]
    private double _marginTopPercent;

    [ObservableProperty]
    private double _marginRightPercent;

    [ObservableProperty]
    private double _marginBottomPercent;

    [ObservableProperty]
    private bool _isRefreshingWindows;

    [ObservableProperty]
    private ScreenshotSessionStatus _status = ScreenshotSessionStatus.Inactive;

    public bool HasAvailableWindows => AvailableWindows.Count > 0;
    public bool HasSelectedWindow => SelectedWindow != null;
    public bool IsRecordingActive => _recordingContext != null;
    public double MaxMarginPercent => RegionOfInterest.MaxMarginPercent;

    /// <summary>Margen del rectángulo de la vista esquemática de la región comparada.</summary>
    public Thickness RoiPreviewMargin => new(
        RoiPreviewWidth * MarginLeftPercent / 100.0,
        RoiPreviewHeight * MarginTopPercent / 100.0,
        RoiPreviewWidth * MarginRightPercent / 100.0,
        RoiPreviewHeight * MarginBottomPercent / 100.0);

    public string RegionSummaryText => LocFmt("ScreenCapture_Region_Summary",
        Math.Round(MarginLeftPercent), Math.Round(MarginRightPercent), Math.Round(MarginTopPercent), Math.Round(MarginBottomPercent));

    // ----------------------------------------------------------------- Indicador de estado

    /// <summary>El indicador compacto se muestra si la función está activada y el sistema la admite.</summary>
    public bool IsIndicatorVisible => IsEnabled && IsSupported;

    public ScreenCaptureIndicatorKind IndicatorKind
    {
        get
        {
            if (!IsRecordingActive)
            {
                return SelectedWindow == null ? ScreenCaptureIndicatorKind.Warning : ScreenCaptureIndicatorKind.Normal;
            }
            return Status.State switch
            {
                ScreenshotSessionState.Active => ScreenCaptureIndicatorKind.Active,
                ScreenshotSessionState.Minimized or ScreenshotSessionState.NoWindow or ScreenshotSessionState.Error or ScreenshotSessionState.LowDiskSpace => ScreenCaptureIndicatorKind.Warning,
                ScreenshotSessionState.WindowLost => ScreenCaptureIndicatorKind.Danger,
                _ => ScreenCaptureIndicatorKind.Normal
            };
        }
    }

    public string IndicatorText
    {
        get
        {
            var title = ShortTitle(Status.WindowTitle ?? SelectedWindow?.Title);
            if (!IsRecordingActive)
            {
                return SelectedWindow == null
                    ? Loc("ScreenCapture_Indicator_NoWindow")
                    : LocFmt("ScreenCapture_Indicator_Ready", title);
            }
            return Status.State switch
            {
                ScreenshotSessionState.Active => LocFmt("ScreenCapture_Indicator_Active", title, Status.SavedCount),
                ScreenshotSessionState.Minimized => LocFmt("ScreenCapture_Indicator_Minimized", title),
                ScreenshotSessionState.WindowLost => Loc("ScreenCapture_Indicator_Lost"),
                ScreenshotSessionState.NoWindow => Loc("ScreenCapture_Indicator_NoWindow"),
                ScreenshotSessionState.Error => Loc("ScreenCapture_Indicator_Error"),
                ScreenshotSessionState.LowDiskSpace => Loc("ScreenCapture_Indicator_LowDiskSpace"),
                _ => LocFmt("ScreenCapture_Indicator_Ready", title)
            };
        }
    }

    public string IndicatorToolTip
    {
        get
        {
            var title = Status.WindowTitle ?? SelectedWindow?.Title ?? string.Empty;
            if (!IsRecordingActive)
            {
                return SelectedWindow == null
                    ? Loc("ScreenCapture_Tooltip_NoWindow")
                    : LocFmt("ScreenCapture_Tooltip_Ready", title, SelectedInterval.Value);
            }
            return Status.State switch
            {
                ScreenshotSessionState.Active => LocFmt("ScreenCapture_Tooltip_Active", title, Status.SavedCount),
                ScreenshotSessionState.Minimized => Loc("ScreenCapture_Tooltip_Minimized"),
                ScreenshotSessionState.WindowLost => Loc("ScreenCapture_Tooltip_Lost"),
                ScreenshotSessionState.NoWindow => Loc("ScreenCapture_Tooltip_NoWindow"),
                ScreenshotSessionState.Error => Loc("ScreenCapture_Tooltip_Error"),
                ScreenshotSessionState.LowDiskSpace => LocFmt("ScreenCapture_Tooltip_LowDiskSpace", ScreenshotStorageService.MinimumFreeBytes / (1024 * 1024)),
                _ => LocFmt("ScreenCapture_Tooltip_Ready", title, SelectedInterval.Value)
            };
        }
    }

    private static string ShortTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return string.Empty;
        title = title.Trim();
        return title.Length <= MaxIndicatorTitleLength ? title : title[..(MaxIndicatorTitleLength - 1)].TrimEnd() + "…";
    }

    private void RaiseIndicatorChanged()
    {
        OnPropertyChanged(nameof(IsIndicatorVisible));
        OnPropertyChanged(nameof(IndicatorKind));
        OnPropertyChanged(nameof(IndicatorText));
        OnPropertyChanged(nameof(IndicatorToolTip));
        OnPropertyChanged(nameof(IsRecordingActive));
    }

    // ----------------------------------------------------------------- Persistencia

    /// <summary>Carga los ajustes guardados (la ventana se recupera solo si coincide exactamente al refrescar la lista).</summary>
    public void LoadFrom(UserSettings settings)
    {
        _isLoading = true;
        try
        {
            IsEnabled = settings.ScreenCaptureEnabled && IsSupported;
            SelectedInterval = IntervalOptions.FirstOrDefault(o => o.Value == settings.ScreenCaptureIntervalSeconds)
                               ?? IntervalOptions.First(o => o.Value == ScreenshotCaptureSettings.DefaultIntervalSeconds);
            SelectedSensitivity = SensitivityOptions
                .OrderBy(o => Math.Abs(o.Value - settings.ScreenCaptureChangeThresholdPercent))
                .First();
            var roi = new RegionOfInterest(
                settings.ScreenCaptureMarginLeftPercent,
                settings.ScreenCaptureMarginTopPercent,
                settings.ScreenCaptureMarginRightPercent,
                settings.ScreenCaptureMarginBottomPercent).Normalize();
            MarginLeftPercent = roi.LeftPercent;
            MarginTopPercent = roi.TopPercent;
            MarginRightPercent = roi.RightPercent;
            MarginBottomPercent = roi.BottomPercent;
            _savedWindowProcessName = settings.ScreenCaptureWindowProcessName;
            _savedWindowTitle = settings.ScreenCaptureWindowTitle;
        }
        finally
        {
            _isLoading = false;
        }
        _session.UpdateSettings(BuildSettings());
        RaiseIndicatorChanged();
    }

    public void ApplyTo(UserSettings settings)
    {
        settings.ScreenCaptureEnabled = IsEnabled;
        settings.ScreenCaptureIntervalSeconds = SelectedInterval.Value;
        settings.ScreenCaptureChangeThresholdPercent = SelectedSensitivity.Value;
        settings.ScreenCaptureMarginLeftPercent = MarginLeftPercent;
        settings.ScreenCaptureMarginTopPercent = MarginTopPercent;
        settings.ScreenCaptureMarginRightPercent = MarginRightPercent;
        settings.ScreenCaptureMarginBottomPercent = MarginBottomPercent;
        settings.ScreenCaptureWindowProcessName = SelectedWindow?.ProcessName ?? _savedWindowProcessName;
        settings.ScreenCaptureWindowTitle = SelectedWindow?.Title ?? _savedWindowTitle;
    }

    private void Save()
    {
        if (_isLoading) return;
        try
        {
            var settings = _settingsService.LoadSettings();
            ApplyTo(settings);
            _settingsService.SaveSettings(settings);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudieron guardar los ajustes de capturas de pantalla.");
        }
    }

    public ScreenshotCaptureSettings BuildSettings() => new()
    {
        IntervalSeconds = SelectedInterval.Value,
        ChangeThresholdPercent = SelectedSensitivity.Value,
        Region = new RegionOfInterest(MarginLeftPercent, MarginTopPercent, MarginRightPercent, MarginBottomPercent).Normalize()
    };

    // ----------------------------------------------------------------- Cambios de propiedades

    partial void OnIsEnabledChanged(bool value)
    {
        Save();
        RaiseIndicatorChanged();
        if (_recordingContext != null)
        {
            ApplyEnabledDuringRecordingAsync().SafeFireAndForget(_logger, "ScreenCapture_ToggleDuringRecording");
        }
    }

    partial void OnSelectedWindowChanged(CaptureWindowItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedWindow));
        // Mientras se reconstruye la lista el ComboBox puede anular la selección de forma transitoria
        if (_isRebuildingWindowList) return;
        ApplySelectedWindow(value);
    }

    private void ApplySelectedWindow(CaptureWindowItemViewModel? value)
    {
        if (value != null)
        {
            _savedWindowProcessName = value.ProcessName;
            _savedWindowTitle = value.Title;
        }

        // Solo se reinicia la sesión si cambia realmente la ventana (evita capturas duplicadas al refrescar la lista)
        var handle = value?.Handle ?? IntPtr.Zero;
        if (handle != _appliedTargetHandle)
        {
            _appliedTargetHandle = handle;
            _session.SetTarget(value?.Window);
        }
        Save();
        RaiseIndicatorChanged();
    }

    partial void OnSelectedIntervalChanged(ScreenCaptureOption<int> value) => OnSettingChanged();
    partial void OnSelectedSensitivityChanged(ScreenCaptureOption<double> value) => OnSettingChanged();
    partial void OnMarginLeftPercentChanged(double value) => OnRegionChanged();
    partial void OnMarginTopPercentChanged(double value) => OnRegionChanged();
    partial void OnMarginRightPercentChanged(double value) => OnRegionChanged();
    partial void OnMarginBottomPercentChanged(double value) => OnRegionChanged();

    private void OnRegionChanged()
    {
        OnPropertyChanged(nameof(RoiPreviewMargin));
        OnPropertyChanged(nameof(RegionSummaryText));
        OnSettingChanged();
    }

    private void OnSettingChanged()
    {
        if (_isLoading) return;
        _session.UpdateSettings(BuildSettings());
        OnPropertyChanged(nameof(IndicatorToolTip));
        Save();
    }

    partial void OnStatusChanged(ScreenshotSessionStatus value) => RaiseIndicatorChanged();

    private void OnSessionStatusChanged(object? sender, ScreenshotSessionStatus status)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
        {
            Status = status;
        }
        else
        {
            dispatcher.InvokeAsync(() => Status = status);
        }
    }

    private void OnCultureChanged(System.Globalization.CultureInfo _)
    {
        foreach (var o in IntervalOptions) o.Refresh();
        foreach (var o in SensitivityOptions) o.Refresh();
        OnPropertyChanged(nameof(RegionSummaryText));
        RaiseIndicatorChanged();
    }

    // ----------------------------------------------------------------- Comandos

    [RelayCommand]
    public async Task RefreshWindowsAsync()
    {
        if (!IsSupported || IsRefreshingWindows) return;
        IsRefreshingWindows = true;
        try
        {
            // La enumeración y la lectura de iconos (SendMessageTimeout) se hacen fuera del hilo de UI
            var found = await Task.Run(() => _windows.GetCapturableWindows()
                .Select(w => (Window: w, Icon: _windows.GetWindowIconHandle(w.Handle)))
                .ToList());

            var currentHandle = SelectedWindow?.Handle ?? IntPtr.Zero;
            _isRebuildingWindowList = true;
            try
            {
                AvailableWindows.Clear();
                foreach (var (window, icon) in found)
                {
                    AvailableWindows.Add(new CaptureWindowItemViewModel(window, CaptureWindowItemViewModel.CreateIcon(icon)));
                }

                // Conservar la selección actual (mismo HWND) o recuperar la guardada si coincide exactamente
                var match = currentHandle != IntPtr.Zero
                    ? AvailableWindows.FirstOrDefault(w => w.Handle == currentHandle)
                    : AvailableWindows.FirstOrDefault(w =>
                        string.Equals(w.ProcessName, _savedWindowProcessName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(w.Title, _savedWindowTitle, StringComparison.Ordinal));

                SelectedWindow = match;
            }
            finally
            {
                _isRebuildingWindowList = false;
            }

            ApplySelectedWindow(SelectedWindow);
            OnPropertyChanged(nameof(HasAvailableWindows));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudo obtener la lista de ventanas abiertas.");
        }
        finally
        {
            IsRefreshingWindows = false;
        }
    }

    [RelayCommand]
    private void ClearWindow()
    {
        SelectedWindow = null;
        _savedWindowProcessName = null;
        _savedWindowTitle = null;
        Save();
    }

    [RelayCommand]
    private void ResetRegion()
    {
        var roi = RegionOfInterest.Default;
        MarginLeftPercent = roi.LeftPercent;
        MarginTopPercent = roi.TopPercent;
        MarginRightPercent = roi.RightPercent;
        MarginBottomPercent = roi.BottomPercent;
    }

    // ----------------------------------------------------------------- Ciclo de grabación

    /// <summary>Se invoca justo después de arrancar la captura de audio. Nunca lanza excepciones.</summary>
    public async Task OnRecordingStartedAsync(string meetingDirectory, DateTimeOffset recordingStartedAt)
    {
        _recordingContext = new ScreenshotSessionContext(meetingDirectory, recordingStartedAt);
        RaiseIndicatorChanged();
        if (!IsEnabled || !IsSupported) return;

        try
        {
            if (SelectedWindow == null)
            {
                await RefreshWindowsAsync();
                // Mientras se refrescaba la lista el usuario pudo desactivar la función o parar la grabación
                if (!IsEnabled || _recordingContext == null) return;
            }
            _session.SetTarget(SelectedWindow?.Window);
            _session.UpdateSettings(BuildSettings());
            await _session.StartAsync(_recordingContext);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "No se pudo iniciar la captura de pantallazos; la grabación continúa sin ella.");
        }
    }

    /// <summary>Se invoca al detener la grabación: no se captura nada fuera de ese periodo. Nunca lanza excepciones.</summary>
    public async Task OnRecordingStoppedAsync()
    {
        _recordingContext = null;
        try
        {
            await _session.StopAsync();
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error al detener la captura de pantallazos.");
        }
        RaiseIndicatorChanged();
    }

    private async Task ApplyEnabledDuringRecordingAsync()
    {
        var context = _recordingContext;
        if (context == null) return;

        if (IsEnabled && IsSupported)
        {
            if (!_session.IsRunning)
            {
                _session.SetTarget(SelectedWindow?.Window);
                _session.UpdateSettings(BuildSettings());
                await _session.StartAsync(context);
            }
        }
        else
        {
            await _session.StopAsync();
        }
    }

    public void Dispose()
    {
        _session.StatusChanged -= OnSessionStatusChanged;
        LocalizationManager.Instance.CultureChanged -= OnCultureChanged;
    }
}
