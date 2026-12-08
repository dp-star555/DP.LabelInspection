using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace DP.LabelInspection.V2.Studio;

/// <summary>全局异常兜底：记录日志并提示，不让单个异常关闭软件。</summary>
public partial class App : Application
{
    public static string DataDirectory { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DP.LabelInspection.V2");

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log(args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log(args.ExceptionObject as Exception);
        base.OnStartup(e);
    }

    private void OnDispatcherException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log(e.Exception);
        MessageBox.Show("发生未处理的错误，已记录日志，程序继续运行：\n" + e.Exception.Message + "\n\n日志目录：" + Path.Combine(DataDirectory, "logs"),
            "标签检测 Studio", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    internal static void Log(Exception? ex)
    {
        if (ex == null)
        {
            return;
        }

        try
        {
            string dir = Path.Combine(DataDirectory, "logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, $"studio-{DateTime.Now:yyyyMMdd}.log"), $"[{DateTime.Now:HH:mm:ss.fff}] {ex}\n\n");
        }
        catch
        {
            // 日志失败不能再引发异常。
        }
    }
}
