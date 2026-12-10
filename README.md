# 🌍 S100Viewer Global

> **3D Globe & Curved S-101 Electronic Navigational Chart Viewer**  
> **NEXORA 공개 C ABI**와 **WPF 3D 지구본**을 결합해, 오프라인 환경에서 보호 S-101 해도를 지구본 곡면 위에 실시간 투영·조회하는 Windows x64 데스크톱 애플리케이션

[![Platform](https://img.shields.io/badge/Platform-Windows%20x64-0F4C81.svg)](#빌드-및-실행)
[![Framework](https://img.shields.io/badge/Framework-.NET%208%20%7C%20C%23%20WPF%203D-1E56A0.svg)](#프로젝트-구조)
[![Engine](https://img.shields.io/badge/Engine-NEXORA%20Public%20C%20ABI-2563EB.svg)](#아키텍처-및-nexora-연동)
[![Standard](https://img.shields.io/badge/IHO%20Standard-S--101%20%7C%20S--100%20Part%2015-0D9488.svg)](#주요-기능)
[![Offline](https://img.shields.io/badge/Mode-100%25%20Offline%20Ready-334155.svg)](#지구본-위성-영상)

---

## 📌 목차
1. [개요](#-개요)
2. [아키텍처 및 NEXORA 연동](#-아키텍처-및-nexora-연동)
3. [주요 기능](#-주요-기능)
4. [UI 및 조작 가이드](#-ui-및-조작-가이드)
5. [실행 설정 (`S100Viewer-Global.settings`)](#-실행-설정-s100viewer-globalsettings)
6. [프로젝트 구조](#-프로젝트-구조)
7. [빌드 및 실행](#-빌드-및-실행)
8. [검증 명령](#-검증-명령)
9. [지구본 위성 영상](#-지구본-위성-영상)

---

## 📖 개요

**S100Viewer Global**은 국제수로기구(IHO) **S-100 / S-101** 전자해도(ENC)를 2D 평면 뷰에 머무르지 않고, **실제 3D 지구본 곡면 위에 정확히 정합**하여 표시하는 오프라인 3D 해양 공간정보 뷰어입니다.

- **전용 3D 지구본 뷰포트**: 딥 스페이스 배경과 고해상도 NASA Blue Marble 위성 텍스처(`5,400×2,700` 즉시 부팅 → 백그라운드 `21,600×10,800` 업그레이드) 위에 지리 좌표를 유지한 채 회전·기울이기(`0°~65°`)·커서 앵커 줌을 지원합니다.
- **S-101 PC/Lua 곡면 투영**: `NEXORA.dll`이 렌더링한 공식 S-101 심벌·면·선·수심 표기를 `DataCoverage` 알파 마스크와 `nxScreenToGeo` 역투영 격자로 지구본 곡면에 오차 없이 입힙니다.
- **Part 15 보호 해도 완전 지원**: 신뢰 루트(`CRT`), Permit 및 서명 검증, 호환 OEM 모듈 연산 등록을 거쳐 다중 셀 Exchange Set과 업데이트(`.001`~)를 자동 로드합니다.

![S100Viewer Global Main Screen](assets/main_screen.jpg)

---

## ⚡ 아키텍처 및 NEXORA 연동

```mermaid
flowchart TD
    UI["WPF 3D UI · MainWindow (WindowChrome · White/Ocean-Blue)"] --> Globe["GlobeScene (3D 지구본 · 카메라 · 커서 앵커 줌)"]
    UI --> Curved["CurvedChartBuilder (Parallel.For DataCoverage 마스킹 · 곡면 메시)"]
    UI --> Query["EncLayerBuilder (부표 픽셀 히트 · 측심점 오버레이)"]

    UI --> Session["NexoraChartSession (전용 STA 백그라운드 스레드)"]
    Session --> ABI["NEXORA.dll 공개 C ABI (P/Invoke)"]

    subgraph NEXORA_Core["NEXORA Runtime (win-x64)"]
        ABI --> Part15["IHO S-100 Part 15 (Trust Root · Permit · OEM)"]
        ABI --> Cache["NEXORA.PreparedCache (.nxpc / .nxpr / .nxpd)"]
        ABI --> Render["S-101 FC/PC Lua Portrayal Engine & nxScreenToGeo"]
    end
```

### 핵심 설계 포인트
- **전용 STA 스레드 격리 (`NexoraChartSession`)**: `NEXORA.dll` 초기화·셀 선택·Part 15 인증·렌더링·객체 조회를 전용 STA 스레드에서 직렬화해 UI 스레드 멈춤 없이 비동기 응답을 유지합니다.
- **DPI·해상도 자동 보정 (`ComputePatchRenderSpec`)**: 현재 모니터 DPI(`VisualTreeHelper.GetDpi`)를 반영해 물리 픽셀 기준 1:1 텍셀 밀도와 사방 12% 여백을 확보하며, 울트라와이드·4K 전체 화면 및 창 크기 전환 시에도 패치 해상도와 `targetDisplayScale`을 역보정해 가장자리 끊김이나 뭉개짐을 방지합니다.
- **이중 캐시 구조**:
  - **NEXORA 디스크 준비 캐시**: `%LOCALAPPDATA%\S100Viewer-Global\NEXORA.PreparedCache`에 셀 준비 결과(`.nxpc`/`.nxpr`/`.nxpd`)를 격리 저장해 재시작 후에도 빠르게 적중합니다.
  - **커버리지 폴리곤 캐시 (`_verifiedCoverageCache`)**: 동일 해역 재방문 시 기존 `DataCoverage` 폴리곤을 재사용하고, 표시 모드 전환 시에는 전체 Exchange 재로드 없이 래스터 패치만 즉시 갱신합니다.

---

## 🌟 주요 기능

| 영역 | 기능 상세 |
|---|---|
| **곡면 S-101 해도** | • `Parallel.For` 기반 `DataCoverage` 알파 마스킹 및 `nxScreenToGeo` 3D 곡면 정합<br>• 축척 대역(`ScaleBand`) 기반 자동 셀 전환 (광역 `1:7,190,000` ~ 항만 상세 `1:5,000` 레벨 6 `101KR006*`)<br>• 유효 ENC 영역은 화면 가장자리까지 연속 표시, 무자료/미허가 해역은 위성 배경 유지 |
| **표시 모드 즉시 전환** | • **기본 (`DisplayBase`, 0)** · **표준 (`StandardDisplay`, 1)** · **상세/수심 (`OtherInformation`, 2)** 지원<br>• 전체 카탈로그 재로드 없이 래스터 패치만 재렌더 후 확정 (실패 시 이전 모드 자동 복구) |
| **Part 15 보호 해도** | • `S101_protected=true` 환경에서 IHO 신뢰 루트, `PERMIT.XML`/`PERMIT.SIGN`, OEM DLL 연동<br>• 인증 오류와 무자료 해역을 명확히 구분해 하단 상태바에 안내 |
| **부표 · 측심점 조회** | • 지도 클릭 시 선택된 부표의 `dataset_id`, `source_feature_id`, 위경도 좌표 표시<br>• `nxFindNearestSounding`으로 반경 `10 km` 내 실제 관측 수심·위치·이격 거리 카드 출력 |
| **딥 스페이스 & 로딩바** | • 딥 스페이스 방사형 배경 + 별빛 캔버스 + 화이트·오션블루 커스텀 타이틀바<br>• 해도 로드·패치 갱신 중 하단 네비게이션 바에 진행 인디케이터(`ProgressBar`) 표시 |

---

## 🎮 UI 및 조작 가이드

| 입력 / 메뉴 | 동작 |
|---|---|
| **좌클릭 드래그** | 3D 지구본 회전 (Orbit) |
| **우클릭 드래그** / `Shift + 좌드래그` | 시점 기울이기 (`0° ~ 65°`) |
| **마우스 휠** / 우측 하단 `+` · `−` | 커서 기준 정밀 확대·축소 (Cursor-Anchored Zoom) |
| **지도 좌클릭** | 클릭 지점의 부표 정보 및 반경 `10 km` 내 관측 측심점 조회 |
| **우측 하단 나침반 (`▲ N`)** / `Esc` | 정북 기준 정면(`0°`) 복귀 / 정보 카드 및 패널 닫기 |
| **상단 `해도 ▾`** | 해도 레이어 표시 토글, 자료 설정(모드 전환 · 비보호 `.000` 단일 셀 열기) |
| **상단 `보기 ▾`** | 정면 복귀, 현재 셀 위치 이동, 표시 모드(`Base`/`Standard`/`Other`), 기울기 조절, 조작 도움말 |

---

## ⚙ 실행 설정 (`S100Viewer-Global.settings`)

최초 실행 시 실행 파일 옆 `S100Viewer-Global.default.settings`에서 `S100Viewer-Global.settings`를 생성합니다. 상대 경로는 설정 파일 위치 기준입니다.

| 섹션 | 키 | 설명 |
|---|---|---|
| `[Viewer]` | `view_center_longitude`, `view_center_latitude` | 초기 카메라 중심 경도·위도 |
| `[Viewer]` | `globe_camera_distance`, `view_display_scale` | 초기 카메라 거리(지구본 반지름 단위) 또는 초기 명목 축척(`1:N`, 96 DPI 기준) |
| `[Viewer]` | `display_mode` | SDK 표시 모드 (`0`: DisplayBase, `1`: StandardDisplay, `2`: OtherInformation) |
| `[Viewer]` | `prepared_cache_enabled`, `prepared_cache_maximum_mebibytes`, `prepared_cache_directory` | NEXORA 준비 캐시 활성화, 최대 용량(MiB), 저장 경로 (기본: `%LOCALAPPDATA%\S100Viewer-Global\NEXORA.PreparedCache`) |
| `[S101]` | `S101_feature_catalogue`, `S101_portrayal_catalogue`, `S101_chart` | S-101 FC·PC XML 및 비보호 단일 셀(`.000`) 경로 |
| `[S101]` | `S101_data_root`, `S101_update_data_root` | Base 및 Update Exchange Set 루트 또는 `CATALOG.XML` 경로 |
| `[S101]` | `S101_permit`, `S101_permit_signature`, `part15_trust_root`, `S101_oem_module`, `S101_protected` | Part 15 보호 해도용 Permit·서명·신뢰 루트·OEM DLL 경로 및 보호 플래그 |

> **보안 안내**: Permit, 서명, 제조사 키, 보호 해도 원본(`.000` 등)은 저장소와 로그에 포함하지 않습니다.

---

## 📁 프로젝트 구조

```text
S100Viewer-Global/
├── assets/
│   └── main_screen.jpg                     # README 대표 스크린샷
├── src/
│   ├── S100Viewer.Global.App/              # .NET 8 WPF 3D 지구본 애플리케이션
│   │   ├── Assets/                         # NASA Blue Marble 위성 텍스처 및 앱 아이콘
│   │   ├── MainWindow.xaml(.cs)            # 커스텀 타이틀바, 우주 배경, UI/조회/리로드 제어
│   │   ├── GlobeScene.cs                   # 3D 지구본 메시, 카메라, 좌표 역변환
│   │   ├── CurvedChartBuilder.cs           # DataCoverage 마스킹 및 곡면 해도 빌더
│   │   ├── EncLayerBuilder.cs              # 부표 픽셀 히트 및 측심점 오버레이
│   │   └── GlobalSettings.cs               # INI 스타일 설정 및 기본 캐시 경로 관리
│   └── S100Viewer.Global.NexoraInterop/    # NEXORA 공개 C ABI P/Invoke 래퍼
│       ├── NexoraNative.cs                 # C ABI 구조체·델리게이트 선언
│       ├── NexoraChartSession.cs           # 전용 STA 스레드 기반 SDK 세션 관리
│       └── S101ChartQueryParser.cs         # SDK JSON 객체·커버리지 파서
└── S100Viewer-Global.sln
```

---

## 🛠 빌드 및 실행

빌드 산출물은 표준 `bin/Debug`, `bin/Release` 폴더만 사용합니다.

```powershell
# Release x64 빌드 및 실행
dotnet build .\S100Viewer-Global.sln -c Release -p:Platform=x64
dotnet run --project .\src\S100Viewer.Global.App -c Release -p:Platform=x64
```

- 실행 파일(`src/S100Viewer.Global.App/bin/Release/net8.0-windows/S100Viewer.Global.App.exe`) 옆 `runtime/nexora/win-x64/`에 Release x64 `NEXORA.dll`, `lua51.dll`, `zlib1.dll`이 필요합니다.
- 운영 PC에는 호환되는 **Visual C++ / MFC x64 런타임**이 설치되어 있어야 합니다.

---

## 🧪 검증 명령

```powershell
$exe = (Resolve-Path -LiteralPath '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe').Path
$cfg = (Resolve-Path -LiteralPath '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer-Global.settings').Path

# 1. 보호 한국 해도 통합 스모크 (광역 모드 0/1/2 전환 및 부산항 1:5,000 레벨 6 자동 로드)
[System.Diagnostics.Process]::Start($exe, "--smoke-stage55 `"$cfg`"").WaitForExit()

# 2. 확대/커버리지/캐시 회귀 스모크 및 성능 벤치마크
[System.Diagnostics.Process]::Start($exe, "--smoke-stage51 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--smoke-stage52 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--smoke-stage53 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--smoke-stage54 `"$cfg`"").WaitForExit()
[System.Diagnostics.Process]::Start($exe, "--bench-stage52-first `"$cfg`"").WaitForExit()
```

---

## 🛰 지구본 위성 영상

NASA Earth Observatory Blue Marble Next Generation(`world.200408.3x21600x10800.jpg`, `world.200407.3x5400x2700.jpg`)을 내장합니다.  
[NASA 원본 목록](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-map/) · [NASA 이용 지침](https://www.nasa.gov/nasa-brand-center/images-and-media/)
