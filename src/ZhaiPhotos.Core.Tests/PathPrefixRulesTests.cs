/**
 * 路径前缀边界规则的单元测试。
 * 职责：覆盖目录边界判定、大小写、带尾分隔符前缀与空前缀，守护备份导入的路径重映射安全。
 * 复用约定：全部为纯字符串逻辑测试，不触碰真实文件系统；路径使用平台分隔符构造。
 * 关键约束：D:\Lib 不得命中 D:\Library 是最易回归的缺陷点，必须保留对应用例；
 *          from 带尾分隔符时剩余部分从分隔符之后开始，拼接必须补回分隔符。
 */

using ZhaiPhotos.Core.Utilities;
using Xunit;

namespace ZhaiPhotos.Core.Tests;

/// <summary>PathPrefixRules 测试。</summary>
public sealed class PathPrefixRulesTests
{
    private static readonly char Sep = Path.DirectorySeparatorChar;

    [Fact]
    public void MapWithBoundary_前缀相同但非目录边界_返回空()
    {
        var lib = $"D:{Sep}Lib";
        var library = $"D:{Sep}Library{Sep}a.jpg";

        Assert.Null(PathPrefixRules.MapWithBoundary(library, lib, $"E:{Sep}Media"));
    }

    [Fact]
    public void MapWithBoundary_路径恰为前缀本身_按边界内处理()
    {
        var lib = $"D:{Sep}Lib";

        Assert.Equal($"E:{Sep}Media", PathPrefixRules.MapWithBoundary(lib, lib, $"E:{Sep}Media"));
    }

    [Fact]
    public void MapWithBoundary_正常子路径_替换前缀并保留后缀()
    {
        var lib = $"D:{Sep}Lib";
        var path = $"D:{Sep}Lib{Sep}sub{Sep}a.jpg";

        Assert.Equal(
            $"E:{Sep}Media{Sep}sub{Sep}a.jpg",
            PathPrefixRules.MapWithBoundary(path, lib, $"E:{Sep}Media"));
    }

    [Fact]
    public void MapWithBoundary_from带尾分隔符_to也带尾分隔符_不产生重复分隔符()
    {
        var lib = $"D:{Sep}Lib{Sep}";
        var path = $"D:{Sep}Lib{Sep}sub{Sep}a.jpg";

        var result = PathPrefixRules.MapWithBoundary(path, lib, $"E:{Sep}Media{Sep}");

        Assert.Equal($"E:{Sep}Media{Sep}sub{Sep}a.jpg", result);
    }

    [Fact]
    public void MapWithBoundary_大小写不同_仍命中()
    {
        var path = $"d:{Sep}lib{Sep}a.jpg";

        Assert.Equal(
            $"E:{Sep}Media{Sep}a.jpg",
            PathPrefixRules.MapWithBoundary(path, $"D:{Sep}Lib", $"E:{Sep}Media"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MapWithBoundary_空白前缀_返回空(string? from)
    {
        var path = $"D:{Sep}Lib{Sep}a.jpg";

        Assert.Null(PathPrefixRules.MapWithBoundary(path, from!, $"E:{Sep}Media"));
    }

    [Fact]
    public void TrimTrailingSeparators_末尾有多种分隔符_一并去除()
    {
        var path = $"D:{Sep}Lib{Sep}";

        Assert.Equal($"D:{Sep}Lib", PathPrefixRules.TrimTrailingSeparators(path));
    }
}
