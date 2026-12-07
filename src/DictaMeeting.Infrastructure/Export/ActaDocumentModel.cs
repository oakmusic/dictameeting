using System.Text;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using MdTable = Markdig.Extensions.Tables.Table;

namespace DictaMeeting.Infrastructure.Export;

/// <summary>Estilo de un fragmento de texto del acta.</summary>
[Flags]
internal enum TextStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
    /// <summary>Casilla de lista de tareas (☐/☑): se escribe con una fuente de símbolos.</summary>
    Symbol = 16
}

/// <summary>Fragmento de texto con un estilo uniforme. <see cref="IsBreak"/> marca un salto de línea.</summary>
internal sealed record TextRun(string Text, TextStyle Style, string? LinkUrl = null, bool IsBreak = false)
{
    public static TextRun Break { get; } = new(string.Empty, TextStyle.None, null, true);
    public bool Bold => Style.HasFlag(TextStyle.Bold);
    public bool Italic => Style.HasFlag(TextStyle.Italic);
    public bool Strike => Style.HasFlag(TextStyle.Strike);
    public bool Code => Style.HasFlag(TextStyle.Code);
    public bool Symbol => Style.HasFlag(TextStyle.Symbol);
}

internal enum DocParagraphKind
{
    Body,
    Heading,
    ListItem,
    Quote,
    Code
}

internal enum DocCellAlign
{
    Left,
    Center,
    Right
}

internal abstract record DocBlock;

internal sealed record DocParagraph(DocParagraphKind Kind, IReadOnlyList<TextRun> Runs) : DocBlock
{
    /// <summary>1–6 para los títulos.</summary>
    public int HeadingLevel { get; init; }

    /// <summary>Profundidad de la lista (0 = primer nivel).</summary>
    public int ListLevel { get; init; }

    /// <summary>Viñeta o número («•», «3.»). Nulo en los párrafos de continuación de un elemento.</summary>
    public string? ListLabel { get; init; }

    public bool IsOrderedList { get; init; }

    /// <summary>Identificador de la lista Markdown a la que pertenece: cada lista numerada empieza su propia cuenta.</summary>
    public int ListId { get; init; }

    public int ListStart { get; init; } = 1;

    /// <summary>Niveles de cita (&gt;) que envuelven el párrafo.</summary>
    public int QuoteLevel { get; init; }

    public bool IsListContinuation => Kind == DocParagraphKind.ListItem && ListLabel == null;
}

/// <summary>Separador horizontal (---).</summary>
internal sealed record DocRule : DocBlock;

internal sealed record DocTableRow(bool IsHeader, IReadOnlyList<IReadOnlyList<TextRun>> Cells);

internal sealed record DocTable(IReadOnlyList<DocTableRow> Rows, IReadOnlyList<DocCellAlign> Alignments) : DocBlock
{
    /// <summary>
    /// Columnas reales: las de la fila más larga. Markdig cuenta una definición de columna de más cuando las filas
    /// terminan en «|», así que las alineaciones solo deciden si no hay filas.
    /// </summary>
    public int ColumnCount => Rows.Count == 0 ? Alignments.Count : Rows.Max(r => r.Cells.Count);
}

/// <summary>El acta ya analizada: una lista plana de bloques que los escritores de Word y PDF recorren.</summary>
internal sealed class ActaDocumentModel
{
    public List<DocBlock> Blocks { get; } = new();

    /// <summary>Texto del primer título de nivel 1, si lo hay.</summary>
    public string? FirstHeading { get; set; }
}

/// <summary>
/// Convierte el Markdown del acta (Markdig) en <see cref="ActaDocumentModel"/>: títulos, párrafos, negritas,
/// cursivas, tachados, código, enlaces, listas anidadas y numeradas, citas, tablas y separadores.
/// </summary>
internal static class ActaMarkdownParser
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseGridTables()
        .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough)
        .UseTaskLists()
        .UseAutoLinks()
        .Build();

    private static readonly string[] Bullets = { "•", "◦", "▪" };

    private sealed class ListContext
    {
        public int Level;
        public string? PendingLabel;
        public bool Ordered;
        public int ListId;
        public int Start;
    }

    private sealed class State
    {
        public int NextListId;
        public ActaDocumentModel Model = new();
    }

    public static ActaDocumentModel Parse(string? markdown)
    {
        var state = new State();
        var document = Markdown.Parse(markdown ?? string.Empty, Pipeline);
        VisitContainer(document, state, list: null, quoteLevel: 0);
        return state.Model;
    }

    private static void VisitContainer(ContainerBlock container, State state, ListContext? list, int quoteLevel)
    {
        foreach (var block in container)
        {
            VisitBlock(block, state, list, quoteLevel);
        }
    }

    private static void VisitBlock(Block block, State state, ListContext? list, int quoteLevel)
    {
        var blocks = state.Model.Blocks;
        switch (block)
        {
            case HeadingBlock heading:
            {
                var runs = ReadInlines(heading.Inline);
                if (heading.Level == 1 && state.Model.FirstHeading == null)
                {
                    state.Model.FirstHeading = string.Concat(runs.Where(r => !r.IsBreak).Select(r => r.Text)).Trim();
                }
                FlushPendingLabel(state, list, quoteLevel);
                blocks.Add(new DocParagraph(DocParagraphKind.Heading, runs)
                {
                    HeadingLevel = Math.Clamp(heading.Level, 1, 6),
                    QuoteLevel = quoteLevel
                });
                break;
            }

            case ParagraphBlock paragraph:
                AddTextParagraph(ReadInlines(paragraph.Inline), state, list, quoteLevel);
                break;

            case ListBlock listBlock:
            {
                FlushPendingLabel(state, list, quoteLevel);
                var listId = ++state.NextListId;
                var level = list == null ? 0 : list.Level + 1;
                var start = 1;
                if (listBlock.IsOrdered && int.TryParse(listBlock.OrderedStart, out var parsedStart))
                {
                    start = parsedStart;
                }

                var number = start;
                foreach (var child in listBlock)
                {
                    if (child is not ListItemBlock item) continue;
                    var label = listBlock.IsOrdered
                        ? $"{number++}{(listBlock.OrderedDelimiter == ')' ? ")" : ".")}"
                        : Bullets[level % Bullets.Length];
                    var itemContext = new ListContext
                    {
                        Level = level,
                        PendingLabel = label,
                        Ordered = listBlock.IsOrdered,
                        ListId = listId,
                        Start = start
                    };
                    VisitContainer(item, state, itemContext, quoteLevel);
                    // Elemento vacío: la viñeta se escribe igualmente
                    FlushPendingLabel(state, itemContext, quoteLevel);
                }
                break;
            }

            case QuoteBlock quote:
                FlushPendingLabel(state, list, quoteLevel);
                VisitContainer(quote, state, list, quoteLevel + 1);
                break;

            case ThematicBreakBlock:
                FlushPendingLabel(state, list, quoteLevel);
                blocks.Add(new DocRule());
                break;

            case CodeBlock code:
            {
                FlushPendingLabel(state, list, quoteLevel);
                var runs = new List<TextRun>();
                var lines = code.Lines.ToString().Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n').Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (i > 0) runs.Add(TextRun.Break);
                    var line = lines[i].Replace("\t", "    ");
                    if (line.Length > 0) runs.Add(new TextRun(line, TextStyle.Code));
                }
                blocks.Add(new DocParagraph(DocParagraphKind.Code, runs) { QuoteLevel = quoteLevel, ListLevel = list?.Level ?? 0 });
                break;
            }

            case MdTable table:
                FlushPendingLabel(state, list, quoteLevel);
                blocks.Add(ReadTable(table));
                break;

            case HtmlBlock html:
            {
                var text = StripHtml(html.Lines.ToString());
                if (!string.IsNullOrWhiteSpace(text))
                {
                    AddTextParagraph(new List<TextRun> { new(text.Trim(), TextStyle.None) }, state, list, quoteLevel);
                }
                break;
            }

            case LinkReferenceDefinitionGroup:
            case LinkReferenceDefinition:
                break;

            case ContainerBlock other:
                VisitContainer(other, state, list, quoteLevel);
                break;

            case LeafBlock leaf:
            {
                var runs = leaf.Inline != null ? ReadInlines(leaf.Inline) : new List<TextRun>();
                if (runs.Count == 0 && leaf.Lines.Count > 0)
                {
                    var text = leaf.Lines.ToString();
                    if (!string.IsNullOrWhiteSpace(text)) runs.Add(new TextRun(text.Trim(), TextStyle.None));
                }
                if (runs.Count > 0) AddTextParagraph(runs, state, list, quoteLevel);
                break;
            }
        }
    }

    private static void AddTextParagraph(List<TextRun> runs, State state, ListContext? list, int quoteLevel)
    {
        if (list != null)
        {
            state.Model.Blocks.Add(new DocParagraph(DocParagraphKind.ListItem, runs)
            {
                ListLevel = list.Level,
                ListLabel = list.PendingLabel,
                IsOrderedList = list.Ordered,
                ListId = list.ListId,
                ListStart = list.Start,
                QuoteLevel = quoteLevel
            });
            list.PendingLabel = null;
            return;
        }

        state.Model.Blocks.Add(new DocParagraph(quoteLevel > 0 ? DocParagraphKind.Quote : DocParagraphKind.Body, runs)
        {
            QuoteLevel = quoteLevel
        });
    }

    /// <summary>Un elemento de lista que empieza con algo que no es un párrafo (otra lista, una tabla…) recibe antes su viñeta.</summary>
    private static void FlushPendingLabel(State state, ListContext? list, int quoteLevel)
    {
        if (list?.PendingLabel == null) return;
        AddTextParagraph(new List<TextRun>(), state, list, quoteLevel);
    }

    private static DocTable ReadTable(MdTable table)
    {
        var alignments = table.ColumnDefinitions
            .Select(c => c.Alignment switch
            {
                TableColumnAlign.Center => DocCellAlign.Center,
                TableColumnAlign.Right => DocCellAlign.Right,
                _ => DocCellAlign.Left
            })
            .ToList();

        var rows = new List<DocTableRow>();
        foreach (var rowBlock in table)
        {
            if (rowBlock is not TableRow row) continue;
            var cells = new List<IReadOnlyList<TextRun>>();
            foreach (var cellBlock in row)
            {
                if (cellBlock is not TableCell cell) continue;
                var cellRuns = new List<TextRun>();
                foreach (var inner in cell)
                {
                    var innerRuns = inner switch
                    {
                        LeafBlock leaf when leaf.Inline != null => ReadInlines(leaf.Inline),
                        LeafBlock leaf => new List<TextRun> { new(leaf.Lines.ToString(), TextStyle.None) },
                        _ => new List<TextRun>()
                    };
                    if (cellRuns.Count > 0 && innerRuns.Count > 0) cellRuns.Add(TextRun.Break);
                    cellRuns.AddRange(innerRuns);
                }
                cells.Add(cellRuns);
            }
            rows.Add(new DocTableRow(row.IsHeader, cells));
        }

        return new DocTable(rows, alignments);
    }

    private static List<TextRun> ReadInlines(ContainerInline? container)
    {
        var runs = new List<TextRun>();
        if (container != null) VisitInlines(container, TextStyle.None, null, runs);
        return Merge(runs);
    }

    private static void VisitInlines(ContainerInline container, TextStyle style, string? link, List<TextRun> runs)
    {
        foreach (var inline in container)
        {
            switch (inline)
            {
                case LiteralInline literal:
                    Add(runs, literal.Content.ToString(), style, link);
                    break;

                case EmphasisInline emphasis:
                {
                    var newStyle = style;
                    if (emphasis.DelimiterChar == '~')
                    {
                        newStyle |= TextStyle.Strike;
                    }
                    else if (emphasis.DelimiterCount >= 3)
                    {
                        newStyle |= TextStyle.Bold | TextStyle.Italic;
                    }
                    else if (emphasis.DelimiterCount == 2)
                    {
                        newStyle |= TextStyle.Bold;
                    }
                    else
                    {
                        newStyle |= TextStyle.Italic;
                    }
                    VisitInlines(emphasis, newStyle, link, runs);
                    break;
                }

                case CodeInline code:
                    Add(runs, code.Content, style | TextStyle.Code, link);
                    break;

                case LinkInline linkInline when linkInline.IsImage:
                {
                    // Las imágenes no se incrustan: se deja su texto alternativo
                    var altRuns = new List<TextRun>();
                    VisitInlines(linkInline, style | TextStyle.Italic, null, altRuns);
                    if (altRuns.Count == 0 && !string.IsNullOrWhiteSpace(linkInline.Url))
                    {
                        altRuns.Add(new TextRun(linkInline.Url, style | TextStyle.Italic));
                    }
                    runs.AddRange(altRuns);
                    break;
                }

                case LinkInline linkInline:
                {
                    var url = string.IsNullOrWhiteSpace(linkInline.Url) ? link : linkInline.Url;
                    var before = runs.Count;
                    VisitInlines(linkInline, style, url, runs);
                    if (runs.Count == before && !string.IsNullOrWhiteSpace(url))
                    {
                        Add(runs, url, style, url);
                    }
                    break;
                }

                case AutolinkInline autolink:
                    Add(runs, autolink.Url, style, autolink.IsEmail ? "mailto:" + autolink.Url : autolink.Url);
                    break;

                case LineBreakInline lineBreak:
                    if (lineBreak.IsHard) runs.Add(TextRun.Break);
                    else Add(runs, " ", style, link);
                    break;

                case HtmlEntityInline entity:
                    Add(runs, entity.Transcoded.ToString(), style, link);
                    break;

                case HtmlInline html:
                    if (html.Tag.StartsWith("<br", StringComparison.OrdinalIgnoreCase)) runs.Add(TextRun.Break);
                    break;

                case TaskList task:
                    runs.Add(new TextRun(task.Checked ? "☑ " : "☐ ", TextStyle.Symbol));
                    break;

                case ContainerInline other:
                    VisitInlines(other, style, link, runs);
                    break;

                default:
                    var text = inline.ToString();
                    if (!string.IsNullOrEmpty(text)) Add(runs, text, style, link);
                    break;
            }
        }
    }

    private static void Add(List<TextRun> runs, string? text, TextStyle style, string? link)
    {
        if (string.IsNullOrEmpty(text)) return;
        runs.Add(new TextRun(text, style, link));
    }

    /// <summary>Une fragmentos contiguos con el mismo estilo y enlace.</summary>
    private static List<TextRun> Merge(List<TextRun> runs)
    {
        var merged = new List<TextRun>(runs.Count);
        foreach (var run in runs)
        {
            if (merged.Count > 0)
            {
                var last = merged[^1];
                if (!last.IsBreak && !run.IsBreak && last.Style == run.Style && last.LinkUrl == run.LinkUrl)
                {
                    merged[^1] = last with { Text = last.Text + run.Text };
                    continue;
                }
            }
            merged.Add(run);
        }

        // Sin saltos de línea sobrantes al principio ni al final
        while (merged.Count > 0 && merged[0].IsBreak) merged.RemoveAt(0);
        while (merged.Count > 0 && merged[^1].IsBreak) merged.RemoveAt(merged.Count - 1);
        return merged;
    }

    private static string StripHtml(string html)
    {
        var sb = new StringBuilder(html.Length);
        var inTag = false;
        foreach (var c in html)
        {
            if (c == '<') { inTag = true; continue; }
            if (c == '>') { inTag = false; continue; }
            if (!inTag) sb.Append(c);
        }
        return System.Net.WebUtility.HtmlDecode(sb.ToString());
    }

    /// <summary>Quita los caracteres que no son válidos en XML (Word no abriría el documento).</summary>
    public static string CleanXmlText(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        StringBuilder? sb = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            bool valid;
            if (char.IsHighSurrogate(c))
            {
                valid = i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]);
                if (valid)
                {
                    sb?.Append(c).Append(text[i + 1]);
                    i++;
                    continue;
                }
            }
            else if (char.IsLowSurrogate(c))
            {
                valid = false;
            }
            else
            {
                valid = c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF);
            }

            if (!valid)
            {
                sb ??= new StringBuilder(text, 0, i, text.Length);
                continue;
            }
            sb?.Append(c);
        }
        return sb?.ToString() ?? text;
    }
}
