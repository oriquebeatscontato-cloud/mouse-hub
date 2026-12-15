using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace MouseHub;

sealed class Peer { public int Id; public string Name; }

/// <summary>
/// Texto da área de transferência e arquivos entre as máquinas da sessão. Tudo opcional: só funciona com
/// <see cref="Enabled"/> ligado nas duas pontas, só envia quando o usuário pede e o receptor confirma cada arquivo.
/// O host (id 0) roteia: cliente → cliente passa por ele.
/// </summary>
sealed class ShareService
{
    public const long MaxFile = 200L * 1024 * 1024;
    public const int MaxText = 60000;      // bytes UTF-8 (cabe em um quadro)
    public const int SystemSrc = 255;      // "origem" de avisos gerados pelo próprio roteador
    const int Chunk = 32 * 1024;

    public volatile bool Enabled;
    public Func<List<Peer>> GetPeers = () => new List<Peer>();
    public Func<int, byte, byte[], bool> Transmit = (d, t, b) => false;   // (destino, tipo, corpo)
    public Func<int, bool> Throttle = d => true;                           // espera a fila do destino esvaziar; false = caiu
    public Func<string> GetClipboard = () => "";
    public Action<string> SetClipboard = s => { };
    public Func<string, string, long, bool> AskAccept = (from, name, size) => false;
    public event Action<string> Info;
    public event Action<string> Progress;
    public event Action<string> Attention;

    public readonly List<string> History = new List<string>();
    public string SaveDir
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "MouseHub"); }
    }

    sealed class Incoming { public int Src, Id; public string Name, Final, Part; public long Size, Got; public FileStream Fs; public int Tick; }
    sealed class Outgoing { public int Id, Dst; public volatile bool Accepted, Cancelled; public string Reason = ""; public readonly ManualResetEventSlim Done = new ManualResetEventSlim(false); }

    readonly object gate = new object();
    readonly Dictionary<long, Incoming> incoming = new Dictionary<long, Incoming>();
    readonly Dictionary<int, Outgoing> outgoing = new Dictionary<int, Outgoing>();
    readonly BlockingCollection<KeyValuePair<int, string>> sendQ = new BlockingCollection<KeyValuePair<int, string>>();
    int nextId;
    int progTick;
    volatile bool disposed;

    public ShareService()
    {
        new Thread(SendWorker) { IsBackground = true, Name = "share-send" }.Start();
    }

    public void Dispose() { disposed = true; try { sendQ.CompleteAdding(); } catch { } ResetAll(); }

    // ------------------------------------------------------------------ util

    public void Say(string s)
    {
        lock (History) { History.Add(DateTime.Now.ToString("HH:mm") + "  " + s); if (History.Count > 200) History.RemoveAt(0); }
        Log.W("share: " + s);
        var h = Info; if (h != null) h(s);
    }

    void Prog(string s, bool force = false)
    {
        int now = Environment.TickCount;
        if (!force && unchecked(now - progTick) < 150) return;
        progTick = now;
        var h = Progress; if (h != null) h(s);
    }

    public string NameOf(int id)
    {
        var p = GetPeers().FirstOrDefault(x => x.Id == id);
        return p != null ? p.Name : "máquina " + id;
    }

    public static string Fmt(long b)
    {
        if (b < 1024) return b + " B";
        if (b < 1024 * 1024) return (b / 1024.0).ToString("0.#") + " KB";
        return (b / 1048576.0).ToString("0.#") + " MB";
    }

    static byte[] U(string s) { return Encoding.UTF8.GetBytes(s); }
    static byte[] IdBytes(int id) { return BitConverter.GetBytes(id); }

    static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

    public static string SafeName(string n)
    {
        n = Path.GetFileName((n ?? "").Replace('/', '\\'));
        var bad = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (var ch in n) sb.Append(ch < 32 || Array.IndexOf(bad, ch) >= 0 ? '_' : ch);
        n = sb.ToString().Trim().TrimEnd('.', ' ');
        if (n.Length == 0) n = "arquivo";
        if (Array.IndexOf(Reserved, Path.GetFileNameWithoutExtension(n).ToUpperInvariant()) >= 0) n = "_" + n;
        if (n.Length > 150)
        {
            var ext = Path.GetExtension(n); if (ext.Length > 20) ext = ext.Substring(0, 20);
            n = Path.GetFileNameWithoutExtension(n).Substring(0, 150 - ext.Length) + ext;
        }
        return n;
    }

    static string Unique(string dir, string name)
    {
        var stem = Path.GetFileNameWithoutExtension(name); var ext = Path.GetExtension(name);
        var p = Path.Combine(dir, name); int i = 2;
        while (File.Exists(p) || File.Exists(p + ".part")) p = Path.Combine(dir, stem + " (" + i++ + ")" + ext);
        return p;
    }

    // ------------------------------------------------------------------ texto

    public bool SendText(int dst, string text)
    {
        if (!Enabled) { Say("Compartilhamento desligado. Ligue em “Compartilhar”."); return false; }
        if (string.IsNullOrEmpty(text)) { Say("A área de transferência está sem texto."); return false; }
        var b = U(text);
        if (b.Length > MaxText) { Say("Texto grande demais (limite de cerca de 60 mil caracteres)."); return false; }
        if (!Transmit(dst, FrameType.Clip, b)) { Say(NameOf(dst) + " não está conectada."); return false; }
        Say("Texto enviado para " + NameOf(dst) + " (" + text.Length + " caracteres). Lá, é só colar com Ctrl+V.");
        return true;
    }

    public bool RequestText(int dst)
    {
        if (!Enabled) { Say("Compartilhamento desligado. Ligue em “Compartilhar”."); return false; }
        if (!Transmit(dst, FrameType.ClipPull, new byte[0])) { Say(NameOf(dst) + " não está conectada."); return false; }
        Say("Pedindo o texto copiado em " + NameOf(dst) + "…");
        return true;
    }

    void Note(int dst, string text) { Transmit(dst, FrameType.Note, U(text)); }

    void OnClip(int src, byte[] rest)
    {
        if (!Enabled) { Note(src, "o compartilhamento está desligado nesta máquina."); return; }
        var text = Encoding.UTF8.GetString(rest);
        SetClipboard(text);
        Say("Texto recebido de " + NameOf(src) + " (" + text.Length + " caracteres). Já está copiado: cole com Ctrl+V.");
        var a = Attention; if (a != null) a("Texto recebido de " + NameOf(src) + ". Cole com Ctrl+V.");
    }

    void OnPull(int src)
    {
        if (!Enabled) { Note(src, "o compartilhamento está desligado nesta máquina."); return; }
        var text = GetClipboard();
        if (string.IsNullOrEmpty(text)) { Note(src, "não há texto copiado aqui."); return; }
        if (U(text).Length > MaxText) { Note(src, "o texto copiado é grande demais (limite de cerca de 60 mil caracteres)."); return; }
        Transmit(src, FrameType.Clip, U(text));
        Say("Texto copiado enviado para " + NameOf(src) + " a pedido dele.");
    }

    // ------------------------------------------------------------------ arquivos: envio

    public void SendFiles(int dst, IEnumerable<string> paths)
    {
        if (!Enabled) { Say("Compartilhamento desligado. Ligue em “Compartilhar”."); return; }
        foreach (var p in paths)
        {
            if (Directory.Exists(p)) { Say("“" + Path.GetFileName(p) + "” é uma pasta. Compacte em .zip para enviar."); continue; }
            if (!File.Exists(p)) { Say("Arquivo não encontrado: " + p); continue; }
            long len;
            try { len = new FileInfo(p).Length; } catch (Exception ex) { Say("Não foi possível ler " + Path.GetFileName(p) + ": " + ex.Message); continue; }
            if (len > MaxFile) { Say("“" + Path.GetFileName(p) + "” tem " + Fmt(len) + " e passa do limite de " + Fmt(MaxFile) + "."); continue; }
            try { sendQ.Add(new KeyValuePair<int, string>(dst, p)); } catch { }
        }
    }

    void SendWorker()
    {
        try
        {
            foreach (var job in sendQ.GetConsumingEnumerable())
            {
                if (disposed) break;
                try { SendOne(job.Key, job.Value); }
                catch (Exception ex) { Say("Falha ao enviar " + Path.GetFileName(job.Value) + ": " + ex.Message); }
                finally { Prog("", true); }
            }
        }
        catch { }
    }

    void SendOne(int dst, string path)
    {
        var fi = new FileInfo(path);
        long len = fi.Length; string to = NameOf(dst);
        int id = Interlocked.Increment(ref nextId);
        var o = new Outgoing { Id = id, Dst = dst };
        lock (gate) outgoing[id] = o;
        try
        {
            Prog("Aguardando " + to + " aceitar " + fi.Name + "…", true);
            if (!Transmit(dst, FrameType.FileOffer, U(id + "|" + len + "|" + fi.Name))) { Say(to + " não está conectada."); return; }
            if (!o.Done.Wait(120000)) { Transmit(dst, FrameType.FileCancel, IdBytes(id)); Say("Sem resposta de " + to + " para " + fi.Name + "."); return; }
            if (!o.Accepted) { Say(to + " não aceitou “" + fi.Name + "”" + (o.Reason.Length > 0 ? " (" + o.Reason + ")" : "") + "."); return; }

            long sent = 0;
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                var buf = new byte[Chunk];
                while (sent < len)
                {
                    if (o.Cancelled) { Say("Envio de " + fi.Name + " cancelado."); return; }
                    int n = fs.Read(buf, 0, Chunk);
                    if (n <= 0) break;
                    if (!Throttle(dst)) { Say("A conexão com " + to + " caiu. Envio de " + fi.Name + " interrompido."); return; }
                    var body = new byte[4 + n];
                    Buffer.BlockCopy(IdBytes(id), 0, body, 0, 4);
                    Buffer.BlockCopy(buf, 0, body, 4, n);
                    if (!Transmit(dst, FrameType.FileData, body)) { Say("A conexão com " + to + " caiu. Envio de " + fi.Name + " interrompido."); return; }
                    sent += n;
                    Prog("Enviando " + fi.Name + " para " + to + " — " + (int)(sent * 100 / Math.Max(1, len)) + "%");
                }
            }
            if (sent != len) { Transmit(dst, FrameType.FileCancel, IdBytes(id)); Say("“" + fi.Name + "” mudou durante o envio; tente de novo."); return; }
            Transmit(dst, FrameType.FileEnd, IdBytes(id));
            Say("Enviado: " + fi.Name + " (" + Fmt(len) + ") para " + to + ".");
        }
        finally { lock (gate) outgoing.Remove(id); }
    }

    // ------------------------------------------------------------------ arquivos: recebimento

    static long Key(int src, int id) { return ((long)src << 32) | (uint)id; }

    void Reply(int dst, int id, bool ok, string reason)
    {
        Transmit(dst, FrameType.FileReply, U(id + "|" + (ok ? 1 : 0) + "|" + reason));
    }

    void OnOffer(int src, byte[] rest)
    {
        var s = Encoding.UTF8.GetString(rest).Split(new[] { '|' }, 3);
        int id; long size;
        if (s.Length < 3 || !int.TryParse(s[0], out id) || !long.TryParse(s[1], out size)) return;
        var name = SafeName(s[2]);
        if (!Enabled) { Reply(src, id, false, "o recebimento está desligado"); return; }
        if (size < 0 || size > MaxFile) { Reply(src, id, false, "passa do limite de " + Fmt(MaxFile)); return; }

        new Thread(() =>
        {
            var from = NameOf(src);
            bool ok; try { ok = AskAccept(from, name, size); } catch { ok = false; }
            if (!ok) { Reply(src, id, false, "recusado"); Say("Você recusou “" + name + "” de " + from + "."); return; }
            Incoming inc;
            try
            {
                lock (gate)
                {
                    Directory.CreateDirectory(SaveDir);
                    var final = Unique(SaveDir, name);
                    inc = new Incoming { Src = src, Id = id, Name = Path.GetFileName(final), Size = size, Final = final, Part = final + ".part" };
                    inc.Fs = new FileStream(inc.Part, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    incoming[Key(src, id)] = inc;
                }
            }
            catch (Exception ex) { Reply(src, id, false, "não foi possível gravar: " + ex.Message); Say("Não foi possível gravar “" + name + "”: " + ex.Message); return; }
            Reply(src, id, true, "");
            Say("Recebendo “" + inc.Name + "” (" + Fmt(size) + ") de " + from + "…");
            if (size == 0) OnEnd(src, IdBytes(id));
        }) { IsBackground = true, Name = "share-ask" }.Start();
    }

    void OnReply(int src, byte[] rest)
    {
        var s = Encoding.UTF8.GetString(rest).Split(new[] { '|' }, 3);
        int id; if (s.Length < 2 || !int.TryParse(s[0], out id)) return;
        Outgoing o; lock (gate) outgoing.TryGetValue(id, out o);
        if (o == null || o.Dst != src) return;
        o.Accepted = s[1] == "1"; o.Reason = s.Length > 2 ? s[2] : "";
        o.Done.Set();
    }

    void OnData(int src, byte[] rest)
    {
        if (rest.Length < 4) return;
        int id = BitConverter.ToInt32(rest, 0);
        Incoming inc; lock (gate) incoming.TryGetValue(Key(src, id), out inc);
        if (inc == null) return;
        int n = rest.Length - 4;
        if (inc.Got + n > inc.Size) { Abort(inc, "recebeu mais dados do que o anunciado", true); return; }
        try { inc.Fs.Write(rest, 4, n); }
        catch (Exception ex) { Abort(inc, "erro ao gravar: " + ex.Message, true); return; }
        inc.Got += n;
        Prog("Recebendo " + inc.Name + " de " + NameOf(src) + " — " + (int)(inc.Got * 100 / Math.Max(1, inc.Size)) + "%");
    }

    void OnEnd(int src, byte[] rest)
    {
        if (rest.Length < 4) return;
        int id = BitConverter.ToInt32(rest, 0);
        Incoming inc;
        lock (gate) { if (!incoming.TryGetValue(Key(src, id), out inc)) return; incoming.Remove(Key(src, id)); }
        try
        {
            inc.Fs.Flush(); inc.Fs.Dispose();
            if (inc.Got != inc.Size) { TryDelete(inc.Part); Say("“" + inc.Name + "” chegou incompleto e foi descartado."); return; }
            var final = inc.Final;
            if (File.Exists(final)) final = Unique(SaveDir, Path.GetFileName(final));
            File.Move(inc.Part, final);
            Say("Arquivo recebido de " + NameOf(src) + ": " + final);
            var a = Attention; if (a != null) a("Arquivo recebido: " + Path.GetFileName(final) + "\nSalvo em Downloads\\MouseHub.");
        }
        catch (Exception ex) { TryDelete(inc.Part); Say("Falha ao concluir “" + inc.Name + "”: " + ex.Message); }
        finally { Prog("", true); }
    }

    void OnCancel(int src, byte[] rest)
    {
        if (rest.Length < 4) return;
        int id = BitConverter.ToInt32(rest, 0);
        Outgoing o; lock (gate) outgoing.TryGetValue(id, out o);
        if (o != null && o.Dst == src) { o.Cancelled = true; o.Reason = "cancelado por " + NameOf(src); o.Done.Set(); }
        Incoming inc; lock (gate) incoming.TryGetValue(Key(src, id), out inc);
        if (inc != null) Abort(inc, NameOf(src) + " cancelou o envio", false);
    }

    void OnNote(int src, byte[] rest)
    {
        var t = Encoding.UTF8.GetString(rest);
        Say(src == SystemSrc ? t : NameOf(src) + ": " + t);
    }

    void Abort(Incoming inc, string reason, bool tellPeer)
    {
        lock (gate) incoming.Remove(Key(inc.Src, inc.Id));
        try { inc.Fs.Dispose(); } catch { }
        TryDelete(inc.Part);
        if (tellPeer) Transmit(inc.Src, FrameType.FileCancel, IdBytes(inc.Id));
        Say("Recebimento de “" + inc.Name + "” interrompido: " + reason + ".");
        Prog("", true);
    }

    static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch { } }

    // ------------------------------------------------------------------ controle

    public void Handle(byte type, int src, byte[] rest)
    {
        try
        {
            switch (type)
            {
                case FrameType.Clip: OnClip(src, rest); break;
                case FrameType.ClipPull: OnPull(src); break;
                case FrameType.FileOffer: OnOffer(src, rest); break;
                case FrameType.FileReply: OnReply(src, rest); break;
                case FrameType.FileData: OnData(src, rest); break;
                case FrameType.FileEnd: OnEnd(src, rest); break;
                case FrameType.FileCancel: OnCancel(src, rest); break;
                case FrameType.Note: OnNote(src, rest); break;
            }
        }
        catch (Exception ex) { Log.W("share erro: " + ex.GetType().Name + " " + ex.Message); }
    }

    /// <summary>O usuário apertou "Cancelar": derruba tudo o que está em andamento.</summary>
    public void CancelAll()
    {
        Outgoing[] outs; Incoming[] ins;
        lock (gate) { outs = outgoing.Values.ToArray(); ins = incoming.Values.ToArray(); }
        foreach (var o in outs) { o.Cancelled = true; o.Reason = "cancelado"; Transmit(o.Dst, FrameType.FileCancel, IdBytes(o.Id)); o.Done.Set(); }
        foreach (var i in ins) Abort(i, "cancelado por você", true);
        // fila ainda não iniciada
        KeyValuePair<int, string> junk; while (sendQ.TryTake(out junk)) { }
    }

    /// <summary>Uma máquina saiu da sessão.</summary>
    public void PeerGone(int id)
    {
        Outgoing[] outs; Incoming[] ins;
        lock (gate) { outs = outgoing.Values.Where(o => o.Dst == id).ToArray(); ins = incoming.Values.Where(i => i.Src == id).ToArray(); }
        foreach (var o in outs) { o.Cancelled = true; o.Reason = "a máquina saiu"; o.Done.Set(); }
        foreach (var i in ins) Abort(i, "a máquina saiu da sessão", false);
    }

    /// <summary>A conexão com o host acabou (lado cliente): nada mais vai chegar nem sair.</summary>
    public void ResetAll()
    {
        Outgoing[] outs; Incoming[] ins;
        lock (gate) { outs = outgoing.Values.ToArray(); ins = incoming.Values.ToArray(); }
        foreach (var o in outs) { o.Cancelled = true; o.Reason = "conexão perdida"; o.Done.Set(); }
        foreach (var i in ins) Abort(i, "conexão perdida", false);
    }
}
