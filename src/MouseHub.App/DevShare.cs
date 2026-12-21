using System;
using System.Linq;
using System.Threading;

namespace MouseHub;

/// <summary>Só para testes: MOUSEHUB_SHARE=1 liga o compartilhamento; MOUSEHUB_SHARE_SCRIPT="wait|ms;text|alvo|texto;file|alvo|caminho;pull|alvo;clip".</summary>
static class DevShare
{
    public static bool AutoAccept { get { return Environment.GetEnvironmentVariable("MOUSEHUB_AUTOACCEPT") == "1"; } }

    static MirrorService mir; static ShareService shr; static AudioService aud;
    public static void AttachMirror(MirrorService m)
    {
        if (Environment.GetEnvironmentVariable("MOUSEHUB_MIRROR") == "1") m.Allow = true;
        if (Environment.GetEnvironmentVariable("MOUSEHUB_MIRROR_CTL") == "1") m.AllowControl = true;
        mir = m;
        m.Listed += (id, l) => Log.W("DEV janelas de " + id + ": " + l.Count + " | " + string.Join(" # ", l.Take(8).Select(x => x.Proc + ":" + x.Title)));
        m.Status += (s, st, t) => Log.W("DEV mirror status [" + t + "]");
    }

    public static void Attach(ShareService svc, AudioService audio = null)
    {
        if (Environment.GetEnvironmentVariable("MOUSEHUB_SHARE") == "1") svc.Enabled = true;
        shr = svc; aud = audio;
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
                        case "wlist": mir.RequestList(id(f[1])); break;
                        case "wopen":
                        {
                            var peer = id(f[1]); var found = new System.Collections.Generic.List<WinInfo>(); var ev = new ManualResetEventSlim();
                            Action<int, System.Collections.Generic.List<WinInfo>> h = (pid, l) => { if (pid == peer) { found = l; ev.Set(); } };
                            mir.Listed += h; mir.RequestList(peer); ev.Wait(8000); mir.Listed -= h;
                            var w = found.FirstOrDefault(x => x.Title.IndexOf(f[2], StringComparison.OrdinalIgnoreCase) >= 0 && !x.Minimized);
                            if (w == null) { Log.W("DEV wopen: janela '" + f[2] + "' não encontrada"); break; }
                            Log.W("DEV wopen stream=" + mir.Start(peer, w) + " " + w.Title); break;
                        }
                        case "wview":
                        {
                            var peer = id(f[1]); var found = new System.Collections.Generic.List<WinInfo>(); var ev = new ManualResetEventSlim();
                            Action<int, System.Collections.Generic.List<WinInfo>> h = (pid, l) => { if (pid == peer) { found = l; ev.Set(); } };
                            mir.Listed += h; mir.RequestList(peer); ev.Wait(8000); mir.Listed -= h;
                            var w = found.FirstOrDefault(x => x.Title.IndexOf(f[2], StringComparison.OrdinalIgnoreCase) >= 0 && !x.Minimized);
                            if (w == null) { Log.W("DEV wview: janela não encontrada"); break; }
                            var form = System.Windows.Forms.Application.OpenForms[0];
                            form.Invoke(new Action(() =>
                            {
                                int stream = mir.Start(peer, w);
                                var mw = new MirrorWindow(mir, peer, "trabalho", stream, w.Title, false); mw.Show();
                                var t = new System.Windows.Forms.Timer { Interval = 4000 };
                                t.Tick += (s2, e2) => { t.Stop(); using (var bmp = new System.Drawing.Bitmap(mw.Width, mw.Height)) { mw.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, mw.Width, mw.Height)); bmp.Save(f[3], System.Drawing.Imaging.ImageFormat.Png); } Log.W("DEV wview salvo " + mw.Width + "x" + mw.Height); mw.Close(); };
                                t.Start();
                            }));
                            break;
                        }
                        case "sform":
                        {
                            var main = (MainForm)System.Windows.Forms.Application.OpenForms[0];
                            main.Invoke(new Action(() =>
                            {
                                main.ShowShare(shr, aud, mir, "No principal: Ctrl+Alt+V envia o texto copiado.");
                                var sf = System.Windows.Forms.Application.OpenForms.OfType<ShareForm>().First();
                                for (int tab = 0; tab < 3; tab++)
                                {
                                    sf.SelectTab(tab); System.Windows.Forms.Application.DoEvents();
                                    using (var bmp = new System.Drawing.Bitmap(sf.Width, sf.Height)) { sf.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, sf.Width, sf.Height)); bmp.Save(f[1].Replace(".png", tab + ".png"), System.Drawing.Imaging.ImageFormat.Png); }
                                }
                                Log.W("DEV sform salvo");
                                sf.Close();
                            }));
                            break;
                        }
                        case "winput":   // winput|alvo|fluxo|tipo|a|b|c
                            mir.SendInput(id(f[1]), int.Parse(f[2]), byte.Parse(f[3]), int.Parse(f[4]), int.Parse(f[5]), int.Parse(f[6])); break;
                        case "diag":   // diag|codigo|arquivo.png
                        {
                            var main2 = System.Windows.Forms.Application.OpenForms[0];
                            DiagForm df = null;
                            main2.Invoke(new Action(() => { df = new DiagForm(f[1], "", ""); df.Show(); }));
                            System.Threading.Thread.Sleep(14000);
                            main2.Invoke(new Action(() => { using (var bmp = new System.Drawing.Bitmap(df.Width, df.Height)) { df.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, df.Width, df.Height)); bmp.Save(f[2], System.Drawing.Imaging.ImageFormat.Png); } df.Close(); }));
                            Log.W("DEV diag salvo"); break;
                        }
                        case "wsave":
                        {
                            byte[] last = null; lock (mir) { }
                            var any = mir.LastFrame.Values.FirstOrDefault();
                            if (any != null) { System.IO.File.WriteAllBytes(f[1], any); Log.W("DEV wsave " + any.Length + " bytes"); } else Log.W("DEV wsave: sem quadro");
                            break;
                        }
                        case "peers": Log.W("DEV peers=" + string.Join(",", svc.GetPeers().Select(p => p.Id + ":" + p.Name))); break;
                    }
                }
                catch (Exception ex) { Log.W("DEV erro em '" + item + "': " + ex.Message); }
            }
        }) { IsBackground = true, Name = "dev-share" }.Start();
    }
}
