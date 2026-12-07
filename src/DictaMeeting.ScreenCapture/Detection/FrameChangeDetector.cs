using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;

namespace DictaMeeting.ScreenCapture.Detection;

/// <summary>
/// Detector de cambios por visión clásica, sin dependencias externas:
/// 1) conversión a luminancia y reducción a 320 px de ancho por promedio de área (antialiasing gratuito),
/// 2) desenfoque gaussiano separable 5x5 (núcleo binomial 1-4-6-4-1) para absorber ruido y compresión,
/// 3) diferencia absoluta contra la última captura guardada, umbral por píxel y porcentaje de píxeles
///    cambiados únicamente dentro de la región de interés.
/// Sobre un búfer de 320x180 el coste es de microsegundos; la reducción recorre el fotograma una sola vez.
/// </summary>
public sealed class FrameChangeDetector : IFrameChangeDetector
{
    public const int SignatureWidth = 320;

    public FrameSignature CreateSignature(CapturedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        int srcW = frame.Width;
        int srcH = frame.Height;
        int dstW = Math.Min(SignatureWidth, srcW);
        int dstH = Math.Max(1, (int)Math.Round(srcH * (double)dstW / srcW));

        var sums = new uint[dstW * dstH];
        var counts = new uint[dstW * dstH];

        // Precalcular a qué columna destino pertenece cada columna origen
        var xMap = new int[srcW];
        for (int x = 0; x < srcW; x++)
        {
            xMap[x] = Math.Min(dstW - 1, (int)((long)x * dstW / srcW));
        }

        ReadOnlySpan<byte> px = frame.Pixels;
        int stride = frame.Stride;
        for (int y = 0; y < srcH; y++)
        {
            int dy = Math.Min(dstH - 1, (int)((long)y * dstH / srcH));
            int rowBase = dy * dstW;
            var row = px.Slice(y * stride, srcW * 4);
            for (int x = 0, i = 0; x < srcW; x++, i += 4)
            {
                // Luminancia BT.601 en enteros: B, G, R
                uint luma = (uint)(29 * row[i] + 150 * row[i + 1] + 77 * row[i + 2]) >> 8;
                int idx = rowBase + xMap[x];
                sums[idx] += luma;
                counts[idx]++;
            }
        }

        var gray = new byte[dstW * dstH];
        for (int i = 0; i < gray.Length; i++)
        {
            gray[i] = counts[i] == 0 ? (byte)0 : (byte)(sums[i] / counts[i]);
        }

        return new FrameSignature(dstW, dstH, GaussianBlur5(gray, dstW, dstH));
    }

    public ChangeDetectionResult Evaluate(FrameSignature? lastSaved, FrameSignature current, ScreenshotCaptureSettings settings)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(settings);

        // La primera captura de cada sesión se guarda siempre
        if (lastSaved == null)
        {
            return new ChangeDetectionResult(true, 100.0);
        }

        double percent = ComputeChangePercent(lastSaved, current, settings.Region, settings.PixelThreshold);
        return new ChangeDetectionResult(percent >= settings.ChangeThresholdPercent, percent);
    }

    /// <summary>Porcentaje (0-100) de píxeles de la región de interés cuya diferencia supera el umbral.</summary>
    public static double ComputeChangePercent(FrameSignature reference, FrameSignature current, RegionOfInterest region, int pixelThreshold)
    {
        // Un cambio de tamaño o proporción de la ventana implica contenido distinto
        if (reference.Width != current.Width || reference.Height != current.Height)
        {
            return 100.0;
        }

        var (x0, y0, x1, y1) = GetRegionBounds(current.Width, current.Height, region);
        int threshold = Math.Clamp(pixelThreshold, 0, 255);
        int changed = 0;
        int total = 0;
        var a = reference.Luma;
        var b = current.Luma;
        int w = current.Width;

        for (int y = y0; y < y1; y++)
        {
            int row = y * w;
            for (int x = x0; x < x1; x++)
            {
                if (Math.Abs(a[row + x] - b[row + x]) > threshold)
                {
                    changed++;
                }
            }
            total += x1 - x0;
        }

        return total == 0 ? 0.0 : changed * 100.0 / total;
    }

    /// <summary>Límites [x0, x1) x [y0, y1) de la región de interés, con al menos 1 píxel en cada eje.</summary>
    public static (int X0, int Y0, int X1, int Y1) GetRegionBounds(int width, int height, RegionOfInterest region)
    {
        var r = region.Normalize();
        int x0 = (int)Math.Floor(width * r.LeftPercent / 100.0);
        int x1 = width - (int)Math.Floor(width * r.RightPercent / 100.0);
        int y0 = (int)Math.Floor(height * r.TopPercent / 100.0);
        int y1 = height - (int)Math.Floor(height * r.BottomPercent / 100.0);

        if (x1 <= x0) { x0 = Math.Clamp(x0, 0, width - 1); x1 = x0 + 1; }
        if (y1 <= y0) { y0 = Math.Clamp(y0, 0, height - 1); y1 = y0 + 1; }
        return (x0, y0, x1, y1);
    }

    /// <summary>Desenfoque gaussiano separable (núcleo 1-4-6-4-1 / 16) con bordes replicados.</summary>
    internal static byte[] GaussianBlur5(byte[] src, int w, int h)
    {
        var tmp = new ushort[src.Length];
        var dst = new byte[src.Length];

        // Pasada horizontal (resultado escalado x16)
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int xm2 = row + Math.Max(x - 2, 0);
                int xm1 = row + Math.Max(x - 1, 0);
                int xp1 = row + Math.Min(x + 1, w - 1);
                int xp2 = row + Math.Min(x + 2, w - 1);
                tmp[row + x] = (ushort)(src[xm2] + 4 * src[xm1] + 6 * src[row + x] + 4 * src[xp1] + src[xp2]);
            }
        }

        // Pasada vertical y normalización (/256) con redondeo
        for (int y = 0; y < h; y++)
        {
            int ym2 = Math.Max(y - 2, 0) * w;
            int ym1 = Math.Max(y - 1, 0) * w;
            int yc = y * w;
            int yp1 = Math.Min(y + 1, h - 1) * w;
            int yp2 = Math.Min(y + 2, h - 1) * w;
            for (int x = 0; x < w; x++)
            {
                int acc = tmp[ym2 + x] + 4 * tmp[ym1 + x] + 6 * tmp[yc + x] + 4 * tmp[yp1 + x] + tmp[yp2 + x];
                dst[yc + x] = (byte)((acc + 128) >> 8);
            }
        }

        return dst;
    }
}
