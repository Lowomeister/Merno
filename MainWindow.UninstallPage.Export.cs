// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Merno.Core;

namespace Merno;

// Контекстное меню «Найти в интернете» и экспорт списка установленных программ (TXT / HTML / JSON).
public partial class MainWindow
{
    private void AttachInstalledAppContextMenu(Border row, InstalledApp app)
    {
        string? searchUrl = InstalledAppsExport.BuildSearchUrl(app.Name, app.Publisher);
        var menu = row.ContextMenu ?? new ContextMenu();
        if (menu.Items.OfType<MenuItem>().Any(mi => string.Equals(mi.Header as string, "Найти в интернете", StringComparison.Ordinal)))
        {
            row.ContextMenu = menu;
            return;
        }
        var searchItem = new MenuItem
        {
            Header = "Найти в интернете",
            IsEnabled = searchUrl != null
        };
        if (searchUrl != null)
        {
            string capturedUrl = searchUrl;
            searchItem.Click += (_, _) =>
            {
                if (!InstalledAppsExport.IsSafeHttpsUrl(capturedUrl))
                {
                    Warn("Недопустимый адрес для поиска.");
                    return;
                }
                Sh.Open(capturedUrl);
            };
        }
        if (menu.Items.Count > 0)
        {
            menu.Items.Insert(0, new Separator());
            menu.Items.Insert(0, searchItem);
        }
        else
        {
            menu.Items.Add(searchItem);
        }
        row.ContextMenu = menu;
    }

    private void OnUnExportClick(object sender, RoutedEventArgs e)
    {
        if (_unApps.Count == 0)
        {
            SetStatus("Список программ пуст");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Экспорт списка установленных программ",
            Filter = "HTML-отчёт (*.html)|*.html|JSON (*.json)|*.json|Текстовый файл (*.txt)|*.txt",
            DefaultExt = ".html",
            FileName = $"installed-apps-{DateTime.Now:yyyy-MM-dd}.html",
            AddExtension = true,
            OverwritePrompt = true
        };

        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var format = InstalledAppsExport.FormatFromExtension(dlg.FileName);
            string content = InstalledAppsExport.Format(_unApps, format);
            File.WriteAllText(dlg.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            SetStatus($"Список программ сохранён ({_unApps.Count}): {Path.GetFileName(dlg.FileName)}");
        }
        catch (Exception ex)
        {
            Log.Warn("Экспорт списка программ: " + ex.Message);
            Warn("Не удалось сохранить список программ: " + ex.Message);
        }
    }
}
