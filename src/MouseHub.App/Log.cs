using System;
using System.IO;

namespace MouseHub;

/// <summary>Registro de diagnóstico opcional (--debug): %APPDATA%\MouseHub\mousehub.log</summary>
static class Log
{
    public static bool On;
    static readonly object gate = new object();

    /// <summary>Eventos de conexão: sempre gravados (arquivo pequeno, recomeça ao passar de 300 KB).</summary>
    public static void C(string msg) { Write(msg); }

    public static void W(string msg)
    {
        if (!On) return;
        Write(msg);
    }

    static void Write(string msg)
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseHub");
            Directory.CreateDirectory(dir);
            var f = Path.Combine(dir, "mousehub.log");
            lock (gate)
            {
                try { if (File.Exists(f) && new FileInfo(f).Length > 300000) File.Delete(f); } catch { }
                File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss.fff") + " [" + Environment.GetCommandLineArgs().Length + "|" + System.Diagnostics.Process.GetCurrentProcess().Id + "] " + msg + "\r\n");
            }
        }
        catch { }
    }
}
