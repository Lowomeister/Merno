// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Merno.Core;

namespace Merno;

// Главная: проверка, оптимизация, советы, «О компьютере», последние действия
public partial class MainWindow
{
    private bool _homeScanning;
    private bool _homeAnimHooked;
    private int _homeAdviceAnimGen;
    private readonly List<(string Key, DockPanel Row, Border? Divider)> _adviceRows = new();

    private bool HomeAnimationsEnabled => _settings.SmoothAnimations;

    private void EnsureHomeAnimHooks()
    {
        if (_homeAnimHooked || PageHome == null) return;
        _homeAnimHooked = true;
        PageHome.IsVisibleChanged += (_, _) =>
        {
            if (!PageHome.IsVisible)
            {
                StopHomeScanBeam(keepFlag: true);
                CancelHomeAdviceAnimations();
            }
            else if (_homeScanning)
            {
                StartHomeScanBeam();
            }
        };
    }

    private void StartHomeScanBeam()
    {
        EnsureHomeAnimHooks();
        StopHomeScanBeam(keepFlag: false);
        _homeScanning = true;
        if (!HomeAnimationsEnabled || HomeStatusHeader == null || HomeScanBeam == null || HomeScanLine == null || !PageHome.IsVisible)
            return;

        Color accent = B("Accent") is SolidColorBrush sb ? sb.Color : Color.FromRgb(0x4F, 0x8C, 0xF7);
        Color transparent = Color.FromArgb(0, accent.R, accent.G, accent.B);
        HomeScanBeam.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(transparent, 0.0),
                new(Color.FromArgb(34, accent.R, accent.G, accent.B), 0.5),
                new(transparent, 1.0)
            },
            new Point(0, 0.5), new Point(1, 0.5));
        HomeScanLine.Background = new LinearGradientBrush(
            new GradientStopCollection
            {
                new(transparent, 0.0),
                new(Color.FromArgb(165, accent.R, accent.G, accent.B), 0.5),
                new(transparent, 1.0)
            },
            new Point(0, 0.5), new Point(1, 0.5));

        const double beamW = 160;
        double width = HomeStatusHeader.ActualWidth > 0 ? HomeStatusHeader.ActualWidth : 600;
        HomeScanBeam.Width = beamW;
        HomeScanLine.Width = beamW;
        HomeScanBeam.Visibility = Visibility.Visible;
        HomeScanLine.Visibility = Visibility.Visible;

        var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        var sweep = new DoubleAnimation(-beamW, width + 20, TimeSpan.FromMilliseconds(1200))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };

        HomeScanBeam.BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
        HomeScanLine.BeginAnimation(OpacityProperty, fadeIn, HandoffBehavior.SnapshotAndReplace);
        HomeScanBeamTx.BeginAnimation(TranslateTransform.XProperty, sweep, HandoffBehavior.SnapshotAndReplace);
        HomeScanLineTx.BeginAnimation(TranslateTransform.XProperty, sweep, HandoffBehavior.SnapshotAndReplace);
    }

    private void StopHomeScanBeam(bool keepFlag = false)
    {
        if (!keepFlag) _homeScanning = false;
        if (HomeScanBeam != null)
        {
            HomeScanBeam.BeginAnimation(OpacityProperty, null);
            HomeScanBeam.Opacity = 0;
            HomeScanBeam.Visibility = Visibility.Collapsed;
        }
        if (HomeScanLine != null)
        {
            HomeScanLine.BeginAnimation(OpacityProperty, null);
            HomeScanLine.Opacity = 0;
            HomeScanLine.Visibility = Visibility.Collapsed;
        }
        if (HomeScanBeamTx != null)
        {
            HomeScanBeamTx.BeginAnimation(TranslateTransform.XProperty, null);
            HomeScanBeamTx.X = -180;
        }
        if (HomeScanLineTx != null)
        {
            HomeScanLineTx.BeginAnimation(TranslateTransform.XProperty, null);
            HomeScanLineTx.X = -180;
        }
    }

    private void CancelHomeAdviceAnimations()
    {
        ++_homeAdviceAnimGen;
        if (CheckResults == null) return;
        CheckResults.BeginAnimation(OpacityProperty, null);
        CheckResults.Opacity = 1;
        CheckResults.IsHitTestVisible = true;
        if (CheckResults.LayoutTransform is ScaleTransform st)
            st.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        CheckResults.LayoutTransform = Transform.Identity;

        foreach (var (_, row, divider) in _adviceRows)
        {
            row.BeginAnimation(OpacityProperty, null);
            row.Opacity = 1;
            row.IsHitTestVisible = true;
            if (row.RenderTransform is TranslateTransform tt)
            {
                tt.BeginAnimation(TranslateTransform.YProperty, null);
                tt.Y = 0;
            }
            if (row.LayoutTransform is ScaleTransform rst)
                rst.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            row.LayoutTransform = Transform.Identity;

            if (divider != null)
            {
                divider.BeginAnimation(OpacityProperty, null);
                divider.Opacity = 1;
                if (divider.LayoutTransform is ScaleTransform dst)
                    dst.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                divider.LayoutTransform = Transform.Identity;
            }
        }
    }

    private (DockPanel Row, Border? Divider) AddResult(string glyph, Brush color, string title, string text, string? page = null, string? target = null, Button? action = null, Action? go = null, string? key = null)
    {
        Border? divider = null;
        if (CheckResults.Children.Count > 0)
        {
            divider = new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 10, 0, 10) };
            CheckResults.Children.Add(divider);
        }

        var dp = new DockPanel();
        var ic = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 14,
            Foreground = color,
            Width = 24,
            Margin = new Thickness(0, 2, 8, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        DockPanel.SetDock(ic, Dock.Left);
        dp.Children.Add(ic);

        if (action != null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            action.Margin = new Thickness(14, 0, 0, 0);
            DockPanel.SetDock(action, Dock.Right);
            dp.Children.Add(action);
        }
        else if (page != null || go != null)
        {   // где именно это исправить — переход прямо к нужному месту с подсветкой
            var link = new Button
            {
                Content = "Где исправить →",
                Style = (Style)FindResource("Link"),
                FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(14, 0, 0, 0)
            };
            link.Click += (_, _) => { if (go != null) go(); else if (page != null) OpenFeature(page, target); };
            DockPanel.SetDock(link, Dock.Right);
            dp.Children.Add(link);
        }

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = title.Replace('\n', ' '), FontSize = 14, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Foreground = B("Text") });
        if (!string.IsNullOrEmpty(text))
            sp.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
        dp.Children.Add(sp);
        CheckResults.Children.Add(dp);
        if (key != null) _adviceRows.Add((key, dp, divider));
        return (dp, divider);
    }

    private long _adviceJunk, _adviceRecycle;
    /// <summary>Не включённые рекомендуемые и игровые настройки (номера) — для советов и «Где исправить».</summary>
    private List<string> _adviceTodo = new(), _adviceGameTodo = new();
    private List<StartupItem> _adviceStartup = new();
    private int _adviceCleanGeneration;
    private HashSet<string> BuildAdviceKeySet()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (_adviceTodo.Count > 0) keys.Add("tweaks");
        if (_adviceGameTodo.Count > 0) keys.Add("gaming");
        if (AdvicePolicy.SuggestCleanup(_adviceJunk)) keys.Add("cleanup");
        if (_clean.Any(c => c.Recycle) && AdvicePolicy.SuggestRecycle(_adviceRecycle)) keys.Add("recycle");
        if (AdvicePolicy.StartupCandidates(_settings, _adviceStartup) > 6) keys.Add("startup");
        int issueIdx = 0;
        foreach (var i in AdvicePolicy.VisibleIssues(_settings, _ctx.S?.Issues ?? new()))
            keys.Add($"issue:{issueIdx++}:{i.Text}");
        return keys;
    }

    private void RenderCheckAdvice(bool animate = false)
    {
        EnsureHomeAnimHooks();
        RefreshHomeStatusFromCache();
        if (!_homeChecked || _settings.CheckDismissed) return;

        if (!animate && HomeAnimationsEnabled && CheckResults.Visibility == Visibility.Visible && _adviceRows.Count > 0 && PageHome.IsVisible)
        {
            var nextKeys = BuildAdviceKeySet();
            var removed = _adviceRows.Where(r => r.Key != "dismiss" && !nextKeys.Contains(r.Key)).ToList();
            if (removed.Count > 0)
            {
                CollapseAdviceRowsAndRefresh(removed);
                return;
            }
        }

        PopulateCheckAdvice(animate);
    }

    private void CollapseAdviceRowsAndRefresh(List<(string Key, DockPanel Row, Border? Divider)> removed)
    {
        int gen = ++_homeAdviceAnimGen;
        int remaining = removed.Count;
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(180);

        void AnimateElementCollapse(FrameworkElement el, bool isRow)
        {
            el.IsHitTestVisible = false;
            var st = new ScaleTransform(1, 1);
            el.LayoutTransform = st;
            var scaleAnim = new DoubleAnimation(1, 0, dur) { EasingFunction = easeOut };
            var opAnim = new DoubleAnimation(el.Opacity, 0, dur) { EasingFunction = easeOut };
            if (isRow)
            {
                opAnim.Completed += (_, _) =>
                {
                    if (gen != _homeAdviceAnimGen) return;
                    if (--remaining <= 0)
                        PopulateCheckAdvice(animate: false);
                };
            }
            st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim, HandoffBehavior.SnapshotAndReplace);
            el.BeginAnimation(OpacityProperty, opAnim, HandoffBehavior.SnapshotAndReplace);
        }

        foreach (var (_, row, divider) in removed)
        {
            if (divider != null) AnimateElementCollapse(divider, isRow: false);
            AnimateElementCollapse(row, isRow: true);
        }
    }

    private void PopulateCheckAdvice(bool animate)
    {
        int gen = ++_homeAdviceAnimGen;
        CheckResults.BeginAnimation(OpacityProperty, null);
        CheckResults.Opacity = 1;
        CheckResults.IsHitTestVisible = true;
        CheckResults.LayoutTransform = Transform.Identity;

        CheckResults.Children.Clear();
        _adviceRows.Clear();
        CheckResults.Visibility = Visibility.Visible;
        HomeTipsEmpty.Visibility = Visibility.Collapsed;
        UpdateHomeTipsVisibility();

        var todoIds = _adviceTodo; var gameIds = _adviceGameTodo;
        int todo = todoIds.Count, gameTodo = gameIds.Count;
        int startupOn = AdvicePolicy.StartupCandidates(_settings, _adviceStartup);
        if (todo > 0) AddResult("", B("Warn"), $"Можно применить ещё {todo} {Plural(todo, "рекомендуемую настройку", "рекомендуемые настройки", "рекомендуемых настроек")}",
                                TweakExamples(todoIds) + "«Где исправить» отметит их в «Настройках Windows».", go: () => OpenTweakAdvice(todoIds), key: "tweaks");
        if (gameTodo > 0) AddResult("", B("Warn"), $"Для игр можно включить ещё {gameTodo} {Plural(gameTodo, "настройку", "настройки", "настроек")}", "Они делают игры плавнее. " + TweakExamples(gameIds) + "«Где исправить» отметит их в «Настройках Windows».", go: () => OpenTweakAdvice(gameIds), key: "gaming");
        if (AdvicePolicy.SuggestCleanup(_adviceJunk)) AddResult("", B("Warn"), $"Можно очистить: {Sh.Size(_adviceJunk)}",
            "Оценка объёма временных файлов. Проверьте выбранные категории перед удалением.", "PageClean", "CleanList", key: "cleanup");
        var bin = _clean.FirstOrDefault(c => c.Recycle);
        if (bin != null && AdvicePolicy.SuggestRecycle(_adviceRecycle))
        {
            var empty = new Button { Content = "Очистить корзину", Style = (Style)FindResource("Outline") };
            empty.Click += (_, _) => Fire(() => CleanSelectedAsync(bin), "Корзина");
            AddResult("", B("Warn"), $"В корзине: {Sh.Size(_adviceRecycle)}", "Перед очисткой проверьте, нет ли там нужных файлов.", action: empty, key: "recycle");
        }
        if (startupOn > 6) AddResult("", B("Warn"), $"Можно проверить {startupOn} {Plural(startupOn, "программу", "программы", "программ")} в автозагрузке", "Некоторые программы могут замедлять запуск. Нужные отметьте «Не предлагать отключать» в «Автозагрузке».", "PageStartup", "StartList", key: "startup");
        int issueIdx = 0;
        foreach (var i in AdvicePolicy.VisibleIssues(_settings, _ctx.S?.Issues ?? new()))
            AddResult(i.Severity == 0 ? "" : "", i.Severity == 2 ? B("Bad") : i.Severity == 1 ? B("Warn") : B("Ok"), i.Text, i.Advice, i.Page, i.Target, key: $"issue:{issueIdx++}:{i.Text}");
        AddDismiss();

        if (animate && HomeAnimationsEnabled && PageHome.IsVisible)
            AnimateAdviceCascade(gen);
    }

    private void AnimateAdviceCascade(int gen)
    {
        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(180);
        for (int idx = 0; idx < _adviceRows.Count; idx++)
        {
            var (_, row, divider) = _adviceRows[idx];
            var begin = TimeSpan.FromMilliseconds(idx * 50);

            var tt = new TranslateTransform(0, 8);
            row.RenderTransform = tt;
            row.Opacity = 0;

            var slide = new DoubleAnimation(8, 0, dur) { BeginTime = begin, EasingFunction = easeOut };
            var fade = new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = easeOut };
            fade.Completed += (_, _) =>
            {
                if (gen != _homeAdviceAnimGen) return;
                row.BeginAnimation(OpacityProperty, null);
                row.Opacity = 1;
                tt.BeginAnimation(TranslateTransform.YProperty, null);
                tt.Y = 0;
            };
            tt.BeginAnimation(TranslateTransform.YProperty, slide, HandoffBehavior.SnapshotAndReplace);
            row.BeginAnimation(OpacityProperty, fade, HandoffBehavior.SnapshotAndReplace);

            if (divider != null)
            {
                divider.Opacity = 0;
                var dFade = new DoubleAnimation(0, 1, dur) { BeginTime = begin, EasingFunction = easeOut };
                dFade.Completed += (_, _) =>
                {
                    if (gen != _homeAdviceAnimGen) return;
                    divider.BeginAnimation(OpacityProperty, null);
                    divider.Opacity = 1;
                };
                divider.BeginAnimation(OpacityProperty, dFade, HandoffBehavior.SnapshotAndReplace);
            }
        }
    }
    private void RefreshAdviceChoices()
    {
        RenderCheckAdvice();
        BuildSystem();
        UpdateIssueHealth();
    }
    private async Task RefreshCleanupAdviceAsync(IReadOnlyCollection<CleanTarget>? cleanedTargets = null)
    {
        if (!_homeChecked) return;
        int generation = ++_adviceCleanGeneration;
        var changedIds = cleanedTargets?.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var toMeasure = _clean
            .Where(c => ((c.Default && !c.Dism) || c.Recycle) && (changedIds == null || changedIds.Contains(c.Id) || c.Size < 0))
            .ToList();
        if (toMeasure.Count > 0)
        {
            await Task.Run(() =>
            {
                Parallel.ForEach(toMeasure, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Math.Max(1, Environment.ProcessorCount)) }, c =>
                {
                    long sz = Cleaner.Measure(c);
                    c.Size = sz;
                    _cleanMeasuredAt[c.Id] = DateTime.Now;
                });
            });
        }
        if (generation != _adviceCleanGeneration) return;
        _adviceJunk = _clean.Where(c => c.Default && !c.Dism && !c.Recycle).Sum(c => Math.Max(0, c.Size));
        _adviceRecycle = _clean.Where(c => c.Recycle).Sum(c => Math.Max(0, c.Size));
        _homeJunk = _adviceJunk;
        UpdateHomeQuickStats();
        RenderCheckAdvice();
    }

    private async Task CheckAsync()
    {
        if (_busy) return;
        ++_adviceCleanGeneration;
        long junk = 0, recycle = 0; int recTotal = 0; bool chosen = false;
        List<string> todo = new(), gameTodo = new();
        List<StartupItem> startup = new();
        Dictionary<string, (bool ok, bool applied)>? checkedState = null;
        SysInfo? s = null;
        StartHomeScanBeam();
        try
        {
            if (!await Busy("Проверяю компьютер…", () =>
            {
                var totalSw = System.Diagnostics.Stopwatch.StartNew();
                long sysMs = 0, appxMs = 0, cleanMs = 0, startMs = 0;
                var cleanTargets = _clean.Where(c => c.Default && !c.Dism).ToList();
                var bin = _clean.FirstOrDefault(c => c.Recycle);

                // Независимые этапы проверки идут параллельно — заметно быстрее, чем подряд.
                Parallel.Invoke(
                    () =>
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        s = SysInfo.Collect();
                        sysMs = sw.ElapsedMilliseconds;
                    },
                    () =>
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        _ctx.RefreshAppx();
                        appxMs = sw.ElapsedMilliseconds;
                    },
                    () =>
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        long localJunk = 0;
                        Parallel.ForEach(cleanTargets, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount) }, t =>
                        {
                            long sz = Cleaner.Measure(t);
                            t.Size = sz;
                            _cleanMeasuredAt[t.Id] = DateTime.Now;
                            if (sz > 0) Interlocked.Add(ref localJunk, sz);
                        });
                        junk = localJunk;
                        if (bin != null) recycle = Cleaner.Measure(bin);
                        cleanMs = sw.ElapsedMilliseconds;
                    },
                    () =>
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        try { startup = Startup.List(); } catch (Exception ex) { Log.Warn("Автозагрузка: " + ex.Message); }
                        startMs = sw.ElapsedMilliseconds;
                    });

                if (s != null)
                {
                    _ctx.S = s;
                    checkedState = _tweaks.ToDictionary(t => t.Id, t =>
                    {
                        bool ok = false, applied = false;
                        try { ok = t.Applicable(s); applied = ok && t.IsApplied(_ctx); } catch (Exception ex) { Log.Skip($"{t.Name}: {ex.Message}"); }
                        return (ok, applied);
                    });
                    recTotal = _tweaks.Count(t => t.Rec && checkedState[t.Id].ok);
                    todo = _tweaks.Where(t => t.Rec && checkedState[t.Id].ok && !checkedState[t.Id].applied).Select(t => t.Id).ToList();
                    chosen = AdvicePolicy.TweaksChosen(Backup.List().Select(b => b.Data));
                    // только то, что действительно включит режим «Игровой» (рискованное — лишь в «Настройках Windows» для опытных),
                    // иначе совет обещает больше, чем сделает кнопка «Оптимизировать»
                    var gameIds = Catalog.Preset("gaming", _tweaks).ToHashSet();
                    gameTodo = _tweaks.Where(t => gameIds.Contains(t.Id) && !t.Rec && t.Risk < 2 && t.CanRevert && checkedState[t.Id].ok && !checkedState[t.Id].applied).Select(t => t.Id).ToList();
                    if (chosen) { todo.Clear(); gameTodo.Clear(); }   // уже выбирал сам — остальное не навязываем
                }
                Log.Skip($"Профиль проверки: {totalSw.ElapsedMilliseconds} мс (система {sysMs}, Appx {appxMs}, очистка {cleanMs}, автозагрузка {startMs})");
            }, adminRequired: false)) return;
        }
        finally
        {
            StopHomeScanBeam();
        }
        if (s == null) { Warn("Не получилось проверить компьютер. Попробуйте ещё раз."); return; }
        _ctx.S = s;
        HomeSys.Text = s.OneLine() + "  •  " + s.OS;
        BuildHwTags();
        _homeChecked = true; _homeJunk = junk;
        _adviceTodo = todo; _adviceGameTodo = gameTodo;
        _adviceJunk = junk; _adviceRecycle = recycle; _adviceStartup = startup;
        _startup = startup; _startupLoaded = true; _startupDirty = false;
        _settings.CheckDismissed = false;
        RenderCheckAdvice(animate: true);
        BuildSystem();
        BuildCleanList();
        _settings.CheckDismissed = false; _settings.Save();   // новая проверка — советы снова актуальны
        UpdateIssueHealth();
        SetHealth("tweaks", todo.Count > 0 ? 1 : 0, $"Не применено {todo.Count} {Plural(todo.Count, "рекомендуемая настройка", "рекомендуемые настройки", "рекомендуемых настроек")}. Подробнее на «Главной»");
        var worst = WorstHealth();
        SetStatus(worst.Sev >= 2 ? "Проверка завершена: есть проблемы" : worst.Sev == 1 ? "Проверка завершена: есть советы" : "Проверка завершена: всё в порядке");
        UpdateHomeHardwareLine();
        BtnCheck.Style = (Style)FindResource("Outline");
        BtnCheck.Content = "Проверить";
        BtnGo.Style = (Style)FindResource("Big");
        SetMark(1, 2); SetMark(2, 1); SetMark(3, 1);
        UpdateHomeQuickStats();
        _ = RefreshHomeInspectorAsync();
        if (_updLast == null) _ = RefreshHomeUpdatesAsync(force: false);
        await BuildTweaksAsync(checkedState, chosen);
        CheckTweakDriftFromState(checkedState, s, manualCheck: true);
        UpdatePlan();
    }

    /// <summary>Кнопка «Понятно» под итогами проверки: советы скрываются до следующей проверки, кружок внизу — обычный.</summary>
    private void AddDismiss()
    {
        Border? divider = null;
        if (CheckResults.Children.Count > 0)
        {
            divider = new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 12, 0, 10) };
            CheckResults.Children.Add(divider);
        }
        var row = new DockPanel();
        var ok = new Button { Content = "Понятно", Style = (Style)FindResource("Ghost"), VerticalAlignment = VerticalAlignment.Center };
        ok.Click += (_, _) =>
        {
            _settings.CheckDismissed = true; _settings.Save();
            SetHealth("issues", 0, ""); SetHealth("tweaks", 0, "");

            void FinishDismiss()
            {
                CheckResults.BeginAnimation(OpacityProperty, null);
                CheckResults.Opacity = 1;
                CheckResults.LayoutTransform = Transform.Identity;
                CheckResults.Visibility = Visibility.Collapsed;
                HomeTipsEmpty.Text = "Советы скрыты до следующей проверки.";
                HomeTipsEmpty.Visibility = Visibility.Visible;
                UpdateHomeTipsVisibility();
            }

            if (!HomeAnimationsEnabled || CheckResults.Visibility != Visibility.Visible || !PageHome.IsVisible)
            {
                FinishDismiss();
                return;
            }

            int gen = ++_homeAdviceAnimGen;
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(180);
            var st = new ScaleTransform(1, 1);
            CheckResults.LayoutTransform = st;
            CheckResults.IsHitTestVisible = false;
            var scaleAnim = new DoubleAnimation(1, 0, dur) { EasingFunction = easeOut };
            var opAnim = new DoubleAnimation(CheckResults.Opacity, 0, dur) { EasingFunction = easeOut };
            opAnim.Completed += (_, _) =>
            {
                CheckResults.IsHitTestVisible = true;
                if (gen != _homeAdviceAnimGen) return;
                FinishDismiss();
            };
            st.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim, HandoffBehavior.SnapshotAndReplace);
            CheckResults.BeginAnimation(OpacityProperty, opAnim, HandoffBehavior.SnapshotAndReplace);
        };
        DockPanel.SetDock(ok, Dock.Right);
        row.Children.Add(ok);
        row.Children.Add(new TextBlock { Text = "Скрыть до следующей проверки", Style = (Style)FindResource("SubText"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        CheckResults.Children.Add(row);
        _adviceRows.Add(("dismiss", row, divider));
    }

    /// <summary>Кружок внизу по найденным проблемам: красный — есть важные, жёлтый — есть советы.</summary>
    private void UpdateIssueHealth()
    {
        if (_settings.CheckDismissed)
        {
            if (!_homeChecked)
            {
                CheckResults.Visibility = Visibility.Collapsed;
                HomeTipsEmpty.Text = "Советы скрыты до следующей проверки.";
                HomeTipsEmpty.Visibility = Visibility.Visible;
            }
            UpdateHomeTipsVisibility();
            SetHealth("issues", 0, "");
            return;   // «Понятно» — до следующей проверки
        }
        var iss = AdvicePolicy.VisibleIssues(_settings, _ctx.S?.Issues ?? new()).ToList();
        var bad = iss.Where(i => i.Severity >= 2).ToList();
        var tips = iss.Count(i => i.Severity == 1);
        if (!_homeChecked)
        {
            var startupIssues = iss.Where(i => i.Severity >= 1).ToList();
            CheckResults.Children.Clear();
            _adviceRows.Clear();
            if (startupIssues.Count > 0)
            {
                foreach (var i in startupIssues)
                    AddResult("", i.Severity >= 2 ? B("Bad") : B("Warn"), i.Text, i.Advice, i.Page, i.Target);
                CheckResults.Children.Add(new Border { Height = 1, Background = B("Line"), Margin = new Thickness(0, 10, 0, 10) });
                CheckResults.Children.Add(new TextBlock
                {
                    Text = "Нажмите «Проверить», чтобы также оценить объём мусора, автозагрузку и настройки Windows.",
                    Style = (Style)FindResource("SubText"),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap
                });
                CheckResults.Visibility = Visibility.Visible;
                HomeTipsEmpty.Visibility = Visibility.Collapsed;
            }
            else
            {
                CheckResults.Visibility = Visibility.Collapsed;
                HomeTipsEmpty.Visibility = Visibility.Visible;
                HomeTipsEmpty.Text = PendingBox.Visibility == Visibility.Visible
                    ? "Нажмите «Проверить», чтобы оценить объём мусора, автозагрузку и настройки Windows."
                    : "Критичных проблем не найдено. Нажмите «Проверить», чтобы оценить объём мусора, автозагрузку и настройки Windows.";
            }
        }
        UpdateHomeTipsVisibility();
        if (bad.Count == 1) SetHealth("issues", 2, bad[0].Text);
        else if (bad.Count > 1) SetHealth("issues", 2, $"Найдено проблем: {bad.Count}. Подробнее на «Главной»");
        else SetHealth("issues", tips > 0 ? 1 : 0, $"Есть {tips} {Plural(tips, "совет", "совета", "советов")}. Подробнее на «Главной»");
    }

    private async Task OptimizeAsync()
    {
        if (_busy || _ctx.S == null) return;
        string profile = ProfGame.IsChecked == true ? "gaming" : "recommended";
        var ids = Catalog.Preset(profile, _tweaks).ToHashSet();
        // необратимое (удаление приложений: debloat, widgets…) — только вручную, как в мастере первого запуска
        List<Tweak> list;
        if (_state.Count >= _tweaks.Count)
        {
            list = _tweaks.Where(t => ids.Contains(t.Id) && t.Risk < 2 && t.CanRevert && _state.TryGetValue(t.Id, out var st) && st.ok && !st.applied).ToList();
        }
        else
        {
            var sys = _ctx.S;
            list = await Task.Run(() => _tweaks.Where(t => ids.Contains(t.Id) && t.Applicable(sys) && t.Risk < 2 && t.CanRevert && !t.IsApplied(_ctx)).ToList());
        }
        // точка восстановления — только если будут включены настройки «Осторожно»: обычные Merno откатывает сам
        bool doClean = HomeClean.IsChecked == true,
             doRp = HomeRP.IsChecked == true && HomeRP.Visibility == Visibility.Visible && RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, list);
        var cleanList = doClean ? _clean.Where(c => c.Default).ToList() : new();
        var preview = ChangePreview.Build(list, cleanList, _ctx.S, doRp);
        if (preview.Count == 0) { SetStatus("Всё уже настроено"); return; }

        if (!Ask($"Перед применением проверьте, что изменится:\n\n{PreviewText(preview)}\n\n" +
                 (doRp ? RestorePointPolicy.ConfirmNotice + "\n\n" : "") +
                 "Сохранённые настройки можно вернуть в «Откате изменений». Очистку файлов и удаление приложений отменить нельзя.\nСохраните документы и закройте игры.\n\nОптимизировать?",
                 "Что изменится", MessageBoxImage.Question, "Оптимизировать")) return;

        if (!App.IsAdmin)
        {
            var job = new ElevatedJob
            {
                Apply = list.Select(t => t.Id).ToList(),
                Clean = cleanList.Select(c => c.Id).ToList(),
                RestorePoint = doRp,
                Report = true
            };
            GoDone.Visibility = Visibility.Collapsed;
            GoProgress.Visibility = Visibility.Visible;
            var r = await RunElevatedJobAsync(job, "Оптимизирую с правами администратора…", returnOnPartialFailure: true);
            GoProgress.Visibility = Visibility.Collapsed;
            if (r == null) return;
            _lastReport = r.Report;
            GoDone.Visibility = Visibility.Visible; BuildHomeRecent();
            bool hasErr = !r.Ok || !string.IsNullOrWhiteSpace(r.Message);
            GoDoneTitle.Text = hasErr ? "Выполнено с ошибками" : (r.Applied > 0 || r.Freed > 0 ? "Готово" : "Всё уже было настроено");
            GoDoneText.Text = $"Применено настроек: {r.Applied}." + (doClean ? $" Освобождено места: {Sh.Size(r.Freed)}." : "") +
                              (hasErr && !string.IsNullOrWhiteSpace(r.Message) ? $"\nЗамечания: {r.Message}" : "") +
                              (r.Report != null ? "\nОтчёт сохранён на рабочем столе." : "\nОтчёт сохранить не удалось.") +
                              " Перезагрузите компьютер, чтобы всё заработало.";
            SetMark(1, 2); SetMark(2, 2); SetMark(3, 2);
            if (r.Items.Count > 0)
            {
                var failedIds = r.Items.Where(x => string.Equals(x.Status, "Failed", StringComparison.OrdinalIgnoreCase)).Select(x => x.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                TweakDrift.RecordTweakChanges(_settings, list.Select(t => t.Id).Where(id => !failedIds.Contains(id)), null, TweakDrift.BuildSnapshot(_ctx.S));
                _settings.Save();
            }
            else if (r.Ok && r.Applied > 0)
            {
                TweakDrift.RecordTweakChanges(_settings, list.Select(t => t.Id), null, TweakDrift.BuildSnapshot(_ctx.S));
                _settings.Save();
            }
            try { await RefreshTweaksSubsetAsync(list); } catch (Exception ex) { Log.Warn("Обновление настроек: " + ex.Message); }
            RemoveRestoredFromDrift(list.Select(t => t.Id));
            BuildCleanList();
            if (doClean) await RefreshCleanupAdviceAsync(cleanList);
            UpdatePlan();
            MarkStartupDirty();
            return;
        }

        bool rpOk = true; string rpLine = "";
        if (doRp)
        {
            var (proceed, created) = await EnsureRestorePointAdminAsync();
            if (!proceed) return;
            rpOk = created;
            if (rpOk) rpLine = RpLine();
        }

        GoDone.Visibility = Visibility.Collapsed;
        GoProgress.Visibility = Visibility.Visible;
        GoBar.Value = 0;
        int total = list.Count + cleanList.Count + 1, step = 0;
        void Step(string text) => Dispatcher.Invoke(() => { GoStep.Text = text; GoBar.Value = 100.0 * step / total; GoPercent.Text = $"{(int)GoBar.Value}%"; });

        var applied = new List<Tweak>(); long freed = 0;
        if (!await Busy("Оптимизирую…", () =>
        {
            Log.Head($"Оптимизация: профиль «{profile}»");
            using var backupSession = Backup.Session();
            foreach (var t in list)
            {
                Step(t.Name);
                try
                {
                    if (t.IsApplied(_ctx)) { step++; continue; }
                    t.Apply(_ctx); applied.Add(t); Log.Ok(t.Name);
                }
                catch (Exception ex) { Log.Warn($"{t.Name}: {ex.Message}"); }
                step++;
            }
            Backup.Save();
            foreach (var c in cleanList) { Step("Чищу: " + c.Name); freed += Cleaner.Clean(c); step++; }
            Step("Сохраняю отчёт…");
            if (NeedsAppxRefresh(applied)) _ctx.RefreshAppx(force: true);
            _lastReport = Report.Write(_ctx.S, applied, freed);
            step++; Step("Готово");
        })) { GoProgress.Visibility = Visibility.Collapsed; return; }

        GoProgress.Visibility = Visibility.Collapsed;
        GoDone.Visibility = Visibility.Visible; BuildHomeRecent();
        GoDoneTitle.Text = applied.Count > 0 || freed > 0 ? "Готово" : "Всё уже было настроено";
        GoDoneText.Text = $"Применено настроек: {applied.Count}." + (doClean ? $" Освобождено места: {Sh.Size(freed)}." : "") +
                          (doRp && !rpOk ? " Точку восстановления создать не получилось, но «Откат изменений» работает." : "") +
                          (doRp && rpOk ? rpLine : "") +
                          (_lastReport != null ? "\nОтчёт сохранён на рабочем столе." : "\nОтчёт сохранить не удалось, но сделанные изменения в силе.") +
                          " Перезагрузите компьютер, чтобы всё заработало.";
        SetMark(1, 2); SetMark(2, 2); SetMark(3, 2);
        if (applied.Count > 0)
        {
            TweakDrift.RecordTweakChanges(_settings, applied.Select(t => t.Id), null, TweakDrift.BuildSnapshot(_ctx.S));
            _settings.Save();
            RemoveRestoredFromDrift(applied.Select(t => t.Id));
        }
        await RefreshTweaksSubsetAsync(applied.Count > 0 ? applied : list);
        if (_health.ContainsKey("tweaks"))
        {
            // после «Начать» человек уже выбрал сам — остальные рекомендуемые не навязываем (AdvicePolicy.TweaksChosen)
            bool chosenAfter = await Task.Run(() => { try { return AdvicePolicy.TweaksChosen(Backup.List().Select(b => b.Data)); } catch { return false; } });
            int left = chosenAfter ? 0 : _tweaks.Count(t => t.Rec && _state.TryGetValue(t.Id, out var st) && st.ok && !st.applied);
            SetHealth("tweaks", left > 0 ? 1 : 0, $"Не применено {left} {Plural(left, "рекомендуемая настройка", "рекомендуемые настройки", "рекомендуемых настроек")}. Подробнее на «Главной»");
        }
        BuildCleanList();
        if (doClean) await RefreshCleanupAdviceAsync(cleanList);
        UpdatePlan();
        MarkStartupDirty();
    }

    private static string RpLine()
    {
        var (found, name, when) = Backup.LastRestorePoint();
        return found ? $"\nТочка восстановления создана в {when:HH:mm}." : "";
    }

    /// <summary>Первые несколько пунктов dry-run для диалога; полный список — в «Что будет изменено».</summary>
    private static string PreviewText(List<ChangePreviewItem> preview, int max = 12)
    {
        var lines = preview.Take(max).Select(p => "• " + p.Name + (string.IsNullOrEmpty(p.Detail) ? "" : " — " + p.Detail)).ToList();
        if (preview.Count > max) lines.Add($"… и ещё {preview.Count - max}");
        return string.Join("\n", lines);
    }

    /// <summary>Состояние шага: 0 — впереди, 1 — текущий, 2 — выполнен.</summary>
    private void SetMark(int n, int state)
    {
        var (mark, text) = n switch { 1 => (Mark1, Mark1Text), 2 => (Mark2, Mark2Text), _ => (Mark3, Mark3Text) };
        mark.BorderBrush = state switch { 2 => B("Ok"), 1 => B("Accent"), _ => B("Line") };
        text.Foreground = state switch { 2 => B("Ok"), 1 => B("Accent"), _ => B("Sub") };
        if (state == 2) { text.Text = "\uE73E"; text.FontFamily = (FontFamily)FindResource("Icons"); text.FontSize = 13; }
        else { text.Text = n.ToString(); text.FontFamily = (FontFamily)FindResource("UiFont"); text.FontSize = 14; }
    }

    /// <summary>«О компьютере» на Главной: строки «значок — что — какое».</summary>
    private void BuildHwTags()
    {
        UpdateHomeHardwareLine();
        HwTags.Children.Clear();
        var s = _ctx.S;
        if (s == null) { HwTags.Children.Add(new TextBlock { Text = "Собираю сведения…", Style = (Style)FindResource("SubText") }); return; }
        string cpu = System.Text.RegularExpressions.Regex.Replace(s.Cpu ?? "", @"\s+\d+-Core Processor|\(R\)|\(TM\)|CPU @.*$", "").Trim();
        string os = System.Text.RegularExpressions.Regex.Replace(s.OS ?? "", @"\s*\(сборка.*\)", "").Trim();
        var rows = new List<(string Glyph, string Name, string? Value, string? Sub)>
        {
            ("", "Windows", os, null),
            ("", "Процессор", cpu, s.Cores > 0 ? $"{s.Cores} {Plural(s.Cores, "ядро", "ядра", "ядер")}, {s.Threads} {Plural(s.Threads, "поток", "потока", "потоков")}" : null),
            ("", "Видеокарта", string.IsNullOrEmpty(s.Gpu) ? "Встроенная графика" : s.Gpu, ShortDriver(s.GpuDriver)),
            ("", "Память", s.RamGB > 0 ? $"{s.RamGB} ГБ" : null, s.RamSpeed > 0 ? $"{s.RamSpeed} МГц" + (s.RamSticks > 0 ? $", {s.RamSticks} {Plural(s.RamSticks, "планка", "планки", "планок")}" : "") : null),
            ("", "Системный диск", s.SysDisk == SysInfo.UnknownDisk ? null : s.SysDisk, FreeOnSystem()),
            (s.Laptop ? "" : "", "Компьютер", s.Laptop ? "Ноутбук" : "Настольный компьютер", ShortBoard(s.Board)),
        };
        foreach (var (glyph, name, value, sub) in rows)
        {
            if (string.IsNullOrWhiteSpace(value) || value == "Unknown") continue;
            var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var ic = new TextBlock { Text = glyph, FontFamily = (FontFamily)FindResource("Icons"), FontSize = 14, Foreground = B("Accent"), Width = 28, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
            DockPanel.SetDock(ic, Dock.Left);
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = name, FontSize = 12, Foreground = B("Sub") });
            // длинное значение — «…», нажатие раскрывает его целиком (без всплывающей подсказки)
            var val = new ExpandText(value);
            val.Inner.FontSize = 14; val.Inner.Foreground = B("Text");
            sp.Children.Add(val);
            if (!string.IsNullOrWhiteSpace(sub)) { var st = new ExpandText(sub); st.Inner.FontSize = 12; sp.Children.Add(st); }
            dp.Children.Add(ic); dp.Children.Add(sp);
            HwTags.Children.Add(dp);
        }
        var more = new TextBlock { Margin = new Thickness(28, 0, 0, 4) };
        var h = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Подробнее о компьютере →")) { Foreground = B("Accent") };
        h.Click += (_, _) => ShowPage(PageSystem);
        more.Inlines.Add(h);
        HwTags.Children.Add(more);
    }

    private static string? ShortDriver(string? d) => UI.HomeFormatter.ShortDriver(d);

    private static string? ShortBoard(string? b) => UI.HomeFormatter.ShortBoard(b);

    private static string? FreeOnSystem() => UI.HomeFormatter.FreeOnSystem();

    private bool _homeChecked;

    private long _homeJunk = -1;

    /// <summary>Строка состояния вверху Главной: одна фраза и цвет — по найденным проблемам и советам.</summary>
    private void UpdateHomeState()
    {
        if (HomeStateText == null) return;
        var w = WorstHealth();
        int bad = _health.Values.Count(x => x.Sev >= 2), tips = _health.Values.Count(x => x.Sev == 1);
        var (text, brush) = UI.HomeFormatter.ComputeHomeState(w.Sev, bad, tips, _homeChecked);
        HomeStateText.Text = text;
        HomeStateText.Foreground = B("Text");
        if (HomeStateDot != null) HomeStateDot.Fill = B(brush == "Text" ? "Sub" : brush);
        UpdateHomeTipsVisibility();
    }

    /// <summary>Collapses «АКТУАЛЬНО СЕЙЧАС» card into a single inline line when there are no tips or pending items.</summary>
    private void UpdateHomeTipsVisibility()
    {
        if (HomeTipsCard == null || HomeTipsHeader == null || HomeTipsInline == null || PendingBox == null || CheckResults == null) return;
        bool hasPending = PendingBox.Visibility == Visibility.Visible;
        bool hasDrift = DriftBox != null && DriftBox.Visibility == Visibility.Visible;
        bool hasResults = CheckResults.Visibility == Visibility.Visible;
        bool showCard = hasPending || hasDrift || hasResults;
        HomeTipsHeader.Visibility = showCard ? Visibility.Visible : Visibility.Collapsed;
        HomeTipsCard.Visibility = showCard ? Visibility.Visible : Visibility.Collapsed;
        HomeTipsInline.Visibility = showCard ? Visibility.Collapsed : Visibility.Visible;
        if (!showCard)
        {
            HomeTipsInline.Text = _settings.CheckDismissed
                ? "Советов нет · скрыты до следующей проверки"
                : "Советов нет · нажмите «Проверить», чтобы оценить систему";
        }
    }

    private int _homeRecentGen;

    /// <summary>«Последние действия»: последние оптимизации из резервных копий (их же можно отменить в «Откате»).</summary>
    private void BuildHomeRecent() => Fire(BuildHomeRecentAsync, "Последние действия");

    private async Task BuildHomeRecentAsync()
    {
        int gen = ++_homeRecentGen;
        var list = await Task.Run(() =>
        {
            try { return Backup.List(); } catch { return new List<(string File, BackupData Data)>(); }
        });
        if (gen != _homeRecentGen) return;

        HomeRecent.Children.Clear();
        var names = _tweaks.ToDictionary(t => t.Id, t => t.Name);
        foreach (var (file, d) in list.Where(x => x.Data != null).Take(4))
        {
            var (what, when) = UI.HomeFormatter.FormatRecentAction(d, names, DateTime.Today);
            var dp = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
            var ok = new TextBlock { Text = "", FontFamily = (FontFamily)FindResource("Icons"), FontSize = 12, Foreground = B("Ok"), Width = 28, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(ok, Dock.Left);
            var t = new TextBlock { Text = when, FontSize = 12, Foreground = B("Sub"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(t, Dock.Right);
            dp.Children.Add(ok); dp.Children.Add(t);
            var whatTb = new ExpandText(what) { VerticalAlignment = VerticalAlignment.Center };
            whatTb.Inner.FontSize = 14; whatTb.Inner.Foreground = B("Text");
            dp.Children.Add(whatTb);
            HomeRecent.Children.Add(dp);
        }
        if (HomeRecent.Children.Count == 0)
            HomeRecent.Children.Add(new TextBlock { Text = "Пока ничего не менялось.\nПосле настройки или изменений здесь появится запись. Сохранённые настройки можно будет вернуть.", Style = (Style)FindResource("SubText"), TextWrapping = TextWrapping.Wrap });
        RefreshHomeStatusFromCache();
        RenderHomeUpdates();
    }

    /// <summary>Прозрачность: заранее показать, что именно поменяет выбранный режим. Ничего не меняет.</summary>
    private List<Tweak> _driftDrifted = new();
    private bool _driftBuildChanged;
    private string? _driftPrevBuild;
    private string? _driftCurBuild;
    private bool _driftChecking;
    private readonly Dictionary<string, CheckBox> _driftChecks = new(StringComparer.OrdinalIgnoreCase);

    private void RemoveRestoredFromDrift(IEnumerable<string> restoredIds)
    {
        if (_driftDrifted.Count == 0) return;
        var set = new HashSet<string>(restoredIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.OrdinalIgnoreCase);
        if (set.Count == 0) return;
        int removed = _driftDrifted.RemoveAll(t => set.Contains(t.Id));
        if (removed > 0)
        {
            foreach (var id in set) _driftChecks.Remove(id);
            RenderDriftBox();
        }
    }

    private void CheckTweakDriftFromState(Dictionary<string, (bool ok, bool applied)>? checkedState, SysInfo? s, bool manualCheck)
    {
        if (checkedState == null || s == null) return;
        string currentBuild = TweakDrift.BuildSnapshot(s);
        string? prevBuild = _settings.LastOsBuild;
        bool buildChanged = TweakDrift.HasOsBuildChanged(prevBuild, currentBuild);

        if (!TweakDrift.ShouldCheckDrift(_settings.AppliedTweakIds, prevBuild, currentBuild, manualCheck))
            return;

        var drifted = TweakDrift.DetectDrift(
            _tweaks,
            _settings.AppliedTweakIds,
            t => checkedState.TryGetValue(t.Id, out var st) && st.ok,
            t => checkedState.TryGetValue(t.Id, out var st) && st.applied);

        _driftBuildChanged = buildChanged;
        _driftPrevBuild = prevBuild;
        _driftCurBuild = currentBuild;
        _driftDrifted = drifted;

        if (drifted.Count == 0 && buildChanged && !string.IsNullOrWhiteSpace(currentBuild))
        {
            _settings.LastOsBuild = currentBuild;
            _settings.Save();
        }

        RenderDriftBox();
    }

    private async Task CheckTweakDriftAsync(bool manualCheck)
    {
        if (_driftChecking || _ctx.S == null) return;
        string currentBuild = TweakDrift.BuildSnapshot(_ctx.S);
        if (!TweakDrift.ShouldCheckDrift(_settings.AppliedTweakIds, _settings.LastOsBuild, currentBuild, manualCheck))
            return;

        _driftChecking = true;
        try
        {
            var result = await Task.Run(() => TweakDrift.Check(_tweaks, _settings, _ctx, manualCheck));
            if (!result.Checked) return;

            _driftBuildChanged = result.BuildChanged;
            _driftPrevBuild = result.PreviousBuild;
            _driftCurBuild = result.CurrentBuild;
            _driftDrifted = result.Drifted.ToList();

            if (_driftDrifted.Count == 0 && result.BuildChanged && !string.IsNullOrWhiteSpace(result.CurrentBuild))
            {
                _settings.LastOsBuild = result.CurrentBuild;
                _settings.Save();
            }

            RenderDriftBox();
        }
        catch (Exception ex)
        {
            Log.Skip("Проверка слетевших настроек: " + ex.Message);
        }
        finally
        {
            _driftChecking = false;
        }
    }

    private void RenderDriftBox()
    {
        if (DriftBox == null) return;
        DriftBox.Children.Clear();
        _driftChecks.Clear();

        if (_driftDrifted.Count == 0)
        {
            DriftBox.Visibility = Visibility.Collapsed;
            UpdateHomeTipsVisibility();
            return;
        }

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var stripe = new Border { Background = B("Warn"), CornerRadius = new CornerRadius(8, 0, 0, 8) };
        Grid.SetColumn(stripe, 0);
        grid.Children.Add(stripe);

        var content = new StackPanel { Margin = new Thickness(16, 13, 16, 13) };
        string title = _driftBuildChanged
            ? $"После обновления Windows слетели настройки ({_driftDrifted.Count})"
            : $"Обнаружены слетевшие настройки ({_driftDrifted.Count})";
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap
        });

        string sub = "Windows могла сбросить ранее применённые параметры. Ничего не возвращается автоматически: отметьте нужные и нажмите «Вернуть выбранные».";
        if (_driftBuildChanged && !string.IsNullOrWhiteSpace(_driftPrevBuild) && !string.IsNullOrWhiteSpace(_driftCurBuild))
            sub += $" Сборка: {_driftPrevBuild} -> {_driftCurBuild}.";

        content.Children.Add(new TextBlock
        {
            Text = sub,
            Style = (Style)FindResource("SubText"),
            FontSize = 12,
            Margin = new Thickness(0, 3, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });

        var listPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var tweak in _driftDrifted)
        {
            var cb = new CheckBox
            {
                Style = (Style)FindResource("Check"),
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            };
            _driftChecks[tweak.Id] = cb;

            var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            DockPanel.SetDock(cb, Dock.Left);
            row.Children.Add(cb);

            if (tweak.Risk >= 1)
            {
                var chip = Chip(tweak.Risk >= 2 ? "Риск" : "Осторожно", tweak.Risk >= 2 ? "Bad" : "Warn");
                chip.Margin = new Thickness(8, 0, 0, 0);
                DockPanel.SetDock(chip, Dock.Right);
                row.Children.Add(chip);
            }

            row.Children.Add(new TextBlock
            {
                Text = tweak.Name,
                FontSize = 13,
                Foreground = B("Text"),
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            });
            listPanel.Children.Add(row);
        }
        content.Children.Add(listPanel);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var hideBtn = new Button
        {
            Content = "Скрыть",
            Style = (Style)FindResource("Ghost"),
            FontSize = 12,
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(0, 0, 8, 0)
        };
        hideBtn.Click += (_, _) =>
        {
            if (_driftBuildChanged && !string.IsNullOrWhiteSpace(_driftCurBuild))
            {
                _settings.LastOsBuild = _driftCurBuild;
                _settings.Save();
            }
            _driftDrifted.Clear();
            RenderDriftBox();
        };
        var restoreBtn = new Button
        {
            Content = "Вернуть выбранные",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(12, 6, 12, 6)
        };
        restoreBtn.Click += (_, _) => Fire(ReapplyDriftedTweaksAsync, "Возврат слетевших настроек");
        btns.Children.Add(hideBtn);
        btns.Children.Add(restoreBtn);
        content.Children.Add(btns);

        Grid.SetColumn(content, 1);
        grid.Children.Add(content);

        DriftBox.Children.Add(new Border
        {
            Background = B("Panel"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(0, 0, 0, 12),
            Child = grid
        });
        DriftBox.Visibility = Visibility.Visible;
        UpdateHomeTipsVisibility();
    }

    private async Task ReapplyDriftedTweaksAsync()
    {
        if (_busy) return;
        var selected = _driftDrifted
            .Where(t => _driftChecks.TryGetValue(t.Id, out var cb) && cb.IsChecked == true)
            .ToList();
        if (selected.Count == 0)
        {
            SetStatus("Выберите хотя бы одну настройку для возврата");
            return;
        }

        var irreversible = selected.Where(t => !t.CanRevert).ToList();
        if (irreversible.Count > 0 && !Ask("Эти действия нельзя отменить кнопкой отката:\n\n" + string.Join("\n", irreversible.Select(t => "• " + t.Name)) + "\n\nПродолжить?", "Merno", MessageBoxImage.Warning, "Продолжить")) return;
        var risky = selected.Where(t => t.Risk == 2).ToList();
        if (risky.Count > 0 && !Ask("Эти настройки могут сломать Windows:\n\n" + string.Join("\n", risky.Select(r => "• " + r.Name)) + "\n\nВключить всё равно?", "Merno", MessageBoxImage.Warning, "Включить")) return;
        foreach (var t in selected)
            if (t.Confirm is string confirm && !MernoDialog("Точно включить «" + t.Name + "»?", "Вы уверены?", "Да, включить", "Отмена", true, B("Bad"), confirm)) return;

        bool rp = RestorePointPolicy.ShouldCreate(RestorePointOperation.Tweaks, selected);
        if (rp && !Ask($"Вернуть выбранные настройки ({selected.Count})?\n\n{RestorePointPolicy.ConfirmNotice}", "Слетевшие настройки", MessageBoxImage.Question, "Вернуть")) return;

        string currentBuild = TweakDrift.BuildSnapshot(_ctx.S);
        if (!App.IsAdmin)
        {
            var job = UI.TweaksPlanner.BuildElevatedJob(selected, Array.Empty<Tweak>(), rp, report: false);
            var r = await RunElevatedJobAsync(job, "Возвращаю выбранные настройки с правами администратора…");
            if (r == null) return;

            var failedIds = r.Items
                .Where(x => string.Equals(x.Status, "Failed", StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var restoredIds = r.Items.Count > 0
                ? selected.Select(t => t.Id).Where(id => !failedIds.Contains(id)).ToList()
                : (r.Ok ? selected.Select(t => t.Id).ToList() : new List<string>());

            if (restoredIds.Count > 0)
            {
                TweakDrift.RecordTweakChanges(_settings, restoredIds, null, currentBuild);
                _settings.Save();
                RemoveRestoredFromDrift(restoredIds);
            }
            if (NeedsAppxRefresh(selected))
                await Task.Run(() => _ctx.RefreshAppx(force: true));
            await RefreshTweaksSubsetAsync(selected);
            var (dlg, status) = SummarizeElevatedApplyResult(selected.Count, 0, r);
            if (dlg != null) Warn(dlg);
            SetStatus(status);
            return;
        }

        if (rp)
        {
            var (proceed, _) = await EnsureRestorePointAdminAsync();
            if (!proceed) return;
        }

        var applied = new List<Tweak>();
        var failed = new List<string>();
        bool started = await Busy("Возвращаю выбранные настройки…", () =>
        {
            Log.Head($"Возврат слетевших настроек: {selected.Count}");
            using var backupSession = Backup.Session();
            foreach (var t in selected)
            {
                try { t.Apply(_ctx); applied.Add(t); Log.Ok(t.Name); }
                catch (Exception ex)
                {
                    string reason = ForPerson(ex, "Не получилось включить");
                    Log.Warn($"{t.Name}: {ex.Message}");
                    failed.Add($"{t.Name}: {reason}");
                }
            }
            Backup.Save();
            if (NeedsAppxRefresh(selected)) _ctx.RefreshAppx(force: true);
        });
        if (!started) return;

        if (applied.Count > 0)
        {
            TweakDrift.RecordTweakChanges(_settings, applied.Select(t => t.Id), null, currentBuild);
            _settings.Save();
            RemoveRestoredFromDrift(applied.Select(t => t.Id));
        }
        await RefreshTweaksSubsetAsync(selected);
        var summary = SummarizeApplyResult(selected.Count, applied.Count, 0, failed, Array.Empty<string>(), applied.Any(t => t.Reboot));
        if (summary.DialogMessage != null) Warn(summary.DialogMessage);
        SetStatus(summary.StatusText);
        if (summary.ShouldAskReboot) AskReboot();
    }

    private void UpdatePlan()
    {
        if (_ctx.S == null || PlanList == null || Wizard.Visibility != Visibility.Visible) return;
        string profile = ProfGame.IsChecked == true ? "gaming" : "recommended";
        var ids = Catalog.Preset(profile, _tweaks).ToHashSet();
        var list = _tweaks.Where(t => ids.Contains(t.Id) && t.Risk < 2 && t.CanRevert && _state.TryGetValue(t.Id, out var st) && st.ok && !st.applied).ToList();
        bool doClean = HomeClean.IsChecked == true;
        var cleanList = doClean ? _clean.Where(c => c.Default).ToList() : new List<CleanTarget>();
        // точка восстановления — только если будут включены настройки «Осторожно»: обычные Merno откатывает сам
        bool doRp = HomeRP.IsChecked == true && HomeRP.Visibility == Visibility.Visible && list.Any(t => t.Risk >= 1);
        var preview = ChangePreview.Build(list, cleanList, _ctx.S, doRp);
        // всё из режима уже включено — раскрывать нечего, пункт не показываем
        PlanExpander.Visibility = preview.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        // переключатель точки восстановления — только когда среди изменений есть «Осторожно»
        HomeRP.Visibility = list.Any(t => t.Risk >= 1) ? Visibility.Visible : Visibility.Collapsed;
        if (preview.Count == 0) PlanExpander.IsExpanded = false;
        var (header, estimate) = UI.HomeFormatter.BuildPlanSummary(list.Count, cleanList.Count, doClean, _homeJunk, doRp);
        PlanHeader.Text = header;
        HomeEstimate.Text = estimate;
        PlanList.Children.Clear();
        PlanList.Children.Add(new TextBlock
        {
            Text = "Пока ничего не изменено. Это предварительный список.",
            Foreground = B("Sub"), FontSize = 12, Margin = new Thickness(18, 0, 0, 8), TextWrapping = TextWrapping.Wrap
        });
        foreach (var p in preview)
            PlanList.Children.Add(new TextBlock
            {
                Text = "• " + p.Name + (string.IsNullOrEmpty(p.Detail) ? "" : " — " + p.Detail),
                Foreground = p.Warning ? B("Warn") : B("Sub"),
                FontSize = 13, Margin = new Thickness(18, 0, 0, 4), TextWrapping = TextWrapping.Wrap
            });
    }
}
