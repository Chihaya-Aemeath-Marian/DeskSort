using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace DesktopHostPrototype;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        try
        {
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var host = new DesktopHost(application);
            host.Show();
            application.Run();
        }
        catch (Exception exception)
        {
            var logPath = Path.Combine(AppContext.BaseDirectory, "startup-error.txt");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
                File.WriteAllText(logPath, exception.ToString());
            }
            catch { }

            MessageBox.Show($"起動に失敗しました。\n\n{exception.Message}\n\n詳細ログ: {logPath}", "DesktopHostPrototype", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}

internal sealed class DesktopHost : IDisposable
{
    private const int WsChild = 0x40000000;
    private const int WsVisible = 0x10000000;
    private const int WsExToolWindow = 0x00000080;
    private const int MonitorInfoPrimary = 0x00000001;
    private int _cardWidth = 1500;
    private int _cardHeight = 620;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private readonly Application _application;
    private readonly HwndSource _source;
    private readonly IntPtr _parent;
    private readonly Border _card;
    private readonly TextBlock _status;
    private Point _lastParentPoint;
    private int _left;
    private int _top;
    private NativeRect _primaryWorkArea;
    private int _clickCount;
    private bool _dragging;

    internal DesktopHost(Application application)
    {
        _application = application;
        _parent = FindDesktopHost();
        if (_parent == IntPtr.Zero)
            throw new InvalidOperationException("デスクトップホストを取得できませんでした。");
        _primaryWorkArea = GetPrimaryWorkArea();
        var workWidth = _primaryWorkArea.Right - _primaryWorkArea.Left;
        var workHeight = _primaryWorkArea.Bottom - _primaryWorkArea.Top;
        _cardWidth = Math.Min(_cardWidth, Math.Max(900, workWidth - 80));
        _cardHeight = Math.Min(_cardHeight, Math.Max(360, workHeight - 80));
        var cardOrigin = new NativePoint
        {
            X = _primaryWorkArea.Left + Math.Max(0, (workWidth - _cardWidth) / 2),
            Y = _primaryWorkArea.Top + Math.Max(0, (workHeight - _cardHeight) / 2)
        };
        ScreenToClient(_parent, ref cardOrigin);
        _left = cardOrigin.X;
        _top = cardOrigin.Y;

        var titleBar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(235, 19, 192)),
            Padding = new Thickness(34, 26, 34, 26),
            Cursor = Cursors.SizeAll,
            Child = new TextBlock
            {
                Text = "デスクトップホスト検証  /  Desktop Host Test",
                FontSize = 40,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        titleBar.MouseLeftButtonDown += BeginDrag;
        titleBar.MouseMove += ContinueDrag;
        titleBar.MouseLeftButtonUp += EndDrag;

        _status = new TextBlock
        {
            Text = "Win+D を押してください。表示が残り、ボタン操作とドラッグができるか確認します。",
            FontSize = 30,
            FontWeight = FontWeights.Medium,
            Foreground = new SolidColorBrush(Color.FromRgb(53, 42, 53)),
            Margin = new Thickness(36, 32, 36, 30),
            TextWrapping = TextWrapping.Wrap
        };

        var clickButton = new Button
        {
            Content = "クリック操作を確認",
            Padding = new Thickness(30, 20, 30, 20),
            FontSize = 28,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(36, 12, 18, 32)
        };
        clickButton.Click += (_, _) =>
        {
            _clickCount++;
            _status.Text = $"操作できています。クリック回数: {_clickCount}";
        };

        var closeButton = new Button
        {
            Content = "終了",
            Padding = new Thickness(30, 20, 30, 20),
            FontSize = 28,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(18, 12, 36, 32)
        };
        closeButton.Click += (_, _) => _application.Shutdown();

        var footer = new DockPanel();
        DockPanel.SetDock(closeButton, Dock.Right);
        footer.Children.Add(closeButton);
        footer.Children.Add(clickButton);

        var layout = new DockPanel();
        DockPanel.SetDock(titleBar, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        layout.Children.Add(titleBar);
        layout.Children.Add(footer);
        layout.Children.Add(_status);

        _card = new Border
        {
            Width = _cardWidth,
            Background = new SolidColorBrush(Color.FromRgb(250, 246, 250)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(143, 47, 121)),
            BorderThickness = new Thickness(3),
            Child = layout
        };

        var parameters = new HwndSourceParameters("DesktopHostPrototype", _cardWidth, _cardHeight)
        {
            ParentWindow = _parent,
            PositionX = _left,
            PositionY = _top,
            WindowStyle = WsChild | WsVisible,
            ExtendedWindowStyle = WsExToolWindow,
            UsesPerPixelOpacity = false
        };
        _source = new HwndSource(parameters);
        _source.RootVisual = _card;
        SetWindowPos(_source.Handle, new IntPtr(0), _left, _top, _cardWidth, _cardHeight, SwpNoActivate | SwpShowWindow);
        WriteWindowDiagnostics();
    }

    internal void Show()
    {
        _status.Text = "Win+D を押してください。カードが残るか確認します。下のボタンとタイトルバーも操作できます。";
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        _dragging = true;
        ((UIElement)sender).CaptureMouse();
        _lastParentPoint = GetParentPoint();
        e.Handled = true;
    }

    private void ContinueDrag(object sender, MouseEventArgs e)
    {
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        var current = GetParentPoint();
        _left += (int)Math.Round(current.X - _lastParentPoint.X);
        _top += (int)Math.Round(current.Y - _lastParentPoint.Y);
        _lastParentPoint = current;
        SetWindowPos(_source.Handle, IntPtr.Zero, _left, _top, 0, 0, SwpNoSize | SwpNoActivate);
        e.Handled = true;
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        ((UIElement)sender).ReleaseMouseCapture();
        e.Handled = true;
    }

    private Point GetParentPoint()
    {
        if (!GetCursorPos(out var point)) return _lastParentPoint;
        ScreenToClient(_parent, ref point);
        return new Point(point.X, point.Y);
    }

    private void WriteWindowDiagnostics()
    {
        try
        {
            var center = new NativePoint { X = _left + _cardWidth / 2, Y = _top + _cardHeight / 2 };
            ClientToScreen(_parent, ref center);
            var hit = WindowFromPoint(center);
            var lines = new[]
            {
                $"Parent: {Describe(_parent)} visible={IsWindowVisible(_parent)} rect={GetRect(_parent)}",
                $"Card size: {_cardWidth}x{_cardHeight}",
                $"Card: {Describe(_source.Handle)} parent={GetParent(_source.Handle)} visible={IsWindowVisible(_source.Handle)} rect={GetRect(_source.Handle)}",
                $"Card screen center: {center.X},{center.Y}",
                $"Primary work area: {_primaryWorkArea.Left},{_primaryWorkArea.Top}-{_primaryWorkArea.Right},{_primaryWorkArea.Bottom}",
                $"WindowFromPoint(center): {Describe(hit)} rect={GetRect(hit)}",
                $"Progman: {Describe(FindWindow("Progman", null))}",
                $"WorkerW list: {GetTopLevelDesktopWindows()}"
            };
            File.WriteAllLines(Path.Combine(AppContext.BaseDirectory, "startup-info.txt"), lines);
        }
        catch (Exception exception)
        {
            try { File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "diagnostics-error.txt"), exception.ToString()); }
            catch { }
        }
    }

    private static string GetTopLevelDesktopWindows()
    {
        var classes = new System.Collections.Generic.List<string>();
        var callback = new EnumWindowsProc((hwnd, _) =>
        {
            var name = GetWindowClass(hwnd);
            if (name is "Progman" or "WorkerW" or "SHELLDLL_DefView")
                classes.Add($"{name}:{hwnd}:visible={IsWindowVisible(hwnd)}:rect={GetRect(hwnd)}");
            return true;
        });
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return string.Join(" | ", classes);
    }

    private static NativeRect GetPrimaryWorkArea()
    {
        var result = default(NativeRect);
        var found = false;
        var callback = new MonitorEnumProc((IntPtr monitor, IntPtr deviceContext, ref NativeRect monitorRect, IntPtr data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info) && (info.Flags & MonitorInfoPrimary) != 0)
            {
                result = info.WorkArea;
                found = true;
                return false;
            }
            return true;
        });
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        if (found) return result;

        return new NativeRect { Left = 0, Top = 0, Right = GetSystemMetrics(0), Bottom = GetSystemMetrics(1) };
    }

    private static string Describe(IntPtr hwnd) => hwnd == IntPtr.Zero ? "<null>" : $"{GetWindowClass(hwnd)}:{hwnd}";

    private static string GetWindowClass(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return "<null>";
        var name = new StringBuilder(128);
        return GetClassName(hwnd, name, name.Capacity) == 0 ? "<unknown>" : name.ToString();
    }

    private static string GetRect(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var rect)) return "<unknown>";
        return $"{rect.Left},{rect.Top}-{rect.Right},{rect.Bottom}";
    }

    private static IntPtr FindDesktopHost()
    {
        var progman = FindWindow("Progman", null);
        var progmanRect = default(NativeRect);
        var hasProgmanRect = progman != IntPtr.Zero && GetWindowRect(progman, out progmanRect);
        var candidates = new System.Collections.Generic.List<IntPtr>();
        var callback = new EnumWindowsProc((hwnd, _) =>
        {
            if (hwnd == progman) return false;
            if (GetWindowClass(hwnd) != "WorkerW" || !IsWindowVisible(hwnd)) return true;
            if (!GetWindowRect(hwnd, out var rect)) return true;
            if (hasProgmanRect && rect.Left == progmanRect.Left && rect.Top == progmanRect.Top &&
                rect.Right == progmanRect.Right && rect.Bottom == progmanRect.Bottom)
                candidates.Add(hwnd);
            return true;
        });
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);

        // EnumWindows traverses from front to back. Prefer the upper matching
        // WorkerW so the card stays above a wallpaper surface hosted in a lower
        // WorkerW, while remaining below ordinary application windows.
        if (candidates.Count > 0) return candidates[0];

        if (progman != IntPtr.Zero) return progman;

        var shellWindow = GetShellWindow();
        if (shellWindow != IntPtr.Zero) return shellWindow;

        var desktopWindow = GetDesktopWindow();
        if (desktopWindow != IntPtr.Zero) return desktopWindow;

        var workerW = IntPtr.Zero;
        var fallbackCallback = new EnumWindowsProc((hwnd, _) =>
        {
            if (GetWindowClass(hwnd) == "WorkerW")
            {
                workerW = hwnd;
                return false;
            }
            return true;
        });
        EnumWindows(fallbackCallback, IntPtr.Zero);
        GC.KeepAlive(fallbackCallback);
        return workerW;
    }

    public void Dispose() => _source.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { internal int X; internal int Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { internal int Left; internal int Top; internal int Right; internal int Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal int Size;
        internal NativeRect MonitorArea;
        internal NativeRect WorkArea;
        internal int Flags;
    }
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);
    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr deviceContext, ref NativeRect monitorRect, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? windowName);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder className, int maxCount);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePoint point);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hwnd, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr deviceContext, IntPtr clipRect, MonitorEnumProc callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo monitorInfo);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
