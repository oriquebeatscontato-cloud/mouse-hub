using System;
using System.IO;

namespace MouseHub;

/// <summary>Registro de diagnóstico opcional (--debug): %APPDATA%\MouseHub\mousehub.log</summary>
static class Log
{
    public static bool On;
    static readonly object gate = new object();

    public static void W(string msg)
    {
        if (!On) return;
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseHub");
            Directory.CreateDirectory(dir);
            lock (gate) File.AppendAllText(Path.Combine(dir, "mousehub.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " [" + Environment.GetCommandLineArgs().Length + "|" + System.Diagnostics.Process.GetCurrentProcess().Id + "] " + msg + "\r\n");
        }
        catch { }
    }
}
