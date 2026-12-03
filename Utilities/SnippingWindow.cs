using System;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Documents;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using CatchCapture.Models;
using Drawing = System.Drawing;
using System.Drawing.Imaging;

using ResLoc = CatchCapture.Resources.LocalizationManager;

namespace CatchCapture.Utilities
{
    public class SnippingWindow : Window, IDisposable
    {
        private Point startPoint;
        private readonly Canvas canvas;
        private Canvas? _drawingCanvas;
        private bool isSelecting = false;
        private readonly TextBlock? infoTextBlock;
        private Image screenImage;
        private BitmapSource? screenCapture;
        private BitmapSource? _magnifierCapture; // 오버레이 모드 돋보기 전용 스냅샷 (확정 캡처와 분리)
        private readonly CancellationTokenSource _captureCts = new CancellationTokenSource();
        private bool _isClosing = false;
        private int _excludeCaptureDepth = 0;
        private Action<Rect>? _mosaicRequiredHandler;
        private Action? _actionOccurredHandler;

        private static readonly ConcurrentDictionary<string, ImageSource> _iconCache = new(StringComparer.OrdinalIgnoreCase);

        private static ImageSource? GetCachedIcon(string iconPath)
        {
            if (string.IsNullOrEmpty(iconPath)) return null;
            return _iconCache.GetOrAdd(iconPath, key =>
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.UriSource = new Uri($"pack://application:,,,/icons/{key}", UriKind.Absolute);
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.EndInit();
                if (bi.CanFreeze) bi.Freeze();
                return bi;
            });
        }

        // Virtual screen bounds
        private double vLeft;
        private double vTop;
        private double vWidth;
        private double vHeight;
        private bool disposed = false;
        private System.Windows.Threading.DispatcherTimer? memoryCleanupTimer;
        private bool instantEditMode = false; 
        private CatchCapture.Controls.ToolOptionsControl? _toolOptionsControl;
        private string currentTool = ""; 
        private List<UIElement> drawnElements = new List<UIElement>();
        private Stack<UIElement> undoStack = new Stack<UIElement>();
        private Stack<UIElement> redoStack = new Stack<UIElement>();
 
        private Button? activeToolButton; 
        private Border? magnifierBorder;

        private Image? magnifierImage;
        private const double MagnifierSize = 150; // 돋보기 크기
        private const double MagnificationFactor = 7.0; // 확대 배율
        // 넘버링 도구 관련
        private int numberingNext = 1; // 배지 번호 자동 증가
        // 십자선 관련 필드 추가
        private Line? crosshairHorizontal;
        private Line? crosshairVertical;
        private bool showMagnifier = true;
        // Magnifier UI extras
        private TextBlock? coordsTextBlock;
        private Rectangle? colorPreviewRect;
        private SolidColorBrush? _colorPreviewBrush;
        private TextBlock? colorValueTextBlock;
        private readonly byte[] _magnifierPixelBuffer = new byte[4];
        private int _lastMagnifierX = int.MinValue;
        private int _lastMagnifierY = int.MinValue;
        private bool isColorHexFormat = true;
        private Color lastHoverColor = Colors.Transparent;
        private bool isOverlayMode = false; // [추가] 오버레이 모드(투명창) 여부 확인
        private int _cornerRadius = 0;      // [추가] 엣지 캡처를 위한 반지름
        private bool showColorPalette = true; // [추가] 색상 팔레트 표시 여부

        // [추가] 힌트 라벨 관련 필드
        private TextBlock? drawHintLabel;
        private System.Windows.Threading.DispatcherTimer? _drawHintTimer;

        // 언어 변경 시 런타임 갱신을 위해 툴바 참조 저장
        private Border? toolbarContainer;
        private StackPanel? toolbarPanel;
        private bool isVerticalToolbarLayout = false; // 툴바가 세로 레이아웃인지 추적

        // [추가] 리사이즈 핸들 관련 필드 (캡처 영역용)
        private List<Rectangle> resizeHandles = new List<Rectangle>();
        private bool isResizing = false;
        private string resizeDirection = "";
        private Point resizeStartPoint;
        private Rect resizeStartRect;

        // [추가] 요소 선택 및 조정 관련 필드 (그려진 객체용)
        private UIElement? selectedObject;
        private Rectangle? objectSelectionBorder;
        private List<Rectangle> objectResizeHandles = new List<Rectangle>();
        private bool isDraggingObject = false;
        private bool isResizingObject = false;
        private string objectResizeDirection = "";
        private Point objectDragLastPoint;
        private Button? objectDeleteButton;
        private Button? objectConfirmButton;
        private Button? objectCopyButton;

        private SharedCanvasEditor _editorManager;


        public Int32Rect SelectedArea { get; private set; }
        public bool IsCancelled { get; private set; } = false;
        public BitmapSource? SelectedFrozenImage { get; private set; }
        
        // 선택 영역 정보 (즉시편집 모드에서 사용)
        private Rect currentSelectionRect = Rect.Empty;
        private BitmapSource? _originalCroppedImage; // [추가] 엣지 효과 없는 원본 크롭 이미지
        private Image? _edgePreviewImage;           // [추가] 실시간 프리뷰용 이미지 컨트롤

        private string? _sourceApp;
        private string? _sourceTitle;

        public string? SourceApp => _sourceApp;
        public string? SourceTitle => _sourceTitle;

        public bool RequestMainWindowMinimize { get; private set; } = false;
        
        // Flag to request MainWindow to open NoteInputWindow after this window closes
        public bool RequestSaveToNote { get; private set; } = false;
        private CaptureSelectionOverlay? selectionOverlay; // [추가] 오버레이 관리를 위한 필드
        private readonly System.Diagnostics.Stopwatch _edgePreviewStopwatch = new();
        private const int MinEdgePreviewIntervalMs = 33; // 실시간 프리뷰 쓰로틀링 (30fps)

        public SnippingWindow(bool showGuideText = false, BitmapSource? cachedScreenshot = null, string? sourceApp = null, string? sourceTitle = null, int cornerRadius = 0)
        {
            _cornerRadius = cornerRadius;
            var settings = Settings.Load();
            showMagnifier = settings.ShowMagnifier;
            showColorPalette = settings.ShowColorPalette;
            
            // [Fix] 엣지 캡처 시에는 돋보기를 표시하지 않음 (사용자 요청)
            if (_cornerRadius > 0) 
            {
                showMagnifier = false;
                showColorPalette = false;
            }
            if (cachedScreenshot == null) isOverlayMode = true; // [추가] 초기 스크린샷이 없으면 오버레이 모드로 간주

            // Use provided metadata or capture it now (fallback)
            if (!string.IsNullOrEmpty(sourceApp) && !string.IsNullOrEmpty(sourceTitle))
            {
                _sourceApp = sourceApp;
                _sourceTitle = sourceTitle;
            }
            else
            {
                var meta = ScreenCaptureUtility.GetActiveWindowMetadata();
                _sourceApp = meta.AppName;
                _sourceTitle = meta.Title;
            }

            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            
            // ★ [Fix] AllowsTransparency는 한 번만 설정 (생성 후 변경 불가)
            // 오버레이 모드(동영상 배경 투과)에서만 true, 정지 캡처에서는 false (GPU 가속 유지)
            AllowsTransparency = isOverlayMode;
            
            if (isOverlayMode)
            {
                // 뒤에 동영상이 보이도록 반투명 검정 배경 사용
                Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
                this.Opacity = 1.0;
            }
            else
            {
                // 정지 캡처: 불투명 배경 (GPU 하드웨어 가속 유지)
                Background = Brushes.Black;
                this.Opacity = 1.0;
            }
            
            Cursor = Cursors.Cross;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            UseLayoutRounding = true;

            // Place and size the window to cover the entire virtual screen (all monitors)
            vLeft = SystemParameters.VirtualScreenLeft;
            vTop = SystemParameters.VirtualScreenTop;
            vWidth = Math.Max(100, SystemParameters.VirtualScreenWidth);
            vHeight = Math.Max(100, SystemParameters.VirtualScreenHeight);

            Left = vLeft;
            Top = vTop;
            Width = vWidth;
            Height = vHeight;
            WindowState = WindowState.Normal; 

            // 캔버스 설정
            canvas = new Canvas();
            canvas.Width = vWidth;
            canvas.Height = vHeight;
            canvas.SnapsToDevicePixels = true;
            // 오버레이 모드는 투명 (CaptureSelectionOverlay가 딤 처리), 정지 캡처는 딤 효과
            if (isOverlayMode)
                canvas.Background = Brushes.Transparent;
            else
                canvas.Background = new SolidColorBrush(Color.FromArgb(50, 0, 0, 0));
            
            Content = canvas;

            screenImage = new Image
            {
                Width = vWidth,
                Height = vHeight,
                Stretch = Stretch.Fill
            };
            Panel.SetZIndex(screenImage, -1);
            canvas.Children.Add(screenImage);

            // [추가] 드로잉 전용 캔버스
            _drawingCanvas = new Canvas();
            _drawingCanvas.Width = vWidth;
            _drawingCanvas.Height = vHeight;
            canvas.Children.Add(_drawingCanvas);



            // 캐시된 스크린샷이 있으면 즉시 사용
            if (cachedScreenshot != null)
            {
                screenCapture = cachedScreenshot;
                screenImage.Source = screenCapture;
                canvas.Background = Brushes.Transparent; // 이미지가 있으면 배경 투명 필요 없음
                // ★ [Fix] AllowsTransparency는 이미 isOverlayMode 기반으로 설정됨 - 여기서 변경하지 않음
            }
            else
            {
                // ★ 오버레이 모드: 이미지가 없어도 그냥 둠 (투명 상태)
                // screenCapture = null 상태 유지
                screenImage.Visibility = Visibility.Collapsed;
            }

            // 통합 오버레이 클래스 초기화 (기존 직접 생성하던 Geometry/Path/Rectangle 대체)
            selectionOverlay = new CaptureSelectionOverlay(canvas);
            if (selectionOverlay != null) selectionOverlay.CornerRadius = _cornerRadius;

            // 혼합 DPI 듀얼/멀티 모니터 환경에서도 물리 가상 화면 전체와 1:1 정렬되도록 고정
            DisplayCoordinateHelper.InstallVirtualScreenSpan(this, dipBounds =>
            {
                vLeft = dipBounds.Left;
                vTop = dipBounds.Top;
                vWidth = Math.Max(100, dipBounds.Width);
                vHeight = Math.Max(100, dipBounds.Height);

                canvas.Width = vWidth;
                canvas.Height = vHeight;
                screenImage.Width = vWidth;
                screenImage.Height = vHeight;
                if (_drawingCanvas != null)
                {
                    _drawingCanvas.Width = vWidth;
                    _drawingCanvas.Height = vHeight;
                }
                selectionOverlay?.UpdateVirtualBounds(vWidth, vHeight);

                if (infoTextBlock != null)
                {
                    Canvas.SetLeft(infoTextBlock, Math.Max(0, (vWidth - 300) / 2));
                }
            });
            
            // 가이드 텍스트 (옵션)
            if (showGuideText)
            {
                infoTextBlock = new TextBlock
                {
                    Text = LocalizationManager.Get("SelectAreaGuide"),
                    Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)),
                    Padding = new Thickness(10),
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(20)
                };
                if (infoTextBlock.Background is SolidColorBrush sb2 && sb2.CanFreeze) sb2.Freeze();
                canvas.Children.Add(infoTextBlock);
                Canvas.SetLeft(infoTextBlock, (vWidth - 300) / 2 + 0);
                Canvas.SetTop(infoTextBlock, vTop + 20 - vTop);
            }

            // (sizeTextBlock 및 selectionRectangle 생성 코드 제거됨)

            // ★ 속도 최적화: 돋보기 생성을 Loaded 이벤트로 지연 (창이 먼저 표시됨)
            // CreateMagnifier(); // -> Loaded 이벤트에서 비동기 호출

            // 이벤트 핸들러 등록
            MouseLeftButtonDown += SnippingWindow_MouseLeftButtonDown;
            MouseMove += SnippingWindow_MouseMove;
            MouseLeftButtonUp += SnippingWindow_MouseLeftButtonUp;
            KeyDown += SnippingWindow_KeyDown;
            // Keep drag active even if window momentarily deactivates or capture is lost
            Deactivated += SnippingWindow_Deactivated;
            LostMouseCapture += SnippingWindow_LostMouseCapture;
            Activated += SnippingWindow_Activated; // [Fix] 장시간 방치 후 렌더링 갱신
            Loaded += (s, e) => 
            { 
                try 
                { 
                    // ★ [Fix] Topmost 토글로 WPF 렌더링 파이프라인 강제 활성화
                    // 트레이 모드에서 핫키로 열 때 렌더링이 누락되는 것을 방지
                    this.Topmost = false;
                    this.Topmost = true;
                    
                    Activate(); 
                    Focus(); 
                    
                    // [Fix] 오버레이 모드에서도 가시성 보장
                    this.Opacity = 1.0;
                    this.Visibility = Visibility.Visible;
                    
                    // ★ 속도 최적화: 돋보기를 동기적으로 즉시 생성 (딜레이 최소화)
                    // 위치 업데이트는 첫 MouseMove에서 수행 (좌측 상단 깜빡임 방지)
                    CreateMagnifier();
                    
                    // [수정] 오버레이 모드에서도 돋보기를 사용할 수 있도록 백그라운드에서 조용히 캡처 수행
                    if (isOverlayMode && screenCapture == null && _magnifierCapture == null && (showMagnifier || showColorPalette))
                    {
                        var token = _captureCts.Token;
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                        BeginExcludeFromCapture(hwnd);

                        _ = Task.Run(() =>
                        {
                            try
                            {
                                if (token.IsCancellationRequested) return;
                                Thread.Sleep(30); // UI 안정화 대기
                                if (token.IsCancellationRequested) return;

                                var fullScreen = ScreenCaptureUtility.CaptureScreen();
                                if (fullScreen != null && !token.IsCancellationRequested)
                                {
                                    if (fullScreen.CanFreeze) fullScreen.Freeze();
                                    Dispatcher.BeginInvoke(() =>
                                    {
                                        if (_isClosing || disposed || token.IsCancellationRequested) return;
                                        _magnifierCapture = fullScreen;
                                        if (!isSelecting && screenCapture == null)
                                        {
                                            UpdateMagnifier(Mouse.GetPosition(canvas));
                                        }
                                    });
                                }
                            }
                            catch { }
                            finally
                            {
                                if (!Dispatcher.HasShutdownStarted)
                                {
                                    Dispatcher.BeginInvoke(() => EndExcludeFromCapture(hwnd));
                                }
                            }
                        }, token);
                    }

                    // 모든 준비 완료 후 오버레이 표시 (깜빡임 방지)
                    this.Opacity = 1;
                    
                    // ★ [Fix] 렌더링 강제 갱신: 모든 자식 요소가 확실히 그려지도록 보장
                    canvas.InvalidateVisual();
                    canvas.UpdateLayout();
                    if (selectionOverlay != null)
                    {
                        // 오버레이 Path 요소가 확실히 보이도록 재설정
                        selectionOverlay.SetOverlayVisibility(Visibility.Visible);
                    }
                } 
                catch { this.Opacity = 1; } 
            };

            // moveStopwatch.Start(); // Removed
            magnifierStopwatch.Start();

            // ★ 속도 최적화: 불필요한 메모리 타이머 제거
            // memoryCleanupTimer = ... (디버그용으로만 사용되던 코드 제거)
            
            this.PreviewKeyDown += SnippingWindow_PreviewKeyDown;

            _editorManager = new SharedCanvasEditor(_drawingCanvas ?? canvas, drawnElements, undoStack);
            // [수정] 사용자 설정에서 엣지 효과 초기값 불러오기
            _editorManager.EdgeBorderThickness = settings.EdgeBorderThickness;
            
            if (_cornerRadius > 0)
            {
                // [Modified] Edge Capture Mode: Use Preset Settings for consistent look
                var (pRadius, pBlur, pDepth, pOpacity, pThickness) = CatchCapture.Utilities.EdgeCaptureHelper.GetPresetSettings(settings.EdgeCapturePresetLevel);
                
                _editorManager.EdgeCornerRadius = _cornerRadius;
                _editorManager.EdgeShadowBlur = pBlur;
                _editorManager.EdgeShadowDepth = pDepth;
                _editorManager.EdgeShadowOpacity = pOpacity;
                _editorManager.EdgeBorderThickness = pThickness;
                _editorManager.HasEdgeShadow = pOpacity > 0;
            }
            else
            {
                // Standard Mode: Use Global Settings
                _editorManager.EdgeCornerRadius = settings.EdgeCornerRadius;
                _editorManager.HasEdgeShadow = settings.HasEdgeShadow;
                _editorManager.EdgeShadowBlur = settings.EdgeShadowBlur;
                _editorManager.EdgeShadowDepth = settings.EdgeShadowDepth;
                _editorManager.EdgeShadowOpacity = settings.EdgeShadowOpacity; 
            }
            _editorManager.IsEdgeLineEnabled = (_cornerRadius > 0); // 엣지 캡처 모드가 아니라면 초기에는 비활성 상태로 시작
            try
            {
                _editorManager.SelectedColor = (Color)ColorConverter.ConvertFromString(settings.EdgeLineColor);
            }
            catch { _editorManager.SelectedColor = Colors.Red; }

            _mosaicRequiredHandler = rect => ApplyMosaic(rect);
            _actionOccurredHandler = () => redoStack.Clear();
            _editorManager.MosaicRequired += _mosaicRequiredHandler;
            _editorManager.ElementAdded += OnElementAdded;
            _editorManager.ActionOccurred += _actionOccurredHandler;

            // 언어 변경 이벤트 구독: 즉시편집 UI 텍스트 런타임 갱신
            try { LocalizationManager.LanguageChanged += OnLanguageChanged; } catch { }
        }

        private void BeginExcludeFromCapture(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || _isClosing || disposed) return;
            _excludeCaptureDepth++;
            if (_excludeCaptureDepth == 1)
            {
                try { ScreenCaptureUtility.SetWindowDisplayAffinity(hwnd, ScreenCaptureUtility.WDA_EXCLUDEFROMCAPTURE); } catch { }
            }
        }

        private void EndExcludeFromCapture(IntPtr hwnd)
        {
            if (_excludeCaptureDepth > 0) _excludeCaptureDepth--;
            if (_excludeCaptureDepth == 0 && hwnd != IntPtr.Zero && !_isClosing && !disposed)
            {
                try { ScreenCaptureUtility.SetWindowDisplayAffinity(hwnd, ScreenCaptureUtility.WDA_NONE); } catch { }
            }
        }

        private void SnippingWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // 즉시편집 모드에서 엔터키 입력 시 확정 처리
            if (instantEditMode && e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                // 텍스트 박스 편집 중이고 줄바꿈을 허용하는 경우 윈도우를 닫지 않음
                var focused = Keyboard.FocusedElement;
                if (focused is TextBox tb && !tb.IsReadOnly && tb.AcceptsReturn)
                {
                    // TextBox가 Enter를 직접 처리하도록 둠
                    return;
                }

                ConfirmAndClose();
                e.Handled = true;
            }
        }

        private void SnippingWindow_KeyDown(object sender, KeyEventArgs e)
        {
            // [수정] ESC 키는 항상 동작 (영역 선택 전에도 취소 가능)
            if (e.Key == Key.Escape)
            {
                _isClosing = true;
                IsCancelled = true;
                SelectedFrozenImage = null;
                try { _captureCts.Cancel(); } catch { }
                try { DialogResult = false; } catch { }
                Close();
                e.Handled = true;
                return;
            }

            // Shift Key Toggle for Color Format
            if (e.Key == Key.LeftShift || e.Key == Key.RightShift)
            {
                if (!e.IsRepeat)
                {
                   isColorHexFormat = !isColorHexFormat;
                   UpdateColorInfoText();
                }
                e.Handled = true;
            }

            // C for Copy Color (Only without modifiers to avoid conflict with Ctrl+C)
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.None)
            {
                CopyColorToClipboard(closeWindow: true);
                e.Handled = true;
                return; // Added return to be explicit
            }
            
            // 즉시편집 모드일 때만 나머지 단축키 활성화
            if (!instantEditMode) return;
            
            // Ctrl + Z: 실행 취소
            if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
            {
                UndoLastAction();
                e.Handled = true;
            }
            // Ctrl + Y: 다시 실행
            else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
            {
                RedoLastAction();
                e.Handled = true;
            }
            // Ctrl + R: 초기화
            else if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ResetAllDrawings();
                e.Handled = true;
            }
            // Ctrl + C: 클립보드 복사
            else if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
            {
                CopyToClipboard();
                e.Handled = true;
            }
            // Ctrl + S: 파일로 저장
            else if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SaveToFile();
                e.Handled = true;
            }
            // Enter: 완료 (확정)
            else if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
            {
                ConfirmAndClose();
                e.Handled = true;
            }
        }

        // 돋보기 내부 십자선 (UI 요소로 분리하여 성능 개선)
        private Line? magnifierCrosshairH;
        private Line? magnifierCrosshairV;
        private Canvas? magnifierCanvas; // 이미지 + 십자선을 담는 컨테이너

        private void CreateMagnifier()
        {
            if (!showMagnifier && !showColorPalette) return;

            double borderThick = 1.0;
            double cornerRad = 15.0; // [Requested] Rounded corners
            
            // Image part
            // Calculate inner size so it fits inside the border without being clipped
            // Border Width is fixed to MagnifierSize (150), so content must be smaller by 2*Thickness
            double innerSize = MagnifierSize - (borderThick * 2); 
            
            // Main Container (Border -> StackPanel)
            var containerStack = new StackPanel();

            // ---------------------------------------------------------
            // 1. Magnifier Canvas Construction
            // ---------------------------------------------------------
            if (showMagnifier)
            {
                // 1. Magnifier Image
                magnifierImage = new Image
                {
                    Width = innerSize,
                    Height = innerSize,
                    Stretch = Stretch.Fill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(magnifierImage, BitmapScalingMode.NearestNeighbor);

                // 2. Crosshairs inside Magnifier [Requested] Red Dotted
                double centerPos = innerSize / 2.0;
                
                magnifierCrosshairH = new Line
                {
                    X1 = 0, X2 = innerSize,
                    Y1 = centerPos, Y2 = centerPos,
                    Stroke = Brushes.Red,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 2 }, // Dotted
                    IsHitTestVisible = false
                };

                magnifierCrosshairV = new Line
                {
                    X1 = centerPos, X2 = centerPos,
                    Y1 = 0, Y2 = innerSize,
                    Stroke = Brushes.Red,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 3, 2 }, // Dotted
                    IsHitTestVisible = false
                };

                // Center small frame (pixel selector)
                var centerFrame = new Rectangle
                {
                    Width = 7, Height = 7,
                    Stroke = Brushes.Black,
                    StrokeThickness = 1,
                    Fill = Brushes.Transparent,
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(centerFrame, centerPos - 3.5);
                Canvas.SetTop(centerFrame, centerPos - 3.5);

                // Container for Image + Crosshairs
                magnifierCanvas = new Canvas
                {
                    Width = innerSize,
                    Height = innerSize,
                    Background = Brushes.White
                };
                magnifierCanvas.Children.Add(magnifierImage);
                magnifierCanvas.Children.Add(magnifierCrosshairH);
                magnifierCanvas.Children.Add(magnifierCrosshairV);
                magnifierCanvas.Children.Add(centerFrame);

                // Clip content to rounded corners
                // If Palette is shown: Round Top only (by extending Bottom rect out of clip range?)
                // Actually easiest way for Top-Rounding via Rect is: Rect(0, 0, W, H + R)
                // If Palette is hidden: Round All corners.
                double clipHeight = showColorPalette ? innerSize + cornerRad : innerSize;
                
                magnifierCanvas.Clip = new RectangleGeometry
                {
                    Rect = new Rect(0, 0, innerSize, clipHeight),
                    RadiusX = Math.Max(0, cornerRad - borderThick),
                    RadiusY = Math.Max(0, cornerRad - borderThick)
                };
                
                containerStack.Children.Add(magnifierCanvas);
            }

            // ---------------------------------------------------------
            // 2. Info Panel (Palette) Construction
            // ---------------------------------------------------------
            if (showColorPalette)
            {
                var infoStack = new StackPanel
                {
                    Orientation = Orientation.Vertical
                };

                // Radius Logic:
                // If Magnifier shown: Bottom corners only.
                // If Magnifier hidden: All corners.
                var infoRadius = showMagnifier ? 
                    new CornerRadius(0, 0, cornerRad, cornerRad) : 
                    new CornerRadius(cornerRad);

                var infoBorder = new Border
                {
                    Background = new SolidColorBrush(Color.FromRgb(40, 40, 40)), // Sleek Dark
                    Padding = new Thickness(8),
                    Child = infoStack,
                    CornerRadius = infoRadius
                };

                // 3.1 Coordinates
                coordsTextBlock = new TextBlock
                {
                    Text = "(0, 0)",
                    Foreground = Brushes.White,
                    FontSize = 14,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 5)
                };

                // 3.2 Color Row (Preview + Value)
                var colorRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 5)
                };
                
                _colorPreviewBrush = new SolidColorBrush(Colors.White);
                colorPreviewRect = new Rectangle
                {
                    Width = 14, Height = 14,
                    Stroke = Brushes.White,
                    StrokeThickness = 1,
                    Fill = _colorPreviewBrush,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                
                colorValueTextBlock = new TextBlock
                {
                    Text = "#FFFFFF",
                    Foreground = Brushes.White,
                    FontSize = 14,
                    VerticalAlignment = VerticalAlignment.Center
                };
                
                colorRow.Children.Add(colorPreviewRect);
                colorRow.Children.Add(colorValueTextBlock);

                // 3.3 Helper Text
                var helpText1 = new TextBlock
                {
                    Text = "[C] 색상복사",
                    Foreground = new SolidColorBrush(Color.FromRgb(200, 200, 200)),
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 5, 0, 0)
                };
                var helpText2 = new TextBlock
                {
                    Text = "[Shift] RGB/HEX 값 바꾸기",
                    Foreground = new SolidColorBrush(Color.FromRgb(200, 200, 200)),
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 2, 0, 5)
                };

                infoStack.Children.Add(coordsTextBlock);
                infoStack.Children.Add(colorRow);
                infoStack.Children.Add(helpText1);
                infoStack.Children.Add(helpText2);
                
                containerStack.Children.Add(infoBorder);
            }

            magnifierBorder = new Border
            {
                Width = MagnifierSize,
                // Height is Auto
                BorderBrush = Brushes.White, // White Border
                BorderThickness = new Thickness(borderThick),
                Background = Brushes.Black,
                Child = containerStack,
                Visibility = Visibility.Collapsed,
                CornerRadius = new CornerRadius(cornerRad), // Rounded total
                RenderTransform = new TranslateTransform()
            };

            // Shadow
            magnifierBorder.Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 10,
                ShadowDepth = 3,
                Opacity = 0.7
            };

            canvas.Children.Add(magnifierBorder);
            Panel.SetZIndex(magnifierBorder, 1000);

            // Fullscreen Crosshair (Keep existing logic but user didn't ask to change it, 
            // but previous code had it. I'll preserve it.)
            crosshairHorizontal = new Line
            {
                Stroke = Brushes.Red,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 2, 2 },
                Visibility = Visibility.Collapsed
            };
            crosshairVertical = new Line
            {
                Stroke = Brushes.Red,
                StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 2, 2 },
                Visibility = Visibility.Collapsed
            };
            
            // Add full screen crosshairs behind magnifier? Or atop?
            // Existing code added them after magnifier but typically crosshairs are below UI.
            // But previous code was: canvas.Children.Add(crosshairHorizontal);
            // I'll keep it.
            canvas.Children.Add(crosshairHorizontal);
            canvas.Children.Add(crosshairVertical);
            Panel.SetZIndex(crosshairHorizontal, 1001);
            Panel.SetZIndex(crosshairVertical, 1001);
        }
        
        private void SnippingWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            startPoint = e.GetPosition(canvas);
            isSelecting = true;
            Mouse.Capture(this);
            // CompositionTarget.Rendering += CompositionTarget_Rendering; // 제거됨 (오버레이 클래스 내에서 처리)

            // 오버레이 시작
            selectionOverlay?.StartSelection(startPoint);
            
            // 크기 표시 숨기기 (오버레이가 처리하지만 혹시 모르니 제거)
            // sizeTextBlock.Visibility = Visibility.Collapsed;
        }
        private void SnippingWindow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            try
            {
                if (!isSelecting) return;
                isSelecting = false;
                // CompositionTarget.Rendering -= CompositionTarget_Rendering; // 제거됨
                if (Mouse.Captured == this) Mouse.Capture(null);
                
                // 돋보기 및 십자선 숨기기
                HideMagnifier();
                
                // 오버레이 종료 및 최종 사각형 획득 
                // [Fix] 즉시편집 모드이면서 오버레이 모드(screenCapture == null)인 경우, 
                // 배경 캡처 시 빨간 라인이 들어가지 않도록 일단 숨김 (나중에 다시 표시)
                bool hideVisuals = !instantEditMode || screenCapture == null;
                Rect finalRect = selectionOverlay?.EndSelection(hideVisuals: hideVisuals) ?? new Rect(0,0,0,0);
                
                // 선택 영역 저장 (다른 메서드에서 사용)
                currentSelectionRect = finalRect;

                // 선택된 영역 계산 (Start/End Point 대신 최종 Rect 사용)
                double width = finalRect.Width;
                double height = finalRect.Height;

                // 최소 크기 확인
                if (width < 5 || height < 5)
                {
                    // Just Clicked (very small movement) -> Copy Color with Sticker
                    CopyColorToClipboard(closeWindow: false); 
                    
                    // Reset selection (오버레이 리셋)
                    selectionOverlay?.Reset();
                    return;
                }

                // Convert from WPF DIPs to exact physical device pixels via PresentationSource/PointToScreen
                Point ptTopLeft = canvas.PointToScreen(finalRect.TopLeft);
                Point ptBottomRight = canvas.PointToScreen(finalRect.BottomRight);
                int globalX = (int)Math.Round(ptTopLeft.X);
                int globalY = (int)Math.Round(ptTopLeft.Y);
                int pxWidth = Math.Max(1, (int)Math.Round(ptBottomRight.X - ptTopLeft.X));
                int pxHeight = Math.Max(1, (int)Math.Round(ptBottomRight.Y - ptTopLeft.Y));

                SelectedArea = new Int32Rect(globalX, globalY, pxWidth, pxHeight);

                // [최적화] 비동기 캡처로 UI 반응 속도 향상
                if (instantEditMode)
                {
                    // [Fix] 캡처를 먼저 수행하고, 완료 후 툴바 표시
                    if (screenCapture == null)
                    {
                        var token = _captureCts.Token;
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                        BeginExcludeFromCapture(hwnd);

                        // 오버레이 모드: 백그라운드 캡처
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                if (token.IsCancellationRequested) return;
                                Thread.Sleep(40); // UI 업데이트 대기
                                if (token.IsCancellationRequested) return;

                                var fullScreen = ScreenCaptureUtility.CaptureScreen();
                                if (fullScreen != null && !token.IsCancellationRequested)
                                {
                                    if (fullScreen.CanFreeze) fullScreen.Freeze();

                                    Dispatcher.BeginInvoke(() =>
                                    {
                                        if (_isClosing || disposed || token.IsCancellationRequested) return;

                                        screenCapture = fullScreen;
                                        screenImage.Source = screenCapture;
                                        screenImage.Visibility = Visibility.Visible;

                                        CreateFrozenImage(pxWidth, pxHeight, globalX, globalY);

                                        // 캡처 완료 후 툴바 표시 및 선택 영역 복원
                                        ShowEditToolbar();
                                        if (selectionOverlay != null)
                                        {
                                            selectionOverlay.SetRect(currentSelectionRect);
                                            selectionOverlay.SetVisibility(Visibility.Visible);
                                            selectionOverlay.SetOverlayVisibility(Visibility.Visible);
                                        }
                                    });
                                }
                            }
                            catch { }
                            finally
                            {
                                if (!Dispatcher.HasShutdownStarted)
                                {
                                    Dispatcher.BeginInvoke(() => EndExcludeFromCapture(hwnd));
                                }
                            }
                        }, token);
                    }
                    else
                    {
                        // 정지 캡처 모드: 이미 이미지가 있음 - 바로 툴바 표시
                        if (screenImage.Source == null) screenImage.Source = screenCapture;
                        screenImage.Visibility = Visibility.Visible;
                        CreateFrozenImage(pxWidth, pxHeight, globalX, globalY);
                        ShowEditToolbar();
                    }
                }
                else
                {
                    // 즉시편집 모드가 아닐 때도 비동기 처리 (부드러운 전환)
                    if (screenCapture == null)
                    {
                        var token = _captureCts.Token;
                        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                        var captureRect = SelectedArea;
                        int centerX = globalX + pxWidth / 2;
                        int centerY = globalY + pxHeight / 2;
                        this.UpdateLayout(); // UI 상태 강제 갱신
                        BeginExcludeFromCapture(hwnd);

                        // ★ 최적화: 전체 가상 화면 대신 선택 영역(captureRect)만 직접 캡처하고 메타데이터도 백그라운드에서 조회
                        _ = Task.Run(() =>
                        {
                            try
                            {
                                if (token.IsCancellationRequested) return;
                                Thread.Sleep(40); // UI 업데이트 대기 시간 확보 (빨간 선 제거 반영)
                                if (token.IsCancellationRequested) return;

                                var capturedArea = ScreenCaptureUtility.CaptureArea(captureRect);
                                var capturedMeta = ScreenCaptureUtility.GetWindowAtPoint(centerX, centerY);

                                Dispatcher.BeginInvoke(() =>
                                {
                                    EndExcludeFromCapture(hwnd);
                                    if (_isClosing || disposed || token.IsCancellationRequested) return;

                                    if (capturedArea != null)
                                    {
                                        if (capturedArea.CanFreeze) capturedArea.Freeze();
                                        _originalCroppedImage = capturedArea;

                                        if (_cornerRadius > 0)
                                        {
                                            var s = Settings.Load();
                                            Color edgeColor = Colors.Red;
                                            try { edgeColor = (Color)ColorConverter.ConvertFromString(s.EdgeLineColor); } catch { }

                                            SelectedFrozenImage = EdgeCaptureHelper.CreateEdgeLineCapture(
                                                capturedArea,
                                                _cornerRadius,
                                                s.EdgeBorderThickness,
                                                edgeColor,
                                                s.HasEdgeShadow,
                                                s.EdgeShadowBlur,
                                                s.EdgeShadowDepth,
                                                s.EdgeShadowOpacity
                                            );
                                        }
                                        else
                                        {
                                            SelectedFrozenImage = capturedArea;
                                        }

                                        if (capturedMeta.AppName != "Unknown" && capturedMeta.Title != "Unknown")
                                        {
                                            _sourceApp = capturedMeta.AppName;
                                            _sourceTitle = capturedMeta.Title;
                                        }

                                        try { DialogResult = true; } catch { }
                                    }
                                    else
                                    {
                                        try { DialogResult = false; } catch { }
                                    }
                                    Close();
                                });
                            }
                            catch
                            {
                                if (!Dispatcher.HasShutdownStarted)
                                {
                                    Dispatcher.BeginInvoke(() =>
                                    {
                                        EndExcludeFromCapture(hwnd);
                                        if (!_isClosing && !disposed)
                                        {
                                            try { DialogResult = false; } catch { }
                                            Close();
                                        }
                                    });
                                }
                            }
                        }, token);
                    }
                    else
                    {
                        CreateFrozenImage(pxWidth, pxHeight, globalX, globalY);
                        DialogResult = true;
                        Close();
                    }
                }
            }
            catch (Exception ex)
            {
                // 예외 발생 시 안전하게 처리
                System.Diagnostics.Debug.WriteLine($"SnippingWindow MouseUp Error: {ex.Message}");
                try
                {
                    DialogResult = false;
                    Close();
                }
                catch { }
            }
        }
        
        // [추가] 선택 영역 이미지 생성 헬퍼 메서드
        private void CreateFrozenImage(int pxWidth, int pxHeight, int globalX, int globalY)
        {
            // 동결된 배경(screenCapture)에서 선택 영역만 잘라 저장 (가능할 때)
            try
            {
                if (screenCapture != null && pxWidth > 0 && pxHeight > 0)
                {
                    var cropRect = DisplayCoordinateHelper.PhysicalRectToBitmapRect(
                        new Int32Rect(globalX, globalY, pxWidth, pxHeight),
                        screenCapture.PixelWidth,
                        screenCapture.PixelHeight);

                    if (cropRect.Width > 0 && cropRect.Height > 0)
                    {
                        // ★ 최적화: DrawingVisual + RenderTargetBitmap 재렌더링 대신 직접 픽셀 복사로 분리
                        var tempCrop = new CroppedBitmap(screenCapture, cropRect);
                        int stride = (tempCrop.PixelWidth * tempCrop.Format.BitsPerPixel + 7) / 8;
                        byte[] pixels = new byte[stride * tempCrop.PixelHeight];
                        tempCrop.CopyPixels(pixels, stride, 0);

                        var cropped = BitmapSource.Create(
                            tempCrop.PixelWidth,
                            tempCrop.PixelHeight,
                            96,
                            96,
                            tempCrop.Format,
                            tempCrop.Palette,
                            pixels,
                            stride);
                        if (cropped.CanFreeze) cropped.Freeze();

                        _originalCroppedImage = cropped; // [추가] 원본 저장

                        // 엣지 캡처 적용: 반지름이 0보다 크면 저장된 엣지 설정을 모두 적용
                        if (_cornerRadius > 0)
                        {
                            var s = Settings.Load();
                            Color edgeColor = Colors.Red;
                            try { edgeColor = (Color)ColorConverter.ConvertFromString(s.EdgeLineColor); } catch { }

                            SelectedFrozenImage = EdgeCaptureHelper.CreateEdgeLineCapture(
                                cropped,
                                _cornerRadius,
                                s.EdgeBorderThickness,
                                edgeColor,
                                s.HasEdgeShadow,
                                s.EdgeShadowBlur,
                                s.EdgeShadowDepth,
                                s.EdgeShadowOpacity
                            );
                        }
                        else
                        {
                            SelectedFrozenImage = cropped;
                        }
                    }
                }
            }
            catch { /* ignore crop errors */ }

            // 선택한 영역의 중심점에서 창 메타데이터 캡처
            int centerX = globalX + pxWidth / 2;
            int centerY = globalY + pxHeight / 2;
            if (instantEditMode)
            {
                // 즉시 편집 툴바 표시 지연을 막기 위해 백그라운드에서 창 메타데이터 조회
                _ = Task.Run(() =>
                {
                    try
                    {
                        var capturedMeta = ScreenCaptureUtility.GetWindowAtPoint(centerX, centerY);
                        if (capturedMeta.AppName != "Unknown" && capturedMeta.Title != "Unknown")
                        {
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (_isClosing || disposed) return;
                                _sourceApp = capturedMeta.AppName;
                                _sourceTitle = capturedMeta.Title;
                            });
                        }
                    }
                    catch { /* fallback to initial metadata */ }
                });
            }
            else
            {
                try
                {
                    var capturedMeta = ScreenCaptureUtility.GetWindowAtPoint(centerX, centerY);
                    if (capturedMeta.AppName != "Unknown" && capturedMeta.Title != "Unknown")
                    {
                        _sourceApp = capturedMeta.AppName;
                        _sourceTitle = capturedMeta.Title;
                    }
                }
                catch { /* fallback to initial metadata */ }
            }
        }
        
        // 리팩토링된 오버레이 클래스 사용 (필드 중복 정의 제거)
        
        // 돋보기 업데이트용 throttling
        private Point lastMagnifierPoint;
        private const double MinMagnifierMoveDelta = 3.0; 
        private readonly System.Diagnostics.Stopwatch magnifierStopwatch = new();
        private const int MinMagnifierIntervalMs = 16; 
        private const int MinMagnifierIntervalMsDragging = 33; 
        private const int MinMagnifierIntervalMsOverlay = 50; 
        private const double MinMagnifierMoveDeltaDragging = 5.0; 

        // MouseMove Handler
        private void SnippingWindow_MouseMove(object sender, MouseEventArgs e)
        {
            Point currentPoint = e.GetPosition(canvas);
            
            int magnifierInterval = isSelecting ? MinMagnifierIntervalMsDragging : MinMagnifierIntervalMs;
            double magnifierDelta = isSelecting ? MinMagnifierMoveDeltaDragging : MinMagnifierMoveDelta;

            // 오버레이 모드(투명창)일 때는 렌더링 부하를 줄이기 위해 인터벌을 늘림
            if (isOverlayMode) magnifierInterval = MinMagnifierIntervalMsOverlay;

            bool isTimeElapse = magnifierStopwatch.ElapsedMilliseconds >= magnifierInterval;
            bool isDistanceMoved = Math.Abs(currentPoint.X - lastMagnifierPoint.X) >= magnifierDelta ||
                                   Math.Abs(currentPoint.Y - lastMagnifierPoint.Y) >= magnifierDelta;

            bool shouldUpdate = false;

            if (isOverlayMode)
            {
                // 오버레이 모드: 시간 경과 AND 이동 거리 모두 만족해야 업데이트 (성능 최우선 - 뚝뚝 끊김 방지)
                shouldUpdate = isTimeElapse && isDistanceMoved;
            }
            else
            {
                // 일반 모드: 시간 경과 OR 이동 거리 만족 시 업데이트 (반응성 최우선 - 부드러움 복구)
                shouldUpdate = isTimeElapse || isDistanceMoved;
            }

            if (shouldUpdate)
            {
                UpdateMagnifier(currentPoint);
                lastMagnifierPoint = currentPoint;
                magnifierStopwatch.Restart();
            }
            
            if (!isSelecting) return;

            // 오버레이 업데이트
            selectionOverlay?.UpdateSelection(currentPoint);
        }

        private void HideMagnifier()
        {
            if (magnifierBorder != null)
                magnifierBorder.Visibility = Visibility.Collapsed;
            if (crosshairHorizontal != null)
                crosshairHorizontal.Visibility = Visibility.Collapsed;
            if (crosshairVertical != null)
                crosshairVertical.Visibility = Visibility.Collapsed;
        }

        // CompositionTarget_Rendering 메서드 제거 (CaptureSelectionOverlay가 내부적으로 처리)
        private void UpdateMagnifier(Point mousePos)
        {
            if (!showMagnifier && !showColorPalette) return;
            // screenCapture 체크 제거: 이미지가 없어도 십자선은 그려야 함
            if (magnifierBorder == null)
                return;

            try
            {
                // 배경 이미지가 있을 때만 돋보기 표시
                var magSource = screenCapture ?? _magnifierCapture;
                if (magSource != null)
                {
                    // 돋보기 표시
                    magnifierBorder.Visibility = Visibility.Visible;

                    var vBoundsPx = DisplayCoordinateHelper.GetPhysicalVirtualScreen();
                    var pxPt = canvas.PointToScreen(mousePos);
                    int centerX = (int)Math.Round(pxPt.X) - vBoundsPx.X;
                    int centerY = (int)Math.Round(pxPt.Y) - vBoundsPx.Y;

                    // 1. Update Zoomed Image (If Magnifier Enabled)
                    if (showMagnifier && magnifierImage != null)
                    {
                        int cropSize = (int)(MagnifierSize / MagnificationFactor);
                        int halfCrop = cropSize / 2;

                        int cropX = Math.Max(0, Math.Min(centerX - halfCrop, magSource.PixelWidth - cropSize));
                        int cropY = Math.Max(0, Math.Min(centerY - halfCrop, magSource.PixelHeight - cropSize));
                        int cropW = Math.Min(cropSize, magSource.PixelWidth - cropX);
                        int cropH = Math.Min(cropSize, magSource.PixelHeight - cropY);

                        if (cropW > 0 && cropH > 0)
                        {
                            var croppedBitmap = new CroppedBitmap(magSource, new Int32Rect(cropX, cropY, cropW, cropH));
                            magnifierImage.Source = croppedBitmap;
                        }
                    }

                    // 2. Extract Color at Cursor (If Palette Enabled)
                    if (showColorPalette)
                    {
                        if (centerX >= 0 && centerY >= 0 && centerX < magSource.PixelWidth && centerY < magSource.PixelHeight)
                        {
                            var rect = new Int32Rect(centerX, centerY, 1, 1);
                            try 
                            {
                                magSource.CopyPixels(rect, _magnifierPixelBuffer, 4, 0);
                                lastHoverColor = Color.FromRgb(_magnifierPixelBuffer[2], _magnifierPixelBuffer[1], _magnifierPixelBuffer[0]);
                                
                                if (_colorPreviewBrush != null)
                                    _colorPreviewBrush.Color = lastHoverColor;
                                else if (colorPreviewRect != null)
                                    colorPreviewRect.Fill = new SolidColorBrush(lastHoverColor);
                                
                                UpdateColorInfoText();
                            }
                            catch { }
                        }

                        // 3. Update Coords Text (only when coordinates actually changed)
                        if (coordsTextBlock != null && (centerX != _lastMagnifierX || centerY != _lastMagnifierY))
                        {
                            _lastMagnifierX = centerX;
                            _lastMagnifierY = centerY;
                            coordsTextBlock.Text = $"({centerX}, {centerY})";
                        }
                    }

                    // 4. Update Position
                    double offsetX = 20; 
                    double offsetY = 20; 
                    
                    double magnifierX = mousePos.X + offsetX;
                    double magnifierY = mousePos.Y + offsetY;
                    
                    // Get actual height including the new info panel
                    double totalHeight = magnifierBorder.ActualHeight;
                    if (double.IsNaN(totalHeight) || totalHeight == 0) totalHeight = MagnifierSize + 100; // Estimate

                    if (magnifierX + MagnifierSize > vWidth)
                        magnifierX = mousePos.X - MagnifierSize - offsetX;
                    if (magnifierY + totalHeight > vHeight)
                        magnifierY = mousePos.Y - totalHeight - offsetY;

                    if (magnifierBorder.RenderTransform is TranslateTransform tt)
                    {
                        tt.X = magnifierX;
                        tt.Y = magnifierY;
                    }
                    else
                    {
                        Canvas.SetLeft(magnifierBorder, magnifierX);
                        Canvas.SetTop(magnifierBorder, magnifierY);
                    }
                }
                else
                {
                    // 이미지가 없으면 돋보기 숨김 (오버레이 모드)
                    magnifierBorder.Visibility = Visibility.Collapsed;
                }

                // 5. Update Fullscreen Crosshairs (이미지 유무와 상관없이 표시)
                if (crosshairHorizontal != null && crosshairVertical != null)
                {
                    crosshairHorizontal.Visibility = Visibility.Visible;
                    crosshairVertical.Visibility = Visibility.Visible;
                    
                    crosshairHorizontal.X1 = 0; crosshairHorizontal.X2 = vWidth;
                    crosshairHorizontal.Y1 = mousePos.Y; crosshairHorizontal.Y2 = mousePos.Y;
                    
                    crosshairVertical.X1 = mousePos.X; crosshairVertical.X2 = mousePos.X;
                    crosshairVertical.Y1 = 0; crosshairVertical.Y2 = vHeight;
                }
            }
            catch
            {
                magnifierBorder.Visibility = Visibility.Collapsed;
            }
        }

        private void UpdateColorInfoText()
        {
            if (colorValueTextBlock == null) return;
            
            // Force Layout Update or Text Refresh
            if (isColorHexFormat)
            {
                colorValueTextBlock.Text = $"#{lastHoverColor.R:X2}{lastHoverColor.G:X2}{lastHoverColor.B:X2}";
            }
            else
            {
                colorValueTextBlock.Text = $"({lastHoverColor.R}, {lastHoverColor.G}, {lastHoverColor.B})";
            }
        }

        private void CopyColorToClipboard(bool closeWindow = false)
        {
            try
            {
                string textToCopy = "";
                if (isColorHexFormat)
                    textToCopy = $"#{lastHoverColor.R:X2}{lastHoverColor.G:X2}{lastHoverColor.B:X2}";
                else
                    textToCopy = $"{lastHoverColor.R}, {lastHoverColor.G}, {lastHoverColor.B}";
                
                // [Fix] 성공 시에만 스티커 표시
                if (ScreenCaptureUtility.CopyTextToClipboard(textToCopy))
                {
                    // Show Sticker (Toast) 
                    string msg = ResLoc.GetString("CopiedToClipboard");
                    StickerWindow.Show(msg);

                    if (closeWindow)
                    {
                        DialogResult = false; // Cancel capture essentially, but job done.
                        Close();
                    }
                }
            }
            catch { }
        }

        private void SnippingWindow_Deactivated(object? sender, EventArgs e)
        {
            // If user is dragging and the window deactivates (e.g., OS focus glitch), re-activate and recapture
            if (isSelecting)
            {
                try
                {
                    Topmost = true;
                    Activate();
                    if (Mouse.Captured != this && Mouse.LeftButton == MouseButtonState.Pressed)
                    {
                        Mouse.Capture(this);
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// [Fix] 창이 다시 활성화될 때 렌더링 상태 갱신 (장시간 방치 후 드래그 문제 해결)
        /// </summary>
        private void SnippingWindow_Activated(object? sender, EventArgs e)
        {
            try
            {
                // 캔버스 레이아웃 강제 갱신
                canvas.InvalidateVisual();
                canvas.UpdateLayout();
                
                // selectionOverlay가 있으면 상태 리셋 (다음 드래그를 위해 준비)
                // 단, 즉시편집 모드(instantEditMode)일 때는 선택 영역을 유지해야 하므로 리셋하지 않음
                if (selectionOverlay != null && !selectionOverlay.IsSelecting && !instantEditMode)
                {
                    selectionOverlay.Reset();
                }
            }
            catch { }
        }

        private void SnippingWindow_LostMouseCapture(object? sender, MouseEventArgs e)
        {
            // During drag, if capture is lost while the left button is still down, recapture to keep visuals updating
            if (isSelecting && Mouse.LeftButton == MouseButtonState.Pressed)
            {
                try
                {
                    Mouse.Capture(this);
                }
                catch { }
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _isClosing = true;
            CleanupResources();
            try { LocalizationManager.LanguageChanged -= OnLanguageChanged; } catch { }
            base.OnClosed(e);
        }

        private void CleanupResources()
        {
            if (disposed) return;
            disposed = true;
            _isClosing = true;

            try
            {
                try { _captureCts.Cancel(); } catch { }
                try { _captureCts.Dispose(); } catch { }

                // 타이머 정지
                if (memoryCleanupTimer != null)
                {
                    memoryCleanupTimer.Stop();
                    memoryCleanupTimer = null;
                }
                if (_drawHintTimer != null)
                {
                    _drawHintTimer.Stop();
                    _drawHintTimer = null;
                }

                // 이벤트 핸들러 해제 (GC 루트 및 시각 트리 참조 즉시 끊기)
                MouseLeftButtonDown -= SnippingWindow_MouseLeftButtonDown;
                MouseMove -= SnippingWindow_MouseMove;
                MouseLeftButtonUp -= SnippingWindow_MouseLeftButtonUp;
                KeyDown -= SnippingWindow_KeyDown;
                PreviewKeyDown -= SnippingWindow_PreviewKeyDown;
                Deactivated -= SnippingWindow_Deactivated;
                LostMouseCapture -= SnippingWindow_LostMouseCapture;
                Activated -= SnippingWindow_Activated;

                if (_drawingCanvas != null)
                {
                    _drawingCanvas.MouseMove -= EditCanvas_MouseMove;
                    _drawingCanvas.Children.Clear();
                }

                if (_editorManager != null)
                {
                    _editorManager.EdgePropertiesChanged -= UpdateEdgeLinePreview;
                    if (_mosaicRequiredHandler != null) _editorManager.MosaicRequired -= _mosaicRequiredHandler;
                    _editorManager.ElementAdded -= OnElementAdded;
                    if (_actionOccurredHandler != null) _editorManager.ActionOccurred -= _actionOccurredHandler;
                }

                selectionOverlay?.Dispose();
                
                // 마우스 캡처 해제
                if (Mouse.Captured == this)
                {
                    Mouse.Capture(null);
                }

                // 대용량 비트맵 및 UI 요소 참조 해제 (UI 스레드 블로킹 GC.Collect 호출 제거)
                if (screenImage != null) screenImage.Source = null;
                if (magnifierImage != null) magnifierImage.Source = null;
                if (_edgePreviewImage != null) _edgePreviewImage.Source = null;
                screenCapture = null;
                _magnifierCapture = null;
                _originalCroppedImage = null;
                if (IsCancelled) SelectedFrozenImage = null;

                drawnElements.Clear();
                undoStack.Clear();
                redoStack.Clear();
                resizeHandles.Clear();
                objectResizeHandles.Clear();
                canvas.Children.Clear();
            }
            catch { /* 정리 중 오류 무시 */ }
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        
        protected virtual void Dispose(bool disposing)
        {
            if (!disposed)
            {
                if (disposing)
                {
                    CleanupResources();
                }
                disposed = true;
            }
        }

        ~SnippingWindow()
        {
            Dispose(false);
        }

        public void EnableInstantEditMode()
        {
            instantEditMode = true;
        }

        // 미리 선택된 영역 설정 (창캡처/단위캡처용)
        public void SetPreselectedArea(Rect screenRect)
        {
            if (!instantEditMode) return;
            
            // 화면 좌표를 캔버스 좌표로 변환
            double canvasX = screenRect.X - vLeft;
            double canvasY = screenRect.Y - vTop;
            
            currentSelectionRect = new Rect(canvasX, canvasY, screenRect.Width, screenRect.Height);
            
            // DPI 및 물리 영역 변환
            var vBounds = System.Windows.Forms.SystemInformation.VirtualScreen;
            double scaleX = vWidth > 0 ? (double)vBounds.Width / vWidth : 1.0;
            double scaleY = vHeight > 0 ? (double)vBounds.Height / vHeight : 1.0;

            int pxLeft = (int)Math.Round(canvasX * scaleX);
            int pxTop = (int)Math.Round(canvasY * scaleY);
            int pxWidth = (int)Math.Round(screenRect.Width * scaleX);
            int pxHeight = (int)Math.Round(screenRect.Height * scaleY);

            int globalX = vBounds.X + pxLeft;
            int globalY = vBounds.Y + pxTop;

            SelectedArea = new Int32Rect(globalX, globalY, pxWidth, pxHeight);

            // 선택 영역 이미지 생성
            try
            {
                if (screenCapture != null && pxWidth > 0 && pxHeight > 0)
                {
                    int relX = Math.Max(0, Math.Min(pxLeft, screenCapture.PixelWidth - 1));
                    int relY = Math.Max(0, Math.Min(pxTop, screenCapture.PixelHeight - 1));
                    int cw = Math.Max(0, Math.Min(pxWidth, screenCapture.PixelWidth - relX));
                    int ch = Math.Max(0, Math.Min(pxHeight, screenCapture.PixelHeight - relY));

                    if (cw > 0 && ch > 0)
                    {
                        var cropRect = new Int32Rect(relX, relY, cw, ch);
                        SelectedFrozenImage = new CroppedBitmap(screenCapture, cropRect);
                        _originalCroppedImage = SelectedFrozenImage; // [추가] 원본 저장
                    }
                }
            }
            catch { }

            // 선택 영역 시각화
            if (selectionOverlay != null)
            {
                selectionOverlay.SetRect(currentSelectionRect);
                selectionOverlay.SetVisibility(Visibility.Visible);
            }

            // 즉시편집 툴바 표시
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ShowEditToolbar();
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private void ShowEditToolbar()
        {
            if (_isClosing || disposed) return;

            // 선택 모드 종료
            isSelecting = false;

            // 배경 이미지가 준비되어 있다면 캔버스 배경 Image 컨트롤에도 보장
            if (screenCapture != null && screenImage.Source == null)
            {
                screenImage.Source = screenCapture;
                screenImage.Visibility = Visibility.Visible;
            }
            selectionOverlay?.SetOverlayVisibility(Visibility.Visible);
            
            // 마우스 이벤트 핸들러 해제
            MouseMove -= SnippingWindow_MouseMove;
            MouseLeftButtonDown -= SnippingWindow_MouseLeftButtonDown;
            MouseLeftButtonUp -= SnippingWindow_MouseLeftButtonUp;
            
            // 돋보기 숨기기
            if (magnifierBorder != null)
                magnifierBorder.Visibility = Visibility.Collapsed;
            if (crosshairHorizontal != null)
                crosshairHorizontal.Visibility = Visibility.Collapsed;
            if (crosshairVertical != null)
                crosshairVertical.Visibility = Visibility.Collapsed;
            
            // 크기 표시 숨기기
            selectionOverlay?.SetSizeTextVisibility(Visibility.Collapsed);
            
            // 마우스 커서 변경
            Cursor = Cursors.Arrow;
            
            // 선택 영역 위치 계산
            double selectionLeft = currentSelectionRect.Left;
            double selectionTop = currentSelectionRect.Top;
            double selectionWidth = currentSelectionRect.Width;
            double selectionHeight = currentSelectionRect.Height;
            
            // [수정] 툴바 위치 계산 로직 통합
            var (isVertical, tLeft, tTop) = CalculateToolbarPosition();
            isVerticalToolbarLayout = isVertical;
            
            // [수정] 편집 툴바 컨테이너 (AllowsTransparency 창에서 DropShadowEffect는 D3D 표면 유실 및 종료 지연을 유발하므로 테두리로 대체)
            toolbarContainer = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(5),
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Arrow
            };
            toolbarContainer.SetResourceReference(Border.BackgroundProperty, "ThemePanelBackground");
            toolbarContainer.SetResourceReference(Border.BorderBrushProperty, "ThemeBorder");
            toolbarContainer.SetResourceReference(TextElement.ForegroundProperty, "ThemeForeground");
            Panel.SetZIndex(toolbarContainer, 5000); // 최상단 유지

            if (isVerticalToolbarLayout)
            {
                toolbarContainer.Width = 60; // 세로 레이아웃 고정 너비
            }
            else
            {
                toolbarContainer.Height = 55; // 가로 레이아웃 고정 높이
            }

            // [수정] 내부 스택패널 - 레이아웃에 따라 방향 조정
            toolbarPanel = new StackPanel
            {
                Orientation = isVerticalToolbarLayout ? Orientation.Vertical : Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            
            toolbarContainer.Child = toolbarPanel;
            
            // 팔레트는 동적 계산으로 변경되었으므로 내부 함수 제거

            
            // 선택 버튼
            var selectButton = CreateToolButton("cursor.png", ResLoc.GetString("Select"), GetLocalizedTooltip("Select"));
            selectButton.Tag = "선택";
            selectButton.Click += (s, e) => ToggleToolPalette("선택", selectButton);

            var penButton = CreateToolButton("pen.png", ResLoc.GetString("Pen"), GetLocalizedTooltip("Pen"));
            penButton.Tag = "펜";
            penButton.Click += (s, e) => ToggleToolPalette("펜", penButton);
            
            var highlighterButton = CreateToolButton("highlight.png", ResLoc.GetString("Highlighter"), GetLocalizedTooltip("Highlighter"));
            highlighterButton.Tag = "형광펜";
            highlighterButton.Click += (s, e) => ToggleToolPalette("형광펜", highlighterButton);
            
            var textButton = CreateToolButton("text.png", ResLoc.GetString("Text"), GetLocalizedTooltip("TextAdd"));
            textButton.Tag = "텍스트";
            textButton.Click += (s, e) => ToggleToolPalette("텍스트", textButton);
            
            var shapeButton = CreateToolButton("shape.png", ResLoc.GetString("ShapeLbl"), GetLocalizedTooltip("ShapeOptions"));
            shapeButton.Tag = "도형";
            shapeButton.Click += (s, e) => ToggleToolPalette("도형", shapeButton);
            
            var numberingButton = CreateToolButton("numbering.png", ResLoc.GetString("Numbering"), GetLocalizedTooltip("Numbering"));
            numberingButton.Tag = "넘버링";
            numberingButton.Click += (s, e) => ToggleToolPalette("넘버링", numberingButton);
            
            var mosaicButton = CreateToolButton("mosaic.png", ResLoc.GetString("Mosaic"), GetLocalizedTooltip("Mosaic"));
            mosaicButton.Tag = "모자이크";
            mosaicButton.Click += (s, e) => ToggleToolPalette("모자이크", mosaicButton);
            
            var eraserButton = CreateToolButton("eraser.png", ResLoc.GetString("Eraser"), GetLocalizedTooltip("Eraser"));
            eraserButton.Tag = "지우개";
            eraserButton.Click += (s, e) => ToggleToolPalette("지우개", eraserButton);

            var edgeLineButton = CreateToolButton("edge_3.png", ResLoc.GetString("EdgeLine"), ResLoc.GetString("EdgeLine"));
            edgeLineButton.Tag = "엣지라인";
            edgeLineButton.Click += (s, e) => ToggleToolPalette("엣지라인", edgeLineButton);

            // 이미지 검색 버튼
            var imageSearchButton = CreateToolButton("img_find.png", ResLoc.GetString("ImageSearch"), GetLocalizedTooltip("ImageSearch"));
            imageSearchButton.Click += async (s, e) => 
            { 
                await PerformImageSearch();
            };

            // OCR 버튼
            var ocrButton = CreateToolButton("extract_text.png", ResLoc.GetString("OcrCapture") ?? "OCR", GetLocalizedTooltip("OcrCapture"));
            ocrButton.Click += async (s, e) => 
            { 
                await PerformOcr();
            };

            // [추가] 이미지 링크 버튼
            var imageLinkButton = CreateToolButton("img_link.png", ResLoc.GetString("ImageLinkButtonText"), ResLoc.GetString("ImageLinkTooltip"));
            imageLinkButton.Click += async (s, e) => 
            { 
                await PerformImageLink();
            };

            // [추가] 고정핀 버튼
            var pinButton = CreateToolButton("pin.png", LocalizationManager.Get("Pin") ?? "Pin", LocalizationManager.Get("PinToScreen") ?? "Pin to Screen");
            pinButton.Click += (s, e) => 
            {
                PinImageToScreen();
            };

            // 구분선
            var separator = new Border
            {
                Tag = "Separator", // [분별용 태그]
                Width = isVerticalToolbarLayout ? 30 : 1,
                Height = isVerticalToolbarLayout ? 1 : 30,
                Background = (Brush)Application.Current.FindResource("ThemeBorder"),
                Margin = isVerticalToolbarLayout ? new Thickness(0, 3, 0, 3) : new Thickness(3, 0, 3, 0)
            };

             
            // 재캡처 버튼 (기존 취소 버튼 위치)
            var cancelButton = new Button
            {
                Width = 45,
                Height = 40,
                Margin = new Thickness(0.5),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = $"{LocalizationManager.Get("Recapture")} (ESC)",
                Style = null,
                Template = new ControlTemplate(typeof(Button))
                {
                    VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
                }
            };
            
            var cancelStackPanel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            
            // X 텍스트 대신 영역 캡처 아이콘 사용
            var cancelIcon = new Image
            {
                Width = 18,
                Height = 18,
                Margin = new Thickness(0, 1, 0, 1),
                Source = GetCachedIcon("area_capture.png")
            };
            
            var cancelLabel = new TextBlock
            {
                Text = LocalizationManager.Get("Recapture"),
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("ThemeForeground")
            };
            cancelLabel.SetResourceReference(TextBlock.ForegroundProperty, "ThemeForeground");
            
            var cancelViewbox = new Viewbox
            {
                Width = 43,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Child = cancelLabel
            };

            cancelStackPanel.Children.Add(cancelIcon);
            cancelStackPanel.Children.Add(cancelViewbox);
            
            var cancelBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2),
                Child = cancelStackPanel
            };
            cancelBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
            
            cancelButton.Content = cancelBorder;
            
            cancelButton.MouseEnter += (s, e) =>
            {
                cancelBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBorder");
                cancelBorder.Opacity = 0.6;
            };
            
            cancelButton.MouseLeave += (s, e) =>
            {
                cancelBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
                cancelBorder.Opacity = 1.0;
            };
            
            cancelButton.Click += (s, e) =>
            {
                // 모든 그린 요소 제거 (드로잉 전용 캔버스에서 제거)
                foreach (var element in drawnElements.ToList())
                {
                    (_drawingCanvas ?? canvas).Children.Remove(element);
                    InteractiveEditor.RemoveInteractiveElement(_drawingCanvas ?? canvas, element);
                }
                drawnElements.Clear();
                undoStack.Clear();
                
                // 툴바와 팔레트 제거
                if (toolbarContainer != null)
                {
                    canvas.Children.Remove(toolbarContainer);
                    toolbarContainer = null;
                }
                HideColorPalette(); // Hide the new tool options control
                RemoveResizeHandles(); // 리사이즈 핸들 제거
                
                // 즉시편집 모드 해제하고 다시 영역 선택 시작
                isSelecting = false;
                
                // 선택 영역 초기화
                selectionOverlay?.Reset();
                currentSelectionRect = Rect.Empty;
                
                // 마우스 이벤트 복원
                this.MouseLeftButtonDown += SnippingWindow_MouseLeftButtonDown;
                this.MouseMove += SnippingWindow_MouseMove;
                this.MouseLeftButtonUp += SnippingWindow_MouseLeftButtonUp;
            };

            // [추가] 리사이즈 핸들 생성
            CreateResizeHandles();
                       
            // 완료 버튼
            var doneButton = new Button
            {
                Width = 45,
                Height = 40,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = $"{LocalizationManager.Get("OK")} (Enter)",
                Style = null,
                Template = new ControlTemplate(typeof(Button))
                {
                    VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
                }
            };
            
            var doneStackPanel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            
            var doneText = new TextBlock
            {
                Text = "✓",
                FontSize = 16,  // 크기를 약간 줄임
                FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("ThemeForeground"),
                Margin = new Thickness(0, -2, 0, 0)  // 위로 2px 이동
            };
            doneText.SetResourceReference(TextBlock.ForegroundProperty, "ThemeForeground");
            
            var doneLabel = new TextBlock
            {
                Text = LocalizationManager.Get("OK"),
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = (Brush)Application.Current.FindResource("ThemeForeground")
            };
            doneLabel.SetResourceReference(TextBlock.ForegroundProperty, "ThemeForeground");
            
            var doneViewbox = new Viewbox
            {
                Width = 43,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Child = doneLabel
            };
            
            doneStackPanel.Children.Add(doneText);
            doneStackPanel.Children.Add(doneViewbox);
            
            // 완료 버튼용 Border
            var doneBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(2),
                Child = doneStackPanel
            };
            doneBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
            
            doneButton.Content = doneBorder;
            
            doneButton.MouseEnter += (s, e) =>
            {
                doneBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBorder");
                doneBorder.Opacity = (drawnElements.Count > 0) ? 0.9 : 0.6;
            };
            
            doneButton.MouseLeave += (s, e) =>
            {
                doneBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
                doneBorder.Opacity = 1.0;
            };
            
            // 완료 버튼 클릭 이벤트
            doneButton.Click += (s, e) =>
            {
                ConfirmAndClose();
            };
            
            // 구분선 2
            var separator2 = new Border
            {
                Tag = "Separator",
                Width = isVerticalToolbarLayout ? 30 : 1,
                Height = isVerticalToolbarLayout ? 1 : 30,
                Background = (Brush)Application.Current.FindResource("ThemeBorder"),
                Margin = isVerticalToolbarLayout ? new Thickness(0, 3, 0, 3) : new Thickness(3, 0, 3, 0)
            };
            
            // 실행 취소 버튼
            var undoButton = CreateActionButton("undo.png", LocalizationManager.Get("UndoLbl"), $"{LocalizationManager.Get("UndoLbl")} (Ctrl+Z)");
            undoButton.Click += (s, e) => UndoLastAction();

            // 다시 실행 버튼
            var redoButton = CreateActionButton("redo.png", LocalizationManager.Get("RedoLbl"), $"{LocalizationManager.Get("RedoLbl")} (Ctrl+Y)");
            redoButton.Click += (s, e) => RedoLastAction();
            
            // 초기화 버튼
            var resetButton = CreateActionButton("reset.png", LocalizationManager.Get("ResetLbl"), $"{LocalizationManager.Get("ResetLbl")} (Ctrl+R)");
            resetButton.Click += (s, e) => ResetAllDrawings();

            // 구분선 3
            var separator3 = new Border
            {
                Tag = "Separator",
                Width = isVerticalToolbarLayout ? 30 : 1,
                Height = isVerticalToolbarLayout ? 1 : 30,
                Background = new SolidColorBrush(Color.FromRgb(220, 220, 220)),
                Margin = isVerticalToolbarLayout ? new Thickness(0, 3, 0, 3) : new Thickness(3, 0, 3, 0)
            };
            
            // 노트저장 버튼
            var saveNoteButton = CreateActionButton("my_note.png", LocalizationManager.Get("NoteSave"), LocalizationManager.Get("SaveNoteTooltip"));
            saveNoteButton.Click += (s, e) => SaveToNote();

            // 복사 버튼
            var copyButton = CreateActionButton("copy_selected.png", ResLoc.GetString("CopySelected"), $"{GetLocalizedTooltip("CopyToClipboard")} (Ctrl+C)");
            copyButton.Click += (s, e) => CopyToClipboard();
            
            // 저장 버튼
            var saveButton = CreateActionButton("save_selected.png", ResLoc.GetString("Save"), $"{GetLocalizedTooltip("Save")} (Ctrl+S)");
            saveButton.Click += (s, e) => SaveToFile();

            // [수정] 버튼들을 toolbarStackPanel에 추가
            toolbarPanel.Children.Add(selectButton);
            toolbarPanel.Children.Add(penButton);
            toolbarPanel.Children.Add(highlighterButton);
            toolbarPanel.Children.Add(textButton);
            toolbarPanel.Children.Add(shapeButton);
            toolbarPanel.Children.Add(numberingButton);
            toolbarPanel.Children.Add(mosaicButton);
            toolbarPanel.Children.Add(edgeLineButton);
            toolbarPanel.Children.Add(eraserButton);
            toolbarPanel.Children.Add(imageSearchButton);
            toolbarPanel.Children.Add(ocrButton);
            toolbarPanel.Children.Add(imageLinkButton);
            toolbarPanel.Children.Add(pinButton); // [Fix] Add pinButton to toolbar
            toolbarPanel.Children.Add(separator);
            toolbarPanel.Children.Add(cancelButton);
            toolbarPanel.Children.Add(doneButton);
            toolbarPanel.Children.Add(separator2);
            toolbarPanel.Children.Add(undoButton);
            toolbarPanel.Children.Add(redoButton);
            toolbarPanel.Children.Add(resetButton);
            toolbarPanel.Children.Add(separator3);
            toolbarPanel.Children.Add(saveNoteButton);
            toolbarPanel.Children.Add(copyButton);
            toolbarPanel.Children.Add(saveButton);
            
            // 툴바 위치 설정 (초기화)
            UpdateToolbarPosition();

            // [추가] 드로잉 영역 클리핑 설정 및 이벤트 수신 준비
            if (_drawingCanvas != null)
            {
                _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect);
                _drawingCanvas.Background = Brushes.Transparent;
            }

            // 도구 옵션 컨트롤 초기화
            _toolOptionsControl = new CatchCapture.Controls.ToolOptionsControl();
            _toolOptionsControl.Initialize(_editorManager);
            _toolOptionsControl.Visibility = Visibility.Collapsed;
            canvas.Children.Add(_toolOptionsControl);
            Panel.SetZIndex(_toolOptionsControl, 5001); // 툴바보다 위에 표시

            // [추가] 엣지라인 실시간 프리뷰 이미지 초기화
            _edgePreviewImage = new Image
            {
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed
            };
            Panel.SetZIndex(_edgePreviewImage, 1500); // 딤 배경(1000)보다 위, 드로잉보다는 아래
            canvas.Children.Add(_edgePreviewImage);

            // 엣지 속성 변경 이벤트 연결
            _editorManager.EdgePropertiesChanged += UpdateEdgeLinePreview;

            // 펜을 기본 도구로 선택 (첫 실행 시에만, 팔레트는 열지 않음)
            if (string.IsNullOrEmpty(currentTool))
            {
                EnableDrawingMode("펜");
                SetActiveToolButton(penButton);
                ShowDrawHint();
            }

            // [추가] 힌트 라벨 생성
            drawHintLabel = new TextBlock
            {
                Text = "Mouse Right key : Box",
                FontSize = 12,
                Foreground = Brushes.White,
                Background = new SolidColorBrush(Color.FromArgb(128, 0, 0, 0)),
                Padding = new Thickness(5),
                Visibility = Visibility.Collapsed,
                IsHitTestVisible = false
            };
            Panel.SetZIndex(drawHintLabel, 6000); 
            canvas.Children.Add(drawHintLabel);

            // 힌트 위치 갱신을 위한 MouseMove 등록
            if (_drawingCanvas != null)
                _drawingCanvas.MouseMove += EditCanvas_MouseMove;
        }

        private Button CreateToolButton(string iconPath, string label, string tooltip)
        {
            var button = new Button
            {
                Width = 45,
                Height = 40,
                Margin = new Thickness(0.5),
                Padding = new Thickness(0),
                Background = Brushes.Transparent, // 버튼 자체는 투명
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Style = null,
                Template = new ControlTemplate(typeof(Button))
                {
                    VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
                }
            };
            
            // Border로 둥근 모서리 효과 구현
            var border = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0.5)
            };
            border.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
            
            // 아이콘 + 텍스트 세로 배치
            var stackPanel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            
            // 아이콘 이미지
            try
            {
                var icon = new Image
                {
                    Width = 18,  // 요청하신 18 크기
                    Height = 18,
                    Margin = new Thickness(0, 1, 0, 1),
                    Source = GetCachedIcon(iconPath)
                };
                stackPanel.Children.Add(icon);
            }
            catch
            {
                var iconText = new TextBlock
                {
                    Text = GetEmojiForTool(label),
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 1, 0, 1)
                };
                stackPanel.Children.Add(iconText);
            }
            
            // 텍스트
            var textBlock = new TextBlock
            {
                Text = label,
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 0)
            };
            textBlock.SetResourceReference(TextBlock.ForegroundProperty, "ThemeForeground");
            
            var viewbox = new Viewbox
            {
                Width = 43,
                Stretch = Stretch.Uniform, // 비율 유지하며 축소
                StretchDirection = StretchDirection.DownOnly, // 커지지는 않고 작아지기만 함
                Child = textBlock
            };
            
            stackPanel.Children.Add(viewbox);
            border.Child = stackPanel;
            button.Content = border;
            
            // 호버 효과 (Border의 색상을 변경)
            button.MouseEnter += (s, e) =>
            {
                border.SetResourceReference(Border.BackgroundProperty, "ThemeBorder");
                border.Opacity = 0.6;
            };
            
            button.MouseLeave += (s, e) =>
            {
                if (button != activeToolButton)
                {
                    border.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
                    border.Opacity = 1.0;
                }
            };
            
            return button;
        }

        private string GetLocalizedTooltip(string key)
        {
            string tooltipKey = key + "Tooltip";
            string tt = ResLoc.GetString(tooltipKey);
            if (tt == tooltipKey) // Not found
            {
                return ResLoc.GetString(key);
            }
            return tt;
        }

        private string GetEmojiForTool(string label)
        {
            return label switch
            {
                "펜" => "🖊️",
                "형광펜" => "🖍️",
                "텍스트" => "📝",
                "도형" => "🔲",
                "모자이크" => "🎨",
                "지우개" => "🧹",
                "OCR" => "🔍",
                "실행취소" => "↶",
                "초기화" => "⟲",
                "복사" => "📋",
                "저장" => "💾",
                _ => "●"
            };
        }

        private Button CreateActionButton(string iconPath, string label, string tooltip)
        {
            var button = new Button
            {
                Width = 45,
                Height = 40,
                Margin = new Thickness(2),
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = tooltip,
                Style = null,
                Template = new ControlTemplate(typeof(Button))
                {
                    VisualTree = new FrameworkElementFactory(typeof(ContentPresenter))
                }
            };
            
            // 이미 보더가 있는데, 안 보이신다면 색상을 더 진하게 변경:
            var border = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderBrush = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0.5)
            };
            border.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");

            var stackPanel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            try
            {
                var icon = new Image
                {
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(0, 1, 0, 1),
                    Source = GetCachedIcon(iconPath)
                };
                stackPanel.Children.Add(icon);
            }
            catch
            {
                var iconText = new TextBlock
                {
                    Text = GetEmojiForTool(label),
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Margin = new Thickness(0, 1, 0, 1)
                };
                stackPanel.Children.Add(iconText);
            }
            
            var textBlock = new TextBlock
            {
                Text = label,
                FontSize = 9,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 0)
            };
            textBlock.SetResourceReference(TextBlock.ForegroundProperty, "ThemeForeground");
            
            var viewbox = new Viewbox
            {
                Width = 43,
                Stretch = Stretch.Uniform,
                StretchDirection = StretchDirection.DownOnly,
                Child = textBlock
            };
            
            stackPanel.Children.Add(viewbox);
            border.Child = stackPanel;
            button.Content = border;
            
            button.MouseEnter += (s, e) =>
            {
                border.SetResourceReference(Border.BackgroundProperty, "ThemeBorder");
                border.Opacity = 0.6;
            };
            
            button.MouseLeave += (s, e) =>
            {
                border.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
                border.Opacity = 1.0;
            };
            
            return button;
        }

        private void SetActiveToolButton(Button button)
        {
            // 이전 활성 버튼 초기화 (Border 스타일 복구)
            if (activeToolButton != null && activeToolButton.Content is Border oldBorder)
            {
                oldBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBackground");
                oldBorder.Opacity = 1.0;
            }
            
            // 새 활성 버튼 설정 (Border 스타일 강조)
            activeToolButton = button;
            if (activeToolButton != null && activeToolButton.Content is Border newBorder)
            {
                newBorder.SetResourceReference(Border.BackgroundProperty, "ThemeBorder");
                newBorder.Opacity = 0.8;
            }
        }
        
        private void HideColorPalette()
        {
            if (_toolOptionsControl != null)
            {
                _toolOptionsControl.Visibility = Visibility.Collapsed;
            }
        }

        private void OnElementAdded(UIElement element)
        {
            // [제거] 개별 요소 Clip 대신 _drawingCanvas Clip 사용
            redoStack.Clear();

                // [New] Auto-select if it's a shape (including Line/Arrow) or text
                // This puts the user in "Edit Mode" immediately
                // 단, 펜/형광펜(Polyline)은 제외하여 연속 드로잉 방해하지 않음
                if ((element is Shape && !(element is Polyline)) || (element is Canvas c && c.Children.Count > 0)) 
                {
                   SelectObject(element);
                }
        }

        private void SetupEditorEvents()
        {
            canvas.MouseLeftButtonDown -= Canvas_DrawMouseDown;
            canvas.MouseRightButtonDown -= Canvas_DrawMouseDown; // [추가]
            canvas.MouseMove -= Canvas_DrawMouseMove;
            canvas.MouseLeftButtonUp -= Canvas_DrawMouseUp;
            canvas.MouseRightButtonUp -= Canvas_DrawMouseUp; // [추가]
            canvas.MouseLeftButtonDown -= Canvas_SelectMouseDown;
            
            canvas.MouseLeftButtonDown += Canvas_DrawMouseDown;
            canvas.MouseRightButtonDown += Canvas_DrawMouseDown; // [추가]
            canvas.MouseMove += Canvas_DrawMouseMove;
            canvas.MouseLeftButtonUp += Canvas_DrawMouseUp;
            canvas.MouseRightButtonUp += Canvas_DrawMouseUp; // [추가]
        }

        private void EnableDrawingMode(string tool = "펜")
        {
            currentTool = tool;
            canvas.Cursor = Cursors.Pen;
            SetupEditorEvents();
        }

        private void EnableTextMode()
        {
            currentTool = "텍스트";
            canvas.Cursor = Cursors.IBeam;
            SetupEditorEvents();
        }

        private void EnableSelectMode()
        {
            currentTool = "";
            canvas.Cursor = Cursors.Arrow;

            // 기존 이벤트 제거
            canvas.MouseLeftButtonDown -= Canvas_DrawMouseDown;
            canvas.MouseRightButtonDown -= Canvas_DrawMouseDown;
            canvas.MouseLeftButtonDown -= Canvas_SelectMouseDown;
            canvas.MouseMove -= Canvas_DrawMouseMove;
            canvas.MouseLeftButtonUp -= Canvas_DrawMouseUp;
            canvas.MouseRightButtonUp -= Canvas_DrawMouseUp;

            // 선택용 이벤트 등록
            canvas.MouseLeftButtonDown += Canvas_SelectMouseDown;
        }

        private void Canvas_SelectMouseDown(object sender, MouseButtonEventArgs e)
        {
            TrySelectObject(sender, e);
        }

        private bool TrySelectObject(object sender, MouseButtonEventArgs e)
        {
            // [Fix] 팔레트(ToolOptionsControl), 툴바, 혹은 버튼 클릭 시에는 선택 해제 방지
            if (e.OriginalSource is DependencyObject d)
            {
                if (FindParent<CatchCapture.Controls.ToolOptionsControl>(d) != null || 
                    FindParent<Button>(d) != null ||
                    (toolbarContainer != null && (d == toolbarContainer || FindParent<Border>(d) == toolbarContainer)))
                {
                    return true;
                }
            }

            // 리사이즈 핸들이나 이미 선택된 요소의 부속 버튼 클릭 시 무시
            if (e.OriginalSource is FrameworkElement fe && (fe.Name.Contains("ResizeHandle") || fe.Name.Contains("RotationHandle")))
                return true; 

            Point clickPoint = e.GetPosition(canvas);

            // 요소 찾기 (역순으로 검색하여 가장 위에 있는 요소 선택)
            UIElement? clickedElement = null;
            for (int i = drawnElements.Count - 1; i >= 0; i--)
            {
                var element = drawnElements[i];
                if (InteractiveEditor.IsPointInElement(clickPoint, element))
                {
                    clickedElement = element;
                    break;
                }
            }

            if (clickedElement != null)
            {
                SelectObject(clickedElement);
                if (clickedElement is not TextBox) // 텍스트박스는 자체 드래그 로직 사용
                {
                    isDraggingObject = true;
                    objectDragLastPoint = clickPoint;
                    canvas.CaptureMouse();
                    
                    canvas.MouseMove -= Canvas_SelectMouseMove;
                    canvas.MouseMove += Canvas_SelectMouseMove;
                    canvas.MouseLeftButtonUp -= Canvas_SelectMouseUp;
                    canvas.MouseLeftButtonUp += Canvas_SelectMouseUp;
                }
                return true;
            }
            else
            {
                DeselectObject();
                return false;
            }
        }

        private void Canvas_SelectMouseMove(object sender, MouseEventArgs e)
        {
            if (isDraggingObject && selectedObject != null)
            {
                Point currentPoint = e.GetPosition(canvas);
                double dx = currentPoint.X - objectDragLastPoint.X;
                double dy = currentPoint.Y - objectDragLastPoint.Y;

                InteractiveEditor.MoveElement(selectedObject, dx, dy);
                objectDragLastPoint = currentPoint;
                UpdateObjectSelectionUI();
                double rotation = 0;
                if (selectedObject.RenderTransform is RotateTransform rt) rotation = rt.Angle;
                UpdateObjectResizeHandles(InteractiveEditor.GetElementBounds(selectedObject), rotation);
            }
        }

        private void Canvas_SelectMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (isDraggingObject)
            {
                isDraggingObject = false;
                canvas.ReleaseMouseCapture();
            }
        }

        private void SelectObject(UIElement element)
        {
            if (selectedObject == element) return;
            DeselectObject();

            selectedObject = element;
            if (_editorManager != null) _editorManager.SelectedObject = element;

            // 선택 강조 효과 (점선 테두리)
            UpdateObjectSelectionUI();
            CreateObjectResizeHandles();

            // [추가] 선택된 객체의 설정을 팔레트에 반영
            SyncSelectedObjectToEditor();
        }

        private void SyncSelectedObjectToEditor()
        {
            if (selectedObject == null || _editorManager == null) return;

            if (selectedObject is TextBox tb)
            {
                _editorManager.TextFontSize = tb.FontSize;
                _editorManager.TextFontFamily = tb.FontFamily.Source;
                _editorManager.TextFontWeight = tb.FontWeight;
                _editorManager.TextFontStyle = tb.FontStyle;
                _editorManager.TextUnderlineEnabled = tb.TextDecorations == TextDecorations.Underline;
                // Shadow sync is harder without custom logic, but let's assume standard
            }
            else if (selectedObject is Canvas group && group.Children.Count >= 1 && group.Children[0] is Border badge)
            {
                // Numbering Badge sync
                _editorManager.NumberingBadgeSize = badge.Width;
                if (group.Children.Count >= 2 && group.Children[1] is TextBox note)
                {
                    _editorManager.NumberingTextSize = note.FontSize;
                }
            }

            // UI 갱신
            _toolOptionsControl?.LoadEditorValues();
        }

        private void DeselectObject()
        {
            if (selectedObject != null)
            {
                // [추가] 텍스트박스인 경우 편집 모드 종료
                var tb = InteractiveEditor.FindTextBox(selectedObject);
                if (tb != null)
                {
                    tb.IsReadOnly = true;
                    tb.Focusable = true; // 다시 클릭 가능하게 (하지만 편집은 더블클릭으로)
                }

                selectedObject = null;
                if (_editorManager != null) _editorManager.SelectedObject = null;
                if (objectSelectionBorder != null)
                {
                    canvas.Children.Remove(objectSelectionBorder);
                    objectSelectionBorder = null;
                }
                if (objectDeleteButton != null)
                {
                    canvas.Children.Remove(objectDeleteButton);
                    objectDeleteButton = null;
                }
                if (objectConfirmButton != null)
                {
                    canvas.Children.Remove(objectConfirmButton);
                    objectConfirmButton = null;
                }
                if (objectCopyButton != null)
                {
                    canvas.Children.Remove(objectCopyButton);
                    objectCopyButton = null;
                }
                RemoveObjectResizeHandles();
            }
            isDraggingObject = false;
            isResizingObject = false;
            Mouse.Capture(null);
            canvas.MouseMove -= Canvas_SelectMouseMove;
            canvas.MouseLeftButtonUp -= Canvas_SelectMouseUp;
            canvas.MouseMove -= ObjectResizeHandle_MouseMove;
            canvas.MouseLeftButtonUp -= ObjectResizeHandle_MouseUp;
        }

        private void EnableEraserMode()
        {
            currentTool = "지우개";
            canvas.Cursor = Cursors.Hand;
            SetupEditorEvents();
            DeselectObject();
        }
        private async Task PerformOcr()
        {
            try
            {
                // 선택 영역만 크롭하여 OCR 수행
                BitmapSource? imageToOcr = null;
                
                if (screenCapture != null && !currentSelectionRect.IsEmpty)
                {
                    var cropRect = SelectedArea.Width > 0 && SelectedArea.Height > 0
                        ? DisplayCoordinateHelper.PhysicalRectToBitmapRect(SelectedArea, screenCapture.PixelWidth, screenCapture.PixelHeight)
                        : DisplayCoordinateHelper.DipRectToBitmapRect(this, currentSelectionRect, screenCapture.PixelWidth, screenCapture.PixelHeight);

                    if (cropRect.Width > 0 && cropRect.Height > 0)
                    {
                        imageToOcr = new CroppedBitmap(screenCapture, cropRect);
                    }
                }
                
                if (imageToOcr == null)
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.Get("NoImageForOcr"), LocalizationManager.Get("Info"));
                    return;
                }
                
                // 로딩 표시
                this.Cursor = Cursors.Wait;
                
                // OCR 실행
                var ocrResult = await CatchCapture.Utilities.OcrUtility.ExtractTextFromImageAsync(imageToOcr);
                
                // 커서 복원
                this.Cursor = Cursors.Arrow;
                
                if (string.IsNullOrWhiteSpace(ocrResult.Text))
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.Get("NoExtractedText"), LocalizationManager.Get("Info"));
                    return;
                }
                
                // OCR 결과창 표시
                var resultWindow = new OcrResultWindow(ocrResult.Text, ocrResult.ShowWarning);
                resultWindow.Owner = this;
                resultWindow.ShowDialog();

                // 구글 번역 요청 시 즉시편집 오버레이 종료
                if (resultWindow.RequestGoogleTranslate)
                {
                    this.Close();
                }
            }
            catch (Exception ex)
            {
                this.Cursor = Cursors.Arrow;
                CatchCapture.CustomMessageBox.Show($"{LocalizationManager.Get("OcrError")}: {ex.Message}", LocalizationManager.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task PerformImageSearch()
        {
            try
            {
                // 경고(CS1998) 방지용 최소 대기
                await Task.Yield();

                // [수정] 즉시편집 모드에서 편집 요소가 있으면 자동으로 확정 처리하여 편의성 개선
                if (instantEditMode && drawnElements != null && drawnElements.Count > 0)
                {
                    SaveDrawingsToImage();
                }


                // 대상 이미지: 선택된 영역의 동결 이미지 우선 사용
                BitmapSource? imageToSearch = SelectedFrozenImage;
                if (imageToSearch == null && screenCapture != null && SelectedArea.Width > 0 && SelectedArea.Height > 0)
                {
                    var cropRect = DisplayCoordinateHelper.PhysicalRectToBitmapRect(SelectedArea, screenCapture.PixelWidth, screenCapture.PixelHeight);
                    if (cropRect.Width > 0 && cropRect.Height > 0)
                    {
                        imageToSearch = new CroppedBitmap(screenCapture, cropRect);
                    }
                }

                if (imageToSearch == null)
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.Get("NoImageToSave"), LocalizationManager.Get("Info"), MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                // 공용 유틸리티 사용하여 구글 이미지 검색 실행 (3.5초 + 더블 탭)
                CatchCapture.Utilities.GoogleSearchUtility.SearchImage(imageToSearch);
                
                // 안내 메시지 표시 (이미 창이 닫히기 전 잠깐 보여줌)
                try { 
                    new GuideWindow(ResLoc.GetString("SearchingOnGoogle"), TimeSpan.FromSeconds(3)).Show(); 
                } catch { }

                // 검색 트리거 후 오버레이 닫기
                try { DialogResult = true; Close(); } catch { }
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"{LocalizationManager.Get("Error")}: {ex.Message}", LocalizationManager.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async Task PerformImageLink()
        {
            try
            {
                // [수정] 즉시편집 모드에서 편집 요소가 있으면 자동으로 확정 처리
                if (instantEditMode && drawnElements != null && drawnElements.Count > 0)
                {
                    SaveDrawingsToImage();
                }

                BitmapSource? imageToUpload = SelectedFrozenImage;
                if (imageToUpload == null && screenCapture != null && SelectedArea.Width > 0 && SelectedArea.Height > 0)
                {
                    var cropRect = DisplayCoordinateHelper.PhysicalRectToBitmapRect(SelectedArea, screenCapture.PixelWidth, screenCapture.PixelHeight);
                    if (cropRect.Width > 0 && cropRect.Height > 0)
                    {
                        imageToUpload = new CroppedBitmap(screenCapture, cropRect);
                    }
                }

                if (imageToUpload == null)
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.Get("NoImageToSave"), LocalizationManager.Get("Info"));
                    return;
                }

                var settings = CatchCapture.Models.Settings.Load();
                bool isConnected = false;
                string providerName = "";

                if (settings.CloudProvider == "GoogleDrive")
                {
                    isConnected = GoogleDriveUploadProvider.Instance.IsConnected;
                    providerName = ResLoc.GetString("GoogleDrive");
                }
                else if (settings.CloudProvider == "ImgBB")
                {
                    isConnected = !string.IsNullOrEmpty(settings.ImgBBApiKey);
                    providerName = ResLoc.GetString("ImgBB");
                }
                else if (settings.CloudProvider == "Dropbox")
                {
                    isConnected = DropboxUploadProvider.Instance.IsConnected;
                    providerName = ResLoc.GetString("Dropbox");
                }

                if (!isConnected)
                {
                    var result = CatchCapture.CustomMessageBox.Show(
                        string.Format(ResLoc.GetString("CloudNotConnectedMsg"), providerName),
                        ResLoc.GetString("CloudConnectionRequired"),
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (result == MessageBoxResult.Yes)
                    {
                        // [수정] 오버레이(Topmost) 상태에서 설정창이 열리면 조작이 불가능한 문제가 있어 캡처를 종료하고 설정창을 엶
                        this.Close();
                        
                        var settingsWindow = new SettingsWindow();
                        settingsWindow.SelectPage("Cloud");
                        settingsWindow.Show();
                        return;
                    }
                    else return;
                }

                StickerWindow.Show(ResLoc.GetString("UploadStarting"));
                string tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"instant_upload_{Guid.NewGuid()}.png");

                using (var fileStream = new System.IO.FileStream(tempPath, System.IO.FileMode.Create))
                {
                    PngBitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(imageToUpload));
                    encoder.Save(fileStream);
                }

                string? url = null;
                if (settings.CloudProvider == "GoogleDrive") url = await GoogleDriveUploadProvider.Instance.UploadImageAsync(tempPath);
                else if (settings.CloudProvider == "ImgBB") url = await ImgBBUploadProvider.Instance.UploadImageAsync(tempPath, settings.ImgBBApiKey);
                else if (settings.CloudProvider == "Dropbox") url = await DropboxUploadProvider.Instance.UploadImageAsync(tempPath);

                if (!string.IsNullOrEmpty(url))
                {
                    System.Windows.Clipboard.SetText(url);
                    string displayUrl = url.Length > 40 ? url.Substring(0, 37) + "..." : url;
                    StickerWindow.Show(string.Format(ResLoc.GetString("LinkCopiedWithUrl"), displayUrl));
                    
                    // [수정] 링크 복사 후 자동으로 닫지 않음 (확정 시 클립보드가 이미지로 덮어씌워지는 것을 방지)
                    // 사용자가 직접 확정 버튼을 눌러야 함
                }
                else
                {
                    StickerWindow.Show(ResLoc.GetString("UploadFailed"));
                }

                if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath);
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"업로드 실패: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ConfirmAndClose()
        {
            // 그린 내용이 있거나, 엣지 효과(둥근 모서리, 테두리, 그림자)가 설정된 경우 이미지 합성 수행
            bool hasEdgeEffects = _editorManager != null && (_editorManager.EdgeCornerRadius > 0 || _editorManager.EdgeBorderThickness > 0 || _editorManager.HasEdgeShadow);
            if (drawnElements.Count > 0 || _cornerRadius > 0 || hasEdgeEffects)
            {
                SaveDrawingsToImage();
            }
            
            DialogResult = true;
            Close();
        }
        
        private void UndoLastAction()
        {
            if (drawnElements.Count == 0)
            {
                return; // 조용히 무시
            }
            
            // 마지막 요소 제거
            var lastElement = drawnElements[drawnElements.Count - 1];
            
            // [추가] 엣지라인 Undo 처리
            if (lastElement is FrameworkElement fe && fe.Tag is string tag && tag == "EdgeLineAction")
            {
                if (_editorManager != null)
                {
                    _editorManager.IsEdgeLineEnabled = false;
                    
                    // UI 상태 복원
                    selectionOverlay?.SetVisibility(Visibility.Visible);
                    selectionOverlay?.SetOverlayVisibility(Visibility.Visible);
                    CreateResizeHandles();
                    if (_edgePreviewImage != null) _edgePreviewImage.Visibility = Visibility.Collapsed;
                    
                    if (_drawingCanvas != null)
                    {
                        selectionOverlay?.SetCornerRadius(0);
                        _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect, 0, 0);
                    }
                }
            }

            drawnElements.RemoveAt(drawnElements.Count - 1);
            (_drawingCanvas ?? canvas).Children.Remove(lastElement);
            
            // Redo 스택에 저장
            redoStack.Push(lastElement);

            // [수정] InteractiveEditor를 통해 관련 부속 요소들도 함께 제거
            InteractiveEditor.RemoveInteractiveElement(_drawingCanvas ?? canvas, lastElement);

            // [추가] 번호 도구의 경우 다음 번호를 다시 계산
            _editorManager?.RecalculateNextNumber();
        }

        private void RedoLastAction()
        {
            if (redoStack.Count == 0) return;

            var element = redoStack.Pop();
            
            // 다시 추가
            (_drawingCanvas ?? canvas).Children.Add(element);
            drawnElements.Add(element);

            // 번호 도구의 경우 다음 번호 재계산
            _editorManager?.RecalculateNextNumber();
        }
        
        private void ResetAllDrawings()
        {
            if (drawnElements.Count == 0 && !(_editorManager != null && _editorManager.IsEdgeLineEnabled))
            {
                return; // 조용히 무시
            }
            
            var result = CatchCapture.CustomMessageBox.Show(
                LocalizationManager.Get("ConfirmReset"), 
                LocalizationManager.Get("Confirm"), 
                MessageBoxButton.YesNo, 
                MessageBoxImage.Question
            );
            
            if (result == MessageBoxResult.Yes)
            {
                // 모든 그린 요소 제거
                foreach (var element in drawnElements.ToList())
                {
                    (_drawingCanvas ?? canvas).Children.Remove(element);
                    
                    // InteractiveEditor를 통해 관련 부속 요소 제거
                    InteractiveEditor.RemoveInteractiveElement(_drawingCanvas ?? canvas, element);
                }
                
                drawnElements.Clear();
                _editorManager.ResetNumbering(); // 넘버링 번호도 초기화
                
                // [추가] 엣지라인 초기화 및 UI 복원
                if (_editorManager != null && _editorManager.IsEdgeLineEnabled)
                {
                    _editorManager.IsEdgeLineEnabled = false;
                    
                    // UI 상태 복원 (ToggleToolPalette의 else 블록 로직)
                    selectionOverlay?.SetVisibility(Visibility.Visible);
                    selectionOverlay?.SetOverlayVisibility(Visibility.Visible);
                    CreateResizeHandles();
                    if (_edgePreviewImage != null) _edgePreviewImage.Visibility = Visibility.Collapsed;
                    
                    // 클리핑 복원 (0으로)
                    if (_drawingCanvas != null)
                    {
                        selectionOverlay?.SetCornerRadius(0);
                        _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect, 0, 0);
                    }
                }
                else if (_editorManager != null)
                {
                    // 혹시 모르니 체크
                    _editorManager.IsEdgeLineEnabled = false;
                }
            }
        }
        
        private void CopyToClipboard()
        {
            try
            {
                // 그린 내용 또는 엣지 효과가 있는 경우 이미지 합성
                bool hasEdgeEffects = _editorManager != null && (_editorManager.EdgeCornerRadius > 0 || _editorManager.EdgeBorderThickness > 0 || _editorManager.HasEdgeShadow);
                if (drawnElements.Count > 0 || _cornerRadius > 0 || hasEdgeEffects)
                {
                    SaveDrawingsToImage();
                }
                
                if (SelectedFrozenImage == null)
                {
                    // 아직 이미지가 생성되지 않은 경우 (오버레이 모드 비동기 캡처 중 등)
                    // 현재 그린 요소가 없더라도 강제로 이미지 생성을 시도
                    SaveDrawingsToImage();
                }

                if (SelectedFrozenImage != null)
                {
                    // [Fix] 복사 성공 시에만 스티커 표시
                    if (ScreenCaptureUtility.CopyImageToClipboard(SelectedFrozenImage))
                    {
                        // "복사되었습니다" 스티커(토스트) 표시
                        ShowCopyCompleteSticker();
                    }
                }
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"{LocalizationManager.Get("CopyError")}: {ex.Message}", LocalizationManager.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // 복사 완료 스티커 표시 메서드
        // 복사 완료 스티커 표시 메서드
        private void ShowCopyCompleteSticker()
        {
            CatchCapture.Utilities.StickerWindow.Show(ResLoc.GetString("CopiedToClipboard"));
        }

        private void SaveToFile()
        {
            try
            {
                // 그린 내용 또는 엣지 효과가 있는 경우 이미지 합성
                bool hasEdgeEffects = _editorManager != null && (_editorManager.EdgeCornerRadius > 0 || _editorManager.EdgeBorderThickness > 0 || _editorManager.HasEdgeShadow);
                if (drawnElements.Count > 0 || _cornerRadius > 0 || hasEdgeEffects)
                {
                    SaveDrawingsToImage();
                }
                
                if (SelectedFrozenImage == null)
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.Get("NoImageToSave"), LocalizationManager.Get("Info"));
                    return;
                }
                
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "PNG 이미지|*.png|JPEG 이미지|*.jpg|BMP 이미지|*.bmp",
                    DefaultExt = ".png",
                    FileName = $"캡처_{DateTime.Now:yyyyMMdd_HHmmss}"
                };
                
                if (saveDialog.ShowDialog() == true)
                {
                    BitmapEncoder encoder;
                    string extension = System.IO.Path.GetExtension(saveDialog.FileName).ToLower();
                    
                    switch (extension)
                    {
                        case ".jpg":
                        case ".jpeg":
                            encoder = new JpegBitmapEncoder();
                            break;
                        case ".bmp":
                            encoder = new BmpBitmapEncoder();
                            break;
                        default:
                            encoder = new PngBitmapEncoder();
                            break;
                    }
                    
                    encoder.Frames.Add(BitmapFrame.Create(SelectedFrozenImage));
                    
                    using (var stream = new System.IO.FileStream(saveDialog.FileName, System.IO.FileMode.Create))
                    {
                        encoder.Save(stream);
                    }
                    
                    CatchCapture.CustomMessageBox.Show($"{LocalizationManager.Get("ImageSaved")}:\n{saveDialog.FileName}", LocalizationManager.Get("Info"), MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"{LocalizationManager.Get("SaveError")}: {ex.Message}", LocalizationManager.Get("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private Ellipse? objectRotationHandle;
        private bool isRotatingObject = false;
        private double initialRotationAngle = 0;

        private void CreateObjectResizeHandles()
        {
            RemoveObjectResizeHandles();
            if (selectedObject == null) return;
            if (selectedObject is Polyline) return; // Polyline은 리사이즈 복잡해서 일단 보류

            // [추가] 텍스트나 넘버링 요소는 자체 내부 핸들을 사용하므로 글로벌 리사이즈 핸들 및 회전 핸들 생성 안함
            if (InteractiveEditor.FindTextBox(selectedObject) != null) return;

            string[] directions = { "NW", "N", "NE", "W", "E", "SW", "S", "SE" };
            Cursor[] cursors = { Cursors.SizeNWSE, Cursors.SizeNS, Cursors.SizeNESW, Cursors.SizeWE, Cursors.SizeWE, Cursors.SizeNESW, Cursors.SizeNS, Cursors.SizeNWSE };

            for (int i = 0; i < directions.Length; i++)
            {
                var handle = new Rectangle
                {
                    Name = "ResizeHandle_" + directions[i],
                    Width = 8,
                    Height = 8,
                    Fill = Brushes.White,
                    Stroke = Brushes.DeepSkyBlue,
                    StrokeThickness = 1,
                    Cursor = cursors[i]
                };

                string dir = directions[i];
                handle.MouseLeftButtonDown += (s, e) => ObjectResizeHandle_MouseDown(s, e, dir);
                
                canvas.Children.Add(handle);
                Panel.SetZIndex(handle, 2010);
                objectResizeHandles.Add(handle);
            }
            // [추가] 회전 핸들 생성
            objectRotationHandle = new Ellipse
            {
                Name = "RotationHandle",
                Width = 10, Height = 10, 
                Fill = Brushes.White, 
                Stroke = Brushes.Red, 
                StrokeThickness = 2, 
                Cursor = Cursors.Hand,
                ToolTip = LocalizationManager.Get("Rotate") ?? "회전"
            };
            objectRotationHandle.MouseLeftButtonDown += ObjectRotationHandle_MouseDown;
            canvas.Children.Add(objectRotationHandle);
            Panel.SetZIndex(objectRotationHandle, 2010);

            double angle = 0;
            if (selectedObject.RenderTransform is RotateTransform rt) angle = rt.Angle;
            UpdateObjectResizeHandles(InteractiveEditor.GetElementBounds(selectedObject), angle);
        }

        private void RemoveObjectResizeHandles()
        {
            foreach (var h in objectResizeHandles) canvas.Children.Remove(h);
            objectResizeHandles.Clear();
            if (objectRotationHandle != null)
            {
                canvas.Children.Remove(objectRotationHandle);
                objectRotationHandle = null;
            }
        }

        private void UpdateObjectResizeHandles(Rect bounds, double rotation = 0)
        {
            Point center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

            foreach (var handle in objectResizeHandles)
            {
                string dir = handle.Name.Replace("ResizeHandle_", "");
                double cx = 0, cy = 0;

                switch (dir)
                {
                    case "NW": cx = bounds.Left; cy = bounds.Top; break;
                    case "N": cx = bounds.Left + bounds.Width / 2; cy = bounds.Top; break;
                    case "NE": cx = bounds.Right; cy = bounds.Top; break;
                    case "W": cx = bounds.Left; cy = bounds.Top + bounds.Height / 2; break;
                    case "E": cx = bounds.Right; cy = bounds.Top + bounds.Height / 2; break;
                    case "SW": cx = bounds.Left; cy = bounds.Bottom; break;
                    case "S": cx = bounds.Left + bounds.Width / 2; cy = bounds.Bottom; break;
                    case "SE": cx = bounds.Right; cy = bounds.Bottom; break;
                }

                Point handleCenter = new Point(cx, cy);
                if (rotation != 0)
                {
                    handleCenter = RotatePoint(handleCenter, center, rotation);
                }

                Canvas.SetLeft(handle, handleCenter.X - 4);
                Canvas.SetTop(handle, handleCenter.Y - 4);
            }

            // [추가] 회전 핸들 위치 업데이트 (상단 중앙 위쪽 25px)
            if (objectRotationHandle != null)
            {
                Point rotationHandlePos = new Point(bounds.Left + bounds.Width / 2, bounds.Top - 25);
                if (rotation != 0)
                {
                    rotationHandlePos = RotatePoint(rotationHandlePos, center, rotation);
                }
                Canvas.SetLeft(objectRotationHandle, rotationHandlePos.X - 5);
                Canvas.SetTop(objectRotationHandle, rotationHandlePos.Y - 5);
            }
        }

        private void ObjectResizeHandle_MouseDown(object sender, MouseButtonEventArgs e, string direction)
        {
            if (sender is UIElement handle)
            {
                objectResizeDirection = direction;
                objectDragLastPoint = e.GetPosition(canvas);
                
                canvas.CaptureMouse();
                canvas.MouseMove -= ObjectResizeHandle_MouseMove;
                canvas.MouseMove += ObjectResizeHandle_MouseMove;
                canvas.MouseLeftButtonUp -= ObjectResizeHandle_MouseUp;
                canvas.MouseLeftButtonUp += ObjectResizeHandle_MouseUp;
                
                isResizingObject = true;
                e.Handled = true;
            }
        }

        private void ObjectResizeHandle_MouseMove(object sender, MouseEventArgs e)
        {
            if (isResizingObject && selectedObject != null)
            {
                Point currentPoint = e.GetPosition(canvas);
                double dx = currentPoint.X - objectDragLastPoint.X;
                double dy = currentPoint.Y - objectDragLastPoint.Y;

                InteractiveEditor.ResizeElement(selectedObject, dx, dy, objectResizeDirection);
                objectDragLastPoint = currentPoint;
                UpdateObjectSelectionUI();
                UpdateObjectResizeHandles(InteractiveEditor.GetElementBounds(selectedObject));
            }
        }

        private void ObjectResizeHandle_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (isResizingObject)
            {
                isResizingObject = false;
                canvas.ReleaseMouseCapture();
                canvas.MouseMove -= ObjectResizeHandle_MouseMove;
                canvas.MouseLeftButtonUp -= ObjectResizeHandle_MouseUp;
                e.Handled = true;
            }
        }

        // [추가] 회전 로직 구현
        private void ObjectRotationHandle_MouseDown(object sender, MouseButtonEventArgs e)
        {
             if (selectedObject == null) return;
             
             // SaveForUndo(); // 필요 시 Undo 구현
             isRotatingObject = true;
             
             // 현재 각도 확인
             double currentAngle = 0;
             if (selectedObject.RenderTransform is RotateTransform rt) currentAngle = rt.Angle;
             
             initialRotationAngle = currentAngle;
             
             canvas.CaptureMouse();
             canvas.MouseMove -= ObjectRotation_MouseMove;
             canvas.MouseMove += ObjectRotation_MouseMove;
             canvas.MouseLeftButtonUp -= ObjectRotation_MouseUp;
             canvas.MouseLeftButtonUp += ObjectRotation_MouseUp;
             
             e.Handled = true;
        }

        private void ObjectRotation_MouseMove(object sender, MouseEventArgs e)
        {
            if (isRotatingObject && selectedObject != null)
            {
                Rect bounds = InteractiveEditor.GetElementBounds(selectedObject);
                Point center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                Point currentPos = e.GetPosition(canvas);
                
                // 각도 계산
                double angle = Math.Atan2(currentPos.Y - center.Y, currentPos.X - center.X) * 180 / Math.PI;
                angle += 90; // 핸들이 위쪽(-90도)에 있으므로 보정 

                // Shift 키 누르면 15도 단위 스냅
                if (Keyboard.Modifiers == ModifierKeys.Shift)
                {
                    angle = Math.Round(angle / 15) * 15;
                }

                selectedObject.RenderTransformOrigin = new Point(0.5, 0.5);
                selectedObject.RenderTransform = new RotateTransform(angle);
                
                // Real-time UI update
                UpdateObjectSelectionUI();
            }
        }
        
        private void ObjectRotation_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (isRotatingObject)
            {
                isRotatingObject = false;
                canvas.ReleaseMouseCapture();
                canvas.MouseMove -= ObjectRotation_MouseMove;
                canvas.MouseLeftButtonUp -= ObjectRotation_MouseUp;
                e.Handled = true;
            }
        }
        
        private Point RotatePoint(Point point, Point center, double angle)
        {
            double rad = angle * Math.PI / 180;
            double cos = Math.Cos(rad);
            double sin = Math.Sin(rad);
            double dx = point.X - center.X;
            double dy = point.Y - center.Y;
            return new Point(center.X + dx * cos - dy * sin, center.Y + dx * sin + dy * cos);
        }

        private void SyncEditorProperties()
        {
            if (_editorManager == null) return;
            _editorManager.CurrentTool = currentTool;
        }

        private void UpdateObjectSelectionUI()
        {
            if (selectedObject == null) return;

            // [추가] 텍스트나 넘버링 요소는 자체 내부 UI를 사용하므로 글로벌 선택 테두리 및 버튼 감춤
            if (InteractiveEditor.FindTextBox(selectedObject) != null)
            {
                if (objectSelectionBorder != null) objectSelectionBorder.Visibility = Visibility.Collapsed;
                if (objectConfirmButton != null) objectConfirmButton.Visibility = Visibility.Collapsed;
                if (objectCopyButton != null) objectCopyButton.Visibility = Visibility.Collapsed;
                if (objectDeleteButton != null) objectDeleteButton.Visibility = Visibility.Collapsed;
                return;
            }

            // [추가] 도형 등 일반 요소인 경우 다시 보이게 함
            if (objectSelectionBorder != null) objectSelectionBorder.Visibility = Visibility.Visible;
            if (objectConfirmButton != null) objectConfirmButton.Visibility = Visibility.Visible;
            if (objectCopyButton != null)
            {
                // [수정] 펜/형광펜(Polyline)은 복사 버튼을 숨김
                objectCopyButton.Visibility = (selectedObject is Polyline) ? Visibility.Collapsed : Visibility.Visible;
            }
            if (objectDeleteButton != null) objectDeleteButton.Visibility = Visibility.Visible;

            Rect bounds = InteractiveEditor.GetElementBounds(selectedObject);
            double rotation = 0;
            if (selectedObject.RenderTransform is RotateTransform rt) rotation = rt.Angle;
            
            if (objectSelectionBorder == null)
            {
                objectSelectionBorder = new Rectangle
                {
                    Stroke = Brushes.DeepSkyBlue,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 4, 2 },
                    IsHitTestVisible = false
                };
                canvas.Children.Add(objectSelectionBorder);
            }

            objectSelectionBorder.Width = bounds.Width + 6;
            objectSelectionBorder.Height = bounds.Height + 6;
            Canvas.SetLeft(objectSelectionBorder, bounds.Left - 3);
            Canvas.SetTop(objectSelectionBorder, bounds.Top - 3);

            // Apply rotation to selection border
            objectSelectionBorder.RenderTransformOrigin = new Point(0.5, 0.5);
            objectSelectionBorder.RenderTransform = new RotateTransform(rotation);

            Point center = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);

            // 확정 버튼 (V)
            if (objectConfirmButton == null)
            {
                objectConfirmButton = new Button
                {
                    Content = "✓",
                    Width = 20,
                    Height = 20,
                    Background = Brushes.Green,
                    Foreground = Brushes.White,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = LocalizationManager.Get("Confirm") ?? "확정"
                };
                objectConfirmButton.Click += (s, e) => {
                    DeselectObject();
                };
                canvas.Children.Add(objectConfirmButton);
            }
            
            Point confirmPos = new Point(bounds.Right - 40, bounds.Top - 15);
            if (rotation != 0) confirmPos = RotatePoint(confirmPos, center, rotation);
            Canvas.SetLeft(objectConfirmButton, confirmPos.X);
            Canvas.SetTop(objectConfirmButton, confirmPos.Y);

            // [추가] 복사 버튼
            if (objectCopyButton == null)
            {
                objectCopyButton = new Button
                {
                    Content = "❐", Width = 20, Height = 20,
                    Background = Brushes.DodgerBlue, Foreground = Brushes.White,
                    FontSize = 10, FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0), Cursor = Cursors.Hand,
                    ToolTip = ResLoc.GetString("Copy") ?? "복사"
                };
                objectCopyButton.Click += (s, e) => {
                    if (selectedObject != null)
                    {
                        _editorManager?.DuplicateElement(selectedObject);
                    }
                };
                canvas.Children.Add(objectCopyButton);
            }
            Point copyPos = new Point(bounds.Right - 18, bounds.Top - 15);
            if (rotation != 0) copyPos = RotatePoint(copyPos, center, rotation);
            Canvas.SetLeft(objectCopyButton, copyPos.X);
            Canvas.SetTop(objectCopyButton, copyPos.Y);

            // 삭제 버튼
            if (objectDeleteButton == null)
            {
                objectDeleteButton = new Button
                {
                    Content = "✕",
                    Width = 20,
                    Height = 20,
                    Background = Brushes.Red,
                    Foreground = Brushes.White,
                    FontSize = 10,
                    FontWeight = FontWeights.Bold,
                    BorderThickness = new Thickness(0),
                    Cursor = Cursors.Hand,
                    ToolTip = LocalizationManager.Get("Delete") ?? "삭제"
                };
                objectDeleteButton.Click += (s, e) => {
                    UIElement? toRemove = selectedObject;
                    DeselectObject();
                    if (toRemove != null)
                    {
                        (_drawingCanvas ?? canvas).Children.Remove(toRemove);
                        drawnElements.Remove(toRemove);
                        
                        // [추가] 부속 요소들(텍스트 버튼 등)도 함께 제거
                        InteractiveEditor.RemoveInteractiveElement(_drawingCanvas ?? canvas, toRemove);

                        // [추가] 번호 도구의 경우 다음 번호 재계산
                        _editorManager?.RecalculateNextNumber();
                    }
                };
                canvas.Children.Add(objectDeleteButton);
            }
            
            Point deletePos = new Point(bounds.Right + 5, bounds.Top - 15);
            if (rotation != 0) deletePos = RotatePoint(deletePos, center, rotation);
            Canvas.SetLeft(objectDeleteButton, deletePos.X);
            Canvas.SetTop(objectDeleteButton, deletePos.Y);
            
            UpdateObjectResizeHandles(bounds, rotation);
        }

        private void EnableShapeMode()
        {
            currentTool = "도형";
            canvas.Cursor = Cursors.Cross;
            SetupEditorEvents();
        }

        private void EnableMosaicMode()
        {
            currentTool = "모자이크";
            canvas.Cursor = Cursors.Cross;
            SetupEditorEvents();
        }

        private void EnableNumberingMode()
        {
            currentTool = "넘버링";
            canvas.Cursor = Cursors.Hand;
            SetupEditorEvents();
        }


        // [추가] 부모 컨트롤 찾기 헬퍼
        private T? FindParent<T>(DependencyObject child) where T : DependencyObject
        {
            if (child == null) return null;
            if (child is T parent) return parent; // 자기 자신이 찾는 타입이면 반환

            DependencyObject parentObject = VisualTreeHelper.GetParent(child);
            if (parentObject == null) return null;
            
            return FindParent<T>(parentObject);
        }


        private void Canvas_DrawMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.Handled) return;
            if (currentTool == "지우개")
            {
                // 지우개 모드에서는 선택보다 지우기가 우선일 수 있으나, 
                // 원하면 여기도 TrySelectObject를 넣을 수 있음.
            }
            else
            {
                // 다른 모든 그리기 도구에서는 기존 요소 클릭 시 선택/편집을 우선함
                if (TrySelectObject(sender, e)) return;
            }

            Point clickPoint = e.GetPosition(canvas);
            if (!IsPointInSelection(clickPoint)) return;

            SyncEditorProperties();
            _editorManager.StartDrawing(clickPoint, e.OriginalSource, e.ChangedButton == MouseButton.Right);
            numberingNext = _editorManager.NextNumber; // 넘버링 번호 동기화
        }
        
        private void Canvas_DrawMouseMove(object sender, MouseEventArgs e)
        {
            Point currentPoint = e.GetPosition(canvas);
            


            _editorManager.UpdateDrawing(currentPoint);

            // [추가] 엣지라인 모드일 경우 실시간 프리뷰 갱신 (드래그 중이거나 속성이 바뀌었을 때)
            if (currentTool == "엣지라인" && e.LeftButton == MouseButtonState.Pressed)
            {
                UpdateEdgeLinePreview();
            }
        }
        
        private void Canvas_DrawMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.Handled) return;
            _editorManager.FinishDrawing();

            // [추가] 엣지라인 모드일 경우 그리기 종료 시 프리뷰 확정 업데이트
            if (currentTool == "엣지라인")
            {
                UpdateEdgeLinePreview();
            }
        }

        private void SaveDrawingsToImage()
        {
            try
            {
            // 선택 영역의 위치와 크기
            double selectionLeft = currentSelectionRect.Left;
            double selectionTop = currentSelectionRect.Top;
            double selectionWidth = currentSelectionRect.Width;
            double selectionHeight = currentSelectionRect.Height;
            
            // DPI 스케일 계산
            var dpi = VisualTreeHelper.GetDpi(this);
            int pixelWidth = Math.Max(1, (int)Math.Round(selectionWidth * dpi.DpiScaleX));
            int pixelHeight = Math.Max(1, (int)Math.Round(selectionHeight * dpi.DpiScaleY));
            
            // 선택 영역만 렌더링 (DPI를 일치시켜 DIP 좌표계와 픽셀 크기를 정확히 매핑)
            var renderBitmap = new RenderTargetBitmap(
                pixelWidth,
                pixelHeight,
                dpi.DpiScaleX * 96,
                dpi.DpiScaleY * 96,
                PixelFormats.Pbgra32);
            
            // 선택 영역으로 이동한 DrawingVisual 생성
            var drawingVisual = new DrawingVisual();
            using (var drawingContext = drawingVisual.RenderOpen())
            {
                // 배경 이미지 그리기 (선택 영역만 - 물리 픽셀 비율로 크롭)
                if (screenCapture != null)
                {
                    double scaleX = vWidth > 0 ? (double)screenCapture.PixelWidth / vWidth : dpi.DpiScaleX;
                    double scaleY = vHeight > 0 ? (double)screenCapture.PixelHeight / vHeight : dpi.DpiScaleY;

                    int cropX = (int)Math.Round(selectionLeft * scaleX);
                    int cropY = (int)Math.Round(selectionTop * scaleY);
                    int cropW = (int)Math.Round(selectionWidth * scaleX);
                    int cropH = (int)Math.Round(selectionHeight * scaleY);
                    
                    // 좌표 보정 (음수 방지)
                    if (cropX < 0) { cropW += cropX; cropX = 0; }
                    if (cropY < 0) { cropH += cropY; cropY = 0; }
                    
                    // 크기 보정 (이미지 범위 초과 방지)
                    if (cropX >= screenCapture.PixelWidth) cropX = screenCapture.PixelWidth - 1;
                    if (cropY >= screenCapture.PixelHeight) cropY = screenCapture.PixelHeight - 1;
                    
                    if (cropX + cropW > screenCapture.PixelWidth) cropW = screenCapture.PixelWidth - cropX;
                    if (cropY + cropH > screenCapture.PixelHeight) cropH = screenCapture.PixelHeight - cropY;

                    if (cropW > 0 && cropH > 0)
                    {
                        var destRect = new Rect(0, 0, selectionWidth, selectionHeight);
                        try
                        {
                            drawingContext.DrawImage(new CroppedBitmap(screenCapture, 
                                new Int32Rect(cropX, cropY, cropW, cropH)), destRect);
                        }
                        catch (Exception ex)
                        {
                             System.Diagnostics.Debug.WriteLine($"CroppedBitmap Error: {ex.Message}");
                        }
                    }
                }
                
                // 그린 요소들 그리기 (선택 영역 기준으로 오프셋 조정)
                foreach (var element in drawnElements)
                {
                    if (element is Polyline polyline)
                    {
                        var adjustedPoints = new PointCollection();
                        foreach (var point in polyline.Points)
                        {
                            adjustedPoints.Add(new Point(point.X - selectionLeft, point.Y - selectionTop));
                        }

                        var pen = new Pen(polyline.Stroke, polyline.StrokeThickness)
                        {
                            StartLineCap = PenLineCap.Round,
                            EndLineCap = PenLineCap.Round,
                            LineJoin = PenLineJoin.Round
                        };

                        if (polyline.Opacity < 1.0)
                        {
                            drawingContext.PushOpacity(polyline.Opacity);
                        }

                        for (int i = 0; i < adjustedPoints.Count - 1; i++)
                        {
                            drawingContext.DrawLine(pen, adjustedPoints[i], adjustedPoints[i + 1]);
                        }

                        if (polyline.Opacity < 1.0)
                        {
                            drawingContext.Pop();
                        }
                    }
                    else if (element is TextBox textBox)
                    {
                        if (string.IsNullOrWhiteSpace(textBox.Text))
                            continue;
                        
                        double tLeft = Canvas.GetLeft(textBox);
                        double tTop = Canvas.GetTop(textBox);
                        if (double.IsNaN(tLeft)) tLeft = 0;
                        if (double.IsNaN(tTop)) tTop = 0;
                        double textLeft = tLeft - selectionLeft;
                        double textTop = tTop - selectionTop;

                        double tWidth = textBox.Width;
                        double tHeight = textBox.Height;
                        if (double.IsNaN(tWidth)) tWidth = textBox.ActualWidth;
                        if (double.IsNaN(tHeight)) tHeight = textBox.ActualHeight;

                        drawingContext.PushTransform(new TranslateTransform(textLeft, textTop));

                        // [추가] 회전 등 변환 효과 반영
                        bool hasTransform = textBox.RenderTransform != null && textBox.RenderTransform != Transform.Identity;
                        if (hasTransform)
                        {
                            var origin = textBox.RenderTransformOrigin;
                            if (textBox.RenderTransform is RotateTransform rt)
                            {
                                drawingContext.PushTransform(new RotateTransform(rt.Angle, origin.X * tWidth, origin.Y * tHeight));
                            }
                            else
                            {
                                drawingContext.PushTransform(textBox.RenderTransform);
                            }
                        }

                        // 배경 및 테두리
                        if (textBox.Background != null && textBox.Background != Brushes.Transparent)
                        {
                            drawingContext.DrawRectangle(textBox.Background, 
                                (textBox.BorderThickness.Left > 0) ? new Pen(textBox.BorderBrush, textBox.BorderThickness.Left) : null,
                                new Rect(0, 0, tWidth, tHeight));
                        }

                        var formattedText = new FormattedText(
                            textBox.Text,
                            System.Globalization.CultureInfo.CurrentCulture,
                            FlowDirection.LeftToRight,
                            new Typeface(textBox.FontFamily, textBox.FontStyle, textBox.FontWeight, textBox.FontStretch),
                            textBox.FontSize,
                            textBox.Foreground,
                            VisualTreeHelper.GetDpi(this).PixelsPerDip);

                        // [Fix] 줄 간격(행간) 적용
                        double lineHeight = TextBlock.GetLineHeight(textBox);
                        if (!double.IsNaN(lineHeight))
                        {
                             formattedText.LineHeight = lineHeight;
                        }
                        
                        drawingContext.DrawText(formattedText, new Point(textBox.Padding.Left, textBox.Padding.Top));

                        if (hasTransform) drawingContext.Pop();
                        drawingContext.Pop();
                    }     
                    else if (element is Shape shape)
                    {
                        if (shape is Line line)
                        {
                            drawingContext.DrawLine(new Pen(line.Stroke, line.StrokeThickness), 
                                new Point(line.X1 - selectionLeft, line.Y1 - selectionTop), 
                                new Point(line.X2 - selectionLeft, line.Y2 - selectionTop));
                        }
                        else
                        {
                            double sLeft = Canvas.GetLeft(shape);
                            double sTop = Canvas.GetTop(shape);
                            if (double.IsNaN(sLeft)) sLeft = 0;
                            if (double.IsNaN(sTop)) sTop = 0;
                            double left = sLeft - selectionLeft;
                            double top = sTop - selectionTop;
                            
                            double sWidth = shape.Width;
                            double sHeight = shape.Height;
                            if (double.IsNaN(sWidth)) sWidth = shape.ActualWidth;
                            if (double.IsNaN(sHeight)) sHeight = shape.ActualHeight;

                            drawingContext.PushTransform(new TranslateTransform(left, top));

                            // [추가] 회전 등 변환 효과 반영
                            bool hasTransform = shape.RenderTransform != null && shape.RenderTransform != Transform.Identity;
                            if (hasTransform)
                            {
                                var origin = shape.RenderTransformOrigin;
                                if (shape.RenderTransform is RotateTransform rt)
                                {
                                    drawingContext.PushTransform(new RotateTransform(rt.Angle, origin.X * sWidth, origin.Y * sHeight));
                                }
                                else
                                {
                                    drawingContext.PushTransform(shape.RenderTransform);
                                }
                            }

                            if (shape is Rectangle rect)
                            {
                                drawingContext.DrawRectangle(rect.Fill, new Pen(rect.Stroke, rect.StrokeThickness), new Rect(0, 0, sWidth, sHeight));
                            }
                            else if (shape is Ellipse ellipse)
                            {
                                drawingContext.DrawEllipse(ellipse.Fill, new Pen(ellipse.Stroke, ellipse.StrokeThickness), new Point(sWidth / 2, sHeight / 2), sWidth / 2, sHeight / 2);
                            }

                            if (hasTransform) drawingContext.Pop();
                            drawingContext.Pop();
                        } 
                    }
                    else if (element is Image image)
                    {
                        double iLeft = Canvas.GetLeft(image);
                        double iTop = Canvas.GetTop(image);
                        if (double.IsNaN(iLeft)) iLeft = 0;
                        if (double.IsNaN(iTop)) iTop = 0;
                        double left = iLeft - selectionLeft;
                        double top = iTop - selectionTop;
                        
                        double iWidth = image.Width;
                        double iHeight = image.Height;
                        if (double.IsNaN(iWidth)) iWidth = image.ActualWidth;
                        if (double.IsNaN(iHeight)) iHeight = image.ActualHeight;

                        drawingContext.DrawImage(image.Source, new Rect(left, top, iWidth, iHeight));
                    }                    
                    else if (element is Canvas groupCanvas)
                    {
                        double gLeft = Canvas.GetLeft(groupCanvas);
                        double gTop = Canvas.GetTop(groupCanvas);
                        if (double.IsNaN(gLeft)) gLeft = 0;
                        if (double.IsNaN(gTop)) gTop = 0;
                        double groupOffsetLeft = gLeft - selectionLeft;
                        double groupOffsetTop = gTop - selectionTop;

                        drawingContext.PushTransform(new TranslateTransform(groupOffsetLeft, groupOffsetTop));

                        // [추가] 회전 등 변환 효과 반영
                        double groupW = double.IsNaN(groupCanvas.Width) ? groupCanvas.ActualWidth : groupCanvas.Width;
                        double groupH = double.IsNaN(groupCanvas.Height) ? groupCanvas.ActualHeight : groupCanvas.Height;
                        bool hasTransform = groupCanvas.RenderTransform != null && groupCanvas.RenderTransform != Transform.Identity;
                        if (hasTransform)
                        {
                            var origin = groupCanvas.RenderTransformOrigin;
                            if (groupCanvas.RenderTransform is RotateTransform rt)
                            {
                                drawingContext.PushTransform(new RotateTransform(rt.Angle, origin.X * groupW, origin.Y * groupH));
                            }
                            else
                            {
                                drawingContext.PushTransform(groupCanvas.RenderTransform);
                            }
                        }
                        
                        foreach (UIElement child in groupCanvas.Children)
                        {
                            if (child.Visibility != Visibility.Visible) continue;

                            if (child is Border border)
                            {
                                // 배지 렌더링
                                double bLeft = Canvas.GetLeft(border);
                                double bTop = Canvas.GetTop(border);
                                if (double.IsNaN(bLeft)) bLeft = 0;
                                if (double.IsNaN(bTop)) bTop = 0;

                                double bWidth = border.Width;
                                double bHeight = border.Height;
                                if (double.IsNaN(bWidth)) bWidth = border.ActualWidth;
                                if (double.IsNaN(bHeight)) bHeight = border.ActualHeight;

                                if (bWidth > 0 && bHeight > 0)
                                {
                                    var ellipse = new EllipseGeometry(
                                        new Point(bLeft + bWidth / 2, bTop + bHeight / 2),
                                        bWidth / 2,
                                        bHeight / 2);
                                    
                                    drawingContext.DrawGeometry(border.Background, 
                                        new Pen(border.BorderBrush, border.BorderThickness.Left), ellipse);
                                    
                                    if (border.Child is TextBlock tb)
                                    {
                                        var formattedText = new FormattedText(
                                            tb.Text,
                                            System.Globalization.CultureInfo.CurrentCulture,
                                            FlowDirection.LeftToRight,
                                            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
                                            tb.FontSize,
                                            tb.Foreground,
                                            VisualTreeHelper.GetDpi(this).PixelsPerDip);
                                        
                                        drawingContext.DrawText(formattedText, 
                                            new Point(bLeft + (bWidth - formattedText.Width) / 2, 
                                                    bTop + (bHeight - formattedText.Height) / 2));
                                    }
                                }
                            }
                            else if (child is Grid grid)
                            {
                                // [Fix] Handle Numbering Note or Text Box (Wrapped in Grid)
                                double gridL = Canvas.GetLeft(grid);
                                double gridT = Canvas.GetTop(grid);
                                if (double.IsNaN(gridL)) gridL = 0;
                                if (double.IsNaN(gridT)) gridT = 0;

                                drawingContext.PushTransform(new TranslateTransform(gridL, gridT));
                                
                                if (grid.Background != null)
                                {
                                    double gw = double.IsNaN(grid.Width) ? grid.ActualWidth : grid.Width;
                                    double gh = double.IsNaN(grid.Height) ? grid.ActualHeight : grid.Height;
                                    if (gw > 0 && gh > 0)
                                        drawingContext.DrawRectangle(grid.Background, null, new Rect(0, 0, gw, gh));
                                }

                                foreach (UIElement grandChild in grid.Children)
                                {
                                    if (grandChild.Visibility != Visibility.Visible) continue;

                                    if (grandChild is TextBox gtb)
                                    {
                                        if (string.IsNullOrWhiteSpace(gtb.Text)) continue;

                                        var formattedText = new FormattedText(
                                            gtb.Text,
                                            System.Globalization.CultureInfo.CurrentCulture,
                                            FlowDirection.LeftToRight,
                                            new Typeface(gtb.FontFamily, gtb.FontStyle, gtb.FontWeight, gtb.FontStretch),
                                            gtb.FontSize,
                                            gtb.Foreground,
                                            VisualTreeHelper.GetDpi(this).PixelsPerDip);

                                        // [Fix] 줄 간격(행간) 적용
                                        double gtbLineHeight = TextBlock.GetLineHeight(gtb);
                                        if (!double.IsNaN(gtbLineHeight))
                                        {
                                             formattedText.LineHeight = gtbLineHeight;
                                        }

                                        double gtbWidth = double.IsNaN(gtb.Width) ? gtb.ActualWidth : gtb.Width;
                                        if (gtbWidth > 0)
                                        {
                                            formattedText.MaxTextWidth = Math.Max(1, gtbWidth - gtb.Padding.Left - gtb.Padding.Right);
                                        }
                                        drawingContext.DrawText(formattedText, new Point(gtb.Padding.Left, gtb.Padding.Top));
                                    }
                                }
                                drawingContext.Pop();
                            }
                            else if (child is TextBox tb)
                            {
                                if (string.IsNullOrWhiteSpace(tb.Text)) continue;
                                double tbL = Canvas.GetLeft(tb);
                                double tbT = Canvas.GetTop(tb);
                                if (double.IsNaN(tbL)) tbL = 0;
                                if (double.IsNaN(tbT)) tbT = 0;
                                
                                var formattedText = new FormattedText(
                                    tb.Text,
                                    System.Globalization.CultureInfo.CurrentCulture,
                                    FlowDirection.LeftToRight,
                                    new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
                                    tb.FontSize,
                                    tb.Foreground,
                                    VisualTreeHelper.GetDpi(this).PixelsPerDip);

                                // [Fix] 줄 간격(행간) 적용
                                double tbLineHeight = TextBlock.GetLineHeight(tb);
                                if (!double.IsNaN(tbLineHeight))
                                {
                                     formattedText.LineHeight = tbLineHeight;
                                }

                                double tbWidth = double.IsNaN(tb.Width) ? tb.ActualWidth : tb.Width;
                                if (tbWidth > 0)
                                {
                                    formattedText.MaxTextWidth = Math.Max(1, tbWidth - tb.Padding.Left - tb.Padding.Right);
                                }
                                drawingContext.DrawText(formattedText, new Point(tbL + tb.Padding.Left, tbT + tb.Padding.Top));
                            }
                            else if (child is Line l)
                            {
                                drawingContext.DrawLine(new Pen(l.Stroke, l.StrokeThickness), 
                                    new Point(l.X1, l.Y1), 
                                    new Point(l.X2, l.Y2));
                            }
                            else if (child is Polygon p)
                            {
                                StreamGeometry streamGeometry = new StreamGeometry();
                                using (StreamGeometryContext geometryContext = streamGeometry.Open())
                                {
                                    if (p.Points.Count > 0)
                                    {
                                        geometryContext.BeginFigure(p.Points[0], true, true);
                                        for (int i = 1; i < p.Points.Count; i++)
                                        {
                                            geometryContext.LineTo(p.Points[i], true, false);
                                        }
                                    }
                                }
                                drawingContext.DrawGeometry(p.Fill, new Pen(p.Stroke, p.StrokeThickness), streamGeometry);
                            }
                            else if (child is Shape s)
                            {
                                double sL = Canvas.GetLeft(s);
                                double sT = Canvas.GetTop(s);
                                if (double.IsNaN(sL)) sL = 0;
                                if (double.IsNaN(sT)) sT = 0;

                                double sw = double.IsNaN(s.Width) ? s.ActualWidth : s.Width;
                                double sh = double.IsNaN(s.Height) ? s.ActualHeight : s.Height;
                                if (sw > 0 && sh > 0)
                                {
                                    if (s is Rectangle)
                                        drawingContext.DrawRectangle(s.Fill, new Pen(s.Stroke, s.StrokeThickness), new Rect(sL, sT, sw, sh));
                                    else if (s is Ellipse)
                                        drawingContext.DrawEllipse(s.Fill, new Pen(s.Stroke, s.StrokeThickness), new Point(sL + sw/2, sT + sh/2), sw/2, sh/2);
                                }
                            }
                        }

                        if (hasTransform) drawingContext.Pop();
                        drawingContext.Pop();
                    }
                }
            }
            
            renderBitmap.Render(drawingVisual);
            renderBitmap.Freeze();
            
            // [Fix] RenderTargetBitmap을 BitmapImage로 변환하여 스레드 안전성 및 호환성 확보
            // (다른 스레드에서 저장 시 발생할 수 있는 문제 방지)
            var bitmapImage = new BitmapImage();
            using (var stream = new System.IO.MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(renderBitmap));
                encoder.Save(stream);
                stream.Seek(0, System.IO.SeekOrigin.Begin);
                
                bitmapImage.BeginInit();
                bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                bitmapImage.StreamSource = stream;
                bitmapImage.EndInit();
                bitmapImage.Freeze();
            }

            // [Fix] 엣지 캡처(둥근 모서리, 테두리, 그림자) 처리
            if (_editorManager != null && _editorManager.IsEdgeLineEnabled)
            {
                SelectedFrozenImage = EdgeCaptureHelper.CreateEdgeLineCapture(
                    bitmapImage, 
                    _editorManager.EdgeCornerRadius, 
                    _editorManager.EdgeBorderThickness, 
                    _editorManager.SelectedColor, // 테두리 색상으로 현재 선택된 색상 사용
                    _editorManager.HasEdgeShadow,
                    _editorManager.EdgeShadowBlur,
                    _editorManager.EdgeShadowDepth,
                    _editorManager.EdgeShadowOpacity
                );
            }
            else if (_cornerRadius > 0)
            {
                // [하위 호환] 에디터 설정은 없지만 엣지 캡처 모드로 시작된 경우
                SelectedFrozenImage = EdgeCaptureHelper.CreateRoundedCapture(bitmapImage, _cornerRadius);
            }
            else
            {
                SelectedFrozenImage = bitmapImage;
            }
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"이미지 생성 중 오류가 발생했습니다: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
                SelectedFrozenImage = null;
            }
        } // 메서드 종료

        private bool IsPointInSelection(Point point)
        {
            if (currentSelectionRect.IsEmpty) return false;
            
            double left = currentSelectionRect.Left;
            double top = currentSelectionRect.Top;
            double right = left + currentSelectionRect.Width;
            double bottom = top + currentSelectionRect.Height;
            
            return point.X >= left && point.X <= right && 
                   point.Y >= top && point.Y <= bottom;
        }
        // 파일 맨 끝에 추가

        private void ApplyMosaic(Rect rect)
        {
            if (screenCapture == null) return;
            if (rect.Width <= 0 || rect.Height <= 0) return;

            double scaleX = vWidth > 0 ? (double)screenCapture.PixelWidth / vWidth : 1.0;
            double scaleY = vHeight > 0 ? (double)screenCapture.PixelHeight / vHeight : 1.0;

            int pxX = (int)Math.Round(rect.X * scaleX);
            int pxY = (int)Math.Round(rect.Y * scaleY);
            int pxW = (int)Math.Round(rect.Width * scaleX);
            int pxH = (int)Math.Round(rect.Height * scaleY);

            if (pxX < 0) { pxW += pxX; pxX = 0; }
            if (pxY < 0) { pxH += pxY; pxY = 0; }
            if (pxX >= screenCapture.PixelWidth || pxY >= screenCapture.PixelHeight) return;
            if (pxX + pxW > screenCapture.PixelWidth) pxW = screenCapture.PixelWidth - pxX;
            if (pxY + pxH > screenCapture.PixelHeight) pxH = screenCapture.PixelHeight - pxY;
            if (pxW <= 0 || pxH <= 0) return;

            try
            {
                // 1. 물리 픽셀 영역 크롭
                var cropped = new CroppedBitmap(screenCapture, new Int32Rect(pxX, pxY, pxW, pxH));

                // 2. 축소 (모자이크 강도만큼)
                double scale = 1.0 / Math.Max(1, _editorManager.MosaicIntensity);
                var scaleTransform = new ScaleTransform(scale, scale);
                var transformed = new TransformedBitmap(cropped, scaleTransform);

                // 3. Image 컨트롤 생성 (배치 크기와 위치는 DIP 기준 유지)
                var mosaicImage = new Image
                {
                    Source = transformed, 
                    Width = rect.Width,
                    Height = rect.Height,
                    Stretch = Stretch.Fill
                };
                
                if (_editorManager.UseBlur)
                {
                    RenderOptions.SetBitmapScalingMode(mosaicImage, BitmapScalingMode.Linear);
                }
                else
                {
                    RenderOptions.SetBitmapScalingMode(mosaicImage, BitmapScalingMode.NearestNeighbor);
                }

                Canvas.SetLeft(mosaicImage, rect.X);
                Canvas.SetTop(mosaicImage, rect.Y);
                
                (_drawingCanvas ?? canvas).Children.Add(mosaicImage);
                drawnElements.Add(mosaicImage);
            }
            catch { /* 오류 무시 */ }
        }
        // CreateShapeOptionButton이 더 이상 사용되지 않음 (ToolOptionsControl로 통합)

        // 언어 변경 시 즉시편집 툴바/팔레트 런타임 갱신
        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (!instantEditMode) return;
            try
            {
                Dispatcher.Invoke(() =>
                {
                    RebuildInstantEditUIPreservingState();
                });
            }
            catch { }
        }

        // 툴바/팔레트를 재생성하면서 현재 상태를 보존
        private void RebuildInstantEditUIPreservingState()
        {
            // 기존 툴바/팔레트 제거
            HideColorPalette();
            if (toolbarContainer != null)
            {
                try { canvas.Children.Remove(toolbarContainer); } catch { }
                toolbarContainer = null;
                toolbarPanel = null;
            }
             if (_toolOptionsControl != null)
            {
                try { canvas.Children.Remove(_toolOptionsControl); } catch { }
                _toolOptionsControl = null;
            }

            // 툴바 재생성
            ShowEditToolbar();
            
            // 현재 도구 다시 반영
            if (_toolOptionsControl != null)
            {
                _toolOptionsControl.SetMode(currentTool);
                // 모드에 따른 추가 설정 (필요시)
                switch (currentTool)
                {
                    case "선택": EnableSelectMode(); break;
                    case "텍스트": EnableTextMode(); break;
                    case "도형": EnableShapeMode(); break;
                    case "모자이크": EnableMosaicMode(); break;
                    case "지우개": EnableEraserMode(); break;
                    case "넘버링": EnableNumberingMode(); break;
                    default: EnableDrawingMode(currentTool); break;
                }

                // 버튼 하이라이트 복원
                var btn = toolbarPanel?.Children.OfType<Button>().FirstOrDefault(b => b.Tag as string == currentTool);
                if (btn != null) SetActiveToolButton(btn);

                // 옵션 팔레트 복원 (지우개/선택 제외)
                ShowPaletteAtCurrentPosition();
            }
        }

        private void ShowDrawHint()
        {
            if (drawHintLabel == null) return;
            
            drawHintLabel.Text = "Mouse Right key : Box";
            drawHintLabel.Visibility = Visibility.Visible;

            // 즉시 마우스 위치로 이동
            try
            {
                Point pos = Mouse.GetPosition(canvas);
                double px = pos.X + 15;
                double py = pos.Y + 15;
                if (px + 150 > canvas.ActualWidth) px = pos.X - 160;
                if (py + 30 > canvas.ActualHeight) py = pos.Y - 40;
                Canvas.SetLeft(drawHintLabel, px);
                Canvas.SetTop(drawHintLabel, py);
            }
            catch { }
            
            if (_drawHintTimer == null)
            {
                _drawHintTimer = new System.Windows.Threading.DispatcherTimer();
                _drawHintTimer.Interval = TimeSpan.FromSeconds(3); // 3초 뒤 사라짐
                _drawHintTimer.Tick += (s, e) => 
                { 
                    if (drawHintLabel != null) drawHintLabel.Visibility = Visibility.Collapsed; 
                    _drawHintTimer.Stop(); 
                };
            }
            _drawHintTimer.Stop();
            _drawHintTimer.Start();
        }

        private void EditCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            // 펜/형광펜 마우스 우클릭 박스 힌트 위치 갱신
            if (currentTool == "펜" || currentTool == "형광펜")
            {
                if (drawHintLabel != null && drawHintLabel.Visibility == Visibility.Visible)
                {
                    Point currentPoint = e.GetPosition(canvas); // 캔버스 기준 좌표
                    
                    double px = currentPoint.X + 15;
                    double py = currentPoint.Y + 15;
                    
                    if (px + 150 > canvas.ActualWidth) px = currentPoint.X - 160;
                    if (py + 30 > canvas.ActualHeight) py = currentPoint.Y - 40;
                        
                    Canvas.SetLeft(drawHintLabel, px);
                    Canvas.SetTop(drawHintLabel, py);
                }
            }
        }
        
        private void ToggleToolPalette(string toolName, Button button)
        {
            if (currentTool == toolName)
            {
                if (_toolOptionsControl != null && _toolOptionsControl.Visibility == Visibility.Visible)
                {
                    HideColorPalette();
                }
                else
                {
                    if (toolName != "선택" && toolName != "지우개")
                        ShowToolOptions(toolName);
                }
            }
            else
            {
                currentTool = toolName;
                SetActiveToolButton(button);
                
                switch (toolName)
                {
                    case "선택": EnableSelectMode(); HideColorPalette(); return; 
                    case "펜": EnableDrawingMode(); ShowDrawHint(); break;
                    case "형광펜": EnableDrawingMode("형광펜"); ShowDrawHint(); break; 
                    case "텍스트": EnableTextMode(); break;
                    case "도형": EnableShapeMode(); break;
                    case "넘버링": EnableNumberingMode(); break;
                    case "모자이크": EnableMosaicMode(); break;
                    case "지우개": EnableEraserMode(); break;
                        case "엣지라인": 
                    if (!_editorManager.IsEdgeLineEnabled)
                    {
                        _editorManager.IsEdgeLineEnabled = true; 
                        // [추가] Undo 지원을 위한 더미 요소 추가
                        var dummy = new Rectangle { Visibility = Visibility.Collapsed, Tag = "EdgeLineAction" };
                        (_drawingCanvas ?? canvas).Children.Add(dummy);
                        drawnElements.Add(dummy);
                    }
                    break; 
                }

                // [추가] 엣지라인 모드일 때는 선택 영역 가이드(빨간 선)만 숨기기
                if (toolName == "엣지라인")
                {
                    selectionOverlay?.SetVisibility(Visibility.Collapsed);
                    // selectionOverlay?.SetOverlayVisibility(Visibility.Collapsed); // 딤 배경은 유지
                    RemoveResizeHandles();
                    UpdateEdgeLinePreview();
                }
                else
                {
                    selectionOverlay?.SetVisibility(Visibility.Visible);
                    selectionOverlay?.SetOverlayVisibility(Visibility.Visible); // 딤 배경 다시 표시
                    CreateResizeHandles();
                    if (_edgePreviewImage != null) _edgePreviewImage.Visibility = Visibility.Collapsed;

                    // 클리핑 복원 (기존 엣지 캡처의 곡률을 유지)
                    if (_drawingCanvas != null)
                    {
                        double rad = _editorManager != null && _editorManager.IsEdgeLineEnabled ? _editorManager.EdgeCornerRadius : 0;
                        if (rad >= 99 && currentSelectionRect.Width > 0) rad = Math.Min(currentSelectionRect.Width, currentSelectionRect.Height) / 2.0;
                        _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect, rad, rad);
                        selectionOverlay?.SetCornerRadius(rad);
                    }
                }
                
                ShowToolOptions(toolName);
            }
        }

        private void ShowToolOptions(string toolName)
        {
            if (_toolOptionsControl == null) return;
            
            // 레이아웃 계산을 위해 잠시 Hidden 처리
            if (_toolOptionsControl.Visibility != Visibility.Visible)
                _toolOptionsControl.Visibility = Visibility.Hidden;

            _toolOptionsControl.SetMode(toolName);
            
            // 강제 레이아웃 갱신하여 ActualWidth 확보
            _toolOptionsControl.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            _toolOptionsControl.Arrange(new Rect(new Point(0, 0), _toolOptionsControl.DesiredSize));
            _toolOptionsControl.UpdateLayout();
            
            Point pos = CalculatePalettePosition();
            Canvas.SetLeft(_toolOptionsControl, pos.X);
            Canvas.SetTop(_toolOptionsControl, pos.Y);
            _toolOptionsControl.Visibility = Visibility.Visible;
        }

        private void ShowPaletteAtCurrentPosition()
        {
             if (currentTool != "" && currentTool != "선택")
                 ShowToolOptions(currentTool);
        }

        private (bool isVertical, double left, double top) CalculateToolbarPosition()
        {
            // currentSelectionRect는 캔버스 기준 좌표 (0,0부터 시작)
            double sLeft = currentSelectionRect.Left;
            double sTop = currentSelectionRect.Top;
            double sWidth = currentSelectionRect.Width;
            double sHeight = currentSelectionRect.Height;

            // 가로 툴바 크기
            double hWidth = 460; 
            double hHeight = 65; 
            double margin = 10;
            
            // 캔버스(가상 스크린) 크기 - currentSelectionRect는 이미 캔버스 좌표계
            double canvasWidth = Math.Max(vWidth, 100);
            double canvasHeight = Math.Max(vHeight, 100);

            // 캔버스가 실제 렌더링된 크기가 있으면 그것을 우선 사용 (안전성)
            if (canvas.ActualWidth > 100) canvasWidth = canvas.ActualWidth;
            if (canvas.ActualHeight > 100) canvasHeight = canvas.ActualHeight;

            // 하단/상단 여유 공간 계산 (캔버스 기준)
            double bottomSpace = canvasHeight - (sTop + sHeight);
            double topSpace = sTop;

            // 하단 또는 상단에 툴바를 배치할 수 있는지 확인
            bool canFitBottom = bottomSpace >= (hHeight + margin);
            bool canFitTop = topSpace >= (hHeight + margin);

            // [추가] 선택 영역이 매우 크면서 한쪽 여유가 부족하면 세로 모드 선호
            // 조건: 높이 1000px 이상 AND (하단 여유 < 50px OR 상단 여유 < 50px)
            bool isTallSelection = sHeight >= 1000 && (bottomSpace < 50 || topSpace < 50);

            // [추가 요청] 화면 오른쪽 끝에서 드래그 시 툴바가 잘리는 문제 해결
            // 오른쪽 끝에 붙어있으면 강제로 왼쪽 세로 모드 적용 (공간이 있다면)
            bool isAtRightEdge = (sLeft + sWidth) > (canvasWidth - 50);
            if (isAtRightEdge)
            {
                double vtWidth = 70;
                double vtHeight = 580;
                
                // 왼쪽에 공간이 있고, 화면 높이가 툴바보다 큰 경우에만 강제 적용
                if ((sLeft - vtWidth - 10) >= 0 && canvasHeight >= vtHeight) 
                {
                     double top = sTop + (sHeight - vtHeight) / 2;
                     if (top + vtHeight > canvasHeight - 10) top = canvasHeight - vtHeight - 10;
                     if (top < 10) top = 10;
                     
                     return (true, sLeft - vtWidth - 10, top);
                }
            }

            // 키 큰 선택 영역이면 무조건 세로 모드
            if (isTallSelection)
            {
                double vtWidth = 70;
                double vtHeight = 580; 
                
                bool canFitRight = (sLeft + sWidth + vtWidth + 15) <= canvasWidth;
                bool canFitLeft = (sLeft - vtWidth - 15) >= 0;

                double top = sTop + (sHeight - vtHeight) / 2;
                if (top + vtHeight > canvasHeight - 10) top = canvasHeight - vtHeight - 10;
                if (top < 10) top = 10;

                double finalLeft = 0;
                
                if (canFitRight)
                {
                    finalLeft = sLeft + sWidth + 10;
                }
                else if (canFitLeft)
                {
                    finalLeft = sLeft - vtWidth - 10;
                }
                else
                {
                    finalLeft = sLeft + sWidth - vtWidth - 15;
                    if (finalLeft < sLeft) finalLeft = sLeft + 5;
                }

                return (true, finalLeft, top);
            }

            // 우선순위: 하단 > 상단 > 세로(우측)
            if (canFitBottom)
            {
                // 하단 배치 - 텍스트박스 가림 방지를 위해 마진 확대
                double left = sLeft;
                if (left + hWidth > canvasWidth - 10) left = canvasWidth - hWidth - 10;
                if (left < 10) left = 10;
                
                double finalTop = sTop + sHeight + 12; // 가로형 팔레트로 변경되어 다시 12px로 조정
                
                return (false, left, finalTop);
            }
            else if (canFitTop)
            {
                // 상단 배치
                double left = sLeft;
                if (left + hWidth > canvasWidth - 10) left = canvasWidth - hWidth - 10;
                if (left < 10) left = 10;
                
                return (false, left, sTop - hHeight - 15);
            }
            else
            {
                // 세로 레이아웃 (상하 모두 부족)
                double vtWidth = 70;
                double vtHeight = 580; 
                
                bool canFitRight = (sLeft + sWidth + vtWidth + 15) <= canvasWidth;
                bool canFitLeft = (sLeft - vtWidth - 15) >= 0;

                // 세로 위치는 선택 영역 중앙 정렬 시도
                double top = sTop + (sHeight - vtHeight) / 2;
                if (top + vtHeight > canvasHeight - 10) top = canvasHeight - vtHeight - 10;
                if (top < 10) top = 10;

                double finalLeft = 0;
                
                if (canFitRight)
                {
                    finalLeft = sLeft + sWidth + 10;
                }
                else if (canFitLeft)
                {
                    finalLeft = sLeft - vtWidth - 10;
                }
                else
                {
                    finalLeft = sLeft + sWidth - vtWidth - 15;
                    if (finalLeft < sLeft) finalLeft = sLeft + 5;
                }

                return (true, finalLeft, top);
            }
        }

        private Point CalculatePalettePosition()
        {
            if (toolbarContainer == null) return new Point(0,0);
            
            double tLeft = Canvas.GetLeft(toolbarContainer);
            double tTop = Canvas.GetTop(toolbarContainer);
            double tWidth = toolbarContainer.ActualWidth;
            double tHeight = toolbarContainer.ActualHeight;
            if (double.IsNaN(tWidth) || tWidth < 10) tWidth = isVerticalToolbarLayout ? 60 : 450;
            if (double.IsNaN(tHeight)) tHeight = isVerticalToolbarLayout ? 550 : 55;
            
            // 팔레트 예상 크기 (실제 크기 반영 노력)
            double paletteHeight = 150; 
            double paletteWidth = 360;  // 기본값 증가 (300 -> 360)
            
            if (_toolOptionsControl != null && _toolOptionsControl.ActualWidth > 10)
            {
                paletteWidth = _toolOptionsControl.ActualWidth;
            }

            double margin = 0; // [Fix] 팔레트와 툴바 사이 마진 제거
            
            if (isVerticalToolbarLayout)
            {
                 // 세로 레이아웃
                 double selectionLeft = currentSelectionRect.Left;
                 // 툴바가 선택 영역 오른쪽에 있으면 팔레트는 더 오른쪽
                 if (tLeft > selectionLeft)
                 {
                     double targetX = tLeft + tWidth + margin;
                     // 화면 밖으로 나가면 왼쪽으로
                     if (targetX + paletteWidth > vWidth) return new Point(tLeft - paletteWidth - margin, tTop);
                     return new Point(targetX, tTop);
                 }
                 else
                 {
                     return new Point(tLeft - paletteWidth - margin, tTop);
                 }
            }
            else
            {
                // 가로 레이아웃: 하단 여유 공간을 감지하여 팔레트 위치 결정
                // 툴바 하단부터 캔버스 끝까지의 여유 공간 계산
                double spaceBelow = vHeight - (tTop + tHeight);
                double spaceAbove = tTop - currentSelectionRect.Top;
                
                // 하단에 팔레트를 배치할 충분한 공간이 있는지 확인
                bool canFitBelow = spaceBelow >= (paletteHeight + margin);
                
                if (canFitBelow)
                {
                    // 하단에 공간이 있으면 툴바 아래에 팔레트 배치
                    return new Point(tLeft, tTop + tHeight + margin);
                }
                else
                {
                    // 하단에 공간이 없으면 툴바 위에 팔레트 배치
                    return new Point(tLeft, tTop - paletteHeight - margin);
                }
            }
        }
        
        private void UpdatePalettePosition()
        {
            if (_toolOptionsControl != null && _toolOptionsControl.Visibility == Visibility.Visible)
            {
                Point pos = CalculatePalettePosition();
                Canvas.SetLeft(_toolOptionsControl, pos.X);
                Canvas.SetTop(_toolOptionsControl, pos.Y);
            }
        }



        // [추가] 리사이즈 핸들 생성 메서드
        private void CreateResizeHandles()
        {
            RemoveResizeHandles();

            string[] directions = { "NW", "N", "NE", "W", "E", "SW", "S", "SE" };
            Cursor[] cursors = { Cursors.SizeNWSE, Cursors.SizeNS, Cursors.SizeNESW, Cursors.SizeWE, Cursors.SizeWE, Cursors.SizeNESW, Cursors.SizeNS, Cursors.SizeNWSE };

            for (int i = 0; i < 8; i++)
            {
                var handle = new Rectangle
                {
                    Width = 10,
                    Height = 10,
                    Fill = Brushes.White,
                    Stroke = Brushes.Black,
                    StrokeThickness = 1,
                    Tag = directions[i],
                    Cursor = cursors[i]
                };

                handle.PreviewMouseLeftButtonDown += ResizeHandle_PreviewMouseLeftButtonDown;
                // MouseMove는 Canvas 전체에서 처리하거나 핸들에서 처리. 
                // 핸들이 작아서 빠르게 움직이면 놓칠 수 있으니 캡처 사용.
                
                canvas.Children.Add(handle);
                Panel.SetZIndex(handle, 2000); // 최상위
                resizeHandles.Add(handle);
            }

            // 캔버스 전체에 드래그 이벤트 연결 (핸들 놓침 방지용)
            canvas.PreviewMouseMove += ResizeHandle_PreviewMouseMove;
            canvas.PreviewMouseLeftButtonUp += ResizeHandle_PreviewMouseLeftButtonUp;

            UpdateResizeHandles();
        }

        private void RemoveResizeHandles()
        {
            foreach (var handle in resizeHandles)
            {
                canvas.Children.Remove(handle);
            }
            resizeHandles.Clear();
            
            canvas.PreviewMouseMove -= ResizeHandle_PreviewMouseMove;
            canvas.PreviewMouseLeftButtonUp -= ResizeHandle_PreviewMouseLeftButtonUp;
        }

        private void UpdateResizeHandles()
        {
            if (resizeHandles.Count != 8) return;

            double left = currentSelectionRect.Left;
            double top = currentSelectionRect.Top;
            double w = currentSelectionRect.Width;
            double h = currentSelectionRect.Height;
            double offset = 5; // 핸들 크기의 절반

            // NW (0)
            SetHandlePosition(resizeHandles[0], left - offset, top - offset);
            // N (1)
            SetHandlePosition(resizeHandles[1], left + w / 2 - offset, top - offset);
            // NE (2)
            SetHandlePosition(resizeHandles[2], left + w - offset, top - offset);
            // W (3)
            SetHandlePosition(resizeHandles[3], left - offset, top + h / 2 - offset);
            // E (4)
            SetHandlePosition(resizeHandles[4], left + w - offset, top + h / 2 - offset);
            // SW (5)
            SetHandlePosition(resizeHandles[5], left - offset, top + h - offset);
            // S (6)
            SetHandlePosition(resizeHandles[6], left + w / 2 - offset, top + h - offset);
            // SE (7)
            SetHandlePosition(resizeHandles[7], left + w - offset, top + h - offset);
        }

        private void SetHandlePosition(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
        }

        private void ResizeHandle_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is Rectangle handle && handle.Tag is string dir)
            {
                isResizing = true;
                resizeDirection = dir;
                resizeStartPoint = e.GetPosition(canvas);
                resizeStartRect = new Rect(
                    currentSelectionRect.Left,
                    currentSelectionRect.Top,
                    currentSelectionRect.Width,
                    currentSelectionRect.Height
                );

                handle.CaptureMouse();
                e.Handled = true;
            }
        }

        private void ResizeHandle_PreviewMouseMove(object sender, MouseEventArgs e)
        {
            if (!isResizing) return;

            Point currentPoint = e.GetPosition(canvas);
            double dx = currentPoint.X - resizeStartPoint.X;
            double dy = currentPoint.Y - resizeStartPoint.Y;

            double newLeft = resizeStartRect.Left;
            double newTop = resizeStartRect.Top;
            double newWidth = resizeStartRect.Width;
            double newHeight = resizeStartRect.Height;

            // 최소 크기 제한
            double minSize = 20;

            if (resizeDirection.Contains("N"))
            {
                newTop += dy;
                newHeight -= dy;
                if (newHeight < minSize) { newTop -= (minSize - newHeight); newHeight = minSize; }
            }
            if (resizeDirection.Contains("S"))
            {
                newHeight += dy;
                if (newHeight < minSize) newHeight = minSize;
            }
            if (resizeDirection.Contains("W"))
            {
                newLeft += dx;
                newWidth -= dx;
                if (newWidth < minSize) { newLeft -= (minSize - newWidth); newWidth = minSize; }
            }
            if (resizeDirection.Contains("E"))
            {
                newWidth += dx;
                if (newWidth < minSize) newWidth = minSize;
            }

            // 영역 업데이트
            selectionOverlay?.SetRect(new Rect(newLeft, newTop, newWidth, newHeight));
            currentSelectionRect = new Rect(newLeft, newTop, newWidth, newHeight);

            // 드로잉 영역 클리핑 업데이트
            if (_drawingCanvas != null)
                _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect);

            // 핸들 위치 업데이트
            UpdateResizeHandles();
            
            // 크기 텍스트 업데이트 (handled by SetRect inside selectionOverlay)

            // 툴바 위치 업데이트 (실시간)
            UpdateToolbarPosition();

            // 팔레트 위치 업데이트 (실시간)
            UpdatePalettePosition();
        }

        private void ResizeHandle_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (isResizing)
            {
                isResizing = false;
                
                // 캡처 해제 (모든 핸들 확인)
                foreach (var h in resizeHandles) h.ReleaseMouseCapture();
                
                // 최종 변경 사항 반영 (SelectedArea 등)
                UpdateSelectedAreaFromRect();
                
                e.Handled = true;
            }
        }

        private void UpdateSizeText(Rect rect)
        {
            // 이제 CaptureSelectionOverlay가 크기 텍스트를 처리합니다
        }

        private void UpdateSelectedAreaFromRect()
        {
             // 드로잉 영역 클리핑 업데이트
             if (_drawingCanvas != null)
                 _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect);

             // 현재 selectionRectangle 기준으로 SelectedArea 및 SelectedFrozenImage 갱신
             double left = currentSelectionRect.Left;
             double top = currentSelectionRect.Top;
             double width = currentSelectionRect.Width;
             double height = currentSelectionRect.Height;

             var vBounds = System.Windows.Forms.SystemInformation.VirtualScreen;
             double scaleX = vWidth > 0 ? (double)vBounds.Width / vWidth : 1.0;
             double scaleY = vHeight > 0 ? (double)vBounds.Height / vHeight : 1.0;

             int pxLeft = (int)Math.Round(left * scaleX);
             int pxTop = (int)Math.Round(top * scaleY);
             int pxWidth = (int)Math.Round(width * scaleX);
             int pxHeight = (int)Math.Round(height * scaleY);

             int globalX = vBounds.X + pxLeft;
             int globalY = vBounds.Y + pxTop;

             SelectedArea = new Int32Rect(globalX, globalY, pxWidth, pxHeight);

             // Frozen Image 갱신
             if (screenCapture != null && pxWidth > 0 && pxHeight > 0)
             {
                 int relX = Math.Max(0, Math.Min(pxLeft, screenCapture.PixelWidth - 1));
                 int relY = Math.Max(0, Math.Min(pxTop, screenCapture.PixelHeight - 1));
                 int cw = Math.Max(0, Math.Min(pxWidth, screenCapture.PixelWidth - relX));
                 int ch = Math.Max(0, Math.Min(pxHeight, screenCapture.PixelHeight - relY));

                 if (cw > 0 && ch > 0)
                 {
                     SelectedFrozenImage = new CroppedBitmap(screenCapture, new Int32Rect(relX, relY, cw, ch));
                     _originalCroppedImage = SelectedFrozenImage; // [추가] 원본 갱신
                 }
             }
        }

        private void UpdateToolbarPosition()
        {
            if (toolbarContainer == null) return;

            var (isVertical, tLeft, tTop) = CalculateToolbarPosition();

            // 상하 공간 부족 시 레이아웃 변경
            if (isVertical != isVerticalToolbarLayout)
            {
                UpdateToolbarLayout(isVertical);
            }

            Canvas.SetLeft(toolbarContainer, tLeft);
            Canvas.SetTop(toolbarContainer, tTop);
            
            // 툴바가 아직 Canvas에 없으면 추가
            if (!canvas.Children.Contains(toolbarContainer))
            {
                canvas.Children.Add(toolbarContainer);
            }
            
            // 팔레트 위치도 함께 업데이트
            UpdatePalettePosition();
        }

        // [추가] 툴바 레이아웃 동적 변경
        private void UpdateToolbarLayout(bool isVertical)
        {
            if (toolbarContainer == null || toolbarPanel == null) return;

            isVerticalToolbarLayout = isVertical;

            // 컨테이너 크기 모드 변경
            if (isVertical)
            {
                toolbarContainer.Width = 60;
                toolbarContainer.Height = double.NaN;
                toolbarPanel.Orientation = Orientation.Vertical;
            }
            else
            {
                toolbarContainer.Width = double.NaN;
                toolbarContainer.Height = 55;
                toolbarPanel.Orientation = Orientation.Horizontal;
            }

            // 구분선 스타일 변경
            foreach (var child in toolbarPanel.Children)
            {
                if (child is Border border && border.Tag as string == "Separator")
                {
                     if (isVertical)
                     {
                         border.Width = 30;
                         border.Height = 1;
                         border.Margin = new Thickness(0, 3, 0, 3);
                     }
                     else
                     {
                         border.Width = 1;
                         border.Height = 30;
                         border.Margin = new Thickness(3, 0, 3, 0);
                     }
                }
            }
        }
        // [추가] 화면 고정 로직
        private void PinImageToScreen()
        {
            try
            {
                // 1. 현재 선택 영역 확정 (그려진 요소 포함하여 이미지 생성)
                if (drawnElements.Count > 0)
                {
                    SaveDrawingsToImage();
                }
                
                // 2. 고정할 이미지 가져오기
                // SaveDrawingsToImage()가 호출되면 SelectedFrozenImage가 갱신되어있음.
                var pinnedBmp = SelectedFrozenImage;
                
                if (pinnedBmp == null) return;
                
                // 3. PinnedImageWindow 생성
                var pinnedWin = new PinnedImageWindow(pinnedBmp);
                
                // 4. 위치 설정 (실제 스크린 좌표)
                double left = currentSelectionRect.Left;
                double top = currentSelectionRect.Top;
                
                // SnippingWindow Left/Top을 더해서 절대 좌표 계산
                pinnedWin.Left = this.Left + left;
                pinnedWin.Top = this.Top + top;
                
                // 5. 창 표시
                pinnedWin.Show();
                
                // 알림 표시
                string msg = LocalizationManager.Get("PinnedToScreen");
                if (msg == "PinnedToScreen") msg = "이미지가 상단에 고정되었습니다.";
                StickerWindow.Show(msg);
                
                // 6. 현재 캡처 종료 (저장하지 않고 핀만 남김 -> DialogResult false)
                // 재캡처가 가능하도록 세션 종료
                DialogResult = false;
                Close();
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show("Pin Error: " + ex.Message);
            }
        }
        private void SaveToNote()
        {
            try
            {
                // 그린 내용 또는 엣지 효과가 있는 경우 이미지 합성
                bool hasEdgeEffects = _editorManager != null && (_editorManager.EdgeCornerRadius > 0 || _editorManager.EdgeBorderThickness > 0 || _editorManager.HasEdgeShadow);
                if (drawnElements.Count > 0 || _cornerRadius > 0 || hasEdgeEffects)
                {
                    SaveDrawingsToImage();
                }

                if (SelectedFrozenImage != null)
                {
                    var settings = Settings.Load();
                    if (!NoteLockCheckWindow.EnsureUnlocked(settings, this))
                    {
                        return;
                    }

                    // 스니핑 창을 먼저 닫고 MainWindow에서 노트 입력창을 열도록 플래그 설정
                    RequestSaveToNote = true;
                    RequestMainWindowMinimize = true;
                    DialogResult = true;
                    Close();
                }
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"노트 저장 중 오류가 발생했습니다: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private Drawing.Bitmap BitmapSourceToBitmap(BitmapSource bitmapsource)
        {
            Drawing.Bitmap bitmap;
            using (var outStream = new MemoryStream())
            {
                // 투명도 유지를 위해 PNG 인코더 사용
                BitmapEncoder enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bitmapsource));
                enc.Save(outStream);
                bitmap = new Drawing.Bitmap(outStream);
            }
            return new Drawing.Bitmap(bitmap);
        }

        private void UpdateEdgeLinePreview()
        {
            if (_originalCroppedImage == null || _edgePreviewImage == null || _editorManager == null || currentTool != "엣지라인" || !_editorManager.IsEdgeLineEnabled)
            {
                if (_edgePreviewImage != null) _edgePreviewImage.Visibility = Visibility.Collapsed;
                return;
            }

            // [성능 최적화] 쓰로틀링: 너무 빈번한 업데이트 방지 (최소 33ms 대기)
            if (_edgePreviewStopwatch.IsRunning && _edgePreviewStopwatch.ElapsedMilliseconds < MinEdgePreviewIntervalMs)
            {
                return;
            }
            _edgePreviewStopwatch.Restart();

            try
            {
                // [개선] 배경 이미지와 드로잉 요소를 합친 비트맵 생성
                double w = currentSelectionRect.Width;
                double h = currentSelectionRect.Height;
                if (w <= 0 || h <= 0) return;

                var rtb = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    // 1. 배경 이미지
                    dc.DrawImage(_originalCroppedImage, new Rect(0, 0, w, h));
                    
                    // 2. 드로잉 요소들을 임시 캔버스 오프셋에 맞춰 렌더링
                    // (여기서는 간단하게 _drawingCanvas 자체를 브러시로 그려볼 수도 있으나, 
                    // VisualBrush는 성능 이슈가 있을 수 있어 직접 그리는 것이 나음)
                    // 하지만 실시간 프리뷰이므로 VisualBrush를 사용하여 _drawingCanvas를 캡처하는 것이 가장 정확하고 구현이 빠름
                    if (_drawingCanvas != null)
                    {
                        var vb = new VisualBrush(_drawingCanvas) 
                        { 
                            Stretch = Stretch.None, 
                            AlignmentX = AlignmentX.Left, 
                            AlignmentY = AlignmentY.Top,
                            Viewbox = currentSelectionRect,
                            ViewboxUnits = BrushMappingMode.Absolute
                        };
                        dc.DrawRectangle(vb, null, new Rect(0, 0, w, h));
                    }
                }
                rtb.Render(dv);
                rtb.Freeze();

                var preview = EdgeCaptureHelper.CreateEdgeLineCapture(
                    rtb,
                    _editorManager.EdgeCornerRadius,
                    _editorManager.EdgeBorderThickness,
                    _editorManager.SelectedColor,
                    _editorManager.HasEdgeShadow,
                    _editorManager.EdgeShadowBlur,
                    _editorManager.EdgeShadowDepth,
                    _editorManager.EdgeShadowOpacity
                );

                if (preview != null)
                {
                    _edgePreviewImage.Source = preview;
                    _edgePreviewImage.Visibility = Visibility.Visible;

                    // [추가] 엣지 곡률에 따라 드로잉 캔버스 및 딤 배경 클리핑 업데이트 (전체 화면 기준 좌표 사용)
                    if (_drawingCanvas != null)
                    {
                        double rad = ( _editorManager.EdgeCornerRadius >= 99) ? Math.Min(currentSelectionRect.Width, currentSelectionRect.Height) / 2.0 : _editorManager.EdgeCornerRadius;
                        _drawingCanvas.Clip = new RectangleGeometry(currentSelectionRect, rad, rad);
                        
                        // [추가] 딤 배경의 구멍 곡률도 동기화하여 프리뷰의 둥근 모서리가 명확히 보이도록 함
                        selectionOverlay?.SetCornerRadius(rad);
                    }

                    // 위치 및 크기 조정
                    // [Fix] 위치 보정: 생성된 이미지 크기와 선택 영역 크기의 차이(패딩)를 계산하여 중앙 정렬
                    double previewWidth = preview.PixelWidth; // DPI 고려 필요 없음 (WPF 단위와 1:1 가정) - 아니면 Width 사용 필요
                    // RenderTargetBitmap의 PixelWidth는 96DPI 기준이므로 WPF 단위와 같음.
                    
                    double paddingX = (previewWidth - currentSelectionRect.Width) / 2.0;
                    double paddingY = (preview.PixelHeight - currentSelectionRect.Height) / 2.0;
                    
                    Canvas.SetLeft(_edgePreviewImage, currentSelectionRect.Left - paddingX);
                    Canvas.SetTop(_edgePreviewImage, currentSelectionRect.Top - paddingY);
                }
            }
            catch { }
        }

        private BitmapSource BitmapToBitmapSource(Drawing.Bitmap bitmap)
        {
            var bitmapData = bitmap.LockBits(
                new Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height),
                ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);

            var bitmapSource = BitmapSource.Create(
                bitmapData.Width, bitmapData.Height,
                96, 96,
                PixelFormats.Pbgra32, null,
                bitmapData.Scan0, bitmapData.Stride * bitmapData.Height, bitmapData.Stride);

            bitmap.UnlockBits(bitmapData);
            return bitmapSource;
        }
    }
}

