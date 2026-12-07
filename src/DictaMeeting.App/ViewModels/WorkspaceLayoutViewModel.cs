using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DictaMeeting.Infrastructure.Persistence;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Distribución de la página de reunión: ancho y estado colapsado de los paneles de participantes (izquierda)
/// y lateral (Resumen · Acta · Capturas, derecha). Se guarda en los ajustes del usuario.
/// </summary>
public partial class WorkspaceLayoutViewModel : ObservableObject
{
    public const double ParticipantsDefaultWidth = 260;
    public const double ParticipantsMinWidth = 200;
    public const double ParticipantsMaxWidth = 420;
    public const double SideDefaultWidth = 380;
    public const double SideMinWidth = 300;
    /// <summary>
    /// Tope absoluto del panel lateral. El límite real depende de la ventana: el panel puede crecer hasta dejar
    /// la zona central (transcripción) en <see cref="CenterMinWidth"/>, para leer el acta con comodidad.
    /// </summary>
    public const double SideMaxWidth = 1800;
    public const double CollapsedWidth = 48;
    public const double CenterMinWidth = 320;

    /// <summary>Ancho de las dos columnas de los separadores.</summary>
    public const double SplittersWidth = 20;

    /// <summary>Por debajo de este ancho de ventana el panel lateral se colapsa solo.</summary>
    public const double AutoCollapseSidePanelBelow = 1100;

    private readonly Action? _onChanged;
    private bool _isApplyingSettings;

    public WorkspaceLayoutViewModel(Action? onChanged = null)
    {
        _onChanged = onChanged;
    }

    [ObservableProperty]
    private double _participantsPanelWidth = ParticipantsDefaultWidth;

    [ObservableProperty]
    private bool _isParticipantsPanelCollapsed;

    [ObservableProperty]
    private double _sidePanelWidth = SideDefaultWidth;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidePanelEffectivelyCollapsed))]
    private bool _isSidePanelCollapsed;

    /// <summary>La ventana es estrecha: el panel lateral se muestra colapsado aunque el usuario no lo haya colapsado.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidePanelEffectivelyCollapsed))]
    private bool _isWindowNarrow;

    /// <summary>
    /// El usuario ha abierto el panel lateral con la ventana estrecha: se respeta hasta que la ventana vuelva a ser ancha.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSidePanelEffectivelyCollapsed))]
    private bool _isSidePanelForcedOpen;

    /// <summary>El panel lateral se ha ampliado con el botón al máximo que permite la ventana.</summary>
    [ObservableProperty]
    private bool _isSidePanelWide;

    private double? _widthBeforeWiden;

    public bool IsSidePanelEffectivelyCollapsed =>
        IsSidePanelCollapsed || (IsWindowNarrow && !IsSidePanelForcedOpen);

    [RelayCommand]
    private void ToggleParticipantsPanel() => IsParticipantsPanelCollapsed = !IsParticipantsPanelCollapsed;

    [RelayCommand]
    private void ToggleSidePanel()
    {
        if (IsSidePanelEffectivelyCollapsed)
        {
            IsSidePanelCollapsed = false;
            if (IsWindowNarrow) IsSidePanelForcedOpen = true;
        }
        else
        {
            IsSidePanelCollapsed = true;
            IsSidePanelForcedOpen = false;
        }
    }

    /// <summary>
    /// Ancho máximo del panel lateral con el espacio disponible: lo que deja la zona central en su mínimo.
    /// </summary>
    public double GetMaxSidePanelWidth(double workAreaWidth)
    {
        if (!double.IsFinite(workAreaWidth) || workAreaWidth <= 0) return SideMaxWidth;
        var participants = IsParticipantsPanelCollapsed ? CollapsedWidth : ParticipantsPanelWidth;
        var available = workAreaWidth - participants - SplittersWidth - CenterMinWidth;
        return Math.Clamp(available, SideMinWidth, SideMaxWidth);
    }

    /// <summary>
    /// Botón «Ampliar»: lleva el panel lateral al máximo disponible; pulsado otra vez vuelve al ancho anterior.
    /// </summary>
    public void ToggleWideSidePanel(double maxAvailableWidth)
    {
        var max = Math.Clamp(maxAvailableWidth, SideMinWidth, SideMaxWidth);
        if (IsSidePanelWide)
        {
            var previous = _widthBeforeWiden ?? SideDefaultWidth;
            _widthBeforeWiden = null;
            IsSidePanelWide = false;
            SidePanelWidth = Math.Clamp(Math.Min(previous, max), SideMinWidth, SideMaxWidth);
            return;
        }

        _widthBeforeWiden = SidePanelWidth;
        IsSidePanelWide = true;
        if (IsSidePanelEffectivelyCollapsed) ToggleSidePanel();
        SidePanelWidth = max;
    }

    /// <summary>Se llama al cambiar el tamaño de la ventana.</summary>
    public void UpdateWindowWidth(double windowWidth)
    {
        var narrow = windowWidth > 0 && windowWidth < AutoCollapseSidePanelBelow;
        if (!narrow) IsSidePanelForcedOpen = false;
        IsWindowNarrow = narrow;
    }

    /// <summary>Se llama al terminar de arrastrar un separador.</summary>
    public void CommitParticipantsPanelWidth(double width) =>
        ParticipantsPanelWidth = Math.Clamp(width, ParticipantsMinWidth, ParticipantsMaxWidth);

    public void CommitSidePanelWidth(double width)
    {
        // Arrastrar el separador sustituye al ancho «ampliado»
        IsSidePanelWide = false;
        _widthBeforeWiden = null;
        SidePanelWidth = Math.Clamp(width, SideMinWidth, SideMaxWidth);
    }

    partial void OnParticipantsPanelWidthChanged(double value) => NotifyChanged();
    partial void OnIsParticipantsPanelCollapsedChanged(bool value) => NotifyChanged();
    partial void OnSidePanelWidthChanged(double value) => NotifyChanged();
    partial void OnIsSidePanelCollapsedChanged(bool value) => NotifyChanged();

    private void NotifyChanged()
    {
        if (!_isApplyingSettings) _onChanged?.Invoke();
    }

    public void LoadFrom(UserSettings settings)
    {
        _isApplyingSettings = true;
        try
        {
            ParticipantsPanelWidth = Sanitize(settings.ParticipantsPanelWidth, ParticipantsDefaultWidth, ParticipantsMinWidth, ParticipantsMaxWidth);
            IsParticipantsPanelCollapsed = settings.ParticipantsPanelCollapsed;
            SidePanelWidth = Sanitize(settings.SidePanelWidth, SideDefaultWidth, SideMinWidth, SideMaxWidth);
            IsSidePanelCollapsed = settings.SidePanelCollapsed;
        }
        finally
        {
            _isApplyingSettings = false;
        }
    }

    public void ApplyTo(UserSettings settings)
    {
        settings.ParticipantsPanelWidth = ParticipantsPanelWidth;
        settings.ParticipantsPanelCollapsed = IsParticipantsPanelCollapsed;
        settings.SidePanelWidth = SidePanelWidth;
        settings.SidePanelCollapsed = IsSidePanelCollapsed;
    }

    private static double Sanitize(double value, double fallback, double min, double max) =>
        double.IsFinite(value) && value > 0 ? Math.Clamp(value, min, max) : fallback;
}
