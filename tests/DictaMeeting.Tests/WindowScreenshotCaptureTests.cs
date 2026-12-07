using System.Text.Json;
using DictaMeeting.ScreenCapture.Detection;
using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;
using DictaMeeting.ScreenCapture.Services;
using DictaMeeting.ScreenCapture.Storage;
using Xunit;

namespace DictaMeeting.Tests;

/// <summary>
/// Pruebas de la captura periódica de ventanas: detector de cambios con imágenes sintéticas
/// (simulan una videollamada con contenido compartido en el centro y miniaturas en los bordes),
/// orquestación de la sesión con dobles de prueba y formato de almacenamiento.
/// </summary>
public class WindowScreenshotCaptureTests
{
    private const int W = 1280;
    private const int H = 720;

    // ------------------------------------------------------------------ Utilidades de imagen sintética

    private static byte[] NewCanvas(byte gray = 245)
    {
        var px = new byte[W * H * 4];
        for (int i = 0; i < px.Length; i += 4)
        {
            px[i] = px[i + 1] = px[i + 2] = gray;
            px[i + 3] = 255;
        }
        return px;
    }

    private static void FillRect(byte[] px, int x0, int y0, int w, int h, byte b, byte g, byte r)
    {
        for (int y = y0; y < y0 + h; y++)
        {
            for (int x = x0; x < x0 + w; x++)
            {
                int i = (y * W + x) * 4;
                px[i] = b; px[i + 1] = g; px[i + 2] = r;
            }
        }
    }

    /// <summary>Diapositiva: título y varias líneas de "texto" en el área central.</summary>
    private static byte[] Slide(int variant)
    {
        var px = NewCanvas();
        FillRect(px, 200, 140, 560 + variant * 40, 50, 30, 30, 30);
        for (int line = 0; line < 5; line++)
        {
            int width = 300 + ((line * 97 + variant * 131) % 400);
            FillRect(px, 200, 240 + line * 60, width, 22, 60, 60, 60);
        }
        return px;
    }

    /// <summary>Añade miniaturas de cámara a la derecha y barras de controles arriba y abajo.</summary>
    private static void PaintCallChrome(byte[] px, int seed)
    {
        var rnd = new Random(seed);
        for (int t = 0; t < 4; t++)
        {
            FillRect(px, 1080, 20 + t * 170, 180, 150, (byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
        }
        FillRect(px, 0, 0, W, 60, (byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
        FillRect(px, 0, H - 60, W, 60, (byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256));
    }

    private static byte[] AddNoise(byte[] source, int amplitude, int seed)
    {
        var rnd = new Random(seed);
        var px = (byte[])source.Clone();
        for (int i = 0; i < px.Length; i++)
        {
            if (i % 4 == 3) continue;
            px[i] = (byte)Math.Clamp(px[i] + rnd.Next(-amplitude, amplitude + 1), 0, 255);
        }
        return px;
    }

    private static FrameSignature Sig(byte[] px, int w = W, int h = H)
    {
        using var frame = CapturedFrame.FromBgra(px, w, h);
        return new FrameChangeDetector().CreateSignature(frame);
    }

    private static ChangeDetectionResult Evaluate(byte[] saved, byte[] current, ScreenshotCaptureSettings? settings = null) =>
        new FrameChangeDetector().Evaluate(Sig(saved), Sig(current), settings ?? ScreenshotCaptureSettings.Default);

    // ------------------------------------------------------------------ Detector de cambios

    [Fact]
    public void Signature_IsDownscaledTo320PixelsKeepingAspectRatio()
    {
        var sig = Sig(Slide(0));
        Assert.Equal(320, sig.Width);
        Assert.Equal(180, sig.Height);
    }

    [Fact]
    public void Detector_FirstCaptureOfSession_IsAlwaysSaved()
    {
        var result = new FrameChangeDetector().Evaluate(null, Sig(Slide(0)), ScreenshotCaptureSettings.Default);
        Assert.True(result.IsSignificant);
        Assert.Equal(100.0, result.ChangePercent);
    }

    [Fact]
    public void Detector_IdenticalImage_IsNotSignificant()
    {
        var slide = Slide(0);
        var result = Evaluate(slide, (byte[])slide.Clone());
        Assert.False(result.IsSignificant);
        Assert.Equal(0.0, result.ChangePercent);
    }

    [Fact]
    public void Detector_LightNoise_IsAbsorbedByBlurAndPixelThreshold()
    {
        var slide = Slide(0);
        var result = Evaluate(slide, AddNoise(slide, amplitude: 12, seed: 7));
        Assert.False(result.IsSignificant);
        Assert.True(result.ChangePercent < 0.5, $"Cambio inesperado por ruido: {result.ChangePercent:F2} %");
    }

    [Fact]
    public void Detector_TotalChange_IsSignificant()
    {
        var dark = NewCanvas(gray: 20);
        FillRect(dark, 300, 300, 400, 80, 230, 230, 230);
        var result = Evaluate(Slide(0), dark);
        Assert.True(result.IsSignificant);
        Assert.True(result.ChangePercent > 50, $"Cambio total demasiado bajo: {result.ChangePercent:F2} %");
    }

    [Fact]
    public void Detector_OnlyBordersChange_IsIgnoredWithDefaultRegion()
    {
        var before = Slide(0);
        PaintCallChrome(before, seed: 1);
        var after = (byte[])Slide(0).Clone();
        PaintCallChrome(after, seed: 2);

        var result = Evaluate(before, after);
        Assert.False(result.IsSignificant);
        Assert.True(result.ChangePercent < 1.0, $"Los bordes no deberían contar: {result.ChangePercent:F2} %");

        // Sin región de interés, el mismo cambio sí dispararía una captura: lo evita la ROI
        var fullFrame = ScreenshotCaptureSettings.Default with { Region = RegionOfInterest.FullFrame };
        Assert.True(Evaluate(before, after, fullFrame).IsSignificant);
    }

    [Fact]
    public void Detector_OnlyCenterChanges_IsDetected()
    {
        var before = Slide(0);
        PaintCallChrome(before, seed: 1);
        var after = Slide(1);
        PaintCallChrome(after, seed: 1);

        var result = Evaluate(before, after);
        Assert.True(result.IsSignificant, $"Cambio central no detectado: {result.ChangePercent:F2} %");
    }

    [Fact]
    public void Detector_SmallGradualChanges_AccumulateAgainstLastSavedCapture()
    {
        var saved = Slide(0);
        var step1 = (byte[])saved.Clone();
        FillRect(step1, 320, 560, 260, 26, 40, 40, 40);
        var step2 = (byte[])step1.Clone();
        FillRect(step2, 600, 560, 260, 26, 40, 40, 40);
        var step3 = (byte[])step2.Clone();
        FillRect(step3, 320, 600, 260, 26, 40, 40, 40);

        // Cada paso por separado es pequeño...
        Assert.False(Evaluate(saved, step1).IsSignificant);
        Assert.False(Evaluate(step1, step2).IsSignificant);
        Assert.False(Evaluate(step2, step3).IsSignificant);
        // ...pero acumulado contra la última captura GUARDADA supera el umbral
        Assert.True(Evaluate(saved, step3).IsSignificant, $"Acumulado: {Evaluate(saved, step3).ChangePercent:F2} %");
    }

    [Fact]
    public void Detector_WindowResize_CountsAsFullChange()
    {
        var small = new byte[640 * 480 * 4];
        var percent = FrameChangeDetector.ComputeChangePercent(Sig(Slide(0)), Sig(small, 640, 480), RegionOfInterest.Default, 24);
        Assert.Equal(100.0, percent);
    }

    // ------------------------------------------------------------------ Orquestación de la sesión

    private sealed class FakeWindows : IWindowEnumerationService
    {
        public WindowVisualState State { get; set; } = WindowVisualState.Normal;
        public IReadOnlyList<WindowInfo> GetCapturableWindows() => Array.Empty<WindowInfo>();
        public WindowVisualState GetWindowState(IntPtr windowHandle) => State;
        public string? GetWindowTitle(IntPtr windowHandle) => State == WindowVisualState.Closed ? null : "Reunión | Microsoft Teams";
        public IntPtr GetWindowIconHandle(IntPtr windowHandle) => IntPtr.Zero;
    }

    private sealed class FakeCapture : IWindowCaptureService
    {
        public Queue<byte[]> Frames { get; } = new();
        public int Calls { get; private set; }
        public bool IsSupported { get; set; } = true;
        public Exception? FailWith { get; set; }

        public Task<CapturedFrame?> CaptureWindowAsync(IntPtr windowHandle, CancellationToken cancellationToken)
        {
            Calls++;
            if (FailWith != null) return Task.FromException<CapturedFrame?>(FailWith);
            return Task.FromResult<CapturedFrame?>(CapturedFrame.FromBgra(Frames.Dequeue(), W, H));
        }

        public void Dispose() { }
    }

    private sealed class FakeStorage : IScreenshotStorageService
    {
        public List<double> Saved { get; } = new();
        public Exception? FailWith { get; set; }
        public string FolderName => "capturas";

        public Task<ScreenshotIndexEntry> SaveAsync(ScreenshotSessionContext context, CapturedFrame frame, double changePercent, string? windowTitle, CancellationToken cancellationToken)
        {
            if (FailWith != null) return Task.FromException<ScreenshotIndexEntry>(FailWith);
            Saved.Add(changePercent);
            return Task.FromResult(new ScreenshotIndexEntry { CapturedAt = frame.CapturedAt, ChangePercent = changePercent });
        }
    }

    private static (ScreenshotSessionService Session, FakeCapture Capture, FakeWindows Windows, FakeStorage Storage) CreateSession()
    {
        var capture = new FakeCapture();
        var windows = new FakeWindows();
        var storage = new FakeStorage();
        var session = new ScreenshotSessionService(capture, windows, new FrameChangeDetector(), storage);
        session.SetTarget(new WindowInfo(new IntPtr(0x1234), "Reunión | Microsoft Teams", "ms-teams", 42));
        session.BeginSession(new ScreenshotSessionContext(Path.GetTempPath(), DateTimeOffset.Now));
        return (session, capture, windows, storage);
    }

    [Fact]
    public async Task Session_SavesFirstCapture_DiscardsDuplicates_AndSavesNewSlide()
    {
        var (session, capture, _, storage) = CreateSession();
        capture.Frames.Enqueue(Slide(0));
        capture.Frames.Enqueue(Slide(0));
        capture.Frames.Enqueue(Slide(3));

        for (int i = 0; i < 3; i++)
        {
            session.ForceCaptureDue();
            await session.TickAsync(CancellationToken.None);
        }

        Assert.Equal(3, capture.Calls);
        Assert.Equal(2, storage.Saved.Count);
        Assert.Equal(100.0, storage.Saved[0]);
        Assert.Equal(ScreenshotSessionState.Active, session.Status.State);
        Assert.Equal(2, session.Status.SavedCount);
    }

    [Fact]
    public async Task Session_MinimizedWindow_PausesAndResumesAutomatically()
    {
        var (session, capture, windows, storage) = CreateSession();
        capture.Frames.Enqueue(Slide(0));

        windows.State = WindowVisualState.Minimized;
        await session.TickAsync(CancellationToken.None);
        Assert.Equal(ScreenshotSessionState.Minimized, session.Status.State);
        Assert.Equal(0, capture.Calls);

        // Al restaurarse, la captura pendiente se toma de inmediato
        windows.State = WindowVisualState.Normal;
        await session.TickAsync(CancellationToken.None);
        Assert.Equal(1, capture.Calls);
        Assert.Single(storage.Saved);
        Assert.Equal(ScreenshotSessionState.Active, session.Status.State);
    }

    [Fact]
    public async Task Session_ClosedWindow_ReportsLostWithoutCapturing()
    {
        var (session, capture, windows, _) = CreateSession();
        windows.State = WindowVisualState.Closed;

        await session.TickAsync(CancellationToken.None);

        Assert.Equal(ScreenshotSessionState.WindowLost, session.Status.State);
        Assert.Equal(0, capture.Calls);
    }

    [Fact]
    public async Task Session_WithoutWindowCaptureSupport_DoesNotStart()
    {
        var capture = new FakeCapture { IsSupported = false };
        using var session = new ScreenshotSessionService(capture, new FakeWindows(), new FrameChangeDetector(), new FakeStorage());

        await session.StartAsync(new ScreenshotSessionContext(Path.GetTempPath(), DateTimeOffset.Now));

        Assert.False(session.IsRunning);
        Assert.Equal(ScreenshotSessionState.Unsupported, session.Status.State);
    }

    [Fact]
    public async Task Session_LowDiskSpace_PausesCapturesAndResumesWhenThereIsSpace()
    {
        var (session, capture, _, storage) = CreateSession();
        capture.Frames.Enqueue(Slide(0));
        capture.Frames.Enqueue(Slide(0));

        storage.FailWith = new InsufficientDiskSpaceException("Disco lleno", 100L * 1024 * 1024);
        await session.TickAsync(CancellationToken.None);
        Assert.Equal(ScreenshotSessionState.LowDiskSpace, session.Status.State);
        Assert.Empty(storage.Saved);

        // Al liberar espacio se guarda la captura pendiente (sigue siendo la primera de la sesión)
        storage.FailWith = null;
        session.ForceCaptureDue();
        await session.TickAsync(CancellationToken.None);
        Assert.Equal(ScreenshotSessionState.Active, session.Status.State);
        Assert.Equal(new[] { 100.0 }, storage.Saved);
    }

    [Fact]
    public async Task Session_TransientCaptureFailureWithOpenWindow_IsRetriedBeforeReportingLost()
    {
        var (session, capture, _, storage) = CreateSession();
        capture.FailWith = new WindowUnavailableException("Fallo puntual");

        session.ForceCaptureDue();
        await session.TickAsync(CancellationToken.None);
        Assert.Equal(ScreenshotSessionState.Error, session.Status.State);

        // Se recupera: la ventana sigue siendo válida
        capture.FailWith = null;
        capture.Frames.Enqueue(Slide(0));
        session.ForceCaptureDue();
        await session.TickAsync(CancellationToken.None);
        Assert.Equal(ScreenshotSessionState.Active, session.Status.State);
        Assert.Single(storage.Saved);

        // Un fallo persistente sí acaba marcándola como no disponible
        capture.FailWith = new WindowUnavailableException("Fallo persistente");
        for (int i = 0; i < 3; i++)
        {
            session.ForceCaptureDue();
            await session.TickAsync(CancellationToken.None);
        }
        Assert.Equal(ScreenshotSessionState.WindowLost, session.Status.State);
    }

    [Fact]
    public void WindowState_HandleReusedByAnotherProcess_IsReportedAsClosed()
    {
        var service = new DictaMeeting.ScreenCapture.Windows.Win32WindowEnumerationService();
        var window = service.GetCapturableWindows().FirstOrDefault();
        if (window == null) return; // sin ventanas de escritorio en este entorno

        Assert.NotEqual(WindowVisualState.Closed, service.GetWindowState(window));
        var impostor = window with { ProcessId = window.ProcessId + 1_000_000 };
        Assert.Equal(WindowVisualState.Closed, service.GetWindowState(impostor));
    }

    // ------------------------------------------------------------------ Ajustes (ViewModel)

    [Fact]
    public void ViewModel_IsDisabledByDefault_AndPersistsChangedSettings()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), "dm-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var settingsService = new DictaMeeting.Infrastructure.Persistence.UserSettingsService(settingsPath);
            var session = new ScreenshotSessionService(new FakeCapture(), new FakeWindows(), new FrameChangeDetector(), new FakeStorage());
            using var vm = new DictaMeeting.App.ViewModels.ScreenCaptureViewModel(session, new FakeWindows(), settingsService);
            vm.LoadFrom(settingsService.LoadSettings());

            Assert.False(vm.IsEnabled);
            Assert.False(vm.IsIndicatorVisible);
            Assert.Equal(60, vm.SelectedInterval.Value);

            vm.IsEnabled = true;
            vm.SelectedInterval = vm.IntervalOptions.First(o => o.Value == 120);
            vm.MarginRightPercent = 30;

            var reloaded = settingsService.LoadSettings();
            Assert.True(reloaded.ScreenCaptureEnabled);
            Assert.Equal(120, reloaded.ScreenCaptureIntervalSeconds);
            Assert.Equal(30, reloaded.ScreenCaptureMarginRightPercent);
            Assert.Equal(120, vm.BuildSettings().IntervalSeconds);
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }

    private sealed class SpySession : IScreenshotSessionService
    {
        public List<WindowInfo?> Targets { get; } = new();
        public int StartCalls { get; private set; }
        public bool IsSupported => true;
        public bool IsRunning => false;
        public ScreenshotSessionStatus Status => ScreenshotSessionStatus.Inactive;
        public event EventHandler<ScreenshotSessionStatus>? StatusChanged { add { } remove { } }
        public void SetTarget(WindowInfo? window) => Targets.Add(window);
        public void UpdateSettings(ScreenshotCaptureSettings settings) { }
        public Task StartAsync(ScreenshotSessionContext context, CancellationToken cancellationToken = default) { StartCalls++; return Task.CompletedTask; }
        public Task StopAsync() => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class ListWindows : IWindowEnumerationService
    {
        public List<WindowInfo> Windows { get; } = new();
        public Action? OnEnumerate { get; set; }
        public IReadOnlyList<WindowInfo> GetCapturableWindows() { OnEnumerate?.Invoke(); return Windows.ToList(); }
        public WindowVisualState GetWindowState(IntPtr windowHandle) => WindowVisualState.Normal;
        public string? GetWindowTitle(IntPtr windowHandle) => Windows.FirstOrDefault(w => w.Handle == windowHandle)?.Title;
        public IntPtr GetWindowIconHandle(IntPtr windowHandle) => IntPtr.Zero;
    }

    [Fact]
    public async Task ViewModel_RefreshingWindowList_KeepsTargetWithoutRestartingSession()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), "dm-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var session = new SpySession();
            var windows = new ListWindows();
            var teams = new WindowInfo(new IntPtr(0x42), "Reunión | Microsoft Teams", "ms-teams", 7);
            windows.Windows.Add(teams);
            var settingsService = new DictaMeeting.Infrastructure.Persistence.UserSettingsService(settingsPath);
            var initial = settingsService.LoadSettings();
            initial.ScreenCaptureWindowProcessName = "ms-teams";
            initial.ScreenCaptureWindowTitle = "Reunión | Microsoft Teams";

            using var vm = new DictaMeeting.App.ViewModels.ScreenCaptureViewModel(session, windows, settingsService);
            vm.LoadFrom(initial);

            // La ventana guardada se recupera por coincidencia exacta de proceso y título
            await vm.RefreshWindowsAsync();
            Assert.Equal(teams.Handle, vm.SelectedWindow?.Handle);

            // Volver a refrescar (p. ej. al abrir los ajustes durante la grabación) no debe reiniciar la sesión
            windows.Windows.Add(new WindowInfo(new IntPtr(0x99), "Documento", "WINWORD", 8));
            await vm.RefreshWindowsAsync();
            await vm.RefreshWindowsAsync();

            Assert.Single(session.Targets);
            Assert.Equal(teams.Handle, session.Targets[0]!.Handle);
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }

    [Fact]
    public async Task ViewModel_DisabledWhileRefreshingAtRecordingStart_DoesNotStartSession()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), "dm-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var session = new SpySession();
            var windows = new ListWindows();
            var settingsService = new DictaMeeting.Infrastructure.Persistence.UserSettingsService(settingsPath);
            using var vm = new DictaMeeting.App.ViewModels.ScreenCaptureViewModel(session, windows, settingsService);
            vm.IsEnabled = true;
            // El usuario desactiva la función justo mientras se enumeran las ventanas
            windows.OnEnumerate = () => vm.IsEnabled = false;

            await vm.OnRecordingStartedAsync(Path.GetTempPath(), DateTimeOffset.Now);

            Assert.Equal(0, session.StartCalls);
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }

    [Fact]
    public async Task Session_StopFollowedByQuickRestart_KeepsNewSessionCapturing()
    {
        var capture = new SlowCapture();
        var storage = new FakeStorage();
        using var session = new ScreenshotSessionService(capture, new FakeWindows(), new FrameChangeDetector(), storage, pollInterval: TimeSpan.FromMilliseconds(20));
        session.SetTarget(new WindowInfo(new IntPtr(0x1234), "Reunión", "ms-teams", 42));
        var context = new ScreenshotSessionContext(Path.GetTempPath(), DateTimeOffset.Now);

        await session.StartAsync(context);
        await capture.Started.Task; // hay una captura en curso cuando se pide la parada

        var stop = session.StopAsync();
        var restart = session.StartAsync(context);
        await Task.WhenAll(stop, restart);

        // La parada tardía no debe invalidar la sesión nueva: sigue guardando capturas posteriores
        await Task.Delay(600);
        int savedBefore = storage.Saved.Count;
        session.ForceCaptureDue();
        await Task.Delay(600);
        Assert.True(session.IsRunning);
        Assert.True(storage.Saved.Count > savedBefore, "La sesión reiniciada dejó de capturar");
        Assert.Equal(ScreenshotSessionState.Active, session.Status.State);
        await session.StopAsync();
    }

    private sealed class SlowCapture : IWindowCaptureService
    {
        private int _calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsSupported => true;

        public async Task<CapturedFrame?> CaptureWindowAsync(IntPtr windowHandle, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            await Task.Delay(300, cancellationToken);
            return CapturedFrame.FromBgra(Slide(Interlocked.Increment(ref _calls)), W, H);
        }

        public void Dispose() { }
    }

    // ------------------------------------------------------------------ Almacenamiento

    [Fact]
    public void Storage_FileName_ContainsRelativeAndAbsoluteTimestamps()
    {
        var absolute = new DateTimeOffset(2026, 11, 30, 10, 12, 30, TimeSpan.FromHours(1));
        var name = ScreenshotStorageService.BuildFileName(TimeSpan.FromSeconds(750), 3, absolute);
        Assert.Equal($"00-12-30_captura_003_{absolute.LocalDateTime:yyyy-MM-dd_HH-mm-ss}.jpg", name);
    }

    [Fact]
    public async Task Storage_SavesJpegAndIndexInsideMeetingCapturesFolder()
    {
        var meetingDir = Path.Combine(Path.GetTempPath(), "dm-capturas-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = DateTimeOffset.Now.AddMinutes(-2);
            var context = new ScreenshotSessionContext(meetingDir, start);
            var storage = new ScreenshotStorageService();

            using (var frame = CapturedFrame.FromBgra(Slide(0), W, H, start.AddSeconds(65)))
            {
                await storage.SaveAsync(context, frame, 100, "Reunión", CancellationToken.None);
            }
            using (var frame = CapturedFrame.FromBgra(Slide(1), W, H, start.AddSeconds(125)))
            {
                await storage.SaveAsync(context, frame, 12.5, "Reunión", CancellationToken.None);
            }

            var dir = Path.Combine(meetingDir, "capturas");
            var images = Directory.GetFiles(dir, "*.jpg").Select(Path.GetFileName).OrderBy(n => n).ToList();
            Assert.Equal(2, images.Count);
            Assert.StartsWith("00-01-05_captura_001_", images[0]);
            Assert.StartsWith("00-02-05_captura_002_", images[1]);
            // Firma JPEG (SOI + marcador)
            Assert.All(Directory.GetFiles(dir, "*.jpg"), f => Assert.Equal(new byte[] { 0xFF, 0xD8, 0xFF }, File.ReadAllBytes(f)[..3]));
            Assert.Empty(Directory.GetFiles(dir, "*.png"));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

            using var index = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(dir, "index.json")));
            var captures = index.RootElement.GetProperty("captures");
            Assert.Equal(2, captures.GetArrayLength());
            Assert.Equal("00:02:05", captures[1].GetProperty("relativeTime").GetString());
            Assert.Equal(12.5, captures[1].GetProperty("changePercent").GetDouble());
            Assert.Equal(images[1], captures[1].GetProperty("file").GetString());
        }
        finally
        {
            if (Directory.Exists(meetingDir)) Directory.Delete(meetingDir, recursive: true);
        }
    }

    [Fact]
    public async Task Storage_WithLowDiskSpace_DoesNotWriteAnyImage()
    {
        var meetingDir = Path.Combine(Path.GetTempPath(), "dm-capturas-" + Guid.NewGuid().ToString("N"));
        try
        {
            var storage = new ScreenshotStorageService(null, _ => 100L * 1024 * 1024);
            var context = new ScreenshotSessionContext(meetingDir, DateTimeOffset.Now);

            using var frame = CapturedFrame.FromBgra(Slide(0), W, H);
            await Assert.ThrowsAsync<InsufficientDiskSpaceException>(() => storage.SaveAsync(context, frame, 100, "Reunión", CancellationToken.None));

            Assert.Empty(Directory.GetFiles(ScreenshotStorageService.GetCapturesDirectory(meetingDir)));
        }
        finally
        {
            if (Directory.Exists(meetingDir)) Directory.Delete(meetingDir, recursive: true);
        }
    }

    [Fact]
    public async Task Storage_WhenIndexCannotBeWritten_RemovesTheImageInsteadOfLeavingItOrphaned()
    {
        var meetingDir = Path.Combine(Path.GetTempPath(), "dm-capturas-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = ScreenshotStorageService.GetCapturesDirectory(meetingDir);
            // Un directorio con el nombre del temporal impide escribir el índice
            Directory.CreateDirectory(Path.Combine(dir, ScreenshotStorageService.IndexFileName + ".tmp"));
            var storage = new ScreenshotStorageService();
            var context = new ScreenshotSessionContext(meetingDir, DateTimeOffset.Now);

            using var frame = CapturedFrame.FromBgra(Slide(0), W, H);
            await Assert.ThrowsAnyAsync<Exception>(() => storage.SaveAsync(context, frame, 100, "Reunión", CancellationToken.None));

            Assert.Empty(Directory.GetFiles(dir));
        }
        finally
        {
            if (Directory.Exists(meetingDir)) Directory.Delete(meetingDir, recursive: true);
        }
    }
}
