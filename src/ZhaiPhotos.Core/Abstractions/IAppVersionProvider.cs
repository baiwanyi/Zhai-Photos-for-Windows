/**
 * 应用版本提供器契约。
 * 职责：为数据层提供当前应用版本号，避免备份服务直接读取宿主入口程序集状态。
 * 复用约定：由界面层注册实现并注入数据层服务；测试可注入固定版本以获得可复现的备份包。
 * 关键约束：版本号为空是合法结果（如测试宿主无版本信息），调用方不得据此抛异常。
 */

namespace ZhaiPhotos.Core.Abstractions;

/// <summary>提供当前应用版本号。</summary>
public interface IAppVersionProvider
{
    /// <summary>当前应用版本；无版本信息时为空字符串。</summary>
    string Version { get; }
}
