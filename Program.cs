using System.Diagnostics;

namespace EspRemoteFlash;

static class Program
{
    // Cach chay:
    //   EspRemoteFlash.exe                       tu chon cong COM, web o cong 8765 (ca mang LAN)
    //   EspRemoteFlash.exe --port COM6 --baud 115200 --http 8765 --local
    //   EspRemoteFlash.exe --selftest [--port COM6]   test that voi ESP dang chay HelloEsp, in PASS/FAIL
    [STAThread]
    static int Main(string[] args)
    {
        var opt = Options.Parse(args);
        if (opt.SelfTest) return SelfTest.RunAsync(opt).GetAwaiter().GetResult();

        using var mutex = new Mutex(true, "EspRemoteFlash.SingleInstance", out bool first);
        if (!first)
        {
            // Da co 1 ban chay roi: mo trang dieu khien cua ban do thoi.
            Process.Start(new ProcessStartInfo($"http://localhost:{opt.HttpPort}/") { UseShellExecute = true });
            return 0;
        }

        var rt = Runtime.StartAsync(opt).GetAwaiter().GetResult();
        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp(rt));
        rt.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return 0;
    }
}
