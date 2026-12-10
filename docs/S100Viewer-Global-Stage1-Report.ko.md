# S100Viewer-Global 1단계 구현 및 검증 보고서

## 실행 경로 및 런타임

- **솔루션**: `S100Viewer-Global.sln` (`PlatformTarget=x64`, `.NET 8.0-windows`)
- **실행 파일**:
  - Release: `src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe`
  - Debug: `src\S100Viewer.Global.App\bin\Debug\net8.0-windows\S100Viewer.Global.App.exe`
- **배치된 NEXORA 런타임** (`runtime\nexora\win-x64\` 및 빌드 출력 `runtime\nexora\win-x64\`):
  - `NEXORA.dll`: `0.3.0-dev` (ABI `1`, SHA-256: `F21ADE4AC1B0F6C4C53FE3655EA7BDAC70067F76C9B1BD4445372D714BACEA33`)
  - `lua51.dll`: SHA-256: `8CB9306943CEB0819C65E089937537345C7AED2255D7460BD84ACA8B281DA976`
  - `zlib1.dll`: SHA-256: `23A0A1CE77EB05D883E3245E35861D652193BCE3D2B01D4E7B2D5CA6A8F007F6`

## 변경 파일 목록

- `src\S100Viewer.Global.NexoraInterop\NexoraNative.cs` — `NxContextOptions`, `NxGeoBounds` 및 공개 C ABI(`nxCreateContext`, `nxDestroyContext`, `nxOpenChart`, `nxCloseChart`, `nxQueryLoadedChartObjects`, `nxGetLastError`, `nxGetResultMessage`, `nxGetCapabilities`) P/Invoke 정의
- `src\S100Viewer.Global.NexoraInterop\NexoraChartSession.cs` — 전용 STA 스레드에서 `NxContext` 생성·사용·닫기·파괴를 수행하는 세션 및 크기 질의→할당→복사 JSON 조회 구현
- `src\S100Viewer.Global.NexoraInterop\S101ChartScene.cs` — `nexora.chart-query/1` 스키마 파서 및 셀·원본 객체 ID·속성·형상 상태(`resolved`/`nonspatial`/`unavailable`) 관리 모델
- `src\S100Viewer.Global.App\GlobeScene.cs` — `SurfaceNormal`/`SurfacePoint` 경위도→3D 변환 공유, `EncVisual` 레이어, `FocusOn`, 근거리 클리핑 방지를 위한 `NearPlaneDistance = 0.002` 설정
- `src\S100Viewer.Global.App\EncLayerBuilder.cs` — 1단계 단순 지오메트리 표현(해안선 노란색 곡면 리본 `r=1.0006`, 부표 빨간색 3D 비콘 마커 `r=1.0007..1.0042`, 단면 메시로 Z-fighting 및 뒷면 투과 방지)
- `src\S100Viewer.Global.App\MainWindow.xaml`, `MainWindow.xaml.cs` — `S101` 설정 기반 단일 셀 열기, `S-101 셀 열기`/`셀 위치로` UI, 경로/SDK/보호자료/빈 결과 구분 상태 표시, 실패 시 이전 차트 닫기 및 ENC 레이어 초기화 후 정상 재시도 복구
- `src\S100Viewer.Global.App\App.xaml.cs` — `--smoke-s101` 자동 검증 모드 추가

## 사용한 데이터셋 ID와 자료 판본

- **단일 셀**: `101US3SC10M.000` (`C:\Projects\[Private]\NEXORA\NEXORA\data\S101\S101_ROOT_US\S-101\DATASET_FILES\101US3SC10M\101US3SC10M.000`)
- **Feature Catalogue**: `101_Feature_Catalogue_2.0.0.xml` (판본 2.0.0)
- **Portrayal Catalogue**: `portrayal_catalogue.xml` (판본 2.0.0)
- **조회 결과 요약**:
  - `schema`: `nexora.chart-query/1`, `coverage`: `partial`
  - 전체 객체: `535`개 (`resolved=535`, `nonspatial=0`, `unavailable=0`)
  - 해안선(`Coastline`): `82`개, 부표(`LateralBuoy` 2, `SafeWaterBuoy` 1, `SpecialPurposeGeneralBuoy` 2): `5`개
  - 지리 범위: `W=-80.0647428, S=32.4476500, E=-74.8513635, N=35.5505068` (미국 노스·사우스캐롤라이나 해역)
  - 부표 5건 원본 대조:
    - `id=17` `LateralBuoy` (`Outer Diamond Shoals Buoy 2`): `(-75.3892342, 35.1405103)`
    - `id=529` `LateralBuoy` (`Diamond Shoals Lighted Buoy 12`): `(-75.2923006, 35.1512189)`
    - `id=530` `SafeWaterBuoy` (`Hatteras Inlet Entrance Lighted Whistle Buoy HI`): `(-75.7486811, 35.1643361)`
    - `id=531` `SpecialPurposeGeneralBuoy` (`NOAA Lighted Data Buoy 41025 (ODAS)`): `(-75.3966667, 35.0255556)`
    - `id=532` `SpecialPurposeGeneralBuoy` (`Cape Hatteras Lighted Wave Buoy CDIP 250`): `(-75.2861000, 35.2592500)`

## 테스트 명령 및 결과

```powershell
dotnet build .\S100Viewer-Global.sln -c Debug
dotnet build .\S100Viewer-Global.sln -c Release
```
- Debug·Release 모두 경고 0개, 오류 0개로 빌드 성공.

```powershell
# 스모크 및 S-101 통합 검증 (Debug·Release 모두 ExitCode = 0)
S100Viewer.Global.App.exe --smoke
S100Viewer.Global.App.exe --smoke-s101 <settings> <capture_dir>
```
- **실패 및 회복**: 존재하지 않는 `.000` 경로 실패 및 `S101_protected=true` 거절 확인 후, 동일 세션에서 정상 셀 `101US3SC10M.000` 열기 및 정상 종료 성공.
- **실해도 일치 및 렌더링**:
  - 셀 중심(`1.18R`): 해안선 `1380px`, 부표 `854px`
  - 부표 확대(`1.07R @ -75.389234, 35.140510`): 해안선 `9233px`, 부표 `3942px`
  - 지구 반대편(`1.50R @ 102.54, -34.00`): 해안선 `0px`, 부표 `0px` (뒷면 투과 없음)

## 화면 캡처

- 셀 전체 해역 (`1.18R`): [s101-overview.png](captures/stage1/s101-overview.png)
- 부표 및 해안선 확대 (`1.07R`): [s101-buoy-zoom.png](captures/stage1/s101-buoy-zoom.png)
- 지구 반대편 차폐 확인 (`1.50R`): [s101-back-hemisphere.png](captures/stage1/s101-back-hemisphere.png)

## 확인하지 못한 항목 및 1단계 제한

- 실제 사용자 마우스 드래그/휠 인터랙션 및 네트워크 물리 차단 상태에서의 수동 UI 실행은 자동 스모크(`--smoke-s101`)로 대체해 검증했다.
- 새 장면 열기 실패 시 `nxOpenChart` 계약상 기존 지도를 먼저 닫아야 하므로 이전 ENC 레이어를 초기화한 뒤 정상 재시도가 가능하도록 처리했다.
- 기울이기, 일반 객체 클릭, 수심 숫자, 자동 다중 셀, 보호 자료(`S101_protected=true`)는 후속 단계 범위다.
