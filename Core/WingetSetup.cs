// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;

namespace Merno.Core;

/// <summary>
/// winget — то, через что Merno ставит программы. Он входит в «Установщик приложения» из Microsoft Store,
/// и на старых сборках Windows 10 (без Store, LTSC, давно не обновлялись) его нет или он слишком старый.
/// Тогда Merno ставит его сам: официальный выпуск Microsoft с GitHub (winget-cli) + библиотеки VCLibs и UI.Xaml.
/// Работает на Windows 10 1809 (сборка 17763) и новее; на более старых winget не встаёт в принципе.
/// Подлинность: ссылки только на github.com (HTTPS), а Add-AppxPackage ставит только пакеты с доверенной подписью
/// (Windows проверяет подпись, но не то, что это именно Microsoft). Файлы лежат в защищённой папке Merno, не в %TEMP%.
/// </summary>
public static class WingetSetup
{
    public enum State { Ok, Old, Missing, Unsupported }

    /// <summary>Ниже — winget не понимает команды, которые даёт Merno (--disable-interactivity и др.).</summary>
    public static readonly System.Version MinVersion = new(1, 6);
    const int MinBuild = 17763;

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(40) };
    static WingetSetup()
    {
        if (!Http.DefaultRequestHeaders.UserAgent.TryParseAdd("Merno/" + App.Version))
            Http.DefaultRequestHeaders.UserAgent.ParseAdd("Merno");
    }

    static readonly object CacheLock = new();
    static readonly long CacheTtlMs = (long)TimeSpan.FromMinutes(2).TotalMilliseconds;
    static State? _cachedState;
    static System.Version? _cachedVersion;
    static long _cachedTick;

    /// <summary>Последнее известное состояние winget без запуска процессов (для UI-потока).</summary>
    internal static State? CachedState
    {
        get
        {
            if (MainWindow.ShotDir != null && Environment.GetEnvironmentVariable("MERNO_SHOT_NOWINGET") == "1") return State.Missing;
            lock (CacheLock) return _cachedState;
        }
    }

    internal static void ResetCache()
    {
        lock (CacheLock)
        {
            _cachedState = null;
            _cachedVersion = null;
            _cachedTick = 0;
        }
    }

    public static int Build => Environment.OSVersion.Version.Build;

    /// <summary>Версия из вывода winget: «v1.29.380» → 1.29.380; null — версии в тексте нет.</summary>
    public static System.Version? ParseVersion(string? output)
    {
        var m = System.Text.RegularExpressions.Regex.Match(output ?? "", @"v?(\d+\.\d+(\.\d+)?)");
        return m.Success && System.Version.TryParse(m.Groups[1].Value, out var v) ? v : null;
    }

    /// <summary>Достаточно ли свежий winget для команд Merno. Сравнение — System.Version, не текстом:
    /// иначе «1.9» окажется новее «1.29».</summary>
    public static bool IsSupported(System.Version? v) => v != null && v >= MinVersion;

    /// <summary>Версия winget («v1.29.380» → 1.29.380); null — не запускается.</summary>
    public static System.Version? Version() => Version(force: false);

    public static System.Version? Version(bool force) => Version(force, CancellationToken.None);

    static System.Version? Version(bool force, CancellationToken stop)
    {
        if (!force)
        {
            lock (CacheLock)
            {
                long elapsed = Environment.TickCount64 - _cachedTick;
                if (_cachedState != null && elapsed >= 0 && elapsed < CacheTtlMs)
                    return _cachedVersion;
            }
        }
        try
        {
            stop.ThrowIfCancellationRequested();
            string? exe = Apps.Exe;
            stop.ThrowIfCancellationRequested();
            if (string.IsNullOrEmpty(exe))
            {
                Log.Skip($"winget не найден (admin={Environment.IsPrivilegedProcess}).");
                CacheResult(Build < MinBuild ? State.Unsupported : State.Missing, null);
                return null;
            }
            var (code, o) = Sh.Run(exe, "--version", 20_000, quiet: true);
            stop.ThrowIfCancellationRequested();
            var v = code == 0 ? ParseVersion(o) : null;
            if (v == null)
            {
                Log.Skip($"winget --version не ответил (код {code}).");
                CacheResult(Build < MinBuild ? State.Unsupported : State.Missing, null);
                return null;
            }
            CacheResult(IsSupported(v) ? State.Ok : State.Old, v);
            return v;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log.Skip($"Ошибка проверки версии winget ({ex.GetType().Name}).");
            CacheResult(Build < MinBuild ? State.Unsupported : State.Missing, null);
            return null;
        }
    }

    static void CacheResult(State state, System.Version? version)
    {
        lock (CacheLock)
        {
            _cachedState = state;
            _cachedVersion = version;
            _cachedTick = Environment.TickCount64;
        }
    }

    public static State Check() => Check(force: false);

    public static State Check(bool force)
    {
        // только для режима снимков: показать, как выглядит плашка без winget
        if (MainWindow.ShotDir != null && Environment.GetEnvironmentVariable("MERNO_SHOT_NOWINGET") == "1") return State.Missing;
        if (!force)
        {
            lock (CacheLock)
            {
                long elapsed = Environment.TickCount64 - _cachedTick;
                if (_cachedState is State s && elapsed >= 0 && elapsed < CacheTtlMs)
                    return s;
            }
        }
        var v = Version(force: true);
        if (v != null) return IsSupported(v) ? State.Ok : State.Old;
        return Build < MinBuild ? State.Unsupported : State.Missing;
    }

    /// <summary>Скачать и поставить свежий winget. progress — текст для строки состояния.</summary>
    public static (bool Ok, string? Error) Install(Action<string>? progress) => Install(progress, CancellationToken.None);

    public static (bool Ok, string? Error) Install(Action<string>? progress, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        if (Build < MinBuild) return (false, "На этой версии Windows 10 автоматическая установка программ недоступна. Нужна Windows 10 версии 1809 или новее.");
        // не %TEMP%: туда любая программа пользователя могла бы подложить файлы, которые мы ставим с правами администратора
        string? dir = null;
        try
        {
            progress?.Invoke("Проверяю последнюю версию установщика программ…");
            stop.ThrowIfCancellationRequested();
            var json = Http.GetStringAsync("https://api.github.com/repos/microsoft/winget-cli/releases/latest", stop).GetAwaiter().GetResult();
            stop.ThrowIfCancellationRequested();
            string? bundleUrl = null, depsUrl = null, tag = "";
            using (var doc = JsonDocument.Parse(json))
            {
                tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() : "";
                foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
                {
                    stop.ThrowIfCancellationRequested();
                    string? n = a.GetProperty("name").GetString() ?? "", u = a.GetProperty("browser_download_url").GetString();
                    if (n.EndsWith(".msixbundle", StringComparison.OrdinalIgnoreCase) && n.StartsWith("Microsoft.DesktopAppInstaller")) bundleUrl = u;
                    else if (n.Equals("DesktopAppInstaller_Dependencies.zip", StringComparison.OrdinalIgnoreCase)) depsUrl = u;
                }
            }
            // только с GitHub — ссылки из ответа не должны уводить на чужие сайты
            bool Gh(string? u) => u != null && Uri.TryCreate(u, UriKind.Absolute, out var x) && x.Scheme == "https" && x.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);
            if (!Gh(bundleUrl) || !Gh(depsUrl)) return (false, "Файл установщика программ на GitHub не найден. Попробуй позже.");

            stop.ThrowIfCancellationRequested();
            dir = Log.NewWorkDir("winget");
            string bundle = Path.Combine(dir, "AppInstaller.msixbundle"), deps = Path.Combine(dir, "deps.zip");
            Download(depsUrl!, deps, "Скачиваю необходимые библиотеки", progress, stop);
            Download(bundleUrl!, bundle, $"Скачиваю установщик программ {tag}", progress, stop);

            stop.ThrowIfCancellationRequested();
            progress?.Invoke("Распаковываю файлы…");
            stop.ThrowIfCancellationRequested();
            string depsDir = Path.Combine(dir, "deps");
            ZipFile.ExtractToDirectoryAsync(deps, depsDir, stop).GetAwaiter().GetResult();
            stop.ThrowIfCancellationRequested();
            string arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
            {
                System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
                System.Runtime.InteropServices.Architecture.X86 => "x86",
                _ => "x64"
            };
            var appx = new List<string>();
            foreach (var file in Directory.EnumerateFiles(depsDir, "*", SearchOption.AllDirectories))
            {
                stop.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(file);
                if (!extension.Equals(".appx", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".msix", StringComparison.OrdinalIgnoreCase)) continue;
                var relative = Path.GetRelativePath(depsDir, file);
                if (relative.Split(Path.DirectorySeparatorChar).Contains(arch, StringComparer.OrdinalIgnoreCase))
                    appx.Add(file);
            }
            stop.ThrowIfCancellationRequested();
            if (appx.Count == 0) return (false, "В выпуске установщика нет библиотек для твоей версии Windows. Установи «Установщик приложения» из Microsoft Store.");

            foreach (var package in appx.Append(bundle))
            {
                stop.ThrowIfCancellationRequested();
                if (!BundleGuard.VerifyTrust(package)) throw new InvalidDataException("Подпись пакета winget не прошла проверку Windows.");
                stop.ThrowIfCancellationRequested();
                // у X509CertificateLoader нет замены для чтения подписи из файла; сама подпись проверена VerifyTrust выше
#pragma warning disable SYSLIB0057
                using var rawCertificate = System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(package);
                using var certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(rawCertificate);
#pragma warning restore SYSLIB0057
                if (!certificate.SubjectName.EnumerateRelativeDistinguishedNames().Any(r => !r.HasMultipleElements && r.GetSingleElementType().Value == "2.5.4.10" && r.GetSingleElementValue() == "Microsoft Corporation"))
                    throw new InvalidDataException("Пакет winget подписан не Microsoft.");
            }
            stop.ThrowIfCancellationRequested();
            progress?.Invoke("Устанавливаю установщик программ…");
            using var operation = SystemOperation.Enter();
            if (operation == null) return (false, SystemOperation.BusyMessage);
            using var signal = new UpdateStop(stop);
            var script = InstallScript(appx, bundle);
            stop.ThrowIfCancellationRequested();
            var (installCode, o) = Sh.PSInstall(signal, script, 900_000);
            Apps.ResetWinget();
            if (installCode == -1 && o == Sh.TimedOut)
            {
                // Текущий Add-AppxPackage ещё может читать эти файлы.
                dir = null;
                Log.Warn("Превышено время установки winget. Файлы оставлены до завершения процесса.");
                stop.ThrowIfCancellationRequested();
                return (false, "Установка winget может ещё выполняться. Дождись завершения и проверь состояние.");
            }
            UpdateStop.CheckResult(o, stop);
            stop.ThrowIfCancellationRequested();
            var lines = o.Split('\n', StringSplitOptions.TrimEntries);
            if (lines.Contains("DEP")) Log.Skip("Библиотека winget не установлена. Возможно, уже есть более новая версия.");
            if (installCode != 0 || lines.Any(l => l.StartsWith("ERR:", StringComparison.Ordinal)) || !lines.Contains("OK"))
            {
                Log.Warn($"Установка winget не подтверждена (код {installCode}).");
                return (false, "Не удалось установить компонент для автоматической установки программ. Подробности записаны в «Настройки» → «Журнал».");
            }

            // ярлык winget появляется не сразу
            if (!WaitUntilReady(stop, () =>
            {
                Apps.ResetWinget();
                return IsSupported(Version(force: true, stop));
            })) return (false, "Компонент установлен, но пока не отвечает. Перезапусти Merno.");
            Log.Ok("Установка winget подтверждена.");
            return (true, null);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { throw; }
        catch (InvalidDataException)
        {
            // подпись не Microsoft, пакет не прошёл проверку Windows или архив повреждён — дело не в интернете
            Log.Warn("Не пройдена проверка архива или подписи winget.");
            return (false, "Скачанные файлы установщика не прошли проверку. Попробуй ещё раз или установи «Установщик приложения» из Microsoft Store.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or OperationCanceledException)
        {
            Log.Warn($"Ошибка загрузки winget ({ex.GetType().Name}, 0x{ex.HResult:X8}).");
            return (false, "Не удалось скачать установщик программ. Проверь подключение к интернету и попробуй ещё раз.");
        }
        catch (Exception ex)
        {
            Log.Warn($"Ошибка установки winget ({ex.GetType().Name}, 0x{ex.HResult:X8}).");
            return (false, "Не удалось подготовить или установить winget. Проверь журнал или установи «Установщик приложения» из Microsoft Store.");
        }
        finally
        {
            try
            {
                if (dir != null && SafeFs.RootFinal(Log.DataDir) is { } root && Directory.Exists(dir))
                    SafeFs.DeleteTree(dir, root, true);
            }
            catch (Exception ex) { Log.Skip($"Не удалось удалить временные файлы winget ({ex.GetType().Name})."); }
        }
    }

    internal static string InstallScript(IEnumerable<string> appx, string bundle)
    {
        string list = string.Join(",", appx.Select(f => "'" + Sh.Esc(f) + "'"));
        return $@"$ErrorActionPreference = 'Stop'
try {{
  foreach ($d in @({list})) {{
    if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
    try {{ Add-AppxPackage -Path $d -ErrorAction Stop }} catch {{ 'DEP' }}
  }}
  if ($mernoStop -and $mernoStop.WaitOne(0)) {{ 'STOP:0:0'; return }}
  Add-AppxPackage -Path '{Sh.Esc(bundle)}' -ForceApplicationShutdown -ErrorAction Stop
  'OK'
}} catch {{ 'ERR:Appx'; exit 1 }}";
    }

    internal static bool WaitUntilReady(CancellationToken stop, Func<bool> ready)
    {
        for (int i = 0; ; i++)
        {
            stop.ThrowIfCancellationRequested();
            bool ok = ready();
            stop.ThrowIfCancellationRequested();
            if (ok || i == 15) return ok;
            Task.Delay(2000, stop).GetAwaiter().GetResult();
        }
    }

    static void Download(string url, string file, string what, Action<string>? progress, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        using var resp = Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult();
        resp.EnsureSuccessStatusCode();
        using var src = resp.Content.ReadAsStream(timeout.Token);
        timeout.Token.ThrowIfCancellationRequested();
        using var dst = File.Create(file);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        DownloadTransfer.CopyAsync(src, dst, 400L * 1024 * 1024, TimeSpan.FromSeconds(60), timeout.Token, async got =>
        {
            await NetLimit.PaceAsync(got, sw).WaitAsync(timeout.Token).ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            progress?.Invoke($"{what}: {got >> 20} МБ");
        }).GetAwaiter().GetResult();
    }
}
