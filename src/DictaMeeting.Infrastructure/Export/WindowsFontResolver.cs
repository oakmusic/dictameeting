using System.Collections.Concurrent;
using PdfSharp.Fonts;

namespace DictaMeeting.Infrastructure.Export;

/// <summary>
/// Resolutor de fuentes de PDFsharp con las fuentes que trae Windows. Si una familia (o su variante negrita
/// o cursiva) no está instalada se usa la siguiente de la lista, y PDFsharp simula la negrita o la cursiva.
/// </summary>
internal sealed class WindowsFontResolver : IFontResolver
{
    private sealed record FontFamilyFiles(string Regular, string? Bold, string? Italic, string? BoldItalic);

    private static readonly Dictionary<string, FontFamilyFiles> Families = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Calibri"] = new("calibri.ttf", "calibrib.ttf", "calibrii.ttf", "calibriz.ttf"),
        ["Consolas"] = new("consola.ttf", "consolab.ttf", "consolai.ttf", "consolaz.ttf"),
        ["Segoe UI"] = new("segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf"),
        ["Segoe UI Symbol"] = new("seguisym.ttf", null, null, null),
        ["Segoe UI Emoji"] = new("seguiemj.ttf", null, null, null),
        ["Arial"] = new("arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf"),
        ["Courier New"] = new("cour.ttf", "courbd.ttf", "couri.ttf", "courbi.ttf"),
        ["Times New Roman"] = new("times.ttf", "timesbd.ttf", "timesi.ttf", "timesbi.ttf")
    };

    /// <summary>Familias a probar cuando la pedida no está instalada.</summary>
    private static readonly string[] Fallbacks = { "Calibri", "Segoe UI", "Arial" };
    private static readonly string[] MonospaceFallbacks = { "Consolas", "Courier New" };

    private readonly string[] _fontDirectories;
    private readonly ConcurrentDictionary<string, byte[]?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public WindowsFontResolver()
    {
        var dirs = new List<string>();
        var windowsFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        if (!string.IsNullOrEmpty(windowsFonts)) dirs.Add(windowsFonts);
        var windir = Environment.GetEnvironmentVariable("WINDIR");
        if (!string.IsNullOrEmpty(windir)) dirs.Add(Path.Combine(windir, "Fonts"));
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(localAppData)) dirs.Add(Path.Combine(localAppData, "Microsoft", "Windows", "Fonts"));
        _fontDirectories = dirs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
    {
        var candidates = new List<string> { familyName };
        candidates.AddRange(familyName.Contains("Consol", StringComparison.OrdinalIgnoreCase) ||
                            familyName.Contains("Courier", StringComparison.OrdinalIgnoreCase)
            ? MonospaceFallbacks
            : Fallbacks);

        foreach (var candidate in candidates)
        {
            if (!Families.TryGetValue(candidate, out var files)) continue;

            var styled = (bold, italic) switch
            {
                (true, true) => files.BoldItalic,
                (true, false) => files.Bold,
                (false, true) => files.Italic,
                _ => files.Regular
            };

            if (styled != null && FindFile(styled) is { } styledPath)
            {
                return new FontResolverInfo(styledPath);
            }

            if (FindFile(files.Regular) is { } regularPath)
            {
                // Sin la variante: negrita y cursiva simuladas
                return new FontResolverInfo(regularPath, bold, italic);
            }
        }

        return null;
    }

    public byte[]? GetFont(string faceName) =>
        _cache.GetOrAdd(faceName, path => File.Exists(path) ? File.ReadAllBytes(path) : null);

    private string? FindFile(string fileName)
    {
        foreach (var dir in _fontDirectories)
        {
            var path = Path.Combine(dir, fileName);
            if (File.Exists(path)) return path;
        }
        return null;
    }
}
