# FingerMacro

얼불춤(A Dance of Fire and Ice)용 UnityModManager 모드입니다. 채보를 읽어 양손 타법(어느 손·어느 키로 칠지)을 짜고, 그대로 키를 눌러 보여 줍니다. 키뷰어와 함께 켜 놓고 **타법을 연구하는 용도**입니다.

## 용도 제한

- 타법 연구·연습용입니다.
- 멀티플레이(Together)나 클리어 인증·기록 제출에는 쓰지 마세요.
- 매크로가 켜져 있는 동안에는 화면에 타법 표가 표시됩니다.

## 설치

1. 얼불춤에 UnityModManager를 설치합니다.
2. 릴리스의 `FingerMacro.zip`을 받아 `A Dance of Fire and Ice/Mods/` 아래에 풉니다 (`Mods/FingerMacro/FingerMacro.dll`, `Info.json`).
3. 게임을 켜고 모드 관리자에서 FingerMacro를 켭니다.

## 쓰는 법

- `F9`: 매크로 켜기/끄기. 켠 뒤 레벨을 시작하면 그 자리부터 칩니다.
- 모드 설정에서 키 배치, 2키 기준·1키 기준·한계 손속도(체감 BPM), 셋잇단 처리(자동 / 3키 / 4키) 등을 바꿉니다.
- 맵마다 타일 번호로 손을 지정하거나(`8591R 8695L`), 구간별 셋잇단 처리를 지정할 수 있습니다(`1570-1627:4`).
- 화면의 타법 표는 마우스로 옮기고 오른쪽 아래 모서리로 크기를 조절합니다.
- 짠 타법은 레벨을 시작할 때마다 `Mods/FingerMacro/last_plan.txt`에 저장됩니다.

## 저장되는 파일

레벨을 시작할 때마다 `Mods/FingerMacro` 폴더에 아래 파일을 덮어씁니다. 마지막으로 시작한 맵 것만 남습니다.

- `last_plan.txt` — 그때 짠 타법 표
- `last_notes.csv` — 그 맵의 타격 시각

참고:

- 내 PC에만 저장되고 어디로도 전송되지 않습니다.
- 체크포인트에서 시작하면 그 자리부터만 기록됩니다.
- 기록되는 것은 "이렇게 치려고 한 계획"이고, 실제로 들어간 입력은 기록하지 않습니다.

## 빌드

.NET SDK가 필요합니다. `FingerLab.csproj`의 `GameDir`을 자기 게임 설치 경로로 바꾼 뒤:

```
dotnet build -c Release
```

결과물은 `bin/Release/net48/FingerMacro.dll`입니다.

## 파일

- `Main.cs` — 모드 진입점, 설정 화면, 화면 타법 표
- `Planner.cs` — 타법 배정(칸 나누기, 손 배정, 손가락 배정)
- `Engine.cs` — 정해진 시각에 키를 보내는 스레드
- `Native.cs` — 키 입력·시계
