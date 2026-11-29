/**
 * 任务栏进度指示器（Win32 ITaskbarList3 的最小封装）。
 * 职责：把窗口级长任务映射到任务栏按钮的进度态，应用最小化或在后台时也能看到「正在索引」。
 * 复用约定：只暴露不确定态的开 / 关两个动作，不传百分比——索引总量在枚举完成前不可知。
 * 关键约束：COM 接口方法必须按 vtable 顺序完整声明（ITaskbarList → List2 → List3），
 *          漏声明会让后续方法偏移到错误槽位；任何失败都必须静默降级，
 *          任务栏提示属辅助信息，绝不能影响索引本身。
 */

using System.Runtime.InteropServices;

namespace ZhaiPhotos.Views;

/// <summary>任务栏按钮的进度状态指示。</summary>
internal static class TaskbarProgress
{
    /// <summary>TBPF_NOPROGRESS：不显示进度。</summary>
    private const int NoProgress = 0x0;

    /// <summary>TBPF_INDETERMINATE：不确定态（滚动条式），用于总量未知的任务。</summary>
    private const int Indeterminate = 0x1;

    /// <summary>TaskbarList 的 CLSID。</summary>
    private static readonly Guid TaskbarListClsid = new("56FDF344-FD6D-11d0-958A-006097C9A090");

    private static ITaskbarList3? _taskbar;

    /// <summary>初始化是否已失败：一次失败后不再重试，避免每次状态变化都走一遍异常路径。</summary>
    private static bool _unavailable;

    /// <summary>按是否处于长任务切换任务栏的不确定进度态。</summary>
    /// <param name="hwnd">窗口句柄。</param>
    /// <param name="active">true 显示不确定进度，false 清除。</param>
    public static void SetIndeterminate(IntPtr hwnd, bool active)
    {
        if (hwnd == IntPtr.Zero || _unavailable)
        {
            return;
        }

        try
        {
            _taskbar ??= CreateTaskbar();

            if (_taskbar is null)
            {
                _unavailable = true;
                return;
            }

            _taskbar.SetProgressState(hwnd, active ? Indeterminate : NoProgress);
        }
        catch (Exception)
        {
            // 单次调用失败（任务栏按钮尚未建立等）不永久禁用：状态变化频率很低，
            // 下次再试的成本可以忽略；只有 CLSID 完全不可用才在 CreateTaskbar 处永久降级。
        }
    }

    /// <summary>创建并初始化 TaskbarList 实例。</summary>
    /// <returns>COM 实例；平台不支持时返回 null。</returns>
    private static ITaskbarList3? CreateTaskbar()
    {
        var type = Type.GetTypeFromCLSID(TaskbarListClsid);

        if (type is null)
        {
            return null;
        }

        var instance = (ITaskbarList3?)Activator.CreateInstance(type);
        instance?.HrInit();
        return instance;
    }

    /// <summary>ITaskbarList3 及它继承的两个接口：方法顺序即 vtable 顺序，不得调整或省略。</summary>
    [ComImport]
    [Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        void HrInit();

        void AddTab(IntPtr hwnd);

        void DeleteTab(IntPtr hwnd);

        void ActivateTab(IntPtr hwnd);

        void SetActiveAlt(IntPtr hwnd);

        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);

        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);

        void SetProgressState(IntPtr hwnd, int flags);
    }
}
