using Avalonia;

namespace Writure.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--package-smoke-test")
            return args.Length == 2 ? PackageSmokeTest.Run(args[1]) : 2;
        return AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace()
            .StartWithClassicDesktopLifetime(args);
    }
}
