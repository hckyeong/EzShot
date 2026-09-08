using EzShot.Core.Capture;

namespace EzShot.Core.Tests.Capture;

internal static class ScrollCaptureMotionSamples
{
    // 넓은 여백·고정 패널·얇은 글자 경계·독립 애니메이션을 문서 좌표에서 생성합니다.
    internal static ScrollCaptureFrame Web(int start, int animation, int seed = 17,
        int width = 2560, int height = 1271, bool bodyVisible = true, bool fixedPanels = true)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = (y * width + x) * 4;
            var value = 255;
            var inBody = x >= width * 2 / 5 && x < width * 3 / 5;
            if (inBody && bodyVisible)
            {
                var documentY = y + start;
                var line = documentY / 29;
                var row = documentY % 29;
                var localX = x - width * 2 / 5;
                var letter = localX / 9;
                var column = localX % 9;
                var pattern = Hash(line * 31 + letter * 104729 + seed);
                if (row is >= 8 and < 17 && column < 6 &&
                    ((pattern >> ((row - 8 + column * 3) % 24)) & 1) != 0) value = 35;
            }
            if (fixedPanels && (x < width / 5 || x >= width * 4 / 5))
                value = (int)(Hash(x * 7919 + y * 104729 + seed) % 210 + 20);
            if (animation >= 0 && x >= width * 9 / 20 && x < width * 11 / 20 && y >= height / 3 && y < height / 3 + height / 9)
                value = (int)(Hash(x + y * 7919 + animation * 104729) % 240);
            pixels[index] = pixels[index + 1] = pixels[index + 2] = (byte)value;
            pixels[index + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 별도 시드에서도 같은 문서 좌표가 같은 픽셀을 만들도록 고정 정수 혼합을 사용합니다.
    private static uint Hash(int input)
    {
        var value = unchecked((uint)input + 0x9e3779b9);
        value ^= value >> 16; value *= 0x7feb352d; value ^= value >> 15; value *= 0x846ca68b;
        return value ^ (value >> 16);
    }
}
