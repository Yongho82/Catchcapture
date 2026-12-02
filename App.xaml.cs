using System.Configuration;
using System.Data;
using System.Windows;
using System.Threading;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.IO.Pipes;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows.Media;
using CatchCapture.Models;

namespace CatchCapture;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsMutex;
    private static bool _shouldCleanupOnExit;
    private const string PipeName = "CatchCapture_ActivationPipe";
    private CancellationTokenSource? _pipeServerCts;
    public static bool IsNoteAuthenticated { get; set; } = false;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool isRestart = e.Args.Any(a => a.Equals("--restart", StringComparison.OrdinalIgnoreCase));
        bool createdNew = false;

        // Use Local\ session-scoped mutex for single-instance desktop app (MSIX friendly)
        const string mutexName = "Local\\CatchCapture_SingleInstance";
        int maxAttempts = isRestart ? 30 : 1;
        for (int i = 0; i < maxAttempts; i++)
        {
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = new Mutex(initiallyOwned: true, name: mutexName, out createdNew);
            if (createdNew) break;
            if (isRestart) Thread.Sleep(100);
        }

        _ownsMutex = createdNew;
        _shouldCleanupOnExit = createdNew;

        if (!createdNew)
        {
            // Already running: send activation signal via named pipe and exit without touching shared state
            SendActivationSignal();
            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
            Shutdown();
            return;
        }

        base.OnStartup(e);

        // 언어 설정 로드 및 적용
        var settings = CatchCapture.Models.Settings.Load();
        CatchCapture.Resources.LocalizationManager.SetLanguage(settings.Language ?? "ko");
        
        // 테마 설정 적용
        ApplyTheme(settings);
        Settings.SettingsChanged += OnSettingsChanged;

        // 자동시작 여부 확인
        bool isAutoStart = e.Args.Any(a =>
            a.Equals("/autostart", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));
        
        // MainWindow 생성
        var mainWindow = new MainWindow(isAutoStart);
        Application.Current.MainWindow = mainWindow;
        
        if (!isAutoStart)
        {
            mainWindow.Show();
        }
        
        // Start pipe server to listen for activation signals
        StartPipeServer();
    }

    private void SendActivationSignal()
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(1000); // 1 second timeout
            using var writer = new StreamWriter(client);
            writer.WriteLine("ACTIVATE");
            writer.Flush();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Failed to send activation signal: {ex.Message}");
        }
    }

    private void StartPipeServer()
    {
        _pipeServerCts?.Cancel();
        _pipeServerCts?.Dispose();
        _pipeServerCts = new CancellationTokenSource();
        var token = _pipeServerCts.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var pipeSecurity = new PipeSecurity();
                    var currentUser = WindowsIdentity.GetCurrent().User;
                    if (currentUser != null)
                    {
                        pipeSecurity.AddAccessRule(new PipeAccessRule(currentUser, PipeAccessRights.FullControl, AccessControlType.Allow));
                    }

                    using var server = NamedPipeServerStreamAcl.Create(
                        PipeName,
                        PipeDirection.In,
                        1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous,
                        0,
                        0,
                        pipeSecurity);

                    await server.WaitForConnectionAsync(token);

                    using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                    readCts.CancelAfter(TimeSpan.FromSeconds(2));
                    using var reader = new StreamReader(server);
                    var message = await reader.ReadLineAsync(readCts.Token);

                    if (message == "ACTIVATE")
                    {
                        // Activate main window on UI thread
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            // Application.Current.MainWindow may change to SimpleModeWindow
                            // Search all windows to find the MainWindow instance
                            var mainWindow = Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
                            if (mainWindow != null)
                            {
                                mainWindow.ActivateWindow();
                            }
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    if (token.IsCancellationRequested) break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Pipe server error: {ex.Message}");
                    try { await Task.Delay(200, token); } catch { break; }
                }
            }
        }, token);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Settings.SettingsChanged -= OnSettingsChanged;
            _pipeServerCts?.Cancel();
            _pipeServerCts?.Dispose();
            _pipeServerCts = null;

            if (_shouldCleanupOnExit)
            {
                _shouldCleanupOnExit = false;

                // [자동 백업] 앱 종료 시 변경사항이 있으면 백업 (Task.Run으로 UI 컨텍스트 데드락 방지)
                try
                {
                    Task.Run(() => CatchCapture.Utilities.DatabaseManager.Instance.CreateBackup()).Wait(1000);
                }
                catch { }

                CatchCapture.Utilities.DatabaseManager.Instance.CleanupTempFiles();

                // 데이터 백업 및 Lock 해제 (내부에서 CloseConnection 호출됨)
                CatchCapture.Utilities.DatabaseManager.Instance.RemoveLock();
            }

            if (_ownsMutex)
            {
                _ownsMutex = false;
                try { _singleInstanceMutex?.ReleaseMutex(); } catch { }
            }

            _singleInstanceMutex?.Dispose();
            _singleInstanceMutex = null;
        }
        catch
        {
            // ignore
        }
        base.OnExit(e);
    }
    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            var settings = Settings.Load();
            ApplyTheme(settings);
        });
    }

    public static void ApplyTheme(Settings settings)
    {
        if (settings == null) return;
        
        try
        {
            var bgUrl = settings.ThemeBackgroundColor ?? "#FFFFFF";
            var fgUrl = settings.ThemeTextColor ?? "#333333";

            Color bgColor = (Color)ColorConverter.ConvertFromString(bgUrl);
            Color fgColor = (Color)ColorConverter.ConvertFromString(fgUrl);

            if (Application.Current != null && Application.Current.Resources != null)
            {
                // Helper to set resource only if changed and freeze it
                void SetResource(string key, object value)
                {
                    var existing = Application.Current.Resources[key];
                    if (existing != null)
                    {
                        if (existing is SolidColorBrush exBrush && value is SolidColorBrush newVal)
                        {
                            if (exBrush.Color == newVal.Color && exBrush.Opacity == newVal.Opacity) return;
                        }
                        else if (existing.Equals(value))
                        {
                            return;
                        }
                    }

                    if (value is Freezable freezable && !freezable.IsFrozen && freezable.CanFreeze)
                    {
                        freezable.Freeze();
                    }
                    Application.Current.Resources[key] = value;
                }

                // 1. Theme Overrides (Apply special modes before brightness calculation)
                if (settings.ThemeMode == "General")
                {
                    bgColor = Color.FromRgb(255, 255, 255);
                    fgColor = Color.FromRgb(51, 51, 51); // #333333
                }
                else if (settings.ThemeMode == "Light")
                {
                    bgColor = Color.FromRgb(255, 255, 255);
                    fgColor = Color.FromRgb(51, 51, 51);
                }
                else if (settings.ThemeMode == "Dark")
                {
                    bgColor = Color.FromRgb(30, 30, 30); // Darker base
                    fgColor = Color.FromRgb(230, 230, 230);
                }
                else if (settings.ThemeMode == "Blue")
                {
                    bgColor = Color.FromRgb(255, 255, 255);
                    fgColor = Color.FromRgb(1, 87, 155);
                }

                // 2. Re-calculate brightness based on final bgColor
                double brightness = (0.299 * bgColor.R + 0.587 * bgColor.G + 0.114 * bgColor.B) / 255;

                Color windowBorder, sidebarBg, sidebarBorder, sidebarHover, sidebarPressed;

                if (brightness < 0.5) // Dark Theme logic
                {
                    windowBorder = AdjustColor(bgColor, 15);
                    sidebarBg = AdjustColor(bgColor, -10);
                    sidebarBorder = AdjustColor(bgColor, 20);
                    sidebarHover = AdjustColor(bgColor, 25);
                    sidebarPressed = AdjustColor(bgColor, 35);
                    
                    SetResource("ThemePanelBackground", new SolidColorBrush(sidebarBg));
                }
                else // Light Theme logic
                {
                    windowBorder = AdjustColor(bgColor, -20);
                    sidebarBg = AdjustColor(bgColor, -6);
                    sidebarBorder = windowBorder; 
                    sidebarHover = AdjustColor(bgColor, -15);
                    sidebarPressed = AdjustColor(bgColor, -25);

                    if (settings.ThemeMode == "General")
                    {
                        sidebarBg = Color.FromRgb(249, 249, 249);
                        windowBorder = Color.FromRgb(224, 224, 224);
                        sidebarBorder = Colors.Transparent;
                        SetResource("ThemePanelBackground", Brushes.White);
                    }
                    else if (settings.ThemeMode == "Light")
                    {
                        sidebarBg = Color.FromRgb(249, 249, 249);
                        windowBorder = AdjustColor(bgColor, -20);
                        sidebarBorder = windowBorder;
                        SetResource("ThemePanelBackground", Brushes.White);
                    }
                    else if (settings.ThemeMode == "Blue")
                    {
                        sidebarBg = Color.FromRgb(225, 245, 254);
                        windowBorder = Color.FromRgb(129, 212, 250);
                        sidebarBorder = Color.FromRgb(129, 212, 250);
                        SetResource("ThemePanelBackground", new SolidColorBrush(sidebarBg));
                    }
                    else
                    {
                        SetResource("ThemePanelBackground", new SolidColorBrush(bgColor));
                    }
                }

                // Apply resources
                SetResource("ThemeBackground", new SolidColorBrush(bgColor));
                Application.Current.Resources["ThemeColorBackground"] = bgColor;
                SetResource("ThemeForeground", new SolidColorBrush(fgColor));
                Application.Current.Resources["ThemeColorForeground"] = fgColor;

                // Create and set CheckerboardBrush (DrawingBrush) for real-time updates
                var checkerBrush = new DrawingBrush
                {
                    TileMode = TileMode.Tile,
                    Viewport = new Rect(0, 0, 30, 30),
                    ViewportUnits = BrushMappingMode.Absolute
                };
                
                // Determine opacity based on theme brightness
                double checkerOpacity = (brightness < 0.5) ? 0.03 : 0.05;

                var group = new DrawingGroup();
                group.Children.Add(new GeometryDrawing(new SolidColorBrush(bgColor), null, new RectangleGeometry(new Rect(0, 0, 30, 30))));
                var checkGroup = new DrawingGroup { Opacity = checkerOpacity };
                var checkGeom = new GeometryGroup();
                checkGeom.Children.Add(new RectangleGeometry(new Rect(0, 0, 15, 15)));
                checkGeom.Children.Add(new RectangleGeometry(new Rect(15, 15, 15, 15)));
                checkGroup.Children.Add(new GeometryDrawing(new SolidColorBrush(fgColor), null, checkGeom));
                group.Children.Add(checkGroup);
                checkerBrush.Drawing = group;
                SetResource("CheckerboardBrush", checkerBrush);

                SetResource("ThemeWindowBorder", new SolidColorBrush(windowBorder));
                SetResource("ThemeBorder", new SolidColorBrush(windowBorder)); 
                SetResource("ThemeSidebarButtonBackground", new SolidColorBrush(sidebarBg));
                Application.Current.Resources["ThemeColorSidebarButtonBackground"] = sidebarBg;
                SetResource("ThemeSidebarButtonBorder", new SolidColorBrush(sidebarBorder));
                SetResource("ThemeSidebarButtonHoverBackground", new SolidColorBrush(sidebarHover));
                SetResource("ThemeSidebarButtonPressedBackground", new SolidColorBrush(sidebarPressed));

                // Title Bar Colors (Specific colors for General mode as per user feedback)
                if (settings.ThemeMode == "General")
                {
                    // High-Glossy Blue Gradient for Main Title Bar (vibrant dark blue)
                    var mainGlossyBrush = new LinearGradientBrush();
                    mainGlossyBrush.StartPoint = new Point(0, 0);
                    mainGlossyBrush.EndPoint = new Point(0, 1);
                    mainGlossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(110, 140, 240), 0.0)); // 상단 하이라이트
                    mainGlossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(78, 106, 223), 0.4));  // 메인 블루
                    mainGlossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(50, 75, 180), 1.0));   // 하단 쉐도우
                    
                    SetResource("ThemeTitleBackground", mainGlossyBrush);
                    SetResource("ThemeTitleForeground", Brushes.White);

                    // Light Glossy Gradient for Simple Title Bar
                    var simpleGlossyBrush = new LinearGradientBrush();
                    simpleGlossyBrush.StartPoint = new Point(0, 0);
                    simpleGlossyBrush.EndPoint = new Point(0, 1);
                    simpleGlossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(225, 240, 255), 0.0));
                    simpleGlossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(206, 230, 255), 0.5));
                    simpleGlossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(185, 210, 245), 1.0));
                    
                    SetResource("ThemeSimpleTitleBackground", simpleGlossyBrush);
                    SetResource("ThemeSimpleTitleForeground", new SolidColorBrush(Color.FromRgb(32, 61, 133))); 
                    
                    // Match window border to the bottom color of title for seamless look
                    SetResource("ThemeWindowBorder", new SolidColorBrush(Color.FromRgb(70, 95, 200)));
                }
                else if (settings.ThemeMode == "Dark")
                {
                    // High-Glossy Dark Gradient (하이그로시 느낌의 블랙 그라데이션)
                    var glossyBrush = new LinearGradientBrush();
                    glossyBrush.StartPoint = new Point(0, 0);
                    glossyBrush.EndPoint = new Point(0, 1);
                    glossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(55, 55, 55), 0.0)); // 상단: 반사 느낌의 그레이
                    glossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(30, 30, 30), 0.4)); // 중간
                    glossyBrush.GradientStops.Add(new GradientStop(Color.FromRgb(10, 10, 10), 1.0)); // 하단: 딥 블랙
                    
                    SetResource("ThemeTitleBackground", glossyBrush);
                    SetResource("ThemeTitleForeground", new SolidColorBrush(Color.FromRgb(204, 204, 204))); // #CCCCCC
                    
                    SetResource("ThemeSimpleTitleBackground", glossyBrush);
                    SetResource("ThemeSimpleTitleForeground", new SolidColorBrush(Color.FromRgb(204, 204, 204))); // #CCCCCC
                    
                    // Sharp glossy outline (선명한 하이그로시 윤곽선)
                    SetResource("ThemeWindowBorder", new SolidColorBrush(Color.FromRgb(45, 45, 45)));
                }
                else if (settings.ThemeMode == "Blue")
                {
                    // 고급스러운 파스텔 블루 그라데이션 타이틀바
                    var blueGradient = new LinearGradientBrush();
                    blueGradient.StartPoint = new Point(0, 0);
                    blueGradient.EndPoint = new Point(1, 0); // 좌우 그라데이션
                    blueGradient.GradientStops.Add(new GradientStop(Color.FromRgb(179, 229, 252), 0.0)); // Pastel Blue Light (B3E5FC)
                    blueGradient.GradientStops.Add(new GradientStop(Color.FromRgb(129, 212, 250), 1.0)); // Pastel Blue (81D4FA)

                    SetResource("ThemeTitleBackground", blueGradient);
                    SetResource("ThemeTitleForeground", new SolidColorBrush(Color.FromRgb(1, 87, 155))); // Deep Blue Text (01579B)
                    
                    SetResource("ThemeSimpleTitleBackground", blueGradient);
                    SetResource("ThemeSimpleTitleForeground", new SolidColorBrush(Color.FromRgb(1, 87, 155)));
                }
                else
                {
                    SetResource("ThemeTitleBackground", new SolidColorBrush(bgColor));
                    SetResource("ThemeTitleForeground", new SolidColorBrush(fgColor));
                    SetResource("ThemeSimpleTitleBackground", new SolidColorBrush(bgColor));
                    SetResource("ThemeSimpleTitleForeground", new SolidColorBrush(fgColor));
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to apply theme: {ex.Message}");
        }
    }

    private static Color AdjustColor(Color baseColor, int amount)
    {
        return Color.FromRgb(
            (byte)Math.Clamp(baseColor.R + amount, 0, 255),
            (byte)Math.Clamp(baseColor.G + amount, 0, 255),
            (byte)Math.Clamp(baseColor.B + amount, 0, 255)
        );
    }

    public static void Restart()
    {
        try
        {
            if (Current is App app)
            {
                app._pipeServerCts?.Cancel();
            }

            // 새 프로세스가 시작되기 전에 백업/임시파일/DB 락을 선제 정리해 충돌 방지
            if (_shouldCleanupOnExit)
            {
                _shouldCleanupOnExit = false;
                try
                {
                    Task.Run(() => CatchCapture.Utilities.DatabaseManager.Instance.CreateBackup()).Wait(1000);
                }
                catch { }
                try { CatchCapture.Utilities.DatabaseManager.Instance.CleanupTempFiles(); } catch { }
                try { CatchCapture.Utilities.DatabaseManager.Instance.RemoveLock(); } catch { }
            }

            // Mutex 해제
            if (_ownsMutex && _singleInstanceMutex != null)
            {
                _ownsMutex = false;
                try { _singleInstanceMutex.ReleaseMutex(); } catch { }
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
            }

            // 새 프로세스 시작 (--restart 인자로 종료 대기 허용)
            string processPath = System.Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
            if (!string.IsNullOrEmpty(processPath))
            {
                System.Diagnostics.Process.Start(new ProcessStartInfo
                {
                    FileName = processPath,
                    Arguments = "--restart",
                    UseShellExecute = true
                });
            }
        }
        catch { }

        Application.Current.Shutdown();
    }
}
