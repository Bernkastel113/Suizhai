#if DEBUG || PERF
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace Suizhai;

/// <summary>
/// 性能回归（--debug-perf 结果文件）：在已经放好测试数据的数据文件夹里（tools\perf 生成），
/// 量启动、打开摘录库、搜索、概览、打开摘录、数据变动后刷新的耗时和内存，写进结果文件后退出。
/// 调试版之外，也可以用 -p:PerfBuild=true 编一个带这段代码的正式版来量（正式版的数字才和用户感受一致）。
/// </summary>
public partial class App
{
    async void RunPerf(string resultFile)
    {
        var lines = new List<string>();
        var process = Process.GetCurrentProcess();
        void Memory(string label)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            process.Refresh();
            lines.Add($"{label}: 工作集 {process.WorkingSet64 / 1024 / 1024} MB，私有 {process.PrivateMemorySize64 / 1024 / 1024} MB，托管堆 {GC.GetTotalMemory(false) / 1024 / 1024} MB");
        }
        /// <summary>等界面把排队的布局、渲染都做完。</summary>
        async Task Idle() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);

        await Task.Delay(1500);
        lines.Add($"启动到托盘（进程开始 → 程序准备好）：{(DateTime.Now - process.StartTime).TotalMilliseconds - 1500:F0} ms");
        Memory("托盘里（还没打开摘录库）");

        var sw = Stopwatch.StartNew();
        ShowLibrary();
        await Idle();
        lines.Add($"第一次打开摘录库（到画完）：{sw.ElapsedMilliseconds} ms");
        Memory("打开摘录库之后");

        var steps = _libraryWindow!.PerfSteps();
        foreach (var (name, prepare, action) in steps)
        {
            // 每一步跑 3 次，取中位数；prepare 不计时（例如先回到"全部"）
            var times = new List<long>();
            for (var i = 0; i < 3; i++)
            {
                if (prepare is not null)
                {
                    prepare();
                    await Idle();
                }
                var t = Stopwatch.StartNew();
                action();
                await Idle();
                times.Add(t.ElapsedMilliseconds);
            }
            times.Sort();
            lines.Add($"{name}：{times[1]} ms（{string.Join(" / ", times)}）");
        }
        Memory("全部操作之后");
        lines.AddRange(_libraryWindow.PerfNotes);
        _libraryWindow.PerfCleanup?.Invoke();

        File.WriteAllLines(resultFile, lines);
        IsExiting = true;
        Shutdown();
    }
}
#endif
