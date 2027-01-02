// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Merno.Core;

namespace Merno;

public partial class MainWindow
{
    // ─────────────────────────── ПРАВАЯ ПАНЕЛЬ: ПЛАН НАСТРОЙКИ ───────────────────────────

    private void RenderPlanSide()
    {
        RenderPlanOverview();
        UpdateWizardFooter();
        if (PageFirstRun.SideHidden)
        {
            FirstRunSide.Children.Clear();
            return;
        }

        FirstRunSide.Children.Clear();
        var sp = FirstRunSide;

        var plan = BuildFirstRunPlan();
        var overview = plan.BuildOverview(_frSkipped);
        int stages = plan.StageCount;
        int totalActions = plan.TotalActionCount;

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var cnt = new TextBlock
        {
            Text = stages > 0 ? $"{stages} ЭТАП. · {totalActions} ДЕЙСТ." : "ПУСТО",
            FontFamily = MonoFont,
            FontSize = 11,
            Foreground = stages > 0 ? B("Accent") : B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(cnt, Dock.Right);
        head.Children.Add(cnt);
        head.Children.Add(new TextBlock { Text = "ПЛАН НАСТРОЙКИ", Style = (Style)FindResource("RailSecTitle"), Margin = new Thickness(0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(head);

        int optCount = plan.ModeTweaks.Count + plan.LookTweaks.Count + (plan.MuteGpuSound ? 1 : 0);
        int remCount = plan.DebloatTweaks.Count;
        int instCount = plan.Runtimes.Count + plan.Apps.Count;
        int updCount = (plan.InstallWindowsUpdates ? 1 : 0) + (plan.InstallDrivers ? 1 : 0);

        var catParts = new List<string>();
        if (optCount > 0) catParts.Add($"оптимизация: {optCount}");
        if (remCount > 0) catParts.Add($"удаление: {remCount}");
        if (instCount > 0) catParts.Add($"установка: {instCount}");
        if (updCount > 0) catParts.Add($"обновление: {updCount}");
        if (plan.WillCreateRestorePoint) catParts.Add("точка восст.");

        if (catParts.Count > 0)
        {
            sp.Children.Add(new TextBlock
            {
                Text = string.Join(" · ", catParts),
                FontSize = 11,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        string modeName = _frMode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };

        foreach (var stage in overview)
        {
            int target = stage.StepIndex;
            bool active = plan.StepHasSelection(target);

            string summary;
            if (stage.IsSkipped)
            {
                summary = "Пропущено";
            }
            else if (stage.Groups.Count == 0)
            {
                summary = "Ничего не выбрано";
            }
            else
            {
                var parts = new List<string>();
                if (target == 0 && plan.ModeTweaks.Count > 0)
                    parts.Add($"режим «{modeName}» ({plan.ModeTweaks.Count})");
                foreach (var g in stage.Groups)
                {
                    if (target == 0 && g.Kind == FirstRunActionKind.Optimize)
                        parts.Add(FormatPlanPreview(g.Items, 2));
                    else
                        parts.Add($"{g.Label.ToLowerInvariant()}: {FormatPlanPreview(g.Items, 2)}");
                }
                summary = string.Join("; ", parts);
            }

            var item = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(-6, 0, -6, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            var isp = new StackPanel();
            isp.Children.Add(new TextBlock { Text = stage.Title, FontSize = 11, FontWeight = FontWeights.Medium, Foreground = target == _frStep ? B("Accent") : B("Sub") });
            isp.Children.Add(new TextBlock { Text = summary, FontSize = 12, Foreground = active ? B("Text") : B("Sub"), Opacity = active ? 1.0 : 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });
            item.Child = isp;
            item.MouseEnter += (_, _) => item.Background = B("CardHover");
            item.MouseLeave += (_, _) => item.Background = Brushes.Transparent;
            item.MouseLeftButtonUp += (_, _) => FrGoStep(target);
            sp.Children.Add(item);
        }

        // Контекстные предупреждения (только то, что реально выбрано)
        var warns = new List<string>();
        if (plan.NeedsReboot) warns.Add("После завершения потребуется перезагрузка ПК.");
        if (plan.HasIrreversibleChanges) warns.Add("Удаление встроенных приложений нельзя откатить.");
        if (plan.InstallWindowsUpdates) warns.Add("Обновления Windows могут занять 15–30 минут.");

        if (warns.Count > 0)
        {
            sp.Children.Add(new Border { Style = (Style)FindResource("RailDivider"), Margin = new Thickness(0, 12, 0, 12) });
            foreach (var w in warns)
            {
                var wp = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = B("Warn"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 8, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                wp.Children.Add(dot);
                wp.Children.Add(new TextBlock { Text = Typo.Nbsp(w), FontSize = 11, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap });
                sp.Children.Add(wp);
            }
        }

        if (_frStep == FrStepMeta.Length - 1)
        {
            sp.Children.Add(new Border { Style = (Style)FindResource("RailDivider"), Margin = new Thickness(0, 12, 0, 14) });
            _frStartSideBtn = new Button
            {
                Content = "Начать настройку",
                Style = (Style)FindResource("Primary"),
                Padding = new Thickness(16, 10, 16, 10),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                IsEnabled = stages > 0
            };
            _frStartSideBtn.Click += (_, _) => Fire(FirstRunGoAsync, "Мастер настройки");
            sp.Children.Add(_frStartSideBtn);
        }
        else
        {
            _frStartSideBtn = null;
        }

        sp.Children.Add(new TextBlock
        {
            Text = Typo.Nbsp("Настройки Windows можно вернуть позже в «Инструменты» → «Откат изменений»."),
            FontSize = 11,
            Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 9, 0, 0)
        });

        if (_frNextBtn != null && _frStep == FrStepMeta.Length - 1)
            _frNextBtn.IsEnabled = stages > 0;
    }

    // ─────────────────────────── ВЫПОЛНЕНИЕ И СОВЕТЫ СПРАВА ───────────────────────────

    private Button? _frStopButton;
    private void ShowFirstRunStopping()
    {
        if (_isClosed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_frView != FrView.Running || _frStopButton == null) return;
            _frStopButton.IsEnabled = false;
            _frStopButton.Content = "Остановка после текущего действия…";
        });
    }

    private void RenderRunningView()
    {
        FirstRunPanel.Children.Clear();
        FirstRunSide.Children.Clear();

        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 18, 22, 20),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        _frRunCounter = new TextBlock { FontSize = 13, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(_frRunCounter, Dock.Right);
        top.Children.Add(_frRunCounter);
        top.Children.Add(new TextBlock { Text = "Настраиваю Windows…", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = B("Text") });
        sp.Children.Add(top);

        sp.Children.Add(new TextBlock
        {
            Text = "Не закрывайте Merno до завершения установки программ и обновлений.",
            Style = (Style)FindResource("SubText"),
            FontSize = 13,
            Margin = new Thickness(0, 0, 0, 14)
        });

        _frStopButton = new Button
        {
            Content = "Остановить после текущего действия",
            Style = (Style)FindResource("ActionNeutral"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 14)
        };
        _frStopButton.Click += (_, _) =>
        {
            if (_frView != FrView.Running || !_qRunning || _qTitle != "Мастер настройки") return;
            RequestQueueStop();
        };
        if (_qStop) ShowFirstRunStopping();
        sp.Children.Add(_frStopButton);

        var track = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = B("Bg"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 0, 16),
            ClipToBounds = true
        };
        _frRunBarFill = new Border
        {
            Background = B("Accent"),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0
        };
        track.Child = _frRunBarFill;
        track.SizeChanged += (_, _) => UpdateRunProgressVisuals();
        sp.Children.Add(track);

        foreach (var st in _frRunStages)
        {
            var row = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 0, 0, 7),
                SnapsToDevicePixels = true
            };
            var dp = new DockPanel();
            var ico = new TextBlock
            {
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 13,
                Width = 20,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(ico, Dock.Left);
            dp.Children.Add(ico);

            var tsp = new StackPanel();
            var titleTb = new TextBlock { Text = st.Title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var detailTb = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), Visibility = Visibility.Collapsed };
            tsp.Children.Add(titleTb);
            tsp.Children.Add(detailTb);
            dp.Children.Add(tsp);

            row.Child = dp;
            st.Row = row;
            st.Icon = ico;
            st.TitleTb = titleTb;
            st.DetailTb = detailTb;
            sp.Children.Add(row);
        }

        card.Child = sp;
        FirstRunPanel.Children.Add(card);

        // Правая колонка: «Пока идёт настройка» (листалка советов) + «Не забудьте после перезагрузки»
        BuildRunningTipsSide();
        UpdateRunProgressVisuals();
    }

    private void BuildRunningTipsSide()
    {
        var tipCard = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 12),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();

        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var pager = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(pager, Dock.Right);
        var prev = new Button { Content = "‹", Style = (Style)FindResource("Outline"), Width = 24, Height = 24, Padding = new Thickness(0), FontSize = 13 };
        _frTipCounterTb = new TextBlock { FontSize = 12, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) };
        var next = new Button { Content = "›", Style = (Style)FindResource("Outline"), Width = 24, Height = 24, Padding = new Thickness(0), FontSize = 13 };
        prev.Click += (_, _) => { _frTipIndex = (_frTipIndex - 1 + FrTips.Length) % FrTips.Length; UpdateTipCard(); };
        next.Click += (_, _) => { _frTipIndex = (_frTipIndex + 1) % FrTips.Length; UpdateTipCard(); };
        pager.Children.Add(prev);
        pager.Children.Add(_frTipCounterTb);
        pager.Children.Add(next);
        top.Children.Add(pager);

        top.Children.Add(new TextBlock { Text = "ПОКА ИДЁТ НАСТРОЙКА", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(top);

        _frTipTitleTb = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        _frTipBodyTb = new TextBlock { FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
        _frTipDotsPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        sp.Children.Add(_frTipTitleTb);
        sp.Children.Add(_frTipBodyTb);
        sp.Children.Add(_frTipDotsPanel);
        tipCard.Child = sp;
        FirstRunSide.Children.Add(tipCard);

        FirstRunSide.Children.Add(BuildAfterRebootSideCard(clickableLinks: false));
        UpdateTipCard();
        StartTipTimer();
    }

    private Border BuildAfterRebootSideCard(bool clickableLinks)
    {
        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 16, 18, 16),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "НЕ ЗАБУДЬТЕ ПОСЛЕ ПЕРЕЗАГРУЗКИ", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = B("Sub"), Margin = new Thickness(0, 0, 0, 10) });

        void AddNext(string lead, string body, bool warn, string? pageTarget)
        {
            var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var dot = new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = warn ? B("Warn") : B("Accent"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 9, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            dp.Children.Add(dot);

            var tb = new TextBlock { FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, LineHeight = 18 };
            tb.Inlines.Add(new System.Windows.Documents.Run(lead + " ") { Foreground = B("Text"), FontWeight = FontWeights.SemiBold });
            tb.Inlines.Add(new System.Windows.Documents.Run(Typo.Nbsp(body)));
            var box = new StackPanel();
            box.Children.Add(tb);
            if (clickableLinks && pageTarget != null)
            {
                var lnk = new Button { Content = "Открыть →", Style = (Style)FindResource("Link"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 3, 0, 0) };
                lnk.Click += (_, _) => ShowPageByName(pageTarget);
                box.Children.Add(lnk);
            }
            dp.Children.Add(box);
            sp.Children.Add(dp);
        }

        var fastMon = _frMonitors.FirstOrDefault(m => m.CanFaster);
        if (fastMon != null)
            AddNext("Частота монитора:", $"сейчас {fastMon.Now}\u00A0Гц вместо {fastMon.Max}\u00A0Гц, подними в «Моём компьютере».", warn: true, pageTarget: "Monitor");

        string gpu = (_ctx.S?.Gpu ?? "").Trim();
        if (gpu.Length > 0)
            AddNext("Драйвер видеокарты:", $"посмотри рекомендуемые версии для {gpu} в разделе «Драйверы».", warn: false, pageTarget: "PageDrivers");

        AddNext("Автозагрузка:", "когда доставите свои игры и программы, проверь «Система» → «Автозагрузка».", warn: false, pageTarget: "PageStartup");

        card.Child = sp;
        return card;
    }

    private void UpdateTipCard()
    {
        if (_frTipTitleTb == null || _frTipBodyTb == null || _frTipCounterTb == null || _frTipDotsPanel == null) return;
        var tip = FrTips[_frTipIndex];
        _frTipTitleTb.Text = tip.Title;
        _frTipBodyTb.Text = Typo.Nbsp(tip.Body);
        _frTipCounterTb.Text = $"{_frTipIndex + 1} / {FrTips.Length}";
        _frTipDotsPanel.Children.Clear();
        for (int i = 0; i < FrTips.Length; i++)
        {
            bool cur = i == _frTipIndex;
            _frTipDotsPanel.Children.Add(new Border
            {
                Width = cur ? 22 : 10,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(i > 0 ? 5 : 0, 0, 0, 0),
                Background = cur ? B("Accent") : B("Line")
            });
        }
    }

    private void StartTipTimer()
    {
        StopTipTimer();
        _frTipTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(12) };
        _frTipTimer.Tick += (_, _) =>
        {
            if (_frView != FrView.Running) { StopTipTimer(); return; }
            _frTipIndex = (_frTipIndex + 1) % FrTips.Length;
            UpdateTipCard();
            UpdateRunProgressVisuals();
        };
        _frTipTimer.Start();
    }

    private void StopTipTimer()
    {
        if (_frTipTimer != null) { _frTipTimer.Stop(); _frTipTimer = null; }
    }

    private void UpdateRunProgressVisuals()
    {
        if (_frView != FrView.Running) return;
        int total = Math.Max(1, _frRunStages.Count);
        int done = _frRunStages.Count(s => s.State is FrStageState.Done or FrStageState.Fail);
        int activeIdx = _frRunStages.FindIndex(s => s.State == FrStageState.Now);
        int shownStep = activeIdx >= 0 ? activeIdx + 1 : Math.Min(done + 1, total);
        var mins = (int)(DateTime.UtcNow - _frRunStartedUtc).TotalMinutes;
        if (_frRunCounter != null)
            _frRunCounter.Text = mins > 0 ? $"Этап {shownStep} из {total} · прошло {mins} мин" : $"Этап {shownStep} из {total}";

        if (_frRunBarFill != null && _frRunBarFill.Parent is Border track && track.ActualWidth > 0)
        {
            double frac = (done + (activeIdx >= 0 ? 0.35 : 0.0)) / total;
            _frRunBarFill.Width = Math.Clamp(frac, 0, 1) * track.ActualWidth;
        }

        foreach (var st in _frRunStages)
        {
            if (st.Row == null || st.Icon == null || st.TitleTb == null || st.DetailTb == null) continue;
            st.Row.Background = st.State == FrStageState.Now ? B("AccentSoft") : B("Bg");
            st.Row.BorderBrush = st.State == FrStageState.Now ? B("Accent")
                : st.State == FrStageState.Fail ? B("Bad")
                : st.State == FrStageState.Stopped ? B("Warn")
                : B("Line");

            st.Icon.Text = st.State switch
            {
                FrStageState.Done => "\uE73E",
                FrStageState.Now => "\uE895",
                FrStageState.Fail => "\uE711",
                FrStageState.Stopped => "\uE7BA",
                _ => "\uE915"
            };
            st.Icon.Foreground = st.State switch
            {
                FrStageState.Done => B("Ok"),
                FrStageState.Now => B("Accent"),
                FrStageState.Fail => B("Bad"),
                FrStageState.Stopped => B("Warn"),
                _ => B("Sub")
            };
            st.TitleTb.Foreground = st.State switch
            {
                FrStageState.Now => B("Text"),
                FrStageState.Done => B("Sub"),
                FrStageState.Fail => B("Text"),
                FrStageState.Stopped => B("Text"),
                _ => B("Sub")
            };
            st.DetailTb.Text = st.Detail;
            st.DetailTb.Visibility = string.IsNullOrWhiteSpace(st.Detail) ? Visibility.Collapsed : Visibility.Visible;
            st.DetailTb.Foreground = st.State switch
            {
                FrStageState.Done => B("Ok"),
                FrStageState.Now => B("Accent"),
                FrStageState.Fail => B("Bad"),
                FrStageState.Stopped => B("Warn"),
                _ => B("Sub")
            };
        }
    }

    private void FrSetStage(string id, FrStageState state, string detail = "")
    {
        Dispatcher.Invoke(() =>
        {
            var st = _frRunStages.FirstOrDefault(x => x.Id == id);
            if (st == null) return;
            st.State = state;
            st.Detail = detail;
            UpdateRunProgressVisuals();
        });
    }

    // ─────────────────────────── ФИНАЛЬНЫЙ ЭКРАН ───────────────────────────

    private void RenderDoneView()
    {
        StopTipTimer();
        FirstRunPanel.Children.Clear();
        FirstRunSide.Children.Clear();

        var card = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(22, 20, 22, 20),
            SnapsToDevicePixels = true
        };
        var sp = new StackPanel();

        bool hasWarn = _frStopped || _frDoneErrors.Count > 0;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var icoBox = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new CornerRadius(8),
            Background = B("Bg"),
            BorderBrush = hasWarn ? B("Warn") : B("Ok"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 2, 14, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = hasWarn ? "\uE7BA" : "\uE73E",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 18,
                Foreground = hasWarn ? B("Warn") : B("Ok"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        DockPanel.SetDock(icoBox, Dock.Left);
        head.Children.Add(icoBox);

        var hsp = new StackPanel();
        string doneSub = _frStopped
            ? (_frDoneNeedsReboot
                ? "Оставшиеся пункты не запускались. Чтобы применённые настройки вступили в силу, перезагрузи компьютер."
                : "Оставшиеся пункты не запускались. Выполненные изменения сохранены.")
            : (_frDoneNeedsReboot
                ? "Чтобы все системные настройки и обновления вступили в силу, перезагрузи компьютер."
                : _frDoneErrors.Count > 0 ? "Проверь список ошибок ниже." : "Все выбранные пункты выполнены.");
        hsp.Children.Add(new TextBlock
        {
            Text = FirstRunOutcomeTitle,
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Text")
        });
        hsp.Children.Add(new TextBlock
        {
            Text = doneSub,
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(0, 3, 0, 0)
        });
        head.Children.Add(hsp);
        sp.Children.Add(head);

        foreach (var line in _frDoneLines)
        {
            var row = new Border
            {
                Background = B("Bg"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(13, 9, 13, 9),
                Margin = new Thickness(0, 0, 0, 7)
            };
            var dp = new DockPanel();
            var okIco = new TextBlock { Text = "\uE73E", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B("Ok"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            DockPanel.SetDock(okIco, Dock.Left);
            dp.Children.Add(okIco);
            dp.Children.Add(new TextBlock { Text = line, FontSize = 14, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            row.Child = dp;
            sp.Children.Add(row);
        }

        if (_frDoneErrors.Count > 0)
        {
            var errBox = new Border
            {
                Background = B("Bg"),
                BorderBrush = B("Warn"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(0, 6, 0, 12)
            };
            var esp = new StackPanel();
            esp.Children.Add(new TextBlock { Text = "Не всё получилось:", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = B("Warn"), Margin = new Thickness(0, 0, 0, 4) });
            foreach (var e in _frDoneErrors)
                esp.Children.Add(new TextBlock { Text = "• " + e, FontSize = 12, Foreground = B("Sub"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            var logBtn = new Button { Content = "Открыть журнал →", Style = (Style)FindResource("Link"), FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            logBtn.Click += (_, _) => ShowPageByName("PageLog");
            esp.Children.Add(logBtn);
            errBox.Child = esp;
            sp.Children.Add(errBox);
        }

        var btns = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        if (_frDoneNeedsReboot)
        {
            var rebootBtn = new Button { Content = "Перезагрузить компьютер", Style = (Style)FindResource("Primary"), Margin = new Thickness(0, 0, 10, 8) };
            rebootBtn.Click += (_, _) =>
            {
                if (!Ask("Перезагрузить компьютер сейчас? Закрой открытые документы перед перезагрузкой.", "Перезагрузка", MessageBoxImage.Question, "Перезагрузить")) return;
                Sh.Run(Sh.Sys32("shutdown.exe"), "/r /t 5 /c \"Merno: перезагрузка для применения настроек\"");
                SetStatus("Перезагрузка через 5 секунд…");
            };
            btns.Children.Add(rebootBtn);
        }

        if (_frDoneAppliedTweaks)
        {
            var rollbackBtn = new Button { Content = "Откат изменений", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 8) };
            rollbackBtn.Click += (_, _) => ShowPageByName("PageRollback");
            btns.Children.Add(rollbackBtn);
        }

        var backBtn = new Button { Content = "Вернуться к мастеру", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 8) };
        backBtn.Click += (_, _) =>
        {
            _frView = FrView.Wizard;
            _frStep = 0;
            if (!_frBuilt && !_frBuilding) Fire(BuildFirstRunAsync, "Мастер настройки");
            else RenderFirstRunAll();
        };
        btns.Children.Add(backBtn);

        var saveCfgBtn = new Button { Content = "Сохранить в файл", Style = (Style)FindResource("Outline"), Margin = new Thickness(0, 0, 10, 8) };
        saveCfgBtn.Click += (_, _) => ExportFirstRunPresetDialog(fromWizard: true);
        btns.Children.Add(saveCfgBtn);

        var homeBtn = new Button { Content = "Перейти к обзору", Style = (Style)FindResource("Ghost"), Margin = new Thickness(0, 0, 0, 8) };
        homeBtn.Click += (_, _) => ShowPageByName("PageHome");
        btns.Children.Add(homeBtn);

        sp.Children.Add(btns);
        card.Child = sp;
        FirstRunPanel.Children.Add(card);

        FirstRunSide.Children.Add(BuildAfterRebootSideCard(clickableLinks: true));
    }

    // ─────────────────────────── ЗАПУСК НАСТРОЙКИ ───────────────────────────

    private sealed record FirstRunExecutionSnapshot(FirstRunPlan Plan, string Mode);

    private Func<FirstRunPlan>? _firstRunPlanBuilderForTest;
    private Func<FirstRunPlan, string, bool, Task>? _firstRunExecutorForTest;

    internal Func<FirstRunPlan>? FirstRunPlanBuilderForTest
    {
        get => _firstRunPlanBuilderForTest;
        set => _firstRunPlanBuilderForTest = value;
    }

    internal Func<FirstRunPlan, string, bool, Task>? FirstRunExecutorForTest
    {
        get => _firstRunExecutorForTest;
        set => _firstRunExecutorForTest = value;
    }

    internal string FirstRunModeForTest { get => _frMode; set => _frMode = value; }
    internal Task FirstRunGoForTestAsync() => FirstRunGoAsync();

    internal static IReadOnlyList<string> BuildFirstRunTargetIds(FirstRunPlan plan, string mode)
    {
        var ids = new List<string>
        {
            "mode:" + (string.IsNullOrWhiteSpace(mode) ? "rec" : mode.Trim().ToLowerInvariant())
        };
        foreach (var t in plan.ModeTweaks) ids.Add("mode-tweak:" + t.Id);
        foreach (var t in plan.LookTweaks) ids.Add("look:" + t.Id);
        foreach (var t in plan.DebloatTweaks) ids.Add("debloat:" + t.Id);
        foreach (var r in plan.Runtimes) ids.Add("runtime:" + (string.IsNullOrWhiteSpace(r.winget) ? r.name : r.winget));
        foreach (var a in plan.Apps) ids.Add("app:" + (string.IsNullOrWhiteSpace(a.winget) ? a.name : a.winget));
        if (plan.WillCreateRestorePoint) ids.Add("flag:rp");
        if (plan.InstallDrivers) ids.Add("flag:drivers");
        if (plan.MuteGpuSound) ids.Add("flag:mute-gpu");
        if (plan.InstallWindowsUpdates) ids.Add("flag:win-updates");
        return ids;
    }

    private Task FirstRunGoAsync()
    {
        var plan = _firstRunPlanBuilderForTest != null ? _firstRunPlanBuilderForTest() : BuildFirstRunPlan();
        if (plan.StageCount == 0)
        {
            ReportQueueStatus("Отметь хотя бы один пункт на любом этапе", "Мастер настройки", showBalloon: false);
            return Task.CompletedTask;
        }

        string mode = string.IsNullOrWhiteSpace(_frMode) ? "rec" : _frMode;
        var snapshot = new FirstRunExecutionSnapshot(plan, mode);
        return SubmitOrExecuteSnapshotAsync(
            "Первая настройка",
            "firstrun:go",
            snapshot,
            BuildFirstRunTargetIds(plan, mode),
            ExecuteFirstRunAsync);
    }

    private async Task ExecuteFirstRunAsync(FirstRunExecutionSnapshot snapshot)
    {
        if (_firstRunExecutorForTest != null)
        {
            await _firstRunExecutorForTest(snapshot.Plan, snapshot.Mode, _drainingQueue);
            return;
        }

        var plan = snapshot.Plan;
        var modeTweaks = plan.ModeTweaks;
        var lookTweaks = plan.LookTweaks;
        var debTweaks = plan.DebloatTweaks;
        var runtimes = plan.Runtimes;
        var apps = plan.Apps;
        bool drivers = plan.InstallDrivers;
        bool muteGpu = plan.MuteGpuSound;
        bool winUpdates = plan.InstallWindowsUpdates;

        if (plan.StageCount == 0)
        {
            SetStatus("Отметь хотя бы один пункт на любом этапе");
            return;
        }
        if ((apps.Count > 0 || runtimes.Count > 0 || drivers || winUpdates) && BlockedByWinInstall("Запусти мастер настройки"))
            return;

        bool rp = plan.WillCreateRestorePoint;

        string timeHint = winUpdates
            ? "В плане есть обновления Windows, настройка может занять 15–40 минут."
            : "Это займёт от пары минут до 15 минут, в зависимости от выбранных программ и драйверов.";
        var queueLayout = FirstRunRunner.BuildQueueLayout(plan);
        string actions = string.Join("\n", queueLayout.Items.Select((name, i) => $"{i + 1}. {name}"));
        if (apps.Count + runtimes.Count > 0)
            actions += "\nПри необходимости будет установлен диспетчер пакетов winget.";
        string warning = plan.HasIrreversibleChanges || debTweaks.Count > 0
            ? "\nНекоторые изменения нельзя отменить. Удалённые приложения придётся устанавливать заново." : "";
        foreach (var t in plan.AllTweaks.Where(t => t.Risk > 0 || !t.CanRevert || t.Id is "hibernate_off" or "power_high" or "mouse_accel"))
            warning += $"\n\n{t.Name}. {t.Desc} {t.Hint}".TrimEnd();
        if (drivers || winUpdates) warning += "\nСостав обновлений определит Windows. Может потребоваться перезагрузка.";
        if (muteGpu) warning += "\nПропадёт звук через HDMI и DisplayPort.";
        if (!Ask($"{actions}\n\n{timeHint}{warning}", "Мастер настройки", MessageBoxImage.Warning, "Начать настройку")) return;

        // Строим список этапов в правильном порядке
        _frRunStages = new List<FrRunStage>();
        if (rp) _frRunStages.Add(new FrRunStage { Id = "rp", Title = "Точка восстановления" });
        if (modeTweaks.Count > 0)
        {
            string mName = snapshot.Mode switch { "gaming" => "Игровой", "custom" => "Свой набор", _ => "Обычный" };
            _frRunStages.Add(new FrRunStage { Id = "opt", Title = $"Оптимизация ({mName})" });
        }
        if (lookTweaks.Count + debTweaks.Count > 0) _frRunStages.Add(new FrRunStage { Id = "look", Title = "Внешний вид и встроенные приложения" });
        if (runtimes.Count > 0) _frRunStages.Add(new FrRunStage { Id = "rt", Title = $"Базовые компоненты ({runtimes.Count})" });
        if (apps.Count > 0) _frRunStages.Add(new FrRunStage { Id = "apps", Title = $"Программы ({apps.Count}): " + string.Join(", ", apps.Take(4).Select(a => a.name)) + (apps.Count > 4 ? $" и ещё {apps.Count - 4}" : "") });
        if (drivers) _frRunStages.Add(new FrRunStage { Id = "drv", Title = "Драйверы из Windows Update" });
        if (muteGpu) _frRunStages.Add(new FrRunStage { Id = "snd", Title = "Звук видеокарты" });
        if (winUpdates) _frRunStages.Add(new FrRunStage { Id = "wu", Title = "Обновления Windows" });

        _frRunStartedUtc = DateTime.UtcNow;
        _frDoneLines = new();
        _frDoneErrors = new();
        _frDoneNeedsReboot = false;
        _frDoneAppliedTweaks = false;
        _frStopped = false;
        _frDoneStopped = false;
        _frDoneSummary = "";

        QueueStart("Мастер настройки", queueLayout.Items, canStopSingle: true);
        var stop = QueueStopToken;
        using var onStop = stop.Register(ShowFirstRunStopping);
        _frView = FrView.Running;
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) FirstRunMainScroll.ScrollToTop();

        var callbacks = new FirstRunCallbacks
        {
            OnStage = (id, state, detail) => FrSetStage(id, state switch
            {
                FirstRunStageState.Now => FrStageState.Now,
                FirstRunStageState.Done => FrStageState.Done,
                FirstRunStageState.Fail => FrStageState.Fail,
                FirstRunStageState.Stopped => FrStageState.Stopped,
                _ => FrStageState.Wait
            }, detail),
            OnQueue = (index, state, note) => QueueSet(index, state switch
            {
                FirstRunQueueState.Now => QState.Now,
                FirstRunQueueState.Done => QState.Done,
                FirstRunQueueState.Stopped => QState.Stopped,
                FirstRunQueueState.Cancelled => QState.Cancelled,
                FirstRunQueueState.Wait => QState.Wait,
                _ => QState.Fail
            }, string.IsNullOrEmpty(note) ? null : note)
        };

        FirstRunResult? result = null;
        bool ran = await Busy("Настраиваю компьютер…", () =>
        {
            result = FirstRunRunner.Run(plan, FirstRunOps.CreateDefault(_ctx, ForPerson, stop), callbacks, queueLayout, stop);
        });

        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        QueueFinish();
        _frStopButton = null;
        if (!ran || result == null)
        {
            _frView = FrView.Wizard;
            RenderFirstRunAll();
            return;
        }

        _frStopped = result.Stopped;
        _frDoneLines.AddRange(result.DoneLines);
        _frDoneErrors.AddRange(result.Errors);
        _frDoneAppliedTweaks = result.AppliedTweaks;
        _frDoneNeedsReboot = result.NeedsReboot;
        _frDoneStopped = result.Stopped;
        _frDoneSummary = result.SummaryMessage;
        await FinishFirstRunAsync();
    }

    private bool _frStopped;
    private string FirstRunOutcomeTitle => _frStopped
        ? (!string.IsNullOrWhiteSpace(_frDoneSummary) ? _frDoneSummary : "Настройка остановлена")
        : _frDoneErrors.Count > 0 ? "Настройка завершена с замечаниями" : "Настройка завершена";

    private async Task FinishFirstRunAsync()
    {
        SetStatus(FirstRunOutcomeTitle);
        if (!_frStopped && _frDoneErrors.Count == 0 && !_settings.FirstRunDone) { _settings.FirstRunDone = true; _settings.Save(); }
        _frView = FrView.Done;
        RenderFirstRunAll();
        if (PageFirstRun.IsVisible) FirstRunMainScroll.ScrollToTop();

        _appsBuilt = false;
        _frBuilt = false;
        MarkStartupDirty();
        await BuildTweaksAsync();
        if (_tweakCoordinator.IsDisposed) return;
        BuildCleanList();
        UpdatePlan();
    }

    // ─────────────────────────── МЕЛКИЕ UI-ХЕЛПЕРЫ ───────────────────────────

    private Border FrPlateCheck(string title, string sub, bool isChecked, Action<bool> onChanged, string? badgeText = null, string? badgeTone = null)
    {
        var row = new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand,
            SnapsToDevicePixels = true
        };
        var dp = new DockPanel();
        var cb = new CheckBox { Style = (Style)FindResource("Check"), IsChecked = isChecked, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        cb.Checked += (_, _) => onChanged(true);
        cb.Unchecked += (_, _) => onChanged(false);
        row.MouseLeftButtonUp += (_, e) => { if (!(e.OriginalSource is FrameworkElement fe && IsInside(fe, cb))) cb.IsChecked = cb.IsChecked != true; };
        row.MouseEnter += (_, _) => row.Background = B("CardHover");
        row.MouseLeave += (_, _) => row.Background = B("Panel");
        DockPanel.SetDock(cb, Dock.Left);
        dp.Children.Add(cb);

        var sp = new StackPanel();
        var titleTb = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap };
        if (!string.IsNullOrEmpty(badgeText))
            sp.Children.Add(new TitleLine(titleTb, Chip(badgeText, badgeTone ?? "Accent")));
        else
            sp.Children.Add(titleTb);
        if (!string.IsNullOrEmpty(sub))
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    private Border FrHintActionCard(string title, string sub, Button actionBtn, bool warn)
    {
        var row = new Border
        {
            Background = B("Panel"),
            BorderBrush = warn ? B("Warn") : B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 8),
            SnapsToDevicePixels = true
        };
        var dp = new DockPanel();
        DockPanel.SetDock(actionBtn, Dock.Right);
        dp.Children.Add(actionBtn);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        if (warn)
        {
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = B("Warn"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) });
            titleRow.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(titleRow);
        }
        else
        {
            sp.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), TextWrapping = TextWrapping.Wrap });
        }
        sp.Children.Add(new TextBlock { Text = Typo.Nbsp(sub), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
        dp.Children.Add(sp);
        row.Child = dp;
        return row;
    }

    private FrameworkElement FrGroupHeader(string title, string? rightNote, bool warn = false, bool accent = false, double topMargin = 0)
    {
        var dp = new DockPanel { Margin = new Thickness(0, topMargin, 0, 7) };
        if (!string.IsNullOrEmpty(rightNote))
        {
            var r = new TextBlock { Text = rightNote, FontSize = 12, Foreground = warn ? B("Warn") : B("Sub"), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r, Dock.Right);
            dp.Children.Add(r);
        }
        dp.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = accent ? B("Accent") : B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return dp;
    }

    /// <summary>Первая фраза описания: в мастере — только главное, подробности — в подсказке и в «Программах».</summary>
    internal static string FirstPhrase(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^.+?[.!?](?=\s|$)");
        return (m.Success ? m.Value : s).TrimEnd('.');
    }
}
