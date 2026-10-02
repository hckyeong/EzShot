using EzShot.App.Views;
using EzShot.Core.VideoEditing;
using Microsoft.UI.Xaml.Controls;

internal sealed partial class VideoSmokeApplication
{
    // 출력·미리보기 FPS가 달라도 현재 시각을 유지하며 새 효과의 시작점과 실제 표시를 보존하는지 확인합니다.
    private static async Task CheckEffectInsertionTimingAsync(VideoEditorWindow window)
    {
        var original = Editor(window);
        var originalLimit = Get<int>(window, "_previewFrameRateLimit");
        var originalStyle = Get<VideoEffectStyle>(window, "_effectStyle");
        var originalTool = Get<VideoEffectKind?>(window, "_effectTool");
        var originalSelection = Get<Guid?>(window, "_selectedEffectId");
        try
        {
            foreach (var (numerator, denominator, limit, seconds) in new[]
            {
                (30, 1, 0, 0d), (30, 1, 24, 1.633), (60, 1, 10, 1.083),
                (30000, 1001, 24, 1.633), (24, 1, 0, 0.01), (30, 1, 24, 5d)
            })
            {
                Program.Stage = "새 효과의 현재 프레임 표시";
                Invoke(window, "CancelEffectInteraction");
                var editor = new VideoTimelineEditor(VideoTimelineProject.Create(new(320, 180, numerator, denominator)));
                var background = new VideoEffect(Guid.NewGuid(), Guid.NewGuid(), VideoEffectKind.Rectangle,
                    TimeSpan.Zero, TimeSpan.FromSeconds(5), 0, 0, 320, 180, new(FillColor: "#FF000000", StrokeWidth: 0));
                editor.AddEffect(background);
                editor.SetViewState(TimeSpan.FromSeconds(seconds), editor.Project.PixelsPerSecond);
                SetClipSpeedCheckField(window, "_editor", editor);
                SetClipSpeedCheckField(window, "_previewFrameRateLimit", limit);
                SetClipSpeedCheckField(window, "_effectStyle", new VideoEffectStyle(FillColor: "#FFFFFFFF", StrokeColor: "#FFFFFFFF", StrokeWidth: 0));
                SetClipSpeedCheckField(window, "_selectedEffectId", null);
                Invoke(window, "ClearPlacementSelection");
                await InvokeTask(window, "RebuildProgramAsync");
                foreach (var kind in Enum.GetValues<VideoEffectKind>())
                {
                    if (kind == VideoEffectKind.Text)
                        SetClipSpeedCheckField(window, "_effectStyle", new VideoEffectStyle(StrokeColor: "#FFFF453A"));
                    Invoke(window, "SelectEffectTool", kind);
                    Check((bool)Invoke(window, "BeginEffectGesture", EffectScreenPoint(window, 20, 20))!, "새 효과 입력을 시작하지 못했습니다.");
                    Invoke(window, "UpdateEffectGesture", EffectScreenPoint(window, 120, 80), false, false);
                    var gesture = Get<object>(window, "_effectGesture");
                    var effect = (VideoEffect)gesture.GetType().GetProperty("Current")!.GetValue(gesture)!;
                    var position = editor.Project.Playhead;
                    Check(position == TimeSpan.FromSeconds(seconds), "효과 생성이 현재 시각을 미리보기 프레임 경계로 옮겼습니다.");
                    var currentFrame = VideoEffectTiming.GetSampleFrame(position, numerator, denominator);
                    Check(effect.Start >= TimeSpan.Zero && VideoEffectTiming.GetBoundaryFrame(effect.Start, numerator, denominator) == Math.Max(0, currentFrame - 1),
                        "새 효과 시작이 현재 시각의 한 프레임 전 또는 0초가 아닙니다.");
                    var draft = (VideoTimelineProject)Invoke(window, "CreateEffectPreviewProject", effect, null)!;
                    var preview = VideoPreviewFrameRate.CreateProject(draft, limit);
                    Check(VideoTimelineLayout.GetActiveEffects(draft, position).Any(e => e.Id == effect.Id)
                        && VideoTimelineLayout.GetActiveEffects(preview, position).Any(e => e.Id == effect.Id),
                        "새 효과가 현재 출력 또는 미리보기 프레임에서 비활성입니다.");
                    if (seconds == 5) Check(effect.End > position + TimeSpan.FromSeconds(2), "마지막 시각에 만든 효과의 기본 표시 구간이 사라졌습니다.");
                    else if (seconds > 1) Check(effect.End > position + TimeSpan.FromSeconds(2.9), "시작을 앞당기면서 기본 끝 시각도 앞당겼습니다.");
                    if (kind == VideoEffectKind.Rectangle)
                    {
                        await CompleteCanvasEffectAsync(window);
                        var pixels = await RenderRevisionPixelsAsync(window, editor.Project);
                        var center = (50 * 320 + 70) * 4;
                        Check(pixels[center] > 240 && pixels[center + 1] > 240 && pixels[center + 2] > 240,
                            "확정한 효과가 현재 시각의 실제 미리보기 픽셀에 표시되지 않았습니다.");
                    }
                    else if (kind == VideoEffectKind.Text)
                    {
                        await InvokeTask(window, "CompleteEffectGestureAsync");
                        Get<TextBox>(window, "_effectTextBox").Text = "현재 프레임";
                        await InvokeTask(window, "CompleteEffectTextAsync", true);
                        Check(editor.Project.Effects.Single(e => e.Id == effect.Id).Start == effect.Start,
                            "텍스트 확정이 한 프레임 앞 시작 시각을 변경했습니다.");
                        Check(VideoTimelineLayout.GetActiveEffects(VideoPreviewFrameRate.CreateProject(editor.Project, limit), editor.Project.Playhead)
                            .Any(e => e.Id == effect.Id), "확정한 텍스트가 현재 미리보기 프레임에서 사라졌습니다.");
                        var pixels = await RenderRevisionPixelsAsync(window, editor.Project);
                        Check(Enumerable.Range(0, pixels.Length / 4).Any(index => pixels[index * 4 + 2] > 180
                            && pixels[index * 4 + 1] < 120 && pixels[index * 4] < 120),
                            "확정한 텍스트의 붉은 글자가 현재 시각의 실제 미리보기 픽셀에 표시되지 않았습니다.");
                    }
                    else Invoke(window, "CancelEffectInteraction");
                }
                Record("일곱 효과의 한 프레임 앞 시작·현재 픽셀·텍스트 확정", new { numerator, denominator, limit, seconds });
            }
        }
        finally
        {
            Invoke(window, "CancelEffectInteraction");
            SetClipSpeedCheckField(window, "_editor", original);
            SetClipSpeedCheckField(window, "_previewFrameRateLimit", originalLimit);
            SetClipSpeedCheckField(window, "_effectStyle", originalStyle);
            SetClipSpeedCheckField(window, "_effectTool", originalTool);
            SetClipSpeedCheckField(window, "_selectedEffectId", originalSelection);
            Invoke(window, "RefreshEditor");
            await InvokeTask(window, "RebuildProgramAsync");
        }
    }
}
