/**
 * 对话框显示辅助模块。
 * 职责：封装 ContentDialog.ShowAsync 的取消语义，把「外部关闭」与「用户取消」统一为可判别结果。
 * 复用约定：各页面自行构造 ContentDialog（内容形态各异），再统一经本模块显示；
 *          XamlRoot 由页面设置，本模块不感知具体页面类型。
 * 关键约束：OperationCanceledException 表示对话框被外部关闭（如应用退出），属预期行为不得视为崩溃；
 *          返回 null 表示外部关闭，调用方应据此静默返回，避免把预期关闭误判为确认操作。
 */

using Microsoft.UI.Xaml.Controls;

namespace ZhaiPhotos.Services;

/// <summary>对话框显示结果。</summary>
public static class DialogService
{
    /// <summary>显示对话框；返回是否点击主按钮，外部关闭返回 null。</summary>
    public static async Task<bool?> ShowAsync(ContentDialog dialog)
    {
        ContentDialogResult result;

        try
        {
            result = await dialog.ShowAsync();
        }
        catch (OperationCanceledException)
        {
            // 对话框被外部关闭（如应用退出）时 ShowAsync 会取消，属预期行为，不应视为崩溃。
            return null;
        }

        return result is ContentDialogResult.Primary;
    }
}
