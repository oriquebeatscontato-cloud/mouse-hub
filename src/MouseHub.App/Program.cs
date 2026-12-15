using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace MouseHub;

static class Program
{
    public static bool NoHooks, DryRun;

    static void LogError(Exception ex)
    {
        try
        {
            var dir = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseHub");
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(System.IO.Path.Combine(dir, "error.log"), DateTime.Now.ToString("s") + " " + ex + "\r\n\r\n");
        }
        catch { }
    }

    [STAThread]
    static void Main(string[] args)
    {
        NoHooks = args.Contains("--no-hooks");
        DryRun = args.Contains("--dry-run");
        Log.On = args.Contains("--debug");
        bool created = false;
        Mutex mutex = null;
        for (int i = 0; i < 50; i++) // após atualizar, a instância antiga ainda está fechando
        {
            mutex = new Mutex(true, "MouseHub.SingleInstance", out created);
            if (created || !args.Contains("--after-update")) break;
            mutex.Dispose(); Thread.Sleep(300);
        }
        using (mutex)
        {
            if (!created && !args.Contains("--multi"))
            {
                MessageBox.Show("O Mouse Hub já está em execução (veja o ícone na bandeja do sistema).", "Mouse Hub");
                return;
            }
            Application.ThreadException += (o, e) => LogError(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (o, e) => LogError(e.ExceptionObject as Exception);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
        }
    }
}
