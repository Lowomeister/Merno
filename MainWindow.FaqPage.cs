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
    private static readonly (string Q, string A)[] Faq =
    {
        ("С чего начать после переустановки Windows?", "Откройте «Обзор» → «Мастер настройки» и пройдите шаги: Оптимизация → Вид и лишнее → Компоненты и программы → Драйверы и обновления. Потом перезагрузите компьютер."),
        ("Что изменит «Мастер настройки»?", "Только то, что вы отметили на шагах. Пока не нажмёте «Начать настройку», ничего не меняется. Ваши файлы и игры Merno не трогает."),
        ("Какой режим выбрать?", "«Обычный» подходит почти всем — безопасные улучшения без разгона питания и отключения гибернации. «Игровой» добавляет игровые параметры и питание. «Кастомный» в Мастере позволяет собрать свой набор с нуля и сохранить в файл."),
        ("Как вернуть всё как было?", "«Инструменты» → «Откат изменений»: выберите запись и нажмите «Вернуть как было», затем перезагрузите компьютер."),
        ("Почему галочка не срабатывает сразу?", "В «Автозагрузке», «Настройках Windows» и «Контекстном меню» галочка показывает, что включено сейчас. Поменяйте нужные и нажмите «Применить». Число в скобках показывает количество изменений. «Сбросить» вернёт галочки как были."),
        ("Как убрать программу из автозагрузки?", "В «Автозагрузке» снимите галочку и нажмите «Применить». Программа останется на компьютере, но перестанет запускаться вместе с Windows. Если сомневаетесь, оставьте как есть."),
        ("Как почистить компьютер от мусора?", "Откройте «Диск»: Merno сам посчитает, сколько места освободится, включая кэш браузеров, Discord и Steam (вкладки и пароли не трогаются). Также там есть анализатор «Тяжёлые папки», который покажет, что именно занимает место на диске."),
        ("Как установить, обновить или удалить программы?", "В «Программах» отметьте нужные и нажмите «Установить». Там же в «Обновлениях» можно обновить установленные программы, а в «Установленных» — удалить ненужные."),
        ("Игра не запускается и пишет про «.dll»", "Откройте «Программы» → «Компоненты и DLL»: там есть диагностика ошибок DLL (например, MSVCP140.dll или d3dx9_43.dll), которая сразу подскажет и поможет поставить нужный пакет Visual C++, DirectX или .NET."),
        ("Как обновить драйверы?", "В разделе «Система» → «Драйверы» Merno покажет вашу видеокарту, звук и другие устройства, а «Скачать» откроет страницу загрузки у производителя. В «Расширенном режиме» также доступна вкладка «Пакеты oem.inf» для просмотра и удаления лишних драйверов."),
        ("Как поставить обновления Windows?", "Обновления системы и драйверов находятся в разделе «Система» → «Обновления Windows». Merno ставит их в фоне и показывает, что сейчас делается."),
        ("Как работает очистка ОЗУ?", "В разделе «Инструменты» можно очистить оперативную память, выбрав нужные области (кэш системы, рабочие наборы, резервная память). Это помогает быстро освободить ОЗУ без перезагрузки."),
        ("Как поставить таймер выключения компьютера?", "В разделе «Инструменты» (или в быстрых действиях на «Главной») выберите время до выключения ПК. Таймер работает штатно через систему и его можно отменить в любой момент."),
        ("Как ограничить скорость скачивания в Merno?", "В «Настройках» можно задать лимит скорости загрузки в МБ/с, чтобы установка и обновление программ и компонентов не забивали весь интернет-канал."),
        ("Где посмотреть температуры и состояние дисков (SMART)?", "В разделе «Система» → «Мой компьютер» и «Драйверы» отображаются температуры датчиков, износ и состояние накопителей по SMART (для SMART дисков нужен запуск от администратора)."),
        ("Безопасно ли это для игр и защиты от читов?", "Да, безопасно. Merno не меняет игры и защиту от читов (FACEIT, Vanguard, EAC). Такие программы в «Автозагрузке» лучше не выключать."),
        ("Станет ли больше кадров в играх?", "Игры обычно идут ровнее, но чудес не будет: многое зависит от видеокарты, процессора и настроек самой игры."),
        ("Где «Настройки Windows» и «Контекстное меню»?", "Это разделы для опытных. Поставьте галочку «Расширенный режим» в «Настройках», чтобы они появились в разделе «Система». Обычно хватает «Мастера настройки»."),
        ("Как перенести настройки на другой компьютер?", "В «Настройках» справа есть карточка «Перенос». Сохраните файл на одном компьютере и загрузите его на другом."),
        ("Как обновить сам Merno?", "В «Настройках» справа, в карточке «Версия», нажмите «Проверить обновления». Без вашего согласия ничего не ставится."),
        ("Что происходит при закрытии окна крестиком?", "По умолчанию Merno спрашивает, свернуть окно в область уведомлений рядом с часами или закрыть совсем. Поведение можно изменить в «Настройки» → «При закрытии окна»."),
        ("Зачем и когда Merno просит права администратора?", "Merno 2.0 запускается без прав администратора: просмотр, проверка и настройки интерфейса работают сразу. Права (UAC) запрашиваются отдельным подтверждением только при применении изменений Windows."),
        ("Как связаться с разработчиками или сообщить об ошибке?", "Откройте «Настройки» → «Связаться с нами»: там есть ссылки на Telegram и GitHub, где можно задать вопрос или оставить отчёт об ошибке."),
        ("Нужен ли отдельный антивирус?", "Обычно нет: в Windows уже есть бесплатная «Безопасность Windows»."),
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
        ("Открыть «Инструменты»", "PageTools", "ToolsRamPanel"),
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
            "DrvCardGpu" => "В этой карточке находятся драйверы для вашей видеокарты. «Скачать» откроет страницу загрузки на сайте производителя.",
            "CleanList" => "Отметьте мусор и нажмите «Очистить».",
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

    /// <summary>Начало ответа для свёрнутой плашки: первое предложение, не длиннее ~110 знаков (по границе слова).
    /// Заголовок Expander меряется без ограничения ширины, поэтому обрезку «…» делаем сами.</summary>
    private static string FaqPreview(string a)
    {
        var s = (a ?? "").Replace('\n', ' ').Trim();
        int dot = s.IndexOfAny(new[] { '.', '!', '?' });
        if (dot > 20 && dot < 110) return s[..(dot + 1)];
        if (s.Length <= 110) return s;
        int cut = s.LastIndexOf(' ', 105);
        return s[..(cut > 40 ? cut : 105)].TrimEnd(',', ';', ':', '—', ' ') + "…";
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
            var (q, a) = Faq[i];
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
            // в свёрнутом виде под вопросом — начало ответа одной бледной строкой: плашка не пустая и сразу видно, о чём ответ
            var head = new StackPanel();
            head.Children.Add(new TextBlock { Text = q, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            var preview = new TextBlock { Text = Typo.Nbsp(FaqPreview(a)), FontSize = 12, Foreground = B("Sub"), Opacity = 0.8,
                                          TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
            head.Children.Add(preview);
            var exp = new Expander { Header = head, Content = answer, VerticalAlignment = VerticalAlignment.Center };
            exp.Expanded += (_, _) => preview.Visibility = Visibility.Collapsed;
            exp.Collapsed += (_, _) => preview.Visibility = Visibility.Visible;
            // раскрывается нажатием на всю плашку, а не только на текст вопроса; высота — по содержимому, без пустоты снизу
            var row = new Border { Style = (Style)FindResource("Row"), Child = exp, Cursor = System.Windows.Input.Cursors.Hand, MinHeight = 0 };
            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is System.Windows.ContentElement) return;   // ссылка в ответе
                for (var d = e.OriginalSource as DependencyObject; d != null && d != row; d = VisualTreeHelper.GetParent(d))
                    if (d is System.Windows.Controls.Primitives.ToggleButton || d == answer) return;   // заголовок раскрывает сам; текст ответа — не сворачивать
                exp.IsExpanded = !exp.IsExpanded;
            };
            row.Tag = q + " " + a;   // по этому тексту ищет поле поиска
            stack.Children.Add(row);
        }
        ApplyFilter(FaqFilter, FaqFilterHint, stack);
        UpdateGroupDividers(stack);
        FaqBox.Children.Add(surface);
    }

}
