using DictaMeeting.Transcription.Models;

namespace DictaMeeting.App.ViewModels;

/// <summary>
/// Una opción de los desplegables de modelo (en vivo y final) de Ajustes, preparar reunión, importar y
/// reprocesar: nombre, origen, una estimación de tiempo o velocidad y un medidor de precisión de 1 a 5.
/// </summary>
public sealed class ModelOptionViewModel
{
    public const int MaxLevel = 5;

    public ModelOptionViewModel(
        ModelSize model,
        string title,
        string subtitle,
        string estimateText,
        int accuracyLevel,
        bool isInstalled)
    {
        Model = model;
        Title = title;
        Subtitle = subtitle;
        EstimateText = estimateText;
        AccuracyLevel = Math.Clamp(accuracyLevel, 1, MaxLevel);
        IsInstalled = isInstalled;
    }

    public ModelSize Model { get; }
    public string Title { get; }
    public string Subtitle { get; }
    public string EstimateText { get; }
    public int AccuracyLevel { get; }
    public bool IsInstalled { get; }
    public bool IsNotInstalled => !IsInstalled;

    /// <summary>Parte llena del medidor de precisión («●●●»).</summary>
    public string AccuracyFilled => new('●', AccuracyLevel);

    /// <summary>Parte vacía del medidor de precisión («●●»), en un color apagado.</summary>
    public string AccuracyEmpty => new('●', MaxLevel - AccuracyLevel);

    public override string ToString() => Title;
}
