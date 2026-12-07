using System.Text;
using System.Text.RegularExpressions;
using DictaMeeting.Meetings.Enums;
using DictaMeeting.Meetings.Models;

namespace DictaMeeting.Transcription.Services;

/// <summary>
/// Última barrera contra texto que no viene del audio, común a Qwen3-ASR y Whisper. Se aplica a todo lo que
/// sale del motor (transcripción final y en vivo) y corrige en lugar de descartar el segmento entero, para no
/// perder el habla real que rodea al fallo:
/// <list type="number">
/// <item>Quita letras de otros alfabetos (chino, japonés, coreano, cirílico…) cuando la reunión es en español
/// o inglés: Qwen3-ASR a veces «detecta» una tos o un ruido como chino o japonés («咳。», «マジシャンと»).</item>
/// <item>Reduce a una sola aparición los bucles de repetición dentro de un segmento («la verdad es que la
/// verdad es que la verdad es que…»), típicos de Whisper.</item>
/// <item>Elimina las rachas de segmentos consecutivos idénticos: Whisper también repite el mismo segmento
/// corto 10 o 20 veces seguidas con marcas de tiempo distintas.</item>
/// </list>
/// Es conservador: las repeticiones naturales cortas («sí, sí», «no, no, no») se conservan.
/// </summary>
public static class AsrOutputSanitizer
{
    /// <summary>Una palabra sola repetida este número de veces seguidas es un bucle («no, no, no» son 3 y se conserva).</summary>
    public const int SingleWordLoopThreshold = 4;

    /// <summary>Una frase de 2 o más palabras repetida este número de veces seguidas es un bucle.</summary>
    public const int PhraseLoopThreshold = 3;

    /// <summary>Longitud máxima, en palabras, de la frase que se busca repetida.</summary>
    public const int MaxLoopPhraseWords = 8;

    /// <summary>Segmentos consecutivos con el mismo texto a partir de los cuales se considera un bucle.</summary>
    public const int RepeatedSegmentThreshold = 3;

    private static readonly Regex MultipleSpaces = new(@"[ \t]{2,}", RegexOptions.Compiled);
    private static readonly Regex SpaceBeforePunctuation = new(@"\s+([,.;:!?…])", RegexOptions.Compiled);
    private static readonly Regex RepeatedPunctuation = new(@"([,.;:])(\s*[,.;:])+", RegexOptions.Compiled);

    /// <summary>Limpia una lista de segmentos y devuelve una nueva sin los vacíos ni las repeticiones en bucle.</summary>
    public static List<TranscriptSegment> CleanSegments(IEnumerable<TranscriptSegment> segments, LanguageMode language)
    {
        var cleaned = new List<TranscriptSegment>();
        foreach (var segment in segments)
        {
            var text = CleanText(segment.Text, language);
            if (!HasLetterOrDigit(text))
            {
                continue;
            }

            segment.Text = text;
            cleaned.Add(segment);
        }

        return RemoveRepeatedSegmentRuns(cleaned);
    }

    /// <summary>Quita alfabetos ajenos al idioma y reduce los bucles de repetición de un texto.</summary>
    public static string CleanText(string? text, LanguageMode language)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var result = RemoveForeignScripts(text, language);
        result = CollapseRepetitionLoops(result);
        return result;
    }

    /// <summary>
    /// En español, inglés o automático (español + inglés) solo tiene sentido el alfabeto latino: se quitan las
    /// letras de otros alfabetos y la puntuación de ancho completo que las acompaña («。», «、», «，»).
    /// </summary>
    public static string RemoveForeignScripts(string text, LanguageMode language)
    {
        if (string.IsNullOrEmpty(text) || !ExpectsLatinScript(language))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        bool removedAny = false;
        foreach (var rune in text.EnumerateRunes())
        {
            if (IsForeignScript(rune))
            {
                removedAny = true;
                // Un hueco en lugar del carácter para no pegar las palabras de alrededor
                builder.Append(' ');
                continue;
            }

            builder.Append(rune.ToString());
        }

        return removedAny ? NormalizeSpacing(builder.ToString()) : text;
    }

    /// <summary>
    /// Reduce a una sola aparición cada palabra o frase repetida en bucle. Compara sin mayúsculas ni
    /// puntuación pero conserva el texto original de la primera aparición.
    /// </summary>
    public static string CollapseRepetitionLoops(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < SingleWordLoopThreshold)
        {
            return text;
        }

        var keys = tokens.Select(NormalizeWord).ToArray();
        var output = new List<string>(tokens.Length);
        bool collapsedAny = false;
        int i = 0;
        while (i < tokens.Length)
        {
            int skip = 0;
            for (int n = 1; n <= MaxLoopPhraseWords && i + n <= tokens.Length; n++)
            {
                int repetitions = CountRepetitions(keys, i, n);
                int threshold = n == 1 ? SingleWordLoopThreshold : PhraseLoopThreshold;
                if (repetitions >= threshold)
                {
                    // Se queda la primera aparición y se salta el resto del bucle
                    for (int k = 0; k < n; k++)
                    {
                        output.Add(tokens[i + k]);
                    }

                    skip = n * repetitions;
                    break;
                }
            }

            if (skip > 0)
            {
                collapsedAny = true;
                i += skip;
            }
            else
            {
                output.Add(tokens[i]);
                i++;
            }
        }

        return collapsedAny ? NormalizeSpacing(string.Join(" ", output)) : text;
    }

    /// <summary>
    /// De cada racha de <see cref="RepeatedSegmentThreshold"/> o más segmentos consecutivos con el mismo texto
    /// se conserva solo el primero.
    /// </summary>
    public static List<TranscriptSegment> RemoveRepeatedSegmentRuns(IReadOnlyList<TranscriptSegment> segments)
    {
        var result = new List<TranscriptSegment>(segments.Count);
        int i = 0;
        while (i < segments.Count)
        {
            var key = NormalizeSentence(segments[i].Text);
            int runEnd = i + 1;
            while (runEnd < segments.Count && key.Length > 0 && NormalizeSentence(segments[runEnd].Text) == key)
            {
                runEnd++;
            }

            int runLength = runEnd - i;
            if (runLength >= RepeatedSegmentThreshold)
            {
                result.Add(segments[i]);
            }
            else
            {
                for (int k = i; k < runEnd; k++)
                {
                    result.Add(segments[k]);
                }
            }

            i = runEnd;
        }

        return result;
    }

    private static int CountRepetitions(string[] keys, int start, int n)
    {
        for (int k = 0; k < n; k++)
        {
            // Las piezas sin letras ni números (guiones, puntos sueltos) no forman bucles
            if (keys[start + k].Length == 0)
            {
                return 1;
            }
        }

        int repetitions = 1;
        int next = start + n;
        while (next + n <= keys.Length)
        {
            for (int k = 0; k < n; k++)
            {
                if (!string.Equals(keys[start + k], keys[next + k], StringComparison.Ordinal))
                {
                    return repetitions;
                }
            }

            repetitions++;
            next += n;
        }

        return repetitions;
    }

    private static bool ExpectsLatinScript(LanguageMode language) =>
        language is LanguageMode.Auto or LanguageMode.Spanish or LanguageMode.English;

    private static bool IsForeignScript(Rune rune)
    {
        int cp = rune.Value;

        // Puntuación y espacios CJK, formas de ancho completo y medio ancho
        if (cp is >= 0x3000 and <= 0x303F or >= 0xFF00 and <= 0xFFEF)
        {
            return true;
        }

        if (!Rune.IsLetter(rune))
        {
            return false;
        }

        return !IsLatinLetter(cp);
    }

    private static bool IsLatinLetter(int cp) =>
        cp <= 0x024F                       // Latín básico, Latin-1, extendido A y B
        || cp is >= 0x0250 and <= 0x02AF   // IPA
        || cp is >= 0x1E00 and <= 0x1EFF   // Latín extendido adicional
        || cp is >= 0x2C60 and <= 0x2C7F   // Latín extendido C
        || cp is >= 0xA720 and <= 0xA7FF;  // Latín extendido D

    private static string NormalizeWord(string token)
    {
        var builder = new StringBuilder(token.Length);
        foreach (var c in token)
        {
            if (char.IsLetterOrDigit(c))
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }

    private static string NormalizeSentence(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeWord)
            .Where(w => w.Length > 0));
    }

    private static string NormalizeSpacing(string text)
    {
        var result = MultipleSpaces.Replace(text, " ");
        result = SpaceBeforePunctuation.Replace(result, "$1");
        result = RepeatedPunctuation.Replace(result, "$1");
        result = result.Trim();

        // Si lo eliminado estaba al principio, no debe quedar una coma o un punto colgando
        result = result.TrimStart(',', '.', ';', ':', ' ');
        return result;
    }

    private static bool HasLetterOrDigit(string text)
    {
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                return true;
            }
        }

        return false;
    }
}
