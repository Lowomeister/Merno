// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// Звук: блок на странице «Драйверы». Выключить и включить устройство можно в любой момент —
// ничего не удаляется, поэтому звук всегда возвращается обратно.
public partial class MainWindow : Window
{
    private List<SoundDevice> _sound = new();

    /// <summary>Выбирает подходящий значок Segoe Fluent Icons для типа звукового устройства.</summary>
    private static string SoundGlyph(SoundDevice d)
    {
        if (d.Video) return "\uE7F4"; // TVMonitor (HDMI / DisplayPort)
        var name = d.Name ?? "";
        if (name.Contains("Head", StringComparison.OrdinalIgnoreCase)
            || name.Contains("USB", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Наушник", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Гарнитур", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Cloud", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Arctis", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AirPods", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase))
            return "\uE7F6"; // Headphone
        return "\uE767"; // Speaker / Volume
    }

    /// <summary>Создаёт квадратную плашку 32×32 со значком устройства.</summary>
    private Border SoundIconBadge(SoundDevice d, bool active)
    {
        return new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(6),
            Background = B("Surface2"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = SoundGlyph(d),
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 14,
                Foreground = active ? B("Accent") : B("Sub"),
                Opacity = active ? 1.0 : 0.6,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
    }

    /// <summary>Блок «Звук» на странице «Драйверы» в стиле Concept A (иконки выходов + hairline-таблица).</summary>
    private async Task<FrameworkElement?> BuildSoundSectionAsync()
    {
        List<SoundDevice> list = new();
        try { await Task.Run(() => list = Sound.List()); }
        catch (Exception ex) { Log.Warn("Звук: " + ex.Message); return null; }
        if (list == null || list.Count == 0) return null;   // звуковых устройств нет — секция не нужна

        _sound = list;
        var root = new StackPanel();

        var head = new DockPanel { Margin = new Thickness(2, 0, 2, 8) };
        var open = new Button
        {
            Content = "Настройки звука Windows",
            Style = (Style)FindResource("GhostCompact"),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Открыть классические настройки звука Windows"
        };
        open.Click += (_, _) => Sh.Open(Sh.Sys32("mmsys.cpl"));   // полный путь: короткое имя Windows искала бы и рядом с Merno
        DockPanel.SetDock(open, Dock.Right);
        head.Children.Add(open);

        head.Children.Add(new TextBlock
        {
            Text = "ЗВУК",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = B("Sub"),
            VerticalAlignment = VerticalAlignment.Center
        });
        root.Children.Add(head);

        var surface = MakeGroupedSurface(out var body);
        foreach (var d in _sound.OrderBy(x => x.Video).ThenBy(x => x.Name))
        {
            // наушники и микрофон на одном устройстве — отдельные галочки, чтобы не выключать всё сразу
            var parts = Sound.Parts(d);
            if (parts.Count > 1) body.Children.Add(SoundPartsRow(d, parts));
            else body.Children.Add(SoundRow(d));
        }
        UpdateGroupDividers(body);
        root.Children.Add(surface);
        return root;
    }

    private Border SoundRow(SoundDevice d)
    {
        var row = new Border { Style = (Style)FindResource("Row"), Padding = new Thickness(12, 9, 14, 9) };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // галочка слева
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });   // иконка типа выхода
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBadge = SoundIconBadge(d, !d.Disabled && d.Present);
        Grid.SetColumn(iconBadge, 1);

        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(sp, 2);
        sp.Children.Add(new TextBlock
        {
            Text = d.Name, FontWeight = FontWeights.SemiBold, FontSize = 14,
            Foreground = B("Text"), TextWrapping = TextWrapping.Wrap
        });
        var sub = new TextBlock
        {
            Text = Sound.Advice(d), FontSize = 12, Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0)
        };
        sp.Children.Add(sub);

        var state = new TextBlock
        {
            FontSize = 12, FontWeight = FontWeights.Medium, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Text = Sound.State(d), Foreground = Paint(d)
        };
        Grid.SetColumn(state, 3);

        var cb = new CheckBox
        {
            Style = (Style)FindResource("Check"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 11, 0),
            IsChecked = !d.Disabled, IsEnabled = d.Present
        };
        Grid.SetColumn(cb, 0);

        void SyncIcon()
        {
            if (iconBadge.Child is TextBlock tb)
            {
                bool active = !d.Disabled && d.Present;
                tb.Foreground = active ? B("Accent") : B("Sub");
                tb.Opacity = active ? 1.0 : 0.6;
            }
        }

        bool guard = false;
        async void Apply()
        {
            bool want = cb.IsChecked == true;
            if (guard || _busy) { guard = true; cb.IsChecked = !d.Disabled; guard = false; return; }
            if (!d.Present) { guard = true; cb.IsChecked = !d.Disabled; guard = false; return; }
            // нельзя оставить компьютер совсем без звука: вернуть его будет нечем
            bool isActive = !d.Disabled && d.Present && (d.Endpoints.Count == 0 || d.Endpoints.Any(Sound.IsActiveEndpoint));
            if (!want && isActive && Sound.EnabledCount(_sound) <= 1)
            {
                guard = true; cb.IsChecked = true; guard = false;
                Warn("Это последнее звуковое устройство.\n\nЕсли его выключить, звука не будет ни в играх, ни в браузере.");
                return;
            }
            guard = true; cb.IsEnabled = false;
            if (!App.IsAdmin)
            {
                var jr = await RunElevatedJobAsync(new ElevatedJob { SoundDevices = new() { new() { Instance = d.Instance, Enabled = want } } },
                    want ? "Включаю звук с правами администратора…" : "Выключаю звук с правами администратора…");
                await RefreshSoundStateAsync(d);
                cb.IsEnabled = d.Present; guard = false;
                if (jr == null || !jr.Ok || !string.IsNullOrEmpty(jr.Message))
                {
                    guard = true; cb.IsChecked = !d.Disabled; guard = false;
                    state.Text = Sound.State(d); state.Foreground = Paint(d); sub.Text = Sound.Advice(d); SyncIcon();
                    if (!string.IsNullOrEmpty(jr?.Message)) SetStatus(jr.Message);
                    else if (jr != null) SetStatus("Не удалось изменить звук.");
                    return;
                }
                guard = true; cb.IsChecked = !d.Disabled; guard = false;
                state.Text = Sound.State(d); state.Foreground = Paint(d); sub.Text = Sound.Advice(d); SyncIcon();
                SetStatus(jr.Reboot ? $"Устройство {(want ? "включится" : "выключится")} после перезагрузки компьютера" : (d.Disabled ? "Звук выключен" : "Звук включён"));
                return;
            }
            (bool Ok, bool Reboot, string? Error) r = (false, false, null);
            await Busy(want ? "Включаю звук…" : "Выключаю звук…", () => r = Sound.SetEnabled(d, want));
            cb.IsEnabled = d.Present; guard = false;
            if (!r.Ok)
            {
                guard = true; cb.IsChecked = !want; guard = false;
                SetStatus(r.Error ?? "Не удалось изменить звук. Попробуйте ещё раз.");
                return;
            }
            d.Disabled = !want; d.Error = false; d.Pending = r.Reboot;
            d.Status = d.Disabled ? "Disabled" : "OK";
            state.Text = Sound.State(d);
            state.Foreground = Paint(d);
            sub.Text = Sound.Advice(d);
            SyncIcon();
            SetStatus(r.Reboot ? $"Устройство {(want ? "включится" : "выключится")} после перезагрузки компьютера"
                               : d.Disabled ? "Устройство выключено" : "Устройство включено");
        }
        cb.Checked += (_, _) => Apply();
        cb.Unchecked += (_, _) => Apply();
        row.Cursor = d.Present ? Cursors.Hand : Cursors.Arrow;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (!d.Present) return;
            if (_busy || _externalJobActive) { SetStatus("Дождитесь завершения текущей задачи"); return; }
            if (e.OriginalSource is FrameworkElement fe && IsInside(fe, cb)) return;
            cb.IsChecked = !cb.IsChecked;
        };

        g.Children.Add(cb); g.Children.Add(iconBadge); g.Children.Add(sp); g.Children.Add(state);
        row.Child = g;
        return row;
    }

    /// <summary>Устройство с несколькими входами и выходами: название и по галочке на каждый («Динамики», «Микрофон»).</summary>
    private Border SoundPartsRow(SoundDevice d, List<AudioEndpoint> parts)
    {
        var row = new Border { Style = (Style)FindResource("RowStatic"), Padding = new Thickness(12, 9, 14, 10) };
        var sp = new StackPanel();
        var top = new DockPanel();
        var iconBadge = SoundIconBadge(d, parts.Any(p => !p.Off));
        DockPanel.SetDock(iconBadge, Dock.Left);
        top.Children.Add(iconBadge);
        var titleBox = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleBox.Children.Add(new TextBlock
        {
            Text = d.Name, FontWeight = FontWeights.SemiBold, FontSize = 14,
            Foreground = B("Text"), TextWrapping = TextWrapping.Wrap
        });
        titleBox.Children.Add(new TextBlock
        {
            Text = d.Error ? Sound.Advice(d) : "Выход и вход можно отключать по отдельности.", FontSize = 12, Foreground = B("Sub"),
            TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0)
        });
        top.Children.Add(titleBox);
        sp.Children.Add(top);
        var partsStack = new StackPanel { Margin = new Thickness(44, 6, 0, 0) };
        foreach (var e in parts) partsStack.Children.Add(SoundPartLine(d, e));
        sp.Children.Add(partsStack);
        row.Child = sp;
        return row;
    }

    private FrameworkElement SoundPartLine(SoundDevice d, AudioEndpoint e)
    {
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0), Background = Brushes.Transparent, Cursor = Cursors.Hand };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var cb = new CheckBox
        {
            Style = (Style)FindResource("Check"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
            IsChecked = !e.Off
        };
        var name = new TextBlock
        {
            Text = Sound.PartName(e) + (e.Capture ? " · запись" : " · звук"), FontSize = 13, Foreground = B("Text"),
            VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(name, 1);
        var state = new TextBlock { FontSize = 13, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(state, 2);
        void Show(AudioEndpoint ep)
        {
            state.Text = ep.Off ? "Отключено" : ep.State == 8 ? "Не подключено" : "Работает";
            state.Foreground = ep.Off || ep.State == 8 ? B("Sub") : B("Ok");
        }
        Show(e);

        bool guard = false;
        void RevertCheck(bool want) { guard = true; cb.IsChecked = !want; guard = false; }
        async Task ApplyCoreAsync(bool want)
        {
            // нельзя оставить компьютер совсем без звука: вернуть его будет нечем
            if (!want && !e.Capture && Sound.IsActiveEndpoint(e) && Sound.OutputsOn(_sound) <= 1)
            {
                RevertCheck(want);
                Warn("Это последний выход звука.\n\nЕсли его отключить, звука не будет ни в играх, ни в браузере.");
                return;
            }
            cb.IsEnabled = false;
            if (!App.IsAdmin)
            {
                var jr = await RunElevatedJobAsync(new ElevatedJob { SoundParts = new() { new() { Instance = d.Instance, Endpoint = e.Id, Capture = e.Capture, Enabled = want } } },
                    want ? "Включаю звук с правами администратора…" : "Отключаю звук с правами администратора…");
                await RefreshSoundStateAsync(d);
                cb.IsEnabled = true;
                var freshPart = d.Endpoints.FirstOrDefault(x => x.Id == e.Id) ?? e;
                guard = true; cb.IsChecked = !freshPart.Off; guard = false;
                Show(freshPart);
                if (jr == null || !jr.Ok || !string.IsNullOrEmpty(jr.Message)) { SetStatus(jr?.Message ?? "Не удалось изменить звук."); return; }
                SetStatus($"{Sound.PartName(freshPart)}: {(freshPart.Off ? "отключено" : "включено")}");
                return;
            }
            (bool Ok, string? Error) r = (false, null);
            await Busy(want ? "Включаю…" : "Отключаю…", () => r = Sound.SetPart(d, e, want));
            cb.IsEnabled = true;
            var fresh = d.Endpoints.FirstOrDefault(x => x.Id == e.Id) ?? e;
            guard = true; cb.IsChecked = !fresh.Off; guard = false;
            Show(fresh);
            if (!r.Ok) { SetStatus(r.Error ?? "Не удалось изменить звук. Попробуйте ещё раз."); return; }
            SetStatus($"{Sound.PartName(fresh)}: {(want ? "включено" : "отключено")}");
        }
        void Apply()
        {
            if (guard) return;
            bool want = cb.IsChecked == true;
            if (_busy || _externalJobActive)
            {
                EnqueueOrRun(
                    $"{(want ? "Включить" : "Отключить")} {Sound.PartName(e)}",
                    () => ApplyCoreAsync(want),
                    $"sound:{d.Instance}:{e.Id}:{want}",
                    onCancel: () => RevertCheck(want));
                return;
            }
            Fire(() => ApplyCoreAsync(want), "Звук");
        }
        cb.Checked += (_, _) => Apply();
        cb.Unchecked += (_, _) => Apply();
        g.MouseLeftButtonUp += (_, ev) =>
        {
            if (ev.OriginalSource is FrameworkElement fe && IsInside(fe, cb)) return;
            cb.IsChecked = !cb.IsChecked;
        };
        g.Children.Add(cb); g.Children.Add(name); g.Children.Add(state);
        return g;
    }

    /// <summary>Re-reads Sound.List() after an elevated change so the UI and _sound cache reflect actual Windows state.</summary>
    private async Task RefreshSoundStateAsync(SoundDevice target)
    {
        try
        {
            var freshList = await Task.Run(Sound.List);
            if (freshList == null || freshList.Count == 0) return;
            foreach (var existing in _sound)
            {
                var match = freshList.FirstOrDefault(x => string.Equals(x.Instance, existing.Instance, StringComparison.OrdinalIgnoreCase));
                if (match != null) Sound.Refresh(existing, match);
            }
            var targetMatch = freshList.FirstOrDefault(x => string.Equals(x.Instance, target.Instance, StringComparison.OrdinalIgnoreCase));
            if (targetMatch != null) Sound.Refresh(target, targetMatch);
        }
        catch (Exception ex) { Log.Warn("Звук, обновление состояния: " + ex.Message); }
    }

    Brush Paint(SoundDevice d) => !d.Present ? B("Sub") : d.Pending ? B("Warn") : d.Disabled ? B("Sub") : d.Error ? B("Warn") : B("Ok");
}
