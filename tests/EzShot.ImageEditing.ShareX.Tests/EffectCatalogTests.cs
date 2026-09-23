using EzShot.ImageEditing.ShareX;
using ShareX.ImageEditor.Core.ImageEffects;
using ShareX.ImageEditor.Core.ImageEffects.Filters;
using ShareX.ImageEditor.Core.ImageEffects.Parameters;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Tests;

public sealed class EffectCatalogTests
{
    // 고정 원본에서 실제로 발견하는 효과가 전부 노출되는지 확인합니다.
    [Fact]
    public void CatalogContainsEveryDiscoverableOriginalEffect()
    {
        var original = typeof(ImageEffectBase).Assembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } &&
                typeof(ImageEffectBase).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            .Select(type => ((ImageEffectBase)Activator.CreateInstance(type)!).Id).Order().ToArray();
        Assert.Equal(original, ShareXEffectCatalog.All.Select(effect => effect.Id).Order().ToArray());
        Assert.True(original.Length > 100);
    }

    // 모든 도구 이름과 원본 매개변수·선택지 번역을 실제 등록 목록으로 검사합니다.
    [Fact]
    public void EveryEffectAndParameterHasKoreanLabels()
    {
        var failures = new List<string>();
        foreach (var effect in ShareXEffectCatalog.All)
        {
            Assert.Matches("[가-힣]", effect.Name);
            foreach (var label in effect.Parameters.Select(parameter => parameter.Label)
                .Concat(effect.Parameters.OfType<EnumEffectParameter>().SelectMany(parameter => parameter.Options.Select(option => option.Label))))
            {
                try { Assert.NotEmpty(ShareXEffectCatalog.Localize(label)); }
                catch (InvalidOperationException) { failures.Add(label); }
            }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Distinct().Order()));
    }

    // 원본 생성자 기본값이 아닌 UI 명세 기본값을 실제 효과에 적용합니다.
    [Fact]
    public void ParameterDefaultsAndEditsReachOriginalEffect()
    {
        var definition = ShareXEffectCatalog.Find("blur")!;
        Assert.Equal(10, Assert.IsType<BlurImageEffect>(definition.Create()).Radius);
        Assert.Equal(19, Assert.IsType<BlurImageEffect>(definition.Create(new Dictionary<string, object?> { ["radius"] = 19d })).Radius);
        Assert.Throws<ArgumentOutOfRangeException>(() => definition.Create(new Dictionary<string, object?> { ["radius"] = double.NaN }));
        Assert.Throws<ArgumentOutOfRangeException>(() => definition.Create(new Dictionary<string, object?> { ["radius"] = 201d }));
        Assert.Throws<ArgumentException>(() => definition.Create(new Dictionary<string, object?> { ["unsupported"] = 1d }));
    }

    // 외부 자원이 필요한 효과는 빈 파일을 성공한 효과처럼 적용하지 않습니다.
    [Theory]
    [InlineData("draw_image")]
    [InlineData("draw_background_image")]
    [InlineData("displacement_map")]
    [InlineData("draw_particles")]
    public void MissingRequiredImageResourceIsRejected(string id) =>
        Assert.Throws<ArgumentException>(() => ShareXEffectCatalog.Find(id)!.Create());

    // 실제 등록된 각각의 효과를 독립 검사 사례로 제공합니다.
    public static IEnumerable<object[]> EffectCases() => ShareXEffectCatalog.All.Select(effect => new object[] { effect.Id });

    // 모든 효과를 작은 실제 이미지에 실행하고 원본 불변과 유효 출력 생성을 확인합니다.
    [Theory]
    [MemberData(nameof(EffectCases))]
    public void EveryEffectProducesAnImageWithoutChangingItsInput(string id)
    {
        using var source = new SKBitmap(48, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
        for (var y = 0; y < source.Height; y++)
            for (var x = 0; x < source.Width; x++)
                source.SetPixel(x, y, new SKColor((byte)(x * 5), (byte)(y * 7), (byte)((x + y) * 3), (byte)(x < 5 ? 128 : 255)));
        var before = source.Bytes;
        var definition = ShareXEffectCatalog.Find(id)!;
        var folder = Path.Combine(Path.GetTempPath(), "EzShot-effect-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var samplePath = Path.Combine(folder, "표본.png");
            using (var encoded = source.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(samplePath, encoded.ToArray());
            var values = definition.Parameters.ToDictionary(parameter => parameter.Key,
                parameter => (object?)ShareXEffectDefinition.GetDefault(parameter));
            foreach (var fileParameter in definition.Parameters.OfType<FilePathEffectParameter>())
                values[fileParameter.Key] = fileParameter.Key == "image_folder" ? folder : samplePath;
            using var result = definition.Create(values).Apply(source);
            Assert.NotNull(result);
            Assert.True(result.Width > 0 && result.Height > 0);
            Assert.NotSame(source, result);
            Assert.Equal(before, source.Bytes);
            using var png = result.Encode(SKEncodedImageFormat.Png, 100);
            Assert.NotNull(png);
        }
        finally { Directory.Delete(folder, true); }
    }
}
