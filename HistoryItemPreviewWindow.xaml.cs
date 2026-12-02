using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using CatchCapture.Models;
using CatchCapture.Utilities;
using Microsoft.Data.Sqlite;

using LocalizationManager = CatchCapture.Resources.LocalizationManager;

namespace CatchCapture
{
    public partial class HistoryItemPreviewWindow : Window
    {
        private HistoryItem _item;
        
        public HistoryItemPreviewWindow(HistoryItem item)
        {
            InitializeComponent();
            _item = item;
            this.DataContext = item;
            UpdateUIText();
            LoadItem();

            this.Loaded += (s, e) => {
                // 창이 뜨자마자 뒤로 숨는 현상 방지
                Dispatcher.BeginInvoke(new Action(() => {
                    this.Activate();
                    this.Focus();
                    this.Topmost = true;
                    this.Topmost = false;
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            };
        }

        private void UpdateUIText()
        {
            if (BtnMinimize != null) BtnMinimize.ToolTip = LocalizationManager.GetString("Minimize") ?? "최소화";
            if (BtnMaximize != null) BtnMaximize.ToolTip = LocalizationManager.GetString("Maximize") ?? "최대화";
            if (BtnClose != null) BtnClose.ToolTip = LocalizationManager.GetString("Close") ?? "닫기";

            // Labels
            if (TxtSimpleMemoLabel != null) TxtSimpleMemoLabel.Text = LocalizationManager.GetString("SimpleMemo") ?? "간단 메모";
            if (BtnEditMemo != null) BtnEditMemo.Content = LocalizationManager.GetString("Edit") ?? "수정";
            if (TxtDetailsLabel != null) TxtDetailsLabel.Text = LocalizationManager.GetString("Details") ?? "상세 정보";
            if (TxtSizeLabel != null) TxtSizeLabel.Text = LocalizationManager.GetString("SizeLabel") ?? "크기:";
            if (TxtCapacityLabel != null) TxtCapacityLabel.Text = LocalizationManager.GetString("CapacityLabel") ?? "용량:";
            if (TxtAppLabel != null) TxtAppLabel.Text = LocalizationManager.GetString("AppLabel") ?? "앱:";
            if (TxtPathLabel != null) TxtPathLabel.Text = LocalizationManager.GetString("PathLabel") ?? "상세 경로";
            if (TxtTitleLabel != null) TxtTitleLabel.Text = LocalizationManager.GetString("TitleLabel") ?? "전체 제목:";

            // Button tooltips
            if (BtnPreviewEdit != null) BtnPreviewEdit.ToolTip = LocalizationManager.GetString("ImageEditorTooltip") ?? "이미지 편집";
            if (BtnPreviewNote != null) BtnPreviewNote.ToolTip = LocalizationManager.GetString("SaveToMyNoteTooltip") ?? "내 노트로 저장";
            if (BtnPreviewPin != null) BtnPreviewPin.ToolTip = LocalizationManager.GetString("PinToScreenTooltip") ?? "화면에 고정";
            if (BtnOpenFolder != null) BtnOpenFolder.ToolTip = LocalizationManager.GetString("OpenFolder") ?? "폴더 열기";
        }

        private async void LoadItem()
        {
            if (_item == null) return;
            
            try
            {
                ImgPreview.Source = null;
                TxtPreviewPath.Text = _item.FilePath;
                
                // Update Memo Display
                TxtMemoDisplay.Text = string.IsNullOrEmpty(_item.Memo) ? LocalizationManager.GetString("NoMemo") : _item.Memo;
                TxtMemoDisplay.Opacity = string.IsNullOrEmpty(_item.Memo) ? 0.4 : 0.8;
                EditMemoBox.Text = _item.Memo;
                EditMemoBox.Visibility = Visibility.Collapsed;
                TxtMemoDisplay.Visibility = Visibility.Visible;
                BtnEditMemo.Content = LocalizationManager.GetString("Edit");

                // 기본 메타데이터 설정
                TxtPreviewSize.Text = !string.IsNullOrEmpty(_item.Resolution) ? _item.Resolution : "-";
                TxtPreviewWeight.Text = GetFileSizeString(_item.FileSize);
                TxtPreviewApp.Text = _item.SourceApp;
                TxtPreviewTitle.Text = _item.SourceTitle;

                if (System.IO.File.Exists(_item.FilePath))
                {
                    string previewPath = _item.FilePath;
                    
                    // 동영상 파일인 경우 썸네일 탐색
                    bool isMedia = _item.FilePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || 
                                   _item.FilePath.EndsWith(".gif", StringComparison.OrdinalIgnoreCase) ||
                                   _item.FilePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);
                    
                    bool isAudio = _item.FilePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

                    if (isMedia)
                    {
                        // 미디어 파일은 편집 및 노트 저장 비활성화 (현재 이미지 전용)
                        BtnPreviewEdit.Visibility = Visibility.Collapsed;
                        BtnPreviewNote.Visibility = Visibility.Collapsed;
                        MediaOverlay.Visibility = Visibility.Visible;
                        
                        // 포맷 표시
                        TxtPreviewFormat.Text = System.IO.Path.GetExtension(_item.FilePath).ToUpper().Replace(".", "");
                        
                        if (isAudio)
                        {
                            VideoPlayOverlay.Visibility = Visibility.Collapsed;
                            AudioIconOverlay.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            VideoPlayOverlay.Visibility = Visibility.Visible;
                            AudioIconOverlay.Visibility = Visibility.Collapsed;
                        }

                        string thumbPath = _item.FilePath + ".preview.png";
                        if (System.IO.File.Exists(thumbPath))
                        {
                            previewPath = thumbPath;
                        }
                        else
                        {
                            if (isAudio) ImgPreview.Source = null;
                            else ImgPreview.Source = new BitmapImage(new Uri("pack://application:,,,/icons/videocamera.png"));
                            ImgPreview.Opacity = 0.5;
                        }
                    }
                    else
                    {
                        BtnPreviewEdit.Visibility = Visibility.Visible;
                        BtnPreviewNote.Visibility = Visibility.Visible;
                        MediaOverlay.Visibility = Visibility.Collapsed;
                    }

                    if (!string.IsNullOrEmpty(previewPath) && System.IO.File.Exists(previewPath))
                    {
                        // Use ThumbnailManager for throttled decoding
                        // 0 for decodeWidth means full size, but we use 800 for stability/layout
                        var bitmap = await ThumbnailManager.LoadThumbnailAsync(previewPath, 800);
                        if (bitmap != null)
                        {
                            ImgPreview.Source = bitmap;
                            ImgPreview.Opacity = 1.0;

                            // *중요* 비트맵 크기로 텍스트 덮어쓰기 로직 제거 (원본 해상도 유지)
                            
                            // 이미지 가로가 길면 창 너비를 좀 더 늘려줌 (기본 1000 -> 최대 1600)
                            // 800으로 로드했지만, 원본 비율에 따라 창을 늘려주는 것이 좋음.
                            // 하지만 여기서 bitmap.PixelWidth는 800이므로 900보다 클 수 없음. 
                            // 따라서 창 크기 자동 조절 로직은 800 로드시엔 동작 안 함 (의도된 바).
                        }
                    }
                }
                else
                {
                    ImgPreview.Source = null;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Preview Load Error: {ex.Message}");
            }
        }
        
        private string GetFileSizeString(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            double len = (double)bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.##} {sizes[order]}";
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            if (this.WindowState == WindowState.Maximized)
            {
                this.WindowState = WindowState.Normal;
            }
            else
            {
                this.WindowState = WindowState.Maximized;
            }
        }

        protected override void OnStateChanged(EventArgs e)
        {
            base.OnStateChanged(e);
            
            if (PathMaximize == null) return;

            if (this.WindowState == WindowState.Maximized)
            {
                // Restore icon
                PathMaximize.Data = System.Windows.Media.Geometry.Parse("M4,8H8V4H20V16H16V20H4V8M16,8V14H18V6H10V8H16M6,12V18H12V12H6Z");
            }
            else
            {
                // Maximize icon
                PathMaximize.Data = System.Windows.Media.Geometry.Parse("M4,4H20V20H4V4M6,6V18H18V6H6Z");
            }
        }

        private void BtnEditMemo_Click(object sender, RoutedEventArgs e)
        {
            if (EditMemoBox.Visibility == Visibility.Collapsed)
            {
                // 편집 모드 시작
                EditMemoBox.Visibility = Visibility.Visible;
                TxtMemoDisplay.Visibility = Visibility.Collapsed;
                // 스크롤뷰어 숨김
                ScrollMemoDisplay.Visibility = Visibility.Collapsed;
                BtnEditMemo.Content = LocalizationManager.GetString("Save");
                EditMemoBox.Focus();
            }
            else
            {
                // 저장
                string newMemo = EditMemoBox.Text;
                DatabaseManager.Instance.UpdateCaptureMemo(_item.Id, newMemo);
                _item.Memo = newMemo;
                
                EditMemoBox.Visibility = Visibility.Collapsed;
                TxtMemoDisplay.Visibility = Visibility.Visible;
                ScrollMemoDisplay.Visibility = Visibility.Visible;
                
                TxtMemoDisplay.Text = string.IsNullOrEmpty(newMemo) ? LocalizationManager.GetString("NoMemo") : newMemo;
                TxtMemoDisplay.Opacity = string.IsNullOrEmpty(newMemo) ? 0.4 : 0.8;
                BtnEditMemo.Content = LocalizationManager.GetString("Edit");
            }
        }

        private async void BtnPreviewEdit_Click(object sender, RoutedEventArgs e)
        {
            if (System.IO.File.Exists(_item.FilePath))
            {
                try
                {
                    var bitmap = await Utilities.ThumbnailManager.LoadThumbnailAsync(_item.FilePath, 0);
                    if (bitmap == null) return;
                    
                    var previewWin = new PreviewWindow(bitmap, 0);
                    
                    previewWin.ImageUpdated += (s, ev) =>
                    {
                        try
                        {
                            ScreenCaptureUtility.SaveImageToFile(ev.NewImage, _item.FilePath);
                            LoadItem(); // Reload changes
                        }
                        catch (Exception ex)
                        {
                            CustomMessageBox.Show($"{LocalizationManager.GetString("ErrSaveImage")}{ex.Message}", LocalizationManager.GetString("Error"));
                        }
                    };
                    
                    previewWin.Show();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show($"{LocalizationManager.GetString("ErrOpenEditor")}{ex.Message}", LocalizationManager.GetString("Error"));
                }
            }
        }

        private async void BtnPreviewNote_Click(object sender, RoutedEventArgs e)
        {
             if (System.IO.File.Exists(_item.FilePath))
            {
                try
                {
                    BitmapSource? image = ImgPreview.Source as BitmapSource;
                    if (image == null)
                    {
                        image = await Utilities.ThumbnailManager.LoadThumbnailAsync(_item.FilePath, 0);
                    }

                    if (image == null) return;

                    if (!NoteLockCheckWindow.EnsureUnlocked(Settings.Load(), this)) return;

                    // 노트 생성 윈도우 직접 호출
                    var noteWin = new NoteInputWindow(image, _item.SourceApp, _item.SourceTitle);
                    noteWin.Show();
                    CustomMessageBox.Show(LocalizationManager.GetString("NoteCreated") ?? "새 노트가 생성되었습니다.", LocalizationManager.GetString("Notice"));
                    // 창 닫기 (선택사항)
                    this.Close();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show($"{LocalizationManager.GetString("ErrOpenNoteInput")}{ex.Message}", LocalizationManager.GetString("Error"));
                }
            }
        }

        private async void BtnPreviewPin_Click(object sender, RoutedEventArgs e)
        {
            if (System.IO.File.Exists(_item.FilePath))
            {
                try
                {
                    BitmapSource? image = ImgPreview.Source as BitmapSource;
                    if (image == null)
                    {
                        image = await Utilities.ThumbnailManager.LoadThumbnailAsync(_item.FilePath, 0);
                    }
                    
                    if (image == null) return;
                    
                    var pinnedWindow = new PinnedImageWindow(image);
                    pinnedWindow.Show();
                    this.Close();
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show(LocalizationManager.GetString("ErrPinImage") + ex.Message, LocalizationManager.GetString("Error"));
                }
            }
        }

         private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(_item.FilePath))
            {
                try
                {
                    string argument = "/select, \"" + _item.FilePath + "\"";
                    System.Diagnostics.Process.Start("explorer.exe", argument);
                }
                catch (Exception ex)
                {
                    CustomMessageBox.Show($"{LocalizationManager.GetString("ErrOpenFolder")}{ex.Message}", LocalizationManager.GetString("Error"));
                }
            }
        }
        private void ImageGridArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (_item != null && System.IO.File.Exists(_item.FilePath))
            {
                // 미디어 확인
                bool isMedia = _item.FilePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) || 
                               _item.FilePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

                if (isMedia)
                {
                    try 
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_item.FilePath) { UseShellExecute = true });
                    }
                    catch { }
                }
                else
                {
                    try
                    {
                        // 이미지 뷰어 호출
                        var viewer = new ImageViewerWindow(_item.FilePath);
                        viewer.Owner = this;
                        viewer.Show();
                        viewer.Activate();
                    }
                    catch { }
                }
            }
        }
    }
}
