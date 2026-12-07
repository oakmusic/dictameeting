using DictaMeeting.App.Services;
using DictaMeeting.App.ViewModels;
using DictaMeeting.Audio.Services;
using DictaMeeting.Diarization.Pipeline;
using DictaMeeting.Diarization.Services;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Infrastructure.Security;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Exporters;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Services;
using DictaMeeting.Transcription.Services;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>
/// Regresiones de la auditoría de la Fase 1 (doc/dev_doc/AUDITORIA_FASE1.md): F1–F4.
/// </summary>
public class Phase1DataSafetyTests : IDisposable
{
    private readonly string _baseDir;

    public Phase1DataSafetyTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "DictaMeeting_Phase1_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseDir);
    }

    public void Dispose()
    {
        // El ViewModel puede terminar de escribir sus ajustes justo después del test:
        // reintentar unos instantes para no dejar carpetas huérfanas en %TEMP%
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(_baseDir))
                {
                    Directory.Delete(_baseDir, recursive: true);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }

            Thread.Sleep(100);
            if (!Directory.Exists(_baseDir))
            {
                return;
            }
        }
    }

    private LocalFileMeetingRepository CreateRepository() => new(new DocumentExporter(), _baseDir);

    private string[] MeetingDirectories() => Directory.GetDirectories(_baseDir);

    // ---------------------------------------------------------------------------------------------
    // F1: renombrar una reunión no debe crear una segunda carpeta ni duplicarla en el historial
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task F1_RenamingMeeting_KeepsSingleFolderAndSingleHistoryEntry()
    {
        var repo = CreateRepository();
        var meeting = new Meeting { Title = "Titulo Original", StartTime = DateTimeOffset.Now };
        await repo.SaveMeetingAsync(meeting);

        meeting.Title = "Titulo Nuevo";
        await repo.SaveMeetingAsync(meeting);

        Assert.Single(MeetingDirectories());
        var all = await repo.GetAllMeetingsAsync();
        var only = Assert.Single(all);
        Assert.Equal("Titulo Nuevo", only.Title);
    }

    [Fact]
    public async Task F1_RenamingMeetingLoadedFromDisk_KeepsItsOriginalFolder()
    {
        var repo = CreateRepository();
        var meeting = new Meeting { Title = "Comite", StartTime = DateTimeOffset.Now };
        await repo.SaveMeetingAsync(meeting);
        var originalDir = repo.GetMeetingDirectoryPath(meeting);

        // Copia nueva leída del disco (como hace el historial o el procesamiento en segundo plano)
        var reloaded = await repo.GetMeetingAsync(meeting.Id);
        Assert.NotNull(reloaded);
        reloaded!.Title = "Comite Asesor";
        await repo.SaveMeetingAsync(reloaded);

        Assert.Equal(originalDir, repo.GetMeetingDirectoryPath(reloaded));
        Assert.Single(MeetingDirectories());
        Assert.Equal("Comite Asesor", (await repo.GetMeetingAsync(meeting.Id))!.Title);
    }

    [Fact]
    public async Task F1_LegacyDuplicateFolders_AreShownOnce_AndDeletingRemovesEveryCopy()
    {
        var repo = CreateRepository();
        var meeting = new Meeting { Title = "Version Antigua", StartTime = DateTimeOffset.Now };
        await repo.SaveMeetingAsync(meeting);

        // Simula el comportamiento de versiones anteriores: la carpeta seguía al título
        await Task.Delay(50);
        meeting.Title = "Version Renombrada";
        meeting.StorageFolderName = null;
        meeting.StorageFileBaseName = null;
        await repo.SaveMeetingAsync(meeting);
        Assert.Equal(2, MeetingDirectories().Length);

        var all = await repo.GetAllMeetingsAsync();
        var only = Assert.Single(all);
        Assert.Equal("Version Renombrada", only.Title);
        Assert.Equal("Version Renombrada", (await repo.GetMeetingAsync(meeting.Id))!.Title);

        Assert.True(await repo.DeleteMeetingAsync(meeting.Id));
        Assert.Empty(MeetingDirectories());
        Assert.Empty(await repo.GetAllMeetingsAsync());
    }

    // ---------------------------------------------------------------------------------------------
    // F2: si no hay modelo y no se puede continuar, la reunión no debe quedarse "preparándose"
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task F2_StartWithoutAnyInstalledModel_ReturnsToIdleWithoutStartingAMeeting()
    {
        var tempSettings = Path.Combine(_baseDir, "settings.json");
        var repo = new MeetingWorkspaceNavigationTests.InMemoryRepo();
        var meetingService = new MeetingService(repo);
        var modelManager = new TwoPassModelSelectionTests.DummyModelManager();
        modelManager.DownloadedModels.Clear();
        var secureStorage = new WindowsDpapiSecureStorageService();

        var vm = new MainViewModel(
            meetingService,
            new DocumentExporter(),
            repo,
            new AudioDeviceService(),
            new MockAudioCaptureService(),
            modelManager,
            new MockTranscriptionService(),
            new TwoPassModelSelectionTests.DummyLivePipeline(),
            new PyAnnoteCommunity1DiarizationService(),
            new SpeakerTranscriptAligner(),
            new DictaMeeting.AI.Services.OpenRouterActaService(new HttpClient(), secureStorage),
            secureStorage,
            new UserSettingsService(tempSettings));
        vm.ShowRecordingNotice = false;

        await vm.StartMeetingCommand.ExecuteAsync(null);

        Assert.Equal(MeetingState.Idle, vm.CurrentState);
        Assert.False(vm.IsStartingMeeting);
        Assert.False(vm.IsRecording);
        Assert.True(vm.CanStartMeeting);
        Assert.Null(meetingService.CurrentMeeting);
        Assert.DoesNotContain("Grabando", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------------------------------------
    // F3: lo que el usuario edita durante el procesamiento final no debe perderse
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task F3_UserEditsMadeDuringBackgroundProcessing_SurviveTheFinalSave()
    {
        var repo = CreateRepository();
        var audioPath = Path.Combine(_baseDir, "audio.mp3");
        await File.WriteAllBytesAsync(audioPath, new byte[256]);

        var start = DateTimeOffset.Now.AddMinutes(-5);
        var meeting = new Meeting
        {
            Title = "Titulo Original",
            StartTime = start,
            EndTime = start.AddMinutes(5),
            State = MeetingState.Completed,
            ProcessingStatus = ProcessingStatus.Pending,
            AudioFilePath = audioPath,
            Participants = { new Speaker { Id = "SPEAKER_00", DisplayName = "SPEAKER_00" } },
            Transcript =
            {
                new TranscriptSegment
                {
                    SpeakerId = "SPEAKER_00",
                    SpeakerDisplayName = "SPEAKER_00",
                    Text = "Texto provisional.",
                    StartTime = TimeSpan.Zero,
                    EndTime = TimeSpan.FromSeconds(5)
                }
            }
        };
        await repo.SaveMeetingAsync(meeting);

        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var transcriber = new MeetingBackgroundProcessingTests.DelayableTranscriptionService
        {
            ProcessingGate = gate,
            ProcessingStartedSignal = started
        };
        var processing = new MeetingProcessingService(
            repo,
            transcriber,
            new MeetingBackgroundProcessingTests.TestModelManager(),
            new MeetingBackgroundProcessingTests.MockDiarizationService(),
            new SpeakerTranscriptAligner());

        var job = processing.EnqueueOrProcessAsync(meeting.Id, "Base", ProcessingMode.TranscriptionAndDiarization);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Mientras se transcribe, el usuario renombra la reunión, nombra la voz y añade un participante
        var uiCopy = (await repo.GetMeetingAsync(meeting.Id))!;
        uiCopy.Title = "Titulo Renombrado";
        uiCopy.UpdateSpeakerDisplayName("SPEAKER_00", "Ana");
        uiCopy.ExpectedParticipants.Add("Luis");
        await repo.SaveMeetingAsync(uiCopy);

        gate.SetResult(true);
        await job.WaitAsync(TimeSpan.FromSeconds(30));

        var final = (await repo.GetMeetingAsync(meeting.Id))!;
        Assert.Equal(ProcessingStatus.Completed, final.ProcessingStatus);
        Assert.Contains(final.Transcript, s => s.Text.Contains("Transcripción final"));
        Assert.Equal("Titulo Renombrado", final.Title);
        Assert.Contains("Luis", final.ExpectedParticipants);
        Assert.Contains(final.Participants, p => p.DisplayName == "Ana");
        Assert.Single(MeetingDirectories());
    }

    [Fact]
    public void F3_ApplyProcessingResultsFrom_CopiesCentroidsAndStatuses()
    {
        var open = new Meeting { Id = "m", ProcessingStatus = ProcessingStatus.Pending, DiarizationStatus = DiarizationStatus.Pending };
        var processed = new Meeting
        {
            Id = "m",
            ProcessingStatus = ProcessingStatus.Completed,
            DiarizationStatus = DiarizationStatus.Completed,
            TranscriptionStatus = TranscriptionStatus.Completed,
            ProcessingModel = "Qwen3_17B",
            SpeakerCentroids = { ["SPEAKER_00"] = new[] { 0.1f, 0.2f } },
            Participants = { new Speaker { Id = "SPEAKER_00", DisplayName = "SPEAKER_00" } },
            Transcript = { new TranscriptSegment { SpeakerId = "SPEAKER_00", Text = "final" } }
        };
        var transcriptList = open.Transcript;

        open.ApplyProcessingResultsFrom(processed);

        Assert.Same(transcriptList, open.Transcript);
        Assert.Single(open.Transcript);
        Assert.Equal(ProcessingStatus.Completed, open.ProcessingStatus);
        Assert.Equal(DiarizationStatus.Completed, open.DiarizationStatus);
        Assert.Equal(TranscriptionStatus.Completed, open.TranscriptionStatus);
        Assert.Equal("Qwen3_17B", open.ProcessingModel);
        Assert.True(open.SpeakerCentroids.ContainsKey("SPEAKER_00"));
    }

    // ---------------------------------------------------------------------------------------------
    // F4: mirar el historial no debe borrar una reunión nueva en preparación
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task F4_BrowsingHistory_DoesNotOverwriteNewMeetingBeingPrepared()
    {
        var (vm, repo, meetingService) = MeetingWorkspaceNavigationTests.CreateTestFixture();
        repo.Meetings.Add(new Meeting
        {
            Id = "old",
            Title = "Reunión Antigua",
            State = MeetingState.Completed,
            Transcript = { new TranscriptSegment { SpeakerId = "SPEAKER_00", Text = "Texto antiguo" } }
        });

        // El usuario prepara una reunión nueva
        vm.MeetingTitle = "Kick-off Proyecto";
        vm.FinishEditMeetingTitleCommand.Execute(null);
        vm.RealParticipants.Add("Ana");
        Assert.True(vm.HasUnsavedNewMeetingPreparation);

        // ...y entra en el historial, que selecciona la primera reunión automáticamente
        await vm.LoadSavedMeetingsAsync();
        Assert.NotNull(vm.SelectedHistoricalMeeting);

        Assert.Null(meetingService.CurrentMeeting);
        Assert.Equal("Kick-off Proyecto", vm.MeetingTitle);
        Assert.Contains("Ana", vm.RealParticipants);

        // "Ver reunión" sigue abriendo la reunión de forma explícita
        await vm.OpenMeetingCommand.ExecuteAsync(vm.SelectedHistoricalMeeting);
        Assert.Equal("old", meetingService.CurrentMeeting?.Id);
        Assert.False(vm.HasUnsavedNewMeetingPreparation);
    }
}
