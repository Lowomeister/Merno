// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Merno.Core;
using Xunit;

namespace Merno.Tests;

public class TaskMgrCoreTests
{
    [Fact]
    public void ServicesJson_EmbeddedResourceIsValidCuratedCatalog()
    {
        using var stream = typeof(ServiceManager).Assembly.GetManifestResourceStream("services.json");
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream!);
        string raw = reader.ReadToEnd();
        Assert.False(string.IsNullOrWhiteSpace(raw));

        // Repo policy: zero Yandex strings anywhere
        Assert.DoesNotContain("yandex", raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("яндекс", raw, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(raw);
        Assert.Equal(JsonValueKind.Array, doc.RootElement.ValueKind);

        var items = doc.RootElement.EnumerateArray().ToList();
        Assert.True(items.Count >= 100, $"Expected at least 100 curated services, got {items.Count}");

        var seenPatterns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var validAdvices = new HashSet<string>(StringComparer.Ordinal) { "safe", "optional", "critical" };

        foreach (var el in items)
        {
            string pattern = el.GetProperty("pattern").GetString()?.Trim() ?? "";
            string advice = el.GetProperty("advice").GetString()?.Trim() ?? "";
            string summary = el.GetProperty("summary").GetString()?.Trim() ?? "";
            string impact = el.GetProperty("impact").GetString()?.Trim() ?? "";
            string source = el.GetProperty("source").GetString()?.Trim() ?? "";

            Assert.False(string.IsNullOrWhiteSpace(pattern));
            Assert.True(seenPatterns.Add(pattern), $"Duplicate pattern in services.json: {pattern}");
            Assert.Contains(advice, validAdvices);
            Assert.False(string.IsNullOrWhiteSpace(summary), $"Empty summary for {pattern}");
            Assert.False(string.IsNullOrWhiteSpace(impact), $"Empty impact for {pattern}");
            Assert.False(string.IsNullOrWhiteSpace(source), $"Empty source for {pattern}");
        }

        Assert.Equal(items.Count, ServiceManager.AdviceRuleCount);
    }

    [Fact]
    public void ServiceManager_LookupAdvice_MatchesExactAndWildcardPatterns()
    {
        var diag = ServiceManager.LookupAdvice("DiagTrack");
        Assert.Equal(ServiceAdviceKind.SafeToDisable, diag.Advice);
        Assert.False(string.IsNullOrWhiteSpace(diag.Summary));

        Assert.Equal(ServiceAdviceKind.SafeToDisable, ServiceManager.LookupAdvice("diagtrack").Advice);
        Assert.Equal(ServiceAdviceKind.Critical, ServiceManager.LookupAdvice("RpcSs").Advice);
        Assert.Equal(ServiceAdviceKind.Critical, ServiceManager.LookupAdvice("WinDefend").Advice);
        Assert.Equal(ServiceAdviceKind.Critical, ServiceManager.LookupAdvice("vgc").Advice);
        Assert.Equal(ServiceAdviceKind.Optional, ServiceManager.LookupAdvice("Spooler").Advice);
        Assert.Equal(ServiceAdviceKind.Optional, ServiceManager.LookupAdvice("WSearch").Advice);

        // Prefix wildcards
        Assert.Equal(ServiceAdviceKind.Optional, ServiceManager.LookupAdvice("CDPUserSvc_12345").Advice);
        Assert.Equal(ServiceAdviceKind.Optional, ServiceManager.LookupAdvice("BluetoothUserService_9a2f").Advice);
        Assert.Equal(ServiceAdviceKind.SafeToDisable, ServiceManager.LookupAdvice("GoogleUpdaterService123").Advice);
        Assert.Equal(ServiceAdviceKind.SafeToDisable, ServiceManager.LookupAdvice("edgeupdate").Advice);
        Assert.Equal(ServiceAdviceKind.SafeToDisable, ServiceManager.LookupAdvice("edgeupdatem123").Advice);
        Assert.Equal(ServiceAdviceKind.SafeToDisable, ServiceManager.LookupAdvice("NvTelemetryContainer").Advice);

        // Unknown service
        Assert.Equal(ServiceAdviceKind.Unknown, ServiceManager.LookupAdvice("NonExistentServiceXYZ_999").Advice);
    }

    [Fact]
    public void ServiceManager_FormatHelpers_ReturnReadableRussianLabels()
    {
        foreach (var state in Enum.GetValues<ServiceRunState>())
            Assert.False(string.IsNullOrWhiteSpace(ServiceManager.FormatState(state)));

        foreach (var startup in Enum.GetValues<ServiceStartupType>())
            Assert.False(string.IsNullOrWhiteSpace(ServiceManager.FormatStartupType(startup)));

        foreach (var advice in Enum.GetValues<ServiceAdviceKind>())
            Assert.False(string.IsNullOrWhiteSpace(ServiceManager.FormatAdvice(advice)));

        Assert.Equal("Работает", ServiceManager.FormatState(ServiceRunState.Running));
        Assert.Equal("Остановлена", ServiceManager.FormatState(ServiceRunState.Stopped));
        Assert.Equal("Отключена", ServiceManager.FormatStartupType(ServiceStartupType.Disabled));
        Assert.Equal("Можно отключить", ServiceManager.FormatAdvice(ServiceAdviceKind.SafeToDisable));
        Assert.Equal("Защищена", ServiceManager.FormatAdvice(ServiceAdviceKind.Critical));
    }

    [Fact]
    public void ServiceManager_Scan_ReadsServicesAndProtectsCritical()
    {
        var services = ServiceManager.Scan();
        Assert.NotEmpty(services);

        var rpc = services.FirstOrDefault(s => string.Equals(s.Name, "RpcSs", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(rpc);
        Assert.Equal(ServiceAdviceKind.Critical, rpc!.Advice);
        Assert.False(rpc.CanControl);
        Assert.Equal(ServiceOrigin.Windows, rpc.Origin);
    }

    [Fact]
    public void ProcessManager_FormatPriority_ReturnsReadableRussianLabels()
    {
        Assert.Equal("Высокий", ProcessManager.FormatPriority(ProcessPriorityClass.High));
        Assert.Equal("Выше обычного", ProcessManager.FormatPriority(ProcessPriorityClass.AboveNormal));
        Assert.Equal("Обычный", ProcessManager.FormatPriority(ProcessPriorityClass.Normal));
        Assert.Equal("Ниже обычного", ProcessManager.FormatPriority(ProcessPriorityClass.BelowNormal));
        Assert.Equal("Низкий", ProcessManager.FormatPriority(ProcessPriorityClass.Idle));
        Assert.Equal("Реального времени", ProcessManager.FormatPriority(ProcessPriorityClass.RealTime));
        Assert.Equal("Неизвестно", ProcessManager.FormatPriority(null));
    }

    [Fact]
    public void ProcessManager_RefusesActionsOnProtectedProcesses()
    {
        int[] protectedPids = [0, 4, Environment.ProcessId];
        foreach (int pid in protectedPids)
        {
            var kill = ProcessManager.Kill(pid, entireTree: false);
            Assert.False(kill.Ok);
            Assert.False(string.IsNullOrWhiteSpace(kill.Error));

            var killTree = ProcessManager.Kill(pid, entireTree: true);
            Assert.False(killTree.Ok);
            Assert.False(string.IsNullOrWhiteSpace(killTree.Error));

            var prio = ProcessManager.SetPriority(pid, ProcessPriorityClass.BelowNormal);
            Assert.False(prio.Ok);
            Assert.False(string.IsNullOrWhiteSpace(prio.Error));

            var susp = ProcessManager.SetSuspended(pid, suspend: true);
            Assert.False(susp.Ok);
            Assert.False(string.IsNullOrWhiteSpace(susp.Error));
        }

        Assert.True(ProcessManager.IsProtectedProcess(0, "Idle"));
        Assert.True(ProcessManager.IsProtectedProcess(4, "System"));
        Assert.True(ProcessManager.IsProtectedProcess(Environment.ProcessId, "testhost"));
        Assert.True(ProcessManager.IsProtectedProcess(99999, "lsass"));
        Assert.True(ProcessManager.IsProtectedProcess(99999, "MsMpEng"));
        Assert.False(ProcessManager.IsProtectedProcess(99999, "notepad"));
    }
}
