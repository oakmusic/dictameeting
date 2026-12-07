using System.Globalization;
using System.Text;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace DictaMeeting.Infrastructure.Export;

/// <summary>
/// Escribe el acta como PDF (MigraDoc + PDFsharp, con las fuentes instaladas en Windows): títulos con jerarquía,
/// negritas, cursivas, código, enlaces, listas, citas, tablas, separadores y número de página en el pie.
/// </summary>
internal static class ActaPdfWriter
{
    private const string BodyFont = "Calibri";
    private const string CodeFont = "Consolas";
    private const string SymbolFont = "Segoe UI Symbol";
    private const string EmojiFont = "Segoe UI Emoji";

    private static readonly Color Accent = new(0x2E, 0x74, 0xB5);
    private static readonly Color Dark = new(0x1F, 0x38, 0x64);
    private static readonly Color Text = new(0x26, 0x26, 0x26);
    private static readonly Color Muted = new(0x59, 0x59, 0x59);
    private static readonly Color BorderGray = new(0xBF, 0xBF, 0xBF);
    private static readonly Color CodeBackground = new(0xF3, 0xF4, 0xF6);
    private static readonly Color HeaderBackground = new(0xDC, 0xE6, 0xF2);
    private static readonly Color LinkColor = new(0x05, 0x63, 0xC1);

    private static readonly object FontSetupLock = new();
    private static bool _fontsConfigured;

    private static readonly Unit PageWidth = Unit.FromCentimeter(21);
    private static readonly Unit SideMargin = Unit.FromCentimeter(2.2);

    public static void Write(ActaDocumentModel model, Stream output, string? title)
    {
        EnsureFonts();

        try
        {
            Render(model, output, title, useSymbolFonts: true);
        }
        catch (Exception) when (output.CanSeek)
        {
            // Una fuente de símbolos ausente no debe impedir el PDF: se repite sin emojis ni símbolos
            output.SetLength(0);
            Render(model, output, title, useSymbolFonts: false);
        }
    }

    private static void EnsureFonts()
    {
        lock (FontSetupLock)
        {
            if (_fontsConfigured) return;
            if (GlobalFontSettings.FontResolver == null)
            {
                GlobalFontSettings.FontResolver = new WindowsFontResolver();
            }
            _fontsConfigured = true;
        }
    }

    private static void Render(ActaDocumentModel model, Stream output, string? title, bool useSymbolFonts)
    {
        var document = new Document();
        document.Info.Title = title ?? model.FirstHeading ?? "Acta";
        document.Info.Author = "DictaMeeting";
        DefineStyles(document);

        var section = document.AddSection();
        var setup = section.PageSetup;
        setup.PageFormat = PageFormat.A4;
        setup.PageWidth = PageWidth;
        setup.PageHeight = Unit.FromCentimeter(29.7);
        setup.LeftMargin = SideMargin;
        setup.RightMargin = SideMargin;
        setup.TopMargin = Unit.FromCentimeter(2);
        setup.BottomMargin = Unit.FromCentimeter(2.2);
        setup.FooterDistance = Unit.FromCentimeter(1);

        var footer = section.Footers.Primary.AddParagraph();
        footer.Format.Alignment = ParagraphAlignment.Center;
        footer.Format.Font.Size = 9;
        footer.Format.Font.Color = new Color(0x80, 0x80, 0x80);
        footer.AddPageField();
        footer.AddText(" / ");
        footer.AddNumPagesField();

        var writer = new RunWriter(useSymbolFonts);
        foreach (var block in model.Blocks)
        {
            switch (block)
            {
                case DocParagraph paragraph:
                    AddParagraph(section, paragraph, writer);
                    break;
                case DocRule:
                {
                    var rule = section.AddParagraph();
                    rule.Format.Borders.Bottom.Width = 0.75;
                    rule.Format.Borders.Bottom.Color = BorderGray;
                    rule.Format.SpaceBefore = 4;
                    rule.Format.SpaceAfter = 10;
                    rule.Format.Font.Size = 4;
                    break;
                }
                case DocTable table when table.ColumnCount > 0:
                    AddTable(section, table, writer);
                    break;
            }
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        renderer.PdfDocument.Save(output, false);
    }

    private static void DefineStyles(Document document)
    {
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = BodyFont;
        normal.Font.Size = 10.5;
        normal.Font.Color = Text;
        normal.ParagraphFormat.SpaceAfter = 6;
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.12;

        (double Size, Color Color, bool Italic, double Before, double After)[] headings =
        {
            (18, Dark, false, 14, 8),
            (14, Accent, false, 16, 6),
            (12, Dark, false, 12, 4),
            (11, Muted, false, 10, 3),
            (11, Muted, true, 8, 3),
            (10.5, Muted, true, 8, 3)
        };
        for (var i = 0; i < headings.Length; i++)
        {
            var h = headings[i];
            var style = document.Styles[$"Heading{i + 1}"]!;
            style.BaseStyle = StyleNames.Normal;
            style.Font.Size = h.Size;
            style.Font.Bold = true;
            style.Font.Italic = h.Italic;
            style.Font.Color = h.Color;
            style.ParagraphFormat.SpaceBefore = h.Before;
            style.ParagraphFormat.SpaceAfter = h.After;
            style.ParagraphFormat.KeepWithNext = true;
            style.ParagraphFormat.KeepTogether = true;
            style.ParagraphFormat.OutlineLevel = (OutlineLevel)i;
            if (i == 0)
            {
                style.ParagraphFormat.Borders.Bottom.Width = 1;
                style.ParagraphFormat.Borders.Bottom.Color = Accent;
                style.ParagraphFormat.Borders.DistanceFromBottom = 3;
            }
        }

        var list = document.Styles.AddStyle("ActaList", StyleNames.Normal);
        list.ParagraphFormat.SpaceAfter = 3;

        var quote = document.Styles.AddStyle("ActaQuote", StyleNames.Normal);
        quote.Font.Italic = true;
        quote.Font.Color = new Color(0x40, 0x40, 0x40);
        quote.ParagraphFormat.Borders.Left.Width = 2.25;
        quote.ParagraphFormat.Borders.Left.Color = new Color(0xA5, 0xA5, 0xA5);
        quote.ParagraphFormat.Borders.DistanceFromLeft = 6;
        quote.ParagraphFormat.LeftIndent = Unit.FromCentimeter(0.6);
        quote.ParagraphFormat.SpaceBefore = 4;

        var code = document.Styles.AddStyle("ActaCode", StyleNames.Normal);
        code.Font.Name = CodeFont;
        code.Font.Size = 9;
        code.ParagraphFormat.Shading.Color = CodeBackground;
        code.ParagraphFormat.LineSpacingRule = LineSpacingRule.Single;
        code.ParagraphFormat.SpaceAfter = 8;
        code.ParagraphFormat.Borders.Distance = 4;
        code.ParagraphFormat.Borders.Color = CodeBackground;
        code.ParagraphFormat.Borders.Width = 0.1;

        var cell = document.Styles.AddStyle("ActaCell", StyleNames.Normal);
        cell.Font.Size = 9.5;
        cell.ParagraphFormat.SpaceAfter = 0;
        cell.ParagraphFormat.LineSpacingRule = LineSpacingRule.Single;
    }

    private static Unit ListIndent(int level) => Unit.FromCentimeter(0.75 * (Math.Min(level, 8) + 1));

    private static void AddParagraph(Section section, DocParagraph block, RunWriter writer)
    {
        var paragraph = section.AddParagraph();
        switch (block.Kind)
        {
            case DocParagraphKind.Heading:
                paragraph.Style = $"Heading{block.HeadingLevel}";
                break;

            case DocParagraphKind.ListItem:
            {
                paragraph.Style = "ActaList";
                var indent = ListIndent(block.ListLevel);
                paragraph.Format.LeftIndent = indent;
                if (!block.IsListContinuation)
                {
                    var hanging = Unit.FromCentimeter(block.IsOrderedList ? 0.6 : 0.45);
                    paragraph.Format.FirstLineIndent = -hanging.Point;
                    paragraph.Format.TabStops.AddTabStop(indent);
                    var label = paragraph.AddFormattedText(block.ListLabel!);
                    if (!block.IsOrderedList)
                    {
                        label.Color = Accent;
                        label.Font.Name = block.ListLabel == "•" ? BodyFont : SymbolFont;
                    }
                    paragraph.AddTab();
                }
                break;
            }

            case DocParagraphKind.Quote:
                paragraph.Style = "ActaQuote";
                if (block.QuoteLevel > 1)
                {
                    paragraph.Format.LeftIndent = Unit.FromCentimeter(0.6 * block.QuoteLevel);
                }
                break;

            case DocParagraphKind.Code:
                paragraph.Style = "ActaCode";
                break;
        }

        writer.Append(paragraph, block.Runs);
    }

    private static void AddTable(Section section, DocTable model, RunWriter writer)
    {
        var columns = model.ColumnCount;
        var contentWidth = PageWidth.Point - 2 * SideMargin.Point;

        var table = section.AddTable();
        table.Style = "ActaCell";
        table.Borders.Width = 0.5;
        table.Borders.Color = BorderGray;
        table.LeftPadding = 4;
        table.RightPadding = 4;
        table.TopPadding = 3;
        table.BottomPadding = 3;

        for (var c = 0; c < columns; c++)
        {
            var column = table.AddColumn(Unit.FromPoint(contentWidth / columns));
            var align = c < model.Alignments.Count ? model.Alignments[c] : DocCellAlign.Left;
            column.Format.Alignment = align switch
            {
                DocCellAlign.Center => ParagraphAlignment.Center,
                DocCellAlign.Right => ParagraphAlignment.Right,
                _ => ParagraphAlignment.Left
            };
        }

        foreach (var rowModel in model.Rows)
        {
            var row = table.AddRow();
            if (rowModel.IsHeader)
            {
                row.HeadingFormat = true;
                row.Shading.Color = HeaderBackground;
                row.Format.Font.Bold = true;
            }

            for (var c = 0; c < columns; c++)
            {
                var runs = c < rowModel.Cells.Count ? rowModel.Cells[c] : Array.Empty<TextRun>();
                var paragraph = row.Cells[c].AddParagraph();
                writer.Append(paragraph, rowModel.IsHeader ? runs.Select(r => r with { Style = r.Style | TextStyle.Bold }).ToList() : runs);
            }
        }

        // Espacio tras la tabla
        var spacer = section.AddParagraph();
        spacer.Format.SpaceAfter = 4;
        spacer.Format.Font.Size = 4;
    }

    /// <summary>
    /// Escribe fragmentos en un párrafo de MigraDoc. PDFsharp no busca glifos en otras fuentes, así que los
    /// emojis y símbolos que Calibri no tiene se escriben con Segoe UI Emoji / Segoe UI Symbol.
    /// </summary>
    private sealed class RunWriter
    {
        private readonly bool _useSymbolFonts;

        public RunWriter(bool useSymbolFonts) => _useSymbolFonts = useSymbolFonts;

        public void Append(Paragraph paragraph, IEnumerable<TextRun> runs)
        {
            foreach (var run in runs)
            {
                if (run.IsBreak)
                {
                    paragraph.AddLineBreak();
                    continue;
                }

                FormattedText target;
                if (run.LinkUrl != null && IsWebLink(run.LinkUrl))
                {
                    var link = paragraph.AddHyperlink(run.LinkUrl, HyperlinkType.Web);
                    target = link.AddFormattedText();
                    target.Color = LinkColor;
                    target.Underline = Underline.Single;
                }
                else
                {
                    target = paragraph.AddFormattedText();
                }

                if (run.Bold) target.Bold = true;
                if (run.Italic) target.Italic = true;
                if (run.Strike) target.Color = new Color(0x8C, 0x8C, 0x8C);
                if (run.Code)
                {
                    target.Font.Name = CodeFont;
                    target.Font.Size = 9.5;
                }

                foreach (var (text, font) in Segment(run.Text, run.Symbol))
                {
                    if (font == null)
                    {
                        target.AddText(text);
                    }
                    else
                    {
                        var piece = target.AddFormattedText(text);
                        piece.Font.Name = font;
                    }
                }
            }
        }

        private static bool IsWebLink(string url) =>
            url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase);

        private IEnumerable<(string Text, string? Font)> Segment(string text, bool forceSymbol)
        {
            text = text.Replace("\t", "    ").Replace("\r", string.Empty).Replace("\n", " ");
            var sb = new StringBuilder();
            string? currentFont = null;
            var first = true;

            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                var element = enumerator.GetTextElement();
                var codepoint = char.ConvertToUtf32(element, 0);

                // Selectores de variación y unión de emojis: PDFsharp no los compone
                var cleaned = new StringBuilder();
                for (var i = 0; i < element.Length; i++)
                {
                    var cp = char.ConvertToUtf32(element, i);
                    if (char.IsSurrogatePair(element, i)) i++;
                    if (cp is 0xFE0F or 0xFE0E or 0x200D || (cp >= 0x1F3FB && cp <= 0x1F3FF)) continue;
                    if (cleaned.Length > 0 && cp >= 0x1F000) break; // secuencias ZWJ: solo el primer emoji
                    cleaned.Append(char.ConvertFromUtf32(cp));
                }
                if (cleaned.Length == 0) continue;

                string? font = forceSymbol ? SymbolFont : FontFor(codepoint);
                if (font != null && !_useSymbolFonts) continue;

                if (!first && font != currentFont && sb.Length > 0)
                {
                    yield return (sb.ToString(), currentFont);
                    sb.Clear();
                }
                currentFont = font;
                first = false;
                sb.Append(cleaned);
            }

            if (sb.Length > 0) yield return (sb.ToString(), currentFont);
        }

        private static string? FontFor(int codepoint)
        {
            if (codepoint >= 0x1F000) return EmojiFont;
            if (codepoint is >= 0x2190 and <= 0x21FF) return null; // flechas: Calibri las tiene
            if (codepoint is >= 0x2300 and <= 0x2BFF) return SymbolFont;
            return null;
        }
    }
}
