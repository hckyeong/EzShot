using EzShot.Core.VideoEditing;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class RustPlacementParityTests
{
    // 여덟 손잡이·비율·중심 조합의 난수 입력에서 모든 좌표가 기존 엔진과 일치하는지 검사합니다.
    [Fact]
    public void NativeResizeMatchesManagedReference()
    {
        var random = new Random(20261130);
        for (int i = 0; i < 10000; i++)
        {
            var placement = new VideoPlacement(Guid.NewGuid(), random.NextDouble() * 4000 - 2000,
                random.NextDouble() * 4000 - 2000, random.NextDouble() * 4000 + 1,
                random.NextDouble() * 4000 + 1, PreserveAspect: i % 2 == 0);
            var dx = random.NextDouble() * 4000 - 2000; var dy = random.NextDouble() * 4000 - 2000;
            var expected = ManagedPlacementResizeReference.Transform(placement, i % 8, dx, dy, i % 3 == 0, i % 5 == 0);
            var actual = VideoPlacementResize.Transform(placement, i % 8, dx, dy, i % 3 == 0, i % 5 == 0);
            Assert.Equal(expected, actual);
        }
    }
}