/**
 * EXIF 方向换算工具的单元测试。
 * 职责：覆盖 1–8 全部方向标记的换算结果与宽高交换判定，防止查看器与放映页的映射漂移。
 * 复用约定：纯逻辑测试，无文件系统与 UI 依赖；xunit 命名沿用「方法_场景_预期」。
 * 关键约束：未知标记（0、9、负数）必须退化为 0 度，禁止回落到镜像等错误映射。
 */

using ZhaiPhotos.Core.Utilities;
using Xunit;

namespace ZhaiPhotos.Core.Tests;

/// <summary>ExifOrientation 测试。</summary>
public sealed class ExifOrientationTests
{
    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 180)]
    [InlineData(4, 0)]
    [InlineData(5, 0)]
    [InlineData(6, 90)]
    [InlineData(7, 0)]
    [InlineData(8, 270)]
    public void ToClockwiseDegrees_有效方向标记_返回对应角度(int orientation, int expected)
    {
        Assert.Equal(expected, ExifOrientation.ToClockwiseDegrees(orientation));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    [InlineData(-1)]
    public void ToClockwiseDegrees_未知方向标记_返回零度(int orientation)
    {
        Assert.Equal(0, ExifOrientation.ToClockwiseDegrees(orientation));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(7, true)]
    [InlineData(8, true)]
    [InlineData(9, false)]
    public void IsSwapped_方向标记_正确判定宽高交换(int orientation, bool expected)
    {
        Assert.Equal(expected, ExifOrientation.IsSwapped(orientation));
    }
}
