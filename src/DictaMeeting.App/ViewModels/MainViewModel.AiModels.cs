using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DictaMeeting.AI.Services;
using DictaMeeting.Infrastructure.Persistence;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Modelos de IA para actas: las listas que el usuario mantiene en Ajustes (una por servidor) y la elección
/// de servidor y modelo en la pantalla de generar acta.
/// </summary>
public partial class MainViewModel
{
    public const string OpenRouterProviderId = OpenRouterActaService.ProviderIdentifier;
    public const string CustomServerProviderId = OpenAiCompatibleActaService.ProviderIdentifier;

    public AiModelListViewModel OpenRouterModelList { get; } = new(OpenRouterProviderId, requiresOpenRouterFormat: true);
    public AiModelListViewModel CustomServerModelList { get; } = new(CustomServerProviderId, requiresOpenRouterFormat: false);

    // Último modelo elegido para cada servidor (se recupera al volver a ese servidor)
    private string? _lastOpenRouterModel;
    private string? _lastCustomServerModel;

    /// <summary>Servidor elegido para generar el acta: "OpenRouter" o "CustomServer".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActaCustomServerSelected))]
    private string _selectedActaProviderId = OpenRouterProviderId;

    /// <summary>Modelo elegido para generar el acta, de la lista del servidor elegido.</summary>
    [ObservableProperty]
    private string? _selectedActaModel;

    /// <summary>Falta configurar algo del servidor elegido: la pantalla del acta ofrece ir a Ajustes.</summary>
    [ObservableProperty]
    private bool _actaNeedsAiSetup;

    public bool IsActaCustomServerSelected => SelectedActaProviderId == CustomServerProviderId;

    private AiModelListViewModel SelectedActaModelList => IsActaCustomServerSelected ? CustomServerModelList : OpenRouterModelList;

    /// <summary>Modelos disponibles en el segundo desplegable: los del servidor elegido.</summary>
    public ObservableCollection<string> ActaProviderModels => SelectedActaModelList.Models;

    public bool HasActaProviderModels => ActaProviderModels.Count > 0;

    private void InitializeAiModelLists()
    {
        foreach (var list in new[] { OpenRouterModelList, CustomServerModelList })
        {
            list.ConfirmDelete = model => Confirm(
                Loc("AiModels_Delete_Title"),
                LocFmt("AiModels_Delete_Message", model),
                Loc("AiModels_Delete_Confirm"),
                Loc("Common_Cancel"),
                destructive: true);
            list.ModelRenamed += OnAiModelRenamed;
            list.ModelsChanged += OnAiModelsChanged;
        }
    }

    /// <summary>
    /// Carga las listas y la selección guardadas. Migra el formato anterior: un único modelo del servidor
    /// personalizado (CustomAiModel) y el id elegido para actas (SelectedAiModelId, "custom_server" = servidor personalizado).
    /// </summary>
    private void LoadAiModelSettings(UserSettings saved)
    {
        OpenRouterModelList.Load(saved.OpenRouterModels ?? OpenRouterActaService.DefaultModelIds);

        var legacyCustomModel = saved.CustomAiModel?.Trim();
        CustomServerModelList.Load(saved.CustomAiModels
            ?? (string.IsNullOrEmpty(legacyCustomModel) ? new List<string>() : new List<string> { legacyCustomModel }));

        var legacyUsesCustomServer = string.Equals(saved.SelectedAiModelId, OpenAiCompatibleActaService.CustomServerModelId, StringComparison.OrdinalIgnoreCase);
        _lastOpenRouterModel = saved.SelectedOpenRouterModel ?? (legacyUsesCustomServer ? null : saved.SelectedAiModelId);
        _lastCustomServerModel = legacyCustomModel;

        SelectedActaProviderId = saved.SelectedActaProvider == CustomServerProviderId || saved.SelectedActaProvider == OpenRouterProviderId
            ? saved.SelectedActaProvider
            : (legacyUsesCustomServer ? CustomServerProviderId : OpenRouterProviderId);

        EnsureActaModelSelection();
    }

    /// <summary>Copia listas y selección a los ajustes que se van a guardar.</summary>
    private void ApplyAiModelSettings(UserSettings settings)
    {
        settings.OpenRouterModels = OpenRouterModelList.ToList();
        settings.CustomAiModels = CustomServerModelList.ToList();
        settings.SelectedActaProvider = SelectedActaProviderId;
        settings.SelectedOpenRouterModel = _lastOpenRouterModel;
        settings.CustomAiModel = _lastCustomServerModel;
        // Formato anterior, para que una versión previa abra el mismo servidor
        settings.SelectedAiModelId = IsActaCustomServerSelected ? OpenAiCompatibleActaService.CustomServerModelId : _lastOpenRouterModel;
    }

    partial void OnSelectedActaProviderIdChanged(string value)
    {
        // Primero cambia la lista del desplegable de modelos; después se elige el modelo de esa lista.
        OnPropertyChanged(nameof(ActaProviderModels));
        EnsureActaModelSelection();
        SaveCurrentUserSettings();
    }

    partial void OnSelectedActaModelChanged(string? value)
    {
        // El desplegable pasa por null al cambiar de lista: no se olvida el último modelo por eso.
        if (string.IsNullOrEmpty(value) || !ActaProviderModels.Contains(value))
        {
            return;
        }

        if (IsActaCustomServerSelected)
        {
            _lastCustomServerModel = value;
        }
        else
        {
            _lastOpenRouterModel = value;
        }

        SaveCurrentUserSettings();
    }

    private void OnAiModelRenamed(object? sender, (string OldId, string NewId) e)
    {
        if (sender == OpenRouterModelList && _lastOpenRouterModel == e.OldId)
        {
            _lastOpenRouterModel = e.NewId;
        }
        else if (sender == CustomServerModelList && _lastCustomServerModel == e.OldId)
        {
            _lastCustomServerModel = e.NewId;
        }
    }

    private void OnAiModelsChanged(object? sender, EventArgs e)
    {
        EnsureActaModelSelection();
        SaveCurrentUserSettings();
    }

    /// <summary>
    /// Mantiene coherente la elección: el último modelo de cada servidor tiene que seguir en su lista
    /// (si no, el primero) y el modelo elegido es el último del servidor elegido.
    /// </summary>
    private void EnsureActaModelSelection()
    {
        if (_lastOpenRouterModel == null || !OpenRouterModelList.Models.Contains(_lastOpenRouterModel))
        {
            _lastOpenRouterModel = OpenRouterModelList.Models.FirstOrDefault();
        }

        if (_lastCustomServerModel == null || !CustomServerModelList.Models.Contains(_lastCustomServerModel))
        {
            _lastCustomServerModel = CustomServerModelList.Models.FirstOrDefault();
        }

        var wanted = IsActaCustomServerSelected ? _lastCustomServerModel : _lastOpenRouterModel;
        if (SelectedActaModel != wanted)
        {
            SelectedActaModel = wanted;
        }
        else
        {
            // El desplegable puede haber perdido la selección al cambiar la lista: se vuelve a avisar.
            OnPropertyChanged(nameof(SelectedActaModel));
        }

        OnPropertyChanged(nameof(HasActaProviderModels));
    }

    /// <summary>Cierra la pantalla del acta y abre Ajustes › Actas con IA en el servidor elegido.</summary>
    [RelayCommand]
    private void OpenAiConfigFromActa()
    {
        IsActaModalOpen = false;
        ActaNeedsAiSetup = false;
        SelectedAiConfigProvider = SelectedActaProviderId;
        ShowSettingsSection(SettingsSectionAi);
    }
}
