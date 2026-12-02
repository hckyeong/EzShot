using EzShot.NativeBridge;

namespace EzShot.Infrastructure.Tests.Recording;

internal static class NativeRecordingTestMedia
{
    // 앞 1초는 빨강, 뒤 1초는 파랑인 합성 원본을 만들어 구간 선택을 판별합니다.
    internal static async Task CreateVideoAsync(string path)
    {
        using var writer = await NativeRecordingWriter.OpenAsync(path, new(160, 96, 20, 4_000_000, 8_000_000, 75, 20, 0, 1));
        var pixels = new byte[160 * 96 * 4];
        for (int frame = 0; frame < 40; frame++)
        {
            for (int at = 0; at < pixels.Length; at += 4)
            { pixels[at] = frame < 20 ? (byte)0 : (byte)255; pixels[at + 2] = frame < 20 ? (byte)255 : (byte)0; pixels[at + 3] = 255; }
            await writer.WriteFrameAsync(pixels);
        }
        await writer.FinishAsync();
    }

    // 음량 제한 여부와 지연 구간을 확인할 48kHz 스테레오 기준음을 만듭니다.
    internal static void CreateWave(string path, double amplitude = .98)
    {
        using var file = new BinaryWriter(File.Create(path));
        const int count = 48_000 * 2;
        file.Write("RIFF"u8); file.Write(36 + count * 4); file.Write("WAVEfmt "u8);
        file.Write(16); file.Write((ushort)1); file.Write((ushort)2); file.Write(48000); file.Write(192000);
        file.Write((ushort)4); file.Write((ushort)16); file.Write("data"u8); file.Write(count * 4);
        for (int index = 0; index < count; index++)
        { short value = (short)Math.Round(Math.Sin(index * 2 * Math.PI * 440 / 48000) * amplitude * short.MaxValue); file.Write(value); file.Write(value); }
    }
}
