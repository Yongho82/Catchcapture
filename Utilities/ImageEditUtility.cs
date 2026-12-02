using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Globalization;
using System.Windows.Media.TextFormatting;

namespace CatchCapture.Utilities
{
    public static class ImageEditUtility
    {
        public static BitmapSource CropImage(BitmapSource source, Int32Rect rect)
        {
            CroppedBitmap croppedBitmap = new CroppedBitmap(source, rect);
            return croppedBitmap;
        }

        public static BitmapSource RotateImage(BitmapSource source)
        {
            // 90도 회전
            TransformedBitmap transformedBitmap = new TransformedBitmap(source, new RotateTransform(90));
            return transformedBitmap;
        }

        public static BitmapSource FlipImage(BitmapSource source, bool horizontal)
        {
            ScaleTransform transform;
            if (horizontal)
            {
                transform = new ScaleTransform(-1, 1, source.PixelWidth / 2.0, 0);
            }
            else
            {
                transform = new ScaleTransform(1, -1, 0, source.PixelHeight / 2.0);
            }

            TransformedBitmap transformedBitmap = new TransformedBitmap(source, transform);
            return transformedBitmap;
        }

        public static BitmapSource ApplyHighlight(BitmapSource source, System.Windows.Point[] points, System.Windows.Media.Color color, double thickness)
        {
            if (points == null || points.Length < 2)
                return source;

            // 렌더링을 위한 DrawingVisual 생성
            DrawingVisual drawingVisual = new DrawingVisual();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                // 원본 이미지 그리기
                drawingContext.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));

                // 하이라이트: 입력 알파를 그대로 사용하고, 하나의 폴리라인 경로로 그려 단절감을 줄임
                var highlightBrush = new SolidColorBrush(Color.FromArgb(color.A, color.R, color.G, color.B));
                if (highlightBrush.CanFreeze) highlightBrush.Freeze();

                Pen pen = new Pen(highlightBrush, thickness)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                if (pen.CanFreeze) pen.Freeze();

                // 연속 경로로 렌더링
                var geometry = new StreamGeometry();
                using (var gc = geometry.Open())
                {
                    gc.BeginFigure(points[0], false, false);
                    var rest = points.Skip(1).ToArray();
                    if (rest.Length > 0)
                        gc.PolyLineTo(rest, true, true);
                }
                if (geometry.CanFreeze) geometry.Freeze();
                drawingContext.DrawGeometry(null, pen, geometry);
            }

            // DrawingVisual을 RenderTargetBitmap으로 변환
            RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(
                source.PixelWidth, source.PixelHeight,
                source.DpiX, source.DpiY,
                PixelFormats.Pbgra32);
            renderTargetBitmap.Render(drawingVisual);

            return renderTargetBitmap;
        }

        public static BitmapSource ApplyMosaic(BitmapSource source, Int32Rect area, int pixelSize, bool useBlur = false)
        {
            // Bgra32 포맷 정규화 (Bgr24/Indexed8 등의 CopyPixels/stride 오류 방지)
            if (source.Format != PixelFormats.Bgra32 && source.Format != PixelFormats.Pbgra32)
            {
                source = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            }

            if (useBlur)
            {
                // 블러 효과: 축소 후 부드러운 보간법(Linear)으로 확대
                int width = source.PixelWidth;
                int height = source.PixelHeight;

                // 영역 유효성 검사
                int x = Math.Max(0, area.X);
                int y = Math.Max(0, area.Y);
                int w = Math.Min(width - x, area.Width);
                int h = Math.Min(height - y, area.Height);

                if (w <= 0 || h <= 0) return source;

                // 1. 해당 영역 크롭
                var cropped = new CroppedBitmap(source, new Int32Rect(x, y, w, h));

                // 2. 축소
                double scale = 1.0 / Math.Max(1, pixelSize);
                var transformed = new TransformedBitmap(cropped, new ScaleTransform(scale, scale));

                // 3. 다시 원래 크기로 렌더링 (Linear 보간 사용)
                var drawingVisual = new DrawingVisual();
                using (var dc = drawingVisual.RenderOpen())
                {
                    // Linear 모드로 설정하여 부드럽게 뭉개지도록 함
                    RenderOptions.SetBitmapScalingMode(drawingVisual, BitmapScalingMode.Linear);
                    dc.DrawImage(transformed, new Rect(0, 0, w, h));
                }

                var rtbArea = new RenderTargetBitmap(w, h, source.DpiX, source.DpiY, PixelFormats.Pbgra32);
                rtbArea.Render(drawingVisual);

                // 4. 원본 이미지에 합성 (픽셀 덮어쓰기 방식으로 변경하여 화질 열화 방지)
                WriteableBitmap wb = new WriteableBitmap(source);

                int blurStride = rtbArea.PixelWidth * 4; 
                byte[] blurBuffer = new byte[rtbArea.PixelHeight * blurStride];
                rtbArea.CopyPixels(blurBuffer, blurStride, 0);

                try
                {
                     wb.WritePixels(new Int32Rect(x, y, w, h), blurBuffer, blurStride, 0);
                }
                catch { return source; }
                
                return wb;
            }

            // 기존 모자이크 픽셀링 로직
            // 원본 이미지를 픽셀 배열로 변환
            int sWidth = source.PixelWidth;
            int sHeight = source.PixelHeight;
            int stride = sWidth * 4; // BGRA 형식
            byte[] pixels = new byte[sHeight * stride];
            source.CopyPixels(pixels, stride, 0);

            // 모자이크 영역 계산
            int startX = Math.Max(0, area.X);
            int startY = Math.Max(0, area.Y);
            int endX = Math.Min(sWidth, area.X + area.Width);
            int endY = Math.Min(sHeight, area.Y + area.Height);

            // 모자이크 적용
            for (int y = startY; y < endY; y += pixelSize)
            {
                for (int x = startX; x < endX; x += pixelSize)
                {
                    // 블록의 평균 색상 계산
                    int blockEndX = Math.Min(x + pixelSize, endX);
                    int blockEndY = Math.Min(y + pixelSize, endY);
                    int totalR = 0, totalG = 0, totalB = 0, totalA = 0, count = 0;

                    for (int by = y; by < blockEndY; by++)
                    {
                        for (int bx = x; bx < blockEndX; bx++)
                        {
                            int index = by * stride + bx * 4;
                            totalB += pixels[index];
                            totalG += pixels[index + 1];
                            totalR += pixels[index + 2];
                            totalA += pixels[index + 3];
                            count++;
                        }
                    }

                    if (count == 0) continue;

                    byte avgB = (byte)(totalB / count);
                    byte avgG = (byte)(totalG / count);
                    byte avgR = (byte)(totalR / count);
                    byte avgA = (byte)(totalA / count);

                    // 블록에 평균 색상 적용
                    for (int by = y; by < blockEndY; by++)
                    {
                        for (int bx = x; bx < blockEndX; bx++)
                        {
                            int index = by * stride + bx * 4;
                            pixels[index] = avgB;
                            pixels[index + 1] = avgG;
                            pixels[index + 2] = avgR;
                            pixels[index + 3] = avgA;
                        }
                    }
                }
            }

            // 픽셀 배열을 다시 BitmapSource로 변환
            WriteableBitmap writeableBitmap = new WriteableBitmap(sWidth, sHeight, source.DpiX, source.DpiY, source.Format, null);
            writeableBitmap.WritePixels(new Int32Rect(0, 0, sWidth, sHeight), pixels, stride, 0);

            return writeableBitmap;
        }

        public static BitmapSource ApplyEraser(BitmapSource source, System.Windows.Point[] points, double radius)
        {
            if (points == null || points.Length < 1)
                return source;

            // 렌더링을 위한 DrawingVisual 생성
            DrawingVisual drawingVisual = new DrawingVisual();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                // 원본 이미지 그리기
                drawingContext.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));

                // 지우개 효과 적용
                SolidColorBrush eraserBrush = new SolidColorBrush(Colors.White);
                foreach (System.Windows.Point point in points)
                {
                    drawingContext.DrawEllipse(eraserBrush, null, point, radius, radius);
                }
            }

            // DrawingVisual을 RenderTargetBitmap으로 변환
            RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(
                source.PixelWidth, source.PixelHeight,
                source.DpiX, source.DpiY,
                PixelFormats.Pbgra32);
            renderTargetBitmap.Render(drawingVisual);

            return renderTargetBitmap;
        }

        public static BitmapSource AddText(BitmapSource source, string text, System.Windows.Point position, System.Windows.Media.Color color, double fontSize)
        {
            DrawingVisual drawingVisual = new DrawingVisual();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                // 원본 이미지 그리기
                drawingContext.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));

                // 텍스트 그리기
                FormattedText formattedText = new FormattedText(
                    text,
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Arial"),
                    fontSize,
                    new SolidColorBrush(color),
                    VisualTreeHelper.GetDpi(drawingVisual).PixelsPerDip);

                drawingContext.DrawText(formattedText, position);
            }

            // DrawingVisual을 RenderTargetBitmap으로 변환
            RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(
                source.PixelWidth, source.PixelHeight,
                source.DpiX, source.DpiY,
                PixelFormats.Pbgra32);
            renderTargetBitmap.Render(drawingVisual);

            return renderTargetBitmap;
        }

        // 확장된 텍스트 추가 메서드 - 더 많은 서식 옵션 지원
        public static BitmapSource AddEnhancedText(BitmapSource source, string text, System.Windows.Point position, TextFormatOptions options)
        {
            DrawingVisual drawingVisual = new DrawingVisual();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                // 원본 이미지 그리기
                drawingContext.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));

                // 텍스트 그림자 효과 적용
                if (options.ApplyShadow)
                {
                    // 그림자용 FormattedText 객체 생성
                    FormattedText shadowText = new FormattedText(
                        text,
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(new FontFamily(options.FontFamily), options.FontStyle, options.FontWeight, options.FontStretch),
                        options.FontSize,
                        new SolidColorBrush(options.ShadowColor),
                        VisualTreeHelper.GetDpi(drawingVisual).PixelsPerDip);
                    
                    // 그림자 텍스트의 서식 설정
                    shadowText.TextAlignment = options.TextAlignment;
                    if (options.MaxWidth > 0)
                    {
                        shadowText.MaxTextWidth = options.MaxWidth;
                    }
                    
                    // 그림자용 텍스트 장식 설정
                    if (options.TextDecoration != null)
                    {
                        shadowText.SetTextDecorations(options.TextDecoration, 0, text.Length);
                    }
                    
                    // 그림자 텍스트 그리기
                    System.Windows.Point shadowPosition = new System.Windows.Point(
                        position.X + options.ShadowOffset.X, 
                        position.Y + options.ShadowOffset.Y);
                    drawingContext.DrawText(shadowText, shadowPosition);
                }
                
                // 메인 FormattedText 객체 생성 및 설정
                FormattedText formattedText = new FormattedText(
                    text,
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface(new FontFamily(options.FontFamily), options.FontStyle, options.FontWeight, options.FontStretch),
                    options.FontSize,
                    new SolidColorBrush(options.TextColor),
                    VisualTreeHelper.GetDpi(drawingVisual).PixelsPerDip);

                // 텍스트 정렬 설정
                formattedText.TextAlignment = options.TextAlignment;
                
                // 텍스트 최대 너비 설정 (자동 줄바꿈 활성화)
                if (options.MaxWidth > 0)
                {
                    formattedText.MaxTextWidth = options.MaxWidth;
                }
                
                // 텍스트 장식 설정 (밑줄 등)
                if (options.TextDecoration != null)
                {
                    formattedText.SetTextDecorations(options.TextDecoration, 0, text.Length);
                }
                
                // 메인 텍스트 그리기
                drawingContext.DrawText(formattedText, position);
            }

            // DrawingVisual을 RenderTargetBitmap으로 변환
            RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(
                source.PixelWidth, source.PixelHeight,
                source.DpiX, source.DpiY,
                PixelFormats.Pbgra32);
            renderTargetBitmap.Render(drawingVisual);

            return renderTargetBitmap;
        }
        
        // 펜(불투명 자유곡선) 그리기
        public static BitmapSource ApplyPen(BitmapSource source, System.Windows.Point[] points, System.Windows.Media.Color color, double thickness)
        {
            if (points == null || points.Length < 2)
                return source;

            DrawingVisual drawingVisual = new DrawingVisual();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                // 원본 이미지
                drawingContext.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));

                var brush = new SolidColorBrush(color);
                if (brush.CanFreeze) brush.Freeze();

                Pen pen = new Pen(brush, thickness)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                if (pen.CanFreeze) pen.Freeze();

                for (int i = 0; i < points.Length - 1; i++)
                {
                    drawingContext.DrawLine(pen, points[i], points[i + 1]);
                }
            }

            RenderTargetBitmap rtb = new RenderTargetBitmap(
                source.PixelWidth, source.PixelHeight,
                source.DpiX, source.DpiY,
                PixelFormats.Pbgra32);
            rtb.Render(drawingVisual);
            return rtb;
        }
        
        public static BitmapSource ApplyShape(BitmapSource source, System.Windows.Point startPoint, System.Windows.Point endPoint, ShapeType shapeType, System.Windows.Media.Color color, double thickness, bool isFilled, double fillOpacity = 0.5)
        {
            double left = Math.Min(startPoint.X, endPoint.X);
            double top = Math.Min(startPoint.Y, endPoint.Y);
            double width = Math.Abs(endPoint.X - startPoint.X);
            double height = Math.Abs(endPoint.Y - startPoint.Y);
            
            DrawingVisual drawingVisual = new DrawingVisual();
            using (DrawingContext drawingContext = drawingVisual.RenderOpen())
            {
                // 원본 이미지 그리기
                drawingContext.DrawImage(source, new Rect(0, 0, source.PixelWidth, source.PixelHeight));
                
                Pen pen = new Pen(new SolidColorBrush(color), thickness)
                {
                    LineJoin = PenLineJoin.Round,
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                if (pen.CanFreeze) pen.Freeze();

                Brush fillBrush = isFilled ? new SolidColorBrush(Color.FromArgb((byte)(fillOpacity * 255), color.R, color.G, color.B)) : Brushes.Transparent;
                
                switch (shapeType)
                {
                    case ShapeType.Rectangle:
                        drawingContext.DrawRectangle(fillBrush, pen, new Rect(left, top, width, height));
                        break;
                        
                    case ShapeType.Ellipse:
                        drawingContext.DrawEllipse(fillBrush, pen, new Point(left + width / 2, top + height / 2), width / 2, height / 2);
                        break;
                        
                    case ShapeType.Line:
                        pen.StartLineCap = PenLineCap.Round;
                        pen.EndLineCap = PenLineCap.Round;
                        drawingContext.DrawLine(pen, startPoint, endPoint);
                        break;
                        
                    case ShapeType.Arrow:
                        DrawArrow(drawingContext, startPoint, endPoint, pen, thickness);
                        break;
                }
            }
            
            // DrawingVisual을 RenderTargetBitmap으로 변환
            RenderTargetBitmap renderTargetBitmap = new RenderTargetBitmap(
                source.PixelWidth, source.PixelHeight,
                source.DpiX, source.DpiY,
                PixelFormats.Pbgra32);
            renderTargetBitmap.Render(drawingVisual);
            
            return renderTargetBitmap;
        }
        
        private static void DrawArrow(DrawingContext drawingContext, Point startPoint, Point endPoint, Pen pen, double thickness)
        {
            // 화살표 선 그리기
            drawingContext.DrawLine(pen, startPoint, endPoint);
            
            // 화살표 머리 크기 계산
            double arrowHeadLength = 15 + thickness * 2;
            double arrowAngle = Math.PI / 6;
            
            // 화살표 각도 계산
            double angle = Math.Atan2(endPoint.Y - startPoint.Y, endPoint.X - startPoint.X);
            
            Point arrowHead1 = new Point(
                endPoint.X - arrowHeadLength * Math.Cos(angle - arrowAngle),
                endPoint.Y - arrowHeadLength * Math.Sin(angle - arrowAngle)
            );

            Point arrowHead2 = new Point(
                endPoint.X - arrowHeadLength * Math.Cos(angle + arrowAngle),
                endPoint.Y - arrowHeadLength * Math.Sin(angle + arrowAngle)
            );
            
            // 화살표 머리 그리기 (삼각형 Polygon 스타일로 통일)
            StreamGeometry streamGeometry = new StreamGeometry();
            using (StreamGeometryContext geometryContext = streamGeometry.Open())
            {
                geometryContext.BeginFigure(endPoint, true, true);
                geometryContext.LineTo(arrowHead1, true, false);
                geometryContext.LineTo(arrowHead2, true, false);
            }
            if (streamGeometry.CanFreeze) streamGeometry.Freeze();
            
            // 머리는 채우기(Brush)와 테두리(Pen) 모두 적용
            drawingContext.DrawGeometry(pen.Brush, new Pen(pen.Brush, 1), streamGeometry);
        }

        public static BitmapSource ConvertTo96Dpi(BitmapSource source)
        {
            double sourceDpiX = source.DpiX;
            double sourceDpiY = source.DpiY;

            // 이미 96dpi 근처라면 그대로 반환
            if (Math.Abs(sourceDpiX - 96.0) < 1.0 && Math.Abs(sourceDpiY - 96.0) < 1.0)
            {
                return source;
            }

            int width = source.PixelWidth;
            int height = source.PixelHeight;

            int stride = width * ((source.Format.BitsPerPixel + 7) / 8);
            byte[] pixelData = new byte[height * stride];

            source.CopyPixels(pixelData, stride, 0);

            // 동일한 픽셀 데이터를 사용하되 DPI만 96으로 설정하여 새 BitmapSource 생성
            // 72dpi 등 낮은 dpi 이미지가 화면에서 너무 크게 보이는 현상 방지
            return BitmapSource.Create(width, height, 96, 96, source.Format, source.Palette, pixelData, stride);
        }

        private static void DrawTextWithShadow(DrawingContext ctx, FormattedText text, System.Windows.Point position, System.Windows.Media.Color shadowColor, System.Windows.Vector shadowOffset)
        {
            // 이 메서드는 사용하지 않음 
        }
    }
    
    // 텍스트 서식 옵션을 위한 클래스
    public class TextFormatOptions
    {
        // 기본 속성
        public string FontFamily { get; set; } = "Arial";
        public FontWeight FontWeight { get; set; } = FontWeights.Normal;
        public FontStyle FontStyle { get; set; } = FontStyles.Normal;
        public FontStretch FontStretch { get; set; } = FontStretches.Normal;
        public double FontSize { get; set; } = 16;
        public System.Windows.Media.Color TextColor { get; set; } = System.Windows.Media.Colors.Black;
        public double MaxWidth { get; set; } = 0; // 0은 자동 줄바꿈 없음
        public System.Windows.TextAlignment TextAlignment { get; set; } = System.Windows.TextAlignment.Left;
        public System.Windows.TextDecorationCollection? TextDecoration { get; set; } = null;
        
        // 그림자 효과 속성
        public bool ApplyShadow { get; set; } = false;
        public System.Windows.Media.Color ShadowColor { get; set; } = System.Windows.Media.Colors.Black;
        public System.Windows.Vector ShadowOffset { get; set; } = new System.Windows.Vector(1, 1);
        
        // 빠른 생성을 위한 정적 메서드
        public static TextFormatOptions DefaultOptions(System.Windows.Media.Color textColor, double fontSize)
        {
            return new TextFormatOptions
            {
                TextColor = textColor,
                FontSize = fontSize
            };
        }
        
        public static TextFormatOptions WithShadow(System.Windows.Media.Color textColor, double fontSize)
        {
            return new TextFormatOptions
            {
                TextColor = textColor,
                FontSize = fontSize,
                ApplyShadow = true
            };
        }
        
        public static TextFormatOptions WithUnderline(System.Windows.Media.Color textColor, double fontSize)
        {
            var options = new TextFormatOptions
            {
                TextColor = textColor,
                FontSize = fontSize
            };
            options.TextDecoration = new System.Windows.TextDecorationCollection();
            options.TextDecoration.Add(System.Windows.TextDecorations.Underline);
            return options;
        }
        
        public static TextFormatOptions BoldText(System.Windows.Media.Color textColor, double fontSize)
        {
            return new TextFormatOptions
            {
                TextColor = textColor,
                FontSize = fontSize,
                FontWeight = FontWeights.Bold
            };
        }
    }
    
    public enum ShapeType
    {
        Rectangle,
        Ellipse,
        Line,
        Arrow,
        SpeechBubble
    }
} 