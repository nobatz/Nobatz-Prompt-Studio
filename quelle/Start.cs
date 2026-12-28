// Einstieg: prüft, ob die App vollständig entpackt ist und schreiben darf, und startet dann den Server.
using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

[assembly: AssemblyTitle("Nobatz Prompt Studio")]
[assembly: AssemblyProduct("Nobatz Prompt Studio")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

static class Start
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBox(IntPtr w, string text, string title, uint kind);
    static void Stop(string t) { MessageBox(IntPtr.Zero, t, H3.Server.Title, 0x30); }

    [STAThread]
    static void Main(string[] a)
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        if (!File.Exists(Path.Combine(root, "app", "prompt.html")))
        { Stop("Bitte entpacke zuerst die ganze Zip-Datei: Rechtsklick darauf, „Alle extrahieren“. Starte die App dann aus dem neuen Ordner.\n\nPlease unpack the whole zip file first: right-click it and choose “Extract All”. Then start the app from the new folder."); return; }
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "arbeit"));
            string probe = Path.Combine(root, "arbeit", "probe.tmp"); File.WriteAllText(probe, "x"); File.Delete(probe);
        }
        catch (Exception)
        { Stop("In diesen Ordner darf die App nicht schreiben. Verschiebe sie zum Beispiel nach „Dokumente“.\n\nThe app may not write to this folder. Move it to “Documents”, for example."); return; }
        // Technische Meldungen für die Fehlersuche. Die Datei bleibt auf dem PC und wird bei jedem Start neu begonnen.
        try { Console.SetOut(new StreamWriter(new FileStream(Path.Combine(root, "arbeit", "technik.txt"), FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(true)) { AutoFlush = true }); } catch (IOException) { }
        H3.Server.Run(root, !(a.Length > 0 && a[0] == "ohne-browser"));
    }
}
