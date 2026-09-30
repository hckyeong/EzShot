namespace EzShot.Core.VideoEditing;

public readonly record struct VideoWaveformBin(float Minimum, float Maximum, float Rms);
public sealed record VideoWaveformRequest(Guid AssetId, double StartSeconds, double EndSeconds, int Columns, bool Detailed);
public sealed record VideoWaveformSlice(VideoWaveformRequest Request, IReadOnlyList<VideoWaveformBin> Bins, bool Failed = false);
