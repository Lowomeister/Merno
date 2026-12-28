// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Merno.Core;

namespace Merno;

// Служебный режим для проверки внешнего вида: Merno.exe --shot <папка> [страницы через запятую]
// Окно ставится за пределы экрана, каждая страница рисуется при нескольких ширинах и сохраняется в PNG, затем программа закрывается.
// Ничего в Windows не меняет: только открывает страницы.
public partial class MainWindow
{
    internal static string? ShotDir, ShotPages;
    private static bool ShotScaling;

    /// <summary>Замер скорости раскладки (--shot &lt;папка&gt; perf:PageA,PageB): для каждой страницы 10 раз меняем ширину
    /// (как при растягивании окна) и 10 раз сворачиваем/разворачиваем меню; пишем миллисекунды в perf.txt.</summary>
    private async Task RunPerfAsync(string[] pages)
    {
        var sb = new System.Text.StringBuilder();
        var root = (FrameworkElement)Content;
        foreach (var p in pages)
        {
            ShowPageByName(p);
            await Task.Delay(p == "PageHome" ? 1500 : 7000);
            double Lay(double w)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                root.Measure(new Size(w, 900)); root.Arrange(new Rect(0, 0, w, 900)); root.UpdateLayout();
                return sw.Elapsed.TotalMilliseconds;
            }
            Lay(1366); Lay(1300);   // прогрев
            var widths = new List<double>();
            for (int i = 0; i < 10; i++) widths.Add(Lay(i % 2 == 0 ? 1366 : 1300 - i * 7));
            var toggles = new List<double>(); var applyOnly = new List<double>();
            for (int i = 0; i < 10; i++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                ApplySide(i % 2 == 1, false);
                applyOnly.Add(sw.Elapsed.TotalMilliseconds);
                root.Measure(new Size(1366, 900)); root.Arrange(new Rect(0, 0, 1366, 900)); root.UpdateLayout();
                toggles.Add(sw.Elapsed.TotalMilliseconds);
            }
            sb.Append($"[само переключение {applyOnly.Average():0.0} мс] ");
            ApplySide(true, false);
            int rows = CountDescendants<ExpandText>(root);
            sb.AppendLine($"{p}: ширина ср {widths.Average():0.0} мс (макс {widths.Max():0.0}), меню ср {toggles.Average():0.0} мс (макс {toggles.Max():0.0}), ExpandText: {rows}");
        }
        if (ShotDir != null) File.WriteAllText(Path.Combine(ShotDir, "perf.txt"), sb.ToString());
    }

    private static int CountDescendants<T>(DependencyObject d)
    {
        int n = d is T ? 1 : 0;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) n += CountDescendants<T>(VisualTreeHelper.GetChild(d, i));
        return n;
    }

    private async Task RunShotsAsync()
    {
        try
        {
            if (string.IsNullOrEmpty(ShotDir)) return;
            string dir = ShotDir;
            Directory.CreateDirectory(dir);
            _settings.Advanced = true;   // только в памяти: чтобы открылись «Настройки Windows» и «Контекстное меню»
            ShowInTaskbar = false; Left = -20000; Top = 0; WindowState = WindowState.Normal;
            // проверка связи с GitHub Releases (--shot <папка> updcheck): пишет итог в updcheck.txt, ничего не ставит
            if (string.Equals(ShotPages, "updcheck", StringComparison.OrdinalIgnoreCase))
            {
                var r = await Updater.CheckAsync();
                File.WriteAllText(Path.Combine(dir, "updcheck.txt"), $"{r.Message}\n{r.Info?.Version} {r.Info?.ExeUri}");
                return;
            }
            if (ShotPages != null && ShotPages.StartsWith("scale:", StringComparison.OrdinalIgnoreCase))
            {
                var parts = ShotPages.Split(':', 3);
                if (parts.Length != 3 || !int.TryParse(parts[1], out int scale) || scale < 50 || scale > 200) throw new ArgumentException("Неверный масштаб снимка.");
                _settings.UiScale = scale;
                ShotScaling = true;
                ApplyUiScale(resize: false);
                ShotPages = parts[2];
            }
            string shotPages = ShotPages ?? "";
            bool perf = shotPages.StartsWith("perf:", StringComparison.OrdinalIgnoreCase);
            var pages = (perf ? shotPages[5..] : ShotPages ?? "PageHome,PageApps,PageRuntime").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // ждём, пока соберутся сведения и списки
            for (int i = 0; i < 120 && !_ready; i++) await Task.Delay(500);
            await Task.Delay(1500);
            if (perf) { await RunPerfAsync(pages); return; }
            if (string.Equals(shotPages, "statusdemo", StringComparison.OrdinalIgnoreCase))
            {
                await RunStatusDemoAsync();
                return;
            }
            if (string.Equals(shotPages, "showcase", StringComparison.OrdinalIgnoreCase))
            {
                await RunShowcaseAsync();
                return;
            }
            foreach (var (w, h) in new[] { (860, 600), (1100, 700), (1366, 768), (1920, 1080), (2560, 1440) })
            {
                Width = w; Height = h;
                foreach (var p in pages)
                {
                    // «Страница#Вкладка»: открыть страницу и отметить вкладку (x:Name переключателя), например PageSettings#SetTabLook
                    var spec = p.Split('#', 2);
                    ShowPageByName(spec[0]);
                    if (spec.Length == 2 && FindName(spec[1]) is System.Windows.Controls.Primitives.ToggleButton tab) tab.IsChecked = true;
                    await Task.Delay(p == "PageHome" ? 800 : 6000);   // списки программ догружаются в фоне
                    // для разбора: Windows может не дать окну за экраном нужную ширину, тогда меню свернётся само
                    File.AppendAllText(Path.Combine(dir, "shots.txt"), $"{p}-{w}: окно {ActualWidth:0}×{ActualHeight:0}, меню {(_sideShown ? "раскрыто" : "свёрнуто")} ({NavFitState()}), масштаб {_uiScale:0.00}\n");
                    await SaveShotAsync(dir, $"{p}-{w}", w, h);
                }
            }
        }
        catch (Exception ex) { try { File.WriteAllText(Path.Combine(ShotDir ?? ".", "shot-error.txt"), ex.ToString()); } catch { } }
        finally { App.ForceExit = true; Application.Current.Shutdown(); }
    }

    /// <summary>Раскладывает содержимое ровно под нужный размер и сохраняет PNG (окно может не дать стать шире экрана).</summary>
    private async Task SaveShotAsync(string dir, string name, int w, int h)
    {
        var root = (FrameworkElement)Content;
        UpdateHubIndicator(animate: false);
        UpdateSubNavIndicator(animate: false);
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        root.UpdateLayout();
        await Task.Delay(300);
        UpdateHubIndicator(animate: false);
        UpdateSubNavIndicator(animate: false);
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Background is SolidColorBrush sb && sb.Color.A > 0 ? sb : B("Bg"), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(dir, name + ".png"));
        enc.Save(fs);
    }

    /// <summary>
    /// Служебный снимок нижней строки в активном состоянии (--shot папка statusdemo).
    /// Ничего не устанавливает и не меняет: рисует те же элементы, что и настоящая очередь.
    /// </summary>
    private async Task RunStatusDemoAsync()
    {
        if (ShotDir == null) return;
        string dir = ShotDir;

        QueueStart("Установка", new[] { "Discord", "7-Zip", "Visual C++ 2015–2022", "DirectX", "Java Runtime" });
        _q![0].State = QState.Done;
        _q[1].State = QState.Done;
        _q[2].State = QState.Now;
        _qStepSamples = 2;
        _qAvgStepSeconds = 42;
        _qStepStartedUtc = DateTime.UtcNow.AddSeconds(-20);
        SetBusy(true, "Устанавливаю отмеченные программы…");
        RenderInstAll();
        await Task.Delay(500);
        var shotRoot = (FrameworkElement)Content;
        foreach (int w in new[] { 680, 860, 1366, 1920 })
        {
            int h = w <= 860 ? 600 : w == 1920 ? 1080 : 768;
            Width = w; Height = h;
            // 680 меньше минимальной ширины окна: фиксируем корень вручную, чтобы проверить компактную строку.
            shotRoot.Width = w == 680 ? w : double.NaN;
            shotRoot.Height = w == 680 ? h : double.NaN;
            await SaveShotAsync(dir, $"Status-queue-{w}", w, h);
        }

        // Список очереди — отдельное всплывающее окно, поэтому снимаем его содержимое напрямую.
        InstPop.IsOpen = true;
        RenderInstPop();
        await Task.Delay(300);
        if (InstPopCard.ActualWidth > 0 && InstPopCard.ActualHeight > 0)
        {
            int pw = (int)Math.Ceiling(InstPopCard.ActualWidth), ph = (int)Math.Ceiling(InstPopCard.ActualHeight);
            var popupBitmap = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
            popupBitmap.Render(InstPopCard);
            var popupEncoder = new PngBitmapEncoder();
            popupEncoder.Frames.Add(BitmapFrame.Create(popupBitmap));
            using var popupStream = File.Create(Path.Combine(dir, "Status-queue-popup.png"));
            popupEncoder.Save(popupStream);
        }
        InstPop.IsOpen = false;

        // Пока нет ни одного замера, полоса бегущая и не показывает выдуманный процент.
        _qStartedUtc = DateTime.UtcNow.AddSeconds(-10);
        _qAvgStepSeconds = null;
        _qStepSamples = 0;
        RenderInstAll();
        await Task.Delay(350);
        await SaveShotAsync(dir, "Status-queue-estimating-1366", 1366, 768);

        // Итог с ошибкой: зелёная заливка сменяется предупреждающей, ETA — понятным итогом.
        _q[0].State = QState.Done; _q[1].State = QState.Fail; _q[2].State = QState.Done;
        _q[3].State = QState.Done; _q[4].State = QState.Done;
        SetBusy(false, "Установка завершена");
        _qRunning = false;
        RenderInstAll();
        await Task.Delay(1000);   // даём плавной полосе дойти до 100 % перед снимком
        Width = 1366; Height = 768;
        await SaveShotAsync(dir, "Status-queue-done-1366", 1366, 768);

        // Обычное фоновое действие без счётчика: бегущая полоса и секундомер.
        _q = null;
        _qRunning = false;
        SetBusy(true, "Проверяю компьютер…");
        await Task.Delay(700);
        await SaveShotAsync(dir, "Status-activity-1366", 1366, 768);

        // Проверка самой анимации: значение должно пройти промежуточные точки, а не прыгнуть сразу.
        SetBusy(false, "Проверка завершена");
        _q = null;
        InstProgressBar.IsIndeterminate = false;
        InstProgressBar.IsActive = true;
        InstProgressBar.GoTo(30, animate: false);
        await Task.Delay(100);
        var animationClock = System.Diagnostics.Stopwatch.StartNew();
        var samples = new List<string> { $"до: {InstProgressBar.Value:0.0}" };
        InstProgressBar.GoTo(80, animate: true);
        foreach (int wait in new[] { 0, 90, 150, 250, 350, 350 })
        {
            if (wait > 0) await Task.Delay(wait);
            samples.Add($"{animationClock.ElapsedMilliseconds} мс: {InstProgressBar.Value:0.0}");
        }
        File.WriteAllText(Path.Combine(dir, "status-animation.txt"), string.Join(Environment.NewLine, samples));
    }

    /// <summary>Saves a sharp HiDPI PNG of the window content at the given logical size and pixel scale.</summary>
    private async Task SaveShotHiDpiAsync(string dir, string name, int w, int h, double scale = 2.0)
    {
        var root = (FrameworkElement)Content;
        UpdateHubIndicator(animate: false);
        UpdateSubNavIndicator(animate: false);
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        root.UpdateLayout();
        await Task.Delay(300);
        UpdateHubIndicator(animate: false);
        UpdateSubNavIndicator(animate: false);
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Background is SolidColorBrush sb && sb.Color.A > 0 ? sb : B("Bg"), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(root) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        int pw = (int)Math.Round(w * scale), ph = (int)Math.Round(h * scale);
        double dpi = 96.0 * scale;
        var rtb = new RenderTargetBitmap(pw, ph, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(dir, name + ".png"));
        enc.Save(fs);
    }

    /// <summary>
    /// Showcase capture preset (--shot dir showcase) for README and banner assets.
    /// Captures home, apps, clean, and tweaks at crisp 2x HiDPI with anonymized in-memory demo state.
    /// Never modifies Windows settings or user files.
    /// </summary>
    private async Task RunShowcaseAsync()
    {
        if (ShotDir == null) return;
        string dir = ShotDir;
        const int w = 1366, h = 768;
        Width = w; Height = h;
        EnsureIdleStatus();
        if (LoadLogo("logo.png") is { } brandLogo)
            SideLogo.Source = brandLogo;

        // 1. Overview (home) with fully anonymized demo state
        ShowPageByName("PageHome");
        await Task.Delay(1200);
        ApplyShowcaseHomeDemo();
        await SaveShotHiDpiAsync(dir, "home", w, h, 2.0);

        // 2. Apps catalog (apps)
        ShowPageByName("PageApps");
        await Task.Delay(4500);
        await SaveShotHiDpiAsync(dir, "apps", w, h, 2.0);

        // 3. Disk cleanup & heavy folders (clean) with populated anonymized demo data
        ShowPageByName("PageClean");
        await Task.Delay(1500);
        ApplyShowcaseCleanDemo();
        await SaveShotHiDpiAsync(dir, "clean", w, h, 2.0);

        // 4. Windows settings (tweaks)
        ShowPageByName("PageTweaks");
        await Task.Delay(1500);
        await SaveShotHiDpiAsync(dir, "tweaks", w, h, 2.0);
    }

    private void ApplyShowcaseHomeDemo()
    {
        if (HomeStateText != null) HomeStateText.Text = "Система в порядке · критичных замечаний нет";
        if (HomeStateDot != null) HomeStateDot.Fill = B("Ok");
        if (HomeTipsInline != null) HomeTipsInline.Text = "Проверка выполнена сегодня · советов нет";
        if (Step1Text != null)
            Step1Text.Text = "AMD Ryzen 5 5600X · 32 ГБ ОЗУ · NVIDIA GeForce RTX 4060 · NVMe SSD · работает 4 ч 12 мин";
        if (QaRecycleSub != null) QaRecycleSub.Text = "1,4 ГБ · очистить";
        if (QaShutdownSub != null) QaShutdownSub.Text = "Выкл";

        // Generic popular open-source updates instead of the developer's real installed apps
        _homeWingetAvailable = true;
        _updLast = new List<Apps.WingetUpdate>
        {
            new("7-Zip 24.08 (x64)", "7zip.7zip", "24.08", "25.01"),
            new("Mozilla Firefox 136.0", "Mozilla.Firefox", "136.0", "137.0"),
            new("Notepad++ 8.7.5", "Notepad++.Notepad++", "8.7.5", "8.7.9"),
            new("VLC media player 3.0.20", "VideoLAN.VLC", "3.0.20", "3.0.21"),
        };
        RenderHomeUpdates();

        // Anonymized drives panel (no real drive sizes or "run as admin" notice)
        if (HomeDisksList != null)
        {
            HomeDisksList.Children.Clear();
            void AddDemoDrive(string label, string freeText, double usedRatio, string statsText, bool last)
            {
                var box = new System.Windows.Controls.StackPanel { Margin = new Thickness(0, 0, 0, last ? 0 : 14) };
                var head = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                var freeTb = new System.Windows.Controls.TextBlock
                {
                    Text = freeText,
                    FontSize = 12,
                    FontFamily = new FontFamily("Consolas, Segoe UI"),
                    Foreground = B("Text"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 0, 0)
                };
                System.Windows.Controls.DockPanel.SetDock(freeTb, System.Windows.Controls.Dock.Right);
                head.Children.Add(freeTb);
                head.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = label,
                    FontSize = 13,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B("Text")
                });
                box.Children.Add(head);

                var barGrid = new System.Windows.Controls.Grid { Height = 6, Margin = new Thickness(0, 0, 0, 6) };
                barGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(usedRatio, GridUnitType.Star) });
                barGrid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1.0 - usedRatio), GridUnitType.Star) });
                var track = new System.Windows.Controls.Border { Background = B("Line"), CornerRadius = new CornerRadius(3) };
                System.Windows.Controls.Grid.SetColumnSpan(track, 2);
                barGrid.Children.Add(track);
                barGrid.Children.Add(new System.Windows.Controls.Border { Background = B("Accent"), CornerRadius = new CornerRadius(3) });
                box.Children.Add(barGrid);

                box.Children.Add(new System.Windows.Controls.TextBlock
                {
                    Text = statsText,
                    FontSize = 11.5,
                    FontFamily = MonoFont,
                    Foreground = B("Sub")
                });
                HomeDisksList.Children.Add(box);
            }
            AddDemoDrive("Диск C: (Система)", "384 ГБ свободно", 0.61, "NVMe SSD 1 ТБ · 36 °C · износ 2%", last: false);
            AddDemoDrive("Диск D: (Игры)", "512 ГБ свободно", 0.49, "NVMe SSD 1 ТБ · 34 °C · износ 1%", last: true);
        }

        // Anonymized status panel
        if (HomeStatusList != null)
        {
            HomeStatusList.Children.Clear();
            void AddRow(string key, string value, Brush? dotBrush = null)
            {
                var grid = new System.Windows.Controls.Grid { Margin = new Thickness(0, 0, 0, 9) };
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var keyTb = new System.Windows.Controls.TextBlock { Text = key, FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 0, 12, 0) };
                System.Windows.Controls.Grid.SetColumn(keyTb, 0);
                grid.Children.Add(keyTb);
                var right = new System.Windows.Controls.DockPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                if (dotBrush != null)
                {
                    var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = dotBrush, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 7, 0) };
                    System.Windows.Controls.DockPanel.SetDock(dot, System.Windows.Controls.Dock.Left);
                    right.Children.Add(dot);
                }
                right.Children.Add(new System.Windows.Controls.TextBlock { Text = value, FontSize = 12, Foreground = B("Text") });
                System.Windows.Controls.Grid.SetColumn(right, 1);
                grid.Children.Add(right);
                HomeStatusList.Children.Add(grid);
            }
            AddRow("Видеокарта", "RTX 4060 · 41 °C");
            AddRow("Драйверы", "В порядке", B("Ok"));
            AddRow("Windows", "Активирована", B("Ok"));
            AddRow("Точка восстановления", "Сегодня", B("Ok"));
        }

        // Anonymized recent actions
        if (HomeRecent != null)
        {
            HomeRecent.Children.Clear();
            foreach (var (what, when) in new[]
            {
                ("Высокая производительность", "Сегодня 10:15"),
                ("Очистка временных файлов", "Сегодня 10:12"),
                ("Отключение фоновой записи игр", "Вчера 21:40"),
                ("Обновление 7-Zip", "Вчера 21:32"),
            })
            {
                var dp = new System.Windows.Controls.DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var whenTb = new System.Windows.Controls.TextBlock { Text = when, FontSize = 11.5, Foreground = B("Sub"), Margin = new Thickness(10, 0, 0, 0) };
                System.Windows.Controls.DockPanel.SetDock(whenTb, System.Windows.Controls.Dock.Right);
                dp.Children.Add(whenTb);
                dp.Children.Add(new System.Windows.Controls.TextBlock { Text = "✓", FontSize = 12, Foreground = B("Ok"), Margin = new Thickness(0, 0, 8, 0) });
                dp.Children.Add(new System.Windows.Controls.TextBlock { Text = what, FontSize = 12, Foreground = B("Text"), TextTrimming = TextTrimming.CharacterEllipsis });
                HomeRecent.Children.Add(dp);
            }
        }
    }

    private void ApplyShowcaseCleanDemo()
    {
        // Populate realistic demo sizes on existing cleanup categories so left panel looks alive
        long mb = 1L << 20;
        long[] demoSizes =
        {
            1840 * mb, 640 * mb, 128 * mb, 95 * mb, 42 * mb, 410 * mb,
            1320 * mb, 280 * mb, 75 * mb, 0, 520 * mb, 190 * mb, 36 * mb
        };
        for (int i = 0; i < _clean.Count; i++)
        {
            var c = _clean[i];
            c.Size = i < demoSizes.Length ? demoSizes[i] : 0;
            SetCleanSize(c);
        }
        HighlightBiggestClean();
        UpdateCleanSummary(allowAnimation: false);

        // Anonymize the top storage bar and drive selector tabs
        if (DiskDriveTabs != null)
        {
            DiskDriveTabs.Children.Clear();
            DiskDriveTabsBox.Visibility = Visibility.Visible;
            foreach (var (label, isChecked) in new[] { ("Диск C: (Система · 1 ТБ)", true), ("Диск D: (Игры · 1 ТБ)", false) })
            {
                DiskDriveTabs.Children.Add(new System.Windows.Controls.RadioButton
                {
                    Style = (Style)FindResource("Seg"),
                    GroupName = "showcaseDrive",
                    Content = label,
                    FontSize = 12,
                    Padding = new Thickness(12, 5, 12, 5),
                    IsChecked = isChecked
                });
            }
        }
        if (DiskFreeValue != null) DiskFreeValue.Text = "384,00 ГБ";
        if (DiskTotalValue != null) DiskTotalValue.Text = "из 1000,00 ГБ";
        ApplyBarShares(0.031, 0, 0.583, 0.002, 0.384, keepVisibleForTransition: false);
        if (DiskBarLegend != null)
        {
            DiskBarLegend.Children.Clear();
            DiskBarLegend.Children.Add(LegendItem(B("Sub"), 0.45, false, "Система / Windows · 31,00 ГБ"));
            DiskBarLegend.Children.Add(LegendItem(B("Accent"), 0.72, false, "Программы и данные · 582,58 ГБ"));
            DiskBarLegend.Children.Add(LegendItem(B("Warn"), 0.90, false, "Можно очистить · 2,42 ГБ"));
            DiskBarLegend.Children.Add(LegendItem(B("Bg"), 1.0, true, "Свободно · 384,00 ГБ"));
        }

        // Populate right panel heavy folders cache with realistic anonymized entries
        const string root = "C:\\";
        long gb = 1L << 30;
        var demoFolders = new List<DiskFolderInfo>
        {
            new(@"C:\Program Files (x86)\Steam", "Steam", 214 * gb),
            new(@"C:\Users\User", "Users\\User", 118 * gb),
            new(@"C:\Games", "Games", 86 * gb),
            new(@"C:\Program Files", "Program Files", 42 * gb),
            new(@"C:\Windows", "Windows", 31 * gb),
            new(@"C:\ProgramData", "ProgramData", 19 * gb),
            new(@"C:\Users\User\Downloads", "Downloads", 14 * gb),
            new(@"C:\Projects", "Projects", 9 * gb),
        };
        _selectedAnalyzeDrive = root;
        _diskAnalyzeCache[root] = demoFolders;
        _diskRootDirectFilesCache[root] = 0;
        RenderDiskAnalyzeResults(root, demoFolders);
    }
}
