using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MouseHub;

/// <summary>
/// Áudio entre máquinas (opcional). Cada máquina que "envia" captura o que toca nas próprias caixas (WASAPI loopback),
/// converte para PCM 16 bits / estéreo / 48 kHz e manda em blocos de 20 ms para a "saída principal", escolhida em uma
/// das máquinas. Lá os sons de todas as origens são misturados e tocados no dispositivo escolhido.
/// </summary>
sealed class AudioService : IDisposable
{
    public const int Rate = 48000;
    const int PacketFrames = Rate / 50;              // 20 ms
    const int PacketBytes = PacketFrames * 4;

    public Func<byte[], bool> ToSink = b => false;   // envia um bloco de áudio em direção à saída principal
    public Func<string, bool> Ctl = s => false;      // controle ao host: "sink|on" / "sink|off"
    public Func<int> MyId = () => 0;
    public Func<int, string> NameOf = id => "máquina " + id;
    public event Action Changed;
    public event Action<string> Info;

    public volatile int SinkId = -1;
    public volatile string SinkName = "";
    public bool Sending { get { return capture != null || toneThread != null; } }
    public bool SinkRunning { get { return player != null; } }

    // ---- envio
    WasapiLoopbackCapture capture;
    Thread toneThread; volatile bool toneStop;
    readonly List<float> inL = new List<float>(), inR = new List<float>();
    double pos;
    readonly byte[] packet = new byte[PacketBytes];
    int packetFill;
    long sentPackets; int peak; int statTick;

    // ---- recepção
    WasapiOut player;
    MixProvider mix;
    public volatile float Gain = 1f;

    sealed class Src { public BufferedWaveProvider Buf; public long Packets; public int LastTick; }
    sealed class MixProvider : IWaveProvider
    {
        public WaveFormat WaveFormat { get { return fmt; } }
        readonly WaveFormat fmt = new WaveFormat(Rate, 16, 2);
        public readonly ConcurrentDictionary<int, Src> Sources = new ConcurrentDictionary<int, Src>();
        public volatile float Gain = 1f;
        [ThreadStatic] static byte[] tmp;

        public int Read(byte[] buffer, int offset, int count)
        {
            Array.Clear(buffer, offset, count);
            if (tmp == null || tmp.Length < count) tmp = new byte[Math.Max(count, 8192)];
            foreach (var kv in Sources)
            {
                int n = kv.Value.Buf.Read(tmp, 0, count);
                for (int i = 0; i + 1 < n; i += 2)
                {
                    int s = (short)(buffer[offset + i] | (buffer[offset + i + 1] << 8)) + (short)(tmp[i] | (tmp[i + 1] << 8));
                    if (s > 32767) s = 32767; else if (s < -32768) s = -32768;
                    buffer[offset + i] = (byte)s; buffer[offset + i + 1] = (byte)(s >> 8);
                }
            }
            float g = Gain;
            if (g != 1f)
                for (int i = 0; i + 1 < count; i += 2)
                {
                    int s = (int)((short)(buffer[offset + i] | (buffer[offset + i + 1] << 8)) * g);
                    if (s > 32767) s = 32767; else if (s < -32768) s = -32768;
                    buffer[offset + i] = (byte)s; buffer[offset + i + 1] = (byte)(s >> 8);
                }
            return count;
        }
    }

    void Say(string s) { var h = Info; if (h != null) h(s); }
    void Changed_() { var h = Changed; if (h != null) h(); }

    // ------------------------------------------------------------------ dispositivos

    public static List<KeyValuePair<string, string>> OutputDevices()
    {
        var list = new List<KeyValuePair<string, string>>();
        try
        {
            using (var en = new MMDeviceEnumerator())
            {
                string defId = "";
                try { defId = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia).ID; } catch { }
                foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    list.Add(new KeyValuePair<string, string>(d.ID, d.FriendlyName + (d.ID == defId ? "  (padrão)" : "")));
            }
        }
        catch (Exception ex) { Log.W("audio: não listou dispositivos: " + ex.Message); }
        return list;
    }

    // ------------------------------------------------------------------ enviar o áudio desta máquina

    public bool StartSend(out string error)
    {
        error = null;
        if (Sending) return true;
        try
        {
            ResetConv();
            if (Environment.GetEnvironmentVariable("MOUSEHUB_AUDIO_TONE") == "1") { StartTone(); }
            else
            {
                var cap = new WasapiLoopbackCapture();
                cap.DataAvailable += OnCaptured;
                cap.RecordingStopped += (s, e) => { if (e.Exception != null) Log.W("audio: captura parou: " + e.Exception.Message); };
                cap.StartRecording();
                capture = cap;
                Log.W("audio: capturando " + cap.WaveFormat);
            }
            Say("Enviando o áudio desta máquina" + (SinkId >= 0 ? " para " + SinkName + "." : ". Ainda não há uma saída principal escolhida."));
            Changed_();
            return true;
        }
        catch (Exception ex) { error = ex.Message; StopSend(); return false; }
    }

    public void StopSend()
    {
        bool was = Sending;
        toneStop = true;
        var c = capture; capture = null;
        if (c != null) { try { c.DataAvailable -= OnCaptured; c.StopRecording(); c.Dispose(); } catch { } }
        toneThread = null;
        if (was) { Say("Parou de enviar o áudio desta máquina."); Changed_(); }
    }

    void ResetConv() { inL.Clear(); inR.Clear(); pos = 0; packetFill = 0; }

    bool ShouldSend { get { return SinkId >= 0 && SinkId != MyId(); } }

    void OnCaptured(object sender, WaveInEventArgs e)
    {
        var cap = capture; if (cap == null) return;
        var f = cap.WaveFormat;
        int ch = Math.Max(1, f.Channels), bps = f.BitsPerSample / 8;
        if (bps != 4 && bps != 2) return;
        int frames = e.BytesRecorded / (ch * bps);
        for (int i = 0; i < frames; i++)
        {
            int o = i * ch * bps;
            float l, r;
            if (bps == 4) { l = BitConverter.ToSingle(e.Buffer, o); r = ch > 1 ? BitConverter.ToSingle(e.Buffer, o + 4) : l; }
            else { l = BitConverter.ToInt16(e.Buffer, o) / 32768f; r = ch > 1 ? BitConverter.ToInt16(e.Buffer, o + 2) / 32768f : l; }
            inL.Add(l); inR.Add(r);
        }
        double step = (double)f.SampleRate / Rate;
        while (pos + 1 < inL.Count)
        {
            int i = (int)pos; float fr = (float)(pos - i);
            Emit(inL[i] + (inL[i + 1] - inL[i]) * fr, inR[i] + (inR[i + 1] - inR[i]) * fr);
            pos += step;
        }
        int drop = Math.Min((int)pos, inL.Count);
        if (drop > 0) { inL.RemoveRange(0, drop); inR.RemoveRange(0, drop); pos -= drop; }
    }

    static short Cv(float v)
    {
        int s = (int)(v * 32767f);
        return (short)(s > 32767 ? 32767 : s < -32768 ? -32768 : s);
    }

    void Emit(float l, float r)
    {
        short a = Cv(l), b = Cv(r);
        packet[packetFill++] = (byte)a; packet[packetFill++] = (byte)(a >> 8);
        packet[packetFill++] = (byte)b; packet[packetFill++] = (byte)(b >> 8);
        int m = Math.Max(Math.Abs((int)a), Math.Abs((int)b)); if (m > peak) peak = m;
        if (packetFill >= PacketBytes) { FlushPacket(); }
    }

    void FlushPacket()
    {
        packetFill = 0;
        int pk = peak; peak = 0;
        if (Log.On && unchecked(Environment.TickCount - statTick) > 1000) { statTick = Environment.TickCount; Log.W("audio: enviado=" + sentPackets + " pico=" + pk); }
        if (pk < 3) return;                 // silêncio digital: não gasta rede (o receptor completa com silêncio)
        if (!ShouldSend) return;
        var copy = new byte[PacketBytes]; Buffer.BlockCopy(packet, 0, copy, 0, PacketBytes);
        if (ToSink(copy)) sentPackets++;
    }

    // Só para testes: gera um tom em vez de capturar (MOUSEHUB_AUDIO_TONE=1).
    void StartTone()
    {
        toneStop = false;
        toneThread = new Thread(() =>
        {
            double ph = 0; var sw = System.Diagnostics.Stopwatch.StartNew(); long n = 0;
            while (!toneStop)
            {
                for (int i = 0; i < PacketFrames; i++) { float v = (float)(Math.Sin(ph) * 0.15); ph += 2 * Math.PI * 440 / Rate; Emit(v, v); }
                n++; var wait = n * 20 - sw.ElapsedMilliseconds; if (wait > 0) Thread.Sleep((int)wait);
            }
        }) { IsBackground = true, Name = "audio-tone" };
        toneThread.Start();
    }

    // ------------------------------------------------------------------ ser a saída principal

    public bool StartSink(string deviceId, float gain, out string error)
    {
        error = null;
        if (player != null) return true;
        try
        {
            MMDevice dev = null;
            using (var en = new MMDeviceEnumerator())
            {
                if (!string.IsNullOrEmpty(deviceId))
                    foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)) if (d.ID == deviceId) dev = d;
                if (dev == null) dev = en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
            var m = new MixProvider { Gain = gain };
            var p = new WasapiOut(dev, AudioClientShareMode.Shared, true, 80);
            p.Init(m);
            p.Play();
            mix = m; player = p; Gain = gain;
            Say("Esta máquina agora toca o áudio das outras em: " + dev.FriendlyName + ".");
            Ctl("sink|on");
            Changed_();
            return true;
        }
        catch (Exception ex) { error = ex.Message; StopSink(false); return false; }
    }

    public void StopSink(bool tellHost = true)
    {
        var p = player; player = null;
        bool was = p != null;
        if (p != null) { try { p.Stop(); p.Dispose(); } catch { } }
        mix = null;
        if (was && tellHost) { Ctl("sink|off"); Say("Esta máquina deixou de ser a saída principal."); }
        if (was) Changed_();
    }

    public void SetGain(float g) { Gain = g; var m = mix; if (m != null) m.Gain = g; }

    // ------------------------------------------------------------------ entrada de quadros

    public void Handle(byte type, int src, byte[] rest)
    {
        try
        {
            if (type == FrameType.Audio) OnAudio(src, rest);
            else if (type == FrameType.AudioCtl) OnCtl(rest);
        }
        catch (Exception ex) { Log.W("audio erro: " + ex.GetType().Name + " " + ex.Message); }
    }

    void OnAudio(int src, byte[] pcm)
    {
        var m = mix; if (m == null || pcm.Length == 0) return;
        Src s;
        if (!m.Sources.TryGetValue(src, out s))
        {
            s = new Src { Buf = new BufferedWaveProvider(new WaveFormat(Rate, 16, 2)) { BufferDuration = TimeSpan.FromMilliseconds(600), DiscardOnBufferOverflow = true, ReadFully = false } };
            m.Sources[src] = s;
            Say("Recebendo o áudio de " + NameOf(src) + ".");
        }
        if (s.Buf.BufferedDuration.TotalMilliseconds > 250) s.Buf.ClearBuffer();   // atrasou demais: recomeça perto do "ao vivo"
        s.Buf.AddSamples(pcm, 0, pcm.Length);
        s.Packets++; s.LastTick = Environment.TickCount;
        if (Log.On && s.Packets % 50 == 0)
        {
            long sum = 0; int n = pcm.Length / 2;
            for (int i = 0; i + 1 < pcm.Length; i += 2) { int v = (short)(pcm[i] | (pcm[i + 1] << 8)); sum += (long)v * v; }
            Log.W("audio: recebido de " + NameOf(src) + " pacotes=" + s.Packets + " rms=" + (int)Math.Sqrt(sum / Math.Max(1, n)));
        }
    }

    void OnCtl(byte[] rest)
    {
        var p = Encoding.UTF8.GetString(rest).Split('|');
        if (p.Length >= 2 && p[0] == "sink") SetSinkInfo(p[1], p.Length > 2 ? p[2] : "");
    }

    void SetSinkInfo(string idText, string name)
    {
        int id; if (!int.TryParse(idText, out id)) return;
        SetSinkInfo(id, name);
    }

    /// <summary>O host informou quem é a saída principal (-1 = ninguém).</summary>
    public void SetSinkInfo(int id, string name)
    {
        SinkId = id; SinkName = name ?? "";
        if (id != MyId() && player != null) { StopSink(false); Say(id >= 0 ? name + " passou a ser a saída principal." : "A saída principal foi desfeita."); }
        Changed_();
    }

    /// <summary>A conexão com a sessão acabou: nada mais vai chegar.</summary>
    public void SessionLost()
    {
        SinkId = -1; SinkName = "";
        StopSink(false);
        Changed_();
    }

    public string[] ActiveSources()
    {
        var m = mix; if (m == null) return new string[0];
        int now = Environment.TickCount;
        return m.Sources.Where(k => unchecked(now - k.Value.LastTick) < 2000).Select(k => NameOf(k.Key)).ToArray();
    }

    public void Dispose() { StopSend(); StopSink(false); }
}
