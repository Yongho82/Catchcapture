using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows;

namespace CatchCapture.Recording
{
    /// <summary>
    /// FFmpeg 실행 파일(CLI) 다운로더
    /// </summary>
    public static class FFmpegDownloader
    {
        // 다운로드 URL 목록 (고정 릴리즈 버전)
        private static readonly string[] DownloadUrls = new[] 
        {
            "https://github.com/GyanD/codexffmpeg/releases/download/7.1/ffmpeg-7.1-essentials_build.zip"
        };

        private static bool IsPackagedApp()
        {
            try
            {
                _ = Windows.ApplicationModel.Package.Current.Id;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsValidWindowsExecutable(string filePath)
        {
            try
            {
                var info = new FileInfo(filePath);
                if (!info.Exists || info.Length < 1024) return false;
                using var fs = File.OpenRead(filePath);
                Span<byte> header = stackalloc byte[2];
                return fs.Read(header) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
            }
            catch
            {
                return false;
            }
        }
        
        /// <summary>
        /// FFmpeg 실행 파일 경로 가져오기 (설치된 경우)
        /// </summary>
        public static string GetFFmpegPath()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            System.Diagnostics.Debug.WriteLine($"[FFmpeg] BaseDirectory: {baseDir}");
            
            // 1. 실행 파일과 같은 폴더 확인
            if (CheckExeInPath(baseDir)) 
            {
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in BaseDirectory");
                return Path.Combine(baseDir, "ffmpeg.exe");
            }
            
            // 2. Resources 폴더 확인 (패키징된 경우)
            string resourcesDir = Path.Combine(baseDir, "Resources");
            if (CheckExeInPath(resourcesDir)) 
            {
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in Resources folder");
                return Path.Combine(resourcesDir, "ffmpeg.exe");
            }
            
            // 3. CatchCapture 하위 폴더 확인 (MSIX 패키지 구조)
            string catchCaptureDir = Path.Combine(baseDir, "CatchCapture");
            if (CheckExeInPath(catchCaptureDir)) 
            {
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in CatchCapture subfolder");
                return Path.Combine(catchCaptureDir, "ffmpeg.exe");
            }
            
            // 4. MSIX 패키지 설치 경로 확인 (Windows.ApplicationModel.Package API)
            try
            {
                var packagePath = Windows.ApplicationModel.Package.Current.InstalledLocation.Path;
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Package InstalledLocation: {packagePath}");
                
                // 패키지 루트
                if (CheckExeInPath(packagePath))
                {
                    System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in Package root");
                    return Path.Combine(packagePath, "ffmpeg.exe");
                }
                
                // 패키지/Resources
                string pkgResources = Path.Combine(packagePath, "Resources");
                if (CheckExeInPath(pkgResources))
                {
                    System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in Package/Resources");
                    return Path.Combine(pkgResources, "ffmpeg.exe");
                }
                
                // 패키지/CatchCapture
                string pkgCatchCapture = Path.Combine(packagePath, "CatchCapture");
                if (CheckExeInPath(pkgCatchCapture))
                {
                    System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in Package/CatchCapture");
                    return Path.Combine(pkgCatchCapture, "ffmpeg.exe");
                }
                
                // 패키지/CatchCapture/Resources (깊은 구조)
                string pkgCatchCaptureRes = Path.Combine(packagePath, "CatchCapture", "Resources");
                if (CheckExeInPath(pkgCatchCaptureRes))
                {
                    System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in Package/CatchCapture/Resources");
                    return Path.Combine(pkgCatchCaptureRes, "ffmpeg.exe");
                }
            }
            catch (Exception ex)
            {
                // 패키지가 아닌 일반 실행 환경에서는 이 API가 예외를 던짐
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Not running as packaged app: {ex.Message}");
            }
            
            // 5. AppData 폴더 확인 (다운로드된 경우)
            string appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatchCapture", "ffmpeg");
            if (CheckExeInPath(appDataDir)) 
            {
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Found in AppData");
                return Path.Combine(appDataDir, "ffmpeg.exe");
            }
            
            System.Diagnostics.Debug.WriteLine($"[FFmpeg] NOT FOUND anywhere!");
            return string.Empty;
        }
        
        private static bool CheckExeInPath(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path)) return false;
                if (!Directory.Exists(path)) return false;
                bool exists = File.Exists(Path.Combine(path, "ffmpeg.exe"));
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] Checking {path}: {(exists ? "EXISTS" : "not found")}");
                return exists;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FFmpeg] CheckExeInPath error for {path}: {ex.Message}");
                return false;
            }
        }
        
        public static bool IsFFmpegInstalled() => !string.IsNullOrEmpty(GetFFmpegPath());
        
        /// <summary>
        /// FFmpeg 다운로드 및 설치
        /// </summary>
        public static async Task<bool> DownloadFFmpegAsync(IProgress<int>? progress = null)
        {
            // Microsoft Store(MSIX) 패키지 앱에서는 내장 ffmpeg.exe를 사용하며 런타임 외부 바이너리 다운로드를 허용하지 않음
            if (IsPackagedApp())
            {
                System.Diagnostics.Debug.WriteLine("[FFmpeg] Skipping external download inside packaged MSIX environment.");
                return false;
            }

            string runId = Guid.NewGuid().ToString("N");
            string tempZip = Path.Combine(Path.GetTempPath(), $"ffmpeg_download_{runId}.zip");
            string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatchCapture", "ffmpeg");
            
            try 
            {
                // 권한 체크 및 디렉토리 생성
                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"설치 폴더 생성 실패: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }

            try
            {
                // URL 순차 시도
                foreach (var url in DownloadUrls)
                {
                    try
                    {
                        progress?.Report(0);

                        if (File.Exists(tempZip)) File.Delete(tempZip);

                        using (var client = new HttpClient())
                        {
                            client.Timeout = TimeSpan.FromMinutes(20);
                            client.DefaultRequestHeaders.Add("User-Agent", "CatchCapture");

                            using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                            response.EnsureSuccessStatusCode();

                            var totalBytes = response.Content.Headers.ContentLength ?? 0;
                            using var contentStream = await response.Content.ReadAsStreamAsync();
                            using var fileStream = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None);

                            var buffer = new byte[81920];
                            long totalRead = 0;
                            int bytesRead;

                            while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                            {
                                await fileStream.WriteAsync(buffer, 0, bytesRead);
                                totalRead += bytesRead;
                                if (totalBytes > 0)
                                {
                                    int percent = (int)((totalRead * 60) / totalBytes);
                                    progress?.Report(percent);
                                }
                            }
                        }

                        progress?.Report(65);

                        // Zip Slip 방지: 전체 압축 해제 대신 검증된 ffmpeg.exe 엔트리만 스트리밍 추출
                        string destPath = Path.Combine(targetDir, "ffmpeg.exe");
                        string tempExePath = destPath + $".{runId}.tmp";
                        bool found = false;

                        using (var archive = ZipFile.OpenRead(tempZip))
                        {
                            var exeEntry = archive.Entries.FirstOrDefault(e =>
                                !string.IsNullOrEmpty(e.Name) &&
                                e.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase));

                            if (exeEntry != null)
                            {
                                using var entryStream = exeEntry.Open();
                                using var outStream = new FileStream(tempExePath, FileMode.Create, FileAccess.Write, FileShare.None);
                                await entryStream.CopyToAsync(outStream);
                                found = true;
                            }
                        }

                        if (!found || !IsValidWindowsExecutable(tempExePath))
                        {
                            try { if (File.Exists(tempExePath)) File.Delete(tempExePath); } catch { }
                            throw new Exception("압축 파일 내에서 유효한 ffmpeg.exe를 찾을 수 없습니다.");
                        }

                        File.Move(tempExePath, destPath, overwrite: true);
                        progress?.Report(100);
                        return true;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[FFmpeg] Download failed for {url}: {ex.Message}");
                        continue;
                    }
                }
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { }
            }
            
            // 모든 URL 실패
            return false;
        }

        /// <summary>
        /// 수동 설치 (파일 직접 지정)
        /// </summary>
        public static bool ManualInstall(string sourcePath)
        {
            try
            {
                if (!File.Exists(sourcePath)) return false;
                if (!Path.GetExtension(sourcePath).Equals(".exe", StringComparison.OrdinalIgnoreCase) ||
                    !IsValidWindowsExecutable(sourcePath))
                {
                    CatchCapture.CustomMessageBox.Show("유효한 Windows 실행 파일(.exe)이 아닙니다.", "오류", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
                
                string targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CatchCapture", "ffmpeg");
                if (!Directory.Exists(targetDir)) Directory.CreateDirectory(targetDir);
                
                string destPath = Path.Combine(targetDir, "ffmpeg.exe");
                File.Copy(sourcePath, destPath, true);
                
                return true;
            }
            catch (Exception ex)
            {
                CatchCapture.CustomMessageBox.Show($"수동 설치 실패: {ex.Message}", "오류", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }
    }
}
