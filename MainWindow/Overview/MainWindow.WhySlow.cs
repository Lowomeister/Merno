// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Merno.Core;

namespace Merno;

// "Почему тормозит" — честная диагностика на «Обзоре» (только чтение, без фейковой очистки ОЗУ).
public partial class MainWindow
{
    private WhySlowReport? _lastWhySlow;
    private bool _whySlowRunning;

    private void InitWhySlow()
    {
        if (BtnWhySlow == null) return;
        BtnWhySlow.Click += (_, _) => Fire(() => RunWhySlowAsync(), "Почему тормозит");
        if (BtnWhySlowRefresh != null)
            BtnWhySlowRefresh.Click += (_, _) => Fire(() => RunWhySlowAsync(), "Почему тормозит");

        if (HomeStatusHeader != null)
        {
            HomeStatusHeader.SizeChanged += (_, e) => UpdateWhySlowButtonVisibility(e.NewSize.Width);
            UpdateWhySlowButtonVisibility(HomeStatusHeader.ActualWidth);
        }

        if (WhySlowCard != null)
        {
            WhySlowCard.SizeChanged += (_, e) => UpdateWhySlowGridColumns(e.NewSize.Width);
            UpdateWhySlowGridColumns(WhySlowCard.ActualWidth);
        }
    }

    private void UpdateWhySlowButtonVisibility(double headerWidth)
    {
        if (BtnWhySlow == null) return;
        if (headerWidth <= 0) return;
        BtnWhySlow.Visibility = headerWidth < 560 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void UpdateWhySlowGridColumns(double cardWidth)
    {
        if (WhySlowGrid == null || cardWidth <= 0) return;
        WhySlowGrid.Columns = cardWidth < 620 ? 1 : 3;
    }

    private async Task RunWhySlowAsync(IReadOnlyList<StartupItem>? preloadedStartup = null)
    {
        if (_whySlowRunning) return;
        _whySlowRunning = true;
        if (BtnWhySlow != null) BtnWhySlow.IsEnabled = false;
        if (BtnWhySlowRefresh != null) BtnWhySlowRefresh.IsEnabled = false;
        try
        {
            SetStatus("Проверяю память, процессор, диск и автозагрузку…", detectError: false);
            var settings = _settings;
            var report = await Task.Run(() => WhySlow.Collect(preloadedStartup, item => AdvicePolicy.StartupIgnored(settings, item)));
            ApplyWhySlowReport(report);
            SetStatus($"Диагностика завершена: {report.OverallHeadline.ToLowerInvariant()}", detectError: false);
        }
        catch (Exception ex)
        {
            Log.Warn("Почему тормозит: " + ex.Message);
            SetStatus("Не удалось собрать данные диагностики.");
        }
        finally
        {
            _whySlowRunning = false;
            if (BtnWhySlow != null) BtnWhySlow.IsEnabled = true;
            if (BtnWhySlowRefresh != null) BtnWhySlowRefresh.IsEnabled = true;
        }
    }

    private void ApplyWhySlowReport(WhySlowReport report)
    {
        _lastWhySlow = report;
        if (WhySlowCard == null || WhySlowHeader == null || WhySlowGrid == null) return;

        WhySlowHeader.Visibility = Visibility.Visible;
        WhySlowCard.Visibility = Visibility.Visible;

        string sevBrush = report.OverallSeverity switch
        {
            WhySlowSeverity.Bad => "Bad",
            WhySlowSeverity.Warn => "Warn",
            WhySlowSeverity.Info => "Accent",
            _ => "Ok"
        };

        WhySlowDot.Fill = B(sevBrush);
        WhySlowVerdict.Text = report.OverallHeadline;
        WhySlowDetails.Text = Typo.Nbsp(report.OverallDetails);
        WhySlowTime.Text = $"замер в {report.CollectedAt:HH:mm:ss}";

        WhySlowColRam.Children.Clear();
        WhySlowColLoad.Children.Clear();
        WhySlowColDisk.Children.Clear();

        BuildWhySlowRamColumn(WhySlowColRam, report);
        BuildWhySlowLoadColumn(WhySlowColLoad, report);
        BuildWhySlowDiskStartupColumn(WhySlowColDisk, report);

        UpdateWhySlowGridColumns(WhySlowCard.ActualWidth);
    }

    private void BuildWhySlowRamColumn(StackPanel host, WhySlowReport r)
    {
        var mem = r.Memory;
        string statusBrush = r.MemoryStatus switch
        {
            WhySlowMemoryStatus.Low => "Bad",
            WhySlowMemoryStatus.Tight => "Warn",
            _ => "Ok"
        };

        host.Children.Add(MakeWhySlowSectionHeader("ПАМЯТЬ (ОЗУ)", r.MemoryVerdictLabel, statusBrush));

        if (mem.IsValid)
        {
            host.Children.Add(new TextBlock
            {
                Text = $"Занято {Sh.Size(mem.UsedPhysicalBytes)} из {Sh.Size(mem.TotalPhysicalBytes)} ({mem.LoadPercent}\u00A0%)",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = B("Text"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });

            string commitPart = mem.CommitLimitBytes > 0
                ? $" · выделено {Sh.Size(mem.CommitTotalBytes)} / {Sh.Size(mem.CommitLimitBytes)}"
                : "";
            host.Children.Add(new TextBlock
            {
                Text = $"Доступно {Sh.Size(mem.AvailablePhysicalBytes)}{commitPart}",
                FontSize = 11.5,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            if (!string.IsNullOrEmpty(r.CacheReassuranceNote))
            {
                host.Children.Add(new TextBlock
                {
                    Text = Typo.Nbsp(r.CacheReassuranceNote),
                    FontSize = 11.5,
                    Foreground = B("Ok"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 4, 0, 0)
                });
            }
        }
        else
        {
            host.Children.Add(new TextBlock { Text = "Нет данных о памяти.", FontSize = 12, Foreground = B("Sub"), Margin = new Thickness(0, 4, 0, 0) });
        }

        host.Children.Add(MakeWhySlowSubLabel("Топ по памяти"));
        if (r.TopRam.Count == 0)
        {
            host.Children.Add(MakeWhySlowEmptyLine("Процессы не определены"));
        }
        else
        {
            foreach (var p in r.TopRam)
                host.Children.Add(MakeWhySlowMetricRow(FormatProcessLabel(p), Sh.Size(p.RamBytes)));
        }
    }

    private void BuildWhySlowLoadColumn(StackPanel host, WhySlowReport r)
    {
        host.Children.Add(MakeWhySlowSectionHeader("НАГРУЗКА СЕЙЧАС", null, "Sub"));

        host.Children.Add(MakeWhySlowSubLabel("Процессор (все ядра)"));
        if (r.TopCpu.Count == 0)
        {
            host.Children.Add(MakeWhySlowEmptyLine("Заметной нагрузки на CPU нет"));
        }
        else
        {
            foreach (var p in r.TopCpu)
                host.Children.Add(MakeWhySlowMetricRow(FormatProcessLabel(p), $"{p.CpuPercent:0.#}\u00A0%"));
        }

        host.Children.Add(MakeWhySlowSubLabel("Диск (чтение + запись)"));
        if (r.TopDisk.Count == 0)
        {
            host.Children.Add(MakeWhySlowEmptyLine("Заметной нагрузки на диск нет"));
        }
        else
        {
            foreach (var p in r.TopDisk)
                host.Children.Add(MakeWhySlowMetricRow(FormatProcessLabel(p), $"{p.DiskMbPerSec:0.#}\u00A0МБ/с"));
        }
    }

    private void BuildWhySlowDiskStartupColumn(StackPanel host, WhySlowReport r)
    {
        var d = r.Disk;
        string diskTag = d.MediaType;
        string diskBrush = d.IsLowSpace || d.IsHdd ? "Warn" : "Ok";
        host.Children.Add(MakeWhySlowSectionHeader("СИСТЕМНЫЙ ДИСК", diskTag, diskBrush));

        if (d.TotalBytes > 0)
        {
            host.Children.Add(new TextBlock
            {
                Text = $"Диск {d.DriveLabel} — свободно {Sh.Size(d.FreeBytes)} из {Sh.Size(d.TotalBytes)} ({d.FreePercent:0.#}\u00A0%)",
                FontSize = 12,
                Foreground = d.IsLowSpace ? B("Warn") : B("Text"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            });
            if (d.IsLowSpace)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "Мало свободного места — освободите место в разделе «Диск».",
                    FontSize = 11.5,
                    Foreground = B("Warn"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
            else if (d.IsHdd)
            {
                host.Children.Add(new TextBlock
                {
                    Text = "HDD заметно медленнее SSD при запуске Windows и программ.",
                    FontSize = 11.5,
                    Foreground = B("Warn"),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 0)
                });
            }
        }
        else
        {
            host.Children.Add(MakeWhySlowEmptyLine("Нет данных о системном диске"));
        }

        var st = r.Startup;
        string stTag = st.IsTooMany ? "многовато" : "в норме";
        string stBrush = st.IsTooMany ? "Warn" : "Ok";
        var stHead = MakeWhySlowSectionHeader("АВТОЗАГРУЗКА", stTag, stBrush);
        stHead.Margin = new Thickness(0, 12, 0, 0);
        host.Children.Add(stHead);

        host.Children.Add(new TextBlock
        {
            Text = st.IgnoredCount > 0
                ? $"Включено {st.EnabledCount} из {st.TotalCount} (нужных: {st.IgnoredCount})"
                : $"Включено {st.EnabledCount} из {st.TotalCount}",
            FontSize = 12,
            Foreground = B("Text"),
            Margin = new Thickness(0, 4, 0, 0)
        });

        if (st.NotableNames.Count > 0)
        {
            host.Children.Add(new TextBlock
            {
                Text = "Заметные: " + string.Join(", ", st.NotableNames.Take(5)),
                FontSize = 11.5,
                Foreground = B("Sub"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });
        }

        var openStartup = new Button
        {
            Content = "Открыть автозагрузку →",
            Style = (Style)FindResource("Link"),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 6, 0, 0)
        };
        openStartup.Click += (_, _) => ShowPageByName("PageStartup");
        host.Children.Add(openStartup);
    }

    private DockPanel MakeWhySlowSectionHeader(string title, string? badgeText, string badgeBrush)
    {
        var dp = new DockPanel();
        if (!string.IsNullOrEmpty(badgeText))
        {
            var pill = new Border
            {
                Background = B("Side"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 1),
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = B(badgeBrush)
                }
            };
            DockPanel.SetDock(pill, Dock.Right);
            dp.Children.Add(pill);
        }
        dp.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        });
        return dp;
    }

    private TextBlock MakeWhySlowSubLabel(string text) => new()
    {
        Text = text,
        FontSize = 11,
        FontWeight = FontWeights.SemiBold,
        Foreground = B("Sub"),
        Margin = new Thickness(0, 8, 0, 3)
    };

    private TextBlock MakeWhySlowEmptyLine(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        Foreground = B("Sub"),
        Opacity = 0.8,
        TextWrapping = TextWrapping.Wrap
    };

    private Grid MakeWhySlowMetricRow(string label, string value)
    {
        var g = new Grid { Margin = new Thickness(0, 1.5, 0, 1.5) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new TextBlock
        {
            Text = label,
            FontSize = 12,
            Foreground = B("Text"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = label
        };
        Grid.SetColumn(left, 0);

        var right = new TextBlock
        {
            Text = value,
            FontFamily = MonoFont,
            FontSize = 11.5,
            Foreground = B("Sub"),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right
        };
        Grid.SetColumn(right, 1);

        g.Children.Add(left);
        g.Children.Add(right);
        return g;
    }

    private static string FormatProcessLabel(WhySlowProcessEntry p) =>
        p.ProcessCount > 1 ? $"{p.Name} ({p.ProcessCount})" : p.Name;
}
