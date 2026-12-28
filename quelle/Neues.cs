// Aktuell bleiben: sucht neue Modelle, erneuert das Rechenprogramm und prüft Modelle mit festen Aufgaben.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Map = System.Collections.Generic.Dictionary<string, object>;

namespace H3
{
    public static partial class Server
    {
        // ---------- Neue Modelle ----------
        // Nur Herausgeber, die Modelle für llama.cpp gepflegt umwandeln, und nur Lizenzen, die jede Nutzung erlauben.
        static readonly string[] Makers = { "unsloth", "ggml-org" };
        static readonly object Seek = new object();
        static string NewFile() { return P("modelle-neu.json"); }
        static List<Map> NewModels() { var own = new HashSet<string>(L(Catalog(), "modelle").Concat(OwnModels()).Select(m => S(m, "id"))); return L(ReadMap(NewFile()), "modelle").Where(m => !own.Contains(S(m, "id"))).ToList(); }
        static bool SeekDue() { DateTime t; return Yes(settings, "autosuche") && !(DateTime.TryParse(S(ReadMap(NewFile()), "am"), Inv, System.Globalization.DateTimeStyles.None, out t) && DateTime.Now - t < TimeSpan.FromHours(24)); }
        static string Base(string repo) { return Regex.Replace(repo.Substring(repo.IndexOf('/') + 1), "-GGUF$", "", RegexOptions.IgnoreCase); }
        static object SeekNew()
        {
            lock (Seek)
            {
                Note("Suche nach neuen Modellen: frage bei huggingface.co die öffentliche Modellliste ab. Über deinen PC und deine Inhalte wird nichts mitgeschickt.", "Looking for new models: asking huggingface.co for its public list of models. Nothing about your PC or your content is sent along.");
                UpdateCatalog();
                var known = L(Catalog(), "modelle").Select(m => Base(S(m, "seite").Replace("https://huggingface.co/", ""))).Distinct().ToList();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var list = new List<Map>();
                try
                {
                    foreach (string a in Makers)
                        foreach (Map m in ((IEnumerable)Js.DeserializeObject(Get("https://huggingface.co/api/models?author=" + a + "&filter=gguf&pipeline_tag=image-text-to-text&sort=createdAt&direction=-1&limit=60&expand[]=createdAt&expand[]=downloads&expand[]=tags&expand[]=gguf&expand[]=sha&expand[]=gated"))).OfType<Map>())
                        {
                            string id = S(m, "id"), b = Base(id); DateTime born; Map g = m.ContainsKey("gguf") ? m["gguf"] as Map : null;
                            string lic = m.ContainsKey("tags") ? ((IEnumerable)m["tags"]).Cast<object>().Select(x => Convert.ToString(x)).FirstOrDefault(x => x.StartsWith("license:")) ?? "" : "";
                            if (g == null || !Regex.IsMatch(lic, "^license:(apache-2.0|mit)$") || !DateTime.TryParse(S(m, "createdAt"), Inv, System.Globalization.DateTimeStyles.None, out born) || (DateTime.Now - born).TotalDays > 270) continue;
                            // Zu groß für jeden Heim-PC, kaum genutzt oder für andere Aufgaben gebaut.
                            if (Dbl(g, "total", 1e15) > 60e9 || Dbl(m, "downloads", 0) < 20000 || Regex.IsMatch(b, "flux|diffusion|image|med|code|ocr|embed|rerank|research|guard|preview|-mtp$|base$", RegexOptions.IgnoreCase)) continue;
                            if (known.Any(k => b.StartsWith(k, StringComparison.OrdinalIgnoreCase)) || !seen.Add(b)) continue;
                            m["_born"] = born.ToString("yyyy-MM-dd"); m["_lic"] = lic.Substring(8); list.Add(m);
                        }
                }
                catch (Exception e)
                {
                    if (!(e is WebException || e is IOException || e is ArgumentException || e is InvalidOperationException)) throw;
                    Note("Die Suche nach neuen Modellen hat nicht geklappt. Die bisherige Liste gilt weiter.", "The search for new models did not work. The previous list stays in place."); throw new AppError("hf");
                }
                Gpu card = Card(); var res = new List<object>();
                foreach (Map m in list.OrderByDescending(x => Dbl(x, "downloads", 0)).Take(12))
                {
                    if (res.Count >= 5) break;
                    try { object o = Fit(m, card); if (o != null) res.Add(o); } catch (WebException) { } catch (IOException) { }
                }
                var old = new HashSet<string>(L(ReadMap(NewFile()), "modelle").Select(x => S(x, "id")));
                Put(NewFile(), Js.Serialize(new { am = DateTime.Now.ToString("s"), modelle = res.OrderByDescending(o => S(Js.Deserialize<Map>(Js.Serialize(o)), "erschienen")) }));
                int fresh = NewModels().Count(x => !old.Contains(S(x, "id")));
                Note("Suche fertig: " + res.Count + " passende neue Modelle, davon " + fresh + " seit der letzten Suche. Heruntergeladen wurde nichts.", "Search finished: " + res.Count + " suitable new models, " + fresh + " of them since the last search. Nothing was downloaded.");
                return new { ok = true, neu = fresh };
            }
        }
        // Sucht aus allen Größen eines Modells die beste, die auf diesen PC passt.
        static object Fit(Map m, Gpu card)
        {
            string repo = S(m, "id"), rev = S(m, "sha"); if (!Regex.IsMatch(rev, "^[0-9a-f]{40}$")) return null;
            var files = ((IEnumerable)Js.DeserializeObject(Get("https://huggingface.co/api/models/" + repo + "/tree/" + rev))).OfType<Map>().Where(x => Regex.IsMatch(S(x, "path"), @"^[\w.\-]+\.gguf$", RegexOptions.IgnoreCase) && x.ContainsKey("lfs")).ToList();
            Map eye = files.Where(x => S(x, "path").StartsWith("mmproj", StringComparison.OrdinalIgnoreCase) && !S(x, "path").Contains("F32")).OrderBy(x => S(x, "path").Contains("F16") ? 0 : 1).ThenBy(x => Dbl(x, "size", 0)).FirstOrDefault(); if (eye == null) return null;
            // Neben dem Modell liegen oft Zusatzdateien (dflash-, mtp-, dspark-). Das Modell selbst beginnt mit seinem Namen und hat eine glaubhafte Größe.
            double least = Dbl((Map)m["gguf"], "total", 0) * 0.45;
            Func<Map, string> rate = x => Rate(Gb(Dbl(x, "size", 0) + Dbl(eye, "size", 0)) + Extra, card);
            var sizes = files.Where(x => Regex.IsMatch(S(x, "path"), @"[-_.](Q4_K_M|Q5_K_M|Q6_K|Q8_0)\.gguf$", RegexOptions.IgnoreCase) && S(x, "path").StartsWith(Base(repo), StringComparison.OrdinalIgnoreCase) && Dbl(x, "size", 0) >= least).OrderBy(x => Dbl(x, "size", 0)).ToList();
            Map f = sizes.LastOrDefault(x => rate(x) == "gut") ?? sizes.FirstOrDefault(x => rate(x) == "langsam"); if (f == null) return null;
            string q = Regex.Match(S(f, "path"), @"(Q\d_\w+?)\.gguf$", RegexOptions.IgnoreCase).Groups[1].Value.ToUpperInvariant(), b = Base(repo);
            Func<Map, string, object> file = (x, art) => new { art = art, datei = S(x, "path"), url = "https://huggingface.co/" + repo + "/resolve/" + rev + "/" + S(x, "path"), bytes = Dbl(x, "size", 0), sha256 = S((Map)x["lfs"], "oid") };
            return new { id = "neu-" + Regex.Replace((b + "-" + q).ToLowerInvariant(), "[^a-z0-9.]+", "-"), name = Regex.Replace(b, "-it$", "").Replace('-', ' ') + " " + q.Replace("_K_M", "").Replace("_K", "").Replace("_0", ""), neu = true, erschienen = S(m, "_born"), nutzung = Dbl(m, "downloads", 0), lizenz = S(m, "_lic") == "mit" ? "MIT" : S(m, "_lic").Replace("apache", "Apache"), seite = "https://huggingface.co/" + repo, dateien = new[] { file(f, "modell"), file(eye, "bild") } };
        }
        // Die geprüfte Liste der App lässt sich über eine Adresse erneuern. Übernommen werden nur Modelle, nie Programme.
        static void UpdateCatalog()
        {
            string url = S(ReadMap(P("app", "katalog.json")), "aktuell"); if (!url.StartsWith("https://")) return;
            try
            {
                Map c = Js.Deserialize<Map>(Get(url)); var l = L(c, "modelle");
                if (l.Count == 0 || Dbl(c, "stand", 0) <= Dbl(Catalog(), "stand", 0) || l.Any(m => !Regex.IsMatch(S(m, "id"), @"^[a-z0-9][a-z0-9.\-]*$") || L(m, "dateien").Count != 2 || L(m, "dateien").Any(f => !S(f, "url").StartsWith("https://huggingface.co/") || !Regex.IsMatch(S(f, "datei"), @"^[\w.\-]+\.gguf$") || !Regex.IsMatch(S(f, "sha256"), "^[0-9a-f]{64}$")))) return;
                Put(P("katalog-neu.json"), Js.Serialize(new { stand = Dbl(c, "stand", 0), modelle = l }));
                Note("Die Liste der getesteten Modelle wurde erneuert.", "The list of tested models has been updated.");
            }
            catch (WebException) { } catch (ArgumentException) { } catch (InvalidOperationException) { }
        }
        static Map Catalog()
        {
            Map c = ReadMap(P("app", "katalog.json")), n = ReadMap(P("katalog-neu.json"));
            if (Dbl(n, "stand", 0) > Dbl(c, "stand", 0) && L(n, "modelle").Count > 0) { c["modelle"] = n["modelle"]; c["stand"] = n["stand"]; }
            return c;
        }
        // Wer ein neues Modell herunterlädt, behält es, auch wenn es später aus der Suche fällt.
        static void Adopt(IEnumerable<string> ids)
        {
            var add = NewModels().Where(m => ids.Contains(S(m, "id"))).ToList(); if (add.Count == 0) return;
            foreach (Map m in add) m["eigen"] = true;
            var l = OwnModels(); l.AddRange(add); SaveOwn(l);
        }

        // ---------- Rechenprogramm erneuern ----------
        // Neue Modelle brauchen oft ein neueres llama.cpp. Klappt die neue Fassung nicht, kommt die alte zurück.
        static string EngineVersion() { string f = P("programme", "llama", "version.txt"); return File.Exists(f) ? File.ReadAllText(f).Trim() : Regex.Match(S(Programs().First(p => S(p, "id") == "rechner"), "datei"), @"b\d+").Value; }
        static object NewEngine()
        {
            Note("Frage bei github.com nach der neuesten Fassung von llama.cpp.", "Asking github.com for the latest version of llama.cpp.");
            Map r = null, a = null;
            try
            {
                foreach (Map x in ((IEnumerable)Js.DeserializeObject(Get("https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=30"))).OfType<Map>())
                { a = L(x, "assets").FirstOrDefault(y => Regex.IsMatch(S(y, "name"), @"^llama-b\d+-bin-win-vulkan-x64\.zip$")); if (a != null) { r = x; break; } }
            }
            catch (WebException) { throw new AppError("netz"); }
            if (a == null || !S(a, "digest").StartsWith("sha256:") || !S(a, "browser_download_url").StartsWith("https://github.com/ggml-org/")) throw new AppError("fort");
            string tag = S(r, "tag_name"), cur = P("programme", "llama"), next = P("programme", "llama-neu"), old = P("programme", "llama-alt");
            if (tag == EngineVersion()) { Note("Das Rechenprogramm ist schon auf dem neuesten Stand (" + tag + ").", "The engine is already up to date (" + tag + ")."); return new { ok = true, aktuell = true }; }
            var j = new Fetch { id = "rechner", name = "llama.cpp " + tag, url = S(a, "browser_download_url"), bytes = (long)Dbl(a, "size", 0), sha = S(a, "digest").Substring(7), file = P("arbeit", "laden", S(a, "name")), unzip = next };
            Begin(new List<Fetch> { j }, delegate()
            {
                lock (Job)
                {
                    Unload(); File.WriteAllText(Path.Combine(next, "version.txt"), tag);
                    if (Directory.Exists(old)) Directory.Delete(old, true);
                    if (Directory.Exists(cur)) Directory.Move(cur, old); Directory.Move(next, cur);
                    string why = "";
                    try
                    {
                        if (Exec(EngineExe(), "--version", 60).Code != 0) why = "startet nicht";
                        // Mit einem Modell prüfen, das vorher schon lief.
                        else { Map m = AllModels().FirstOrDefault(x => Has(x) && Probe(S(x, "id")) is Map && Yes((Map)Probe(S(x, "id")), "sieht")); if (m != null) try { Load(S(m, "id")); } finally { Unload(); } }
                    }
                    catch (AppError e) { if (e.Message != "speicher" && e.Message != "ram") why = e.Message; }
                    if (why == "") { try { if (Directory.Exists(old)) Directory.Delete(old, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } Note("Rechenprogramm erneuert auf " + tag + ". Deine Modelle laufen damit.", "Engine updated to " + tag + ". Your models run with it."); return; }
                    Directory.Delete(cur, true); if (Directory.Exists(old)) Directory.Move(old, cur);
                    Note("Die neue Fassung " + tag + " läuft hier nicht. Die vorige ist wieder aktiv.", "The new version " + tag + " does not run here. The previous one is active again."); throw new AppError("zurueck");
                }
            });
            return new { ok = true };
        }

        // ---------- Eignungstest ----------
        // Sechs Aufgaben, wie sie beim Prompten vorkommen. Die richtigen Antworten stehen fest, deshalb sind Modelle vergleichbar.
        static string Paint(Action<Graphics> draw)
        {
            using (var b = new Bitmap(448, 448)) using (var g = Graphics.FromImage(b)) using (var ms = new MemoryStream())
            { g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias; g.Clear(Color.White); draw(g); b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return Convert.ToBase64String(ms.ToArray()); }
        }
        static double pace;
        static Map Put1(string text, string schema, params string[] pics)
        {
            var c = pics.Select(x => (object)new { type = "image_url", image_url = new { url = "data:image/png;base64," + x } }).ToList(); c.Add(new { type = "text", text = text });
            string body = Js.Serialize(new { temperature = 0, max_tokens = 400, chat_template_kwargs = new { enable_thinking = false }, messages = new[] { new { role = "user", content = c } }, response_format = new { type = "json_schema", json_schema = new { name = "a", strict = true, schema = Js.DeserializeObject(schema) } } });
            var r = Js.Deserialize<Map>(Encoding.UTF8.GetString(Talk(new MemoryStream(Encoding.UTF8.GetBytes(body)))));
            if (r.ContainsKey("timings")) pace = Math.Max(pace, Dbl((Map)r["timings"], "predicted_per_second", 0));
            Console.WriteLine("Eignungstest: " + S((Map)L(r, "choices")[0]["message"], "content"));
            try { return Js.Deserialize<Map>(S((Map)L(r, "choices")[0]["message"], "content")) ?? new Map(); } catch (ArgumentException) { return new Map(); } catch (InvalidOperationException) { return new Map(); }
        }
        static string Obj(string props) { return "{\"type\":\"object\",\"properties\":{" + props + "},\"required\":[" + string.Join(",", Regex.Matches(props, "\"(\\w+)\":\\{").Cast<Match>().Select(m => m.Groups[1].Value).Where(x => x != "items").Select(x => "\"" + x + "\"")) + "],\"additionalProperties\":false}"; }
        static string One(string name, string values) { return "\"" + name + "\":{\"type\":\"string\",\"enum\":[" + string.Join(",", values.Split(' ').Select(x => "\"" + x + "\"")) + "]}"; }
        static object Trial(string id)
        {
            Map mod = AllModels().FirstOrDefault(x => S(x, "id") == id); if (mod == null) throw new AppError("modell");
            Note("Eignungstest für " + S(mod, "name") + ": sechs kleine Aufgaben mit selbst gemalten Testbildern.", "Suitability test for " + S(mod, "name") + ": six small tasks with simple test pictures.");
            var load = Js.Deserialize<Map>(Js.Serialize(Load(id)));
            try
            {
                var w = Stopwatch.StartNew(); pace = 0; var ok = new List<bool>(); Map a;
                string two = Paint(g => { g.FillRectangle(Brushes.Blue, 40, 150, 150, 150); g.FillEllipse(Brushes.Red, 260, 150, 150, 150); });
                a = Put1("The picture shows two shapes next to each other. Name shape and colour of each.", Obj(One("left_shape", "circle square triangle") + "," + One("left_color", "red blue green yellow") + "," + One("right_shape", "circle square triangle") + "," + One("right_color", "red blue green yellow")), two);
                bool sees = S(a, "left_shape") == "square" && S(a, "left_color") == "blue" && S(a, "right_shape") == "circle" && S(a, "right_color") == "red"; ok.Add(sees); bool format = a.Count == 4;
                string dots = Paint(g => { foreach (var p in new[] { new Point(60, 60), new Point(300, 80), new Point(180, 200), new Point(70, 330), new Point(320, 320) }) g.FillEllipse(Brushes.Black, p.X, p.Y, 60, 60); });
                a = Put1("How many black dots are in the picture?", Obj("\"count\":{\"type\":\"integer\"}"), dots); ok.Add(Dbl(a, "count", 0) == 5);
                Func<int, string> ball = x => Paint(g => { g.FillRectangle(Brushes.LightGray, 0, 300, 448, 148); g.FillEllipse(Brushes.Green, x, 220, 80, 80); });
                a = Put1("These are three frames of one video in order. In which direction does the ball move, as the viewer sees it?", Obj(One("direction", "left right up down none")), ball(330), ball(180), ball(30)); ok.Add(S(a, "direction") == "left");
                string sign = Paint(g => { g.FillRectangle(Brushes.DarkBlue, 40, 140, 368, 160); using (var f = new Font("Arial", 60, FontStyle.Bold, GraphicsUnit.Pixel)) g.DrawString("HAFEN 27", f, Brushes.White, 62, 185); });
                a = Put1("Which text is on the sign?", Obj("\"text\":{\"type\":\"string\"}"), sign); ok.Add(Regex.Replace(S(a, "text").ToUpperInvariant(), @"\s", "") == "HAFEN27");
                a = Put1("Translate into English, one sentence in the present tense: Die Frau öffnet das Fenster und schaut hinaus.", Obj("\"english\":{\"type\":\"string\"}")); ok.Add(Regex.IsMatch(S(a, "english"), @"\bwoman\b.*\bopen\w*\b.*\bwindow\b.*\blook", RegexOptions.IgnoreCase));
                a = Put1("You write prompts for a video model. Idea: a fox runs through snow, then it sleeps in its den. Plan exactly 2 shots. Each shot: 2 to 3 plain English sentences in the present tense, only visible facts, no camera movement.", Obj("\"shots\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}}"));
                var sh = a.ContainsKey("shots") && a["shots"] is IEnumerable ? ((IEnumerable)a["shots"]).Cast<object>().Select(x => Convert.ToString(x)).ToList() : new List<string>(); ok.Add(sh.Count == 2 && sh.All(x => x.Length > 40 && !Regex.IsMatch(x, @"\bcamera\b", RegexOptions.IgnoreCase)) && Regex.IsMatch(sh[0], "snow", RegexOptions.IgnoreCase) && Regex.IsMatch(sh[1], "sle|den|curl", RegexOptions.IgnoreCase));
                int n = ok.Count(x => x);
                var res = new Map { { "punkte", n }, { "aufgaben", ok.ToArray() }, { "sieht", sees }, { "format", format }, { "tempo", Math.Round(pace) }, { "laden", Dbl(load, "sekunden", 0) }, { "antwort", Math.Round(w.Elapsed.TotalSeconds, 1) }, { "ganz", Yes(load, "ganz") }, { "grafik", S(load, "grafik") }, { "rechner", EngineVersion() }, { "am", DateTime.Now.ToString("yyyy-MM-dd") } };
                Directory.CreateDirectory(P("modelle")); Map all = ReadMap(P("modelle", "proben.json")); all[id] = res; Put(P("modelle", "proben.json"), Js.Serialize(all));
                Note("Eignungstest fertig: " + S(mod, "name") + " löst " + n + " von 6 Aufgaben, " + pace.ToString("0") + " Wortteile pro Sekunde.", "Suitability test finished: " + S(mod, "name") + " solves " + n + " of 6 tasks, " + pace.ToString("0", Inv) + " word pieces per second.");
                return res;
            }
            finally { Unload(); }
        }

        static bool NewsRoute(HttpListenerContext c, string p, bool post)
        {
            if (post && p == "/api/neues") { Json(c, SeekNew()); return true; }
            if (post && p == "/api/rechner/neu") { Json(c, NewEngine()); return true; }
            return false;
        }
    }
}
