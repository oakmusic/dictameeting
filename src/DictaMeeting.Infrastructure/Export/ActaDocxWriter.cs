using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace DictaMeeting.Infrastructure.Export;

/// <summary>
/// Escribe el acta como documento Word (.docx) con estilos reales (Título 1–6, Cita, Párrafo de lista),
/// listas con numeración de Word, tablas, enlaces, separadores y número de página en el pie.
/// </summary>
internal static class ActaDocxWriter
{
    private const string BodyFont = "Calibri";
    private const string CodeFont = "Consolas";
    private const string SymbolFont = "Segoe UI Symbol";
    private const string AccentColor = "2E74B5";
    private const string DarkColor = "1F3864";
    private const string BorderColor = "BFBFBF";

    // A4 con márgenes de 2,2 cm (twips)
    private const int PageWidth = 11906;
    private const int PageHeight = 16838;
    private const int MarginSide = 1247;
    private const int MarginVertical = 1134;
    private const int ContentWidth = PageWidth - 2 * MarginSide;

    private const int BulletAbstractId = 1;
    private const int OrderedAbstractId = 2;
    private const int BulletNumId = 1;

    public static void Write(ActaDocumentModel model, Stream output, string? title)
    {
        using var document = WordprocessingDocument.Create(output, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        main.Document = new Document(new Body());

        AddStyles(main);
        var orderedNumIds = AddNumbering(main, model);
        var footerId = AddFooter(main);

        var body = main.Document.Body!;
        foreach (var block in model.Blocks)
        {
            switch (block)
            {
                case DocParagraph paragraph:
                    body.Append(BuildParagraph(main, paragraph, orderedNumIds));
                    break;
                case DocRule:
                    body.Append(BuildRule());
                    break;
                case DocTable table when table.ColumnCount > 0:
                    body.Append(BuildTable(main, table));
                    // Word une dos tablas seguidas: un párrafo vacío las separa
                    body.Append(new Paragraph(new ParagraphProperties(new SpacingBetweenLines { After = "60" })));
                    break;
            }
        }

        body.Append(new SectionProperties(
            new FooterReference { Type = HeaderFooterValues.Default, Id = footerId },
            new PageSize { Width = PageWidth, Height = PageHeight },
            new PageMargin
            {
                Top = MarginVertical, Bottom = MarginVertical,
                Left = (uint)MarginSide, Right = (uint)MarginSide,
                Header = 567, Footer = 567, Gutter = 0
            }));

        var props = document.PackageProperties;
        props.Title = ActaMarkdownParser.CleanXmlText(title ?? model.FirstHeading ?? "Acta");
        props.Creator = "DictaMeeting";
        props.Created = DateTime.UtcNow;
        props.Modified = DateTime.UtcNow;

        main.Document.Save();
    }

    // ---------------------------------------------------------------- Bloques

    private static Paragraph BuildParagraph(MainDocumentPart main, DocParagraph block, IReadOnlyDictionary<int, int> orderedNumIds)
    {
        var pPr = new ParagraphProperties();
        switch (block.Kind)
        {
            case DocParagraphKind.Heading:
                pPr.Append(new ParagraphStyleId { Val = $"Heading{block.HeadingLevel}" });
                break;

            case DocParagraphKind.ListItem:
                pPr.Append(new ParagraphStyleId { Val = "ListParagraph" });
                if (block.IsListContinuation)
                {
                    pPr.Append(new Indentation { Left = ListIndent(block.ListLevel).ToString() });
                }
                else
                {
                    var numId = block.IsOrderedList && orderedNumIds.TryGetValue(block.ListId, out var id) ? id : BulletNumId;
                    pPr.Append(new NumberingProperties(
                        new NumberingLevelReference { Val = Math.Min(block.ListLevel, 8) },
                        new NumberingId { Val = numId }));
                }
                break;

            case DocParagraphKind.Quote:
                pPr.Append(new ParagraphStyleId { Val = "Quote" });
                if (block.QuoteLevel > 1)
                {
                    pPr.Append(new Indentation { Left = (284 + 284 * block.QuoteLevel).ToString() });
                }
                break;

            case DocParagraphKind.Code:
                pPr.Append(new ParagraphStyleId { Val = "CodeBlock" });
                break;
        }

        var paragraph = new Paragraph(pPr);
        AppendRuns(main, paragraph, block.Runs);
        return paragraph;
    }

    private static Paragraph BuildRule() =>
        new(new ParagraphProperties(
            new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 6, Space = 1, Color = BorderColor }),
            new SpacingBetweenLines { Before = "120", After = "240" }));

    private static Table BuildTable(MainDocumentPart main, DocTable table)
    {
        var columns = table.ColumnCount;
        var columnWidth = ContentWidth / columns;

        var tbl = new Table(new TableProperties(
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4, Color = BorderColor },
                new BottomBorder { Val = BorderValues.Single, Size = 4, Color = BorderColor },
                new LeftBorder { Val = BorderValues.Single, Size = 4, Color = BorderColor },
                new RightBorder { Val = BorderValues.Single, Size = 4, Color = BorderColor },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = BorderColor },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = BorderColor }),
            new TableCellMarginDefault(
                new TopMargin { Width = "60", Type = TableWidthUnitValues.Dxa },
                new TableCellLeftMargin { Width = 100, Type = TableWidthValues.Dxa },
                new BottomMargin { Width = "60", Type = TableWidthUnitValues.Dxa },
                new TableCellRightMargin { Width = 100, Type = TableWidthValues.Dxa })));

        var grid = new TableGrid();
        for (var i = 0; i < columns; i++) grid.Append(new GridColumn { Width = columnWidth.ToString() });
        tbl.Append(grid);

        foreach (var row in table.Rows)
        {
            var tr = new TableRow();
            if (row.IsHeader)
            {
                tr.Append(new TableRowProperties(new TableHeader(), new CantSplit()));
            }

            for (var c = 0; c < columns; c++)
            {
                var runs = c < row.Cells.Count ? row.Cells[c] : Array.Empty<TextRun>();
                var align = c < table.Alignments.Count ? table.Alignments[c] : DocCellAlign.Left;

                var pPr = new ParagraphProperties(
                    new SpacingBetweenLines { Before = "0", After = "0" },
                    new Justification
                    {
                        Val = align switch
                        {
                            DocCellAlign.Center => JustificationValues.Center,
                            DocCellAlign.Right => JustificationValues.Right,
                            _ => JustificationValues.Left
                        }
                    });
                var paragraph = new Paragraph(pPr);
                AppendRuns(main, paragraph, row.IsHeader ? runs.Select(r => r with { Style = r.Style | TextStyle.Bold }).ToList() : runs);

                var tcPr = new TableCellProperties(new TableCellWidth { Width = columnWidth.ToString(), Type = TableWidthUnitValues.Dxa });
                if (row.IsHeader)
                {
                    tcPr.Append(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = "DCE6F2" });
                }
                tr.Append(new TableCell(tcPr, paragraph));
            }
            tbl.Append(tr);
        }

        return tbl;
    }

    // ---------------------------------------------------------------- Texto

    private static void AppendRuns(MainDocumentPart main, OpenXmlElement paragraph, IEnumerable<TextRun> runs)
    {
        foreach (var run in runs)
        {
            if (run.IsBreak)
            {
                paragraph.Append(new Run(new Break()));
                continue;
            }

            var element = BuildRun(run, isLink: run.LinkUrl != null);
            if (run.LinkUrl != null && TryCreateUri(run.LinkUrl, out var uri))
            {
                var relationship = main.AddHyperlinkRelationship(uri, uri.IsAbsoluteUri);
                paragraph.Append(new Hyperlink(element) { Id = relationship.Id, History = true });
            }
            else
            {
                paragraph.Append(element);
            }
        }
    }

    private static Run BuildRun(TextRun run, bool isLink)
    {
        var rPr = new RunProperties();
        if (isLink) rPr.Append(new RunStyle { Val = "Hyperlink" });
        else if (run.Code) rPr.Append(new RunStyle { Val = "InlineCode" });
        if (run.Symbol) rPr.Append(new RunFonts { Ascii = SymbolFont, HighAnsi = SymbolFont, ComplexScript = SymbolFont });
        if (run.Bold) rPr.Append(new Bold());
        if (run.Italic) rPr.Append(new Italic());
        if (run.Strike) rPr.Append(new Strike());

        var result = new Run();
        if (rPr.HasChildren) result.Append(rPr);

        var text = ActaMarkdownParser.CleanXmlText(run.Text).Replace("\r", string.Empty);
        var parts = text.Split('\t');
        for (var i = 0; i < parts.Length; i++)
        {
            if (i > 0) result.Append(new TabChar());
            if (parts[i].Length > 0) result.Append(new Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
        }
        return result;
    }

    private static bool TryCreateUri(string url, out Uri uri)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out uri!) &&
            (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeMailto))
        {
            return true;
        }
        uri = null!;
        return false;
    }

    // ---------------------------------------------------------------- Partes del paquete

    private static int ListIndent(int level) => 425 * (Math.Min(level, 8) + 1);

    private static IReadOnlyDictionary<int, int> AddNumbering(MainDocumentPart main, ActaDocumentModel model)
    {
        var numbering = new Numbering();

        var bullets = new AbstractNum { AbstractNumberId = BulletAbstractId };
        bullets.Append(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel });
        string[] bulletChars = { "•", "◦", "▪" };
        for (var lvl = 0; lvl < 9; lvl++)
        {
            bullets.Append(new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = NumberFormatValues.Bullet },
                new LevelText { Val = bulletChars[lvl % bulletChars.Length] },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new PreviousParagraphProperties(new Indentation { Left = ListIndent(lvl).ToString(), Hanging = "283" }),
                new NumberingSymbolRunProperties(new RunFonts { Ascii = BodyFont, HighAnsi = BodyFont }, new Color { Val = AccentColor }))
            { LevelIndex = lvl });
        }

        var ordered = new AbstractNum { AbstractNumberId = OrderedAbstractId };
        ordered.Append(new MultiLevelType { Val = MultiLevelValues.HybridMultilevel });
        for (var lvl = 0; lvl < 9; lvl++)
        {
            ordered.Append(new Level(
                new StartNumberingValue { Val = 1 },
                new NumberingFormat { Val = NumberFormatValues.Decimal },
                new LevelText { Val = $"%{lvl + 1}." },
                new LevelJustification { Val = LevelJustificationValues.Left },
                new PreviousParagraphProperties(new Indentation { Left = ListIndent(lvl).ToString(), Hanging = "340" }))
            { LevelIndex = lvl });
        }

        numbering.Append(bullets, ordered);
        numbering.Append(new NumberingInstance(new AbstractNumId { Val = BulletAbstractId }) { NumberID = BulletNumId });

        // Cada lista numerada del Markdown cuenta desde su propio inicio
        var orderedNumIds = new Dictionary<int, int>();
        var nextNumId = BulletNumId + 1;
        foreach (var paragraph in model.Blocks.OfType<DocParagraph>().Where(p => p.IsOrderedList && p.ListLabel != null))
        {
            if (orderedNumIds.ContainsKey(paragraph.ListId)) continue;
            var numId = nextNumId++;
            orderedNumIds[paragraph.ListId] = numId;
            numbering.Append(new NumberingInstance(
                new AbstractNumId { Val = OrderedAbstractId },
                new LevelOverride(new StartOverrideNumberingValue { Val = Math.Max(0, paragraph.ListStart) })
                {
                    LevelIndex = Math.Min(paragraph.ListLevel, 8)
                })
            { NumberID = numId });
        }

        var part = main.AddNewPart<NumberingDefinitionsPart>();
        part.Numbering = numbering;
        return orderedNumIds;
    }

    private static string AddFooter(MainDocumentPart main)
    {
        var footerPart = main.AddNewPart<FooterPart>();
        RunProperties Gray() => new(new Color { Val = "808080" }, new FontSize { Val = "18" });

        footerPart.Footer = new Footer(new Paragraph(
            new ParagraphProperties(new Justification { Val = JustificationValues.Center }, new SpacingBetweenLines { After = "0" }),
            new SimpleField(new Run(Gray(), new Text("1"))) { Instruction = " PAGE " },
            new Run(Gray(), new Text(" / ") { Space = SpaceProcessingModeValues.Preserve }),
            new SimpleField(new Run(Gray(), new Text("1"))) { Instruction = " NUMPAGES " }));
        return main.GetIdOfPart(footerPart);
    }

    private static void AddStyles(MainDocumentPart main)
    {
        var styles = new Styles();

        styles.Append(new DocDefaults(
            new RunPropertiesDefault(new RunPropertiesBaseStyle(
                new RunFonts { Ascii = BodyFont, HighAnsi = BodyFont, EastAsia = BodyFont, ComplexScript = BodyFont },
                new FontSize { Val = "22" },
                new FontSizeComplexScript { Val = "22" },
                new Languages { Val = "es-ES" })),
            new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                new SpacingBetweenLines { After = "120", Line = "276", LineRule = LineSpacingRuleValues.Auto }))));

        styles.Append(new Style(
            new StyleName { Val = "Normal" },
            new PrimaryStyle(),
            new StyleRunProperties(new Color { Val = "262626" }))
        { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });

        (int Size, string Color, bool Italic, int Before, int After)[] headings =
        {
            (36, DarkColor, false, 360, 160),
            (28, AccentColor, false, 320, 120),
            (24, DarkColor, false, 240, 80),
            (22, "404040", false, 200, 60),
            (22, "404040", true, 160, 60),
            (21, "595959", true, 160, 60)
        };
        for (var i = 0; i < headings.Length; i++)
        {
            var h = headings[i];
            var pPr = new StyleParagraphProperties(
                new KeepNext(),
                new KeepLines(),
                new SpacingBetweenLines { Before = h.Before.ToString(), After = h.After.ToString() },
                new OutlineLevel { Val = i });
            if (i == 0)
            {
                pPr.Append(new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 8, Space = 4, Color = AccentColor }));
            }

            var rPr = new StyleRunProperties(new Bold(), new Color { Val = h.Color }, new FontSize { Val = h.Size.ToString() }, new FontSizeComplexScript { Val = h.Size.ToString() });
            if (h.Italic) rPr.Append(new Italic());

            styles.Append(new Style(
                new StyleName { Val = $"heading {i + 1}" },
                new BasedOn { Val = "Normal" },
                new NextParagraphStyle { Val = "Normal" },
                new UIPriority { Val = 9 },
                new PrimaryStyle(),
                pPr,
                rPr)
            { Type = StyleValues.Paragraph, StyleId = $"Heading{i + 1}" });
        }

        styles.Append(new Style(
            new StyleName { Val = "List Paragraph" },
            new BasedOn { Val = "Normal" },
            new UIPriority { Val = 34 },
            new PrimaryStyle(),
            new StyleParagraphProperties(new SpacingBetweenLines { After = "60" }, new ContextualSpacing()))
        { Type = StyleValues.Paragraph, StyleId = "ListParagraph" });

        styles.Append(new Style(
            new StyleName { Val = "Quote" },
            new BasedOn { Val = "Normal" },
            new NextParagraphStyle { Val = "Normal" },
            new UIPriority { Val = 29 },
            new PrimaryStyle(),
            new StyleParagraphProperties(
                new ParagraphBorders(new LeftBorder { Val = BorderValues.Single, Size = 18, Space = 8, Color = "A5A5A5" }),
                new Indentation { Left = "567" }),
            new StyleRunProperties(new Italic(), new Color { Val = "404040" }))
        { Type = StyleValues.Paragraph, StyleId = "Quote" });

        styles.Append(new Style(
            new StyleName { Val = "Code Block" },
            new BasedOn { Val = "Normal" },
            new UIPriority { Val = 39 },
            new StyleParagraphProperties(
                new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = "F3F4F6" },
                new SpacingBetweenLines { After = "120", Line = "240", LineRule = LineSpacingRuleValues.Auto }),
            new StyleRunProperties(
                new RunFonts { Ascii = CodeFont, HighAnsi = CodeFont, ComplexScript = CodeFont },
                new FontSize { Val = "19" }))
        { Type = StyleValues.Paragraph, StyleId = "CodeBlock" });

        styles.Append(new Style(
            new StyleName { Val = "Hyperlink" },
            new UIPriority { Val = 99 },
            new StyleRunProperties(new Color { Val = "0563C1" }, new Underline { Val = UnderlineValues.Single }))
        { Type = StyleValues.Character, StyleId = "Hyperlink" });

        styles.Append(new Style(
            new StyleName { Val = "Inline Code" },
            new UIPriority { Val = 99 },
            new StyleRunProperties(
                new RunFonts { Ascii = CodeFont, HighAnsi = CodeFont, ComplexScript = CodeFont },
                new FontSize { Val = "20" },
                new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = "F3F4F6" }))
        { Type = StyleValues.Character, StyleId = "InlineCode" });

        var part = main.AddNewPart<StyleDefinitionsPart>();
        part.Styles = styles;
    }
}
