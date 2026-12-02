using EzShot.NativeBridge;

namespace EzShot.Core.Tests.VideoEditing;

public sealed class NativeTimelineMigrationTests
{
    // 기존 소스 구간과 빈 구간의 누적을 decimal 기준과 틱 단위로 비교합니다.
    [Theory]
    [InlineData(1)] [InlineData(2)]
    public void LegacyStartsMatchDecimalAccumulation(int schema)
    {
        (long In, long Out, long Gap)[] ranges = [(0, 1001, 19), (5, 112, 29), (10, 5000000123, 37)];
        var starts = new List<long>(); decimal end = 0;
        foreach (var clip in ranges)
        {
            var start = end + (schema == 1 ? 0 : clip.Gap);
            starts.Add((long)start); end = start + clip.Out - clip.In;
        }
        var result = NativeTimelineMigration.Plan(schema, ranges.Select(c => new NativeLegacyClip(c.In, c.Out, c.Gap)).ToArray());
        Assert.Equal(1u, result.Mode);
        Assert.Equal(starts, result.Starts);
        Assert.Empty(NativeTimelineMigration.Plan(schema, []).Starts);
    }

    // 손상·시간 초과·널 항목이 겹쳐도 이전 오류 우선순서를 지킵니다.
    [Fact]
    public void CorruptLegacyRangesKeepExistingErrors()
    {
        foreach (var schema in new[] { 1, 2 })
        {
            Assert.Equal("빈 클립 항목은 사용할 수 없습니다.", Assert.Throws<InvalidDataException>(() =>
                NativeTimelineMigration.Plan(schema, [new(2, 1, -1), default])).Message);
            foreach (var clip in new NativeLegacyClip[] { new(-1, 1, 0), new(1, 1, 0), new(0, 1, -1) })
                Assert.Equal("이전 프로젝트의 클립 구간이 유효하지 않습니다.", Assert.Throws<InvalidDataException>(() =>
                    NativeTimelineMigration.Plan(schema, [clip])).Message);
            Assert.Equal("이전 프로젝트의 길이가 시간 범위를 벗어납니다.", Assert.Throws<InvalidDataException>(() =>
                NativeTimelineMigration.Plan(schema, [new(0, long.MaxValue, 0), new(0, 1, 0)])).Message);
            Assert.Equal(0, NativeTimelineMigration.Plan(schema, [new(0, long.MaxValue, 0)]).Starts[0]);
        }
    }

    // 버전별 필드 보존 지시와 현재·미래 버전의 검증 위임을 확인합니다.
    [Fact]
    public void SchemaPolicyKeepsValidationOrdering()
    {
        foreach (var (schema, mode) in new[] { (3, 2u), (4, 3u), (5, 3u), (6, 4u), (7, 0u), (99, 0u), (0, 0u) })
        {
            Assert.Equal(mode, NativeTimelineMigration.Plan(schema, [new(0, 2, 0)]).Mode);
            if (schema is >= 3 and <= 5)
                Assert.Throws<InvalidDataException>(() => NativeTimelineMigration.Plan(schema, [default]));
            else Assert.Equal(mode, NativeTimelineMigration.Plan(schema, [default]).Mode);
        }
    }
}
