// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using Merno.Core;

namespace Merno;

// Раздел «Умный аудит»: read-only проверка диска, корзины, локальных нейросетей, автозагрузки из Загрузок, PATH и остатков SDK.
public partial class MainWindow
{
    private CancellationTokenSource? _smartAuditCts;
    private SmartAuditReport? _smartAuditReport;
    private SmartAuditApplyResult? _smartAuditLastResult;
    private bool _smartAuditFirstScanStarted;
    private bool _smartAuditScanning;
    private bool _smartAuditApplying;
    private bool _smartAuditCloseHooked;
    private bool _smartAuditBulkSelecting;
    private readonly List<(SmartAuditItem Item, CheckBox Box)> _smartAuditCheckBoxes = new();

    private void OnSmartAuditVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!_smartAuditCloseHooked)
        {
            _smartAuditCloseHooked = true;
            Closed += (_, _) => CancelSmartAuditWork();
        }

        if (PageSmartAudit.IsVisible)
        {
            if (!_smartAuditFirstScanStarted && !_smartAuditScanning && !_smartAuditApplying)
            {
                _smartAuditFirstScanStarted = true;
                StartSmartAuditScan();
            }
            else if (_smartAuditReport != null && SmartAuditList.Children.Count == 0)
            {
                RenderSmartAudit();
            }
        }
        else
        {
            if (_smartAuditScanning)
                CancelSmartAuditWork();
        }
    }

    private void OnSmartAuditScanClick(object sender, RoutedEventArgs e)
    {
        if (_smartAuditApplying) return;
        _smartAuditFirstScanStarted = true;
        StartSmartAuditScan();
    }

    private void OnSmartAuditSelectAllClick(object sender, RoutedEventArgs e)
    {
        if (_smartAuditScanning || _smartAuditApplying || _smartAuditReport == null) return;

        var selectable = _smartAuditReport.Items
            .Where(i => !i.RequiresAdmin && !i.IsProtected)
            .ToList();
        if (selectable.Count == 0) return;

        bool selectAll = selectable.Any(i => !i.IsSelected);
        _smartAuditBulkSelecting = true;
        try
        {
            foreach (var item in selectable)
                item.IsSelected = selectAll;

            foreach (var (item, box) in _smartAuditCheckBoxes)
            {
                if (!item.RequiresAdmin && !item.IsProtected)
                    box.IsChecked = selectAll;
            }
        }
        finally
        {
            _smartAuditBulkSelecting = false;
        }

        UpdateSmartAuditButtons();
    }

    private void OnSmartAuditApplyClick(object sender, RoutedEventArgs e)
    {
        if (_smartAuditScanning || _smartAuditApplying || _smartAuditReport == null) return;

        var selected = _smartAuditReport.Items
            .Where(i => i.IsSelected && !i.RequiresAdmin && !i.IsProtected)
            .ToList();
        if (selected.Count == 0)
        {
            SetStatus("Отметьте хотя бы один пункт для выполнения");
            return;
        }

        var missingTarget = selected.FirstOrDefault(i =>
            i.Category == SmartAuditCategory.SsdPressure &&
            i.ActionKind != SmartAuditActionKind.DeleteToRecycleBin &&
            string.IsNullOrWhiteSpace(i.TargetPath));
        if (missingTarget != null)
        {
            SetStatus($"Выберите папку назначения для «{missingTarget.Title}» или переключите действие на «В Корзину»");
            return;
        }

        var lines = new List<string>
        {
            $"Будут выполнены выбранные действия ({selected.Count}):",
            ""
        };
        foreach (var item in selected.Take(12))
        {
            string line = "• " + item.Title;
            if (item.ActionKind == SmartAuditActionKind.DeleteToRecycleBin)
                line += " → в Корзину";
            else if (!string.IsNullOrWhiteSpace(item.TargetPath))
                line += $" → {item.TargetPath}";
            lines.Add(line);
        }
        if (selected.Count > 12)
            lines.Add($"• и ещё {selected.Count - 12}");

        lines.Add("");
        bool hasEmptyRb = selected.Any(i => i.Category == SmartAuditCategory.RecycleBin);
        bool hasSendToRb = selected.Any(i => i.ActionKind == SmartAuditActionKind.DeleteToRecycleBin);
        bool hasRbWarning = selected.Any(i =>
            i.ActionKind == SmartAuditActionKind.DeleteToRecycleBin &&
            !string.IsNullOrWhiteSpace(i.RecycleBinWarning));

        if (hasEmptyRb && hasSendToRb)
            lines.Add("Порядок выполнения: сначала будет очищена текущая корзина, затем отмеченные файлы и папки отправятся в Корзину (их можно будет восстановить).");
        else if (hasSendToRb)
            lines.Add("Отмеченные для удаления объекты отправятся в Корзину (их можно восстановить). Файлы больше лимита Корзины не удаляются безвозвратно.");

        if (hasRbWarning)
            lines.Add("Внимание: часть выбранных объектов превышает лимит Корзины или Корзина на диске отключена — Windows отклонит их отправку и сохранит на месте.");

        if (selected.Any(i => i.Category == SmartAuditCategory.WslDockerVhdx))
            lines.Add("Внимание: перед сжатием виртуальных дисков выполнится «wsl --shutdown» — все активные дистрибутивы WSL и контейнеры Docker будут остановлены. Рекомендуется заранее закрыть Docker Desktop.");

        if (selected.Any(i => i.Category == SmartAuditCategory.DevCaches))
            lines.Add("Удалённые кэши инструментов разработки (npm, pip, NuGet, Cargo, Gradle, uv, pnpm) не возвращаются через «Откат изменений», но автоматически скачаются заново при следующей сборке.");

        if (selected.Any(i => i.Category == SmartAuditCategory.LocalAiModels))
            lines.Add("Удалённые файлы моделей и кэши нейросетей не возвращаются через «Откат изменений» — при необходимости их можно скачать заново.");
        if (selected.Any(i => i.Category == SmartAuditCategory.DriverLeftovers))
        {
            lines.Add("Неактивные пакеты драйверов удаляются точечно через pnputil (/delete-driver <oemX.inf> /uninstall), без использования UninstallString. Активные драйверы защищены и не затрагиваются.");
            var protectedDrivers = _smartAuditReport.Items
                .Where(i => i.Category == SmartAuditCategory.DriverLeftovers && i.IsProtected)
                .Take(4)
                .Select(i => !string.IsNullOrEmpty(i.DriverInf) ? $"{i.Title} ({i.DriverInf})" : i.Title)
                .ToList();
            if (protectedDrivers.Count > 0)
                lines.Add("Останутся активными: " + string.Join(", ", protectedDrivers));
        }
        if (selected.Any(i => i.Category is SmartAuditCategory.PathHygiene
            or SmartAuditCategory.StartupFromDownloads
            or SmartAuditCategory.BrokenStartupAndTasks
            or SmartAuditCategory.BrokenServices))
        {
            lines.Add("Перед изменением автозагрузки, задач планировщика, служб, PATH и переменных среды Merno сохраняет резервную копию для раздела «Откат изменений».");
        }

        bool confirmed = MernoDialog(
            string.Join("\n", lines),
            "Выполнить выбранные действия?",
            "Выполнить",
            "Отмена",
            safe: true,
            accent: B("Accent"));
        if (!confirmed) return;

        StartSmartAuditApply(_smartAuditReport, selected);
    }

    private void CancelSmartAuditWork()
    {
        var cts = _smartAuditCts;
        _smartAuditCts = null;
        if (cts == null) return;
        try { cts.Cancel(); } catch { }
        try { cts.Dispose(); } catch { }
        _smartAuditScanning = false;
    }

    private void StartSmartAuditScan()
    {
        CancelSmartAuditWork();
        var cts = new CancellationTokenSource();
        _smartAuditCts = cts;
        _smartAuditScanning = true;
        _smartAuditLastResult = null;
        UpdateSmartAuditButtons();
        SmartAuditSub.Text = "Проверяю диски, перезагрузку, Загрузки, WSL2/Docker, кэши, автозагрузку, службы, PATH и драйверы";
        RenderSmartAuditLoading("Выполняю безопасную проверку без изменений в системе.");

        Fire(async () =>
        {
            try
            {
                var report = await Task.Run(() => SmartAudit.Scan(cts.Token), cts.Token);
                if (cts.IsCancellationRequested || _smartAuditCts != cts) return;
                _smartAuditReport = report;
                RenderSmartAudit();
            }
            catch (OperationCanceledException)
            {
                if (_smartAuditCts == cts)
                    SmartAuditSub.Text = "Проверка отменена";
            }
            catch (Exception ex)
            {
                if (_smartAuditCts == cts)
                {
                    Log.Error(ex);
                    SmartAuditSub.Text = "Не удалось завершить проверку";
                    RenderSmartAuditMessage(ForPerson(ex, "Ошибка при проверке. Подробности записаны в журнал."), isError: true);
                }
            }
            finally
            {
                if (_smartAuditCts == cts)
                {
                    _smartAuditScanning = false;
                    _smartAuditCts = null;
                    UpdateSmartAuditButtons();
                }
                cts.Dispose();
            }
        }, "Умный аудит");
    }

    private void StartSmartAuditApply(SmartAuditReport beforeReport, IReadOnlyList<SmartAuditItem> selected)
    {
        CancelSmartAuditWork();
        var cts = new CancellationTokenSource();
        _smartAuditCts = cts;
        _smartAuditApplying = true;
        UpdateSmartAuditButtons();
        SmartAuditSub.Text = $"Выполняю выбранные действия ({selected.Count})";

        Fire(async () =>
        {
            try
            {
                var result = await Task.Run(() => SmartAudit.Apply(beforeReport, selected, cts.Token), cts.Token);
                _smartAuditLastResult = result;

                // Повторная read-only проверка, чтобы список отражал фактическое состояние после правок.
                var refreshed = await Task.Run(() => SmartAudit.Scan(cts.Token), cts.Token);
                _smartAuditReport = refreshed;
                RenderSmartAudit();
                SetStatus($"Умный аудит: выполнено {result.AppliedCount}, ошибок {result.FailedCount}");
            }
            catch (OperationCanceledException)
            {
                SmartAuditSub.Text = "Выполнение отменено";
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                SmartAuditSub.Text = "Не удалось выполнить выбранные действия";
                SetError(ForPerson(ex, "Ошибка при выполнении умного аудита"));
            }
            finally
            {
                if (_smartAuditCts == cts)
                {
                    _smartAuditApplying = false;
                    _smartAuditCts = null;
                    UpdateSmartAuditButtons();
                }
                cts.Dispose();
            }
        }, "Применение умного аудита");
    }

    private void UpdateSmartAuditButtons()
    {
        bool busy = _smartAuditScanning || _smartAuditApplying;
        if (BtnSmartAuditScan != null)
            BtnSmartAuditScan.IsEnabled = !busy;

        int selectableCount = _smartAuditReport?.Items.Count(i => !i.RequiresAdmin && !i.IsProtected) ?? 0;
        int selectedCount = _smartAuditReport?.Items.Count(i => i.IsSelected && !i.RequiresAdmin && !i.IsProtected) ?? 0;

        if (BtnSmartAuditSelectAll != null)
        {
            BtnSmartAuditSelectAll.IsEnabled = !busy && selectableCount > 0;
            BtnSmartAuditSelectAll.Content = selectableCount > 0 && selectedCount == selectableCount
                ? "Снять выбор"
                : "Выбрать всё";
        }

        if (BtnSmartAuditApply != null)
        {
            BtnSmartAuditApply.IsEnabled = !busy && selectedCount > 0;
            BtnSmartAuditApply.Content = selectedCount > 0 ? $"Выполнить выбранное ({selectedCount})" : "Выполнить выбранное";
        }
    }

    private void RenderSmartAuditLoading(string text)
    {
        _smartAuditCheckBoxes.Clear();
        SmartAuditList.Children.Clear();
        var card = new Border
        {
            Style = (Style)FindResource("CardBorder"),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new TextBlock
            {
                Text = text,
                Style = (Style)FindResource("SubText"),
                TextWrapping = TextWrapping.Wrap
            }
        };
        SmartAuditList.Children.Add(card);
    }

    private void RenderSmartAuditMessage(string text, bool isError)
    {
        _smartAuditCheckBoxes.Clear();
        SmartAuditList.Children.Clear();
        var card = new Border
        {
            Style = (Style)FindResource("CardBorder"),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 12),
            Child = new TextBlock
            {
                Text = text,
                Foreground = B(isError ? "Bad" : "Sub"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            }
        };
        SmartAuditList.Children.Add(card);
    }

    private void RenderSmartAudit()
    {
        _smartAuditCheckBoxes.Clear();
        SmartAuditList.Children.Clear();
        if (_smartAuditLastResult != null)
            SmartAuditList.Children.Add(BuildSmartAuditSummaryCard(_smartAuditLastResult));

        var report = _smartAuditReport;
        if (report == null)
        {
            UpdateSmartAuditButtons();
            return;
        }

        if (report.Drives.Count > 0)
            SmartAuditList.Children.Add(BuildSmartAuditDrivesCard(report));

        bool hasPendingReboot = report.PendingRebootReasons.Count > 0;
        if (hasPendingReboot)
            SmartAuditList.Children.Add(BuildPendingRebootBannerCard(report.PendingRebootReasons));

        var offloadItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.SsdPressure)
            .ToList();
        var recycleItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.RecycleBin)
            .ToList();
        var downloadsInstallerItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.DownloadsInstallers)
            .ToList();
        var wslVhdxItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.WslDockerVhdx)
            .ToList();
        var devCacheItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.DevCaches)
            .ToList();
        var localAiItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.LocalAiModels)
            .ToList();
        var startupItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.StartupFromDownloads)
            .ToList();
        var brokenStartupItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.BrokenStartupAndTasks)
            .ToList();
        var brokenServiceItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.BrokenServices)
            .ToList();
        var devItems = report.Items
            .Where(i => i.Category is SmartAuditCategory.PathHygiene or SmartAuditCategory.SdkLeftovers)
            .ToList();
        var driverItems = report.Items
            .Where(i => i.Category == SmartAuditCategory.DriverLeftovers)
            .ToList();

        bool hasDriverWarnings = (report.DriverAudit?.GpuMismatchWarnings.Count ?? 0) > 0
            || (report.DriverAudit?.ScanWarnings.Count ?? 0) > 0;
        if (report.Items.Count == 0 && !hasDriverWarnings && !hasPendingReboot)
        {
            var lowSpaceDrives = report.Drives
                .Where(d => d.IsLowSpace)
                .ToList();

            string statusTitle;
            string statusDesc;
            string titleBrush;
            if (lowSpaceDrives.Count > 0)
            {
                string list = string.Join(", ", lowSpaceDrives.Select(d => $"{d.Letter}: ({d.UsedPercent:0.0}%, свободно {FormatBytesGb(d.FreeBytes)})"));
                statusTitle = "Безопасных автоисправлений не найдено, но на дисках мало места";
                statusDesc = $"Нехватка места на {list}. Крупных пользовательских файлов/папок (≥ 500 МБ) для автопереноса не найдено (вероятно, место занято играми или программами) — посмотрите топ-5 папок выше или нажмите «Полный анализ диска».";
                titleBrush = "Warn";
            }
            else
            {
                statusTitle = "Проблем не найдено";
                statusDesc = "Свободного места на дисках достаточно, перезагрузка не требуется, корзины и Загрузки в порядке, раздутых дисков WSL2/Docker, лишних кэшей, битой автозагрузки, сломанных служб и проблем PATH не найдено.";
                titleBrush = "Ok";
            }

            var okStack = new StackPanel();
            okStack.Children.Add(new TextBlock
            {
                Text = statusTitle,
                Style = (Style)FindResource("H2"),
                Foreground = B(titleBrush),
                TextWrapping = TextWrapping.Wrap
            });
            okStack.Children.Add(new TextBlock
            {
                Text = statusDesc,
                Style = (Style)FindResource("SubText"),
                Margin = new Thickness(0, 6, 0, 12),
                TextWrapping = TextWrapping.Wrap
            });
            okStack.Children.Add(new TextBlock
            {
                Text = "ЧТО ПРОВЕРЕНО",
                Style = (Style)FindResource("RailSecTitle"),
                Margin = new Thickness(0, 0, 0, 6)
            });

            string[] checks =
            [
                lowSpaceDrives.Count > 0
                    ? "Свободное место на дисках — есть нехватка места, см. топ-5 папок выше или «Полный анализ диска»"
                    : "Свободное место на дисках — все SSD (< 80%, ≥ 25 ГБ) и HDD (< 85%, ≥ 20 ГБ) в норме",
                "Перезагрузка Windows — отложенных обновлений и замен файлов нет",
                "Корзины и Загрузки — перегруженных корзин, дубликатов и старых установщиков (> 30 дн.) нет",
                "WSL2 / Docker и кэши разработки — раздутых виртуальных дисков (≥ 1 ГБ) и крупных кэшей (≥ 250 МБ) нет",
                "Локальные нейросети — крупных моделей, кэшей и остатков ИИ-программ не найдено",
                "Автозагрузка, планировщик и службы — запусков из «Загрузок», битых записей/задач и сломанных сторонних служб нет",
                "PATH, переменные среды и хвосты SDK — битых записей, дубликатов и сломанных переменных не найдено",
                "Драйверы и остатки — неактивных пакетов, папок-сирот и остатков установщиков не найдено"
            ];
            foreach (string line in checks)
            {
                okStack.Children.Add(new TextBlock
                {
                    Text = "• " + line,
                    Style = (Style)FindResource("RowSub"),
                    Margin = new Thickness(0, 2, 0, 2),
                    TextWrapping = TextWrapping.Wrap
                });
            }

            var okCard = new Border
            {
                Style = (Style)FindResource("CardBorder"),
                Padding = new Thickness(18, 16, 18, 16),
                Margin = new Thickness(0, 0, 0, 12),
                Child = okStack
            };
            SmartAuditList.Children.Add(okCard);
            SmartAuditSub.Text = lowSpaceDrives.Count > 0
                ? $"Проверено в {report.ScannedAt:HH:mm:ss}: автоисправлений нет, обратите внимание на нехватку места"
                : $"Проверено в {report.ScannedAt:HH:mm:ss}: замечаний нет";
            UpdateSmartAuditButtons();
            return;
        }

        int selectable = report.Items.Count(i => !i.RequiresAdmin && !i.IsProtected);
        SmartAuditSub.Text = report.Items.Count == 0 && hasPendingReboot
            ? $"Проверено в {report.ScannedAt:HH:mm:ss}: ожидается перезагрузка Windows, других пунктов нет"
            : $"Найдено пунктов: {report.Items.Count} (доступно к выполнению: {selectable}) · проверено в {report.ScannedAt:HH:mm:ss}";

        if (offloadItems.Count > 0)
            AddSmartAuditSection("Разгрузка дисков (мало места)", offloadItems);

        if (recycleItems.Count > 0)
            AddSmartAuditSection("Корзина", recycleItems);

        if (downloadsInstallerItems.Count > 0)
            AddSmartAuditSection("Старые установщики и дубли в Загрузках", downloadsInstallerItems);

        if (wslVhdxItems.Count > 0)
            AddSmartAuditSection("Виртуальные диски WSL2 / Docker", wslVhdxItems);

        if (devCacheItems.Count > 0)
            AddSmartAuditSection("Кэши инструментов разработки", devCacheItems);

        if (driverItems.Count > 0 || (report.DriverAudit?.GpuMismatchWarnings.Count ?? 0) > 0 || (report.DriverAudit?.ScanWarnings.Count ?? 0) > 0)
            AddDriverAuditSection(report.DriverAudit, driverItems);

        if (localAiItems.Count > 0)
            AddSmartAuditSection("Локальные нейросети", localAiItems);

        if (startupItems.Count > 0)
            AddSmartAuditSection("Автозагрузка из Загрузок", startupItems);

        if (brokenStartupItems.Count > 0)
            AddSmartAuditSection("Битая автозагрузка и планировщик", brokenStartupItems);

        if (brokenServiceItems.Count > 0)
            AddSmartAuditSection("Сломанные сторонние службы", brokenServiceItems);

        if (devItems.Count > 0)
            AddSmartAuditSection("PATH, переменные среды и хвосты SDK", devItems);

        UpdateSmartAuditButtons();
    }

    private FrameworkElement BuildPendingRebootBannerCard(IReadOnlyList<string> reasons)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "Ожидается перезагрузка Windows",
            Style = (Style)FindResource("H2"),
            Foreground = B("Warn"),
            TextWrapping = TextWrapping.Wrap
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Система ожидает перезагрузки для завершения изменений. Очистку драйверов, кэша обновлений и записей RunOnce лучше выполнять после перезагрузки ПК.",
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(0, 6, 0, 8),
            TextWrapping = TextWrapping.Wrap
        });

        foreach (var reason in reasons)
        {
            stack.Children.Add(new TextBlock
            {
                Text = "• " + reason,
                Foreground = B("Text"),
                FontSize = 12.5,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
        }

        return new Border
        {
            Style = (Style)FindResource("CardBorder"),
            BorderBrush = B("Warn"),
            Padding = new Thickness(18, 14, 18, 14),
            Margin = new Thickness(0, 0, 0, 14),
            Child = stack
        };
    }

    private FrameworkElement BuildSmartAuditSummaryCard(SmartAuditApplyResult result)
    {
        var stack = new StackPanel();
        var title = new TextBlock
        {
            Text = "Что реально помогло",
            Style = (Style)FindResource("H2"),
            Foreground = B(result.FailedCount == 0 ? "Ok" : "Warn"),
            TextWrapping = TextWrapping.Wrap
        };
        stack.Children.Add(title);

        var stats = new List<string>
        {
            $"Выполнено: {result.AppliedCount}",
            $"Ошибок: {result.FailedCount}"
        };
        if (result.BytesFreedTotal > 0)
            stats.Add($"Освобождено: {FormatBytesGb(result.BytesFreedTotal)}");
        if (result.BytesRecycledTotal > 0)
            stats.Add($"В Корзине: {FormatBytesGb(result.BytesRecycledTotal)} (можно восстановить)");

        stack.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", stats),
            Style = (Style)FindResource("SubText"),
            Margin = new Thickness(0, 6, 0, 10),
            TextWrapping = TextWrapping.Wrap
        });

        bool hasMetrics = false;
        foreach (var d in result.DriveDeltas)
        {
            if (!result.TouchedDrives.Contains(char.ToUpperInvariant(d.Letter)))
                continue;

            string freeBefore = $"{d.FreeBeforeGb:0.0}";
            string freeAfter = $"{d.FreeAfterGb:0.0}";
            string usedBefore = $"{d.UsedPercentBefore:0.0}";
            string usedAfter = $"{d.UsedPercentAfter:0.0}";
            if (freeBefore == freeAfter && usedBefore == usedAfter)
                continue;

            double usedDelta = d.UsedPercentAfter - d.UsedPercentBefore;
            string kind = d.IsSsd == true ? "SSD" : d.IsSsd == false ? "HDD" : "Диск";
            string line = $"{d.Letter}: ({kind}) свободно {freeBefore} → {freeAfter} ГБ ({d.FreeGrowthPercent:+0.0;-0.0;0.0}%), занято {usedBefore}% → {usedAfter}% ({usedDelta:+0.0;-0.0;0.0} п.п.)";
            stack.Children.Add(new TextBlock
            {
                Text = line,
                Foreground = B("Text"),
                FontSize = 13,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
            hasMetrics = true;
        }

        if (result.DeadPathAfter != result.DeadPathBefore)
        {
            double deadPctBefore = result.TotalPathBefore > 0 ? result.DeadPathBefore * 100.0 / result.TotalPathBefore : 0;
            double deadPctAfter = result.TotalPathBefore > 0 ? result.DeadPathAfter * 100.0 / result.TotalPathBefore : 0;
            string pathLine = result.DeadPathAfter == 0
                ? $"Битые записи PATH: {result.DeadPathBefore} → 0 (0%)"
                : $"Битые записи PATH: {result.DeadPathBefore} ({deadPctBefore:0.0}%) → {result.DeadPathAfter} ({deadPctAfter:0.0}%)";
            stack.Children.Add(new TextBlock
            {
                Text = pathLine,
                Foreground = B(result.DeadPathAfter == 0 ? "Ok" : "Text"),
                FontSize = 13,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
            hasMetrics = true;
        }

        if (result.StartupDownloadsAfter != result.StartupDownloadsBefore)
        {
            stack.Children.Add(new TextBlock
            {
                Text = $"Автозагрузка из Загрузок: {result.StartupDownloadsBefore} → {result.StartupDownloadsAfter}",
                Foreground = B(result.StartupDownloadsAfter == 0 ? "Ok" : "Text"),
                FontSize = 13,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
            hasMetrics = true;
        }

        if (result.NvidiaSmiAfter.Count > 0 || result.ActiveDriversAfter.Count > 0)
        {
            string activeSummary = result.NvidiaSmiAfter.Count > 0
                ? string.Join(" · ", result.NvidiaSmiAfter)
                : string.Join(" · ", result.ActiveDriversAfter.Take(4));
            stack.Children.Add(new TextBlock
            {
                Text = $"Остались активными: {activeSummary}",
                Foreground = B("Ok"),
                FontSize = 13,
                Margin = new Thickness(0, 2, 0, 2),
                TextWrapping = TextWrapping.Wrap
            });
            hasMetrics = true;
        }

        if (result.Messages.Count > 0)
        {
            var msgBox = new StackPanel { Margin = new Thickness(0, hasMetrics ? 10 : 0, 0, 0) };
            foreach (var msg in result.Messages.Take(8))
            {
                msgBox.Children.Add(new TextBlock
                {
                    Text = "• " + msg,
                    Style = (Style)FindResource("RowSub"),
                    Margin = new Thickness(0, 2, 0, 2),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (result.Messages.Count > 8)
            {
                msgBox.Children.Add(new TextBlock
                {
                    Text = $"Подробный отчёт по остальным пунктам ({result.Messages.Count - 8}) записан в журнал.",
                    Style = (Style)FindResource("RowSub"),
                    Margin = new Thickness(0, 2, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            stack.Children.Add(msgBox);
        }

        return new Border
        {
            Style = (Style)FindResource("CardBorder"),
            Padding = new Thickness(18, 16, 18, 16),
            Margin = new Thickness(0, 0, 0, 14),
            BorderBrush = B(result.FailedCount == 0 ? "Ok" : "Warn"),
            Child = stack
        };
    }

    private FrameworkElement BuildSmartAuditDrivesCard(SmartAuditReport report)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "СОСТОЯНИЕ ДИСКОВ",
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(0, 0, 0, 8)
        });

        foreach (var d in report.Drives)
        {
            var row = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            string type = d.IsSsd == true ? "SSD" : d.IsSsd == false ? "HDD" : "Диск";
            string label = string.IsNullOrWhiteSpace(d.Label) ? "" : $" «{d.Label}»";
            string info = $"{d.Letter}:{label} ({type}) — свободно {FormatBytesGb(d.FreeBytes)} из {FormatBytesGb(d.TotalBytes)} · занято {d.UsedPercent:0.0}%";
            Brush barBrush = d.IsLowSpace
                ? (d.IsSsd == true ? B("Bad") : B("Warn"))
                : B("ProgressFill");

            row.Children.Add(new TextBlock
            {
                Text = info,
                Foreground = B("Text"),
                FontSize = 13,
                TextWrapping = TextWrapping.Wrap
            });

            var track = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = B("ProgressTrack"),
                Margin = new Thickness(0, 4, 0, 0)
            };
            var grid = new Grid();
            double frac = Math.Clamp(d.UsedPercent / 100.0, 0.0, 1.0);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(frac, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - frac, GridUnitType.Star) });
            var fill = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = barBrush
            };
            Grid.SetColumn(fill, 0);
            grid.Children.Add(fill);
            track.Child = grid;
            row.Children.Add(track);

            if (d.IsLowSpace)
            {
                row.Children.Add(new TextBlock
                {
                    Text = d.LowSpaceReason ?? "На диске мало свободного места.",
                    Style = (Style)FindResource("RowSub"),
                    Foreground = B("Warn"),
                    Margin = new Thickness(0, 5, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });

                report.LowSpaceTopFolders.TryGetValue(d.Letter, out var topFolders);
                row.Children.Add(BuildLowSpaceTopFoldersBox(d.Letter, topFolders));
            }
            stack.Children.Add(row);
        }

        return new Border
        {
            Style = (Style)FindResource("CardBorder"),
            Padding = new Thickness(18, 14, 18, 8),
            Margin = new Thickness(0, 0, 0, 14),
            Child = stack
        };
    }

    private FrameworkElement BuildLowSpaceTopFoldersBox(char driveLetter, List<DiskFolderInfo>? topFolders)
    {
        var boxStack = new StackPanel();

        var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
        var analyzeBtn = new Button
        {
            Content = "Полный анализ диска",
            Style = (Style)FindResource("Outline"),
            Padding = new Thickness(10, 3, 10, 3),
            MinHeight = 26,
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        analyzeBtn.Click += (_, _) => OpenDiskAnalyzerForDrive(driveLetter);
        DockPanel.SetDock(analyzeBtn, Dock.Right);
        header.Children.Add(analyzeBtn);

        header.Children.Add(new TextBlock
        {
            Text = $"ЧТО ЗАНИМАЕТ МЕСТО НА {driveLetter}: (ТОП-5)",
            Style = (Style)FindResource("RailSecTitle"),
            VerticalAlignment = VerticalAlignment.Center
        });
        boxStack.Children.Add(header);

        if (topFolders == null || topFolders.Count == 0)
        {
            boxStack.Children.Add(new TextBlock
            {
                Text = "Крупных доступных папок не найдено — откройте «Полный анализ диска» для детальной проверки.",
                Style = (Style)FindResource("RowSub"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            long maxBytes = Math.Max(1, topFolders[0].Bytes);
            for (int i = 0; i < topFolders.Count; i++)
            {
                var folder = topFolders[i];
                string folderPath = folder.Path;
                double ratio = Math.Clamp(folder.Bytes / (double)maxBytes, 0.03, 1.0);

                var itemRow = new Border
                {
                    Background = Brushes.Transparent,
                    BorderBrush = B("Line"),
                    BorderThickness = new Thickness(0, 0, 0, i == topFolders.Count - 1 ? 0 : 1),
                    Padding = new Thickness(6, 6, 4, 6),
                    Cursor = System.Windows.Input.Cursors.Hand,
                    ToolTip = $"Открыть в Проводнике:\n{folderPath}"
                };
                itemRow.MouseEnter += (_, _) => itemRow.Background = B("CardHover");
                itemRow.MouseLeave += (_, _) => itemRow.Background = Brushes.Transparent;

                var openBtn = BuildSmartAuditRevealButton(folderPath, "Открыть папку в Проводнике");
                itemRow.MouseLeftButtonUp += (_, e) =>
                {
                    if (e.OriginalSource is DependencyObject dep && IsInside(dep, openBtn))
                        return;
                    Sh.Reveal(folderPath);
                };

                var dp = new DockPanel { LastChildFill = true };
                DockPanel.SetDock(openBtn, Dock.Right);
                dp.Children.Add(openBtn);

                var sizeTb = new TextBlock
                {
                    Text = FormatBytesGb(folder.Bytes),
                    FontFamily = MonoFont,
                    FontSize = 12,
                    Foreground = i == 0 ? B("Accent") : B("Sub"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 4, 0)
                };
                DockPanel.SetDock(sizeTb, Dock.Right);
                dp.Children.Add(sizeTb);

                var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                infoStack.Children.Add(new TextBlock
                {
                    Text = folder.Label,
                    FontSize = 12.5,
                    Foreground = B("Text"),
                    TextWrapping = TextWrapping.Wrap
                });

                var miniTrack = new Border
                {
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = B("ProgressTrack"),
                    Margin = new Thickness(0, 4, 0, 0)
                };
                var miniGrid = new Grid();
                miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                miniGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0 - ratio, GridUnitType.Star) });
                var miniFill = new Border
                {
                    Height = 4,
                    CornerRadius = new CornerRadius(2),
                    Background = i == 0 ? B("Accent") : B("ProgressFill"),
                    Opacity = i < 3 ? 0.95 : 0.7
                };
                Grid.SetColumn(miniFill, 0);
                miniGrid.Children.Add(miniFill);
                miniTrack.Child = miniGrid;
                infoStack.Children.Add(miniTrack);

                dp.Children.Add(infoStack);
                itemRow.Child = dp;
                boxStack.Children.Add(itemRow);
            }
        }

        return new Border
        {
            Background = B("Side"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 10, 12, 8),
            Margin = new Thickness(0, 8, 0, 4),
            Child = boxStack
        };
    }

    private Button BuildSmartAuditRevealButton(string path, string tooltipPrefix)
    {
        var btn = new Button
        {
            Style = (Style)FindResource("GhostCompact"),
            Content = new TextBlock
            {
                Text = "\uE8A7",
                FontFamily = (FontFamily)FindResource("Icons"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            },
            Width = 28,
            Height = 28,
            MinHeight = 28,
            Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = $"{tooltipPrefix}\n{path}"
        };
        btn.Click += (_, e) =>
        {
            e.Handled = true;
            Sh.Reveal(path);
        };
        return btn;
    }

    private void AddDriverAuditSection(DriverAuditReport? driverReport, IReadOnlyList<SmartAuditItem> items)
    {
        int removableCount = items.Count(i => !i.IsProtected);
        string title = removableCount > 0
            ? $"ДРАЙВЕРЫ И ОСТАТКИ ({removableCount} к очистке, всего {items.Count})"
            : $"ДРАЙВЕРЫ И ОСТАТКИ ({items.Count})";

        SmartAuditList.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(2, 6, 2, 8)
        });

        if (driverReport != null)
        {
            foreach (var warn in driverReport.GpuMismatchWarnings)
            {
                SmartAuditList.Children.Add(new Border
                {
                    Style = (Style)FindResource("CardBorder"),
                    BorderBrush = B("Warn"),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = new TextBlock
                    {
                        Text = warn,
                        Foreground = B("Warn"),
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }

            foreach (var warn in driverReport.ScanWarnings)
            {
                SmartAuditList.Children.Add(new Border
                {
                    Style = (Style)FindResource("CardBorder"),
                    BorderBrush = B("Bad"),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 10),
                    Child = new TextBlock
                    {
                        Text = warn,
                        Foreground = B("Bad"),
                        FontSize = 12.5,
                        TextWrapping = TextWrapping.Wrap
                    }
                });
            }
        }

        if (items.Count > 0)
        {
            var surface = MakeGroupedSurface(out var stack);
            foreach (var item in items)
                stack.Children.Add(BuildSmartAuditRow(item));
            UpdateGroupDividers(stack);
            SmartAuditList.Children.Add(surface);
        }
    }

    private void AddSmartAuditSection(string title, IReadOnlyList<SmartAuditItem> items)
    {
        SmartAuditList.Children.Add(new TextBlock
        {
            Text = $"{title.ToUpperInvariant()} ({items.Count})",
            Style = (Style)FindResource("RailSecTitle"),
            Margin = new Thickness(2, 6, 2, 8)
        });

        var surface = MakeGroupedSurface(out var stack);
        foreach (var item in items)
            stack.Children.Add(BuildSmartAuditRow(item));
        UpdateGroupDividers(stack);
        SmartAuditList.Children.Add(surface);
    }

    private Border BuildSmartAuditRow(SmartAuditItem item)
    {
        var row = new Border
        {
            Style = (Style)FindResource("RowStatic"),
            ToolTip = string.IsNullOrWhiteSpace(item.Detail) ? null : item.Detail
        };

        var dp = new DockPanel { LastChildFill = true };

        var cb = new CheckBox
        {
            Style = (Style)FindResource("Check"),
            IsChecked = item.IsSelected && !item.RequiresAdmin && !item.IsProtected,
            IsEnabled = !item.RequiresAdmin && !item.IsProtected,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        cb.Checked += (_, _) => { item.IsSelected = true; if (!_smartAuditBulkSelecting) UpdateSmartAuditButtons(); };
        cb.Unchecked += (_, _) => { item.IsSelected = false; if (!_smartAuditBulkSelecting) UpdateSmartAuditButtons(); };
        _smartAuditCheckBoxes.Add((item, cb));
        AttachRowCheckboxToggle(row, cb);
        DockPanel.SetDock(cb, Dock.Left);
        dp.Children.Add(cb);

        var right = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };

        if (item.Bytes > 0)
        {
            right.Children.Add(new TextBlock
            {
                Text = FormatBytesGb(item.Bytes),
                FontSize = 12,
                Foreground = B("Sub"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
        }

        if (!string.IsNullOrWhiteSpace(item.SourcePath) &&
            item.Category is not (SmartAuditCategory.RecycleBin
                or SmartAuditCategory.PathHygiene
                or SmartAuditCategory.BrokenServices
                or SmartAuditCategory.BrokenStartupAndTasks))
        {
            var revealBtn = BuildSmartAuditRevealButton(
                item.SourcePath,
                item.IsFileItem ? "Показать файл в Проводнике (без запуска)" : "Открыть папку в Проводнике");
            revealBtn.Margin = new Thickness(0, 0, 8, 0);
            right.Children.Add(revealBtn);
        }

        var badgeHost = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        void RefreshRowBadge()
        {
            if (item.IsProtected || item.DriverKind == DriverFindingKind.ActiveProtected)
            {
                badgeHost.Content = Chip("Активный / Защищён", "Ok");
                return;
            }

            if (item.RequiresAdmin)
            {
                badgeHost.Content = Chip("Нужны права администратора", "Warn");
                return;
            }

            if (item.Category == SmartAuditCategory.DriverLeftovers && item.DriverKind.HasValue)
            {
                var (drvText, drvBrush) = item.DriverKind.Value switch
                {
                    DriverFindingKind.OldInactive => ("Старый неактивный", "Ok"),
                    DriverFindingKind.InactiveAltGpuVersion => (item.IsNewerThanActiveGpu ? "Новее активного GPU" : "Альтернативный GPU", "Warn"),
                    DriverFindingKind.OrphanFolder => ("Папка-сирота", "Warn"),
                    DriverFindingKind.InstallerLeftover => ("Остаток установщика", "Ok"),
                    _ => ("Остаток", "Sub")
                };
                badgeHost.Content = Chip(drvText, drvBrush);
                return;
            }

            if (item.CanSwitchMoveOrDelete)
            {
                badgeHost.Content = item.ActionKind == SmartAuditActionKind.DeleteToRecycleBin
                    ? Chip("В Корзину", string.IsNullOrWhiteSpace(item.RecycleBinWarning) ? "Ok" : "Warn")
                    : Chip("Перенос", "Warn");
                return;
            }

            switch (item.ActionKind)
            {
                case SmartAuditActionKind.DeleteToRecycleBin:
                    badgeHost.Content = Chip("В Корзину", string.IsNullOrWhiteSpace(item.RecycleBinWarning) ? "Ok" : "Warn");
                    return;
                case SmartAuditActionKind.CompactVhdx:
                    badgeHost.Content = Chip("Сжать VHDX", "Warn");
                    return;
                case SmartAuditActionKind.ClearDevCache:
                    badgeHost.Content = Chip("Кэш", "Ok");
                    return;
                case SmartAuditActionKind.DeleteStartupEntry:
                    badgeHost.Content = Chip("Удалить запись", "Ok");
                    return;
                case SmartAuditActionKind.DisableTask:
                    badgeHost.Content = Chip("Отключить задачу", "Ok");
                    return;
                case SmartAuditActionKind.DisableService:
                    badgeHost.Content = Chip("Отключить службу", "Warn");
                    return;
                case SmartAuditActionKind.DeduplicatePath:
                    badgeHost.Content = Chip("Дубликат PATH", "Ok");
                    return;
                case SmartAuditActionKind.DeleteEnvVar:
                    badgeHost.Content = Chip("Битая переменная", "Warn");
                    return;
            }

            string riskText = item.Risk switch
            {
                SmartAuditRisk.High => "Высокий риск",
                SmartAuditRisk.Medium => "Средний риск",
                _ => "Безопасно"
            };
            string riskBrush = item.Risk switch
            {
                SmartAuditRisk.High => "Bad",
                SmartAuditRisk.Medium => "Warn",
                _ => "Ok"
            };
            badgeHost.Content = Chip(riskText, riskBrush);
        }
        RefreshRowBadge();
        right.Children.Add(badgeHost);

        DockPanel.SetDock(right, Dock.Right);
        dp.Children.Add(right);

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        body.Children.Add(new TextBlock
        {
            Text = item.Title,
            Style = (Style)FindResource("RowTitle"),
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(new TextBlock
        {
            Text = item.Description,
            Style = (Style)FindResource("RowSub"),
            Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });

        if (!item.CanSwitchMoveOrDelete &&
            item.ActionKind == SmartAuditActionKind.DeleteToRecycleBin &&
            !string.IsNullOrWhiteSpace(item.RecycleBinWarning))
        {
            body.Children.Add(new TextBlock
            {
                Text = item.RecycleBinWarning,
                FontSize = 12,
                Foreground = B("Warn"),
                Margin = new Thickness(0, 4, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
        }

        if (item.CanSwitchMoveOrDelete && !item.RequiresAdmin)
        {
            var actionBox = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
            bool defaultTargetIsHdd = IsTargetPathOnHdd(item.DefaultMoveTargetPath ?? item.TargetPath);
            string moveLabel = defaultTargetIsHdd ? "Перенести на HDD" : "Перенести на др. диск";
            string groupName = "auditAction_" + item.Id;

            var switcher = new Border
            {
                Style = (Style)FindResource("SegBox"),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            var switchStack = new StackPanel { Orientation = Orientation.Horizontal };
            var rbMove = new RadioButton
            {
                Style = (Style)FindResource("Seg"),
                GroupName = groupName,
                Content = moveLabel,
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4),
                IsChecked = item.ActionKind != SmartAuditActionKind.DeleteToRecycleBin
            };
            var rbRecycle = new RadioButton
            {
                Style = (Style)FindResource("Seg"),
                GroupName = groupName,
                Content = "В Корзину",
                FontSize = 12,
                Padding = new Thickness(10, 4, 10, 4),
                IsChecked = item.ActionKind == SmartAuditActionKind.DeleteToRecycleBin
            };
            switchStack.Children.Add(rbMove);
            switchStack.Children.Add(rbRecycle);
            switcher.Child = switchStack;
            actionBox.Children.Add(switcher);

            var movePanel = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var targetText = new TextBlock
            {
                Text = FormatMoveTargetLabel(item.TargetPath),
                FontSize = 12,
                Foreground = string.IsNullOrWhiteSpace(item.TargetPath) ? B("Warn") : B("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                TextWrapping = TextWrapping.Wrap
            };
            var pickBtn = new Button
            {
                Content = "Выбрать папку",
                Style = (Style)FindResource("Outline"),
                Padding = new Thickness(10, 3, 10, 3),
                MinHeight = 26,
                FontSize = 12
            };
            pickBtn.Click += (_, _) =>
            {
                string? initialDir = null;
                if (!string.IsNullOrWhiteSpace(item.TargetPath))
                {
                    string? parent = Path.GetDirectoryName(item.TargetPath);
                    if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
                        initialDir = parent;
                    else if (Directory.Exists(item.TargetPath))
                        initialDir = item.TargetPath;
                }

                var dlg = new OpenFolderDialog
                {
                    Title = "Выберите папку назначения на другом диске",
                    InitialDirectory = initialDir
                };
                if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                {
                    if (!string.IsNullOrWhiteSpace(item.SourcePath) &&
                        SafeFs.IsLocal(item.SourcePath) &&
                        SafeFs.IsLocal(dlg.FolderName) &&
                        char.ToUpperInvariant(item.SourcePath[0]) == char.ToUpperInvariant(dlg.FolderName[0]))
                    {
                        SetStatus("Выберите папку на другом диске — перенос на тот же диск не освободит место");
                        return;
                    }

                    if (!string.IsNullOrWhiteSpace(item.SourcePath))
                    {
                        string leafName = Path.GetFileName(item.SourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        item.TargetPath = Path.Combine(dlg.FolderName, leafName);
                    }
                    else
                    {
                        item.TargetPath = dlg.FolderName;
                    }
                    item.DefaultMoveTargetPath = item.TargetPath;
                    targetText.Text = FormatMoveTargetLabel(item.TargetPath);
                    targetText.Foreground = B("Accent");
                }
            };
            movePanel.Children.Add(targetText);
            movePanel.Children.Add(pickBtn);
            actionBox.Children.Add(movePanel);

            var recyclePanel = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(item.RecycleBinWarning)
                    ? "Объект переместится в Корзину — его можно будет восстановить."
                    : item.RecycleBinWarning,
                FontSize = 12,
                Foreground = string.IsNullOrWhiteSpace(item.RecycleBinWarning) ? B("Sub") : B("Warn"),
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap
            };
            actionBox.Children.Add(recyclePanel);

            void SyncActionPanels()
            {
                bool isRecycle = item.ActionKind == SmartAuditActionKind.DeleteToRecycleBin;
                movePanel.Visibility = isRecycle ? Visibility.Collapsed : Visibility.Visible;
                recyclePanel.Visibility = isRecycle ? Visibility.Visible : Visibility.Collapsed;
                RefreshRowBadge();
            }

            rbMove.Checked += (_, _) =>
            {
                item.ActionKind = SmartAuditActionKind.MoveToDrive;
                if (string.IsNullOrWhiteSpace(item.TargetPath) && !string.IsNullOrWhiteSpace(item.DefaultMoveTargetPath))
                    item.TargetPath = item.DefaultMoveTargetPath;
                targetText.Text = FormatMoveTargetLabel(item.TargetPath);
                targetText.Foreground = string.IsNullOrWhiteSpace(item.TargetPath) ? B("Warn") : B("Accent");
                SyncActionPanels();
            };
            rbRecycle.Checked += (_, _) =>
            {
                item.ActionKind = SmartAuditActionKind.DeleteToRecycleBin;
                SyncActionPanels();
            };

            SyncActionPanels();
            body.Children.Add(actionBox);
        }
        else if (item.CanEditTarget && !item.RequiresAdmin)
        {
            var targetLine = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            var targetText = new TextBlock
            {
                Text = $"Назначение: {item.TargetPath ?? "не выбрано"}",
                FontSize = 12,
                Foreground = B("Accent"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                TextWrapping = TextWrapping.Wrap
            };
            var pickBtn = new Button
            {
                Content = "Выбрать папку",
                Style = (Style)FindResource("Outline"),
                Padding = new Thickness(10, 3, 10, 3),
                MinHeight = 26,
                FontSize = 12
            };
            pickBtn.Click += (_, _) =>
            {
                var dlg = new OpenFolderDialog
                {
                    Title = "Выберите папку назначения",
                    InitialDirectory = !string.IsNullOrWhiteSpace(item.TargetPath) && Directory.Exists(item.TargetPath)
                        ? item.TargetPath
                        : null
                };
                if (dlg.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
                {
                    if (!string.IsNullOrWhiteSpace(item.SourcePath) && item.Category == SmartAuditCategory.StartupFromDownloads)
                    {
                        string fileName = Path.GetFileName(item.SourcePath);
                        item.TargetPath = Path.Combine(dlg.FolderName, fileName);
                    }
                    else if (!string.IsNullOrWhiteSpace(item.SourcePath))
                    {
                        string folderName = Path.GetFileName(item.SourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        item.TargetPath = Path.Combine(dlg.FolderName, folderName);
                    }
                    else
                    {
                        item.TargetPath = dlg.FolderName;
                    }
                    targetText.Text = $"Назначение: {item.TargetPath}";
                }
            };
            targetLine.Children.Add(targetText);
            targetLine.Children.Add(pickBtn);
            body.Children.Add(targetLine);
        }

        dp.Children.Add(body);
        row.Child = dp;
        return row;
    }

    private bool IsTargetPathOnHdd(string? targetPath)
    {
        if (string.IsNullOrWhiteSpace(targetPath) || _smartAuditReport == null)
            return false;
        char letter = char.ToUpperInvariant(targetPath[0]);
        var drive = _smartAuditReport.Drives.FirstOrDefault(d => char.ToUpperInvariant(d.Letter) == letter);
        return drive?.IsSsd == false;
    }

    private static string FormatMoveTargetLabel(string? targetPath) =>
        string.IsNullOrWhiteSpace(targetPath)
            ? "Назначение: выберите папку на другом/внешнем диске"
            : $"Назначение: {targetPath}";

    private static string FormatBytesGb(long bytes)
    {
        if (bytes < 1024L * 1024L * 1024L)
        {
            double mb = bytes / (1024.0 * 1024.0);
            return $"{mb:0.#} МБ";
        }
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        return $"{gb:0.##} ГБ";
    }
}
