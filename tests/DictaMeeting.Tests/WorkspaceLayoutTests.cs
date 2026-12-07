using DictaMeeting.App.ViewModels;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Meetings.Enums;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>
/// Fase 2 · paso 3: paneles de la página de reunión y estado «Preparar» sin modal.
/// </summary>
public class WorkspaceLayoutTests
{
    [Fact]
    public void Defaults_MatchTheSpec()
    {
        var layout = new WorkspaceLayoutViewModel();

        Assert.Equal(260, layout.ParticipantsPanelWidth);
        Assert.Equal(380, layout.SidePanelWidth);
        Assert.False(layout.IsParticipantsPanelCollapsed);
        Assert.False(layout.IsSidePanelEffectivelyCollapsed);
    }

    [Fact]
    public void NarrowWindow_CollapsesSidePanel_UntilTheUserOpensIt()
    {
        var layout = new WorkspaceLayoutViewModel();

        layout.UpdateWindowWidth(1050);
        Assert.True(layout.IsSidePanelEffectivelyCollapsed);
        Assert.False(layout.IsSidePanelCollapsed); // no se guarda como preferencia

        // El usuario lo abre a mano: se respeta mientras la ventana siga estrecha
        layout.ToggleSidePanelCommand.Execute(null);
        Assert.False(layout.IsSidePanelEffectivelyCollapsed);
        layout.UpdateWindowWidth(1000);
        Assert.False(layout.IsSidePanelEffectivelyCollapsed);

        // Al volver a una ventana ancha y estrecharla otra vez, se colapsa solo de nuevo
        layout.UpdateWindowWidth(1400);
        layout.UpdateWindowWidth(1000);
        Assert.True(layout.IsSidePanelEffectivelyCollapsed);
    }

    [Fact]
    public void Widths_AreClampedAndSaved()
    {
        var saves = 0;
        var layout = new WorkspaceLayoutViewModel(() => saves++);

        layout.CommitParticipantsPanelWidth(50);
        layout.CommitSidePanelWidth(5000);
        layout.ToggleParticipantsPanelCommand.Execute(null);

        Assert.Equal(WorkspaceLayoutViewModel.ParticipantsMinWidth, layout.ParticipantsPanelWidth);
        Assert.Equal(WorkspaceLayoutViewModel.SideMaxWidth, layout.SidePanelWidth);
        Assert.True(saves >= 3);

        var settings = new UserSettings();
        layout.ApplyTo(settings);
        var restored = new WorkspaceLayoutViewModel();
        restored.LoadFrom(settings);

        Assert.Equal(layout.ParticipantsPanelWidth, restored.ParticipantsPanelWidth);
        Assert.Equal(layout.SidePanelWidth, restored.SidePanelWidth);
        Assert.True(restored.IsParticipantsPanelCollapsed);
    }

    [Fact]
    public void LoadFrom_IgnoresInvalidStoredWidths()
    {
        var layout = new WorkspaceLayoutViewModel();
        layout.LoadFrom(new UserSettings { ParticipantsPanelWidth = double.NaN, SidePanelWidth = -3 });

        Assert.Equal(WorkspaceLayoutViewModel.ParticipantsDefaultWidth, layout.ParticipantsPanelWidth);
        Assert.Equal(WorkspaceLayoutViewModel.SideDefaultWidth, layout.SidePanelWidth);
    }

    [Fact]
    public async Task PreparingNewMeeting_KeepsLevelMetersOn_AndStopsThemElsewhere()
    {
        var (vm, _, _) = MeetingWorkspaceNavigationTests.CreateTestFixture();

        // En «Reuniones» no se escucha ningún dispositivo
        Assert.False(vm.IsPreparingNewMeeting);
        Assert.False(vm.IsMonitoringAudio);

        // Nueva reunión: página de reunión en estado Preparar, vúmetros activos sin pulsar nada
        vm.CreateNewMeetingCommand.Execute(null);
        await WaitUntilAsync(() => vm.IsMonitoringAudio);
        Assert.True(vm.IsPreparingNewMeeting);

        // Volver a «Reuniones» los apaga
        vm.ShowMeetingsHomeCommand.Execute(null);
        await WaitUntilAsync(() => !vm.IsMonitoringAudio);

        // Al volver a la preparación se encienden de nuevo; al empezar a grabar se apagan
        vm.ShowMeetingPageCommand.Execute(null);
        await WaitUntilAsync(() => vm.IsMonitoringAudio);
        vm.CurrentState = MeetingState.Recording;
        await WaitUntilAsync(() => !vm.IsMonitoringAudio);
        Assert.False(vm.IsPreparingNewMeeting);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }
        Assert.True(condition());
    }
}
