// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Обновления Windows» (пункт меню; та же страница PageDrivers, часть DrvTabWin): активация, обновления Windows и драйверов.
/// Установка обновлений Windows идёт в фоне и не блокирует остальные разделы Merno:
/// в интерфейсе видно, что именно происходит сейчас — поиск, скачивание или установка N-го обновления.
/// </summary>
public partial class MainWindow
{
    private bool _winBuilt, _winSearching, _winInstalling, _winShowHidden;

    /// <summary>
    /// Идёт фоновая установка обновлений Windows или драйверов: Merno нельзя закрывать, перезапускать и пересоздавать окно,
    /// иначе установка оборвётся на середине (обычное закрытие и так спрашивает, MainWindow.Tray.cs). true — действие отменено.
    /// </summary>
    private bool BlockedByWinInstall(string what)
    {
        if (!_winInstalling) return false;
        Info($"Сейчас устанавливаются обновления Windows или драйверы. {what} после её окончания: иначе установка оборвётся на середине.", "Подождите");
        return true;
    }
    private List<WinPending> _winPending = new();
    private List<DriverUpdate> _drvUpdatesWin = new();
    private readonly HashSet<string> _drvUpdSel = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CheckBox> _drvUpdChecks = new(StringComparer.OrdinalIgnoreCase);
    private Button? _drvUpdBtn, _drvUpdAllBtn;
    private TextBlock? _drvUpdCount;

    private ProgressBar? _winBar;
    private TextBlock? _winStageText, _winPercentText, _winItemText, _winSubText;
    private Border? _winProgressBox;

    private Border? _winHeroTile;
    private TextBlock? _winHeroIcon, _winHeroTitle, _winHeroSub;
    private DateTime? _winLastChecked;

    private void InitWinTab()
    {
        BtnWinRefresh.Click += (_, _) =>
        {
            if (_winSearching || _winInstalling) { SetStatus("Подождите: обновления уже проверяются или устанавливаются"); return; }
            _winBuilt = false;
            Fire(BuildWinTabAsync, "Windows");
        };
    }

    private void NoteWin(string text, string tone = "sub")
    {
        WinNote.Text = text ?? "";
        WinNoteBox.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        WinNoteIcon.Text = tone switch { "ok" => Glyph.Check, "warn" or "bad" => Glyph.Warn, _ => Glyph.Sync };
        WinNoteIcon.Foreground = B(tone switch { "ok" => "Ok", "warn" => "Warn", "bad" => "Bad", _ => "Sub" });
    }

    private string WinBuildSummary()
    {
        var s = _ctx.S;
        if (s != null && !string.IsNullOrWhiteSpace(s.OS))
            return s.OS.Trim();
        return $"Windows (сборка {Environment.OSVersion.Version.Build})";
    }

    private Border CreateWinHeroBar()
    {
        _winHeroIcon = new TextBlock
        {
            Text = Glyph.Sync,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 18,
            Foreground = B("Accent"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _winHeroTile = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = _winHeroIcon
        };

        _winHeroTitle = new TextBlock
        {
            Text = "Проверяю обновления…",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        };
        _winHeroSub = new TextBlock
        {
            Text = Typo.Nbsp("Ищу обновления Windows и драйверов · " + WinBuildSummary()),
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 0)
        };

        var leftText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        leftText.Children.Add(_winHeroTitle);
        leftText.Children.Add(_winHeroSub);

        var left = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_winHeroTile, Dock.Left);
        left.Children.Add(_winHeroTile);
        left.Children.Add(leftText);

        var openWinUpd = new Button
        {
            Content = "Открыть Центр обновления",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        openWinUpd.Click += (_, _) => Sh.Open("ms-settings:windowsupdate");

        string limitText = _settings.DownloadLimitMbps > 0
            ? $"Лимит: {_settings.DownloadLimitMbps}\u00A0Мбит/с"
            : "Лимит скорости";
        var limitBtn = new Button
        {
            Content = limitText,
            FontSize = 13,
            Padding = new Thickness(12, 6, 12, 6),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Настроить ограничение скорости фоновых загрузок Merno, установщика программ и обновлений Windows"
        };
        limitBtn.Click += (_, _) => OpenFeature("PageSettings", "RowNetLimit");

        var actions = new WrapPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        actions.Children.Add(openWinUpd);
        actions.Children.Add(limitBtn);

        var dp = new DockPanel();
        DockPanel.SetDock(actions, Dock.Right);
        dp.Children.Add(actions);
        dp.Children.Add(left);

        // В узком окне (860px) переносим кнопки действий под заголовок, чтобы текст не сжимался в столбик
        dp.SizeChanged += (_, _) =>
        {
            bool narrow = dp.ActualWidth - actions.DesiredSize.Width < 260;
            if (narrow == (DockPanel.GetDock(actions) == Dock.Bottom)) return;
            DockPanel.SetDock(actions, narrow ? Dock.Bottom : Dock.Right);
            actions.HorizontalAlignment = narrow ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            actions.Margin = narrow ? new Thickness(50, 12, 0, 0) : new Thickness(16, 0, 0, 0);
        };

        UpdateWinHero("accent", Glyph.Sync, "Проверяю обновления…", "Ищу обновления Windows и драйверов · " + WinBuildSummary());

        return new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 14, 18, 14),
            Margin = new Thickness(0, 0, 0, 18),
            SnapsToDevicePixels = true,
            Child = dp
        };
    }

    private void UpdateWinHero(string tone, string glyph, string headline, string subtitle)
    {
        if (_winHeroTile == null || _winHeroIcon == null || _winHeroTitle == null || _winHeroSub == null) return;
        string brushKey = tone switch { "ok" => "Ok", "warn" => "Warn", "bad" => "Bad", _ => "Accent" };
        var brush = B(brushKey);
        _winHeroIcon.Text = glyph;
        _winHeroIcon.Foreground = brush;
        if (brush is SolidColorBrush sb)
        {
            var bg = new SolidColorBrush(Color.FromArgb(0x22, sb.Color.R, sb.Color.G, sb.Color.B));
            bg.Freeze();
            _winHeroTile.Background = bg;
        }
        else
            _winHeroTile.Background = B("Surface2");
        _winHeroTitle.Text = headline;
        _winHeroSub.Text = Typo.Nbsp(subtitle);
    }

    private (StackPanel Section, TextBlock CountBadge, StackPanel Body) CreateHistorySection()
    {
        var section = new StackPanel { Margin = new Thickness(0, 0, 0, 20) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 4) };
        head.Children.Add(new TextBlock
        {
            Text = "\uE81C",
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 12,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0)
        });
        head.Children.Add(new TextBlock
        {
            Text = "УСТАНОВЛЕННЫЕ ОБНОВЛЕНИЯ",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });
        var countBadge = new TextBlock
        {
            Text = "",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Accent"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        head.Children.Add(countBadge);
        section.Children.Add(head);

        section.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Последние обновления из журнала Windows. Нажмите на запись, чтобы открыть статью или найти обновление (KB) на сайте Microsoft."),
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            Margin = new Thickness(2, 0, 2, 10),
            MaxWidth = 720,
            HorizontalAlignment = HorizontalAlignment.Left
        });

        var body = new StackPanel();
        var panel = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(0),
            ClipToBounds = true,
            SnapsToDevicePixels = true,
            Child = body
        };
        section.Children.Add(panel);
        return (section, countBadge, body);
    }

    private void RenderInstalledHistory(StackPanel body, TextBlock countBadge, List<InstalledWinUpdate> items)
    {
        body.Children.Clear();
        if (items.Count == 0)
        {
            countBadge.Text = "";
            countBadge.Visibility = Visibility.Collapsed;
            body.Children.Add(DrvRow("Сведения об установленных обновлениях недоступны.", "", null, B("Sub"), Glyph.Info));
            TrimLastDivider(body);
            return;
        }

        countBadge.Text = $"· {items.Count}";
        countBadge.Visibility = Visibility.Visible;

        foreach (var item in items)
        {
            string? url = item.SupportUrl;
            var row = new Border
            {
                Style = (Style)FindResource("RowStatic"),
                MinHeight = 46,
                Padding = new Thickness(16, 9, 16, 9),
                Cursor = url != null ? System.Windows.Input.Cursors.Hand : System.Windows.Input.Cursors.Arrow
            };
            Button? uninstallBtn = null;
            if (url != null)
            {
                row.ToolTip = url.Contains("catalog.update.microsoft.com/Search.aspx", StringComparison.OrdinalIgnoreCase)
                    ? $"Найти {item.Kb} в каталоге Microsoft Update"
                    : url.Contains("support.microsoft.com/search", StringComparison.OrdinalIgnoreCase)
                        ? $"Найти {item.Kb} на сайте Microsoft"
                        : $"Открыть статью {item.Kb} на сайте Microsoft";
                row.MouseLeftButtonUp += (_, e) =>
                {
                    if (uninstallBtn != null && e.OriginalSource is FrameworkElement fe && IsInside(fe, uninstallBtn))
                        return;
                    Sh.Open(url);
                };
            }

            var dp = new DockPanel();

            var kbPill = new Border
            {
                Background = B("Surface2"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8, 3, 8, 3),
                MinWidth = 96,
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = item.Kb,
                    FontFamily = MonoFont,
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("Accent"),
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            DockPanel.SetDock(kbPill, Dock.Left);
            dp.Children.Add(kbPill);

            bool canUninstall = WinUpdate.NormalizeKbDigits(item.Kb) != null;
            if (!string.IsNullOrEmpty(item.DateText) || url != null || canUninstall)
            {
                var right = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(14, 0, 0, 0)
                };
                if (!string.IsNullOrEmpty(item.DateText))
                {
                    right.Children.Add(new TextBlock
                    {
                        Text = item.DateText,
                        FontSize = 12,
                        Foreground = B("Sub"),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                if (url != null)
                {
                    right.Children.Add(new TextBlock
                    {
                        Text = "\uE8A7",
                        FontFamily = (FontFamily)FindResource("Icons"),
                        FontSize = 11,
                        Foreground = B("Sub"),
                        Opacity = 0.72,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(string.IsNullOrEmpty(item.DateText) ? 0 : 10, 1, 0, 0)
                    });
                }
                if (canUninstall)
                {
                    uninstallBtn = new Button
                    {
                        Content = "Удалить",
                        Style = (Style)FindResource("ActionRemove"),
                        FontSize = 12,
                        Padding = new Thickness(10, 4, 10, 4),
                        Margin = new Thickness((!string.IsNullOrEmpty(item.DateText) || url != null) ? 12 : 0, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center,
                        ToolTip = $"Удалить обновление {item.Kb}",
                        IsEnabled = !_winInstalling
                    };
                    var captured = item;
                    uninstallBtn.Click += (_, e) => { e.Handled = true; UninstallKbAsync(captured); };
                    right.Children.Add(uninstallBtn);
                }
                DockPanel.SetDock(right, Dock.Right);
                dp.Children.Add(right);
            }

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(item.Description) && !string.Equals(item.Title, item.Description, StringComparison.OrdinalIgnoreCase))
            {
                mid.Children.Add(new TextBlock
                {
                    Text = item.Description,
                    Style = (Style)FindResource("SubText"),
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            dp.Children.Add(mid);

            row.Child = dp;
            body.Children.Add(row);
        }

        TrimLastDivider(body);
    }

    private async Task BuildWinTabAsync()
    {
        if (_winSearching || _winInstalling) return;
        if (_winBuilt) return;
        _winBuilt = true;
        _winSearching = true;
        try
        {
            SetOwn(BtnWinRefresh, false);
            NoteWin("Проверяю активацию и ищу обновления…");
            WinMain.Children.Clear();
            WinSide.Children.Clear();

            // Верхняя карточка состояния и быстрых действий
            WinMain.Children.Add(CreateWinHeroBar());

            // Плоские секции правого инспектора и секции левого полотна: страница не пустая, пока идёт долгий поиск
            WinSide.Children.Add(RailDivider());
            WinSide.Children.Add(new TextBlock { Text = "АКТИВАЦИЯ WINDOWS", Style = (Style)FindResource("RailSecTitle") });
            var actBody = new StackPanel();
            actBody.Children.Add(new TextBlock { Text = "Проверяю активацию…", Style = (Style)FindResource("SubText") });
            WinSide.Children.Add(actBody);

            var (updSec, _, updBody) = DrvSection("Обновления Windows", Glyph.Sync);
            updBody.Children.Add(DrvRow("Ищу обновления Windows…", "Поиск может занять 1–3 минуты. Остальными разделами Merno можно пользоваться."));
            TrimLastDivider(updBody);
            WinMain.Children.Add(updSec);

            var (drvSec, _, drvBody) = DrvSection("Обновления драйверов", Glyph.Download,
                "Драйверы из Центра обновления Windows.");
            drvBody.Children.Add(DrvRow("Ищу обновления драйверов…", "Поиск может занять пару минут."));
            TrimLastDivider(drvBody);
            WinMain.Children.Add(drvSec);

            var (histSec, histCount, histBody) = CreateHistorySection();
            histBody.Children.Add(DrvRow("Читаю журнал установленных обновлений…", "Локальный опрос без выхода в сеть."));
            TrimLastDivider(histBody);
            WinMain.Children.Add(histSec);

            bool rebootPending = WinUpdate.RebootPending();
            WinSide.Children.Add(RailDivider());
            WinSide.Children.Add(new TextBlock { Text = "СИСТЕМА", Style = (Style)FindResource("RailSecTitle") });
            var sysBody = new StackPanel();
            WinSide.Children.Add(sysBody);
            FillWinSystem(sysBody, rebootPending);

            // три проверки параллельно: локальный журнал и активация рисуются сразу по мере готовности,
            // а обновления Windows и драйверов ищутся одним общим проходом WUA (вместо двух сессий PowerShell)
            List<WinPending> pending = new();
            List<DriverUpdate> drvUps = new();
            string? updErr = null;
            string? drvErr = null;

            async Task RunActivationAsync()
            {
                (bool? Active, string Text) act = (null, "Не удалось проверить активацию");
                try { act = await Task.Run(() => WinUpdate.Activation()); }
                catch (Exception ex) { Log.Warn("Активация: " + ex.Message); }
                actBody.Children.Clear();
                var actLine = new StackPanel { Orientation = Orientation.Horizontal };
                actLine.Children.Add(new TextBlock
                {
                    Text = act.Active == true ? Glyph.Check : act.Active == false ? Glyph.Warn : Glyph.Info,
                    FontFamily = (FontFamily)FindResource("Icons"),
                    FontSize = 13,
                    Foreground = act.Active == true ? B("Ok") : act.Active == false ? B("Warn") : B("Sub"),
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 3, 9, 0)
                });
                actLine.Children.Add(new TextBlock
                {
                    Text = act.Text,
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = act.Active == true ? B("Ok") : act.Active == false ? B("Warn") : B("Text"),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 260
                });
                actBody.Children.Add(actLine);
                if (act.Active != true)
                {
                    var open = new Button { Content = "Открыть параметры", Style = (Style)FindResource("Outline"), HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(12, 7, 12, 7) };
                    open.Click += (_, _) => WinUpdate.OpenActivationSettings();
                    actBody.Children.Add(open);
                }
            }

            async Task RunHistoryAsync()
            {
                List<InstalledWinUpdate> history = new();
                try { history = await Task.Run(() => WinUpdate.InstalledHistory(12)); }
                catch (Exception ex) { Log.Warn("Журнал обновлений: " + ex.Message); }
                RenderInstalledHistory(histBody, histCount, history);
            }

            async Task RunPendingAsync()
            {
                List<WinPending>? gotSoft = null;
                List<DriverUpdate>? gotDrv = null;
                string? err = null;
                try { (gotSoft, gotDrv, err) = await Task.Run(() => WinUpdate.FindAllPending(_winShowHidden)); }
                catch (Exception ex) { err = ex.Message; }
                pending = gotSoft ?? new();
                drvUps = gotDrv ?? new();
                updErr = err;
                drvErr = err;
                _winPending = pending;
                _drvUpdatesWin = drvUps;
                RenderWinUpdates(updBody, pending, updErr);
                RenderDriverUpdates(drvBody, drvUps, drvErr);
            }

            await Task.WhenAll(RunActivationAsync(), RunHistoryAsync(), RunPendingAsync());

            _winLastChecked = DateTime.Now;
            rebootPending = WinUpdate.RebootPending();
            sysBody.Children.Clear();
            FillWinSystem(sysBody, rebootPending);

            int visibleCount = pending.Count(u => !u.IsHidden);
            int problems = visibleCount + drvUps.Count;
            string checkedPrefix = $"Последняя проверка: {_winLastChecked:HH:mm} · {WinBuildSummary()}";
            if (updErr != null || drvErr != null)
            {
                UpdateWinHero("warn", Glyph.Warn, "Не всё удалось проверить", checkedPrefix);
                NoteWin("Не всё удалось проверить", "bad");
            }
            else if (problems > 0)
            {
                string sub = rebootPending ? checkedPrefix + " · Требуется перезагрузка" : checkedPrefix;
                UpdateWinHero("accent", Glyph.Download, $"Доступно обновлений: {problems}", sub);
                NoteWin($"Найдено обновлений: {problems}", "warn");
            }
            else if (rebootPending)
            {
                UpdateWinHero("warn", Glyph.Warn, "Требуется перезагрузка", checkedPrefix);
                NoteWin("Требуется перезагрузка", "warn");
            }
            else
            {
                UpdateWinHero("ok", Glyph.Check, "Доступных обновлений Windows не найдено", checkedPrefix);
                NoteWin("Доступных обновлений не найдено", "ok");
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Windows: " + ex.Message); Log.Skip(ex.ToString());
            UpdateWinHero("bad", Glyph.Warn, "Не удалось проверить обновления", WinBuildSummary());
            NoteWin("Не удалось проверить обновления. Нажмите «Проверить ещё раз».", "bad");
        }
        finally { _winSearching = false; SetOwn(BtnWinRefresh, true); }
    }

    private void FillWinSystem(StackPanel body, bool reboot)
    {
        var s = _ctx.S;
        if (s == null)
        {
            body.Children.Add(new TextBlock { Text = "Сведения ещё собираются. Откройте раздел чуть позже.", Style = (Style)FindResource("SubText") });
            return;
        }
        string win = string.Join(" ", new[] { System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim(), s.Edition }.Where(x => !string.IsNullOrWhiteSpace(x)));
        body.Children.Add(new TextBlock { Text = win.Length > 0 ? win : "Windows", FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        string arch = Environment.Is64BitOperatingSystem ? "64-битная система" : "32-битная система";
        string buildInfo = s.Build > 0 ? $"{arch} · {s.Build}.{s.Ubr}" : arch;
        body.Children.Add(new TextBlock { Text = buildInfo, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 3, 0, 10) });
        var rb = new StackPanel { Orientation = Orientation.Horizontal };
        rb.Children.Add(new TextBlock
        {
            Text = reboot ? Glyph.Warn : Glyph.Check,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 12,
            Foreground = B(reboot ? "Warn" : "Ok"),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 8, 0)
        });
        rb.Children.Add(new TextBlock
        {
            Text = reboot ? "Требуется перезагрузка" : "Перезагрузка не требуется",
            FontSize = 12,
            Foreground = B(reboot ? "Warn" : "Ok"),
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(rb);
    }

    private void RenderWinUpdates(StackPanel body, List<WinPending> list, string? err)
    {
        body.Children.Clear();
        _winProgressBox = null;
        if (err != null)
        {
            Log.Warn("Обновления Windows: " + err);
            var retry = new Button { Content = "Повторить", Style = (Style)FindResource("ActionNeutral"), Padding = new Thickness(14, 5, 14, 5) };
            retry.Click += (_, _) => { _winBuilt = false; Fire(BuildWinTabAsync, "Windows"); };
            body.Children.Add(DrvRow("Не удалось проверить обновления Windows", "Проверьте интернет и попробуйте позже.", retry, B("Warn"), Glyph.Warn));
            TrimLastDivider(body);
            return;
        }
        if (list.Count == 0)
        {
            var toggleEmpty = CreateShowHiddenToggle();
            var emptyBar = new WrapPanel { Margin = new Thickness(16, 10, 16, 2) };
            emptyBar.Children.Add(toggleEmpty);
            body.Children.Add(emptyBar);
            body.Children.Add(DrvRow(
                _winShowHidden ? "Обновлений нет" : "Новых обновлений нет",
                _winShowHidden ? "Доступных или скрытых обновлений системы не найдено." : "Включите «Показать скрытые», чтобы увидеть ранее скрытые обновления.",
                null, B("Ok"), Glyph.Check));
            TrimLastDivider(body);
            return;
        }

        // список с галочками: по умолчанию отмечены все видимые; скрытые можно вернуть кнопкой «Показать»
        _winSel.Clear();
        foreach (var u in list) if (!u.IsHidden && !string.IsNullOrEmpty(u.Id)) _winSel.Add(u.Id);
        int visibleTotal = list.Count(u => !u.IsHidden);
        var install = new Button { Content = "Установить отмеченные", Style = (Style)FindResource("ActionInstall"), FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6) };
        var installAll = new Button { Content = "Установить все", Style = (Style)FindResource("ActionNeutral"), FontSize = 12, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6), IsEnabled = visibleTotal > 0 && !_winInstalling };
        var count = new TextBlock { Foreground = B("Accent"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 8) };
        var showHiddenToggle = CreateShowHiddenToggle();
        void Upd()
        {
            count.Text = visibleTotal > 0 ? $"Отмечено: {_winSel.Count} из {visibleTotal}" : "Все обновления скрыты";
            install.IsEnabled = _winSel.Count > 0 && !_winInstalling;
            install.Content = _winSel.Count > 0 ? $"Установить отмеченные ({_winSel.Count})" : "Установить отмеченные";
        }
        install.Click += (_, _) => StartWinUpdateInstall(install, _winSel.ToList());
        installAll.Click += (_, _) => StartWinUpdateInstall(installAll, null);
        var bar = new WrapPanel { Margin = new Thickness(16, 12, 16, 4) };
        bar.Children.Add(count); bar.Children.Add(install); bar.Children.Add(installAll); bar.Children.Add(showHiddenToggle);
        body.Children.Add(bar);
        foreach (var u in list)
        {
            var row = new Border { Style = (Style)FindResource("Row"), Padding = new Thickness(16, 10, 16, 10), Cursor = u.IsHidden ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand };
            var dp = new DockPanel();
            bool validId = WinUpdate.IsValidUpdateId(u.Id);
            var cb = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = !u.IsHidden && (u.Id == null || _winSel.Contains(u.Id)), IsEnabled = !u.IsHidden && u.Id != null,
                                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var id = u.Id;
            cb.Checked += (_, _) => { if (id != null && !u.IsHidden) _winSel.Add(id); Upd(); };
            cb.Unchecked += (_, _) => { if (id != null) _winSel.Remove(id); Upd(); };
            DockPanel.SetDock(cb, Dock.Left);
            dp.Children.Add(cb);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            if (!string.IsNullOrEmpty(u.Size))
            {
                right.Children.Add(new TextBlock { Text = u.Size, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, validId ? 10 : 0, 0) });
            }
            Button? hideBtn = null;
            if (validId)
            {
                bool targetHidden = !u.IsHidden;
                hideBtn = new Button
                {
                    Content = u.IsHidden ? "Показать" : "Скрыть",
                    Style = (Style)FindResource("ActionNeutral"),
                    FontSize = 12,
                    Padding = new Thickness(10, 4, 10, 4),
                    VerticalAlignment = VerticalAlignment.Center,
                    IsEnabled = !_winInstalling,
                    ToolTip = u.IsHidden
                        ? "Вернуть обновление в список доступных"
                        : "Скрыть это обновление, чтобы Windows Update его не предлагал"
                };
                var captured = u;
                hideBtn.Click += (_, e) => { e.Handled = true; SetUpdateHiddenAsync(captured, targetHidden); };
                right.Children.Add(hideBtn);
            }
            if (right.Children.Count > 0)
            {
                DockPanel.SetDock(right, Dock.Right);
                dp.Children.Add(right);
            }

            row.MouseLeftButtonUp += (_, e) =>
            {
                if (e.OriginalSource is FrameworkElement fe && (IsInside(fe, cb) || (hideBtn != null && IsInside(fe, hideBtn)))) return;
                if (cb.IsEnabled) cb.IsChecked = cb.IsChecked != true;
            };

            var titlePanel = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titlePanel.Children.Add(new TextBlock
            {
                Text = u.Title ?? "Обновление",
                FontSize = 14,
                Foreground = B(u.IsHidden ? "Sub" : "Text"),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (u.IsHidden)
            {
                titlePanel.Children.Add(new TextBlock
                {
                    Text = "Скрыто (не будет установлено)",
                    Style = (Style)FindResource("SubText"),
                    FontSize = 11,
                    Foreground = B("Warn"),
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            dp.Children.Add(titlePanel);
            row.Child = dp;
            body.Children.Add(row);
        }
        Upd();

        var box = new Border { Style = (Style)FindResource("RowStatic"), Visibility = Visibility.Collapsed };
        var sp = new StackPanel();
        var head = new DockPanel();
        _winPercentText = new TextBlock { Foreground = B("Accent"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_winPercentText, Dock.Right);
        head.Children.Add(_winPercentText);
        _winStageText = new TextBlock { Text = "Готовлю установку…", FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center };
        head.Children.Add(_winStageText);
        sp.Children.Add(head);
        _winBar = new ProgressBar { Height = 6, Margin = new Thickness(0, 9, 0, 6), Minimum = 0, Maximum = 1, Value = 0, IsIndeterminate = true, Foreground = B("Accent"), Background = B("Surface2"), BorderThickness = new Thickness(0) };
        sp.Children.Add(_winBar);
        _winItemText = new TextBlock { Style = (Style)FindResource("SubText"), TextWrapping = TextWrapping.Wrap };
        sp.Children.Add(_winItemText);
        _winSubText = new TextBlock { Style = (Style)FindResource("SubText"), Foreground = B("Warn"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), Visibility = Visibility.Collapsed };
        sp.Children.Add(_winSubText);
        box.Child = sp;
        body.Children.Add(box);
        _winProgressBox = box;

        body.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Обновления устанавливаются по одному. Пока идёт установка, остальными разделами можно пользоваться. Перезагружать компьютер до конца установки не нужно."),
            Style = (Style)FindResource("SubText"), Margin = new Thickness(12, 6, 12, 4), TextWrapping = TextWrapping.Wrap
        });
    }

    private void RenderDriverUpdates(StackPanel body, List<DriverUpdate> list, string? err)
    {
        body.Children.Clear();
        _drvUpdChecks.Clear();
        _drvUpdSel.IntersectWith(list.Select(u => u.Id));
        if (err != null)
        {
            Log.Warn("Обновления драйверов: " + err);
            var retry = new Button { Content = "Повторить", Style = (Style)FindResource("ActionNeutral"), Padding = new Thickness(14, 5, 14, 5) };
            retry.Click += (_, _) => { _winBuilt = false; Fire(BuildWinTabAsync, "Windows"); };
            body.Children.Add(DrvRow("Не удалось проверить драйверы", "Проверьте интернет и попробуйте позже.", retry, B("Warn"), Glyph.Warn));
            TrimLastDivider(body);
            return;
        }
        if (list.Count == 0)
        {
            body.Children.Add(DrvRow("Обновлений драйверов не найдено", "Доступных драйверов через Центр обновления Windows не найдено.", null, B("Ok"), Glyph.Check));
            TrimLastDivider(body);
            return;
        }

        var bar = new WrapPanel { Margin = new Thickness(16, 12, 16, 4) };
        _drvUpdCount = new TextBlock { Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 8), FontWeight = FontWeights.SemiBold };
        _drvUpdBtn = new Button { Content = "Установить отмеченные", Style = (Style)FindResource("ActionInstall"), FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6) };
        _drvUpdBtn.Click += (_, _) => StartDriverInstall(_drvUpdSel.ToList());
        _drvUpdAllBtn = new Button { Content = "Установить все", Style = (Style)FindResource("ActionNeutral"), FontSize = 12, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(14, 6, 14, 6) };
        _drvUpdAllBtn.Click += (_, _) => StartDriverInstall(_drvUpdatesWin.Select(u => u.Id).ToList());
        var all = new Button { Content = "Отметить все", Style = (Style)FindResource("ActionNeutral"), FontSize = 12, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 6, 12, 6) };
        all.Click += (_, _) => SetAllDrvSelected(true);
        var none = new Button { Content = "Снять все", Style = (Style)FindResource("ActionNeutral"), FontSize = 12, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(12, 6, 12, 6) };
        none.Click += (_, _) => SetAllDrvSelected(false);
        bar.Children.Add(_drvUpdCount);
        bar.Children.Add(_drvUpdBtn);
        bar.Children.Add(_drvUpdAllBtn);
        bar.Children.Add(all);
        bar.Children.Add(none);
        body.Children.Add(bar);

        foreach (var u in list)
        {
            var row = new Border { Style = (Style)FindResource("Row"), Padding = new Thickness(16, 10, 16, 10) };
            var dp = new DockPanel();
            var one = new Button { Content = "Установить", Style = (Style)FindResource("ActionInstall"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            var id = u.Id;
            one.Click += (_, _) => StartDriverInstall(new List<string> { id });
            DockPanel.SetDock(one, Dock.Right);
            dp.Children.Add(one);
            var cb = new CheckBox
            {
                Style = (Style)FindResource("Check"), IsChecked = _drvUpdSel.Contains(u.Id),
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
                ToolTip = "Отметить драйвер"
            };
            cb.Checked += (_, _) => { _drvUpdSel.Add(u.Id); UpdateDrvSel(); };
            cb.Unchecked += (_, _) => { _drvUpdSel.Remove(u.Id); UpdateDrvSel(); };
            DockPanel.SetDock(cb, Dock.Left);
            dp.Children.Add(cb);
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = u.Title ?? "Драйвер", ToolTip = u.Raw, FontWeight = FontWeights.SemiBold, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            var sub = string.Join(" · ", new[] { !string.IsNullOrEmpty(u.Date) ? "от " + u.Date : null, u.Size }.Where(x => !string.IsNullOrEmpty(x)));
            if (sub.Length > 0) sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), Margin = new Thickness(0, 3, 0, 0) });
            dp.Children.Add(sp);
            row.Child = dp;
            body.Children.Add(row);
            _drvUpdChecks[u.Id] = cb;
        }
        TrimLastDivider(body);
        UpdateDrvSel();
    }

    private void SetAllDrvSelected(bool on)
    {
        foreach (var (id, cb) in _drvUpdChecks)
        {
            if (on) _drvUpdSel.Add(id); else _drvUpdSel.Remove(id);
            cb.IsChecked = on;
        }
        UpdateDrvSel();
    }

    private void UpdateDrvSel()
    {
        if (_drvUpdCount != null) _drvUpdCount.Text = _drvUpdSel.Count == 0 ? "" : $"Отмечено: {_drvUpdSel.Count}";
        if (_drvUpdBtn != null) _drvUpdBtn.IsEnabled = _drvUpdSel.Count > 0 && !_winInstalling;
        if (_drvUpdAllBtn != null) _drvUpdAllBtn.IsEnabled = _drvUpdatesWin.Count > 0 && !_winInstalling;
    }

    // ---------- скрытие/возврат обновлений и удаление KB ----------
    private CheckBox CreateShowHiddenToggle()
    {
        var toggle = new CheckBox
        {
            Content = "Показать скрытые",
            Style = (Style)FindResource("Check"),
            IsChecked = _winShowHidden,
            IsEnabled = !_winSearching && !_winInstalling,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(4, 0, 0, 8),
            ToolTip = "Показать обновления Windows, ранее скрытые пользователем"
        };
        toggle.Click += (_, _) =>
        {
            if (_winSearching || _winInstalling)
            {
                toggle.IsChecked = _winShowHidden;
                SetStatus("Подождите: обновления уже проверяются или устанавливаются");
                return;
            }
            _winShowHidden = toggle.IsChecked == true;
            _winBuilt = false;
            Fire(BuildWinTabAsync, "Windows");
        };
        return toggle;
    }

    private async void SetUpdateHiddenAsync(WinPending update, bool hidden)
    {
        if (_winInstalling || _winSearching) { SetStatus("Подождите: обновления уже проверяются или устанавливаются"); return; }
        string? validId = WinUpdate.NormalizeUpdateId(update.Id);
        if (validId == null) { Warn("Некорректный идентификатор обновления."); return; }

        string title = string.IsNullOrWhiteSpace(update.Title) ? "обновление" : update.Title;
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(
                new ElevatedJob { SetWinUpdateHidden = new WinUpdateHiddenCommand { UpdateId = validId, Hidden = hidden } },
                hidden ? "Скрываю обновление Windows с правами администратора…" : "Возвращаю обновление Windows с правами администратора…");
            if (jr == null) return;
            if (!jr.Ok)
            {
                Warn(!string.IsNullOrEmpty(jr.Message) ? jr.Message : (hidden ? "Не удалось скрыть обновление." : "Не удалось вернуть обновление в список."));
                return;
            }
        }
        else
        {
            SetStatus(hidden ? $"Скрываю {title}…" : $"Возвращаю {title}…", detectError: false);
            var (ok, err) = await Task.Run(() => WinUpdate.SetUpdateHidden(validId, hidden));
            if (!ok)
            {
                Warn(err ?? (hidden ? "Не удалось скрыть обновление." : "Не удалось вернуть обновление в список."));
                return;
            }
        }

        SetStatus(hidden
            ? "Обновление скрыто. Чтобы вернуть его, включите «Показать скрытые»"
            : "Обновление снова доступно для установки");
        _winBuilt = false;
        await BuildWinTabAsync();
    }

    private async void UninstallKbAsync(InstalledWinUpdate item)
    {
        if (_winInstalling || _winSearching) { SetStatus("Подождите: обновления уже проверяются или устанавливаются"); return; }
        string? validKb = WinUpdate.NormalizeKbId(item.Kb);
        if (validKb == null) { Warn("Некорректный идентификатор KB."); return; }

        string msg = $"Удалить обновление {validKb}?\n\n{item.Title}\n\n" +
                     "Внимание: удаление системного обновления может потребовать перезагрузки компьютера. " +
                     "Некоторые накопительные и защитные обновления Windows не позволяют себя удалить.";
        if (!Ask(msg, "Удаление обновления", MessageBoxImage.Warning, "Удалить")) return;

        bool ok;
        bool reboot;
        string? err;
        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(
                new ElevatedJob { UninstallKb = validKb },
                $"Удаляю обновление {validKb} с правами администратора…");
            if (jr == null) return;
            ok = jr.Ok;
            reboot = jr.Reboot;
            err = jr.Message;
        }
        else
        {
            _winInstalling = true;
            UpdateAdminLoginEnabled();
            SetStatus($"Удаляю обновление {validKb}…", detectError: false);
            try { (ok, reboot, err) = await Task.Run(() => WinUpdate.UninstallKb(validKb)); }
            finally { _winInstalling = false; UpdateAdminLoginEnabled(); }
        }

        if (!ok)
        {
            Warn(!string.IsNullOrEmpty(err) ? err : $"Не удалось удалить обновление {validKb}.");
            if (reboot) AskReboot();
            return;
        }

        Info($"Обновление {validKb} удалено." + (reboot ? "\n\nПерезагрузите компьютер, чтобы завершить удаление." : ""));
        if (reboot) AskReboot();
        _winBuilt = false;
        await BuildWinTabAsync();
    }

    // ---------- установка обновлений Windows (без блокировки программы) ----------
    private readonly HashSet<string> _winSel = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>only — какие обновления ставить (null — все).</summary>
    private async void StartWinUpdateInstall(Button btn, List<string>? only)
    {
        if (_winInstalling || _winSearching) { SetStatus("Подождите: обновления уже проверяются или устанавливаются"); return; }
        if (_updInstalling) { SetStatus("Подождите: Merno обновляется и скоро перезапустится"); return; }   // иначе перезапуск оборвёт установку
        int count = only?.Count ?? _winPending.Count;
        if (count == 0) return;
        string question = only == null
            ? $"Установить все найденные обновления Windows ({count})?"
            : $"Установить выбранные обновления Windows ({count})?";
        if (!Ask($"{question}\n\nЭто может занять до часа. Компьютером можно пользоваться как обычно, " +
                 "ход установки будет виден здесь. Перезагружать компьютер до конца установки не нужно.",
                 "Обновления Windows", MessageBoxImage.Question, "Установить обновления")) return;

        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob { WindowsUpdates = true, WindowsUpdateIds = only?.ToList() }, "Устанавливаю обновления Windows с правами администратора…");
            if (jr == null) return;
            if (!jr.Ok || !string.IsNullOrEmpty(jr.Message))
            {
                Warn(!string.IsNullOrEmpty(jr.Message) ? jr.Message : "Не удалось установить обновления Windows. Попробуйте позже.");
                if (jr.Reboot) AskReboot();
            }
            else
            {
                Info($"Установлено обновлений: {jr.Installed}." + (jr.Reboot ? "\n\nПерезагрузите компьютер." : ""));
                if (jr.Reboot) AskReboot();
            }
            _winBuilt = false;
            await BuildWinTabAsync();
            return;
        }

        _winInstalling = true; Cleaner.UpdatesInstalling = true;
        UpdateAdminLoginEnabled();
        btn.IsEnabled = false;
        UpdateDrvSel();
        _winBuilt = false;
        ShowWinProgress("Готовлю установку…");
        SetStatus("Устанавливаю обновления Windows в фоне. Можно пользоваться Merno", detectError: false);
        Log.Head("Обновления Windows");
        _qWinGen = QueueSingle("Обновления Windows", $"Обновления Windows ({count})");

        _ = Task.Run(() =>
        {
            var result = WinUpdate.InstallAll(p => Dispatcher.BeginInvoke(new Action(() => ShowWinProgress(p))), only);
            Dispatcher.BeginInvoke(new Action(async () => await FinishWinInstallAsync(result, count)));
        });
    }

    private int _qWinGen = -1, _qDrvGen = -1;   // полоска внизу (MainWindow.InstallProgress.cs) для фоновых установок

    private void ShowWinProgress(string text)
    {
        QueueSingleDetail(_qWinGen, text);
        if (_winProgressBox == null || _winStageText == null || _winBar == null || _winPercentText == null || _winItemText == null || _winSubText == null) return;
        _winProgressBox.Visibility = Visibility.Visible;
        _winStageText.Text = text;
        _winBar.IsIndeterminate = true;
        _winPercentText.Text = "";
        _winItemText.Text = "";
        _winSubText.Visibility = Visibility.Collapsed;
    }

    private void ShowWinProgress(WinProgress p)
    {
        if (_winProgressBox == null || _winStageText == null || _winBar == null || _winPercentText == null || _winItemText == null || _winSubText == null) return;
        _winProgressBox.Visibility = Visibility.Visible;
        int total = Math.Max(1, p.Total);
        _winBar.Maximum = total;
        _winBar.IsIndeterminate = p.Total <= 0;
        _winBar.Value = Math.Max(0, p.Index - (p.Stage == WinStage.Done ? 0 : 1));
        _winStageText.Text = p.Stage switch
        {
            WinStage.Searching => p.Index > 0 ? $"Проверяю обновление {p.Index} из {total}" : "Ищу обновления Windows…",
            WinStage.Downloading => $"Скачиваю обновление {p.Index} из {total}",
            WinStage.Installing => $"Устанавливаю обновление {p.Index} из {total}",
            WinStage.Done => $"Установлено {p.Index} из {total}",
            _ => "Работаю…"
        };
        _winPercentText.Text = p.Total > 0 ? $"{Math.Min(100, (int)Math.Round(_winBar.Value * 100.0 / total))}%" : "";
        if (!string.IsNullOrWhiteSpace(p.Title)) _winItemText.Text = p.Title;
        QueueSingleDetail(_qWinGen, _winStageText.Text);
        if (!string.IsNullOrWhiteSpace(p.Note))
        {
            _winSubText.Text = "Примечание: " + p.Note.TrimEnd('.') + ". Это обновление можно попробовать поставить позже.";
            _winSubText.Visibility = Visibility.Visible;
        }
        else _winSubText.Visibility = Visibility.Collapsed;
    }

    private async Task FinishWinInstallAsync((int Installed, bool Reboot, string? Error) r, int count)
    {
        _winInstalling = false; Cleaner.UpdatesInstalling = false;
        UpdateAdminLoginEnabled();
        UpdateDrvSel();
        string? err = r.Error ?? (r.Installed == 0 && count > 0 ? "Не удалось установить обновления Windows. Попробуйте позже." : null);
        QueueSingleDone(_qWinGen, err == null, err);
        if (err != null)
        {
            Log.Warn("Установка обновлений Windows: " + err);
            string warnMsg = r.Installed > 0
                ? $"Установлено обновлений: {r.Installed} из {count}.\n\n{err}" + (r.Reboot ? "\n\nПерезагрузите компьютер, чтобы завершить установку." : "")
                : err;
            Warn(warnMsg);
            if (r.Reboot) AskReboot();
        }
        else
        {
            string msg = $"Установлено обновлений: {r.Installed} из {count}." + (r.Reboot ? "\n\nПерезагрузите компьютер, чтобы завершить установку." : "");
            Info(msg);
            if (r.Reboot) AskReboot();
        }
        _winPending = new();   // только что поставлены — старый список обновлений больше не актуален
        _winBuilt = false;
        await BuildWinTabAsync();
        await RefreshPendingAsync();   // после поиска: свежий статус перезагрузки и вдруг что-то не установилось
        if (err == null) ShowPendingHint("Обновления Windows установлены.");
        SetStatus(err == null ? "Обновления Windows установлены" : (r.Installed == 0 ? "Не удалось установить обновления Windows" : "Обновления Windows установились не полностью"));
    }

    // ---------- установка драйверов (тоже без блокировки программы) ----------
    private async void StartDriverInstall(List<string> ids)
    {
        if (_winInstalling || _winSearching) { SetStatus("Подождите: обновления уже проверяются или устанавливаются"); return; }
        if (_updInstalling) { SetStatus("Подождите: Merno обновляется и скоро перезапустится"); return; }
        ids = (ids ?? new()).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct().ToList();
        if (ids.Count == 0) { SetStatus("Не отмечено ни одного драйвера"); return; }
        bool needsRp = RestorePointPolicy.ShouldCreate(RestorePointOperation.DriverUpdate);
        if (!Ask($"Установить драйверы ({ids.Count})?\n\nЭкран может мигнуть, а интернет может ненадолго пропасть. " +
                 "Остальными разделами Merno можно пользоваться." +
                 (needsRp ? "\n\n" + RestorePointPolicy.ConfirmNotice : ""),
                 "Обновления драйверов", MessageBoxImage.Question, "Установить драйверы")) return;

        if (!App.IsAdmin)
        {
            var jr = await RunElevatedJobAsync(new ElevatedJob { InstallDrivers = ids, RestorePoint = needsRp }, "Устанавливаю драйверы с правами администратора…");
            if (jr == null) return;
            if (!jr.Ok || !string.IsNullOrEmpty(jr.Message))
            {
                Warn(!string.IsNullOrEmpty(jr.Message) ? jr.Message : "Не удалось установить драйверы. Проверьте интернет и попробуйте позже.");
                if (jr.Reboot) AskReboot();
            }
            else
            {
                Info($"Установлено драйверов: {jr.Installed}." + (jr.Reboot ? "\n\nПерезагрузите компьютер." : ""));
                if (jr.Reboot) AskReboot();
            }
            _winBuilt = false;
            await BuildWinTabAsync();
            return;
        }

        if (needsRp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync();
            if (!proceed) return;
        }

        _winInstalling = true; Cleaner.UpdatesInstalling = true;
        UpdateAdminLoginEnabled();
        UpdateDrvSel();
        _winBuilt = false;
        NoteWin($"Устанавливаю драйверы ({ids.Count})…");
        _qDrvGen = QueueSingle("Драйверы", $"Драйверы ({ids.Count})");
        SetStatus("Устанавливаю драйверы в фоне. Можно пользоваться Merno", detectError: false);

        _ = Task.Run(() =>
        {
            var result = Drivers.Install(ids);
            Dispatcher.BeginInvoke(new Action(async () => await FinishDriverInstallAsync(result, ids.Count)));
        });
    }

    private async Task FinishDriverInstallAsync((int Installed, bool Reboot, string? Error) r, int count)
    {
        _winInstalling = false; Cleaner.UpdatesInstalling = false;
        UpdateAdminLoginEnabled();
        string? err = r.Error ?? (r.Installed == 0 && count > 0 ? "Не удалось установить драйверы. Проверьте интернет и попробуйте позже." : null);
        QueueSingleDone(_qDrvGen, err == null, err);
        UpdateDrvSel();
        if (err != null)
        {
            Log.Warn("Установка драйверов: " + err);
            string warnMsg = r.Installed > 0
                ? $"Установлено драйверов: {r.Installed} из {count}.\n\n{err}" + (r.Reboot ? "\n\nПерезагрузите компьютер, чтобы новые драйверы заработали." : "")
                : err;
            Warn(warnMsg);
            if (r.Reboot) AskReboot();
        }
        else
        {
            string msg = $"Установлено драйверов: {r.Installed} из {count}." + (r.Reboot ? "\n\nПерезагрузите компьютер, чтобы новые драйверы заработали." : "");
            Info(msg);
            if (r.Reboot) AskReboot();
        }
        await RefreshPendingAsync();
        if (err == null) ShowPendingHint("Драйверы установлены.");
        _winBuilt = false;
        await BuildWinTabAsync();
        SetStatus(err == null ? "Драйверы установлены" : (r.Installed == 0 ? "Не удалось установить драйверы" : "Драйверы установились не полностью"));
    }
}
