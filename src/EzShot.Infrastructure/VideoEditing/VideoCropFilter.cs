using System.Globalization;
using EzShot.Core.VideoEditing;

namespace EzShot.Infrastructure.VideoEditing;

public static class VideoCropFilter
{
    // 미리보기와 내보내기에 같은 원본 경계 반올림을 적용하고 잘린 영상만 크기 조절로 넘깁니다.
    public static string Create(VideoSourceCrop? crop, bool preview = false)
    {
        VideoPlacementCrop.Validate(crop);
        if (crop is null || crop == new VideoSourceCrop()) return "";
        var left = crop.Left.ToString("R", CultureInfo.InvariantCulture);
        var top = crop.Top.ToString("R", CultureInfo.InvariantCulture);
        var right = crop.Right.ToString("R", CultureInfo.InvariantCulture);
        var bottom = crop.Bottom.ToString("R", CultureInfo.InvariantCulture);
        return $",format={(preview ? "bgra" : "yuv444p")},crop=w='max(1,round(iw*{right})-round(iw*{left}))':h='max(1,round(ih*{bottom})-round(ih*{top}))'" +
            $":x='min(iw-ow,round(iw*{left}))':y='min(ih-oh,round(ih*{top}))':exact=1";
    }
}
