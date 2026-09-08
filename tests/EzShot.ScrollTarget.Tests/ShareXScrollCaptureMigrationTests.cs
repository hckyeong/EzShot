#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using EzShot.Core.Capture;
using EzShot.App.Services;

namespace EzShot.ScrollTarget.Tests;

// ShareX df5097520dffbfa1997d6556e38a6a6fb25a9fa5의 Bitmap 원본 비교기를 독립 실행합니다.
// 수정일: 2026-09-08, EzShot 검사에서 기본 옵션과 매칭 정보를 노출하도록 연결했습니다.
internal sealed class ShareXBitmapOracle
{
    private enum ScrollingCaptureStatus { Successful, PartiallySuccessful, Failed }
    private ScrollingCaptureStatus status;
    private int bestMatchCount, bestMatchIndex, bestIgnoreBottomOffset;
    internal int MatchCount, MatchIndex, IgnoreBottomOffset;
    internal bool Estimated;
    // 원본과 동일한 네이티브 바이트 비교를 사용합니다.
    [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int memcmp(IntPtr left, IntPtr right, int count);
    // 원본 누적 Bitmap의 행 매칭과 잘라 붙이기를 그대로 실행합니다.
        internal Bitmap? CombineImages(Bitmap? result, Bitmap currentImage)
        {
            if (result == null)
            {
                status = ScrollingCaptureStatus.Successful;

                return (Bitmap)currentImage.Clone();
            }

            int matchCount = 0;
            int matchIndex = 0;
            int matchLimit = currentImage.Height / 2;

            int ignoreSideOffset = Math.Max(50, currentImage.Width / 20);
            ignoreSideOffset = Math.Min(ignoreSideOffset, currentImage.Width / 3);

            Rectangle rect = new Rectangle(ignoreSideOffset, result.Height - currentImage.Height, currentImage.Width - ignoreSideOffset * 2, currentImage.Height);

            BitmapData bdResult = result.LockBits(new Rectangle(0, 0, result.Width, result.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            BitmapData bdCurrentImage = currentImage.LockBits(new Rectangle(0, 0, currentImage.Width, currentImage.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            int stride = bdResult.Stride;
            int pixelSize = stride / result.Width;
            IntPtr resultScan0 = bdResult.Scan0 + pixelSize * ignoreSideOffset;
            IntPtr currentImageScan0 = bdCurrentImage.Scan0 + pixelSize * ignoreSideOffset;
            int compareLength = pixelSize * rect.Width;

            int ignoreBottomOffsetMax = currentImage.Height / 3;
            int ignoreBottomOffset = Math.Max(50, currentImage.Height / 10);

            if (true)
            {
                IntPtr resultScan0Last = resultScan0 + (result.Height - 1) * stride;
                IntPtr currentImageScan0Last = currentImageScan0 + (currentImage.Height - 1) * stride;

                for (int i = 0; i <= ignoreBottomOffsetMax; i++)
                {
                    if (memcmp(resultScan0Last - i * stride, currentImageScan0Last - i * stride, compareLength) != 0)
                    {
                        ignoreBottomOffset += i;
                        break;
                    }
                }

                ignoreBottomOffset = Math.Max(ignoreBottomOffset, bestIgnoreBottomOffset);
            }

            ignoreBottomOffset = Math.Min(ignoreBottomOffset, ignoreBottomOffsetMax);

            int rectBottom = rect.Bottom - ignoreBottomOffset - 1;

            for (int currentImageY = currentImage.Height - 1; currentImageY >= 0 && matchCount < matchLimit; currentImageY--)
            {
                int currentMatchCount = 0;

                for (int y = 0; currentImageY - y >= 0 && currentMatchCount < matchLimit; y++)
                {
                    if (memcmp(resultScan0 + ((rectBottom - y) * stride), currentImageScan0 + ((currentImageY - y) * stride), compareLength) == 0)
                    {
                        currentMatchCount++;
                    }
                    else
                    {
                        break;
                    }
                }

                if (currentMatchCount > matchCount)
                {
                    matchCount = currentMatchCount;
                    matchIndex = currentImageY;
                }
            }

            result.UnlockBits(bdResult);
            currentImage.UnlockBits(bdCurrentImage);

            bool bestGuess = false;

            if (matchCount == 0 && bestMatchCount > 0)
            {
                matchCount = bestMatchCount;
                matchIndex = bestMatchIndex;
                ignoreBottomOffset = bestIgnoreBottomOffset;
                bestGuess = true;
            }

            MatchCount = matchCount; MatchIndex = matchIndex; IgnoreBottomOffset = ignoreBottomOffset; Estimated = bestGuess;

            if (matchCount > 0)
            {
                int matchHeight = currentImage.Height - matchIndex - 1;

                if (matchHeight > 0)
                {
                    if (matchCount > bestMatchCount)
                    {
                        bestMatchCount = matchCount;
                        bestMatchIndex = matchIndex;
                        bestIgnoreBottomOffset = ignoreBottomOffset;
                    }

                    Bitmap newResult = new Bitmap(result.Width, result.Height - ignoreBottomOffset + matchHeight);

                    using (Graphics g = Graphics.FromImage(newResult))
                    {
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;

                        g.DrawImage(result, new Rectangle(0, 0, result.Width, result.Height - ignoreBottomOffset),
                            new Rectangle(0, 0, result.Width, result.Height - ignoreBottomOffset), GraphicsUnit.Pixel);
                        g.DrawImage(currentImage, new Rectangle(0, result.Height - ignoreBottomOffset, currentImage.Width, matchHeight),
                            new Rectangle(0, matchIndex + 1, currentImage.Width, matchHeight), GraphicsUnit.Pixel);
                    }

                    if (bestGuess)
                    {
                        status = ScrollingCaptureStatus.PartiallySuccessful;
                    }
                    else if (status != ScrollingCaptureStatus.PartiallySuccessful)
                    {
                        status = ScrollingCaptureStatus.Successful;
                    }

                    return newResult;
                }
            }

            status = ScrollingCaptureStatus.Failed;

            return null;
        }
}

public sealed class ShareXScrollCaptureMigrationTests
{
    // 큰 화면과 작은 화면의 133행 이동 및 마지막 17행 이동을 원본 Bitmap과 대조합니다.
    [Theory]
    [InlineData(1278, 1270, 0)]
    [InlineData(3840, 1944, 24)]
    [InlineData(97, 300, 0)]
    public void Sequential_Matches_Are_Bitmap_Identical(int width, int height, int footer)
    {
        var frames = new[] { 0, 133, 266, 283 }.Select(y => CreateFrame(width, height, y, footer)).ToArray();
        var actual = Verify(frames);
        Assert.Equal(height + 283, actual.Height);
        Assert.True(CreateFrame(width, height + 283, 0, footer).Bgra32Pixels.Span.SequenceEqual(actual.Bgra32Pixels.Span));
    }

    // 일치 실패 뒤 원본의 이전 최선 추정 연결과 상태를 재현합니다.
    [Fact]
    public void Best_Guess_Reuses_Original_Match_And_Records_Estimation()
    {
        var frames = new[] { CreateFrame(97, 400, 0), CreateFrame(97, 400, 133), CreateFrame(97, 400, 9000) };
        Verify(frames);
        var composer = new ShareXScrollCaptureComposer();
        foreach (var frame in frames) composer.Append(frame, CancellationToken.None);
        Assert.Equal(1, composer.EstimatedJoinCount);
    }

    // 완전 흰 화면과 반복 무늬의 모호성도 원본 결과와 동일하게 검증합니다.
    [Theory]
    [InlineData(1)]
    [InlineData(11)]
    public void Repeated_Rows_Preserve_Original_No_Match(int period)
    {
        var first = CreateFrame(97, 300, 0);
        var bytes = first.Bgra32Pixels.ToArray();
        for (var y = 0; y < 300; y++)
            bytes.AsSpan(y * 97 * 4, 97 * 4).Fill(period == 1 ? (byte)255 : (byte)(y % period));
        var frame = ScrollCaptureFrame.FromOwnedBgra32Pixels(97, 300, bytes);
        Verify([frame, frame]);
    }

    // 원시 프레임 동일성은 비교 영역 밖의 한 픽셀 변화도 놓치지 않습니다.
    [Fact]
    public void Exact_Comparison_Detects_One_Pixel_Change()
    {
        var frame = CreateFrame(97, 300, 0);
        var bytes = frame.Bgra32Pixels.ToArray(); bytes[0] ^= 1;
        var changed = ScrollCaptureFrame.FromOwnedBgra32Pixels(97, 300, bytes);
        Assert.True(ShareXScrollCaptureComposer.AreIdentical(frame, frame));
        Assert.False(ShareXScrollCaptureComposer.AreIdentical(frame, changed));
        Verify([frame, changed]);
    }

    // 원본이 높이 증가 없는 이미지를 반환하는 경우 제품은 기존 결과를 보존하고 중단합니다.
    [Fact]
    public void Non_Growing_Original_Crop_Is_An_Explicit_Safety_Difference()
    {
        var first = CreateFrame(97, 300, 0);
        var bytes = first.Bgra32Pixels.ToArray(); bytes[0] ^= 1;
        var changed = ScrollCaptureFrame.FromOwnedBgra32Pixels(97, 300, bytes);
        var oracle = new ShareXBitmapOracle();
        using var initial = ToBitmap(first);
        using var current = ToBitmap(changed);
        using var original = oracle.CombineImages(initial, current);
        Assert.NotNull(original);
        Assert.Equal(first.Height, original.Height);
        var composer = new ShareXScrollCaptureComposer();
        composer.Append(first);
        var previous = composer.Result;
        Assert.Equal("NoMatch", composer.Append(changed).Status.ToString());
        Assert.Same(previous, composer.Result);
        Assert.Equal(1, composer.AcceptedFrameCount);
    }

    // 매 단계의 행 수·위치·하단 제외량과 최종 전 픽셀을 독립 원본과 비교합니다.
    internal static ScrollCaptureFrame Verify(ScrollCaptureFrame[] frames)
    {
        var oracle = new ShareXBitmapOracle();
        var composer = new ShareXScrollCaptureComposer();
        Bitmap? expected = null;
        try
        {
            foreach (var frame in frames)
            {
                using var current = ToBitmap(frame);
                using var next = oracle.CombineImages(expected, current);
                var actual = composer.Append(frame, CancellationToken.None);
                if (expected is not null)
                {
                    Assert.Equal(oracle.MatchCount, actual.MatchCount);
                    Assert.Equal(oracle.MatchIndex, actual.MatchIndex);
                    Assert.Equal(oracle.IgnoreBottomOffset, actual.IgnoreBottomOffset);
                }
                if (next is null || (expected is not null && next.Height <= expected.Height))
                {
                    Assert.Equal("NoMatch", actual.Status.ToString());
                    Assert.True(FromBitmap(expected!).Bgra32Pixels.Span.SequenceEqual(composer.Result!.Bgra32Pixels.Span));
                    break;
                }
                Assert.Equal(expected is null ? "FirstFrame" : oracle.Estimated ? "Estimated" : "Matched", actual.Status.ToString());
                Assert.Equal(next.Height - (expected?.Height ?? 0), actual.AddedRows);
                Assert.Equal(next.Height, actual.OutputHeight);
                expected?.Dispose(); expected = (Bitmap)next.Clone();
                var pixels = FromBitmap(expected);
                Assert.Equal(pixels.Height, composer.Result!.Height);
                Assert.True(pixels.Bgra32Pixels.Span.SequenceEqual(composer.Result.Bgra32Pixels.Span), "ShareX 원본 Bitmap과 누적 결과의 픽셀이 다릅니다.");
            }
            return composer.Result!;
        }
        finally { expected?.Dispose(); }
    }

    // 행 좌표에 따라 달라지는 압축 가능한 본문과 고정 하단을 생성합니다.
    internal static ScrollCaptureFrame CreateFrame(int width, int height, int start, int footer = 0)
    {
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var value = unchecked((uint)((start + y) * 7919 + x / 48 * 104729 + 3571));
            value ^= value << 13; value ^= value >> 17; value ^= value << 5;
            var i = (y * width + x) * 4;
            pixels[i] = y >= height - footer ? (byte)230 : (byte)value;
            pixels[i + 1] = y >= height - footer ? (byte)230 : (byte)(value >> 8);
            pixels[i + 2] = y >= height - footer ? (byte)230 : (byte)(value >> 16);
            pixels[i + 3] = 255;
        }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(width, height, pixels);
    }

    // 누적 Bitmap은 촬영 한도와 무관하게 전체 원시 픽셀을 읽습니다.
    private static ScrollCaptureFrame FromBitmap(Bitmap bitmap)
    {
        var pixels = new byte[bitmap.Width * bitmap.Height * 4];
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (var y = 0; y < bitmap.Height; y++)
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), pixels, y * bitmap.Width * 4, bitmap.Width * 4);
        }
        finally { bitmap.UnlockBits(data); }
        return ScrollCaptureFrame.FromOwnedBgra32Pixels(bitmap.Width, bitmap.Height, pixels);
    }

    // 관리 픽셀을 원본 비교기에 전달할 GDI Bitmap으로 복사합니다.
    internal static Bitmap ToBitmap(ScrollCaptureFrame frame)
    {
        var bitmap = new Bitmap(frame.Width, frame.Height, PixelFormat.Format32bppArgb);
        var data = bitmap.LockBits(new Rectangle(0, 0, frame.Width, frame.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var pixels = frame.Bgra32Pixels.ToArray();
            for (var row = 0; row < frame.Height; row++)
                Marshal.Copy(pixels, row * frame.Width * 4, IntPtr.Add(data.Scan0, row * data.Stride), frame.Width * 4);
        }
        finally { bitmap.UnlockBits(data); }
        return bitmap;
    }
}
