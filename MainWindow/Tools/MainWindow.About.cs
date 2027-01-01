// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Windows;
using System.Windows.Controls;
using Merno.Core;

namespace Merno;

// «Настройки» → вкладки «Настройки | Внешний вид | Связаться с нами» (Telegram, Core/Feedback.cs)
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable",
    Justification = "Окно WPF живёт до закрытия; _tray освобождается в DisposeTray из OnClosed.")]
public partial class MainWindow
{
    private void InitAbout()
    {
        // вкладки «Настройки | Внешний вид | Связаться с нами» (авторы и лицензия — в карточке «Версия»)
        foreach (var (rb, panel) in new (RadioButton, FrameworkElement)[] { (SetTabMain, SetPanelMain), (SetTabLook, SetPanelLook), (SetTabContact, SetPanelContact) })
        {
            var p = panel;
            rb.Checked += (_, _) =>
            {
                if (PageSettings.Visibility == Visibility.Visible && !_navigatingHistory)
                {
                    string prev = ResolveHistoryPageName(
                        "PageSettings",
                        isDriversWinTab: false,
                        isSettingsLookTab: SetPanelLook.Visibility == Visibility.Visible,
                        isSettingsContactTab: SetPanelContact.Visibility == Visibility.Visible);
                    string next = ResolveHistoryPageName(
                        "PageSettings",
                        isDriversWinTab: false,
                        isSettingsLookTab: p == SetPanelLook,
                        isSettingsContactTab: p == SetPanelContact);
                    if (!string.Equals(prev, next, StringComparison.Ordinal))
                    {
                        _history.Leave(prev);
                        UpdateNavButtons();
                    }
                }
                foreach (var x in new FrameworkElement[] { SetPanelMain, SetPanelLook, SetPanelContact })
                    x.Visibility = x == p ? Visibility.Visible : Visibility.Collapsed;
                // карточки «Версия» и «Перенос» справа — только у вкладки «Настройки»
                SetShell.SideHidden = p != SetPanelMain;
                // шапка страницы: заголовок и одна строка о вкладке
                (SetTitle.Text, SetSubtitle.Text) = p == SetPanelLook ? ("Внешний вид", "Цвета программы и значка.")
                    : p == SetPanelContact ? ("Связаться с нами", "Нашёл ошибку или есть идея? Напиши.")
                    : ("Настройки", "Как выглядит и работает Merno.");
                PageSettings.ScrollToTop();
                // подсветка в меню: «Связаться с нами» — своим пунктом, остальные вкладки — «Настройки»
                if (PageSettings.Visibility == Visibility.Visible)
                {
                    EnsureSettingsContent();
                    var nav = p == SetPanelContact ? NavContact : NavSettings;
                    if (nav.IsChecked != true) { _navSync = true; try { nav.IsChecked = true; } finally { _navSync = false; } }
                }
            };
        }

        BtnLicense.Click += (_, _) => Sh.Open("https://www.gnu.org/licenses/gpl-3.0.html");
        BtnFbTelegram.Click += (_, _) => OpenTelegram();
        BtnFbGitHub.Click += (_, _) => Sh.Open(Feedback.GitHubIssuesUrl);
        BtnFbCopy.Click += (_, _) =>
        {
            if (TryCopy(Feedback.CollectInfo(_ctx.S?.OneLine() ?? ""))) FbSay("Скопировано. Вставь сведения в сообщение в Telegram или на GitHub.", "Ok");
            else FbSay("Не получилось скопировать. Попробуй ещё раз.", "Warn");
        };
    }

    private void FbSay(string text, string brush) { FbStatus.Text = text; FbStatus.Foreground = B(brush); }

    private static void OpenTelegram() => Sh.Open(Feedback.TelegramUrl);

    /// <summary>Буфер обмена может быть занят другой программой (COMException) — пробуем ещё пару раз.</summary>
    private static bool TryCopy(string text)
    {
        for (int i = 0; i < 3; i++)
        {
            try { Clipboard.SetText(text); return true; }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException)
            {
                if (i == 2) Log.Warn("Буфер обмена: " + ex.Message);
                else Thread.Sleep(60);
            }
        }
        return false;
    }

    /// <summary>
    /// Прошлый запуск закончился сбоем — предлагаем скопировать отчёт (без журнала и личного) и написать в Telegram.
    /// Сам Merno ничего не отправляет. Одну и ту же ошибку предлагаем не чаще раза в сутки (Core/CrashReport.cs).
    /// </summary>
    private void OfferCrashReport()
    {
        try
        {
            if (_wnOpen || _pendingNews != null) { _crashOfferDeferred = true; return; }   // не поверх «Что нового»
            string? report = CrashReport.TakePending();
            if (report == null) return;
            if (!Ask("Во время прошлого запуска Merno произошёл сбой. Отчёт (без путей к личным папкам и учётных данных) можно скопировать и отправить нам в Telegram. Так мы быстрее исправим проблему.",
                     "Merno закрылся с ошибкой", yes: "Скопировать и написать", no: "Не сейчас")) return;
            if (TryCopy(report)) SetStatus("Отчёт скопирован. Вставь его в сообщение в Telegram.");
            // ошибка есть и в errors.log — её соберёт «Скопировать сведения»
            else Warn("Не получилось скопировать отчёт. Открой «Связаться с нами» и нажми «Скопировать сведения».");
            OpenTelegram();
        }
        catch (Exception ex) { Log.Warn("Отчёт о сбое: " + ex.Message); }
    }
}
