using Suizhai.Capture;

namespace Suizhai;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        // UIA 辅助进程：只负责读取选区，不初始化 WPF，且按 Microsoft UIA 要求在 MTA 线程运行
        var hostArg = Array.IndexOf(args, "--uia-host");
        if (hostArg >= 0)
        {
            int.TryParse(args.ElementAtOrDefault(hostArg + 1), out var ownerPid);
            var worker = new Thread(() => UiaHost.Run(ownerPid)) { Name = "Suizhai UIA Host" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
            worker.Join();
            return;
        }

        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
