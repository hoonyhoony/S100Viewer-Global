# S100Viewer Global

NEXORA 공개 C ABI를 적용하기 위한 독립 C# WPF 지구본 앱입니다. Windows x64와 .NET 8 Desktop Runtime을 사용합니다.

## 실행

```powershell
dotnet build .\S100Viewer-Global.sln -c Release
dotnet run --project .\src\S100Viewer.Global.App -c Release
```

지구본을 드래그하면 회전하고 휠로 확대·축소합니다. 실행 파일 폴더에 준비된 NEXORA DLL을 찾아 시작할 때 SDK 버전과 ABI를 확인합니다. **NEXORA DLL 확인** 버튼에서 다른 로컬 사본을 지정할 수 있습니다.

기본 S-101 런타임은 `runtime/nexora/win-x64/`의 Release x64 `NEXORA.dll`, `lua51.dll`, `zlib1.dll`입니다. 빌드와 게시 시 같은 상대 경로로 복사됩니다. `manifest.json`에서 복사 원본과 SHA-256을 확인할 수 있습니다. 운영 Windows PC에는 호환되는 Visual C++ 및 MFC x64 런타임이 필요합니다. 이 구성이 설치된 개발 PC에서 실행을 확인했습니다.

## 현재 범위

- **App**은 로컬 NASA Blue Marble 기반의 WPF 3D 지구본, 회전·확대·초기 위치 복귀를 제공합니다.
- **NexoraInterop**은 공개 ABI와 버전을 확인합니다. 지구본 실행에는 SDK가 필요하지 않습니다.
- 첫 화면은 이미지 지구본입니다. S-101 장면 로딩, 지표에 얹는 ENC 레이어, 객체 조회는 다음 작업 범위입니다. 해도 자료는 번들에 포함하지 않습니다.
- 프로젝트에 외부 NuGet 패키지나 온라인 지도 서비스 의존성은 없습니다. 기존 NEXORA, S100Viewer, M-TRIS 폴더는 참고용입니다.

## 실행 설정

앱은 EXE 옆의 `S100Viewer-Global.settings`를 읽습니다. 최초 실행 때 같은 폴더의 `S100Viewer-Global.default.settings`에서 생성하며, 이후 사용자 파일이 있으면 그 파일을 읽습니다. 수정 후 앱을 다시 실행하면 초기 카메라에 반영됩니다. 상대 경로는 설정 파일이 있는 폴더에서 계산합니다.

| 섹션 | 키 | 적용 범위 |
|---|---|---|
| `[Viewer]` | `view_center_longitude`, `view_center_latitude`, `globe_camera_distance` | 초기 위치·확대와 **처음 위치** 동작에 적용합니다. 거리 단위는 현재 지구본 반지름입니다. M-TRIS의 평면 `view_scale`·`view_bounds`와 의미가 달라 초기 카메라에 적용하지 않습니다. |
| `[S101]` | `S101_feature_catalogue`, `S101_portrayal_catalogue`, `S101_chart` | 단일 셀용 FC·PC·해도 경로입니다. 빈 값은 미지정입니다. |
| `[S101]` | `S101_data_root`, `S101_update_data_root` | Base·Update Exchange Set 루트 또는 `CATALOG.XML` 경로입니다. 3단계에서 확인·선택 규칙을 연결합니다. |
| `[S101]` | `S101_permit`, `S101_permit_signature`, `part15_trust_root`, `S101_protected` | 보호 자료 단계에 사용할 파일 경로와 플래그입니다. 값은 사용자 환경에서 지정하며, 키·자격증명 원문은 settings에 기록하지 않습니다. |

현재 앱은 `[S101]`을 관리 모델로 읽고, 실제 해도 열기는 1단계부터 진행합니다. 보호 S-101은 승인된 OEM 연동과 Permit·서명·신뢰 자료가 별도로 필요합니다. S-102·104·111과 S-124/128은 사용하는 단계에서 선택 DLL과 각 모듈의 의존성을 준비합니다.

## 개발 문서

- [전체 로드맵](docs/S100Viewer-Global-Roadmap.ko.md)
- [다른 AI에 전달할 첫 실해도 연동 지시서](docs/S100Viewer-Global-Work-Order.ko.md)

## 확인용 명령

`--smoke`는 지구본의 텍스처, 회전·확대 상태와 실제 프레임을 확인합니다. 번들 DLL이 있으면 해당 복사본의 ABI도 확인합니다. 다른 사본을 시험하려면 `NEXORA.dll`의 절대 경로를 추가로 전달합니다. 정상 종료 코드는 0입니다.

```powershell
$exe = (Resolve-Path '.\src\S100Viewer.Global.App\bin\Release\net8.0-windows\S100Viewer.Global.App.exe').Path
(Start-Process -FilePath $exe -ArgumentList '--smoke' -WindowStyle Hidden -Wait -PassThru).ExitCode
```

## 지구본 이미지

NASA Earth Observatory의 Blue Marble Next Generation, 2004년 7월 전 지구 JPEG `world.200407.3x5400x2700.jpg`를 내장합니다. 로컬 S100Viewer 보관본에서 원본을 복사했습니다. [NASA 원본 목록](https://science.nasa.gov/earth/earth-observatory/blue-marble-next-generation/base-map/) · [NASA 이용 지침](https://www.nasa.gov/nasa-brand-center/images-and-media/)
