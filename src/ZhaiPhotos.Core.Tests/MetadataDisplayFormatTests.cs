/**
 * 元数据展示格式工具的单元测试。
 * 职责：覆盖像素尺寸的组合缺失场景与占位符常量，防止图像/视频详情面板出现「0 × 0」误导文本。
 * 复用约定：纯逻辑测试，只依赖 BCL；xunit 命名沿用「方法_场景_预期」。
 * 关键约束：宽或高任一缺失（null）都必须返回占位符；模型层负责保证有效尺寸为正数，
 *          本测试不假设格式化器会改写 0 值，以免锁定并非现有的行为。
 */

using ZhaiPhotos.Core.Utilities;
using Xunit;

namespace ZhaiPhotos.Core.Tests;

/// <summary>MetadataDisplayFormat 测试。</summary>
public sealed class MetadataDisplayFormatTests
{
    [Fact]
    public void FormatDimensions_宽高齐全_返回尺寸文本()
    {
        Assert.Equal("1920 × 1080", MetadataDisplayFormat.FormatDimensions(1920, 1080));
    }

    [Theory]
    [InlineData(null, 1080)]
    [InlineData(1920, null)]
    [InlineData(null, null)]
    public void FormatDimensions_任一维度缺失_返回占位符(int? width, int? height)
    {
        Assert.Equal(MetadataDisplayFormat.Placeholder, MetadataDisplayFormat.FormatDimensions(width, height));
    }

    [Fact]
    public void Placeholder_与模型展示一致_为全角破折号()
    {
        Assert.Equal("—", MetadataDisplayFormat.Placeholder);
    }
}
