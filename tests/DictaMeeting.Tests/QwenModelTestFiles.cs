using System.IO;

namespace DictaMeeting.Tests;

/// <summary>
/// Genera carpetas de modelo simuladas que superan la validación de ModelManager.IsQwenDirectoryValid.
/// </summary>
internal static class QwenModelTestFiles
{
    /// <summary>
    /// Crea una instalación de Qwen3-ASR 0.6B con los mismos archivos y tamaños que la distribución real.
    /// Los archivos se reservan con SetLength: tienen el tamaño exigido pero no contienen datos.
    /// </summary>
    public static void CreateValidQwen06Directory(string dir)
    {
        var tokenizer = Path.Combine(dir, "tokenizer");
        Directory.CreateDirectory(tokenizer);

        CreateFile(Path.Combine(dir, "conv_frontend.onnx"), 44_148_281);
        CreateFile(Path.Combine(dir, "encoder.int8.onnx"), 182_491_662);
        CreateFile(Path.Combine(dir, "decoder.int8.onnx"), 755_914_231);
        CreateFile(Path.Combine(tokenizer, "merges.txt"), 1_671_853);
        CreateFile(Path.Combine(tokenizer, "tokenizer_config.json"), 12_487);
        CreateFile(Path.Combine(tokenizer, "vocab.json"), 2_776_833);
    }

    private static void CreateFile(string path, long length)
    {
        using var stream = File.Create(path);
        stream.SetLength(length);
    }
}
