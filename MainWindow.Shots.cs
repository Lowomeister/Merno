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
        if (_animatingPage != null) ResetPageTransition(_animatingPage);
        UpdateHubIndicator(animate: false);
        root.Measure(new Size(w, h));
        root.Arrange(new Rect(0, 0, w, h));
        root.UpdateLayout();
        await Task.Delay(300);
        if (_animatingPage != null) ResetPageTransition(_animatingPage);
        UpdateHubIndicator(animate: false);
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
}
