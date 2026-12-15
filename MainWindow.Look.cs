// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Настройки → Внешний вид»: выбор темы оформления. Тема перекрашивает палитру и значок (Core/Theme.cs)
/// и включается сразу: окно пересоздаётся в том же процессе (ApplyThemeLive). Перезапуск — только запасной путь.
/// </summary>
public partial class MainWindow
{
    private Theme ActiveTheme => Theme.Get(_activeThemeId ??= (_settingsLoaded ? _settings.Theme : AppSettings.Load().Theme));
    private string? _activeThemeId;

    /// <summary>Значки на выбор (Настройки → Внешний вид): id, название, описание, файл. Первый — базовый, он же у exe.</summary>
    private static readonly (string Id, string Name, string Hint, string File)[] Icons =
    {
        ("smooth", "Плавный", "Сглаженный логотип", "logo.png"),
        ("pixel", "Пиксельный", "Чёткий пиксель-арт", "logo-pixel.png"),
    };

    /// <summary>Выбранный значок; неизвестное значение — базовый.</summary>
    /// Значок рисуется в конструкторе окна раньше, чем загружены настройки (там пока new AppSettings() со значением по умолчанию):
    /// без этой проверки после смены темы новое окно брало плавный значок, хотя выбран пиксельный.
    private string LogoId
    {
        get
        {
            string id = _settingsLoaded ? _settings.Logo : AppSettings.Load().Logo;
            return Icons.Any(i => i.Id == id) ? id : Icons[0].Id;
        }
    }
    private bool _settingsLoaded;

    private static BitmapSource? LoadLogo(string file)
    {
        try { var b = new BitmapImage(new Uri("pack://application:,,,/Assets/" + file)); b.Freeze(); return b; }
        catch { return null; }
    }

    /// <summary>Выбранный значок до перекраски под тему.</summary>
    private BitmapSource? BaseLogo() => LoadLogo(Icons.First(i => i.Id == LogoId).File);

    /// <summary>Значок нужно рисовать самим: тема не базовая или выбран не тот значок, что у exe.</summary>
    private bool CustomLogo => !ActiveTheme.IsBase || LogoId != Icons[0].Id;

    /// <summary>Выбранный значок в цветах темы.</summary>
    private BitmapSource? CurrentLogo()
    {
        var b = BaseLogo();
        return ActiveTheme.IsBase ? b : ActiveTheme.Logo(b);
    }

    /// <summary>Значок в цветах темы: в меню, в «Настройках» и на панели задач.</summary>
    private void ApplyThemeLogo()
    {
        SetLogos();
        BtnLookRestart.Click += (_, _) => RestartMerno();
    }

    private void SetLogos()
    {
        bool custom = CustomLogo;
        var logo = custom ? CurrentLogo() : LoadLogo("logo.png");
        if (logo == null) return;
        SideLogo.Source = logo;
        if (custom) Icon = logo; else Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app.ico"));
    }

    /// <summary>Сменить значок сразу, без перезапуска: меню, «Настройки», панель задач и трей.</summary>
    private void ChooseIcon(string id)
    {
        if (LogoId == id) { SetStatus("Этот значок уже выбран"); return; }
        _settings.Logo = id; _settings.Save();
        try { SetLogos(); } catch (Exception ex) { Log.Skip("Значок: " + ex.Message); }
        try { if (_tray != null) { var (icon, owns) = LoadTrayIcon(); _tray.SetIcon(icon, owns); } } catch (Exception ex) { Log.Skip("Значок трея: " + ex.Message); }
        BuildLook();
        SetStatus($"Значок: {Icons.First(i => i.Id == id).Name.ToLowerInvariant()}");
    }

    /// <summary>Компактный бейдж выбранного варианта («✓ Выбрана» / «✓ Выбран»).</summary>
    private Border SelectedBadge(string label)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = "\uE73E",
            FontFamily = (FontFamily)FindResource("Icons"),
            Foreground = B("Accent"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 1, 4, 0)
        });
        row.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center
        });
        return new Border
        {
            Background = B("AccentSoft"),
            BorderBrush = B("Accent"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(6, 1.5, 6, 1.5),
            VerticalAlignment = VerticalAlignment.Center,
            SnapsToDevicePixels = true,
            Child = row
        };
    }

    /// <summary>Плитки выбора значка под темами с мини-заголовком окна.</summary>
    private void BuildIconChoice()
    {
        LookIcons.Children.Clear();
        string chosen = LogoId;
        foreach (var (id, name, hint, file) in Icons)
        {
            var src = LoadLogo(file);
            if (src != null && !ActiveTheme.IsBase) src = ActiveTheme.Logo(src);

            // Миниатюрная полоска заголовка окна: [значок] Merno  ─ □ ×
            var bar = new Border
            {
                Height = 46,
                CornerRadius = new CornerRadius(6),
                Background = B("Side"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(10, 0, 10, 0),
                SnapsToDevicePixels = true
            };
            var barDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var winBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.45 };
            foreach (var g in new[] { "\uE921", "\uE922", "\uE8BB" })
                winBtns.Children.Add(new TextBlock
                {
                    Text = g,
                    FontFamily = (FontFamily)FindResource("Icons"),
                    FontSize = 8.5,
                    Foreground = B("Sub"),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
            DockPanel.SetDock(winBtns, Dock.Right);
            barDock.Children.Add(winBtns);

            var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var img = new Image { Source = src, Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            brand.Children.Add(img);
            brand.Children.Add(new TextBlock
            {
                Text = "Merno",
                FontFamily = (FontFamily)FindResource("Display"),
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                Margin = new Thickness(9, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            barDock.Children.Add(brand);
            bar.Child = barDock;

            var sp = new StackPanel();
            sp.Children.Add(bar);

            var title = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (id == chosen)
            {
                var badge = SelectedBadge("Выбран");
                DockPanel.SetDock(badge, Dock.Right);
                title.Children.Add(badge);
            }
            title.Children.Add(new TextBlock { Text = name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(title);
            sp.Children.Add(new TextBlock { Text = hint, Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 3, 0, 0) });

            var tile = new Button
            {
                Style = (Style)FindResource("QuickTile"),
                Content = sp,
                Width = 228,
                Margin = new Thickness(0, 0, 14, 12),
                Padding = new Thickness(12),
                VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            if (id == chosen) tile.BorderBrush = B("Accent");
            var cid = id;
            tile.Click += (_, _) => ChooseIcon(cid);
            LookIcons.Children.Add(tile);
        }
    }

    /// <summary>Значок в трее в цветах темы (IntPtr.Zero — тема базовая, берём обычный app.ico).</summary>
    private IntPtr ThemedTrayIcon()
    {
        if (!CustomLogo) return IntPtr.Zero;
        try
        {
            var src = CurrentLogo();
            if (src == null) return IntPtr.Zero;
            return TrayIcon.CreateIconFromBitmap(src, TrayIcon.SmallIconWidth, TrayIcon.SmallIconHeight);
        }
        catch (Exception ex) { Log.Skip("Значок трея в цветах темы: " + ex.Message); return IntPtr.Zero; }
    }

    private void BuildLook()
    {
        LookList.Children.Clear();
        var chosen = _settings?.Theme ?? ActiveTheme.Id;
        var baseLogo = BaseLogo();
        foreach (var t in Theme.All)
        {
            SolidColorBrush P(string hex)
            {
                var c = (Color)ColorConverter.ConvertFromString(hex);
                var b = new SolidColorBrush(t.Map(c));
                b.Freeze();
                return b;
            }

            var cBg = P("#14191B");
            var cSide = P("#0F1314");
            var cPanel = P("#1A2124");
            var cLine = P("#2B3538");
            var cText = P("#E7EDEB");
            var cSub = P("#A8B5B2");
            var cAccent = P("#5CB8A7");
            var cOk = P("#7DC48E");

            // Миниатюра реального интерфейса Merno: верхняя навигация с подчёркиванием + рабочее полотно и правый инспектор
            var mock = new Border
            {
                Height = 114,
                CornerRadius = new CornerRadius(7),
                Background = cBg,
                ClipToBounds = true,
                BorderBrush = cLine,
                BorderThickness = new Thickness(1),
                SnapsToDevicePixels = true
            };
            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(26) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // Верхняя полоска навигации
            var topBar = new Border
            {
                Background = cSide,
                BorderBrush = cLine,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(8, 0, 8, 0),
                SnapsToDevicePixels = true
            };
            var topDock = new DockPanel();
            var searchPill = new Border
            {
                Width = 28,
                Height = 12,
                CornerRadius = new CornerRadius(3),
                Background = cPanel,
                BorderBrush = cLine,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(3, 0, 0, 0)
            };
            searchPill.Child = new Border { Width = 4, Height = 4, CornerRadius = new CornerRadius(2), Background = cSub, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(searchPill, Dock.Right);
            topDock.Children.Add(searchPill);

            var topLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Stretch };
            var logo = new Image { Source = t.Logo(baseLogo), Width = 11, Height = 11, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            topLeft.Children.Add(logo);
            topLeft.Children.Add(new Border { Width = 18, Height = 3.5, CornerRadius = new CornerRadius(1.5), Background = cText, Margin = new Thickness(5, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center });

            // Активная вкладка с 2px акцентным подчёркиванием
            var activeTab = new Grid { Width = 28, VerticalAlignment = VerticalAlignment.Stretch };
            activeTab.Children.Add(new Border { Width = 22, Height = 3, CornerRadius = new CornerRadius(1.5), Background = cText, VerticalAlignment = VerticalAlignment.Center });
            activeTab.Children.Add(new Border { Height = 2, VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(1), Background = cAccent });
            topLeft.Children.Add(activeTab);
            topLeft.Children.Add(new Border { Width = 20, Height = 3, CornerRadius = new CornerRadius(1.5), Background = cSub, Opacity = 0.5, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            topLeft.Children.Add(new Border { Width = 24, Height = 3, CornerRadius = new CornerRadius(1.5), Background = cSub, Opacity = 0.5, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            topDock.Children.Add(topLeft);
            topBar.Child = topDock;
            Grid.SetRow(topBar, 0);
            root.Children.Add(topBar);

            // Разделённое тело: левое полотно + правый инспектор
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });

            var canvas = new StackPanel { Margin = new Thickness(9, 8, 9, 8) };
            canvas.Children.Add(new Border { Height = 5.5, Width = 54, CornerRadius = new CornerRadius(2.5), Background = cText, HorizontalAlignment = HorizontalAlignment.Left });
            canvas.Children.Add(new Border { Height = 3, Width = 84, CornerRadius = new CornerRadius(1.5), Background = cSub, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) });

            // Единая панель с двумя строками через 1px линию
            var table = new Border { Background = cPanel, BorderBrush = cLine, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), SnapsToDevicePixels = true };
            var rows = new StackPanel();

            var row1 = new Border { BorderBrush = cLine, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 5, 6, 5), SnapsToDevicePixels = true };
            var r1Dock = new DockPanel();
            var r1Dot = new Border { Width = 4.5, Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = cAccent, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r1Dot, Dock.Left);
            var r1Btn = new Border { Width = 18, Height = 6, CornerRadius = new CornerRadius(2), Background = cAccent, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r1Btn, Dock.Right);
            r1Dock.Children.Add(r1Dot);
            r1Dock.Children.Add(r1Btn);
            r1Dock.Children.Add(new Border { Height = 3.5, Width = 46, CornerRadius = new CornerRadius(1.5), Background = cText, Opacity = 0.9, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            row1.Child = r1Dock;
            rows.Children.Add(row1);

            var row2 = new Border { Padding = new Thickness(6, 5, 6, 5) };
            var r2Dock = new DockPanel();
            var r2Dot = new Border { Width = 4.5, Height = 4.5, CornerRadius = new CornerRadius(2.25), Background = cOk, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r2Dot, Dock.Left);
            var r2Val = new Border { Width = 14, Height = 3.5, CornerRadius = new CornerRadius(1.5), Background = cOk, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(r2Val, Dock.Right);
            r2Dock.Children.Add(r2Dot);
            r2Dock.Children.Add(r2Val);
            r2Dock.Children.Add(new Border { Height = 3.5, Width = 54, CornerRadius = new CornerRadius(1.5), Background = cText, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
            row2.Child = r2Dock;
            rows.Children.Add(row2);

            table.Child = rows;
            canvas.Children.Add(table);
            body.Children.Add(canvas);

            // Правый инспектор с двумя мини-шкалами
            var rail = new Border
            {
                Background = cSide,
                BorderBrush = cLine,
                BorderThickness = new Thickness(1, 0, 0, 0),
                Padding = new Thickness(7, 8, 7, 8),
                SnapsToDevicePixels = true
            };
            var railStack = new StackPanel();
            railStack.Children.Add(new Border { Height = 2.5, Width = 28, CornerRadius = new CornerRadius(1), Background = cSub, Opacity = 0.65, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) });

            void AddMiniBar(double labelW, double fillW, Brush fillBrush, double topMargin)
            {
                railStack.Children.Add(new Border { Height = 3, Width = labelW, CornerRadius = new CornerRadius(1.5), Background = cText, Opacity = 0.85, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, topMargin, 0, 3) });
                var track = new Border { Height = 4, CornerRadius = new CornerRadius(2), Background = cLine };
                track.Child = new Border { Width = fillW, Height = 4, CornerRadius = new CornerRadius(2), Background = fillBrush, HorizontalAlignment = HorizontalAlignment.Left };
                railStack.Children.Add(track);
            }
            AddMiniBar(36, 40, cAccent, 0);
            AddMiniBar(30, 28, cOk, 6);
            railStack.Children.Add(new Border { Height = 1, Background = cLine, Margin = new Thickness(0, 7, 0, 6), SnapsToDevicePixels = true });
            railStack.Children.Add(new Border { Height = 11, CornerRadius = new CornerRadius(3), Background = cPanel, BorderBrush = cLine, BorderThickness = new Thickness(1) });
            rail.Child = railStack;
            Grid.SetColumn(rail, 1);
            body.Children.Add(rail);

            Grid.SetRow(body, 1);
            root.Children.Add(body);
            mock.Child = root;

            var sp = new StackPanel();
            sp.Children.Add(mock);

            var title = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (t.Id == chosen)
            {
                var badge = SelectedBadge("Выбрана");
                DockPanel.SetDock(badge, Dock.Right);
                title.Children.Add(badge);
            }
            title.Children.Add(new TextBlock { Text = t.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = B("Text"), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(title);
            sp.Children.Add(new TextBlock { Text = Typo.Nbsp(t.Hint), Style = (Style)FindResource("SubText"), FontSize = 12, Margin = new Thickness(0, 4, 0, 0), MinHeight = 32, TextWrapping = TextWrapping.Wrap });

            // 4 аккуратных цветовых образца палитры: Bg, Panel, Accent, Ok
            var swatches = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            foreach (var (brush, tip) in new (Brush, string)[] { (cBg, "Фон"), (cPanel, "Панели"), (cAccent, "Акцент"), (cOk, "Статус") })
                swatches.Children.Add(new Border
                {
                    Width = 12,
                    Height = 12,
                    CornerRadius = new CornerRadius(6),
                    Background = brush,
                    BorderBrush = cLine,
                    BorderThickness = new Thickness(1),
                    Margin = new Thickness(0, 0, 6, 0),
                    ToolTip = tip
                });
            sp.Children.Add(swatches);

            var tile = new Button
            {
                Style = (Style)FindResource("QuickTile"),
                Content = sp,
                Width = 252,
                Margin = new Thickness(0, 0, 14, 14),
                Padding = new Thickness(12),
                VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            if (t.Id == chosen) tile.BorderBrush = B("Accent");
            var id = t.Id;
            tile.Click += (_, _) => ChooseTheme(id);
            LookList.Children.Add(tile);
        }
        LookRestart.Visibility = chosen != ActiveTheme.Id ? Visibility.Visible : Visibility.Collapsed;
        BuildIconChoice();
    }

    private void ChooseTheme(string id)
    {
        if (id == ActiveTheme.Id) { SetStatus("Это текущая тема"); return; }
        if (_busy) { SetStatus("Подождите, Merno ещё занят. Сменить тему можно после завершения текущего действия"); return; }
        // смена темы пересоздаёт окно: новое не знало бы о фоновой установке и не показало бы её ход
        if (BlockedByWinInstall("Смените тему")) return;
        _settings.Theme = id;
        _settings.Save();
        if (!ApplyThemeLive(id))
        {
            // не вышло на ходу — остаётся старый способ: перезапуск
            BuildLook();
            SetStatus($"Тема «{Theme.Get(id).Name}» включится после перезапуска");
        }
    }

    /// <summary>Открыть «Настройки → Внешний вид» сразу после загрузки (новое окно после смены темы).</summary>
    internal bool OpenLookOnStart;
    /// <summary>Окно закрывается из-за смены темы — не спрашивать про трей и не завершать программу.</summary>
    private bool _themeSwap;

    /// <summary>Смена темы без перезапуска: подменяем палитру и пересоздаём окно в том же процессе.
    /// Все цвета в разметке подставляются один раз при создании окна, поэтому старое окно перекрасить нельзя — только создать новое.</summary>
    private bool ApplyThemeLive(string id)
    {
        if (ShotDir != null) return false;
        if (!Theme.Apply(Application.Current, id, live: true)) return false;
        try
        {
            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            var w = new MainWindow { OpenLookOnStart = true, WindowStartupLocation = WindowStartupLocation.Manual };
            if (!bounds.IsEmpty && bounds.Width > 100) { w.Left = bounds.Left; w.Top = bounds.Top; w.Width = bounds.Width; w.Height = bounds.Height; }
            w.WindowState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            Application.Current.MainWindow = w;   // ShutdownMode=OnMainWindowClose: закрытие старого окна не завершит программу
            w.Show();
            Log.Write($"Тема оформления: «{Theme.Get(id).Name}» (без перезапуска)");
            _themeSwap = true;
            Close();
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn("Смена темы на ходу: " + ex.Message);
            Application.Current.MainWindow = this;
            return false;
        }
    }

    /// <summary>Перезапуск Merno: новая копия дождётся, пока закроется эта (Program.cs, --restart &lt;pid&gt;).</summary>
    private void RestartMerno()
    {
        if (_busy) { SetStatus("Подождите, Merno ещё занят"); return; }
        if (BlockedByWinInstall("Перезапустите Merno")) return;
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"--restart {Environment.ProcessId}") { UseShellExecute = true };
            if (App.IsAdmin) psi.Verb = "runas";
            System.Diagnostics.Process.Start(psi);
        }
        catch (Exception ex) { Log.Warn("Перезапуск: " + ex.Message); SetStatus("Не удалось перезапустить. Закройте и откройте Merno сами."); return; }
        App.ForceExit = true;
        Application.Current.Shutdown();
    }
}
