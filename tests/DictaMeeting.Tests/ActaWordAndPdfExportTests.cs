using DictaMeeting.App.ViewModels;
using DictaMeeting.Infrastructure.Export;
using DictaMeeting.Infrastructure.Persistence;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Exporters;
using DictaMeeting.Meetings.Models;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PdfSharp.Pdf.IO;

namespace DictaMeeting.Tests;

/// <summary>
/// v1.11.0: cada acta se guarda también en Word y PDF con el formato del Markdown, y el panel lateral
/// puede ampliarse hasta dejar la transcripción en su mínimo.
/// </summary>
public class ActaWordAndPdfExportTests : IDisposable
{
    private const string SampleActa = """
        # Acta de la Reunión

        ## Información General

        - **Título:** Comité Asesor
        - **Fecha:** 06/12/2026
          - Sub-punto con *cursiva* y `código`
        - [Enlace al proyecto](https://example.com/proyecto)

        ### Resumen Ejecutivo

        Se revisaron los avances con **negrita**, *cursiva*, ***ambas*** y ~~tachado~~.
        Segunda línea del mismo párrafo.

        ---

        1. Primer acuerdo
        2. Segundo acuerdo
        3. Tercer acuerdo

        > Cita destacada de un participante.

        | Responsable | Tarea | Fecha |
        |:------------|:-----:|------:|
        | Ana | Preparar informe | 15/03 |
        | Luis | Revisar **presupuesto** | 19/03 |

        - [x] Tarea hecha
        - [ ] Tarea pendiente ✅ 📌

        ```
        codigo literal
        ```
        """;

    private readonly string _baseDir;

    public ActaWordAndPdfExportTests()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "DictaMeeting_ActaDocs_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_baseDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_baseDir, true); } catch { }
    }

    [Fact]
    public void Docx_KeepsHeadingsListsEmphasisTablesAndRules()
    {
        var bytes = ActaDocumentExporter.ToDocx(SampleActa, "Comité Asesor");

        using var stream = new MemoryStream(bytes);
        using var doc = WordprocessingDocument.Open(stream, false);
        var body = doc.MainDocumentPart!.Document.Body!;
        var paragraphs = body.Elements<Paragraph>().ToList();

        string? StyleOf(Paragraph p) => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value;

        Assert.Contains(paragraphs, p => StyleOf(p) == "Heading1" && p.InnerText == "Acta de la Reunión");
        Assert.Contains(paragraphs, p => StyleOf(p) == "Heading2" && p.InnerText == "Información General");
        Assert.Contains(paragraphs, p => StyleOf(p) == "Heading3" && p.InnerText == "Resumen Ejecutivo");

        // Listas con numeración real de Word: viñetas (nivel 0 y 1) y lista numerada
        var listItems = paragraphs.Where(p => p.ParagraphProperties?.NumberingProperties != null).ToList();
        Assert.True(listItems.Count >= 8);
        Assert.Contains(listItems, p => p.ParagraphProperties!.NumberingProperties!.NumberingLevelReference!.Val!.Value == 1);
        var numIds = listItems.Select(p => p.ParagraphProperties!.NumberingProperties!.NumberingId!.Val!.Value).Distinct().ToList();
        Assert.True(numIds.Count >= 2);

        var runs = body.Descendants<Run>().ToList();
        Assert.Contains(runs, r => r.RunProperties?.Bold != null && r.InnerText.Contains("negrita"));
        Assert.Contains(runs, r => r.RunProperties?.Italic != null && r.InnerText.Contains("cursiva"));
        Assert.Contains(runs, r => r.RunProperties?.Bold != null && r.RunProperties?.Italic != null && r.InnerText.Contains("ambas"));
        Assert.Contains(runs, r => r.RunProperties?.Strike != null && r.InnerText.Contains("tachado"));
        Assert.Contains(runs, r => r.RunProperties?.RunStyle?.Val?.Value == "InlineCode" && r.InnerText == "código");

        // Enlace con relación al destino
        var link = Assert.Single(body.Descendants<Hyperlink>());
        Assert.Equal("Enlace al proyecto", link.InnerText);
        Assert.Contains(doc.MainDocumentPart.HyperlinkRelationships, r => r.Uri.ToString() == "https://example.com/proyecto");

        // Separador, cita, código y tabla con cabecera en negrita
        Assert.Contains(paragraphs, p => p.ParagraphProperties?.ParagraphBorders?.BottomBorder != null && StyleOf(p) == null);
        Assert.Contains(paragraphs, p => StyleOf(p) == "Quote");
        Assert.Contains(paragraphs, p => StyleOf(p) == "CodeBlock" && p.InnerText == "codigo literal");
        var table = Assert.Single(body.Elements<Table>());
        var rows = table.Elements<TableRow>().ToList();
        Assert.Equal(3, rows.Count);
        Assert.NotNull(rows[0].TableRowProperties?.GetFirstChild<TableHeader>());
        Assert.All(rows[0].Descendants<Run>(), r => Assert.NotNull(r.RunProperties?.Bold));

        Assert.Equal("Comité Asesor", doc.PackageProperties.Title);
        Assert.NotNull(doc.MainDocumentPart.StyleDefinitionsPart);
        Assert.NotNull(doc.MainDocumentPart.NumberingDefinitionsPart);
        Assert.Single(doc.MainDocumentPart.FooterParts);
    }

    [Fact]
    public void Pdf_IsAValidDocumentWithTitle()
    {
        var bytes = ActaDocumentExporter.ToPdf(SampleActa, "Comité Asesor");

        Assert.True(bytes.Length > 1000);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));

        using var stream = new MemoryStream(bytes);
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.True(pdf.PageCount >= 1);
        Assert.Equal("Comité Asesor", pdf.Info.Title);
    }

    [Fact]
    public void LongActa_SpansSeveralPdfPages()
    {
        var longActa = "# Acta\n\n" + string.Join("\n\n", Enumerable.Range(1, 120).Select(i => $"Párrafo {i} con **texto** de relleno para ocupar espacio en la página."));
        using var stream = new MemoryStream(ActaDocumentExporter.ToPdf(longActa));
        using var pdf = PdfReader.Open(stream, PdfDocumentOpenMode.Import);
        Assert.True(pdf.PageCount >= 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Texto plano sin formato")]
    [InlineData("- \n- \n1. \n")]
    [InlineData("<div>html <b>suelto</b></div>\n\n![imagen](foto.png)\n\nCaracteres \u0001 de control")]
    [InlineData("| a | b |\n|---|---|\n| solo una celda |")]
    public void UnusualMarkdown_StillProducesBothDocuments(string markdown)
    {
        var docx = ActaDocumentExporter.ToDocx(markdown);
        using (var stream = new MemoryStream(docx))
        using (var doc = WordprocessingDocument.Open(stream, false))
        {
            Assert.NotNull(doc.MainDocumentPart?.Document.Body);
        }

        var pdf = ActaDocumentExporter.ToPdf(markdown);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(pdf, 0, 4));
    }

    [Fact]
    public async Task SavingMeeting_WritesMarkdownWordAndPdfForEveryActa()
    {
        var repo = new LocalFileMeetingRepository(new DocumentExporter(), _baseDir);
        var meeting = new Meeting { Id = Guid.NewGuid().ToString("N"), Title = "Comité", Date = DateTime.Today, StartTime = DateTimeOffset.Now };
        meeting.ActaVersions.Add(new MeetingActaVersion
        {
            MeetingId = meeting.Id,
            Language = LanguageMode.Spanish,
            DetailLevel = ActaDetailLevel.Normal,
            MarkdownContent = SampleActa
        });

        await repo.SaveMeetingAsync(meeting);

        var dir = repo.GetMeetingDirectoryPath(meeting);
        var actasDir = Path.Combine(dir, "actas");
        var versionMd = Path.Combine(actasDir, meeting.ActaVersions[0].FileName!);
        Assert.True(File.Exists(versionMd));
        Assert.True(File.Exists(Path.ChangeExtension(versionMd, ".docx")));
        Assert.True(File.Exists(Path.ChangeExtension(versionMd, ".pdf")));

        var rootMd = Directory.GetFiles(dir, "*_acta.md").Single();
        Assert.True(File.Exists(Path.ChangeExtension(rootMd, ".docx")));
        Assert.True(File.Exists(Path.ChangeExtension(rootMd, ".pdf")));

        // Sin cambios en el Markdown no se regeneran Word ni PDF
        var pdfPath = Path.ChangeExtension(versionMd, ".pdf");
        var firstWrite = File.GetLastWriteTimeUtc(pdfPath);
        await Task.Delay(50);
        await repo.SaveMeetingAsync(meeting);
        Assert.Equal(firstWrite, File.GetLastWriteTimeUtc(pdfPath));

        // Al editar el acta se regeneran
        meeting.ActaVersions[0].MarkdownContent = SampleActa + "\n\nNuevo párrafo.";
        await repo.SaveMeetingAsync(meeting);
        Assert.NotEqual(firstWrite, File.GetLastWriteTimeUtc(pdfPath));

        // Un Word o PDF que falta (reunión de una versión anterior) se crea al guardar de nuevo
        File.Delete(Path.ChangeExtension(versionMd, ".docx"));
        await repo.SaveMeetingAsync(meeting);
        Assert.True(File.Exists(Path.ChangeExtension(versionMd, ".docx")));
    }

    [Fact]
    public async Task DeletingActaVersion_RemovesItsWordAndPdf()
    {
        var repo = new LocalFileMeetingRepository(new DocumentExporter(), _baseDir);
        var meeting = new Meeting { Id = Guid.NewGuid().ToString("N"), Title = "Comité", Date = DateTime.Today, StartTime = DateTimeOffset.Now };
        var keep = new MeetingActaVersion { MeetingId = meeting.Id, MarkdownContent = "# Acta A" };
        var remove = new MeetingActaVersion { MeetingId = meeting.Id, MarkdownContent = "# Acta B", CreatedAt = DateTime.Now.AddMinutes(1) };
        meeting.ActaVersions.Add(keep);
        meeting.ActaVersions.Add(remove);
        await repo.SaveMeetingAsync(meeting);

        var actasDir = Path.Combine(repo.GetMeetingDirectoryPath(meeting), "actas");
        var removedMd = Path.Combine(actasDir, remove.FileName!);
        Assert.True(File.Exists(Path.ChangeExtension(removedMd, ".pdf")));

        Assert.True(await repo.DeleteActaVersionAsync(meeting.Id, remove.Id));

        Assert.False(File.Exists(removedMd));
        Assert.False(File.Exists(Path.ChangeExtension(removedMd, ".docx")));
        Assert.False(File.Exists(Path.ChangeExtension(removedMd, ".pdf")));
        Assert.True(File.Exists(Path.ChangeExtension(Path.Combine(actasDir, keep.FileName!), ".pdf")));
    }

    [Fact]
    public void SidePanel_CanGrowUntilTheTranscriptReachesItsMinimum()
    {
        var layout = new WorkspaceLayoutViewModel();

        // Ventana ancha: el panel ya no se queda en 640
        var max = layout.GetMaxSidePanelWidth(1900);
        Assert.Equal(1900 - 260 - WorkspaceLayoutViewModel.SplittersWidth - WorkspaceLayoutViewModel.CenterMinWidth, max);
        Assert.True(max > 1000);

        // Con los participantes contraídos hay aún más sitio
        layout.ToggleParticipantsPanelCommand.Execute(null);
        Assert.True(layout.GetMaxSidePanelWidth(1900) > max);

        // Nunca por debajo del mínimo del panel
        Assert.Equal(WorkspaceLayoutViewModel.SideMinWidth, layout.GetMaxSidePanelWidth(600));
    }

    [Fact]
    public void WidenButton_ExpandsToTheMaximum_AndRestoresThePreviousWidth()
    {
        var layout = new WorkspaceLayoutViewModel();
        layout.CommitSidePanelWidth(420);

        layout.ToggleWideSidePanel(1200);
        Assert.True(layout.IsSidePanelWide);
        Assert.Equal(1200, layout.SidePanelWidth);

        layout.ToggleWideSidePanel(1200);
        Assert.False(layout.IsSidePanelWide);
        Assert.Equal(420, layout.SidePanelWidth);

        // Ampliar con el panel contraído lo abre
        layout.ToggleSidePanelCommand.Execute(null);
        Assert.True(layout.IsSidePanelEffectivelyCollapsed);
        layout.ToggleWideSidePanel(900);
        Assert.False(layout.IsSidePanelEffectivelyCollapsed);
        Assert.Equal(900, layout.SidePanelWidth);

        // Arrastrar el separador deja de considerarlo ampliado
        layout.CommitSidePanelWidth(700);
        Assert.False(layout.IsSidePanelWide);
    }
}
