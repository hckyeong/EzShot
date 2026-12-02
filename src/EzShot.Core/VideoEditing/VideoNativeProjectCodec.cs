using System.Text;

namespace EzShot.Core.VideoEditing;

// 파일 저장 형식과 분리된 네이티브 이력 전달 규약을 담당합니다.
internal static class VideoNativeProjectCodec
{
    private const uint Magic = 0x32535A45;

    // 공개 모델을 길이 있는 값·UTF-16 레코드로 전달하며 픽셀은 포함하지 않습니다.
    internal static MemoryStream Encode(VideoTimelineProject project)
    {
        var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.Unicode, leaveOpen: true);
        writer.Write(Magic); writer.Write(project.SchemaVersion); WriteGuid(writer, project.ProjectId);
        var s = project.Settings; writer.Write(s.Width); writer.Write(s.Height); writer.Write(s.FrameRateNumerator); writer.Write(s.FrameRateDenominator); WriteDouble(writer, s.PlaybackSpeed);
        writer.Write(project.Playhead.Ticks); WriteDouble(writer, project.PixelsPerSecond);
        WriteDouble(writer, project.CompositionView.Zoom); WriteDouble(writer, project.CompositionView.OffsetX); WriteDouble(writer, project.CompositionView.OffsetY);
        WriteText(writer, project.BackgroundColor); writer.Write(project.RetainedCanvasBounds is not null);
        if (project.RetainedCanvasBounds is { } bounds) { WriteDouble(writer, bounds.X); WriteDouble(writer, bounds.Y); writer.Write(bounds.Width); writer.Write(bounds.Height); }
        WriteList(writer, project.Clips, WriteClip); WriteList(writer, project.Tracks, WriteTrack); WriteList(writer, project.Placements, WritePlacement);
        WriteList(writer, project.Effects, WriteEffect); WriteList(writer, project.EffectTracks, WriteEffectTrack);
        writer.Write(project.LayerOrder.Count); foreach (var id in project.LayerOrder) WriteGuid(writer, id);
        return stream;
    }

    // 네이티브에서 복원한 상태를 기존 불변 공개 모델로 변환합니다.
    internal static VideoTimelineProject Decode(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false); using var reader = new BinaryReader(stream, Encoding.Unicode);
        if (reader.ReadUInt32() != Magic) throw new InvalidDataException("영상 편집 상태의 버전이 유효하지 않습니다.");
        var schema = reader.ReadInt32(); var id = ReadGuid(reader);
        var settings = new VideoProjectSettings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble());
        var playhead = TimeSpan.FromTicks(reader.ReadInt64()); var pixels = reader.ReadDouble();
        var view = new VideoCompositionView(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble());
        var background = ReadText(reader);
        var bounds = reader.ReadBoolean() ? new VideoCanvasBounds(reader.ReadDouble(), reader.ReadDouble(), reader.ReadInt32(), reader.ReadInt32()) : null;
        var clips = ReadList(reader, ReadClip); var tracks = ReadList(reader, ReadTrack); var placements = ReadList(reader, ReadPlacement);
        var effects = ReadList(reader, ReadEffect); var effectTracks = ReadList(reader, ReadEffectTrack);
        var layers = new Guid[ReadCount(reader, 16)]; for (var index = 0; index < layers.Length; index++) layers[index] = ReadGuid(reader);
        if (stream.Position != stream.Length) throw new InvalidDataException("영상 편집 상태에 남는 데이터가 있습니다.");
        return new(id, schema, settings, clips, playhead, pixels, tracks, placements, view, effects, effectTracks, background, bounds, layers);
    }
    // 널 항목도 구분해 전달하여 네이티브가 기존 순서대로 입력 오류를 판단하게 합니다.
    private static void WriteList<T>(BinaryWriter writer, IReadOnlyList<T> values, Action<BinaryWriter, T> write)
    {
        writer.Write(values.Count);
        foreach (var value in values)
        {
            if (value is null) { writer.Write(0); continue; }
            var position = writer.BaseStream.Position; writer.Write(0); write(writer, value); var end = writer.BaseStream.Position;
            writer.BaseStream.Position = position; writer.Write(checked((uint)(end - position - 4))); writer.BaseStream.Position = end;
        }
    }
    // 레코드 경계를 확인한 뒤 정확한 개수의 항목만 복원합니다.
    private static T[] ReadList<T>(BinaryReader reader, Func<BinaryReader, T> read)
    {
        var values = new T[ReadCount(reader, 20)];
        for (var index = 0; index < values.Length; index++)
        {
            var length = ReadCount(reader, 1); var end = reader.BaseStream.Position + length;
            values[index] = read(reader); if (reader.BaseStream.Position != end) throw new InvalidDataException("영상 편집 레코드 길이가 유효하지 않습니다.");
        }
        return values;
    }
    // 남은 입력보다 큰 배열·문자열 요청을 거부합니다.
    private static int ReadCount(BinaryReader reader, int bytesPerItem)
    {
        var count = reader.ReadUInt32();
        if (count > int.MaxValue || count > (reader.BaseStream.Length - reader.BaseStream.Position) / bytesPerItem)
            throw new InvalidDataException("영상 편집 상태의 길이가 유효하지 않습니다.");
        return (int)count;
    }
    // 공개 값 비교에서 같은 부호 있는 0을 한 표현으로 전달합니다.
    private static void WriteDouble(BinaryWriter writer, double value) => writer.Write(value == 0 ? 0d : value);
    // GUID의 Windows 바이트 순서를 유지합니다.
    private static void WriteGuid(BinaryWriter writer, Guid value) { Span<byte> bytes = stackalloc byte[16]; value.TryWriteBytes(bytes); writer.Write(bytes); }
    // 고정 길이 식별자를 복원합니다.
    private static Guid ReadGuid(BinaryReader reader) { Span<byte> bytes = stackalloc byte[16]; reader.BaseStream.ReadExactly(bytes); return new(bytes); }
    // 널과 UTF-16 코드 단위를 구분하고 서로게이트도 치환하지 않습니다.
    private static void WriteText(BinaryWriter writer, string? value)
    {
        if (value is null) { writer.Write(uint.MaxValue); return; }
        writer.Write(value.Length); foreach (var character in value) writer.Write((ushort)character);
    }
    // 저장한 UTF-16 코드 단위를 손실 없이 복원합니다.
    private static string ReadText(BinaryReader reader)
    {
        var chars = new char[ReadCount(reader, 2)]; for (var index = 0; index < chars.Length; index++) chars[index] = (char)reader.ReadUInt16(); return new(chars);
    }
    // 원본·트랙·배치 식별자와 시간 값을 고정 레코드로 기록합니다.
    private static void WriteClip(BinaryWriter writer, VideoTimelineClip clip)
    {
        WriteGuid(writer, clip.Id); WriteGuid(writer, clip.AssetId); writer.Write(clip.SourceIn.Ticks); writer.Write(clip.SourceOut.Ticks); writer.Write(clip.GapBefore.Ticks);
        WriteGuid(writer, clip.TrackId); WriteGuid(writer, clip.PlacementId); writer.Write(clip.Start.Ticks); WriteDouble(writer, clip.PlaybackSpeed);
    }
    // 고정 시간 레코드를 공개 클립 모델에 연결합니다.
    private static VideoTimelineClip ReadClip(BinaryReader reader) => new(ReadGuid(reader), ReadGuid(reader), TimeSpan.FromTicks(reader.ReadInt64()),
        TimeSpan.FromTicks(reader.ReadInt64()), TimeSpan.FromTicks(reader.ReadInt64()), ReadGuid(reader), ReadGuid(reader), TimeSpan.FromTicks(reader.ReadInt64()), reader.ReadDouble());
    // 영상 트랙 이름과 음소거를 기록합니다.
    private static void WriteTrack(BinaryWriter writer, VideoTimelineTrack track) { WriteGuid(writer, track.Id); WriteText(writer, track.Name); writer.Write(track.IsMuted); }
    // 영상 트랙을 복원합니다.
    private static VideoTimelineTrack ReadTrack(BinaryReader reader) => new(ReadGuid(reader), ReadText(reader), reader.ReadBoolean());
    // 효과 트랙 이름과 표시 여부를 기록합니다.
    private static void WriteEffectTrack(BinaryWriter writer, VideoEffectTrack track) { WriteGuid(writer, track.Id); WriteText(writer, track.Name); writer.Write(track.IsVisible); }
    // 효과 트랙을 복원합니다.
    private static VideoEffectTrack ReadEffectTrack(BinaryReader reader) => new(ReadGuid(reader), ReadText(reader), reader.ReadBoolean());
    // 화면 배치와 선택적인 원본 자르기 비율을 기록합니다.
    private static void WritePlacement(BinaryWriter writer, VideoPlacement p)
    {
        WriteGuid(writer, p.Id); WriteDouble(writer, p.X); WriteDouble(writer, p.Y); WriteDouble(writer, p.Width); WriteDouble(writer, p.Height);
        writer.Write(p.PreserveAspect); writer.Write(p.Stretch); writer.Write(p.Crop is not null);
        if (p.Crop is { } crop) { WriteDouble(writer, crop.Left); WriteDouble(writer, crop.Top); WriteDouble(writer, crop.Right); WriteDouble(writer, crop.Bottom); }
    }
    // 화면 배치의 편집 옵션과 원본 자르기를 복원합니다.
    private static VideoPlacement ReadPlacement(BinaryReader reader)
    {
        var id = ReadGuid(reader); var x = reader.ReadDouble(); var y = reader.ReadDouble(); var width = reader.ReadDouble(); var height = reader.ReadDouble();
        var aspect = reader.ReadBoolean(); var stretch = reader.ReadBoolean();
        var crop = reader.ReadBoolean() ? new VideoSourceCrop(reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble()) : null;
        return new(id, x, y, width, height, aspect, stretch, crop);
    }
    // 효과의 시간·도형·문자열·표시 속성을 모두 기록합니다.
    private static void WriteEffect(BinaryWriter writer, VideoEffect e)
    {
        WriteGuid(writer, e.Id); WriteGuid(writer, e.TrackId); writer.Write((int)e.Kind); writer.Write(e.Start.Ticks); writer.Write(e.End.Ticks);
        WriteDouble(writer, e.X); WriteDouble(writer, e.Y); WriteDouble(writer, e.Width); WriteDouble(writer, e.Height);
        writer.Write(e.Style is not null);
        if (e.Style is { } s)
        {
            WriteText(writer, s.StrokeColor); WriteText(writer, s.FillColor); WriteDouble(writer, s.StrokeWidth); WriteDouble(writer, s.Opacity); WriteDouble(writer, s.FontSize);
            WriteText(writer, s.FontFamily); WriteText(writer, s.Text); WriteText(writer, s.TextAlignment); WriteDouble(writer, s.Strength);
            writer.Write(s.EllipseMask); writer.Write(s.ArrowAtStart); writer.Write(s.ArrowAtEnd);
        }
        writer.Write(e.IsVisible); writer.Write(e.FlipX); writer.Write(e.FlipY);
    }
    // 효과 스타일과 편집 속성을 손실 없이 복원합니다.
    private static VideoEffect ReadEffect(BinaryReader reader)
    {
        var id = ReadGuid(reader); var track = ReadGuid(reader); var kind = (VideoEffectKind)reader.ReadInt32();
        var start = TimeSpan.FromTicks(reader.ReadInt64()); var end = TimeSpan.FromTicks(reader.ReadInt64());
        var x = reader.ReadDouble(); var y = reader.ReadDouble(); var width = reader.ReadDouble(); var height = reader.ReadDouble();
        var style = reader.ReadBoolean() ? new VideoEffectStyle(ReadText(reader), ReadText(reader), reader.ReadDouble(), reader.ReadDouble(), reader.ReadDouble(),
            ReadText(reader), ReadText(reader), ReadText(reader), reader.ReadDouble(), reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadBoolean()) : null!;
        return new(id, track, kind, start, end, x, y, width, height, style, reader.ReadBoolean(), reader.ReadBoolean(), reader.ReadBoolean());
    }
}
