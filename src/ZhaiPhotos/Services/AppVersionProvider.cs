/**
 * 应用版本提供器实现。
 * 职责：向数据层提供当前应用版本号，用于用户数据备份包中的版本字段。
 * 复用约定：实现 Core 层的 IAppVersionProvider 契约，在依赖注入容器中注册为单例；
 *          版本号取自入口程序集，与发布产物的程序集版本一致。
 * 关键约束：入口程序集无版本信息时返回空字符串，调用方不得据此中断备份流程。
 */

using System.Reflection;
using ZhaiPhotos.Core.Abstractions;

namespace ZhaiPhotos.Services;

/// <summary>基于入口程序集的应用版本提供器。</summary>
public sealed class AppVersionProvider : IAppVersionProvider
{
    /// <inheritdoc />
    public string Version => Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? string.Empty;
}
