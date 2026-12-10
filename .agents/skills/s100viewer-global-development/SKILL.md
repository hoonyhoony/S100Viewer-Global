---
name: s100viewer-global-development
description: S100Viewer-Global의 C# WPF 지구본, 경위도 좌표 변환, NEXORA 공개 C ABI 연동 및 ENC 표시·조회 개발과 검증에 사용한다.
---

# S100Viewer-Global 개발

## 프로젝트 경계

새 C# 앱에서 오프라인 지구본을 탐색하고 NEXORA가 읽은 S-101 객체를 지리 위치에 표시하는 것이 목표다. 현재 구현과 실행 명령은 저장소의 `README.md`를 먼저 본다.

- `S100Viewer.Global.App`은 카메라, 지표 표시, UI와 클릭 좌표를 담당한다. `S100Viewer.Global.NexoraInterop`은 공개 C ABI 호출과 네이티브 수명을 관리한다.
- 빌드와 테스트는 표준 `bin\Debug` 및 `bin\Release` 경로만 사용한다. `bin\` 아래에 별도 `*-Preview`·임시 폴더를 만들지 말고, 정식 `Release`/`Debug` 빌드 산출물을 직접 실행해 검증한다.
- SDK 계약은 `C:/Projects/[Private]/NEXORA/NEXORA/include/nexora.h`와 해당 공개 API의 구현에서 확인한다. 유사한 P/Invoke 사용은 M-TRIS의 `src/MTRIS.NexoraInterop`을 읽기 전용으로 참고할 수 있다.
- 표면 영상과 지구본 자원은 로컬 파일 또는 내장 리소스로 공급한다. 온라인 지도·토큰·최초 실행 다운로드를 요구하는 경로를 추가하지 않는다.

## ENC를 연동할 때

- EXE 옆 `S100Viewer-Global.settings`는 공통 `[S101]`과 `[Viewer]` 섹션을 사용한다. 새 입력은 기존 `GlobalSettings`를 통해 전달한다. 파일 경로는 설정 파일 기준으로 풀고, 키 원문을 저장하거나 출력하지 않는다.

- 이미 배포한 DLL의 ABI 버전, 호출 규약, 구조체 크기·정렬, UTF-8, 반환 코드, Context 소유 스레드를 실제 헤더와 대조한다. 조회 버퍼는 문서의 크기 조회 → 할당 → 복사 계약을 따른다.
- 처음에는 사용 권한이 확인된 소수 셀에서 렌더와 조회를 검증한다. `nxQueryLoadedChartObjects`는 업데이트가 병합된 로드 셀의 **원본 형상과 속성**을 준다. PC/Lua로 결정된 심볼, 표시 우선순위, ECDIS 적합성을 자동 보장하는 자료로 취급하지 않는다.
- 지리 입력은 WGS 84 경도·위도 순서와 도 단위를 명시한다. 지구본의 표시 위치, 클릭 역변환, SDK 조회가 같은 좌표 기준을 사용해야 한다. WPF DIP와 장치 픽셀의 변환은 렌더링 경계에서 한 번 적용한다.
- 화면에 그린 객체는 출처 셀과 원본 객체 ID로 연결한다. 조회 결과가 화면에 표시된 객체인지 대조하고, 가장 가까운 측심점 수심과 임의 좌표의 보간 수심을 구분한다.

## 완료 판단

지정된 동작을 Debug·Release x64에서 확인한다. 화면이 바뀌면 실제 프레임을, 데이터 연동이 바뀌면 실제 셀과 오류 후 복구를 확인한다. 지구본 배경을 그린 결과와 ENC 표시·조회 결과를 각각 기록한다.
