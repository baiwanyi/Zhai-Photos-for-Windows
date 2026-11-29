/**
 * 主窗口代码后置——索引进度呈现（partial）。
 * 职责：把 SettingsViewModel 的索引状态映射到两处可见反馈——左栏「图库」项文案
 *      （含百分比进度）与任务栏按钮的不确定进度；索引结束全部复位。
 *      不在图库页内容区插入条幅：进度直接跟在左栏标题后，避免遮挡浏览区域。
 * 复用约定：进度文案与百分比统一取 SettingsViewModel（StatusText / IndexProgress /
 *          IsIndexProgressIndeterminate，与设置页同一来源、同一条扫描链路），不在此另立状态；
 *          索引无论从主窗口「添加文件夹」还是设置页「立即索引」发起都能覆盖。
 * 关键约束：任务栏属最佳努力，失败静默降级（见 TaskbarProgress），不得影响索引本身；
 *          左栏只改 Content 文本、不动 Tag 与 MenuItems，避免影响选中态与导航匹配；
 *          总量未知时只显示「索引中」而不追加百分比，避免误导用户。
 */

using System.ComponentModel;
using Microsoft.UI.Xaml.Controls;
using ZhaiPhotos.ViewModels;

namespace ZhaiPhotos.Views;

public sealed partial class MainWindow
{
    /// <summary>「图库」导航项在索引期间的文案；百分比由 ApplyGalleryIndexLabel 直接追加。</summary>
    private const string GalleryIndexingLabel = "图库 · 索引中";

    /// <summary>「图库」导航项的常态文案。</summary>
    private const string GalleryIdleLabel = "图库";

    /// <summary>图库行右键菜单里「添加文件夹」项的文本，用于在索引期间定位并置灰。</summary>
    private const string AddMediaFolderMenuText = "添加文件夹";

    /// <summary>设置视图模型属性变化的入口：只接索引状态与进度文案两类通知。</summary>
    /// <param name="sender">事件源（设置为同一实例，可忽略）。</param>
    /// <param name="e">属性变更参数。</param>
    private void OnIndexingPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SettingsViewModel.IsIndexing):
                ApplyIndexingState(_settings.IsIndexing);
                break;

            case nameof(SettingsViewModel.IndexProgress):
                if (_settings.IsIndexing)
                {
                    ApplyGalleryIndexLabel();
                }

                break;
        }
    }

    /// <summary>把索引状态一次性落到左栏、图库页与任务栏。</summary>
    /// <param name="isIndexing">当前是否在索引。</param>
    private void ApplyIndexingState(bool isIndexing)
    {
        if (isIndexing)
        {
            ApplyGalleryIndexLabel();
        }
        else
        {
            GalleryNavItem.Content = GalleryIdleLabel;
        }

        ApplyGalleryMenuState(isIndexing);

        // 窗口句柄在构造期可能尚未建立；GetWindowHandle 返回 0 时 TaskbarProgress 直接跳过。
        TaskbarProgress.SetIndeterminate(
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            isIndexing);
    }

    /// <summary>刷新左栏「图库」文案：始终在「索引中」后追加当前进度百分比。</summary>
    private void ApplyGalleryIndexLabel()
    {
        GalleryNavItem.Content = $"{GalleryIndexingLabel} {(int)Math.Round(_settings.IndexProgress)}%";
    }

    /// <summary>索引期间禁用「添加文件夹」菜单项。</summary>
    /// <param name="isIndexing">当前是否在索引。</param>
    /// <remarks>
    /// 扫描期间新增扫描源不会自动索引（AddFolderAsync 直接跳过，只在设置页写一句状态文字），
    /// 不禁用就成了「加了却没扫描」的静默失败。
    /// 菜单项按文本定位而非 x:Name：本项目的 XAML 产物在多次增量构建后出现过 XBF 与连接点代码
    /// 不同步、新增连接点即启动崩溃的问题，这里刻意不改 XAML，状态在索引状态变化时一次写入。
    /// </remarks>
    private void ApplyGalleryMenuState(bool isIndexing)
    {
        if (GalleryNavItem.ContextFlyout is not MenuFlyout menu)
        {
            return;
        }

        foreach (var entry in menu.Items)
        {
            if (entry is MenuFlyoutItem { Text: AddMediaFolderMenuText } item)
            {
                item.IsEnabled = !isIndexing;
            }
        }
    }
}
