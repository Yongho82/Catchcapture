using System;
using System.IO;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CatchCapture.Utilities
{
    public static class GoogleSearchUtility
    {
        /// <summary>
        /// 이미지를 클립보드에 복사하고 구글 렌즈 페이지를 엽니다.
        /// (임의 창 오입력을 유발하는 전역 Ctrl+V 키보드 매크로를 사용하지 않습니다.)
        /// </summary>
        public static void SearchImage(BitmapSource image)
        {
            try
            {
                if (!ScreenCaptureUtility.CopyImageToClipboard(image)) return;

                double scale = 1.0;
                double maxSide = 400.0;
                if (image.PixelWidth > maxSide || image.PixelHeight > maxSide)
                {
                    scale = Math.Min(maxSide / image.PixelWidth, maxSide / image.PixelHeight);
                }
                var transformedBitmap = new TransformedBitmap(image, new ScaleTransform(scale, scale));
                var encoder = new JpegBitmapEncoder { QualityLevel = 70 };
                encoder.Frames.Add(BitmapFrame.Create(transformedBitmap));

                using var ms = new MemoryStream();
                encoder.Save(ms);
                string base64 = Convert.ToBase64String(ms.ToArray());
                string lensUrl = $"https://lens.google.com/upload?ep=gsbubb&hl=ko&re=df&st={DateTimeOffset.Now.ToUnixTimeMilliseconds()}#base64:{base64}";

                OpenUrlWithHtmlRedirect(lensUrl, "Google Lens");
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show($"검색 실행 실패: {ex.Message}", CatchCapture.Resources.LocalizationManager.GetString("Error"));
            }
        }

        /// <summary>
        /// 텍스트를 클립보드에 복사하고 구글 번역 페이지를 엽니다.
        /// </summary>
        public static void SearchTranslation(string text, string targetLang)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return;

                if (!ScreenCaptureUtility.CopyTextToClipboard(text)) return;

                string safeLang = Uri.EscapeDataString(targetLang ?? "en");
                string translateUrl = $"https://translate.google.com/?sl=auto&tl={safeLang}&text={Uri.EscapeDataString(text)}&op=translate";

                OpenUrlWithHtmlRedirect(translateUrl, "Google Translate");
            }
            catch (Exception ex)
            {
                CustomMessageBox.Show($"번역 실행 실패: {ex.Message}", CatchCapture.Resources.LocalizationManager.GetString("Error"));
            }
        }

        private static void OpenUrlWithHtmlRedirect(string url, string title)
        {
            try
            {
                string safeTitle = WebUtility.HtmlEncode(title);
                string jsonUrl = JsonSerializer.Serialize(url);
                string tempPath = Path.Combine(Path.GetTempPath(), $"catchcapture_search_{Guid.NewGuid():N}.html");
                string htmlContent = $@"<!DOCTYPE html><html><head><meta charset='utf-8'><title>{safeTitle}</title></head>
                <body><p>Redirecting...</p><script>window.location.href = {jsonUrl};</script></body></html>";
                File.WriteAllText(tempPath, htmlContent);

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = tempPath,
                    UseShellExecute = true
                });

                // 브라우저가 파일을 읽은 뒤 임시 HTML 자동 삭제
                _ = Task.Run(async () =>
                {
                    await Task.Delay(15000);
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                });
            }
            catch { }
        }
    }
}
