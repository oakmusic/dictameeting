using System.Collections.Concurrent;
using System.IO;
using DictaMeeting.App.Diagnostics;
using DictaMeeting.Diarization.Interfaces;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Interfaces;
using DictaMeeting.Meetings.Models;
using DictaMeeting.Transcription.Interfaces;
using DictaMeeting.Transcription.Models;
using Microsoft.Extensions.Logging;

namespace DictaMeeting.App.Services;

public class MeetingProcessingService : IMeetingProcessingService
{
    private readonly IMeetingRepository _repository;
    private readonly ITranscriptionService _transcriptionService;
    private readonly IModelManager _modelManager;
    private readonly ISpeakerDiarizationService _diarizationService;
    private readonly ISpeakerTranscriptAligner _speakerAligner;
    private readonly IPunctuationService _punctuationService;
    private readonly IMemoryPressureMonitor? _memoryPressureMonitor;
    private readonly ILogger<MeetingProcessingService>? _logger;

    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _cancellationSources = new();

    private volatile bool _isProcessing;
    private string? _currentMeetingId;
    private double _currentProgress;
    private string _currentStatusText = string.Empty;

    public bool IsProcessing => _isProcessing;
    public string? CurrentMeetingId => _currentMeetingId;
    public double CurrentProgress => _currentProgress;
    public string CurrentStatusText => _currentStatusText;

    public event EventHandler<MeetingProcessingProgressEventArgs>? ProgressChanged;
    public event EventHandler<MeetingProcessingCompletedEventArgs>? ProcessingCompleted;

    public Task? CurrentProcessingTask { get; private set; }

    public MeetingProcessingService(
        IMeetingRepository repository,
        ITranscriptionService transcriptionService,
        IModelManager modelManager,
        ISpeakerDiarizationService diarizationService,
        ISpeakerTranscriptAligner speakerAligner,
        IPunctuationService? punctuationService = null,
        IMemoryPressureMonitor? memoryPressureMonitor = null,
        ILogger<MeetingProcessingService>? logger = null)
    {
        _repository = repository;
        _transcriptionService = transcriptionService;
        _modelManager = modelManager;
        _diarizationService = diarizationService;
        _speakerAligner = speakerAligner;
        _punctuationService = punctuationService ?? new DictaMeeting.Transcription.Services.Punctuation.OnnxPunctuationService();
        _memoryPressureMonitor = memoryPressureMonitor;
        _logger = logger;
    }

    public Task EnqueueOrProcessAsync(
        string meetingId,
        string? targetModel = null,
        ProcessingMode mode = ProcessingMode.TranscriptionAndDiarization,
        CancellationToken cancellationToken = default)
    {
        var task = ProcessMeetingInternalAsync(meetingId, targetModel, mode, cancellationToken);
        CurrentProcessingTask = task;
        return task;
    }

    private async Task ProcessMeetingInternalAsync(
        string meetingId,
        string? targetModel,
        ProcessingMode mode,
        CancellationToken callerCancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(callerCancellationToken);
        _cancellationSources[meetingId] = cts;

        ProcessingStatus finalStatus = ProcessingStatus.Error;
        string? finalError = null;

        // Mientras no se hayan reasignado las voces (diarización), los nombres que el usuario ponga a las voces
        // durante el procesamiento se pueden aplicar por ID. Después, los IDs pueden haber cambiado.
        bool speakersRealigned = false;

        using var op = CrashDiagnosticTracker.BeginOperation("Meeting_BackgroundProcessing", meetingId);
        try
        {
            await _semaphore.WaitAsync(cts.Token);
            _isProcessing = true;
            _currentMeetingId = meetingId;
            _currentProgress = 0.05;
            _currentStatusText = "Iniciando procesamiento en segundo plano...";
            ReportProgress(meetingId, 0.05, _currentStatusText);

            var meeting = await _repository.GetMeetingAsync(meetingId, cts.Token);
            if (meeting == null)
            {
                throw new InvalidOperationException($"Reunión no encontrada: {meetingId}");
            }

            if (string.IsNullOrWhiteSpace(meeting.AudioFilePath) || !File.Exists(meeting.AudioFilePath))
            {
                meeting.ProcessingStatus = ProcessingStatus.Error;
                meeting.ProcessingError = "No se encontró el archivo de audio guardado en disco.";
                meeting.ProcessingStatusText = "Error: Falta el archivo de audio grabado.";
                await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);
                finalStatus = ProcessingStatus.Error;
                finalError = meeting.ProcessingError;
                return;
            }

            // Validar requerimientos para el modo solicitado
            if (mode == ProcessingMode.DiarizationOnly)
            {
                if (meeting.Transcript == null || meeting.Transcript.Count == 0)
                {
                    meeting.ProcessingStatus = ProcessingStatus.Error;
                    meeting.DiarizationStatus = DiarizationStatus.Error;
                    meeting.DiarizationError = "No se puede ejecutar solo diarización porque la reunión no tiene una transcripción previa.";
                    meeting.ProcessingStatusText = "Error: Falta transcripción previa para diarizar.";
                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);
                    finalStatus = ProcessingStatus.Error;
                    finalError = meeting.DiarizationError;
                    return;
                }
            }

            // 1. Guardar persistentemente estado Processing
            meeting.ProcessingStatus = ProcessingStatus.Processing;
            meeting.ProcessingProgress = 0.05;
            meeting.ProcessingError = null;

            if (mode == ProcessingMode.TranscriptionOnly)
            {
                meeting.TranscriptionStatus = TranscriptionStatus.Transcribing;
                meeting.TranscriptionError = null;
                meeting.ProcessingStatusText = "Transcribiendo audio...";
            }
            else if (mode == ProcessingMode.DiarizationOnly)
            {
                meeting.DiarizationStatus = DiarizationStatus.Diarizing;
                meeting.DiarizationError = null;
                meeting.ProcessingStatusText = "Diarizando interlocutores...";
            }
            else // TranscriptionAndDiarization
            {
                meeting.TranscriptionStatus = TranscriptionStatus.Transcribing;
                meeting.TranscriptionError = null;
                meeting.DiarizationStatus = DiarizationStatus.Pending;
                meeting.DiarizationError = null;
                meeting.ProcessingStatusText = "Procesando transcripción y diarización...";
            }

            if (!string.IsNullOrWhiteSpace(targetModel))
            {
                meeting.ProcessingModel = targetModel;
            }
            await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, cts.Token);

            List<TranscriptSegment> finalSegments = new();

            // =========================================================================
            // FASE 1: TRANSCRIPCIÓN ASR (si el modo lo incluye)
            // =========================================================================
            if (mode == ProcessingMode.TranscriptionOnly || mode == ProcessingMode.TranscriptionAndDiarization)
            {
                // Determinar modelo de transcripción definitivo
                ModelSize modelSizeToUse = ModelSize.Qwen3_17B;
                if (!string.IsNullOrWhiteSpace(meeting.ProcessingModel) &&
                    Enum.TryParse<ModelSize>(meeting.ProcessingModel, true, out var parsedSize))
                {
                    modelSizeToUse = parsedSize;
                }
                else
                {
                    var hw = await _modelManager.DetectHardwareAsync();
                    var rec = hw.RecommendedFinalModel;
                    var avail = _modelManager.GetAvailableModels();
                    var recInfo = avail.FirstOrDefault(m => m.Size == rec);
                    if (recInfo != null && recInfo.IsDownloaded)
                    {
                        modelSizeToUse = rec;
                    }
                    else
                    {
                        var downloaded = avail.FirstOrDefault(m => m.IsDownloaded && m.Size == ModelSize.Qwen3_06B)
                                         ?? avail.FirstOrDefault(m => m.IsDownloaded);
                        modelSizeToUse = downloaded?.Size ?? rec;
                    }
                    meeting.ProcessingModel = modelSizeToUse.ToString();
                }

                // Verificación de disponibilidad del modelo (nunca se descarga automáticamente)
                var available = _modelManager.GetAvailableModels();
                var modelInfo = available.FirstOrDefault(m => m.Size == modelSizeToUse);
                if (modelInfo == null || !modelInfo.IsDownloaded)
                {
                    var altModel = available.FirstOrDefault(m => m.IsDownloaded);
                    string altText = altModel != null
                        ? $" Puede transcribir utilizando el modelo disponible '{altModel.Name}' o descargar '{modelSizeToUse}' manualmente desde Ajustes."
                        : " Descargue un modelo ASR desde la gestión de modelos para poder transcribir.";

                    meeting.TranscriptionStatus = TranscriptionStatus.Error;
                    meeting.ProcessingStatus = ProcessingStatus.Error;
                    meeting.ProcessingError = $"El modelo de transcripción '{modelSizeToUse}' no está instalado.{altText}";
                    meeting.ProcessingStatusText = $"Falta el modelo de transcripción '{modelSizeToUse}'.";
                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);

                    _currentStatusText = meeting.ProcessingStatusText;
                    ReportProgress(meetingId, 0.0, _currentStatusText);
                    finalStatus = ProcessingStatus.Error;
                    finalError = meeting.ProcessingError;
                    return;
                }

                cts.Token.ThrowIfCancellationRequested();

                // Transcripción ASR de alta fidelidad desde archivo guardado
                double asrStart = mode == ProcessingMode.TranscriptionOnly ? 0.10 : 0.15;
                double asrSpan = mode == ProcessingMode.TranscriptionOnly ? 0.80 : 0.35;

                _currentStatusText = $"Ejecutando transcripción definitiva ({modelSizeToUse})...";
                ReportProgress(meetingId, asrStart, _currentStatusText);

                var asrProgress = new Progress<double>(p =>
                {
                    var progress = asrStart + (p * asrSpan);
                    ReportProgress(meetingId, progress, $"Transcripción definitiva ({modelSizeToUse}): {(int)(p * 100)}%");
                });

                var languageMode = LanguageMode.Spanish;
                if (!string.IsNullOrWhiteSpace(meeting.Language))
                {
                    if (Enum.TryParse<LanguageMode>(meeting.Language, true, out var parsedMode))
                    {
                        languageMode = parsedMode;
                    }
                    else if (meeting.Language.StartsWith("es", StringComparison.OrdinalIgnoreCase) ||
                             meeting.Language.IndexOf("español", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             meeting.Language.IndexOf("spanish", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        languageMode = LanguageMode.Spanish;
                    }
                    else if (meeting.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ||
                             meeting.Language.IndexOf("inglés", StringComparison.OrdinalIgnoreCase) >= 0 ||
                             meeting.Language.IndexOf("english", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        languageMode = LanguageMode.English;
                    }
                    else if (meeting.Language.IndexOf("auto", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        languageMode = LanguageMode.Auto;
                    }
                }

                finalSegments = (await _transcriptionService.TranscribeAudioFileAsync(
                    meeting.AudioFilePath,
                    modelSizeToUse,
                    languageMode,
                    asrProgress,
                    cts.Token)).ToList();

                cts.Token.ThrowIfCancellationRequested();

                // Guardar transcripción inmediatamente a disco para asegurar su persistencia
                meeting.Transcript.Clear();
                meeting.Transcript.AddRange(finalSegments);
                meeting.TranscriptionStatus = TranscriptionStatus.Completed;
                meeting.TranscriptionError = null;

                if (mode == ProcessingMode.TranscriptionOnly)
                {
                    // Si solo se transcribió, opcionalmente restaurar puntuación y finalizar
                    if (_punctuationService.IsEnabled)
                    {
                        _currentStatusText = "Restaurando puntuación y capitalización...";
                        ReportProgress(meetingId, 0.92, _currentStatusText);
                        var punctuated = await _punctuationService.RestorePunctuationAsync(
                            meeting.Transcript,
                            new Progress<double>(p => ReportProgress(meetingId, 0.92 + (p * 0.06), $"Restaurando puntuación: {(int)(p * 100)}%")),
                            cts.Token);

                        if (punctuated.Count > 0)
                        {
                            meeting.Transcript.Clear();
                            meeting.Transcript.AddRange(punctuated);
                        }
                    }

                    meeting.ProcessingStatus = ProcessingStatus.Completed;
                    meeting.ProcessingProgress = 1.0;
                    meeting.ProcessingStatusText = "Transcripción completada con éxito.";
                    meeting.ProcessingError = null;
                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);

                    _currentStatusText = "Transcripción completada con éxito.";
                    ReportProgress(meetingId, 1.0, _currentStatusText);
                    finalStatus = ProcessingStatus.Completed;
                    return;
                }
                else
                {
                    // En modo combinado, guardar la transcripción completada antes de iniciar la diarización
                    meeting.ProcessingProgress = 0.50;
                    meeting.ProcessingStatusText = "Transcripción completada. Iniciando diarización...";
                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, cts.Token);

                    // Descarga adaptativa: liberar modelo ASR antes de cargar el pipeline de diarización
                    // para evitar solapar dos modelos de IA pesados en memoria RAM simultáneamente
                    _logger?.LogInformation("[AdaptiveMemory] Liberando modelo ASR antes de iniciar diarización para minimizar el consumo simultáneo de RAM.");
                    _transcriptionService.UnloadModel();
                }
            }

            // =========================================================================
            // FASE 2: DIARIZACIÓN ACÚSTICA (si el modo lo incluye)
            // =========================================================================
            if (mode == ProcessingMode.DiarizationOnly || mode == ProcessingMode.TranscriptionAndDiarization)
            {
                try
                {
                    meeting.DiarizationStatus = DiarizationStatus.Diarizing;
                    meeting.DiarizationError = null;
                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, cts.Token);

                    double diaStart = mode == ProcessingMode.DiarizationOnly ? 0.10 : 0.52;
                    double diaSpan = mode == ProcessingMode.DiarizationOnly ? 0.80 : 0.40;

                    if (!_modelManager.IsDiarizationModelDownloaded())
                    {
                        if (mode == ProcessingMode.DiarizationOnly)
                        {
                            meeting.DiarizationStatus = DiarizationStatus.Error;
                            meeting.ProcessingStatus = ProcessingStatus.Error;
                            meeting.DiarizationError = "El modelo de diarización PyAnnote no está instalado. Descárguelo manualmente desde Ajustes.";
                            meeting.ProcessingStatusText = "Error: Falta el modelo de diarización.";
                            await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);

                            _currentStatusText = meeting.ProcessingStatusText;
                            ReportProgress(meetingId, 0.0, _currentStatusText);
                            finalStatus = ProcessingStatus.Error;
                            finalError = meeting.DiarizationError;
                            return;
                        }
                        else
                        {
                            _logger?.LogInformation("El modelo de diarización PyAnnote no está instalado. Omitiendo etapa de diarización y preservando la transcripción completa.");
                            meeting.DiarizationStatus = DiarizationStatus.None;
                            meeting.DiarizationError = "Diarización omitida: el modelo de diarización no está instalado.";
                            meeting.ProcessingStatus = ProcessingStatus.Completed;
                            meeting.ProcessingProgress = 1.0;
                            meeting.ProcessingStatusText = "Transcripción completada con éxito. Diarización omitida (falta modelo de diarización).";
                            meeting.ProcessingError = null;

                            await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);

                            _currentStatusText = meeting.ProcessingStatusText;
                            ReportProgress(meetingId, 1.0, _currentStatusText);
                            finalStatus = ProcessingStatus.Completed;
                            return;
                        }
                    }

                    cts.Token.ThrowIfCancellationRequested();

                    _currentStatusText = "Ejecutando diarización definitiva de interlocutores...";
                    ReportProgress(meetingId, diaStart + 0.05, _currentStatusText);

                    var diarizationProgress = new Progress<double>(p =>
                    {
                        var progress = diaStart + 0.05 + (p * (diaSpan - 0.05));
                        ReportProgress(meetingId, progress, $"Diarización definitiva: {(int)(p * 100)}%");
                    });

                    var diarizationResult = await _diarizationService.DiarizeAudioFileAsync(
                        meeting.AudioFilePath,
                        options: null,
                        diarizationProgress,
                        cts.Token);

                    cts.Token.ThrowIfCancellationRequested();

                    // Reconciliación y preservación de nombres de participantes
                    _currentStatusText = "Reconciliando participantes y nombres asignados...";
                    ReportProgress(meetingId, 0.95, _currentStatusText);

                    bool preserveExistingSegments = (mode == ProcessingMode.DiarizationOnly);

                    // Los nombres puestos a las voces mientras se procesaba deben llegar a la reconciliación
                    await MergeLatestUserEditsAsync(meeting, includeSpeakerNames: true);

                    var baseSegments = meeting.Transcript.Count > 0 ? meeting.Transcript : finalSegments;

                    var reconciled = _speakerAligner.Align(
                        baseSegments,
                        diarizationResult,
                        meeting.Participants,
                        preserveExistingSegments: preserveExistingSegments,
                        existingCentroids: meeting.SpeakerCentroids);
                    speakersRealigned = true;

                    if (preserveExistingSegments)
                    {
                        // En modo Solo Diarización, actualizar únicamente SpeakerId y SpeakerDisplayName sin alterar texto ni timestamps
                        for (int i = 0; i < meeting.Transcript.Count && i < reconciled.ReconciledSegments.Count; i++)
                        {
                            meeting.Transcript[i].SpeakerId = reconciled.ReconciledSegments[i].SpeakerId;
                            meeting.Transcript[i].SpeakerDisplayName = reconciled.ReconciledSegments[i].SpeakerDisplayName;
                        }
                    }
                    else
                    {
                        var candidateSegments = reconciled.ReconciledSegments.Count > 0 ? reconciled.ReconciledSegments : baseSegments;

                        if (_punctuationService.IsEnabled)
                        {
                            _currentStatusText = "Restaurando puntuación y capitalización...";
                            ReportProgress(meetingId, 0.97, _currentStatusText);
                            var punctuated = await _punctuationService.RestorePunctuationAsync(candidateSegments, null, cts.Token);
                            if (punctuated.Count > 0)
                            {
                                candidateSegments = punctuated;
                            }
                        }

                        meeting.Transcript.Clear();
                        meeting.Transcript.AddRange(candidateSegments);
                    }

                    // Guardar los nuevos centroides para futuras re-identificaciones
                    if (diarizationResult.SpeakerCentroids != null && diarizationResult.SpeakerCentroids.Count > 0)
                    {
                        meeting.SpeakerCentroids = diarizationResult.SpeakerCentroids.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
                    }

                    // Sincronizar interlocutores detectados en la transcripción con la lista de participantes
                    meeting.SyncParticipantsFromTranscript();

                    meeting.DiarizationStatus = DiarizationStatus.Completed;
                    meeting.DiarizationError = null;
                    meeting.ProcessingStatus = ProcessingStatus.Completed;
                    meeting.ProcessingProgress = 1.0;
                    meeting.ProcessingStatusText = "Procesamiento completado con éxito.";
                    meeting.ProcessingError = null;

                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);

                    // Descargar pipeline de diarización al concluir para liberar memoria inmediatamente
                    _logger?.LogInformation("[AdaptiveMemory] Liberando pipeline de diarización al finalizar el procesamiento.");
                    _diarizationService.UnloadPipeline();

                    _currentStatusText = "Procesamiento completado con éxito.";
                    ReportProgress(meetingId, 1.0, _currentStatusText);
                    finalStatus = ProcessingStatus.Completed;
                }
                catch (Exception ex) when (mode == ProcessingMode.TranscriptionAndDiarization)
                {
                    _logger?.LogError(ex, "Error durante la etapa de diarización de la reunión {Id}. La transcripción previa queda preservada.", meetingId);
                    meeting.DiarizationStatus = DiarizationStatus.Error;
                    meeting.DiarizationError = ex.Message;
                    meeting.ProcessingStatus = ProcessingStatus.Error;
                    meeting.ProcessingStatusText = $"Transcripción completada con éxito, pero la diarización falló: {ex.Message}";
                    await SaveKeepingUserEditsAsync(meeting, !speakersRealigned, CancellationToken.None);
                    finalStatus = ProcessingStatus.Error;
                    finalError = ex.Message;
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger?.LogInformation("Procesamiento de reunión {Id} cancelado por el usuario.", meetingId);
            try
            {
                var meeting = await _repository.GetMeetingAsync(meetingId);
                if (meeting != null)
                {
                    meeting.ProcessingStatus = ProcessingStatus.Cancelled;
                    meeting.ProcessingStatusText = "Procesamiento cancelado por el usuario.";
                    await _repository.SaveMeetingAsync(meeting, CancellationToken.None);
                }
            }
            catch { }
            finalStatus = ProcessingStatus.Cancelled;
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error durante el procesamiento en segundo plano de la reunión {Id}.", meetingId);
            CrashDiagnosticTracker.RecordCrashReport(ex, $"MeetingProcessingService ({meetingId})", isTerminating: false);
            try
            {
                var meeting = await _repository.GetMeetingAsync(meetingId);
                if (meeting != null)
                {
                    meeting.ProcessingStatus = ProcessingStatus.Error;
                    meeting.ProcessingError = ex.Message;
                    meeting.ProcessingStatusText = $"Error: {ex.Message}";
                    await _repository.SaveMeetingAsync(meeting, CancellationToken.None);
                }
            }
            catch { }
            finalStatus = ProcessingStatus.Error;
            finalError = ex.Message;
        }
        finally
        {
            // Garantizar la liberación de modelos residentes si no hay otra reunión procesándose
            try
            {
                if (_memoryPressureMonitor?.ShouldUnloadInactiveModels() != false)
                {
                    _diarizationService.UnloadPipeline();
                    _transcriptionService.UnloadModel();
                }
            }
            catch { }

            _cancellationSources.TryRemove(meetingId, out _);
            _isProcessing = false;
            _currentMeetingId = null;
            _semaphore.Release();
            OnProcessingCompleted(meetingId, finalStatus, finalError);
        }
    }

    /// <summary>
    /// Guarda la copia de trabajo del procesamiento sin pisar lo que el usuario haya editado mientras tanto
    /// (título, participantes, actas y, si aún aplica, nombres de voces).
    /// </summary>
    private async Task SaveKeepingUserEditsAsync(Meeting meeting, bool includeSpeakerNames, CancellationToken cancellationToken)
    {
        await MergeLatestUserEditsAsync(meeting, includeSpeakerNames);
        await _repository.SaveMeetingAsync(meeting, cancellationToken);
    }

    private async Task MergeLatestUserEditsAsync(Meeting meeting, bool includeSpeakerNames)
    {
        try
        {
            var latest = await _repository.GetMeetingAsync(meeting.Id, CancellationToken.None);
            if (latest == null)
            {
                return;
            }

            meeting.ApplyUserEditsFrom(latest);
            if (includeSpeakerNames)
            {
                meeting.ApplySpeakerNamesFrom(latest);
            }
        }
        catch (Exception ex)
        {
            // Si no se puede releer, se guarda la copia de trabajo tal cual (comportamiento anterior)
            _logger?.LogWarning(ex, "No se pudieron releer las ediciones del usuario de la reunión {Id} antes de guardar.", meeting.Id);
        }
    }

    public Task CancelProcessingAsync(string meetingId)
    {
        if (_cancellationSources.TryGetValue(meetingId, out var cts))
        {
            cts.Cancel();
            _logger?.LogInformation("Señal de cancelación enviada para reunión {Id}.", meetingId);
        }
        return Task.CompletedTask;
    }

    public async Task RecoverInterruptedJobsAsync(CancellationToken cancellationToken = default)
    {
        using var op = CrashDiagnosticTracker.BeginOperation("Startup_RecoverInterruptedJobs");
        try
        {
            var meetings = await _repository.GetAllMeetingsAsync(cancellationToken);
            foreach (var meeting in meetings)
            {
                bool modified = false;

                if (meeting.TranscriptionStatus == TranscriptionStatus.Transcribing)
                {
                    meeting.TranscriptionStatus = TranscriptionStatus.None;
                    meeting.ProcessingStatus = ProcessingStatus.Pending;
                    meeting.ProcessingStatusText = "Transcripción pendiente (interrumpida).";
                    modified = true;
                }

                if (meeting.DiarizationStatus == DiarizationStatus.Diarizing)
                {
                    meeting.DiarizationStatus = DiarizationStatus.Pending;
                    meeting.ProcessingStatus = ProcessingStatus.Pending;
                    meeting.ProcessingStatusText = "Diarización pendiente (interrumpida).";
                    modified = true;
                }

                if (meeting.ProcessingStatus == ProcessingStatus.Processing && !modified)
                {
                    meeting.ProcessingStatus = ProcessingStatus.Pending;
                    meeting.ProcessingStatusText = "Procesamiento pendiente (interrumpido).";
                    modified = true;
                }

                if (modified)
                {
                    await _repository.SaveMeetingAsync(meeting, cancellationToken);
                    _logger?.LogInformation("Reunión {Id} recuperada a estado Pending tras interrupción previa.", meeting.Id);
                    CrashDiagnosticTracker.AddBreadcrumb($"[Recuperación] Reunión {meeting.Id} restablecida tras interrupción.");
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Error al recuperar reuniones pendientes o interrumpidas.");
            CrashDiagnosticTracker.AddBreadcrumb($"[Error en RecoverInterruptedJobsAsync] {ex.Message}");
        }
    }

    private void ReportProgress(string meetingId, double progress, string statusText)
    {
        _currentProgress = progress;
        _currentStatusText = statusText;
        ProgressChanged?.Invoke(this, new MeetingProcessingProgressEventArgs(meetingId, progress, statusText));
    }

    private void OnProcessingCompleted(string meetingId, ProcessingStatus status, string? errorMessage = null)
    {
        ProcessingCompleted?.Invoke(this, new MeetingProcessingCompletedEventArgs(meetingId, status, errorMessage));
    }
}
