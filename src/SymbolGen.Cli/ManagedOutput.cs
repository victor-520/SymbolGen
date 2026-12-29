using System.Security.Cryptography;
using System.Text;

namespace SymbolGen.Cli;

/// <summary>
/// 限制生成范围，只有生成标记和上一次内容摘要同时匹配才允许替换
/// </summary>
internal static class ManagedOutput
{
    #region 路径边界
    /// <summary>
    /// 只接受配置目录内的相对路径，逐级排除链接和联接
    /// </summary>
    /// <param name="root">配置文件所在目录</param>
    /// <param name="relative">用户声明的相对路径</param>
    /// <returns>规范化的绝对路径</returns>
    internal static string Resolve(string root, string relative)
    {
        if (
            string.IsNullOrWhiteSpace(relative)
            || Path.IsPathRooted(relative)
            || relative.Contains(':')
            || relative.IndexOfAny(['\r', '\n']) >= 0
        )
            throw new ArgumentException($"需要配置目录内的相对路径：{relative}");
        var current = root;
        foreach (
            var part in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        )
        {
            if (part == ".")
                continue;
            if (part.Length == 0 || part == ".." || part.EndsWith(' ') || part.EndsWith('.'))
                throw new ArgumentException($"不安全的目录或文件名：{relative}");
            current = Path.Combine(current, part);
            RejectLink(current);
        }
        return current;
    }

    /// <summary>
    /// 校验输出扩展名以及配置、输入、源码和摘要文件的相互独立性
    /// </summary>
    /// <param name="config">配置文件</param>
    /// <param name="input">数据文件</param>
    /// <param name="output">生成文件</param>
    internal static void VerifyPaths(string config, string input, string output)
    {
        var stamp = output + ".symbolgen";
        if (
            new[] { config, input, output, stamp }
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count() != 4
        )
            throw new ArgumentException("配置、输入、输出和摘要路径不能重合");
        if (
            !output.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            || Directory.Exists(output)
            || Directory.Exists(stamp)
        )
            throw new ArgumentException("输出必须是 .g.cs 文件");
        RejectLink(stamp);
    }

    /// <summary>
    /// 同时检查已有路径和目标已失效的链接
    /// </summary>
    /// <param name="path">当前路径段</param>
    private static void RejectLink(string path)
    {
        var file = new FileInfo(path);
        if (
            file.LinkTarget != null
            || (File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0
        )
            throw new ArgumentException($"路径包含链接或联接：{path}");
    }
    #endregion


    #region 输出管理
    /// <summary>
    /// 检查模式不写盘，生成模式先校验归属，再在同目录替换
    /// </summary>
    /// <param name="path">唯一获准写入的源码路径</param>
    /// <param name="source">Core 生成的完整源码</param>
    /// <param name="check">是否仅比较现有内容</param>
    /// <returns>一致或完成写入返回零，检查发现差异返回三</returns>
    internal static int Apply(string path, string source, bool check)
    {
        var stamp = path + ".symbolgen";
        var bytes = Encoding.UTF8.GetBytes(source);
        var previous = File.Exists(path) ? File.ReadAllBytes(path) : null;
        var same = previous != null && previous.AsSpan().SequenceEqual(bytes);
        if (check)
        {
            if (!same)
                Console.Error.WriteLine($"缺失或过期：{path}");
            else
                Console.WriteLine($"已同步 {path}");
            return same ? 0 : 3;
        }
        var saved = File.Exists(stamp) ? File.ReadAllBytes(stamp) : null;
        // 从 Core 的新源码取首行，确保归属检查与生成标记同步。
        var header = bytes.AsSpan(0, Array.IndexOf(bytes, (byte)'\n') + 1);
        var owned =
            header.Length > 1
            && previous is not null
            && saved is not null
            && previous.AsSpan().StartsWith(header)
            && saved.AsSpan().SequenceEqual(Stamp(previous));
        if (!owned && (previous != null || saved != null))
            throw new IOException($"无法确认文件归属或内容已被修改，未覆盖：{path}");
        if (same)
        {
            Console.WriteLine($"无变化 {path}");
            return 0;
        }
        if (
            previous != null
            && ((File.GetAttributes(path) | File.GetAttributes(stamp)) & FileAttributes.ReadOnly)
                != 0
        )
            throw new IOException($"输出或摘要为只读：{path}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Publish(stamp, Stamp(bytes), saved != null);
        try
        {
            Publish(path, bytes, previous != null);
        }
        catch
        {
            if (saved == null)
                File.Delete(stamp);
            else
                Publish(stamp, saved, true);
            throw;
        }
        Console.WriteLine($"已生成 {path}");
        return 0;
    }

    /// <summary>
    /// 将所有权标识与精确字节绑定，避免普通自动生成标记被误认
    /// </summary>
    /// <param name="bytes">上次生成的源码字节</param>
    /// <returns>带工具标识的内容摘要</returns>
    private static byte[] Stamp(byte[] bytes) =>
        Encoding.ASCII.GetBytes(
            "SymbolGen.Cli v1 " + Convert.ToHexString(SHA256.HashData(bytes)) + "\n"
        );

    /// <summary>
    /// 临时文件完整落盘后才发布，首次创建禁止覆盖已有目标
    /// </summary>
    /// <param name="path">目标文件</param>
    /// <param name="bytes">待发布内容</param>
    /// <param name="replace">是否已确认现有目标归属</param>
    private static void Publish(string path, byte[] bytes, bool replace)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path)!, Path.GetRandomFileName());
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (stream)
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temp, path, replace);
        }
        finally
        {
            File.Delete(temp);
        }
    }
    #endregion
}
