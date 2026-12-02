using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.IO;
using CatchCapture.Utilities;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Linq;
using System.Collections.Generic;
using CatchCapture.Models;
using Microsoft.Data.Sqlite;

namespace CatchCapture
{
    public partial class NoteInputWindow : Window
    {
        private BitmapSource? _capturedImage;
        private string? _sourceApp;
        private string? _sourceUrl;
        private List<AttachmentItem> _attachments = new List<AttachmentItem>();
        private List<AttachmentItem> _deletedAttachments = new List<AttachmentItem>();
        
        // For Edit Mode
        private long? _editingNoteId = null;
        public bool IsEditMode => _isEditMode;
        private bool _isEditMode => _editingNoteId.HasValue;
        public long? LastSavedNoteId { get; private set; }

        private System.Windows.Threading.DispatcherTimer? _autoSaveTimer;

        public class AttachmentItem
        {
            public string? FullPath { get; set; } // Local path for new files
            public string DisplayName { get; set; } = "";
            public bool IsExisting { get; set; }
            public long? AttachmentId { get; set; }
            public string? FilePath { get; set; } // DB filename for existing files
        }

        // Constructor for New Note (Capture or Empty)
        public NoteInputWindow(BitmapSource? image, string? sourceApp = null, string? sourceUrl = null, string? attachFilePath = null)
        {
            InitializeComponent();
            WindowHelper.FixMaximizedWindow(this);
            _capturedImage = image;
            _sourceApp = sourceApp;
            _sourceUrl = sourceUrl;
            
            LoadCategories();
            LoadCategories();
            // UpdateUIForMode call removed, handled in UpdateUIText

            // Display source metadata
            string sourceDisplayName = _sourceApp ?? CatchCapture.Resources.LocalizationManager.GetString("Unknown");
            if (!string.IsNullOrEmpty(_sourceUrl)) sourceDisplayName += $" - {_sourceUrl}";
            TxtSourceInfo.Text = sourceDisplayName;

            // If file path is provided, check if it's a media file
            if (!string.IsNullOrEmpty(attachFilePath) && File.Exists(attachFilePath))
            {
                string ext = Path.GetExtension(attachFilePath).ToLower();
                if (ext == ".mp4" || ext == ".mp3" || ext == ".gif")
                {
                    // 미디어 파일은 에디터에 직접 삽입 (Loaded 이벤트에서 처리)
                    this.Loaded += (s, e) =>
                    {
                        Editor.InsertMediaFile(attachFilePath, _capturedImage);
                        Editor.Focus();
                    };
                }
                else
                {
                    // 일반 파일은 첨부파일로 추가
                    AddAttachment(attachFilePath);
                }
            }
            else
            {
                this.Loaded += NoteInputWindow_Loaded;
            }
            
            this.MouseDown += (s, e) => { 
                if (e.LeftButton == MouseButtonState.Pressed && e.ClickCount == 1) DragMove(); 
                else if (e.LeftButton == MouseButtonState.Pressed && e.ClickCount == 2) ToggleMaximize();
            };
            
            // Subscribe to capture request from editor
            Editor.CaptureRequested += OnEditorCaptureRequested;
            Editor.OcrRequested += OnEditorOcrRequested;
            LoadWindowState();
            UpdateUIText();
            CatchCapture.Resources.LocalizationManager.LanguageChanged += OnLanguageChanged;

            InitializeDrafts();
        }

        // Constructor for Edit Note
        public NoteInputWindow(long noteId)
        {
            InitializeComponent();
            WindowHelper.FixMaximizedWindow(this);
            _editingNoteId = noteId;
            
            LoadCategories();
            // UpdateUIForMode call removed, handled in UpdateUIText
            
            this.Loaded += (s, e) => LoadNoteData(noteId);
            this.MouseDown += (s, e) => { 
                try {
                    if (e.LeftButton == MouseButtonState.Pressed && e.ClickCount == 1) DragMove(); 
                    else if (e.LeftButton == MouseButtonState.Pressed && e.ClickCount == 2) ToggleMaximize();
                } catch { }
            };
            
            // Subscribe to capture request from editor
            Editor.CaptureRequested += OnEditorCaptureRequested;
            Editor.OcrRequested += OnEditorOcrRequested;
            LoadWindowState();
            UpdateUIText();
            CatchCapture.Resources.LocalizationManager.LanguageChanged += OnLanguageChanged;

            InitializeDrafts();
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(UpdateUIText));
        }

        protected override void OnClosed(EventArgs e)
        {
            CatchCapture.Resources.LocalizationManager.LanguageChanged -= OnLanguageChanged;
            try { _autoSaveTimer?.Stop(); } catch { }
            base.OnClosed(e);
            SaveWindowState();
        }

        private void LoadWindowState()
        {
            try
            {
                var settings = Settings.Load();
                
                // Restore window size
                if (settings.NoteInputWidth > 0)
                    this.Width = settings.NoteInputWidth;
                if (settings.NoteInputHeight > 0)
                    this.Height = settings.NoteInputHeight;

                DisplayCoordinateHelper.FitWindowToMonitorWorkArea(this, 0.94, 0.94);
                
                // Restore window position
                /* [Fix] Disabled to always center on primary screen
                if (settings.NoteInputLeft > -9999 && settings.NoteInputTop > -9999)
                {
                    this.Left = settings.NoteInputLeft;
                    this.Top = settings.NoteInputTop;
                }
                */
                // Restore WindowState
                if (!string.IsNullOrEmpty(settings.NoteInputWindowState))
                {
                    if (settings.NoteInputWindowState == "Maximized")
                        this.WindowState = WindowState.Maximized;
                    else
                        this.WindowState = WindowState.Normal;
                }
            }
            catch { /* Ignore errors, use defaults */ }
        }

        private void SaveWindowState()
        {
            try
            {
                var settings = Settings.Load();
                
                // Save window size (only if not maximized)
                if (this.WindowState == WindowState.Normal)
                {
                    settings.NoteInputWidth = this.ActualWidth;
                    settings.NoteInputHeight = this.ActualHeight;
                    // [Fix] Disabled to always center on primary screen
                    // settings.NoteInputLeft = this.Left;
                    // settings.NoteInputTop = this.Top;
                }

                // Save WindowState
                settings.NoteInputWindowState = this.WindowState == WindowState.Maximized ? "Maximized" : "Normal";
                
                settings.Save();
            }
            catch { /* Ignore save errors */ }
        }

        private void NoteInputWindow_StateChanged(object? sender, EventArgs e)
        {
            if (this.WindowState == WindowState.Maximized)
            {
                PathMaximize.Data = System.Windows.Media.Geometry.Parse("M4,8H8V4H20V16H16V20H4V8M16,8V14H18V6H10V8H16M6,10V18H14V10H6Z");
                BtnMaximize.ToolTip = CatchCapture.Resources.LocalizationManager.GetString("Restore");
            }
            else
            {
                PathMaximize.Data = System.Windows.Media.Geometry.Parse("M4,4H20V20H4V4M6,8V18H18V8H6Z");
                BtnMaximize.ToolTip = CatchCapture.Resources.LocalizationManager.GetString("Maximize");
            }
        }

        private void ToggleMaximize()
        {
            this.WindowState = (this.WindowState == WindowState.Maximized) ? WindowState.Normal : WindowState.Maximized;
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e)
        {
            this.WindowState = WindowState.Minimized;
        }

        private void BtnMaximize_Click(object sender, RoutedEventArgs e)
        {
            ToggleMaximize();
        }



        private void UpdateUIText()
        {
            this.Title = CatchCapture.Resources.LocalizationManager.GetString("NoteInputTitle") ?? "";
            
            // Common
            if (BtnClose != null) BtnClose.ToolTip = CatchCapture.Resources.LocalizationManager.GetString("Close");
            if (BtnMinimize != null) BtnMinimize.ToolTip = CatchCapture.Resources.LocalizationManager.GetString("Minimize");
            if (BtnMaximize != null) 
            {
               BtnMaximize.ToolTip = this.WindowState == WindowState.Maximized 
                   ? CatchCapture.Resources.LocalizationManager.GetString("Restore") 
                   : CatchCapture.Resources.LocalizationManager.GetString("Maximize");
            }
            if (BtnManageCategories != null) BtnManageCategories.ToolTip = CatchCapture.Resources.LocalizationManager.GetString("ManageCategories");
            
            if (TxtTitlePlaceholder != null) TxtTitlePlaceholder.Text = CatchCapture.Resources.LocalizationManager.GetString("TitlePlaceholder");
            if (TxtTagsLabel != null) TxtTagsLabel.Text = CatchCapture.Resources.LocalizationManager.GetString("Tags");
            if (TxtTagsPlaceholder != null) TxtTagsPlaceholder.Text = CatchCapture.Resources.LocalizationManager.GetString("TagsPlaceholder");
            
            if (TxtLinkLabel != null) TxtLinkLabel.Text = CatchCapture.Resources.LocalizationManager.GetString("Link");
            if (TxtLinkPlaceholder != null) TxtLinkPlaceholder.Text = CatchCapture.Resources.LocalizationManager.GetString("LinkPlaceholder");
            
            if (TxtFilesLabel != null) TxtFilesLabel.Text = CatchCapture.Resources.LocalizationManager.GetString("FileAttachment");
            if (TxtFileAttachGuide != null) TxtFileAttachGuide.Text = CatchCapture.Resources.LocalizationManager.GetString("FileAttachmentGuide");
            
            if (BtnCancel != null) BtnCancel.Content = CatchCapture.Resources.LocalizationManager.GetString("BtnCancel");

            if (BtnSaveDraft != null) BtnSaveDraft.ToolTip = CatchCapture.Resources.LocalizationManager.GetString("SaveDraft");
            if (TxtDraftsLabel != null) TxtDraftsLabel.Text = CatchCapture.Resources.LocalizationManager.GetString("Drafts");

            // Mode specific
            if (_isEditMode)
            {
                if (TxtHeaderTitle != null) TxtHeaderTitle.Text = CatchCapture.Resources.LocalizationManager.GetString("EditNote");
                if (BtnSave != null) BtnSave.Content = CatchCapture.Resources.LocalizationManager.GetString("FinishEdit");
            }
            else
            {
                if (TxtHeaderTitle != null) TxtHeaderTitle.Text = CatchCapture.Resources.LocalizationManager.GetString("WriteNote");
                if (BtnSave != null) BtnSave.Content = CatchCapture.Resources.LocalizationManager.GetString("FinishWrite");
            }

            LoadCategories();
        }

        private void LoadCategories()
        {
            var selectedId = (CboCategory.SelectedItem as Category)?.Id;
            var categories = DatabaseManager.Instance.GetAllCategories();
            
            // Localize Default Categories
            foreach (var cat in categories)
            {
                if (cat.Id == 1 || cat.Name == "기본")
                    cat.Name = CatchCapture.Resources.LocalizationManager.GetString("DefaultCategory") ?? "기본";
                else if (cat.Name == "커뮤니티")
                    cat.Name = CatchCapture.Resources.LocalizationManager.GetString("CommunityCategory") ?? "커뮤니티";
                else if (cat.Name == "업무")
                    cat.Name = CatchCapture.Resources.LocalizationManager.GetString("WorkCategory") ?? "업무";
            }

            CboCategory.ItemsSource = categories;

            // Restore selection
            if (selectedId.HasValue)
            {
                foreach (Category cat in CboCategory.Items)
                {
                    if (cat.Id == selectedId.Value)
                    {
                        CboCategory.SelectedItem = cat;
                        break;
                    }
                }
            }
            
            if (CboCategory.SelectedIndex == -1 && CboCategory.Items.Count > 0)
            {
                CboCategory.SelectedIndex = 0;
            }
        }

        private void LoadNoteData(long noteId)
        {
            try
            {
                using (var connection = new SqliteConnection($"Data Source={DatabaseManager.Instance.DbFilePath}"))
                {
                    connection.Open();
                    
                    // 1. Load Note Info
                    // 1. Load Note Info
                    string sql = "SELECT Title, Content, SourceApp, SourceUrl, CategoryId, ContentXaml FROM Notes WHERE Id = $id";
                    using (var command = new SqliteCommand(sql, connection))
                    {
                        command.Parameters.AddWithValue("$id", noteId);
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                TxtTitle.Text = reader.IsDBNull(0) ? "" : reader.GetString(0);
                                string content = reader.IsDBNull(1) ? "" : reader.GetString(1);
                                string contentXaml = reader.IsDBNull(5) ? "" : reader.GetString(5);

                                // Load all images for this note from DB (for manual fallback and image list)
                                var imageFiles = new List<string>();
                                string imgSql = "SELECT FilePath FROM NoteImages WHERE NoteId = $imgNoteId ORDER BY OrderIndex ASC";
                                string imgDir = DatabaseManager.Instance.GetImageFolderPath();
                                using (var imgCmd = new SqliteCommand(imgSql, connection))
                                {
                                    imgCmd.Parameters.AddWithValue("$imgNoteId", noteId);
                                    using (var imgReader = imgCmd.ExecuteReader())
                                    {
                                        while (imgReader.Read())
                                        {
                                            string fileName = imgReader.GetString(0);
                                            string fullPath = Path.Combine(imgDir, fileName);
                                            if (File.Exists(fullPath))
                                                imageFiles.Add(fullPath);
                                        }
                                    }
                                }

                                // Use XAML if available to preserve EXACT interleaved order
                                if (!string.IsNullOrEmpty(contentXaml))
                                {
                                    Editor.SetXaml(contentXaml);
                                }
                                else
                                {
                                    // Manual Fallback (Legacy)
                                    Editor.Document.Blocks.Clear();
                                    
                                    // Grouping Logic (as before, since we don't know the exact order for legacy notes)
                                    if (imageFiles.Count > 0)
                                    {
                                        try
                                        {
                                            var bitmap = new BitmapImage();
                                            bitmap.BeginInit();
                                            bitmap.UriSource = new Uri(imageFiles[0]);
                                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                                            bitmap.EndInit();
                                            bitmap.Freeze();
                                            Editor.InsertImage(bitmap);
                                        }
                                        catch { }
                                    }
                                    
                                    if (!string.IsNullOrEmpty(content))
                                    {
                                        Editor.Document.Blocks.Add(new Paragraph(new Run(content)));
                                    }
                                    
                                    for (int i = 1; i < imageFiles.Count; i++)
                                    {
                                        try
                                        {
                                            var bitmap = new BitmapImage();
                                            bitmap.BeginInit();
                                            bitmap.UriSource = new Uri(imageFiles[i]);
                                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                                            bitmap.EndInit();
                                            bitmap.Freeze();
                                            Editor.InsertImage(bitmap);
                                        }
                                        catch { }
                                    }
                                }

                                _sourceApp = reader.IsDBNull(2) ? null : reader.GetString(2);
                                _sourceUrl = reader.IsDBNull(3) ? null : reader.GetString(3);
                                long catId = reader.GetInt64(4);

                                // Select Category
                                foreach (Category cat in CboCategory.Items)
                                {
                                    if (cat.Id == catId)
                                    {
                                        CboCategory.SelectedItem = cat;
                                        break;
                                    }
                                }
                                
                                // Update source info UI
                                string sourceDisplayName = _sourceApp ?? CatchCapture.Resources.LocalizationManager.GetString("Unknown");
                                if (!string.IsNullOrEmpty(_sourceUrl)) sourceDisplayName += $" - {_sourceUrl}";
                                TxtSourceInfo.Text = _sourceUrl ?? ""; 
                            }
                        }
                    }

                    // 2. Load Tags
                    string tagSql = @"
                        SELECT t.Name FROM Tags t
                        JOIN NoteTags nt ON t.Id = nt.TagId
                        WHERE nt.NoteId = $id";
                    using (var command = new SqliteCommand(tagSql, connection))
                    {
                        command.Parameters.AddWithValue("$id", noteId);
                        using (var reader = command.ExecuteReader())
                        {
                            var tags = new List<string>();
                            while (reader.Read())
                            {
                                tags.Add(reader.GetString(0));
                            }
                            TxtTags.Text = string.Join(", ", tags);
                        }
                    }

                    // 3. Load Attachments
                    string attachSql = "SELECT Id, FilePath, OriginalName FROM NoteAttachments WHERE NoteId = $id";
                    using (var command = new SqliteCommand(attachSql, connection))
                    {
                        command.Parameters.AddWithValue("$id", noteId);
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var item = new AttachmentItem
                                {
                                    AttachmentId = reader.GetInt64(0),
                                    FilePath = reader.GetString(1),
                                    DisplayName = reader.GetString(2),
                                    IsExisting = true
                                };
                                _attachments.Add(item);
                            }
                            RefreshAttachmentList();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("ErrReadNote") + " " + ex.Message, CatchCapture.Resources.LocalizationManager.GetString("Error"));
            }
        }

        private void RefreshAttachmentList()
        {
            LstAttachments.ItemsSource = null;
            LstAttachments.ItemsSource = _attachments;
        }

        private void BtnRemoveAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.DataContext is AttachmentItem item)
            {
                if (item.IsExisting) _deletedAttachments.Add(item);
                _attachments.Remove(item);
                RefreshAttachmentList();
            }
        }

        private void BtnManageCategories_Click(object sender, RoutedEventArgs e)
        {
            var manageWin = new CategoryManagementWindow();
            manageWin.Owner = this;
            manageWin.ShowDialog();
            LoadCategories();
        }

        private void NoteInputWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_isEditMode && _capturedImage != null)
            {
                Editor.InitializeWithImage(_capturedImage);
                Editor.Focus(); 
            }
        }

        private void BtnAddFile_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = CatchCapture.Resources.LocalizationManager.GetString("SelectAttachFiles"),
                Multiselect = true
            };

            if (dialog.ShowDialog() == true)
            {
                foreach (string fullPath in dialog.FileNames)
                {
                    AddAttachment(fullPath, false);
                }
                RefreshAttachmentList();
            }
        }

        public void AddAttachment(string fullPath, bool refresh = true)
        {
            if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return;

            // Check if already added
            if (_attachments.Any(a => a.FullPath == fullPath)) return;

            var item = new AttachmentItem
            {
                FullPath = fullPath,
                DisplayName = Path.GetFileName(fullPath),
                IsExisting = false
            };
            _attachments.Add(item);
            if (refresh) RefreshAttachmentList();
        }

        private void BtnAddFile_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files != null)
                {
                    bool added = false;
                    foreach (string fullPath in files)
                    {
                        if (File.Exists(fullPath))
                        {
                            AddAttachment(fullPath, false);
                            added = true;
                        }
                    }
                    if (added) RefreshAttachmentList();
                }
            }
        }

        public void AppendImage(BitmapSource image)
        {
            if (image == null) return;
            Editor.InsertCapturedImageAtEnd(image);
            Editor.Focus();
        }

        public void AppendMediaFile(string filePath, BitmapSource? thumbnail = null)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return;
            
            string ext = Path.GetExtension(filePath).ToLower();
            if (ext == ".mp4" || ext == ".mp3" || ext == ".gif")
            {
                Editor.MoveCaretToEnd();
                Editor.InsertMediaFile(filePath, thumbnail);
            }
            else
            {
                AddAttachment(filePath);
            }
            Editor.Focus();
        }

        private void OnEditorCaptureRequested()
        {
            // Get MainWindow reference
            var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
            if (mainWindow == null)
            {
                CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("ErrMainWinNotFound"), CatchCapture.Resources.LocalizationManager.GetString("Error"));
                return;
            }

            // Check if NoteExplorerWindow is open and visible
            var explorer = NoteExplorerWindow.Instance;
            bool wasExplorerVisible = explorer != null && explorer.IsVisible;
            var previousExplorerState = explorer?.WindowState ?? WindowState.Normal;

            if (wasExplorerVisible && explorer != null)
            {
                explorer.Hide();
            }

            // Minimize instead of Hide to preserve dialog context
            var previousState = this.WindowState;
            this.WindowState = WindowState.Minimized;

            // Trigger capture via MainWindow (bypasses instant edit mode)
            mainWindow.TriggerCaptureForNote((capturedImage) =>
            {
                // This callback runs after capture completes (or is cancelled)
                Dispatcher.Invoke(() =>
                {
                    // Restore NoteExplorerWindow if it was visible
                    if (wasExplorerVisible && explorer != null)
                    {
                        explorer.Show();
                        explorer.WindowState = previousExplorerState;
                    }

                    // Restore window state
                    this.WindowState = previousState;
                    this.Activate();
                    this.Focus();

                    if (capturedImage != null)
                    {
                        // Insert captured image into editor
                        Editor.InsertCapturedImage(capturedImage);
                        Editor.Focus();
                    }
                });
            });
        }

        private void OnEditorOcrRequested()
        {
            // Get MainWindow reference
            var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
            if (mainWindow == null)
            {
                CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("ErrMainWinNotFound"), CatchCapture.Resources.LocalizationManager.GetString("Error"));
                return;
            }

            // Check if NoteExplorerWindow is open and visible
            var explorer = NoteExplorerWindow.Instance;
            bool wasExplorerVisible = explorer != null && explorer.IsVisible;
            var previousExplorerState = explorer?.WindowState ?? WindowState.Normal;

            if (wasExplorerVisible && explorer != null)
            {
                explorer.Hide();
            }

            // Minimize instead of Hide to preserve dialog context
            var previousState = this.WindowState;
            // Hide immediately
            this.Hide(); 

            // Trigger OCR via MainWindow (bypasses instant edit mode, shows result window)
            // Add slight delay to ensure window is fully hidden (preventing ghosting in capture)
            Task.Delay(300).ContinueWith(_ => Dispatcher.Invoke(() => 
            {
                mainWindow.TriggerOcrForNote(() =>
                {
                    // This callback runs after OCR result window closes (or is cancelled)
                    Dispatcher.Invoke(() =>
                    {
                        // Restore NoteExplorerWindow if it was visible
                        if (wasExplorerVisible && explorer != null)
                        {
                            explorer.Show();
                            explorer.WindowState = previousExplorerState;
                        }

                        // Restore self
                        this.Show();
                        this.WindowState = previousState;
                        this.Activate();
                        this.Focus();
                    });
                });
            }));
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void ImgPreview_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // Preview logic 
        }

        private async void BtnSave_Click(object sender, RoutedEventArgs e)
        {
            // 저장 전 편집 권한(Lock) 획득 시도
            // 실패하더라도 로컬 저장은 진행되며, 종료 시 강제 백업 로직이 작동함.
            try { DatabaseManager.Instance.TakeOwnership(forceReload: false); } catch { }

            Editor.HideAllSliders();
            var imagesInEditor = Editor.GetAllImages();
            
            if (imagesInEditor.Count == 0 && _capturedImage == null && string.IsNullOrWhiteSpace(TxtTitle.Text) && string.IsNullOrWhiteSpace(Editor.GetPlainText()))
            {
                 CatchCapture.CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("NoContentToSave"), CatchCapture.Resources.LocalizationManager.GetString("Notice"));
                 return;
            }

            try
            {
                string title = TxtTitle.Text ?? "";
                
                if (string.IsNullOrWhiteSpace(title))
                {
                    string fullText = Editor.GetPlainText();
                    if (!string.IsNullOrEmpty(fullText))
                    {
                        using (var reader = new StringReader(fullText))
                        {
                            string? line;
                            while ((line = reader.ReadLine()) != null)
                            {
                                bool hasMedia = line.Contains("\uFFFC");
                                string cleaned = line.Replace("\uFFFC", "").Replace("\u200B", "").Trim();
                                
                                if (!string.IsNullOrEmpty(cleaned))
                                {
                                    title = cleaned;
                                    if (title.Length > 50) title = title.Substring(0, 50).Trim() + "...";
                                    break;
                                }
                                else if (!hasMedia) break;
                            }
                        }
                    }
                }
                
                if (string.IsNullOrWhiteSpace(title)) title = CatchCapture.Resources.LocalizationManager.GetString("Untitled");

                GridLoading.Visibility = Visibility.Visible;
                BtnSave.IsEnabled = false;

                // [Fix] Hide all image sliders before serializing XAML
                Editor.HideAllSliders();

                // [Fix] Save in-memory images to files BEFORE serializing XAML
                // This ensures XAML contains valid file paths and maintains interleaved text-image order
                try
                {
                    string imgDir = DatabaseManager.Instance.GetImageFolderPath();
                    Editor.PrepareImagesForSave(imgDir);
                }
                catch (Exception ex)
                {
                     Console.WriteLine($"PrepareImagesForSave Error: {ex.Message}");
                }

                var request = new SaveNoteRequest
                {
                    Id = _editingNoteId,
                    Title = title,
                    Content = Editor.GetPlainText() ?? "",
                    ContentXaml = Editor.GetXaml() ?? "",
                    Tags = TxtTags.Text ?? "",
                    CategoryId = CboCategory.SelectedValue is long catId ? catId : 1,
                    SourceApp = _sourceApp,
                    SourceUrl = _sourceUrl,
                    // [Fix] Do NOT pass images here - they are already saved by PrepareImagesForSave
                    // and their paths are embedded in ContentXaml. This prevents duplicate files.
                    Images = new List<BitmapSource>()
                };

                // Add existing, new, and deleted attachments
                foreach (var att in _attachments)
                {
                    request.Attachments.Add(new NoteAttachmentRequest
                    {
                        Id = att.AttachmentId,
                        FullPath = att.FullPath,
                        DisplayName = att.DisplayName,
                        IsExisting = att.IsExisting,
                        IsDeleted = false
                    });
                }
                foreach (var att in _deletedAttachments)
                {
                    request.Attachments.Add(new NoteAttachmentRequest
                    {
                        Id = att.AttachmentId,
                        DisplayName = att.DisplayName,
                        IsExisting = true,
                        IsDeleted = true
                    });
                }

                long targetNoteId = await DatabaseManager.Instance.SaveNoteAsync(request);
                LastSavedNoteId = targetNoteId;

                // UI Cleanup after save
                GridLoading.Visibility = Visibility.Collapsed;

                if (_isEditMode)
                    CatchCapture.CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("NoteEditSuccess"), CatchCapture.Resources.LocalizationManager.GetString("Notice"), MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    CatchCapture.CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("NoteSaveSuccess"), CatchCapture.Resources.LocalizationManager.GetString("Notice"), MessageBoxButton.OK, MessageBoxImage.Information);

                // Navigation Logic
                if (!_isEditMode && !(this.Owner is NoteExplorerWindow))
                {
                    var mainWindow = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();
                    if (mainWindow != null) mainWindow.WindowState = WindowState.Minimized;
                }

                if (CatchCapture.NoteExplorerWindow.Instance != null && CatchCapture.NoteExplorerWindow.Instance.IsLoaded)
                {
                    CatchCapture.NoteExplorerWindow.Instance.WindowState = WindowState.Normal;
                    CatchCapture.NoteExplorerWindow.Instance.Activate();
                    _ = CatchCapture.NoteExplorerWindow.Instance.RefreshNotes(targetNoteId);
                }
                else
                {
                    new CatchCapture.NoteExplorerWindow(targetNoteId).Show();
                }

                // [중요] 저장 후 즉시 백그라운드 동기화 수행 (종료 시 백업 실패 방지)
                // true = Live Backup (연결 끊지 않음)
                _ = Task.Run(() => 
                {
                    CatchCapture.Utilities.DatabaseManager.Instance.SyncToCloud(true);
                    // [핵심] 저장이 끝났으면 즉시 Lock을 해제하여 다른 사람이 쓸 수게 '양보'함 (치고 빠지기)
                    CatchCapture.Utilities.DatabaseManager.Instance.RemoveLock(); 
                });

                try { this.DialogResult = true; } catch { }
                this.Close();
            }
            catch (Exception ex)
            {
                GridLoading.Visibility = Visibility.Collapsed;
                BtnSave.IsEnabled = true;
                CatchCapture.CustomMessageBox.Show(CatchCapture.Resources.LocalizationManager.GetString("ErrSaveNote") + " " + ex.Message, CatchCapture.Resources.LocalizationManager.GetString("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void InitializeDrafts()
        {
            UpdateDraftCountUI();

            _autoSaveTimer = new System.Windows.Threading.DispatcherTimer();
            _autoSaveTimer.Interval = TimeSpan.FromSeconds(30);
            _autoSaveTimer.Tick += (s, e) => SaveDraft();
            _autoSaveTimer.Start();
        }

        private void UpdateDraftCountUI()
        {
            if (Dispatcher.HasShutdownStarted) return;

            if (CheckAccess())
            {
                TxtDraftCount.Text = DraftManager.GetDraftCount().ToString();
            }
            else
            {
                Dispatcher.BeginInvoke(UpdateDraftCountUI);
            }
        }

        private void SaveDraft()
        {
            try
            {
                if (Dispatcher.HasShutdownStarted) return;

                void CollectAndSave()
                {
                    if (!IsLoaded || !HasMeaningfulContent()) return;

                    var data = new DraftData
                    {
                        OriginalNoteId = _editingNoteId,
                        Title = TxtTitle.Text,
                        Tags = TxtTags.Text,
                        CategoryId = (long)(CboCategory.SelectedValue ?? 1L),
                        ContentXaml = Editor.GetXaml()
                    };

                    Task.Run(() =>
                    {
                        DraftManager.SaveDraft(data);
                        UpdateDraftCountUI();
                    });
                }

                // UI 스레드에서 데이터 안전하게 긁어오기
                if (CheckAccess())
                {
                    CollectAndSave();
                }
                else
                {
                    Dispatcher.BeginInvoke((Action)CollectAndSave);
                }
            }
            catch { }
        }

        private void BtnSaveDraft_Click(object sender, RoutedEventArgs e)
        {
            SaveDraft();
            // 효과: 아이콘 잠시 밝게 하거나 툴팁 변경 가능 (일단 저장만)
        }

        private void BtnDrafts_Click(object sender, RoutedEventArgs e)
        {
            var draftWin = new DraftListWindow();
            draftWin.Owner = this;
            if (draftWin.ShowDialog() == true && draftWin.SelectedDraft != null)
            {
                RestoreDraft(draftWin.SelectedDraft);
            }
            UpdateDraftCountUI();
        }

        private void RestoreDraft(DraftData draft)
        {
            var result = CustomMessageBox.Show(
                CatchCapture.Resources.LocalizationManager.GetString("ConfirmRestore") ?? "복구하시겠습니까?",
                CatchCapture.Resources.LocalizationManager.GetString("Drafts") ?? "임시저장",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                TxtTitle.Text = draft.Title;
                TxtTags.Text = draft.Tags;

                // 카테고리 선택
                foreach (Category cat in CboCategory.Items)
                {
                    if (cat.Id == draft.CategoryId)
                    {
                        CboCategory.SelectedItem = cat;
                        break;
                    }
                }

                if (!string.IsNullOrEmpty(draft.ContentXaml))
                {
                    Editor.SetXaml(draft.ContentXaml);
                    Editor.Focus();
                }
            }
        }

        private bool HasMeaningfulContent()
        {
            if (!string.IsNullOrWhiteSpace(TxtTitle.Text)) return true;
            if (_attachments.Count > 0) return true;
            if (Editor.GetAllImages().Count > 0) return true;

            string bodyText = Editor.GetPlainText() ?? "";
            string cleanBody = bodyText
                .Replace("\r", "")
                .Replace("\n", "")
                .Replace("\t", "")
                .Replace(" ", "")
                .Replace("\u200B", "")
                .Replace("\uFFFC", "");

            return !string.IsNullOrEmpty(cleanBody);
        }
    }
}
