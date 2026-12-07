using CommunityToolkit.Mvvm.ComponentModel;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Models;

namespace DictaMeeting.App.ViewModels;

public partial class MeetingHistoryItemViewModel : ObservableObject
{
    public Meeting Meeting { get; }

    public string Id => Meeting.Id;
    public string Title
    {
        get => Meeting.Title;
        set
        {
            if (Meeting.Title != value)
            {
                Meeting.Title = value;
                OnPropertyChanged(nameof(Title));
            }
        }
    }
    public DateTime Date => Meeting.Date.TimeOfDay != TimeSpan.Zero
        ? Meeting.Date
        : (Meeting.StartTime?.LocalDateTime ?? Meeting.Date);
    public TimeSpan Duration => Meeting.Duration;

    public string FormattedDate => Date.ToString("dd/MM/yyyy HH:mm");
    public string FormattedDuration => $"{(int)Meeting.Duration.TotalHours:D2}:{Meeting.Duration.Minutes:D2}:{Meeting.Duration.Seconds:D2}";
    public int ParticipantCount => Meeting.Participants.Count;
    public int SegmentCount => Meeting.Transcript.Count;
    public bool HasActa => !string.IsNullOrWhiteSpace(Meeting.ActaMarkdown);

    private static DictaMeeting.App.Services.LocalizationManager Loc => DictaMeeting.App.Services.LocalizationManager.Instance;

    public string SummaryText => string.Format(Loc["History_Summary_Line"], ParticipantCount, SegmentCount);

    public string TranscriptPreview
    {
        get
        {
            if (Meeting.Transcript.Count == 0) return Loc["History_No_Transcript"];
            var text = string.Join(" ", Meeting.Transcript.Take(3).Select(s => s.Text.Trim()));
            if (text.Length > 160) text = text[..157] + "...";
            return $"\"{text}\"";
        }
    }

    public IReadOnlyList<TranscriptSegmentPreviewItem> PreviewSegments
    {
        get
        {
            if (Meeting.Transcript == null || Meeting.Transcript.Count == 0)
                return Array.Empty<TranscriptSegmentPreviewItem>();

            return Meeting.Transcript.Take(3).Select(seg =>
            {
                var sp = Meeting.Participants.FirstOrDefault(p => string.Equals(p.Id, seg.SpeakerId, StringComparison.OrdinalIgnoreCase));
                var name = !string.IsNullOrWhiteSpace(sp?.DisplayName)
                    ? sp.DisplayName
                    : (!string.IsNullOrWhiteSpace(seg.SpeakerDisplayName) ? seg.SpeakerDisplayName : seg.SpeakerId);
                return new TranscriptSegmentPreviewItem
                {
                    SpeakerDisplayName = string.IsNullOrWhiteSpace(name) ? Loc["History_Default_Speaker"] : name,
                    ColorHex = sp?.ColorHex ?? "#0071E3",
                    FormattedTime = seg.FormattedStartTime,
                    Text = seg.Text
                };
            }).ToList();
        }
    }

    public bool HasSummary => (Meeting.SummarySegments != null && Meeting.SummarySegments.Count > 0) || !string.IsNullOrWhiteSpace(Meeting.SummaryText);

    public string SummaryPreview
    {
        get
        {
            if (Meeting.SummarySegments != null && Meeting.SummarySegments.Count > 0)
            {
                var text = Meeting.SummarySegments[0].Text?.Trim() ?? string.Empty;
                return text.Length > 220 ? text[..217] + "..." : text;
            }
            if (!string.IsNullOrWhiteSpace(Meeting.SummaryText))
            {
                var text = Meeting.SummaryText.Trim();
                return text.Length > 220 ? text[..217] + "..." : text;
            }
            return Loc["History_No_Summary"];
        }
    }

    public string ActaStatusText => HasActa ? Loc["History_Acta_Status_Done"] : Loc["History_Acta_Status_None"];

    public string ParticipantsPreviewText
    {
        get
        {
            var names = Meeting.GetUserParticipants();
            if (names.Count > 0) return string.Join(", ", names);
            if (Meeting.Participants.Count > 0)
                return string.Format(Loc["History_Detected_Voices_Format"], Meeting.Participants.Count, string.Join(", ", Meeting.Participants.Select(p => p.DisplayName)));
            return Loc["History_No_Participants"];
        }
    }

    public string LanguageText => !string.IsNullOrWhiteSpace(Meeting.Language) ? Meeting.Language : "Español";
    public bool HasAudio => !string.IsNullOrWhiteSpace(Meeting.AudioFilePath) && System.IO.File.Exists(Meeting.AudioFilePath);
    public string AudioStatusText => HasAudio ? Loc["Meeting_Audio_Available"] : Loc["Meeting_Audio_None"];
    public string RemainingSegmentCountText => SegmentCount > 3 ? string.Format(Loc["History_Remaining_Segments"], SegmentCount - 3) : string.Empty;

    public ProcessingStatus ProcessingStatus => Meeting.ProcessingStatus;
    public bool IsProcessing => Meeting.ProcessingStatus == ProcessingStatus.Processing;
    public bool IsPending => Meeting.ProcessingStatus == ProcessingStatus.Pending;
    public bool IsCancelled => Meeting.ProcessingStatus == ProcessingStatus.Cancelled;
    public bool HasError => Meeting.ProcessingStatus == ProcessingStatus.Error;
    public bool IsCompleted => Meeting.ProcessingStatus == ProcessingStatus.Completed;
    public bool CanRetry => Meeting.ProcessingStatus == ProcessingStatus.Error || Meeting.ProcessingStatus == ProcessingStatus.Cancelled || Meeting.ProcessingStatus == ProcessingStatus.Pending;
    public bool CanReprocess => Meeting.ProcessingStatus == ProcessingStatus.Completed;

    public string ProcessingStatusBadgeText => Meeting.ProcessingStatus switch
    {
        ProcessingStatus.Processing => string.Format(Loc["History_Status_Processing"], (int)(Meeting.ProcessingProgress * 100)),
        ProcessingStatus.Pending => Loc["History_Status_Pending"],
        ProcessingStatus.Cancelled => Loc["History_Status_Cancelled"],
        ProcessingStatus.Error => Loc["Common_Error"],
        ProcessingStatus.Completed => Loc["History_Status_Completed"],
        _ => string.Empty
    };

    public string ProcessingStatusColorHex => Meeting.ProcessingStatus switch
    {
        ProcessingStatus.Processing => "#6366F1", // Indigo
        ProcessingStatus.Pending => "#F59E0B",    // Amber
        ProcessingStatus.Cancelled => "#94A3B8",  // Slate
        ProcessingStatus.Error => "#EF4444",      // Red
        ProcessingStatus.Completed => "#10B981",  // Emerald
        _ => "#64748B"
    };

    // =========================================================================
    // FILA DE LA PANTALLA «REUNIONES»
    // =========================================================================

    /// <summary>La reunión tiene capturas de pantalla guardadas en su carpeta.</summary>
    public bool HasScreenshots { get; init; }

    /// <summary>Esta es la reunión que se está grabando ahora mismo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(HasStatusBadge))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeColorHex))]
    private bool _isRecordingNow;

    /// <summary>Número de asistentes: los participantes indicados por el usuario o, si no hay, las voces detectadas.</summary>
    public int AttendeeCount
    {
        get
        {
            var named = Meeting.GetUserParticipants().Count;
            return named > 0 ? named : Meeting.Participants.Count;
        }
    }

    /// <summary>Grupo de fecha de la lista (Hoy, Ayer, Esta semana, Este mes, Anteriores), ya traducido.</summary>
    public string DateGroup => GetDateGroup(Date, DateTime.Now) switch
    {
        MeetingDateGroup.Today => Loc["Home_Group_Today"],
        MeetingDateGroup.Yesterday => Loc["Home_Group_Yesterday"],
        MeetingDateGroup.ThisWeek => Loc["Home_Group_ThisWeek"],
        MeetingDateGroup.ThisMonth => Loc["Home_Group_ThisMonth"],
        _ => Loc["Home_Group_Older"]
    };

    public static MeetingDateGroup GetDateGroup(DateTime date, DateTime now)
    {
        var day = date.Date;
        var today = now.Date;
        if (day >= today) return MeetingDateGroup.Today;
        if (day == today.AddDays(-1)) return MeetingDateGroup.Yesterday;

        // La semana empieza en lunes
        var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        if (day >= today.AddDays(-daysSinceMonday)) return MeetingDateGroup.ThisWeek;
        if (day.Year == today.Year && day.Month == today.Month) return MeetingDateGroup.ThisMonth;
        return MeetingDateGroup.Older;
    }

    /// <summary>Segunda línea de la fila: fecha · hora · duración · asistentes.</summary>
    public string RowMetaText
    {
        get
        {
            var culture = DictaMeeting.App.Services.LocalizationManager.Instance.CurrentCulture;
            var parts = new List<string>
            {
                Date.ToString("d MMM yyyy", culture),
                Date.ToString("HH:mm", culture)
            };

            var duration = FormatShortDuration(Meeting.Duration);
            if (!string.IsNullOrEmpty(duration)) parts.Add(duration);

            var attendees = AttendeeCount;
            if (attendees > 0)
            {
                parts.Add(attendees == 1
                    ? Loc["Home_Row_Attendee_One"]
                    : string.Format(Loc["Home_Row_Attendees"], attendees));
            }

            return string.Join(" · ", parts);
        }
    }

    private static string FormatShortDuration(TimeSpan duration)
    {
        if (duration <= TimeSpan.Zero) return string.Empty;
        var totalMinutes = Math.Max(1, (int)Math.Round(duration.TotalMinutes));
        return totalMinutes >= 60
            ? string.Format(Loc["Home_Duration_Hours"], totalMinutes / 60, (totalMinutes % 60).ToString("D2"))
            : string.Format(Loc["Home_Duration_Minutes"], totalMinutes);
    }

    /// <summary>
    /// Indicador de estado de la fila. Solo se marcan las excepciones: una reunión completada no muestra nada.
    /// </summary>
    public string StatusBadgeText
    {
        get
        {
            if (IsRecordingNow) return Loc["Home_Status_Recording"];
            return Meeting.ProcessingStatus switch
            {
                ProcessingStatus.Processing => string.Format(Loc["History_Status_Processing"], (int)(Meeting.ProcessingProgress * 100)),
                ProcessingStatus.Pending => Loc["History_Status_Pending"],
                ProcessingStatus.Cancelled => Loc["History_Status_Cancelled"],
                ProcessingStatus.Error => Loc["Common_Error"],
                _ => string.Empty
            };
        }
    }

    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadgeText);

    public string StatusBadgeColorHex => IsRecordingNow ? "#EF4444" : ProcessingStatusColorHex;

    /// <summary>
    /// Búsqueda en memoria: título, fecha, participantes y texto de la transcripción.
    /// </summary>
    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var q = query.Trim();
        const StringComparison cmp = StringComparison.CurrentCultureIgnoreCase;

        if (!string.IsNullOrEmpty(Meeting.Title) && Meeting.Title.Contains(q, cmp)) return true;
        if (Date.ToString("dd/MM/yyyy").Contains(q, cmp)) return true;
        if (Meeting.GetUserParticipants().Any(p => p.Contains(q, cmp))) return true;
        if (Meeting.Participants.Any(p => !string.IsNullOrEmpty(p.DisplayName) && p.DisplayName.Contains(q, cmp))) return true;
        return Meeting.Transcript.Any(t => !string.IsNullOrEmpty(t.Text) && t.Text.Contains(q, cmp));
    }

    public void RefreshStatus()
    {
        OnPropertyChanged(nameof(StatusBadgeText));
        OnPropertyChanged(nameof(HasStatusBadge));
        OnPropertyChanged(nameof(StatusBadgeColorHex));
        OnPropertyChanged(nameof(RowMetaText));
        OnPropertyChanged(nameof(AttendeeCount));
        OnPropertyChanged(nameof(ProcessingStatus));
        OnPropertyChanged(nameof(IsProcessing));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(IsCancelled));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(IsCompleted));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(CanReprocess));
        OnPropertyChanged(nameof(ProcessingStatusBadgeText));
        OnPropertyChanged(nameof(ProcessingStatusColorHex));
        OnPropertyChanged(nameof(SegmentCount));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(TranscriptPreview));
        OnPropertyChanged(nameof(PreviewSegments));
        OnPropertyChanged(nameof(HasSummary));
        OnPropertyChanged(nameof(SummaryPreview));
        OnPropertyChanged(nameof(HasActa));
        OnPropertyChanged(nameof(ActaStatusText));
        OnPropertyChanged(nameof(ParticipantsPreviewText));
        OnPropertyChanged(nameof(HasAudio));
        OnPropertyChanged(nameof(AudioStatusText));
        OnPropertyChanged(nameof(RemainingSegmentCountText));
    }

    public MeetingHistoryItemViewModel(Meeting meeting)
    {
        Meeting = meeting;
    }
}

public enum MeetingDateGroup
{
    Today,
    Yesterday,
    ThisWeek,
    ThisMonth,
    Older
}

public class TranscriptSegmentPreviewItem
{
    public string SpeakerDisplayName { get; set; } = string.Empty;
    public string ColorHex { get; set; } = "#0071E3";
    public string FormattedTime { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
}
