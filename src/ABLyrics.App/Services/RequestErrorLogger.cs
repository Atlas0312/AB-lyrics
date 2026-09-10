using System.IO;

namespace ABLyrics.App.Services;

/// <summary>
/// 网络请求错误落盘日志。模式参考 <see cref="SyncOffsetRecorder"/>：
/// 写 %LOCALAPPDATA%/ABLyrics/logs/network.log，线程安全，写失败静默不抛。
/// 用于把原本被网络层 catch 静默吞掉的请求异常记录下来，便于诊断"网络崩了"。
/// </summary>
internal static class RequestErrorLogger
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ABLyrics",
        "logs",
        "network.log");

    private static readonly object Lock = new();

    public static void Log(string service, string operation, string url, Exception ex)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath)!;
            Directory.CreateDirectory(dir);

            var fileExists = File.Exists(FilePath);
            lock (Lock)
            {
                using var writer = new StreamWriter(FilePath, append: true);
                if (!fileExists)
                {
                    writer.WriteLine("timestamp,service,operation,url,message");
                }
                writer.WriteLine($"{DateTimeOffset.Now:O},{Escape(service)},{Escape(operation)},{Escape(url)},{Escape(ex.ToString())}");
            }
        }
        catch
        {
            // recording failure must not affect functionality
        }
    }

    private static string Escape(string s) =>
        (s ?? string.Empty).Replace(',', '，').Replace('\r', ' ').Replace('\n', ' ');
}
