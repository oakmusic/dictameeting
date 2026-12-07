namespace DictaMeeting.Infrastructure.Export;

/// <summary>
/// Convierte el Markdown de un acta en un documento Word (.docx) o PDF con el mismo formato:
/// títulos, subtítulos, negritas, cursivas, listas, citas, tablas, enlaces y separadores.
/// </summary>
public static class ActaDocumentExporter
{
    public const string WordExtension = ".docx";
    public const string PdfExtension = ".pdf";

    public static void WriteDocx(string? markdown, Stream output, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ActaDocxWriter.Write(ActaMarkdownParser.Parse(markdown), output, title);
    }

    public static void WritePdf(string? markdown, Stream output, string? title = null)
    {
        ArgumentNullException.ThrowIfNull(output);
        ActaPdfWriter.Write(ActaMarkdownParser.Parse(markdown), output, title);
    }

    public static byte[] ToDocx(string? markdown, string? title = null)
    {
        using var stream = new MemoryStream();
        WriteDocx(markdown, stream, title);
        return stream.ToArray();
    }

    public static byte[] ToPdf(string? markdown, string? title = null)
    {
        using var stream = new MemoryStream();
        WritePdf(markdown, stream, title);
        return stream.ToArray();
    }

    /// <summary>Ruta hermana de un archivo .md con otra extensión (acta_x.md → acta_x.docx).</summary>
    public static string SiblingPath(string markdownPath, string extension) =>
        Path.ChangeExtension(markdownPath, extension);
}
