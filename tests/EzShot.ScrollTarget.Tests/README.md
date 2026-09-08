# 스크롤 대상 계약 시험

일반 실행은 계약·MTA 작업수·SDK ABI·자체 표준 스크롤 패널 시험 12개를 실행합니다.

```powershell
dotnet test tests/EzShot.ScrollTarget.Tests/EzShot.ScrollTarget.Tests.csproj
```

## 화면 점 탐지 수동 검수

`ScrollCaptureOverlayHitTests`는 실제 화면에서 자체 창 위의 UIA 점 탐지를 비교하므로 기본 실행에서 건너뜁니다. 다른 앱의 최상위 창이나 사용자 조작이 없는 전용 데스크톱에서 실행하세요. 시험은 외부 창을 내리거나 이동하지 않습니다.

```powershell
$env:EZSHOT_RUN_DESKTOP_PROBES = '1'
try {
    dotnet test tests/EzShot.ScrollTarget.Tests/EzShot.ScrollTarget.Tests.csproj --filter Category=ManualDesktop --logger 'console;verbosity=detailed'
}
finally {
    Remove-Item Env:EZSHOT_RUN_DESKTOP_PROBES
}
```

이 표본은 시험 STA와 UIA MTA의 DPI 문맥을 모니터별 물리 좌표로 맞춥니다. 제품과 같은 색키·클릭 통과·비활성 오버레이의 본문과 안내 위치를 조회하고, 클릭 통과 스타일을 제거한 대조군도 확인합니다. 자체 창이 실제 조회 위치에 없으면 외부 UIA 요소를 탐색하지 않고 실패합니다.

2026-09-07 단독 실행에서는 동일 스타일 네 위치가 모두 아래 자체 대상 HWND를 반환했고, 클릭 통과 제거 대조군은 오버레이 HWND를 반환했습니다. 공유 데스크톱의 전체 실행에서는 다른 최상위 창이 조회 위치를 차지해 사전 조건이 실패했습니다. 따라서 이 표본은 일반 CI의 회귀 기준이나 실제 WinUI·Chrome 조합의 성공 근거로 사용하지 않습니다.
