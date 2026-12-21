using System;
using System.Linq;
using System.Threading;

namespace MouseHub;

/// <summary>Só para testes: MOUSEHUB_SHARE=1 liga o compartilhamento; MOUSEHUB_SHARE_SCRIPT="wait|ms;text|alvo|texto;file|alvo|caminho;pull|alvo;clip".</summary>
static class DevShare
{
    public static bool AutoAccept { get { return Environment.GetEnvironmentVariable("MOUSEHUB_AUTOACCEPT") == "1"; } }

    public static void Attach(ShareService svc, AudioService audio = null)
    {
        if (Environment.GetEnvironmentVariable("MOUSEHUB_SHARE") == "1") svc.Enabled = true;
        var script = Environment.GetEnvironmentVariable("MOUSEHUB_SHARE_SCRIPT");
        if (string.IsNullOrEmpty(script)) return;
        new Thread(() =>
        {
            foreach (var item in script.Split(';'))
            {
                var f = item.Split('|');
                try
                {
                    Func<string, int> id = n => svc.GetPeers().First(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)).Id;
                    switch (f[0])
                    {
                        case "wait": Thread.Sleep(int.Parse(f[1])); break;
                        case "waitpeers": for (int i = 0; i < 600 && svc.GetPeers().Count < int.Parse(f[1]); i++) Thread.Sleep(100); break;
                        case "text": Log.W("DEV text -> " + f[1] + ": " + svc.SendText(id(f[1]), f[2])); break;
                        case "pull": Log.W("DEV pull <- " + f[1] + ": " + svc.RequestText(id(f[1]))); break;
                        case "file": svc.SendFiles(id(f[1]), new[] { f[2] }); break;
                        case "clip": Log.W("DEV CLIP=[" + svc.GetClipboard() + "]"); break;
                        case "setclip": svc.SetClipboard(f[1]); break;
                        case "asend": { string er; Log.W("DEV asend: " + audio.StartSend(out er) + " " + er); break; }
                        case "asink": { string er; Log.W("DEV asink: " + audio.StartSink("", float.Parse(f[1]) / 100f, out er) + " " + er); break; }
                        case "astop": audio.StopSend(); break;
                        case "astopsink": audio.StopSink(); break;
                        case "peers": Log.W("DEV peers=" + string.Join(",", svc.GetPeers().Select(p => p.Id + ":" + p.Name))); break;
                    }
                }
                catch (Exception ex) { Log.W("DEV erro em '" + item + "': " + ex.Message); }
            }
        }) { IsBackground = true, Name = "dev-share" }.Start();
    }
}
