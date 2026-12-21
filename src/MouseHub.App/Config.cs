using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace MouseHub;

/// <summary>Um layout da mesa: em que célula da grade cada máquina fica (o host é sempre 0,0).</summary>
sealed class Profile
{
    public string Name;
    public Dictionary<string, Point> Cells = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);

    public Profile Clone(string name)
    {
        var p = new Profile { Name = name };
        foreach (var kv in Cells) p.Cells[kv.Key] = kv.Value;
        return p;
    }
}

sealed class Config
{
    public string MachineName = Environment.MachineName;
    public List<Profile> Profiles = new List<Profile>();
    public int Current;
    public bool Share;
    public string AudioDevice = "";   // id do dispositivo de saída (quando esta máquina é a saída principal)
    public string LastHost = "";   // último principal que funcionou
    public int AudioVol = 100;   // compartilhamento de texto/arquivos (desligado por padrão)

    public Profile Cur { get { return Profiles[Current]; } }

    static string PathFile
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseHub", "config.txt"); }
    }

    public static Config Load()
    {
        var c = new Config();
        string currentName = null;
        try
        {
            if (File.Exists(PathFile))
            {
                Profile p = null;
                foreach (var raw in File.ReadAllLines(PathFile))
                {
                    var line = raw.Trim();
                    if (line.Length == 0) continue;
                    if (line.StartsWith("[profile]")) { p = new Profile { Name = line.Substring(9).Trim() }; c.Profiles.Add(p); continue; }
                    int eq = line.IndexOf('=');
                    if (eq < 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    if (p == null)
                    {
                        if (k == "machine" && v.Length > 0) c.MachineName = v;
                        else if (k == "current") currentName = v;
                        else if (k == "share") c.Share = v == "1";
                        else if (k == "lasthost") c.LastHost = v;
                        else if (k == "audiodev") c.AudioDevice = v;
                        else if (k == "audiovol") { int av; if (int.TryParse(v, out av)) c.AudioVol = Math.Max(0, Math.Min(150, av)); }
                    }
                    else
                    {
                        var xy = v.Split(',');
                        int x, y;
                        if (xy.Length == 2 && int.TryParse(xy[0], out x) && int.TryParse(xy[1], out y) && !(x == 0 && y == 0)) p.Cells[k] = new Point(x, y);
                    }
                }
            }
        }
        catch { }
        if (c.Profiles.Count == 0) c.Profiles.Add(new Profile { Name = "Mesa" });
        if (currentName != null) { var i = c.Profiles.FindIndex(x => x.Name == currentName); if (i >= 0) c.Current = i; }
        return c;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathFile));
            var lines = new List<string> { "machine=" + MachineName, "current=" + Cur.Name, "share=" + (Share ? "1" : "0"), "audiodev=" + AudioDevice, "audiovol=" + AudioVol, "lasthost=" + LastHost };
            foreach (var p in Profiles)
            {
                lines.Add("[profile] " + p.Name);
                foreach (var kv in p.Cells) lines.Add(kv.Key + "=" + kv.Value.X + "," + kv.Value.Y);
            }
            File.WriteAllLines(PathFile, lines.ToArray());
        }
        catch { }
    }
}
