// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// «Частые вопросы» на Главной.
public partial class MainWindow
{
    // ---------- частые вопросы на главной ----------
    private static readonly (string Q, string Preview, string A)[] Faq =
    {
        ("Что именно меняет «Мастер настройки»?",
         "Только то, что ты сам отметил. До кнопки «Начать настройку» ничего не трогаем.",
         "Только пункты, которые ты отметил на шагах. Пока не нажмёшь «Начать настройку», система не меняется. Личные файлы и игры не трогаются, встроенные приложения удаляются только если ты сам их выбрал."),
        ("Какой режим выбрать?",
         "«Обычный» подойдёт почти всем, «Игровой» добавит игровой режим Windows и оптимизацию оконных игр, если она доступна.",
         "«Обычный» ставит безопасный набор без смены схемы питания и гибернации. «Игровой» добавляет игровой режим Windows и оптимизацию оконных игр. «Свой набор» даёт настроить пункты вручную и сохранить их в файл. Ручной выбор программ сохраняется при смене режима."),
        ("Как откатить изменения?",
         "В «Инструменты» → «Откат изменений». Очистку файлов и удаление программ не вернуть.",
         "Открой «Инструменты» → «Откат изменений», выбери запись, нажми «Вернуть как было» и перезагрузи ПК. Откат работает для настроек, служб и автозагрузки. Очистку файлов и удаление приложений он не отменит."),
        ("Почему галочка не срабатывает сразу?",
         "Она показывает текущее состояние. Чтобы сохранить, жми «Применить».",
         "В «Автозагрузке», «Настройках Windows» и «Контекстном меню» галочка показывает, что включено сейчас. Поменяй нужное и нажми «Применить». Число в скобках показывает, сколько правок в очереди, «Сбросить» вернёт всё как было."),
        ("Игра не запускается и просит «.dll»",
         "Зайди в «Программы» → «Компоненты и DLL» и проверь, чего не хватает.",
         "Открой «Программы» → «Компоненты и DLL»: там есть проверка ошибок DLL (например, MSVCP140.dll или d3dx9_43.dll). Она подскажет, какой пакет Visual C++, DirectX или .NET нужно поставить."),
        ("Как понять, почему тормозит ПК?",
         "Нажми «Почему тормозит» в «Обзоре» (только смотрит, ничего не меняет).",
         "В «Обзоре» нажми «Почему тормозит» (или «Проверить»): Merno покажет память, кэш, топ программ по нагрузке, свободное место и автозагрузку. Диагностика ничего не меняет. Кэш в памяти это нормально: Windows сама отдаст его программам, когда понадобится."),
        ("Как ограничить скорость скачивания?",
         "Лимит задаётся в Мбит/с в разделе «Настройки».",
         "В «Настройках» можно задать лимит в Мбит/с (примерно 1 МБ/с на каждые 8 Мбит/с). Он работает для обновлений Windows, Microsoft Store, совместимых загрузок winget и самого Merno. На уже идущие загрузки и другие программы не влияет."),
        ("Не конфликтует ли Merno с античитами?",
         "Файлы игр и античитов не трогаем, но службы защиты лучше не выключать.",
         "Merno не лезет в файлы игр и античитов (FACEIT, Vanguard, EAC) и не отключает их службы сам. Стопроцентной гарантии на любую защиту дать нельзя, поэтому службы античитов в «Автозагрузке» лучше не трогать."),
        ("Станет ли больше FPS в играх?",
         "Чудес не будет: всё упирается в видеокарту, процессор и настройки игры.",
         "Пара настроек может чуть сгладить работу системы, но заметного роста кадров они не дадут. FPS в основном зависит от железа и настроек самой игры."),
        ("Зачем Merno права администратора при запуске?",
         "Они нужны для правок реестра, служб, драйверов и обновлений.",
         "Merno сразу просит права администратора один раз на старте, чтобы не дёргать запрос на каждое действие. Обычные пользовательские файлы, ссылки и удаляторы всё равно открываются без прав админа."),
    };

    // Ссылка в каждом ответе прямо на нужную функцию (по порядку вопросов в Faq; null ссылка не нужна).
    // Page как в ShowPageByName, Target x:Name элемента, который подсветить. Особые: "tour" обучение, "uri:…" открыть адрес.
    private static readonly (string? Text, string? Page, string? Target)[] FaqLinks =
    {
        ("Открыть «Мастер настройки»", "PageFirstRun", null),
        ("Открыть «Мастер настройки»", "PageFirstRun", null),
        ("Открыть «Откат изменений»", "PageRollback", "BakList"),
        ("Открыть «Автозагрузку»", "PageStartup", "StartList"),
        ("Открыть «Компоненты и DLL»", "PageRuntime", null),
        ("Открыть «Обзор»", "PageHome", "BtnWhySlow"),
        ("Открыть «Настройки»", "PageSettings", "RowNetLimit"),
        (null, null, null),
        (null, null, null),
        (null, null, null),
    };

    private void OpenFeature(string page, string? target)
    {
        if (page == "tour") { StartTour(); return; }
        if (page.StartsWith("uri:")) { Sh.Open(page[4..]); return; }
        try { ShowPageByName(page); } catch (Exception ex) { Log.Warn("Переход: " + ex.Message); return; }
        if (string.IsNullOrEmpty(target)) return;
        string? hint = target switch
        {
            "BakList" => "Выбери запись и нажми «Вернуть как было».",
            "BtnSysRestore" => "В окне восстановления Windows выбери точку, созданную до проблемы.",
            "StartList" => "Сними галочки у лишних программ и нажми «Применить». Они перестанут запускаться вместе с Windows.",
            "SetPanelMain" => "Карточка «Перенос» находится справа.",
            "SetAutoUpdate" => "Включи проверку обновлений. Для ручной проверки нажми «Проверить обновления» справа.",
            "DrvCardGpu" => "Здесь сведения о видеокарте и драйверах. Кнопка загрузки откроет страницу производителя или поиск в интернете.",
            "CleanList" => "Отметь нужные категории и нажми «Очистить».",
            "SetAdvanced" => "Чтобы открыть ручные настройки, поставь галочку и подтверди.",
            "AppsList" => "Выбери программу и нажми «Установить». Галочки слева позволяют выбрать несколько сразу.",
            _ => null
        };
        // некоторые разделы строятся в фоне (драйверы, программы) — ждём нужный элемент до 10 секунд,
        // иначе подсказка «где исправить» молча не появится
        _featureHighlightTimer?.Stop();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _featureHighlightTimer = timer;
        int tries = 0;
        timer.Tick += (_, _) =>
        {
            try
            {
                if (_isClosed) { timer.Stop(); return; }
                if (FindName(target) is FrameworkElement el && el.IsVisible)
                {
                    timer.Stop();
                    el.BringIntoView();
                    Highlight(el, hint);
                }
                else if (++tries >= 33) timer.Stop();
            }
            catch { timer.Stop(); }
        };
        timer.Start();
    }

    private System.Windows.Threading.DispatcherTimer? _featureHighlightTimer;

    /// <summary>Частые вопросы — страница «Частые вопросы» (PageHelp), над подробной инструкцией.</summary>
    private bool _faqWired;
    private StackPanel? _faqStack;
    private void BuildFaq()
    {
        FaqBox.Children.Clear();
        var surface = MakeGroupedSurface(out var stack, new Thickness(0));
        _faqStack = stack;
        if (!_faqWired)
        {
            _faqWired = true;
            FaqFilter.TextChanged += (_, _) =>
            {
                if (_faqStack == null) return;
                ApplyFilter(FaqFilter, FaqFilterHint, _faqStack);
                UpdateGroupDividers(_faqStack);
            };
        }
        for (int i = 0; i < Faq.Length; i++)
        {
            var (q, previewText, a) = Faq[i];
            var answer = new TextBlock { Style = (Style)FindResource("SubText"), Margin = new Thickness(18, 8, 0, 2), LineHeight = 21 };
            answer.Inlines.Add(new System.Windows.Documents.Run(Typo.Nbsp(a)));
            var link = i < FaqLinks.Length ? FaqLinks[i] : default;
            if (link.Text != null && link.Page != null)
            {
                var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(link.Text + " →")) { Foreground = B("Accent"), Cursor = System.Windows.Input.Cursors.Hand };
                var (pg, tg) = (link.Page, link.Target);
                h.Click += (_, _) => OpenFeature(pg, tg);
                answer.Inlines.Add(new System.Windows.Documents.LineBreak());
                answer.Inlines.Add(h);
            }
            // в свёрнутом виде под вопросом — короткое законченное превью с переносом слов (без «…» на любом масштабе)
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = q, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            var preview = new TextBlock { Text = Typo.Nbsp(previewText), FontSize = 12, Foreground = B("Sub"), Opacity = 0.8,
                                          TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
            head.Children.Add(preview);
            var exp = new Expander { Header = head, Content = answer, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            exp.SizeChanged += (_, e) =>
            {
                double avail = Math.Max(120, e.NewSize.Width - 34);
                head.MaxWidth = avail;
            };
            exp.Expanded += (_, _) => preview.Visibility = Visibility.Collapsed;
            exp.Collapsed += (_, _) => preview.Visibility = Visibility.Visible;
            // раскрывается нажатием на всю плашку, а не только на текст вопроса; высота — по содержимому, без пустоты снизу
            var row = new Border
            {
                Style = (Style)FindResource("Row"),
                Child = exp,
                Cursor = System.Windows.Input.Cursors.Hand,
                MinHeight = 0,
                Focusable = true,
                FocusVisualStyle = (Style)FindResource("FocusRingInset")
            };
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is System.Windows.ContentElement) return;   // ссылка в ответе
                for (var d = e.OriginalSource as DependencyObject; d != null && d != row; d = VisualTreeHelper.GetParent(d))
                    if (d is System.Windows.Controls.Primitives.ToggleButton || d == answer) return;   // заголовок раскрывает сам; текст ответа — не сворачивать
                exp.IsExpanded = !exp.IsExpanded;
            };
            row.KeyDown += (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, row)) return;
                if (e.Key == System.Windows.Input.Key.Enter || e.Key == System.Windows.Input.Key.Space)
                {
                    exp.IsExpanded = !exp.IsExpanded;
                    e.Handled = true;
                }
            };
            row.Tag = q + " " + a;   // по этому тексту ищет поле поиска
            stack.Children.Add(row);
        }
        ApplyFilter(FaqFilter, FaqFilterHint, stack);
        UpdateGroupDividers(stack);
        FaqBox.Children.Add(surface);
    }

    /// <summary>Populates the "УПРАВЛЕНИЕ С КЛАВИАТУРЫ" section in Help.</summary>
    private void BuildKeyboardHelp()
    {
        if (HelpKeys == null) return;
        HelpKeys.Children.Clear();
        var shortcuts = new (string Keys, string Title, string Desc)[]
        {
            ("Alt+1…5", "Переключение хабов", "Обзор, Программы, Диск, Система, Инструменты."),
            ("Ctrl+K / Ctrl+F", "Глобальный поиск", "Открыть поиск по разделам, настройкам, программам и окнам Windows."),
            ("F1", "Справка", "Открыть страницу справки и частых вопросов."),
            ("F6 / Shift+F6", "Переход между зонами", "Шапка → левое подменю → содержимое раздела → поиск."),
            ("↑ / ↓", "Навигация по элементам", "Перемещение по фокусируемым элементам раздела и меню."),
            ("Enter / Пробел", "Действие", "Нажать кнопку, переключить галочку, вкладку или раскрыть блок."),
            ("Esc", "Закрыть или вернуться", "Закрыть всплывающий список, очистить поле ввода, вернуться назад или перейти к шапке."),
            ("Alt+← / Alt+→", "История разделов", "Назад и вперёд по открытым разделам."),
            ("PageUp / PageDown / Home / End", "Прокрутка страницы", "Быстрая прокрутка активного раздела (если фокус не в поле ввода)."),
        };

        for (int i = 0; i < shortcuts.Length; i++)
        {
            var (keys, title, desc) = shortcuts[i];
            var dp = new DockPanel();
            var badge = new Border
            {
                Background = B("Panel"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = keys,
                    FontFamily = MonoFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("Accent")
                }
            };
            DockPanel.SetDock(badge, Dock.Left);
            dp.Children.Add(badge);

            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Style = (Style)FindResource("RowTitle"), Text = title });
            sp.Children.Add(new TextBlock { Style = (Style)FindResource("RowSub"), Text = Typo.Nbsp(desc) });
            dp.Children.Add(sp);

            HelpKeys.Children.Add(new Border
            {
                Style = (Style)FindResource("RowStatic"),
                BorderThickness = new Thickness(0, 0, 0, i == shortcuts.Length - 1 ? 0 : 1),
                Child = dp
            });
        }
    }

}
