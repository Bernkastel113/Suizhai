using System.Globalization;
using System.Text;

namespace Suizhai.Core.Diagnostics;

/// <summary>
/// 本地诊断日志。只记录时间、进程名、提取方式、结果和耗时，不记录正文、剪贴板内容或窗口标题。
/// 超过上限时滚动为 .1.log，只保留一份旧日志。
/// </summary>
public sealed class DiagnosticLog(string directory, long maxBytes = 512 * 1024)
{
    readonly object _lock = new();

    public string FilePath => Path.Combine(directory, "diagnostics.log");
    string OldFilePath => Path.Combine(directory, "diagnostics.1.log");

    public void Capture(string process, string method, string result, long elapsedMs) =>
        Write("capture", $"process={Clean(process)} method={Clean(method)} result={Clean(result)} ms={elapsedMs}");

    public void Event(string category, string message) => Write(category, Clean(message));

    void Write(string category, string message)
    {
        var line = $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} [{category}] {message}{Environment.NewLine}";
        lock (_lock)
        {
            try
            {
                Directory.CreateDirectory(directory);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > maxBytes)
                {
                    File.Move(FilePath, OldFilePath, overwrite: true);
                }
                File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public string ReadAll()
    {
        lock (_lock)
        {
            var sb = new StringBuilder();
            foreach (var path in new[] { OldFilePath, FilePath })
                if (File.Exists(path)) sb.Append(File.ReadAllText(path, Encoding.UTF8));
            return sb.ToString();
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            foreach (var path in new[] { OldFilePath, FilePath })
                if (File.Exists(path)) File.Delete(path);
        }
    }

    /// <summary>去掉换行，防止一条记录写成多行。</summary>
    static string Clean(string s) => s.Replace('\r', ' ').Replace('\n', ' ');
}
