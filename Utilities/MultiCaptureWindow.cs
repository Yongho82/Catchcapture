using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;

using System.Runtime.InteropServices;
using System.Diagnostics;
using CatchCapture.Resources; // Restoring original using
// using ResLoc = CatchCapture.Resources.LocalizationManager; // Maybe this alias wasn't picked up correctly or conflicted.

namespace CatchCapture.Utilities
{
    /// <summary>
    /// 멀티캡처 윈도우 - 여러 영역을 캡처하고 하나의 이미지로 합성
    /// </summary>
    public class MultiCaptureWindow : Window, IDisposable
    {
        private Canvas canvas;
        private BitmapSource screenshot;
        private List<CapturedRegion> capturedRegions = new List<CapturedRegion>();
        
        private Point startPoint;
        private Rectangle? currentRectangle;
        private bool isSelecting = false;
        private Border tooltipBorder;
        private bool showTooltip = true;
        
        // 멀티모니터 좌표 오프셋
        private double offsetX;
        private double offsetY;
        
        public BitmapSource? FinalCompositeImage { get; private set; }
        public List<BitmapSource>? IndividualImages { get; private set; }

        // --- Keyboard Hook ---
        private const int WH_KEYBOARD_LL = 13;
        private const int WM_KEYDOWN = 0x0100;
        private const int VK_F1 = 0x70;
        private LowLevelKeyboardProc _proc;
        private IntPtr _hookID = IntPtr.Zero;

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        private IntPtr SetHook(LowLevelKeyboardProc proc)
        {
            using (Process curProcess = Process.GetCurrentProcess())
            using (ProcessModule curModule = curProcess.MainModule!)
            {
                return SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(curModule.ModuleName), 0);
            }
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && wParam == (IntPtr)WM_KEYDOWN)
            {
                int vkCode = Marshal.ReadInt32(lParam);
                if (vkCode == VK_F1)
                {
                    // Dispatch asynchronously so the low-level hook callback returns immediately
                    Dispatcher.BeginInvoke(new Action(HandleF1));
                    return (IntPtr)1; // Swallow key
                }
            }
            return CallNextHookEx(_hookID, nCode, wParam, lParam);
        }

        private void HandleF1()
        {
             // 개별 이미지 저장 모드 logic
            if (capturedRegions.Count > 0)
            {
                IndividualImages = capturedRegions.Select(r => r.Image).ToList();
                DialogResult = true;
                Close();
            }
            else
            {
                CatchCapture.CustomMessageBox.Show(LocalizationManager.GetString("MultiCaptureMinReq"), LocalizationManager.GetString("Info"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        
        private class CapturedRegion
        {
            public Int32Rect Area { get; set; }
            public BitmapSource Image { get; set; }
            public Rectangle VisualRectangle { get; set; }
            
            public CapturedRegion(Int32Rect area, BitmapSource image, Rectangle rect)
            {
                Area = area;
                Image = image;
                VisualRectangle = rect;
            }
        }
        
        public MultiCaptureWindow()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            Topmost = true;
            AllowsTransparency = true;
            Background = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0));
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;

            // 멀티모니터 지원: SnippingWindow와 동일한 방식
            double vLeft = SystemParameters.VirtualScreenLeft;
            double vTop = SystemParameters.VirtualScreenTop;
            double vWidth = SystemParameters.VirtualScreenWidth;
            double vHeight = SystemParameters.VirtualScreenHeight;



            Left = vLeft;
            Top = vTop;
            Width = vWidth;
            Height = vHeight;
            WindowState = WindowState.Normal; // Important: Normal to respect manual Left/Top/Size across monitors

            Cursor = Cursors.Cross;

            // 전체 화면 스크린샷 캡처
            this.Hide();
            System.Threading.Thread.Sleep(10);
            screenshot = ScreenCaptureUtility.CaptureScreen();

            // 멀티모니터 오프셋 계산
            offsetX = vLeft;
            offsetY = vTop;
            
            // 캔버스 설정
            canvas = new Canvas
            {
                Width = vWidth,
                Height = vHeight,
                Cursor = Cursors.Cross
            };

            // 배경 이미지 설정 (VirtualScreen DIP 영역에 맞춰 스트레치)
            var backgroundImage = new Image
            {
                Source = screenshot,
                Width = vWidth,
                Height = vHeight,
                Stretch = Stretch.Fill,
                Opacity = 1.0 // 완전 불투명 (동영상 등 움직이는 화면 잔상 방지)
            };
            // 캔버스 내 좌표는 (0, 0)부터 시작 (창 자체가 이미 VirtualScreen 위치에 있음)
            Canvas.SetLeft(backgroundImage, 0);
            Canvas.SetTop(backgroundImage, 0);
            canvas.Children.Add(backgroundImage);

            // 어두운 배경 효과를 위한 오버레이 (이미지 위에 덮어씌움)
            var dimLayer = new Rectangle
            {
                Width = vWidth,
                Height = vHeight,
                Fill = new SolidColorBrush(Color.FromArgb(100, 0, 0, 0)),
                IsHitTestVisible = false // 마우스 이벤트는 윈도우로 통과
            };
            canvas.Children.Add(dimLayer);

            DisplayCoordinateHelper.InstallVirtualScreenSpan(this, dipBounds =>
            {
                double w = Math.Max(100, dipBounds.Width);
                double h = Math.Max(100, dipBounds.Height);
                offsetX = dipBounds.Left;
                offsetY = dipBounds.Top;
                canvas.Width = w;
                canvas.Height = h;
                backgroundImage.Width = w;
                backgroundImage.Height = h;
                dimLayer.Width = w;
                dimLayer.Height = h;
            });
            // 마우스 커서 따라다니는 툴팁 생성
            var tooltipText = new TextBlock
            {
                Text = LocalizationManager.GetString("MultiCaptureGuide"),
                Foreground = Brushes.White,
                FontSize = 12,
                TextAlignment = TextAlignment.Center,
                LineHeight = 18
            };
            
            tooltipBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)),
                CornerRadius = new CornerRadius(8),
                Child = tooltipText,
                Padding = new Thickness(12, 8, 12, 8),
                Visibility = Visibility.Visible
            };
            
            canvas.Children.Add(tooltipBorder);            
            Content = canvas;         
            // 이벤트 핸들러
            MouseLeftButtonDown += MultiCaptureWindow_MouseLeftButtonDown;
            MouseLeftButtonUp += MultiCaptureWindow_MouseLeftButtonUp;
            MouseMove += MultiCaptureWindow_MouseMove;
            KeyDown += MultiCaptureWindow_KeyDown;
            
            Loaded += (s, e) =>
            {
                this.Show();
                this.Activate();
                this.Focus();
                
                // 3초 후 툴팁 숨기기
                var timer = new System.Windows.Threading.DispatcherTimer();
                timer.Interval = TimeSpan.FromSeconds(30);
                timer.Tick += (sender, args) =>
                {
                    showTooltip = false;
                    if (tooltipBorder != null)
                    {
                        tooltipBorder.Visibility = Visibility.Collapsed;
                    }
                    timer.Stop();
                };
                timer.Start();
                timer.Start();
            };

            // Hook Install
            _proc = HookCallback;
            _hookID = SetHook(_proc);

            Closed += (s, e) => {
                UnhookWindowsHookEx(_hookID);
            };
        }  

        // 성능 최적화용 필드
        private readonly System.Diagnostics.Stopwatch moveStopwatch = new();
        private const int MinMoveIntervalMs = 8; // ~120Hz 업데이트 제한
        private Point lastUpdatePoint;
        private const double MinMoveDelta = 2.0; // 최소 픽셀 이동 임계값
        
        private void MultiCaptureWindow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            startPoint = e.GetPosition(canvas);
            isSelecting = true;
            Mouse.Capture(this); // 마우스 캡처로 드래그 안정성 향상
            moveStopwatch.Start();
            
            // 새로운 선택 사각형 생성
            currentRectangle = new Rectangle
            {
                Stroke = Brushes.Red,
                StrokeThickness = 2,
                Fill = new SolidColorBrush(Color.FromArgb(50, 255, 0, 0))
            };
            
            Canvas.SetLeft(currentRectangle, startPoint.X);
            Canvas.SetTop(currentRectangle, startPoint.Y);
            canvas.Children.Add(currentRectangle);
            
            e.Handled = true;
        }
        
        private void MultiCaptureWindow_MouseMove(object sender, MouseEventArgs e)
        {
            var currentPoint = e.GetPosition(canvas);
            
            // 툴팁 위치 업데이트 (마우스 커서 오른쪽 아래) - throttling 없이
            if (showTooltip && tooltipBorder != null)
            {
                Canvas.SetLeft(tooltipBorder, currentPoint.X + 15);
                Canvas.SetTop(tooltipBorder, currentPoint.Y + 15);
            }
            
            if (!isSelecting || currentRectangle == null) return;
            
            // Throttling: 일정 시간 간격으로만 업데이트
            if (moveStopwatch.ElapsedMilliseconds < MinMoveIntervalMs) return;
            moveStopwatch.Restart();
            
            // 너무 작은 이동은 무시
            if (Math.Abs(currentPoint.X - lastUpdatePoint.X) < MinMoveDelta &&
                Math.Abs(currentPoint.Y - lastUpdatePoint.Y) < MinMoveDelta)
            {
                return;
            }
            lastUpdatePoint = currentPoint;
            
            var x = Math.Min(startPoint.X, currentPoint.X);
            var y = Math.Min(startPoint.Y, currentPoint.Y);
            var width = Math.Abs(currentPoint.X - startPoint.X);
            var height = Math.Abs(currentPoint.Y - startPoint.Y);
            
            Canvas.SetLeft(currentRectangle, x);
            Canvas.SetTop(currentRectangle, y);
            currentRectangle.Width = width;
            currentRectangle.Height = height;
        }
        
        private void MultiCaptureWindow_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (!isSelecting || currentRectangle == null) return;
            
            isSelecting = false;
            if (Mouse.Captured == this) Mouse.Capture(null); // 마우스 캡처 해제
            moveStopwatch.Stop();
            
            var endPoint = e.GetPosition(canvas);
            
            var x = (int)Math.Min(startPoint.X, endPoint.X);
            var y = (int)Math.Min(startPoint.Y, endPoint.Y);
            var width = (int)Math.Abs(endPoint.X - startPoint.X);
            var height = (int)Math.Abs(endPoint.Y - startPoint.Y);
            
            // 최소 크기 체크
            if (width < 5 || height < 5)
            {
                canvas.Children.Remove(currentRectangle);
                currentRectangle = null;
                return;
            }
            
            // 캔버스 DIP 좌표를 물리 스크린샷 픽셀 좌표로 변환
            var area = DisplayCoordinateHelper.DipRectToBitmapRect(
                this,
                new Rect(x, y, width, height),
                screenshot.PixelWidth,
                screenshot.PixelHeight);

            if (area.Width <= 0 || area.Height <= 0)
            {
                canvas.Children.Remove(currentRectangle);
                currentRectangle = null;
                return;
            }
            
            try
            {
                // 선택 영역 캡처 (물리 픽셀 좌표 사용)
                var croppedBitmap = new CroppedBitmap(screenshot, area);
                
                // 복사본 생성 (freeze)
                var capturedImage = new WriteableBitmap(croppedBitmap);
                capturedImage.Freeze();
                
                // 시각적 표시 업데이트 (확정된 영역)
                currentRectangle.Stroke = Brushes.Lime;
                currentRectangle.StrokeThickness = 3;
                currentRectangle.Fill = new SolidColorBrush(Color.FromArgb(30, 0, 255, 0));
                
                // 영역 번호 표시
                var numberText = new TextBlock
                {
                    Text = (capturedRegions.Count + 1).ToString(),
                    Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromArgb(200, 0, 200, 0)),
                    FontSize = 16,
                    FontWeight = FontWeights.Bold,
                    Padding = new Thickness(8, 4, 8, 4)
                };
                
                Canvas.SetLeft(numberText, x + 5);
                Canvas.SetTop(numberText, y + 5);
                canvas.Children.Add(numberText);
                
                // 캡처된 영역 저장 (스크린샷 좌표로 저장)
                capturedRegions.Add(new CapturedRegion(area, capturedImage, currentRectangle));                               
                currentRectangle = null;
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show(string.Format(LocalizationManager.GetString("CaptureError"), ex.Message), LocalizationManager.GetString("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                if (currentRectangle != null)
                {
                    canvas.Children.Remove(currentRectangle);
                    currentRectangle = null;
                }
            }
            
            e.Handled = true;
        }        
        
        private void MultiCaptureWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                if (capturedRegions.Count > 0)
                {
                    ComposeImages();
                    DialogResult = true;
                    Close();
                }
                else
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.GetString("MultiCaptureMinReq"), LocalizationManager.GetString("Info"), MessageBoxButton.OK, MessageBoxImage.Information);
                }
                e.Handled = true;
            }
            else if (e.Key == Key.F1)
            {
                 HandleF1(); 
                 e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                DialogResult = false;
                Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Back || e.Key == Key.Delete)
            {
                // 마지막 캡처 취소
                if (capturedRegions.Count > 0)
                {
                    var lastRegion = capturedRegions[capturedRegions.Count - 1];
                    canvas.Children.Remove(lastRegion.VisualRectangle);
                    capturedRegions.RemoveAt(capturedRegions.Count - 1);
                }
                e.Handled = true;
            }
        }
        
        private void ComposeImages()
        {
            if (capturedRegions.Count == 0) return;
            
            try
            {
                // 모든 캡처 영역을 포함할 수 있는 최소 크기 계산
                int minX = capturedRegions.Min(r => r.Area.X);
                int minY = capturedRegions.Min(r => r.Area.Y);
                int maxX = capturedRegions.Max(r => r.Area.X + r.Area.Width);
                int maxY = capturedRegions.Max(r => r.Area.Y + r.Area.Height);
                
                int compositeWidth = maxX - minX;
                int compositeHeight = maxY - minY;
                
                // 크기 검증
                if (compositeWidth <= 0 || compositeHeight <= 0)
                {
                    CatchCapture.CustomMessageBox.Show(LocalizationManager.GetString("InvalidCompositeSize"), LocalizationManager.GetString("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                
                if (compositeWidth > 32000 || compositeHeight > 32000)
                {
                    CatchCapture.CustomMessageBox.Show(string.Format(LocalizationManager.GetString("CompositeTooLarge"), compositeWidth, compositeHeight), LocalizationManager.GetString("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }
                
                // 최종 이미지 생성
                var drawingVisual = new DrawingVisual();
                using (var drawingContext = drawingVisual.RenderOpen())
                {
                    // 투명 배경
                    drawingContext.DrawRectangle(
                        Brushes.Transparent,
                        null,
                        new Rect(0, 0, compositeWidth, compositeHeight)
                    );
                    
                    // 각 캡처된 영역을 상대 위치에 그리기
                    foreach (var region in capturedRegions)
                    {
                        var relativeX = region.Area.X - minX;
                        var relativeY = region.Area.Y - minY;
                        
                        drawingContext.DrawImage(
                            region.Image,
                            new Rect(relativeX, relativeY, region.Area.Width, region.Area.Height)
                        );
                    }
                }
                
                // RenderTargetBitmap으로 변환
                var renderBitmap = new RenderTargetBitmap(
                    compositeWidth,
                    compositeHeight,
                    96, 96,
                    PixelFormats.Pbgra32
                );
                
                renderBitmap.Render(drawingVisual);
                renderBitmap.Freeze();
                
                FinalCompositeImage = renderBitmap;
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show(string.Format(LocalizationManager.GetString("CompositeError"), ex.Message), LocalizationManager.GetString("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
                FinalCompositeImage = null;
            }
        }
        
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }
        
        protected virtual void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_hookID != IntPtr.Zero)
                {
                    UnhookWindowsHookEx(_hookID);
                    _hookID = IntPtr.Zero;
                }
                capturedRegions.Clear();
                canvas?.Children.Clear();
            }
        }
    }
}

