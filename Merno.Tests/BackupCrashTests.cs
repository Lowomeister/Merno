// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Merno.Core;

namespace Merno.Tests;

public class BackupCrashTests
{
    [Fact]
    public async Task AbruptExitDuringWritePreservesSnapshotAndAllowsRetry()
    {
        string root = Path.Combine(AppContext.BaseDirectory, $"backup-crash-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, BackupCrashProbe.FileName);
            using (Backup.SessionAt(path))
            {
                Backup.RecordEntry(new RegEntry
                {
                    Hive = "HKCU", Path = @"Control Panel\Desktop", Name = "MenuShowDelay",
                    Exists = true, Kind = "String", S = "400"
                });
            }
            byte[] original = File.ReadAllBytes(path);
            await RunProbeAsync(root);

            // Подтверждаем, что процесс прервался именно внутри Write, до замены и finally.
            string incomplete = Assert.Single(Directory.GetFiles(root, BackupCrashProbe.FileName + ".*.tmp"));
            Assert.Equal(BackupCrashProbe.Fragment, File.ReadAllText(incomplete));
            Assert.Equal(original, File.ReadAllBytes(path));
            var recovered = Backup.ReadData(path);
            Assert.Equal("400", Assert.Single(recovered.Reg).S);

            // Оставшийся .tmp не должен мешать следующей записи и откату.
            recovered.Title = "Повторная запись";
            Backup.WriteData(path, recovered);
            Assert.Equal(recovered.Title, Backup.ReadData(path).Title);
            var replayed = new List<RegEntry>();
            Backup.ReplayFile(path, entry => { replayed.Add(entry); return true; }, _ => true);
            var restored = Assert.Single(replayed);
            Assert.Equal("MenuShowDelay", restored.Name);
            Assert.Equal("400", restored.S);
            Assert.Single(Directory.GetFiles(root, "rolledback-*.json"));
        }
        finally
        {
            SafeFs.DeleteTree(root, SafeFs.RootFinal(AppContext.BaseDirectory)!, true);
        }
    }

    private static async Task RunProbeAsync(string root)
    {
        string testAssembly = typeof(BackupCrashProbe).Assembly.Location;
        foreach (string source in new[] { testAssembly, typeof(AtomicFile).Assembly.Location })
            File.Copy(source, Path.Combine(root, Path.GetFileName(source)));

        string host = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
        var start = new ProcessStartInfo(host)
        {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root,
            RedirectStandardError = true,
            ArgumentList = { "exec", "--runtimeconfig", Path.ChangeExtension(testAssembly, ".runtimeconfig.json"), CreateProbe(root) }
        };
        start.Environment["TEMP"] = start.Environment["TMP"] = root;
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Не запущен процесс записи.");
        var errors = child.StandardError.ReadToEndAsync();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try { await child.WaitForExitAsync(limit.Token); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
            if (!child.HasExited) child.Kill();
            await child.WaitForExitAsync();
            throw;
        }
        Assert.True(child.ExitCode == BackupCrashProbe.ExitCode, $"Пробный процесс завершился с кодом {child.ExitCode}. {await errors}");
    }

    // У тестовой сборки нет своей точки входа. Создаём только Main() => BackupCrashProbe.Run()
    // штатными средствами .NET, без запуска Merno, вложенного testhost и сборки второго проекта.
    private static string CreateProbe(string root)
    {
        var assembly = new PersistedAssemblyBuilder(new AssemblyName("BackupCrashChild"), typeof(object).Assembly);
        var module = assembly.DefineDynamicModule("BackupCrashChild");
        var type = module.DefineType("Program", TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed);
        var main = type.DefineMethod("Main", MethodAttributes.Public | MethodAttributes.Static, typeof(void), Type.EmptyTypes);
        var il = main.GetILGenerator();
        il.Emit(OpCodes.Call, typeof(BackupCrashProbe).GetMethod(nameof(BackupCrashProbe.Run))!);
        il.Emit(OpCodes.Ret);
        type.CreateType();
        var metadata = assembly.GenerateMetadata(out var code, out var fields);
        var image = new ManagedPEBuilder(PEHeaderBuilder.CreateExecutableHeader(),
            new MetadataRootBuilder(metadata), code, fields,
            entryPoint: (MethodDefinitionHandle)MetadataTokens.Handle(main.MetadataToken));
        var bytes = new BlobBuilder();
        image.Serialize(bytes);
        string path = Path.Combine(root, "BackupCrashChild.dll");
        using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        bytes.WriteContentTo(output);
        return path;
    }
}

public static class BackupCrashProbe
{
    internal const int ExitCode = 73;
    internal const string FileName = "backup-crash.json";
    internal const string Fragment = "{\"Reg\":[";

    public static void Run()
    {
        if (Assembly.GetEntryAssembly()?.GetName().Name != "BackupCrashChild")
            throw new InvalidOperationException("Только для дочернего процесса.");

        AtomicFile.Write(Path.Combine(AppContext.BaseDirectory, FileName), stream =>
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(Fragment));
            ((FileStream)stream).Flush(flushToDisk: true);
            Environment.Exit(ExitCode); // Не выполняет finally и не создаёт дамп сбоя Windows.
        });
    }
}
