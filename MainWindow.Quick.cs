// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Быстрый доступ»: список окон Windows, который человек собирает сам: отмечает нужное из каталога
/// и добавляет свои программы, папки и адреса.
/// </summary>
public partial class MainWindow
{
    private sealed record QuickPanel(string Id, string Group, string Name, string File, string? Args = null);

    /// <summary>Каталог окон и настроек Windows без того, чего нет в этой Windows (gpedit.msc в Home-версии): плитка, которая ничего не открывает, только сбивает с толку. По умолчанию показываются все — лишнее можно снять в «Изменить список».</summary>
    private static QuickPanel[]? _quickCatalog;
    private static QuickPanel[] QuickCatalog => _quickCatalog ??= QuickCatalogAll.Where(p =>
        p.Id == "cmdadmin" || QuickKind(p.File) is "uri" or "web" || File.Exists(Sh.Resolve(p.File))).ToArray();

    private static readonly QuickPanel[] QuickCatalogAll =
    {
        new("devmgmt", "Система", "Диспетчер устройств", "devmgmt.msc"),
        new("diskmgmt", "Система", "Управление дисками", "diskmgmt.msc"),
        new("services", "Система", "Службы", "services.msc"),
        new("taskmgr", "Система", "Диспетчер задач", "taskmgr.exe"),
        new("msconfig", "Система", "Конфигурация системы", "msconfig.exe"),
        new("eventvwr", "Система", "Просмотр событий", "eventvwr.msc"),
        new("ncpa", "Система", "Сетевые подключения", "ncpa.cpl"),
        new("mmsys", "Система", "Звук (классический)", "mmsys.cpl"),
        new("powercfg", "Система", "Электропитание (классическое)", "powercfg.cpl"),
        new("appwiz", "Система", "Программы и компоненты", "appwiz.cpl"),
        new("control", "Система", "Панель управления", "control.exe"),
        new("envvars", "Система", "Переменные среды", "rundll32.exe", "sysdm.cpl,EditEnvironmentVariables"),
        new("sysprops", "Система", "Свойства системы", "SystemPropertiesAdvanced.exe"),

        new("regedit", "Инструменты", "Редактор реестра", "regedit.exe"),
        new("taskschd", "Инструменты", "Планировщик заданий", "taskschd.msc"),
        new("gpedit", "Инструменты", "Локальная групповая политика", "gpedit.msc"),
        new("wf", "Инструменты", "Брандмауэр (расширенный)", "wf.msc"),
        new("resmon", "Инструменты", "Монитор ресурсов", "resmon.exe"),
        new("msinfo", "Инструменты", "Сведения о системе", "msinfo32.exe"),
        new("features", "Инструменты", "Компоненты Windows", "optionalfeatures.exe"),
        new("netplwiz", "Инструменты", "Учётные записи пользователей", "netplwiz.exe"),
        new("rstrui", "Инструменты", "Восстановление системы", "rstrui.exe"),
        new("cleanmgr", "Инструменты", "Очистка диска (Windows)", "cleanmgr.exe"),
        new("cmdadmin", "Инструменты", "Терминал или PowerShell", "wt.exe"),

        new("display", "Параметры", "Экран", "ms-settings:display"),
        new("sound", "Параметры", "Звук", "ms-settings:sound"),
        new("power", "Параметры", "Электропитание и сон", "ms-settings:powersleep"),
        new("network", "Параметры", "Сеть и интернет", "ms-settings:network"),
        new("bluetooth", "Параметры", "Bluetooth и устройства", "ms-settings:bluetooth"),
        new("mouse", "Параметры", "Мышь и сенсорная панель", "ms-settings:mousetouchpad"),
        new("defaultapps", "Параметры", "Приложения по умолчанию", "ms-settings:defaultapps"),
        new("windowsupdate", "Параметры", "Центр обновления Windows", "ms-settings:windowsupdate"),
        new("privacy", "Параметры", "Конфиденциальность", "ms-settings:privacy"),
        new("gamemode", "Параметры", "Игровой режим", "ms-settings:gaming-gamemode"),
        new("graphics", "Параметры", "Графика", "ms-settings:display-advancedgraphics"),
        new("display-adv", "Параметры", "Частота обновления экрана", "ms-settings:display-advanced"),
        new("storage", "Параметры", "Автоочистка хранилища", "ms-settings:storagesense"),
        new("startupapps", "Параметры", "Автозапуск приложений", "ms-settings:startupapps"),
        new("defender", "Параметры", "Безопасность Windows", "windowsdefender:"),
        new("recovery", "Параметры", "Восстановление", "ms-settings:recovery"),
        new("activation", "Параметры", "Активация", "ms-settings:activation"),
        new("about", "Параметры", "О системе", "ms-settings:about"),
        new("nightlight", "Параметры", "Ночной свет", "ms-settings:nightlight"),
        new("mic", "Параметры", "Доступ к микрофону", "ms-settings:privacy-microphone"),
    };

    private IEnumerable<string> QuickChosen() =>
        _settings.QuickPanels ?? QuickCatalog.Select(p => p.Id);

    private static readonly bool ShowMenuToggleInQuick = false;

    /// <summary>Короткая строка под заголовком плитки — чтобы не обрезалась в сетке (как в «Программах»).</summary>
    private static readonly Dictionary<string, string> QuickInfo = new()
    {
        ["devmgmt"] = "Видеокарта, звук, USB и драйверы",
        ["diskmgmt"] = "Разделы дисков · форматирование опасно",
        ["services"] = "Фоновые службы Windows",
        ["taskmgr"] = "Нагрузка и зависшие программы",
        ["msconfig"] = "Параметры загрузки Windows",
        ["eventvwr"] = "Ошибки и журналы Windows",
        ["ncpa"] = "Адаптеры, параметры и DNS",
        ["mmsys"] = "Воспроизведение, запись и звук",
        ["powercfg"] = "Схемы и параметры питания",
        ["appwiz"] = "Классический список программ",
        ["control"] = "Классическая Панель управления",
        ["envvars"] = "Переменные PATH, TEMP и другие",
        ["sysprops"] = "Быстродействие, подкачка, имя ПК",
        ["regedit"] = "Реестр · высокий риск",
        ["taskschd"] = "Задачи по расписанию и событиям",
        ["gpedit"] = "Политики Windows (для опытных)",
        ["wf"] = "Правила сетевых подключений",
        ["resmon"] = "Процессор, память, диск и сеть",
        ["msinfo"] = "Сведения о системе и оборудовании",
        ["features"] = "Hyper-V, песочница и компоненты",
        ["netplwiz"] = "Учётные записи · риск автовхода",
        ["rstrui"] = "Возврат к точке восстановления",
        ["cleanmgr"] = "Встроенная очистка Windows",
        ["cmdadmin"] = "Команды в окне терминала",
        ["display"] = "Разрешение, масштаб, мониторы",
        ["sound"] = "Устройства ввода, вывода и звук",
        ["power"] = "Гашение экрана и режим сна",
        ["network"] = "Wi-Fi, Ethernet, VPN, прокси",
        ["bluetooth"] = "Наушники, мышь, клавиатура",
        ["mouse"] = "Скорость, кнопки и тачпад",
        ["defaultapps"] = "Программы для файлов и ссылок",
        ["windowsupdate"] = "Проверка и пауза обновлений",
        ["privacy"] = "Доступ к камере, микрофону и данным",
        ["gamemode"] = "Приоритет для запущенных игр",
        ["graphics"] = "Выбор видеокарты для программ",
        ["display-adv"] = "Частота обновления экрана (Гц)",
        ["storage"] = "Автоочистка временных файлов",
        ["startupapps"] = "Программы при входе в Windows",
        ["defender"] = "Защита от угроз и брандмауэр",
        ["recovery"] = "Сброс и варианты загрузки",
        ["activation"] = "Состояние активации Windows",
        ["about"] = "Версия Windows, процессор и память",
        ["nightlight"] = "Тёплые тона экрана вечером",
        ["mic"] = "Разрешения на микрофон",
    };

    /// <summary>Полное пояснение для всплывающей подсказки, окна выбора и поиска.</summary>
    private static readonly Dictionary<string, string> QuickTip = new()
    {
        ["devmgmt"] = "Устройства компьютера и их драйверы: видеокарта, звук, USB и другие",
        ["diskmgmt"] = "Разделы, буквы дисков и форматирование. Форматирование удаляет данные с раздела",
        ["services"] = "Фоновые службы Windows: запуск, остановка и тип запуска",
        ["taskmgr"] = "Нагрузка на компьютер и закрытие зависших программ",
        ["msconfig"] = "Параметры загрузки Windows, в том числе безопасный режим (для диагностики и восстановления)",
        ["eventvwr"] = "Журналы событий Windows: ошибки, предупреждения и сведения о работе системы и программ",
        ["ncpa"] = "Сетевые адаптеры и параметры подключений, включая DNS",
        ["mmsys"] = "Выбор устройств воспроизведения и записи, громкость и проверка звука",
        ["powercfg"] = "Схемы электропитания и дополнительные параметры питания",
        ["appwiz"] = "Классический список установленных программ Windows и их удаление",
        ["control"] = "Классическая Панель управления Windows",
        ["envvars"] = "Системные и пользовательские переменные среды (PATH, TEMP и другие). Для тонкой настройки программ",
        ["sysprops"] = "Дополнительные свойства системы: быстродействие, файл подкачки, имя компьютера",
        ["regedit"] = "Хранилище системных настроек Windows. Ошибка может нарушить работу системы — не меняйте значения, если не уверены",
        ["taskschd"] = "Запланированные задачи Windows: что, когда и при каком событии запускается автоматически",
        ["gpedit"] = "Групповые политики Windows для опытных. В домашней редакции обычно недоступны",
        ["wf"] = "Брандмауэр Windows: правила входящих и исходящих подключений",
        ["resmon"] = "Подробная нагрузка на процессор, память, диск и сеть",
        ["msinfo"] = "Подробные сведения о системе и оборудовании",
        ["features"] = "Дополнительные компоненты Windows: например, Hyper-V или Windows Sandbox (состав зависит от редакции)",
        ["netplwiz"] = "Управление учётными записями и автоматическим входом. Автовход снижает защиту и может быть недоступен при входе по PIN или Windows Hello",
        ["rstrui"] = "Возврат системных файлов, драйверов и настроек к точке восстановления. Личные файлы не удаляются, но более поздние программы могут перестать работать",
        ["cleanmgr"] = "Встроенная очистка Windows: временные файлы и другие данные, которые можно удалить",
        ["cmdadmin"] = "Окно для команд PowerShell или командной строки. Если Терминал не установлен, откроется PowerShell",
        ["display"] = "Разрешение, масштаб, несколько мониторов",
        ["sound"] = "Выбор устройств ввода и вывода, громкость",
        ["power"] = "Когда гасить экран и переводить компьютер в сон",
        ["network"] = "Wi-Fi, Ethernet, VPN, прокси",
        ["bluetooth"] = "Подключение наушников, мыши, клавиатуры",
        ["mouse"] = "Скорость курсора, кнопки, прокрутка и жесты на сенсорной панели",
        ["defaultapps"] = "Чем открывать сайты, музыку, видео и файлы",
        ["windowsupdate"] = "Проверка и пауза обновлений Windows",
        ["privacy"] = "Какие сведения и устройства доступны приложениям: камера, микрофон, местоположение и другое",
        ["gamemode"] = "Включение игрового режима: Windows отдаёт игре приоритет и меньше мешают фоновые задачи",
        ["graphics"] = "Выбор видеокарты для отдельных игр и приложений",
        ["display-adv"] = "Частота обновления экрана в герцах (Гц): выше — обычно плавнее",
        ["storage"] = "Автоматическая очистка диска и временных файлов",
        ["startupapps"] = "Приложения, которые запускаются при входе в Windows. Здесь их можно отключить",
        ["defender"] = "Центр безопасности Windows: вирусная защита, брандмауэр и другие разделы",
        ["recovery"] = "Сброс компьютера, возврат к предыдущей версии и дополнительные варианты загрузки (состав зависит от версии)",
        ["activation"] = "Состояние активации Windows",
        ["about"] = "Версия Windows, процессор, объём памяти",
        ["nightlight"] = "Тёплые тона экрана вечером",
        ["mic"] = "Каким приложениям разрешено использовать микрофон. Здесь можно отключить доступ для отдельных приложений",
    };

    /// <summary>Свой значок у каждого окна — по нему пункт находится глазами быстрее, чем по названию.</summary>
    private static readonly Dictionary<string, string> QuickGlyphs = new()
    {
        ["devmgmt"] = "", ["diskmgmt"] = "", ["services"] = "", ["taskmgr"] = "", ["msconfig"] = "",
        ["eventvwr"] = "", ["ncpa"] = "", ["mmsys"] = "", ["powercfg"] = "", ["appwiz"] = "",
        ["control"] = "", ["envvars"] = "", ["sysprops"] = "",
        ["regedit"] = "", ["taskschd"] = "", ["gpedit"] = "", ["wf"] = "", ["resmon"] = "",
        ["msinfo"] = "", ["features"] = "", ["netplwiz"] = "", ["rstrui"] = "", ["cleanmgr"] = "", ["cmdadmin"] = "",
        ["display"] = "", ["sound"] = "", ["power"] = "", ["network"] = "", ["bluetooth"] = "", ["mouse"] = "",
        ["defaultapps"] = "", ["windowsupdate"] = "", ["privacy"] = "", ["gamemode"] = "", ["graphics"] = "",
        ["display-adv"] = "", ["storage"] = "", ["startupapps"] = "", ["defender"] = "", ["recovery"] = "",
        ["activation"] = "", ["about"] = "", ["nightlight"] = "", ["mic"] = "",
    };

    private static string QuickGlyph(string group) => group switch { "Система" => "", "Инструменты" => "", "Параметры" => "", _ => "" };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> QuickKindCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Что за свой пункт: сайт, папка или файл — от этого зависят значок и меню «⋯».</summary>
    private static string QuickKind(string target)
    {
        var t = (target ?? "").Trim().Trim('"');
        if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || t.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return "web";
        if (t.Contains(':') && !t.Contains('\\') && !t.Contains('/')) return "uri";   // ms-settings:…, steam:… и подобное
        if (t.Length == 0) return "file";
        return QuickKindCache.GetOrAdd(t, static raw =>
        {
            try { if (Directory.Exists(TrustedPaths.ExpandUserText(raw))) return "dir"; } catch { }
            return "file";
        });
    }

    private Border QuickIcon(string glyph, ImageSource? img = null)
    {
        var box = new Border
        {
            Style = (Style)FindResource("IconTile"),
            Margin = new Thickness(0, 0, 12, 0)
        };
        if (img != null)
        {
            ApplyNativeIconImage(box, img);
        }
        else
        {
            box.Child = new TextBlock { Text = glyph, Style = (Style)FindResource("IconGlyph"), FontSize = 14 };
        }
        return box;
    }

    private void LoadQuickTileIconAsync(Border box, string kind, string name, string target)
    {
        if (kind == "file")
        {
            string path = TrustedPaths.ExpandUserText(target.Trim().Trim('"'));
            if (string.IsNullOrWhiteSpace(path)) return;
            SetWinIcon(box, path);
        }
        else if (kind == "dir")
        {
            SetWinIcon(box, FolderIconSpec);
        }
        else if (kind == "web")
        {
            string url = target.Trim().Trim('"');
            if (url.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
            _ = LoadQuickWebIconAsync(box, name, url);
        }
    }

    private async Task LoadQuickWebIconAsync(Border box, string name, string url)
    {
        try
        {
            var file = await Apps.IconAsync(new AppItem { name = name, url = url });
            if (file == null) return;
            var bmp = await Task.Run(() => Apps.LoadCachedBitmap(file));
            if (bmp == null) return;
            ApplyNativeIconImage(box, bmp);
        }
        catch { }
    }

    private void QuickOpen(string name, string file, string? args)
    {
        try
        {
            if (file == "wt.exe")
            {
                // не запускаем wt.exe из папки пользователя с правами администратора: Терминал открываем как приложение Windows,
                // а где его нет (Windows 10) — обычный PowerShell из System32
                string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\wt.exe");
                if (File.Exists(alias))
                    Sh.Open(@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App");
                else
                    Sh.Open(Sh.Resolve("powershell.exe") ?? "powershell.exe");
                return;
            }
            var f = TrustedPaths.ExpandUserText(file.Trim().Trim('"'));
            if (f.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) f = "https://" + f;
            var target = (QuickKind(f) is "web" or "uri" or "dir" ? f : Sh.Resolve(f)) ?? f;
            if (!Unelevated.Open(target, args)) throw new IOException("Windows не разрешила запуск с обычными правами пользователя.");
        }
        catch (Exception ex) { Log.Warn($"Не удалось открыть «{name}»: {ex.Message}"); SetStatus($"Не удалось открыть «{name}»"); }
    }

    private sealed record QuickItem(string Name, string? Info, string Glyph, ImageSource? Img, string File, string? Args, (string Text, Action Act, string? Done)[] Menu, bool PreferGlyph = false, string? IconSpec = null, string? DetailTip = null);

    private string? _quickCat;   // null = "Все", otherwise "Мои" / "Система" / "Инструменты" / "Параметры"
    private bool _quickUiWired;
    private bool _quickCatGuard;
    private System.Windows.Threading.DispatcherTimer? _quickSearchDebounce;
    private string _quickLastSearchText = "";

    private void EnsureQuickUiWired()
    {
        if (_quickUiWired) return;
        _quickUiWired = true;

        void SelectCat(string? cat)
        {
            if (_quickCatGuard) return;
            _quickCat = cat;
            BuildQuickAdv();
        }
        QuickCatAll.Checked += (_, _) => SelectCat(null);
        QuickCatMy.Checked += (_, _) => SelectCat("Мои");
        QuickCatSys.Checked += (_, _) => SelectCat("Система");
        QuickCatTools.Checked += (_, _) => SelectCat("Инструменты");
        QuickCatParams.Checked += (_, _) => SelectCat("Параметры");

        QuickSearchClear.Click += (_, _) =>
        {
            QuickSearch.Text = "";
            QuickSearch.Focus();
        };
        QuickSearch.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && QuickSearch.Text.Length > 0)
            {
                QuickSearch.Text = "";
                e.Handled = true;
            }
        };
    }

    private void SelectQuickCategoryTab(RadioButton tab, string? cat)
    {
        _quickCatGuard = true;
        _quickCat = cat;
        tab.IsChecked = true;
        _quickCatGuard = false;
    }

    private Button CreateQuickTile(QuickItem it)
    {
        var tip = !string.IsNullOrWhiteSpace(it.DetailTip)
            ? it.DetailTip
            : string.IsNullOrWhiteSpace(it.Info) ? it.Name : $"{it.Name}\n{it.Info}";
        var tile = new Button
        {
            Style = (Style)PageQuick.FindResource("QuickTile"),
            ToolTip = tip
        };

        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = QuickIcon(it.Glyph, it.Img);
        if (!it.PreferGlyph && it.Img == null)
        {
            if (!string.IsNullOrWhiteSpace(it.IconSpec))
                SetWinIcon(icon, it.IconSpec);
            else if (!string.IsNullOrWhiteSpace(it.File))
            {
                var k = QuickKind(it.File);
                if (k is "file" or "dir" or "web") LoadQuickTileIconAsync(icon, k, it.Name, it.File);
            }
        }
        Grid.SetColumn(icon, 0);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0), ClipToBounds = true };
        Grid.SetColumn(sp, 1);
        sp.Children.Add(new TextBlock
        {
            Text = it.Name,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(it.Info))
        {
            sp.Children.Add(new TextBlock
            {
                Text = Typo.Nbsp(it.Info),
                FontSize = 12,
                Foreground = B("Sub"),
                Opacity = 0.82,
                Margin = new Thickness(0, 1, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var launchArrow = new TextBlock
        {
            Text = "\uE8A7",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 11,
            Foreground = B("Sub"),
            Opacity = 0.55,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 1, 2, 0),
            IsHitTestVisible = false
        };
        Grid.SetColumn(launchArrow, 2);

        tile.MouseEnter += (_, _) => { launchArrow.Foreground = B("Accent"); launchArrow.Opacity = 1.0; };
        tile.MouseLeave += (_, _) => { launchArrow.Foreground = B("Sub"); launchArrow.Opacity = 0.55; };

        var menu = new ContextMenu();
        foreach (var (text, act, done) in it.Menu)
        {
            var mi = new MenuItem { Header = text };
            var a = act; var d = done;
            mi.Click += (_, _) => { a(); if (d != null) { _settings.Save(); BuildQuickAdv(); SetStatus(d); } };
            menu.Items.Add(mi);
        }

        var more = new Button
        {
            Content = "\uE712",
            FontFamily = (FontFamily)FindResource("Icons"),
            Style = (Style)PageQuick.FindResource("GhostCompact"),
            Margin = new Thickness(2, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Действия с плиткой"
        };
        Grid.SetColumn(more, 3);
        if (menu.Items.Count > 0)
        {
            tile.ContextMenu = menu;
            more.ContextMenu = menu;
            more.Click += (_, e) =>
            {
                e.Handled = true;
                menu.PlacementTarget = more;
                menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
                menu.IsOpen = true;
            };
        }
        else
        {
            more.Visibility = Visibility.Collapsed;
        }

        g.Children.Add(icon);
        g.Children.Add(sp);
        g.Children.Add(launchArrow);
        g.Children.Add(more);
        tile.Content = g;
        tile.Click += (_, _) => QuickOpen(it.Name, it.File, it.Args);
        return tile;
    }

    private void BuildQuickAdv()
    {
        EnsureQuickUiWired();
        string curSearch = QuickSearch.Text ?? "";
        if (!string.Equals(curSearch, _quickLastSearchText, StringComparison.Ordinal))
        {
            _quickLastSearchText = curSearch;
            QuickSearchHint.Visibility = curSearch.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            QuickSearchClear.Visibility = curSearch.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (curSearch.Length > 0)
            {
                if (_quickSearchDebounce == null)
                {
                    _quickSearchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                    _quickSearchDebounce.Tick += (_, _) =>
                    {
                        _quickSearchDebounce.Stop();
                        BuildQuickAdvCore();
                    };
                }
                _quickSearchDebounce.Stop();
                _quickSearchDebounce.Start();
                return;
            }
        }
        _quickSearchDebounce?.Stop();
        BuildQuickAdvCore();
    }

    private void BuildQuickAdvCore()
    {
        EnsureQuickUiWired();
        QuickAdvList.Children.Clear();

        // «Меню как в Windows 10» — то же, что в «Контекстном меню», чтобы включать в один клик
        if (ShowMenuToggleInQuick)   // переключатель вида меню живёт в «Контекстном меню» — здесь не дублируем
        {
            var row = new Border { Style = (Style)FindResource("RowStatic") };
            var dp = new DockPanel();
            var sw = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = ShellMenu.ClassicEnabled(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(sw, Dock.Left);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "Меню правой кнопки как в Windows 10", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text") });
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp("Правый щелчок сразу открывает полное меню, без «Показать дополнительные параметры»."),
                                            Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 3, 0, 0) });
            dp.Children.Add(sw); dp.Children.Add(sp); row.Child = dp;
            bool guard = false;
            void RevertSwitch(bool on) { guard = true; sw.IsChecked = !on; guard = false; }
            async Task ApplyAsync(bool on)
            {
                try
                {
                    if (!await Busy(on ? "Включаю меню правой кнопки как в Windows 10…" : "Включаю меню Windows 11…", () => { ShellMenu.SetClassic(on); ShellMenu.RestartExplorer(); }, adminRequired: false))
                    { RevertSwitch(on); return; }
                    SetStatus(on ? "Меню правой кнопки как в Windows 10 включено" : "Меню Windows 11 включено");
                }
                catch (Exception ex) { Log.Warn("Вид меню: " + ex.Message); }
            }
            void Apply(bool on)
            {
                if (guard) return;
                if (_busy || _externalJobActive)
                {
                    EnqueueOrRun(
                        on ? "Классическое меню (Windows 10)" : "Меню Windows 11",
                        () => ApplyAsync(on),
                        "menu:classic",
                        onCancel: () => RevertSwitch(on));
                    return;
                }
                Fire(() => ApplyAsync(on), "Вид меню");
            }
            sw.Checked += (_, _) => Apply(true); sw.Unchecked += (_, _) => Apply(false);
            QuickAdvList.Children.Add(row);
        }

        var chosen = QuickChosen().ToHashSet();
        var custom = (_settings.QuickCustom ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.Name) && !string.IsNullOrWhiteSpace(c.Target)).ToList();
        var chosenCatalog = QuickCatalog.Where(p => chosen.Contains(p.Id)).ToList();
        int sysCount = chosenCatalog.Count(p => p.Group == "Система");
        int toolsCount = chosenCatalog.Count(p => p.Group == "Инструменты");
        int paramsCount = chosenCatalog.Count(p => p.Group == "Параметры");
        int total = chosenCatalog.Count + custom.Count;

        // Обновляем счётчики вкладок категорий и боковой панели
        QuickCatAllCount.Text = total.ToString();
        QuickCatMyCount.Text = custom.Count.ToString();
        QuickCatSysCount.Text = sysCount.ToString();
        QuickCatToolsCount.Text = toolsCount.ToString();
        QuickCatParamsCount.Text = paramsCount.ToString();
        QuickCatMy.Visibility = custom.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (custom.Count == 0 && _quickCat == "Мои")
            SelectQuickCategoryTab(QuickCatAll, null);

        QuickCount.Text = total.ToString();
        QuickCountInfo.Text = total == 0
            ? "Список пуст."
            : custom.Count > 0
                ? $"Из них ваших: {custom.Count}. Нажмите на плитку, чтобы открыть."
                : "Нажмите на любую плитку, чтобы открыть.";

        // Поиск: по названию и пояснению; при поиске показываем и окна каталога, которых нет в списке
        string q = QuickSearch.Text.Trim();
        QuickSearchHint.Visibility = QuickSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        QuickSearchClear.Visibility = QuickSearch.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        bool Match(params string?[] s) => q.Length == 0 || s.Any(x => !string.IsNullOrEmpty(x) && x.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        bool CategoryVisible(string group) => _quickCat == null || string.Equals(_quickCat, group, StringComparison.Ordinal);

        if (total == 0 && q.Length == 0)
        {
            QuickAdvList.Children.Add(BuildQuickEmptyState(
                "Список быстрого доступа пуст",
                "Отметьте нужные окна Windows или добавьте свою программу, папку или сайт справа.",
                "Выбрать окна Windows", EditQuick));
            return;
        }

        bool first = QuickAdvList.Children.Count == 0;
        int shown = 0;
        void AddGroup(string title, IEnumerable<QuickItem> source, bool showHeader)
        {
            var list = source.Where(x => Match(x.Name, x.Info, x.DetailTip)).ToList();
            if (list.Count == 0) return;
            shown += list.Count;
            if (showHeader)
            {
                var (head, cnt) = ListHeader(title, first);
                cnt.Inlines.Add(new System.Windows.Documents.Run($"{list.Count}"));
                QuickAdvList.Children.Add(head);
            }
            var grid = new QuickTilePanel { Margin = new Thickness(0, showHeader ? 0 : (first ? 4 : 16), 0, 0) };
            first = false;
            foreach (var it in list)
                grid.Children.Add(CreateQuickTile(it));
            QuickAdvList.Children.Add(grid);
        }

        bool showGroupHeaders = _quickCat == null || q.Length > 0;

        if (Environment.IsPrivilegedProcess)
        {
            var notice = new Border
            {
                Background = B("AccentSoft"),
                BorderBrush = B("Accent"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, first ? 2 : 10, 0, 10)
            };
            var ndp = new DockPanel();
            var nIcon = new TextBlock
            {
                Text = "\uE72E",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 14,
                Foreground = B("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(nIcon, Dock.Left);
            ndp.Children.Add(nIcon);
            ndp.Children.Add(new TextBlock
            {
                Text = "Ваши плитки скрыты в режиме администратора из соображений безопасности. Перезапустите Merno в обычном режиме, чтобы ими пользоваться.",
                FontSize = 12.5,
                FontWeight = FontWeights.Medium,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            notice.Child = ndp;
            QuickAdvList.Children.Add(notice);
            first = false;
        }

        // Свои — первой группой: их добавили сами, они нужнее всего
        if (CategoryVisible("Мои"))
        {
            AddGroup("Мои", custom.Select(c =>
            {
                var item = c;
                string cName = c.Name ?? "", cTarget = c.Target ?? "";
                var kind = QuickKind(cTarget);
                string path = TrustedPaths.ExpandUserText(cTarget.Trim().Trim('"'));
                string ext = Path.GetExtension(path);
                string kindLabel = kind switch
                {
                    "web" => "Сайт",
                    "dir" => "Папка",
                    "uri" => "Ссылка",
                    _ => ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)
                         || ext.Equals(".com", StringComparison.OrdinalIgnoreCase)
                         || ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase)
                         || ext.Equals(".bat", StringComparison.OrdinalIgnoreCase)
                         || ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase)
                        ? "Программа"
                        : "Файл"
                };
                var glyph = kind switch { "web" => "\uE774", "dir" => "\uE8B7", "uri" => "\uE71B", _ => "\uE8E5" };
                ImageSource? img = null;
                var menu = new List<(string, Action, string?)>();
                if (kind is "file" or "dir")
                    menu.Add(("Открыть расположение", () =>
                    {
                        try
                        {
                            if (kind == "dir") QuickOpen(cName, path, null);
                            else if (File.Exists(path) && Path.GetDirectoryName(path) is string dir) Sh.Open(dir);
                            else SetStatus("Файл не найден. Возможно, его переместили");
                        }
                        catch (Exception ex) { Log.Warn("Открыть расположение: " + ex.Message); }
                    }, null));
                menu.Add(("Убрать из списка", () => _settings.QuickCustom = (_settings.QuickCustom ?? new()).Where(x => !(x.Name == item.Name && x.Target == item.Target)).ToList(),
                          $"Убрано из списка: «{cName}»"));
                string detailTip = $"{cName} ({kindLabel.ToLowerInvariant()})\n{cTarget}";
                return new QuickItem(cName, kindLabel, glyph, img, cTarget, null, menu.ToArray(), DetailTip: detailTip);
            }), showGroupHeaders);
        }

        foreach (var grp in chosenCatalog.GroupBy(p => p.Group))
        {
            if (!CategoryVisible(grp.Key)) continue;
            AddGroup(grp.Key, grp.Select(p =>
            {
                var id = p.Id;
                var tip = QuickTip.GetValueOrDefault(id);
                return new QuickItem(p.Name, QuickInfo.GetValueOrDefault(id), QuickGlyphs.GetValueOrDefault(id) ?? QuickGlyph(p.Group), null, p.File, p.Args,
                    new (string, Action, string?)[] { ("Убрать из списка", () => _settings.QuickPanels = QuickChosen().Where(x => x != id).ToList(), $"Убрано из списка: «{p.Name}»") },
                    PreferGlyph: false, IconSpec: WinIconSpec.GetValueOrDefault(id),
                    DetailTip: string.IsNullOrWhiteSpace(tip) ? null : $"{p.Name}\n{tip}");
            }), showGroupHeaders);
        }

        if (q.Length > 0)
        {
            // При поиске — и то, что убрано из списка: открыть сразу или вернуть в список
            foreach (var grp in QuickCatalog.Where(p => !chosen.Contains(p.Id)).GroupBy(p => p.Group))
            {
                if (!CategoryVisible(grp.Key)) continue;
                AddGroup("Нет в вашем списке · " + grp.Key, grp.Select(p =>
                {
                    var id = p.Id;
                    var tip = QuickTip.GetValueOrDefault(id);
                    return new QuickItem(p.Name, QuickInfo.GetValueOrDefault(id), QuickGlyphs.GetValueOrDefault(id) ?? QuickGlyph(p.Group), null, p.File, p.Args,
                        new (string, Action, string?)[] { ("Добавить в список", () => _settings.QuickPanels = QuickChosen().Append(id).Distinct().ToList(), $"Добавлено в список: «{p.Name}»") },
                        PreferGlyph: false, IconSpec: WinIconSpec.GetValueOrDefault(id),
                        DetailTip: string.IsNullOrWhiteSpace(tip) ? null : $"{p.Name}\n{tip}");
                }), showHeader: true);
            }

            if (shown == 0)
            {
                if (_quickCat != null)
                {
                    int otherMatches = custom.Count(c => Match(c.Name, c.Target))
                        + QuickCatalog.Count(p => Match(p.Name, QuickInfo.GetValueOrDefault(p.Id), QuickTip.GetValueOrDefault(p.Id)));
                    if (otherMatches > 0)
                    {
                        QuickAdvList.Children.Add(BuildQuickEmptyState(
                            $"В разделе «{_quickCat}» ничего не нашлось",
                            $"По запросу «{q}» есть совпадения в других разделах.",
                            $"Показать во всех разделах ({otherMatches})",
                            () => { SelectQuickCategoryTab(QuickCatAll, null); BuildQuickAdv(); }));
                        return;
                    }
                }
                QuickAdvList.Children.Add(BuildQuickEmptyState(
                    $"По запросу «{q}» ничего не нашлось",
                    "Попробуйте другое слово — например, «реестр», «звук», «сеть» или «диск».",
                    "Сбросить поиск",
                    () => { QuickSearch.Text = ""; QuickSearch.Focus(); }));
            }
        }
        else if (shown == 0 && _quickCat != null)
        {
            QuickAdvList.Children.Add(BuildQuickEmptyState(
                $"В разделе «{_quickCat}» пока пусто",
                "Отметьте нужные окна Windows в каталоге, чтобы вернуть их в быстрый доступ.",
                "Выбрать окна Windows", EditQuick));
        }
    }

    // ───────── карточка «Добавить своё» в боковой панели ─────────
    private bool _quickNameAuto = true;   // название подставлено само — его можно менять вслед за путём

    private void InitQuickAdd()
    {
        void Kind()
        {
            bool web = QuickAddWeb.IsChecked == true;
            QuickAddBrowse.Visibility = web ? Visibility.Collapsed : Visibility.Visible;
            QuickAddTargetLabel.Text = web ? "Адрес сайта" : QuickAddDir.IsChecked == true ? "Папка" : "Программа или ярлык";
            QuickAddTarget.ToolTip = web ? "Например: https://www.youtube.com" : "Нажмите «Обзор…» или вставьте путь";
            QuickAddValidate();
        }
        foreach (var rb in new[] { QuickAddExe, QuickAddDir, QuickAddWeb }) rb.Checked += (_, _) => Kind();

        QuickAddBrowse.Click += (_, _) =>
        {
            if (QuickAddDir.IsChecked == true)
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Какую папку открывать" };
                if (dlg.ShowDialog(this) == true) QuickAddTarget.Text = dlg.FolderName;
            }
            else
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Программы и ярлыки|*.exe;*.lnk;*.url;*.msc;*.cpl;*.bat;*.cmd|Все файлы|*.*" };
                if (dlg.ShowDialog(this) == true) QuickAddTarget.Text = dlg.FileName;
            }
        };
        QuickAddTarget.TextChanged += (_, _) =>
        {
            if (_quickNameAuto) { var n = QuickAutoName(QuickAddTarget.Text); _quickNameAutoSet = true; QuickAddName.Text = n; _quickNameAutoSet = false; }
            QuickAddValidate();
        };
        QuickAddName.TextChanged += (_, _) => { if (!_quickNameAutoSet) _quickNameAuto = QuickAddName.Text.Length == 0; QuickAddValidate(); };
        QuickAddBtn.Click += (_, _) =>
        {
            var t = QuickAddValue();
            if (!QuickAddValidate() || t.Length == 0) return;
            var n = QuickAddName.Text.Trim();
            if (n.Length == 0) n = QuickAutoName(t);
            (_settings.QuickCustom ??= new()).Add(new QuickCustom { Name = n, Target = t });
            QuickKindCache.TryRemove(t, out _);
            _settings.Save();
            _quickNameAuto = true; QuickAddTarget.Text = ""; QuickAddName.Text = "";
            QuickSearch.Text = "";
            if (_quickCat != null && _quickCat != "Мои")
            {
                QuickCatMy.Visibility = Visibility.Visible;
                SelectQuickCategoryTab(QuickCatMy, "Мои");
            }
            BuildQuickAdv();
            SetStatus($"«{n}» добавлено в «Мои»");
        };
        Kind();
    }
    private bool _quickNameAutoSet;

    private string QuickAddTargetText() => QuickAddTarget.Text.Trim().Trim('"');

    private string QuickAddValue()
    {
        var t = QuickAddTargetText();
        if (QuickAddWeb.IsChecked == true && t.Length > 0 && !t.Contains("://")) t = "https://" + t;
        return t;
    }

    /// <summary>Название из пути: имя файла, папки или адрес сайта без www.</summary>
    private string QuickAutoName(string target)
    {
        var t = (target ?? "").Trim().Trim('"');
        if (t.Length == 0) return "";
        try
        {
            if (QuickAddWeb.IsChecked == true || t.Contains("://"))
            {
                var u = new Uri(t.Contains("://") ? t : "https://" + t);
                var h = u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host;
                return h.Length > 0 ? char.ToUpper(h[0]) + h[1..] : "";
            }
            var p = t.TrimEnd('\\', '/');
            var name = QuickAddDir.IsChecked == true ? Path.GetFileName(p) : Path.GetFileNameWithoutExtension(p);
            return string.IsNullOrEmpty(name) ? p : name;
        }
        catch { return ""; }
    }

    private bool QuickAddValidate()
    {
        var t = QuickAddValue();
        string? err = null;
        if (t.Length > 0)
        {
            var path = TrustedPaths.ExpandUserText(t);
            if (QuickAddWeb.IsChecked == true)
            {
                if (!Uri.TryCreate(t, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https") || !u.Host.Contains('.')) err = "Похоже, это не адрес сайта";
            }
            else if (QuickAddDir.IsChecked == true) { if (!Directory.Exists(path)) err = "Такой папки нет"; }
            else if (!(path.Contains(':') && !path.Contains('\\')) && !File.Exists(path)) err = "Файл не найден";
        }
        QuickAddErr.Text = err ?? "";
        QuickAddErr.Visibility = err == null ? Visibility.Collapsed : Visibility.Visible;
        bool ok = t.Length > 0 && err == null;
        QuickAddBtn.IsEnabled = ok;
        return ok;
    }

    /// <summary>Окно «Мои окна Windows»: отметить окна из каталога. Свои пункты добавляются в боковой панели.</summary>
    private void EditQuick()
    {
        var chosen = QuickChosen().ToHashSet();
        var checks = new List<(CheckBox Cb, QuickPanel P)>();
        var checkStyle = TryFindResource("Check") as Style;
        var list = new StackPanel { Margin = new Thickness(24, 0, 24, 12) };
        foreach (var grp in QuickCatalog.GroupBy(p => p.Group))
        {
            list.Children.Add(new TextBlock { Text = grp.Key, Style = (Style)FindResource("H2"), FontSize = 18, Margin = new Thickness(0, 16, 0, 6) });
            var wrap = new WrapPanel();
            foreach (var p in grp)
            {
                var cb = new CheckBox { Style = checkStyle, IsChecked = chosen.Contains(p.Id), Width = 270, Margin = new Thickness(0, 4, 8, 4),
                                        Content = new TextBlock { Text = p.Name, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap },
                                        ToolTip = QuickTip.GetValueOrDefault(p.Id) ?? QuickInfo.GetValueOrDefault(p.Id) };
                checks.Add((cb, p)); wrap.Children.Add(cb);
            }
            list.Children.Add(wrap);
        }

        var root = new DockPanel { Background = B("Bg") };
        var headPanel = new StackPanel { Margin = new Thickness(24, 20, 24, 8) };
        headPanel.Children.Add(new TextBlock { Text = "Мои окна Windows", Style = (Style)FindResource("H2"), FontSize = 18 });
        headPanel.Children.Add(new TextBlock { Text = "Отметьте, что показывать в «Быстром доступе». Свои программы и сайты добавляются справа на странице.",
                                               Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 4, 0, 0) });
        DockPanel.SetDock(headPanel, Dock.Top);
        root.Children.Add(headPanel);
        var foot = new DockPanel { Margin = new Thickness(24, 12, 24, 20) };
        DockPanel.SetDock(foot, Dock.Bottom);
        var ok = new Button { Content = "Сохранить", Style = (Style)FindResource("Primary"), Margin = new Thickness(8, 0, 0, 0) };
        var cancel = new Button { Content = "Отмена", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        // «Отметить все» и «Снять все» рядом — вместо «Вернуть по умолчанию»
        var all = new Button { Content = "Отметить все", Style = (Style)FindResource("Link"), VerticalAlignment = VerticalAlignment.Center };
        var none = new Button { Content = "Снять все", Style = (Style)FindResource("Link"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
        all.Click += (_, _) => { foreach (var (cb, _) in checks) cb.IsChecked = true; };
        none.Click += (_, _) => { foreach (var (cb, _) in checks) cb.IsChecked = false; };
        var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(all); left.Children.Add(none);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(cancel); right.Children.Add(ok);
        DockPanel.SetDock(right, Dock.Right);
        foot.Children.Add(right); foot.Children.Add(left);
        root.Children.Add(foot);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list });

        var win = new Window
        {
            Title = "Быстрый доступ (Merno)", Owner = this, Width = 660, Height = Math.Min(620, SystemParameters.WorkArea.Height - 40),
            MinWidth = 500, MinHeight = 380, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = B("Bg"), Foreground = B("Text"), FontFamily = FontFamily, FontSize = 14,
            ShowInTaskbar = false, ResizeMode = ResizeMode.CanResize, Content = root
        };
        win.SourceInitialized += (_, _) => DarkTitleBar(win);
        ok.Click += (_, _) => win.DialogResult = true;
        if (win.ShowDialog() != true) return;
        _settings.QuickPanels = checks.Where(x => x.Cb.IsChecked == true).Select(x => x.P.Id).ToList();
        _settings.Save();
        BuildQuickAdv();
        SetStatus("Список «Быстрого доступа» сохранён");
    }
}
