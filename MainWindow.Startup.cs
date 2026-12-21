// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Merno.Core;
using Run = System.Windows.Documents.Run;

namespace Merno;

// «Автозагрузка»: группы «Программы» и «Драйверы и защита». Строка — как в «Настройках Windows»: галочка (включено или нет), значок,
// название, одна строка пояснения, «⋯» («Показать в Проводнике», «Убрать из автозагрузки»).
// Справа — «Отмеченные» (включить/выключить разом), сколько включено, «Добавить свою программу» и «Обновить список».
public partial class MainWindow
{
    private bool _startLoading, _startupLoaded, _startupDirty, _startupWasVisible;
    private int _startSigGen;
    private readonly HashSet<StartupItem> _startSel = new();
    private readonly List<(StartupItem It, CheckBox Cb)> _startChecks = new();
    private readonly Dictionary<StartupItem, bool> _startMissing = new();
    private readonly Dictionary<StartupItem, StartupSignatureInfo> _startSigs = new();
    private readonly Dictionary<StartupItem, StartRowUi> _startRowUis = new();
    private System.Windows.Threading.DispatcherTimer? _startSearchDebounce;

    private sealed class StartRowUi
    {
        public required Border Row { get; init; }
        public required TextBlock Title { get; init; }
        public required TextBlock SigBadge { get; init; }
        public required StackPanel Chips { get; init; }
        public required string Name { get; init; }
        public required bool IsMissing { get; init; }
        public required bool IsIgnored { get; init; }
    }

    private bool IsStartMissing(StartupItem it) => _startMissing.TryGetValue(it, out var m) && m;

    private void MarkStartupDirty() => _startupDirty = true;

    private void InitStartup()
    {
        BtnStartApply.Click += (_, _) => Fire(ApplyStartAsync, "Автозагрузка");
        BtnStartSelNone.Click += (_, _) =>
        {
            _startSel.Clear();
            foreach (var (it, cb) in _startChecks.ToList()) cb.IsChecked = it.Enabled;
            UpdateStartSummary();
        };
        StartSearch.TextChanged += (_, _) =>
        {
            StartSearchHint.Visibility = string.IsNullOrEmpty(StartSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (string.IsNullOrEmpty(StartSearch.Text))
            {
                _startSearchDebounce?.Stop();
                RenderStartup();
                return;
            }
            if (_startSearchDebounce == null)
            {
                _startSearchDebounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                _startSearchDebounce.Tick += (_, _) =>
                {
                    _startSearchDebounce.Stop();
                    RenderStartup();
                };
            }
            _startSearchDebounce.Stop();
            _startSearchDebounce.Start();
        };
        foreach (var rb in new[] { StartFilterAll, StartFilterOn, StartFilterOff })
            rb.Checked += (_, _) => RenderStartup();
        StartFilterThirdParty.Checked += (_, _) => RenderStartup();
        StartFilterThirdParty.Unchecked += (_, _) => RenderStartup();
        PageStartup.IsVisibleChanged += (_, _) =>
        {
            if (!PageStartup.IsVisible)
                _startupWasVisible = false;
        };
        SetOwn(BtnStartApply, false);
    }

    private void BuildStartup() => BuildStartup(force: false);

    private async void BuildStartup(bool force)
    {
        if (_startLoading) return;
        if (!force && !PageStartup.IsVisible)
        {
            _startupDirty = true;
            return;
        }
        if (!force && _startupLoaded && !_startupDirty && !_startupWasVisible && PageStartup.IsVisible)
        {
            _startupWasVisible = true;
            RenderStartup();
            return;
        }
        _startLoading = true;
        _startSigGen++;
        int sigGen = _startSigGen;
        _startupWasVisible = PageStartup.IsVisible;
        _startSel.Clear();
        _startMissing.Clear();
        _startSigs.Clear();
        _startRowUis.Clear();
        StartList.Children.Clear();
        StartList.Children.Add(new TextBlock { Text = "Ищу программы, которые запускаются вместе с Windows…", Foreground = B("Sub") });
        UpdateStartSummary();
        List<StartupItem> list = new();
        var missingMap = new Dictionary<StartupItem, bool>();
        try
        {
            if (force) StartupInspector.ClearCache();
            await Task.Run(() =>
            {
                list = Startup.List() ?? new();
                foreach (var it in list)
                    missingMap[it] = StartupInspector.IsMissingTarget(it);
            });
        }
        catch (Exception ex)
        {
            Log.Warn("Автозагрузка: " + ex.Message); _startLoading = false;
            ShowError(StartList, "Не удалось загрузить автозагрузку.", () => { BuildStartup(force: true); return Task.CompletedTask; });
            UpdateStartSummary();
            return;
        }
        _startup = list;
        foreach (var kv in missingMap) _startMissing[kv.Key] = kv.Value;
        _startLoading = false; _startupLoaded = true; _startupDirty = false;
        _adviceStartup = list;
        RenderCheckAdvice();
        RenderStartup();
        _ = InspectStartupSignaturesAsync(list, sigGen);
    }

    /// <summary>Короткая метка источника автозагрузки.</summary>
    private static string StartKindLabel(StartKind kind) => kind switch
    {
        StartKind.Task => "Планировщик",
        StartKind.Store => "Store",
        StartKind.Folder => "Папка",
        _ => "Реестр"
    };

    /// <summary>Аккуратная метка источника запуска справа.</summary>
    private Border StartSourcePill(StartKind kind) => new()
    {
        Background = B("Surface2"),
        BorderBrush = B("Line"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(7, 2, 7, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = StartKindLabel(kind),
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = B("Sub")
        }
    };

    private bool MatchesStartFilter(StartupItem it, string query)
    {
        if (StartFilterOn.IsChecked == true && !it.Enabled) return false;
        if (StartFilterOff.IsChecked == true && it.Enabled) return false;
        var sig = _startSigs.TryGetValue(it, out var s) ? s : null;
        if (!StartupInspector.MatchesThirdPartyFilter(it, StartFilterThirdParty.IsChecked == true, sig)) return false;
        if (query.Length == 0) return true;
        return (it.Title != null && it.Title.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (it.Name != null && it.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (it.Company != null && it.Company.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (sig?.Publisher != null && sig.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (sig?.SignerName != null && sig.SignerName.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (it.FilePath != null && it.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (it.Command != null && it.Command.Contains(query, StringComparison.OrdinalIgnoreCase))
            || (IsStartMissing(it) && "файл не найден".Contains(query, StringComparison.OrdinalIgnoreCase))
            || StartKindLabel(it.Kind).Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private async Task InspectStartupSignaturesAsync(List<StartupItem> items, int gen)
    {
        var results = await Task.Run(() =>
        {
            var list = new List<(StartupItem Item, StartupSignatureInfo Info)>(items.Count);
            foreach (var it in items)
            {
                if (Volatile.Read(ref _startSigGen) != gen) break;
                bool missing = _startMissing.TryGetValue(it, out var m) && m;
                var info = StartupInspector.InspectSignature(it, missing);
                list.Add((it, info));
            }
            return list;
        });

        if (gen != _startSigGen) return;

        bool filterThirdParty = StartFilterThirdParty.IsChecked == true;
        bool visibilityChanged = false;
        foreach (var (it, info) in results)
        {
            bool wasMs = StartupInspector.IsMicrosoftEntry(it, _startSigs.TryGetValue(it, out var prev) ? prev : null);
            _startSigs[it] = info;
            if (filterThirdParty && wasMs != StartupInspector.IsMicrosoftEntry(it, info))
                visibilityChanged = true;
            ApplyStartSignatureToUi(it, info);
        }

        if (visibilityChanged)
            RenderStartup();
        else
            UpdateStartSummary();
    }

    private void ApplyStartSignatureToUi(StartupItem it, StartupSignatureInfo info)
    {
        if (!_startRowUis.TryGetValue(it, out var ui)) return;
        string? meta = StartInlineMeta(it, info);
        ui.Title.Inlines.Clear();
        ui.Title.Inlines.Add(new Run(ui.Name) { FontWeight = FontWeights.Medium, Foreground = B("Text") });
        if (!string.IsNullOrWhiteSpace(meta) && !string.Equals(meta, ui.Name, StringComparison.OrdinalIgnoreCase))
            ui.Title.Inlines.Add(new Run("  ·  " + meta) { FontSize = 12, Foreground = B("Sub") });

        PopulateStartSigBadge(ui.SigBadge, info);

        ui.Chips.Children.Clear();
        if (ui.IsMissing)
            ui.Chips.Children.Add(TagChip("Файл не найден", "Bad", "Целевой файл не найден. Запись можно безопасно убрать."));
        else if (info.Status == StartupSignatureStatus.Invalid)
            ui.Chips.Children.Add(TagChip("Подпись недействительна", "Bad", "Цифровая подпись файла не прошла проверку."));
        if (ui.IsIgnored)
            ui.Chips.Children.Add(TagChip("Нужна", "Sub"));

        ui.Row.ToolTip = BuildStartTooltip(it, ui.IsMissing, info);
    }

    private void PopulateStartSigBadge(TextBlock tb, StartupSignatureInfo? info)
    {
        tb.Inlines.Clear();
        if (info == null)
        {
            tb.Visibility = Visibility.Collapsed;
            return;
        }
        switch (info.Status)
        {
            case StartupSignatureStatus.Valid:
                tb.Inlines.Add(new Run("●") { FontSize = 10, Foreground = B("Ok") });
                tb.ToolTip = StartupInspector.SignatureStatusText(info);
                tb.Visibility = Visibility.Visible;
                break;
            case StartupSignatureStatus.Invalid:
                tb.Inlines.Add(new Run("●") { FontSize = 10, Foreground = B("Bad") });
                tb.ToolTip = StartupInspector.SignatureStatusText(info);
                tb.Visibility = Visibility.Visible;
                break;
            case StartupSignatureStatus.Unsigned:
                tb.Inlines.Add(new Run("Без подписи") { FontSize = 11, Foreground = B("Sub") });
                tb.ToolTip = "Файл не содержит цифровой подписи";
                tb.Visibility = Visibility.Visible;
                break;
            default:
                tb.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private string BuildStartTooltip(StartupItem it, bool isMissing, StartupSignatureInfo? sig)
    {
        string name = it.Title ?? it.Name;
        var tipParts = new List<string> { it.Title != null && it.Title != it.Name ? $"{it.Title} ({it.Name})" : name };
        tipParts.Add($"Источник: {StartKindLabel(it.Kind)}");
        string? meta = StartInlineMeta(it, sig);
        if (!string.IsNullOrWhiteSpace(meta)) tipParts.Add($"Издатель / файл: {meta}");
        if (sig != null) tipParts.Add($"Подпись: {StartupInspector.SignatureStatusText(sig)}");
        else if (!isMissing && it.Kind != StartKind.Store) tipParts.Add("Подпись: Проверка подписи…");
        if (!string.IsNullOrWhiteSpace(it.Command)) tipParts.Add(it.Command);
        else if (!string.IsNullOrWhiteSpace(it.FilePath)) tipParts.Add(it.FilePath);
        if (isMissing) tipParts.Add("Файл не найден. Эту нерабочую запись можно безопасно убрать.");
        if (it.Protected) tipParts.Add("Системный компонент или защита: лучше не выключать.");
        return string.Join("\n", tipParts);
    }

    /// <summary>Рисует уже прочитанный список автозагрузки: по группам, внутри — в выбранном порядке, с учётом поиска и фильтра.</summary>
    private void RenderStartup()
    {
        if (_startLoading) return;
        StartList.Children.Clear(); _startChecks.Clear(); _startRowUis.Clear();
        UpdateStartSummary();
        if (_startup.Count == 0) { StartList.Children.Add(new TextBlock { Text = "Записей автозагрузки не найдено.", Foreground = B("Sub") }); return; }
        string query = (StartSearch.Text ?? "").Trim();
        var byName = StringComparer.CurrentCultureIgnoreCase;
        int sortMode = Math.Clamp(_settings.SortStartup, 0, 3);
        int shown = 0;
        if (sortMode == 0)
        {
            bool first = true;
            foreach (var (prot, title) in new[] { (false, "Программы"), (true, "Драйверы и защита") })
            {
                var items = _startup.Where(x => x.Protected == prot && MatchesStartFilter(x, query))
                    .OrderBy(x => x.Title ?? x.Name, byName).ToList();
                if (items.Count == 0) continue;
                shown += items.Count;
                var (head, cnt) = ListHeader(title, first); first = false;
                int onCount = items.Count(x => x.Enabled);
                cnt.Inlines.Add(new Run($"{onCount} ИЗ {items.Count}"));
                if (prot) cnt.Inlines.Add(new Run("  ·  ЛУЧШЕ НЕ ВЫКЛЮЧАТЬ") { Foreground = B("Warn") });
                StartList.Children.Add(head);
                var surface = MakeGroupedFlowSurface(out var stack, _startViewColumns);
                foreach (var it in items) stack.Children.Add(StartRow(it));
                UpdateGroupDividers(stack);
                StartList.Children.Add(surface);
            }
        }
        else
        {
            var filtered = _startup.Where(x => MatchesStartFilter(x, query));
            var items = (sortMode switch
            {
                1 => filtered.OrderBy(x => x.Title ?? x.Name, byName),
                2 => filtered.OrderByDescending(x => x.Title ?? x.Name, byName),
                _ => filtered.OrderByDescending(x => x.Enabled).ThenBy(x => x.Title ?? x.Name, byName)
            }).ToList();
            if (items.Count > 0)
            {
                shown = items.Count;
                string title = sortMode switch
                {
                    1 => "Автозагрузка (А–Я)",
                    2 => "Автозагрузка (Я–А)",
                    _ => "Автозагрузка (сначала включённые)"
                };
                var (head, cnt) = ListHeader(title, first: true);
                int onCount = items.Count(x => x.Enabled);
                cnt.Inlines.Add(new Run($"{onCount} ИЗ {items.Count}"));
                StartList.Children.Add(head);
                var surface = MakeGroupedFlowSurface(out var stack, _startViewColumns);
                foreach (var it in items) stack.Children.Add(StartRow(it));
                UpdateGroupDividers(stack);
                StartList.Children.Add(surface);
            }
        }
        if (shown == 0)
        {
            var empty = new StackPanel { Margin = new Thickness(4, 14, 4, 0) };
            empty.Children.Add(new TextBlock
            {
                Text = query.Length > 0 ? $"По запросу «{query}» ничего не найдено." : "В выбранном фильтре программ нет.",
                Style = (Style)FindResource("SubText"),
                FontSize = 13
            });
            var reset = new Button
            {
                Content = "Сбросить поиск и фильтр",
                Style = (Style)FindResource("Link"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0)
            };
            reset.Click += (_, _) =>
            {
                StartSearch.Text = "";
                StartFilterAll.IsChecked = true;
                StartFilterThirdParty.IsChecked = false;
                RenderStartup();
            };
            empty.Children.Add(reset);
            StartList.Children.Add(empty);
        }
    }

    /// <summary>Сводка справа: отмеченное, сколько записей включено, соотношение и разбивка по источникам.</summary>
    private void UpdateStartSummary()
    {
        // _startSel — строки, где галочку изменили, но ещё не применили
        int n = _startSel.Count;
        StartSelCount.Text = n == 0 ? "" : $"Отмечено: {n}";
        StartSelDock.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnStartApply.Content = n > 0 ? $"Применить ({n})" : "Применить";
        SetOwn(BtnStartApply, n > 0);
        BtnStartSelNone.Visibility = _startSel.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_startLoading)
        {
            StartFilterAll.Content = "Все";
            StartFilterOn.Content = "Включены";
            StartFilterOff.Content = "Выключены";
            StartCount.Text = "…";
            StartRatioOn.Width = new GridLength(0, GridUnitType.Star);
            StartRatioOff.Width = new GridLength(1, GridUnitType.Star);
            StartBreakdownText.Visibility = Visibility.Collapsed;
            StartCountInfo.Text = "Ищу программы…";
            return;
        }
        int total = _startup.Count;
        int on = _startup.Count(x => x.Enabled);
        int off = total - on;
        StartFilterAll.Content = $"Все · {total}";
        StartFilterOn.Content = $"Включены · {on}";
        StartFilterOff.Content = $"Выключены · {off}";
        StartCount.Text = total == 0 ? "0" : $"{on} из {total}";
        StartRatioOn.Width = new GridLength(total == 0 ? 0 : on, GridUnitType.Star);
        StartRatioOff.Width = new GridLength(total == 0 ? 1 : off, GridUnitType.Star);

        var kinds = new[] { StartKind.Registry, StartKind.Task, StartKind.Store, StartKind.Folder }
            .Select(k => (Label: StartKindLabel(k), Count: _startup.Count(x => x.Kind == k)))
            .Where(x => x.Count > 0)
            .Select(x => $"{x.Label}\u00A0·\u00A0{x.Count}")
            .ToList();
        int missingCount = _startup.Count(IsStartMissing);
        if (missingCount > 0)
            kinds.Add($"Файл не найден\u00A0·\u00A0{missingCount}");
        if (kinds.Count > 0)
        {
            StartBreakdownText.Text = string.Join("   ", kinds);
            StartBreakdownText.Visibility = Visibility.Visible;
        }
        else
        {
            StartBreakdownText.Visibility = Visibility.Collapsed;
        }

        StartCountInfo.Text = total == 0 ? "Записей автозагрузки не найдено."
            : on == 0 ? "Все найденные программы автозагрузки выключены."
            : AdvicePolicy.StartupCandidates(_settings, _startup) == 0 ? "Включены только защищённые программы и те, которые вы решили оставить."
            : "Нужную программу можно оставить: в её меню «⋯» выберите «Не предлагать отключать».";
    }

    /// <summary>Короткий издатель или имя файла для тихого инлайн-текста рядом с названием.</summary>
    private static string? StartInlineMeta(StartupItem it, StartupSignatureInfo? sig = null)
    {
        string? who = !string.IsNullOrWhiteSpace(sig?.SignerName) ? sig!.SignerName
            : !string.IsNullOrWhiteSpace(sig?.Publisher) ? sig!.Publisher
            : it.Company;
        if (string.IsNullOrWhiteSpace(who) && it.FilePath != null && !it.FilePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            who = Path.GetFileName(it.FilePath);
        if (string.IsNullOrWhiteSpace(who)) return null;
        who = who.Trim();
        return char.ToUpper(who[0]) + who[1..];
    }

    /// <summary>Компактный 22×22 значок программы для 1-строчной строки автозагрузки.</summary>
    private FrameworkElement CompactStartIcon(string name, string spec)
    {
        var tones = new[] { "Surface2", "AccentSoft", "Panel", "Card" };
        int h = 0; foreach (var c in name ?? "?") h = h * 31 + c;
        var letter = (name ?? "?").TrimStart('.', ' ').FirstOrDefault(char.IsLetterOrDigit);
        var box = new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = B(tones[Math.Abs(h % tones.Length)]),
            Child = new TextBlock
            {
                Text = char.ToUpper(letter == default ? '?' : letter).ToString(),
                FontWeight = FontWeights.SemiBold,
                FontSize = 11,
                Foreground = B("Text"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        if (!string.IsNullOrWhiteSpace(spec))
            _ = Task.Run(() => FileIcons.Get(spec)).ContinueWith(t =>
            {
                if (t.Status != TaskStatus.RanToCompletion || t.Result == null) return;
                box.Background = Brushes.Transparent;
                var img = new Image { Source = t.Result, Width = 20, Height = 20 };
                RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
                box.Child = img;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        return box;
    }

    /// <summary>Компактная 1-строчная строка автозагрузки: [CheckBox] [22×22] Название · издатель | [Подпись] [Источник] [⋯].</summary>
    private Border StartRow(StartupItem it)
    {
        string name = it.Title ?? it.Name;
        bool isMissing = IsStartMissing(it);
        bool isIgnored = AdvicePolicy.StartupIgnored(_settings, it);
        var sig = _startSigs.TryGetValue(it, out var s) ? s : null;
        var ico = CompactStartIcon(name, it.IconPath ?? "");
        var meta = StartInlineMeta(it, sig);
        var title = new TextBlock
        {
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        title.Inlines.Add(new Run(name) { FontWeight = FontWeights.Medium, Foreground = B("Text") });
        if (!string.IsNullOrWhiteSpace(meta) && !string.Equals(meta, name, StringComparison.OrdinalIgnoreCase))
            title.Inlines.Add(new Run("  ·  " + meta) { FontSize = 12, Foreground = B("Sub") });

        var chips = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (isMissing)
            chips.Children.Add(TagChip("Файл не найден", "Bad", "Целевой файл не найден. Запись можно безопасно убрать."));
        else if (sig?.Status == StartupSignatureStatus.Invalid)
            chips.Children.Add(TagChip("Подпись недействительна", "Bad", "Цифровая подпись файла не прошла проверку."));
        if (isIgnored)
            chips.Children.Add(TagChip("Нужна", "Sub"));

        UIElement left = new TitleLine(title, chips);

        // галочка = запускается с Windows; изменение — кнопкой «Применить»
        var cb = new CheckBox { IsChecked = _startSel.Contains(it) ? !it.Enabled : it.Enabled };
        void Changed() { if (cb.IsChecked != it.Enabled) _startSel.Add(it); else _startSel.Remove(it); UpdateStartSummary(); }
        cb.Checked += (_, _) => Changed();
        cb.Unchecked += (_, _) => Changed();
        _startChecks.Add((it, cb));

        var menu = new ContextMenu();
        var ignore = new MenuItem { Header = "Не предлагать отключать", IsCheckable = true, IsChecked = isIgnored };
        ignore.Click += (_, _) =>
        {
            string key = AdvicePolicy.StartupKey(it);
            _settings.StartupAdviceIgnored ??= new();
            _settings.StartupAdviceIgnored.RemoveAll(value => string.Equals(value, key, StringComparison.OrdinalIgnoreCase));
            if (ignore.IsChecked) _settings.StartupAdviceIgnored.Add(key);
            _settings.Save();
            RenderStartup();
            RefreshAdviceChoices();
        };
        menu.Items.Add(ignore);
        string? file = it.FilePath;
        if (file != null && !isMissing)
        {
            var mi = new MenuItem { Header = "Показать в Проводнике" };
            mi.Click += (_, _) => ShowStartFile(file);
            menu.Items.Add(mi);
        }
        // убрать совсем — только записи реестра и папки автозагрузки; задачи и приложения Store можно лишь выключить
        bool canRemove = it.Removable && it.Kind != StartKind.Task;
        if (canRemove)
        {
            var mi = new MenuItem { Header = isMissing ? "Убрать нерабочую запись" : "Убрать из автозагрузки" };
            mi.Click += (_, _) => Fire(() => RemoveStartAsync(it, isBroken: isMissing), "Автозагрузка");
            menu.Items.Add(mi);
        }
        var more = MoreButton(menu);
        if (menu.Items.Count == 0) more.Visibility = Visibility.Hidden;   // место остаётся — строки стоят ровно

        var rightMeta = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var sigBadge = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        PopulateStartSigBadge(sigBadge, sig);
        rightMeta.Children.Add(sigBadge);
        rightMeta.Children.Add(StartSourcePill(it.Kind));
        if (isMissing && canRemove)
        {
            var removeBtn = new Button
            {
                Content = "Убрать",
                Style = (Style)FindResource("Ghost"),
                FontSize = 11.5,
                Foreground = B("Bad"),
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = "Безопасно убрать нерабочую запись с подтверждением"
            };
            removeBtn.Click += (_, e) =>
            {
                e.Handled = true;
                Fire(() => RemoveStartAsync(it, isBroken: true), "Автозагрузка");
            };
            rightMeta.Children.Add(removeBtn);
        }

        var row = CompactSelRow(cb, left, ico, rightMeta, more, minHeight: 44, rowTip: BuildStartTooltip(it, isMissing, sig));
        if (isMissing)
        {
            row.BorderBrush = B("Bad");
            row.BorderThickness = new Thickness(2, 0, 0, 0);
        }
        _startRowUis[it] = new StartRowUi
        {
            Row = row,
            Title = title,
            SigBadge = sigBadge,
            Chips = chips,
            Name = name,
            IsMissing = isMissing,
            IsIgnored = isIgnored
        };
        return row;
    }

    /// <summary>«Применить»: включить отмеченные, выключить снятые.</summary>
    private async Task ApplyStartAsync()
    {
        if (_busy || _externalJobActive) { EnqueueOrRun("Применение автозагрузки", ApplyStartAsync, "startup:apply"); return; }
        var todo = _startSel.ToList();
        if (todo.Count == 0) return;
        var prot = todo.Where(x => x.Enabled && x.Protected).ToList();
        if (prot.Count > 0 && !Ask("Это нужно драйверам, защите или античиту. Без них что-то может перестать работать:\n\n" +
                                   string.Join("\n", prot.Select(x => "• " + (x.Title ?? x.Name))) + "\n\nВсё равно выключить?",
                                   "Лучше не выключать", MessageBoxImage.Warning, "Всё равно выключить")) return;
        if (!App.IsAdmin)
        {
            var job = new ElevatedJob
            {
                ToggleStartup = todo.Select(it => new StartupToggleCommand
                {
                    Kind = it.Kind.ToString(),
                    Hive = it.Hive,
                    RunKey = it.RunKey,
                    Name = it.Name,
                    Command = it.Command,
                    TaskPath = it.TaskPath,
                    Enabled = !it.Enabled
                }).ToList()
            };
            var jr = await RunElevatedJobAsync(job, "Применяю изменения автозагрузки с правами администратора…");
            if (jr == null) return;
            _startSel.Clear();
            BuildStartup(force: true);
            if (!jr.Ok || !string.IsNullOrEmpty(jr.Message))
            {
                SetStatus(!string.IsNullOrEmpty(jr.Message) ? jr.Message : "Не удалось применить изменения автозагрузки.");
                if (!string.IsNullOrEmpty(jr.Message)) Warn(jr.Message, "Автозагрузка");
            }
            else if (jr.StartupChanged == 0)
            {
                SetStatus("Изменения автозагрузки не применились.");
            }
            else
            {
                SetStatus(jr.StartupChanged < todo.Count
                    ? $"Применено {jr.StartupChanged} из {todo.Count}"
                    : "Готово. Изменения подействуют при следующем запуске Windows (для программ входа — после входа в учётную запись)");
            }
            return;
        }
        using var backupSession = Backup.Session();
        var failed = new List<StartupItem>();
        // задачи планировщика переключаются через schtasks — это пара секунд на каждую
        bool ran = await QueueRun("Автозагрузка", $"Применяю изменения ({todo.Count})…", todo,
            it => (it.Enabled ? "Выключить: " : "Включить: ") + (it.Title ?? it.Name), it =>
            {
                bool on = !it.Enabled;
                try
                {
                    if (!Startup.SetEnabled(it, on))
                    {
                        lock (failed) failed.Add(it);
                        return (false, $"Windows всё ещё показывает прежнее состояние: {it.Title ?? it.Name}. Изменение не применено.");
                    }
                    Log.Ok($"{it.Name}: {(on ? "будет запускаться" : "больше не запускается")} вместе с Windows");
                    return (true, "");
                }
                catch (Exception ex)
                {
                    lock (failed) failed.Add(it);
                    Log.Warn($"{it.Name}: {ex.Message}");
                    return (false, ForPerson(ex, "Не удалось изменить"));
                }
            });
        try { Backup.Save(); } catch (Exception ex) { Log.Warn("Автозагрузка, копия: " + ex.Message); }
        if (!ran) return;
        // неудачные строки оставляем отмеченными: человек видит, что изменение не применилось, и может повторить
        foreach (var it in todo.Except(failed)) _startSel.Remove(it);
        _adviceStartup = _startup;
        RenderCheckAdvice();
        RenderStartup();
        SetStatus(failed.Count == 0 ? "Готово. Изменения подействуют при следующем запуске Windows (для программ входа — после входа в учётную запись)"
                                    : "Не удалось изменить: " + string.Join(", ", failed.Select(x => x.Title ?? x.Name)));
    }

    /// <summary>Открывает папку программы в Проводнике и выделяет файл.</summary>
    private void ShowStartFile(string file)
    {
        if (!File.Exists(file)) { SetStatus("Не удалось найти файл. Возможно, программу уже удалили"); return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{file}\"") { UseShellExecute = false }); }
        catch (Exception ex) { Log.Warn("Открытие папки: " + ex.Message); SetStatus("Не удалось открыть папку"); }
    }

    /// <summary>«Убрать из автозагрузки»: запись удаляется совсем, сама программа остаётся.</summary>
    private async Task RemoveStartAsync(StartupItem it, bool isBroken = false)
    {
        if (_busy || _externalJobActive) { EnqueueOrRun($"Удаление из автозагрузки: {it.Title ?? it.Name}", () => RemoveStartAsync(it, isBroken), $"startup:remove:{it.Name}"); return; }
        string name = it.Title ?? it.Name;
        string undo = it.Kind == StartKind.Folder
            ? "\n\nЯрлык из папки автозагрузки в «Откате изменений» не сохраняется: программу можно добавить заново."
            : "\n\nЗапись сохранится в «Откате изменений».";
        string body = isBroken
            ? $"Убрать нерабочую запись «{name}» из автозагрузки?\n\nЦелевой файл не найден." + undo
            : $"Убрать «{name}» из автозагрузки?\n\nСама программа останется на компьютере." + undo;
        string title = isBroken ? "Убрать нерабочую запись" : "Убрать из автозагрузки";
        if (!Ask(body, title, MessageBoxImage.Question, "Убрать")) return;
        if (!App.IsAdmin)
        {
            var job = new ElevatedJob
            {
                RemoveStartup = new()
                {
                    new StartupRemoveCommand
                    {
                        Kind = it.Kind.ToString(), Hive = it.Hive, RunKey = it.RunKey,
                        Name = it.Name, Command = it.Command, TaskPath = it.TaskPath
                    }
                }
            };
            var jr = await RunElevatedJobAsync(job, "Убираю из автозагрузки с правами администратора…");
            if (jr == null) return;
            if (jr.StartupRemoved == 0)
            {
                if (!string.IsNullOrEmpty(jr.Message)) Warn(jr.Message);
                return;
            }
            _startup.Remove(it); _startSel.Remove(it); _startMissing.Remove(it); _startSigs.Remove(it); _startRowUis.Remove(it);
            _adviceStartup = _startup;
            RenderCheckAdvice();
            RenderStartup();
            SetStatus($"«{name}» больше не в автозагрузке");
            return;
        }
        try
        {
            using var backupSession = Backup.Session();
            bool removed = await Task.Run(() => Startup.Remove(it));
            if (!removed)
            {
                Log.Warn($"Автозагрузка, удаление {it.Name}: Windows всё ещё показывает эту программу в автозагрузке");
                Warn("Windows всё ещё показывает эту программу в автозагрузке. Изменение не применено.");
                return;
            }
            try { Backup.Save(); } catch (Exception ex) { Log.Warn("Автозагрузка, копия: " + ex.Message); }
        }
        catch (Exception ex) { Log.Warn($"Автозагрузка, удаление {it.Name}: {ex.Message}"); Warn("Не удалось убрать программу из автозагрузки."); return; }
        _startup.Remove(it); _startSel.Remove(it); _startMissing.Remove(it); _startSigs.Remove(it); _startRowUis.Remove(it);
        _adviceStartup = _startup;
        RenderCheckAdvice();
        RenderStartup();
        SetStatus($"«{name}» больше не в автозагрузке");
    }
}
