# S100Viewer-Global 2단계 구현 및 검증 보고서

## 실행 경로 및 런타임

- **솔루션**: `S100Viewer-Global.sln` (`PlatformTarget=x64`, `.NET 8.0-windows`)
- **실행 파일**:
  - Release: `src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe`
  - Debug: `src\S100Viewer.Global.App\bin\Debug\net8.0-windows\S100Viewer.Global.App.exe`
- **배치된 NEXORA 런타임** (`runtime\nexora\win-x64\`):
  - `NEXORA.dll`: `0.3.0-dev` (ABI `1`, SHA-256: `F21ADE4AC1B0F6C4C53FE3655EA7BDAC70067F76C9B1BD4445372D714BACEA33`)
  - `lua51.dll`: SHA-256: `8CB9306943CEB0819C65E089937537345C7AED2255D7460BD84ACA8B281DA976`
  - `zlib1.dll`: SHA-256: `23A0A1CE77EB05D883E3245E35861D652193BCE3D2B01D4E7B2D5CA6A8F007F6`

## 1. 화면 기울이기 및 좌표 왕복

- **카메라 모델** ([GlobeScene.cs](../../src/S100Viewer.Global.App/GlobeScene.cs)):
  - 지표 목표점 `(Longitude, Latitude)`를 중심으로 `TiltDegrees` 범위 `0.0° ~ 65.0°`, 거리 범위 `1.025R ~ 12.0R`을 지원한다. `0°`는 수직 내려다보기, `> 0°`는 남쪽에서 북쪽 지표 목표점을 비스듬히 조망한다.
  - 우클릭 드래그, `Shift+좌클릭` 드래그, 상단 툴바 슬라이더 및 `정면 0°` 버튼으로 기울기를 조작한다.
- **좌표 왕복 검증** (`--smoke-stage2`, 뷰포트 `960×640`):
  - `0°`, `45°`, `60°` 시점에서 `TryProjectGeoToViewportDip` → `TryPickSurfaceGeo` → `TryProjectGeoToViewportDip` 왕복 오차가 96 DPI(`100%`) 및 144 DPI(`150%`) 기준 모두 **`0.0000 px`**로 1 물리 픽셀 이내 목표를 충족했다.
  - 지구 밖(우주) 클릭은 단위 구 교차 실패로 처리해 지표·부표를 선택하지 않는다.

## 2. 실제 부표 개별 식별 및 클릭 선택

- **개별 식별 및 선택 규칙** ([EncLayerBuilder.cs](../../src/S100Viewer.Global.App/EncLayerBuilder.cs), [MainWindow.xaml.cs](../../src/S100Viewer.Global.App/MainWindow.xaml.cs)):
  - 각 부표는 `dataset_id + source_feature_id + part/point 인덱스`를 보관하는 `BuoyPickTarget`으로 관리한다.
  - 좌클릭 시 이동 거리 `< 5.0 DIP`만 클릭으로 판정하고(드래그 구분), 단위 구 전면 가시성이 확인된 부표 중 화면 거리 `18.0 DIP` 이내에서 가장 가까운 부표(동률 시 카메라 근거리 우선)를 선택한다.
- **기준 부표 검증 결과 (`101US3SC10M.000`)**:
  - 정면(`0°`) `id=17` 선택: `Outer Diamond Shoals Buoy 2 [LateralBuoy] · 101US3SC10M.000 #17 (-75.389234°, 35.140510°)`
  - 기울임(`45°`) `id=17` 선택: 동일 부표 `id=17` 정확 일치
  - 기울임(`45°`) `id=531` 선택: `NOAA Lighted Data Buoy 41025 (ODAS) [SpecialPurposeGeneralBuoy] · 101US3SC10M.000 #531 (-75.396667°, 35.025556°)` (뒤바뀜 없음)
  - 우주 클릭 및 지구 반대편 회전 시 부표가 선택되지 않음을 확인했다.

## 3. 근처 측심점 조회 (`nxFindNearestSounding`)

- **Interop 및 비동기 일관성** ([NexoraNative.cs](../../src/S100Viewer.Global.NexoraInterop/NexoraNative.cs), [NexoraChartSession.cs](../../src/S100Viewer.Global.NexoraInterop/NexoraChartSession.cs)):
  - `NxSoundingInfo` (`144` bytes, `Pack=8`)와 `nxFindNearestSounding`을 소유 STA 스레드에서 호출한다.
  - 단일 셀 열기 환경에서 무제한 탐색을 피하기 위해 유한 거리 한도를 **`10,000 m (10 km)`**로 설정했다. 장면 세대(`_sceneGeneration`)와 요청 ID(`_soundingRequestId`)를 대조해 셀 교체·종료 후 오래된 응답을 폐기한다.
- **실자료 조회 결과 (`101US3SC10M.000`)**:
  - `id=17` 위치 클릭 시: 수심 `9.6 m`, 좌표 `(-75.40138°, 35.14910°)`, 거리 `1460.2 m`, 출처 `101US3SC10M.000` (초록색 3D 마커 표시, 관측 측심점 명시)
  - 한도 밖/무자료 지점(`-79.50000°, 32.60000°`) 클릭 시: `NX_ERROR_NOT_FOUND(13)` 반환, 이전 측심점 초기화 및 `반경 10 km 내 측심점 없음` 표시.

## 4. 고해상도 Blue Marble 영상 적용 및 비교

- **기본 자산**: `src\S100Viewer.Global.App\Assets\world.200408.3x21600x10800.jpg` (`21,600 × 10,800`, `21,206,743` 바이트).
- **폴백 정책**: 디코딩/메모리 오류 시에만 내장 `world.200407.3x5400x2700.jpg` (`1,617,810` 바이트)로 폴백하고 상태바에 사유를 표시한다. `BitmapCacheOption.OnLoad` + `Freeze()`로 카메라 이동 시 재디코딩을 방지했다.
- **비교 수치 (동일 카메라·뷰포트 `960×640`)**:
  - `21,600 × 10,800`: 디코드 `368.0 ms`, 첫 프레임 렌더 `899.2 ms`, 피크 워킹셋 `1,030 MB`, 폴백 미발동
  - `5,400 × 2,700`: 디코드 `24.8 ms`
  - 배포 크기 증가량: 고해상도 자산 추가분 `+21,206,743` 바이트 (`S100Viewer.Global.App.dll` 총 `22,900,736` 바이트)
  - 화질 비교: `1.12R` 확대 시 기존 5,400px 영상에서 흐려지던 Outer Banks/Pamlico Sound 사주와 해안선 경계가 21,600px 영상에서 S-101 해안선과 정합되어 선명하게 표시된다.

## 테스트 결과 및 화면 캡처

```powershell
dotnet build .\S100Viewer-Global.sln -c Debug
dotnet build .\S100Viewer-Global.sln -c Release
# Debug·Release 모두 --smoke, --smoke-s101, --smoke-stage2 ExitCode=0 통과
```

- 정면(`0°`) `id=17` 선택 + 측심점 강조: [stage2-front-buoy17.png](captures/stage2/stage2-front-buoy17.png)
- 기울임(`45°`) `id=17` 선택 + 측심점 강조: [stage2-tilt45-buoy17.png](captures/stage2/stage2-tilt45-buoy17.png)
- 기울임(`45°`) `id=531` 선택: [stage2-tilt45-buoy531.png](captures/stage2/stage2-tilt45-buoy531.png)
- 측심점 한도 밖/무자료 결과: [stage2-sounding-notfound.png](captures/stage2/stage2-sounding-notfound.png)
- 우주 클릭 해제 결과: [stage2-space-click.png](captures/stage2/stage2-space-click.png)
- 고해상도(`21600×10800`) vs 저해상도(`5400×2700`) 비교: [stage2-hires-21600.png](captures/stage2/stage2-hires-21600.png) · [stage2-lores-5400.png](captures/stage2/stage2-lores-5400.png)

## 확인하지 못한 항목

- 실제 사용자 마우스 드래그/우클릭 기울이기/휠 확대 인터랙션과 물리적 네트워크 차단 환경의 수동 GUI 실행은 자동 스모크(`--smoke-stage2`)로 대체 검증했다.
- 다중 셀 자동 로딩, S-102/104/111, 보호 S-101, PC 전체 심벌 표현은 후속 단계 범위다.
