// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// «Поиск» (пункт меню, Ctrl+F, Ctrl+K): разделы, отдельные функции, программы каталога, настройки Windows, окна «Быстрого доступа» и поиск в winget.
// Нажатие на результат открывает раздел и подсвечивает нужную строку — так же, как «Где исправить →».
public partial class MainWindow
{
    private sealed record SearchHit(
        string Kind,
        string Title,
        string Sub,
        string Keys,
        Action Go,
        AppItem? App = null,
        string? IconSpec = null,
        string? Glyph = null);

    private static readonly string[] PopularSearchQueries =
        { "частота", "автозагрузка", "Opera", "ОЗУ", "масштаб" };

    private List<SearchHit>? _searchIndex;
    private bool? _searchIndexAdvanced;
    private long _searchIndexMutation = -1;
    private bool _searchWired;
    private System.Windows.Threading.DispatcherTimer? _globalSearchDebounce;
    private readonly List<string> _searchRecent = new();
    private readonly List<(Border Row, Action Activate)> _searchRows = new();
    private int _searchSelectedIdx = -1;
    private int _wingetSearchGen;
    private bool _searchWingetChecked;

    private void FlushGlobalSearchDebounce()
    {
        if (_globalSearchDebounce is { IsEnabled: true })
        {
            _globalSearchDebounce.Stop();
            RenderGlobalSearch();
        }
    }

    private void ScheduleGlobalSearch()
    {
        SyncGlobalHint();
        _wingetSearchGen++;
        if (GlobalSearch.Text.Trim().Length == 0)
        {
            _globalSearchDebounce?.Stop();
            RenderGlobalSearch();
            return;
        }
        if (_globalSearchDebounce == null)
        {
            _globalSearchDebounce = new System.Windows.Threading.DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(90)
            };
            _globalSearchDebounce.Tick += (_, _) =>
            {
                _globalSearchDebounce.Stop();
                RenderGlobalSearch();
            };
        }
        _globalSearchDebounce.Stop();
        _globalSearchDebounce.Start();
    }

    private void InitGlobalSearch()
    {
        if (_searchWired) return;
        _searchWired = true;
        GlobalSearch.TextChanged += (_, _) => ScheduleGlobalSearch();
        GlobalSearch.GotKeyboardFocus += (_, _) => SyncGlobalHint();
        GlobalSearch.LostKeyboardFocus += (_, _) => SyncGlobalHint();
        GlobalSearchClear.Click += (_, _) =>
        {
            GlobalSearch.Text = "";
            GlobalSearch.Focus();
        };
        GlobalSearch.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                _globalSearchDebounce?.Stop();
                if (GlobalSearch.Text.Length > 0) GlobalSearch.Text = "";
                else GoBack();
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                FlushGlobalSearchDebounce();
                MoveSearchSelection(+1);
                e.Handled = true;
            }
            else if (e.Key == Key.Up)
            {
                FlushGlobalSearchDebounce();
                MoveSearchSelection(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                FlushGlobalSearchDebounce();
                if (_searchSelectedIdx >= 0 && _searchSelectedIdx < _searchRows.Count)
                {
                    RecordSearchRecent(GlobalSearch.Text);
                    _searchRows[_searchSelectedIdx].Activate();
                    e.Handled = true;
                }
            }
        };
        PageSearch.IsVisibleChanged += (_, _) =>
        {
            if (!PageSearch.IsVisible)
            {
                _globalSearchDebounce?.Stop();
                _wingetSearchGen++;
                return;
            }
            if (_searchIndexAdvanced != _settings.Advanced || _searchIndexMutation != Uninstall.MutationVersion)
                _searchIndex = null;   // каталог мог поменяться (расширенный режим, установленные программы)
            _globalSearchDebounce?.Stop();
            RenderGlobalSearch();
            _ = LoadInstalledForSearchAsync();
            Dispatcher.BeginInvoke(new Action(() => { GlobalSearch.Focus(); GlobalSearch.SelectAll(); }), System.Windows.Threading.DispatcherPriority.Input);
        };
        // Ctrl+F и Ctrl+K открывают глобальный поиск из любого раздела
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.Control) return;
            if (e.Key != Key.F && e.Key != Key.K) return;
            OpenGlobalSearch();
            e.Handled = true;
        };
    }

    private void OpenGlobalSearch()
    {
        if (PageSearch.Visibility != Visibility.Visible)
        {
            NavSearch.IsChecked = true;
            if (PageSearch.Visibility != Visibility.Visible) ShowPage(PageSearch);
            if (GlobalSearch.Text.Length > 0) GlobalSearch.Text = "";
        }
        Dispatcher.BeginInvoke(new Action(() =>
        {
            GlobalSearch.Focus();
            GlobalSearch.SelectAll();
        }), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void SyncGlobalHint()
    {
        GlobalSearchHint.Visibility = GlobalSearch.Text.Length == 0 && !GlobalSearch.IsKeyboardFocused
            ? Visibility.Visible
            : Visibility.Collapsed;
        GlobalSearchClear.Visibility = GlobalSearch.Text.Length > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void RecordSearchRecent(string? query) => AddRecentQuery(_searchRecent, query);

    internal static void AddRecentQuery(List<string> recent, string? query, int max = 5)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0 || max <= 0) return;
        for (int i = recent.Count - 1; i >= 0; i--)
        {
            if (string.Equals(recent[i], q, StringComparison.CurrentCultureIgnoreCase))
                recent.RemoveAt(i);
        }
        recent.Insert(0, q);
        if (recent.Count > max)
            recent.RemoveRange(max, recent.Count - max);
    }

    internal static List<AppItem> DeduplicateWingetResults(
        IEnumerable<AppItem> wingetResults,
        IEnumerable<AppItem> shownCatalogApps,
        IEnumerable<string> installedNames,
        int limit = 6)
    {
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
        foreach (var c in shownCatalogApps)
        {
            if (!string.IsNullOrWhiteSpace(c.winget)) seenIds.Add(c.winget);
            if (!string.IsNullOrWhiteSpace(c.name)) seenNames.Add(c.name);
        }
        foreach (var inst in installedNames)
        {
            if (!string.IsNullOrWhiteSpace(inst)) seenNames.Add(inst);
        }

        var result = new List<AppItem>();
        foreach (var a in wingetResults)
        {
            if (string.IsNullOrWhiteSpace(a.name)) continue;
            if (Apps.IsYandex(a.name) || (a.winget != null && Apps.IsYandex(a.winget))) continue;
            if (!string.IsNullOrWhiteSpace(a.winget) && !seenIds.Add(a.winget)) continue;
            if (!seenNames.Add(a.name)) continue;
            result.Add(a);
            if (result.Count >= limit) break;
        }
        return result;
    }

    private List<SearchHit> BuildSearchIndex()
    {
        var list = new List<SearchHit>();
        void Sec(string title, string sub, string keys, string page, string? target = null, string glyph = "\uE71D") =>
            list.Add(new SearchHit("Раздел", title, sub, keys, () => OpenFeature(page, target), Glyph: glyph));

        Sec("Мастер настройки", "Обзор → оптимизация, внешний вид и встроенные приложения, компоненты и программы, драйверы и обновления", "настройка windows оптимизировать оптимизация режим игровой обычный свой набор первый запуск переустановка мастер", "PageFirstRun", glyph: "\uE90F");
        Sec("Главная", "Обзор → проверка компьютера, обновления и советы", "проверить советы главная", "PageHome", glyph: "\uE80F");
        Sec("Мой компьютер", "Обзор → процессор, память, видеокарта, диски, сеть", "сведения характеристики железо процессор озу память видеокарта диск mac ip сеть адаптер скопировать", "Pc", glyph: "\uE7F4");
        Sec("Монитор", "Мой компьютер → частота экрана", "частота герц гц hz экран монитор 144 165 240", "Pc", "MonList", glyph: "\uE7F4");
        Sec("Температура", "Мой компьютер → температура процессора и видеокарты", "температура нагрев перегрев градусы", "Pc", "SysTemps", glyph: "\uE9CA");
        Sec("Каталог", "Программы → установить программы", "программы каталог установить скачать обновить браузер", "PageApps", "AppsList", glyph: "\uE71D");
        Sec("Обновления", "Программы → доступные обновления установленных программ", "обновления программ winget обновить все", "PageAppUpdates", glyph: "\uE895");
        Sec("Приложения Windows", "Программы → Установленные → Приложения Windows (встроенные и Microsoft Store)", "приложения windows store магазин uwp встроенные кодеки", "PageStore", glyph: "\uE719");
        Sec("Установленные", "Программы → удаление программ и приложений Windows", "удалить программы деинсталляция uninstall edge onedrive", "PageUninstall", glyph: "\uE74D");
        Sec("Компоненты и DLL", "Программы → Visual C++, DirectX и .NET для игр", "компоненты visual c++ directx net java physx библиотеки игры не запускается msvcp140 vcruntime140 d3dx9 dll", "PageRuntime", glyph: "\uE950");
        Sec("Драйверы", "Система → видеокарта, звук, плата и другие устройства", "драйвер nvidia amd intel видеокарта звук мышь клавиатура", "PageDrivers", glyph: "\uE964");
        Sec("Обновления Windows", "Система → обновления системы и драйверов, активация", "центр обновления update активация лицензия", "Windows", glyph: "\uE895");
        Sec("Автозагрузка", "Система → что запускается вместе с Windows", "автозапуск загрузка старт startup", "PageStartup", "StartList", glyph: "\uE7E8");
        Sec("Диск", "Очистка временных файлов и анализ тяжёлых папок", "очистка мусор временные файлы место диск temp папки оптимизация trim дефрагментация", "PageClean", "CleanList", glyph: "\uEDA2");
        Sec("Умный аудит", "Диски с нехваткой места, перенос на HDD, корзина, локальные нейросети, защита автозагрузки, PATH и хвосты SDK", "умный аудит мало места ssd hdd перенос диск корзина path загрузки автозагрузка sdk python ollama нейросети модели gguf gemini nano lm studio huggingface deepseek архивы iso", "PageSmartAudit", glyph: "\uE9D9");
        Sec("Обслуживание", "Инструменты → быстрые действия и таймер выключения", "инструменты обслуживание проводник dns диспетчер задач монитор ресурсов таймер", "PageTools", glyph: "\uE90F");
        Sec("Быстрый доступ", "Инструменты → окна Windows и твои программы, папки и сайты", "окна панель управления", "PageQuick", glyph: "\uE8A9");
        Sec("Настройки Windows", "Система → для опытных: каждая настройка отдельно", "твики телеметрия реклама", "PageTweaks", glyph: "\uE713");
        Sec("Контекстное меню", "Система → для опытных: меню правой кнопки", "правая кнопка меню классическое", "PageMenu", glyph: "\uE700");
        Sec("Частые вопросы", "Как начать и что делать, если что-то пошло не так", "помощь инструкция справка", "PageHelp", glyph: "\uE897");
        Sec("Связаться с нами", "Ошибка, идея или вопрос", "написать поддержка отзыв ошибка баг", "Contact", glyph: "\uE715");
        Sec("Настройки", "Обновления Merno, автозапуск, расширенный режим", "параметры merno расширенный режим", "Settings", glyph: "\uE713");
        Sec("Внешний вид", "Тема и значок приложения", "тема цвет значок иконка", "Look", glyph: "\uE790");
        Sec("Размер интерфейса", "Настройки → масштаб шрифта и элементов", "масштаб размер шрифт интерфейс dpi", "Settings", "RowUiScale", glyph: "\uE740");
        Sec("Ограничить скорость скачивания", "Настройки → ограничение скорости загрузки программ", "скорость скачивание загрузка интернет лимит ограничить", "Settings", "RowNetLimit", glyph: "\uE896");
        Sec("Перенос на другой компьютер", "Настройки → сохранить и перенести настройки и список программ", "перенос экспорт импорт бэкап настройки другой компьютер пк", "Settings", "RowTransfer", glyph: "\uE8C8");
        Sec("Откат изменений", "Инструменты → вернуть сохранённые настройки и изменения", "отменить вернуть откат восстановить точка восстановления", "PageRollback", "BakList", glyph: "\uE7A7");
        Sec("Журнал", "Инструменты → подробная запись действий Merno по шагам", "лог log история", "PageLog", glyph: "\uE81C");
        Sec("Версия и лицензия", "Версия, авторы и лицензия", "версия about авторы разработчики лицензия", "Settings", "RowUpdate", glyph: "\uE946");

        // реальные действия разделов «Инструменты» и «Диск»
        list.Add(new SearchHit(
            "Инструмент",
            "Перезапустить Проводник",
            "Инструменты",
            "проводник explorer панель задач завис рабочий стол",
            () => OpenFeature("PageTools", "BtnToolsExplorer"),
            Glyph: "\uE72C"));
        list.Add(new SearchHit(
            "Инструмент",
            "Очистить кэш DNS",
            "Инструменты",
            "dns днс сайты адреса интернет кэш",
            () => OpenFeature("PageTools", "BtnToolsDns"),
            Glyph: "\uE774"));
        list.Add(new SearchHit(
            "Диагностика",
            "Почему тормозит",
            "Обзор",
            "почему тормозит лагает медленно озу память ram кэш cpu процессор диск автозагрузка нагрузка",
            () =>
            {
                ShowPageByName("PageHome");
                Fire(() => RunWhySlowAsync(), "Почему тормозит");
            },
            Glyph: "\uE9D9"));
        list.Add(new SearchHit(
            "Инструмент",
            "Таймер выключения ПК",
            "Инструменты",
            "таймер выключение пк компьютер выключить сон через минут часов",
            () => OpenFeature("PageTools", "ToolsShutdownPanel"),
            Glyph: "\uE823"));

        try
        {
            foreach (var a in Apps.Load().Where(a => a.tab == null && !Apps.IsYandex(a.name) && (a.winget == null || !Apps.IsYandex(a.winget)) && (_ctx.S == null || Apps.Fits(a, _ctx.S))))
            {
                string name = a.name;
                list.Add(new SearchHit("Программа", a.name, a.category ?? "Программы", a.desc ?? "", () => { ShowPageByName("PageApps"); HighlightTitle(PageApps, name); }, App: a));
            }
        }
        catch (Exception ex) { Log.Skip("Поиск, программы: " + ex.Message); }

        if (_settings.Advanced)
            foreach (var t in _tweaks.Where(t => t.Applicable(_ctx.S)))
            {
                string name = t.Name;
                list.Add(new SearchHit("Настройка Windows", t.Name, t.Cat, t.Desc ?? "", () => { ShowPageByName("PageTweaks"); HighlightTitle(PageTweaks, name); }, Glyph: "\uE713"));
            }

        foreach (var q in QuickCatalog)
        {
            var p = q;
            var glyph = QuickGlyphs.GetValueOrDefault(q.Id) ?? QuickGlyph(q.Group);
            list.Add(new SearchHit("Окно Windows", q.Name, "Быстрый доступ · " + q.Group, q.File, () => QuickOpen(p.Name, p.File, p.Args), Glyph: glyph));
        }
        // программы на этом компьютере (как в «Удалить»): Chrome, Telegram, Steam… — открыть «Удалить» с этой строкой
        foreach (var a in _searchInstalled ?? _unApps)
        {
            if (string.IsNullOrWhiteSpace(a.Name) || a.System) continue;
            string name = a.Name;
            bool builtin = BuiltinFor(a) is BuiltinApp bi && bi.TweakId == null;   // встроенное из списка — в своём разделе «Удалить»
            list.Add(new SearchHit("Установлена", a.Name, "Удалить · " + (string.IsNullOrEmpty(a.Publisher) ? a.Source : a.Publisher), a.Pkg ?? "",
                                   () => OpenUninstallFor(builtin ? BuiltinFor(a)?.Name ?? name : name, builtin), IconSpec: a.Icon ?? ""));
        }
        // встроенные приложения Windows из списка (Outlook, Xbox, Погода…) — даже если их сейчас не нашли
        var have = new HashSet<string>(list.Where(h => h.Kind == "Установлена").Select(h => h.Title), StringComparer.CurrentCultureIgnoreCase);
        foreach (var b in Uninstall.Builtin.Where(b => !have.Contains(b.Name)))
        {
            string name = b.Name;
            var pkgIcon = Uninstall.PackagesOf(b, _unApps).Select(p => p.Icon).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
            if (string.IsNullOrWhiteSpace(pkgIcon))
            {
                if (b.TweakId == "edge" || b.Name.Contains("Edge", StringComparison.OrdinalIgnoreCase)) pkgIcon = "msedge.exe";
                else if (b.TweakId == "onedrive" || b.Name.Contains("OneDrive", StringComparison.OrdinalIgnoreCase)) pkgIcon = "OneDrive.exe";
            }
            list.Add(new SearchHit("Приложение Windows", b.Name, "Удалить · встроенные приложения", string.Join(" ", b.Pkgs) + " " + b.Desc,
                                   () => OpenUninstallFor(name, b.TweakId == null), IconSpec: pkgIcon ?? ""));
        }
        _searchIndexAdvanced = _settings.Advanced;
        _searchIndexMutation = Uninstall.MutationVersion;
        return list;
    }

    private List<InstalledApp>? _searchInstalled;
    private bool _searchInstalledLoading;

    /// <summary>Список установленного собирается секунды — в фоне; когда готов, результаты дополняются сами.</summary>
    private async Task LoadInstalledForSearchAsync()
    {
        if (_searchInstalled != null || _searchInstalledLoading) return;
        if (_unLoaded) { _searchInstalled = _unApps; _searchIndex = null; RenderGlobalSearch(); return; }
        _searchInstalledLoading = true;
        try { var apps = await Task.Run(() => Uninstall.List() ?? new()); _searchInstalled = apps; }
        catch (Exception ex) { Log.Skip("Поиск, установленные программы: " + ex.Message); }
        finally { _searchInstalledLoading = false; }
        _searchIndex = null;
        if (PageSearch.IsVisible) RenderGlobalSearch();
    }

    /// <summary>«Удалить» с нужной строкой: вид (все / встроенные), фильтр по названию и подсветка, когда список построится.</summary>
    private void OpenUninstallFor(string name, bool builtin)
    {
        (builtin ? UnViewBuiltin : UnViewAll).IsChecked = true;
        UnFilter.Text = name;
        ShowPageByName("PageUninstall");
        HighlightTitle(PageUninstall, name);
    }

    /// <summary>Каждое слово запроса должно найтись в названии, пояснении или ключевых словах. Сначала — совпадения в начале названия.</summary>
    private IEnumerable<SearchHit> Find(string query)
    {
        _searchIndex ??= BuildSearchIndex();
        var words = (query ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return Enumerable.Empty<SearchHit>();
        bool Has(string? s, string w) => s != null && s.Contains(w, StringComparison.CurrentCultureIgnoreCase);
        return _searchIndex
            .Where(h => words.All(w => Has(h.Title, w) || Has(h.Sub, w) || Has(h.Keys, w)))
            .OrderBy(h => TitleRank(h.Title, words[0]))
            .ThenBy(h => KindRank(h.Kind))
            .ThenBy(h => h.Title.Length)
            .Take(60);
    }

    /// <summary>0 — название начинается с запроса, 1 — с него начинается слово («edge» → «Microsoft Edge»), 2 — где-то в названии, 3 — только в описании.</summary>
    internal static int TitleRank(string title, string w)
    {
        if (string.IsNullOrEmpty(title) || string.IsNullOrEmpty(w)) return 3;
        if (title.StartsWith(w, StringComparison.CurrentCultureIgnoreCase)) return 0;
        bool foundAny = false;
        int pos = 0;
        while (pos <= title.Length - w.Length)
        {
            int idx = title.IndexOf(w, pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            foundAny = true;
            if (idx == 0) return 1;
            bool prevIsWord = idx >= 2 && char.IsLowSurrogate(title[idx - 1]) && char.IsHighSurrogate(title[idx - 2])
                ? char.IsLetterOrDigit(title, idx - 2)
                : char.IsLetterOrDigit(title[idx - 1]);
            if (!prevIsWord) return 1;
            pos = idx + 1;
        }
        if (foundAny) return 2;
        return title.Contains(w, StringComparison.CurrentCultureIgnoreCase) ? 2 : 3;
    }

    /// <summary>При равном совпадении: разделы, потом то, что есть на компьютере, и только потом настройки.</summary>
    internal static int KindRank(string kind) => kind switch
    {
        "Раздел" => 0, "Установлена" => 1, "Приложение Windows" => 2, "Программа" => 3, "Инструмент" => 4, "Окно Windows" => 5, "winget" => 6, _ => 7
    };

    private static string SearchGroupTitle(string kind) => kind switch
    {
        "Раздел" => "Разделы",
        "Установлена" => "Установленные программы",
        "Приложение Windows" => "Приложения Windows",
        "Программа" => "Программы из каталога",
        "Инструмент" => "Инструменты",
        "Окно Windows" => "Быстрый доступ",
        "Настройка Windows" => "Настройки Windows",
        _ => kind
    };

    private FrameworkElement SearchGroupHeader(string title, int count, bool first = false)
    {
        var dp = new DockPanel { Margin = new Thickness(2, first ? 2 : 16, 2, 8) };
        var cnt = new TextBlock
        {
            Text = count.ToString(),
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(cnt, Dock.Right);
        dp.Children.Add(cnt);
        dp.Children.Add(new TextBlock
        {
            Text = (title ?? "").ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        return dp;
    }

    private Border SearchGlyphIcon(string glyph) => new()
    {
        Width = 24,
        Height = 24,
        CornerRadius = new CornerRadius(6),
        Margin = new Thickness(0, 0, 12, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = B("Surface2"),
        Child = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 13,
            Foreground = B("Accent"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        }
    };

    private FrameworkElement SearchHitIcon(SearchHit h)
    {
        if (h.App != null) return AppIcon(h.App, 24);
        if (h.Kind is "Установлена" or "Приложение Windows") return CompactFileIcon(h.Title, h.IconSpec ?? "");
        return SearchGlyphIcon(h.Glyph ?? "\uE721");
    }

    private bool IsAppInstalledForSearch(AppItem app)
    {
        if (_appsInstalled.Contains(app.name)) return true;
        if (Apps.Installed(new[] { app }).Contains(app.name)) return true;
        if (_searchInstalled != null)
            return _searchInstalled.Any(x => !string.IsNullOrWhiteSpace(x.Name) && string.Equals(x.Name, app.name, StringComparison.CurrentCultureIgnoreCase));
        return _unLoaded && _unApps.Any(x => !string.IsNullOrWhiteSpace(x.Name) && string.Equals(x.Name, app.name, StringComparison.CurrentCultureIgnoreCase));
    }

    private Border BuildSearchHitRow(SearchHit h, string queryForHistory)
    {
        var row = new Border { Style = (Style)FindResource("Row"), Cursor = Cursors.Hand };
        var dp = new DockPanel();

        var ico = SearchHitIcon(h);
        DockPanel.SetDock(ico, Dock.Left);
        dp.Children.Add(ico);

        Action activate = h.Go;

        if (h.App != null)
        {
            var app = h.App;
            bool isInst = IsAppInstalledForSearch(app);
            if (isInst)
            {
                var badge = Chip("Установлена", "Ok");
                badge.VerticalAlignment = VerticalAlignment.Center;
                badge.Margin = new Thickness(12, 0, 0, 0);
                DockPanel.SetDock(badge, Dock.Right);
                dp.Children.Add(badge);
            }
            else if (app.loader == "spotify" || !string.IsNullOrEmpty(app.winget))
            {
                var inst = new Button
                {
                    Content = "Установить",
                    Style = (Style)FindResource("ActionInstall"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 0, 0)
                };
                inst.Click += (_, e) =>
                {
                    e.Handled = true;
                    RecordSearchRecent(queryForHistory);
                    Fire(async () => await InstallAppFromSearchAsync(app, inst), $"Установка {app.name}");
                };
                DockPanel.SetDock(inst, Dock.Right);
                dp.Children.Add(inst);
                if (h.Kind == "winget")
                    activate = () => inst.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
        }
        else
        {
            var kind = Chip(h.Kind, "Sub");
            kind.VerticalAlignment = VerticalAlignment.Center;
            kind.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(kind, Dock.Right);
            dp.Children.Add(kind);
        }

        string displayTitle = h.Title;
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = displayTitle, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(h.Sub))
            sp.Children.Add(new TextBlock { Text = h.Sub, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        dp.Children.Add(sp);

        row.Child = dp;
        int rowIndex = _searchRows.Count;
        row.MouseLeftButtonUp += (_, _) =>
        {
            RecordSearchRecent(queryForHistory);
            activate();
        };
        row.MouseEnter += (_, _) => SelectSearchRow(rowIndex, scrollIntoView: false);
        _searchRows.Add((row, activate));
        return row;
    }

    private void SelectSearchRow(int index, bool scrollIntoView = true)
    {
        if (_searchSelectedIdx >= 0 && _searchSelectedIdx < _searchRows.Count)
            _searchRows[_searchSelectedIdx].Row.ClearValue(Border.BackgroundProperty);
        _searchSelectedIdx = index;
        if (_searchSelectedIdx >= 0 && _searchSelectedIdx < _searchRows.Count)
        {
            var target = _searchRows[_searchSelectedIdx].Row;
            target.Background = B("CardHover");
            if (scrollIntoView) target.BringIntoView();
        }
    }

    private void MoveSearchSelection(int delta)
    {
        if (_searchRows.Count == 0) return;
        int next = _searchSelectedIdx < 0
            ? 0
            : (_searchSelectedIdx + delta + _searchRows.Count) % _searchRows.Count;
        SelectSearchRow(next, scrollIntoView: true);
    }

    private void RenderQueryChipsSection(string title, IEnumerable<string> queries, bool first)
    {
        var items = queries.ToList();
        if (items.Count == 0) return;
        GlobalSearchList.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(2, first ? 2 : 16, 2, 8)
        });
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var q in items)
        {
            string queryText = q;
            var btn = new Button
            {
                Content = queryText,
                Style = (Style)FindResource("Outline"),
                MinHeight = 28,
                Padding = new Thickness(12, 0, 12, 0),
                FontSize = 12,
                FontWeight = FontWeights.Normal,
                Margin = new Thickness(0, 0, 8, 8)
            };
            btn.Click += (_, _) =>
            {
                GlobalSearch.Text = queryText;
                GlobalSearch.CaretIndex = queryText.Length;
                GlobalSearch.Focus();
            };
            wrap.Children.Add(btn);
        }
        GlobalSearchList.Children.Add(wrap);
    }

    private void RenderGlobalSearch()
    {
        SyncGlobalHint();
        int gen = ++_wingetSearchGen;
        _searchRows.Clear();
        _searchSelectedIdx = -1;
        GlobalSearchList.Children.Clear();
        var q = GlobalSearch.Text.Trim();
        if (q.Length == 0)
        {
            bool first = true;
            if (_searchRecent.Count > 0)
            {
                RenderQueryChipsSection("НЕДАВНИЕ ЗАПРОСЫ", _searchRecent, first);
                first = false;
            }
            RenderQueryChipsSection("ПОПУЛЯРНЫЕ ЗАПРОСЫ", PopularSearchQueries, first);
            GlobalSearchList.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("SubText"),
                Margin = new Thickness(2, 8, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Text = "Результаты появятся сразу после ввода. Стрелки ↑↓ выбирают строку, Enter открывает."
            });
            return;
        }

        var hits = Find(q).ToList();
        var firstWord = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? q;
        var grouped = hits
            .GroupBy(h => h.Kind)
            .OrderBy(g => g.Min(h => TitleRank(h.Title, firstWord)))
            .ThenBy(g => KindRank(g.Key))
            .ToList();

        bool isFirstGroup = true;
        foreach (var grp in grouped)
        {
            var list = grp.ToList();
            GlobalSearchList.Children.Add(SearchGroupHeader(SearchGroupTitle(grp.Key), list.Count, isFirstGroup));
            isFirstGroup = false;
            var surface = MakeGroupedSurface(out var stack);
            foreach (var h in list) stack.Children.Add(BuildSearchHitRow(h, q));
            UpdateGroupDividers(stack);
            GlobalSearchList.Children.Add(surface);
        }

        var shownCatalogApps = hits.Where(h => h.Kind == "Программа" && h.App != null).Select(h => h.App!).ToList();

        // Подборка Merno по теме или отложенный поиск в winget (от 3 символов, без Яндекса)
        if (q.Length >= 3 && !Apps.IsYandex(q))
        {
            var (_, picks) = Apps.Topic(q);
            if (picks != null)
            {
                var topicApps = picks.Where(a => !Apps.IsYandex(a.name) && (_ctx.S == null || Apps.Fits(a, _ctx.S))).ToList();
                if (topicApps.Count > 0)
                {
                    GlobalSearchList.Children.Add(SearchGroupHeader("Подборка Merno", topicApps.Count, isFirstGroup));
                    isFirstGroup = false;
                    var surface = MakeGroupedSurface(out var stack);
                    foreach (var a in topicApps)
                    {
                        var app = a;
                        var hit = new SearchHit("Программа", app.name, app.desc ?? (app.category ?? "Подборка Merno"), "", () => { ShowPageByName("PageApps"); HighlightTitle(PageApps, app.name); }, App: app);
                        stack.Children.Add(BuildSearchHitRow(hit, q));
                    }
                    UpdateGroupDividers(stack);
                    GlobalSearchList.Children.Add(surface);
                }
            }
            else
            {
                var wingetHost = new StackPanel();
                wingetHost.Children.Add(SearchGroupHeader("Установить из winget", 0, isFirstGroup));
                var loadingSurface = MakeGroupedSurface(out var loadingStack);
                var loadingRow = new Border { Style = (Style)FindResource("RowStatic") };
                loadingRow.Child = new TextBlock
                {
                    Text = "Ищу в winget…",
                    Style = (Style)FindResource("SubText"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                loadingStack.Children.Add(loadingRow);
                UpdateGroupDividers(loadingStack);
                wingetHost.Children.Add(loadingSurface);
                GlobalSearchList.Children.Add(wingetHost);
                _ = RunWingetSearchAsync(q, gen, wingetHost, shownCatalogApps, hits.Count == 0, isFirstGroup);
            }
        }
        else if (hits.Count == 0)
        {
            GlobalSearchList.Children.Add(new TextBlock
            {
                Style = (Style)FindResource("SubText"),
                Margin = new Thickness(4, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Text = Apps.IsYandex(q)
                    ? Typo.Nbsp($"Ничего не нашлось по «{q}».")
                    : Typo.Nbsp($"Ничего не нашлось по «{q}». Введи от 3 букв для поиска в winget.")
            });
        }

        if (_searchRows.Count > 0) SelectSearchRow(0, scrollIntoView: false);
    }

    private async Task RunWingetSearchAsync(
        string query,
        int gen,
        StackPanel host,
        List<AppItem> shownCatalogApps,
        bool noLocalHits,
        bool isFirstGroup)
    {
        try
        {
            await Task.Delay(450);
            if (gen != _wingetSearchGen || !PageSearch.IsVisible) return;

            if (!_wingetOk && !_searchWingetChecked)
            {
                _searchWingetChecked = true;
                bool wg = await Task.Run(() => Apps.WingetAvailable());
                if (wg) _wingetOk = true;
                if (gen != _wingetSearchGen || !PageSearch.IsVisible) return;
            }

            if (!_wingetOk)
            {
                host.Children.Clear();
                if (noLocalHits)
                {
                    host.Children.Add(new TextBlock
                    {
                        Style = (Style)FindResource("SubText"),
                        Margin = new Thickness(4, 4, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                        Text = Typo.Nbsp($"Ничего не нашлось по «{query}». Программы, которых нет в каталоге, ищите в «Программах» → «Найти».")
                    });
                }
                return;
            }

            var (found, trusted) = await Task.Run(() =>
                (Apps.Search(query) ?? new List<AppItem>(), Apps.TrustedIds() ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase)));
            if (gen != _wingetSearchGen || !PageSearch.IsVisible) return;

            foreach (var a in found) a.trusted = a.winget != null && trusted.Contains(a.winget);
            var installedNames = new HashSet<string>(_appsInstalled, StringComparer.CurrentCultureIgnoreCase);
            foreach (var u in _searchInstalled ?? _unApps)
            {
                if (!string.IsNullOrWhiteSpace(u.Name)) installedNames.Add(u.Name);
            }
            var filtered = DeduplicateWingetResults(
                found.Where(a => _ctx.S == null || Apps.Fits(a, _ctx.S)).OrderByDescending(a => a.trusted),
                shownCatalogApps,
                installedNames,
                limit: 6);

            host.Children.Clear();
            if (filtered.Count == 0)
            {
                if (noLocalHits)
                {
                    host.Children.Add(new TextBlock
                    {
                        Style = (Style)FindResource("SubText"),
                        Margin = new Thickness(4, 4, 0, 0),
                        TextWrapping = TextWrapping.Wrap,
                        Text = Typo.Nbsp($"Ничего не нашлось по «{query}».")
                    });
                }
                return;
            }

            host.Children.Add(SearchGroupHeader("Установить из winget", filtered.Count, isFirstGroup));
            var surface = MakeGroupedSurface(out var stack);
            foreach (var a in filtered)
            {
                var app = a;
                string sub = string.IsNullOrWhiteSpace(app.version) ? (app.winget ?? "winget") : $"{app.winget} · v{app.version}";
                var hit = new SearchHit("winget", app.name, sub, "", () =>
                {
                    if (!string.IsNullOrWhiteSpace(app.url)) Sh.Open(app.url);
                }, App: app);
                stack.Children.Add(BuildSearchHitRow(hit, query));
            }
            UpdateGroupDividers(stack);
            host.Children.Add(surface);
            if (_searchSelectedIdx < 0 && _searchRows.Count > 0)
                SelectSearchRow(0, scrollIntoView: false);
        }
        catch (Exception ex)
        {
            Log.Skip("Поиск, winget: " + ex.Message);
            if (gen == _wingetSearchGen && PageSearch.IsVisible) host.Children.Clear();
        }
    }

    private System.Windows.Threading.DispatcherTimer? _titleHighlightTimer;

    /// <summary>Подсветить строку с таким названием, когда раздел её построит (списки строятся в фоне — ждём до 10 секунд).</summary>
    private void HighlightTitle(FrameworkElement page, string title)
    {
        _titleHighlightTimer?.Stop();
        int tries = 0;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _titleHighlightTimer = timer;
        timer.Tick += (_, _) =>
        {
            if (_isClosed || ++tries > 33 || !page.IsVisible) { timer.Stop(); return; }
            var tb = FindTitle(page, title);
            if (tb == null) return;
            timer.Stop();
            // подсвечиваем всю строку: ближайшую рамку-строку над названием
            FrameworkElement target = tb;
            for (DependencyObject el = tb; el != null && el != page; el = VisualTreeHelper.GetParent(el))
                if (el is Border b && b.Style != null && (b.Style == TryFindResource("Row") || b.Style == TryFindResource("RowStatic"))) { target = b; break; }
            Highlight(target);
        };
        timer.Start();
    }

    private static TextBlock? FindTitle(DependencyObject root, string title)
    {
        int n = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is TextBlock tb && tb.IsVisible && string.Equals(tb.Text, title, StringComparison.CurrentCultureIgnoreCase)) return tb;
            if (c is UIElement u && u.Visibility != Visibility.Visible) continue;
            var r = FindTitle(c, title);
            if (r != null) return r;
        }
        return null;
    }
}
