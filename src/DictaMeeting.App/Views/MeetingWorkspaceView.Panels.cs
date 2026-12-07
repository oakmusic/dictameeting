using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using DictaMeeting.App.ViewModels;

namespace DictaMeeting.App.Views;

/// <summary>
/// Paneles de la página de reunión (§4.1): participantes a la izquierda y Resumen/Acta a la derecha,
/// redimensionables con separadores, colapsables y con el ancho guardado en los ajustes.
/// </summary>
public partial class MeetingWorkspaceView
{
    private MainViewModel? _panelsViewModel;
    private Window? _hostWindow;

    private void InitializePanels()
    {
        DataContextChanged += (_, _) => AttachPanelsViewModel(DataContext as MainViewModel);
        Loaded += (_, _) =>
        {
            AttachPanelsViewModel(DataContext as MainViewModel);
            WorkArea.SizeChanged -= WorkArea_SizeChanged;
            WorkArea.SizeChanged += WorkArea_SizeChanged;
            _hostWindow = Window.GetWindow(this);
            if (_hostWindow != null)
            {
                _hostWindow.SizeChanged -= HostWindow_SizeChanged;
                _hostWindow.SizeChanged += HostWindow_SizeChanged;
                _panelsViewModel?.Layout.UpdateWindowWidth(_hostWindow.ActualWidth);
            }
            ApplyPanelLayout();
        };
        Unloaded += (_, _) =>
        {
            if (_hostWindow != null) _hostWindow.SizeChanged -= HostWindow_SizeChanged;
            WorkArea.SizeChanged -= WorkArea_SizeChanged;
        };
    }

    private void AttachPanelsViewModel(MainViewModel? vm)
    {
        if (ReferenceEquals(vm, _panelsViewModel)) return;

        if (_panelsViewModel != null)
        {
            _panelsViewModel.PropertyChanged -= PanelsViewModel_PropertyChanged;
            _panelsViewModel.Layout.PropertyChanged -= Layout_PropertyChanged;
        }

        _panelsViewModel = vm;

        if (vm != null)
        {
            vm.PropertyChanged += PanelsViewModel_PropertyChanged;
            vm.Layout.PropertyChanged += Layout_PropertyChanged;
        }

        ApplyPanelLayout();
    }

    private void PanelsViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsPreparingNewMeeting))
        {
            ApplyPanelLayout();
        }
    }

    private void Layout_PropertyChanged(object? sender, PropertyChangedEventArgs e) => ApplyPanelLayout();

    private void HostWindow_SizeChanged(object sender, SizeChangedEventArgs e) =>
        _panelsViewModel?.Layout.UpdateWindowWidth(e.NewSize.Width);

    /// <summary>El máximo del panel lateral depende del ancho disponible: se recalcula al cambiar el tamaño.</summary>
    private void WorkArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) ApplyPanelLayout();
    }

    private double MaxSidePanelWidth() =>
        _panelsViewModel?.Layout.GetMaxSidePanelWidth(WorkArea.ActualWidth) ?? WorkspaceLayoutViewModel.SideMaxWidth;

    /// <summary>Lleva el estado de <see cref="WorkspaceLayoutViewModel"/> a las columnas.</summary>
    private void ApplyPanelLayout()
    {
        var vm = _panelsViewModel;
        if (vm == null || ParticipantsColumn == null) return;
        var layout = vm.Layout;

        // Participantes
        if (layout.IsParticipantsPanelCollapsed)
        {
            SetColumn(ParticipantsColumn, WorkspaceLayoutViewModel.CollapsedWidth, 0, double.PositiveInfinity);
            ParticipantsSplitter.IsEnabled = false;
        }
        else
        {
            SetColumn(ParticipantsColumn, layout.ParticipantsPanelWidth,
                WorkspaceLayoutViewModel.ParticipantsMinWidth, WorkspaceLayoutViewModel.ParticipantsMaxWidth);
            ParticipantsSplitter.IsEnabled = true;
        }

        // Panel lateral: oculto mientras se prepara una reunión nueva (todavía no hay resumen ni acta)
        if (vm.IsPreparingNewMeeting)
        {
            SetColumn(SideColumn, 0, 0, double.PositiveInfinity);
            SideSplitterColumn.Width = new GridLength(0);
            SidePanelSplitter.Visibility = Visibility.Collapsed;
            SidePanelCard.Visibility = Visibility.Collapsed;
            SideCollapsedStrip.Visibility = Visibility.Collapsed;
            return;
        }

        SideSplitterColumn.Width = new GridLength(10);
        SidePanelSplitter.Visibility = Visibility.Visible;

        if (layout.IsSidePanelEffectivelyCollapsed)
        {
            SetColumn(SideColumn, WorkspaceLayoutViewModel.CollapsedWidth, 0, double.PositiveInfinity);
            SidePanelSplitter.IsEnabled = false;
            SidePanelCard.Visibility = Visibility.Collapsed;
            SideCollapsedStrip.Visibility = Visibility.Visible;
        }
        else
        {
            // Ampliado: ocupa todo lo disponible aunque la ventana crezca; si no, el ancho guardado sin pasar del máximo
            var max = MaxSidePanelWidth();
            var width = layout.IsSidePanelWide ? max : Math.Min(layout.SidePanelWidth, max);
            SetColumn(SideColumn, width, WorkspaceLayoutViewModel.SideMinWidth, max);
            SidePanelSplitter.IsEnabled = true;
            SidePanelCard.Visibility = Visibility.Visible;
            SideCollapsedStrip.Visibility = Visibility.Collapsed;
        }
    }

    private static void SetColumn(ColumnDefinition column, double width, double min, double max)
    {
        column.MinWidth = 0;
        column.MaxWidth = double.PositiveInfinity;
        column.Width = new GridLength(width);
        column.MinWidth = min;
        column.MaxWidth = max;
    }

    private void PanelSplitter_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        var layout = _panelsViewModel?.Layout;
        if (layout == null) return;

        if (ReferenceEquals(sender, ParticipantsSplitter))
        {
            layout.CommitParticipantsPanelWidth(ParticipantsColumn.ActualWidth);
        }
        else if (ReferenceEquals(sender, SidePanelSplitter))
        {
            layout.CommitSidePanelWidth(SideColumn.ActualWidth);
        }
    }

    /// <summary>Botón «Ampliar / Restaurar» de la cabecera del panel lateral.</summary>
    private void SidePanelWiden_Click(object sender, RoutedEventArgs e)
    {
        _panelsViewModel?.Layout.ToggleWideSidePanel(MaxSidePanelWidth());
    }

    private void PanelSplitter_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var layout = _panelsViewModel?.Layout;
        if (layout == null) return;

        if (ReferenceEquals(sender, ParticipantsSplitter))
        {
            layout.ToggleParticipantsPanelCommand.Execute(null);
        }
        else if (ReferenceEquals(sender, SidePanelSplitter))
        {
            layout.ToggleSidePanelCommand.Execute(null);
        }
        e.Handled = true;
    }

    /// <summary>Icono de pestaña en la franja colapsada: abre el panel en esa pestaña.</summary>
    private void SideStripTab_Click(object sender, RoutedEventArgs e)
    {
        var vm = _panelsViewModel;
        if (vm == null || sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out var tab)) return;

        vm.WorkspaceRightTab = tab;
        if (vm.Layout.IsSidePanelEffectivelyCollapsed)
        {
            vm.Layout.ToggleSidePanelCommand.Execute(null);
        }
    }
}
