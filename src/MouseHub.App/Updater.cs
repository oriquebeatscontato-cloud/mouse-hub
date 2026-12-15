using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace MouseHub;

enum UpdateState { Disabled, Idle, Checking, Downloading, Ready, UpToDate, Offline, Failed }

/// <summary>
/// Atualização automática. Consulta um version.json publicado na última release do GitHub
/// ({"version","url","sha256","notes"}), baixa o novo MouseHub.exe, confere o SHA-256 e se troca sozinho.
/// Sem internet nada quebra: tenta de novo quando a rede voltar (e a cada 4 h).
/// </summary>
static class Updater
{
    // Repositório público onde as releases são publicadas (o workflow em .github/workflows/release.yml gera tudo).
    public const string Repo = "oriquebeatscontato-cloud/mouse-hub";

    public static UpdateState State = UpdateState.Idle;
    public static string Latest = "", Detail = "";
    public static event Action Changed;

    static string overrideUrl;
    static readonly AutoResetEvent wake = new AutoResetEvent(false);
    static string PendingPath { get { return Application.ExecutablePath + ".new"; } }

    public static Version Current
    {
        get { var v = Assembly.GetExecutingAssembly().GetName().Version; return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)); }
    }
    public static string CurrentText { get { return Current.ToString(3); } }

    static string ManifestUrl
    {
        get
        {
            if (!string.IsNullOrEmpty(overrideUrl)) return overrideUrl;
            if (Repo.StartsWith("OWNER/")) return null; // ainda não configurado
            return "https://github.com/" + Repo + "/releases/latest/download/version.json";
        }
    }

    static void Set(UpdateState s, string detail = "")
    {
        State = s; Detail = detail;
        Log.W("update: " + s + " " + detail + " (atual " + CurrentText + ", última " + Latest + ")");
        var h = Changed; if (h != null) h();
    }

    public static void Start(string urlOverride)
    {
        overrideUrl = urlOverride ?? Environment.GetEnvironmentVariable("MOUSEHUB_UPDATE_URL");
        CleanLeftovers();
        if (ManifestUrl == null) { Set(UpdateState.Disabled, "repositório não configurado"); return; }
        try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { }
        NetworkChange.NetworkAvailabilityChanged += (s, e) => { if (e.IsAvailable) wake.Set(); };
        new Thread(Loop) { IsBackground = true, Name = "updater" }.Start();
    }

    static void Loop()
    {
        Thread.Sleep(4000);
        while (true)
        {
            Check();
            bool retry = State == UpdateState.Offline || State == UpdateState.Failed;
            wake.WaitOne(retry ? TimeSpan.FromMinutes(5) : TimeSpan.FromHours(4));
        }
    }

    public static string StatusText()
    {
        var cur = "v" + CurrentText;
        switch (State)
        {
            case UpdateState.Disabled: return cur + "  ·  atualização automática ainda não configurada";
            case UpdateState.Checking: return cur + "  ·  verificando atualizações…";
            case UpdateState.Downloading: return cur + "  ·  baixando a v" + Latest + "…";
            case UpdateState.Ready: return cur + "  ·  v" + Latest + " pronta para instalar";
            case UpdateState.UpToDate: return cur + "  ·  atualizado";
            case UpdateState.Offline: return cur + "  ·  sem internet — vai tentar de novo quando voltar";
            case UpdateState.Failed: return cur + "  ·  não foi possível verificar atualizações";
            default: return cur;
        }
    }

    static string Field(string json, string key)
    {
        var m = Regex.Match(json, "\"" + key + "\"\\s*:\\s*\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value.Replace("\\/", "/") : "";
    }

    static WebRequest Req(string url, int timeout)
    {
        var r = WebRequest.Create(url);
        r.Timeout = timeout;
        var h = r as HttpWebRequest;
        if (h != null) { h.UserAgent = "MouseHub-Updater"; h.ReadWriteTimeout = timeout; }
        return r;
    }

    static string Sha256(string path)
    {
        using (var s = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return string.Concat(sha.ComputeHash(s).Select(b => b.ToString("x2")));
    }

    static void Check()
    {
        var url = ManifestUrl;
        if (url == null) return;
        try
        {
            Set(UpdateState.Checking);
            string json;
            using (var resp = Req(url, 10000).GetResponse())
            using (var rd = new StreamReader(resp.GetResponseStream()))
                json = rd.ReadToEnd();

            Version v;
            if (!Version.TryParse(Field(json, "version"), out v)) throw new InvalidDataException("version.json sem versão válida");
            v = new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
            Latest = v.ToString(3);
            if (v <= Current) { Set(UpdateState.UpToDate); return; }

            string exeUrl = Field(json, "url"), sha = Field(json, "sha256").ToLowerInvariant();
            if (exeUrl.Length == 0 || sha.Length != 64) throw new InvalidDataException("version.json incompleto");

            if (File.Exists(PendingPath) && Sha256(PendingPath) == sha) { Set(UpdateState.Ready); return; } // já baixada antes

            Set(UpdateState.Downloading);
            var part = PendingPath + ".part";
            using (var resp = Req(exeUrl, 20000).GetResponse())
            using (var src = resp.GetResponseStream())
            using (var dst = File.Create(part))
                src.CopyTo(dst);
            if (Sha256(part) != sha) { File.Delete(part); throw new InvalidDataException("o arquivo baixado não confere com o SHA-256 publicado"); }
            if (File.Exists(PendingPath)) File.Delete(PendingPath);
            File.Move(part, PendingPath);
            Set(UpdateState.Ready);
        }
        catch (WebException ex)
        {
            var http = ex.Response as HttpWebResponse;
            if (http != null && http.StatusCode == HttpStatusCode.NotFound) Set(UpdateState.UpToDate, "nenhuma versão publicada ainda");
            else if (ex.Status == WebExceptionStatus.ProtocolError) Set(UpdateState.Failed, ex.Message);
            else Set(UpdateState.Offline, ex.Status.ToString());
        }
        catch (FileNotFoundException) { Set(UpdateState.UpToDate, "nenhuma versão publicada ainda"); }
        catch (Exception ex) { Set(UpdateState.Failed, ex.GetType().Name + ": " + ex.Message); }
    }

    /// <summary>Troca o .exe em uso pelo baixado e abre a nova versão. Devolve a mensagem de erro, ou null se deu certo.</summary>
    public static string Apply(string[] args)
    {
        if (State != UpdateState.Ready || !File.Exists(PendingPath)) return "Nenhuma atualização pronta.";
        var exe = Application.ExecutablePath; var old = exe + ".old";
        try
        {
            if (File.Exists(old)) File.Delete(old);
            File.Move(exe, old); // o Windows deixa renomear um .exe em execução
            try { File.Move(PendingPath, exe); }
            catch { File.Move(old, exe); throw; }
        }
        catch (Exception ex)
        {
            Set(UpdateState.Failed, "troca do arquivo: " + ex.Message);
            return "Não foi possível substituir o programa nesta pasta (" + ex.Message + "). Mova o Mouse Hub para uma pasta sua e tente de novo.";
        }
        var rest = string.Join(" ", args.Where(a => a != "--after-update").Select(a => a.Contains(" ") ? "\"" + a + "\"" : a));
        Process.Start(new ProcessStartInfo(exe, ("--after-update " + rest).Trim()) { UseShellExecute = false });
        return null;
    }

    static void CleanLeftovers()
    {
        foreach (var f in new[] { Application.ExecutablePath + ".old", PendingPath + ".part" })
            try { if (File.Exists(f)) File.Delete(f); } catch { }
    }
}
