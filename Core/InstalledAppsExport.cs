// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;

namespace Merno.Core;

public enum InstalledAppsExportFormat
{
    Txt,
    Html,
    Json
}

/// <summary>Safe web search URL builder and export formatter for installed apps.</summary>
public static class InstalledAppsExport
{
    private const string SearchBaseUrl = "https://www.google.com/search?q=";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.BasicLatin, UnicodeRanges.Cyrillic)
    };

    /// <summary>Builds a strictly HTTPS, properly URL-encoded search URL for an app name and optional publisher.</summary>
    public static string? BuildSearchUrl(string? appName, string? publisher = null)
    {
        string name = CleanQueryPart(appName);
        string pub = CleanQueryPart(publisher);

        string query;
        if (name.Length > 0 && pub.Length > 0 && !name.Contains(pub, StringComparison.OrdinalIgnoreCase))
            query = $"{name} {pub}";
        else if (name.Length > 0)
            query = name;
        else if (pub.Length > 0)
            query = pub;
        else
            return null;

        string url = SearchBaseUrl + Uri.EscapeDataString(query);
        return IsSafeHttpsUrl(url) ? url : null;
    }

    /// <summary>Validates that a URL is an absolute HTTPS URL with a valid host and no control characters.</summary>
    public static bool IsSafeHttpsUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (url.Any(char.IsControl)) return false;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
               && !string.IsNullOrWhiteSpace(uri.Host);
    }

    public static InstalledAppsExportFormat FormatFromExtension(string? filePath)
    {
        string ext = Path.GetExtension(filePath ?? "").ToLowerInvariant();
        return ext switch
        {
            ".json" => InstalledAppsExportFormat.Json,
            ".html" or ".htm" => InstalledAppsExportFormat.Html,
            _ => InstalledAppsExportFormat.Txt
        };
    }

    public static string Format(
        IEnumerable<InstalledApp> apps,
        InstalledAppsExportFormat format,
        DateTime? exportedAt = null)
    {
        var list = (apps ?? Enumerable.Empty<InstalledApp>())
            .OrderBy(a => a.Name ?? "", StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var stamp = exportedAt ?? DateTime.Now;

        return format switch
        {
            InstalledAppsExportFormat.Html => FormatHtml(list, stamp),
            InstalledAppsExportFormat.Json => FormatJson(list, stamp),
            _ => FormatTxt(list, stamp)
        };
    }

    private static string FormatTxt(IReadOnlyList<InstalledApp> apps, DateTime stamp)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Список установленных программ (Merno)");
        sb.AppendLine($"Дата экспорта: {stamp:dd.MM.yyyy HH:mm}");
        sb.AppendLine($"Всего программ: {apps.Count}");
        sb.AppendLine(new string('-', 60));

        foreach (var app in apps)
        {
            string name = string.IsNullOrWhiteSpace(app.Name) ? "Без названия" : app.Name.Trim();
            sb.AppendLine(name);
            if (!string.IsNullOrWhiteSpace(app.Publisher))
                sb.AppendLine($"  Издатель: {app.Publisher.Trim()}");
            if (!string.IsNullOrWhiteSpace(app.Version))
                sb.AppendLine($"  Версия: {app.Version.Trim()}");
            if (!string.IsNullOrWhiteSpace(app.Size))
                sb.AppendLine($"  Размер: {app.Size.Trim()}");
            if (app.InstallDate is DateTime dt)
                sb.AppendLine($"  Дата установки: {dt:dd.MM.yyyy}");
            if (!string.IsNullOrWhiteSpace(app.Source))
                sb.AppendLine($"  Тип: {app.Source.Trim()}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string FormatHtml(IReadOnlyList<InstalledApp> apps, DateTime stamp)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"ru\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\">");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine("  <title>Установленные программы (Merno)</title>");
        sb.AppendLine("  <style>");
        sb.AppendLine("    body { font-family: 'Segoe UI', system-ui, sans-serif; margin: 24px; color: #1f2328; background: #ffffff; }");
        sb.AppendLine("    h1 { font-size: 20px; margin: 0 0 6px; }");
        sb.AppendLine("    .meta { color: #57606a; font-size: 13px; margin-bottom: 16px; }");
        sb.AppendLine("    table { width: 100%; border-collapse: collapse; font-size: 13px; }");
        sb.AppendLine("    th, td { text-align: left; padding: 8px 10px; border-bottom: 1px solid #d8dee4; vertical-align: top; }");
        sb.AppendLine("    th { background: #f6f8fa; font-weight: 600; }");
        sb.AppendLine("    tr:hover td { background: #f6f8fa; }");
        sb.AppendLine("    .num { text-align: right; white-space: nowrap; }");
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <h1>Установленные программы</h1>");
        sb.AppendLine($"  <div class=\"meta\">Дата экспорта: {E(stamp.ToString("dd.MM.yyyy HH:mm"))} · Всего: {apps.Count}</div>");
        sb.AppendLine("  <table>");
        sb.AppendLine("    <thead><tr><th>Название</th><th>Издатель</th><th>Версия</th><th class=\"num\">Размер</th><th>Установлено</th><th>Тип</th></tr></thead>");
        sb.AppendLine("    <tbody>");

        foreach (var app in apps)
        {
            string name = string.IsNullOrWhiteSpace(app.Name) ? "Без названия" : app.Name.Trim();
            string dateStr = app.InstallDate is DateTime dt ? dt.ToString("dd.MM.yyyy") : "";
            sb.Append("      <tr>");
            sb.Append($"<td>{E(name)}</td>");
            sb.Append($"<td>{E(app.Publisher?.Trim())}</td>");
            sb.Append($"<td>{E(app.Version?.Trim())}</td>");
            sb.Append($"<td class=\"num\">{E(app.Size?.Trim())}</td>");
            sb.Append($"<td>{E(dateStr)}</td>");
            sb.Append($"<td>{E(app.Source?.Trim())}</td>");
            sb.AppendLine("</tr>");
        }

        sb.AppendLine("    </tbody>");
        sb.AppendLine("  </table>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    private static string FormatJson(IReadOnlyList<InstalledApp> apps, DateTime stamp)
    {
        var payload = new
        {
            exportedAt = stamp.ToString("O"),
            count = apps.Count,
            apps = apps.Select(app => new
            {
                name = string.IsNullOrWhiteSpace(app.Name) ? "Без названия" : app.Name.Trim(),
                publisher = app.Publisher?.Trim() ?? "",
                version = app.Version?.Trim() ?? "",
                size = app.Size?.Trim() ?? "",
                bytes = app.Bytes,
                installDate = app.InstallDate?.ToString("yyyy-MM-dd"),
                source = app.Source?.Trim() ?? ""
            }).ToList()
        };

        return JsonSerializer.Serialize(payload, JsonOpts);
    }

    private static string CleanQueryPart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (char ch in value)
            sb.Append(char.IsControl(ch) ? ' ' : ch);
        return string.Join(' ', sb.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
