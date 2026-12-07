using System.Runtime.CompilerServices;

namespace DictaMeeting.Tests;

/// <summary>
/// Los tests crean ajustes, reuniones y carpetas en Path.GetTempPath(). Algunas se reescriben después de
/// que el test las borre (guardados en segundo plano del ViewModel), así que quedaban cientos de restos en %TEMP%.
/// Al cargar el ensamblado de tests, el temporal del proceso pasa a una carpeta propia de esta ejecución,
/// que se borra al terminar. Al empezar se borran también los restos de ejecuciones anteriores.
/// </summary>
internal static class TestTempDirectory
{
    private const string RootName = "DictaMeeting.Tests";

    [ModuleInitializer]
    internal static void Initialize()
    {
        var root = Path.Combine(Path.GetTempPath(), RootName);
        DeleteStaleRuns(root);

        var runDirectory = Path.Combine(root, $"run_{Environment.ProcessId}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(runDirectory);

        // Path.GetTempPath() lee TMP/TEMP del propio proceso en cada llamada.
        Environment.SetEnvironmentVariable("TMP", runDirectory);
        Environment.SetEnvironmentVariable("TEMP", runDirectory);

        AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDelete(runDirectory);
    }

    private static void DeleteStaleRuns(string root)
    {
        if (!Directory.Exists(root)) return;

        foreach (var directory in Directory.EnumerateDirectories(root, "run_*"))
        {
            // Una ejecución en paralelo (otro proceso vivo) conserva su carpeta.
            var parts = Path.GetFileName(directory).Split('_');
            if (parts.Length >= 2 && int.TryParse(parts[1], out var pid) && IsProcessAlive(pid)) continue;
            TryDelete(directory);
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
                Directory.Delete(directory, recursive: true);
            }
        }
        catch
        {
            // Archivo aún bloqueado: se borra al empezar la siguiente ejecución.
        }
    }
}
