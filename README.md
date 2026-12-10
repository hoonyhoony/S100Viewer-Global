# S100Viewer Global

NEXORA 공개 C ABI를 사용하는 Windows x64 / .NET 8 기반 오프라인 C# WPF 3D 지구본 뷰어입니다.

## 실행

```powershell
dotnet build .\S100Viewer-Global.sln -c Release
dotnet run --project .\src\S100Viewer.Global.App -c Release
```

- 실행 파일 옆 `runtime/nexora/win-x64/`의 Release x64 `NEXORA.dll`, `lua51.dll`, `zlib1.dll`을 사용하며, 운영 PC에는 호환되는 Visual C++ / MFC x64 런타임이 필요합니다.

## 주요 기능

- **오프라인 3D 지구본**: 로컬 NASA Blue Marble(`21,600×10,800` 기본, 디코딩 실패 시 `5,400×2,700` 폴백) 기반 3D 지구본
- **카메라 조작**: 좌드래그 회전 · 우드래그(`Shift+좌드래그`/슬라이더) 기울이기(`0°~65°`) · 휠 확대/축소 · `정면 0°` / `처음 위치` 복귀
- **S-101 단일 셀 / 다중 셀(Exchange Set)**: 비보호 단일 셀(`S101_chart`) 및 로컬 카탈로그(`S101_data_root`) 기반 가시 해역 자동 셀 전환, 해안선·부표 3D 표시
- **부표 선택 및 측심점 조회**: 클릭한 부표(`dataset_id`, `source_feature_id`, 좌표) 식별 및 반경 `10 km` 내 실제 관측 측심점(`nxFindNearestSounding`) 표시

## 실행 설정

최초 실행 시 EXE 옆 `S100Viewer-Global.default.settings`에서 `S100Viewer-Global.settings`를 생성합니다. 상대 경로는 설정 파일 위치 기준입니다.

| 섹션 | 키 | 설명 |
|---|---|---|
| `[Viewer]` | `view_center_longitude`, `view_center_latitude`, `globe_camera_distance` | 초기 카메라 위치와 거리(지구본 반지름 단위) |
| `[S101]` | `S101_feature_catalogue`, `S101_portrayal_catalogue`, `S101_chart` | 단일 셀용 FC·PC·비보호 `.000` 경로 |
| `[S101]` | `S101_data_root`, `S101_update_data_root` | Base·Update Exchange Set 루트 또는 `CATALOG.XML` 경로 |
| `[S101]` | `S101_permit`, `S101_permit_signature`, `part15_trust_root`, `S101_protected` | 후속 보호 자료 단계용 설정 (현재 `S101_protected=true` 미지원) |

## 기본 확인 명령

```powershell
$exe = (Resolve-Path '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe').Path
[System.Diagnostics.Process]::Start($exe, '--smoke').WaitForExit()
```

## 지구본 이미지

NASA Earth Observatory Blue Marble Next Generation(`world.200408.3x21600x10800.jpg`, `world.200407.3x5400x2700.jpg`)을 내장합니다. [NASA 원본 목록](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-map/) · [NASA 이용 지침](https://www.nasa.gov/nasa-brand-center/images-and-media/)
