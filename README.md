# S100Viewer Global

NEXORA 공개 C ABI를 사용하는 Windows x64 / .NET 8 기반 오프라인 C# WPF 3D 지구본 뷰어입니다.

## 구성

- `src/S100Viewer.Global.App`: WPF 3D 지구본 UI, 카메라·좌표 변환, 곡면 해도 합성 및 조회
- `src/S100Viewer.Global.NexoraInterop`: `NEXORA.dll` 공개 C ABI P/Invoke 래퍼 및 전용 STA 세션

## 빌드 및 실행

빌드 산출물은 표준 `bin/Debug`, `bin/Release` 폴더만 사용합니다.

```powershell
dotnet build .\S100Viewer-Global.sln -c Release -p:Platform=x64
dotnet run --project .\src\S100Viewer.Global.App -c Release -p:Platform=x64
```

- 실행 파일(`src/S100Viewer.Global.App/bin/Release/net8.0-windows/S100Viewer.Global.App.exe`) 옆 `runtime/nexora/win-x64/`의 Release x64 `NEXORA.dll`, `lua51.dll`, `zlib1.dll`을 사용하며, 보호 S-101 사용 시 `S101_oem_module`에 호환 OEM DLL을 지정합니다.
- 운영 PC에는 호환되는 Visual C++ / MFC x64 런타임이 필요합니다.

## 주요 기능

- **오프라인 3D 지구본**: 로컬 NASA Blue Marble `5,400×2,700` 텍스처를 즉시 표시한 뒤 백그라운드에서 `21,600×10,800` 고해상도 텍스처로 업그레이드
- **곡면 S-101 해도(PC/Lua)**:
  - NEXORA가 렌더한 S-101 표준 심벌·면·선·수심 표기를 `DataCoverage` 마스크(`Parallel.For` 알파 마스킹)와 `nxScreenToGeo` 격자로 지구본 곡면에 합성
  - 현재 모니터 DPI(`VisualTreeHelper.GetDpi`)를 반영한 물리 픽셀 렌더 및 축척(`targetDisplayScale`) 정합
  - 축척 대역(`ScaleBand`) 기반 자동 셀 전환(광역 `1:7,190,000` 동쪽 셀 포함, 항만 상세 `1:5,000` 레벨 6 `101KR006*` 자동 로드)
- **표시 모드 즉시 전환**: `보기` 메뉴에서 `기본 표시(Base, 0)` · `표준 표시(Standard, 1)` · `기타 정보(Other, 2)`를 전체 Exchange 재로드 없이 래스터 패치만 재렌더하여 즉시 반영(실패 시 이전 모드 복구)
- **보호 Exchange Set 및 캐시**:
  - `S101_protected=true` 시 Trust Root, Permit/서명 검증, OEM 연산 등록을 거쳐 다중 셀과 업데이트를 적용
  - NEXORA 디스크 준비 캐시(`.nxpc`/`.nxpr`/`.nxpd`) 및 해역 재방문 시 커버리지 폴리곤 캐시 재사용으로 로딩 단축
- **부표 선택 및 측심점 조회**: 지도 클릭 시 부표 정보(`dataset_id`, `source_feature_id`, 좌표)와 반경 `10 km` 내 실제 관측 측심점(`nxFindNearestSounding`) 카드 표시
- **카메라·UI**: 좌드래그 회전 · 우드래그(`Shift+좌드래그`/보기 메뉴) 기울이기(`0°~65°`) · 커서 앵커 휠/`+`/`−` 확대 · 우측 하단 나침반 정면 복귀 · `해도`/`보기`/`⋯` 메뉴

## 실행 설정

최초 실행 시 EXE 옆 `S100Viewer-Global.default.settings`에서 `S100Viewer-Global.settings`를 생성합니다. 상대 경로는 설정 파일 위치 기준입니다.

| 섹션 | 키 | 설명 |
|---|---|---|
| `[Viewer]` | `view_center_longitude`, `view_center_latitude`, `globe_camera_distance`, `view_display_scale` | 초기 카메라 위치, 거리(지구본 반지름 단위) 또는 초기 명목 축척(`1:N`, 96 DPI 기준) |
| `[Viewer]` | `display_mode` | SDK 표시 모드 (`0`: DisplayBase, `1`: StandardDisplay, `2`: OtherInformation) |
| `[Viewer]` | `prepared_cache_enabled`, `prepared_cache_maximum_mebibytes`, `prepared_cache_directory` | NEXORA 준비 캐시 설정. 기본 경로는 `%LOCALAPPDATA%\S100Viewer-Global\NEXORA.PreparedCache` (기존 S100Viewer 캐시와 분리) |
| `[S101]` | `S101_feature_catalogue`, `S101_portrayal_catalogue`, `S101_chart` | FC·PC 및 비보호 단일 셀 `.000` 경로 |
| `[S101]` | `S101_data_root`, `S101_update_data_root` | Base·Update Exchange Set 루트 또는 `CATALOG.XML` 경로 |
| `[S101]` | `S101_permit`, `S101_permit_signature`, `part15_trust_root`, `S101_oem_module`, `S101_protected` | Part 15 보호 해도용 Permit·서명·신뢰 루트·OEM DLL 경로 및 보호 플래그 |

> Permit, 서명, 제조사 키, 보호 해도 원본은 저장소와 로그에 포함하지 않습니다.

## 검증 명령

```powershell
$exe = (Resolve-Path -LiteralPath '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe').Path
$cfg = (Resolve-Path -LiteralPath '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer-Global.settings').Path

# 기본 스모크
[System.Diagnostics.Process]::Start($exe, '--smoke').WaitForExit()

# 보호 한국 해도 스모크 (광역 모드 0/1/2 전환 및 부산항 레벨 6 자동 로드 포함)
[System.Diagnostics.Process]::Start($exe, "--smoke-stage55 `"$cfg`"").WaitForExit()
```

그 외 `--smoke-stage51` ~ `--smoke-stage54` 및 `--bench-stage52-first` 옵션으로 확대·캐시·커버리지·성능 회귀를 확인할 수 있습니다.

## 지구본 이미지

NASA Earth Observatory Blue Marble Next Generation(`world.200408.3x21600x10800.jpg`, `world.200407.3x5400x2700.jpg`)을 내장합니다. [NASA 원본 목록](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-map/) · [NASA 이용 지침](https://www.nasa.gov/nasa-brand-center/images-and-media/)
