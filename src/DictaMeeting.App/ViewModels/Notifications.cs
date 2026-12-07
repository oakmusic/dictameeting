namespace DictaMeeting.App.ViewModels;

/// <summary>Gravedad de un aviso en página (banner).</summary>
public enum NoticeSeverity
{
    Info,
    Warning,
    Error
}

/// <summary>
/// Aviso en la página: un problema o estado que el usuario debe ver, con una acción opcional
/// y, para errores técnicos, un detalle que se muestra bajo «Ver detalles».
/// </summary>
public sealed record NoticeBanner(
    NoticeSeverity Severity,
    string Message,
    string? Details = null,
    string? ActionLabel = null,
    Action? Action = null)
{
    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);
    public bool HasAction => Action != null && !string.IsNullOrWhiteSpace(ActionLabel);
    public bool IsInfo => Severity == NoticeSeverity.Info;
    public bool IsWarning => Severity == NoticeSeverity.Warning;
    public bool IsError => Severity == NoticeSeverity.Error;
}

/// <summary>Resultado de un diálogo de confirmación con verbos explícitos.</summary>
public enum ConfirmResult
{
    /// <summary>Acción principal (el verbo del botón destacado).</summary>
    Confirm,

    /// <summary>Acción alternativa (p. ej. «Descartar»), solo si la petición la define.</summary>
    Alternative,

    /// <summary>Cancelar o cerrar el diálogo.</summary>
    Cancel
}

/// <summary>
/// Petición de confirmación. Los botones llevan el verbo de lo que hacen («Eliminar», «Guardar»…),
/// nunca «Sí» / «No».
/// </summary>
public sealed record ConfirmRequest(
    string Title,
    string Message,
    string ConfirmText,
    string CancelText,
    bool Destructive = false,
    string? AlternativeText = null);
