using System.Collections.ObjectModel;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DictaMeeting.App.Services;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Lista de modelos de IA de un proveedor (OpenRouter o servidor personalizado) que el usuario añade,
/// edita y elimina en Ajustes › Actas con IA. Cada modelo es el identificador que se envía al servidor.
/// </summary>
public partial class AiModelListViewModel : ObservableObject
{
    // Identificador de OpenRouter: "proveedor/modelo", sin espacios (p. ej. anthropic/claude-sonnet-5.5 o meta/llama:free).
    private static readonly Regex OpenRouterIdPattern = new(@"^[^/\s]+/\S+$", RegexOptions.Compiled);

    private readonly bool _requiresOpenRouterFormat;

    public AiModelListViewModel(string providerId, bool requiresOpenRouterFormat)
    {
        ProviderId = providerId;
        _requiresOpenRouterFormat = requiresOpenRouterFormat;
    }

    public string ProviderId { get; }

    public ObservableCollection<string> Models { get; } = new();

    /// <summary>Texto de la caja de entrada: un modelo nuevo o el modelo que se está editando.</summary>
    [ObservableProperty]
    private string _input = string.Empty;

    /// <summary>Modelo que se está editando; null mientras se añaden modelos nuevos.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditing))]
    private string? _editingModel;

    /// <summary>Modelo marcado en la lista (el que se usa al probar la conexión).</summary>
    [ObservableProperty]
    private string? _selectedModel;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    public bool IsEditing => EditingModel != null;

    /// <summary>Se pide confirmación antes de eliminar; sin manejador se elimina directamente.</summary>
    public Func<string, bool>? ConfirmDelete { get; set; }

    /// <summary>La lista ha cambiado por una acción del usuario (añadir, editar o eliminar).</summary>
    public event EventHandler? ModelsChanged;

    /// <summary>Un modelo ha cambiado de nombre: (anterior, nuevo).</summary>
    public event EventHandler<(string OldId, string NewId)>? ModelRenamed;

    /// <summary>Carga la lista guardada sin avisar de cambios. Ignora vacíos y duplicados.</summary>
    public void Load(IEnumerable<string>? models)
    {
        Models.Clear();
        if (models != null)
        {
            foreach (var model in models)
            {
                var id = model?.Trim();
                if (!string.IsNullOrEmpty(id) && !Contains(id))
                {
                    Models.Add(id);
                }
            }
        }
        CancelEdit();
        SelectedModel = null;
    }

    public List<string> ToList() => Models.ToList();

    partial void OnInputChanged(string value) => ErrorMessage = string.Empty;

    /// <summary>Añade el modelo escrito o, en modo edición, guarda el cambio de nombre.</summary>
    [RelayCommand]
    private void Submit()
    {
        var id = (Input ?? string.Empty).Trim();
        var error = Validate(id);
        if (error != null)
        {
            ErrorMessage = error;
            return;
        }

        if (EditingModel is { } oldId)
        {
            var index = Models.IndexOf(oldId);
            if (index < 0)
            {
                Models.Add(id);
            }
            else if (!string.Equals(oldId, id, StringComparison.Ordinal))
            {
                Models[index] = id;
            }

            if (string.Equals(SelectedModel, oldId, StringComparison.Ordinal))
            {
                SelectedModel = id;
            }

            EditingModel = null;
            Input = string.Empty;
            if (!string.Equals(oldId, id, StringComparison.Ordinal))
            {
                ModelRenamed?.Invoke(this, (oldId, id));
                ModelsChanged?.Invoke(this, EventArgs.Empty);
            }
            return;
        }

        Models.Add(id);
        Input = string.Empty;
        ModelsChanged?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void BeginEdit(string? model)
    {
        if (string.IsNullOrEmpty(model) || !Models.Contains(model))
        {
            return;
        }

        EditingModel = model;
        Input = model;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private void CancelEdit()
    {
        EditingModel = null;
        Input = string.Empty;
        ErrorMessage = string.Empty;
    }

    [RelayCommand]
    private void Delete(string? model)
    {
        if (string.IsNullOrEmpty(model) || !Models.Contains(model))
        {
            return;
        }

        if (ConfirmDelete != null && !ConfirmDelete(model))
        {
            return;
        }

        if (string.Equals(EditingModel, model, StringComparison.Ordinal))
        {
            CancelEdit();
        }

        if (string.Equals(SelectedModel, model, StringComparison.Ordinal))
        {
            SelectedModel = null;
        }

        Models.Remove(model);
        ModelsChanged?.Invoke(this, EventArgs.Empty);
    }

    private string? Validate(string id)
    {
        if (string.IsNullOrEmpty(id))
        {
            return Loc("AiModels_Error_Empty");
        }

        if (_requiresOpenRouterFormat && !OpenRouterIdPattern.IsMatch(id))
        {
            return Loc("AiModels_Error_OpenRouterFormat");
        }

        if (!_requiresOpenRouterFormat && id.Any(char.IsWhiteSpace))
        {
            return Loc("AiModels_Error_Spaces");
        }

        var duplicate = Models.Any(m =>
            string.Equals(m, id, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(m, EditingModel, StringComparison.Ordinal));
        return duplicate ? Loc("AiModels_Error_Duplicate") : null;
    }

    private bool Contains(string id) => Models.Any(m => string.Equals(m, id, StringComparison.OrdinalIgnoreCase));

    private static string Loc(string key) => LocalizationManager.Instance.GetString(key);
}
