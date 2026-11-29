/**
 * 设置页代码后置——局域网访问（partial）。
 * 职责：共享开关、端口与访问密码的落盘、活跃会话的查看与踢出、访问地址经系统浏览器打开。
 * 复用约定：配置应用与状态经 SettingsViewModel.ApplyWebSharingAsync 完成（内部负责
 *          服务实例重建与广播）；访问密码经 SetWebPasswordEnabledAsync 随机生成或清除；
 *          会话踢出经 RevokeAllSessions / RevokeSessionById。
 * 关键约束：端口与上次应用值相同时跳过应用——ApplyWebSharingAsync 会销毁并重建服务器实例，
 *          无谓重启会让已连接的客户端断开；密码由系统随机生成、明文只读显示，
 *          不再接受手工输入（6 位数字无法通过用户密码强度校验）；
 *          访问地址来源为本机监听地址而非任意外部输入。
 */

using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ZhaiPhotos.Views;

/// <summary>设置页的局域网访问。</summary>
public sealed partial class SettingsPage
{
    private bool _isWebSharingOn;

    /// <summary>上次已应用的端口文本；用于判断输入框失焦时是否真的需要重建服务。</summary>
    private string _appliedPortText = string.Empty;

    /// <summary>局域网开关是否打开；驱动「端口与密码」展开区的显隐与右侧状态文字。</summary>
    public bool IsWebSharingOn
    {
        get => _isWebSharingOn;
        set
        {
            if (_isWebSharingOn == value)
            {
                return;
            }

            _isWebSharingOn = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(WebSharingStateText));
        }
    }

    /// <summary>开关状态文字：置于开关左侧。</summary>
    public string WebSharingStateText => IsWebSharingOn ? "开启" : "关闭";

    private bool _isWebPasswordOn;

    /// <summary>访问密码开关是否打开；驱动密码明文与「重新生成」按钮的可用性。</summary>
    public bool IsWebPasswordOn
    {
        get => _isWebPasswordOn;
        set
        {
            if (_isWebPasswordOn == value)
            {
                return;
            }

            _isWebPasswordOn = value;
            OnPropertyChanged();
        }
    }

    /// <summary>回填密码开关期间为 true：此时的变化来自程序，不得触发服务重建。</summary>
    private bool _isSyncingWebPassword;

    /// <summary>回填主共享开关期间为 true：程序化赋 IsOn 会触发 Toggled，不得据此重建服务。</summary>
    private bool _isSyncingWebSharing;

    /// <summary>按当前设置同步 Web 区块的控件状态。</summary>
    private void SyncWebSharingControls()
    {
        var settings = ViewModel.Settings;

        // 端口必须先于开关回填：开关的 Toggled 一旦未被抑制，会用旧端口重建服务。
        WebPortBox.Text = settings.WebSharingPort.ToString(CultureInfo.InvariantCulture);
        _appliedPortText = WebPortBox.Text;

        _isSyncingWebSharing = true;
        try
        {
            WebSharingToggle.IsOn = settings.IsWebSharingEnabled;
        }
        finally
        {
            _isSyncingWebSharing = false;
        }

        IsWebSharingOn = settings.IsWebSharingEnabled;

        // 密码开关同样要抑制回填触发的 Toggled：否则仅打开设置页就会重新生成一次密码。
        _isSyncingWebPassword = true;
        try
        {
            IsWebPasswordOn = ViewModel.IsWebPasswordEnabled;
            WebPasswordToggle.IsOn = IsWebPasswordOn;
        }
        finally
        {
            _isSyncingWebPassword = false;
        }

        // 网卡选项每次进入设置页重枚举：Wi-Fi 与有线之间切换后地址集合会变。
        // 回填期间抑制 SelectionChanged 的应用逻辑，避免仅打开设置页就重建一次服务。
        _isSyncingWebBind = true;
        try
        {
            ViewModel.RefreshWebBindOptions();
        }
        finally
        {
            _isSyncingWebBind = false;
        }
    }

    /// <summary>回填网卡下拉期间为 true：此时的选择变化来自程序而非用户，不得触发服务重建。</summary>
    private bool _isSyncingWebBind;

    /// <summary>监听网卡切换：落盘并重建服务，使暴露面收敛即时生效。</summary>
    private async void OnWebBindSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingWebBind)
        {
            return;
        }

        await ApplyWebSharingAsync();
    }

    /// <summary>开关切换即生效，并驱动「端口与密码」展开区的显隐。</summary>
    private async void OnWebSharingToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingWebSharing)
        {
            return;
        }

        IsWebSharingOn = WebSharingToggle.IsOn;
        await ApplyWebSharingAsync();
    }

    /// <summary>访问密码开关：开启生成 6 位随机数字，关闭清除密码（此后无需密码即可访问）。</summary>
    private async void OnWebPasswordToggled(object sender, RoutedEventArgs e)
    {
        if (_isSyncingWebPassword)
        {
            return;
        }

        IsWebPasswordOn = WebPasswordToggle.IsOn;
        await ViewModel.SetWebPasswordEnabledAsync(WebPasswordToggle.IsOn);
    }

    /// <summary>把当前访问密码复制到剪贴板：按钮文案即密码，点击即复制。</summary>
    /// <remarks>
    /// 按钮在未启用密码时已禁用（文案为「未启用密码」），这里再兜一次空值；
    /// 不覆写按钮文案做「已复制」反馈——文案由绑定提供，手写会顶掉绑定、后续换码不再刷新。
    /// </remarks>
    private void OnCopyWebPasswordClick(object sender, RoutedEventArgs e)
    {
        var password = ViewModel.WebAccessPassword;

        if (string.IsNullOrEmpty(password))
        {
            return;
        }

        var package = new DataPackage();
        package.SetText(password);
        Clipboard.SetContent(package);
    }

    /// <summary>端口输入框失焦时应用配置，替代「保存」按钮。</summary>
    /// <remarks>
    /// 端口与上次应用值相同时直接跳过：ApplyWebSharingAsync 会销毁并重建服务器实例，
    /// 无谓重启会让已连接的局域网客户端断开。密码不走这里——它由开关驱动。
    /// </remarks>
    private async void OnWebSettingLostFocus(object sender, RoutedEventArgs e)
    {
        if (string.Equals(WebPortBox.Text, _appliedPortText, StringComparison.Ordinal))
        {
            return;
        }

        await ApplyWebSharingAsync();
    }

    /// <summary>按控件当前值应用局域网配置。</summary>
    private async Task ApplyWebSharingAsync()
    {
        var port = int.TryParse(WebPortBox.Text, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 8756;

        await ViewModel.ApplyWebSharingAsync(
            WebSharingToggle.IsOn,
            port,
            ViewModel.SelectedWebBindAddress);

        _appliedPortText = WebPortBox.Text;
        OnPropertyChanged(nameof(ViewModel.WebStatusText));
    }

    /// <summary>踢出全部活跃会话：所有已登录设备需重新登录。</summary>
    private void OnRevokeSessionsClick(object sender, RoutedEventArgs e)
    {
        ViewModel.RevokeAllSessions();
    }

    /// <summary>踢出单个活跃会话：会话的公开 ID 经按钮 Tag 传入（非认证令牌）。</summary>
    private void OnRevokeSessionClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string sessionId })
        {
            ViewModel.RevokeSessionById(sessionId);
        }
    }

    /// <summary>点击访问地址：交给系统默认浏览器打开。</summary>
    /// <remarks>
    /// 显式走 ShellExecute（UseShellExecute 单参数、无命令拼接），不依赖
    /// HyperlinkButton.NavigateUri 的桌面自动行为；URL 先经绝对 URI 校验，
    /// 且来源为本机 Web 服务自身的监听地址，非任意外部输入。
    /// </remarks>
    private void OnWebAccessUrlClick(object sender, RoutedEventArgs e)
    {
        if (sender is not HyperlinkButton { Tag: string url }
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            return;
        }

        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri)
        {
            UseShellExecute = true
        });
    }
}
