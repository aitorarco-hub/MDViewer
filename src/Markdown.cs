using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace MDViewer
{
    /// <summary>Conversor de Markdown (estilo GitHub) a HTML, sin dependencias.</summary>
    public class Markdown
    {
        const int MaxDepth = 40;

        // El control de Internet Explorer ignora los clics en enlaces file:, así que los
        // archivos locales se enlazan con esta dirección ficticia, que MainForm intercepta.
        public const string LocalLink = "https://mdviewer.invalid/?";

        static readonly Regex Fence = new Regex(@"^( {0,3})(`{3,}|~{3,})\s*([^`]*)$");
        static readonly Regex Heading = new Regex(@"^ {0,3}(#{1,6})(?:\s+(.*?))??(?:\s+#+)?\s*$");
        static readonly Regex Rule = new Regex(@"^ {0,3}([-*_])(?:\s*\1){2,}\s*$");
        static readonly Regex Quote = new Regex(@"^ {0,3}> ?");
        static readonly Regex Item = new Regex(@"^( *)([-*+]|\d{1,9}[.)])( +|$)(.*)$");
        static readonly Regex TableSep = new Regex(@"^ {0,3}\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$");
        static readonly Regex Setext = new Regex(@"^ {0,3}(=+|-+)\s*$");
        static readonly Regex RefDef = new Regex(@"^ {0,3}\[([^\]^][^\]]*)\]:\s*(<[^>]*>|\S+)(?:\s+[""'(].*[""')])?\s*$");
        static readonly Regex HtmlBlock = new Regex(@"^ {0,3}</?(div|p|details|summary|center|table|thead|tbody|tr|td|th|ul|ol|li|h[1-6]|blockquote|pre|hr|section|picture)\b", RegexOptions.IgnoreCase);
        static readonly Regex Tag = new Regex(@"\G<(/?)([a-zA-Z][a-zA-Z0-9]*)((?:\s+[^<>]*)?)\s*/?>");
        static readonly Regex AutoLink = new Regex(@"\G<((?:https?://|mailto:)[^\s<>]+|[\w.+-]+@[\w-]+(?:\.[\w-]+)+)>");
        static readonly Regex BareUrl = new Regex(@"\G(?:https?://|www\.)[^\s<]+", RegexOptions.IgnoreCase);
        static readonly Regex Entity = new Regex(@"\G&(?:#\d{1,7}|#[xX][0-9a-fA-F]{1,6}|[a-zA-Z][a-zA-Z0-9]{1,31});");
        static readonly Regex Scheme = new Regex(@"^[a-zA-Z][a-zA-Z0-9+.\-]+:");

        // HTML incrustado permitido. Se emite sin atributos; el resto se muestra como texto.
        static readonly HashSet<string> SafeTags = new HashSet<string>(
            ("b strong i em u s del ins sub sup kbd br hr code pre mark small p div span center details summary " +
             "table thead tbody tr td th ul ol li h1 h2 h3 h4 h5 h6 blockquote section picture").Split(' '));

        readonly string baseDir;
        readonly Dictionary<string, string> refs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, int> slugs = new Dictionary<string, int>();

        Markdown(string baseDir) { this.baseDir = baseDir; }

        public static string ToHtml(string text, string baseDir)
        {
            var md = new Markdown(baseDir);
            var o = new StringBuilder();
            var lines = new List<string>();
            foreach (string l in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n')) lines.Add(Untab(l));

            // Cabecera YAML: se muestra como bloque de código.
            if (lines[0].TrimEnd() == "---")
            {
                int end = lines.FindIndex(1, l => l.TrimEnd() == "---");
                if (end > 1 && lines[1].Contains(":"))
                {
                    o.Append("<pre><code>").Append(Esc(string.Join("\n", lines.GetRange(1, end - 1)))).Append("</code></pre>\n");
                    lines.RemoveRange(0, end + 1);
                }
            }
            md.Blocks(md.TakeRefs(lines), o, false, 0);
            return o.ToString();
        }

        // ---------- Bloques ----------

        static string Untab(string s)
        {
            int col = 0, i = 0;
            for (; i < s.Length && (s[i] == ' ' || s[i] == '\t'); i++) col += s[i] == '\t' ? 4 - col % 4 : 1;
            return new string(' ', col) + s.Substring(i);
        }

        static int Indent(string s)
        {
            int n = 0;
            while (n < s.Length && s[n] == ' ') n++;
            return n;
        }

        static bool Blank(string s) { return s.Trim().Length == 0; }
        static string Strip(string s, int n) { return s.Substring(Math.Min(n, Indent(s))); }

        static bool ClosesFence(string line, string fence)
        {
            string t = line.Trim();
            return Indent(line) < 4 && t.Length >= fence.Length && t.Trim(fence[0]).Length == 0;
        }

        List<string> TakeRefs(List<string> lines)
        {
            var rest = new List<string>();
            string fence = null;
            foreach (string l in lines)
            {
                if (fence != null) { if (ClosesFence(l, fence)) fence = null; }
                else
                {
                    Match f = Fence.Match(l);
                    if (f.Success) fence = f.Groups[2].Value;
                    else
                    {
                        Match m = RefDef.Match(l);
                        if (m.Success)
                        {
                            string key = m.Groups[1].Value.Trim();
                            if (!refs.ContainsKey(key)) refs[key] = m.Groups[2].Value.Trim('<', '>');
                            continue;
                        }
                    }
                }
                rest.Add(l);
            }
            return rest;
        }

        // ¿Puede esta línea interrumpir un párrafo?
        static bool Interrupts(string l)
        {
            if (Indent(l) > 3) return false;
            if (Fence.IsMatch(l) || Heading.IsMatch(l) || Rule.IsMatch(l) || Quote.IsMatch(l) || HtmlBlock.IsMatch(l)) return true;
            Match m = Item.Match(l);
            if (!m.Success || m.Groups[4].Length == 0) return false;
            string k = m.Groups[2].Value;
            return k.Length == 1 || k == "1." || k == "1)";
        }

        void Blocks(List<string> L, StringBuilder o, bool tight, int depth)
        {
            if (depth > MaxDepth) { o.Append(Esc(string.Join("\n", L))); return; }
            int i = 0;
            while (i < L.Count)
            {
                string l = L[i];
                if (Blank(l)) { i++; continue; }
                Match m;

                if (Indent(l) >= 4)
                {
                    var code = new List<string>();
                    while (i < L.Count && (Indent(L[i]) >= 4 || Blank(L[i]))) code.Add(Strip(L[i++], 4));
                    o.Append("<pre><code>").Append(Esc(string.Join("\n", code).TrimEnd())).Append("</code></pre>\n");
                    continue;
                }
                if ((m = Fence.Match(l)).Success)
                {
                    int ind = m.Groups[1].Length;
                    var code = new List<string>();
                    for (i++; i < L.Count && !ClosesFence(L[i], m.Groups[2].Value); i++) code.Add(Strip(L[i], ind));
                    i++;
                    o.Append("<pre><code>").Append(Esc(string.Join("\n", code))).Append("</code></pre>\n");
                    continue;
                }
                if ((m = Heading.Match(l)).Success)
                {
                    Head(o, m.Groups[1].Length, m.Groups[2].Value.Trim());
                    i++;
                    continue;
                }
                if (Rule.IsMatch(l)) { o.Append("<hr>\n"); i++; continue; }
                if (Quote.IsMatch(l))
                {
                    var q = new List<string>();
                    while (i < L.Count && !Blank(L[i]) && (Quote.IsMatch(L[i]) || !Interrupts(L[i])))
                        q.Add(Untab(Quote.Replace(L[i++], "", 1)));
                    o.Append("<blockquote>\n");
                    Blocks(q, o, false, depth + 1);
                    o.Append("</blockquote>\n");
                    continue;
                }
                if (Item.IsMatch(l)) { i = List(L, i, o, depth); continue; }
                if (i + 1 < L.Count && l.Contains("|") && TableSep.IsMatch(L[i + 1]) && Cells(l).Count == Cells(L[i + 1]).Count)
                {
                    i = Table(L, i, o);
                    continue;
                }
                if (l.TrimStart().StartsWith("<!--"))
                {
                    while (i < L.Count && !L[i].Contains("-->")) i++;
                    if (i < L.Count)
                    {
                        string after = L[i].Substring(L[i].IndexOf("-->") + 3);
                        if (Blank(after)) i++; else L[i] = after;
                    }
                    continue;
                }
                if (HtmlBlock.IsMatch(l))
                {
                    var h = new List<string>();
                    while (i < L.Count && !Blank(L[i])) h.Add(L[i++].Trim());
                    o.Append(Inline(string.Join("\n", h), false)).Append('\n');
                    continue;
                }

                var p = new List<string> { l.TrimStart() };
                int level = 0;
                for (i++; i < L.Count && !Blank(L[i]); i++)
                {
                    if ((m = Setext.Match(L[i])).Success) { level = m.Groups[1].Value[0] == '=' ? 1 : 2; i++; break; }
                    if (Interrupts(L[i])) break;
                    p.Add(L[i].TrimStart());
                }
                string body = string.Join("\n", p).TrimEnd();
                if (level > 0) Head(o, level, body);
                else if (tight) o.Append(Inline(body, false)).Append('\n');
                else o.Append("<p>").Append(Inline(body, false)).Append("</p>\n");
            }
        }

        void Head(StringBuilder o, int level, string text)
        {
            string html = Inline(text, false);
            string plain = WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", ""));
            string slug = Regex.Replace(plain.Trim().ToLowerInvariant(), @"[^\w\- ]", "").Replace(' ', '-');
            int n;
            if (slugs.TryGetValue(slug, out n)) { slugs[slug] = n + 1; slug += "-" + n; }
            else slugs[slug] = 1;
            o.AppendFormat("<h{0} id=\"{1}\">{2}</h{0}>\n", level, Esc(slug), html);
        }

        int List(List<string> L, int i, StringBuilder o, int depth)
        {
            Match first = Item.Match(L[i]);
            string mark = first.Groups[2].Value;
            char kind = mark[mark.Length - 1];
            bool ordered = mark.Length > 1;
            var items = new List<List<string>>();
            bool loose = false;

            while (i < L.Count)
            {
                Match m = Item.Match(L[i]);
                if (!m.Success || Indent(L[i]) > 3 || Rule.IsMatch(L[i])) break;
                string k = m.Groups[2].Value;
                if (k[k.Length - 1] != kind) break;

                int markIndent = m.Groups[1].Length, spaces = m.Groups[3].Length;
                if (spaces == 0 || spaces > 4) spaces = 1;
                int content = markIndent + k.Length + spaces;
                var item = new List<string> { L[i].Length > content ? L[i].Substring(content) : "" };
                string fence = Fence.IsMatch(item[0]) ? Fence.Match(item[0]).Groups[2].Value : null;
                bool blank = false;

                for (i++; i < L.Count; i++)
                {
                    string l = L[i];
                    if (Blank(l)) { item.Add(""); blank = true; continue; }
                    int ind = Indent(l);
                    // Tolera sublistas con menos sangría de la estricta (p. ej. 2 espacios bajo "1.").
                    bool inside = ind >= content || (fence == null && ind >= markIndent + 2 && Item.IsMatch(l));
                    if (!inside && (blank || Interrupts(l) || Item.IsMatch(l))) break;
                    string s = Strip(l, content);
                    if (fence != null) { if (ClosesFence(s, fence)) fence = null; }
                    else
                    {
                        if (blank && Indent(s) == 0 && !Item.IsMatch(s)) loose = true;
                        Match f = Fence.Match(s);
                        if (f.Success) fence = f.Groups[2].Value;
                    }
                    item.Add(s);
                    blank = false;
                }
                items.Add(item);
                if (blank && i < L.Count)
                {
                    Match next = Item.Match(L[i]);
                    if (next.Success && Indent(L[i]) <= 3 && next.Groups[2].Value.EndsWith(kind.ToString())) loose = true;
                }
            }

            string tag = ordered ? "ol" : "ul";
            o.Append('<').Append(tag);
            if (ordered && mark.Substring(0, mark.Length - 1) != "1")
                o.Append(" start=\"").Append(int.Parse(mark.Substring(0, mark.Length - 1))).Append('"');
            o.Append(">\n");
            foreach (var item in items)
            {
                Match t = Regex.Match(item[0], @"^\[([ xX])\]\s+");
                if (t.Success)
                {
                    item[0] = item[0].Substring(t.Length);
                    o.Append("<li class=\"task\"><input type=\"checkbox\" disabled")
                     .Append(t.Groups[1].Value == " " ? "" : " checked").Append("> ");
                }
                else o.Append("<li>");
                Blocks(item, o, !loose, depth + 1);
                o.Append("</li>\n");
            }
            o.Append("</").Append(tag).Append(">\n");
            return i;
        }

        static List<string> Cells(string row)
        {
            row = row.Trim();
            if (row.StartsWith("|")) row = row.Substring(1);
            if (row.EndsWith("|") && !row.EndsWith("\\|")) row = row.Substring(0, row.Length - 1);
            var cells = new List<string>();
            var cur = new StringBuilder();
            for (int i = 0; i < row.Length; i++)
            {
                if (row[i] == '\\' && i + 1 < row.Length && row[i + 1] == '|') { cur.Append('|'); i++; }
                else if (row[i] == '|') { cells.Add(cur.ToString().Trim()); cur.Clear(); }
                else cur.Append(row[i]);
            }
            cells.Add(cur.ToString().Trim());
            return cells;
        }

        int Table(List<string> L, int i, StringBuilder o)
        {
            var align = new List<string>();
            foreach (string c in Cells(L[i + 1]))
            {
                bool a = c.StartsWith(":"), b = c.EndsWith(":");
                align.Add(a && b ? " align=\"center\"" : b ? " align=\"right\"" : a ? " align=\"left\"" : "");
            }
            o.Append("<table>\n<thead>");
            Row(o, Cells(L[i]), align, "th");
            o.Append("</thead>\n<tbody>");
            for (i += 2; i < L.Count && !Blank(L[i]) && !Interrupts(L[i]); i++) Row(o, Cells(L[i]), align, "td");
            o.Append("</tbody>\n</table>\n");
            return i;
        }

        void Row(StringBuilder o, List<string> cells, List<string> align, string tag)
        {
            o.Append("<tr>");
            for (int c = 0; c < align.Count; c++)
                o.Append('<').Append(tag).Append(align[c]).Append('>')
                 .Append(c < cells.Count ? Inline(cells[c], false) : "")
                 .Append("</").Append(tag).Append('>');
            o.Append("</tr>\n");
        }

        // ---------- Texto en línea ----------

        static int Run(string s, int i)
        {
            int n = i;
            while (n < s.Length && s[n] == s[i]) n++;
            return n - i;
        }

        static int CloseTicks(string s, int from, int n)
        {
            for (int j = from; j < s.Length; j++)
                if (s[j] == '`')
                {
                    int r = Run(s, j);
                    if (r == n) return j;
                    j += r - 1;
                }
            return -1;
        }

        string Inline(string s, bool inLink)
        {
            var o = new StringBuilder();
            int i = 0;
            while (i < s.Length)
            {
                char c = s[i];
                char prev = i > 0 ? s[i - 1] : ' ';
                Match m;

                if (c == '\\' && i + 1 < s.Length)
                {
                    char n = s[i + 1];
                    if (n == '\n') { o.Append("<br>\n"); i += 2; continue; }
                    if (n < 128 && (char.IsPunctuation(n) || char.IsSymbol(n))) { o.Append(Esc(n.ToString())); i += 2; continue; }
                }
                else if (c == '`')
                {
                    int n = Run(s, i), end = CloseTicks(s, i + n, n);
                    if (end < 0) { o.Append('`', n); i += n; continue; }
                    string code = s.Substring(i + n, end - i - n).Replace('\n', ' ');
                    if (code.Length > 2 && code[0] == ' ' && code[code.Length - 1] == ' ' && !Blank(code))
                        code = code.Substring(1, code.Length - 2);
                    o.Append("<code>").Append(Esc(code)).Append("</code>");
                    i = end + n;
                    continue;
                }
                else if (c == '[' || (c == '!' && i + 1 < s.Length && s[i + 1] == '['))
                {
                    int end = Link(s, i, o, inLink);
                    if (end > 0) { i = end; continue; }
                }
                else if (c == '<')
                {
                    if (string.CompareOrdinal(s, i, "<!--", 0, 4) == 0)
                    {
                        int end = s.IndexOf("-->", i + 4, StringComparison.Ordinal);
                        if (end > 0) { i = end + 3; continue; }
                    }
                    if ((m = AutoLink.Match(s, i)).Success)
                    {
                        string u = m.Groups[1].Value;
                        A(o, Scheme.IsMatch(u) ? u : "mailto:" + u, Esc(u), inLink);
                        i += m.Length;
                        continue;
                    }
                    if ((m = Tag.Match(s, i)).Success && HtmlTag(o, m)) { i += m.Length; continue; }
                }
                else if (c == '&')
                {
                    if ((m = Entity.Match(s, i)).Success) { o.Append(m.Value); i += m.Length; continue; }
                }
                else if (c == '*' || c == '_' || c == '~')
                {
                    int n = Run(s, i), end = Emphasis(s, i, n, prev, o, inLink);
                    if (end > 0) { i = end; continue; }
                    o.Append(c, n);
                    i += n;
                    continue;
                }
                else if (c == '\n')
                {
                    if (i > 1 && s[i - 1] == ' ' && s[i - 2] == ' ') o.Append("<br>");
                }
                else if ((c == 'h' || c == 'w' || c == 'H' || c == 'W') && !inLink && !char.IsLetterOrDigit(prev)
                         && (m = BareUrl.Match(s, i)).Success)
                {
                    string u = m.Value;
                    while (u.Length > 0 && (".,:;!?'\"*_~".IndexOf(u[u.Length - 1]) >= 0
                           || (u.EndsWith(")") && u.Split(')').Length > u.Split('(').Length)))
                        u = u.Substring(0, u.Length - 1);
                    if (u.Length > 4)
                    {
                        A(o, u.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + u : u, Esc(u), inLink);
                        i += u.Length;
                        continue;
                    }
                }
                o.Append(Esc(c.ToString()));
                i++;
            }
            return o.ToString();
        }

        int Emphasis(string s, int i, int n, char prev, StringBuilder o, bool inLink)
        {
            char c = s[i];
            int start = i + n;
            if (start >= s.Length || char.IsWhiteSpace(s[start]) || n > 3) return -1;
            if (c == '_' && char.IsLetterOrDigit(prev)) return -1;
            if (c == '~' && n != 2) return -1;

            for (int j = start; j < s.Length; )
            {
                if (s[j] == '\\') { j += 2; continue; }
                if (s[j] == '`')
                {
                    int t = Run(s, j), e = CloseTicks(s, j + t, t);
                    j = e < 0 ? j + t : e + t;
                    continue;
                }
                if (s[j] != c) { j++; continue; }
                int r = Run(s, j);
                bool closes = !char.IsWhiteSpace(s[j - 1])
                    && !(c == '_' && j + r < s.Length && char.IsLetterOrDigit(s[j + r]))
                    && (r == n || (r == 3 && n < 3));
                if (closes)
                {
                    int end = j + r;
                    string inner = Inline(s.Substring(start, end - n - start), inLink);
                    o.Append(c == '~' ? "<del>" : n == 1 ? "<em>" : n == 2 ? "<strong>" : "<strong><em>")
                     .Append(inner)
                     .Append(c == '~' ? "</del>" : n == 1 ? "</em>" : n == 2 ? "</strong>" : "</em></strong>");
                    return end;
                }
                j += r;
            }
            return -1;
        }

        // Enlaces e imágenes: [t](url "título"), [t][ref], [ref]. Devuelve el final o -1.
        int Link(string s, int i, StringBuilder o, bool inLink)
        {
            bool img = s[i] == '!';
            int open = img ? i + 1 : i, close = -1, level = 0;
            for (int j = open; j < s.Length; j++)
            {
                if (s[j] == '\\') j++;
                else if (s[j] == '`')
                {
                    int t = Run(s, j), e = CloseTicks(s, j + t, t);
                    j = (e < 0 ? j : e) + t - 1;
                }
                else if (s[j] == '[') level++;
                else if (s[j] == ']' && --level == 0) { close = j; break; }
            }
            if (close < 0) return -1;

            string text = s.Substring(open + 1, close - open - 1), url = null;
            int end = close + 1;
            if (end < s.Length && s[end] == '(')
            {
                int j = end + 1, par = 1;
                char quote = '\0';
                for (; j < s.Length; j++)
                {
                    char c = s[j];
                    if (c == '\\') j++;
                    else if (quote != '\0') { if (c == quote) quote = '\0'; }
                    else if (c == '"' && char.IsWhiteSpace(s[j - 1])) quote = c;
                    else if (c == '(') par++;
                    else if (c == ')' && --par == 0) break;
                }
                if (j < s.Length)
                {
                    string d = s.Substring(end + 1, j - end - 1).Trim();
                    Match a = Regex.Match(d, @"^<([^>]*)>");
                    url = a.Success ? a.Groups[1].Value : Regex.Replace(d, @"\s+(""[\s\S]*""|'[\s\S]*'|\([\s\S]*\))$", "");
                    url = Regex.Replace(url, @"\\([()_*\[\]])", "$1");
                    end = j + 1;
                }
            }
            if (url == null)
            {
                string key = text;
                Match r = new Regex(@"\G\[([^\]]*)\]").Match(s, close + 1);
                if (r.Success)
                {
                    if (r.Groups[1].Length > 0) key = r.Groups[1].Value;
                    end = close + 1 + r.Length;
                }
                if (!refs.TryGetValue(key.Trim(), out url)) return -1;
            }
            if (img) Img(o, url, text, "");
            else A(o, url, Inline(text, true), inLink);
            return end;
        }

        static string Attr(string attrs, string name)
        {
            Match m = Regex.Match(attrs, @"(?:^|\s)" + name + @"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s""'>]+))", RegexOptions.IgnoreCase);
            return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value) : "";
        }

        bool HtmlTag(StringBuilder o, Match m)
        {
            string name = m.Groups[2].Value.ToLowerInvariant(), attrs = m.Groups[3].Value;
            bool closing = m.Groups[1].Length > 0;
            if (name == "img" && !closing)
            {
                string w = Attr(attrs, "width");
                Img(o, Attr(attrs, "src"), Attr(attrs, "alt"), Regex.IsMatch(w, @"^\d+(px|%)?$") ? " width=\"" + w + "\"" : "");
                return true;
            }
            if (name == "a")
            {
                string id = Attr(attrs, "id") + Attr(attrs, "name"), href = Attr(attrs, "href");
                if (closing) o.Append("</a>");
                else o.Append("<a").Append(id == "" ? "" : " id=\"" + Esc(id) + "\"")
                      .Append(href == "" ? "" : " href=\"" + Esc(Url(href)) + "\"").Append('>');
                return true;
            }
            if (!SafeTags.Contains(name)) return false;
            string align = Attr(attrs, "align").ToLowerInvariant();
            o.Append(closing ? "</" : "<").Append(name);
            if (!closing && (align == "center" || align == "right" || align == "left")) o.Append(" align=\"").Append(align).Append('"');
            o.Append('>');
            return true;
        }

        void A(StringBuilder o, string url, string html, bool inLink)
        {
            if (inLink) { o.Append(html); return; }
            o.Append("<a href=\"").Append(Esc(Url(url))).Append("\" title=\"").Append(Esc(url)).Append("\">").Append(html).Append("</a>");
        }

        string LocalPath(string url)
        {
            if (url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return new Uri(url).LocalPath;
            return Path.GetFullPath(Path.Combine(baseDir, Uri.UnescapeDataString(url).Replace('/', '\\')));
        }

        string Url(string u)
        {
            u = u.Trim();
            if (u.StartsWith("#")) return u;
            if (Scheme.IsMatch(u) && !u.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return Regex.IsMatch(u, "^(https?|mailto):", RegexOptions.IgnoreCase) ? u : "#";
            if (u.StartsWith("//")) return "https:" + u;
            try
            {
                int h = u.IndexOf('#');
                string file = new Uri(LocalPath(h < 0 ? u : u.Substring(0, h))).AbsoluteUri + (h < 0 ? "" : u.Substring(h));
                return LocalLink + Uri.EscapeDataString(file);
            }
            catch (Exception) { return "#"; }
        }

        // Las imágenes locales se incrustan en la página como data URI.
        void Img(StringBuilder o, string url, string alt, string extra)
        {
            url = url.Trim();
            string src = null;
            if (url.StartsWith("//")) url = "https:" + url;
            if (Regex.IsMatch(url, "^(https?:|data:image/)", RegexOptions.IgnoreCase)) src = url;
            else if (url != "")
            {
                try
                {
                    string p = LocalPath(url.Split('?', '#')[0]);
                    // No contactar con servidores de red desde un documento local.
                    if (!p.StartsWith(@"\\") || baseDir.StartsWith(@"\\"))
                    {
                        string ext = Path.GetExtension(p).TrimStart('.').ToLowerInvariant();
                        string mime = ext == "svg" ? "svg+xml" : ext == "jpg" ? "jpeg" : ext == "ico" ? "x-icon" : ext;
                        src = "data:image/" + mime + ";base64," + Convert.ToBase64String(File.ReadAllBytes(p));
                    }
                }
                catch (Exception) { }
            }
            if (src == null) o.Append("<span class=\"noimg\">[imagen no disponible: ").Append(Esc(alt == "" ? url : alt)).Append("]</span>");
            else o.Append("<img src=\"").Append(Esc(src)).Append("\" alt=\"").Append(Esc(alt)).Append('"').Append(extra).Append('>');
        }

        public static string Esc(string s)
        {
            return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
        }
    }
}
