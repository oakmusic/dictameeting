using DictaMeeting.ScreenCapture.Interfaces;
using DictaMeeting.ScreenCapture.Models;

namespace DictaMeeting.ScreenCapture.Windows;

/// <summary>
/// Enumera las ventanas de aplicación que el usuario puede elegir (como la vista de Alt+Tab)
/// y consulta su estado (minimizada / cerrada) con llamadas Win32 baratas.
/// </summary>
public sealed class Win32WindowEnumerationService : IWindowEnumerationService
{
    // Clases de ventana del shell que nunca tiene sentido capturar
    private static readonly HashSet<string> ExcludedClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow"
    };

    private readonly int _ownProcessId = Environment.ProcessId;

    public IReadOnlyList<WindowInfo> GetCapturableWindows()
    {
        var result = new List<WindowInfo>();
        NativeMethods.EnumWindows((hWnd, _) =>
        {
            try
            {
                if (IsCandidate(hWnd, out var info))
                {
                    result.Add(info!);
                }
            }
            catch
            {
                // Una ventana problemática no debe impedir listar el resto
            }
            return true;
        }, IntPtr.Zero);

        return result
            .OrderBy(w => w.ProcessName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(w => w.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private bool IsCandidate(IntPtr hWnd, out WindowInfo? info)
    {
        info = null;
        if (!NativeMethods.IsWindowVisible(hWnd)) return false;

        var title = NativeMethods.GetWindowText(hWnd);
        if (string.IsNullOrWhiteSpace(title)) return false;

        long exStyle = NativeMethods.GetWindowLongPtr(hWnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        bool isAppWindow = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
        if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0 && !isAppWindow) return false;
        if ((exStyle & NativeMethods.WS_EX_NOACTIVATE) != 0 && !isAppWindow) return false;
        if (NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER) != IntPtr.Zero && !isAppWindow) return false;
        if (NativeMethods.IsCloaked(hWnd)) return false;
        if (ExcludedClasses.Contains(NativeMethods.GetClassName(hWnd))) return false;

        NativeMethods.GetWindowThreadProcessId(hWnd, out uint pid);
        if (pid == _ownProcessId) return false;

        info = new WindowInfo(hWnd, title.Trim(), NativeMethods.GetProcessName(pid), (int)pid);
        return true;
    }

    public WindowVisualState GetWindowState(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !NativeMethods.IsWindow(windowHandle))
        {
            return WindowVisualState.Closed;
        }
        return NativeMethods.IsIconic(windowHandle) ? WindowVisualState.Minimized : WindowVisualState.Normal;
    }

    public WindowVisualState GetWindowState(WindowInfo window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var state = GetWindowState(window.Handle);
        if (state != WindowVisualState.Closed && window.ProcessId > 0)
        {
            NativeMethods.GetWindowThreadProcessId(window.Handle, out uint pid);
            if (pid != (uint)window.ProcessId)
            {
                // El HWND se ha reutilizado para una ventana de otro proceso: la elegida ya no existe
                return WindowVisualState.Closed;
            }
        }
        return state;
    }

    public string? GetWindowTitle(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero || !NativeMethods.IsWindow(windowHandle)) return null;
        return NativeMethods.GetWindowText(windowHandle);
    }

    public IntPtr GetWindowIconHandle(IntPtr windowHandle)
    {
        if (windowHandle == IntPtr.Zero) return IntPtr.Zero;

        // SendMessageTimeout evita bloquear si la ventana destino no responde
        foreach (var kind in new[] { NativeMethods.ICON_SMALL2, NativeMethods.ICON_SMALL, NativeMethods.ICON_BIG })
        {
            var ok = NativeMethods.SendMessageTimeoutW(windowHandle, NativeMethods.WM_GETICON, (IntPtr)kind, IntPtr.Zero,
                NativeMethods.SMTO_ABORTIFHUNG | NativeMethods.SMTO_BLOCK, 50, out var hIcon);
            if (ok != IntPtr.Zero && hIcon != IntPtr.Zero) return hIcon;
        }

        var cls = NativeMethods.GetClassLongPtr(windowHandle, NativeMethods.GCLP_HICONSM);
        if (cls != IntPtr.Zero) return cls;
        return NativeMethods.GetClassLongPtr(windowHandle, NativeMethods.GCLP_HICON);
    }
}
