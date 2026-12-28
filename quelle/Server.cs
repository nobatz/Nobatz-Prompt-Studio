// Lokaler Server der App. C# 5, damit der in Windows enthaltene Compiler (csc.exe) genuegt.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace H3
{
    // Die Nachricht ist ein Kurzcode, den die Oberflaeche in einen deutschen Satz uebersetzt.
    public class AppError : Exception { public AppError(string code) : base(code) { } }

    public class Result { public int Code; public string Out; public string Err; }

    public static partial class Server
    {

        const string Whisper = "modelle/ggml-large-v3-turbo-q5_0.bin";
        const string Video = "arbeit/video.dat";
        // Das fertige Video aus H3 liegt daneben, damit das Ausgangsvideo und seine Bilder erhalten bleiben.
        const string Outcome = "arbeit/ergebnis.dat";
        // So viel Arbeitsspeicher bleibt immer frei. Kleine PCs bekommen eine kleinere Reserve.
        static double MinFreeRam() { double r = Dbl(settings, "reserve", 0); return r > 0 ? r : Math.Max(0.8, Math.Min(1.8, TotalRam() * 0.08)); }
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly object Job = new object();
        static string root, work;
        static int port, lmPort;
        static volatile bool loaded, ramStop;
        static double loadedGb;

        static string N(double d) { return d.ToString("0.###", Inv); }
        static double D(string s) { return double.Parse(s, NumberStyles.Float, Inv); }

        // ---------- Start ----------
        public static void Run(string rootDir, bool window)
        {
            try { Start(rootDir, window); }
            catch (Exception e)
            {
                if (!window) throw;
                Console.WriteLine(e);
                MessageBox(IntPtr.Zero, "Die App konnte nicht starten.\nThe app could not start.\n\n" + e.Message, Title, 0x10);
                Environment.Exit(0);
            }
        }
        static void Start(string rootDir, bool window)
        {
            root = rootDir.TrimEnd('\\');
            ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
            work = Path.Combine(root, "arbeit");
            // Je App-Ordner laeuft nur ein Server. Ein zweiter Start holt das vorhandene Fenster nach vorn.
            string note = Path.Combine(root, "fenster", "adresse.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(note));
            single = new Mutex(false, "Nobatz-Prompt-Studio-" + Convert.ToBase64String(Encoding.UTF8.GetBytes(root.ToLowerInvariant())).Replace('/', '_'));
            for (int i = 0; !Own(); i++)
            {
                if (File.Exists(note))
                {
                    Process w = FindWindow();
                    if (w != null) { if (IsIconic(w.MainWindowHandle)) ShowWindow(w.MainWindowHandle, 9); SetForegroundWindow(w.MainWindowHandle); }
                    else OpenWindow(File.ReadAllText(note));
                    return;
                }
                if (i > 400) throw new Exception("Die App wird gerade noch beendet. Bitte gleich noch einmal starten.");
            }
            TryDelete(note);
            Clean();
            LoadSettings();
            HttpListener l = null;
            for (port = 8781; port < 8800; port++)
            {
                l = new HttpListener();
                l.Prefixes.Add("http://localhost:" + port + "/");
                try { l.Start(); break; }
                catch (HttpListenerException) { l = null; }
            }
            if (l == null) throw new Exception("Kein freier Port zwischen 8781 und 8799.");
            string url = "http://localhost:" + port + "/";
            Console.WriteLine("Die App laeuft: " + url);
            new Thread(Watchdog) { IsBackground = true }.Start();
            if (window) new Thread(delegate() { WaitForWindow(url, note); }) { IsBackground = true }.Start();
            while (true)
            {
                HttpListenerContext c = l.GetContext();
                Task.Factory.StartNew(delegate { Handle(c); }, TaskCreationOptions.LongRunning);
            }
        }
        static bool Own() { try { return single.WaitOne(300); } catch (AbandonedMutexException) { return true; } }
        static void Clean()
        {
            Directory.CreateDirectory(work);
            CleanFrames("f_"); CleanFrames("p_");
            TryDelete(Path.Combine(root, Video)); TryDelete(Path.Combine(root, Outcome));
        }

        // ---------- Eigenes Fenster ----------
        // Edge zeigt die Oberflaeche ohne Adressleiste. Ein eigenes Profil trennt sie vom Browser des Nutzers.
        public const string Title = "Nobatz Prompt Studio";
        static Mutex single;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBox(IntPtr w, string text, string title, uint kind);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr w, int how);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr w);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr w);
        [DllImport("kernel32.dll")] static extern IntPtr GetConsoleWindow();

        static Process FindWindow() { return Process.GetProcessesByName("msedge").FirstOrDefault(p => p.MainWindowTitle == Title); }
        static Process OpenWindow(string url)
        {
            string exe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.LocalApplicationData }
                .Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists);
            if (exe == null) return null;
            string profile = Path.Combine(root, "fenster", "profil");
            string size = Directory.Exists(profile) ? "" : " --window-size=1400,950";
            return Process.Start(new ProcessStartInfo(exe, "--app=" + url + " --user-data-dir=\"" + profile + "\" --no-first-run --no-default-browser-check --disable-sync --disable-background-networking --disable-component-update --disable-background-mode --disable-extensions --disable-features=Translate,msEdgeTranslate" + size) { UseShellExecute = false });
        }
        static void WaitForWindow(string url, string note)
        {
            try
            {
                Process p = OpenWindow(url);
                File.WriteAllText(note, url);
                IntPtr console = GetConsoleWindow();
                if (console != IntPtr.Zero) ShowWindow(console, 0);
                if (p == null)
                {
                    Process.Start(url);
                    MessageBox(IntPtr.Zero, "Edge wurde nicht gefunden, deshalb l\u00e4uft die App im Browser.\n\nOK beendet die App.\n\nEdge was not found, so the app runs in the browser. OK closes the app.", Title, 0x40);
                }
                // Das Fenster gilt als geschlossen, wenn es zwei Sekunden lang fehlt.
                else for (int gone = 0, seen = 0; gone < (seen > 0 ? 4 : 60); )
                {
                    Thread.Sleep(500);
                    // Laeuft das Profil noch von frueher, uebernimmt jener Prozess das Fenster.
                    if (p.HasExited) { Process q = FindWindow(); if (q == null) { gone++; continue; } p = q; }
                    p.Refresh();
                    if (p.MainWindowHandle != IntPtr.Zero) { seen = 1; gone = 0; } else gone++;
                }
            }
            catch (Exception e) { MessageBox(IntPtr.Zero, "Das Fenster der App l\u00e4sst sich nicht \u00f6ffnen.\nThe app window cannot be opened.\n\n" + e.Message, Title, 0x10); }
            Quit(note);
        }
        static void Quit(string note)
        {
            TryDelete(note);
            stop = true;
            // Ein laufender Ladevorgang muss erst fertig sein, sonst bliebe das Modell im Speicher.
            Monitor.TryEnter(Job, 120000);
            try { Unload(); } catch (Exception) { }
            try { Clean(); } catch (Exception) { }
            Environment.Exit(0);
        }
        static void TryDelete(string f) { try { File.Delete(f); } catch (IOException) { } }
        static string Source(Dictionary<string, object> b) { return b.ContainsKey("z") ? Outcome : Video; }
        static void CleanFrames(string kind)
        {
            foreach (string f in Directory.GetFiles(work, kind + "*.jpg")) TryDelete(f);
            foreach (string f in new[] { "g.raw", "g2.raw", "ton.srt", "laut.f32", "leise.f32", "laut.raw", "leise.raw" }) TryDelete(Path.Combine(work, f));
        }

        // ---------- HTTP ----------
        static void Handle(HttpListenerContext c)
        {
            try
            {
                // Andere Webseiten duerfen diesen Server nicht bedienen.
                string self = "localhost:" + port, origin = c.Request.Headers["Origin"];
                bool post = c.Request.HttpMethod == "POST";
                if (c.Request.UserHostName != self || (origin != null && origin != "http://" + self) || (post && c.Request.Headers["X-H3"] != "1"))
                { c.Response.StatusCode = 403; c.Response.Close(); return; }
                string p = c.Request.Url.AbsolutePath;
                // Solange noch etwas fehlt, beginnt die App auf der Startseite, danach gleich beim Prompting.
                if (p == "/") { c.Response.Redirect(Ready() ? "/prompting" : "/start"); c.Response.Close(); return; }
                if (p == "/start") { SendFile(c, P("app", "start.html"), "text/html; charset=utf-8"); return; }
                if (p == "/prompting") { SendFile(c, P("app", "prompt.html"), "text/html; charset=utf-8"); return; }
                if (SetupRoute(c, p, post)) return;
                if (Regex.IsMatch(p, @"^/frame/[fp]_\d{4}\.jpg$")) { SendFile(c, Path.Combine(work, p.Substring(7)), "image/jpeg"); return; }
                if (p == "/ton") { SendFile(c, Path.Combine(work, "laut.f32"), "application/octet-stream"); return; }
                if (p == "/api/status") { Json(c, Status()); return; }
                if (p == "/api/still") { Still(c); return; }
                if (post && p == "/api/upload") { Json(c, Upload(c)); return; }
                if (post && p == "/api/measure") { var b = Body(c); lock (Job) Json(c, Measure(Num(b, "from"), Num(b, "len"), Source(b))); return; }
                if (post && p == "/api/speech") { var b = Body(c); lock (Job) Json(c, Speech(Num(b, "from"), Num(b, "len"), (string)b["lang"], Source(b))); return; }
                if (post && p == "/api/noise") { var b = Body(c); lock (Job) Json(c, Noise(Num(b, "from"), Num(b, "len"), Source(b))); return; }
                if (post && p == "/api/load") { var b = Body(c); lock (Job) Json(c, Load((string)b["model"])); return; }
                if (post && p == "/api/unload") { Unload(); Json(c, new { ok = true }); return; }
                if (post && p == "/api/chat") { Chat(c); return; }
                if (p == "/api/history") { if (post) Json(c, Keep(Body(c))); else Send(c, Encoding.UTF8.GetBytes(History()), "application/json; charset=utf-8"); return; }
                if (post && p == "/api/history/delete") { Json(c, Forget((string)Body(c)["id"])); return; }
                if (Regex.IsMatch(p, @"^/api/history/\d{13}$")) { SendFile(c, Item(p.Substring(13), ".json"), "application/json; charset=utf-8"); return; }
                c.Response.StatusCode = 404; c.Response.Close();
            }
            catch (Exception e)
            {
                string code = e is AppError ? e.Message : "intern";
                if (code == "intern") Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + e.GetType().Name + ": " + e.Message);
                try { c.Response.StatusCode = 500; Json(c, new { error = code }); } catch (Exception) { }
            }
        }

        static double Num(Dictionary<string, object> b, string k)
        {
            double d = Convert.ToDouble(b[k], Inv);
            if (double.IsNaN(d) || d < 0 || d > 1e6) throw new AppError("bereich");
            return d;
        }
        static Dictionary<string, object> Body(HttpListenerContext c)
        {
            using (var r = new StreamReader(c.Request.InputStream, Encoding.UTF8))
                return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<Dictionary<string, object>>(r.ReadToEnd());
        }
        static void Json(HttpListenerContext c, object o)
        {
            Send(c, Encoding.UTF8.GetBytes(new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(o)), "application/json; charset=utf-8");
        }
        static void Send(HttpListenerContext c, byte[] b, string type)
        {
            c.Response.ContentType = type;
            c.Response.Headers["Cache-Control"] = "no-store";
            c.Response.ContentLength64 = b.Length;
            if (c.Request.HttpMethod != "HEAD") c.Response.OutputStream.Write(b, 0, b.Length);
            c.Response.Close();
        }
        static void SendFile(HttpListenerContext c, string f, string type)
        {
            if (!File.Exists(f)) { c.Response.StatusCode = 404; c.Response.Close(); return; }
            Send(c, File.ReadAllBytes(f), type);
        }

        // ---------- Verlauf ----------
        // Je Analyse zwei Dateien: .kopf fuer die Liste, .json mit allen Fassungen.
        static readonly object Hist = new object();
        static string Item(string id, string ext)
        {
            if (!Regex.IsMatch(id ?? "", @"^\d{13}$")) throw new AppError("verlauf");
            return Path.Combine(root, "verlauf", id + ext);
        }
        static string History()
        {
            string d = Path.Combine(root, "verlauf");
            if (!Directory.Exists(d)) return "[]";
            lock (Hist) return "[" + string.Join(",", Directory.GetFiles(d, "*.kopf").OrderByDescending(x => x, StringComparer.Ordinal).Select(x => File.ReadAllText(x, Encoding.UTF8))) + "]";
        }
        static object Keep(Dictionary<string, object> b)
        {
            string id = (string)b["id"], item = Item(id, ".json");
            Directory.CreateDirectory(Path.GetDirectoryName(item));
            lock (Hist) { Put(item, (string)b["body"]); Put(Item(id, ".kopf"), (string)b["head"]); }
            return new { ok = true };
        }
        // Erst daneben schreiben, dann austauschen: Ein Abbruch laesst die alte Fassung heil.
        static void Put(string f, string s)
        {
            File.WriteAllText(f + ".neu", s, new UTF8Encoding(false));
            if (File.Exists(f)) File.Replace(f + ".neu", f, null); else File.Move(f + ".neu", f);
        }
        static object Forget(string id)
        {
            lock (Hist) { File.Delete(Item(id, ".kopf")); File.Delete(Item(id, ".json")); }
            return new { ok = true };
        }

        // ---------- Programme aufrufen ----------
        static Result Exec(string exe, string args, int seconds)
        {
            var si = new ProcessStartInfo(exe, args) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
            Process p;
            try { p = Process.Start(si); }
            catch (System.ComponentModel.Win32Exception) { throw new AppError(exe == EngineExe() ? "rechner_fehlt" : "ffmpeg_fehlt"); }
            using (p)
            {
                Task<string> o = p.StandardOutput.ReadToEndAsync(), e = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(seconds * 1000)) { try { p.Kill(); } catch (InvalidOperationException) { } throw new AppError("zeit"); }

                Task.WaitAll(new Task[] { o, e }, 3000);
                return new Result { Code = p.ExitCode, Out = o.IsCompleted ? o.Result : "", Err = e.IsCompleted ? e.Result : "" };
            }
        }
        static Result FF(string args, int seconds) { return Exec(P("programme", "ffmpeg", "ffmpeg.exe"), "-hide_banner -nostdin -y " + args, seconds); }

        // ---------- Status ----------
        [StructLayout(LayoutKind.Sequential)]
        class Mem { public uint len = 64; public uint load; public ulong total, avail, a, b, c, d, e; }
        [DllImport("kernel32.dll")]
        static extern bool GlobalMemoryStatusEx([In, Out] Mem m);
        static double FreeRam() { var m = new Mem(); GlobalMemoryStatusEx(m); return m.avail / 1073741824.0; }
        class Model { public string key, name; public double gb; public bool fits; }
        // Nur was wirklich auf dem PC liegt. Das gewaehlte Modell gilt fuer alles, was die App tut.
        static object Status()
        {
            Settle();
            var models = AllModels().Where(Has).Select(m => new Model { key = S(m, "id"), name = S(m, "name"), gb = Math.Round(SizeGb(m), 1), fits = Rate(SizeGb(m) + Extra, Card()) != "gross" }).OrderBy(m => m.gb).ToList();
            bool ff = File.Exists(P("programme", "ffmpeg", "ffmpeg.exe")) && File.Exists(P("programme", "ffmpeg", "ffprobe.exe"));
            return new { ffmpeg = ff, rechner = File.Exists(EngineExe()), whisper = ff && File.Exists(P(Whisper.Replace('/', '\\'))), models = models, einstellungen = settings, suchen = SeekDue(), neu = NewModels().Count, ram = Math.Round(FreeRam(), 1) };
        }

        // ---------- Video ----------
        static object Upload(HttpListenerContext c)
        {
            string src = c.Request.QueryString["z"] == "1" ? Outcome : Video;
            lock (Job)
            {
                CleanFrames(src == Video ? "f_" : "p_");
                using (var f = File.Create(Path.Combine(root, src))) c.Request.InputStream.CopyTo(f);
                var r = Exec(P("programme", "ffmpeg", "ffprobe.exe"), "-v error -show_entries format=duration:stream=codec_type,width,height -of json " + src, 30);
                if (r.Code != 0) throw new AppError("video");
                var j = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(r.Out);
                var streams = ((System.Collections.ArrayList)j["streams"]).Cast<Dictionary<string, object>>().ToList();
                var v = streams.FirstOrDefault(s => "video".Equals(s["codec_type"]));
                var fmt = (Dictionary<string, object>)j["format"];
                if (v == null || !fmt.ContainsKey("duration")) throw new AppError("video");
                return new { dur = D((string)fmt["duration"]), w = v["width"], h = v["height"], audio = streams.Any(s => "audio".Equals(s["codec_type"])) };
            }
        }

        static void Still(HttpListenerContext c)
        {
            double t = D(c.Request.QueryString["t"]);
            string f = "arbeit/still_" + Guid.NewGuid().ToString("N") + ".png";
            var r = FF("-loglevel error -ss " + N(t) + " -i " + Video + " -frames:v 1 " + f, 30);
            string full = Path.Combine(root, f);
            if (r.Code != 0 || !File.Exists(full)) throw new AppError("video");
            byte[] b = File.ReadAllBytes(full);
            TryDelete(full);
            c.Response.Headers["Content-Disposition"] = "attachment; filename=" + (c.Request.QueryString["n"] == "end" ? "endbild.png" : "startbild.png");
            Send(c, b, "image/png");
        }

        const int Fps = 8;
        static object Measure(double from, double len, string src)
        {
            if (len < 0.5 || len > 61) throw new AppError("bereich");
            string kind = src == Video ? "f_" : "p_";
            CleanFrames(kind);
            string cut = "-ss " + N(from) + " -t " + N(len) + " -i " + src;
            // round=up: jedes Bild stammt von genau dem Zeitpunkt oder kurz davor, nie von danach.
            var r = FF(cut + " -filter_complex \"[0:v]split=3[a][b][c];[a]scale=640:-2,scdet=threshold=10[x];" +
                "[b]fps=8:round=up,scale='if(gt(iw,ih),640,-2)':'if(gt(iw,ih),-2,640)'[j];[c]fps=8:round=up,scale=160:90:flags=area,format=gray[g]\"" +
                " -map [x] -f null - -map [j] -q:v 3 arbeit/" + kind + "%04d.jpg -map [g] -f rawvideo arbeit/g.raw", 300);
            if (r.Code != 0) { Console.WriteLine(Tail(r.Err)); throw new AppError("video"); }
            byte[] g = File.ReadAllBytes(Path.Combine(work, "g.raw"));
            int n = Math.Min(Directory.GetFiles(work, kind + "*.jpg").Length, g.Length / (Cam.W * Cam.H));
            if (n < 2) throw new AppError("video");

            var edges = new List<double> { 0 };
            foreach (Match m in Regex.Matches(r.Err, @"lavfi\.scd\.time: ([\d.]+)"))
            {
                double t = D(m.Groups[1].Value);
                if (t - edges.Last() >= 0.25 && t < len - 0.15) edges.Add(t);
            }
            // Weiche Ueberblendungen findet scdet nicht. Sie zaehlen als Schnitt in ihrer Mitte.
            var mixes = Dissolves(g, n);
            foreach (Mix x in mixes)
            {
                double lo = x.i / 8.0 - 0.3, hi = x.j / 8.0 + 0.3;
                edges.RemoveAll(t => t > 0 && t >= lo && t <= hi);
                edges.Add((x.i + x.j) / 16.0);
            }
            edges.Sort();
            var cam = new Cam(g, n);
            var shots = new List<object>();
            for (int i = 0; i < edges.Count; i++)
            {
                double a = edges[i], b = i + 1 < edges.Count ? edges[i + 1] : len;
                int fa = (int)Math.Ceiling(a * Fps - 0.02), fb = Math.Min(n, (int)Math.Ceiling(b * Fps - 0.02));
                // Die gemischten Bilder gehoeren zu keiner der beiden Einstellungen.
                string mix = "";
                foreach (Mix x in mixes)
                {
                    double mid = (x.i + x.j) / 16.0;
                    if (Math.Abs(mid - a) < 0.01) { mix = x.fade ? "fade" : "dissolve"; fa = Math.Min(x.j, fb - 1); }
                    if (Math.Abs(mid - b) < 0.01) fb = Math.Max(x.i + 1, fa + 1);
                }
                if (fa >= fb) fa = Math.Max(0, fb - 1);
                var moves = cam.Classify(fa, fb);
                foreach (var m in moves) Travel(m, kind, n);
                shots.Add(new { from = a, to = b, first = fa, end = fb, camera = moves, mix = mix });
            }
            return new { frames = n, fps = Fps, shots = shots, sound = Sound(cut, len) };
        }
        class Mix { public int i, j; public double d; public bool fade; }
        // Ueberblendung: Die Bilder dazwischen sind eine Mischung aus Anfang und Ende, mit wachsendem Anteil.
        static List<Mix> Dissolves(byte[] g, int n)
        {
            const int P = Cam.W * Cam.H, Step = 3;
            var found = new List<Mix>();
            for (int i = 0; i + 3 < n; i++)
                for (int L = 3; L <= 20 && i + L < n; L++)
                {
                    int j = i + L, a = i * P, b = j * P, count = 0;
                    double D = 0, vv = 0, sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
                    for (int p = 0; p < P; p += Step)
                    {
                        double x = g[a + p], y = g[b + p], d = y - x;
                        D += Math.Abs(d); vv += d * d; sa += x; sb += y; saa += x * x; sbb += y * y; sab += x * y; count++;
                    }
                    D /= count;
                    if (D < 14) continue;
                    double va = saa / count - sa / count * (sa / count), vb = sbb / count - sb / count * (sb / count);
                    if (va > 4 && vb > 4 && (sab / count - sa / count * (sb / count)) / Math.Sqrt(va * vb) > 0.6) continue;
                    // Jedes Zwischenbild als x Anteile Anfang und y Anteile Ende. So passt auch eine Blende ueber Schwarz.
                    double aa = 0, bb = 0, ab = 0;
                    for (int p = 0; p < P; p += Step) { double x = g[a + p], y = g[b + p]; aa += x * x; bb += y * y; ab += x * y; }
                    double ridge = 1e-6 * (aa + bb) + 1, det = (aa + ridge) * (bb + ridge) - ab * ab;
                    double px = 1, py = 0, jump = 0; int inner = 0, begin = j, stop = i; bool ok = true;
                    for (int k = i + 1; k <= j && ok; k++)
                    {
                        int o = k * P; double x = 0, y = 1;
                        if (k < j)
                        {
                            double oa = 0, ob = 0, res = 0;
                            for (int p = 0; p < P; p += Step) { oa += g[o + p] * (double)g[a + p]; ob += g[o + p] * (double)g[b + p]; }
                            x = (oa * (bb + ridge) - ob * ab) / det; y = (ob * (aa + ridge) - oa * ab) / det;
                            // Ist ein Ende schwarz, zaehlt nur das andere.
                            if (va < 4 && sa / count < 30) x = 1 - y;
                            if (vb < 4 && sb / count < 30) y = 1 - x;
                            for (int p = 0; p < P; p += Step) res += Math.Abs(g[o + p] - x * g[a + p] - y * g[b + p]);
                            if (res / count > Math.Max(3, 0.2 * D) || x > px + 0.08 || y < py - 0.08 || x < -0.15 || y < -0.15 || x + y > 1.15) ok = false;
                            if (x > 0.12 && x < 0.88 || y > 0.12 && y < 0.88) inner++;
                            // Stehende Bilder vor und nach der Blende gehoeren nicht dazu.
                            if (x < 0.97 && begin == j) begin = k;
                            if (y < 0.97) stop = k;
                        }
                        jump = Math.Max(jump, Math.Max(px - x, y - py)); px = x; py = y;
                    }
                    if (ok && inner >= 2 && jump <= 0.6) found.Add(new Mix { i = Math.Min(begin, stop) - 1, j = stop + 1, d = D });
                }
            var r = new List<Mix>();
            // Eine Blende ueber Schwarz kann sehr schnell sein. Das dunkle Bild in der Mitte verraet sie trotzdem.
            var light = new double[n];
            for (int k = 0; k < n; k++) { double q = 0; for (int p = 0; p < P; p += Step) q += g[k * P + p]; light[k] = q * Step / P; }
            for (int k = 1; k < n - 1; k++)
            {
                if (light[k] > 14 || light[k] > light[k - 1] || light[k] > light[k + 1]) continue;
                int i = k, j = k;
                while (i > 0 && (light[i - 1] > light[i] + 1.5 || light[i - 1] < 14)) i--;
                while (j < n - 1 && (light[j + 1] > light[j] + 1.5 || light[j + 1] < 14)) j++;
                if (light[i] >= 30 && light[j] >= 30 && j - i <= 16) { r.Add(new Mix { i = i, j = j, fade = true }); k = j; }
            }
            foreach (Mix m in found.OrderByDescending(x => x.d).ThenByDescending(x => x.j - x.i))
                if (!r.Any(x => m.i < x.j && x.i < m.j)) r.Add(m);
            r = r.OrderBy(x => x.i).ToList();
            // Ausblenden und wieder Einblenden ist ein Uebergang, nicht zwei.
            for (int k = 0; k + 1 < r.Count; k++)
                if (r[k + 1].i - r[k].j <= 8 && Flat(g, r[k].j) && Flat(g, r[k + 1].i)) { r[k].fade |= light[r[k].j] < 14; r[k].j = r[k + 1].j; r.RemoveAt(k + 1); }
            return r.Where(x => x.i > 1 && x.j < n - 2).ToList();
        }
        static bool Flat(byte[] g, int k)
        {
            double s = 0, q = 0; const int P = Cam.W * Cam.H;
            for (int p = 0; p < P; p++) { double v = g[k * P + p]; s += v; q += v * v; }
            return q / P - s / P * (s / P) < 36;
        }

        // Zoom oder Fahrt: Beim Zoom wachsen alle Punkte gleich stark, bei einer Fahrt nahe Dinge staerker als ferne.
        static void Travel(Cam.Move m, string kind, int n)
        {
            if (m.kind != "zoom_in" && m.kind != "zoom_out") return;
            double sign = m.kind == "zoom_in" ? 1 : -1, span = Math.Min(m.to - m.from, Math.Max(0.5, 12 / Math.Max(1, m.rate)));
            m.open = true; // gilt, bis die Messung eindeutig ist
            int first = (int)Math.Ceiling(m.from * Fps) + 1, gap = Math.Max(3, (int)(span * Fps)), last = Math.Min(n, (int)(m.to * Fps)) - 1;
            int zoom = 0, travel = 0;
            for (int k = 0; k < 3; k++)
            {
                int a = first + k * Math.Max(0, last - first - gap) / 2, b = Math.Min(last, a + gap);
                if (b - a < 3) return;
                int v = Parallax(kind, a, b, Math.Exp(sign * m.rate / 100 * (b - a) / 8.0));
                if (v == 1) zoom++; else if (v == 2) travel++;
            }
            m.open = !(zoom >= 2 && travel == 0 || travel >= 2 && zoom == 0);
            if (travel >= 2 && zoom == 0) m.kind = sign > 0 ? "push_in" : "pull_out";
        }
        // 1 = alles waechst gleich, 2 = verschieden stark, 0 = nicht zu entscheiden
        static int Parallax(string kind, int a, int b, double guess)
        {
            const int W = 480, H = 270, R = 7, S = 12;
            string one = "arbeit/" + kind + (a + 1).ToString("0000") + ".jpg", two = "arbeit/" + kind + (b + 1).ToString("0000") + ".jpg";
            var r = FF("-loglevel error -i " + one + " -i " + two + " -filter_complex \"[0:v]scale=480:270,setsar=1,format=gray[a];[1:v]scale=480:270,setsar=1,format=gray[b];[a][b]concat=n=2\" -fps_mode passthrough -f rawvideo arbeit/g2.raw", 30);
            string file = Path.Combine(work, "g2.raw");
            if (r.Code != 0 || !File.Exists(file)) return 0;
            byte[] g = File.ReadAllBytes(file);
            if (g.Length < 2 * W * H) return 0;
            var pts = new List<double[]>();
            for (int y = 24; y < H - 24; y += 18)
                for (int x = 24; x < W - 24; x += 18)
                {
                    double xx = 0, yy = 0, xy = 0, mean = 0; int c = 0;
                    for (int v = -R; v <= R; v++) for (int u = -R; u <= R; u++)
                        {
                            int o = (y + v) * W + x + u; double gx = (g[o + 1] - g[o - 1]) / 2.0, gy = (g[o + W] - g[o - W]) / 2.0;
                            xx += gx * gx; yy += gy * gy; xy += gx * gy; mean += g[o]; c++;
                        }
                    mean /= c;
                    double small = (xx + yy - Math.Sqrt((xx - yy) * (xx - yy) + 4 * xy * xy)) / 2 / c;
                    if (small < 12) continue;
                    int px = (int)Math.Round(W / 2 + guess * (x - W / 2)), py = (int)Math.Round(H / 2 + guess * (y - H / 2));
                    var cost = new double[2 * S + 1, 2 * S + 1];
                    int bu = 0, bv = 0; double best = double.MaxValue;
                    for (int dv = -S; dv <= S; dv++) for (int du = -S; du <= S; du++)
                        {
                            int cx = px + du, cy = py + dv; double q = double.MaxValue;
                            if (cx >= R && cy >= R && cx < W - R && cy < H - R)
                            {
                                // Das Muster wird um den erwarteten Zoom mitvergroessert.
                                double m2 = 0; var patch = new double[c]; int i = 0;
                                for (int v = -R; v <= R; v++) for (int u = -R; u <= R; u++)
                                    {
                                        double sx = cx + u * guess, sy = cy + v * guess; int ix = Math.Max(0, Math.Min(W - 2, (int)Math.Floor(sx))), iy = Math.Max(0, Math.Min(H - 2, (int)Math.Floor(sy)));
                                        double fx = sx - ix, fy = sy - iy; int o = W * H + iy * W + ix;
                                        patch[i] = (g[o] * (1 - fx) + g[o + 1] * fx) * (1 - fy) + (g[o + W] * (1 - fx) + g[o + W + 1] * fx) * fy; m2 += patch[i++];
                                    }
                                m2 /= c; i = 0; q = 0;
                                for (int v = -R; v <= R; v++) for (int u = -R; u <= R; u++) { double d = (g[(y + v) * W + x + u] - mean) - (patch[i++] - m2); q += d * d; }
                                q /= c;
                            }
                            cost[du + S, dv + S] = q;
                            if (q < best) { best = q; bu = du; bv = dv; }
                        }
                    double var = 0;
                    for (int v = -R; v <= R; v++) for (int u = -R; u <= R; u++) { double d = g[(y + v) * W + x + u] - mean; var += d * d; }
                    var /= c;
                    if (best > 0.3 * var || Math.Abs(bu) == S || Math.Abs(bv) == S) continue;
                    double l = cost[bu + S - 1, bv + S], rr = cost[bu + S + 1, bv + S], t = cost[bu + S, bv + S - 1], d2 = cost[bu + S, bv + S + 1];
                    double su = l < 1e300 && rr < 1e300 && l + rr - 2 * best > 1e-9 ? (l - rr) / 2 / (l + rr - 2 * best) : 0;
                    double sv = t < 1e300 && d2 < 1e300 && t + d2 - 2 * best > 1e-9 ? (t - d2) / 2 / (t + d2 - 2 * best) : 0;
                    pts.Add(new double[] { x - W / 2, y - H / 2, px + bu + su - W / 2, py + bv + sv - H / 2 });
                }
            if (pts.Count < 40) return 0;
            // Bestes gemeinsames Zoomen mit Verschiebung, Ausreisser zaehlen nicht mit.
            var rnd = new Random(1);
            List<double[]> fit = new List<double[]>();
            for (int it = 0; it < 300; it++)
            {
                var p = pts[rnd.Next(pts.Count)]; var q = pts[rnd.Next(pts.Count)];
                double dx = p[0] - q[0], dy = p[1] - q[1], len = dx * dx + dy * dy;
                if (len < 900) continue;
                double k = ((p[2] - q[2]) * dx + (p[3] - q[3]) * dy) / len, tx = p[2] - k * p[0], ty = p[3] - k * p[1];
                var near = pts.Where(z => Math.Abs(z[2] - k * z[0] - tx) < 1.2 && Math.Abs(z[3] - k * z[1] - ty) < 1.2).ToList();
                if (near.Count > fit.Count) fit = near;
            }
            double share = (double)fit.Count / pts.Count;
            if (fit.Count < 10) return 0;
            // Mittlere Vergroesserung und der Punkt, von dem aus alles waechst
            double mx = fit.Average(z => z[0]), my = fit.Average(z => z[1]), nx = fit.Average(z => z[2]), ny = fit.Average(z => z[3]);
            double num = fit.Sum(z => (z[0] - mx) * (z[2] - nx) + (z[1] - my) * (z[3] - ny)), den = fit.Sum(z => (z[0] - mx) * (z[0] - mx) + (z[1] - my) * (z[1] - my));
            double main = num / Math.Max(1, den);
            if (Math.Abs(main - 1) < 0.02) return 0;
            double ex = (nx - main * mx) / (1 - main), ey = (ny - main * my) / (1 - main);
            var inside = new HashSet<double[]>(fit);
            // Bei einer Fahrt laufen auch die Abweichler auf diesen Punkt zu oder von ihm weg, nur verschieden schnell.
            // Was sich selbst bewegt, tut das in der Regel nicht.
            var radial = pts.Where(z =>
            {
                if (inside.Contains(z)) return false;
                double rx = z[0] - ex, ry = z[1] - ey, dx = z[2] - z[0], dy = z[3] - z[1], lr = Math.Sqrt(rx * rx + ry * ry), ld = Math.Sqrt(dx * dx + dy * dy);
                if (lr < 40 || ld < 1.5) return false;
                return Math.Abs(rx * dy - ry * dx) / (lr * ld) < 0.17 && (rx * dx + ry * dy) * (main - 1) > 0;
            }).ToList();
            int cells = radial.GroupBy(z => (int)((z[0] + W / 2) * 3 / W) * 3 + (int)((z[1] + H / 2) * 3 / H)).Count(x => x.Count() >= 2);
            if (share >= 0.9 && radial.Count < pts.Count * 0.05) return 1;
            return share < 0.88 && radial.Count >= pts.Count * 0.08 && cells >= 2 ? 2 : 0;
        }
        static string Tail(string s) { return s.Length > 600 ? s.Substring(s.Length - 600) : s; }

        // Beginn des ersten hoerbaren Tons, oder -1 bei Stille oder fehlender Tonspur.
        static double Sound(string cut, double len)
        {
            var r = FF(cut + " -vn -af silencedetect=n=-45dB:d=0.3 -f null -", 120);
            if (r.Code != 0 || !r.Err.Contains("Audio:")) return -1;
            var s = Regex.Matches(r.Err, @"silence_start: (-?[\d.]+)");
            var e = Regex.Matches(r.Err, @"silence_end: ([\d.]+)");
            if (s.Count == 0 || D(s[0].Groups[1].Value) > 0.05) return 0;
            double first = e.Count > 0 ? D(e[0].Groups[1].Value) : len;
            return first >= len - 0.3 ? -1 : first;
        }

        // ---------- Sprache ----------
        static object Speech(double from, double len, string lang, string src)
        {
            if (!Regex.IsMatch(lang ?? "", "^(auto|[a-z]{2})$")) throw new AppError("bereich");
            if (!File.Exists(Path.Combine(root, Whisper))) throw new AppError("whisper_fehlt");
            string cut = "-ss " + N(from) + " -t " + N(len) + " -i " + src;
            double first = Sound(cut, len);
            var segs = new List<object>();
            if (first < 0) return new { silent = true, segments = segs };
            string srt = Path.Combine(work, "ton.srt");
            TryDelete(srt);
            var r = FF(cut + " -vn -af \"aresample=16000,aformat=channel_layouts=mono,whisper=model=" + Whisper + ":destination=arbeit/ton.srt:format=srt:queue=30:language=" + lang + "\" -f null -", 300);
            if (r.Code != 0) { Console.WriteLine(Tail(r.Err)); throw new AppError("whisper"); }
            string text = File.Exists(srt) ? File.ReadAllText(srt, Encoding.UTF8).Replace("\r", "") : "";
            foreach (Match m in Regex.Matches(text, @"(\d+):(\d+):(\d+)[,.](\d+) --> (\d+):(\d+):(\d+)[,.](\d+)\n(.*?)(?=\n\s*\n|\z)", RegexOptions.Singleline))
            {
                double a = Time(m, 1), b = Math.Min(len, Time(m, 5));
                string s = Regex.Replace(m.Groups[9].Value, @"\s+", " ").Trim();
                // Whisper schreibt Geraeusche als [Music] oder (wind) und Rauschen als einzelnen Punkt.
                if (!s.Any(char.IsLetter) || Regex.IsMatch(s, @"^[\[(*].*[\])*]$")) continue;
                segs.Add(new { from = Math.Round(Math.Max(a, first), 2), to = Math.Round(b, 2), text = s });
            }
            return new { silent = false, segments = segs };
        }
        static double Time(Match m, int i) { return D(m.Groups[i].Value) * 3600 + D(m.Groups[i + 1].Value) * 60 + D(m.Groups[i + 2].Value) + D(m.Groups[i + 3].Value) / 1000; }

        // ---------- Geraeusche und Musik ----------
        const int Classes = 521;
        // Zwei Durchgaenge: "laut" hebt nur den Gesamtpegel, "leise" zieht auch leise Stellen neben lauten hoch.
        static object Noise(double from, double len, string src)
        {
            string csv = P("app", "klang", "yamnet_class_map.csv");
            if (!File.Exists(csv) || !File.Exists(P("app", "klang", "yamnet.onnx"))) throw new AppError("klang_fehlt");
            string cut = "-ss " + N(from) + " -t " + N(len) + " -i " + src;
            if (Sound(cut, len) < 0) return new { silent = true };
            var r = FF("-loglevel error " + cut + " -filter_complex \"[0:a:0]aresample=16000,aformat=sample_fmts=flt:channel_layouts=mono,apad=pad_dur=1,asplit=2[a][b];[b]dynaudnorm=f=250:g=5:m=30:p=0.9[c]\"" +
                " -map [a] -f f32le arbeit/laut.f32 -map [c] -f f32le arbeit/leise.f32", 120);
            if (r.Code != 0) { Console.WriteLine(Tail(r.Err)); throw new AppError("klang"); }
            double gain = Normalize(Path.Combine(work, "laut.f32"));
            Environment.SetEnvironmentVariable("H3_KLANG", "laut,leise");
            r = Exec("powershell", "-NoProfile -Command \"& ([scriptblock]::Create([IO.File]::ReadAllText('app\\klang\\klang.ps1')))\"", 120);
            if (r.Code != 0) { Console.WriteLine(Tail(r.Err)); throw new AppError("klang"); }
            string[] names = File.ReadAllLines(csv, Encoding.UTF8).Skip(1).Where(x => x.Length > 0).Select(x => Regex.Replace(x, "^[^,]*,[^,]*,", "").Trim('"')).ToArray();
            return new { silent = false, gain = gain, hop = 0.48, names = names, loud = Scores("laut.raw"), quiet = Scores("leise.raw") };
        }
        static double Normalize(string f)
        {
            byte[] b = File.ReadAllBytes(f);
            var x = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, x, 0, x.Length * 4);
            float max = 0;
            foreach (float v in x) max = Math.Max(max, Math.Abs(v));
            float k = max < 1e-6f ? 1 : Math.Min(20f, 0.9f / max);
            for (int i = 0; i < x.Length; i++) x[i] *= k;
            Buffer.BlockCopy(x, 0, b, 0, x.Length * 4);
            File.WriteAllBytes(f, b);
            return k;
        }
        // Je Zeitfenster nur die Klassen, die ueberhaupt in Frage kommen: [Nummer, Wert in Prozent, ...]
        static List<double[]> Scores(string f)
        {
            byte[] b = File.ReadAllBytes(Path.Combine(work, f));
            var x = new float[b.Length / 4];
            Buffer.BlockCopy(b, 0, x, 0, x.Length * 4);
            var r = new List<double[]>();
            for (int i = 0; i + Classes <= x.Length; i += Classes)
            {
                var o = new List<double>();
                for (int k = 0; k < Classes; k++) if (x[i + k] >= 0.03f) { o.Add(k); o.Add(Math.Round(x[i + k] * 100)); }
                r.Add(o.ToArray());
            }
            return r;
        }

        // ---------- Modell ansprechen ----------
        static void Watchdog()
        {
            while (true)
            {
                Thread.Sleep(500);
                if (!loaded || ramStop || FreeRam() >= MinFreeRam()) continue;
                ramStop = true;
                Note("Der Arbeitsspeicher wird knapp. Das Modell wird entladen, damit dein PC fl\u00fcssig bleibt.", "Main memory is running low. The model is unloaded to keep your PC responsive.");
                try { Unload(); } catch (AppError) { }
            }
        }
        static void Chat(HttpListenerContext c) { Send(c, Talk(c.Request.InputStream), "application/json; charset=utf-8"); }
        static byte[] Talk(Stream body)
        {
            if (!loaded) throw new AppError(ramStop ? "ram" : "modell");
            var q = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + lmPort + "/v1/chat/completions");
            q.Method = "POST"; q.ContentType = "application/json"; q.Proxy = null; q.Timeout = q.ReadWriteTimeout = 900000; q.Headers["Authorization"] = "Bearer " + apiKey;
            try
            {
                using (var s = q.GetRequestStream()) body.CopyTo(s);
                using (var a = q.GetResponse())
                using (var m = new MemoryStream()) { a.GetResponseStream().CopyTo(m); return m.ToArray(); }
            }
            catch (WebException e)
            {
                string t = ""; if (e.Response != null) using (var r = new StreamReader(e.Response.GetResponseStream())) t = r.ReadToEnd();
                Console.WriteLine("Rechenprogramm: " + e.Message + " " + Tail(t));
                throw new AppError(ramStop ? "ram" : t.Contains("exceed_context") ? "kontext" : "antwort");
            }
        }
    }

    // Kamerabewegung: sucht fuer Bildpaare die Vergroesserung und Verschiebung, mit der sie am besten aufeinander passen.
    public class Cam
    {
        public const int W = 160, H = 90;
        readonly byte[][] big, small;
        const int SW = 40, SH = 22;

        public Cam(byte[] raw, int n)
        {
            big = new byte[n][]; small = new byte[n][];
            for (int i = 0; i < n; i++)
            {
                big[i] = new byte[W * H];
                Buffer.BlockCopy(raw, i * W * H, big[i], 0, W * H);
                small[i] = new byte[SW * SH];
                for (int y = 0; y < SH; y++) for (int x = 0; x < SW; x++)
                    {
                        int s = 0;
                        for (int v = 0; v < 4; v++) for (int u = 0; u < 4; u++) s += big[i][(y * 4 + v + 1) * W + x * 4 + u];
                        small[i][y * SW + x] = (byte)(s / 16);
                    }
            }
        }

        // Mittlere, gedeckelte Abweichung. Der Deckel haelt bewegte Personen und Dinge klein.
        static double Cost(byte[] a, byte[] b, int w, int h, int step, double s, double dx, double dy)
        {
            double sum = 0; int n = 0, all = 0;
            for (int y = 1; y < h - 1; y += step) for (int x = 1; x < w - 1; x += step)
                {
                    all++;
                    double u = w / 2.0 + (x - w / 2.0 - dx) / s, v = h / 2.0 + (y - h / 2.0 - dy) / s;
                    if (u < 0 || v < 0 || u >= w - 1 || v >= h - 1) continue;
                    int i = (int)u, j = (int)v, o = j * w + i; double fx = u - i, fy = v - j;
                    double q = (a[o] * (1 - fx) + a[o + 1] * fx) * (1 - fy) + (a[o + w] * (1 - fx) + a[o + w + 1] * fx) * fy;
                    sum += Math.Min(25, Math.Abs(q - b[y * w + x])); n++;
                }
            if (n < all * 0.4) return 99;
            // Kleine Strafe, damit bei gleichfoermigen Flaechen keine Bewegung erfunden wird.
            return sum / n + 1.5 * (Math.Abs(dx) / w + Math.Abs(dy) / h + Math.Abs(Math.Log(s)));
        }

        // { Verbesserung 0..1, ln(Zoom), dx, dy } mit Verschiebung als Anteil der Bildgroesse
        double[] Fit(int fa, int fb)
        {
            byte[] a = big[fa], b = big[fb];
            double id = Cost(a, b, W, H, 2, 1, 0, 0);
            double[] c = { Cost(small[fa], small[fb], SW, SH, 1, 1, 0, 0), 1, 0, 0 };
            for (int k = -7; k <= 7; k++)
            {
                double s = Math.Pow(1.05, k);
                for (int dx = -16; dx <= 16; dx++) for (int dy = -9; dy <= 9; dy++)
                    {
                        double q = Cost(small[fa], small[fb], SW, SH, 1, s, dx, dy);
                        if (q < c[0]) c = new[] { q, s, dx, dy };
                    }
            }
            double[] m = { id, 1, 0, 0 };
            foreach (double[] z in new[] { new[] { 1.0, 0, 0 }, new[] { c[1], c[2] * 4, c[3] * 4 } })
                for (int k = -4; k <= 4; k++) for (int dx = -4; dx <= 4; dx++) for (int dy = -4; dy <= 4; dy++)
                        {
                            double s = z[0] * (1 + k * 0.0125), q = Cost(a, b, W, H, 3, s, z[1] + dx, z[2] + dy);
                            if (q < m[0]) m = new[] { q, s, z[1] + dx, z[2] + dy };
                        }
            return new[] { id < 0.5 ? 0 : 1 - m[0] / id, Math.Log(m[1]), m[2] / W, m[3] / H };
        }

        static double Med(IEnumerable<double> v) { var s = v.OrderBy(x => x).ToArray(); return s.Length == 0 ? 0 : (s[(s.Length - 1) / 2] + s[s.Length / 2]) / 2; }

        public class Move { public double from, to; public string kind; public double rate; public bool open; }
        class Pair { public double t; public double[] v; public double gain; }

        List<Pair> Pairs(int fa, int fb, int gap, int step)
        {
            var idx = new List<int>();
            for (int i = fa; i + gap < fb; i += step) idx.Add(i);
            var r = new Pair[idx.Count];
            double sec = gap / 8.0;
            Parallel.For(0, r.Length, k =>
            {
                double[] f = Fit(idx[k], idx[k] + gap);
                r[k] = new Pair { t = (idx[k] + gap / 2.0) / 8, gain = f[0], v = new[] { f[1] / sec * 100, f[2] / sec * 100, f[3] / sec * 100 } };
            });
            return r.ToList();
        }

        static readonly double[] Limit = { 3, 4, 5 };           // Prozent pro Sekunde: Zoom, seitlich, hoch/runter
        // Ein Zoom auf einen Punkt neben der Mitte verschiebt das Bild auch seitlich, deshalb hat er Vorrang.
        static readonly double[] Weight = { 1, 1, 1 };
        static readonly string[,] Names = { { "zoom_out", "zoom_in" }, { "pan_right", "pan_left" }, { "tilt_down", "tilt_up" } };

        // Gemeinsame Bewegung einer Gruppe von Paaren, null wenn uneinheitlich
        static Move Common(List<Pair> p, double gain, double factor)
        {
            if (p.Count == 0 || Med(p.Select(x => x.gain)) < gain) return null;
            Move best = null; double score = 0;
            for (int k = 0; k < 3; k++)
            {
                int kk = k;
                double m = Med(p.Select(x => x.v[kk]));
                if (Math.Abs(m) < Limit[k] * factor) continue;
                int same = p.Count(x => Math.Sign(x.v[kk]) == Math.Sign(m) && Math.Abs(x.v[kk]) > Limit[kk] * factor / 2);
                if (same < p.Count * 0.75) continue;
                if (Math.Abs(m) * Weight[k] > score) { score = Math.Abs(m) * Weight[k]; best = new Move { kind = Names[k, m > 0 ? 1 : 0], rate = Math.Round(Math.Abs(m), 1) }; }
            }
            return best;
        }

        public List<Move> Classify(int fa, int fb)
        {
            double a = fa / 8.0, b = fb / 8.0;
            int n = fb - fa;
            if (n < 4) return new List<Move> { new Move { from = a, to = b, kind = "unknown" } };
            var slow = Pairs(fa, fb, Math.Min(8, n / 2), 2);
            var fast = Pairs(fa, fb, 2, 2);
            Move m = Common(slow, 0.1, 1) ?? Common(fast, 0.15, 4);
            if (m != null) { m.from = a; m.to = b; return new List<Move> { m }; }

            // Uneinheitlich: in Teilstuecke von etwa einer Sekunde zerlegen und gleiche Nachbarn verbinden
            var parts = new List<Move>();
            if (n >= 16)
            {
                int k = n / 8;
                for (int i = 0; i < k; i++)
                {
                    double t0 = a + (b - a) * i / k, t1 = a + (b - a) * (i + 1) / k;
                    var fs = fast.Where(x => x.t >= t0 && x.t < t1).ToList();
                    var ss = slow.Where(x => x.t >= t0 && x.t < t1).ToList();
                    Move q = Common(fs, 0.15, 3) ?? Common(ss, 0.12, 1.3) ?? new Move { kind = "static" };
                    if (parts.Count > 0 && parts.Last().kind == q.kind) { parts.Last().to = t1; parts.Last().rate = Math.Max(parts.Last().rate, q.rate); }
                    else { q.from = t0; q.to = t1; parts.Add(q); }
                }
                if (parts.Count > 4 || parts.All(x => x.kind == "static")) parts.Clear();
            }
            if (parts.Count > 0) return parts;
            bool shaky = Med(fast.Select(x => x.gain)) > 0.12 && Med(fast.Select(x => Math.Abs(x.v[1]) + Math.Abs(x.v[2]))) > 4;
            return new List<Move> { new Move { from = a, to = b, kind = shaky ? "shake" : "static" } };
        }
    }
}
