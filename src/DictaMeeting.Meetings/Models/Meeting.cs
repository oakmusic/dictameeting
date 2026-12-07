using DictaMeeting.Meetings.Enums;

namespace DictaMeeting.Meetings.Models;

/// <summary>
/// Modelo de dominio que representa una sesión completa de reunión.
/// </summary>
public class Meeting
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Nueva Reunión";
    public string Organizer { get; set; } = string.Empty;
    public string Company { get; set; } = string.Empty;

    /// <summary>
    /// Nombre de la carpeta de la reunión en disco. Se fija la primera vez que se calcula (o al leerla del disco)
    /// para que cambiar el título no cree una carpeta nueva. No se serializa: el disco es la fuente de verdad.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? StorageFolderName { get; set; }

    /// <summary>
    /// Prefijo de los archivos de la reunión (p. ej. "Titulo_2026-12-06_09-35"). Estable por el mismo motivo.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? StorageFileBaseName { get; set; }

    public DateTime Date { get; set; } = DateTime.Now;
    public DateTimeOffset? StartTime { get; set; }
    public DateTimeOffset? EndTime { get; set; }
    public TimeSpan Duration => EndTime.HasValue && StartTime.HasValue && EndTime >= StartTime
        ? EndTime.Value - StartTime.Value
        : TimeSpan.Zero;

    public MeetingState State { get; set; } = MeetingState.Idle;
    public ProcessingStatus ProcessingStatus { get; set; } = ProcessingStatus.Completed;
    public string? ProcessingStatusText { get; set; }
    public string? ProcessingModel { get; set; }
    public string? ProcessingError { get; set; }
    public double ProcessingProgress { get; set; }

    /// <summary>
    /// Estado independiente del proceso de transcripción ASR.
    /// </summary>
    public TranscriptionStatus TranscriptionStatus { get; set; } = TranscriptionStatus.None;

    /// <summary>
    /// Mensaje de error si la transcripción ASR falló.
    /// </summary>
    public string? TranscriptionError { get; set; }

    /// <summary>
    /// Estado independiente del proceso de diarización acústica.
    /// </summary>
    public DiarizationStatus DiarizationStatus { get; set; } = DiarizationStatus.None;

    /// <summary>
    /// Mensaje de error si la diarización acústica falló.
    /// </summary>
    public string? DiarizationError { get; set; }

    /// <summary>
    /// Centroides promedio de embeddings (256-D) de cada interlocutor detectado para re-identificación en re-diarizaciones.
    /// </summary>
    public Dictionary<string, float[]> SpeakerCentroids { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? AudioFilePath { get; set; }
    public bool AudioFileExists() => !string.IsNullOrEmpty(AudioFilePath) && System.IO.File.Exists(AudioFilePath);
    public string? Language { get; set; }
    public string? Notes { get; set; }
    public string? ActaMarkdown { get; set; }

    /// <summary>
    /// Historial de todas las versiones de actas generadas o editadas para esta reunión.
    /// </summary>
    public List<MeetingActaVersion> ActaVersions { get; set; } = new();

    /// <summary>
    /// Identificador de la versión de acta actualmente seleccionada.
    /// </summary>
    public string? SelectedActaVersionId { get; set; }

    /// <summary>
    /// Obtiene la versión de acta activa actualmente seleccionada, o la más reciente si no hay ninguna explícita.
    /// </summary>
    public MeetingActaVersion? GetActiveActaVersion()
    {
        if (!string.IsNullOrEmpty(SelectedActaVersionId))
        {
            var found = ActaVersions.FirstOrDefault(v => v.Id == SelectedActaVersionId);
            if (found != null) return found;
        }
        return ActaVersions.OrderByDescending(v => v.CreatedAt).FirstOrDefault();
    }

    /// <summary>
    /// Elimina una versión individual del acta y reasigna la versión activa a la más reciente de las restantes.
    /// Si era la última versión, limpia la versión activa y el contenido Markdown.
    /// </summary>
    /// <returns>True si la versión existía y fue eliminada; de lo contrario, False.</returns>
    public bool RemoveActaVersion(string versionId)
    {
        if (string.IsNullOrWhiteSpace(versionId) || ActaVersions == null) return false;

        var ver = ActaVersions.FirstOrDefault(v => string.Equals(v.Id, versionId, StringComparison.OrdinalIgnoreCase));
        if (ver == null) return false;

        ActaVersions.Remove(ver);

        if (string.Equals(SelectedActaVersionId, versionId, StringComparison.OrdinalIgnoreCase))
        {
            if (ActaVersions.Count > 0)
            {
                var nextActive = ActaVersions.OrderByDescending(v => v.CreatedAt).First();
                SelectedActaVersionId = nextActive.Id;
                ActaMarkdown = nextActive.MarkdownContent;
            }
            else
            {
                SelectedActaVersionId = null;
                ActaMarkdown = null;
            }
        }

        return true;
    }

    public List<string> ExpectedParticipants { get; set; } = new();
    public List<Speaker> Participants { get; set; } = new();
    public List<TranscriptSegment> Transcript { get; set; } = new();

    public string? SummaryText { get; set; }
    public List<SummarySegment> SummarySegments { get; set; } = new();

    /// <summary>
    /// Actualiza el nombre visible de un hablante en la lista de participantes y en todos los segmentos de transcripción.
    /// Si el nombre coincide exactamente con el de otro participante existente, los fusiona automáticamente bajo el participante existente.
    /// </summary>
    /// <returns>El ID definitivo del participante tras la actualización o fusión.</returns>
    public string UpdateSpeakerDisplayName(string speakerId, string newDisplayName)
    {
        if (string.IsNullOrWhiteSpace(speakerId)) return speakerId;

        var cleanName = string.IsNullOrWhiteSpace(newDisplayName) ? speakerId : newDisplayName.Trim();

        // 1. Comprobar si ya existe OTRO participante con exactamente el mismo nombre (fusión automática)
        var existingOther = Participants.FirstOrDefault(p =>
            !string.Equals(p.Id, speakerId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.DisplayName, cleanName, StringComparison.OrdinalIgnoreCase));

        if (existingOther != null)
        {
            // FUSIONAR: Reasignar todos los segmentos del hablante renombrado al existente
            foreach (var segment in Transcript.Where(s => string.Equals(s.SpeakerId, speakerId, StringComparison.OrdinalIgnoreCase)))
            {
                segment.SpeakerId = existingOther.Id;
                segment.SpeakerDisplayName = existingOther.DisplayName;
            }

            // Eliminar el participante duplicado
            Participants.RemoveAll(p => string.Equals(p.Id, speakerId, StringComparison.OrdinalIgnoreCase));

            return existingOther.Id;
        }

        // 2. Renombrado estándar sin colisión
        var participant = Participants.FirstOrDefault(p => string.Equals(p.Id, speakerId, StringComparison.OrdinalIgnoreCase));
        if (participant != null)
        {
            participant.DisplayName = cleanName;
        }
        else
        {
            Participants.Add(new Speaker
            {
                Id = speakerId,
                DisplayName = cleanName
            });
        }

        foreach (var segment in Transcript.Where(s => string.Equals(s.SpeakerId, speakerId, StringComparison.OrdinalIgnoreCase)))
        {
            segment.SpeakerDisplayName = cleanName;
        }

        // Si el nombre asignado es un nombre real (no técnico), sincronizarlo también en ExpectedParticipants
        if (!IsTechnicalSpeakerName(cleanName))
        {
            ExpectedParticipants ??= new();
            if (!ExpectedParticipants.Contains(cleanName, StringComparer.OrdinalIgnoreCase))
            {
                ExpectedParticipants.Add(cleanName);
            }
        }

        return speakerId;
    }

    /// <summary>
    /// Copia de <paramref name="latest"/> los datos que edita el usuario (título, metadatos, participantes esperados
    /// y actas). Lo usa el procesamiento en segundo plano antes de guardar, para no pisar lo que el usuario cambió
    /// mientras tanto.
    /// </summary>
    public void ApplyUserEditsFrom(Meeting latest)
    {
        if (latest == null || ReferenceEquals(latest, this)) return;

        Title = latest.Title;
        Organizer = latest.Organizer;
        Company = latest.Company;
        Notes = latest.Notes;
        ExpectedParticipants = latest.ExpectedParticipants?.ToList() ?? new();
        ActaVersions = latest.ActaVersions?.ToList() ?? new();
        SelectedActaVersionId = latest.SelectedActaVersionId;
        ActaMarkdown = latest.ActaMarkdown;
    }

    /// <summary>
    /// Aplica los nombres que el usuario ha puesto a las voces en <paramref name="latest"/>, solo para las voces
    /// que también existen aquí (mismo ID). No crea voces nuevas.
    /// </summary>
    public void ApplySpeakerNamesFrom(Meeting latest)
    {
        if (latest == null || ReferenceEquals(latest, this)) return;

        foreach (var edited in latest.Participants)
        {
            var current = Participants.FirstOrDefault(p => string.Equals(p.Id, edited.Id, StringComparison.OrdinalIgnoreCase));
            if (current != null &&
                !string.IsNullOrWhiteSpace(edited.DisplayName) &&
                !string.Equals(current.DisplayName, edited.DisplayName, StringComparison.Ordinal))
            {
                UpdateSpeakerDisplayName(edited.Id, edited.DisplayName);
            }
        }
    }

    /// <summary>
    /// Copia de <paramref name="processed"/> todo lo que produce el procesamiento final (transcripción, voces,
    /// centroides y estados). Lo usa la interfaz al terminar el procesamiento para que un guardado posterior
    /// de la reunión abierta no restaure datos antiguos.
    /// </summary>
    public void ApplyProcessingResultsFrom(Meeting processed)
    {
        if (processed == null || ReferenceEquals(processed, this)) return;

        // Se conservan las mismas listas (Clear + AddRange) por si alguien guarda una referencia a ellas
        var transcript = processed.Transcript.ToList();
        Transcript.Clear();
        Transcript.AddRange(transcript);
        var participants = processed.Participants.ToList();
        Participants.Clear();
        Participants.AddRange(participants);
        SpeakerCentroids = new Dictionary<string, float[]>(processed.SpeakerCentroids ?? new(), StringComparer.OrdinalIgnoreCase);
        ProcessingStatus = processed.ProcessingStatus;
        ProcessingStatusText = processed.ProcessingStatusText;
        ProcessingModel = processed.ProcessingModel;
        ProcessingError = processed.ProcessingError;
        ProcessingProgress = processed.ProcessingProgress;
        TranscriptionStatus = processed.TranscriptionStatus;
        TranscriptionError = processed.TranscriptionError;
        DiarizationStatus = processed.DiarizationStatus;
        DiarizationError = processed.DiarizationError;
    }

    /// <summary>
    /// Devuelve la lista de nombres de participantes introducidos o asignados por el usuario,
    /// combinando ExpectedParticipants y nombres personalizados no técnicos en Participants.
    /// Excluye automáticamente identificadores técnicos de diarización (e.g. SPEAKER_XX, Hablante).
    /// </summary>
    public List<string> GetUserParticipants()
    {
        var names = new List<string>();

        if (ExpectedParticipants != null)
        {
            foreach (var ep in ExpectedParticipants)
            {
                var trimmed = ep?.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed) &&
                    !IsTechnicalSpeakerName(trimmed) &&
                    !names.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(trimmed);
                }
            }
        }

        if (Participants != null)
        {
            foreach (var p in Participants)
            {
                var trimmed = p.DisplayName?.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed) &&
                    !IsTechnicalSpeakerName(trimmed) &&
                    !names.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(trimmed);
                }
            }
        }

        return names;
    }

    /// <summary>
    /// Comprueba si un texto corresponde a un identificador técnico de diarización
    /// (e.g. SPEAKER_00, speaker_01, Hablante, Locutor).
    /// </summary>
    public static bool IsTechnicalSpeakerName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        var trimmed = name.Trim();
        return System.Text.RegularExpressions.Regex.IsMatch(
            trimmed,
            @"^(?:SPEAKER(?:[_\s\-]\d+|\d+)?|HABLANTE(?:[_\s\-]\d+|\d+)?|LOCUTOR(?:[_\s\-]\d+|\d+)?)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public static readonly string[] SpeakerColorPalette = new[]
    {
        "#4F46E5", // Indigo (azul vivo)
        "#059669", // Emerald (verde esmeralda intenso)
        "#D97706", // Amber (ámbar / dorado cálido)
        "#E11D48", // Crimson (rojo carmín)
        "#9333EA", // Violet (púrpura violeta)
        "#0D9488", // Teal (verde azulado / cian profundo)
        "#DB2777", // Pink (rosa intenso)
        "#EA580C"  // Orange (naranja oscuro)
    };

    /// <summary>
    /// Sincroniza la lista de participantes a partir de los interlocutores presentes en la transcripción.
    /// Garantiza que todo speaker que intervenga en la transcripción esté registrado en la lista de participantes.
    /// </summary>
    public void SyncParticipantsFromTranscript()
    {
        var transcriptSpeakerIds = Transcript
            .Select(s => s.SpeakerId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        int colorIdx = Participants.Count;
        foreach (var spId in transcriptSpeakerIds)
        {
            var existing = Participants.FirstOrDefault(p => string.Equals(p.Id, spId, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                var firstSegment = Transcript.FirstOrDefault(s => string.Equals(s.SpeakerId, spId, StringComparison.OrdinalIgnoreCase));
                var displayName = !string.IsNullOrWhiteSpace(firstSegment?.SpeakerDisplayName) ? firstSegment.SpeakerDisplayName : spId;
                var color = SpeakerColorPalette[colorIdx % SpeakerColorPalette.Length];
                colorIdx++;

                Participants.Add(new Speaker
                {
                    Id = spId,
                    DisplayName = displayName,
                    ColorHex = color
                });
            }
        }
    }

    /// <summary>
    /// Asegura la compatibilidad hacia atrás para reuniones existentes migradas desde versiones
    /// que no contaban con estados independientes de transcripción y diarización.
    /// </summary>
    public void EnsureCompatibility()
    {
        // Si no tiene estado de transcripción pero ya cuenta con transcripción guardada
        if (TranscriptionStatus == TranscriptionStatus.None && Transcript != null && Transcript.Count > 0)
        {
            TranscriptionStatus = TranscriptionStatus.Completed;
        }

        // Si no tiene estado de diarización pero tiene participantes y speakers en la transcripción
        if (DiarizationStatus == DiarizationStatus.None)
        {
            if (Participants != null && Participants.Count > 0 &&
                Transcript != null && Transcript.Any(t => !string.IsNullOrWhiteSpace(t.SpeakerId)))
            {
                DiarizationStatus = DiarizationStatus.Completed;
            }
        }
    }
}
