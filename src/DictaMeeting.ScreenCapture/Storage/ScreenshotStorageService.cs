using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;
using Microsoft.Extensions.Logging;
using Windows.Foundation;
using Windows.Graphics.Imaging;

namespace DictaMeeting.ScreenCapture.Storage;

/// <summary>
/// Guarda las capturas en la subcarpeta "capturas" de la reunión, en JPEG con calidad 80 %.
/// Con esa calidad el texto de diapositivas y documentos sigue siendo legible (también para un futuro OCR)
/// y cada imagen ocupa una fracción de lo que ocuparía en PNG, lo que acota el tamaño de la carpeta en
/// reuniones largas. Junto a las imágenes se mantiene un índice JSON con los instantes relativo y absoluto de cada una.
/// </summary>
public sealed class ScreenshotStorageService : IScreenshotStorageService
{
    public const string DefaultFolderName = "capturas";
    public const string IndexFileName = "index.json";
    public const string FileExtension = ".jpg";

    /// <summary>Calidad JPEG (0-1).</summary>
    public const float JpegQuality = 0.8f;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly ILogger<ScreenshotStorageService>? _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Func<string, long?> _freeSpaceProbe;

    /// <summary>Espacio libre mínimo para guardar capturas: por debajo se pausan para dejar sitio a la grabación de audio.</summary>
    public const long MinimumFreeBytes = 500L * 1024 * 1024;

    public ScreenshotStorageService(ILogger<ScreenshotStorageService>? logger = null)
        : this(logger, GetAvailableFreeBytes)
    {
    }

    /// <summary>Constructor para pruebas: permite simular el espacio libre del disco.</summary>
    internal ScreenshotStorageService(ILogger<ScreenshotStorageService>? logger, Func<string, long?> freeSpaceProbe)
    {
        _logger = logger;
        _freeSpaceProbe = freeSpaceProbe;
    }

    /// <summary>Espacio libre de la unidad que contiene la ruta, o null si no se puede determinar (p. ej. rutas de red).</summary>
    private static long? GetAvailableFreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch
        {
            return null;
        }
    }

    public string FolderName => DefaultFolderName;

    public static string GetCapturesDirectory(string meetingDirectory) => Path.Combine(meetingDirectory, DefaultFolderName);

    /// <summary>Nombre de archivo: tiempo relativo, secuencia y fecha/hora absoluta (p. ej. 00-12-30_captura_003_2026-11-30_10-12-30.jpg).</summary>
    public static string BuildFileName(TimeSpan relative, int sequence, DateTimeOffset absolute)
    {
        if (relative < TimeSpan.Zero) relative = TimeSpan.Zero;
        var rel = string.Format(CultureInfo.InvariantCulture, "{0:00}-{1:00}-{2:00}", (int)relative.TotalHours, relative.Minutes, relative.Seconds);
        var abs = absolute.LocalDateTime.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        return $"{rel}_captura_{sequence:000}_{abs}{FileExtension}";
    }

    public async Task<ScreenshotIndexEntry> SaveAsync(
        ScreenshotSessionContext context,
        CapturedFrame frame,
        double changePercent,
        string? windowTitle,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(frame);

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var dir = GetCapturesDirectory(context.MeetingDirectory);
            Directory.CreateDirectory(dir);

            // Con el disco casi lleno no se codifica nada: el espacio que queda es para el audio de la reunión
            var freeBytes = _freeSpaceProbe(dir);
            if (freeBytes.HasValue && freeBytes.Value < MinimumFreeBytes)
            {
                throw new InsufficientDiskSpaceException(
                    $"Espacio libre insuficiente para guardar capturas ({freeBytes.Value / (1024 * 1024)} MB).", freeBytes.Value);
            }

            var indexPath = Path.Combine(dir, IndexFileName);
            var index = await LoadIndexAsync(indexPath, cancellationToken).ConfigureAwait(false)
                        ?? new ScreenshotIndex { RecordingStartedAt = context.RecordingStartedAt };

            var relative = frame.CapturedAt - context.RecordingStartedAt;
            if (relative < TimeSpan.Zero) relative = TimeSpan.Zero;
            int sequence = index.Captures.Count == 0 ? 1 : index.Captures.Max(c => c.Sequence) + 1;
            var fileName = BuildFileName(relative, sequence, frame.CapturedAt);
            var finalPath = Path.Combine(dir, fileName);

            await EncodeJpegAsync(frame, finalPath, cancellationToken).ConfigureAwait(false);

            var entry = new ScreenshotIndexEntry
            {
                File = fileName,
                Sequence = sequence,
                RelativeTime = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}", (int)relative.TotalHours, relative.Minutes, relative.Seconds),
                RelativeSeconds = Math.Round(relative.TotalSeconds, 3),
                CapturedAt = frame.CapturedAt,
                ChangePercent = Math.Round(changePercent, 2),
                Width = frame.Width,
                Height = frame.Height,
                WindowTitle = windowTitle
            };
            index.Captures.Add(entry);

            try
            {
                // La imagen ya está en disco: el índice se escribe aunque se haya parado la grabación entretanto
                await WriteAtomicAsync(indexPath, JsonSerializer.Serialize(index, JsonOptions), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Sin entrada en el índice la imagen quedaría huérfana (y se acumularía una por reintento)
                TryDelete(finalPath);
                throw;
            }

            _logger?.LogInformation("Captura de pantalla guardada: {File} (cambio {Change:F1} %).", fileName, changePercent);
            return entry;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<ScreenshotIndex?> LoadIndexAsync(string indexPath, CancellationToken ct)
    {
        if (!File.Exists(indexPath)) return null;
        try
        {
            await using var fs = File.OpenRead(indexPath);
            return await JsonSerializer.DeserializeAsync<ScreenshotIndex>(fs, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            _logger?.LogWarning(ex, "Índice de capturas ilegible en '{Path}'; se creará uno nuevo.", indexPath);
            return null;
        }
    }

    private static async Task EncodeJpegAsync(CapturedFrame frame, string finalPath, CancellationToken ct)
    {
        var tempPath = finalPath + ".tmp";
        try
        {
            using (var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                       frame.RawBuffer.AsBuffer(0, frame.Width * frame.Height * 4),
                       BitmapPixelFormat.Bgra8, frame.Width, frame.Height, BitmapAlphaMode.Ignore))
            await using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var stream = fs.AsRandomAccessStream())
            {
                var options = new BitmapPropertySet
                {
                    { "ImageQuality", new BitmapTypedValue(JpegQuality, PropertyType.Single) }
                };
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, stream, options).AsTask(ct).ConfigureAwait(false);
                encoder.SetSoftwareBitmap(bitmap);
                await encoder.FlushAsync().AsTask(ct).ConfigureAwait(false);
            }

            File.Move(tempPath, finalPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static async Task WriteAtomicAsync(string path, string content, CancellationToken ct)
    {
        var tempPath = path + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tempPath, content, ct).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* ignorar */ }
    }
}
