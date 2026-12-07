using System.Buffers;

namespace DictaMeeting.ScreenCapture.Models;

/// <summary>
/// Fotograma capturado en memoria con píxeles BGRA de 8 bits por canal, empaquetados sin relleno (stride = ancho * 4).
/// El búfer procede de <see cref="ArrayPool{T}"/> y se devuelve al liberar el objeto, para evitar
/// presión sobre el Large Object Heap en reuniones de varias horas.
/// </summary>
public sealed class CapturedFrame : IDisposable
{
    private byte[]? _buffer;
    private readonly bool _pooled;

    public int Width { get; }
    public int Height { get; }
    public int Stride => Width * 4;

    /// <summary>Instante absoluto en que se obtuvo el fotograma.</summary>
    public DateTimeOffset CapturedAt { get; }

    private CapturedFrame(byte[] buffer, int width, int height, DateTimeOffset capturedAt, bool pooled)
    {
        _buffer = buffer;
        Width = width;
        Height = height;
        CapturedAt = capturedAt;
        _pooled = pooled;
    }

    /// <summary>Crea un fotograma con un búfer alquilado al pool compartido (contenido sin inicializar).</summary>
    public static CapturedFrame Rent(int width, int height, DateTimeOffset capturedAt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        var buffer = ArrayPool<byte>.Shared.Rent(checked(width * height * 4));
        return new CapturedFrame(buffer, width, height, capturedAt, pooled: true);
    }

    /// <summary>Envuelve un array existente (útil en pruebas). El array debe tener al menos ancho * alto * 4 bytes.</summary>
    public static CapturedFrame FromBgra(byte[] pixels, int width, int height, DateTimeOffset? capturedAt = null)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (pixels.Length < width * height * 4)
        {
            throw new ArgumentException("El búfer es demasiado pequeño para las dimensiones indicadas.", nameof(pixels));
        }
        return new CapturedFrame(pixels, width, height, capturedAt ?? DateTimeOffset.Now, pooled: false);
    }

    /// <summary>Vista de los píxeles válidos (el array alquilado puede ser mayor).</summary>
    public Span<byte> Pixels => (_buffer ?? throw new ObjectDisposedException(nameof(CapturedFrame))).AsSpan(0, Width * Height * 4);

    /// <summary>Array subyacente (puede ser mayor que <see cref="Pixels"/>); necesario para APIs que exigen byte[].</summary>
    internal byte[] RawBuffer => _buffer ?? throw new ObjectDisposedException(nameof(CapturedFrame));

    public void Dispose()
    {
        var buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer != null && _pooled)
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
