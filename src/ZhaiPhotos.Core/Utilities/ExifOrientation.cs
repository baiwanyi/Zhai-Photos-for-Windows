/**
 * EXIF 方向标记模块。
 * 职责：把 EXIF Orientation 标记（1–8）换算为界面显示所需的顺时针角度与宽高交换判定。
 * 复用约定：查看器与放映页统一调用本模块，禁止各自维护 switch 映射；
 *          仅含 BCL 依赖，保持 Core 层纯 net10.0 约束。
 * 关键约束：无效或未知标记一律按 0 度处理，避免损坏的 EXIF 让图片以错误朝向显示；
 *          镜像类标记（5–8）同样交换宽高，但本模块只提供角度换算，不处理镜像翻转。
 */

namespace ZhaiPhotos.Core.Utilities;

/// <summary>EXIF 方向标记的换算工具。</summary>
public static class ExifOrientation
{
    /// <summary>把方向标记换算为顺时针旋转角度（度）；未知标记返回 0。</summary>
    public static int ToClockwiseDegrees(int orientation) => orientation switch
    {
        3 => 180,
        6 => 90,
        8 => 270,
        _ => 0
    };

    /// <summary>判断方向标记是否导致宽高互换（5–8）。</summary>
    public static bool IsSwapped(int orientation) => orientation is >= 5 and <= 8;
}
