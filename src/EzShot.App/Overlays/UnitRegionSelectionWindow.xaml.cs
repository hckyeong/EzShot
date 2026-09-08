using System.Runtime.InteropServices;
using EzShot.App.Services;
using EzShot.Core.Capture;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace EzShot.App.Overlays;

public sealed partial class UnitRegionSelectionWindow : Window
{
    private static readonly object FailedHookRetentionGate = new();
    private static readonly List<FailedHookRegistration> FailedHookRegistrations = [];

    private const int BorderThickness = 4;
    private const int DwmColorNone = unchecked((int)0xFFFFFFFE);
    private const int DwmWindowAttributeWindowCornerPreference = 33;
    private const int DwmWindowAttributeBorderColor = 34;
    private const int DwmWindowCornerPreferenceDoNotRound = 1;
    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const int HcAction = 0;
    private const int RgnDiff = 4;
    private const int RgnError = 0;
    private const int WhKeyboardLl = 13;
    private const int WhMouseLl = 14;
    private const nint HwndTopmost = -1;
    private const nint OverlayTransparentColorKey = 0;
    private const nint WmKeyDown = 0x0100;
    private const nint WmLbuttonDown = 0x0201;
    private const nint WmLbuttonUp = 0x0202;
    private const nint WmMouseMove = 0x0200;
    private const uint LwaColorKey = 0x00000001;
    private const uint SwpFrameChanged = 0x0020;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpShowWindow = 0x0040;
    private const nint WsBorder = 0x00800000;
    private const nint WsCaption = 0x00C00000;
    private const nint WsDlgFrame = 0x00400000;
    private const nint WsMaximizeBox = 0x00010000;
    private const nint WsMinimizeBox = 0x00020000;
    private const nint WsSysMenu = 0x00080000;
    private const nint WsThickFrame = 0x00040000;
    private const nint WsExLayered = 0x00080000;
    private const nint WsExNoActivate = 0x08000000;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExTransparent = 0x00000020;
    private const nint FramelessStyleMask =
        WsBorder |
        WsCaption |
        WsDlgFrame |
        WsMaximizeBox |
        WsMinimizeBox |
        WsSysMenu |
        WsThickFrame;

    private readonly TaskCompletionSource<UnitRegionSelectionResult?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly UnitRegionDetectionService _detectionService;
    private readonly ScrollCaptureTargetResolver? _scrollResolver;
    private readonly ScrollCaptureDiagnosticSession? _diagnostics;
    private readonly HookProc _keyboardHookProc;
    private readonly HookProc _mouseHookProc;
    private readonly nint _hwnd;
    private nint _keyboardHookHandle;
    private nint _mouseHookHandle;
    private bool _isCancellationPending;
    private bool _isClosing;
    private bool _isDetectionQueued;
    private bool _isKeyboardUnhookAttempted;
    private bool _isMouseUnhookAttempted;
    private bool _isSelectionClickActive;
    private bool _isSelectionClickUpReceived;
    private bool _isSelectionFinalized;
    private bool _isSelectionStarted;
    private PointInt32 _pendingDetectionPoint;
    private PointInt32 _selectionClickPoint;
    private UnitRegionSelectionResult? _currentTarget;
    private Exception? _hookCleanupFailure;
    private UnitRegionSelectionResult? _pendingResult;
    private UnitRegionSelectionResult? _selectionClickHighlightedTarget;
    private ScrollCaptureTarget? _currentScrollTarget;
    private ScrollCaptureTarget? _selectionClickScrollTarget;
    private ScrollCaptureTarget? _pendingScrollTarget;
    private CancellationTokenSource? _hoverCancellation;
    private CancellationTokenSource? _clickValidationCancellation;
    private long _hoverGeneration;
    private long _displayedScrollGeneration = -1;
    private bool _isSelectionValidationPending;
    private Exception? _scrollSelectionFailure;
    private ScreenRect? _displayedCandidateBounds;
    private uint _displayedCandidateDpi;

    // 단위영역 탐지기를 보관하고 선택 오버레이의 네이티브 창을 구성합니다.
    public UnitRegionSelectionWindow(UnitRegionDetectionService detectionService)
        : this(detectionService, null, null)
    {
    }

    // 기존 탐지와 창 설정을 유지하며 선택적 탐지기와 실행 진단을 구성합니다.
    public UnitRegionSelectionWindow(UnitRegionDetectionService detectionService,
        ScrollCaptureTargetResolver? resolver, ScrollCaptureDiagnosticSession? diagnostics)
    {
        _detectionService = detectionService ?? throw new ArgumentNullException(nameof(detectionService));
        _scrollResolver = resolver;
        _diagnostics = diagnostics;

        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        _mouseHookProc = MouseHookCallback;
        _keyboardHookProc = KeyboardHookCallback;

        Closed += UnitRegionSelectionWindow_Closed;
        try
        {
            ConfigureWindow();
        }
        catch (Exception exception)
        {
            _diagnostics?.Fail("SC-SELECT", exception, "선택 창을 표시할 준비를 하지 못했습니다.");
            CleanupFailedSelectionStart();
            throw;
        }
    }

    // 기존 단위영역 선택 구성에 스크롤 본문 탐지 기능만 추가합니다.
    public UnitRegionSelectionWindow(UnitRegionDetectionService detectionService, ScrollCaptureTargetResolver resolver)
        : this(detectionService, resolver ?? throw new ArgumentNullException(nameof(resolver)), null)
    {
    }

    // 공통 선택 완료 작업을 관찰한 뒤 재검증된 스크롤 본문을 반환합니다.
    public async Task<ScrollCaptureTarget?> SelectScrollTargetAsync()
    {
        if (_scrollResolver is null)
            throw new InvalidOperationException("스크롤 본문 탐지기가 지정되지 않았습니다.");
        var result = await SelectWithTargetAsync();
        return result is null ? null : _pendingScrollTarget;
    }

    // 기존 호출자에게 상세 선택 결과의 후보만 투영해 반환합니다.
    public async Task<UnitRegionCandidate?> SelectAsync()
    {
        var result = await SelectWithTargetAsync();
        return result?.Candidate;
    }

    // 훅과 오버레이를 한 번 시작하고 대상 정보가 포함된 선택 결과를 반환합니다.
    public Task<UnitRegionSelectionResult?> SelectWithTargetAsync()
    {
        if (_isSelectionStarted)
        {
            return _completion.Task;
        }

        _isSelectionStarted = true;
        _diagnostics?.EnterStage(ScrollCaptureStage.Selecting, "선택 훅 설치 및 최초 후보 조회");
        try
        {
            InstallHooks();
            Activate();
            MoveToTopmost();
            if (_scrollResolver is not null) ShowScrollCandidate(null, _hoverGeneration);
            UpdateCurrentCandidate();
        }
        catch (Exception exception)
        {
            _diagnostics?.Fail("SC-SELECT", exception, "선택 훅 설치 또는 최초 표시가 실패했습니다.");
            CleanupFailedSelectionStart();
            throw;
        }

        return _completion.Task;
    }

    // 투명한 비활성 최상위 테두리 창 스타일을 적용합니다.
    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = false;
        }

        AppWindow.IsShownInSwitchers = false;
        AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1, 1));

        var currentWindowStyle = GetWindowStyle(_hwnd);
        SetWindowStyle(_hwnd, currentWindowStyle & ~FramelessStyleMask);

        var currentExtendedStyle = GetExtendedWindowStyle(_hwnd);
        SetExtendedWindowStyle(
            _hwnd,
            currentExtendedStyle | WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate);
        if (!SetLayeredWindowAttributes(_hwnd, (uint)OverlayTransparentColorKey, 0, LwaColorKey))
        {
            throw new InvalidOperationException(
                $"단위영역 선택 창의 투명 속성을 적용하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }

        ApplyDwmVisualCleanup();
        ApplyWindowStyleChanges();
    }

    // 전역 마우스와 키보드 저수준 훅을 순서대로 설치합니다.
    private void InstallHooks()
    {
        var moduleHandle = GetModuleHandle(null);
        if (moduleHandle == nint.Zero)
        {
            throw new InvalidOperationException(
                $"단위영역 선택 모듈 핸들을 가져오지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }

        _mouseHookHandle = SetWindowsHookEx(WhMouseLl, _mouseHookProc, moduleHandle, 0);
        if (_mouseHookHandle == nint.Zero)
        {
            throw new InvalidOperationException($"단위영역 마우스 훅을 등록하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }

        _keyboardHookHandle = SetWindowsHookEx(WhKeyboardLl, _keyboardHookProc, moduleHandle, 0);
        if (_keyboardHookHandle == nint.Zero)
        {
            var keyboardHookError = Marshal.GetLastWin32Error();
            var exception = new InvalidOperationException($"단위영역 키보드 훅을 등록하지 못했습니다. Win32 오류: {keyboardHookError}");
            _diagnostics?.Fail("SC-SELECT", exception, "선택 키보드 훅 설치에 실패했습니다.");
            _isClosing = true;
            UninstallHooks();
            throw exception;
        }
    }

    // 창이 닫힌 뒤 훅과 이벤트를 정리하고 보관한 결과로 대기 작업을 완료합니다.
    private void UnitRegionSelectionWindow_Closed(object sender, WindowEventArgs args)
    {
        _isClosing = true;
        CancelScrollResolution();
        Closed -= UnitRegionSelectionWindow_Closed;
        UninstallHooks();
        if (_hookCleanupFailure is not null)
        {
            _completion.TrySetException(_hookCleanupFailure);
            return;
        }

        if (_scrollSelectionFailure is not null)
        {
            _completion.TrySetException(_scrollSelectionFailure);
            return;
        }

        _completion.TrySetResult(_pendingResult);
    }

    // 마우스 훅에서는 좌표와 버튼 상태만 기록하고 UI 큐에 처리를 위임합니다.
    private nint MouseHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (_isClosing)
        {
            return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        if (nCode == HcAction && TryReadMousePoint(lParam, out var point))
        {
            if (wParam == WmMouseMove)
            {
                QueueCandidateDetection(point);
            }
            else if (wParam == WmLbuttonDown)
            {
                if (TryQueueSelectionClick(point))
                {
                    return 1;
                }
            }
            else if (wParam == WmLbuttonUp && TryQueueSelectionClickRelease())
            {
                return 1;
            }
        }

        return CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
    }

    // 이동 좌표를 최신 값으로 합치고 후보 탐지를 UI 큐에 한 번만 등록합니다.
    private void QueueCandidateDetection(PointInt32 point)
    {
        if (_isClosing || _isSelectionFinalized || _isSelectionClickActive)
        {
            return;
        }

        _pendingDetectionPoint = point;
        if (_scrollResolver is not null) _hoverGeneration++;
        if (_isDetectionQueued)
        {
            return;
        }

        _isDetectionQueued = true;
        if (!DispatcherQueue.TryEnqueue(ProcessQueuedCandidateDetection))
        {
            _isDetectionQueued = false;
        }
    }

    // 합쳐진 마지막 이동 좌표에서 실제 후보를 탐지해 강조 상태를 갱신합니다.
    private void ProcessQueuedCandidateDetection()
    {
        _isDetectionQueued = false;
        if (_isClosing || _isSelectionFinalized || _isSelectionClickActive)
        {
            return;
        }

        UpdateCurrentTarget(_pendingDetectionPoint);
    }

    // 표시 후보를 고정하고 연속 클릭의 마지막 버튼 놓기까지 소비하며 재검증을 등록합니다.
    private bool TryQueueSelectionClick(PointInt32 point)
    {
        if (_isClosing)
        {
            return false;
        }

        if (_isSelectionClickActive)
        {
            _isSelectionClickUpReceived = false;
            return true;
        }

        _isSelectionClickActive = true;
        _isSelectionClickUpReceived = false;
        _selectionClickPoint = point;
        _selectionClickScrollTarget = _scrollResolver is not null
            && _displayedScrollGeneration == _hoverGeneration
            && _currentScrollTarget is not null
            && Contains(_currentScrollTarget.CaptureBounds, point)
                ? _currentScrollTarget
                : null;
        _isSelectionValidationPending = _scrollResolver is not null;
        _selectionClickHighlightedTarget = _currentTarget is not null
            && Contains(_currentTarget.Candidate.Bounds, point)
                ? _currentTarget
                : null;

        if (DispatcherQueue.TryEnqueue(ProcessSelectionClick))
        {
            return true;
        }

        ResetSelectionClick();
        return false;
    }

    // 소비한 클릭의 버튼 놓기 이벤트를 기록하고 UI 큐에서 종료 여부를 처리합니다.
    private bool TryQueueSelectionClickRelease()
    {
        if (!_isSelectionClickActive)
        {
            return false;
        }

        _isSelectionClickUpReceived = true;
        _ = DispatcherQueue.TryEnqueue(FinishSelectionClickAfterRelease);
        return true;
    }

    // 클릭 좌표의 실제 후보를 다시 찾아 강조 후보와 같을 때만 결과를 확정합니다.
    private void ProcessSelectionClick()
    {
        if (_isClosing || !_isSelectionClickActive)
        {
            return;
        }

        if (_scrollResolver is not null)
        {
            _ = ProcessScrollSelectionClickAsync();
            return;
        }

        UnitRegionSelectionResult? clickedTarget;
        _diagnostics?.EnterStage(ScrollCaptureStage.Confirming, "클릭 좌표 후보 재조회");
        try
        {
            clickedTarget = _detectionService.DetectTargetAtPoint(_selectionClickPoint);
        }
        catch (Exception exception)
        {
            clickedTarget = null;
            if (_diagnostics is not null)
            {
                FailSelection("SC-CONFIRM", exception, "클릭 위치의 후보 조회에 실패했습니다.");
                return;
            }
        }

        if (clickedTarget is null)
        {
            _diagnostics?.RecordSelectionUnavailable("클릭 위치에 선택 가능한 후보가 없습니다.");
            _currentTarget = null;
            UpdateCandidate(null);
        }
        else if (!HasSameSelectionTarget(_selectionClickHighlightedTarget, clickedTarget))
        {
            _diagnostics?.RecordSelectionUnavailable("표시한 후보와 클릭 시점의 대상 또는 경계가 달라 새 후보를 표시했습니다.");
            _currentTarget = clickedTarget;
            UpdateCandidate(clickedTarget.Candidate);
        }
        else
        {
            RecordDiagnosticTarget(clickedTarget);
            _diagnostics?.MarkStageSucceeded(ScrollCaptureStage.Confirming);
            _pendingResult = clickedTarget;
            _isSelectionFinalized = true;
        }

        if (_isSelectionClickUpReceived)
        {
            FinishSelectionClickAfterRelease();
        }
    }

    // 클릭의 down과 up을 모두 소비한 뒤 확정 또는 취소를 종료하고 불일치는 재선택합니다.
    private void FinishSelectionClickAfterRelease()
    {
        if (!_isSelectionClickActive || !_isSelectionClickUpReceived || _isClosing)
        {
            return;
        }

        if (_isCancellationPending)
        {
            RequestClose(null);
            return;
        }

        if (_isSelectionValidationPending)
        {
            return;
        }

        if (_isSelectionFinalized)
        {
            RequestClose(_pendingResult);
            return;
        }

        ResetSelectionClick();
    }

    // 키보드 훅에서는 Esc 상태만 확인하고 실제 취소와 창 닫기를 UI 큐에 위임합니다.
    private nint KeyboardHookCallback(int nCode, nint wParam, nint lParam)
    {
        if (_isClosing)
        {
            return CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
        }

        if (nCode == HcAction && wParam == WmKeyDown)
        {
            var virtualKey = Marshal.ReadInt32(lParam);
            if (virtualKey == (int)VirtualKey.Escape)
            {
                if (DispatcherQueue.TryEnqueue(CancelSelection))
                {
                    return 1;
                }
            }
        }

        return CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    // 선택 시작 시 현재 커서의 상세 후보를 찾아 최초 강조 상태를 만듭니다.
    private void UpdateCurrentCandidate()
    {
        _diagnostics?.EnterStage(ScrollCaptureStage.Selecting, "현재 커서 후보 조회");
        try
        {
            if (_diagnostics is not null)
            {
                if (!GetCursorPos(out var cursor))
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "선택 커서 좌표를 조회하지 못했습니다.");
                _currentTarget = _detectionService.DetectTargetAtPoint(cursor);
            }
            else
            {
                _currentTarget = _detectionService.DetectTargetAtCursor();
            }
            if (_scrollResolver is not null)
            {
                _ = ResolveScrollCandidateAsync(_currentTarget, ++_hoverGeneration);
                return;
            }
            UpdateCandidate(_currentTarget?.Candidate);
        }
        catch (Exception exception)
        {
            _currentTarget = null;
            if (_diagnostics is not null)
            {
                FailSelection("SC-SELECT", exception, "현재 커서 위치의 후보 조회에 실패했습니다.");
                return;
            }
            if (_scrollResolver is not null)
            {
                HideFailedScrollCandidate();
                return;
            }
            UpdateCandidate(null);
        }
    }

    // 지정 좌표의 상세 후보를 탐지해 현재 강조 대상으로 반영합니다.
    private void UpdateCurrentTarget(PointInt32 point)
    {
        _diagnostics?.EnterStage(ScrollCaptureStage.Selecting, "이동 위치 후보 조회");
        try
        {
            _currentTarget = _detectionService.DetectTargetAtPoint(point);
            if (_scrollResolver is not null)
            {
                _ = ResolveScrollCandidateAsync(_currentTarget, _hoverGeneration);
                return;
            }
            UpdateCandidate(_currentTarget?.Candidate);
        }
        catch (Exception exception)
        {
            _currentTarget = null;
            if (_diagnostics is not null)
            {
                FailSelection("SC-SELECT", exception, "이동 위치의 후보 조회에 실패했습니다.");
                return;
            }
            if (_scrollResolver is not null)
            {
                HideFailedScrollCandidate();
                return;
            }
            UpdateCandidate(null);
        }
    }

    // 이동 요청마다 이전 작업을 취소하고 최신 위치의 본문만 비동기로 표시합니다.
    private async Task ResolveScrollCandidateAsync(UnitRegionSelectionResult? selection, long generation)
    {
        using var cancellation = new CancellationTokenSource();
        try
        {
            _hoverCancellation?.Cancel();
            _hoverCancellation = cancellation;
            ShowScrollCandidate(null, generation, selection is null
                ? "이 위치에서 스크롤할 창을 찾지 못했습니다."
                : null);
            if (selection is null) return;
            var resolution = await _scrollResolver!.ResolveAsync(selection, cancellation.Token);
            if (_isClosing || cancellation.IsCancellationRequested || generation != _hoverGeneration
                || _isSelectionClickActive || _isSelectionFinalized) return;
            ShowScrollCandidate(resolution.Target, generation, resolution.FailureReason);
        }
        catch (OperationCanceledException)
        {
            // 더 최신 위치나 취소 요청이 기존 탐지를 대체한 경우 결과를 버립니다.
        }
        catch
        {
            if (!_isClosing && generation == _hoverGeneration && !_isSelectionClickActive)
                HideFailedScrollCandidate();
        }
        finally
        {
            if (ReferenceEquals(_hoverCancellation, cancellation)) _hoverCancellation = null;
        }
    }

    // 표시된 본문을 실제 클릭 좌표로 다시 검증하고 버튼 놓기 이후에만 확정합니다.
    private async Task ProcessScrollSelectionClickAsync()
    {
        using var cancellation = new CancellationTokenSource();
        try
        {
            if (_isClosing || _isCancellationPending) return;
            _hoverCancellation?.Cancel();
            _clickValidationCancellation = cancellation;
            var generation = ++_hoverGeneration;
            var highlightedTarget = _selectionClickScrollTarget;
            var clickedTarget = _detectionService.DetectTargetAtPoint(_selectionClickPoint);
            if (clickedTarget is null)
            {
                ShowScrollCandidate(null, generation, "이 위치에서 스크롤할 창을 찾지 못했습니다.");
                return;
            }

            var sameWindow = highlightedTarget is not null
                && Contains(highlightedTarget.CaptureBounds, _selectionClickPoint)
                && HasSameSelectionTarget(highlightedTarget.WindowSelection, clickedTarget);
            _diagnostics?.EnterStage(ScrollCaptureStage.Confirming, "스크롤 영역 재검증");
            RenderCandidateBounds(highlightedTarget?.CaptureBounds);
            var resolution = sameWindow
                ? await _scrollResolver!.RevalidateAsync(
                    highlightedTarget!.WithWindowSelection(clickedTarget), cancellation.Token)
                : await _scrollResolver!.ResolveAsync(clickedTarget, cancellation.Token);
            if (_isClosing || _isCancellationPending || cancellation.IsCancellationRequested) return;

            var target = resolution.Target;
            if (sameWindow && target is not null
                && target.CaptureBounds == highlightedTarget!.CaptureBounds
                && target.Source == highlightedTarget.Source
                && target.NativeScrollWindowHandle == highlightedTarget.NativeScrollWindowHandle
                && target.RuntimeId.SequenceEqual(highlightedTarget.RuntimeId)
                && HasSameSelectionTarget(highlightedTarget.WindowSelection, target.WindowSelection))
            {
                _pendingScrollTarget = target;
                _pendingResult = target.WindowSelection;
                _isSelectionFinalized = true;
            }
            else
            {
                ShowScrollCandidate(target, generation, resolution.FailureReason);
            }
        }
        catch (OperationCanceledException)
        {
            // 취소된 클릭 검증은 선택 결과를 만들지 않습니다.
        }
        catch
        {
            if (!_isClosing && !_isCancellationPending) HideFailedScrollCandidate();
        }
        finally
        {
            if (ReferenceEquals(_clickValidationCancellation, cancellation)) _clickValidationCancellation = null;
            _isSelectionValidationPending = false;
            if (!_isClosing && _isSelectionClickUpReceived) FinishSelectionClickAfterRelease();
        }
    }

    // 안내판 없이 후보 테두리만 표시하고 선택 불가 사유는 기존 상세 진단에 보관합니다.
    private void ShowScrollCandidate(ScrollCaptureTarget? target, long generation, string? failureReason = null)
    {
        if (_isClosing) return;
        _currentScrollTarget = target;
        _currentTarget = target?.WindowSelection;
        _displayedScrollGeneration = target is null ? -1 : generation;
        if (target is null && !string.IsNullOrWhiteSpace(failureReason))
            _diagnostics?.RecordSelectionUnavailable(failureReason);
        RenderCandidateBounds(target?.CaptureBounds);
    }

    // 탐지 실패는 후보 없음으로 표시하고 UI 자체의 실패는 관찰되는 선택 작업에 전달합니다.
    private void HideFailedScrollCandidate()
    {
        try
        {
            ShowScrollCandidate(null, _hoverGeneration, "스크롤 영역 정보를 확인하지 못했습니다.");
        }
        catch (Exception exception)
        {
            _scrollSelectionFailure = new InvalidOperationException("스크롤 본문 선택 표시를 갱신하지 못했습니다.", exception);
            CancelSelection();
        }
    }

    // 종료나 취소 후 탐지 및 클릭 검증 결과가 다시 표시되지 않도록 진행 작업을 취소합니다.
    private void CancelScrollResolution()
    {
        _hoverGeneration++;
        _hoverCancellation?.Cancel();
        _clickValidationCancellation?.Cancel();
    }

    // 같은 HWND 선택 경계를 표시하면서 진단만 별도로 기록합니다.
    private void UpdateCandidate(UnitRegionCandidate? candidate)
    {
        try
        {
            if (candidate is null)
                _diagnostics?.RecordSelectionUnavailable("이 위치에 선택 가능한 후보가 없습니다.");
            else if (_currentTarget is not null)
                RecordDiagnosticTarget(_currentTarget);
            RenderCandidateBounds(candidate?.Bounds);
            if (candidate is not null) _diagnostics?.MarkStageSucceeded(ScrollCaptureStage.Selecting);
        }
        catch (Exception exception) when (_diagnostics is not null)
        {
            FailSelection("SC-SELECT-DISPLAY", exception, "선택 후보 테두리를 갱신하지 못했습니다.");
        }
    }

    // 경계나 배율이 바뀔 때만 테두리 창을 한 번 배치하고 같은 후보의 재그리기를 생략합니다.
    private void RenderCandidateBounds(ScreenRect? bounds)
    {
        if (_isClosing) return;
        if (bounds is not { } selectedBounds)
        {
            if (_displayedCandidateBounds is null) return;
            UnitRegionRectangle.Visibility = Visibility.Collapsed;
            AppWindow.MoveAndResize(new RectInt32(-32000, -32000, 1, 1));
            _displayedCandidateBounds = null;
            _displayedCandidateDpi = 0;
            return;
        }

        var dpi = GetDpiForWindow(_hwnd);
        if (_displayedCandidateBounds == selectedBounds && _displayedCandidateDpi == dpi) return;
        var outerBounds = CreateOuterBounds(selectedBounds);
        AppWindow.MoveAndResize(outerBounds);
        ApplyWindowRegion(outerBounds);
        UpdateCandidateOutline(outerBounds, outerBounds);
        MoveToTopmost();
        _displayedCandidateBounds = selectedBounds;
        _displayedCandidateDpi = GetDpiForWindow(_hwnd);
    }

    // 일반 선택과 진단 선택의 물리 외곽선을 같은 창 배율의 DIP 크기와 위치로 표시합니다.
    private void UpdateCandidateOutline(RectInt32? outline, RectInt32 windowBounds)
    {
        UnitRegionRectangle.Visibility = outline is null ? Visibility.Collapsed : Visibility.Visible;
        if (outline is not { } visibleOutline) return;
        var scale = Math.Max(96u, GetDpiForWindow(_hwnd)) / 96d;
        UnitRegionRectangle.HorizontalAlignment = HorizontalAlignment.Left;
        UnitRegionRectangle.VerticalAlignment = VerticalAlignment.Top;
        UnitRegionRectangle.Margin = new Thickness(
            (visibleOutline.X - windowBounds.X) / scale, (visibleOutline.Y - windowBounds.Y) / scale, 0, 0);
        UnitRegionRectangle.Width = visibleOutline.Width / scale;
        UnitRegionRectangle.Height = visibleOutline.Height / scale;
        UnitRegionRectangle.Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 45, 140, 255));
    }

    // 확인된 후보 식별자와 입력 좌표만 실행 진단에 기록합니다.
    private void RecordDiagnosticTarget(UnitRegionSelectionResult target)
    {
        _diagnostics?.SetTarget(target.Candidate.Bounds, target.WindowHandle, target.RootWindowHandle,
            target.WindowProcessId, target.RootProcessId, target.InputPoint.X, target.InputPoint.Y);
    }

    // 실제 선택 실패를 먼저 보존하고 소비 중인 클릭을 마친 뒤 안전하게 종료합니다.
    private void FailSelection(string code, Exception exception, string observation)
    {
        _diagnostics?.Fail(code, exception, observation, "진단을 복사한 뒤 선택을 다시 시작하세요.");
        _scrollSelectionFailure ??= exception;
        CancelSelection();
    }

    // Esc 취소를 클릭 소비가 끝난 뒤 또는 즉시 안전하게 처리합니다.
    private void CancelSelection()
    {
        if (_isClosing)
        {
            return;
        }

        _pendingResult = null;
        _pendingScrollTarget = null;
        CancelScrollResolution();
        _isSelectionFinalized = false;
        if (_isSelectionClickActive)
        {
            _isCancellationPending = true;
            if (_isSelectionClickUpReceived) FinishSelectionClickAfterRelease();
            return;
        }

        RequestClose(null);
    }

    // 선택 시작 실패 시 훅과 이벤트를 정리하고 생성된 창을 닫습니다.
    private void CleanupFailedSelectionStart()
    {
        _isClosing = true;
        CancelScrollResolution();
        Closed -= UnitRegionSelectionWindow_Closed;
        UninstallHooks();

        try
        {
            Close();
        }
        catch (Exception exception)
        {
            // 원래 시작 실패를 유지하고 닫기 실패는 별도의 정리 오류로 보관합니다.
            _diagnostics?.AddCleanupFailure(exception);
        }
    }

    // Closed에서 결과를 완료하며 닫기 실패는 최초 예외와 별도의 정리 오류로 보존합니다.
    private void RequestClose(UnitRegionSelectionResult? result)
    {
        if (_isClosing)
        {
            return;
        }

        _pendingResult = result;
        _isClosing = true;
        CancelScrollResolution();
        try
        {
            Close();
        }
        catch (Exception exception)
        {
            _diagnostics?.AddCleanupFailure(exception);
            _diagnostics?.Fail("SC-CLEANUP", exception, "선택 창을 닫지 못했습니다.");
            Closed -= UnitRegionSelectionWindow_Closed;
            UninstallHooks();
            _completion.TrySetException(exception);
        }
    }

    // 한 번의 선택 클릭에 보관한 임시 상태를 모두 초기화합니다.
    private void ResetSelectionClick()
    {
        _isSelectionClickActive = false;
        _isSelectionClickUpReceived = false;
        _selectionClickHighlightedTarget = null;
        _selectionClickScrollTarget = null;
        _isSelectionValidationPending = false;
    }

    // 두 결과가 같은 최종 HWND와 같은 시각 경계를 가리키는지 비교합니다.
    private static bool HasSameSelectionTarget(
        UnitRegionSelectionResult? highlightedTarget,
        UnitRegionSelectionResult clickedTarget)
    {
        return highlightedTarget is not null
            && highlightedTarget.WindowHandle == clickedTarget.WindowHandle
            && highlightedTarget.RootWindowHandle == clickedTarget.RootWindowHandle
            && highlightedTarget.WindowProcessId == clickedTarget.WindowProcessId
            && highlightedTarget.RootProcessId == clickedTarget.RootProcessId
            && highlightedTarget.Candidate.Bounds == clickedTarget.Candidate.Bounds;
    }

    // 클릭 좌표가 표시된 후보 사각형 안에 있는지 확인합니다.
    private static bool Contains(ScreenRect bounds, PointInt32 point)
    {
        var right = (long)bounds.X + bounds.Width;
        var bottom = (long)bounds.Y + bounds.Height;
        return point.X >= bounds.X
            && point.Y >= bounds.Y
            && point.X < right
            && point.Y < bottom;
    }

    // 저수준 마우스 훅 구조체에서 화면 좌표만 안전하게 복사합니다.
    private static bool TryReadMousePoint(nint lParam, out PointInt32 point)
    {
        if (lParam == nint.Zero)
        {
            point = default;
            return false;
        }

        point = Marshal.PtrToStructure<MouseLowLevelHookData>(lParam).Point;
        return true;
    }

    // 설치된 훅을 각각 해제하고 실패하면 선택 작업에 전달할 오류를 보관합니다.
    private void UninstallHooks()
    {
        if (_mouseHookHandle != nint.Zero && !_isMouseUnhookAttempted)
        {
            _isMouseUnhookAttempted = true;
            if (UnhookWindowsHookEx(_mouseHookHandle))
            {
                _mouseHookHandle = nint.Zero;
            }
            else
            {
                var error = Marshal.GetLastWin32Error();
                RetainFailedHook(_mouseHookHandle, _mouseHookProc);
                RecordHookCleanupFailure(new InvalidOperationException(
                    $"단위영역 마우스 훅을 해제하지 못했습니다. Win32 오류: {error}"));
            }
        }

        if (_keyboardHookHandle != nint.Zero && !_isKeyboardUnhookAttempted)
        {
            _isKeyboardUnhookAttempted = true;
            if (UnhookWindowsHookEx(_keyboardHookHandle))
            {
                _keyboardHookHandle = nint.Zero;
            }
            else
            {
                var error = Marshal.GetLastWin32Error();
                RetainFailedHook(_keyboardHookHandle, _keyboardHookProc);
                RecordHookCleanupFailure(new InvalidOperationException(
                    $"단위영역 키보드 훅을 해제하지 못했습니다. Win32 오류: {error}"));
            }
        }
    }

    // 모든 훅 정리 오류를 진단에 추가하고 원래 실패가 없다면 정리 실패로 종료합니다.
    private void RecordHookCleanupFailure(Exception exception)
    {
        _hookCleanupFailure ??= exception;
        _diagnostics?.AddCleanupFailure(exception);
        _diagnostics?.Fail("SC-CLEANUP", exception, "선택 입력 훅을 해제하지 못했습니다.");
    }

    // 해제에 실패한 네이티브 훅과 델리게이트를 프로세스 종료까지 함께 보관합니다.
    private static void RetainFailedHook(nint hookHandle, HookProc hookProc)
    {
        lock (FailedHookRetentionGate)
        {
            FailedHookRegistrations.Add(new FailedHookRegistration(hookHandle, hookProc));
        }
    }

    // 후보 경계보다 테두리 두께만큼 큰 오버레이 창 경계를 만듭니다.
    private static RectInt32 CreateOuterBounds(ScreenRect rect)
    {
        return new RectInt32(
            rect.X - BorderThickness,
            rect.Y - BorderThickness,
            rect.Width + (BorderThickness * 2),
            rect.Height + (BorderThickness * 2));
    }

    // 외곽선 창에서 비워 둘 내부 사각형을 계산합니다.
    private static RectInt32 CreateInnerRegionBounds(RectInt32 outerBounds)
    {
        return new RectInt32(
            BorderThickness,
            BorderThickness,
            Math.Max(0, outerBounds.Width - (BorderThickness * 2)),
            Math.Max(0, outerBounds.Height - (BorderThickness * 2)));
    }

    // 외곽 영역에서 내부 영역을 빼 테두리만 입력 투과 창 영역으로 적용합니다.
    private void ApplyWindowRegion(RectInt32 outerBounds)
    {
        var outerRegion = CreateRectRgn(0, 0, outerBounds.Width, outerBounds.Height);
        if (outerRegion == nint.Zero)
        {
            throw new InvalidOperationException("단위영역 선택 창의 외곽 영역을 만들지 못했습니다.");
        }

        var innerBounds = CreateInnerRegionBounds(outerBounds);
        var innerRegion = CreateRectRgn(
            innerBounds.X,
            innerBounds.Y,
            innerBounds.X + innerBounds.Width,
            innerBounds.Y + innerBounds.Height);

        if (innerRegion == nint.Zero)
        {
            DeleteObject(outerRegion);
            throw new InvalidOperationException("단위영역 선택 창의 내부 제외 영역을 만들지 못했습니다.");
        }

        if (CombineRgn(outerRegion, outerRegion, innerRegion, RgnDiff) == RgnError)
        {
            DeleteObject(innerRegion);
            DeleteObject(outerRegion);
            throw new InvalidOperationException("단위영역 선택 창의 사각형 테두리 영역을 만들지 못했습니다.");
        }

        DeleteObject(innerRegion);

        if (!SetWindowRgn(_hwnd, outerRegion, true))
        {
            DeleteObject(outerRegion);
            throw new InvalidOperationException("단위영역 선택 창의 사각형 테두리를 적용하지 못했습니다.");
        }
    }

    // 오버레이를 활성화하지 않은 채 최상단에 표시합니다.
    private void MoveToTopmost()
    {
        if (!SetWindowPos(
            _hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoActivate | SwpShowWindow))
        {
            throw new InvalidOperationException(
                $"단위영역 선택 창을 최상단으로 이동하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }
    }

    // 변경한 기본 및 확장 창 스타일을 네이티브 창에 다시 적용합니다.
    private void ApplyWindowStyleChanges()
    {
        if (!SetWindowPos(
            _hwnd,
            HwndTopmost,
            0,
            0,
            0,
            0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged))
        {
            throw new InvalidOperationException(
                $"단위영역 선택 창 스타일을 적용하지 못했습니다. Win32 오류: {Marshal.GetLastWin32Error()}");
        }
    }

    // DWM 기본 테두리와 둥근 모서리를 제거합니다.
    private void ApplyDwmVisualCleanup()
    {
        var noBorderColor = DwmColorNone;
        var borderResult = DwmSetWindowAttribute(
            _hwnd,
            DwmWindowAttributeBorderColor,
            ref noBorderColor,
            Marshal.SizeOf<int>());
        if (borderResult < 0)
        {
            Marshal.ThrowExceptionForHR(borderResult);
        }

        var cornerPreference = DwmWindowCornerPreferenceDoNotRound;
        var cornerResult = DwmSetWindowAttribute(
            _hwnd,
            DwmWindowAttributeWindowCornerPreference,
            ref cornerPreference,
            Marshal.SizeOf<int>());
        if (cornerResult < 0)
        {
            Marshal.ThrowExceptionForHR(cornerResult);
        }
    }

    private delegate nint HookProc(int nCode, nint wParam, nint lParam);

    private sealed record FailedHookRegistration(nint HookHandle, HookProc HookProc);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct MouseLowLevelHookData
    {
        public readonly PointInt32 Point;
        public readonly uint MouseData;
        public readonly uint Flags;
        public readonly uint Time;
        public readonly nuint ExtraInfo;
    }

    // 현재 마우스 위치의 물리 화면 좌표를 조회합니다.
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out PointInt32 point);

    // 오버레이의 물리 픽셀을 로컬 DIP로 바꿀 실제 창 배율을 조회합니다.
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    // 현재 플랫폼 비트 수에 맞는 확장 창 스타일을 읽습니다.
    private static nint GetExtendedWindowStyle(nint hwnd)
    {
        return nint.Size == 8
            ? GetWindowLongPtr(hwnd, GwlExStyle)
            : GetWindowLong(hwnd, GwlExStyle);
    }

    // 현재 플랫폼 비트 수에 맞는 기본 창 스타일을 읽습니다.
    private static nint GetWindowStyle(nint hwnd)
    {
        return nint.Size == 8
            ? GetWindowLongPtr(hwnd, GwlStyle)
            : GetWindowLong(hwnd, GwlStyle);
    }

    // 현재 플랫폼 비트 수에 맞게 확장 창 스타일을 설정합니다.
    private static void SetExtendedWindowStyle(nint hwnd, nint style)
    {
        Marshal.SetLastPInvokeError(0);
        nint previousStyle;
        if (nint.Size == 8)
        {
            previousStyle = SetWindowLongPtr(hwnd, GwlExStyle, style);
        }
        else
        {
            previousStyle = SetWindowLong(hwnd, GwlExStyle, style.ToInt32());
        }

        var error = Marshal.GetLastPInvokeError();
        if (previousStyle == nint.Zero && error != 0)
        {
            throw new InvalidOperationException(
                $"단위영역 선택 창의 확장 스타일을 설정하지 못했습니다. Win32 오류: {error}");
        }
    }

    // 현재 플랫폼 비트 수에 맞게 기본 창 스타일을 설정합니다.
    private static void SetWindowStyle(nint hwnd, nint style)
    {
        Marshal.SetLastPInvokeError(0);
        nint previousStyle;
        if (nint.Size == 8)
        {
            previousStyle = SetWindowLongPtr(hwnd, GwlStyle, style);
        }
        else
        {
            previousStyle = SetWindowLong(hwnd, GwlStyle, style.ToInt32());
        }

        var error = Marshal.GetLastPInvokeError();
        if (previousStyle == nint.Zero && error != 0)
        {
            throw new InvalidOperationException(
                $"단위영역 선택 창의 기본 스타일을 설정하지 못했습니다. Win32 오류: {error}");
        }
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern nint GetWindowLongPtr(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(nint hwnd, int index, int newLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern nint SetWindowLongPtr(nint hwnd, int index, nint newLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint colorKey, byte alpha, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        nint hwnd,
        nint hwndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowRgn(nint hwnd, nint region, bool redraw);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW", SetLastError = true)]
    private static extern nint SetWindowsHookEx(int hookId, HookProc hookProc, nint moduleHandle, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(nint hookHandle);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint CallNextHookEx(nint hookHandle, int nCode, nint wParam, nint lParam);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern int CombineRgn(nint destinationRegion, nint sourceRegion1, nint sourceRegion2, int combineMode);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern bool DeleteObject(nint graphicsObject);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(
        nint hwnd,
        int attribute,
        ref int attributeValue,
        int attributeSize);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", SetLastError = true)]
    private static extern nint GetModuleHandle(string? moduleName);
}
