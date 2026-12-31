// Nolagi.exe - письмо автору: точный текст до отправки, разовый номер вместо постоянного, хранение при сбое сервера. C# 5.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Pckit
{
    /// Одно обращение: письмо и, если человек приложил, отчёт о компьютере. Отправляется ровно то, что показано.
    public sealed class ReportDraft
    {
        public string Text = "", Nick = "";
        public Dictionary<string, object> Report;                      // null — письмо без отчёта
        public bool Programs = true, WithNick = true, WithText = true;
        // номера создаются один раз: повторная отправка того же обращения не создаёт на сервере копию
        public string ClientId = Guid.NewGuid().ToString("N"), DiagRequest = Guid.NewGuid().ToString("N"), TextRequest = Guid.NewGuid().ToString("N");
        public int DiagId, TextId;

        static readonly string[] ProgramLists = { "topMemory", "known", "startup" };

        static IEnumerable<string> Strings(object v)
        {
            var en = v as IEnumerable;
            return en == null || v is string || v is IDictionary ? Enumerable.Empty<string>() : en.Cast<object>().OfType<string>();
        }

        static void AddNames(HashSet<string> names, string text, string pattern)
        {
            var m = Regex.Match(text ?? "", pattern);
            string n = (m.Success ? m.Groups[1].Value : text ?? "").Trim();
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            if (n.Length >= 3) names.Add(n);
        }

        /// Копия отчёта без списков программ. Их имена убираются и из остальных строк: подсказок, находок, сообщений Windows.
        public static Dictionary<string, object> WithoutPrograms(Dictionary<string, object> report)
        {
            var copy = J.Parse(J.Write(report));
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var system = J.O(copy, "system");
            if (system != null)
                foreach (string k in ProgramLists)
                {
                    foreach (string s in Strings(J.Get(system, k))) AddNames(names, s, k == "topMemory" ? @"^(.+?) \d+ МБ$" : @"^(.+)$");
                    system.Remove(k);
                }
            foreach (var e in J.A(copy, "events"))
            {
                object apps = J.Get(e, "apps");
                foreach (string s in apps is string ? Regex.Split((string)apps, @"[,;]") : Strings(apps).ToArray()) AddNames(names, Regex.Replace(s, @"\s*[×x(]\s*\d+\)?\s*$", ""), @"^(.+)$");
                e.Remove("apps");
            }
            return (Dictionary<string, object>)Scrub(copy, names.OrderByDescending(n => n.Length).ToList());
        }

        static object Scrub(object v, List<string> names)
        {
            var s = v as string;
            if (s != null)
            {
                foreach (string n in names) s = Regex.Replace(s, @"(?<![\p{L}\d])" + Regex.Escape(n) + @"(\.exe)?(?![\p{L}\d])", "[программа]", RegexOptions.IgnoreCase);
                return Regex.Replace(s, @"[\p{L}\d_.\-]+\.exe\b", "[программа]", RegexOptions.IgnoreCase);
            }
            var d = v as Dictionary<string, object>;
            if (d != null) { foreach (string k in d.Keys.ToList()) d[k] = Scrub(d[k], names); return d; }
            var en = v as IEnumerable;
            return en == null ? v : en.Cast<object>().Select(x => Scrub(x, names)).ToArray();
        }

        string SentText { get { return WithText ? (Text ?? "").Trim() : ""; } }

        public Dictionary<string, object> DiagBody()
        {
            return Report == null ? null : new Dictionary<string, object> {
                { "client_id", ClientId }, { "request_id", DiagRequest }, { "nick", WithNick ? Nick : "" }, { "version", App.Version }, { "note", SentText },
                { "report", Programs ? Report : WithoutPrograms(Report) } };
        }

        public Dictionary<string, object> TextBody()
        {
            if (SentText.Length == 0) return null;
            var b = new Dictionary<string, object> { { "client_id", ClientId }, { "request_id", TextRequest }, { "nick", WithNick ? Nick : "" }, { "version", App.Version }, { "text", SentText } };
            if (DiagId > 0) b["diag_id"] = DiagId;
            return b;
        }

        /// То, что уйдёт на сервер, строка в строку, только с переносами.
        public string Preview()
        {
            var parts = new List<string>();
            var text = TextBody(); var diag = DiagBody();
            if (text != null) parts.Add("Письмо\r\n" + Pretty(text, 0));
            if (diag != null) parts.Add("Отчёт о компьютере\r\n" + Pretty(diag, 0));
            return parts.Count == 0 ? "Отправлять нечего." : string.Join("\r\n\r\n", parts);
        }

        static string Pretty(object v, int depth)
        {
            string pad = new string(' ', depth * 2);
            var d = v as Dictionary<string, object>;
            if (d != null) return string.Join("\r\n", d.Select(kv => pad + kv.Key + ": " + (Nested(kv.Value) ? "\r\n" + Pretty(kv.Value, depth + 1) : One(kv.Value))));
            var en = v as IEnumerable;
            if (en != null && !(v is string)) return string.Join("\r\n", en.Cast<object>().Select(x => Nested(x) ? pad + "-\r\n" + Pretty(x, depth + 1) : pad + "- " + One(x)));
            return pad + One(v);
        }

        static bool Nested(object v) { var en = v as IEnumerable; return en != null && !(v is string) && en.Cast<object>().Any(); }
        static string One(object v) { return v == null ? "нет" : v is string ? (string)v : v is IEnumerable ? "пусто" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture); }

        public int Ticket { get { return DiagId > 0 ? DiagId : TextId; } }

        public Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object> { { "at", DateTime.Now.ToString("s") }, { "client", ClientId }, { "diagRequest", DiagRequest }, { "textRequest", TextRequest }, { "diagId", DiagId },
                { "text", SentText }, { "nick", WithNick ? Nick : "" }, { "report", Report == null ? null : Programs ? Report : WithoutPrograms(Report) } };
        }

        public static ReportDraft FromJson(Dictionary<string, object> d)
        {
            return new ReportDraft { ClientId = J.S(d, "client"), DiagRequest = J.S(d, "diagRequest"), TextRequest = J.S(d, "textRequest"), DiagId = (int)J.N(d, "diagId"), Text = J.S(d, "text"), Nick = J.S(d, "nick"), Report = J.O(d, "report") };
        }

        /// Сначала отчёт, потом письмо со ссылкой на него. post отдельно, чтобы проверять без сети.
        public void Send(Func<string, Dictionary<string, object>, Dictionary<string, object>> post)
        {
            var diag = DiagBody();
            if (diag != null && DiagId == 0) DiagId = (int)J.N(post("/api/v1/diag", diag), "id");
            var text = TextBody();
            if (text != null && TextId == 0) TextId = (int)J.N(post("/api/v1/feedback", text), "id");
        }
    }

    /// Одно неотправленное обращение. Лежит на ПК, пока человек не отправит или не удалит его.
    public static class Outbox
    {
        public static string FilePath { get { return Path.Combine(Log.Folder, "outbox.json"); } }

        public static ReportDraft Read(string path)
        {
            try { var d = File.Exists(path) ? J.Parse(File.ReadAllText(path, Encoding.UTF8)) : null; return d == null || J.S(d, "client").Length == 0 ? null : ReportDraft.FromJson(d); }
            catch { return null; }
        }

        public static bool Save(string path, ReportDraft draft)
        {
            string temp = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(temp, J.Write(draft.ToJson()), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                return true;
            }
            catch (Exception ex) { Log.Write("outbox", ex.Message); return false; }
        }

        public static void Clear(string path) { try { File.Delete(path); } catch { } }
    }

    public partial class MainWindow
    {
        /// Показывает точный текст. true — человек нажал «Отправить».
        bool PreviewReport(ReportDraft draft)
        {
            var dlg = NewDialog(640);
            var panel = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
            var head = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            head.Children.Add(T("Вот что увидит автор", 20, "Txt", FontWeights.SemiBold));
            var sub = T("Больше ничего не отправится. Номер в обращении разовый: с другими вашими письмами его не связать. Сервер, как любой сайт, видит IP-адрес.", 14, "Mut"); sub.Margin = new Thickness(0, 4, 0, 10);
            head.Children.Add(sub);
            var box = Named(new TextBox { IsReadOnly = true, Style = St("Search"), TextWrapping = TextWrapping.Wrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"), FontSize = 13, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Top, Height = Math.Max(160, Math.Min(330, SystemParameters.WorkArea.Height - 340)) }, "Текст обращения");
            Button send = null;
            Action refresh = () => { box.Text = draft.Preview(); if (send != null) send.IsEnabled = draft.DiagBody() != null || draft.TextBody() != null; };
            var picks = new WrapPanel();
            Action<string, bool, Action<bool>> pick = (text, on, set) =>
            {
                var c = Named(new CheckBox { Style = St("Chk"), IsChecked = on, Content = T(text), Margin = new Thickness(0, 0, 20, 4) }, text);
                c.Click += (s, e) => { set(c.IsChecked == true); refresh(); };
                picks.Children.Add(c);
            };
            if (draft.Report != null) pick("Названия программ", draft.Programs, on => draft.Programs = on);
            if (draft.Nick.Length > 0) pick("Ник", draft.WithNick, on => draft.WithNick = on);
            if (draft.Report != null && draft.Text.Trim().Length > 0) pick("Моё сообщение", draft.WithText, on => draft.WithText = on);
            if (picks.Children.Count > 0) head.Children.Add(picks);
            DockPanel.SetDock(head, Dock.Top); panel.Children.Add(head);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = Btn("Не отправлять"); cancel.IsCancel = true; cancel.Margin = new Thickness(0, 0, 8, 0);
            send = Btn("Отправить", "Primary"); send.MinWidth = 120; send.Click += (s, e) => dlg.DialogResult = true;
            row.Children.Add(cancel); row.Children.Add(send);
            DockPanel.SetDock(row, Dock.Bottom); panel.Children.Add(row);
            panel.Children.Add(box);
            refresh();
            dlg.Content = panel;
            return dlg.ShowDialog() == true;
        }

        /// Отправляет обращение. Не получилось — сохраняет на ПК. Возвращает текст для человека; ok — отправлено.
        async Task<Tuple<bool, string>> SendDraft(ReportDraft draft)
        {
            try
            {
                await Telemetry.Deliver(draft);
                Outbox.Clear(Outbox.FilePath);
                return Tuple.Create(true, "Отправлено." + (draft.Ticket > 0 ? " Номер обращения: " + draft.Ticket + ". Запишите его, если захотите что-то добавить." : " Спасибо!"));
            }
            catch (Exception ex)
            {
                Log.Write("report", ex.Message);
                return Tuple.Create(false, Outbox.Save(Outbox.FilePath, draft) ? "Сервер не ответил. Обращение сохранено на этом компьютере, отправить можно позже здесь же. Повтор не создаст копию."
                    : "Сервер не ответил, а сохранить обращение не получилось. Скопируйте текст и попробуйте позже.");
            }
        }

        Border OutboxCard()
        {
            var draft = Outbox.Read(Outbox.FilePath);
            if (draft == null) return null;
            var tools = new StackPanel { Orientation = Orientation.Horizontal };
            var status = T("Сервер тогда не ответил." + (draft.Report != null ? " Внутри письмо и отчёт о компьютере." : ""), 13, "Mut");
            var send = Btn("Посмотреть и отправить"); send.Margin = new Thickness(0, 0, 8, 0);
            send.Click += async (s, e) =>
            {
                if (!PreviewReport(draft)) return;
                tools.IsEnabled = false; status.Text = "Отправляем…";
                var r = await SendDraft(draft);
                if (r.Item1) { Tell("Отправлено", r.Item2); ShowFeedback(); return; }
                tools.IsEnabled = true; status.Text = r.Item2;
            };
            var drop = Btn("Удалить"); drop.Click += (s, e) => { if (Ask("Удалить неотправленное обращение?", "Текст и отчёт сотрутся с этого компьютера.", "Удалить")) { Outbox.Clear(Outbox.FilePath); ShowFeedback(); } };
            tools.Children.Add(send); tools.Children.Add(drop);
            var g = Row("Обращение ждёт отправки", null, tools);
            ((StackPanel)g.Children[0]).Children.Add(status);
            var c = Card(g, new Thickness(20, 16, 20, 16)); c.Margin = new Thickness(0, 0, 0, 14);
            return c;
        }
    }
}
