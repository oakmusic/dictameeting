using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DictaMeeting.AI.Interfaces;
using DictaMeeting.AI.Models;
using DictaMeeting.AI.Services;
using DictaMeeting.Audio.Events;
using DictaMeeting.Audio.Interfaces;
using DictaMeeting.Audio.Models;
using DictaMeeting.Diarization.Interfaces;
using DictaMeeting.Infrastructure.Export;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Infrastructure.Security;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Interfaces;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Meetings.Vocabulary;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using DictaMeeting.Transcription.Services;
using Microsoft.Extensions.Logging;
using DictaMeeting.App.Services;
using DictaMeeting.App.Common;
using DictaMeeting.App.Diagnostics;

namespace DictaMeeting.App.ViewModels;

public partial class TranscriptionModelOption : ObservableObject
{
    public bool IsAutomatic { get; set; }
    public bool IsSameAsLive { get; set; }
    public ModelSize? ModelSize { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    [ObservableProperty]
    private bool _isAvailable = true;

    [ObservableProperty]
    private string? _availabilityTooltip;

    public override string ToString() => DisplayName;
}

public class LanguageOption
{
    public LanguageMode Mode { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public override string ToString() => DisplayName;
}

public partial class MainViewModel : ObservableObject
{
    private readonly IMeetingService _meetingService;
    private readonly IDocumentExporter _documentExporter;
    private readonly IMeetingRepository _repository;
    private readonly IAudioDeviceService _audioDeviceService;
    private readonly IAudioCaptureService _audioCaptureService;
    private readonly IModelManager _modelManager;
    private readonly ITranscriptionService _transcriptionService;
    private readonly ILiveTranscriptionPipeline _livePipeline;
    private readonly ISpeakerDiarizationService _diarizationService;
    private readonly ISpeakerTranscriptAligner _speakerAligner;
    private readonly IAiActaService _aiActaService;
    private readonly ISecureStorageService _secureStorage;
    private readonly IUserSettingsService _userSettingsService;
    private readonly IMeetingProcessingService _meetingProcessingService;
    private readonly ILiveSummaryCoordinator _liveSummaryCoordinator;
    private readonly ILiveSummaryModelManager _liveSummaryModelManager;
    private readonly IVocabularyService _vocabularyService;
    private readonly ILogger<MainViewModel>? _logger;
    private readonly IAudioPlayerService _audioPlayerService;
    private readonly ITranscriptAudioSyncService _transcriptAudioSyncService;
    private readonly DispatcherTimer _durationTimer;
    private DateTimeOffset _meetingStartTime;
    private bool _isLoadingSettings;
    private bool _isUserSeekingAudio;
    private bool _suppressNextAutoScroll;
    private readonly SemaphoreSlim _historyLoadSemaphore = new(1, 1);

    public VocabularyManagerViewModel VocabularyManager { get; }
    public ScreenCaptureViewModel ScreenCapture { get; }

    /// <summary>Ancho y estado colapsado de los paneles de la página de reunión.</summary>
    public WorkspaceLayoutViewModel Layout { get; }
    public int VocabularyCount => _vocabularyService?.GetTerms().Count ?? 0;

    public Task? CurrentProcessingTask { get; internal set; }

    private static readonly string[] SpeakerColors = Meeting.SpeakerColorPalette;
    private static string Loc(string key) => LocalizationManager.Instance.GetString(key);
    private static string LocFmt(string key, params object[] args) => string.Format(LocalizationManager.Instance.GetString(key), args);

    [ObservableProperty]
    private MeetingState _currentState = MeetingState.Idle;

    partial void OnCurrentStateChanged(MeetingState value)
    {
        // Red de seguridad: si la grabación termina por cualquier vía, las capturas se detienen
        if (value is MeetingState.Idle or MeetingState.Completed or MeetingState.Processing or MeetingState.Finalizing or MeetingState.Error
            && ScreenCapture?.IsRecordingActive == true)
        {
            ScreenCapture.OnRecordingStoppedAsync().SafeFireAndForget(_logger, "ScreenCapture_StopOnStateChange");
        }

        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(IsProcessing));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(CanStartMeeting));
        OnPropertyChanged(nameof(CanStopMeeting));
        OnPropertyChanged(nameof(CanExportMeeting));
        OnPropertyChanged(nameof(CanOpenMeetingFolder));
        OnPropertyChanged(nameof(PrepStatusTitle));
        OnPropertyChanged(nameof(PrepStatusSubtitle));
        OnPropertyChanged(nameof(TranscriptHeaderTitle));
        OnPropertyChanged(nameof(SummaryHeaderTitle));
        OnPropertyChanged(nameof(IsOpenMeetingCompleted));
        OnPropertyChanged(nameof(IsPreparedNewMeeting));
        OnPropertyChanged(nameof(CanReprocessMeeting));
        OnPropertyChanged(nameof(CanEditMeetingTitle));
        OnPropertyChanged(nameof(OpenMeetingSubtitle));
        OnPropertyChanged(nameof(OpenMeetingAudioStatusText));
        OnPropertyChanged(nameof(HasPlayerAudio));
        OnPropertyChanged(nameof(IsAudioPlaying));
        OnPropertyChanged(nameof(ShowRecordingPill));
        RefreshRecordingFlags();
        SyncPreparationAudioMonitoring();
    }

    [ObservableProperty]
    private bool _isStartingMeeting;

    partial void OnIsStartingMeetingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowRecordingPill));
        SyncPreparationAudioMonitoring();
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(CanStartMeeting));
        OnPropertyChanged(nameof(StartButtonText));
        OnPropertyChanged(nameof(StartButtonToolTip));
        OnPropertyChanged(nameof(PrepStatusTitle));
        OnPropertyChanged(nameof(PrepStatusSubtitle));
    }

    [ObservableProperty]
    private bool _isStoppingMeeting;

    partial void OnIsStoppingMeetingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanStopMeeting));
        OnPropertyChanged(nameof(StopButtonText));
        OnPropertyChanged(nameof(StopButtonToolTip));
    }

    [ObservableProperty]
    private string _meetingTitle = "Reunión de Equipo";

    [ObservableProperty]
    private bool _isEditingMeetingTitle;

    [RelayCommand]
    private void StartEditMeetingTitle()
    {
        if (!IsIdle && !IsOpenMeetingCompleted) return;
        IsEditingMeetingTitle = true;
    }

    /// <summary>
    /// El usuario ha cambiado el título de una reunión nueva que aún no existe (no hay reunión abierta).
    /// </summary>
    private bool _isNewMeetingTitleCustomized;

    /// <summary>
    /// Hay una reunión nueva en preparación con datos introducidos por el usuario (título, participantes,
    /// organizador o empresa) que todavía no se han guardado en ningún sitio.
    /// </summary>
    public bool HasUnsavedNewMeetingPreparation =>
        _meetingService.CurrentMeeting == null &&
        CurrentState == MeetingState.Idle &&
        (_isNewMeetingTitleCustomized ||
         RealParticipants.Count > 0 ||
         !string.IsNullOrWhiteSpace(Organizer) ||
         !string.IsNullOrWhiteSpace(Company));

    [RelayCommand]
    private void FinishEditMeetingTitle()
    {
        if (string.IsNullOrWhiteSpace(MeetingTitle))
        {
            MeetingTitle = "Reunión de Equipo";
        }
        MeetingTitle = MeetingTitle.Trim();
        IsEditingMeetingTitle = false;
        if (_meetingService.CurrentMeeting == null)
        {
            _isNewMeetingTitleCustomized = true;
        }
        if (_meetingService.CurrentMeeting != null)
        {
            _meetingService.CurrentMeeting.Title = MeetingTitle;
            if (CurrentState == MeetingState.Completed || _meetingService.CurrentMeeting.State == MeetingState.Completed)
            {
                // Recargar el historial solo cuando el guardado haya terminado: si no, la recarga puede leer
                // el título antiguo del disco y devolverlo a la pantalla
                SaveRenamedMeetingAndReloadHistoryAsync(_meetingService.CurrentMeeting)
                    .SafeFireAndForget(_logger, "MeetingTitle_SaveAndReload");
            }
        }
        RefreshWorkspaceState();
    }

    private async Task SaveRenamedMeetingAndReloadHistoryAsync(Meeting meeting)
    {
        await _repository.SaveMeetingAsync(meeting, CancellationToken.None);
        await LoadSavedMeetingsAsync();
    }

    [RelayCommand]
    private void CancelEditMeetingTitle()
    {
        IsEditingMeetingTitle = false;
    }

    [ObservableProperty]
    private string _organizer = string.Empty;

    [ObservableProperty]
    private string _company = string.Empty;

    [ObservableProperty]
    private string _statusMessage = "Listo para iniciar la reunión";

    #region Live Summary (llama.cpp Local) Properties & Commands

    [ObservableProperty]
    private int _liveStreamTab = 0; // 0: Transcripción, 1: Resumen en Vivo

    [RelayCommand]
    private void SelectLiveStreamTab0() => LiveStreamTab = 0;

    [RelayCommand]
    private void SelectLiveStreamTab1() => LiveStreamTab = 1;

    [ObservableProperty]
    private string _liveSummaryText = string.Empty;

    public ObservableCollection<LiveSummaryCardViewModel> LiveSummaryCards { get; } = new();

    [ObservableProperty]
    private string _liveSummaryStatusText = "A la espera de transcripción...";

    [ObservableProperty]
    private DateTimeOffset? _liveSummaryLastUpdated;

    [ObservableProperty]
    private bool _isLiveSummaryGenerating;

    [ObservableProperty]
    private bool _isLiveSummaryModelDownloaded;

    [ObservableProperty]
    private bool _isDownloadingSummaryModel;

    [ObservableProperty]
    private double _summaryModelDownloadProgress;

    [RelayCommand]
    private async Task DownloadSummaryModelAsync()
    {
        if (IsDownloadingSummaryModel) return;

        try
        {
            IsDownloadingSummaryModel = true;
            SummaryModelDownloadProgress = 0.0;
            StatusMessage = "Descargando modelo local de resumen Qwen2.5-1.5B (GGUF Q4_K_M)...";

            var progress = new Progress<double>(p =>
            {
                SummaryModelDownloadProgress = p;
            });

            await _liveSummaryModelManager.EnsureModelDownloadedAsync(progress);
            IsLiveSummaryModelDownloaded = true;
            IsDownloadingSummaryModel = false;
            Notify("Modelo de resumen en vivo descargado y listo.");
            UpdateLiveSummaryRelativeTime();
        }
        catch (Exception ex)
        {
            IsDownloadingSummaryModel = false;
            _logger?.LogError(ex, "Error al descargar el modelo local de resumen.");
            NotifyProblem(Loc("Msg_Banner_Summary_Model_Failed"), ex.Message);
        }
    }

    #endregion

    [ObservableProperty]
    private string _durationText = "00:00:00";

    [ObservableProperty]
    private bool _captureMicrophone = true;

    [ObservableProperty]
    private bool _captureSystemAudio = true;

    [ObservableProperty]
    private bool _isMicrophoneMuted;

    [ObservableProperty]
    private bool _isSystemAudioMuted;

    [ObservableProperty]
    private bool _isSpeakingWhileMutedAlertVisible;

    public bool CanMuteMicrophoneDuringRecording => IsRecording && CaptureMicrophone;
    public bool CanMuteSystemAudioDuringRecording => IsRecording && CaptureSystemAudio;

    public string MuteButtonText => IsMicrophoneMuted ? "Silenciado" : "Silenciar";

    public string MuteButtonToolTip => IsMicrophoneMuted
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Mic_Unmute_Tooltip"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Mic_Mute_Tooltip"];

    public string MicrophoneLiveLabelText => IsMicrophoneMuted
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Mic_Muted_Label"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Mic_Label"];

    public string SystemAudioLiveLabelText => IsSystemAudioMuted
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Audio_System_Muted_Label"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Audio_System_Label"];

    public string SystemAudioToolTip => IsSystemAudioMuted
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Audio_System_Unmute_Tooltip"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Audio_System_Mute_Tooltip"];

    [ObservableProperty]
    private float _micLevel = 0.0f;

    [ObservableProperty]
    private float _systemLevel = 0.0f;

    [ObservableProperty]
    private bool _isMonitoringAudio;

    [ObservableProperty]
    private bool _isDownloadingModel;

    [ObservableProperty]
    private bool _enableDiarizationOnTranscription = true;

    [ObservableProperty]
    private double _modelDownloadProgress;

    [ObservableProperty]
    private string _modelDownloadStatusText = string.Empty;

    [ObservableProperty]
    private bool _isPostProcessing;

    [ObservableProperty]
    private bool _canCancelPostProcessing = true;

    /// <summary>Tiempo restante estimado del procesamiento final («Quedan ~3 min»); vacío si aún no hay base para estimarlo.</summary>
    [ObservableProperty]
    private string _postProcessingEtaText = string.Empty;

    private DateTime _postProcessingEtaStartUtc;
    private double _postProcessingEtaStartProgress;

    [ObservableProperty]
    private double _postProcessingProgress;

    [ObservableProperty]
    private string _postProcessingStatusText = string.Empty;

    public string TranscriptHeaderTitle => (CurrentState, IsPostProcessing) switch
    {
        (_, true) => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Header_Processing"],
        (MeetingState.Processing or MeetingState.Finalizing, _) => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Header_Processing"],
        (MeetingState.Recording, _) => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Header_Live"],
        (MeetingState.Completed, _) => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Header_Final"],
        _ => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Header_Default"]
    };

    public string SummaryHeaderTitle => (CurrentState, IsPostProcessing) switch
    {
        (_, true) => DictaMeeting.App.Services.LocalizationManager.Instance["Summary_Header_Processing"],
        (MeetingState.Processing or MeetingState.Finalizing, _) => DictaMeeting.App.Services.LocalizationManager.Instance["Summary_Header_Processing"],
        (MeetingState.Recording, _) => DictaMeeting.App.Services.LocalizationManager.Instance["Summary_Header_Live"],
        (MeetingState.Completed, _) => DictaMeeting.App.Services.LocalizationManager.Instance["Summary_Header_Final"],
        _ => DictaMeeting.App.Services.LocalizationManager.Instance["Summary_Header_Live"]
    };

    public string TranscriptHeaderSubtitle => CurrentState switch
    {
        MeetingState.Completed => IsPostProcessing ? DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Subtitle_Processing"] : DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Subtitle_Completed"],
        MeetingState.Recording => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Subtitle_Live"],
        _ => DictaMeeting.App.Services.LocalizationManager.Instance["Transcript_Subtitle_Default"]
    };

    partial void OnIsPostProcessingChanged(bool value)
    {
        if (!value)
        {
            _postProcessingEtaStartUtc = default;
            PostProcessingEtaText = string.Empty;
        }
        OnPropertyChanged(nameof(TranscriptHeaderTitle));
        OnPropertyChanged(nameof(SummaryHeaderTitle));
        OnPropertyChanged(nameof(TranscriptHeaderSubtitle));
        OnPropertyChanged(nameof(CanExportMeeting));
        OnPropertyChanged(nameof(HasPlayerAudio));
        OnPropertyChanged(nameof(CanReprocessMeeting));
        OnPropertyChanged(nameof(IsOpenMeetingCompleted));
        OnPropertyChanged(nameof(OpenMeetingAudioStatusText));
        OnPropertyChanged(nameof(CanEditMeetingTitle));
    }

    [ObservableProperty]
    private string _meetingFolderPath = string.Empty;

    [ObservableProperty]
    private AudioDevice? _selectedMicrophone;

    [ObservableProperty]
    private AudioDevice? _selectedSystemDevice;

    [ObservableProperty]
    private TranscriptionModelOption? _selectedModel;

    [ObservableProperty]
    private TranscriptionModelOption? _selectedLiveModel;

    [ObservableProperty]
    private TranscriptionModelOption? _selectedFinalModel;

    [ObservableProperty]
    private LanguageOption? _selectedLanguage;

    public ObservableCollection<AudioDevice> AvailableMicrophones { get; } = new();
    public ObservableCollection<AudioDevice> AvailableSystemDevices { get; } = new();
    public ObservableCollection<TranscriptionModelOption> AvailableLiveModels { get; } = new();
    public ObservableCollection<TranscriptionModelOption> AvailableFinalModels { get; } = new();
    public ObservableCollection<TranscriptionModelOption> AvailableModels { get; } = new();
    public ObservableCollection<LanguageOption> AvailableLanguages { get; } = new();
    public ObservableCollection<SpeakerViewModel> Participants { get; } = new();
    public ObservableCollection<string> RealParticipants { get; } = new();
    public ObservableCollection<TranscriptSegmentViewModel> TranscriptSegments { get; } = new();

    [ObservableProperty]
    private string _newRealParticipantName = string.Empty;

    [RelayCommand]
    private void AddRealParticipant()
    {
        var name = NewRealParticipantName?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;

        if (!RealParticipants.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            RealParticipants.Add(name);
            if (_meetingService.CurrentMeeting != null)
            {
                if (!_meetingService.CurrentMeeting.ExpectedParticipants.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    _meetingService.CurrentMeeting.ExpectedParticipants.Add(name);
                }
                if (CurrentState == MeetingState.Completed)
                {
                    _repository.SaveMeetingAsync(_meetingService.CurrentMeeting, CancellationToken.None).SafeFireAndForget(_logger, "AddRealParticipant_SaveMeeting");
                }
            }
        }
        NewRealParticipantName = string.Empty;
    }

    [RelayCommand]
    private void RemoveRealParticipant(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var existing = RealParticipants.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            RealParticipants.Remove(existing);
            if (_meetingService.CurrentMeeting != null)
            {
                _meetingService.CurrentMeeting.ExpectedParticipants.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
                if (CurrentState == MeetingState.Completed)
                {
                    _repository.SaveMeetingAsync(_meetingService.CurrentMeeting, CancellationToken.None).SafeFireAndForget(_logger, "RemoveRealParticipant_SaveMeeting");
                }
            }
        }
    }

    public string MicrophoneSummary
    {
        get => !CaptureMicrophone ? "Micro: Desactivado" :
               SelectedMicrophone != null ? $"Micro: {SelectedMicrophone.Name}" : "Micro: No detectado";
        set { }
    }

    public string SystemAudioSummary
    {
        get => !CaptureSystemAudio ? "Sistema: Desactivado" :
               SelectedSystemDevice != null ? $"Sistema: {SelectedSystemDevice.Name}" : "Sistema: No detectado";
        set { }
    }

    public string LiveModelSummary
    {
        get => $"En vivo: {SelectedLiveModel?.DisplayName ?? "Auto"}";
        set { }
    }

    public string FinalModelSummary
    {
        get => $"Final: {SelectedFinalModel?.DisplayName ?? "Auto"}";
        set { }
    }

    public string LanguageSummary
    {
        get => $"Idioma: {SelectedLanguage?.DisplayName ?? "Auto"}";
        set { }
    }

    public int TotalParticipantsCount => Math.Max(RealParticipants.Count, Participants.Count);

    public string ParticipantsSummaryText => TotalParticipantsCount.ToString();

    public string AudioSourcesSummary
    {
        get
        {
            var loc = DictaMeeting.App.Services.LocalizationManager.Instance;
            if (CaptureMicrophone && CaptureSystemAudio) return loc["AudioSource_MicSys"];
            if (CaptureMicrophone) return loc["AudioSource_Mic"];
            if (CaptureSystemAudio) return loc["AudioSource_Sys"];
            return loc["AudioSource_None"];
        }
    }

    public string AudioSourcesToolTip
    {
        get
        {
            var loc = DictaMeeting.App.Services.LocalizationManager.Instance;
            var micStatus = CaptureMicrophone
                ? (SelectedMicrophone != null ? string.Format(loc["AudioSource_Mic_Enabled"], SelectedMicrophone.Name) : string.Format(loc["AudioSource_Mic_Enabled"], loc["AudioSource_Activated"]))
                : loc["AudioSource_Mic_Disabled"];
            var sysStatus = CaptureSystemAudio
                ? (SelectedSystemDevice != null ? string.Format(loc["AudioSource_Sys_Enabled"], SelectedSystemDevice.Name) : string.Format(loc["AudioSource_Sys_Enabled"], loc["AudioSource_Activated"]))
                : loc["AudioSource_Sys_Disabled"];
            return string.Format(loc["Meeting_Audio_Sources_Tooltip"], micStatus, sysStatus);
        }
    }

    /// <summary>
    /// Modelo de la transcripción: en una reunión terminada, el que se usó de verdad; si no, la calidad elegida (U9).
    /// </summary>
    public string ModelsSummary
    {
        get
        {
            var loc = DictaMeeting.App.Services.LocalizationManager.Instance;
            var meeting = _meetingService.CurrentMeeting;
            string name;
            if (IsOpenMeetingCompleted && !string.IsNullOrWhiteSpace(meeting?.ProcessingModel))
            {
                name = Enum.TryParse<ModelSize>(meeting.ProcessingModel, true, out var used)
                    ? GetModelShortName(used)
                    : meeting.ProcessingModel;
            }
            else
            {
                name = GetModelOptionTitle(EffectiveMeetingFinalModel);
            }

            return string.Format(loc["Meeting_Models_Summary"], name);
        }
    }

    private static string GetModelShortName(ModelSize size) => size switch
    {
        ModelSize.Tiny => "Whisper Tiny",
        ModelSize.Base => "Whisper Base",
        ModelSize.Small => "Whisper Small",
        ModelSize.Medium => "Whisper Medium",
        ModelSize.LargeV3Turbo => "Whisper Large-v3",
        ModelSize.Qwen3_06B => "Qwen3 0.6B",
        ModelSize.Qwen3_17B => "Qwen3 1.7B",
        ModelSize.ParakeetTdtV3 => "Parakeet v3",
        ModelSize.CohereTranscribe => "Cohere Transcribe",
        _ => size.ToString()
    };

    public string LanguageDisplayShort => SelectedLanguage?.Mode switch
    {
        LanguageMode.Spanish => "Español",
        LanguageMode.English => "English",
        LanguageMode.Auto => "Auto",
        _ => SelectedLanguage?.DisplayName ?? "Español"
    };

    private static string GetModelShortName(TranscriptionModelOption? model)
    {
        if (model == null || model.IsAutomatic) return "Auto";
        if (model.IsSameAsLive) return "Auto";
        if (model.ModelSize.HasValue)
        {
            return model.ModelSize.Value switch
            {
                ModelSize.Tiny => "Tiny",
                ModelSize.Base => "Base",
                ModelSize.Small => "Small",
                ModelSize.Medium => "Medium",
                ModelSize.LargeV3Turbo => "Large-v3",
                ModelSize.Qwen3_06B => "Qwen3 0.6B",
                ModelSize.Qwen3_17B => "Qwen3 1.7B",
                _ => model.ModelSize.Value.ToString()
            };
        }
        return model.DisplayName;
    }

    public void SaveCurrentUserSettings()
    {
        if (_isLoadingSettings)
        {
            return;
        }

        try
        {
            var previousSettings = _userSettingsService?.LoadSettings() ?? new UserSettings();

            var settings = new UserSettings
            {
                CaptureMicrophone = CaptureMicrophone,
                SelectedMicrophoneId = SelectedMicrophone?.Id ?? (AvailableMicrophones.Count == 0 ? previousSettings.SelectedMicrophoneId : null),
                SelectedMicrophoneName = SelectedMicrophone?.Name ?? (AvailableMicrophones.Count == 0 ? previousSettings.SelectedMicrophoneName : null),
                CaptureSystemAudio = CaptureSystemAudio,
                SelectedSystemDeviceId = SelectedSystemDevice?.Id ?? (AvailableSystemDevices.Count == 0 ? previousSettings.SelectedSystemDeviceId : null),
                SelectedSystemDeviceName = SelectedSystemDevice?.Name ?? (AvailableSystemDevices.Count == 0 ? previousSettings.SelectedSystemDeviceName : null),
                SelectedLiveModel = SelectedLiveModel?.ModelSize?.ToString() ?? (SelectedLiveModel?.IsAutomatic == true ? "Auto" : null),
                SelectedFinalModel = SelectedFinalModel?.IsSameAsLive == true ? "SameAsLive" : (SelectedFinalModel?.ModelSize?.ToString() ?? (SelectedFinalModel?.IsAutomatic == true ? "Auto" : null)),
                FinalTranscriptionModel = FinalTranscriptionModel?.ToString(),
                LiveTranscriptionModel = LiveTranscriptionModel?.ToString(),
                // Se sigue escribiendo la calidad para que una versión anterior lea algo coherente
                FinalTranscriptionQuality = FinalTranscriptionModel is { } finalModel
                    ? TranscriptionQualityPolicy.QualityOf(finalModel).ToString()
                    : null,
                SelectedLanguage = SelectedLanguage?.Mode.ToString(),
                UiLanguage = UiLanguage,
                IsDarkMode = IsDarkMode,
                ThemeMode = ThemeMode,
                EnableDiarizationOnTranscription = EnableDiarizationOnTranscription,
                CustomAiEndpoint = CustomAiEndpoint,
                SelectedAiConfigProvider = SelectedAiConfigProvider,
                ShowRecordingNotice = ShowRecordingNotice,
                HasSeenRecordingNotice = HasSeenRecordingNotice,
                FirstRunModelsPromptCompleted = FirstRunModelsPromptCompleted,
                ModelsDirectory = IsCustomModelsDirectory ? CurrentModelsDirectory : null
            };
            ScreenCapture?.ApplyTo(settings);
            Layout?.ApplyTo(settings);
            ApplyAiModelSettings(settings);
            _userSettingsService?.SaveSettings(settings);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error al guardar preferencias de usuario.");
        }
    }

    partial void OnEnableDiarizationOnTranscriptionChanged(bool value)
    {
        SaveCurrentUserSettings();
    }

    partial void OnSelectedLiveModelChanged(TranscriptionModelOption? value)
    {
        if (_selectedModel != value)
        {
            _selectedModel = value;
            OnPropertyChanged(nameof(SelectedModel));
        }
        OnPropertyChanged(nameof(LiveModelSummary));
        OnPropertyChanged(nameof(ModelsSummary));
        SaveCurrentUserSettings();
    }

    partial void OnSelectedModelChanged(TranscriptionModelOption? value)
    {
        if (_selectedLiveModel != value)
        {
            _selectedLiveModel = value;
            OnPropertyChanged(nameof(SelectedLiveModel));
        }
    }

    partial void OnSelectedFinalModelChanged(TranscriptionModelOption? value)
    {
        OnPropertyChanged(nameof(FinalModelSummary));
        OnPropertyChanged(nameof(ModelsSummary));
        SaveCurrentUserSettings();
    }

    partial void OnSelectedLanguageChanged(LanguageOption? value)
    {
        OnPropertyChanged(nameof(LanguageSummary));
        OnPropertyChanged(nameof(LanguageDisplayShort));
        SaveCurrentUserSettings();
    }

    // Propiedades de Generación de Actas (servidor y modelo: MainViewModel.AiModels.cs)
    public ObservableCollection<ActaDetailLevel> AvailableDetailLevels { get; } = new();

    [ObservableProperty]
    private ActaDetailLevel _selectedDetailLevel = ActaDetailLevel.Normal;

    [ObservableProperty]
    private LanguageMode _selectedActaLanguage = LocalizationManager.Instance.CurrentLanguageCode.Equals("en", StringComparison.OrdinalIgnoreCase) ? LanguageMode.English : LanguageMode.Spanish;

    [ObservableProperty]
    private bool _includeParticipants = true;

    [ObservableProperty]
    private bool _includeDecisions = true;

    [ObservableProperty]
    private bool _includeActionItems = true;

    [ObservableProperty]
    private bool _includePendingQuestions = true;

    [ObservableProperty]
    private bool _isImpersonalActa = true;

    [ObservableProperty]
    private bool _isGeneratingActa;

    [ObservableProperty]
    private string _actaGenerationStatus = string.Empty;

    [ObservableProperty]
    private string _actaErrorMessage = string.Empty;

    [ObservableProperty]
    private string _actaHistoryErrorMessage = string.Empty;

    [ObservableProperty]
    private string _generatedActaMarkdown = string.Empty;

    [ObservableProperty]
    private string _actaTokensUsedText = string.Empty;

    [ObservableProperty]
    private bool _hasGeneratedActa;

    [ObservableProperty]
    private bool _isActaModalOpen;

    public ObservableCollection<ActaVersionItemViewModel> AvailableActaVersions { get; } = new();

    [ObservableProperty]
    private ActaVersionItemViewModel? _selectedActaVersion;

    [ObservableProperty]
    private bool _isActaEditMode;

    [ObservableProperty]
    private string _editableActaMarkdown = string.Empty;

    [ObservableProperty]
    private bool _hasUnsavedActaChanges;

    [ObservableProperty]
    private bool _canRestoreOriginalAiActa;

    private bool _isInternalActaVersionSwitch;

    // Proveedor seleccionado en la configuración de IA ("OpenRouter" o "CustomServer")
    [ObservableProperty]
    private string _selectedAiConfigProvider = "OpenRouter";

    public bool IsOpenRouterConfigSelected => SelectedAiConfigProvider == "OpenRouter";
    public bool IsCustomServerConfigSelected => SelectedAiConfigProvider == "CustomServer";

    public string PrivacyAiProviderSummary => SelectedAiConfigProvider == "CustomServer"
        ? "Servidor personalizado"
        : "OpenRouter";

    partial void OnSelectedAiConfigProviderChanged(string value)
    {
        OnPropertyChanged(nameof(IsOpenRouterConfigSelected));
        OnPropertyChanged(nameof(IsCustomServerConfigSelected));
        OnPropertyChanged(nameof(PrivacyAiProviderSummary));
        SaveCurrentUserSettings();
    }

    // Preferencias de Privacidad y Recordatorio previo a la grabación
    [ObservableProperty]
    private bool _showRecordingNotice = true;

    [ObservableProperty]
    private bool _hasSeenRecordingNotice = false;

    [ObservableProperty]
    private bool _isRecordingNoticeModalOpen;

    partial void OnShowRecordingNoticeChanged(bool value)
    {
        if (!_isLoadingSettings)
        {
            SaveCurrentUserSettings();
        }
    }

    // Configuración OpenRouter AI
    [ObservableProperty]
    private string _apiKeyInput = string.Empty;

    [ObservableProperty]
    private bool _hasConfiguredApiKey;

    [ObservableProperty]
    private string _apiKeyStatusText = string.Empty;

    [ObservableProperty]
    private bool _isOpenRouterTestingConnection;

    [ObservableProperty]
    private string _openRouterConnectionTestResult = string.Empty;

    [ObservableProperty]
    private bool? _isOpenRouterTestSuccess;

    // Configuración Servidor Personalizado OpenAI-Compatible
    [ObservableProperty]
    private string _customAiEndpoint = string.Empty;

    [ObservableProperty]
    private string _customServerApiKeyInput = string.Empty;

    [ObservableProperty]
    private bool _hasConfiguredCustomServerApiKey;

    [ObservableProperty]
    private string _customServerApiKeyStatusText = string.Empty;

    [ObservableProperty]
    private bool _isCustomServerTestingConnection;

    [ObservableProperty]
    private string _customServerConnectionTestResult = string.Empty;

    [ObservableProperty]
    private bool? _isCustomServerTestSuccess;

    // Tema (Modo Claro por Defecto / Modo Oscuro)
    [ObservableProperty]
    private bool _isDarkMode;

    // Idioma de la interfaz de usuario ("es" o "en")
    [ObservableProperty]
    private string _uiLanguage = UserSettingsService.DetectWindowsLanguage();

    partial void OnUiLanguageChanged(string value)
    {
        DictaMeeting.App.Services.LocalizationManager.Instance.SetLanguage(value);
        if (!IsActaModalOpen)
        {
            SelectedActaLanguage = string.Equals(value, "en", StringComparison.OrdinalIgnoreCase)
                ? LanguageMode.English
                : LanguageMode.Spanish;
        }
        OnPropertyChanged(nameof(SystemSummaryBadge));
        OnPropertyChanged(nameof(ThemeToggleToolTip));
        OnPropertyChanged(nameof(CurrentThemeName));
        OnPropertyChanged(nameof(UiLanguageIsSpanish));
        OnPropertyChanged(nameof(UiLanguageIsEnglish));
        RefreshAllModelOptions();
        OnPropertyChanged(nameof(ModelsSummary));
        SaveCurrentUserSettings();
    }

    public bool UiLanguageIsSpanish
    {
        get => !string.Equals(UiLanguage, "en", StringComparison.OrdinalIgnoreCase);
        set { if (value) UiLanguage = "es"; }
    }

    public bool UiLanguageIsEnglish
    {
        get => string.Equals(UiLanguage, "en", StringComparison.OrdinalIgnoreCase);
        set { if (value) UiLanguage = "en"; }
    }

    public string ThemeToggleIcon => IsDarkMode ? "☀" : "🌙";
    public string ThemeToggleToolTip => IsDarkMode 
        ? DictaMeeting.App.Services.LocalizationManager.Instance.GetString("Theme_Toggle_Dark_Tooltip") 
        : DictaMeeting.App.Services.LocalizationManager.Instance.GetString("Theme_Toggle_Light_Tooltip");
    public string CurrentThemeName => IsDarkMode 
        ? DictaMeeting.App.Services.LocalizationManager.Instance.GetString("Settings_Theme_Dark") 
        : DictaMeeting.App.Services.LocalizationManager.Instance.GetString("Settings_Theme_Light");

    public string SystemSummaryBadge => $"{CurrentThemeName} · {(UiLanguage == "en" ? "English" : "Español")}";

    [RelayCommand]
    private void SelectLanguage(string languageCode)
    {
        UiLanguage = string.Equals(languageCode, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "es";
    }

    [RelayCommand]
    private void SelectTheme(string theme)
    {
        ThemeMode = Enum.TryParse<DictaMeeting.App.Services.ThemeMode>(theme, true, out var mode)
            ? mode.ToString()
            : nameof(DictaMeeting.App.Services.ThemeMode.System);
    }

    /// <summary>Apariencia elegida: "System" (por defecto), "Light" u "Dark".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeIsSystem))]
    [NotifyPropertyChangedFor(nameof(ThemeIsLight))]
    [NotifyPropertyChangedFor(nameof(ThemeIsDark))]
    private string _themeMode = nameof(DictaMeeting.App.Services.ThemeMode.System);

    public bool ThemeIsSystem
    {
        get => ThemeMode == nameof(DictaMeeting.App.Services.ThemeMode.System);
        set { if (value) ThemeMode = nameof(DictaMeeting.App.Services.ThemeMode.System); }
    }

    public bool ThemeIsLight
    {
        get => ThemeMode == nameof(DictaMeeting.App.Services.ThemeMode.Light);
        set { if (value) ThemeMode = nameof(DictaMeeting.App.Services.ThemeMode.Light); }
    }

    public bool ThemeIsDark
    {
        get => ThemeMode == nameof(DictaMeeting.App.Services.ThemeMode.Dark);
        set { if (value) ThemeMode = nameof(DictaMeeting.App.Services.ThemeMode.Dark); }
    }

    partial void OnThemeModeChanged(string value)
    {
        if (!Enum.TryParse<DictaMeeting.App.Services.ThemeMode>(value, true, out var mode)) return;

        DictaMeeting.App.Services.ThemeManager.SetMode(mode);
        IsDarkMode = DictaMeeting.App.Services.ThemeManager.IsDarkMode;
        SaveCurrentUserSettings();
    }

    // El tema cambia fuera de este ViewModel (Windows o la elección ya guardada): se refleja sin volver a guardar.
    private bool _isApplyingExternalTheme;

    /// <summary>Si Windows cambia de modo estando en «Sistema», la interfaz se pone al día sin reiniciar.</summary>
    private void OnThemeManagerChanged(bool dark)
    {
        if (IsDarkMode == dark) return;
        _isApplyingExternalTheme = true;
        try
        {
            IsDarkMode = dark;
        }
        finally
        {
            _isApplyingExternalTheme = false;
        }
    }

    partial void OnIsDarkModeChanged(bool value)
    {
        DictaMeeting.App.Services.ThemeManager.ApplyTheme(value);
        OnPropertyChanged(nameof(ThemeToggleIcon));
        OnPropertyChanged(nameof(ThemeToggleToolTip));
        OnPropertyChanged(nameof(CurrentThemeName));
        OnPropertyChanged(nameof(SystemSummaryBadge));
        if (!_isApplyingExternalTheme)
        {
            SaveCurrentUserSettings();
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        ThemeMode = IsDarkMode
            ? nameof(DictaMeeting.App.Services.ThemeMode.Light)
            : nameof(DictaMeeting.App.Services.ThemeMode.Dark);
    }

    // =========================================================================
    // NAVEGACIÓN: «Reuniones» (inicio) ↔ página de la reunión
    // =========================================================================

    /// <summary>Página de la reunión abierta (preparar, grabar o revisar).</summary>
    public const int MeetingPageTab = 0;

    /// <summary>Pantalla de inicio «Reuniones».</summary>
    public const int HomePageTab = 1;

    /// <summary>Página visible. La app arranca en «Reuniones».</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomePage))]
    [NotifyPropertyChangedFor(nameof(IsMeetingPage))]
    [NotifyPropertyChangedFor(nameof(IsSettingsPage))]
    [NotifyPropertyChangedFor(nameof(ShowRecordingPill))]
    private int _selectedNavigationTab = HomePageTab;

    public bool IsHomePage => SelectedNavigationTab == HomePageTab;

    public bool IsMeetingPage => SelectedNavigationTab == MeetingPageTab;

    /// <summary>
    /// Píldora «● Grabando 12:34» de la cabecera: hace visible la grabación en curso desde cualquier otra pantalla.
    /// </summary>
    public bool ShowRecordingPill => (IsRecording || IsStartingMeeting) && !IsMeetingPage;

    partial void OnSelectedNavigationTabChanged(int value)
    {
        if (value == HomePageTab)
        {
            LoadSavedMeetingsAsync().SafeFireAndForget(_logger, "History_OnSelectedNavigationTabChanged");
        }
        SyncPreparationAudioMonitoring();
    }

    [RelayCommand]
    private void CreateNewMeeting()
    {
        if (IsRecording || IsStartingMeeting)
        {
            NotifyMeetingActive(Loc("Msg_Meeting_Active_NewSession"));
            return;
        }

        // 1. Resetear servicios
        _meetingService.Reset();
        _diarizationService.Reset();
        _audioPlayerService.Stop();
        _audioPlayerService.Close();
        _transcriptAudioSyncService.Clear();
        _liveSummaryCoordinator.Reset();

        // 2. Limpiar datos y colecciones
        Participants.Clear();
        RealParticipants.Clear();
        TranscriptSegments.Clear();
        LiveSummaryCards.Clear();
        LiveSummaryText = string.Empty;
        LiveSummaryLastUpdated = null;
        SelectedHistoricalMeeting = null;
        DurationText = "00:00:00";
        MicLevel = 0;
        SystemLevel = 0;

        // 3. Resetear metadatos con reloj actual del sistema
        MeetingTitle = $"Reunión {DateTime.Now:yyyy-MM-dd HH:mm}";
        _isNewMeetingTitleCustomized = false;
        Organizer = string.Empty;
        Company = string.Empty;
        UpdateAvailableActaVersions(null);
        IsActaEditMode = false;
        WorkspaceRightTab = 0;
        HistoricalDetailTab = 0;

        // Los modelos de la reunión vuelven a los predeterminados de Ajustes
        ResetMeetingModelsToDefaults();

        // 4. Asegurar estado Idle y desbloqueo de controles de audio/whisper
        CurrentState = MeetingState.Idle;
        IsPostProcessing = false;
        CanCancelPostProcessing = true;
        PostProcessingProgress = 0.0;
        PostProcessingStatusText = string.Empty;
        RefreshWorkspaceState();

        // 5. Navegar a la página de la reunión
        SelectedNavigationTab = MeetingPageTab;
        SyncPreparationAudioMonitoring();
        StatusMessage = "Nueva sesión lista. Configure los dispositivos y pulse 'Iniciar'.";
    }

    /// <summary>Vuelve a la reunión abierta; la usa la píldora de grabación.</summary>
    [RelayCommand]
    private void ShowMeetingPage() => SelectedNavigationTab = MeetingPageTab;

    /// <summary>Botón «← Reuniones»: vuelve a la pantalla de inicio y refresca la lista.</summary>
    [RelayCommand]
    private void ShowMeetingsHome()
    {
        if (SelectedNavigationTab != HomePageTab)
        {
            SelectedNavigationTab = HomePageTab;
        }
        else
        {
            LoadSavedMeetingsAsync().SafeFireAndForget(_logger, "History_ShowMeetingsHome");
        }
    }

    // =========================================================================
    // IMPORTACIÓN DE AUDIO (DRAG & DROP)
    // =========================================================================
    [ObservableProperty]
    private bool _isImportAudioModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedImportAudioFile))]
    private string? _selectedImportAudioFilePath;

    [ObservableProperty]
    private string _selectedImportAudioFileName = string.Empty;

    [ObservableProperty]
    private string _selectedImportAudioFileSizeText = string.Empty;

    [ObservableProperty]
    private string _selectedImportAudioDurationText = string.Empty;

    [ObservableProperty]
    private string? _importAudioErrorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ImportTranscriptionOnly))]
    private bool _importWithDiarization = true;

    public bool ImportTranscriptionOnly
    {
        get => !ImportWithDiarization;
        set => ImportWithDiarization = !value;
    }

    public bool HasSelectedImportAudioFile => !string.IsNullOrWhiteSpace(SelectedImportAudioFilePath) && System.IO.File.Exists(SelectedImportAudioFilePath);

    /// <summary>
    /// Modelo predeterminado de la transcripción final (Ajustes › Transcripción). Null hasta que el usuario
    /// lo elige: entonces se propone el que recomienda el equipo. Cada reunión nueva, importar y reprocesar
    /// lo preseleccionan. Puede ser cualquier modelo ASR: los dos Qwen3 («Máxima calidad» / «Rápida») o
    /// cualquier otro descargado.
    /// </summary>
    [ObservableProperty]
    private ModelSize? _finalTranscriptionModel;

    /// <summary>
    /// Modelo predeterminado de la transcripción en vivo (Ajustes › Transcripción): uno ligero. Null =
    /// automático, el más rápido de los instalados. Cada reunión nueva lo preselecciona.
    /// </summary>
    [ObservableProperty]
    private ModelSize? _liveTranscriptionModel;

    /// <summary>Modelo en vivo elegido solo para la reunión que se prepara. Null = el predeterminado.</summary>
    [ObservableProperty]
    private ModelSize? _meetingLiveModel;

    /// <summary>Modelo final elegido solo para la reunión que se prepara. Null = el predeterminado.</summary>
    [ObservableProperty]
    private ModelSize? _meetingFinalModel;

    private ModelSize? _recommendedFinalModel;

    /// <summary>Modelo con el que se está transcribiendo en vivo la reunión en curso.</summary>
    private ModelSize? _activeLiveModel;

    /// <summary>El modelo final que se aplica: el elegido o, mientras no haya elegido, el que recomienda el equipo.</summary>
    public ModelSize EffectiveFinalModel =>
        FinalTranscriptionModel ?? _recommendedFinalModel ?? ModelSize.Qwen3_17B;

    /// <summary>El modelo en vivo predeterminado: el elegido o, si no, el más rápido de los instalados.</summary>
    public ModelSize EffectiveLiveModel =>
        LiveTranscriptionModel ?? TranscriptionQualityPolicy.ResolveLive(SafeInstalledModelSizes()) ?? ModelSize.Qwen3_06B;

    /// <summary>Modelo en vivo de la reunión que se prepara: el suyo o el predeterminado.</summary>
    public ModelSize EffectiveMeetingLiveModel => MeetingLiveModel ?? EffectiveLiveModel;

    /// <summary>Modelo final de la reunión que se prepara: el suyo o el predeterminado.</summary>
    public ModelSize EffectiveMeetingFinalModel => MeetingFinalModel ?? EffectiveFinalModel;

    private ModelPickerViewModel? _settingsLivePicker;
    private ModelPickerViewModel? _settingsFinalPicker;
    private ModelPickerViewModel? _meetingLivePicker;
    private ModelPickerViewModel? _meetingFinalPicker;
    private ModelPickerViewModel? _importModelPicker;
    private ModelPickerViewModel? _reprocessModelPicker;

    /// <summary>Ajustes › Transcripción: modelo en vivo predeterminado.</summary>
    public ModelPickerViewModel SettingsLivePicker => _settingsLivePicker ??= new(model => LiveTranscriptionModel = model);

    /// <summary>Ajustes › Transcripción: modelo final predeterminado.</summary>
    public ModelPickerViewModel SettingsFinalPicker => _settingsFinalPicker ??= new(model => FinalTranscriptionModel = model);

    /// <summary>Preparar reunión: modelo en vivo de esta reunión (no cambia el predeterminado).</summary>
    public ModelPickerViewModel MeetingLivePicker => _meetingLivePicker ??= new(model => MeetingLiveModel = model);

    /// <summary>Preparar reunión: modelo final de esta reunión (no cambia el predeterminado).</summary>
    public ModelPickerViewModel MeetingFinalPicker => _meetingFinalPicker ??= new(model => MeetingFinalModel = model);

    /// <summary>Importar audio: modelo de esta importación.</summary>
    public ModelPickerViewModel ImportModelPicker => _importModelPicker ??= new(model => ImportModel = model);

    /// <summary>Reprocesar: modelo de este reproceso.</summary>
    public ModelPickerViewModel ReprocessModelPicker => _reprocessModelPicker ??= new(model => ReprocessModel = model);

    partial void OnFinalTranscriptionModelChanged(ModelSize? value)
    {
        RefreshQualityBindings();
        SaveCurrentUserSettings();
    }

    partial void OnLiveTranscriptionModelChanged(ModelSize? value)
    {
        RefreshLiveModelBindings();
        SaveCurrentUserSettings();
    }

    partial void OnMeetingLiveModelChanged(ModelSize? value)
    {
        OnPropertyChanged(nameof(EffectiveMeetingLiveModel));
        MeetingLivePicker.Sync(EffectiveMeetingLiveModel);
    }

    partial void OnMeetingFinalModelChanged(ModelSize? value)
    {
        OnPropertyChanged(nameof(EffectiveMeetingFinalModel));
        MeetingFinalPicker.Sync(EffectiveMeetingFinalModel);
        OnPropertyChanged(nameof(ModelsSummary));
    }

    private void RefreshQualityBindings()
    {
        OnPropertyChanged(nameof(EffectiveFinalModel));
        OnPropertyChanged(nameof(EffectiveMeetingFinalModel));
        // Mientras no se haya cambiado en la reunión, el modelo de la reunión sigue al predeterminado
        if (!SettingsFinalPicker.Sync(EffectiveFinalModel) | !MeetingFinalPicker.Sync(EffectiveMeetingFinalModel))
        {
            RefreshAllModelOptions();
        }
        OnPropertyChanged(nameof(ModelsSummary));
    }

    private void RefreshLiveModelBindings()
    {
        var effective = EffectiveLiveModel;
        OnPropertyChanged(nameof(EffectiveLiveModel));
        OnPropertyChanged(nameof(EffectiveMeetingLiveModel));
        if (!SettingsLivePicker.Sync(effective) | !MeetingLivePicker.Sync(MeetingLiveModel ?? effective))
        {
            RefreshAllModelOptions();
        }
    }

    /// <summary>
    /// Una reunión nueva parte de los modelos predeterminados de Ajustes; lo que se cambie al prepararla
    /// solo vale para ella.
    /// </summary>
    private void ResetMeetingModelsToDefaults()
    {
        MeetingLiveModel = null;
        MeetingFinalModel = null;
        RebuildMeetingModelPickers();
    }

    /// <summary>Título visible de cada modelo en el selector final: calidad para Qwen3, nombre para el resto.</summary>
    private string GetModelOptionTitle(ModelSize model) => model switch
    {
        ModelSize.Qwen3_17B => Loc("Import_Quality_Max"),
        ModelSize.Qwen3_06B => Loc("Import_Quality_Fast"),
        ModelSize.LargeV3Turbo => "Whisper Large-v3 Turbo",
        ModelSize.ParakeetTdtV3 => "Parakeet TDT v3",
        _ => GetModelShortName(model)
    };

    /// <summary>Título en el selector en vivo: aquí «Rápida» no distingue nada, se usa el nombre del modelo.</summary>
    private string GetLiveModelOptionTitle(ModelSize model) => model switch
    {
        ModelSize.Qwen3_06B => "Qwen3-ASR 0.6B",
        _ => GetModelOptionTitle(model)
    };

    private string GetModelOptionSubtitle(ModelSize model, bool forLive = false) => model switch
    {
        ModelSize.Qwen3_17B => "Qwen3-ASR 1.7B · Alibaba",
        ModelSize.Qwen3_06B => forLive ? "Alibaba Qwen" :"Qwen3-ASR 0.6B · Alibaba",
        ModelSize.ParakeetTdtV3 => "NVIDIA · " + LocFmt("Models_Option_Languages", 25),
        ModelSize.CohereTranscribe => "Cohere · " + LocFmt("Models_Option_Languages", 14),
        _ => "OpenAI · " + LocFmt("Models_Option_Languages", 99)
    };

    /// <summary>Velocidad en el directo, en palabras: lo que importa es que siga el ritmo de la reunión.</summary>
    private string GetLiveSpeedText(ModelSize model) => TranscriptionQualityPolicy.SpeedLevel(model) switch
    {
        >= 5 => Loc("Models_Option_Speed_VeryFast"),
        4 => Loc("Models_Option_Speed_Fast"),
        _ => Loc("Models_Option_Speed_Moderate")
    };

    private HashSet<ModelSize> SafeInstalledModelSizes()
    {
        try
        {
            return GetInstalledModelSizes();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "No se pudo leer la lista de modelos instalados para el selector.");
            return new HashSet<ModelSize>();
        }
    }

    private IEnumerable<ModelOptionViewModel> BuildFinalModelOptions(
        IReadOnlySet<ModelSize> installed, ModelSize selected, TimeSpan? audioDuration) =>
        TranscriptionQualityPolicy.SelectableFinalModels(installed, selected).Select(model => new ModelOptionViewModel(
            model,
            GetModelOptionTitle(model),
            GetModelOptionSubtitle(model),
            BuildEstimateText(model, audioDuration),
            TranscriptionQualityPolicy.AccuracyLevel(model),
            installed.Contains(model)));

    private IEnumerable<ModelOptionViewModel> BuildLiveModelOptions(IReadOnlySet<ModelSize> installed, ModelSize selected) =>
        TranscriptionQualityPolicy.SelectableLiveModels(installed, selected).Select(model => new ModelOptionViewModel(
            model,
            GetLiveModelOptionTitle(model),
            GetModelOptionSubtitle(model, forLive: true),
            GetLiveSpeedText(model),
            TranscriptionQualityPolicy.AccuracyLevel(model),
            installed.Contains(model)));

    private void RebuildMeetingModelPickers()
    {
        var installed = SafeInstalledModelSizes();
        MeetingLivePicker.SetOptions(BuildLiveModelOptions(installed, EffectiveMeetingLiveModel), EffectiveMeetingLiveModel);
        MeetingFinalPicker.SetOptions(BuildFinalModelOptions(installed, EffectiveMeetingFinalModel, null), EffectiveMeetingFinalModel);
    }

    /// <summary>Rehace todos los selectores de modelo (tras descargar o borrar modelos, o cambiar de idioma).</summary>
    private void RefreshAllModelOptions()
    {
        var installed = SafeInstalledModelSizes();
        SettingsLivePicker.SetOptions(BuildLiveModelOptions(installed, EffectiveLiveModel), EffectiveLiveModel);
        SettingsFinalPicker.SetOptions(BuildFinalModelOptions(installed, EffectiveFinalModel, null), EffectiveFinalModel);
        RebuildMeetingModelPickers();
        ImportModelPicker.SetOptions(BuildFinalModelOptions(installed, ImportModel, _importAudioDuration), ImportModel);
        ReprocessModelPicker.SetOptions(BuildFinalModelOptions(installed, ReprocessModel, _reprocessAudioDuration), ReprocessModel);
        OnPropertyChanged(nameof(EffectiveLiveModel));
        OnPropertyChanged(nameof(EffectiveMeetingLiveModel));
    }

    public async Task EnsureRecommendedQualityAsync()
    {
        if (_recommendedFinalModel.HasValue) return;
        try
        {
            var hw = await _modelManager.DetectHardwareAsync();
            _recommendedFinalModel = hw.RecommendedFinalModel;
            RefreshQualityBindings();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "No se pudo detectar el modelo recomendado para el equipo.");
        }
    }

    /// <summary>
    /// La regla única de modelos para el procesamiento final (grabar, importar y reprocesar):
    /// elegido, si no recomendado, si no el mejor instalado, si no ninguno.
    /// </summary>
    private async Task<ModelResolution> ResolveFinalModelAsync(ModelSize? modelOverride = null)
    {
        var hw = await _modelManager.DetectHardwareAsync();
        var chosen = modelOverride ?? FinalTranscriptionModel ?? hw.RecommendedFinalModel;
        return TranscriptionQualityPolicy.ResolveFinal(chosen, hw.RecommendedFinalModel, GetInstalledModelSizes());
    }

    [ObservableProperty]
    private string _importTitle = string.Empty;

    [ObservableProperty]
    private LanguageOption? _importLanguage;

    private TimeSpan? _importAudioDuration;

    /// <summary>Modelo de esta importación: preseleccionado con el del ajuste, se puede cambiar solo para esta vez.</summary>
    [ObservableProperty]
    private ModelSize _importModel = ModelSize.Qwen3_17B;

    partial void OnImportModelChanged(ModelSize value) => ImportModelPicker.Sync(value);

    [ObservableProperty]
    private bool _importNeedsModelDownload;

    private string BuildEstimateText(ModelSize model, TimeSpan? audioDuration)
    {
        if (audioDuration is { } duration && duration > TimeSpan.Zero)
        {
            var minutes = Math.Max(1, (int)Math.Round(TranscriptionQualityPolicy.EstimateProcessing(model, duration).TotalMinutes));
            return LocFmt("Import_Quality_Estimate", minutes);
        }

        return LocFmt("Import_Quality_EstimatePerHour", TranscriptionQualityPolicy.MinutesPerAudioHour(model));
    }

    /// <summary>Las estimaciones dependen de la duración del audio: se rehacen las tarjetas de importar.</summary>
    private void RefreshImportEstimates() =>
        ImportModelPicker.SetOptions(
            BuildFinalModelOptions(SafeInstalledModelSizes(), ImportModel, _importAudioDuration), ImportModel);

    private HashSet<ModelSize> GetInstalledModelSizes() =>
        _modelManager.GetAvailableModels().Where(m => m.IsDownloaded).Select(m => m.Size).ToHashSet();

    [RelayCommand]
    private void OpenImportAudioModal()
    {
        if (IsRecording || IsStartingMeeting)
        {
            NotifyMeetingActive(Loc("Msg_Meeting_Active_ImportAudio"));
            return;
        }

        ResetImportAudioState();
        ImportWithDiarization = EnableDiarizationOnTranscription;
        ImportLanguage = SelectedLanguage;
        ImportModel = EffectiveFinalModel;
        RefreshImportEstimates();
        IsImportAudioModalOpen = true;
        InitializeImportQualityAsync().SafeFireAndForget(_logger, "Import_InitQuality");
    }

    [RelayCommand]
    private void CloseImportAudioModal()
    {
        IsImportAudioModalOpen = false;
        ResetImportAudioState();
    }

    /// <summary>Si el usuario no ha elegido modelo, se preselecciona el que recomienda el equipo.</summary>
    private async Task InitializeImportQualityAsync()
    {
        if (FinalTranscriptionModel.HasValue) return;

        await EnsureRecommendedQualityAsync();
        if (IsImportAudioModalOpen && !HasSelectedImportAudioFile)
        {
            ImportModel = EffectiveFinalModel;
        }
    }

    private void ResetImportAudioState(bool clearError = true)
    {
        _importAudioDuration = null;
        ImportTitle = string.Empty;
        ImportNeedsModelDownload = false;
        RefreshImportEstimates();
        SelectedImportAudioFilePath = null;
        SelectedImportAudioFileName = string.Empty;
        SelectedImportAudioFileSizeText = string.Empty;
        SelectedImportAudioDurationText = string.Empty;
        if (clearError)
        {
            ImportAudioErrorMessage = null;
        }
    }

    [RelayCommand]
    private void BrowseAudioFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Seleccionar archivo de audio para importar",
            Filter = SupportedAudioFormats.FileDialogFilter,
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            HandleDroppedAudioFile(dialog.FileName);
        }
    }

    public void HandleDroppedAudioFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
        {
            ResetImportAudioState(clearError: false);
            ImportAudioErrorMessage = "El archivo especificado no existe o no se puede acceder a él.";
            return;
        }

        if (!SupportedAudioFormats.IsSupported(filePath))
        {
            ResetImportAudioState(clearError: false);
            ImportAudioErrorMessage = $"Formato no compatible ({System.IO.Path.GetExtension(filePath)}). Formatos admitidos: {SupportedAudioFormats.DisplayList}.";
            return;
        }

        ImportAudioErrorMessage = null;
        SelectedImportAudioFilePath = filePath;
        SelectedImportAudioFileName = System.IO.Path.GetFileName(filePath);

        try
        {
            var fileInfo = new System.IO.FileInfo(filePath);
            SelectedImportAudioFileSizeText = FormatFileSize(fileInfo.Length);
        }
        catch
        {
            SelectedImportAudioFileSizeText = string.Empty;
        }

        SelectedImportAudioDurationText = TryGetAudioDurationString(filePath);
        ImportTitle = System.IO.Path.GetFileNameWithoutExtension(filePath);
        _importAudioDuration = TryGetAudioDuration(filePath);
        ImportNeedsModelDownload = false;
        RefreshImportEstimates();
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{(bytes / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} KB";
        return $"{(bytes / (1024.0 * 1024.0)).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB";
    }

    private static string TryGetAudioDurationString(string filePath)
    {
        try
        {
            using var reader = new NAudio.Wave.AudioFileReader(filePath);
            var time = reader.TotalTime;
            if (time > TimeSpan.Zero)
            {
                return time.TotalHours >= 1
                    ? $"Duración: {(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}"
                    : $"Duración: {time.Minutes:D2}:{time.Seconds:D2}";
            }
        }
        catch
        {
            // Metadatos de duración no críticos
        }
        return string.Empty;
    }

    private static TimeSpan? TryGetAudioDuration(string filePath)
    {
        try
        {
            using var reader = new NAudio.Wave.AudioFileReader(filePath);
            return reader.TotalTime;
        }
        catch
        {
            return null;
        }
    }

    [RelayCommand]
    private async Task ConfirmImportAudioAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedImportAudioFilePath) || !System.IO.File.Exists(SelectedImportAudioFilePath))
        {
            ImportAudioErrorMessage = "Seleccione un archivo de audio válido antes de continuar.";
            return;
        }

        var sourcePath = SelectedImportAudioFilePath;
        var duration = _importAudioDuration ?? TryGetAudioDuration(sourcePath);
        var title = string.IsNullOrWhiteSpace(ImportTitle)
            ? System.IO.Path.GetFileNameWithoutExtension(sourcePath)
            : ImportTitle.Trim();
        var languageMode = (ImportLanguage ?? SelectedLanguage)?.Mode.ToString();

        // La reunión solo se crea si hay un modelo con el que transcribir (F5): primero se resuelve el modelo
        ModelResolution resolution;
        try
        {
            resolution = await ResolveFinalModelAsync(ImportModel);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "No se pudo resolver el modelo de transcripción para importar '{Path}'.", sourcePath);
            ImportAudioErrorMessage = LocFmt("Msg_Import_Audio_Error", ex.Message);
            return;
        }

        if (!resolution.HasModel)
        {
            ImportAudioErrorMessage = Loc("Import_NoModel");
            ImportNeedsModelDownload = true;
            return;
        }

        // Cerrar el diálogo y crear la reunión
        IsImportAudioModalOpen = false;
        ResetImportAudioState();

        try
        {
            var finalModelToUse = resolution.Model!.Value.ToString();

            // 1. Crear reunión a través de MeetingService
            var meeting = await _meetingService.CreateImportedMeetingAsync(
                title: title,
                sourceAudioFilePath: sourcePath,
                audioDuration: duration,
                language: languageMode);

            // 2. Registrar en la lista de reuniones guardadas inmediatamente
            var historyItem = FindHistoryItem(meeting.Id) ?? AddOrReplaceHistoryItem(meeting);
            SelectedHistoricalMeeting = historyItem;

            // 3. Abrir la reunión: la página muestra la banda de progreso
            OnPropertyChanged(nameof(HasCurrentMeeting));
            OnPropertyChanged(nameof(CanOpenMeetingFolder));
            OnPropertyChanged(nameof(CanExportMeeting));

            // 4. Lanzar procesamiento final en segundo plano según opción seleccionada
            var processingMode = ImportWithDiarization
                ? ProcessingMode.TranscriptionAndDiarization
                : ProcessingMode.TranscriptionOnly;

            // Persistir preferencia del usuario
            EnableDiarizationOnTranscription = ImportWithDiarization;
            SaveCurrentUserSettings();

            var modelName = _modelManager.GetAvailableModels().FirstOrDefault(m => m.Size == resolution.Model)?.Name
                            ?? finalModelToUse;
            StatusMessage = resolution.IsFallback
                ? LocFmt("Import_Fallback_Notice", modelName)
                : $"Reunión '{meeting.Title}' importada. Procesando ({processingMode}) en segundo plano...";
            var bgTask = _meetingProcessingService.EnqueueOrProcessAsync(meeting.Id, finalModelToUse, processingMode);
            CurrentProcessingTask = bgTask;

            await OpenMeetingAsync(historyItem);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al importar el archivo de audio '{Path}'.", sourcePath);
            NotifyProblem(Loc("Msg_Banner_Import_Audio_Failed"), ex.Message);
        }
    }

    // =========================================================================
    // IMPORTACIÓN DE TRANSCRIPCIÓN (DRAG & DROP)
    // =========================================================================
    [ObservableProperty]
    private bool _isImportTranscriptModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedImportTranscriptFile))]
    private string? _selectedImportTranscriptFilePath;

    [ObservableProperty]
    private string _selectedImportTranscriptFileName = string.Empty;

    [ObservableProperty]
    private string _selectedImportTranscriptFileSizeText = string.Empty;

    [ObservableProperty]
    private string? _importTranscriptErrorMessage;

    public bool HasSelectedImportTranscriptFile => !string.IsNullOrWhiteSpace(SelectedImportTranscriptFilePath) && System.IO.File.Exists(SelectedImportTranscriptFilePath);

    [RelayCommand]
    private void OpenImportTranscriptModal()
    {
        if (IsRecording || IsStartingMeeting)
        {
            NotifyMeetingActive(Loc("Msg_Meeting_Active_ImportTranscript"));
            return;
        }

        ResetImportTranscriptState();
        IsImportTranscriptModalOpen = true;
    }

    [RelayCommand]
    private void CloseImportTranscriptModal()
    {
        IsImportTranscriptModalOpen = false;
        ResetImportTranscriptState();
    }

    private void ResetImportTranscriptState(bool clearError = true)
    {
        SelectedImportTranscriptFilePath = null;
        SelectedImportTranscriptFileName = string.Empty;
        SelectedImportTranscriptFileSizeText = string.Empty;
        if (clearError)
        {
            ImportTranscriptErrorMessage = null;
        }
    }

    [RelayCommand]
    private void BrowseTranscriptFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Seleccionar archivo de transcripción para importar",
            Filter = DictaMeeting.Meetings.Models.SupportedTranscriptFormats.FileDialogFilter,
            CheckFileExists = true,
            Multiselect = false
        };

        if (dialog.ShowDialog() == true)
        {
            HandleDroppedTranscriptFile(dialog.FileName);
        }
    }

    public void HandleDroppedTranscriptFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
        {
            ResetImportTranscriptState(clearError: false);
            ImportTranscriptErrorMessage = "El archivo especificado no existe o no se puede acceder a él.";
            return;
        }

        if (!DictaMeeting.Meetings.Models.SupportedTranscriptFormats.IsSupported(filePath))
        {
            ResetImportTranscriptState(clearError: false);
            ImportTranscriptErrorMessage = $"Formato no compatible ({System.IO.Path.GetExtension(filePath)}). Formatos admitidos: {DictaMeeting.Meetings.Models.SupportedTranscriptFormats.DisplayList}.";
            return;
        }

        ImportTranscriptErrorMessage = null;
        SelectedImportTranscriptFilePath = filePath;
        SelectedImportTranscriptFileName = System.IO.Path.GetFileName(filePath);

        try
        {
            var fileInfo = new System.IO.FileInfo(filePath);
            SelectedImportTranscriptFileSizeText = FormatFileSize(fileInfo.Length);
        }
        catch
        {
            SelectedImportTranscriptFileSizeText = string.Empty;
        }
    }

    [RelayCommand]
    private async Task ConfirmImportTranscriptAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedImportTranscriptFilePath) || !System.IO.File.Exists(SelectedImportTranscriptFilePath))
        {
            ImportTranscriptErrorMessage = "Seleccione un archivo de transcripción válido antes de continuar.";
            return;
        }

        var sourcePath = SelectedImportTranscriptFilePath;
        var fileNameWithoutExt = System.IO.Path.GetFileNameWithoutExtension(sourcePath);

        // Cerrar modal
        IsImportTranscriptModalOpen = false;
        ResetImportTranscriptState();

        try
        {
            // 1. Crear reunión a partir de la transcripción (sin audio, sin Whisper)
            var meeting = await _meetingService.CreateMeetingFromTranscriptAsync(
                title: fileNameWithoutExt,
                sourceTranscriptFilePath: sourcePath);

            // 2. Registrar en la lista de reuniones guardadas inmediatamente
            var historyItem = FindHistoryItem(meeting.Id) ?? AddOrReplaceHistoryItem(meeting);
            SelectedHistoricalMeeting = historyItem;

            // 3. Mostrar inmediatamente en la vista de historial
            SelectedNavigationTab = HomePageTab;

            OnPropertyChanged(nameof(HasCurrentMeeting));
            OnPropertyChanged(nameof(CanOpenMeetingFolder));
            OnPropertyChanged(nameof(CanExportMeeting));

            Notify($"Transcripción '{meeting.Title}' importada correctamente. {meeting.Transcript.Count} segmentos cargados.");
        }
        catch (System.IO.InvalidDataException ex)
        {
            _logger?.LogWarning(ex, "Archivo de transcripción inválido o vacío: '{Path}'.", sourcePath);
            NotifyWarning(ex.Message);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al importar la transcripción '{Path}'.", sourcePath);
            NotifyProblem(Loc("Msg_Banner_Import_Transcript_Failed"), ex.Message);
        }
    }

    // Ajustes Globales (Whisper, OpenRouter AI, Tema)

    // =========================================================================
    // AJUSTES COMO PÁGINA (Fase 2 · paso 6)
    // =========================================================================

    /// <summary>Página de Ajustes.</summary>
    public const int SettingsPageTab = 2;

    public const int SettingsSectionGeneral = 0;
    public const int SettingsSectionRecording = 1;
    public const int SettingsSectionTranscription = 2;
    public const int SettingsSectionAi = 3;
    public const int SettingsSectionVocabulary = 4;
    public const int SettingsSectionPrivacy = 5;
    public const int SettingsSectionAbout = 6;

    [ObservableProperty]
    private int _settingsSection;

    private int _tabBeforeSettings = HomePageTab;

    public bool IsSettingsPage => SelectedNavigationTab == SettingsPageTab;

    /// <summary>Abre Ajustes, directamente en una sección.</summary>
    public void ShowSettingsSection(int section)
    {
        if (SelectedNavigationTab != SettingsPageTab)
        {
            _tabBeforeSettings = SelectedNavigationTab;
        }

        switch (section)
        {
            case SettingsSectionTranscription:
                PrepareModelCatalog();
                break;
            case SettingsSectionAi:
                PrepareAiConfig();
                break;
            case SettingsSectionVocabulary:
                VocabularyManager.RefreshTerms();
                break;
        }

        SettingsSection = section;
        SelectedNavigationTab = SettingsPageTab;
    }

    [RelayCommand]
    private void OpenGlobalSettings()
    {
        CheckConfiguredApiKey();
        ShowSettingsSection(SettingsSectionGeneral);
    }

    [RelayCommand]
    private void CloseSettings()
    {
        SaveCurrentUserSettings();
        SelectedNavigationTab = _tabBeforeSettings == SettingsPageTab ? HomePageTab : _tabBeforeSettings;
    }

    [RelayCommand]
    private void SelectSettingsSection(object? param)
    {
        var section = param switch
        {
            int i => i,
            string s when int.TryParse(s, out var parsed) => parsed,
            _ => SettingsSection
        };
        ShowSettingsSection(Math.Clamp(section, SettingsSectionGeneral, SettingsSectionAbout));
    }

    [RelayCommand]
    private void OpenPrivacySettings() => ShowSettingsSection(SettingsSectionPrivacy);

    // Catálogo y Gestión Explícita de Modelos Whisper
    public ObservableCollection<WhisperModelCardViewModel> ModelCatalog { get; } = new();

    private void PrepareModelCatalog()
    {
        if (string.IsNullOrWhiteSpace(FirstRunHardwareSummary))
        {
            Task.Run(async () =>
            {
                try
                {
                    var hw = await _modelManager.DetectHardwareAsync();
                    var available = _modelManager.GetAvailableModels();
                    var liveName = available.FirstOrDefault(m => m.Size == hw.RecommendedLiveModel)?.Name ?? hw.RecommendedLiveModel.ToString();
                    var finalName = available.FirstOrDefault(m => m.Size == hw.RecommendedFinalModel)?.Name ?? hw.RecommendedFinalModel.ToString();
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        FirstRunHardwareSummary = $"CPU con {hw.CpuLogicalCores} núcleos y {hw.TotalRamGb:F0} GB de RAM. Recomendado en vivo: {liveName} | Final: {finalName}.";
                    });
                }
                catch
                {
                    // ignored
                }
            }).SafeFireAndForget(_logger, "OpenModelManager_DetectHardware");
        }
        RefreshModelCatalog();
    }

    [RelayCommand]
    private void OpenModelManager() => ShowSettingsSection(SettingsSectionTranscription);

    // Acerca de DictaMeeting (sección de Ajustes)
    public string AppVersionText => $"Versión {AppVersionNumber}";

    public string AppVersionShortText => $"v{AppVersionNumber}";

    /// <summary>
    /// Versión con dos cifras (MAYOR.MENOR, p. ej. «2.0»), el formato de numeración desde la 2.0.
    /// AssemblyVersion lleva cuatro cifras por exigencia de .NET; las dos últimas siempre son 0.
    /// </summary>
    public static string AppVersionNumber
    {
        get
        {
            var version = typeof(MainViewModel).Assembly.GetName().Version;
            return version == null ? "2.0" : $"{version.Major}.{version.Minor}";
        }
    }

    [RelayCommand]
    private void OpenGitHubUrl()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = "https://github.com/oakmusic/dictameeting",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudo abrir el enlace de GitHub.");
        }
    }

    // Historial de Reuniones Guardadas
    public ObservableCollection<MeetingHistoryItemViewModel> SavedMeetings { get; } = new();
    public ObservableCollection<TranscriptSegmentViewModel> HistoricalTranscriptSegments { get; } = new();
    public ObservableCollection<LiveSummaryCardViewModel> HistoricalSummaryCards { get; } = new();
    public ObservableCollection<string> HistoricalRealParticipants { get; } = new();
    public ObservableCollection<SpeakerViewModel> HistoricalParticipants { get; } = new();

    [ObservableProperty]
    private string _newHistoricalRealParticipantName = string.Empty;

    [RelayCommand]
    private void AddHistoricalRealParticipant()
    {
        var name = NewHistoricalRealParticipantName?.Trim();
        if (string.IsNullOrWhiteSpace(name) || SelectedHistoricalMeeting == null) return;

        if (!HistoricalRealParticipants.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            HistoricalRealParticipants.Add(name);
            if (!SelectedHistoricalMeeting.Meeting.ExpectedParticipants.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                SelectedHistoricalMeeting.Meeting.ExpectedParticipants.Add(name);
            }
            _repository.SaveMeetingAsync(SelectedHistoricalMeeting.Meeting, CancellationToken.None).SafeFireAndForget(_logger, "AddHistoricalRealParticipant_SaveMeeting");
        }
        NewHistoricalRealParticipantName = string.Empty;
    }

    [RelayCommand]
    private void RemoveHistoricalRealParticipant(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || SelectedHistoricalMeeting == null) return;
        var existing = HistoricalRealParticipants.FirstOrDefault(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            HistoricalRealParticipants.Remove(existing);
            SelectedHistoricalMeeting.Meeting.ExpectedParticipants.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
            _repository.SaveMeetingAsync(SelectedHistoricalMeeting.Meeting, CancellationToken.None).SafeFireAndForget(_logger, "RemoveHistoricalRealParticipant_SaveMeeting");
        }
    }

    [ObservableProperty]
    private MeetingHistoryItemViewModel? _selectedHistoricalMeeting;

    [ObservableProperty]
    private string _historySearchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoMeetings))]
    private bool _isLoadingHistory;

    [ObservableProperty]
    private string _selectedHistoryActaMarkdown = string.Empty;

    [ObservableProperty]
    private int _historicalDetailTab; // 0 = Transcripción, 1 = Resumen, 2 = Acta

    [RelayCommand]
    private void SelectHistoricalTab0() => HistoricalDetailTab = 0;

    [RelayCommand]
    private void SelectHistoricalTab1() => HistoricalDetailTab = 1;

    [RelayCommand]
    private void SelectHistoricalTab2() => HistoricalDetailTab = 2;

    [ObservableProperty]
    private bool _isEditingHistoricalTitle;

    [ObservableProperty]
    private string _editingHistoricalTitleText = string.Empty;

    [RelayCommand]
    private void StartEditHistoricalTitle()
    {
        if (SelectedHistoricalMeeting == null) return;
        EditingHistoricalTitleText = SelectedHistoricalMeeting.Title;
        IsEditingHistoricalTitle = true;
    }

    [RelayCommand]
    private async Task FinishEditHistoricalTitleAsync()
    {
        if (SelectedHistoricalMeeting == null)
        {
            IsEditingHistoricalTitle = false;
            return;
        }

        var newTitle = string.IsNullOrWhiteSpace(EditingHistoricalTitleText)
            ? SelectedHistoricalMeeting.Title
            : EditingHistoricalTitleText.Trim();

        SelectedHistoricalMeeting.Title = newTitle;
        try
        {
            await _repository.SaveMeetingAsync(SelectedHistoricalMeeting.Meeting, CancellationToken.None);
            Notify($"Título de la reunión actualizado a '{newTitle}'.");
        }
        catch (Exception ex)
        {
            NotifyProblem(Loc("Msg_Banner_Title_Save_Failed"), ex.Message);
        }
        finally
        {
            IsEditingHistoricalTitle = false;
        }
    }

    #region Delete Meeting Modal & Operations

    [ObservableProperty]
    private bool _isDeleteMeetingModalOpen;

    [ObservableProperty]
    private bool _isDeletingMeeting;

    [ObservableProperty]
    private MeetingHistoryItemViewModel? _meetingToDelete;

    [ObservableProperty]
    private string _deleteMeetingErrorMessage = string.Empty;

    [RelayCommand]
    public void PromptDeleteMeeting(MeetingHistoryItemViewModel? item)
    {
        if (IsDeletingMeeting) return;

        var target = item ?? SelectedHistoricalMeeting;
        if (target == null) return;

        // Validar si la reunión está actualmente grabando o en procesamiento activo
        if (_meetingService.CurrentMeeting?.Id == target.Id && (IsRecording || IsStartingMeeting))
        {
            NotifyWarning(Loc("DeleteMeeting_Error_ActiveRecording"));
            return;
        }

        if (_meetingProcessingService.IsProcessing && _meetingProcessingService.CurrentMeetingId == target.Id)
        {
            NotifyWarning(Loc("DeleteMeeting_Error_Processing"));
            return;
        }

        MeetingToDelete = target;
        DeleteMeetingErrorMessage = string.Empty;
        IsDeletingMeeting = false;
        IsDeleteMeetingModalOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteMeeting()
    {
        if (IsDeletingMeeting) return;
        IsDeleteMeetingModalOpen = false;
        MeetingToDelete = null;
        DeleteMeetingErrorMessage = string.Empty;
    }

    [RelayCommand]
    public async Task ConfirmDeleteMeetingAsync()
    {
        if (IsDeletingMeeting || MeetingToDelete == null) return;

        var targetItem = MeetingToDelete;
        var meetingId = targetItem.Id;
        var meetingTitle = targetItem.Title;

        // Comprobación de seguridad en el momento de confirmación
        if (_meetingService.CurrentMeeting?.Id == meetingId && (IsRecording || IsStartingMeeting))
        {
            DeleteMeetingErrorMessage = Loc("DeleteMeeting_Error_ActiveRecording");
            return;
        }

        if (_meetingProcessingService.IsProcessing && _meetingProcessingService.CurrentMeetingId == meetingId)
        {
            DeleteMeetingErrorMessage = Loc("DeleteMeeting_Error_Processing");
            return;
        }

        IsDeletingMeeting = true;
        DeleteMeetingErrorMessage = string.Empty;

        try
        {
            // 1. Si la reunión a eliminar está actualmente abierta en el workspace, liberar reproductor y audio
            bool wasCurrentInWorkspace = _meetingService.CurrentMeeting?.Id == meetingId;
            if (wasCurrentInWorkspace || string.Equals(_audioPlayerService.CurrentAudioFilePath, targetItem.Meeting.AudioFilePath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    _audioPlayerService.Stop();
                    _audioPlayerService.Close();
                    _transcriptAudioSyncService.Clear();
                }
                catch (Exception ex)
                {
                    _logger?.LogWarning(ex, "Fallo no crítico al liberar el reproductor de audio antes de eliminar la reunión.");
                }
            }

            // 2. Ejecutar la eliminación completa en el repositorio
            await _repository.DeleteMeetingAsync(meetingId);

            // 3. Si era la reunión abierta en el espacio de trabajo, limpiar el workspace
            //    sin salir de la pantalla en la que está el usuario
            if (wasCurrentInWorkspace)
            {
                var page = SelectedNavigationTab;
                CreateNewMeeting();
                SelectedNavigationTab = page == MeetingPageTab ? HomePageTab : page;
            }

            // 4. Actualizar la colección de reuniones del historial
            RemoveHistoryItem(meetingId);

            // 5. Actualizar la reunión seleccionada en la vista previa
            if (SelectedHistoricalMeeting?.Id == meetingId)
            {
                SelectedHistoricalMeeting = SavedMeetings.FirstOrDefault();
            }

            IsDeleteMeetingModalOpen = false;
            MeetingToDelete = null;
            Notify(LocFmt("DeleteMeeting_Success_Status", meetingTitle));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al eliminar la reunión {MeetingId}", meetingId);
            DeleteMeetingErrorMessage = $"{Loc("DeleteMeeting_Error_Failed")}: {ex.Message}";
        }
        finally
        {
            IsDeletingMeeting = false;
        }
    }

    #endregion

    [RelayCommand]
    private void CancelEditHistoricalTitle()
    {
        IsEditingHistoricalTitle = false;
    }

    private Meeting? _actaTargetMeeting;

    // Primer Arranque y Recomendación de Hardware
    [ObservableProperty]
    private bool _firstRunModelsPromptCompleted = false;

    [ObservableProperty]
    private bool _isFirstRunModelsModalOpen;

    [ObservableProperty]
    private bool _isFirstRunDownloading;

    [ObservableProperty]
    private double _firstRunTotalProgress;

    [ObservableProperty]
    private string _firstRunTotalProgressPercentText = "0%";

    [ObservableProperty]
    private string _firstRunStatusMessage = string.Empty;

    [ObservableProperty]
    private string? _firstRunErrorMessage;

    [ObservableProperty]
    private bool _firstRunHasError;

    [ObservableProperty]
    private string _firstRunDownloadButtonText = "Descargar modelos";

    [ObservableProperty]
    private int _firstRunMissingCount;

    public System.Collections.ObjectModel.ObservableCollection<FirstRunModelItemViewModel> FirstRunModels { get; } = new();

    private CancellationTokenSource? _firstRunCts;
    private bool _hasCheckedFirstRun;

    [ObservableProperty]
    private bool _isFirstRunOnboardingVisible;

    [ObservableProperty]
    private string _firstRunHardwareSummary = string.Empty;

    [ObservableProperty]
    private ModelSize _firstRunRecommendedModel = ModelSize.Qwen3_06B;

    // Configuración de Ubicación de Almacenamiento de Modelos Locales
    [ObservableProperty]
    private string _currentModelsDirectory = string.Empty;

    [ObservableProperty]
    private string _editableModelsDirectory = string.Empty;

    [ObservableProperty]
    private bool _hasMinimumAsrModelInstalled;

    [ObservableProperty]
    private string _minimumAsrStatusText = string.Empty;

    [ObservableProperty]
    private string _detectedModelsSummary = string.Empty;

    [ObservableProperty]
    private bool _isCustomModelsDirectory;

    [ObservableProperty]
    private string _modelsDirectoryTypeBadge = "Ubicación predeterminada";

    [ObservableProperty]
    private bool _isModelsDirectoryAccessible = true;

    [ObservableProperty]
    private string _modelsDirectoryWarningMessage = string.Empty;

    // Modal de Confirmación y Progreso de Migración de Modelos
    [ObservableProperty]
    private bool _isMoveModelsModalOpen;

    [ObservableProperty]
    private string? _pendingModelsDirectory;

    [ObservableProperty]
    private string _moveModelsSourceDirectory = string.Empty;

    [ObservableProperty]
    private string _moveModelsTargetDirectory = string.Empty;

    [ObservableProperty]
    private int _moveModelsFoundCount;

    [ObservableProperty]
    private string _moveModelsFoundFormattedSize = string.Empty;

    [ObservableProperty]
    private bool _isMovingModels;

    [ObservableProperty]
    private string _movingModelsCurrentItem = string.Empty;

    [ObservableProperty]
    private string _movingModelsCurrentOperation = string.Empty;

    [ObservableProperty]
    private double _movingModelsTotalProgress;

    [ObservableProperty]
    private string _movingModelsTotalProgressPercentText = "0%";

    [ObservableProperty]
    private string? _moveModelsErrorMessage;

    [ObservableProperty]
    private bool _moveModelsHasError;

    private CancellationTokenSource? _moveModelsCts;

    public bool IsIdle => CurrentState == MeetingState.Idle && !IsStartingMeeting;
    public bool IsRecording => CurrentState == MeetingState.Recording;
    public bool IsProcessing => CurrentState == MeetingState.Processing || CurrentState == MeetingState.Finalizing;
    public bool IsCompleted => CurrentState == MeetingState.Completed;
    public bool CanStartMeeting => !IsStartingMeeting && CurrentState == MeetingState.Idle && !IsOpenMeetingCompleted;
    public bool IsPreparedNewMeeting => !IsRecording && !IsOpenMeetingCompleted;
    public string StartButtonText => IsStartingMeeting
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Starting"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Start"];
    public string StartButtonToolTip => IsStartingMeeting
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Starting_Tooltip"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Start_Tooltip"];
    public bool CanStopMeeting => !IsStoppingMeeting && IsRecording;
    public string StopButtonText => IsStoppingMeeting
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Stopping"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Stop"];
    public string StopButtonToolTip => IsStoppingMeeting
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Stopping_Tooltip"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Stop_Tooltip"];
    public string PrepStatusTitle => IsStartingMeeting
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Starting"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Prepared"];
    public string PrepStatusSubtitle => IsStartingMeeting
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Starting_Subtitle"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Meeting_Ready_Subtitle"];
    public bool HasCurrentMeeting => _meetingService.CurrentMeeting != null;
    public bool CanOpenMeetingFolder => _meetingService.CurrentMeeting != null;
    public bool CanExportMeeting => _meetingService.CurrentMeeting != null &&
                                    (CurrentState == MeetingState.Completed || IsOpenMeetingCompleted) &&
                                    !IsPostProcessing &&
                                    !IsRecording &&
                                    !IsProcessing;

    public Meeting? CurrentOpenMeeting => _meetingService.CurrentMeeting;

    public bool IsOpenMeetingCompleted =>
        _meetingService.CurrentMeeting != null &&
        (_meetingService.CurrentMeeting.State == MeetingState.Completed || CurrentState == MeetingState.Completed) &&
        !IsRecording && !IsProcessing;

    public bool CanEditMeetingTitle => (IsIdle || IsOpenMeetingCompleted) && !IsRecording && !IsProcessing;

    public string OpenMeetingSubtitle
    {
        get
        {
            var m = _meetingService.CurrentMeeting;
            if (m == null) return string.Empty;
            var loc = DictaMeeting.App.Services.LocalizationManager.Instance;

            var dateStr = m.Date.ToString("dd MMM yyyy", loc.CurrentUICulture);
            var startTimeStr = m.StartTime?.ToLocalTime().ToString("HH:mm") ?? m.Date.ToString("HH:mm");
            var endTimeStr = m.EndTime?.ToLocalTime().ToString("HH:mm") ?? "";
            var timeRange = string.IsNullOrEmpty(endTimeStr) ? startTimeStr : $"{startTimeStr}–{endTimeStr}";

            var partCount = Math.Max(m.Participants.Count, m.ExpectedParticipants?.Count ?? 0);
            var partStr = partCount == 1
                ? loc["Meeting_Participant_Single"]
                : string.Format(loc["Meeting_Participant_Multiple"], partCount);

            // Una reunión terminada muestra su propio idioma, no el ajuste actual (U6)
            string? langStr;
            if (IsOpenMeetingCompleted)
            {
                langStr = string.IsNullOrWhiteSpace(m.Language)
                    ? null
                    : AvailableLanguages.FirstOrDefault(l => string.Equals(l.Mode.ToString(), m.Language, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? m.Language;
            }
            else
            {
                langStr = SelectedLanguage?.DisplayName ?? "Español";
            }

            var stateStr = IsOpenMeetingCompleted
                ? loc["Meeting_Status_Completed"]
                : (IsRecording ? loc["Meeting_Status_Recording"] : loc["Meeting_Status_Prepared"]);

            var parts = new List<string> { dateStr, timeRange, partStr, stateStr };
            if (!string.IsNullOrWhiteSpace(langStr)) parts.Add(langStr);
            return string.Join(" · ", parts);
        }
    }

    public string OpenMeetingAudioStatusText
    {
        get
        {
            var m = _meetingService.CurrentMeeting;
            if (m == null) return string.Empty;
            var loc = DictaMeeting.App.Services.LocalizationManager.Instance;
            if (IsPostProcessing) return loc["Meeting_Audio_Processing"];
            return m.AudioFileExists() ? loc["Meeting_Audio_Available"] : loc["Meeting_Audio_None"];
        }
    }

    public bool CanReprocessMeeting =>
        IsOpenMeetingCompleted &&
        _meetingService.CurrentMeeting != null &&
        _meetingService.CurrentMeeting.AudioFileExists() &&
        !IsProcessing && !IsRecording && !IsPostProcessing;

    #region Reproductor de Audio y Sincronización

    public bool HasPlayerAudio =>
        IsOpenMeetingCompleted &&
        _meetingService.CurrentMeeting != null &&
        _meetingService.CurrentMeeting.AudioFileExists() &&
        !IsProcessing && !IsRecording && !IsPostProcessing;

    public bool IsAudioPlaying => _audioPlayerService.IsPlaying;

    public TimeSpan AudioPosition => _audioPlayerService.Position;

    public TimeSpan AudioDuration => _audioPlayerService.Duration;

    public string AudioPositionText
    {
        get
        {
            var pos = _audioPlayerService.Position;
            var dur = _audioPlayerService.Duration;

            if (dur.TotalHours >= 1)
            {
                return $"{(int)pos.TotalHours:D2}:{pos.Minutes:D2}:{pos.Seconds:D2} / {(int)dur.TotalHours:D2}:{dur.Minutes:D2}:{dur.Seconds:D2}";
            }

            return $"{pos.Minutes:D2}:{pos.Seconds:D2} / {dur.Minutes:D2}:{dur.Seconds:D2}";
        }
    }

    [ObservableProperty]
    private double _audioSliderValue;

    public double AudioSliderMaximum => Math.Max(1.0, _audioPlayerService.Duration.TotalSeconds);

    public double AudioVolume
    {
        get => _audioPlayerService.Volume;
        set
        {
            if (Math.Abs(_audioPlayerService.Volume - value) > 0.001)
            {
                _audioPlayerService.Volume = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AudioVolumePercentText));
                OnPropertyChanged(nameof(AudioVolumeToolTip));
                OnPropertyChanged(nameof(IsAudioVolumeZeroOrMuted));
            }
        }
    }

    public bool IsAudioMuted
    {
        get => _audioPlayerService.IsMuted;
        set
        {
            if (_audioPlayerService.IsMuted != value)
            {
                _audioPlayerService.IsMuted = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AudioVolumeToolTip));
                OnPropertyChanged(nameof(IsAudioVolumeZeroOrMuted));
            }
        }
    }

    public bool IsAudioVolumeZeroOrMuted => IsAudioMuted || AudioVolume <= 0.01;

    public string AudioVolumePercentText => $"{(int)(AudioVolume * 100)}%";

    public string AudioVolumeToolTip => IsAudioMuted
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Player_Volume_Muted_Tooltip"]
        : string.Format(DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Player_Volume_Tooltip"], AudioVolumePercentText);

    public string AudioPlayPauseButtonToolTip => IsAudioPlaying
        ? DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Player_Pause_Tooltip"]
        : DictaMeeting.App.Services.LocalizationManager.Instance["Audio_Player_Play_Tooltip"];

    public bool IsUserSeekingAudio
    {
        get => _isUserSeekingAudio;
        set => _isUserSeekingAudio = value;
    }

    private static readonly double[] PlaybackRates = { 1.0, 1.25, 1.5, 2.0 };

    /// <summary>Capturas de pantalla de la reunión abierta.</summary>
    public MeetingScreenshotsViewModel Screenshots { get; } = new();

    private IReadOnlyList<SpeakerSpan> _speakerStrip = Array.Empty<SpeakerSpan>();

    /// <summary>Tramos de «quién habla» bajo la línea de tiempo del reproductor.</summary>
    public IReadOnlyList<SpeakerSpan> SpeakerStrip
    {
        get => _speakerStrip;
        private set
        {
            _speakerStrip = value;
            OnPropertyChanged();
        }
    }

    public double AudioPlaybackRate => _audioPlayerService.PlaybackRate;

    public string AudioPlaybackRateText =>
        string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{_audioPlayerService.PlaybackRate:0.##}×");

    /// <summary>Alterna entre 1×, 1,25×, 1,5× y 2×.</summary>
    [RelayCommand]
    public void CyclePlaybackSpeed()
    {
        var current = _audioPlayerService.PlaybackRate;
        var next = PlaybackRates.FirstOrDefault(r => r > current + 0.001);
        _audioPlayerService.PlaybackRate = next > 0 ? next : PlaybackRates[0];
        OnPropertyChanged(nameof(AudioPlaybackRate));
        OnPropertyChanged(nameof(AudioPlaybackRateText));
    }

    /// <summary>Lleva el audio al instante de una captura.</summary>
    [RelayCommand]
    public void SeekToScreenshot(ScreenshotItemViewModel? shot)
    {
        if (shot == null || !HasPlayerAudio) return;

        _audioPlayerService.Seek(shot.Time);
        Screenshots.Select(shot);
        _transcriptAudioSyncService.UpdateActiveSegment(shot.Time);
        _isUserSeekingAudio = false;
        AudioSliderValue = _audioPlayerService.Position.TotalSeconds;
        OnPropertyChanged(nameof(AudioPosition));
        OnPropertyChanged(nameof(AudioPositionText));
    }

    /// <summary>
    /// Atajos del reproductor (Espacio, ←, →). El llamante garantiza que el foco no está en un campo de texto.
    /// Devuelve true si la tecla se ha consumido.
    /// </summary>
    public bool TryHandlePlayerShortcut(System.Windows.Input.Key key)
    {
        if (!IsMeetingPage || !HasPlayerAudio) return false;

        switch (key)
        {
            case System.Windows.Input.Key.Space:
                TogglePlayPauseAudio();
                return true;
            case System.Windows.Input.Key.Left:
                SkipBackAudio();
                return true;
            case System.Windows.Input.Key.Right:
                SkipForwardAudio();
                return true;
            default:
                return false;
        }
    }

    private void LoadReviewTimeline(Meeting meeting)
    {
        var duration = meeting.Duration;
        Screenshots.Load(HasPlayerAudio || meeting.State == MeetingState.Completed ? MeetingFolderPath : null, duration);

        foreach (var seg in TranscriptSegments)
        {
            seg.HasScreenshot = ReviewTimeline.AnyWithin(Screenshots.Times, seg.StartTime, seg.EndTime);
        }

        SpeakerStrip = ReviewTimeline.BuildSpeakerSpans(TranscriptSegments, duration);
        if (WorkspaceRightTab == 2 && !Screenshots.HasScreenshots) WorkspaceRightTab = 0;
        _audioPlayerService.PlaybackRate = 1.0;
        OnPropertyChanged(nameof(AudioPlaybackRate));
        OnPropertyChanged(nameof(AudioPlaybackRateText));
    }

    public event EventHandler<TranscriptSegmentViewModel>? RequestScrollToSegment;

    [RelayCommand]
    public void TogglePlayPauseAudio()
    {
        if (!HasPlayerAudio) return;
        _audioPlayerService.TogglePlayPause();
    }

    [RelayCommand]
    public void PlayAudio()
    {
        if (!HasPlayerAudio) return;
        _audioPlayerService.Play();
    }

    [RelayCommand]
    public void PauseAudio()
    {
        _audioPlayerService.Pause();
    }

    [RelayCommand]
    public void SkipBackAudio()
    {
        if (!HasPlayerAudio) return;
        _audioPlayerService.SeekRelative(TimeSpan.FromSeconds(-5));
    }

    [RelayCommand]
    public void SkipForwardAudio()
    {
        if (!HasPlayerAudio) return;
        _audioPlayerService.SeekRelative(TimeSpan.FromSeconds(5));
    }

    [RelayCommand]
    public void ToggleMuteAudio()
    {
        IsAudioMuted = !IsAudioMuted;
    }

    public void OnAudioSliderSeek(double seconds)
    {
        if (!HasPlayerAudio) return;
        var target = TimeSpan.FromSeconds(seconds);
        _audioPlayerService.Seek(target);
        _transcriptAudioSyncService.UpdateActiveSegment(target);
        if (_transcriptAudioSyncService.ActiveSegment != null)
        {
            RequestScrollToSegment?.Invoke(this, _transcriptAudioSyncService.ActiveSegment);
        }
    }

    [RelayCommand]
    public void SeekToSegment(TranscriptSegmentViewModel? segment)
    {
        if (segment == null || !HasPlayerAudio) return;

        var pos = _transcriptAudioSyncService.GetPositionForSegment(segment);
        _suppressNextAutoScroll = true;
        _audioPlayerService.Seek(pos);
        _transcriptAudioSyncService.SetActiveSegment(segment);
    }

    public void OnTranscriptSegmentClicked(TranscriptSegmentViewModel segment)
    {
        SeekToSegment(segment);
    }

    private void OnAudioPlayerPositionChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(AudioPosition));
        OnPropertyChanged(nameof(AudioPositionText));

        if (!_isUserSeekingAudio)
        {
            AudioSliderValue = _audioPlayerService.Position.TotalSeconds;
        }

        Screenshots.UpdatePosition(_audioPlayerService.Position);

        bool changed = _transcriptAudioSyncService.UpdateActiveSegment(_audioPlayerService.Position);
        if (changed)
        {
            if (_suppressNextAutoScroll)
            {
                _suppressNextAutoScroll = false;
            }
            else if (_transcriptAudioSyncService.ActiveSegment != null)
            {
                RequestScrollToSegment?.Invoke(this, _transcriptAudioSyncService.ActiveSegment);
            }
        }
    }

    private void OnAudioPlayerPlaybackStateChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsAudioPlaying));
        OnPropertyChanged(nameof(AudioPlayPauseButtonToolTip));
    }

    private void OnAudioPlayerMediaOpened(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(AudioDuration));
        OnPropertyChanged(nameof(AudioSliderMaximum));
        OnPropertyChanged(nameof(AudioPositionText));

        // La duración real del audio puede diferir de la guardada: recolocar marcas y franja de voces
        var realDuration = _audioPlayerService.Duration;
        if (realDuration > TimeSpan.Zero)
        {
            Screenshots.SetDuration(realDuration);
            SpeakerStrip = ReviewTimeline.BuildSpeakerSpans(TranscriptSegments, realDuration);
        }
    }

    private void OnAudioPlayerMediaEnded(object? sender, EventArgs e)
    {
        _transcriptAudioSyncService.UpdateActiveSegment(TimeSpan.Zero);
    }

    private void OnActiveTranscriptSegmentChanged(object? sender, TranscriptSegmentViewModel? activeSeg)
    {
        var activeSpeakerId = activeSeg?.SpeakerId;
        foreach (var p in Participants)
        {
            p.IsSelected = !string.IsNullOrEmpty(activeSpeakerId) &&
                           string.Equals(p.Id, activeSpeakerId, StringComparison.OrdinalIgnoreCase);
        }
    }

    [RelayCommand]
    public void NavigateToFirstSpeakerUtterance(SpeakerViewModel? speaker)
    {
        if (speaker == null || string.IsNullOrWhiteSpace(speaker.Id)) return;
        if (TranscriptSegments.Count == 0) return;

        // 1. Identificar el speaker correspondiente mediante su identificador interno, no mediante el nombre que aparece visualmente.
        // 2. Buscar todas sus intervenciones en la transcripción final diarizada.
        var speakerSegments = TranscriptSegments
            .Where(s => !string.IsNullOrEmpty(s.SpeakerId) &&
                        string.Equals(s.SpeakerId, speaker.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // 3. Si el speaker no tiene ninguna intervención asociada, no modifiques la posición del audio ni la selección actual.
        if (speakerSegments.Count == 0)
        {
            _logger?.LogInformation("El interlocutor {SpeakerId} no tiene intervenciones en la transcripción actual", speaker.Id);
            return;
        }

        // 4. Asegurar que los timestamps están resueltos correctamente (incluso si proceden de formato texto).
        foreach (var s in speakerSegments)
        {
            if (s.StartTime == TimeSpan.Zero && s.EndTime == TimeSpan.Zero &&
                !string.IsNullOrWhiteSpace(s.FormattedTime) &&
                s.FormattedTime != "00:00:00")
            {
                if (TimeSpan.TryParse(s.FormattedTime, out var parsed))
                {
                    s.StartTime = parsed;
                    if (s.EndTime <= s.StartTime)
                    {
                        s.EndTime = parsed + TimeSpan.FromSeconds(3);
                    }
                }
            }
        }

        // 5. Localizar la primera intervención cronológicamente, utilizando su timestamp inicial.
        var firstSegment = speakerSegments.OrderBy(s => s.StartTime).First();

        // 6. Seleccionar esa intervención y resaltar la tarjeta del speaker
        foreach (var p in Participants)
        {
            p.IsSelected = (p == speaker);
        }

        _transcriptAudioSyncService.SetActiveSegment(firstSegment);

        // 7. Desplazar automáticamente el panel de transcripción hasta esa tarjeta, haciéndola visible.
        _suppressNextAutoScroll = true;
        RequestScrollToSegment?.Invoke(this, firstSegment);

        // 8. Posicionar el reproductor de audio exactamente en el timestamp inicial de esa intervención.
        if (HasPlayerAudio || _audioPlayerService.HasAudio)
        {
            var pos = _transcriptAudioSyncService.GetPositionForSegment(firstSegment);
            _audioPlayerService.Seek(pos);
            _isUserSeekingAudio = false;
            AudioSliderValue = _audioPlayerService.Position.TotalSeconds;
            OnPropertyChanged(nameof(AudioPosition));
            OnPropertyChanged(nameof(AudioPositionText));
        }
    }

    #endregion

    [ObservableProperty]
    private int _workspaceRightTab = 0; // 0 = Resumen, 1 = Acta

    [RelayCommand]
    private void SelectWorkspaceRightTab(object? param)
    {
        if (param is int idx) WorkspaceRightTab = idx;
        else if (param is string str && int.TryParse(str, out var parsed)) WorkspaceRightTab = parsed;
    }

    [RelayCommand]
    private void SelectWorkspaceRightTab0() => WorkspaceRightTab = 0;

    [RelayCommand]
    private void SelectWorkspaceRightTab1() => WorkspaceRightTab = 1;

    [RelayCommand]
    private void SelectWorkspaceRightTab2() => WorkspaceRightTab = 2;

    public MainViewModel(
        IMeetingService meetingService,
        IDocumentExporter documentExporter,
        IMeetingRepository repository,
        IAudioDeviceService audioDeviceService,
        IAudioCaptureService audioCaptureService,
        IModelManager modelManager,
        ITranscriptionService transcriptionService,
        ILiveTranscriptionPipeline livePipeline,
        ISpeakerDiarizationService diarizationService,
        ISpeakerTranscriptAligner speakerAligner,
        IAiActaService aiActaService,
        ISecureStorageService secureStorage,
        IUserSettingsService? userSettingsService = null,
        ILogger<MainViewModel>? logger = null,
        IMeetingProcessingService? meetingProcessingService = null,
        ILiveSummaryCoordinator? liveSummaryCoordinator = null,
        ILiveSummaryModelManager? liveSummaryModelManager = null,
        IVocabularyService? vocabularyService = null,
        IAudioPlayerService? audioPlayerService = null,
        ITranscriptAudioSyncService? transcriptAudioSyncService = null,
        ScreenCaptureViewModel? screenCapture = null)
    {
        _meetingService = meetingService;
        _documentExporter = documentExporter;
        _repository = repository;
        _audioDeviceService = audioDeviceService;
        _audioCaptureService = audioCaptureService;
        _modelManager = modelManager;
        _transcriptionService = transcriptionService;
        _livePipeline = livePipeline;
        _diarizationService = diarizationService;
        _speakerAligner = speakerAligner;
        _aiActaService = aiActaService;
        _secureStorage = secureStorage;
        _userSettingsService = userSettingsService ?? new UserSettingsService();
        _logger = logger;
        DictaMeeting.App.Services.ThemeManager.ThemeChanged += OnThemeManagerChanged;
        _vocabularyService = vocabularyService ?? new VocabularyService();
        VocabularyManager = new VocabularyManagerViewModel(_vocabularyService);
        _vocabularyService.VocabularyChanged += (s, e) => OnPropertyChanged(nameof(VocabularyCount));

        // Capturas periódicas de una ventana durante la grabación (función opcional)
        var windowEnumeration = new DictaMeeting.ScreenCapture.Windows.Win32WindowEnumerationService();
        ScreenCapture = screenCapture ?? new ScreenCaptureViewModel(
            new DictaMeeting.ScreenCapture.Services.ScreenshotSessionService(
                new DictaMeeting.ScreenCapture.Capture.WindowsGraphicsCaptureService(),
                windowEnumeration,
                new DictaMeeting.ScreenCapture.Detection.FrameChangeDetector(),
                new DictaMeeting.ScreenCapture.Storage.ScreenshotStorageService()),
            windowEnumeration,
            _userSettingsService);

        Layout = new WorkspaceLayoutViewModel(SaveCurrentUserSettings);
        InitializeAiModelLists();

        _audioPlayerService = audioPlayerService ?? new AudioPlayerService();
        _transcriptAudioSyncService = transcriptAudioSyncService ?? new TranscriptAudioSyncService();

        _audioPlayerService.PositionChanged += OnAudioPlayerPositionChanged;
        _audioPlayerService.PlaybackStateChanged += OnAudioPlayerPlaybackStateChanged;
        _audioPlayerService.MediaOpened += OnAudioPlayerMediaOpened;
        _audioPlayerService.MediaEnded += OnAudioPlayerMediaEnded;
        _transcriptAudioSyncService.ActiveSegmentChanged += OnActiveTranscriptSegmentChanged;

        _meetingProcessingService = meetingProcessingService ?? new DictaMeeting.App.Services.MeetingProcessingService(
            repository,
            transcriptionService,
            modelManager,
            diarizationService,
            speakerAligner);

        _liveSummaryModelManager = liveSummaryModelManager ?? new LocalLiveSummaryModelManager();
        _liveSummaryCoordinator = liveSummaryCoordinator ?? new LiveSummaryCoordinator(
            new LocalLlamaCppSummaryService(_liveSummaryModelManager, vocabularyService: _vocabularyService),
            _liveSummaryModelManager);

        _isLiveSummaryModelDownloaded = _liveSummaryModelManager.IsModelDownloaded();
        _liveSummaryCoordinator.SummaryUpdated += OnLiveSummaryUpdated;
        _liveSummaryCoordinator.GeneratingStateChanged += OnLiveSummaryGeneratingStateChanged;

        _meetingProcessingService.ProgressChanged += OnProcessingProgressChanged;
        _meetingProcessingService.ProcessingCompleted += OnMeetingProcessingCompleted;

        _durationTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _durationTimer.Tick += (_, _) =>
        {
            if (IsRecording)
            {
                var elapsed = DateTimeOffset.Now - _meetingStartTime;
                DurationText = $"{(int)elapsed.TotalHours:D2}:{elapsed.Minutes:D2}:{elapsed.Seconds:D2}";
                UpdateLiveSummaryRelativeTime();
            }
        };

        // Eventos del servicio de reunión
        _meetingService.StateChanged += OnMeetingStateChanged;
        _meetingService.SegmentAppended += OnSegmentAppended;
        _meetingService.SegmentUpdated += OnSegmentUpdated;
        _meetingService.SpeakerUpdated += OnSpeakerUpdated;
        _meetingService.SpeakerMerged += OnSpeakerMerged;

        // Eventos del servicio de captura de audio
        _audioCaptureService.AudioLevelUpdated += OnAudioLevelUpdated;
        _audioCaptureService.CaptureErrorOccurred += OnCaptureErrorOccurred;
        _audioCaptureService.MicrophoneMuteChanged += (s, muted) =>
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                IsMicrophoneMuted = muted;
            });
        };
        _audioCaptureService.SystemAudioMuteChanged += (s, muted) =>
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                IsSystemAudioMuted = muted;
            });
        };
        _audioCaptureService.SpeakingWhileMutedDetected += OnSpeakingWhileMutedDetected;
        _audioDeviceService.DevicesChanged += (_, _) =>
        {
            Application.Current?.Dispatcher.InvokeAsync(LoadAudioDevicesAsync);
        };

        // Notificaciones dinámicas de cambios en participantes
        Participants.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TotalParticipantsCount));
            OnPropertyChanged(nameof(ParticipantsSummaryText));
        };
        RealParticipants.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(TotalParticipantsCount));
            OnPropertyChanged(nameof(ParticipantsSummaryText));
        };

        // Eventos del pipeline de transcripción en tiempo real
        _livePipeline.SegmentProduced += OnLiveSegmentProduced;

        InitializeModelsAndLanguages();

        // Carga inicial de dispositivos reales
        LoadAudioDevicesAsync().SafeFireAndForget(_logger, "Constructor_LoadAudioDevices");
    }

    private void InitializeModelsAndLanguages()
    {
        // 1. Modelos para transcripción en vivo (streaming ligero)
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            IsAutomatic = true,
            DisplayName = "Automático (Rápido)",
            Description = "Detecta hardware y prioriza fluidez y baja latencia"
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Qwen3_06B,
            DisplayName = "Qwen3-ASR 0.6B (~950 MB)",
            Description = "Rápido en CPU y adecuado para reuniones técnicas."
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Qwen3_17B,
            DisplayName = "Qwen3-ASR 1.7B (~2.4 GB)",
            Description = "Máxima fidelidad para reuniones técnicas."
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Tiny,
            DisplayName = "Tiny (~75 MB)",
            Description = "Ultra rápido para equipos con pocos recursos."
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Base,
            DisplayName = "Base (~142 MB)",
            Description = "Equilibrio entre velocidad y precisión en CPU."
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Small,
            DisplayName = "Small (~466 MB)",
            Description = "Alta precisión, especialmente en nombres propios."
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Medium,
            DisplayName = "Medium (~1.5 GB)",
            Description = "Alta precisión para reuniones técnicas complejas."
        });
        AvailableLiveModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.LargeV3Turbo,
            DisplayName = "Large-v3 Turbo (~1.6 GB)",
            Description = "Máxima calidad de transcripción."
        });

        // 2. Modelos para transcripción definitiva (post-procesado de alta fidelidad)
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            IsAutomatic = true,
            DisplayName = "Automático (Alta Fidelidad)",
            Description = "Aprovecha al máximo el hardware para la máxima fidelidad"
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            IsSameAsLive = true,
            DisplayName = "Mismo que en vivo (Sin recarga)",
            Description = "Reutiliza el modelo en vivo sin demora de recarga"
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Qwen3_06B,
            DisplayName = "Qwen3-ASR 0.6B (~950 MB)",
            Description = "Rápido en CPU y adecuado para reuniones técnicas."
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Qwen3_17B,
            DisplayName = "Qwen3-ASR 1.7B (~2.4 GB)",
            Description = "Máxima fidelidad para reuniones técnicas."
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Tiny,
            DisplayName = "Tiny (~75 MB)",
            Description = "Ultra rápido para equipos con pocos recursos."
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Base,
            DisplayName = "Base (~142 MB)",
            Description = "Equilibrio entre velocidad y precisión en CPU."
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Small,
            DisplayName = "Small (~466 MB)",
            Description = "Alta precisión, especialmente en nombres propios."
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.Medium,
            DisplayName = "Medium (~1.5 GB)",
            Description = "Alta precisión para reuniones técnicas complejas."
        });
        AvailableFinalModels.Add(new TranscriptionModelOption
        {
            ModelSize = ModelSize.LargeV3Turbo,
            DisplayName = "Large-v3 Turbo (~1.6 GB)",
            Description = "Máxima calidad de transcripción."
        });

        UpdateTranscriptionModelAvailability(_modelManager.GetAvailableModels());

        _isLoadingSettings = true;
        try
        {
            // Colección retrocompatible AvailableModels
            foreach (var opt in AvailableLiveModels)
            {
                AvailableModels.Add(opt);
            }

            SelectedLiveModel = AvailableLiveModels[0];
            SelectedModel = SelectedLiveModel;
            SelectedFinalModel = AvailableFinalModels[0];

            // Opciones de Idiomas
            AvailableLanguages.Add(new LanguageOption
            {
                Mode = LanguageMode.Auto,
                DisplayName = "Auto (Español + Inglés)"
            });
            AvailableLanguages.Add(new LanguageOption
            {
                Mode = LanguageMode.Spanish,
                DisplayName = "Español"
            });
            AvailableLanguages.Add(new LanguageOption
            {
                Mode = LanguageMode.English,
                DisplayName = "English"
            });

            SelectedLanguage = AvailableLanguages.FirstOrDefault(l => l.Mode == LanguageMode.Spanish) ?? AvailableLanguages[0];

            // Restaurar preferencias de modelos, idioma, audio y tema guardados
            var savedSettings = _userSettingsService.LoadSettings();

            CaptureMicrophone = savedSettings.CaptureMicrophone;
            _audioCaptureService.CaptureMicrophone = savedSettings.CaptureMicrophone;

            CaptureSystemAudio = savedSettings.CaptureSystemAudio;
            _audioCaptureService.CaptureSystemAudio = savedSettings.CaptureSystemAudio;

            EnableDiarizationOnTranscription = savedSettings.EnableDiarizationOnTranscription;

            if (!string.IsNullOrEmpty(savedSettings.SelectedLiveModel))
            {
                var matched = AvailableLiveModels.FirstOrDefault(m =>
                    (savedSettings.SelectedLiveModel == "Auto" && m.IsAutomatic) ||
                    m.ModelSize?.ToString() == savedSettings.SelectedLiveModel);
                if (matched != null)
                {
                    SelectedLiveModel = matched;
                    SelectedModel = matched;
                }
            }

            if (!string.IsNullOrEmpty(savedSettings.SelectedFinalModel))
            {
                var matched = AvailableFinalModels.FirstOrDefault(m =>
                    (savedSettings.SelectedFinalModel == "SameAsLive" && m.IsSameAsLive) ||
                    (savedSettings.SelectedFinalModel == "Auto" && m.IsAutomatic) ||
                    m.ModelSize?.ToString() == savedSettings.SelectedFinalModel);
                if (matched != null)
                {
                    SelectedFinalModel = matched;
                }
            }

            if (TranscriptionQualityPolicy.ParseSavedFinalModel(savedSettings.FinalTranscriptionModel, savedSettings.FinalTranscriptionQuality) is { } savedFinalModel)
            {
                FinalTranscriptionModel = savedFinalModel;
            }

            if (TranscriptionQualityPolicy.ParseSavedLiveModel(savedSettings.LiveTranscriptionModel) is { } savedLiveModel)
            {
                LiveTranscriptionModel = savedLiveModel;
            }

            if (!string.IsNullOrEmpty(savedSettings.SelectedLanguage))
            {
                var matched = AvailableLanguages.FirstOrDefault(l => l.Mode.ToString() == savedSettings.SelectedLanguage);
                if (matched != null)
                {
                    SelectedLanguage = matched;
                }
            }

            // Apariencia: Sistema por defecto. Quien ya había elegido el modo oscuro lo conserva.
            var savedTheme = !string.IsNullOrEmpty(savedSettings.ThemeMode)
                ? savedSettings.ThemeMode
                : (savedSettings.IsDarkMode ? nameof(DictaMeeting.App.Services.ThemeMode.Dark) : nameof(DictaMeeting.App.Services.ThemeMode.System));
            if (ThemeMode == savedTheme)
            {
                DictaMeeting.App.Services.ThemeManager.SetMode(Enum.Parse<DictaMeeting.App.Services.ThemeMode>(savedTheme, true));
                IsDarkMode = DictaMeeting.App.Services.ThemeManager.IsDarkMode;
            }
            else
            {
                ThemeMode = savedTheme;
            }

            if (!string.IsNullOrEmpty(savedSettings.UiLanguage))
            {
                UiLanguage = savedSettings.UiLanguage;
            }
            else
            {
                UiLanguage = UserSettingsService.DetectWindowsLanguage();
            }
            DictaMeeting.App.Services.LocalizationManager.Instance.SetLanguage(UiLanguage);

            // Cargar configuración de Servidor Personalizado
            CustomAiEndpoint = savedSettings.CustomAiEndpoint ?? string.Empty;
            SelectedAiConfigProvider = !string.IsNullOrWhiteSpace(savedSettings.SelectedAiConfigProvider)
                ? savedSettings.SelectedAiConfigProvider
                : "OpenRouter";

            // Cargar preferencias de Privacidad y Recordatorio de Grabación
            ShowRecordingNotice = savedSettings.ShowRecordingNotice;
            HasSeenRecordingNotice = savedSettings.HasSeenRecordingNotice;
            FirstRunModelsPromptCompleted = savedSettings.FirstRunModelsPromptCompleted;

            // Cargar preferencias de capturas de pantalla de ventana
            ScreenCapture.LoadFrom(savedSettings);
            Layout.LoadFrom(savedSettings);
            CurrentModelsDirectory = savedSettings.EffectiveModelsDirectory;
            EditableModelsDirectory = CurrentModelsDirectory;
            IsCustomModelsDirectory = savedSettings.IsCustomModelsDirectory;
            ModelsDirectoryTypeBadge = IsCustomModelsDirectory ? "Ubicación personalizada" : "Ubicación predeterminada";

            if (!string.Equals(_modelManager.ModelsDirectory, CurrentModelsDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _modelManager.SetModelsDirectory(CurrentModelsDirectory);
                _liveSummaryModelManager.SetModelsDirectory(Path.Combine(CurrentModelsDirectory, "summary"));
                _diarizationService.SetModelsFolder(Path.Combine(CurrentModelsDirectory, "diarization"));
            }

            if (!ModelStorageManager.IsDirectoryAccessible(CurrentModelsDirectory))
            {
                IsModelsDirectoryAccessible = false;
                ModelsDirectoryWarningMessage = $"La ubicación de los modelos no está disponible ({CurrentModelsDirectory}). Conecte la unidad o seleccione otra ubicación.";
                _logger?.LogWarning("La ubicación configurada de modelos '{Path}' no está accesible.", CurrentModelsDirectory);
            }
            else
            {
                IsModelsDirectoryAccessible = true;
                ModelsDirectoryWarningMessage = string.Empty;
            }

            // Modelos de IA para actas (listas de OpenRouter y del servidor personalizado)
            LoadAiModelSettings(savedSettings);

            // Opciones de Niveles de Detalle del Acta
            AvailableDetailLevels.Add(ActaDetailLevel.Breve);
            AvailableDetailLevels.Add(ActaDetailLevel.Normal);
            AvailableDetailLevels.Add(ActaDetailLevel.Detallada);
            AvailableDetailLevels.Add(ActaDetailLevel.Exhaustiva);
            SelectedDetailLevel = ActaDetailLevel.Normal;

            // Comprobar estado de API Key
            CheckConfiguredApiKey();
        }
        finally
        {
            _isLoadingSettings = false;
        }

        // Los desplegables se rehacen con los modelos guardados (pueden no estar en la lista inicial)
        RefreshAllModelOptions();

        DictaMeeting.App.Services.LocalizationManager.Instance.CultureChanged += _ =>
        {
            OnPropertyChanged(nameof(SystemSummaryBadge));
            OnPropertyChanged(nameof(ThemeToggleToolTip));
            OnPropertyChanged(nameof(CurrentThemeName));
            OnPropertyChanged(nameof(StartButtonText));
            OnPropertyChanged(nameof(StartButtonToolTip));
            OnPropertyChanged(nameof(StopButtonText));
            OnPropertyChanged(nameof(StopButtonToolTip));
            OnPropertyChanged(nameof(PrepStatusTitle));
            OnPropertyChanged(nameof(PrepStatusSubtitle));
            OnPropertyChanged(nameof(OpenMeetingSubtitle));
            OnPropertyChanged(nameof(OpenMeetingAudioStatusText));
            OnPropertyChanged(nameof(AudioSourcesSummary));
            OnPropertyChanged(nameof(AudioSourcesToolTip));
            OnPropertyChanged(nameof(ModelsSummary));
            OnPropertyChanged(nameof(AudioVolumeToolTip));
            OnPropertyChanged(nameof(AudioPlayPauseButtonToolTip));
            OnPropertyChanged(nameof(MuteButtonToolTip));
            OnPropertyChanged(nameof(MicrophoneLiveLabelText));
            OnPropertyChanged(nameof(SystemAudioLiveLabelText));
            OnPropertyChanged(nameof(SystemAudioToolTip));
            OnPropertyChanged(nameof(TranscriptHeaderTitle));
            OnPropertyChanged(nameof(SummaryHeaderTitle));
            OnPropertyChanged(nameof(TranscriptHeaderSubtitle));
            CheckConfiguredApiKey();

            foreach (var item in _allSavedMeetings)
            {
                item.RefreshStatus();
            }
        };
    }

    public async Task CheckFirstRunExperienceAsync()
    {
        if (_hasCheckedFirstRun) return;
        _hasCheckedFirstRun = true;

        try
        {
            var available = _modelManager.GetAvailableModels();
            var hw = await _modelManager.DetectHardwareAsync();
            FirstRunRecommendedModel = hw.RecommendedLiveModel;
            var modelInfo = available.FirstOrDefault(m => m.Size == hw.RecommendedLiveModel);
            var modelName = modelInfo?.Name ?? hw.RecommendedLiveModel.ToString();
            var modelMb = modelInfo != null && modelInfo.FileSizeBytes > 0 ? $" (~{modelInfo.FileSizeBytes / 1_000_000} MB)" : "";
            var finalName = available.FirstOrDefault(m => m.Size == hw.RecommendedFinalModel)?.Name ?? hw.RecommendedFinalModel.ToString();
            FirstRunHardwareSummary = $"CPU con {hw.CpuLogicalCores} núcleos y {hw.TotalRamGb:F0} GB de RAM. Recomendado en vivo: {modelName}{modelMb} | Final: {finalName}.";

            // Comprobar preferencia persistida de primer arranque
            var savedSettings = _userSettingsService?.LoadSettings() ?? new UserSettings();
            FirstRunModelsPromptCompleted = savedSettings.FirstRunModelsPromptCompleted;

            if (FirstRunModelsPromptCompleted)
            {
                _logger?.LogInformation("El asistente de primer arranque ya fue completado previamente. No se muestra el modal.");
                return;
            }

            // Comprobar cuáles de los 3 modelos básicos recomendados están descargados
            RefreshFirstRunModelsStatus();

            int missingCount = FirstRunModels.Count(m => !m.IsDownloaded);

            // Si están los 3 descargados: marcar silenciosamente el primer arranque como completado
            if (missingCount == 0)
            {
                FirstRunModelsPromptCompleted = true;
                SaveCurrentUserSettings();
                _logger?.LogInformation("Primer arranque: Todos los modelos recomendados ya están instalados. Onboarding marcado silenciosamente como completado.");
                return;
            }

            // Si falta al menos uno: mostrar el modal de Modelos básicos
            UpdateFirstRunButtonText();
            IsFirstRunModelsModalOpen = true;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudo completar la verificación del asistente de primer arranque.");
        }
    }

    public void RefreshFirstRunModelsStatus()
    {
        var available = _modelManager.GetAvailableModels();
        var qwen06Info = available.FirstOrDefault(m => m.Size == ModelSize.Qwen3_06B);
        var qwen17Info = available.FirstOrDefault(m => m.Size == ModelSize.Qwen3_17B);

        bool summaryDownloaded = _liveSummaryModelManager.IsModelDownloaded();
        bool qwen06Downloaded = qwen06Info?.IsDownloaded ?? false;
        bool qwen17Downloaded = qwen17Info?.IsDownloaded ?? false;

        var downloadedAsr = available.Where(m => m.IsDownloaded).ToList();
        HasMinimumAsrModelInstalled = downloadedAsr.Count > 0;
        if (HasMinimumAsrModelInstalled)
        {
            MinimumAsrStatusText = $"✓ Requisito mínimo cumplido: {downloadedAsr.Count} modelo(s) ASR disponible(s) ({string.Join(", ", downloadedAsr.Select(m => m.Name))}).";
        }
        else
        {
            MinimumAsrStatusText = "⚠️ Requisito mínimo no cumplido: es necesario disponer de al menos un modelo ASR para poder transcribir.";
        }

        int totalDetected = downloadedAsr.Count + (summaryDownloaded ? 1 : 0) + (_modelManager.IsVadModelDownloaded() ? 1 : 0) + (_modelManager.IsDiarizationModelDownloaded() ? 1 : 0);
        if (totalDetected == 0)
        {
            DetectedModelsSummary = "La carpeta seleccionada no contiene modelos previamente descargados.";
        }
        else
        {
            DetectedModelsSummary = $"Se han detectado {totalDetected} modelo(s) compatible(s) en esta ubicación.";
        }

        if (FirstRunModels.Count == 0)
        {
            // 1. Qwen2.5-1.5B-Instruct (Resumen en vivo)
            FirstRunModels.Add(new FirstRunModelItemViewModel
            {
                Id = "summary_15b",
                ModelSize = null,
                Name = _liveSummaryModelManager.ModelName,
                Role = "Resumen en vivo",
                SizeBytes = _liveSummaryModelManager.ModelSizeBytes,
                FormattedSize = FormatBytes(_liveSummaryModelManager.ModelSizeBytes, includeTilde: true),
                IsDownloaded = summaryDownloaded,
                StatusText = summaryDownloaded ? "✓ Disponible" : "↓ Pendiente"
            });

            // 2. Qwen3-ASR 0.6B (Transcripción en vivo)
            FirstRunModels.Add(new FirstRunModelItemViewModel
            {
                Id = "asr_06b",
                ModelSize = ModelSize.Qwen3_06B,
                Name = qwen06Info?.Name ?? "Qwen3-ASR 0.6B",
                Role = "Transcripción en vivo",
                SizeBytes = qwen06Info?.FileSizeBytes ?? (950L * 1024 * 1024),
                FormattedSize = FormatBytes(qwen06Info?.FileSizeBytes ?? (950L * 1024 * 1024), includeTilde: true),
                IsDownloaded = qwen06Downloaded,
                StatusText = qwen06Downloaded ? "✓ Disponible" : "↓ Pendiente"
            });

            // 3. Qwen3-ASR 1.7B (Transcripción final)
            FirstRunModels.Add(new FirstRunModelItemViewModel
            {
                Id = "asr_17b",
                ModelSize = ModelSize.Qwen3_17B,
                Name = qwen17Info?.Name ?? "Qwen3-ASR 1.7B",
                Role = "Transcripción final",
                SizeBytes = qwen17Info?.FileSizeBytes ?? 2404222421L,
                FormattedSize = FormatBytes(qwen17Info?.FileSizeBytes ?? 2404222421L, includeTilde: true),
                IsDownloaded = qwen17Downloaded,
                StatusText = qwen17Downloaded ? "✓ Disponible" : "↓ Pendiente"
            });
        }
        else
        {
            var item0 = FirstRunModels.FirstOrDefault(m => m.Id == "summary_15b");
            if (item0 != null)
            {
                item0.IsDownloaded = summaryDownloaded;
                if (!item0.IsDownloading)
                {
                    item0.StatusText = summaryDownloaded ? "✓ Disponible" : "↓ Pendiente";
                }
            }

            var item1 = FirstRunModels.FirstOrDefault(m => m.Id == "asr_06b");
            if (item1 != null)
            {
                item1.IsDownloaded = qwen06Downloaded;
                if (!item1.IsDownloading)
                {
                    item1.StatusText = qwen06Downloaded ? "✓ Disponible" : "↓ Pendiente";
                }
            }

            var item2 = FirstRunModels.FirstOrDefault(m => m.Id == "asr_17b");
            if (item2 != null)
            {
                item2.IsDownloaded = qwen17Downloaded;
                if (!item2.IsDownloading)
                {
                    item2.StatusText = qwen17Downloaded ? "✓ Disponible" : "↓ Pendiente";
                }
            }
        }

        UpdateFirstRunButtonText();
    }

    private void UpdateFirstRunButtonText()
    {
        int missing = FirstRunModels.Count(m => !m.IsDownloaded);
        FirstRunMissingCount = missing;
        if (missing == 1)
        {
            FirstRunDownloadButtonText = "Descargar 1 modelo";
        }
        else if (missing > 1)
        {
            FirstRunDownloadButtonText = $"Descargar {missing} modelos";
        }
        else
        {
            FirstRunDownloadButtonText = "Descargar modelos";
        }
    }

    private (bool hasSpace, long freeBytes, long requiredBytes) CheckDiskSpace(long bytesRequired)
    {
        try
        {
            var targetDir = !string.IsNullOrWhiteSpace(CurrentModelsDirectory)
                ? CurrentModelsDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var root = System.IO.Path.GetPathRoot(targetDir);
            if (string.IsNullOrEmpty(root))
            {
                return (true, 0, bytesRequired);
            }

            var drive = new System.IO.DriveInfo(root);
            if (!drive.IsReady)
            {
                return (false, 0, bytesRequired);
            }

            long free = drive.AvailableFreeSpace;
            long safetyMargin = 200L * 1024 * 1024; // 200 MB de margen de seguridad
            bool ok = free >= (bytesRequired + safetyMargin);
            return (ok, free, bytesRequired);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudo verificar el espacio en disco con DriveInfo.");
            return (true, 0, bytesRequired);
        }
    }

    private static string FormatBytes(long bytes, bool includeTilde = false)
    {
        string prefix = includeTilde ? "~" : "";
        if (bytes >= 1024L * 1024 * 1024)
        {
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return $"{prefix}{gb.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} GB";
        }
        if (bytes >= 1024L * 1024)
        {
            double mb = bytes / (1024.0 * 1024.0);
            return $"{prefix}{mb.ToString("0", System.Globalization.CultureInfo.InvariantCulture)} MB";
        }
        return $"{prefix}{(bytes / 1024.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture)} KB";
    }

    [RelayCommand]
    public async Task StartFirstRunDownloadsAsync()
    {
        if (IsFirstRunDownloading) return;

        if (!IsModelsDirectoryAccessible)
        {
            FirstRunHasError = true;
            FirstRunErrorMessage = $"La ubicación de los modelos no está disponible ({CurrentModelsDirectory}). Conecte la unidad o seleccione otra ubicación antes de continuar.";
            return;
        }

        RefreshFirstRunModelsStatus();
        var missingModels = FirstRunModels.Where(m => !m.IsDownloaded).ToList();
        if (missingModels.Count == 0)
        {
            FirstRunModelsPromptCompleted = true;
            SaveCurrentUserSettings();
            IsFirstRunModelsModalOpen = false;
            return;
        }

        long totalBytesRequired = missingModels.Sum(m => m.SizeBytes);
        var (hasSpace, freeBytes, reqBytes) = CheckDiskSpace(totalBytesRequired);
        if (!hasSpace)
        {
            FirstRunHasError = true;
            FirstRunErrorMessage = $"No hay suficiente espacio disponible en disco para descargar los modelos seleccionados.\nSe necesitan aproximadamente {FormatBytes(reqBytes)} y solo hay disponibles {FormatBytes(freeBytes)}.";
            return;
        }

        FirstRunHasError = false;
        FirstRunErrorMessage = null;
        IsFirstRunDownloading = true;
        FirstRunTotalProgress = 0.0;
        FirstRunTotalProgressPercentText = "0%";
        FirstRunStatusMessage = "Iniciando descarga de modelos recomendados...";

        foreach (var model in missingModels)
        {
            model.IsWaiting = true;
            model.StatusText = "Esperando...";
            model.DownloadProgress = 0.0;
            model.ProgressText = "0%";
        }

        _firstRunCts = new CancellationTokenSource();
        var ct = _firstRunCts.Token;

        long completedBytesPreviousModels = 0;
        try
        {
            foreach (var modelItem in missingModels)
            {
                ct.ThrowIfCancellationRequested();

                modelItem.IsWaiting = false;
                modelItem.IsDownloading = true;
                modelItem.StatusText = "Descargando...";
                FirstRunStatusMessage = $"Descargando {modelItem.Name}...";

                long currentModelSize = modelItem.SizeBytes;

                var progress = new Progress<double>(p =>
                {
                    void UpdateProgress()
                    {
                        modelItem.DownloadProgress = p;
                        int percent = Math.Clamp((int)(p * 100), 0, 100);
                        long currentDownloaded = (long)(p * currentModelSize);
                        modelItem.ProgressText = $"{percent}% ({FormatBytes(currentDownloaded)} / {FormatBytes(currentModelSize)})";

                        if (totalBytesRequired > 0)
                        {
                            long totalSoFar = completedBytesPreviousModels + currentDownloaded;
                            double overall = Math.Clamp((double)totalSoFar / totalBytesRequired, 0.0, 1.0);
                            FirstRunTotalProgress = overall;
                            FirstRunTotalProgressPercentText = $"{(int)(overall * 100)}%";
                        }
                    }

                    if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                    {
                        Application.Current.Dispatcher.InvokeAsync(UpdateProgress);
                    }
                    else
                    {
                        UpdateProgress();
                    }
                });

                if (modelItem.Id == "summary_15b")
                {
                    await _liveSummaryModelManager.EnsureModelDownloadedAsync(progress, ct);
                    IsLiveSummaryModelDownloaded = true;
                }
                else if (modelItem.ModelSize.HasValue)
                {
                    await _modelManager.EnsureModelDownloadedAsync(modelItem.ModelSize.Value, progress, ct);
                }

                modelItem.IsDownloading = false;
                modelItem.IsDownloaded = true;
                modelItem.DownloadProgress = 1.0;
                modelItem.StatusText = "✓ Descargado";
                modelItem.ProgressText = "100%";

                completedBytesPreviousModels += currentModelSize;
            }

            FirstRunTotalProgress = 1.0;
            FirstRunTotalProgressPercentText = "100%";
            FirstRunStatusMessage = "¡Todos los modelos recomendados se han descargado correctamente!";

            FirstRunModelsPromptCompleted = true;
            SaveCurrentUserSettings();

            RefreshModelCatalog();
            Notify("Modelos básicos listos para usar sin conexión.");

            await Task.Delay(1200);

            IsFirstRunModelsModalOpen = false;
        }
        catch (OperationCanceledException)
        {
            _logger?.LogInformation("Descarga de modelos básicos cancelada por el usuario.");
            FirstRunStatusMessage = "Descarga cancelada.";
            FirstRunModelsPromptCompleted = true;
            SaveCurrentUserSettings();
            RefreshFirstRunModelsStatus();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error durante la descarga de modelos básicos en el primer arranque.");
            FirstRunHasError = true;
            FirstRunErrorMessage = $"No se ha podido conectar con el servidor de descarga o se produjo un fallo:\n{ex.Message}\n\nPuedes volver a intentarlo ahora o descargar los modelos más tarde desde Ajustes.";
            RefreshFirstRunModelsStatus();
        }
        finally
        {
            IsFirstRunDownloading = false;
            _firstRunCts?.Dispose();
            _firstRunCts = null;
        }
    }

    [RelayCommand]
    public void CancelFirstRunDownloads()
    {
        if (_firstRunCts != null && !_firstRunCts.IsCancellationRequested)
        {
            _firstRunCts.Cancel();
        }
    }

    [RelayCommand]
    public void OpenModelCatalogFromFirstRun()
    {
        IsFirstRunModelsModalOpen = false;
        FirstRunModelsPromptCompleted = true;
        SaveCurrentUserSettings();
        OpenModelManager();
    }

    [RelayCommand]
    public void DismissFirstRunModal()
    {
        IsFirstRunModelsModalOpen = false;
        FirstRunModelsPromptCompleted = true;
        SaveCurrentUserSettings();
        _logger?.LogInformation("Usuario descartó el asistente de modelos básicos ('Ahora no'). Guardado FirstRunModelsPromptCompleted = true.");
    }

    [RelayCommand]
    public void CloseFirstRunModalAfterError()
    {
        IsFirstRunModelsModalOpen = false;
        FirstRunModelsPromptCompleted = true;
        SaveCurrentUserSettings();
    }

    [RelayCommand]
    private async Task DownloadInitialModelAsync()
    {
        await StartFirstRunDownloadsAsync();
    }

    [RelayCommand]
    private void DismissOnboarding()
    {
        DismissFirstRunModal();
    }

    [RelayCommand]
    public async Task RefreshAudioDevicesAsync()
    {
        await LoadAudioDevicesAsync();
    }

    public async Task LoadAudioDevicesAsync()
    {
        try
        {
            var saved = _userSettingsService.LoadSettings();

            // Preservar selección activa si sigue presente o cargar de ajustes
            var currentMicId = SelectedMicrophone?.Id ?? saved.SelectedMicrophoneId;
            var currentMicName = SelectedMicrophone?.Name ?? saved.SelectedMicrophoneName;

            var mics = await _audioDeviceService.GetCaptureDevicesAsync();
            AvailableMicrophones.Clear();
            foreach (var mic in mics)
            {
                AvailableMicrophones.Add(mic);
            }

            var currentDevId = SelectedSystemDevice?.Id ?? saved.SelectedSystemDeviceId;
            var currentDevName = SelectedSystemDevice?.Name ?? saved.SelectedSystemDeviceName;

            var renderers = await _audioDeviceService.GetRenderDevicesAsync();
            AvailableSystemDevices.Clear();
            foreach (var dev in renderers)
            {
                AvailableSystemDevices.Add(dev);
            }

            _isLoadingSettings = true;
            try
            {
                SelectedMicrophone = AvailableMicrophones.FirstOrDefault(m => m.Id == currentMicId)
                                    ?? AvailableMicrophones.FirstOrDefault(m => m.Name == currentMicName)
                                    ?? AvailableMicrophones.FirstOrDefault(m => m.IsDefault)
                                    ?? AvailableMicrophones.FirstOrDefault();

                SelectedSystemDevice = AvailableSystemDevices.FirstOrDefault(r => r.Id == currentDevId)
                                       ?? AvailableSystemDevices.FirstOrDefault(r => r.Name == currentDevName)
                                       ?? AvailableSystemDevices.FirstOrDefault(r => r.IsDefault)
                                       ?? AvailableSystemDevices.FirstOrDefault();

                _audioCaptureService.SelectedMicrophone = SelectedMicrophone;
                _audioCaptureService.SelectedSystemDevice = SelectedSystemDevice;
                _audioCaptureService.CaptureMicrophone = CaptureMicrophone;
                _audioCaptureService.CaptureSystemAudio = CaptureSystemAudio;
            }
            finally
            {
                _isLoadingSettings = false;
            }

            SaveCurrentUserSettings();

            OnPropertyChanged(nameof(MicrophoneSummary));
            OnPropertyChanged(nameof(SystemAudioSummary));
            OnPropertyChanged(nameof(AudioSourcesToolTip));
            OnPropertyChanged(nameof(LiveModelSummary));
            OnPropertyChanged(nameof(FinalModelSummary));
            OnPropertyChanged(nameof(LanguageSummary));
            OnPropertyChanged(nameof(AudioSourcesSummary));
            OnPropertyChanged(nameof(ModelsSummary));
            OnPropertyChanged(nameof(LanguageDisplayShort));
            OnPropertyChanged(nameof(ParticipantsSummaryText));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al refrescar dispositivos de audio en ViewModel.");
        }
    }

    partial void OnCaptureMicrophoneChanged(bool value)
    {
        _audioCaptureService.CaptureMicrophone = value;
        OnPropertyChanged(nameof(MicrophoneSummary));
        OnPropertyChanged(nameof(AudioSourcesSummary));
        OnPropertyChanged(nameof(AudioSourcesToolTip));
        OnPropertyChanged(nameof(CanMuteMicrophoneDuringRecording));
        SaveCurrentUserSettings();
        SyncPreparationAudioMonitoring(restart: true);
    }

    partial void OnCaptureSystemAudioChanged(bool value)
    {
        _audioCaptureService.CaptureSystemAudio = value;
        OnPropertyChanged(nameof(SystemAudioSummary));
        OnPropertyChanged(nameof(AudioSourcesSummary));
        OnPropertyChanged(nameof(AudioSourcesToolTip));
        OnPropertyChanged(nameof(CanMuteSystemAudioDuringRecording));
        SaveCurrentUserSettings();
        SyncPreparationAudioMonitoring(restart: true);
    }

    partial void OnSelectedMicrophoneChanged(AudioDevice? value)
    {
        _audioCaptureService.SelectedMicrophone = value;
        OnPropertyChanged(nameof(MicrophoneSummary));
        OnPropertyChanged(nameof(AudioSourcesSummary));
        OnPropertyChanged(nameof(AudioSourcesToolTip));
        SaveCurrentUserSettings();
        SyncPreparationAudioMonitoring(restart: true);
    }

    partial void OnSelectedSystemDeviceChanged(AudioDevice? value)
    {
        _audioCaptureService.SelectedSystemDevice = value;
        OnPropertyChanged(nameof(SystemAudioSummary));
        OnPropertyChanged(nameof(AudioSourcesSummary));
        OnPropertyChanged(nameof(AudioSourcesToolTip));
        SaveCurrentUserSettings();
        SyncPreparationAudioMonitoring(restart: true);
    }

    private DispatcherTimer? _speakingWhileMutedTimer;

    private void OnSpeakingWhileMutedDetected(object? sender, EventArgs e)
    {
        if (!IsRecording || !IsMicrophoneMuted) return;

        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!IsRecording || !IsMicrophoneMuted) return;

            IsSpeakingWhileMutedAlertVisible = true;

            if (_speakingWhileMutedTimer == null)
            {
                _speakingWhileMutedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
                _speakingWhileMutedTimer.Tick += (_, _) =>
                {
                    IsSpeakingWhileMutedAlertVisible = false;
                    _speakingWhileMutedTimer.Stop();
                };
            }
            _speakingWhileMutedTimer.Stop();
            _speakingWhileMutedTimer.Start();
        });
    }

    partial void OnIsMicrophoneMutedChanged(bool value)
    {
        _audioCaptureService.IsMicrophoneMuted = value;
        if (value)
        {
            MicLevel = 0f;
        }
        else
        {
            IsSpeakingWhileMutedAlertVisible = false;
            _speakingWhileMutedTimer?.Stop();
        }
        OnPropertyChanged(nameof(MuteButtonText));
        OnPropertyChanged(nameof(MuteButtonToolTip));
        OnPropertyChanged(nameof(MicrophoneLiveLabelText));
    }

    [RelayCommand]
    private void ToggleMuteMicrophone()
    {
        if (!CaptureMicrophone) return;
        IsMicrophoneMuted = !IsMicrophoneMuted;
        if (IsMicrophoneMuted)
        {
            MicLevel = 0f;
            StatusMessage = "Micrófono silenciado: no se grabará tu voz hasta que lo reactives.";
        }
        else
        {
            IsSpeakingWhileMutedAlertVisible = false;
            _speakingWhileMutedTimer?.Stop();
            StatusMessage = "Micrófono reactivado: grabando audio del micrófono.";
        }
    }

    partial void OnIsSystemAudioMutedChanged(bool value)
    {
        _audioCaptureService.IsSystemAudioMuted = value;
        if (value)
        {
            SystemLevel = 0f;
        }
        OnPropertyChanged(nameof(SystemAudioLiveLabelText));
        OnPropertyChanged(nameof(SystemAudioToolTip));
    }

    [RelayCommand]
    private void ToggleMuteSystemAudio()
    {
        if (!CaptureSystemAudio) return;
        IsSystemAudioMuted = !IsSystemAudioMuted;
        if (IsSystemAudioMuted)
        {
            SystemLevel = 0f;
            StatusMessage = "Audio del sistema silenciado: no se grabará el sonido de los interlocutores remotos.";
        }
        else
        {
            StatusMessage = "Audio del sistema reactivado: grabando audio del sistema.";
        }
    }

    // =========================================================================
    // ESTADO «PREPARAR»: vúmetros siempre activos (§4.2)
    // =========================================================================

    private readonly SemaphoreSlim _monitoringSync = new(1, 1);
    private bool _windowsRefreshedForPreparation;

    /// <summary>
    /// Se está preparando una reunión nueva en su página: es cuando los vúmetros deben moverse.
    /// </summary>
    public bool IsPreparingNewMeeting =>
        IsMeetingPage && IsIdle && !IsStoppingMeeting && _meetingService?.CurrentMeeting == null;

    /// <summary>
    /// Arranca o detiene la escucha de los dispositivos para los vúmetros según el estado.
    /// Con <paramref name="restart"/> la reinicia para aplicar un cambio de dispositivo.
    /// </summary>
    private void SyncPreparationAudioMonitoring(bool restart = false)
    {
        OnPropertyChanged(nameof(IsPreparingNewMeeting));
        SyncPreparationAudioMonitoringAsync(restart).SafeFireAndForget(_logger, "Prepare_SyncAudioMonitoring");
    }

    private async Task SyncPreparationAudioMonitoringAsync(bool restart)
    {
        if (_audioCaptureService == null) return;

        await _monitoringSync.WaitAsync();
        try
        {
            var shouldMonitor = IsPreparingNewMeeting && (CaptureMicrophone || CaptureSystemAudio);

            if (IsMonitoringAudio && (!shouldMonitor || restart))
            {
                await _audioCaptureService.StopMonitoringAsync();
                IsMonitoringAudio = false;
            }

            // Se vuelve a comprobar: el estado puede haber cambiado mientras se detenía
            if (shouldMonitor && IsPreparingNewMeeting && !IsMonitoringAudio)
            {
                await _audioCaptureService.StartMonitoringAsync();
                IsMonitoringAudio = _audioCaptureService.IsMonitoring;

                if (!_windowsRefreshedForPreparation && ScreenCapture != null)
                {
                    _windowsRefreshedForPreparation = true;
                    ScreenCapture.RefreshWindowsAsync().SafeFireAndForget(_logger, "Prepare_RefreshWindows");
                }
            }

            if (!IsPreparingNewMeeting)
            {
                _windowsRefreshedForPreparation = false;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "No se pudieron activar los vúmetros de la preparación.");
        }
        finally
        {
            _monitoringSync.Release();
        }
    }

    [RelayCommand]
    private async Task StartMeetingAsync()
    {
        if (IsStartingMeeting || (CurrentState != MeetingState.Idle && CurrentState != MeetingState.Completed)) return;

        // Comprobación de aviso previo a la grabación
        if (ShowRecordingNotice)
        {
            IsRecordingNoticeModalOpen = true;
            return;
        }

        await ExecuteStartMeetingCoreAsync();
    }

    [RelayCommand]
    private async Task ConfirmRecordingNoticeAndStartAsync()
    {
        IsRecordingNoticeModalOpen = false;
        // Al aceptar el mensaje, se desactiva el check de "mostrar recordatorio ..."
        ShowRecordingNotice = false;
        HasSeenRecordingNotice = true;
        SaveCurrentUserSettings();
        await ExecuteStartMeetingCoreAsync();
    }

    [RelayCommand]
    private void CancelRecordingNotice()
    {
        IsRecordingNoticeModalOpen = false;
    }

    private async Task ExecuteStartMeetingCoreAsync()
    {
        if (IsStartingMeeting || (CurrentState != MeetingState.Idle && CurrentState != MeetingState.Completed)) return;

        var stateBeforeStart = CurrentState;
        IsStartingMeeting = true;
        CurrentState = MeetingState.Preparing;
        StatusMessage = "Inicializando grabación y cargando modelos...";

        try
        {
            // 0. Decidir el modelo en vivo ANTES de tocar nada. Las preguntas al usuario se hacen aquí, en el hilo
            //    de la interfaz: si cancela, la reunión que hubiera en pantalla queda intacta y se vuelve a Idle.
            var resolvedLiveModel = await ResolveLiveModelForStartAsync();
            if (resolvedLiveModel == null)
            {
                CurrentState = stateBeforeStart;
                StatusMessage = "Inicio de la reunión cancelado.";
                return;
            }

            if (IsMonitoringAudio)
            {
                await _audioCaptureService.StopMonitoringAsync();
                IsMonitoringAudio = false;
            }

            // Limpiar estado y colecciones previas de forma inmediata
            _liveSummaryCoordinator.Reset();
            LiveSummaryCards.Clear();
            LiveSummaryText = string.Empty;
            LiveSummaryLastUpdated = null;
            UpdateLiveSummaryRelativeTime();

            Participants.Clear();
            TranscriptSegments.Clear();
            _diarizationService.Reset();
            _audioPlayerService.Stop();
            _audioPlayerService.Close();
            _transcriptAudioSyncService.Clear();
            DurationText = "00:00:00";
            _meetingStartTime = DateTimeOffset.Now;
            IsMicrophoneMuted = false;
            IsSystemAudioMuted = false;
            IsSpeakingWhileMutedAlertVisible = false;

            // Ceder control al Dispatcher de WPF para que dibuje de inmediato el estado "Iniciando..." y el spinner
            await Task.Yield();
            await Task.Delay(30);

            var meetingTitle = MeetingTitle;
            var organizer = Organizer;
            var company = Company;
            var selectedLanguageMode = SelectedLanguage?.Mode ?? LanguageMode.Auto;
            var realParticipantsList = RealParticipants.ToList();
            var liveModelToUse = resolvedLiveModel.Value;
            _activeLiveModel = liveModelToUse;

            DateTimeOffset? screenCaptureStartedAt = null;
            string? screenCaptureMeetingDir = null;

            // Ejecutar la inicialización pesada (carga de modelos C++/ONNX, Wasapi) fuera del hilo de la UI
            await Task.Run(async () =>
            {
                // 3. Inicializar motor de transcripción en segundo plano (pesado en CPU/RAM)
                UpdateStatus($"Inicializando motor de transcripción en vivo ({liveModelToUse})...");
                _transcriptionService.CurrentLanguage = selectedLanguageMode;
                await _transcriptionService.InitializeAsync(liveModelToUse);

                // 4. Iniciar reunión y captura
                UpdateStatus("Iniciando captura y reunión...");
                await _meetingService.StartMeetingAsync(meetingTitle, organizer, company);

                var meetingDir = _repository.GetMeetingDirectoryPath(_meetingService.CurrentMeeting!);
                if (!System.IO.Directory.Exists(meetingDir))
                {
                    System.IO.Directory.CreateDirectory(meetingDir);
                }
                var audioPath = _repository.GetAudioFilePath(_meetingService.CurrentMeeting!);
                if (_meetingService.CurrentMeeting != null)
                {
                    _meetingService.CurrentMeeting.AudioFilePath = audioPath;
                    _meetingService.CurrentMeeting.Language = selectedLanguageMode.ToString();
                    foreach (var realName in realParticipantsList)
                    {
                        if (!_meetingService.CurrentMeeting.ExpectedParticipants.Contains(realName, StringComparer.OrdinalIgnoreCase))
                        {
                            _meetingService.CurrentMeeting.ExpectedParticipants.Add(realName);
                        }
                    }
                }

                await _audioCaptureService.StartCaptureAsync(audioPath);
                // Referencia temporal de las capturas de pantalla: el instante real de inicio del audio
                screenCaptureStartedAt = DateTimeOffset.Now;
                screenCaptureMeetingDir = meetingDir;
                await _livePipeline.StartAsync();

                // 5. Iniciar coordinador de resumen en vivo local vinculado unívocamente al MeetingId actual
                var currentMeetingId = _meetingService.CurrentMeeting?.Id ?? Guid.NewGuid().ToString("N");
                var liveSummaryLanguage = LocalizationManager.Instance.CurrentLanguageCode.Equals("en", StringComparison.OrdinalIgnoreCase) ? "English" : "Spanish";
                _liveSummaryCoordinator.Start(currentMeetingId, liveSummaryLanguage);
            });

            LiveSummaryText = string.Empty;
            LiveSummaryCards.Clear();
            LiveSummaryLastUpdated = null;
            IsLiveSummaryModelDownloaded = _liveSummaryModelManager.IsModelDownloaded();
            UpdateLiveSummaryRelativeTime();

            _durationTimer.Start();

            // Capturas de pantalla de ventana (opcional): solo si la grabación de audio arrancó realmente
            if (screenCaptureStartedAt.HasValue && screenCaptureMeetingDir != null)
            {
                await ScreenCapture.OnRecordingStartedAsync(screenCaptureMeetingDir, screenCaptureStartedAt.Value);
            }

            OnPropertyChanged(nameof(HasCurrentMeeting));
            OnPropertyChanged(nameof(CanOpenMeetingFolder));
            OnPropertyChanged(nameof(CanExportMeeting));
            StatusMessage = $"Grabando reunión con modelo en vivo {liveModelToUse}...";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al iniciar la reunión.");
            await RollbackFailedMeetingStartAsync();
            CurrentState = MeetingState.Idle;
            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(() =>
                {
                    NotifyProblem(Loc("Msg_Banner_Meeting_Start_Failed"), ex.Message);
                });
            }
            else
            {
                NotifyProblem(Loc("Msg_Banner_Meeting_Start_Failed"), ex.Message);
            }
        }
        finally
        {
            IsStartingMeeting = false;
        }
    }

    /// <summary>
    /// Deshace lo que llegó a arrancar en un inicio de reunión fallido (resumen, pipeline, captura y estado
    /// de la reunión) para que el siguiente intento no falle con "ya hay una reunión en curso".
    /// </summary>
    private async Task RollbackFailedMeetingStartAsync()
    {
        _durationTimer.Stop();
        try { _liveSummaryCoordinator.Stop(); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Error al detener el resumen en vivo tras un inicio fallido."); }
        try { await _livePipeline.StopAsync(); }
        catch (Exception ex) { _logger?.LogWarning(ex, "Error al detener el pipeline en vivo tras un inicio fallido."); }
        try
        {
            if (_audioCaptureService.IsCapturing)
            {
                await _audioCaptureService.StopCaptureAsync();
            }
        }
        catch (Exception ex) { _logger?.LogWarning(ex, "Error al detener la captura de audio tras un inicio fallido."); }
        try
        {
            if (_meetingService.CurrentState is MeetingState.Preparing or MeetingState.Recording)
            {
                _meetingService.Reset();
            }
        }
        catch (Exception ex) { _logger?.LogWarning(ex, "Error al restablecer el estado de la reunión tras un inicio fallido."); }
    }

    /// <summary>
    /// Decide el modelo ASR en vivo para una reunión nueva. Debe llamarse desde el hilo de la interfaz: si el modelo
    /// elegido no está instalado, pregunta al usuario. Devuelve <c>null</c> si no se puede o no se quiere continuar.
    /// </summary>
    private Task<ModelSize?> ResolveLiveModelForStartAsync()
    {
        // El elegido para esta reunión (por defecto, el de Ajustes); si no está instalado, el más rápido instalado
        var resolution = TranscriptionQualityPolicy.ResolveLiveChoice(EffectiveMeetingLiveModel, GetInstalledModelSizes());
        if (resolution.HasModel)
        {
            if (resolution.IsFallback)
            {
                NotifyWarning(LocFmt("Live_Fallback_Notice", GetModelShortName(resolution.Model!.Value)));
            }

            return Task.FromResult(resolution.Model);
        }

        if (Application.Current != null)
        {
            var openModels = Confirm(
                Loc("Confirm_NoAsr_Title"),
                Loc("Confirm_NoAsr_Message"),
                Loc("Confirm_NoAsr_Open"),
                Loc("Confirm_NoAsr_Later"));

            if (openModels)
            {
                OpenModelManager();
            }
        }

        return Task.FromResult<ModelSize?>(null);
    }

    private void UpdateStatus(string message)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.InvokeAsync(() => StatusMessage = message);
        }
        else
        {
            StatusMessage = message;
        }
    }

    [RelayCommand]
    private async Task StopMeetingAsync()
    {
        if (CurrentState != MeetingState.Recording || IsStoppingMeeting) return;

        IsStoppingMeeting = true;
        try
        {
            // Ceder control al Dispatcher de WPF para que dibuje de inmediato el estado "Deteniendo..." y el spinner
            await Task.Yield();

            IsMicrophoneMuted = false;
            IsSystemAudioMuted = false;
            IsSpeakingWhileMutedAlertVisible = false;
            _speakingWhileMutedTimer?.Stop();

            CommitAllSpeakerNames();

            _durationTimer.Stop();

            // No capturar nada fuera del periodo de grabación
            await ScreenCapture.OnRecordingStoppedAsync();

            StatusMessage = "Deteniendo captura y consolidando grabación...";

            try
            {
                await _liveSummaryCoordinator.FinalizePendingSummaryAsync();
            }
            catch { }

            _liveSummaryCoordinator.Stop();
            await _livePipeline.StopAsync();
            await _audioCaptureService.StopCaptureAsync();

            var meeting = _meetingService.CurrentMeeting;
            if (meeting != null)
            {
                meeting.SummaryText = _liveSummaryCoordinator.CurrentSummary;
                meeting.SummarySegments = _liveSummaryCoordinator.SummaryCards.ToList();

                // Marcar de inmediato post-procesamiento para que no se muestre el reproductor prematuramente
                IsPostProcessing = true;
                PostProcessingProgress = 0.0;
                PostProcessingStatusText = "Iniciando procesamiento final...";
                CanCancelPostProcessing = true;

                // 1. Finalizar reunión y guardar inmediatamente en disco con transcripción provisional y audio
                await _meetingService.StopMeetingAsync();

                var sessionParams = new MeetingSessionParameters
                {
                    LiveModel = _activeLiveModel is { } liveUsed ? GetModelShortName(liveUsed) : null,
                    FinalModel = GetModelShortName(EffectiveMeetingFinalModel),
                    MicrophoneDevice = SelectedMicrophone?.Name,
                    SystemAudioDevice = SelectedSystemDevice?.Name,
                    Language = SelectedLanguage?.DisplayName
                };

                meeting.Language = SelectedLanguage?.Mode.ToString() ?? "Spanish";
                meeting.ProcessingStatus = ProcessingStatus.Pending;
                meeting.ProcessingStatusText = "Pendiente de procesamiento final...";
                await _repository.SaveMeetingAsync(meeting, sessionParams);
                MeetingFolderPath = _repository.GetMeetingDirectoryPath(meeting);

                if (FindHistoryItem(meeting.Id) == null)
                {
                    AddOrReplaceHistoryItem(meeting);
                }

                OnPropertyChanged(nameof(HasCurrentMeeting));
                OnPropertyChanged(nameof(CanOpenMeetingFolder));
                OnPropertyChanged(nameof(CanExportMeeting));

                // 2. Modelo definitivo: la regla única (elegido, recomendado, mejor instalado)
                var finalResolution = await ResolveFinalModelAsync(MeetingFinalModel);
                var finalModelToUse = finalResolution.HasModel
                    ? finalResolution.Model!.Value.ToString()
                    : _transcriptionService.CurrentModel.ToString();
                var fallbackNotice = finalResolution.IsFallback
                    ? " " + LocFmt("Import_Fallback_Notice", GetModelShortName(finalResolution.Model!.Value))
                    : string.Empty;

                // 3. Lanzar procesamiento final como tarea independiente en segundo plano
                var processingMode = EnableDiarizationOnTranscription
                    ? ProcessingMode.TranscriptionAndDiarization
                    : ProcessingMode.TranscriptionOnly;

                StatusMessage = $"Reunión guardada en: {MeetingFolderPath}. Procesamiento final iniciado ({processingMode}) en segundo plano...{fallbackNotice}";
                var bgTask = _meetingProcessingService.EnqueueOrProcessAsync(meeting.Id, finalModelToUse, processingMode);
                CurrentProcessingTask = bgTask;
            }
        }
        finally
        {
            IsStoppingMeeting = false;
        }
    }

    [RelayCommand]
    private async Task CancelPostProcessingAsync()
    {
        if (_meetingProcessingService.IsProcessing && !string.IsNullOrEmpty(_meetingProcessingService.CurrentMeetingId))
        {
            await _meetingProcessingService.CancelProcessingAsync(_meetingProcessingService.CurrentMeetingId);
            StatusMessage = "Cancelando procesamiento en curso...";
        }
    }

    #region Modal de Reprocesamiento Dedicado

    [ObservableProperty]
    private bool _isReprocessModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsReprocessBothSelected))]
    [NotifyPropertyChangedFor(nameof(IsReprocessTranscriptionOnlySelected))]
    [NotifyPropertyChangedFor(nameof(IsReprocessDiarizationOnlySelected))]
    [NotifyPropertyChangedFor(nameof(IsTranscriptionModelSelectionEnabled))]
    private ProcessingMode _selectedReprocessMode = ProcessingMode.TranscriptionAndDiarization;

    public bool IsReprocessBothSelected
    {
        get => SelectedReprocessMode == ProcessingMode.TranscriptionAndDiarization;
        set { if (value) SelectedReprocessMode = ProcessingMode.TranscriptionAndDiarization; }
    }

    public bool IsReprocessTranscriptionOnlySelected
    {
        get => SelectedReprocessMode == ProcessingMode.TranscriptionOnly;
        set { if (value) SelectedReprocessMode = ProcessingMode.TranscriptionOnly; }
    }

    public bool IsReprocessDiarizationOnlySelected
    {
        get => SelectedReprocessMode == ProcessingMode.DiarizationOnly;
        set { if (value) SelectedReprocessMode = ProcessingMode.DiarizationOnly; }
    }

    public bool IsTranscriptionModelSelectionEnabled =>
        SelectedReprocessMode != ProcessingMode.DiarizationOnly;

    public bool CanReprocessDiarizationOnly
    {
        get
        {
            var m = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
            return m != null && m.Transcript != null && m.Transcript.Count > 0;
        }
    }

    /// <summary>Modelo de este reproceso: preseleccionado con el del ajuste, se puede cambiar solo para esta vez.</summary>
    [ObservableProperty]
    private ModelSize _reprocessModel = ModelSize.Qwen3_17B;

    partial void OnReprocessModelChanged(ModelSize value) => ReprocessModelPicker.Sync(value);

    private TimeSpan? _reprocessAudioDuration;

    [RelayCommand]
    private void OpenReprocessModal()
    {
        var m = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        if (m == null || !m.AudioFileExists())
        {
            NotifyWarning(Loc("Msg_Meeting_Reprocess_NoAudio"));
            return;
        }

        OnPropertyChanged(nameof(CanReprocessDiarizationOnly));

        // Si no tiene transcripción previa, forzar modo que incluya transcripción
        if (!CanReprocessDiarizationOnly && SelectedReprocessMode == ProcessingMode.DiarizationOnly)
        {
            SelectedReprocessMode = ProcessingMode.TranscriptionAndDiarization;
        }

        // Preseleccionado el modelo del ajuste; se puede cambiar solo para esta vez
        ReprocessModel = EffectiveFinalModel;
        _reprocessAudioDuration = m.Duration > TimeSpan.Zero ? m.Duration : null;
        ReprocessModelPicker.SetOptions(
            BuildFinalModelOptions(SafeInstalledModelSizes(), ReprocessModel, _reprocessAudioDuration), ReprocessModel);
        EnsureRecommendedQualityAsync().SafeFireAndForget(_logger, "Reprocess_InitQuality");

        IsReprocessModalOpen = true;
    }

    [RelayCommand]
    private void CloseReprocessModal()
    {
        IsReprocessModalOpen = false;
    }

    [RelayCommand]
    private async Task ConfirmReprocessAsync()
    {
        var meeting = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        if (meeting == null) return;

        if (string.IsNullOrEmpty(meeting.AudioFilePath) || !System.IO.File.Exists(meeting.AudioFilePath))
        {
            NotifyWarning(Loc("Msg_Meeting_Reprocess_NoAudio"));
            return;
        }

        string? targetModel = null;
        var reprocessNotice = string.Empty;
        if (SelectedReprocessMode != ProcessingMode.DiarizationOnly)
        {
            var resolution = await ResolveFinalModelAsync(ReprocessModel);
            if (!resolution.HasModel)
            {
                NotifyModelMissing(Loc("Import_NoModel"));
                return;
            }

            targetModel = resolution.Model!.Value.ToString();
            if (resolution.IsFallback)
            {
                reprocessNotice = " " + LocFmt("Import_Fallback_Notice", GetModelShortName(resolution.Model.Value));
            }
        }

        IsReprocessModalOpen = false;
        _audioPlayerService.Stop();
        _audioPlayerService.Close();
        _transcriptAudioSyncService.Clear();

        if (_meetingService.CurrentMeeting?.Id == meeting.Id)
        {
            IsPostProcessing = true;
            PostProcessingProgress = 0.0;
            PostProcessingStatusText = SelectedReprocessMode switch
            {
                ProcessingMode.DiarizationOnly => "Reprocesando solo diarización...",
                ProcessingMode.TranscriptionOnly => $"Reprocesando solo transcripción ({targetModel})...",
                _ => $"Reprocesando transcripción ({targetModel}) y diarización..."
            };
            CanCancelPostProcessing = true;
        }

        StatusMessage = $"Reprocesando reunión '{meeting.Title}' ({SelectedReprocessMode})...{reprocessNotice}";
        var task = _meetingProcessingService.EnqueueOrProcessAsync(meeting.Id, targetModel, SelectedReprocessMode);
        CurrentProcessingTask = task;
    }

    #endregion

    [RelayCommand]
    private Task ReprocessHistoricalMeetingAsync(string? modelName)
    {
        var meeting = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        if (meeting == null) return Task.CompletedTask;

        if (string.IsNullOrEmpty(meeting.AudioFilePath) || !System.IO.File.Exists(meeting.AudioFilePath))
        {
            NotifyWarning(Loc("Msg_Meeting_Reprocess_NoAudio"));
            return Task.CompletedTask;
        }

        var targetModel = !string.IsNullOrWhiteSpace(modelName)
            ? modelName
            : (SelectedFinalModel?.ModelSize?.ToString() ?? "Qwen3_06B");

        if (Enum.TryParse<ModelSize>(targetModel, true, out var tSize) && !_modelManager.IsModelDownloaded(tSize))
        {
            var modelInfo = _modelManager.GetAvailableModels().FirstOrDefault(model => model.Size == tSize);
            NotifyModelMissing(LocFmt("Models_NotInstalled_Message", modelInfo?.Name ?? targetModel));
            return Task.CompletedTask;
        }

        _audioPlayerService.Stop();
        _audioPlayerService.Close();
        _transcriptAudioSyncService.Clear();

        if (_meetingService.CurrentMeeting?.Id == meeting.Id)
        {
            IsPostProcessing = true;
            PostProcessingProgress = 0.0;
            PostProcessingStatusText = $"Reprocesando con modelo {targetModel}...";
            CanCancelPostProcessing = true;
        }

        StatusMessage = $"Reprocesando reunión '{meeting.Title}' con modelo {targetModel}...";
        var task = _meetingProcessingService.EnqueueOrProcessAsync(meeting.Id, targetModel, ProcessingMode.TranscriptionAndDiarization);
        CurrentProcessingTask = task;
        return Task.CompletedTask;
    }

    [RelayCommand]
    private async Task RetryHistoricalMeetingProcessingAsync()
    {
        var meeting = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        if (meeting == null) return;
        await ReprocessHistoricalMeetingAsync(meeting.ProcessingModel);
    }

    private Task? _completionHandlingTask;

    public async Task WaitForCurrentProcessingAsync()
    {
        if (CurrentProcessingTask != null)
        {
            await CurrentProcessingTask;
        }

        if (_completionHandlingTask != null)
        {
            await _completionHandlingTask;
        }
    }

    private void UpdatePostProcessingEta(double progress)
    {
        var now = DateTime.UtcNow;
        // Nueva ejecución (el progreso retrocede o no había base): empezar a medir desde aquí
        if (_postProcessingEtaStartUtc == default || progress < _postProcessingEtaStartProgress)
        {
            _postProcessingEtaStartUtc = now;
            _postProcessingEtaStartProgress = progress;
            PostProcessingEtaText = string.Empty;
            return;
        }

        var done = progress - _postProcessingEtaStartProgress;
        var elapsed = (now - _postProcessingEtaStartUtc).TotalSeconds;
        if (progress >= 1.0 || done < 0.02 || elapsed < 8)
        {
            PostProcessingEtaText = progress >= 1.0 ? string.Empty : PostProcessingEtaText;
            return;
        }

        var remaining = TimeSpan.FromSeconds(elapsed * (1.0 - progress) / done);
        var loc = DictaMeeting.App.Services.LocalizationManager.Instance;
        var amount = remaining.TotalMinutes >= 1
            ? string.Format(loc["Processing_Eta_Minutes"], Math.Max(1, (int)Math.Round(remaining.TotalMinutes)))
            : string.Format(loc["Processing_Eta_Seconds"], Math.Max(5, (int)(Math.Round(remaining.TotalSeconds / 5) * 5)));
        PostProcessingEtaText = string.Format(loc["Processing_Eta"], amount);
    }

    private void OnProcessingProgressChanged(object? sender, MeetingProcessingProgressEventArgs e)
    {
        void Update()
        {
            if (_meetingService.CurrentMeeting?.Id == e.MeetingId)
            {
                IsPostProcessing = _meetingProcessingService.IsProcessing;
                CanCancelPostProcessing = _meetingProcessingService.IsProcessing && e.Progress < 1.0;
                UpdatePostProcessingEta(e.Progress);
                PostProcessingProgress = e.Progress;
                PostProcessingStatusText = e.StatusText;
            }

            var historyItem = FindHistoryItem(e.MeetingId);
            if (historyItem != null)
            {
                historyItem.Meeting.ProcessingProgress = e.Progress;
                historyItem.Meeting.ProcessingStatusText = e.StatusText;
                historyItem.RefreshStatus();
            }
        }

        if (Application.Current?.Dispatcher?.CheckAccess() == false)
        {
            Application.Current.Dispatcher.InvokeAsync(Update);
        }
        else
        {
            Update();
        }
    }

    private void OnMeetingProcessingCompleted(object? sender, MeetingProcessingCompletedEventArgs e)
    {
        async Task HandleCompletedAsync()
        {
            var isCurrentMeeting = _meetingService.CurrentMeeting?.Id == e.MeetingId;

            if (e.Status == ProcessingStatus.Completed)
            {
                Notify("Procesamiento finalizado con éxito.");

                if (isCurrentMeeting)
                {
                    PostProcessingProgress = 1.0;
                    PostProcessingStatusText = "Procesamiento completado con éxito.";
                    CanCancelPostProcessing = false;

                    var updated = await _repository.GetMeetingAsync(e.MeetingId);
                    if (updated != null)
                    {
                        if (_meetingService.CurrentMeeting != null && !ReferenceEquals(_meetingService.CurrentMeeting, updated))
                        {
                            // Copiar TODO lo que produjo el procesamiento (también centroides y estados): si no, el
                            // siguiente guardado de la reunión abierta (p. ej. al renombrar una voz) restauraría datos antiguos
                            _meetingService.CurrentMeeting.ApplyProcessingResultsFrom(updated);
                            _meetingService.CurrentMeeting.ProcessingProgress = 1.0;
                        }

                        var activeSpeakerIds = new HashSet<string>(updated.Transcript.Select(s => s.SpeakerId), StringComparer.OrdinalIgnoreCase);
                        var toRemove = Participants.Where(p => !activeSpeakerIds.Contains(p.Id)).ToList();
                        foreach (var r in toRemove)
                        {
                            Participants.Remove(r);
                        }

                        foreach (var part in updated.Participants)
                        {
                            EnsureSpeakerExists(part.Id, part.DisplayName);
                        }

                        foreach (var spVm in Participants)
                        {
                            var spSegments = updated.Transcript.Where(s => string.Equals(s.SpeakerId, spVm.Id, StringComparison.OrdinalIgnoreCase)).ToList();
                            spVm.UtteranceCount = spSegments.Count;
                            spVm.TotalSpeakingDuration = TimeSpan.FromSeconds(spSegments.Sum(s => s.Duration.TotalSeconds));
                            spVm.RefreshAvailableOptions();
                        }

                        TranscriptSegments.Clear();
                        foreach (var seg in updated.Transcript)
                        {
                            var spVm = Participants.FirstOrDefault(p => p.Id == seg.SpeakerId);
                            TranscriptSegments.Add(new TranscriptSegmentViewModel
                            {
                                Id = seg.Id,
                                FormattedTime = seg.FormattedStartTime,
                                StartTime = seg.StartTime,
                                EndTime = seg.EndTime > seg.StartTime ? seg.EndTime : seg.StartTime + TimeSpan.FromSeconds(3),
                                SpeakerId = seg.SpeakerId,
                                SpeakerDisplayName = !string.IsNullOrWhiteSpace(spVm?.DisplayName) ? spVm.DisplayName : seg.SpeakerDisplayName,
                                Text = seg.Text,
                                ColorHex = spVm?.ColorHex ?? "#6366F1"
                            });
                        }
                        TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);
                        if (isCurrentMeeting && updated.AudioFileExists())
                        {
                            _audioPlayerService.Load(updated.AudioFilePath, updated.Duration);
                            _transcriptAudioSyncService.SetSegments(TranscriptSegments);
                        }
                        RefreshWorkspaceState();
                    }
                }
            }
            else if (e.Status == ProcessingStatus.Cancelled)
            {
                StatusMessage = "Procesamiento final cancelado.";
                if (isCurrentMeeting)
                {
                    PostProcessingStatusText = "Procesamiento cancelado.";
                    CanCancelPostProcessing = false;
                }
            }
            else if (e.Status == ProcessingStatus.Error)
            {
                NotifyProblem(Loc("Msg_Banner_Processing_Failed"), e.ErrorMessage);
                if (isCurrentMeeting)
                {
                    PostProcessingStatusText = $"Error: {e.ErrorMessage}";
                    CanCancelPostProcessing = false;
                }
            }

            // Actualizar elemento en el historial
            var updatedMeeting = await _repository.GetMeetingAsync(e.MeetingId);
            if (updatedMeeting != null)
            {
                // Tras un error o una cancelación, la reunión abierta también debe reflejar el estado guardado,
                // para que un guardado posterior desde la interfaz no lo devuelva a "Pendiente"
                var openMeeting = _meetingService.CurrentMeeting;
                if (e.Status != ProcessingStatus.Completed && openMeeting != null &&
                    openMeeting.Id == e.MeetingId && !ReferenceEquals(openMeeting, updatedMeeting))
                {
                    openMeeting.ProcessingStatus = updatedMeeting.ProcessingStatus;
                    openMeeting.ProcessingStatusText = updatedMeeting.ProcessingStatusText;
                    openMeeting.ProcessingError = updatedMeeting.ProcessingError;
                    openMeeting.TranscriptionStatus = updatedMeeting.TranscriptionStatus;
                    openMeeting.TranscriptionError = updatedMeeting.TranscriptionError;
                    openMeeting.DiarizationStatus = updatedMeeting.DiarizationStatus;
                    openMeeting.DiarizationError = updatedMeeting.DiarizationError;
                }

                var newItem = AddOrReplaceHistoryItem(updatedMeeting);
                SelectedHistoricalMeeting ??= newItem;
            }

            OnPropertyChanged(nameof(TranscriptHeaderTitle));
            OnPropertyChanged(nameof(SummaryHeaderTitle));
            OnPropertyChanged(nameof(TranscriptHeaderSubtitle));
            OnPropertyChanged(nameof(CanExportMeeting));

            // Ocultar banner de progreso de forma diferida para permitir confirmación visual
            if (isCurrentMeeting)
            {
                var delayMs = Application.Current != null
                    ? (e.Status == ProcessingStatus.Completed ? 2000 : (e.Status == ProcessingStatus.Cancelled ? 1200 : 3500))
                    : 0;
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs);
                }
                if (!_meetingProcessingService.IsProcessing || _meetingProcessingService.CurrentMeetingId != e.MeetingId)
                {
                    IsPostProcessing = false;
                }

                // Cargar el reproductor y actualizar sincronización y estado si la reunión actual tiene audio grabado
                var currentMeeting = _meetingService.CurrentMeeting;
                if (currentMeeting != null && currentMeeting.AudioFileExists())
                {
                    if (_audioPlayerService.Duration == TimeSpan.Zero)
                    {
                        _audioPlayerService.Load(currentMeeting.AudioFilePath, currentMeeting.Duration);
                    }
                    _transcriptAudioSyncService.SetSegments(TranscriptSegments);
                }

                RefreshWorkspaceState();
            }
            else if (!_meetingProcessingService.IsProcessing)
            {
                IsPostProcessing = false;
                RefreshWorkspaceState();
            }
        }

        if (Application.Current?.Dispatcher?.CheckAccess() == false)
        {
            var op = Application.Current.Dispatcher.InvokeAsync(HandleCompletedAsync);
            _completionHandlingTask = op.Task.Unwrap();
        }
        else
        {
            _completionHandlingTask = HandleCompletedAsync();
        }
    }

    [RelayCommand]
    private void OpenMeetingFolder()
    {
        var meeting = _actaTargetMeeting ?? _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        if (meeting != null)
        {
            var dir = _repository.GetMeetingDirectoryPath(meeting);
            if (System.IO.Directory.Exists(dir))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
                return;
            }
        }

        // Si la reunión aún no ha comenzado o su carpeta en disco no existe todavía, abrir la carpeta base de reuniones
        var baseDir = (_repository as DictaMeeting.Infrastructure.Persistence.LocalFileMeetingRepository)?.BaseDirectory
            ?? DictaMeeting.Infrastructure.Persistence.LocalFileMeetingRepository.ResolveDefaultMeetingsDirectory();

        if (System.IO.Directory.Exists(baseDir))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = baseDir,
                UseShellExecute = true
            });
        }
        else
        {
            if (meeting != null)
            {
                var dir = _repository.GetMeetingDirectoryPath(meeting);
                NotifyWarning(LocFmt("Msg_Meeting_Folder_NotExists", dir));
            }
            else
            {
                NotifyWarning(LocFmt("Common_Folder_NotFound_Msg", baseDir));
            }
        }
    }

    [RelayCommand]
    private void ExportMarkdown()
    {
        CommitAllSpeakerNames();
        var meeting = _meetingService.CurrentMeeting;
        if (meeting == null) return;

        var baseName = _repository.GetMeetingFileBaseName(meeting);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_transcript.md",
            Filter = "Documento Markdown (*.md)|*.md|Todos los archivos (*.*)|*.*",
            Title = "Exportar Transcripción en Markdown"
        };

        if (dialog.ShowDialog() == true)
        {
            System.IO.File.WriteAllText(dialog.FileName, _documentExporter.ExportToMarkdown(meeting));
            Notify($"Documento Markdown exportado a: {dialog.FileName}");
        }
    }

    [RelayCommand]
    private void ExportPlainText()
    {
        CommitAllSpeakerNames();
        var meeting = _meetingService.CurrentMeeting;
        if (meeting == null) return;

        var baseName = _repository.GetMeetingFileBaseName(meeting);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_transcript.txt",
            Filter = "Texto Plano (*.txt)|*.txt|Todos los archivos (*.*)|*.*",
            Title = "Exportar Transcripción en Texto Plano"
        };

        if (dialog.ShowDialog() == true)
        {
            System.IO.File.WriteAllText(dialog.FileName, _documentExporter.ExportToPlainText(meeting));
            Notify($"Transcripción en texto plano exportada a: {dialog.FileName}");
        }
    }

    [RelayCommand]
    private void ExportJson()
    {
        CommitAllSpeakerNames();
        var meeting = _meetingService.CurrentMeeting;
        if (meeting == null) return;

        var baseName = _repository.GetMeetingFileBaseName(meeting);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_meeting.json",
            Filter = "JSON Estructurado (*.json)|*.json|Todos los archivos (*.*)|*.*",
            Title = "Exportar Sesión en JSON"
        };

        if (dialog.ShowDialog() == true)
        {
            System.IO.File.WriteAllText(dialog.FileName, _documentExporter.ExportToJson(meeting));
            Notify($"JSON de reunión exportado a: {dialog.FileName}");
        }
    }

    public void CheckConfiguredApiKey()
    {
        var loc = DictaMeeting.App.Services.LocalizationManager.Instance;
        var openRouterKey = _secureStorage.GetSecret(OpenRouterActaService.OpenRouterApiKeyStorageKey);
        HasConfiguredApiKey = !string.IsNullOrWhiteSpace(openRouterKey);
        ApiKeyStatusText = HasConfiguredApiKey
            ? loc["AiConfig_KeySaved_DPAPI"]
            : loc["AiConfig_KeyNotConfigured_OpenRouter"];

        var customKey = _secureStorage.GetSecret(OpenAiCompatibleActaService.CustomServerApiKeyStorageKey);
        HasConfiguredCustomServerApiKey = !string.IsNullOrWhiteSpace(customKey);
        CustomServerApiKeyStatusText = HasConfiguredCustomServerApiKey
            ? loc["AiConfig_KeySaved_DPAPI"]
            : loc["AiConfig_KeyNotConfigured_Custom"];
    }

    [RelayCommand]
    private void OpenActaDialog()
    {
        SelectedActaLanguage = LocalizationManager.Instance.CurrentLanguageCode.Equals("en", StringComparison.OrdinalIgnoreCase)
            ? LanguageMode.English
            : LanguageMode.Spanish;
        _actaTargetMeeting = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        CheckConfiguredApiKey();
        UpdateAvailableActaVersions(_actaTargetMeeting);
        ActaErrorMessage = string.Empty;
        ActaHistoryErrorMessage = string.Empty;
        ActaNeedsAiSetup = false;
        IsActaModalOpen = true;
    }

    [RelayCommand]
    private void OpenHistoricalActaDialog()
    {
        if (SelectedHistoricalMeeting == null) return;
        SelectedActaLanguage = LocalizationManager.Instance.CurrentLanguageCode.Equals("en", StringComparison.OrdinalIgnoreCase)
            ? LanguageMode.English
            : LanguageMode.Spanish;
        _actaTargetMeeting = SelectedHistoricalMeeting.Meeting;
        CheckConfiguredApiKey();
        UpdateAvailableActaVersions(_actaTargetMeeting);
        ActaErrorMessage = string.Empty;
        ActaHistoryErrorMessage = string.Empty;
        ActaNeedsAiSetup = false;
        IsActaModalOpen = true;
    }

    [RelayCommand]
    private void CloseActaDialog()
    {
        IsActaModalOpen = false;
    }

    partial void OnSelectedActaVersionChanged(ActaVersionItemViewModel? oldValue, ActaVersionItemViewModel? newValue)
    {
        if (_isInternalActaVersionSwitch) return;

        if (oldValue != null && newValue != null && oldValue.Id != newValue.Id && HasUnsavedActaChanges)
        {
            var res = ConfirmHandler(new ConfirmRequest(
                Loc("Acta_Unsaved_Prompt_Title"),
                Loc("Acta_Unsaved_Prompt_Message"),
                Loc("Common_Save"),
                Loc("Common_Cancel"),
                Destructive: false,
                AlternativeText: Loc("Confirm_Discard")));
            if (res == ConfirmResult.Confirm)
            {
                oldValue.Version.MarkdownContent = EditableActaMarkdown;
                oldValue.Version.LastModifiedAt = DateTimeOffset.Now;
                oldValue.NotifyChanged();

                var targetMeeting = _actaTargetMeeting ?? _meetingService.CurrentMeeting;
                if (targetMeeting != null)
                {
                    _repository.SaveMeetingAsync(targetMeeting).SafeFireAndForget(_logger, "ActaUnsavedPrompt_SaveMeeting");
                }
            }
            else if (res == ConfirmResult.Cancel)
            {
                Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                {
                    _isInternalActaVersionSwitch = true;
                    SelectedActaVersion = oldValue;
                    _isInternalActaVersionSwitch = false;
                }));
                return;
            }

            HasUnsavedActaChanges = false;
        }

        if (newValue != null)
        {
            GeneratedActaMarkdown = newValue.MarkdownContent;
            EditableActaMarkdown = newValue.MarkdownContent;
            HasUnsavedActaChanges = false;
            CanRestoreOriginalAiActa = !string.IsNullOrWhiteSpace(newValue.OriginalAiMarkdownContent) &&
                                       newValue.OriginalAiMarkdownContent != newValue.MarkdownContent;

            var meeting = _actaTargetMeeting ?? _meetingService.CurrentMeeting;
            if (meeting != null)
            {
                meeting.SelectedActaVersionId = newValue.Id;
                meeting.ActaMarkdown = newValue.MarkdownContent;
            }
        }
    }

    partial void OnEditableActaMarkdownChanged(string value)
    {
        if (_isInternalActaVersionSwitch) return;

        if (SelectedActaVersion != null)
        {
            var original = SelectedActaVersion.MarkdownContent ?? string.Empty;
            HasUnsavedActaChanges = !string.Equals(value, original, StringComparison.Ordinal);
        }
    }

    public void UpdateAvailableActaVersions(Meeting? meeting, string? selectVersionId = null)
    {
        AvailableActaVersions.Clear();
        ActaHistoryErrorMessage = string.Empty;
        if (meeting == null)
        {
            _isInternalActaVersionSwitch = true;
            SelectedActaVersion = null;
            GeneratedActaMarkdown = string.Empty;
            EditableActaMarkdown = string.Empty;
            HasUnsavedActaChanges = false;
            HasGeneratedActa = false;
            _isInternalActaVersionSwitch = false;
            return;
        }

        try
        {
            if (meeting.ActaVersions == null || meeting.ActaVersions.Count == 0)
            {
                if (!string.IsNullOrWhiteSpace(meeting.ActaMarkdown))
                {
                    var legacy = new MeetingActaVersion
                    {
                        Id = Guid.NewGuid().ToString("N"),
                        MeetingId = meeting.Id,
                        FileName = $"acta_legacy_{meeting.Id[..Math.Min(6, meeting.Id.Length)]}.md",
                        Language = LanguageMode.Auto,
                        DetailLevel = ActaDetailLevel.Normal,
                        CreatedAt = meeting.StartTime?.LocalDateTime ?? meeting.Date,
                        IsLegacyMigrated = true,
                        MarkdownContent = meeting.ActaMarkdown,
                        OriginalAiMarkdownContent = meeting.ActaMarkdown
                    };
                    meeting.ActaVersions ??= new();
                    meeting.ActaVersions.Add(legacy);
                    meeting.SelectedActaVersionId = legacy.Id;
                }
            }

            if (meeting?.ActaVersions != null)
            {
                var sorted = meeting.ActaVersions.OrderByDescending(v => v.CreatedAt).ToList();
                foreach (var v in sorted)
                {
                    AvailableActaVersions.Add(new ActaVersionItemViewModel(v));
                }
            }

            var targetId = selectVersionId ?? meeting?.SelectedActaVersionId;
            var toSelect = AvailableActaVersions.FirstOrDefault(vm => vm.Id == targetId)
                           ?? AvailableActaVersions.FirstOrDefault();

            _isInternalActaVersionSwitch = true;
            try
            {
                SelectedActaVersion = toSelect;
                GeneratedActaMarkdown = toSelect?.MarkdownContent ?? meeting?.ActaMarkdown ?? string.Empty;
                EditableActaMarkdown = GeneratedActaMarkdown;
                HasUnsavedActaChanges = false;
                HasGeneratedActa = !string.IsNullOrWhiteSpace(GeneratedActaMarkdown);
                CanRestoreOriginalAiActa = toSelect != null &&
                                           !string.IsNullOrWhiteSpace(toSelect.OriginalAiMarkdownContent) &&
                                           toSelect.OriginalAiMarkdownContent != toSelect.MarkdownContent;
            }
            finally
            {
                _isInternalActaVersionSwitch = false;
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al actualizar las versiones de acta para la reunión {MeetingId}", meeting.Id);
            ActaHistoryErrorMessage = Loc("Acta_Modal_History_Error");
        }
    }

    [RelayCommand]
    public async Task ToggleActaEditModeAsync()
    {
        if (IsActaEditMode)
        {
            if (HasUnsavedActaChanges)
            {
                await SaveActaChangesAsync();
            }
            IsActaEditMode = false;
        }
        else
        {
            EditableActaMarkdown = GeneratedActaMarkdown;
            IsActaEditMode = true;
        }
    }

    [RelayCommand]
    public async Task SaveActaChangesAsync()
    {
        if (SelectedActaVersion == null) return;

        SelectedActaVersion.Version.MarkdownContent = EditableActaMarkdown;
        SelectedActaVersion.Version.LastModifiedAt = DateTimeOffset.Now;
        SelectedActaVersion.NotifyChanged();

        GeneratedActaMarkdown = EditableActaMarkdown;
        HasUnsavedActaChanges = false;
        CanRestoreOriginalAiActa = !string.IsNullOrWhiteSpace(SelectedActaVersion.OriginalAiMarkdownContent) &&
                                   SelectedActaVersion.OriginalAiMarkdownContent != SelectedActaVersion.MarkdownContent;

        var meeting = _actaTargetMeeting ?? _meetingService.CurrentMeeting;
        if (meeting != null)
        {
            meeting.SelectedActaVersionId = SelectedActaVersion.Id;
            meeting.ActaMarkdown = EditableActaMarkdown;
            await _repository.SaveMeetingAsync(meeting);
        }

        Notify("Cambios guardados en el acta.");
    }

    [RelayCommand]
    public void DiscardActaChanges()
    {
        if (SelectedActaVersion == null) return;
        EditableActaMarkdown = SelectedActaVersion.MarkdownContent ?? string.Empty;
        HasUnsavedActaChanges = false;
    }

    [RelayCommand]
    public async Task RestoreOriginalAiActaAsync()
    {
        if (SelectedActaVersion == null || string.IsNullOrWhiteSpace(SelectedActaVersion.OriginalAiMarkdownContent)) return;

        EditableActaMarkdown = SelectedActaVersion.OriginalAiMarkdownContent;
        await SaveActaChangesAsync();
        Notify("Se ha restaurado el contenido original del acta.");
    }

    #region Delete Acta Version Modal & Operations

    [ObservableProperty]
    private bool _isDeleteActaVersionModalOpen;

    [ObservableProperty]
    private bool _isDeletingActaVersion;

    [ObservableProperty]
    private ActaVersionItemViewModel? _actaVersionToDelete;

    [ObservableProperty]
    private string _deleteActaVersionErrorMessage = string.Empty;

    [RelayCommand]
    public void PromptDeleteActaVersion(ActaVersionItemViewModel? item)
    {
        if (IsDeletingActaVersion) return;
        if (item == null) return;

        ActaVersionToDelete = item;
        DeleteActaVersionErrorMessage = string.Empty;
        IsDeletingActaVersion = false;
        IsDeleteActaVersionModalOpen = true;
    }

    [RelayCommand]
    public void CancelDeleteActaVersion()
    {
        if (IsDeletingActaVersion) return;
        IsDeleteActaVersionModalOpen = false;
        ActaVersionToDelete = null;
        DeleteActaVersionErrorMessage = string.Empty;
    }

    [RelayCommand]
    public async Task ConfirmDeleteActaVersionAsync()
    {
        if (IsDeletingActaVersion || ActaVersionToDelete == null) return;

        var targetVersion = ActaVersionToDelete;
        var versionId = targetVersion.Id;
        var meetingId = targetVersion.MeetingId;

        var meeting = _actaTargetMeeting
                      ?? _meetingService.CurrentMeeting
                      ?? SelectedHistoricalMeeting?.Meeting;

        if (meeting == null || (!string.IsNullOrEmpty(meetingId) && !string.Equals(meeting.Id, meetingId, StringComparison.OrdinalIgnoreCase)))
        {
            if (!string.IsNullOrEmpty(meetingId))
            {
                meeting = await _repository.GetMeetingAsync(meetingId);
            }
        }

        if (meeting == null)
        {
            DeleteActaVersionErrorMessage = Loc("DeleteActaVersion_Error_Failed");
            return;
        }

        IsDeletingActaVersion = true;
        DeleteActaVersionErrorMessage = string.Empty;

        try
        {
            // 1. Borrar versión en repositorio físico
            await _repository.DeleteActaVersionAsync(meeting.Id, versionId);

            // 2. Actualizar el modelo de dominio en memoria
            meeting.RemoveActaVersion(versionId);

            // 3. Determinar qué versión debe quedar seleccionada
            bool wasSelected = SelectedActaVersion?.Id == versionId;
            string? versionIdToSelect = wasSelected
                ? meeting.SelectedActaVersionId
                : SelectedActaVersion?.Id;

            // 4. Actualizar la colección AvailableActaVersions y la vista de la pestaña Acta
            UpdateAvailableActaVersions(meeting, versionIdToSelect);

            // 5. Si la reunión estaba en el Historial, refrescar sus badges y vista previa
            var histItem = FindHistoryItem(meeting.Id);
            histItem?.RefreshStatus();
            if (SelectedHistoricalMeeting?.Id == meeting.Id)
            {
                SelectedHistoricalMeeting.RefreshStatus();
                SelectedHistoryActaMarkdown = meeting.ActaMarkdown ?? string.Empty;
            }

            // 6. Cerrar el modal de confirmación manteniendo el modal de acta abierto
            IsDeleteActaVersionModalOpen = false;
            ActaVersionToDelete = null;
            Notify(Loc("DeleteActaVersion_Success_Status"));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al eliminar la versión de acta {VersionId}", versionId);
            DeleteActaVersionErrorMessage = $"{Loc("DeleteActaVersion_Error_Failed")}: {ex.Message}";
        }
        finally
        {
            IsDeletingActaVersion = false;
        }
    }

    #endregion

    private void PrepareAiConfig()
    {
        CheckConfiguredApiKey();
        ApiKeyInput = string.Empty;
        CustomServerApiKeyInput = string.Empty;
        OpenRouterConnectionTestResult = string.Empty;
        IsOpenRouterTestSuccess = null;
        CustomServerConnectionTestResult = string.Empty;
        IsCustomServerTestSuccess = null;
    }

    [RelayCommand]
    private void OpenAiConfig() => ShowSettingsSection(SettingsSectionAi);

    [RelayCommand]
    private void SaveApiKey()
    {
        if (string.IsNullOrWhiteSpace(ApiKeyInput))
        {
            NotifyWarning(Loc("Msg_OpenRouter_Empty"));
            return;
        }

        _secureStorage.SaveSecret(OpenRouterActaService.OpenRouterApiKeyStorageKey, ApiKeyInput.Trim());
        CheckConfiguredApiKey();
        ApiKeyInput = string.Empty;
        Notify(Loc("Msg_OpenRouter_Saved"));
    }

    [RelayCommand]
    private void DeleteApiKey()
    {
        var confirmed = Confirm(
            Loc("Msg_OpenRouter_Delete_Confirm_Title"),
            Loc("Msg_OpenRouter_Delete_Confirm"),
            Loc("Confirm_DeleteKey"),
            Loc("Common_Cancel"),
            destructive: true);

        if (confirmed)
        {
            _secureStorage.DeleteSecret(OpenRouterActaService.OpenRouterApiKeyStorageKey);
            CheckConfiguredApiKey();
            Notify("Clave de OpenRouter eliminada del almacenamiento seguro.");
        }
    }

    [RelayCommand]
    private async Task TestOpenRouterConnectionAsync()
    {
        IsOpenRouterTestingConnection = true;
        OpenRouterConnectionTestResult = "Probando conexión con OpenRouter...";
        IsOpenRouterTestSuccess = null;

        try
        {
            var key = !string.IsNullOrWhiteSpace(ApiKeyInput)
                ? ApiKeyInput.Trim()
                : _secureStorage.GetSecret(OpenRouterActaService.OpenRouterApiKeyStorageKey)?.Trim();

            if (string.IsNullOrWhiteSpace(key))
            {
                OpenRouterConnectionTestResult = "✕ No se pudo conectar: Debe introducir o guardar una API Key para probar la conexión.";
                IsOpenRouterTestSuccess = false;
                return;
            }

            ConnectionTestResult result;
            if (_aiActaService is CompositeAiActaService composite)
            {
                var provider = composite.Factory.GetProvider(OpenRouterActaService.ProviderIdentifier) as OpenRouterActaService;
                result = provider != null
                    ? await provider.TestConnectionAsync(key)
                    : ConnectionTestResult.Failed("Proveedor de OpenRouter no disponible.");
            }
            else if (_aiActaService is OpenRouterActaService openRouter)
            {
                result = await openRouter.TestConnectionAsync(key);
            }
            else
            {
                result = ConnectionTestResult.Failed("Servicio de OpenRouter no disponible.");
            }

            OpenRouterConnectionTestResult = result.Message;
            IsOpenRouterTestSuccess = result.Success;
        }
        catch (Exception ex)
        {
            OpenRouterConnectionTestResult = $"✕ No se pudo conectar: {ex.Message}";
            IsOpenRouterTestSuccess = false;
        }
        finally
        {
            IsOpenRouterTestingConnection = false;
        }
    }

    [RelayCommand]
    private void SaveCustomServerConfig()
    {
        if (string.IsNullOrWhiteSpace(CustomAiEndpoint))
        {
            NotifyWarning(Loc("Msg_CustomServer_Endpoint_Required"));
            return;
        }

        if (!string.IsNullOrWhiteSpace(CustomServerApiKeyInput))
        {
            _secureStorage.SaveSecret(OpenAiCompatibleActaService.CustomServerApiKeyStorageKey, CustomServerApiKeyInput.Trim());
            CustomServerApiKeyInput = string.Empty;
        }

        SaveCurrentUserSettings();
        CheckConfiguredApiKey();
        Notify(Loc("Msg_CustomServer_Saved"));
    }

    [RelayCommand]
    private void DeleteCustomServerApiKey()
    {
        var confirmed = Confirm(
            Loc("Msg_CustomServer_Delete_Confirm_Title"),
            Loc("Msg_CustomServer_Delete_Confirm"),
            Loc("Confirm_DeleteKey"),
            Loc("Common_Cancel"),
            destructive: true);

        if (confirmed)
        {
            _secureStorage.DeleteSecret(OpenAiCompatibleActaService.CustomServerApiKeyStorageKey);
            CheckConfiguredApiKey();
            Notify("Clave del Servidor personalizado eliminada del almacenamiento seguro.");
        }
    }

    [RelayCommand]
    private async Task TestCustomServerConnectionAsync()
    {
        IsCustomServerTestingConnection = true;
        CustomServerConnectionTestResult = "Probando conexión con el servidor...";
        IsCustomServerTestSuccess = null;

        try
        {
            var ep = CustomAiEndpoint?.Trim();
            // Se prueba el modelo marcado en la lista o, si no hay ninguno marcado, el primero.
            var mdl = (CustomServerModelList.SelectedModel ?? CustomServerModelList.Models.FirstOrDefault())?.Trim();
            var key = !string.IsNullOrWhiteSpace(CustomServerApiKeyInput)
                ? CustomServerApiKeyInput.Trim()
                : _secureStorage.GetSecret(OpenAiCompatibleActaService.CustomServerApiKeyStorageKey)?.Trim();

            if (string.IsNullOrWhiteSpace(ep))
            {
                CustomServerConnectionTestResult = "✕ No se pudo conectar: Debe indicar el Endpoint para probar la conexión.";
                IsCustomServerTestSuccess = false;
                return;
            }

            if (string.IsNullOrWhiteSpace(mdl))
            {
                CustomServerConnectionTestResult = Loc("AiModels_Test_NoModel");
                IsCustomServerTestSuccess = false;
                return;
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                CustomServerConnectionTestResult = "✕ No se pudo conectar: Debe introducir o guardar una API Key para probar la conexión.";
                IsCustomServerTestSuccess = false;
                return;
            }

            ConnectionTestResult result;
            if (_aiActaService is CompositeAiActaService composite)
            {
                var provider = composite.Factory.GetProvider(OpenAiCompatibleActaService.ProviderIdentifier) as OpenAiCompatibleActaService;
                result = provider != null
                    ? await provider.TestConnectionAsync(ep, mdl, key)
                    : ConnectionTestResult.Failed("Proveedor de Servidor personalizado no disponible.");
            }
            else
            {
                var tempService = new OpenAiCompatibleActaService(new HttpClient(), _secureStorage, _userSettingsService, _vocabularyService);
                result = await tempService.TestConnectionAsync(ep, mdl, key);
            }

            CustomServerConnectionTestResult = $"{result.Message} · {mdl}";
            IsCustomServerTestSuccess = result.Success;
        }
        catch (Exception ex)
        {
            CustomServerConnectionTestResult = $"✕ No se pudo conectar: {ex.Message}";
            IsCustomServerTestSuccess = false;
        }
        finally
        {
            IsCustomServerTestingConnection = false;
        }
    }

    [RelayCommand]
    private async Task GenerateActaAsync()
    {
        var meeting = _actaTargetMeeting ?? _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        if (meeting == null)
        {
            ActaErrorMessage = "No hay ninguna reunión activa o seleccionada.";
            return;
        }

        if (meeting.Transcript.Count == 0)
        {
            ActaErrorMessage = "La reunión no tiene transcripción disponible para redactar el acta.";
            return;
        }

        var isCustomServer = IsActaCustomServerSelected;
        var modelName = SelectedActaModel?.Trim();
        ActaNeedsAiSetup = false;
        CheckConfiguredApiKey();

        if (string.IsNullOrWhiteSpace(modelName))
        {
            ActaErrorMessage = Loc(isCustomServer ? "Acta_Error_NoModel_Custom" : "Acta_Error_NoModel_OpenRouter");
            ActaNeedsAiSetup = true;
            return;
        }

        if (isCustomServer)
        {
            if (string.IsNullOrWhiteSpace(CustomAiEndpoint?.Trim()) || !HasConfiguredCustomServerApiKey)
            {
                ActaErrorMessage = Loc("Acta_Error_CustomServer_NotConfigured");
                ActaNeedsAiSetup = true;
                return;
            }
        }
        else if (!HasConfiguredApiKey)
        {
            ActaErrorMessage = Loc("Acta_Error_OpenRouter_NoKey");
            ActaNeedsAiSetup = true;
            return;
        }

        var options = new ActaGenerationOptions
        {
            // El servidor personalizado se elige con su id fijo; el modelo real va en CustomModelName.
            ModelName = isCustomServer ? OpenAiCompatibleActaService.CustomServerModelId : modelName,
            Language = SelectedActaLanguage,
            DetailLevel = SelectedDetailLevel,
            IncludeParticipants = IncludeParticipants,
            IncludeDecisions = IncludeDecisions,
            IncludeActionItems = IncludeActionItems,
            IncludePendingQuestions = IncludePendingQuestions,
            IsImpersonal = IsImpersonalActa,
            Endpoint = isCustomServer ? CustomAiEndpoint : null,
            CustomModelName = isCustomServer ? modelName : null,
            Progress = new Progress<string>(status =>
            {
                ActaGenerationStatus = status;
            })
        };

        try
        {
            IsGeneratingActa = true;
            ActaErrorMessage = string.Empty;
            ActaGenerationStatus = isCustomServer
                ? $"Conectando con Servidor personalizado ({modelName})..."
                : $"Conectando con OpenRouter ({modelName})...";

            var result = await _aiActaService.GenerateActaAsync(meeting, options);

            if (result.Success && !string.IsNullOrWhiteSpace(result.MarkdownContent) && !result.IsTruncated)
            {
                var newVersion = new MeetingActaVersion
                {
                    Id = Guid.NewGuid().ToString("N"),
                    MeetingId = meeting.Id,
                    Language = options.Language,
                    DetailLevel = options.DetailLevel,
                    CreatedAt = DateTimeOffset.Now,
                    ModelUsed = modelName,
                    MarkdownContent = result.MarkdownContent,
                    OriginalAiMarkdownContent = result.MarkdownContent,
                    FileName = $"acta_{DateTime.Now:yyyyMMdd_HHmmss}_{options.Language.ToString().ToLowerInvariant()}_{options.DetailLevel.ToString().ToLowerInvariant()}_{Guid.NewGuid().ToString("N")[..6]}.md"
                };

                meeting.ActaVersions.Add(newVersion);
                meeting.SelectedActaVersionId = newVersion.Id;
                meeting.ActaMarkdown = result.MarkdownContent;

                // Guardar reunión actualizada (incluyendo historial en subcarpeta actas/)
                await _repository.SaveMeetingAsync(meeting);

                UpdateAvailableActaVersions(meeting, newVersion.Id);
                IsActaEditMode = false;
                HasUnsavedActaChanges = false;
                HasGeneratedActa = true;
                WorkspaceRightTab = 1; // switch workspace right pane to Acta view

                if (SelectedHistoricalMeeting != null && SelectedHistoricalMeeting.Meeting.Id == meeting.Id)
                {
                    SelectedHistoryActaMarkdown = result.MarkdownContent;
                    HistoricalDetailTab = 2; // switch to Acta tab
                }

                LoadSavedMeetingsAsync().SafeFireAndForget(_logger, "ActaGenerated_LoadHistory");

                if (result.TotalTokensUsed.HasValue && result.TotalTokensUsed > 0)
                {
                    var reasoningPart = result.ReasoningTokensUsed.HasValue && result.ReasoningTokensUsed.Value > 0
                        ? $" (incl. {result.ReasoningTokensUsed.Value:N0} razonamiento)"
                        : string.Empty;

                    var stagesPart = result.StagesExecuted > 1
                        ? $" en {result.StagesExecuted} etapas"
                        : string.Empty;

                    ActaTokensUsedText = $"Tokens: {result.PromptTokensUsed:N0} prompt / {result.CompletionTokensUsed:N0} respuesta{reasoningPart} (Total: {result.TotalTokensUsed:N0}{stagesPart})";
                }
                else
                {
                    ActaTokensUsedText = string.Empty;
                }

                StatusMessage = isCustomServer
                    ? $"Acta ejecutiva generada con éxito utilizando Servidor personalizado ({modelName})."
                    : (result.StagesExecuted > 1
                        ? $"Acta ejecutiva generada con éxito en {result.StagesExecuted} etapas utilizando {modelName}."
                        : $"Acta ejecutiva generada con éxito utilizando {modelName}.");
            }
            else
            {
                ActaErrorMessage = result.ErrorMessage ?? "Error desconocido al generar el acta.";
                if (result.IsTruncated)
                {
                    ActaErrorMessage = $"[Incompleta] {result.ErrorMessage}";
                }
            }
        }
        catch (Exception ex)
        {
            ActaErrorMessage = $"Error: {ex.Message}";
        }
        finally
        {
            IsGeneratingActa = false;
        }
    }

    [RelayCommand]
    private void CopyActaToClipboard()
    {
        var textToCopy = IsActaEditMode ? EditableActaMarkdown : (SelectedActaVersion?.MarkdownContent ?? GeneratedActaMarkdown);
        if (string.IsNullOrWhiteSpace(textToCopy)) return;

        try
        {
            Clipboard.SetText(textToCopy);
            Notify("Acta copiada al portapapeles.");
        }
        catch (Exception ex)
        {
            NotifyProblem(Loc("Msg_Banner_Clipboard_Failed"), ex.Message, NoticeSeverity.Warning);
        }
    }

    [RelayCommand]
    private void ExportActaMarkdown()
    {
        var textToExport = IsActaEditMode ? EditableActaMarkdown : (SelectedActaVersion?.MarkdownContent ?? GeneratedActaMarkdown);
        if (string.IsNullOrWhiteSpace(textToExport)) return;

        var meeting = _meetingService.CurrentMeeting ?? SelectedHistoricalMeeting?.Meeting;
        var baseName = meeting != null ? _repository.GetMeetingFileBaseName(meeting) : $"Acta_{DateTime.Now:yyyy-MM-dd_HH-mm}";
        var verSuffix = SelectedActaVersion != null
            ? $"_{SelectedActaVersion.Language}_{SelectedActaVersion.DetailLevel}"
            : "";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_acta{verSuffix}.docx",
            Filter = Loc("Acta_Save_Filter"),
            FilterIndex = 1,
            AddExtension = true,
            Title = Loc("Acta_Save_Dialog_Title")
        };

        if (dialog.ShowDialog() != true) return;

        try
        {
            var title = meeting?.Title;
            var extension = System.IO.Path.GetExtension(dialog.FileName).ToLowerInvariant();
            switch (extension)
            {
                case ".docx":
                    System.IO.File.WriteAllBytes(dialog.FileName, ActaDocumentExporter.ToDocx(textToExport, title));
                    break;
                case ".pdf":
                    System.IO.File.WriteAllBytes(dialog.FileName, ActaDocumentExporter.ToPdf(textToExport, title));
                    break;
                default:
                    System.IO.File.WriteAllText(dialog.FileName, textToExport);
                    break;
            }
            Notify(string.Format(Loc("Acta_Saved_Notice"), dialog.FileName));
        }
        catch (Exception ex)
        {
            NotifyProblem(Loc("Acta_Save_Failed"), ex.Message, NoticeSeverity.Warning);
        }
    }

    private static string MakeValidFileName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var clean = string.Join("_", name.Split(invalid, StringSplitOptions.RemoveEmptyEntries)).Trim();
        clean = clean.Replace(' ', '-');
        return string.IsNullOrWhiteSpace(clean) ? "Reunion" : clean;
    }

    private void EnsureSpeakerExists(string speakerId, string initialDisplayName)
    {
        if (string.IsNullOrWhiteSpace(speakerId)) return;

        var existing = Participants.FirstOrDefault(p => p.Id == speakerId);
        if (existing == null)
        {
            var color = SpeakerColors[Participants.Count % SpeakerColors.Length];
            var speakerVm = new SpeakerViewModel(
                speakerId,
                initialDisplayName,
                color,
                onNameChanged: (id, liveName) =>
                {
                    // Actualizar en tiempo real el nombre mostrado en los fragmentos visibles sin recortar espacios
                    foreach (var seg in TranscriptSegments.Where(s => s.SpeakerId == id))
                    {
                        seg.SpeakerDisplayName = liveName;
                    }
                    TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);
                },
                onNameCommitted: (id, finalName) =>
                {
                    // Al terminar la edición, persistir el nombre limpio en el modelo y evaluar fusiones
                    _meetingService.UpdateSpeakerDisplayName(id, finalName);
                    if (_meetingService.CurrentMeeting != null && CurrentState == MeetingState.Completed)
                    {
                        _repository.SaveMeetingAsync(_meetingService.CurrentMeeting, CancellationToken.None).SafeFireAndForget(_logger, "SpeakerNameCommitted_SaveMeeting");
                    }
                },
                availableRealParticipants: RealParticipants);
            Participants.Add(speakerVm);
        }
    }

    public void CommitAllSpeakerNames()
    {
        foreach (var sp in Participants.ToList())
        {
            sp.CommitDisplayName();
        }
    }

    private string GetSpeakerDisplayName(string speakerId)
    {
        var sp = Participants.FirstOrDefault(p => p.Id == speakerId);
        return sp != null && !string.IsNullOrWhiteSpace(sp.DisplayName) ? sp.DisplayName : speakerId;
    }

    private void OnAudioLevelUpdated(object? sender, AudioLevelEventArgs e)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (e.DeviceType == AudioDeviceType.Microphone)
            {
                MicLevel = e.PeakLevel;
            }
            else if (e.DeviceType == AudioDeviceType.SystemLoopback)
            {
                SystemLevel = e.PeakLevel;
            }
        });
    }

    private void OnCaptureErrorOccurred(object? sender, string errorMessage)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            NotifyWarning(errorMessage);
        });
    }

    private void OnMeetingStateChanged(object? sender, MeetingState newState)
    {
        void UpdateState()
        {
            CurrentState = newState;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsRecording));
            OnPropertyChanged(nameof(IsProcessing));
            OnPropertyChanged(nameof(IsCompleted));
            OnPropertyChanged(nameof(HasCurrentMeeting));
            OnPropertyChanged(nameof(CanOpenMeetingFolder));
            OnPropertyChanged(nameof(CanExportMeeting));
            OnPropertyChanged(nameof(TranscriptHeaderTitle));
            OnPropertyChanged(nameof(SummaryHeaderTitle));
            OnPropertyChanged(nameof(TranscriptHeaderSubtitle));
            OnPropertyChanged(nameof(CanMuteMicrophoneDuringRecording));
            OnPropertyChanged(nameof(CanMuteSystemAudioDuringRecording));
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.Invoke(UpdateState);
        }
        else
        {
            UpdateState();
        }
    }

    private void OnLiveSegmentProduced(object? sender, TranscriptSegment segment)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            _meetingService.AppendSegment(segment);
        });
    }

    private void OnSegmentAppended(object? sender, TranscriptSegment segment)
    {
        if (!string.IsNullOrWhiteSpace(segment.SpeakerId))
        {
            EnsureSpeakerExists(segment.SpeakerId, segment.SpeakerDisplayName);
        }

        var speakerVm = !string.IsNullOrWhiteSpace(segment.SpeakerId)
            ? Participants.FirstOrDefault(p => p.Id == segment.SpeakerId)
            : null;
        var color = speakerVm?.ColorHex ?? "#6366F1";

        var vm = new TranscriptSegmentViewModel
        {
            Id = segment.Id,
            FormattedTime = segment.FormattedStartTime,
            StartTime = segment.StartTime,
            EndTime = segment.EndTime > segment.StartTime ? segment.EndTime : segment.StartTime + TimeSpan.FromSeconds(3),
            SpeakerId = segment.SpeakerId ?? string.Empty,
            SpeakerDisplayName = !string.IsNullOrWhiteSpace(speakerVm?.DisplayName)
                ? speakerVm.DisplayName
                : (segment.SpeakerDisplayName ?? string.Empty),
            Text = segment.Text,
            ColorHex = color
        };

        TranscriptSegments.Add(vm);
        TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);

        if (speakerVm != null)
        {
            speakerVm.UtteranceCount++;
            speakerVm.AddSpeakingTime(segment.Duration);
        }

        // Enrutar nuevo segmento al coordinador de resumen en vivo local
        _liveSummaryCoordinator.AddSegment(segment);
    }

    private void OnLiveSummaryUpdated(object? sender, SummaryUpdatedEventArgs e)
    {
        void UpdateAction()
        {
            var currentMeeting = _meetingService.CurrentMeeting;
            if (currentMeeting == null) return;

            // Validación estricta de aislamiento: impedir que tarjetas de una reunión anterior o ajena se inserten
            if (!string.IsNullOrEmpty(e.MeetingId) &&
                !string.Equals(e.MeetingId, currentMeeting.Id, StringComparison.OrdinalIgnoreCase))
            {
                _logger?.LogWarning(
                    "[MainViewModel] Tarjeta de resumen descartada en UI: MeetingId del evento ({EventMeetingId}) no coincide con la reunión activa ({CurrentMeetingId}).",
                    e.MeetingId, currentMeeting.Id);
                return;
            }

            LiveSummaryText = e.Summary;
            LiveSummaryLastUpdated = e.Timestamp;

            if (e.Card != null)
            {
                var existing = LiveSummaryCards.FirstOrDefault(c => c.Id == e.Card.Id);
                if (existing != null)
                {
                    existing.Text = e.Card.Text;
                    existing.FormattedTimeRange = e.Card.FormattedTimeRange;
                }
                else
                {
                    var cardVm = new LiveSummaryCardViewModel
                    {
                        Id = e.Card.Id,
                        FormattedTimeRange = e.Card.FormattedTimeRange,
                        Text = e.Card.Text,
                        Timestamp = e.Card.Timestamp
                    };
                    cardVm.UpdateRelativeTime();
                    LiveSummaryCards.Add(cardVm);
                }
            }
            else if (e.AllCards != null && e.AllCards.Count > 0)
            {
                foreach (var card in e.AllCards)
                {
                    if (!LiveSummaryCards.Any(c => c.Id == card.Id))
                    {
                        var cardVm = new LiveSummaryCardViewModel
                        {
                            Id = card.Id,
                            FormattedTimeRange = card.FormattedTimeRange,
                            Text = card.Text,
                            Timestamp = card.Timestamp
                        };
                        cardVm.UpdateRelativeTime();
                        LiveSummaryCards.Add(cardVm);
                    }
                }
            }

            if (_meetingService.CurrentMeeting != null)
            {
                _meetingService.CurrentMeeting.SummaryText = e.Summary;
                if (e.Card != null && !_meetingService.CurrentMeeting.SummarySegments.Any(s => s.Id == e.Card.Id))
                {
                    _meetingService.CurrentMeeting.SummarySegments.Add(e.Card);
                }
            }

            UpdateLiveSummaryRelativeTime();
        }

        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.InvokeAsync(UpdateAction);
        }
        else
        {
            UpdateAction();
        }
    }

    private void OnLiveSummaryGeneratingStateChanged(object? sender, bool isGenerating)
    {
        if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
        {
            Application.Current.Dispatcher.InvokeAsync(() =>
            {
                IsLiveSummaryGenerating = isGenerating;
                UpdateLiveSummaryRelativeTime();
            });
        }
        else
        {
            IsLiveSummaryGenerating = isGenerating;
            UpdateLiveSummaryRelativeTime();
        }
    }

    private void UpdateLiveSummaryRelativeTime()
    {
        foreach (var card in LiveSummaryCards)
        {
            card.UpdateRelativeTime();
        }

        if (IsLiveSummaryGenerating)
        {
            LiveSummaryStatusText = "Generando resumen en segundo plano...";
            return;
        }

        if (LiveSummaryLastUpdated.HasValue)
        {
            var diff = (int)(DateTimeOffset.Now - LiveSummaryLastUpdated.Value).TotalSeconds;
            if (diff < 5)
            {
                LiveSummaryStatusText = "Actualizado hace un instante";
            }
            else if (diff < 60)
            {
                LiveSummaryStatusText = $"Actualizado hace {diff} s";
            }
            else
            {
                int mins = diff / 60;
                int secs = diff % 60;
                LiveSummaryStatusText = $"Actualizado hace {mins} min {secs} s";
            }
        }
        else if (IsRecording)
        {
            LiveSummaryStatusText = IsLiveSummaryModelDownloaded
                ? "Escuchando conversación... El primer resumen se generará en breve."
                : "Modelo de resumen pendiente de descarga para activar el panel.";
        }
        else
        {
            LiveSummaryStatusText = "A la espera de transcripción...";
        }
    }

    private void OnSegmentUpdated(object? sender, TranscriptSegment segment)
    {
        _liveSummaryCoordinator.UpdateSegment(segment);

        var vm = TranscriptSegments.LastOrDefault(s => s.Id == segment.Id);
        if (vm != null)
        {
            vm.Text = segment.Text;
            vm.FormattedTime = segment.FormattedStartTime;
        }

        if (!string.IsNullOrWhiteSpace(segment.SpeakerId))
        {
            var speakerVm = Participants.FirstOrDefault(p => p.Id == segment.SpeakerId);
            if (speakerVm != null && _meetingService.CurrentMeeting != null)
            {
                var totalDuration = TimeSpan.FromSeconds(
                    _meetingService.CurrentMeeting.Transcript
                        .Where(s => s.SpeakerId == segment.SpeakerId)
                        .Sum(s => s.Duration.TotalSeconds));
                speakerVm.TotalSpeakingDuration = totalDuration;
            }
        }
    }

    private void OnSpeakerUpdated(object? sender, Speaker speaker)
    {
        foreach (var seg in TranscriptSegments.Where(s => s.SpeakerId == speaker.Id))
        {
            seg.SpeakerDisplayName = speaker.DisplayName;
        }
        TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);

        var vm = Participants.FirstOrDefault(p => p.Id == speaker.Id);
        if (vm != null && vm.DisplayName != speaker.DisplayName)
        {
            vm.DisplayName = speaker.DisplayName;
        }

        if (_meetingService.CurrentMeeting != null && CurrentState == MeetingState.Completed)
        {
            _repository.SaveMeetingAsync(_meetingService.CurrentMeeting, CancellationToken.None).SafeFireAndForget(_logger, "SpeakerRenamed_SaveMeeting");
        }
    }

    private void OnSpeakerMerged(object? sender, (string MergedSpeakerId, string TargetSpeakerId) e)
    {
        var mergedVm = Participants.FirstOrDefault(p => string.Equals(p.Id, e.MergedSpeakerId, StringComparison.OrdinalIgnoreCase));
        var targetVm = Participants.FirstOrDefault(p => string.Equals(p.Id, e.TargetSpeakerId, StringComparison.OrdinalIgnoreCase));

        if (targetVm != null && _meetingService.CurrentMeeting != null)
        {
            // Recalcular intervenciones y tiempo de habla unificado
            var segmentsForSpeaker = _meetingService.CurrentMeeting.Transcript
                .Where(s => string.Equals(s.SpeakerId, targetVm.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();

            targetVm.UtteranceCount = segmentsForSpeaker.Count;
            targetVm.TotalSpeakingDuration = TimeSpan.FromSeconds(segmentsForSpeaker.Sum(s => s.Duration.TotalSeconds));

            // Actualizar todos los fragmentos en la vista en vivo
            foreach (var seg in TranscriptSegments.Where(s => string.Equals(s.SpeakerId, e.MergedSpeakerId, StringComparison.OrdinalIgnoreCase)))
            {
                seg.SpeakerId = targetVm.Id;
                seg.SpeakerDisplayName = targetVm.DisplayName;
                seg.ColorHex = targetVm.ColorHex;
            }

            // Actualizar historial si está cargado
            foreach (var seg in HistoricalTranscriptSegments.Where(s => string.Equals(s.SpeakerId, e.MergedSpeakerId, StringComparison.OrdinalIgnoreCase)))
            {
                seg.SpeakerId = targetVm.Id;
                seg.SpeakerDisplayName = targetVm.DisplayName;
                seg.ColorHex = targetVm.ColorHex;
            }

            TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);
            TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(HistoricalTranscriptSegments);
        }

        // Retirar el participante fusionado de la colección visual
        if (mergedVm != null)
        {
            Participants.Remove(mergedVm);
        }
    }

    #region Model Catalog Management

    public void RefreshModelCatalog()
    {
        try
        {
            var available = _modelManager.GetAvailableModels();
            UpdateTranscriptionModelAvailability(available);
            ModelCatalog.Clear();

            // 1. Modelos ASR
            foreach (var m in available)
            {
                var isRec = m.Size == FirstRunRecommendedModel;
                var formattedMb = m.FileSizeBytes > 0 ? $"~{m.FileSizeBytes / 1_000_000} MB" : string.Empty;
                bool isIncomplete = _modelManager.IsModelIncomplete(m.Size);
                string status = m.IsDownloaded ? "Instalado" : (isIncomplete ? "Incompleto" : "No instalado");

                ModelCatalog.Add(new WhisperModelCardViewModel
                {
                    Id = m.Size.ToString(),
                    ModelSize = m.Size,
                    ModelType = "ASR",
                    Name = m.Name,
                    Description = m.Description,
                    FormattedSize = formattedMb,
                    EngineBadge = m.FamilyName,
                    IsDownloaded = m.IsDownloaded,
                    IsIncomplete = isIncomplete,
                    StatusText = status,
                    IsRecommended = isRec
                });
            }

            // 2. Modelo VAD (Silero)
            bool vadDownloaded = _modelManager.IsVadModelDownloaded();
            bool vadIncomplete = _modelManager.IsVadModelIncomplete();
            string vadStatus = vadDownloaded ? "Instalado" : (vadIncomplete ? "Incompleto" : "No instalado");
            ModelCatalog.Add(new WhisperModelCardViewModel
            {
                Id = "vad_silero",
                ModelSize = null,
                ModelType = "VAD",
                Name = "Silero VAD v5",
                Description = "Detector de actividad de voz por redes neuronales (ONNX). Segmenta el audio separando habla y silencios.",
                FormattedSize = "~4.2 MB",
                EngineBadge = "Silero (ONNX)",
                IsDownloaded = vadDownloaded,
                IsIncomplete = vadIncomplete,
                StatusText = vadStatus,
                IsRecommended = false
            });

            // 3. Modelo Diarización (PyAnnote)
            bool diarDownloaded = _modelManager.IsDiarizationModelDownloaded();
            bool diarIncomplete = _modelManager.IsDiarizationModelIncomplete();
            string diarStatus = diarDownloaded ? "Instalado" : (diarIncomplete ? "Incompleto" : "No instalado");
            ModelCatalog.Add(new WhisperModelCardViewModel
            {
                Id = "diarization_pyannote",
                ModelSize = null,
                ModelType = "Diarización",
                Name = "PyAnnote Community-1",
                Description = "Identificación y separación de hablantes (diarización acústica) sin conexión.",
                FormattedSize = "~32 MB",
                EngineBadge = "PyAnnote (Sherpa ONNX)",
                IsDownloaded = diarDownloaded,
                IsIncomplete = diarIncomplete,
                StatusText = diarStatus,
                IsRecommended = false
            });

            // 4. Modelo Resumen Local (Qwen 1.5B GGUF)
            bool sumDownloaded = _liveSummaryModelManager.IsModelDownloaded();
            string sumStatus = sumDownloaded ? "Instalado" : "No instalado";
            ModelCatalog.Add(new WhisperModelCardViewModel
            {
                Id = "summary_15b",
                ModelSize = null,
                ModelType = "Resumen",
                Name = _liveSummaryModelManager.ModelName,
                Description = "Generación de resúmenes de reuniones estructurados en local.",
                FormattedSize = "~986 MB",
                EngineBadge = "LlamaSharp (GGUF)",
                IsDownloaded = sumDownloaded,
                IsIncomplete = false,
                StatusText = sumStatus,
                IsRecommended = false
            });
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error al refrescar el catálogo de modelos.");
        }
    }

    private void UpdateTranscriptionModelAvailability(IReadOnlyList<TranscriptionModelInfo> availableModels)
    {
        var modelsBySize = availableModels.ToDictionary(model => model.Size);
        foreach (var option in AvailableLiveModels.Concat(AvailableFinalModels))
        {
            if (!option.ModelSize.HasValue)
            {
                continue;
            }

            bool isAvailable = modelsBySize.TryGetValue(option.ModelSize.Value, out var model) && model.IsDownloaded;
            option.IsAvailable = isAvailable;
            option.AvailabilityTooltip = isAvailable ? null : Loc("Models_NotInstalled_Tooltip");
        }

        // Los selectores de modelo final ofrecen cualquier modelo descargado: se rehacen al cambiar la lista
        RefreshAllModelOptions();
    }

    [RelayCommand]
    private async Task DownloadModelCardAsync(WhisperModelCardViewModel? card)
    {
        if (card == null || card.IsDownloading) return;

        if (card.IsDownloaded)
        {
            ShowToast(LocFmt("Msg_Model_Already_Installed", card.Name));
            return;
        }

        if (!IsModelsDirectoryAccessible)
        {
            NotifyWarning(LocFmt("Msg_Model_Location_Unavailable", CurrentModelsDirectory));
            return;
        }

        card.Cts?.Dispose();
        card.Cts = new CancellationTokenSource();
        var ct = card.Cts.Token;

        try
        {
            card.IsDownloading = true;
            card.StatusText = "Descargando...";
            card.DownloadProgress = 0.0;
            card.ProgressText = "0%";
            StatusMessage = $"Descargando {card.Name}...";

            var progress = new Progress<double>(p =>
            {
                void Update()
                {
                    card.DownloadProgress = p;
                    card.ProgressText = $"{(int)(p * 100)}%";
                }
                if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.InvokeAsync(Update);
                }
                else
                {
                    Update();
                }
            });

            if (card.ModelSize.HasValue)
            {
                await _modelManager.DownloadModelAsync(card.ModelSize.Value, progress, ct);
            }
            else if (card.Id == "vad_silero")
            {
                await _modelManager.DownloadVadModelAsync(progress, ct);
            }
            else if (card.Id == "diarization_pyannote")
            {
                await _modelManager.DownloadDiarizationModelAsync(progress, ct);
            }
            else if (card.Id == "summary_15b")
            {
                await _liveSummaryModelManager.EnsureModelDownloadedAsync(progress, ct);
            }

            card.IsDownloaded = true;
            card.IsIncomplete = false;
            card.IsDownloading = false;
            card.StatusText = "Instalado";
            Notify($"Modelo {card.Name} descargado y listo para uso local.");
            RefreshModelCatalog();
            RefreshFirstRunModelsStatus();
        }
        catch (OperationCanceledException)
        {
            card.IsDownloading = false;
            card.DownloadProgress = 0.0;
            card.ProgressText = string.Empty;
            StatusMessage = $"Descarga de {card.Name} cancelada.";
            RefreshModelCatalog();
            RefreshFirstRunModelsStatus();
        }
        catch (Exception ex)
        {
            card.IsDownloading = false;
            card.ProgressText = string.Empty;
            RefreshModelCatalog();
            RefreshFirstRunModelsStatus();
            NotifyProblem(LocFmt("Msg_Banner_Model_Download_Failed", card.Name), ex.Message);
        }
        finally
        {
            card.Cts?.Dispose();
            card.Cts = null;
        }
    }

    [RelayCommand]
    private void CancelDownloadModelCard(WhisperModelCardViewModel? card)
    {
        card?.CancelDownload();
    }

    [RelayCommand]
    private void DeleteModelCard(WhisperModelCardViewModel? card)
    {
        if (card == null) return;

        var confirmed = Confirm(
            Loc("Msg_Model_Delete_Confirm_Title"),
            LocFmt("Msg_Model_Delete_Confirm", card.Name, card.FormattedSize),
            Loc("Confirm_DeleteModel"),
            Loc("Common_Cancel"),
            destructive: true);

        if (confirmed)
        {
            if (card.ModelSize.HasValue)
            {
                _modelManager.DeleteModel(card.ModelSize.Value);
            }
            else if (card.Id == "vad_silero")
            {
                try
                {
                    var vadPath = _modelManager.GetVadModelPath();
                    if (File.Exists(vadPath)) File.Delete(vadPath);
                }
                catch { }
            }
            else if (card.Id == "diarization_pyannote")
            {
                try
                {
                    var diarPath = _modelManager.GetDiarizationModelPath();
                    var diarDir = Path.GetDirectoryName(diarPath);
                    if (Directory.Exists(diarDir)) Directory.Delete(diarDir, true);
                }
                catch { }
            }
            else if (card.Id == "summary_15b")
            {
                try
                {
                    var sumPath = _liveSummaryModelManager.GetModelPath();
                    if (File.Exists(sumPath)) File.Delete(sumPath);
                }
                catch { }
            }

            RefreshModelCatalog();
            RefreshFirstRunModelsStatus();
            Notify($"Modelo '{card.Name}' eliminado.");
        }
    }

    #endregion

    #region Models Directory Management

    [RelayCommand]
    public void ApplyModelsDirectory()
    {
        if (string.IsNullOrWhiteSpace(EditableModelsDirectory)) return;

        try
        {
            var targetDir = Path.GetFullPath(EditableModelsDirectory.Trim());
            if (!Directory.Exists(targetDir))
            {
                Directory.CreateDirectory(targetDir);
            }

            var (isValid, errorMessage) = ModelStorageManager.ValidateDestination(CurrentModelsDirectory, targetDir);
            if (!isValid)
            {
                NotifyWarning(errorMessage ?? Loc("Msg_Model_Folder_Invalid_Default"));
                return;
            }

            ApplyNewModelsDirectory(targetDir);

            var availableInNew = _modelManager.GetAvailableModels().Where(m => m.IsDownloaded).ToList();
            bool vadInNew = _modelManager.IsVadModelDownloaded();
            bool diarInNew = _modelManager.IsDiarizationModelDownloaded();
            bool summaryInNew = _liveSummaryModelManager.IsModelDownloaded();
            int totalCount = availableInNew.Count + (vadInNew ? 1 : 0) + (diarInNew ? 1 : 0) + (summaryInNew ? 1 : 0);

            if (totalCount > 0)
            {
                Notify(LocFmt("Msg_Model_Location_Updated_Found", targetDir, totalCount));
            }
            else
            {
                Notify(LocFmt("Msg_Model_Location_Updated_Empty", targetDir));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al aplicar la carpeta de modelos {Path}.", EditableModelsDirectory);
            NotifyProblem(Loc("Msg_Banner_Model_Folder_Failed"), ex.Message, NoticeSeverity.Warning);
        }
    }

    [RelayCommand]
    public void ChangeModelsDirectory()
    {
        try
        {
            var initialDir = Directory.Exists(CurrentModelsDirectory)
                ? CurrentModelsDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = "Seleccionar carpeta para almacenar los modelos de DictaMeeting",
                InitialDirectory = initialDir,
                Multiselect = false
            };

            if (dialog.ShowDialog() != true) return;

            var selectedFolder = dialog.FolderName;
            if (string.IsNullOrWhiteSpace(selectedFolder)) return;

            var (isValid, errorMessage) = ModelStorageManager.ValidateDestination(CurrentModelsDirectory, selectedFolder);
            if (!isValid)
            {
                NotifyWarning(errorMessage ?? Loc("Msg_Model_Folder_Invalid_Default"));
                return;
            }

            ApplyNewModelsDirectory(selectedFolder);

            var availableInNew = _modelManager.GetAvailableModels().Where(m => m.IsDownloaded).ToList();
            bool vadInNew = _modelManager.IsVadModelDownloaded();
            bool diarInNew = _modelManager.IsDiarizationModelDownloaded();
            bool summaryInNew = _liveSummaryModelManager.IsModelDownloaded();
            int totalCount = availableInNew.Count + (vadInNew ? 1 : 0) + (diarInNew ? 1 : 0) + (summaryInNew ? 1 : 0);

            if (totalCount > 0)
            {
                Notify(LocFmt("Msg_Model_Location_Updated_Found", selectedFolder, totalCount));
            }
            else
            {
                Notify(LocFmt("Msg_Model_Location_Updated_Empty", selectedFolder));
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al cambiar la ubicación de los modelos.");
            NotifyProblem(Loc("Msg_Banner_Model_Location_Failed"), ex.Message);
        }
    }

    [RelayCommand]
    public void CancelMoveModels()
    {
        if (IsMovingModels) return;
        IsMoveModelsModalOpen = false;
        PendingModelsDirectory = null;
    }

    [RelayCommand]
    public void ConfirmChangeWithoutMove()
    {
        if (IsMovingModels || string.IsNullOrWhiteSpace(PendingModelsDirectory)) return;

        var changeAnyway = Confirm(
            Loc("Msg_Model_Change_Without_Move_Title"),
            Loc("Msg_Model_Change_Without_Move"),
            Loc("Confirm_ChangeWithoutMove"),
            Loc("Common_Cancel"));

        if (!changeAnyway) return;

        var target = PendingModelsDirectory;
        IsMoveModelsModalOpen = false;
        PendingModelsDirectory = null;
        ApplyNewModelsDirectory(target);
    }

    [RelayCommand]
    public void ConfirmMoveModels()
    {
        if (IsMovingModels || string.IsNullOrWhiteSpace(PendingModelsDirectory)) return;

        var source = CurrentModelsDirectory;
        var target = PendingModelsDirectory;

        IsMovingModels = true;
        MoveModelsHasError = false;
        MoveModelsErrorMessage = null;
        MovingModelsCurrentItem = "Iniciando migración segura...";
        MovingModelsCurrentOperation = "Comprobando requisitos previos...";
        MovingModelsTotalProgress = 0.0;
        MovingModelsTotalProgressPercentText = "0%";

        _moveModelsCts = new CancellationTokenSource();
        var ct = _moveModelsCts.Token;

        Task.Run(async () =>
        {
            try
            {
                var progress = new Progress<ModelMigrationProgress>(p =>
                {
                    void Update()
                    {
                        MovingModelsCurrentItem = p.CurrentModelName;
                        MovingModelsCurrentOperation = p.CurrentOperation;
                        MovingModelsTotalProgress = p.OverallProgress;
                        MovingModelsTotalProgressPercentText = $"{(int)(p.OverallProgress * 100)}%";
                    }

                    if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                    {
                        Application.Current.Dispatcher.InvokeAsync(Update);
                    }
                    else
                    {
                        Update();
                    }
                });

                await ModelStorageManager.MigrateModelsAsync(source, target, progress, ct);

                void OnSuccess()
                {
                    IsMovingModels = false;
                    IsMoveModelsModalOpen = false;
                    PendingModelsDirectory = null;
                    ApplyNewModelsDirectory(target);
                    Notify(LocFmt("Msg_Model_Migrate_Success", target));
                }

                if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.Invoke(OnSuccess);
                }
                else
                {
                    OnSuccess();
                }
            }
            catch (OperationCanceledException)
            {
                void OnCancel()
                {
                    IsMovingModels = false;
                    IsMoveModelsModalOpen = false;
                    PendingModelsDirectory = null;
                    Notify(Loc("Msg_Model_Migrate_Cancelled"));
                }

                if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.Invoke(OnCancel);
                }
                else
                {
                    OnCancel();
                }
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Error durante la migración de modelos a '{Target}'.", target);

                void OnError()
                {
                    IsMovingModels = false;
                    MoveModelsHasError = true;
                    MoveModelsErrorMessage = $"No se pudo completar la migración de modelos:\n{ex.Message}\n\nLos modelos originales no han sido eliminados y permanecen en la ubicación anterior.";
                }

                if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    Application.Current.Dispatcher.Invoke(OnError);
                }
                else
                {
                    OnError();
                }
            }
            finally
            {
                _moveModelsCts?.Dispose();
                _moveModelsCts = null;
            }
        }).SafeFireAndForget(_logger, "MoveModels_MigrateModels");
    }

    [RelayCommand]
    public void CancelMovingModelsExecution()
    {
        _moveModelsCts?.Cancel();
    }

    public void ApplyNewModelsDirectory(string newDirectory)
    {
        var fullPath = Path.GetFullPath(newDirectory);
        _modelManager.SetModelsDirectory(fullPath);
        _liveSummaryModelManager.SetModelsDirectory(Path.Combine(fullPath, "summary"));
        _diarizationService.SetModelsFolder(Path.Combine(fullPath, "diarization"));

        CurrentModelsDirectory = fullPath;
        EditableModelsDirectory = fullPath;
        var defaultDir = UserSettings.DefaultModelsDirectory;
        IsCustomModelsDirectory = !string.Equals(
            fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(defaultDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

        ModelsDirectoryTypeBadge = IsCustomModelsDirectory ? "Ubicación personalizada" : "Ubicación predeterminada";
        IsModelsDirectoryAccessible = ModelStorageManager.IsDirectoryAccessible(fullPath);
        ModelsDirectoryWarningMessage = IsModelsDirectoryAccessible ? string.Empty : $"La ubicación de los modelos no está disponible ({fullPath}).";

        SaveCurrentUserSettings();
        RefreshModelCatalog();
        RefreshFirstRunModelsStatus();
    }

    #endregion

    #region Meeting History Management

    public async Task LoadSavedMeetingsAsync()
    {
        await _historyLoadSemaphore.WaitAsync();
        using var op = CrashDiagnosticTracker.BeginOperation("History_LoadSavedMeetings");
        try
        {
            IsLoadingHistory = true;
            var all = await _repository.GetAllMeetingsAsync();
            var prevId = SelectedHistoricalMeeting?.Id;

            _allSavedMeetings.Clear();
            foreach (var m in all.OrderByDescending(m => m.Date))
            {
                _allSavedMeetings.Add(CreateHistoryItem(m));
            }
            RefreshRecordingFlags();
            ApplyHistoryFilter();

            if (!string.IsNullOrEmpty(prevId))
            {
                SelectedHistoricalMeeting = SavedMeetings.FirstOrDefault(m => m.Id == prevId) ?? SavedMeetings.FirstOrDefault();
            }
            else
            {
                SelectedHistoricalMeeting = SavedMeetings.FirstOrDefault();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al cargar historial de reuniones.");
            CrashDiagnosticTracker.AddBreadcrumb($"[Error en LoadSavedMeetingsAsync] {ex.Message}");
        }
        finally
        {
            IsLoadingHistory = false;
            _historyLoadSemaphore.Release();
        }
    }

    // La búsqueda filtra en memoria sobre la lista ya cargada: no vuelve a leer el disco en cada tecla (F12)
    partial void OnHistorySearchQueryChanged(string value) => ApplyHistoryFilter();

    /// <summary>Todas las reuniones guardadas; <see cref="SavedMeetings"/> es la parte que cumple la búsqueda.</summary>
    private readonly List<MeetingHistoryItemViewModel> _allSavedMeetings = new();

    public bool HasNoMeetings => !IsLoadingHistory && _allSavedMeetings.Count == 0;

    public bool HasNoSearchResults => _allSavedMeetings.Count > 0 && SavedMeetings.Count == 0;

    public string NoSearchResultsText => LocFmt("Home_NoResults", HistorySearchQuery?.Trim() ?? string.Empty);

    private MeetingHistoryItemViewModel CreateHistoryItem(Meeting meeting)
    {
        var hasScreenshots = false;
        try
        {
            var dir = System.IO.Path.Combine(_repository.GetMeetingDirectoryPath(meeting),
                DictaMeeting.ScreenCapture.Storage.ScreenshotStorageService.DefaultFolderName);
            hasScreenshots = System.IO.Directory.Exists(dir) && System.IO.Directory.EnumerateFiles(dir).Any();
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(ex, "No se pudo comprobar la carpeta de capturas de {MeetingId}.", meeting.Id);
        }

        return new MeetingHistoryItemViewModel(meeting) { HasScreenshots = hasScreenshots };
    }

    private MeetingHistoryItemViewModel? FindHistoryItem(string meetingId) =>
        _allSavedMeetings.FirstOrDefault(m => m.Id == meetingId);

    /// <summary>Añade una reunión al principio de la lista (o la sustituye si ya estaba).</summary>
    private MeetingHistoryItemViewModel AddOrReplaceHistoryItem(Meeting meeting)
    {
        var item = CreateHistoryItem(meeting);
        var existing = FindHistoryItem(meeting.Id);
        if (existing != null)
        {
            _allSavedMeetings[_allSavedMeetings.IndexOf(existing)] = item;
        }
        else
        {
            _allSavedMeetings.Insert(0, item);
        }

        RefreshRecordingFlags();
        ApplyHistoryFilter();
        if (SelectedHistoricalMeeting?.Id == meeting.Id)
        {
            SelectedHistoricalMeeting = item;
        }
        return item;
    }

    private void RemoveHistoryItem(string meetingId)
    {
        var existing = FindHistoryItem(meetingId);
        if (existing == null) return;
        _allSavedMeetings.Remove(existing);
        ApplyHistoryFilter();
    }

    private void ApplyHistoryFilter()
    {
        var query = HistorySearchQuery?.Trim() ?? string.Empty;
        var visible = _allSavedMeetings.Where(m => m.Matches(query)).ToList();

        if (!visible.SequenceEqual(SavedMeetings))
        {
            SavedMeetings.Clear();
            foreach (var item in visible)
            {
                SavedMeetings.Add(item);
            }
        }

        OnPropertyChanged(nameof(HasNoMeetings));
        OnPropertyChanged(nameof(HasNoSearchResults));
        OnPropertyChanged(nameof(NoSearchResultsText));
    }

    /// <summary>Marca en la lista la reunión que se está grabando.</summary>
    private void RefreshRecordingFlags()
    {
        var recordingId = IsRecording ? _meetingService.CurrentMeeting?.Id : null;
        foreach (var item in _allSavedMeetings)
        {
            item.IsRecordingNow = recordingId != null && item.Id == recordingId;
        }
    }

    partial void OnSelectedHistoricalMeetingChanged(MeetingHistoryItemViewModel? value)
    {
        IsEditingHistoricalTitle = false;
        EditingHistoricalTitleText = string.Empty;

        // Seleccionar una reunión de la lista ya no la carga en la página de reunión (F4):
        // solo se abre con un clic explícito (OpenMeetingCommand)
        if (value != null)
        {
            value.RefreshStatus();
            SelectedHistoryActaMarkdown = value.Meeting.ActaMarkdown ?? string.Empty;
        }
        else
        {
            SelectedHistoryActaMarkdown = string.Empty;
        }
    }

    public void LoadMeetingIntoWorkspace(Meeting meeting)
    {
        if (meeting == null) return;

        // 1. Establecer en MeetingService como reunión abierta
        _meetingService.OpenMeeting(meeting);

        // 2. Establecer estado y metadatos
        CurrentState = meeting.State == MeetingState.Recording
            ? MeetingState.Recording
            : (meeting.State == MeetingState.Processing ? MeetingState.Processing : MeetingState.Completed);

        IsPostProcessing = _meetingProcessingService.IsProcessing && _meetingProcessingService.CurrentMeetingId == meeting.Id;
        if (IsPostProcessing)
        {
            var histItem = FindHistoryItem(meeting.Id);
            PostProcessingProgress = histItem?.Meeting.ProcessingProgress ?? 0.0;
            PostProcessingStatusText = histItem?.Meeting.ProcessingStatusText ?? "Procesando...";
            CanCancelPostProcessing = true;
        }

        MeetingTitle = meeting.Title;
        _isNewMeetingTitleCustomized = false;
        Organizer = meeting.Organizer ?? string.Empty;
        Company = meeting.Company ?? string.Empty;
        MeetingFolderPath = _repository.GetMeetingDirectoryPath(meeting);

        // 3. Duración
        DurationText = meeting.Duration.TotalHours >= 1
            ? $"{(int)meeting.Duration.TotalHours:D2}:{meeting.Duration.Minutes:D2}:{meeting.Duration.Seconds:D2}"
            : $"{meeting.Duration.Minutes:D2}:{meeting.Duration.Seconds:D2}";

        // 4. Participantes reales esperados
        RealParticipants.Clear();
        if (meeting.ExpectedParticipants != null)
        {
            foreach (var p in meeting.ExpectedParticipants)
            {
                if (!string.IsNullOrWhiteSpace(p) && !RealParticipants.Contains(p, StringComparer.OrdinalIgnoreCase))
                {
                    RealParticipants.Add(p);
                }
            }
        }

        // Agregar también participantes con nombre conocido no técnico
        foreach (var sp in meeting.Participants)
        {
            if (!string.IsNullOrWhiteSpace(sp.DisplayName) &&
                !sp.DisplayName.StartsWith("SPEAKER_", StringComparison.OrdinalIgnoreCase) &&
                !RealParticipants.Contains(sp.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                RealParticipants.Add(sp.DisplayName);
            }
        }

        // 5. Voces detectadas (Speakers)
        Participants.Clear();
        int colorIdx = 0;
        foreach (var sp in meeting.Participants)
        {
            var color = !string.IsNullOrWhiteSpace(sp.ColorHex) ? sp.ColorHex : SpeakerColors[colorIdx % SpeakerColors.Length];
            colorIdx++;

            var segmentsForSpeaker = meeting.Transcript
                .Where(s => string.Equals(s.SpeakerId, sp.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var speakerVm = new SpeakerViewModel(
                sp.Id,
                sp.DisplayName,
                color,
                onNameChanged: (id, liveName) =>
                {
                    foreach (var seg in TranscriptSegments.Where(s => string.Equals(s.SpeakerId, id, StringComparison.OrdinalIgnoreCase)))
                    {
                        seg.SpeakerDisplayName = liveName;
                    }
                    TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);
                },
                onNameCommitted: (id, finalName) =>
                {
                    meeting.UpdateSpeakerDisplayName(id, finalName);
                    _meetingService.UpdateSpeakerDisplayName(id, finalName);

                    // Si el nombre no estaba en RealParticipants y no es SPEAKER_XX, registrarlo
                    if (!string.IsNullOrWhiteSpace(finalName) &&
                        !finalName.StartsWith("SPEAKER_", StringComparison.OrdinalIgnoreCase) &&
                        !RealParticipants.Contains(finalName, StringComparer.OrdinalIgnoreCase))
                    {
                        RealParticipants.Add(finalName);
                        meeting.ExpectedParticipants ??= new();
                        if (!meeting.ExpectedParticipants.Contains(finalName, StringComparer.OrdinalIgnoreCase))
                        {
                            meeting.ExpectedParticipants.Add(finalName);
                        }
                    }

                    _repository.SaveMeetingAsync(meeting, CancellationToken.None).SafeFireAndForget(_logger, "WorkspaceSpeakerCommitted_SaveMeeting");
                    var histItem = FindHistoryItem(meeting.Id);
                    histItem?.RefreshStatus();
                },
                availableRealParticipants: RealParticipants);

            speakerVm.UtteranceCount = segmentsForSpeaker.Count;
            speakerVm.TotalSpeakingDuration = TimeSpan.FromSeconds(segmentsForSpeaker.Sum(s => s.Duration.TotalSeconds));
            Participants.Add(speakerVm);
        }

        // 6. Transcripción completa
        TranscriptSegments.Clear();
        foreach (var seg in meeting.Transcript)
        {
            var sp = meeting.Participants.FirstOrDefault(s => string.Equals(s.Id, seg.SpeakerId, StringComparison.OrdinalIgnoreCase));
            var color = sp?.ColorHex ?? "#0071E3";
            TranscriptSegments.Add(new TranscriptSegmentViewModel
            {
                Id = seg.Id,
                FormattedTime = seg.FormattedStartTime,
                StartTime = seg.StartTime,
                EndTime = seg.EndTime > seg.StartTime ? seg.EndTime : seg.StartTime + TimeSpan.FromSeconds(3),
                SpeakerId = seg.SpeakerId,
                SpeakerDisplayName = !string.IsNullOrWhiteSpace(sp?.DisplayName) ? sp.DisplayName : seg.SpeakerDisplayName,
                Text = seg.Text,
                ColorHex = color
            });
        }
        TranscriptSegmentViewModel.UpdateSpeakerInterventionHeaders(TranscriptSegments);

        // Configurar reproductor y sincronización si la reunión tiene audio grabado
        try
        {
            if (meeting.State == MeetingState.Completed && meeting.AudioFileExists() && !IsPostProcessing)
            {
                if (!string.Equals(_audioPlayerService.CurrentAudioFilePath, meeting.AudioFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    _audioPlayerService.Stop();
                    _audioPlayerService.Close();
                    _audioPlayerService.Load(meeting.AudioFilePath, meeting.Duration);
                }
                _transcriptAudioSyncService.SetSegments(TranscriptSegments);
            }
            else
            {
                _audioPlayerService.Stop();
                _audioPlayerService.Close();
                _transcriptAudioSyncService.Clear();
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Fallo no crítico al configurar el reproductor de audio.");
        }

        // Línea de tiempo de revisión: capturas, marcas en la transcripción y franja de voces
        try
        {
            LoadReviewTimeline(meeting);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Fallo no crítico al cargar las capturas de la reunión.");
        }

        // 7. Resumen
        LiveSummaryCards.Clear();
        if (meeting.SummarySegments != null && meeting.SummarySegments.Count > 0)
        {
            foreach (var seg in meeting.SummarySegments)
            {
                LiveSummaryCards.Add(new LiveSummaryCardViewModel
                {
                    Id = seg.Id,
                    FormattedTimeRange = !string.IsNullOrWhiteSpace(seg.FormattedTimeRange)
                        ? seg.FormattedTimeRange
                        : $"{seg.StartTime:mm\\:ss} - {seg.EndTime:mm\\:ss}",
                    Text = seg.Text,
                    RelativeTimeString = string.Empty,
                    Timestamp = seg.Timestamp
                });
            }
        }
        else if (!string.IsNullOrWhiteSpace(meeting.SummaryText))
        {
            LiveSummaryCards.Add(new LiveSummaryCardViewModel
            {
                FormattedTimeRange = "Resumen de la sesión",
                Text = meeting.SummaryText,
                RelativeTimeString = string.Empty
            });
        }

        // 8. Acta (Historial de versiones y estado)
        UpdateAvailableActaVersions(meeting);
        IsActaEditMode = false;
        if (HasGeneratedActa && LiveSummaryCards.Count == 0)
        {
            WorkspaceRightTab = 1;
        }

        // 9. Actualizar notificaciones del workspace
        RefreshWorkspaceState();
    }

    [RelayCommand]
    public async Task OpenMeetingAsync(MeetingHistoryItemViewModel? item = null)
    {
        var targetItem = item ?? SelectedHistoricalMeeting;
        if (targetItem == null) return;

        if (IsRecording || IsStartingMeeting)
        {
            var stopFirst = Confirm(
                Loc("Common_Active_Recording_Title"),
                Loc("Common_Active_Recording_Msg"),
                Loc("Confirm_StopAndOpen"),
                Loc("Confirm_KeepRecording"));

            if (!stopFirst) return;
            await StopMeetingAsync();
        }

        using var op = CrashDiagnosticTracker.BeginOperation("History_OpenMeeting", targetItem.Id);

        try
        {
            var freshMeeting = await _repository.GetMeetingAsync(targetItem.Id) ?? targetItem.Meeting;
            freshMeeting.SyncParticipantsFromTranscript();

            LoadMeetingIntoWorkspace(freshMeeting);

            // Cambiar a la pestaña principal "Reunión"
            SelectedNavigationTab = MeetingPageTab;
            StatusMessage = $"Reunión '{freshMeeting.Title}' abierta en el espacio de trabajo.";
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error al abrir la reunión {MeetingId} en el espacio de trabajo.", targetItem.Id);
            CrashDiagnosticTracker.RecordCrashReport(ex, $"MainViewModel.OpenMeetingAsync ({targetItem.Id})", isTerminating: false);
            NotifyProblem(Loc("Msg_Banner_Open_Meeting_Failed"), ex.Message);
        }
    }

    public void RefreshWorkspaceState()
    {
        OnPropertyChanged(nameof(CurrentOpenMeeting));
        OnPropertyChanged(nameof(IsOpenMeetingCompleted));
        OnPropertyChanged(nameof(IsPreparedNewMeeting));
        OnPropertyChanged(nameof(CanReprocessMeeting));
        OnPropertyChanged(nameof(CanEditMeetingTitle));
        OnPropertyChanged(nameof(OpenMeetingSubtitle));
        OnPropertyChanged(nameof(OpenMeetingAudioStatusText));
        OnPropertyChanged(nameof(HasCurrentMeeting));
        OnPropertyChanged(nameof(CanOpenMeetingFolder));
        OnPropertyChanged(nameof(CanExportMeeting));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsRecording));
        OnPropertyChanged(nameof(IsProcessing));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(CanStartMeeting));
        OnPropertyChanged(nameof(CanStopMeeting));
        OnPropertyChanged(nameof(PrepStatusTitle));
        OnPropertyChanged(nameof(PrepStatusSubtitle));
        OnPropertyChanged(nameof(TranscriptHeaderTitle));
        OnPropertyChanged(nameof(SummaryHeaderTitle));
        OnPropertyChanged(nameof(TranscriptHeaderSubtitle));
        OnPropertyChanged(nameof(TotalParticipantsCount));
        OnPropertyChanged(nameof(ParticipantsSummaryText));
        OnPropertyChanged(nameof(MicrophoneSummary));
        OnPropertyChanged(nameof(SystemAudioSummary));
        OnPropertyChanged(nameof(LiveModelSummary));
        OnPropertyChanged(nameof(HasPlayerAudio));
        OnPropertyChanged(nameof(IsAudioPlaying));
        OnPropertyChanged(nameof(AudioPosition));
        OnPropertyChanged(nameof(AudioDuration));
        OnPropertyChanged(nameof(AudioPositionText));
        OnPropertyChanged(nameof(AudioSliderMaximum));
        OnPropertyChanged(nameof(AudioSliderValue));
        OnPropertyChanged(nameof(AudioVolume));
        OnPropertyChanged(nameof(IsAudioMuted));
        OnPropertyChanged(nameof(AudioVolumeToolTip));
        OnPropertyChanged(nameof(AudioPlayPauseButtonToolTip));
        SyncPreparationAudioMonitoring();
    }

    private void UpdateHistoricalSpeakerDisplayName(string speakerId, string newDisplayName)
    {
        if (SelectedHistoricalMeeting == null) return;

        var meeting = SelectedHistoricalMeeting.Meeting;
        meeting.UpdateSpeakerDisplayName(speakerId, newDisplayName);

        // Sincronizar el ViewModel del speaker correspondiente si no coincide
        var spVm = HistoricalParticipants.FirstOrDefault(p => string.Equals(p.Id, speakerId, StringComparison.OrdinalIgnoreCase));
        if (spVm != null && spVm.DisplayName != newDisplayName)
        {
            spVm.DisplayName = newDisplayName;
        }

        // Si el nombre no estaba en HistoricalRealParticipants y no es SPEAKER_XX, registrarlo
        if (!string.IsNullOrWhiteSpace(newDisplayName) &&
            !newDisplayName.StartsWith("SPEAKER_", StringComparison.OrdinalIgnoreCase) &&
            !HistoricalRealParticipants.Contains(newDisplayName, StringComparer.OrdinalIgnoreCase))
        {
            HistoricalRealParticipants.Add(newDisplayName);
            if (!meeting.ExpectedParticipants.Contains(newDisplayName, StringComparer.OrdinalIgnoreCase))
            {
                meeting.ExpectedParticipants.Add(newDisplayName);
            }
        }

        _repository.SaveMeetingAsync(meeting, CancellationToken.None).SafeFireAndForget(_logger, "UpdateHistoricalSpeaker_SaveMeeting");
        SelectedHistoricalMeeting.RefreshStatus();
    }

    [RelayCommand]
    private async Task RefreshHistoryAsync()
    {
        await LoadSavedMeetingsAsync();
    }

    [RelayCommand]
    private void OpenHistoricalMeetingFolder(MeetingHistoryItemViewModel? item = null)
    {
        var target = item ?? SelectedHistoricalMeeting;
        if (target == null) return;
        var dir = _repository.GetMeetingDirectoryPath(target.Meeting);
        if (System.IO.Directory.Exists(dir))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true
            });
        }
        else
        {
            NotifyWarning(LocFmt("Msg_Meeting_Folder_NotExists", dir));
        }
    }

    [RelayCommand]
    private void ExportHistoricalMarkdown(MeetingHistoryItemViewModel? item = null)
    {
        var target = item ?? SelectedHistoricalMeeting;
        if (target == null) return;
        var baseName = _repository.GetMeetingFileBaseName(target.Meeting);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_transcript.md",
            Filter = "Documento Markdown (*.md)|*.md|Todos los archivos (*.*)|*.*",
            Title = "Exportar Transcripción Histórica"
        };
        if (dialog.ShowDialog() == true)
        {
            System.IO.File.WriteAllText(dialog.FileName, _documentExporter.ExportToMarkdown(target.Meeting));
            Notify($"Transcripción exportada a: {dialog.FileName}");
        }
    }

    [RelayCommand]
    private void ExportHistoricalPlainText(MeetingHistoryItemViewModel? item = null)
    {
        var target = item ?? SelectedHistoricalMeeting;
        if (target == null) return;
        var baseName = _repository.GetMeetingFileBaseName(target.Meeting);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_transcript.txt",
            Filter = "Texto Plano (*.txt)|*.txt|Todos los archivos (*.*)|*.*",
            Title = "Exportar Transcripción en Texto Plano"
        };
        if (dialog.ShowDialog() == true)
        {
            System.IO.File.WriteAllText(dialog.FileName, _documentExporter.ExportToPlainText(target.Meeting));
            Notify($"Transcripción exportada a: {dialog.FileName}");
        }
    }

    [RelayCommand]
    private void ExportHistoricalJson(MeetingHistoryItemViewModel? item = null)
    {
        var target = item ?? SelectedHistoricalMeeting;
        if (target == null) return;
        var baseName = _repository.GetMeetingFileBaseName(target.Meeting);
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"{baseName}_meeting.json",
            Filter = "Archivo JSON (*.json)|*.json|Todos los archivos (*.*)|*.*",
            Title = "Exportar Sesión Completa en JSON"
        };
        if (dialog.ShowDialog() == true)
        {
            System.IO.File.WriteAllText(dialog.FileName, _documentExporter.ExportToJson(target.Meeting));
            Notify($"Archivo JSON exportado a: {dialog.FileName}");
        }
    }

    #endregion
}
