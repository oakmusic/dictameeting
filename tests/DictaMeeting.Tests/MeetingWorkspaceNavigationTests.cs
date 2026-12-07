using System.Collections.ObjectModel;
using DictaMeeting.AI.Services;
using DictaMeeting.App.ViewModels;
using DictaMeeting.Audio.Services;
using DictaMeeting.Diarization.Pipeline;
using DictaMeeting.Diarization.Services;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Infrastructure.Security;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Exporters;
using DictaMeeting.Meetings.Interfaces;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Services;
using DictaMeeting.Transcription.Services;
using Xunit;

namespace DictaMeeting.Tests;

public class MeetingWorkspaceNavigationTests
{
    internal class InMemoryRepo : IMeetingRepository
    {
        public List<Meeting> Meetings { get; } = new();

        public Task SaveMeetingAsync(Meeting meeting, CancellationToken cancellationToken = default)
        {
            var existing = Meetings.FirstOrDefault(m => m.Id == meeting.Id);
            if (existing != null)
            {
                Meetings.Remove(existing);
            }
            Meetings.Add(meeting);
            return Task.CompletedTask;
        }

        public Task SaveMeetingAsync(Meeting meeting, MeetingSessionParameters? parameters, CancellationToken cancellationToken = default)
            => SaveMeetingAsync(meeting, cancellationToken);

        public Task<Meeting?> GetMeetingAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(Meetings.FirstOrDefault(m => m.Id == id));

        public Task<IReadOnlyList<Meeting>> GetAllMeetingsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Meeting>>(Meetings.ToList());

        public string GetMeetingDirectoryPath(Meeting meeting) => Path.Combine(Path.GetTempPath(), meeting.Id);
        public string GetMeetingFileBaseName(Meeting meeting) => $"{meeting.Title}_{meeting.Date:yyyy-MM-dd_HH-mm}";
        public string GetAudioFilePath(Meeting meeting) => Path.Combine(GetMeetingDirectoryPath(meeting), "audio.wav");
    }

    internal static (MainViewModel vm, InMemoryRepo repo, MeetingService meetingService) CreateTestFixture()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"vm_nav_test_{Guid.NewGuid():N}.json");
        var userSettingsService = new UserSettingsService(tempFile);
        var repo = new InMemoryRepo();
        var meetingService = new MeetingService(repo);
        var docExporter = new DocumentExporter();
        var audioDeviceService = new AudioDeviceService();
        var audioCaptureService = new MockAudioCaptureService();
        var modelManager = new TwoPassModelSelectionTests.DummyModelManager();
        var transcriptionService = new MockTranscriptionService();
        var livePipeline = new TwoPassModelSelectionTests.DummyLivePipeline();
        var diarizationService = new PyAnnoteCommunity1DiarizationService();
        var speakerAligner = new SpeakerTranscriptAligner();
        var secureStorage = new WindowsDpapiSecureStorageService();
        var aiActaService = new OpenRouterActaService(new System.Net.Http.HttpClient(), secureStorage);

        var vm = new MainViewModel(
            meetingService,
            docExporter,
            repo,
            audioDeviceService,
            audioCaptureService,
            modelManager,
            transcriptionService,
            livePipeline,
            diarizationService,
            speakerAligner,
            aiActaService,
            secureStorage,
            userSettingsService);

        return (vm, repo, meetingService);
    }

    [Fact]
    public void MeetingService_OpenMeeting_SetsCurrentMeetingAndState()
    {
        var repo = new InMemoryRepo();
        var service = new MeetingService(repo);

        var meeting = new Meeting
        {
            Id = "meet-101",
            Title = "Reunión Estratégica",
            State = MeetingState.Completed,
            Date = DateTime.Now.AddDays(-2)
        };

        bool eventFired = false;
        service.StateChanged += (_, s) =>
        {
            if (s == MeetingState.Completed) eventFired = true;
        };

        service.OpenMeeting(meeting);

        Assert.Equal(meeting, service.CurrentMeeting);
        Assert.Equal(MeetingState.Completed, service.CurrentState);
        Assert.True(eventFired);
    }

    [Fact]
    public async Task SelectingMeetingInList_DoesNotLoadItIntoTheMeetingPage()
    {
        var (vm, repo, meetingService) = CreateTestFixture();

        await repo.SaveMeetingAsync(new Meeting
        {
            Id = "m1",
            Title = "Reunión Alfa",
            State = MeetingState.Completed,
            Transcript = new List<TranscriptSegment> { new() { SpeakerId = "SPEAKER_00", Text = "Texto de la reunión Alfa" } }
        });

        // La app arranca en «Reuniones»
        Assert.Equal(MainViewModel.HomePageTab, vm.SelectedNavigationTab);
        Assert.True(vm.IsHomePage);
        await vm.LoadSavedMeetingsAsync();

        // Seleccionar no abre ni carga nada (F4): solo el clic en la fila (OpenMeetingCommand) abre la reunión
        vm.SelectedHistoricalMeeting = vm.SavedMeetings.First(x => x.Id == "m1");

        Assert.Equal(MainViewModel.HomePageTab, vm.SelectedNavigationTab);
        Assert.Null(meetingService.CurrentMeeting);
        Assert.Empty(vm.TranscriptSegments);
    }

    [Fact]
    public async Task BackToMeetings_ReturnsToHomeAndKeepsOpenMeeting()
    {
        var (vm, repo, _) = CreateTestFixture();
        await repo.SaveMeetingAsync(new Meeting { Id = "m1", Title = "Reunión Alfa", State = MeetingState.Completed });
        await vm.LoadSavedMeetingsAsync();

        await vm.OpenMeetingCommand.ExecuteAsync(vm.SavedMeetings[0]);
        Assert.True(vm.IsMeetingPage);

        vm.ShowMeetingsHomeCommand.Execute(null);

        Assert.True(vm.IsHomePage);
        Assert.Equal("m1", vm.CurrentOpenMeeting?.Id);
    }

    [Fact]
    public async Task Search_FiltersInMemoryByTitleParticipantAndTranscript()
    {
        var (vm, repo, _) = CreateTestFixture();
        await repo.SaveMeetingAsync(new Meeting { Id = "a", Title = "Presupuesto 2027", State = MeetingState.Completed, Date = DateTime.Now });
        await repo.SaveMeetingAsync(new Meeting
        {
            Id = "b",
            Title = "Comité",
            State = MeetingState.Completed,
            Date = DateTime.Now.AddHours(-1),
            ExpectedParticipants = new List<string> { "Lucía Pérez" }
        });
        await repo.SaveMeetingAsync(new Meeting
        {
            Id = "c",
            Title = "Seguimiento",
            State = MeetingState.Completed,
            Date = DateTime.Now.AddHours(-2),
            Transcript = new List<TranscriptSegment> { new() { SpeakerId = "SPEAKER_00", Text = "Hablamos del contrato de mantenimiento" } }
        });
        await vm.LoadSavedMeetingsAsync();
        Assert.Equal(3, vm.SavedMeetings.Count);

        // Se borra todo del disco: si la búsqueda releyera el repositorio, no encontraría nada
        repo.Meetings.Clear();

        vm.HistorySearchQuery = "presupuesto";
        Assert.Equal(new[] { "a" }, vm.SavedMeetings.Select(m => m.Id));

        vm.HistorySearchQuery = "lucía";
        Assert.Equal(new[] { "b" }, vm.SavedMeetings.Select(m => m.Id));

        vm.HistorySearchQuery = "contrato";
        Assert.Equal(new[] { "c" }, vm.SavedMeetings.Select(m => m.Id));

        vm.HistorySearchQuery = "nada parecido";
        Assert.Empty(vm.SavedMeetings);
        Assert.True(vm.HasNoSearchResults);
        Assert.False(vm.HasNoMeetings);

        vm.HistorySearchQuery = string.Empty;
        Assert.Equal(3, vm.SavedMeetings.Count);
    }

    [Fact]
    public async Task EmptyHistory_ShowsEmptyState()
    {
        var (vm, _, _) = CreateTestFixture();
        await vm.LoadSavedMeetingsAsync();

        Assert.True(vm.HasNoMeetings);
        Assert.False(vm.HasNoSearchResults);
    }

    [Theory]
    [InlineData("2026-12-09 18:00", MeetingDateGroup.Today)]
    [InlineData("2026-12-08 09:00", MeetingDateGroup.Yesterday)]
    [InlineData("2026-12-07 09:00", MeetingDateGroup.ThisWeek)]   // lunes de la misma semana
    [InlineData("2026-12-06 09:00", MeetingDateGroup.ThisMonth)]  // domingo anterior
    [InlineData("2026-12-01 09:00", MeetingDateGroup.ThisMonth)]
    [InlineData("2026-11-30 09:00", MeetingDateGroup.Older)]
    public void DateGroup_IsComputedFromTheMeetingDay(string date, MeetingDateGroup expected)
    {
        var now = new DateTime(2026, 12, 9, 20, 0, 0); // miércoles
        Assert.Equal(expected, MeetingHistoryItemViewModel.GetDateGroup(DateTime.Parse(date, System.Globalization.CultureInfo.InvariantCulture), now));
    }

    [Fact]
    public void RowStatusBadge_OnlyMarksExceptions()
    {
        var completed = new MeetingHistoryItemViewModel(new Meeting { ProcessingStatus = ProcessingStatus.Completed });
        Assert.False(completed.HasStatusBadge);

        var failed = new MeetingHistoryItemViewModel(new Meeting { ProcessingStatus = ProcessingStatus.Error });
        Assert.True(failed.HasStatusBadge);

        var processing = new MeetingHistoryItemViewModel(new Meeting { ProcessingStatus = ProcessingStatus.Processing, ProcessingProgress = 0.45 });
        Assert.Contains("45", processing.StatusBadgeText);

        completed.IsRecordingNow = true;
        Assert.True(completed.HasStatusBadge);
    }

    [Fact]
    public void RecordingPill_IsHiddenOnTheMeetingPageAndWhenNotRecording()
    {
        var (vm, _, _) = CreateTestFixture();

        Assert.False(vm.ShowRecordingPill);

        vm.CurrentState = MeetingState.Recording;
        Assert.True(vm.IsHomePage);
        Assert.True(vm.ShowRecordingPill);

        vm.ShowMeetingPageCommand.Execute(null);
        Assert.False(vm.ShowRecordingPill);

        vm.ShowMeetingsHomeCommand.Execute(null);
        Assert.True(vm.ShowRecordingPill);

        vm.CurrentState = MeetingState.Completed;
        Assert.False(vm.ShowRecordingPill);
    }

    [Fact]
    public void Settings_WhileRecording_KeepsThePillVisibleAndBackReturnsToTheMeeting()
    {
        var (vm, _, _) = CreateTestFixture();

        vm.CurrentState = MeetingState.Recording;
        vm.ShowMeetingPageCommand.Execute(null);
        Assert.False(vm.ShowRecordingPill);

        // Ajustes es una página más: la grabación sigue a la vista y no se pierde la reunión
        vm.OpenGlobalSettingsCommand.Execute(null);
        Assert.True(vm.IsSettingsPage);
        Assert.False(vm.IsMeetingPage);
        Assert.True(vm.ShowRecordingPill);

        vm.CloseSettingsCommand.Execute(null);
        Assert.True(vm.IsMeetingPage);
        Assert.False(vm.ShowRecordingPill);
        Assert.True(vm.IsRecording);
    }

    [Fact]
    public async Task OpenMeetingCommand_LoadsFullMeetingIntoWorkspaceAndSwitchesTab()
    {
        var (vm, repo, _) = CreateTestFixture();

        var start = DateTimeOffset.Now.AddHours(-1);
        var end = start.AddMinutes(45);

        var meeting = new Meeting
        {
            Id = "meet-full",
            Title = "Proyecto Horizonte",
            State = MeetingState.Completed,
            Date = new DateTime(2026, 9, 25, 10, 0, 0),
            StartTime = start,
            EndTime = end,
            Transcript = new List<TranscriptSegment>
            {
                new() { SpeakerId = "SPEAKER_00", Text = "Primer punto del día.", StartTime = TimeSpan.Zero, EndTime = TimeSpan.FromSeconds(5) },
                new() { SpeakerId = "SPEAKER_01", Text = "De acuerdo con el presupuesto.", StartTime = TimeSpan.FromSeconds(6), EndTime = TimeSpan.FromSeconds(12) }
            },
            Participants = new List<Speaker>
            {
                new() { Id = "SPEAKER_00", DisplayName = "Carlos" },
                new() { Id = "SPEAKER_01", DisplayName = "Elena" }
            },
            SummaryText = "Acuerdo sobre el presupuesto.",
            ActaMarkdown = "# Acta Oficial\nSe aprueba el presupuesto."
        };

        await repo.SaveMeetingAsync(meeting);
        await vm.LoadSavedMeetingsAsync();

        var histItem = vm.SavedMeetings.First(x => x.Id == "meet-full");
        vm.SelectedHistoricalMeeting = histItem;
        vm.SelectedNavigationTab = 1;

        // Act: El usuario pulsa [ Ver reunión ]
        await vm.OpenMeetingCommand.ExecuteAsync(histItem);

        // Assert: Pestaña cambia a Reunión (0)
        Assert.Equal(0, vm.SelectedNavigationTab);

        // El workspace contiene la reunión abierta
        Assert.Equal("Proyecto Horizonte", vm.MeetingTitle);
        Assert.Equal("meet-full", vm.CurrentOpenMeeting?.Id);
        Assert.True(vm.IsOpenMeetingCompleted);

        // Segmentos completos cargados
        Assert.Equal(2, vm.TranscriptSegments.Count);
        Assert.Equal("Primer punto del día.", vm.TranscriptSegments[0].Text);
        Assert.Equal("Carlos", vm.TranscriptSegments[0].SpeakerDisplayName);
        Assert.Equal("De acuerdo con el presupuesto.", vm.TranscriptSegments[1].Text);
        Assert.Equal("Elena", vm.TranscriptSegments[1].SpeakerDisplayName);

        // Participantes cargados
        Assert.Equal(2, vm.Participants.Count);
        Assert.Contains(vm.Participants, p => p.DisplayName == "Carlos");
        Assert.Contains(vm.Participants, p => p.DisplayName == "Elena");

        // Resumen cargado
        Assert.Single(vm.LiveSummaryCards);
        Assert.Equal("Acuerdo sobre el presupuesto.", vm.LiveSummaryCards[0].Text);

        // Acta cargada
        Assert.Equal("# Acta Oficial\nSe aprueba el presupuesto.", vm.GeneratedActaMarkdown);
    }

    [Fact]
    public async Task RenameMeetingTitle_OnCompletedMeeting_PersistsToRepository()
    {
        var (vm, repo, _) = CreateTestFixture();

        var meeting = new Meeting
        {
            Id = "meet-rename",
            Title = "Título Antiguo",
            State = MeetingState.Completed
        };
        await repo.SaveMeetingAsync(meeting);
        await vm.LoadSavedMeetingsAsync();

        var histItem = vm.SavedMeetings.First(x => x.Id == "meet-rename");
        await vm.OpenMeetingCommand.ExecuteAsync(histItem);

        // Act: Editar título
        vm.StartEditMeetingTitleCommand.Execute(null);
        Assert.True(vm.IsEditingMeetingTitle);

        vm.MeetingTitle = "Título Nuevo y Renovado";
        vm.FinishEditMeetingTitleCommand.Execute(null);

        // Assert
        Assert.False(vm.IsEditingMeetingTitle);
        Assert.Equal("Título Nuevo y Renovado", vm.MeetingTitle);

        var persisted = await repo.GetMeetingAsync("meet-rename");
        Assert.NotNull(persisted);
        Assert.Equal("Título Nuevo y Renovado", persisted.Title);
    }

    [Fact]
    public void CreateNewMeetingCommand_CreatesAndOpensFreshMeetingImmediately()
    {
        var (vm, repo, meetingService) = CreateTestFixture();

        vm.SelectedNavigationTab = 1;

        // Act: Pulsar "+ Nueva Reunión"
        vm.CreateNewMeetingCommand.Execute(null);

        // Assert: Abre automáticamente en pestaña 0
        Assert.Equal(0, vm.SelectedNavigationTab);
        Assert.Null(meetingService.CurrentMeeting);
        Assert.StartsWith("Reunión ", vm.MeetingTitle);
        Assert.True(vm.IsPreparedNewMeeting);
        Assert.False(vm.IsOpenMeetingCompleted);
        Assert.Empty(vm.TranscriptSegments);
    }

    [Fact]
    public void MeetingHistoryItemViewModel_PreviewProperties_AreAccurate()
    {
        var start = DateTimeOffset.Now.AddMinutes(-30);
        var end = start.AddMinutes(22);

        var meeting = new Meeting
        {
            Id = "preview-test",
            Title = "Reunión de Prueba",
            StartTime = start,
            EndTime = end,
            Transcript = new List<TranscriptSegment>
            {
                new() { SpeakerId = "SPEAKER_00", Text = "Primera frase del preview.", StartTime = TimeSpan.FromSeconds(2), EndTime = TimeSpan.FromSeconds(5) },
                new() { SpeakerId = "SPEAKER_01", Text = "Segunda frase.", StartTime = TimeSpan.FromSeconds(6), EndTime = TimeSpan.FromSeconds(8) }
            },
            Participants = new List<Speaker>
            {
                new() { Id = "SPEAKER_00", DisplayName = "Aritz" },
                new() { Id = "SPEAKER_01", DisplayName = "Iker" }
            },
            SummaryText = "Resumen de prueba.",
            ActaMarkdown = "Acta generada."
        };

        var vm = new MeetingHistoryItemViewModel(meeting);

        Assert.Equal("Reunión de Prueba", vm.Title);
        Assert.True(vm.HasSummary);
        Assert.Equal("Resumen de prueba.", vm.SummaryPreview);
        Assert.True(vm.HasActa);
        Assert.Equal(DictaMeeting.App.Services.LocalizationManager.Instance["History_Acta_Status_Done"], vm.ActaStatusText);
        Assert.Equal("Aritz, Iker", vm.ParticipantsPreviewText);
        Assert.Equal(2, vm.PreviewSegments.Count);
        Assert.Contains("Primera frase del preview", vm.TranscriptPreview);
    }
}
