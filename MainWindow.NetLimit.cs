// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Merno.Core;

namespace Merno;

/// <summary>
/// «Настройки → Ограничить скорость скачивания»: «Нет · 5 · 10 · 25 · 50 · 100 · Своё» Мбит/с (Core/NetLimit.cs).
/// «Своё» — поле для числа 1–1000; применяется по Enter или когда поле теряет фокус.
/// </summary>
public partial class MainWindow
{
    private bool _netLimitSyncing;
    private bool _netLimitApplying;
    private readonly List<(int Value, RadioButton Rb)> _netLimitChoices = new();
    private RadioButton? _netLimitOwn;

    private void InitNetLimit()
    {
        NetLimit.Mbps = _settings.DownloadLimitMbps;   // скачивания самого Merno — сразу с этим лимитом
        NetLimitSeg.Children.Clear();
        _netLimitChoices.Clear();
        bool custom = _settings.DownloadLimitMbps > 0 && !NetLimit.Choices.Contains(_settings.DownloadLimitMbps);
        foreach (int v in NetLimit.Choices)
        {
            int val = v;
            var rb = new RadioButton
            {
                Style = (Style)FindResource("Seg"), GroupName = "netLimit",
                Content = val == 0 ? "Нет" : val.ToString(),
                IsChecked = !custom && _settings.DownloadLimitMbps == val,
                ToolTip = val == 0 ? "Без ограничения" : $"Не быстрее {val} Мбит/с, примерно {val * 125 / 1024.0:0.#} МБ в секунду"
            };
            rb.Checked += (_, _) => { if (_netLimitSyncing) return; NetLimitCustom.Visibility = Visibility.Collapsed; ApplyNetLimit(val); };
            NetLimitSeg.Children.Add(rb);
            _netLimitChoices.Add((val, rb));
        }
        // своё значение
        var own = new RadioButton { Style = (Style)FindResource("Seg"), GroupName = "netLimit", Content = "Своё", IsChecked = custom,
                                    ToolTip = "Ввести свою скорость, от 1 до 1000 Мбит/с" };
        own.Checked += (_, _) =>
        {
            if (_netLimitSyncing) return;
            NetLimitCustom.Visibility = Visibility.Visible;
            if (string.IsNullOrWhiteSpace(NetLimitCustom.Text)) NetLimitCustom.Text = _settings.DownloadLimitMbps > 0 ? _settings.DownloadLimitMbps.ToString() : "";
            NetLimitCustom.Focus(); NetLimitCustom.SelectAll();
        };
        NetLimitSeg.Children.Add(own);
        _netLimitOwn = own;
        NetLimitCustom.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        if (custom) NetLimitCustom.Text = _settings.DownloadLimitMbps.ToString();
        // только цифры
        NetLimitCustom.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsDigit);
        DataObject.AddPastingHandler(NetLimitCustom, (_, e) =>
        {
            if (!(e.DataObject.GetData(typeof(string)) is string s) || !s.Trim().All(char.IsDigit)) e.CancelCommand();
        });
        void ApplyCustom()
        {
            if (own.IsChecked != true) return;
            if (!int.TryParse(NetLimitCustom.Text.Trim(), out int v) || v < 1 || v > 1000)
            {
                SetStatus("Введите скорость от 1 до 1000 Мбит/с");
                NetLimitCustom.Text = _settings.DownloadLimitMbps > 0 ? _settings.DownloadLimitMbps.ToString() : "";
                return;
            }
            ApplyNetLimit(v);
        }
        NetLimitCustom.KeyDown += (_, e) => { if (e.Key == Key.Enter) { ApplyCustom(); e.Handled = true; } };
        NetLimitCustom.LostKeyboardFocus += (_, _) => ApplyCustom();
        // сохранённый лимит должен действовать и после перезапуска Windows/самой Merno, а не только после клика
        if (!AppSettings.ReadOnly && App.IsAdmin)
        {
            int? pending = NetLimit.ConsumePending();
            bool hasPending = false;
            if (pending.HasValue)
            {
                _settings.DownloadLimitMbps = pending.Value;
                NetLimit.Mbps = pending.Value;
                SelectNetLimit(pending.Value);
                hasPending = true;
            }
            bool hasStateFile = !string.IsNullOrEmpty(Log.DataDir)
                && System.IO.File.Exists(System.IO.Path.Combine(Log.DataDir, "netlimit.json"));
            if (hasPending || _settings.DownloadLimitMbps > 0 || _settings.WingetDoByMerno || _settings.NetLimitByMerno || hasStateFile)
                _ = SyncNetLimitAsync(hasPending);
        }
    }

    /// <summary>Показать в radio-кнопках фактическое значение, не запуская применение.</summary>
    private void SelectNetLimit(int value)
    {
        _netLimitSyncing = true;
        try
        {
            var match = _netLimitChoices.FirstOrDefault(x => x.Value == value);
            bool isCustom = value > 0 && !NetLimit.Choices.Contains(value);
            if (match.Rb != null) match.Rb.IsChecked = true;
            else if (isCustom && _netLimitOwn != null) _netLimitOwn.IsChecked = true;
            else _netLimitChoices.First(x => x.Value == 0).Rb.IsChecked = true;
            NetLimitCustom.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
            if (isCustom) NetLimitCustom.Text = value.ToString();
        }
        finally { _netLimitSyncing = false; }
    }

    /// <summary>При запуске вернуть сохранённый лимит в политику Windows (BUG-04). При ошибке — честное «выключено».</summary>
    private async Task SyncNetLimitAsync(bool notifyApplied = false)
    {
        if (_netLimitApplying) return;
        _netLimitApplying = true;
        try
        {
            int want = _settings.DownloadLimitMbps;
            NetLimit.Result result;
            try { result = await Task.Run(() => NetLimit.ApplySystem(want, _settings.WingetDoByMerno, _settings.NetLimitByMerno)); }
            catch (Exception ex) { Log.Warn("Ограничение скорости при запуске: " + ex.Message); result = new(false, _settings.WingetDoByMerno, _settings.NetLimitByMerno); }
            _settings.WingetDoByMerno = result.WingetByMerno;
            _settings.NetLimitByMerno = result.DoByMerno;
            if (!result.Ok)
            {
                _settings.DownloadLimitMbps = 0;
                NetLimit.Mbps = 0;
                _settings.Save();
                SelectNetLimit(0);
                SetStatus("Не удалось применить сохранённое ограничение скорости. Оно выключено.");
                return;
            }
            _settings.Save();
            if (notifyApplied)
                SetStatus(want == 0 ? "Скорость скачивания больше не ограничена" : $"Скорость скачивания ограничена: {want} Мбит/с");
        }
        finally { _netLimitApplying = false; }
    }

    private async void ApplyNetLimit(int val)
    {
        if (_netLimitSyncing || _netLimitApplying || _settings.DownloadLimitMbps == val)
        {
            if (!_netLimitSyncing && _netLimitApplying) SelectNetLimit(_settings.DownloadLimitMbps);
            return;
        }
        int old = _settings.DownloadLimitMbps;
        if (AppSettings.ReadOnly)   // режим снимков — Windows не трогаем
        {
            _settings.DownloadLimitMbps = val;
            _settings.Save();
            NetLimit.Mbps = val;
            return;
        }
        if (!App.IsAdmin && (_busy || _externalJobActive))
        {
            NetLimit.Mbps = val;
            EnqueueOrRun(
                val == 0 ? "Снятие ограничения скорости" : $"Ограничение скорости {val} Мбит/с",
                () => { ApplyNetLimit(val); return Task.CompletedTask; },
                "netlimit:apply",
                onCancel: () => { NetLimit.Mbps = old; SelectNetLimit(old); });
            return;
        }
        _netLimitApplying = true;
        try
        {
            NetLimit.Result result;
            if (!App.IsAdmin)
            {
                var jr = await RunElevatedJobAsync(
                    new ElevatedJob
                    {
                        NetLimit = new NetLimitCommand
                        {
                            Mbps = val,
                            WingetByMerno = _settings.WingetDoByMerno,
                            NetLimitByMerno = _settings.NetLimitByMerno
                        }
                    },
                    val == 0 ? "Снимаю ограничение скорости…" : $"Ограничиваю скорость до {val} Мбит/с…");
                if (jr == null)
                {
                    SelectNetLimit(old);
                    return;
                }
                result = new(
                    jr.Ok && string.IsNullOrWhiteSpace(jr.Message),
                    jr.NetLimitWingetByMerno ?? _settings.WingetDoByMerno,
                    jr.NetLimitDoByMerno ?? _settings.NetLimitByMerno);
            }
            else
            {
                try { result = await Task.Run(() => NetLimit.ApplySystem(val, _settings.WingetDoByMerno, _settings.NetLimitByMerno)); }
                catch (Exception ex)
                {
                    Log.Warn("Ограничение скорости: " + ex.Message);
                    result = new(false, _settings.WingetDoByMerno, _settings.NetLimitByMerno);
                }
            }
            _settings.WingetDoByMerno = result.WingetByMerno;
            _settings.NetLimitByMerno = result.DoByMerno;
            if (!result.Ok)
            {
                // политику вернуть не удалось — не показываем «Готово» и оставляем прежнее состояние
                _settings.DownloadLimitMbps = old;
                NetLimit.Mbps = old;
                _settings.Save();
                SelectNetLimit(old);
                SetStatus("Не удалось изменить ограничение скорости. Прежнее значение сохранено.");
                return;
            }
            _settings.DownloadLimitMbps = val;
            NetLimit.Mbps = val;
            _settings.Save();
            SetStatus(val == 0 ? "Скорость скачивания больше не ограничена" : $"Скорость скачивания ограничена: {val} Мбит/с");
        }
        finally { _netLimitApplying = false; }
    }
}
