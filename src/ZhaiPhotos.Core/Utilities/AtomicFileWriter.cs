/**
 * 原子文件写入模块。
 * 职责：统一「临时文件 + 原子替换 + 失败清理 + 建父目录」的落盘策略。
 * 复用约定：设置、备份、缩略图缓存等需要原子落盘的场景统一调用本模块，不再各自拼装临时路径；
 *          写入内容编码由调用方指定，默认使用 UTF-8 无 BOM，与现有 JSON 序列化约定一致。
 * 关键约束：临时文件与目标文件必须同目录以保证 File.Move 为原子操作；
 *          失败或取消时只清理临时文件，绝不触碰目标文件；
 *          编码与文件流选项在写入前固定，避免半截文件被误读为有效数据。
 */

using System.Text;

namespace ZhaiPhotos.Core.Utilities;

/// <summary>提供原子替换语义的文件写入工具。</summary>
public static class AtomicFileWriter
{
    /// <summary>以 UTF-8 无 BOM 编码原子写入文本。</summary>
    public static Task WriteAllTextAsync(
        string path,
        string content,
        CancellationToken cancellationToken = default) =>
        WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken);

    /// <summary>按指定编码原子写入文本。</summary>
    public static async Task WriteAllTextAsync(
        string path,
        string content,
        Encoding encoding,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new ArgumentException("目标路径不能为空。", nameof(path));
        }

        EnsureParentDirectory(path);
        var temporaryPath = path + ".tmp";

        try
        {
            await File.WriteAllTextAsync(temporaryPath, content, encoding, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    /// <summary>原子写入字节内容。</summary>
    public static async Task WriteAllBytesAsync(
        string path,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(path))
        {
            throw new ArgumentException("目标路径不能为空。", nameof(path));
        }

        EnsureParentDirectory(path);
        var temporaryPath = path + ".tmp";

        try
        {
            await File.WriteAllBytesAsync(temporaryPath, content, cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }
    }

    /// <summary>尽力删除文件，忽略 IO 与权限异常。</summary>
    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败只影响磁盘上的一份临时文件，不改变主流程结果。
        }
    }

    private static void EnsureParentDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }
}
