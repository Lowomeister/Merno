// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright © 2026 Merno contributors

#nullable enable

using System.IO.Pipes;
using System.Security.AccessControl;
using Merno.Core;

namespace Merno.Tests;

/// <summary>Значки: MSI-продукты без DisplayIcon, имена Appx, поддомены GitHub и канал helper-процесса.</summary>
public class IconResolutionTests
{
    [Theory]
    [InlineData("MsiExec.exe /X{8B5049E4-77C4-4637-825C-77C6C1080778}", "{8B5049E4-77C4-4637-825C-77C6C1080778}")]
    [InlineData("MsiExec.exe /I{00E7FE65-2A5B-42F9-844F-E6CF421A59BA}", "{00E7FE65-2A5B-42F9-844F-E6CF421A59BA}")]
    [InlineData("\"C:\\Windows\\System32\\msiexec.exe\" /X{FC681062-00FC-3E42-98D1-2B1A9AF642A3}", "{FC681062-00FC-3E42-98D1-2B1A9AF642A3}")]
    public void MsiProductCodeIsParsedFromUninstallCommand(string cmd, string expected) =>
        Assert.Equal(expected, Uninstall.MsiProductCode(cmd));

    [Theory]
    [InlineData("C:\\App\\uninstall.exe --quiet")]
    [InlineData("MsiExec.exe /Xnot-a-guid")]
    [InlineData("")]
    [InlineData(null)]
    public void MsiProductCodeIgnoresNonMsiOrMalformedCommands(string? cmd) =>
        Assert.Null(Uninstall.MsiProductCode(cmd));

    [Fact]
    public void AppxDisplayNamePrefersLiteralManifestName()
    {
        Assert.Equal("ChatGPT", Uninstall.AppxDisplayName("Codex", "ChatGPT"));
        Assert.Equal("Codex", Uninstall.AppxDisplayName("Codex", "ms-resource:AppName"));
        Assert.Equal("Codex", Uninstall.AppxDisplayName("Codex", " "));
        Assert.Equal("Codex", Uninstall.AppxDisplayName("Codex", null));
    }

    [Fact]
    public void GithubSubdomainGetsFaviconCandidatesNotRepositoryOwner()
    {
        var subdomain = Apps.IconCandidateUrls("https://cli.github.com/");

        Assert.Contains(subdomain, u => u.Contains("google.com/s2/favicons", StringComparison.Ordinal));
        Assert.DoesNotContain(subdomain, u => u.StartsWith("https://github.com/", StringComparison.Ordinal));
        Assert.Contains("https://github.com/cli.png?size=128", Apps.IconCandidateUrls("https://github.com/cli/cli"));
    }

    [Fact]
    public async Task HelperPipeAllowsMediumIntegrityUser()
    {
        string name = "Merno.Test." + Guid.NewGuid().ToString("N");
        var security = Helper.CreateHelperPipeSecurity();
        Assert.Contains("BU", security.GetSecurityDescriptorSddlForm(AccessControlSections.Access));

        using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 65536, 65536, security);
        using var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        var waiting = server.WaitForConnectionAsync(timeout.Token);
        await client.ConnectAsync(5000, timeout.Token);
        await waiting;
        Assert.True(server.IsConnected);
    }
}
