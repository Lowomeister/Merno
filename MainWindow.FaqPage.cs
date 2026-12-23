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
        ("С чего начать после переустановки Windows?",
         "Откройте «Обзор» → «Мастер настройки» и пройдите четыре шага по порядку.",
         "Откройте «Обзор» → «Мастер настройки» и пройдите шаги: Оптимизация → Внешний вид и очистка → Компоненты и программы → Драйверы и обновления. После завершения перезагрузите компьютер."),
        ("Что изменит «Мастер настройки»?",
         "Только отмеченные пункты — до нажатия «Начать настройку» ничего не меняется.",
         "Только то, что вы отметили на шагах. Пока не нажмёте «Начать настройку», в системе ничего не меняется. Личные файлы и игры мастер не трогает; встроенные приложения удаляются, только если вы сами их отметите."),
        ("Какой режим выбрать?",
         "«Обычный» — рекомендованный набор без смены схемы питания и отключения гибернации.",
         "«Обычный» подойдёт большинству: рекомендованные настройки без смены схемы питания и отключения гибернации. «Игровой» добавляет параметры для игр и питания. «Свой набор» позволяет выбрать всё с нуля и сохранить в файл."),
        ("Как вернуть изменения?",
         "«Инструменты» → «Откат изменений». Очистку файлов и удаление приложений откат не вернёт.",
         "Откройте «Инструменты» → «Откат изменений», выберите запись и нажмите «Вернуть как было», затем перезагрузите компьютер. Откат работает для сохранённых настроек, служб, автозагрузки и части изменений приложений. Очистка файлов, удаление обычных и встроенных приложений не отменяются; для части параметров без сохранённого снимка возвращается значение Windows по умолчанию."),
        ("Почему галочка не срабатывает сразу?",
         "Галочка показывает текущее состояние — изменения применяются кнопкой «Применить».",
         "В «Автозагрузке», «Настройках Windows» и «Контекстном меню» галочка показывает, что включено сейчас. Поменяйте нужные и нажмите «Применить». Число в скобках показывает количество изменений. «Сбросить» вернёт галочки как были."),
        ("Как убрать программу из автозагрузки?",
         "В «Автозагрузке» снимите галочку и нажмите «Применить».",
         "В «Автозагрузке» снимите галочку и нажмите «Применить». Программа останется на компьютере, но перестанет запускаться вместе с Windows. Если сомневаетесь, оставьте как есть."),
        ("Как очистить временные файлы на компьютере?",
         "Откройте «Диск» — Merno покажет объём кэша браузеров, Discord, Steam и временных файлов.",
         "Откройте «Диск»: Merno посчитает, сколько места можно освободить, включая кэш браузеров, Discord и Steam (вкладки и пароли не трогаются). Там же есть анализатор «Тяжёлые папки», который показывает, какие папки занимают больше всего места."),
        ("Как установить, обновить или удалить программы?",
         "В «Программах» отметьте нужные и нажмите «Установить».",
         "В «Программах» отметьте нужные и нажмите «Установить». В разделе «Обновления» можно проверить доступные через установщик обновления программ, а в «Установленных» — удалить ненужные."),
        ("Игра не запускается и пишет про «.dll»",
         "Откройте «Программы» → «Компоненты и DLL» для диагностики и установки пакетов.",
         "Откройте «Программы» → «Компоненты и DLL»: там есть диагностика ошибок DLL (например, MSVCP140.dll или d3dx9_43.dll), которая подскажет, какой пакет Visual C++, DirectX или .NET может понадобиться."),
        ("Как обновить драйверы?",
         "В «Система» → «Драйверы» показаны ваши устройства и ссылки на сайты производителей.",
         "В разделе «Система» → «Драйверы» Merno покажет видеокарту, звук и другие устройства, а кнопка загрузки откроет страницу производителя или поиск в интернете. В «Расширенном режиме» также доступна вкладка «Пакеты oem.inf» для просмотра и удаления неиспользуемых драйверов."),
        ("Как поставить обновления Windows?",
         "Они находятся в разделе «Система» → «Обновления Windows».",
         "Обновления системы и драйверов находятся в разделе «Система» → «Обновления Windows». Merno устанавливает их в фоне и показывает ход работы."),
        ("Как узнать, почему тормозит компьютер?",
         "В «Обзоре» нажмите «Почему тормозит» — Merno проверит память, нагрузку CPU/диска, системный диск и автозагрузку.",
         "В разделе «Обзор» нажмите «Почему тормозит» (или «Проверить»): Merno покажет состояние памяти и кэша, топ программ по памяти, процессору и диску, тип и свободное место системного диска и автозагрузку. Диагностика работает только на чтение и ничего не меняет. Кэш в ОЗУ — это нормально: Windows сама отдаст его программам при необходимости."),
        ("Как поставить таймер выключения компьютера?",
         "Выберите время в «Инструменты» → «Обслуживание» или в быстрых действиях раздела «Обзор».",
         "В разделе «Инструменты» → «Обслуживание» (или в быстрых действиях раздела «Обзор») выберите время до выключения ПК. Сохраните работу: компьютер выключится штатно; таймер можно отменить в любой момент."),
        ("Как ограничить скорость загрузок?",
         "Задайте лимит скорости в Мбит/с в разделе «Настройки».",
         "В «Настройках» можно задать лимит скорости в Мбит/с (примерно 1 МБ/с на каждые 8 Мбит/с). Ограничение действует на загрузки через службу доставки обновлений Windows и Microsoft Store, совместимую настройку установщика программ и собственные загрузки Merno. На уже идущие загрузки и другие программы оно не влияет."),
        ("Где посмотреть температуры и состояние дисков (SMART)?",
         "В разделах «Система» → «Мой компьютер» и «Драйверы».",
         "В разделах «Система» → «Мой компьютер» и «Драйверы» отображаются температуры датчиков, износ и состояние накопителей по SMART. Некоторые показатели доступны только при запуске от администратора."),
        ("Как это влияет на игры и античиты?",
         "Merno не меняет файлы игр и античитов, но гарантировать реакцию любой защиты нельзя.",
         "Merno не изменяет файлы игр и античитов (FACEIT, Vanguard, EAC) и не отключает их службы автоматически. Это не гарантирует, что конкретная игра или античит не отреагируют на изменение системных настроек; службы защиты в «Автозагрузке» лучше не отключать."),
        ("Станет ли больше кадров в играх?",
         "Прирост зависит от железа и настроек игры — гарантировать его нельзя.",
         "Отдельные настройки могут немного помочь, но чудес не будет: частота кадров зависит прежде всего от видеокарты, процессора и настроек самой игры."),
        ("Где «Настройки Windows» и «Контекстное меню»?",
         "Включите «Расширенный режим» в «Настройках», чтобы открыть эти разделы.",
         "Это разделы для опытных. Включите «Расширенный режим» в «Настройках», чтобы они появились в разделе «Система». Большинству пользователей хватает «Мастера настройки»."),
        ("Как перенести настройки на другой компьютер?",
         "В «Настройках» справа есть блок «Перенос» для сохранения и загрузки файла.",
         "В «Настройках» справа есть блок «Перенос на другой компьютер». Сохраните настройки в файл на одном компьютере и загрузите его на другом."),
        ("Как обновить сам Merno?",
         "В «Настройках» справа, в карточке «Версия», нажмите «Проверить обновления».",
         "В «Настройках» справа, в карточке «Версия», нажмите «Проверить обновления». Без вашего согласия ничего не устанавливается."),
        ("Что происходит при закрытии окна крестиком?",
         "Merno спрашивает, свернуть в трей или закрыть; это настраивается в «Настройках».",
         "По умолчанию Merno спрашивает, свернуть окно в область уведомлений рядом с часами или закрыть совсем. Поведение можно изменить в «Настройки» → «При закрытии окна»."),
        ("Зачем и когда Merno просит права администратора?",
         "Просмотр работает без прав, а запрос прав (UAC) появляется только для изменений Windows.",
         "Merno запускается без прав администратора: просмотр, проверка и настройки интерфейса работают сразу. Права администратора (UAC) запрашиваются отдельным подтверждением только при применении изменений Windows."),
        ("Как связаться с разработчиками или сообщить об ошибке?",
         "Откройте «Настройки» → «Связаться с нами» (ссылки на Telegram и GitHub).",
         "Откройте «Настройки» → «Связаться с нами»: там есть ссылки на Telegram и GitHub, где можно задать вопрос или оставить отчёт об ошибке."),
        ("Нужен ли отдельный антивирус?",
         "Обычно нет: в Windows уже встроена «Безопасность Windows».",
         "Обычно нет: в Windows уже встроена «Безопасность Windows». Если пользуетесь сторонним антивирусом, не включайте два сразу."),
    };

    // Ссылка в каждом ответе — прямо на нужную функцию (по порядку вопросов в Faq; null — ссылка не нужна).
    // Page — как в ShowPageByName, Target — x:Name элемента, который подсветить. Особые: "tour" — обучение, "uri:…" — открыть адрес.
    private static readonly (string? Text, string? Page, string? Target)[] FaqLinks =
    {
        ("Открыть «Мастер настройки»", "PageFirstRun", null),
        ("Открыть «Мастер настройки»", "PageFirstRun", null),
        ("Открыть «Мастер настройки»", "PageFirstRun", null),
        ("Открыть «Откат изменений»", "PageRollback", "BakList"),
        ("Открыть «Автозагрузку»", "PageStartup", "StartList"),
        ("Открыть «Автозагрузку»", "PageStartup", "StartList"),
        ("Открыть «Диск»", "PageClean", "CleanList"),
        ("Открыть «Программы»", "PageApps", "AppsList"),
        ("Открыть «Компоненты и DLL»", "PageRuntime", null),
        ("Открыть «Драйверы»", "PageDrivers", "DrvCardGpu"),
        ("Открыть «Обновления Windows»", "Windows", null),
        ("Открыть «Обзор»", "PageHome", "BtnWhySlow"),
        ("Открыть «Таймер выключения»", "PageTools", "ToolsShutdownPanel"),
        ("Открыть «Настройки»", "PageSettings", "RowNetLimit"),
        ("Открыть «Мой компьютер»", "PageSystem", "MonCard"),
        (null, null, null),
        (null, null, null),
        ("Включить «Расширенный режим»", "PageSettings", "SetAdvanced"),
        ("Открыть «Настройки»", "PageSettings", "SetPanelMain"),
        ("Открыть «Настройки»", "PageSettings", "SetAutoUpdate"),
        ("Открыть «Настройки»", "PageSettings", "RowCloseAction"),
        (null, null, null),
        ("Открыть «Связаться с нами»", "PageContact", null),
        ("Открыть «Безопасность Windows»", "uri:windowsdefender:", null),
    };

    private void OpenFeature(string page, string? target)
    {
        if (page == "tour") { StartTour(); return; }
        if (page.StartsWith("uri:")) { Sh.Open(page[4..]); return; }
        try { ShowPageByName(page); } catch (Exception ex) { Log.Warn("Переход: " + ex.Message); return; }
        if (string.IsNullOrEmpty(target)) return;
        string? hint = target switch
        {
            "BakList" => "Выберите запись и нажмите «Вернуть как было».",
            "BtnSysRestore" => "В открывшемся окне восстановления Windows выберите точку, созданную до появления проблемы.",
            "StartList" => "Снимите галочки у ненужных программ и нажмите «Применить». Эти программы перестанут запускаться вместе с Windows.",
            "SetPanelMain" => "Карточка «Перенос» находится справа.",
            "SetAutoUpdate" => "Включите проверку обновлений. Для ручной проверки нажмите «Проверить обновления» справа.",
            "DrvCardGpu" => "В этой карточке находятся сведения о видеокарте и драйверах. Кнопка загрузки откроет страницу производителя или поиск в интернете.",
            "CleanList" => "Отметьте нужные категории и нажмите «Очистить».",
            "SetAdvanced" => "Чтобы открыть ручные настройки, поставьте галочку и подтвердите выбор.",
            "AppsList" => "Выберите программу и нажмите «Установить». Галочки слева позволяют поставить или удалить несколько сразу.",
            _ => null
        };
        // некоторые разделы строятся в фоне (драйверы, программы) — ждём нужный элемент до 10 секунд,
        // иначе подсказка «где исправить» молча не появится
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        int tries = 0;
        timer.Tick += (_, _) =>
        {
            try
            {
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
