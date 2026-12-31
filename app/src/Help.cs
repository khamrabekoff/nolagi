// Nolagi.exe - «Помощь»: куда идти с жалобой, частые вопросы, мифы и связь с автором. C# 5.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pckit
{
    public partial class MainWindow
    {
        void ShowHelp()
        {
            var body = new StackPanel { MaxWidth = PageWidth };

            var ask = new StackPanel();
            ask.Children.Add(T("Что случилось?", 16, "Txt", FontWeights.SemiBold));
            var row = new WrapPanel { Margin = new Thickness(0, 12, 0, 6) };
            Action<string, Action> choice = (text, act) => { var b = Go(text, act); b.Margin = new Thickness(0, 0, 8, 8); row.Children.Add(b); };
            choice("Игра дёргается", () => navMatch.IsChecked = true);
            choice("Низкий FPS", ShowForYou);
            choice("Скачет пинг", () => AskAdvisor("Скачет пинг"));
            choice("Стало хуже после изменений", () => navUndo.IsChecked = true);
            choice("Windows или игры вылетают", () => navRepair.IsChecked = true);
            ask.Children.Add(row);
            var line = new DockPanel { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
            var find = Btn("Найти ответ"); find.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(find, Dock.Right);
            var box = Named(new TextBox { Style = St("Search"), MaxLength = 180, Width = 380 }, "Ваш вопрос");
            var hint = new TextBlock { Text = "Или напишите своими словами", Foreground = Res("Mut"), IsHitTestVisible = false, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            box.TextChanged += (s, e) => hint.Visibility = box.Text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
            Action go = () => { if (box.Text.Trim().Length > 0) AskAdvisor(box.Text.Trim()); else box.Focus(); };
            find.Click += (s, e) => go();
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; go(); } };
            var field = new Grid(); field.Children.Add(box); field.Children.Add(hint);
            line.Children.Add(find); line.Children.Add(field);
            ask.Children.Add(line);
            var note = T("Ответ ищется на вашем компьютере, вопрос никуда не отправляется.", 13, "Mut"); note.Margin = new Thickness(0, 8, 0, 0);
            ask.Children.Add(note);
            var c = Card(ask, new Thickness(20, 16, 20, 16)); c.Margin = new Thickness(0, 0, 0, 14);
            body.Children.Add(c);

            var faq = new List<UIElement>
            {
                Answer("Можно ли вернуть всё как было?", "Настройки можно: перед каждым изменением Nolagi записывает прежнее значение. Откройте «Историю» и нажмите «Вернуть» или «Вернуть всё».\n\nУдалённые временные файлы и приложения вернуть нельзя, об этом предупреждаем до удаления.", "Открыть «Историю»", () => navUndo.IsChecked = true),
                Answer("Не забанят ли на FACEIT или VAC?", "Nolagi не вмешивается в процесс игры и не отключает защиту Windows: ни Защитник, ни SmartScreen, ни изоляцию ядра. Меняются обычные настройки Windows, драйвера и файлы настроек игры. За правила самих площадок мы не отвечаем: они могут измениться."),
                Answer("Как проверить, что файл Nolagi настоящий?", "Скачивайте только с nolagiapp.com или со страницы выпусков на GitHub. Рядом с файлом опубликована контрольная сумма SHA‑256. Чтобы сравнить, откройте PowerShell в папке с файлом и выполните:\n\nGet-FileHash .\\Nolagi.exe\n\nСтроки должны совпасть. Если не совпали, не запускайте файл и напишите автору. Обновления программа проверяет сама по цифровой подписи.", "Страница выпусков", () => Links.Open(Links.Releases)),
                Answer("Почему настройка не дала прироста?", "Большинство настроек меняют FPS мало или только в отдельных играх. Если компьютер и так справляется, разницы не будет, и это нормально. Проверяйте по одной настройке: три замера одной и той же сцены до и три после.", "Открыть замер FPS", () => navFps.IsChecked = true),
                Answer("Почему Windows пишет «Неизвестный издатель»?", "У Nolagi пока нет платного сертификата издателя. Это не говорит ни о вирусе, ни о его отсутствии. Проверьте контрольную сумму файла, как описано выше. Если сомневаетесь, не запускайте программу."),
            };
            if (myths.Count > 0) faq.Add(MythsAnswer());
            body.Children.Add(ListCard("Частые вопросы", faq));

            body.Children.Add(ListCard(null, new UIElement[] { Row("Не помогло?", "Напишите автору. К сообщению можно приложить отчёт о компьютере.", Go("Написать автору", () => navFeedback.IsChecked = true, "Primary")) }));
            SetPage(PageFrame("Помощь", null, Scroll(body)));
        }

        void AskAdvisor(string question) { advisorText = question; navAdvisor.IsChecked = true; }

        Expander Answer(string question, string text, string button = null, Action act = null)
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
            var t = new TextBox { Text = text, IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent, Foreground = Res("Mut"), TextWrapping = TextWrapping.Wrap, FontSize = 14, Padding = new Thickness(0) };
            Named(t, question);
            sp.Children.Add(t);   // текст можно выделить: в ответах есть команды
            if (button != null) { var b = Go(button, act); b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(2, 10, 0, 2); sp.Children.Add(b); }
            return Named(new Expander { Header = question, Content = sp }, question);
        }

        Expander MythsAnswer()
        {
            var sp = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
            sp.Children.Add(T("Эти «ускорения» не работают или вредят. Nolagi их не включает.", 14, "Mut"));
            foreach (var m in myths)
            {
                var name = T(J.S(m, "title"), 14, "Txt", FontWeights.SemiBold); name.Margin = new Thickness(0, 12, 0, 0);
                sp.Children.Add(name);
                foreach (string k in new[] { "what", "effect" }) if (J.S(m, k).Length > 0) sp.Children.Add(T(J.S(m, k), 13, "Mut"));
            }
            return Named(new Expander { Header = "Мифы об ускорении Windows", Content = sp }, "Мифы об ускорении Windows");
        }
    }
}
