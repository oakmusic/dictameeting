using DictaMeeting.AI.Interfaces;
using DictaMeeting.AI.Models;
using DictaMeeting.AI.Services;
using DictaMeeting.App.ViewModels;
using DictaMeeting.Audio.Events;
using DictaMeeting.Audio.Interfaces;
using DictaMeeting.Audio.Models;
using DictaMeeting.Audio.Services;
using DictaMeeting.Diarization.Interfaces;
using DictaMeeting.Diarization.Models;
using DictaMeeting.Diarization.Pipeline;
using DictaMeeting.Diarization.Services;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Infrastructure.Security;
using DictaMeeting.Meetings.Exporters;
using DictaMeeting.Meetings.Interfaces;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Services;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using DictaMeeting.Transcription.Services;
using Xunit;

namespace DictaMeeting.Tests;

public class TwoPassModelSelectionTests
{
    internal class DummyMeetingRepository : IMeetingRepository
    {
        public List<Meeting> SavedMeetings { get; } = new();

        public Task SaveMeetingAsync(Meeting meeting, CancellationToken cancellationToken = default)
        {
            SavedMeetings.Add(meeting);
            return Task.CompletedTask;
        }

        public Task SaveMeetingAsync(Meeting meeting, MeetingSessionParameters? parameters, CancellationToken cancellationToken = default)
        {
            SavedMeetings.Add(meeting);
            return Task.CompletedTask;
        }

        public Task<Meeting?> GetMeetingAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(SavedMeetings.FirstOrDefault(m => m.Id == id));

        public Task<IReadOnlyList<Meeting>> GetAllMeetingsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Meeting>>(SavedMeetings);

        public string GetMeetingDirectoryPath(Meeting meeting)
        {
            var dir = Path.Combine(Path.GetTempPath(), "DictaMeetingTests", meeting.Id);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            return dir;
        }

        public string GetMeetingFileBaseName(Meeting meeting) => $"{meeting.Title}_{meeting.Date:yyyy-MM-dd_HH-mm}";
        public string GetAudioFilePath(Meeting meeting) => Path.Combine(GetMeetingDirectoryPath(meeting), "audio.mp3");
    }

    internal class DummyModelManager : IModelManager
    {
        public string ModelsDirectory { get; private set; } = "C:\\test\\models";
        public HashSet<ModelSize> DownloadedModels { get; } = Enum.GetValues<ModelSize>().ToHashSet();
        public void SetModelsDirectory(string path) => ModelsDirectory = path;

        public Task<HardwareCapabilities> DetectHardwareAsync()
        {
            return Task.FromResult(new HardwareCapabilities
            {
                CpuLogicalCores = 8,
                TotalRamGb = 16.0,
                RecommendedModel = ModelSize.Qwen3_06B,
                RecommendedLiveModel = ModelSize.Qwen3_06B,
                RecommendedFinalModel = ModelSize.Qwen3_17B
            });
        }

        public IReadOnlyList<TranscriptionModelInfo> GetAvailableModels()
        {
            return new List<TranscriptionModelInfo>
            {
                new() { Size = ModelSize.Qwen3_06B, Name = "Qwen3_06B", IsDownloaded = DownloadedModels.Contains(ModelSize.Qwen3_06B) },
                new() { Size = ModelSize.Qwen3_17B, Name = "Qwen3_17B", IsDownloaded = DownloadedModels.Contains(ModelSize.Qwen3_17B) },
                new() { Size = ModelSize.Tiny, Name = "Tiny", IsDownloaded = DownloadedModels.Contains(ModelSize.Tiny) },
                new() { Size = ModelSize.Base, Name = "Base", IsDownloaded = DownloadedModels.Contains(ModelSize.Base) },
                new() { Size = ModelSize.Small, Name = "Small", IsDownloaded = DownloadedModels.Contains(ModelSize.Small) },
                new() { Size = ModelSize.Medium, Name = "Medium", IsDownloaded = DownloadedModels.Contains(ModelSize.Medium) },
                new() { Size = ModelSize.LargeV3Turbo, Name = "LargeV3Turbo", IsDownloaded = DownloadedModels.Contains(ModelSize.LargeV3Turbo) },
            };
        }

        public Task<string> EnsureModelDownloadedAsync(ModelSize modelSize, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
        {
            return Task.FromResult($"dummy_path_{modelSize}.bin");
        }

        public bool DeleteModel(ModelSize modelSize) => true;

        public bool IsDiarizationModelDownloaded() => true;
        public Task<string> EnsureDiarizationModelDownloadedAsync(IProgress<double>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult("dummy_diarization_path");
    }

    internal class DummyLivePipeline : ILiveTranscriptionPipeline
    {
        public event EventHandler<TranscriptSegment>? SegmentProduced
        {
            add { }
            remove { }
        }
        public bool IsRunning { get; private set; }

        public Task StartAsync(TimeSpan startOffset = default, CancellationToken cancellationToken = default)
        {
            IsRunning = true;
            return Task.CompletedTask;
        }

        public Task StopAsync()
        {
            IsRunning = false;
            return Task.CompletedTask;
        }

        public void EnqueueAudioChunk(byte[] pcmData) { }
        public void EnqueueAudioChunk(byte[] pcmData, bool isMicrophoneDominant, float micRms = 0f, float loopbackRms = 0f) { }

        public void Dispose() { }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private (MainViewModel vm, MockTranscriptionService transcriber, DummyMeetingRepository repo) CreateViewModel(
        DummyModelManager? modelManager = null)
    {
        var repo = new DummyMeetingRepository();
        var meetingService = new MeetingService(repo);
        var docExporter = new DocumentExporter();
        var audioDeviceService = new AudioDeviceService();
        var audioCaptureService = new MockAudioCaptureService();
        modelManager ??= new DummyModelManager();
        var transcriptionService = new MockTranscriptionService();
        var livePipeline = new DummyLivePipeline();
        var diarizationService = new PyAnnoteCommunity1DiarizationService();
        var speakerAligner = new SpeakerTranscriptAligner();
        var aiActaService = new OpenRouterActaService(new HttpClient(), new WindowsDpapiSecureStorageService());
        var secureStorage = new WindowsDpapiSecureStorageService();
        var tempFile = Path.Combine(Path.GetTempPath(), $"user_settings_test_{Guid.NewGuid():N}.json");
        var userSettingsService = new DictaMeeting.Infrastructure.Persistence.UserSettingsService(tempFile);
        userSettingsService.SaveSettings(new UserSettings { ShowRecordingNotice = false });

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

        return (vm, transcriptionService, repo);
    }

    [Fact]
    public void TwoPass_InitializesAvailableLiveAndFinalModels_Correctly()
    {
        var (vm, _, _) = CreateViewModel();

        Assert.NotEmpty(vm.AvailableLiveModels);
        Assert.NotEmpty(vm.AvailableFinalModels);

        // En Vivo debe tener modo automático y modelos ligeros
        Assert.Contains(vm.AvailableLiveModels, m => m.IsAutomatic);
        Assert.Contains(vm.AvailableLiveModels, m => m.ModelSize == ModelSize.Tiny);
        Assert.Contains(vm.AvailableLiveModels, m => m.ModelSize == ModelSize.Base);

        // Final debe tener opción Automático y opción Mismo que en vivo
        Assert.Contains(vm.AvailableFinalModels, m => m.IsAutomatic);
        Assert.Contains(vm.AvailableFinalModels, m => m.IsSameAsLive);
        Assert.Contains(vm.AvailableFinalModels, m => m.ModelSize == ModelSize.LargeV3Turbo);

        // Valores por defecto seleccionados
        Assert.NotNull(vm.SelectedLiveModel);
        Assert.True(vm.SelectedLiveModel.IsAutomatic);

        Assert.NotNull(vm.SelectedFinalModel);
        Assert.True(vm.SelectedFinalModel.IsAutomatic);

        // Qwen3 debe aparecer de primero en las listas de modelos específicos
        Assert.Equal(ModelSize.Qwen3_06B, vm.AvailableLiveModels[1].ModelSize);
        Assert.Equal(ModelSize.Qwen3_17B, vm.AvailableLiveModels[2].ModelSize);
        Assert.Equal(ModelSize.Qwen3_06B, vm.AvailableFinalModels[2].ModelSize);
        Assert.Equal(ModelSize.Qwen3_17B, vm.AvailableFinalModels[3].ModelSize);

        // Retrocompatibilidad con SelectedModel
        Assert.NotNull(vm.SelectedModel);
        Assert.Same(vm.SelectedLiveModel, vm.SelectedModel);
    }

    [Fact]
    public void ModelSelectors_DisableMissingModelsAndRefreshAfterInstallation()
    {
        var modelManager = new DummyModelManager();
        modelManager.DownloadedModels.Remove(ModelSize.Tiny);
        var (vm, _, _) = CreateViewModel(modelManager);

        var liveTiny = vm.AvailableLiveModels.First(model => model.ModelSize == ModelSize.Tiny);
        var finalTiny = vm.AvailableFinalModels.First(model => model.ModelSize == ModelSize.Tiny);
        Assert.False(liveTiny.IsAvailable);
        Assert.False(finalTiny.IsAvailable);
        Assert.Equal("Modelo no instalado. Descárgalo desde Ajustes > Modelos.", liveTiny.AvailabilityTooltip);

        modelManager.DownloadedModels.Add(ModelSize.Tiny);
        vm.RefreshModelCatalog();

        Assert.True(liveTiny.IsAvailable);
        Assert.True(finalTiny.IsAvailable);
        Assert.Null(liveTiny.AvailabilityTooltip);
    }

    [Fact]
    public void TwoPass_SynchronizesSelectedLiveModel_And_SelectedModel()
    {
        var (vm, _, _) = CreateViewModel();

        var tinyOption = vm.AvailableLiveModels.First(m => m.ModelSize == ModelSize.Tiny);
        vm.SelectedLiveModel = tinyOption;

        Assert.Same(tinyOption, vm.SelectedModel);

        var baseOption = vm.AvailableLiveModels.First(m => m.ModelSize == ModelSize.Base);
        vm.SelectedModel = baseOption;

        Assert.Same(baseOption, vm.SelectedLiveModel);
    }

    [Fact]
    public async Task TwoPass_StartAndStopMeeting_UsesFastestInstalledForLive_AndChosenQualityForFinal()
    {
        var (vm, transcriber, repo) = CreateViewModel();

        // Fase 2 · §5: el modelo en vivo no se elige; la calidad final sí
        vm.FinalTranscriptionModel = ModelSize.Qwen3_17B;

        await vm.StartMeetingCommand.ExecuteAsync(null);

        // En vivo: el más rápido instalado (Qwen3 0.6B)
        Assert.Equal(ModelSize.Qwen3_06B, transcriber.CurrentModel);

        await vm.StopMeetingCommand.ExecuteAsync(null);

        // Máxima calidad: el transcriptor pasa a Qwen3 1.7B
        Assert.Equal(ModelSize.Qwen3_17B, transcriber.CurrentModel);
    }

    [Fact]
    public async Task TwoPass_StartAndStopMeeting_FastQualityKeepsLiveModel()
    {
        var (vm, transcriber, repo) = CreateViewModel();

        vm.FinalTranscriptionModel = ModelSize.Qwen3_06B;

        await vm.StartMeetingCommand.ExecuteAsync(null);
        Assert.Equal(ModelSize.Qwen3_06B, transcriber.CurrentModel);

        await vm.StopMeetingCommand.ExecuteAsync(null);

        // Rápida usa el mismo modelo que el directo: sin recarga
        Assert.Equal(ModelSize.Qwen3_06B, transcriber.CurrentModel);
    }

    [Fact]
    public async Task TwoPass_DownloadedWhisperModelCanBeTheFinalModel()
    {
        var (vm, transcriber, repo) = CreateViewModel();

        // Cualquier modelo descargado se puede elegir para la transcripción final, también Whisper
        vm.FinalTranscriptionModel = ModelSize.LargeV3Turbo;

        await vm.StartMeetingCommand.ExecuteAsync(null);
        Assert.Equal(ModelSize.Qwen3_06B, transcriber.CurrentModel);

        await vm.StopMeetingCommand.ExecuteAsync(null);

        Assert.Equal(ModelSize.LargeV3Turbo, transcriber.CurrentModel);
    }

    [Fact]
    public void FinalModelOptions_OfferQwenAndEveryDownloadedWhisper()
    {
        var modelManager = new DummyModelManager();
        modelManager.DownloadedModels.Remove(ModelSize.Tiny);
        modelManager.DownloadedModels.Remove(ModelSize.Medium);
        var (vm, _, _) = CreateViewModel(modelManager);

        var picker = vm.SettingsFinalPicker;
        var offered = picker.Options.Select(o => o.Model).ToList();
        Assert.Equal(
            new[] { ModelSize.Qwen3_17B, ModelSize.LargeV3Turbo, ModelSize.Qwen3_06B, ModelSize.Small, ModelSize.Base },
            offered);

        // Elegir una opción del desplegable cambia el ajuste
        picker.SelectedOption = picker.Options.Single(o => o.Model == ModelSize.Small);
        Assert.Equal(ModelSize.Small, vm.FinalTranscriptionModel);
        Assert.Equal(ModelSize.Small, picker.SelectedModel);

        // Al descargar otro Whisper aparece en el selector y la selección se mantiene
        modelManager.DownloadedModels.Add(ModelSize.Medium);
        vm.RefreshModelCatalog();
        Assert.Contains(picker.Options, o => o.Model == ModelSize.Medium);
        Assert.Equal(ModelSize.Small, picker.SelectedModel);
        Assert.Contains(picker.SelectedOption!, picker.Options);
    }

    [Fact]
    public void LiveModelPicker_OffersOnlyLightModels()
    {
        var (vm, _, _) = CreateViewModel();

        var offered = vm.SettingsLivePicker.Options.Select(o => o.Model).ToList();

        // Parakeet y Qwen3 0.6B siempre; los Whisper ligeros si están descargados; nunca los pesados
        Assert.Equal(
            new[] { ModelSize.ParakeetTdtV3, ModelSize.Qwen3_06B, ModelSize.Tiny, ModelSize.Base, ModelSize.Small },
            offered);
        Assert.True(vm.SettingsLivePicker.Options.Single(o => o.Model == ModelSize.ParakeetTdtV3).IsNotInstalled);

        // Sin elección: Parakeet en vivo (aunque falte por descargar) y Qwen3 1.7B para el final
        Assert.Null(vm.LiveTranscriptionModel);
        Assert.Equal(ModelSize.ParakeetTdtV3, vm.SettingsLivePicker.SelectedModel);
        Assert.Equal(ModelSize.ParakeetTdtV3, vm.MeetingLivePicker.SelectedModel);
        Assert.Equal(ModelSize.Qwen3_17B, vm.SettingsFinalPicker.SelectedModel);
        Assert.Equal(ModelSize.Qwen3_17B, vm.MeetingFinalPicker.SelectedModel);
    }

    [Fact]
    public async Task ChosenLiveModel_IsUsedForTheLivePass()
    {
        var (vm, transcriber, _) = CreateViewModel();

        vm.SettingsLivePicker.SelectedOption = vm.SettingsLivePicker.Options.Single(o => o.Model == ModelSize.Base);
        Assert.Equal(ModelSize.Base, vm.LiveTranscriptionModel);
        vm.FinalTranscriptionModel = ModelSize.Qwen3_17B;

        await vm.StartMeetingCommand.ExecuteAsync(null);
        Assert.Equal(ModelSize.Base, transcriber.CurrentModel);

        await vm.StopMeetingCommand.ExecuteAsync(null);
        Assert.Equal(ModelSize.Qwen3_17B, transcriber.CurrentModel);
    }

    [Fact]
    public async Task MeetingModels_StartFromDefaults_AndDoNotChangeThem()
    {
        var (vm, transcriber, _) = CreateViewModel();
        vm.LiveTranscriptionModel = ModelSize.Tiny;
        vm.FinalTranscriptionModel = ModelSize.Qwen3_17B;

        // La reunión que se prepara parte de los predeterminados de Ajustes
        Assert.Equal(ModelSize.Tiny, vm.MeetingLivePicker.SelectedModel);
        Assert.Equal(ModelSize.Qwen3_17B, vm.MeetingFinalPicker.SelectedModel);

        // Cambiarlos para esta reunión no toca los predeterminados
        vm.MeetingLivePicker.SelectedOption = vm.MeetingLivePicker.Options.Single(o => o.Model == ModelSize.Base);
        vm.MeetingFinalPicker.SelectedOption = vm.MeetingFinalPicker.Options.Single(o => o.Model == ModelSize.LargeV3Turbo);
        Assert.Equal(ModelSize.Tiny, vm.LiveTranscriptionModel);
        Assert.Equal(ModelSize.Qwen3_17B, vm.FinalTranscriptionModel);
        Assert.Equal(ModelSize.Tiny, vm.SettingsLivePicker.SelectedModel);
        Assert.Equal(ModelSize.Qwen3_17B, vm.SettingsFinalPicker.SelectedModel);

        await vm.StartMeetingCommand.ExecuteAsync(null);
        Assert.Equal(ModelSize.Base, transcriber.CurrentModel);
        await vm.StopMeetingCommand.ExecuteAsync(null);
        Assert.Equal(ModelSize.LargeV3Turbo, transcriber.CurrentModel);

        // Una reunión nueva vuelve a los predeterminados
        vm.CreateNewMeetingCommand.Execute(null);
        Assert.Null(vm.MeetingLiveModel);
        Assert.Null(vm.MeetingFinalModel);
        Assert.Equal(ModelSize.Tiny, vm.MeetingLivePicker.SelectedModel);
        Assert.Equal(ModelSize.Qwen3_17B, vm.MeetingFinalPicker.SelectedModel);
    }

    [Fact]
    public void ChangingDefaults_UpdatesAMeetingThatKeepsThem_ButNotOneChangedByHand()
    {
        var (vm, _, _) = CreateViewModel();
        vm.FinalTranscriptionModel = ModelSize.Qwen3_17B;

        vm.FinalTranscriptionModel = ModelSize.Qwen3_06B;
        Assert.Equal(ModelSize.Qwen3_06B, vm.MeetingFinalPicker.SelectedModel);

        vm.MeetingFinalModel = ModelSize.Medium;
        vm.FinalTranscriptionModel = ModelSize.Qwen3_17B;
        Assert.Equal(ModelSize.Medium, vm.MeetingFinalPicker.SelectedModel);
    }

    [Fact]
    public async Task MissingChosenLiveModel_FallsBackToTheFastestInstalled()
    {
        var modelManager = new DummyModelManager();
        modelManager.DownloadedModels.Remove(ModelSize.Tiny);
        var (vm, transcriber, _) = CreateViewModel(modelManager);
        vm.LiveTranscriptionModel = ModelSize.Tiny;

        await vm.StartMeetingCommand.ExecuteAsync(null);

        Assert.Equal(ModelSize.Qwen3_06B, transcriber.CurrentModel);
    }

    [Fact]
    public async Task TwoPass_AutomaticMode_SelectsQwen3_06B_ForLiveAndQwen3_17B_ForFinal()
    {
        var (vm, transcriber, repo) = CreateViewModel();

        // Por defecto ambos están en modo Automático
        Assert.True(vm.SelectedLiveModel!.IsAutomatic);
        Assert.True(vm.SelectedFinalModel!.IsAutomatic);

        // Iniciar reunión en modo Automático
        await vm.StartMeetingCommand.ExecuteAsync(null);

        // En vivo debe haber resuelto e inicializado Qwen3_06B
        Assert.Equal(ModelSize.Qwen3_06B, transcriber.CurrentModel);

        // Detener reunión
        await vm.StopMeetingCommand.ExecuteAsync(null);

        // Procesado final debe haber resuelto Qwen3_17B
        Assert.Equal(ModelSize.Qwen3_17B, transcriber.CurrentModel);
    }
}
