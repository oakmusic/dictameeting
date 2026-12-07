using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using DictaMeeting.Transcription.Models;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Un desplegable de modelo de transcripción. Guarda la lista de opciones y la seleccionada; cuando el
/// usuario elige otra avisa a su dueño, que decide qué ajuste cambia (el predeterminado de Ajustes, el de
/// esta reunión, el de esta importación…). Los cambios que vienen del dueño (<see cref="Sync"/>) no avisan.
/// </summary>
public sealed class ModelPickerViewModel : ObservableObject
{
    private readonly Action<ModelSize> _onUserChoice;
    private ModelOptionViewModel? _selectedOption;
    private bool _rebuilding;

    public ModelPickerViewModel(Action<ModelSize> onUserChoice)
    {
        _onUserChoice = onUserChoice;
    }

    public ObservableCollection<ModelOptionViewModel> Options { get; } = new();

    public ModelOptionViewModel? SelectedOption
    {
        get => _selectedOption;
        set
        {
            // La ComboBox manda null mientras se vacía la lista para rehacerla: no es una elección
            if (value == null || _rebuilding || ReferenceEquals(value, _selectedOption))
            {
                return;
            }

            _selectedOption = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedModel));
            _onUserChoice(value.Model);
        }
    }

    public ModelSize? SelectedModel => _selectedOption?.Model;

    /// <summary>Rehace la lista (tras descargar o borrar modelos, o cambiar el idioma) y marca <paramref name="selected"/>.</summary>
    public void SetOptions(IEnumerable<ModelOptionViewModel> options, ModelSize selected)
    {
        _rebuilding = true;
        try
        {
            Options.Clear();
            foreach (var option in options)
            {
                Options.Add(option);
            }
        }
        finally
        {
            _rebuilding = false;
        }

        _selectedOption = null;
        Sync(selected);
    }

    /// <summary>
    /// Marca el modelo indicado sin avisar al dueño (el cambio viene de él). Devuelve false si el modelo no
    /// está en la lista: entonces hay que rehacerla con <see cref="SetOptions"/>.
    /// </summary>
    public bool Sync(ModelSize selected)
    {
        var match = Options.FirstOrDefault(option => option.Model == selected);
        if (!ReferenceEquals(match, _selectedOption))
        {
            _selectedOption = match;
            OnPropertyChanged(nameof(SelectedOption));
            OnPropertyChanged(nameof(SelectedModel));
        }

        return match != null;
    }
}
