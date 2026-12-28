// Einrichtung: PC-Prüfung, Downloads, Modelle, Einstellungen und das Rechenprogramm (llama-server).
// Grundsatz: Ohne Klick des Nutzers geht nichts ins Internet, und jeder Schritt steht im Protokoll.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace H3
{
    public static partial class Server
    {
        static readonly JavaScriptSerializer Js = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        static string P(params string[] p) { return Path.Combine(new[] { root }.Concat(p).ToArray()); }
        static string S(Map m, string k) { object o; return m.TryGetValue(k, out o) && o != null ? Convert.ToString(o, Inv) : ""; }
        static double Dbl(Map m, string k, double other) { object o; try { return m.TryGetValue(k, out o) && o != null ? Convert.ToDouble(o, Inv) : other; } catch (FormatException) { return other; } }
        static bool Yes(Map m, string k) { object o; return m.TryGetValue(k, out o) && true.Equals(o); }
        static List<Map> L(Map m, string k) { object o; return m.TryGetValue(k, out o) && o is IEnumerable && !(o is string) ? ((IEnumerable)o).OfType<Map>().ToList() : new List<Map>(); }
        static Map ReadMap(string f) { try { return File.Exists(f) ? Js.Deserialize<Map>(File.ReadAllText(f, Encoding.UTF8)) ?? new Map() : new Map(); } catch (ArgumentException) { return new Map(); } catch (InvalidOperationException) { return new Map(); } }
        static double Gb(double bytes) { return bytes / 1073741824.0; }

        // ---------- Protokoll ----------
        // Alles, was die App auf dem PC tut, in Alltagssprache. Die Datei bleibt auf dem PC.
        static readonly List<object> diary = new List<object>();
        static void Note(string de, string en)
        {
            lock (diary)
            {
                diary.Add(new { t = DateTime.Now.ToString("HH:mm:ss"), de = de, en = en });
                if (diary.Count > 300) diary.RemoveAt(0);
                try { File.AppendAllText(P("protokoll.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + de + "\r\n", new UTF8Encoding(true)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // ---------- Einstellungen ----------
        static readonly object Cfg = new object();
        static Map settings = new Map();
        static Map Defaults() { return new Map { { "modell", "" }, { "experte", false }, { "kontext", 16384 }, { "parallel", 0 }, { "grafik", "auto" }, { "kreativ", 0.0 }, { "laenge", "normal" }, { "zusatz", "" }, { "reserve", 0 }, { "autosuche", true } }; }
        static void LoadSettings() { settings = Defaults(); foreach (var x in ReadMap(P("einstellungen.json"))) if (settings.ContainsKey(x.Key)) settings[x.Key] = x.Value; }
        static object SetSettings(Map b)
        {
            lock (Cfg)
            {
                if (Yes(b, "zuruecksetzen")) { var d = Defaults(); foreach (string k in new[] { "modell", "experte", "autosuche" }) d[k] = settings[k]; settings = d; Note("Feineinstellungen auf Standard zurückgesetzt.", "Fine-tuning reset to the defaults."); }
                foreach (string k in settings.Keys.ToList()) if (b.ContainsKey(k)) settings[k] = b[k];
                settings["kontext"] = (int)Math.Max(8192, Math.Min(65536, Dbl(settings, "kontext", 16384)));
                settings["parallel"] = (int)Math.Max(0, Math.Min(4, Dbl(settings, "parallel", 0)));
                settings["kreativ"] = Math.Max(0, Math.Min(1.2, Dbl(settings, "kreativ", 0)));
                settings["reserve"] = Math.Max(0, Math.Min(16, Dbl(settings, "reserve", 0)));
                if (!new[] { "auto", "alles", "keine" }.Contains(S(settings, "grafik"))) settings["grafik"] = "auto";
                if (!new[] { "kurz", "normal", "lang" }.Contains(S(settings, "laenge"))) settings["laenge"] = "normal";
                string z = S(settings, "zusatz"); settings["zusatz"] = z.Length > 1000 ? z.Substring(0, 1000) : z;
                Put(P("einstellungen.json"), Js.Serialize(settings));
                return settings;
            }
        }

        // ---------- PC-Prüfung ----------
        // Liest nur vorhandene Windows-Angaben. Es wird nichts verändert und nichts verschickt.
        class Gpu { public string name; public double gb; public string driver; }
        static List<Gpu> Gpus()
        {
            var r = new List<Gpu>();
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"))
                if (k != null) foreach (string n in k.GetSubKeyNames().Where(x => Regex.IsMatch(x, @"^\d{4}$")))
                    try
                    {
                        using (var g = k.OpenSubKey(n))
                        {
                            object m = g.GetValue("HardwareInformation.qwMemorySize"); string name = Convert.ToString(g.GetValue("DriverDesc"));
                            if (m == null || name.Contains("Basic")) continue;
                            if (!r.Any(x => x.name == name)) r.Add(new Gpu { name = name, gb = Math.Round(Gb(Convert.ToDouble(m)), 1), driver = Convert.ToString(g.GetValue("DriverVersion")) });
                        }
                    }
                    catch (System.Security.SecurityException) { }
            return r.OrderByDescending(x => x.gb).ToList();
        }
        // Unter 3 GB eigenem Speicher ist es meist die Grafik im Prozessor. Darauf passt kein Modell.
        // Nur zum Testen: H3_TEST_KARTE und H3_TEST_RAM (in GB) stellen einen schwächeren PC nach.
        static double Fake(string name) { double d; return double.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.Float, Inv, out d) ? d : -1; }
        static Gpu Card() { double f = Fake("H3_TEST_KARTE"); var g = Gpus().FirstOrDefault(x => x.gb >= 3); if (f >= 0 && g != null) g.gb = f; return g != null && g.gb >= 3 ? g : null; }
        static double TotalRam() { double f = Fake("H3_TEST_RAM"); if (f > 0) return f; var m = new Mem(); GlobalMemoryStatusEx(m); return Gb(m.total); }
        static double FreeDisk() { return Gb(new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace); }
        static object Hardware()
        {
            string cpu = "", win = "", build = "";
            using (var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0")) if (k != null) cpu = Convert.ToString(k.GetValue("ProcessorNameString")).Trim();
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion")) if (k != null) { build = Convert.ToString(k.GetValue("CurrentBuild")); int b; win = int.TryParse(build, out b) && b >= 22000 ? "Windows 11" : "Windows 10"; }
            return new { grafik = Gpus(), karte = Card(), ram = Math.Round(TotalRam(), 1), ramfrei = Math.Round(FreeRam(), 1), platz = Math.Round(FreeDisk(), 1), laufwerk = Path.GetPathRoot(root), cpu = cpu, kerne = Environment.ProcessorCount, windows = win, build = build, ordner = root };
        }

        // ---------- Modelle ----------
        static List<Map> OwnModels() { return L(ReadMap(P("modelle.json")), "modelle"); }
        static void SaveOwn(List<Map> l) { Put(P("modelle.json"), Js.Serialize(new { modelle = l })); }
        static List<Map> AllModels() { return L(Catalog(), "modelle").Concat(OwnModels()).Concat(NewModels()).ToList(); }
        static string FileOf(Map m, string art)
        {
            Map f = L(m, "dateien").FirstOrDefault(x => S(x, "art") == art);
            return f == null ? "" : S(f, "pfad") != "" ? S(f, "pfad") : P("modelle", S(m, "id"), S(f, "datei"));
        }
        static bool Has(Map m)
        {
            foreach (Map f in L(m, "dateien")) { var i = new FileInfo(FileOf(m, S(f, "art"))); if (!i.Exists || Dbl(f, "bytes", 0) > 0 && i.Length != (long)Dbl(f, "bytes", 0)) return false; }
            return L(m, "dateien").Count > 0;
        }
        static double SizeGb(Map m) { return Gb(L(m, "dateien").Sum(f => Dbl(f, "bytes", 0))); }
        // Zum Rechnen braucht ein Modell mehr als seine Dateigröße: Platz für Bilder, Texte und Zwischenergebnisse.
        const double Extra = 1.8, WindowsShare = 1.0;
        static string Rate(double need, Gpu g)
        {
            double ram = TotalRam();
            if (g != null && need <= g.gb - WindowsShare) return "gut";
            return need + 4 <= ram + (g == null ? 0 : g.gb - WindowsShare) ? "langsam" : "gross";
        }
        static object ModelList()
        {
            Gpu g = Card(); var all = AllModels(); string best = "";
            foreach (Map m in all.Where(x => Yes(x, "empfehlen"))) if (Rate(SizeGb(m) + Extra, g) == "gut") best = S(m, "id");
            if (best == "") foreach (Map m in all.Where(x => Yes(x, "empfehlen"))) if (best == "" && Rate(SizeGb(m) + Extra, g) == "langsam") best = S(m, "id");
            return all.Select(m => new
            {
                id = S(m, "id"), name = S(m, "name"), text = m.ContainsKey("text") ? m["text"] : null, stufe = m.ContainsKey("stufe") ? m["stufe"] : null, lizenz = S(m, "lizenz"), seite = S(m, "seite"), eigen = Yes(m, "eigen"), neu = Yes(m, "neu"), erschienen = S(m, "erschienen"), nutzung = Dbl(m, "nutzung", 0), lokal = L(m, "dateien").Any(f => S(f, "pfad") != ""),
                gb = Math.Round(SizeGb(m), 1), bytes = L(m, "dateien").Sum(f => Dbl(f, "bytes", 0)), brauch = Math.Round(SizeGb(m) + Extra, 1), urteil = Rate(SizeGb(m) + Extra, g), da = Has(m), empfohlen = S(m, "id") == best,
                probe = m.ContainsKey("probe") ? m["probe"] : Probe(S(m, "id")), dateien = L(m, "dateien").Select(f => new { datei = S(f, "datei"), url = S(f, "url"), bytes = Dbl(f, "bytes", 0), pfad = FileOf(m, S(f, "art")), sha256 = S(f, "sha256"), art = S(f, "art") }).ToList()
            }).ToList();
        }
        static object Probe(string id) { Map p = ReadMap(P("modelle", "proben.json")); return p.ContainsKey(id) ? p[id] : null; }
        static List<Map> Programs() { return L(Catalog(), "programme"); }
        static bool HasProgram(Map p) { return File.Exists(P(S(p, "ziel").Replace('/', '\\'), S(p, "pruef"))); }
        static bool Ready() { return Programs().All(p => HasProgram(p) || S(p, "id") == "sprache") && AllModels().Any(Has); }
        static object[] Log() { lock (diary) return diary.ToArray(); }
        static string Rel(string f) { return f.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ? f.Substring(root.Length + 1) : Path.GetFileName(f); }
        // Ist kein vorhandenes Modell gewählt, gilt das beste, das hier schnell läuft: zuerst aus der geprüften Liste.
        static void Settle()
        {
            var here = AllModels().Where(Has).OrderBy(SizeGb).ToList(); if (here.Count == 0 || here.Any(x => S(x, "id") == S(settings, "modell"))) return;
            Gpu g = Card(); Func<Map, bool> fast = x => Rate(SizeGb(x) + Extra, g) == "gut";
            settings["modell"] = S(here.LastOrDefault(x => Yes(x, "empfehlen") && fast(x)) ?? here.LastOrDefault(fast) ?? here[0], "id");
        }
        static object Setup()
        {
            Settle();
            var prog = Programs().Select(p => new { id = S(p, "id"), name = S(p, "name"), wozu = p["wozu"], bytes = Dbl(p, "bytes", 0), url = S(p, "url"), seite = S(p, "seite"), lizenz = S(p, "lizenz"), ziel = P(S(p, "ziel").Replace('/', '\\')), da = HasProgram(p), sha256 = S(p, "sha256") }).ToList();

            return new { pc = Hardware(), programme = prog, modelle = ModelList(), einstellungen = settings, standard = Defaults(), bereit = Ready(), suchen = SeekDue(), gesucht = S(ReadMap(NewFile()), "am"), rechner = EngineVersion(), holen = Progress(), protokoll = Log(), geladen = loaded, extra = Extra, windows = WindowsShare };
        }
        static object Choose(string id)
        {
            Map m = AllModels().FirstOrDefault(x => S(x, "id") == id); if (m == null) throw new AppError("modell");
            Note("Modell gewählt: " + S(m, "name") + ". Es wird erst geladen, wenn du etwas startest.", "Model selected: " + S(m, "name") + ". It is only loaded when you start something.");
            return SetSettings(new Map { { "modell", id } });
        }
        static object Remove(string id)
        {
            Map m = AllModels().FirstOrDefault(x => S(x, "id") == id); if (m == null) throw new AppError("modell");
            lock (Job)
            {
                Unload();
                string d = P("modelle", id); double gb = 0;
                if (Regex.IsMatch(id, @"^[\w.\-]+$") && Directory.Exists(d)) { gb = Gb(new DirectoryInfo(d).GetFiles().Sum(f => f.Length)); Directory.Delete(d, true); }
                bool local = L(m, "dateien").Any(f => S(f, "pfad") != "");
                if (Yes(m, "eigen")) SaveOwn(OwnModels().Where(x => S(x, "id") != id).ToList());
                if (S(settings, "modell") == id) SetSettings(new Map { { "modell", "" } });
                if (local) Note("Modell aus der Liste genommen: " + S(m, "name") + ". Deine Datei selbst wurde nicht gelöscht.", "Model taken off the list: " + S(m, "name") + ". Your file itself was not deleted.");
                else Note("Modell gelöscht: " + S(m, "name") + ". " + gb.ToString("0.0") + " GB sind wieder frei.", "Model deleted: " + S(m, "name") + ". " + gb.ToString("0.0", Inv) + " GB are free again.");
            }
            return new { ok = true };
        }
        static string NewId(string name)
        {
            string s = "eigen-" + Regex.Replace(name.ToLowerInvariant(), @"[^a-z0-9.]+", "-").Trim('-', '.'); if (s.Length > 60) s = s.Substring(0, 60).TrimEnd('-', '.');
            string id = s; for (int i = 2; AllModels().Any(m => S(m, "id") == id); i++) id = s + "-" + i; return id;
        }
        // Eigene Datei: Windows zeigt seinen Auswahldialog, die App merkt sich nur den Ort.
        static string Ask(string title)
        {
            string got = null;
            var t = new Thread(delegate()
            {
                using (var top = new System.Windows.Forms.Form { TopMost = true, ShowInTaskbar = false, Opacity = 0, StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen, Size = new Size(1, 1) })
                using (var d = new System.Windows.Forms.OpenFileDialog { Title = title, Filter = "GGUF|*.gguf" }) { top.Show(); top.Activate(); if (d.ShowDialog(top) == System.Windows.Forms.DialogResult.OK) got = d.FileName; }
            });
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join();
            return got;
        }
        static bool IsGguf(string f) { try { using (var s = File.OpenRead(f)) { var b = new byte[4]; return s.Read(b, 0, 4) == 4 && Encoding.ASCII.GetString(b) == "GGUF"; } } catch (IOException) { return false; } }
        static object AddFile(Map b)
        {
            string f = S(b, "pfad") != "" ? S(b, "pfad") : Ask("Modell wählen / Choose the model (.gguf)"); if (string.IsNullOrEmpty(f)) return new { ok = false };
            if (!File.Exists(f) || !IsGguf(f) || Path.GetFileName(f).StartsWith("mmproj", StringComparison.OrdinalIgnoreCase)) throw new AppError("gguf");
            // Die Bilddatei liegt meist im selben Ordner.
            string v = Directory.GetFiles(Path.GetDirectoryName(f), "*mmproj*.gguf").OrderBy(x => new FileInfo(x).Length).FirstOrDefault();
            if (v == null) v = Ask("Bilddatei dazu wählen / Choose the vision file (mmproj .gguf)");
            if (v == null) throw new AppError("mmproj"); if (!IsGguf(v)) throw new AppError("gguf");
            string name = Path.GetFileNameWithoutExtension(f), id = NewId(name); var l = OwnModels();
            l.Add(new Map { { "id", id }, { "name", name }, { "eigen", true }, { "dateien", new object[] { new Map { { "art", "modell" }, { "datei", Path.GetFileName(f) }, { "pfad", f }, { "bytes", new FileInfo(f).Length } }, new Map { { "art", "bild" }, { "datei", Path.GetFileName(v) }, { "pfad", v }, { "bytes", new FileInfo(v).Length } } } } });
            SaveOwn(l);
            Note("Eigenes Modell eingetragen: " + name + ". Die Dateien bleiben, wo sie sind.", "Own model added: " + name + ". The files stay where they are.");
            return new { ok = true, id = id };
        }
        // Hugging Face: Zeigt, welche passenden Dateien hinter einem Link liegen.
        static string Repo(string link)
        {
            var m = Regex.Match((link ?? "").Trim(), @"^(?:https://huggingface\.co/)?([\w.\-]+/[\w.\-]+)(?:[/?#].*)?$"); if (!m.Success) throw new AppError("link");
            return m.Groups[1].Value;
        }
        static object Look(string link)
        {
            string repo = Repo(link);
            Note("Frage bei huggingface.co an, welche Dateien es bei " + repo + " gibt.", "Asking huggingface.co which files " + repo + " offers.");
            string tree, info;
            try { tree = Get("https://huggingface.co/api/models/" + repo + "/tree/main"); info = Get("https://huggingface.co/api/models/" + repo); }
            catch (WebException) { throw new AppError("hf"); }
            var files = ((IEnumerable)Js.DeserializeObject(tree)).OfType<Map>().Where(x => S(x, "path").EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(S(x, "path"), @"-\d{5}-of-\d{5}") && !Regex.IsMatch(S(x, "path"), @"(^|/)(mtp|dflash|dspark|draft|engram|imatrix)[-_./]", RegexOptions.IgnoreCase)).ToList();
            var i = Js.Deserialize<Map>(info); var lic = Regex.Match(info, "\"license:([^\"]+)\"").Groups[1].Value; Gpu g = Card();
            Func<Map, object> show = x => { Map lfs = x.ContainsKey("lfs") ? x["lfs"] as Map : null; double b = Dbl(x, "size", 0); return new { datei = S(x, "path"), bytes = b, sha256 = lfs == null ? "" : S(lfs, "oid"), urteil = Rate(Gb(b) + 0.9 + Extra, g) }; };
            var vis = files.Where(x => S(x, "path").ToLowerInvariant().Contains("mmproj")).ToList();
            return new { repo = repo, lizenz = lic, gesperrt = i.ContainsKey("gated") && !false.Equals(i["gated"]), rev = S(i, "sha"), modelle = files.Except(vis).OrderBy(x => Dbl(x, "size", 0)).Select(show).ToList(), bilder = vis.OrderBy(x => Dbl(x, "size", 0)).Select(show).ToList() };
        }
        static object AddLink(Map b)
        {
            string repo = Repo(S(b, "repo")), rev = S(b, "rev"); if (!Regex.IsMatch(rev, "^[0-9a-f]{40}$")) throw new AppError("link");
            Func<string, string, Map> file = (k, art) =>
            {
                var x = (Map)b[k]; string n = S(x, "datei"); if (!Regex.IsMatch(n, @"^[\w.\- ]+\.gguf$", RegexOptions.IgnoreCase)) throw new AppError("link");
                return new Map { { "art", art }, { "datei", n }, { "url", "https://huggingface.co/" + repo + "/resolve/" + rev + "/" + Uri.EscapeDataString(n) }, { "bytes", Dbl(x, "bytes", 0) }, { "sha256", S(x, "sha256") } };
            };
            var a = file("modell", "modell"); string name = Path.GetFileNameWithoutExtension(S(a, "datei")), id = NewId(name); var l = OwnModels();
            l.Add(new Map { { "id", id }, { "name", name }, { "eigen", true }, { "lizenz", S(b, "lizenz") }, { "seite", "https://huggingface.co/" + repo }, { "dateien", new object[] { a, file("bild", "bild") } } });
            SaveOwn(l);
            return new { ok = true, id = id };
        }

        // ---------- Downloads ----------
        class Fetch { public string id, name, url, file, sha, unzip; public string[] only; public long bytes; }
        static readonly object Dl = new object();
        static bool running; static volatile bool stop; static string phase = "", now = "", error = ""; static string nowUrl = "", nowFile = "", target = ""; static int nr, count;
        static long doneAll, sumAll, done1, sum1; static double speed; static HttpWebRequest web;
        static object Progress() { return new { laeuft = running, phase = phase, ziel = target, nr = nr, anzahl = count, name = now, url = nowUrl, datei = nowFile, fertig = doneAll, summe = sumAll, teil = done1, teilsumme = sum1, tempo = Math.Round(speed), fehler = error }; }
        static HttpWebRequest Web(string url) { var q = (HttpWebRequest)WebRequest.Create(url); q.UserAgent = "Nobatz-Prompt-Studio"; q.Timeout = q.ReadWriteTimeout = 30000; q.AllowAutoRedirect = true; return q; }
        static string Get(string url) { using (var a = Web(url).GetResponse()) using (var r = new StreamReader(a.GetResponseStream(), Encoding.UTF8)) return r.ReadToEnd(); }
        static object FetchAll(Map b)
        {
            var ids = ((IEnumerable)b["ids"]).Cast<object>().Select(x => Convert.ToString(x)).ToList(); var jobs = new List<Fetch>(); Adopt(ids);
            foreach (Map p in Programs().Where(p => ids.Contains(S(p, "id")) && !HasProgram(p)))
            {
                bool zip = S(p, "datei").EndsWith(".zip"); string to = P(S(p, "ziel").Replace('/', '\\'));
                jobs.Add(new Fetch { id = S(p, "id"), name = S(p, "name"), url = S(p, "url"), bytes = (long)Dbl(p, "bytes", 0), sha = S(p, "sha256"), file = zip ? P("arbeit", "laden", S(p, "datei")) : Path.Combine(to, S(p, "datei")), unzip = zip ? to : null, only = p.ContainsKey("nur") ? ((IEnumerable)p["nur"]).Cast<object>().Select(x => Convert.ToString(x)).ToArray() : null });
            }
            foreach (Map m in AllModels().Where(m => ids.Contains(S(m, "id")) && !Has(m)))
                foreach (Map f in L(m, "dateien").Where(f => S(f, "url") != ""))
                    if (!(File.Exists(FileOf(m, S(f, "art"))) && new FileInfo(FileOf(m, S(f, "art"))).Length == (long)Dbl(f, "bytes", 0)))
                        jobs.Add(new Fetch { id = S(m, "id"), name = S(m, "name") + (S(f, "art") == "bild" ? ", Bilddatei (mmproj)" : ""), url = S(f, "url"), bytes = (long)Dbl(f, "bytes", 0), sha = S(f, "sha256"), file = FileOf(m, S(f, "art")) });
            Begin(jobs, delegate() { string mod = ids.FirstOrDefault(i => AllModels().Any(m => S(m, "id") == i && Has(m))); if (mod != null) Choose(mod); });
            return new { ok = true };
        }
        static void Begin(List<Fetch> jobs, Action after)
        {
            lock (Dl)
            {
                if (running) throw new AppError("laeuft");
                double need = Gb(jobs.Sum(j => j.bytes - Partly(j) + (j.unzip != null ? j.bytes * 2 : 0)));
                if (need + 2 > FreeDisk()) throw new AppError("platz");
                running = true; stop = false; error = ""; nr = 0; count = jobs.Count; target = string.Join(", ", AllModels().Where(m => jobs.Any(j => j.id == S(m, "id"))).Select(m => S(m, "name"))); speed = 0; doneAll = jobs.Sum(j => Partly(j)); sumAll = jobs.Sum(j => j.bytes);
            }
            new Thread(delegate()
            {
                try
                {
                    foreach (Fetch j in jobs) { nr++; One(j); }
                    if (jobs.Count > 0) Note("Alle Downloads sind fertig und geprüft.", "All downloads are finished and verified.");
                    after();
                }
                catch (Exception e)
                {
                    // Eine Datei mit falschem Inhalt darf beim nächsten Versuch nicht fortgesetzt werden.
                    if (e.Message == "summe") try { File.Delete(nowFile + ".teil"); } catch (IOException) { }
                    error = e is AppError ? e.Message : e is WebException ? "netz" : e is IOException ? "schreiben" : "intern";
                    if (stop) { error = "angehalten"; Note("Download angehalten. Der geladene Teil bleibt liegen, es geht später dort weiter.", "Download paused. The part already loaded stays, it continues there later."); }
                    else if (e.Message != "zurueck") Note("Download abgebrochen: " + now + " (" + e.Message + ")", "Download failed: " + now + " (" + e.Message + ")");
                }
                finally { running = false; phase = ""; web = null; }
            }) { IsBackground = true }.Start();
        }
        static long Partly(Fetch j) { var f = new FileInfo(j.file + ".teil"); return f.Exists ? Math.Min(f.Length, j.bytes) : 0; }
        static void One(Fetch j)
        {
            now = j.name; nowUrl = j.url; nowFile = j.file; sum1 = j.bytes; done1 = 0; string part = j.file + ".teil"; long before = doneAll - Partly(j);
            Directory.CreateDirectory(Path.GetDirectoryName(j.file));
            string host = new Uri(j.url).Host;
            Note("Lade herunter: " + j.name + " von " + host + " (" + (j.bytes / 1e6).ToString("0") + " MB) in den App-Ordner: " + Rel(j.file), "Downloading " + j.name + " from " + host + " (" + (j.bytes / 1e6).ToString("0", Inv) + " MB) into the app folder: " + Rel(j.file));
            for (int go = 0; ; go++)
            {
                try { Pull(j, part, before); break; }
                catch (Exception e)
                {
                    if (stop || go >= 5 || !(e is WebException || e is IOException)) throw;
                    // Kurze Aussetzer der Leitung: warten und an derselben Stelle weiterladen.
                    var h = e is WebException ? ((WebException)e).Response as HttpWebResponse : null; if (h != null && (int)h.StatusCode >= 400 && (int)h.StatusCode < 500 && (int)h.StatusCode != 416 && (int)h.StatusCode != 429) throw new AppError("fort");
                    if (h != null && (int)h.StatusCode == 416) File.Delete(part);
                    Thread.Sleep(2000 * (go + 1));
                }
            }
            phase = "pruefen";
            if (j.sha != "")
            {
                string got; using (var s = File.OpenRead(part)) using (var h = SHA256.Create()) got = BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
                if (got != j.sha) { File.Delete(part); throw new AppError("summe"); }
                Note("Geprüft: " + j.name + " ist vollständig und unverändert (Prüfsumme stimmt).", "Verified: " + j.name + " is complete and unchanged (checksum matches).");
            }
            else Note("Hinweis: Für " + j.name + " gibt es keine Prüfsumme, nur die Größe wurde verglichen.", "Note: there is no checksum for " + j.name + ", only the size was compared.");
            if (File.Exists(j.file)) File.Delete(j.file);
            File.Move(part, j.file);
            if (j.unzip != null)
            {
                phase = "entpacken"; Directory.CreateDirectory(j.unzip); int n = 0;
                using (var z = ZipFile.OpenRead(j.file)) foreach (var e in z.Entries.Where(e => e.Name != "" && (j.only == null || j.only.Contains(e.Name)))) { e.ExtractToFile(Path.Combine(j.unzip, e.Name), true); n++; }
                File.Delete(j.file);
                Note("Entpackt: " + n + " Dateien nach " + Rel(j.unzip) + ". Die Zip-Datei ist wieder gelöscht.", "Unpacked: " + n + " files to " + Rel(j.unzip) + ". The zip file has been deleted.");
            }
            doneAll = before + j.bytes;
        }
        static void Pull(Fetch j, string part, long before)
        {
            phase = "laden"; long have = File.Exists(part) ? new FileInfo(part).Length : 0; if (have > j.bytes) { File.Delete(part); have = 0; }
            if (have < j.bytes)
            {
                var q = web = Web(j.url); if (have > 0) q.AddRange(have);
                using (var a = (HttpWebResponse)q.GetResponse())
                {
                    if (have > 0 && a.StatusCode != HttpStatusCode.PartialContent) have = 0;
                    using (var s = a.GetResponseStream()) using (var f = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write))
                    {
                        var b = new byte[1 << 17]; int n; var w = Stopwatch.StartNew(); long mark = have; double last = 0;
                        while ((n = s.Read(b, 0, b.Length)) > 0)
                        {
                            if (stop) throw new AppError("angehalten");
                            f.Write(b, 0, n); have += n; done1 = have; doneAll = before + have;
                            if (have > j.bytes) throw new AppError("summe");
                            double t = w.Elapsed.TotalSeconds; if (t - last >= 1) { double v = (have - mark) / (t - last); speed = speed == 0 ? v : speed * 0.7 + v * 0.3; mark = have; last = t; }
                        }
                    }
                }
            }
            if (new FileInfo(part).Length != j.bytes) throw new IOException("unvollständig");
            done1 = have;
        }
        static object StopFetch() { stop = true; var q = web; if (q != null) try { q.Abort(); } catch (Exception) { } return new { ok = true }; }

        // ---------- Rechenprogramm ----------
        static Process engine; static string apiKey = "", engineLog = ""; static IntPtr leash;
        [StructLayout(LayoutKind.Sequential)] struct JobLimits { public long a, b; public uint flags; public UIntPtr c, d; public uint e; public UIntPtr f; public uint g, h; public ulong i1, i2, i3, i4, i5, i6; public UIntPtr m1, m2, m3, m4; }
        [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr a, string n);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr j, int c, ref JobLimits l, int n);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr j, IntPtr p);
        // Endet die App unerwartet, beendet Windows das Rechenprogramm gleich mit. So bleibt nie ein Modell im Speicher.
        static void Tie(Process p)
        {
            if (leash == IntPtr.Zero) { leash = CreateJobObject(IntPtr.Zero, null); var l = new JobLimits { flags = 0x2000 }; SetInformationJobObject(leash, 9, ref l, Marshal.SizeOf(l)); }
            AssignProcessToJobObject(leash, p.Handle);
        }
        static string EngineExe() { return P("programme", "llama", "llama-server.exe"); }
        class Device { public string id, name; public double total, free; }
        static Device BestDevice()
        {
            var r = Exec(EngineExe(), "--list-devices", 60); Gpu g = Card(); if (g == null) return null;
            var l = Regex.Matches(r.Out + "\n" + r.Err, @"^\s+(\w+): (.+) \((\d+) MiB, (\d+) MiB free\)", RegexOptions.Multiline).Cast<Match>().Select(m => new Device { id = m.Groups[1].Value, name = m.Groups[2].Value, total = D(m.Groups[3].Value) / 1024, free = D(m.Groups[4].Value) / 1024 }).ToList();
            return l.FirstOrDefault(d => d.name.Contains(g.name) || g.name.Contains(d.name)) ?? l.Where(d => d.total <= g.gb * 1.1).OrderByDescending(d => d.total).FirstOrDefault();
        }
        static object Load(string id)
        {
            Map m = AllModels().FirstOrDefault(x => S(x, "id") == id && Has(x)); if (m == null) throw new AppError("modell");
            if (!File.Exists(EngineExe())) throw new AppError("rechner_fehlt");
            Unload();
            double need = SizeGb(m) + Extra; Device dev = S(settings, "grafik") == "keine" ? null : BestDevice();
            // Nach dem Entladen dauert es einen Moment, bis der Speicher wieder frei ist.
            for (int i = 0; i < 6 && dev != null && dev.free < need && dev.total >= need; i++) { Thread.Sleep(500); dev = BestDevice(); }
            bool all = dev != null && (S(settings, "grafik") == "alles" || need <= dev.free);
            double room = FreeRam() - MinFreeRam() + (dev == null ? 0 : Math.Max(0, dev.free - 1)); if (!all && need > room) throw new AppError("speicher");
            int par = (int)Dbl(settings, "parallel", 0); if (par == 0) par = all ? 3 : 1;
            var free = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0); free.Start(); lmPort = ((IPEndPoint)free.LocalEndpoint).Port; free.Stop();
            // Nur dieser PC und nur diese App dürfen das Rechenprogramm ansprechen.
            apiKey = Guid.NewGuid().ToString("N"); engineLog = "";
            // Unter etwa 300 Bildteilen lesen Qwen-Modelle selbst klare Schrift falsch.
            string args = "-m \"" + FileOf(m, "modell") + "\" --mmproj \"" + FileOf(m, "bild") + "\" -c " + (int)Dbl(settings, "kontext", 16384) + " -np " + par + " --kv-unified --host 127.0.0.1 --port " + lmPort + " --reasoning-budget 0 --cache-ram 0 --image-min-tokens 320 --no-webui --offline" +
                (dev == null ? " --device none -ngl 0 --no-mmproj-offload" : " --device " + dev.id + (all ? " -ngl 999" : ""));
            var si = new ProcessStartInfo(EngineExe(), args) { WorkingDirectory = Path.GetDirectoryName(EngineExe()), UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }; si.EnvironmentVariables["LLAMA_API_KEY"] = apiKey;
            string where = dev == null ? "in den Arbeitsspeicher, gerechnet wird mit dem Prozessor" : all ? "auf die Grafikkarte (" + dev.name + ")" : "teils auf die Grafikkarte, teils in den Arbeitsspeicher", whereEn = dev == null ? "into main memory, the processor does the work" : all ? "onto the graphics card (" + dev.name + ")" : "partly onto the graphics card, partly into main memory";
            Note("Lade " + S(m, "name") + " " + where + ".", "Loading " + S(m, "name") + " " + whereEn + ".");
            ramStop = false; loadedGb = SizeGb(m); loaded = true; var clock = Stopwatch.StartNew(); Process p;
            try { p = Process.Start(si); } catch (System.ComponentModel.Win32Exception) { loaded = false; throw new AppError("rechner_fehlt"); }
            engine = p; Tie(p); DataReceivedEventHandler keep = (o, e) => { if (e.Data != null) lock (diary) { engineLog += e.Data + "\n"; if (engineLog.Length > 20000) engineLog = engineLog.Substring(10000); } }; p.OutputDataReceived += keep; p.ErrorDataReceived += keep; p.BeginOutputReadLine(); p.BeginErrorReadLine();
            while (true)
            {
                if (p.HasExited || clock.Elapsed.TotalSeconds > 300) { string t; lock (diary) t = engineLog; Unload(); Console.WriteLine(Tail(t)); try { File.WriteAllText(P("arbeit", "rechner.txt"), t); } catch (IOException) { } throw new AppError(ramStop ? "ram" : "laden"); }
                try { var q = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + lmPort + "/health"); q.Proxy = null; q.Timeout = 2000; using (var a = (HttpWebResponse)q.GetResponse()) if (a.StatusCode == HttpStatusCode.OK) break; } catch (WebException) { }
                Thread.Sleep(200);
            }
            return new { ok = true, ram = Math.Round(FreeRam(), 1), sekunden = Math.Round(clock.Elapsed.TotalSeconds, 1), grafik = dev == null ? "" : dev.name, ganz = all };
        }
        static void Unload()
        {
            Process p = Interlocked.Exchange(ref engine, null); bool was = loaded; loaded = false; if (p == null) return;
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(10000); } } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } finally { p.Dispose(); }
            if (was) Note("Modell entladen, der Speicher ist wieder frei.", "Model unloaded, the memory is free again.");
        }

        static bool SetupRoute(HttpListenerContext c, string p, bool post)
        {
            if (NewsRoute(c, p, post)) return true;
            if (p == "/api/einrichtung") { Json(c, Setup()); return true; }
            if (p == "/api/stand") { Json(c, new { holen = Progress(), protokoll = Log(), geladen = loaded }); return true; }
            if (!post) return false;
            switch (p)
            {
                case "/api/pc": { Note("PC geprüft: Grafikkarte, Arbeitsspeicher, Laufwerk, Prozessor und Windows-Version gelesen. Nichts wurde verändert oder verschickt.", "PC checked: read graphics card, memory, drive, processor and Windows version. Nothing was changed or sent."); Json(c, Hardware()); return true; }
                case "/api/einstellungen": Json(c, SetSettings(Body(c))); return true;
                case "/api/holen": Json(c, FetchAll(Body(c))); return true;
                case "/api/holen/stopp": Json(c, StopFetch()); return true;
                case "/api/modell/wahl": Json(c, Choose(S(Body(c), "id"))); return true;
                case "/api/modell/weg": Json(c, Remove(S(Body(c), "id"))); return true;
                case "/api/modell/datei": Json(c, AddFile(Body(c))); return true;
                case "/api/modell/suche": Json(c, Look(S(Body(c), "link"))); return true;
                case "/api/modell/link": Json(c, AddLink(Body(c))); return true;
                case "/api/probe": { string id = S(Body(c), "id"); lock (Job) Json(c, Trial(id)); return true; }
                case "/api/ordner": Process.Start("explorer.exe", "\"" + root + "\""); Json(c, new { ok = true }); return true;
            }
            return false;
        }
    }
}
