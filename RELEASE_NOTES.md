# CatchCapture 업데이트 노트 (Release Notes)

## v1.0.6.0 (2026-12-03) — Microsoft Store (Submission 6)

### 주요 변경 사항
- **캡처 및 즉시 편집 성능 최적화**
  - `ScreenCaptureUtility.ConvertBitmapToBitmapSource()`의 PNG 인코딩/디코딩 왕복을 `LockBits` + `BitmapSource.Create` 직접 픽셀 복사로 전환해 캡처 지연 제거
  - `SnippingWindow.CreateFrozenImage()`의 `DrawingVisual`/`RenderTargetBitmap` 중복 재렌더링 제거 및 `instantEditMode` 창 메타데이터(`GetWindowAtPoint`) 조회 비동기 오프로드
  - 일반 영역 캡처(`!instantEditMode && screenCapture == null`) 시 전체 가상 화면 대신 `SelectedArea`만 직접 캡처하도록 최적화
  - `SnippingWindow.UpdateMagnifier()` 픽셀 버퍼/브러시 재사용 및 `CaptureSelectionOverlay` 텍스트 변경 시에만 `Measure` 수행으로 드래그 중 GC/레이아웃 부하 감소
  - `WindowCaptureOverlay.HookCallback`(`WH_MOUSE_LL`) 비동기 `Dispatcher.BeginInvoke` 전환 및 불투명 이미지 클립보드 복사 시 불필요한 PNG 인코딩 생략
  - 스크롤 캡처 픽셀 비교·블렌딩(`AreImagesEqual`, `AreImagesAlmostIdentical`, `DetectScrollableRegion`, `CompareImageRegions`, `BlendImagesAtSeam`, `CalculateImageSimilarity`)을 `LockBits` 기반으로 전환
  - 불필요한 중복 백그라운드 프리로딩(`cachedScreenshotRef`) 제거 및 오버레이 모드 시 `AreaCaptureButton_MouseEnter` 프리로딩 스킵
- **안정성 및 호환성 수정**
  - 장시간 유휴 후 캡처 오버레이가 표시되지 않던 현상 개선
  - 고해상도(HiDPI) 노트북 및 혼합 DPI 다중 모니터 환경의 크기·정렬 개선
  - `Package.appxmanifest`의 `windows.startupTask` 확장 실행 경로(`CatchCapture\CatchCapture.exe`) 수정 및 버전 `1.0.6.0` 상향
- **UI/기능 개선**
  - 메인 창 좌측 사이드바 `<ScrollViewer>`를 `<Viewbox Stretch="Uniform" StretchDirection="DownOnly">`로 교체하고 원본 버튼 크기(`35px`)·간격을 유지해 스크롤바 및 하단 공백 제거
  - 우측 빈 화면(`EmptyStatePanel`) 로고/버튼 간격 정렬 및 `캐치노트(CatchNote)` 바로가기 버튼 추가
- **Microsoft Store 제출 (Submission 6)**
  - `CatchCapture.Package_1.0.6.0_x64_bundle.msixupload` 패키징 및 검증 완료
  - 지원 16개 언어(`ko`, `en`, `ja`, `zh-CN`, `zh-TW`, `es`, `de`, `fr`, `it`, `pt-BR`, `ru`, `vi`, `th`, `id`, `tr`, `ar`) 전체 국가별 제품 이름(검색 키워드 우선형) 및 업데이트 노트 반영·인증 제출

---

## 이전 버전
- **v1.0.5.0** (2026-05-18): 이전 Microsoft Store 릴리스
- **v1.0.4.0** (2026-05-18): Microsoft Store 릴리스
- **v1.0.3.0** (2026-02-27): Microsoft Store 릴리스
