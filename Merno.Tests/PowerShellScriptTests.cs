// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

using System.IO;
using System.Text.RegularExpressions;

namespace Merno.Tests;

/// <summary>
/// Скрипты PowerShell внутри кода Merno. COM-объекты Windows Update создаются только через
/// New-Object -ComObject: без ключа PowerShell ищет .NET-тип и пишет «Не удается найти тип
/// [Microsoft.Update.UpdateColl]».
/// </summary>
public class PowerShellScriptTests
{
    private static string SourceRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Merno.csproj"))) return d.FullName;
        throw new DirectoryNotFoundException("Не найдена папка с Merno.csproj");
    }

    [Fact]
    public void ComОбъекты_создаются_с_ключом_ComObject()
    {
        var root = SourceRoot();
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                file.Contains("Merno.Tests")) continue;
            int n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++;
                if (Regex.IsMatch(line, @"New-Object\s+(?!-ComObject)Microsoft\.Update\.", RegexOptions.IgnoreCase))
                    bad.Add(Path.GetRelativePath(root, file) + ":" + n);
            }
        }
        Assert.Empty(bad);
    }

    [Fact]
    public void Нет_вызовов_PowerShell_с_EncodedCommand_или_Bypass()
    {
        var root = SourceRoot();
        var bad = new List<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                file.Contains("Merno.Tests")) continue;
            int n = 0;
            foreach (var line in File.ReadLines(file))
            {
                n++;
                if (Regex.IsMatch(line, @"-EncodedCommand|-ExecutionPolicy\s+Bypass", RegexOptions.IgnoreCase))
                    bad.Add(Path.GetRelativePath(root, file) + ":" + n);
            }
        }
        Assert.Empty(bad);
    }

    [Fact]
    public void Stdin_выполнение_PowerShell_возвращает_вывод_и_код_ошибки()
    {
        var (okCode, okOut) = Merno.Core.Sh.PS("Write-Output 'Привет Merno'\nWrite-Output '123'", 60_000);
        Assert.Equal(0, okCode);
        Assert.Contains("Привет Merno", okOut);
        Assert.Contains("123", okOut);

        var (errCode, _) = Merno.Core.Sh.PS("Get-Item 'Z:\\definitely_missing_merno_path' -ErrorAction Stop", 60_000);
        Assert.NotEqual(0, errCode);
    }

    [Fact]
    public void Многострочный_скрипт_и_кириллица_работают_в_PS_и_PSStream()
    {
        string script = @"
$msg = 'Привет, Merno — проверка кириллицы: ёЁ №'
try {
    if ($msg.Length -gt 0) {

        Write-Output ""TRY:$msg""
    }
} catch {
    Write-Output 'CATCH'
}
Write-Output 'AFTER_BLOCK'
";
        var (code, output) = Merno.Core.Sh.PS(script, 60_000);
        Assert.Equal(0, code);
        Assert.Contains("TRY:Привет, Merno — проверка кириллицы: ёЁ №", output);
        Assert.Contains("AFTER_BLOCK", output);

        var streamed = new List<string>();
        var (streamCode, streamOut) = Merno.Core.Sh.PSStream(script, line => streamed.Add(line), 60_000);
        Assert.Equal(0, streamCode);
        Assert.Contains("TRY:Привет, Merno — проверка кириллицы: ёЁ №", streamOut);
        Assert.Contains(streamed, l => l.Contains("AFTER_BLOCK"));
    }

    [Fact]
    public void Ошибки_не_проглатываются_и_exit_возвращает_код()
    {
        var (nonTermCode, nonTermOut) = Merno.Core.Sh.PS("Get-Item 'Z:\\definitely_missing_merno_path'", 60_000);
        Assert.True(nonTermCode != 0 || nonTermOut.Length > 0);

        var (exitCode, exitOut) = Merno.Core.Sh.PS("Write-Output 'до выхода'\nexit 7", 60_000);
        Assert.Equal(7, exitCode);
        Assert.Contains("до выхода", exitOut);

        var (streamExitCode, _) = Merno.Core.Sh.PSStream("exit 5", _ => { }, 60_000);
        Assert.Equal(5, streamExitCode);
    }
}
