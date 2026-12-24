using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows.Forms;

[assembly: AssemblyTitle("MDViewer")]
[assembly: AssemblyProduct("MDViewer")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace MDViewer
{
    class MainForm : Form, IMessageFilter
    {
        const string Page = @"<!DOCTYPE html><html><head><meta http-equiv=""X-UA-Compatible"" content=""IE=edge""><meta charset=""utf-8""><style>
body{font:16px/1.6 'Segoe UI',sans-serif;color:#1f2328;background:#fff;margin:0 auto;padding:28px 36px 60px;max-width:860px;word-wrap:break-word}
h1,h2,h3,h4,h5,h6{line-height:1.25;margin:1.5em 0 .6em;font-weight:600}
h1{font-size:2em}h2{font-size:1.5em}h1,h2{border-bottom:1px solid #d8dee4;padding-bottom:.3em}h3{font-size:1.25em}h4,h5,h6{font-size:1em}
body>:first-child{margin-top:0}
p,ul,ol,pre,table,blockquote{margin:0 0 1em}ul,ol{padding-left:2em}li ul,li ol{margin:0}li{margin:.2em 0}
li.task{list-style:none}li.task input{margin:0 .4em 0 -1.4em;vertical-align:middle}
a{color:#0969da;text-decoration:none}a:hover{text-decoration:underline}
code,pre,kbd{font-family:Consolas,monospace;font-size:.9em}
code{background:#eff1f3;padding:.15em .35em;border-radius:4px}
pre{background:#f6f8fa;padding:14px 16px;border-radius:6px;overflow:auto;line-height:1.45;word-wrap:normal}
pre code{background:none;padding:0;font-size:1em}
kbd{border:1px solid #d0d7de;border-bottom-width:2px;border-radius:4px;padding:.1em .4em;background:#f6f8fa}
blockquote{border-left:4px solid #d0d7de;color:#59636e;padding:0 1em}blockquote>:last-child{margin-bottom:0}
table{border-collapse:collapse}th,td{border:1px solid #d0d7de;padding:6px 13px}th{background:#f6f8fa}
hr{border:0;border-top:2px solid #d8dee4;margin:1.8em 0}img{max-width:100%}.noimg{color:#8b949e;font-style:italic}
@media print{body{max-width:none;padding:0}}
</style></head><body>";

        const string Welcome = @"<h1>MDViewer</h1>
<p>Arrastra aquí un archivo Markdown o <a href=""https://mdviewer.invalid/open"" title=""Ctrl+O"">abre uno</a>.</p>
<table><tr><td><kbd>Ctrl</kbd> <kbd>O</kbd></td><td>Abrir</td></tr>
<tr><td><kbd>F5</kbd></td><td>Recargar (también se recarga solo al guardar)</td></tr>
<tr><td><kbd>Ctrl</kbd> <kbd>F</kbd></td><td>Buscar</td></tr>
<tr><td><kbd>Ctrl</kbd> <kbd>P</kbd></td><td>Imprimir</td></tr>
<tr><td><kbd>Ctrl</kbd> <kbd>+</kbd> / <kbd>-</kbd> / <kbd>0</kbd></td><td>Zoom</td></tr>
<tr><td><kbd>Alt</kbd> <kbd>←</kbd></td><td>Volver al documento anterior</td></tr></table>";

        readonly WebBrowser web = new WebBrowser();
        readonly Timer timer = new Timer { Interval = 1000 };
        readonly Stack<string> history = new Stack<string>();
        readonly int baseZoom;
        int zoom;
        string file, anchor;
        DateTime stamp;
        int scroll;

        public MainForm(string path)
        {
            Text = "MDViewer";
            using (Stream ico = Assembly.GetExecutingAssembly().GetManifestResourceStream("MDViewer.ico")) Icon = new Icon(ico);
            using (Graphics g = CreateGraphics()) baseZoom = zoom = (int)(g.DpiX * 100 / 96);
            Rectangle area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(area.Width, 1000 * baseZoom / 100), Math.Min(area.Height, 800 * baseZoom / 100));
            StartPosition = FormStartPosition.CenterScreen;

            web.Dock = DockStyle.Fill;
            web.ScriptErrorsSuppressed = true;
            web.IsWebBrowserContextMenuEnabled = false;
            web.Navigating += OnNavigating;
            web.NewWindow += (s, e) => e.Cancel = true;
            web.DocumentCompleted += OnLoaded;
            Controls.Add(web);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Abrir…", null, (s, e) => Ask());
            menu.Items.Add("Recargar", null, (s, e) => Reload());
            menu.Items.Add("Volver", null, (s, e) => Back());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Copiar", null, (s, e) => web.Document.ExecCommand("Copy", false, null));
            menu.Items.Add("Seleccionar todo", null, (s, e) => web.Document.ExecCommand("SelectAll", false, null));
            menu.Items.Add("Imprimir…", null, (s, e) => web.ShowPrintDialog());
            web.ContextMenuStrip = menu;

            timer.Tick += (s, e) => { if (file != null && File.Exists(file) && File.GetLastWriteTimeUtc(file) != stamp) Reload(); };
            timer.Start();
            Application.AddMessageFilter(this);

            if (path == null) web.DocumentText = Page + Welcome;
            else Open(path, null);
        }

        // El navegador se queda con el foco, así que los atajos se capturan antes de que le lleguen.
        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != 0x100 && m.Msg != 0x104) return false; // WM_KEYDOWN, WM_SYSKEYDOWN
            switch ((Keys)(int)m.WParam.ToInt64() | ModifierKeys)
            {
                case Keys.Control | Keys.O: Ask(); return true;
                case Keys.Control | Keys.R:
                case Keys.F5: Reload(); return true;
                case Keys.Alt | Keys.Left: Back(); return true;
                case Keys.Control | Keys.P: web.ShowPrintDialog(); return true;
                case Keys.Control | Keys.Add:
                case Keys.Control | Keys.Shift | Keys.Oemplus:
                case Keys.Control | Keys.Oemplus: Zoom(Math.Min(500, zoom + 10)); return true;
                case Keys.Control | Keys.Subtract:
                case Keys.Control | Keys.OemMinus: Zoom(Math.Max(30, zoom - 10)); return true;
                case Keys.Control | Keys.NumPad0:
                case Keys.Control | Keys.D0: Zoom(baseZoom); return true;
                case Keys.Control | Keys.N: // atajos propios de Internet Explorer
                case Keys.Control | Keys.L: return true;
            }
            return false;
        }

        void Zoom(int percent)
        {
            zoom = percent;
            try
            {
                // OLECMDID_OPTICAL_ZOOM = 63, OLECMDEXECOPT_DONTPROMPTUSER = 2
                object ax = web.ActiveXInstance;
                ax.GetType().InvokeMember("ExecWB", BindingFlags.InvokeMethod, null, ax, new object[] { 63, 2, percent, IntPtr.Zero });
            }
            catch (Exception) { }
        }

        void Ask()
        {
            using (var d = new OpenFileDialog { Filter = "Markdown|*.md;*.markdown;*.mdown;*.mkd;*.txt|Todos los archivos|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) Open(d.FileName, null);
        }

        void Open(string path, string fragment)
        {
            string old = file;
            try { path = Path.GetFullPath(path); }
            catch (Exception ex) { Error(ex); return; }
            if (!Render(path, fragment, 0)) return;
            if (old != null && !old.Equals(path, StringComparison.OrdinalIgnoreCase)) history.Push(old);
        }

        void Back() { if (history.Count > 0) Render(history.Pop(), null, 0); }

        void Reload()
        {
            if (file == null) return;
            int top = 0;
            try { top = web.Document.GetElementsByTagName("html")[0].ScrollTop; } catch (Exception) { }
            Render(file, null, top);
        }

        bool Render(string path, string fragment, int top)
        {
            try
            {
                DateTime time = File.GetLastWriteTimeUtc(path);
                string html = Markdown.ToHtml(ReadText(path), Path.GetDirectoryName(path));
                file = path;
                stamp = time;
                anchor = fragment;
                scroll = top;
                Text = Path.GetFileName(path) + " - MDViewer";
                web.DocumentText = Page + html + "</body></html>";
                return true;
            }
            catch (IOException ex)
            {
                // Al recargar, el editor puede tener el archivo bloqueado un instante: se reintenta con el temporizador.
                if (path != file) Error(ex);
            }
            catch (Exception ex)
            {
                stamp = File.GetLastWriteTimeUtc(path);
                Error(ex);
            }
            return false;
        }

        void Error(Exception ex) { MessageBox.Show(ex.Message, "MDViewer", MessageBoxButtons.OK, MessageBoxIcon.Warning); }

        static string ReadText(string path)
        {
            byte[] data;
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var m = new MemoryStream()) { f.CopyTo(m); data = m.ToArray(); }
            try
            {
                using (var r = new StreamReader(new MemoryStream(data), new UTF8Encoding(false, true), true)) return r.ReadToEnd();
            }
            catch (DecoderFallbackException) { return Encoding.Default.GetString(data); } // ANSI antiguo
        }

        void OnLoaded(object sender, WebBrowserDocumentCompletedEventArgs e)
        {
            Zoom(zoom);
            if (anchor != null) GoTo(anchor);
            else if (scroll > 0) web.Document.Window.ScrollTo(0, scroll);
            anchor = null;
            scroll = 0;
            web.Focus();
        }

        void GoTo(string fragment)
        {
            string id = Uri.UnescapeDataString(fragment.TrimStart('#'));
            if (id == "") return;
            HtmlElement el = web.Document.GetElementById(id) ?? web.Document.GetElementById(id.ToLowerInvariant());
            if (el != null) el.ScrollIntoView(true);
        }

        // Todo clic en un enlace (y todo archivo soltado en la ventana) pasa por aquí.
        void OnNavigating(object sender, WebBrowserNavigatingEventArgs e)
        {
            Uri u = e.Url;
            if (u.Scheme == "about" && u.Fragment == "") return;
            e.Cancel = true;
            // Fuera del evento, para no abrir diálogos ni cambiar la página en mitad de la navegación.
            BeginInvoke((Action)(() => Follow(u)));
        }

        void Follow(Uri u)
        {
            try
            {
                if (u.Scheme == "about") GoTo(u.Fragment);
                else if (u.Host == "mdviewer.invalid")
                {
                    if (u.Query.Length > 1) Follow(new Uri(Uri.UnescapeDataString(u.Query.Substring(1))));
                    else Ask();
                }
                else if (u.IsFile)
                {
                    string ext = Path.GetExtension(u.LocalPath).ToLowerInvariant();
                    if (Array.IndexOf(new[] { ".md", ".markdown", ".mdown", ".mkd", ".txt" }, ext) >= 0)
                        Open(u.LocalPath, u.Fragment == "" ? null : u.Fragment);
                    // Los demás archivos se señalan en el Explorador; nunca se ejecutan desde un documento.
                    else Process.Start("explorer.exe", "/select,\"" + u.LocalPath + "\"");
                }
                else if (u.Scheme == "http" || u.Scheme == "https" || u.Scheme == "mailto") Process.Start(u.AbsoluteUri);
            }
            catch (Exception ex) { Error(ex); }
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args.Length > 0 ? args[0] : null));
        }
    }
}
