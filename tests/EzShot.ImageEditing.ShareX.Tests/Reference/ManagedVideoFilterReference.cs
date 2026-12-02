using System.Runtime.InteropServices;
using System.Numerics;
using EzShot.Core.VideoEditing;
using SkiaSharp;

namespace EzShot.ImageEditing.ShareX.Rendering;

internal sealed class ManagedVideoFilterReference
{
    private readonly double _sx = 1, _sy = 1;
    private byte[] _filterInput = [];
    private float[] _filterPlane = [];
    // 필터의 곧은 RGB를 마스크 알파와 다시 결합하여 BGRA 사전 곱셈 결과를 만듭니다.
    internal unsafe void ApplyFilter(SKBitmap below, SKBitmap mask, int ox, int oy, VideoEffect effect, CancellationToken token)
    {
        var width = below.Width; var height = below.Height;
        var length = checked(width * height * 4);
        if (_filterInput.Length < length) _filterInput = new byte[length];
        var input = _filterInput;
        {
            Marshal.Copy(below.GetPixels(), input, 0, length);
            RunRows(height, width * (long)height, token, y =>
            {
                var end = (y + 1) * width * 4;
                for (var i = y * width * 4; i < end; i += 4)
                {
                    var alpha = input[i + 3];
                    if (alpha is 0 or 255) continue;
                    input[i] = (byte)Math.Min(255, (input[i] * 255 + alpha / 2) / alpha);
                    input[i + 1] = (byte)Math.Min(255, (input[i + 1] * 255 + alpha / 2) / alpha);
                    input[i + 2] = (byte)Math.Min(255, (input[i + 2] * 255 + alpha / 2) / alpha);
                }
            });
            if (effect.Kind == VideoEffectKind.Mosaic)
                Pixelize(input, width, height, Math.Clamp((int)Math.Round(effect.Style.Strength * _sx), 1, 1024),
                    Math.Clamp((int)Math.Round(effect.Style.Strength * _sy), 1, 1024), token);
            else
                Blur(input, width, height, Math.Clamp(effect.Style.Strength * _sx, .01, 1024),
                    Math.Clamp(effect.Style.Strength * _sy, .01, 1024), token);
            var maskWidth = mask.Width; var maskHeight = mask.Height; var maskStride = mask.RowBytes;
            var address = mask.GetPixels();
            RunRows(maskHeight, maskWidth * (long)maskHeight, token, y =>
            {
                var output = new Span<byte>((byte*)address + y * maskStride, maskWidth * 4);
                var start = ((y + oy) * width + ox) * 4;
                for (var dst = 0; dst < output.Length; dst += 4)
                {
                    var src = start + dst; var alpha = output[dst + 3];
                    output[dst] = (byte)((input[src] * alpha + 127) / 255);
                    output[dst + 1] = (byte)((input[src + 1] * alpha + 127) / 255);
                    output[dst + 2] = (byte)((input[src + 2] * alpha + 127) / 255);
                }
            });
        }
    }

    // 잘린 효과 영역의 좌상단에 블록을 정렬하고 각 RGB 채널의 정수 평균을 채웁니다.
    private static void Pixelize(byte[] pixels, int width, int height, int blockWidth, int blockHeight, CancellationToken token)
    {
        RunRows((height + blockHeight - 1) / blockHeight, width * (long)height, token, row =>
        {
            var y = row * blockHeight;
            var bottom = Math.Min(height, y + blockHeight);
            for (var x = 0; x < width; x += blockWidth)
            {
                var right = Math.Min(width, x + blockWidth);
                var count = (bottom - y) * (right - x);
                var blue = 0; var green = 0; var red = 0;
                for (var yy = y; yy < bottom; yy++)
                {
                    var end = (yy * width + right) * 4;
                    for (var i = (yy * width + x) * 4; i < end; i += 4)
                    { blue += pixels[i]; green += pixels[i + 1]; red += pixels[i + 2]; }
                }
                var b = (byte)(blue / count); var g = (byte)(green / count); var r = (byte)(red / count);
                for (var yy = y; yy < bottom; yy++)
                {
                    var end = (yy * width + right) * 4;
                    for (var i = (yy * width + x) * 4; i < end; i += 4)
                    { pixels[i] = b; pixels[i + 1] = g; pixels[i + 2] = r; }
                }
            }
        });
    }

    // FFmpeg gblur 기본 steps=1과 같은 양방향 1차 재귀 전달함수를 채널마다 평가합니다.
    // 계수 및 경계 정의: https://github.com/FFmpeg/FFmpeg/blob/master/libavfilter/vf_gblur.c
    // 수치 결과는 네이티브 SIMD의 연산 순서에 따라 최하위 반올림 비트가 달라질 수 있습니다.
    private void Blur(byte[] pixels, int width, int height, double sigmaX, double sigmaY, CancellationToken token)
    {
        var horizontal = BlurCoefficients(sigmaX); var vertical = BlurCoefficients(sigmaY);
        var length = checked(width * height);
        if (_filterPlane.Length < length) _filterPlane = new float[length];
        var plane = _filterPlane;
        {
            for (var channel = 0; channel < 3; channel++)
            {
                token.ThrowIfCancellationRequested();
                var c = channel;
                RunRows(height, length, token, y =>
                {
                    var start = y * width; var end = start + width;
                    for (var i = start; i < end; i++) plane[i] = pixels[i * 4 + c];
                    RecursiveLine(plane, start, 1, width, horizontal.Nu, horizontal.Boundary);
                });
                const int columnsPerBlock = 64;
                RunRows((width + columnsPerBlock - 1) / columnsPerBlock, length, token, block =>
                    RecursiveColumns(plane, width, height, block * columnsPerBlock, Math.Min(width, (block + 1) * columnsPerBlock), vertical.Nu, vertical.Boundary));
                var scale = horizontal.Scale * vertical.Scale;
                RunRows(height, length, token, y =>
                {
                    var end = (y + 1) * width;
                    for (var i = y * width; i < end; i++) pixels[i * 4 + c] = (byte)Math.Clamp(MathF.Round(plane[i] * scale), 0, 255);
                });
            }
        }
    }

    // 확산 방정식의 1단계 인수분해로 재귀 계수와 경계·최종 정규화 배율을 계산합니다.
    private static (float Nu, float Boundary, float Scale) BlurCoefficients(double sigma)
    {
        var singleSigma = (float)sigma;
        var lambda = (singleSigma * singleSigma) / 2.0;
        var nu = (1 + 2 * lambda - Math.Sqrt(1 + 4 * lambda)) / (2 * lambda);
        return ((float)nu, (float)(1 / (1 - nu)), (float)(nu / lambda));
    }

    // 한 행 또는 열의 양 끝을 연장한 경계 조건으로 정방향과 역방향 누적을 수행합니다.
    private static void RecursiveLine(float[] plane, int start, int step, int count, float nu, float boundary)
    {
        plane[start] *= boundary;
        var end = start + (count - 1) * step;
        for (var index = start + step; index <= end; index += step) plane[index] += nu * plane[index - step];
        plane[end] *= boundary;
        for (var index = end - step; index >= start; index -= step) plane[index] += nu * plane[index + step];
    }

    // 인접 열을 SIMD로 함께 계산하여 세로 방향의 큰 간격 메모리 접근을 줄입니다.
    private static void RecursiveColumns(float[] plane, int width, int height, int left, int right, float nu, float boundary)
    {
        var lanes = Vector<float>.Count;
        var vectorEnd = left + (right - left) / lanes * lanes;
        var coefficient = new Vector<float>(nu); var boundaryScale = new Vector<float>(boundary);
        for (var x = left; x < vectorEnd; x += lanes)
            (new Vector<float>(plane, x) * boundaryScale).CopyTo(plane, x);
        for (var y = 1; y < height; y++)
            for (var x = left; x < vectorEnd; x += lanes)
            {
                var i = y * width + x;
                (new Vector<float>(plane, i) + coefficient * new Vector<float>(plane, i - width)).CopyTo(plane, i);
            }
        var last = (height - 1) * width;
        for (var x = left; x < vectorEnd; x += lanes)
            (new Vector<float>(plane, last + x) * boundaryScale).CopyTo(plane, last + x);
        for (var y = height - 2; y >= 0; y--)
            for (var x = left; x < vectorEnd; x += lanes)
            {
                var i = y * width + x;
                (new Vector<float>(plane, i) + coefficient * new Vector<float>(plane, i + width)).CopyTo(plane, i);
            }
        for (var x = vectorEnd; x < right; x++) RecursiveLine(plane, x, width, height, nu, boundary);
    }

    // 작은 영역은 직렬로 처리하고 큰 영역만 제한된 병렬 작업으로 나눕니다.
    private static void RunRows(int count, long pixels, CancellationToken token, Action<int> action)
    {
        if (pixels < 262_144 || Environment.ProcessorCount < 2)
        {
            for (var index = 0; index < count; index++) { token.ThrowIfCancellationRequested(); action(index); }
            return;
        }
        Parallel.For(0, count, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, action);
    }
}
