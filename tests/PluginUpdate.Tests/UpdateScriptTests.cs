using revit_mcp_plugin.Core;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginUpdate.Tests;

public class UpdateScriptTests
{
    [Test]
    public async Task Apply_SwapsTheStagedKitIntoTheTarget()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sandbox = CreateSandbox();
        try
        {
            var target = Path.Combine(sandbox, "addins", "revit_mcp_plugin");
            Directory.CreateDirectory(target);
            await File.WriteAllTextAsync(Path.Combine(target, "RevitMCPPlugin.dll"), "old-dll");
            await File.WriteAllTextAsync(Path.Combine(target, "keep.txt"), "keep");
            var stage = Path.Combine(sandbox, "kit");
            Directory.CreateDirectory(stage);
            await File.WriteAllTextAsync(Path.Combine(stage, "RevitMCPPlugin.dll"), "new-dll");
            await File.WriteAllTextAsync(Path.Combine(stage, "added.txt"), "added");
            var pending = Path.Combine(sandbox, "pending.json");
            await File.WriteAllTextAsync(pending, "{ \"version\": \"1.0.0\" }");

            await RunHelperAsync(sandbox, target, stage, pending, "apply");

            await Assert.That(await File.ReadAllTextAsync(Path.Combine(target, "RevitMCPPlugin.dll"))).IsEqualTo("new-dll");
            await Assert.That(File.Exists(Path.Combine(target, "added.txt"))).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(target, "keep.txt"))).IsEqualTo("keep");
            await Assert.That(File.Exists(Path.Combine(target, ".swap-ready"))).IsFalse();
            await Assert.That(Directory.Exists(target + ".old")).IsFalse();
            await Assert.That(Directory.GetDirectories(Path.GetDirectoryName(target)).Length).IsEqualTo(1);
            await Assert.That(Directory.GetFiles(target).Length).IsEqualTo(3);
            await Assert.That(File.Exists(pending)).IsFalse();
            await Assert.That(ReadJournal(sandbox)).Contains("state=completed");
        }
        finally { UpdateLogicTests.TryDelete(sandbox); }
    }

    [Test]
    public async Task Apply_WaitsForTheAddInLockAndThenCompletesTheSwap()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sandbox = CreateSandbox();
        try
        {
            var target = Path.Combine(sandbox, "addins", "revit_mcp_plugin");
            Directory.CreateDirectory(target);
            var dll = Path.Combine(target, "RevitMCPPlugin.dll");
            await File.WriteAllTextAsync(dll, "old-dll");
            var stage = Path.Combine(sandbox, "kit");
            Directory.CreateDirectory(stage);
            await File.WriteAllTextAsync(Path.Combine(stage, "RevitMCPPlugin.dll"), "new-dll");

            using (var heldLock = new FileStream(dll, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var process = StartHelper(sandbox, target, stage, null, "apply", "-LockSeconds 90");
                await Task.Delay(2500);
                await Assert.That(process.HasExited).IsFalse();
                heldLock.Dispose();
                await process.WaitForExitAsync();
                await Assert.That(process.ExitCode).IsEqualTo(0);
            }

            await Assert.That(await File.ReadAllTextAsync(dll)).IsEqualTo("new-dll");
            await Assert.That(ReadJournal(sandbox)).Contains("state=completed");
        }
        finally { UpdateLogicTests.TryDelete(sandbox); }
    }

    [Test]
    public async Task Recovery_RestoresTheBackupWhenTheTargetIsMissing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sandbox = CreateSandbox();
        try
        {
            var target = Path.Combine(sandbox, "addins", "revit_mcp_plugin");
            var backup = target + ".old";
            Directory.CreateDirectory(backup);
            await File.WriteAllTextAsync(Path.Combine(backup, "RevitMCPPlugin.dll"), "old-dll");

            await RunHelperAsync(sandbox, target, null, null, "recover");

            await Assert.That(File.Exists(Path.Combine(target, "RevitMCPPlugin.dll"))).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(target, "RevitMCPPlugin.dll"))).IsEqualTo("old-dll");
            await Assert.That(Directory.Exists(backup)).IsFalse();
            await Assert.That(ReadJournal(sandbox)).Contains("state=recovered");
        }
        finally { UpdateLogicTests.TryDelete(sandbox); }
    }

    [Test]
    public async Task Recovery_PromotesTheCompletedCandidateWhenTheTargetIsMissing()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sandbox = CreateSandbox();
        try
        {
            var target = Path.Combine(sandbox, "addins", "revit_mcp_plugin");
            var candidate = target + ".update-abc";
            Directory.CreateDirectory(candidate);
            await File.WriteAllTextAsync(Path.Combine(candidate, "RevitMCPPlugin.dll"), "new-dll");
            await File.WriteAllTextAsync(Path.Combine(candidate, ".swap-ready"), "ready");

            await RunHelperAsync(sandbox, target, null, null, "recover");

            await Assert.That(File.Exists(Path.Combine(target, "RevitMCPPlugin.dll"))).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(target, "RevitMCPPlugin.dll"))).IsEqualTo("new-dll");
            await Assert.That(Directory.Exists(candidate)).IsFalse();
        }
        finally { UpdateLogicTests.TryDelete(sandbox); }
    }

    [Test]
    public async Task Recovery_ReplacesAnIncompleteTargetWithTheBackup()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sandbox = CreateSandbox();
        try
        {
            var target = Path.Combine(sandbox, "addins", "revit_mcp_plugin");
            var backup = target + ".old";
            Directory.CreateDirectory(target);
            await File.WriteAllTextAsync(Path.Combine(target, "partial.txt"), "partial");
            Directory.CreateDirectory(backup);
            await File.WriteAllTextAsync(Path.Combine(backup, "RevitMCPPlugin.dll"), "old-dll");

            await RunHelperAsync(sandbox, target, null, null, "recover");

            await Assert.That(File.Exists(Path.Combine(target, "RevitMCPPlugin.dll"))).IsTrue();
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(target, "RevitMCPPlugin.dll"))).IsEqualTo("old-dll");
            await Assert.That(Directory.Exists(backup)).IsFalse();
        }
        finally { UpdateLogicTests.TryDelete(sandbox); }
    }

    [Test]
    public async Task Recovery_CleansTheLeftoversWhenTheTargetIsHealthy()
    {
        if (!OperatingSystem.IsWindows()) return;
        var sandbox = CreateSandbox();
        try
        {
            var target = Path.Combine(sandbox, "addins", "revit_mcp_plugin");
            var backup = target + ".old";
            var candidate = target + ".update-stale";
            Directory.CreateDirectory(target);
            await File.WriteAllTextAsync(Path.Combine(target, "RevitMCPPlugin.dll"), "old-dll");
            Directory.CreateDirectory(backup);
            Directory.CreateDirectory(candidate);

            await RunHelperAsync(sandbox, target, null, null, "recover");

            await Assert.That(File.Exists(Path.Combine(target, "RevitMCPPlugin.dll"))).IsTrue();
            await Assert.That(Directory.Exists(backup)).IsFalse();
            await Assert.That(Directory.Exists(candidate)).IsFalse();
        }
        finally { UpdateLogicTests.TryDelete(sandbox); }
    }

    private static string CreateSandbox()
    {
        var sandbox = Path.Combine(Path.GetTempPath(), "plugin-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(sandbox, "addins"));
        return sandbox;
    }

    private static Process StartHelper(string sandbox, string target, string stage, string pending, string action, string extra)
    {
        var script = Path.Combine(sandbox, "apply-plugin-update.ps1");
        File.WriteAllText(script, UpdateScript.ApplyKit);
        var arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\""
            + " -Target \"" + target + "\""
            + " -Log \"" + Path.Combine(sandbox, "apply.log") + "\""
            + " -Journal \"" + Path.Combine(sandbox, "swap-journal.txt") + "\""
            + " -Action \"" + action + "\"";
        if (!string.IsNullOrEmpty(stage)) arguments += " -Stage \"" + stage + "\"";
        if (!string.IsNullOrEmpty(pending)) arguments += " -Pending \"" + pending + "\"";
        if (!string.IsNullOrEmpty(extra)) arguments += " " + extra;
        var info = new ProcessStartInfo("powershell.exe", arguments) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        return Process.Start(info);
    }

    private static async Task<int> RunHelperAsync(string sandbox, string target, string stage, string pending, string action)
    {
        using (var process = StartHelper(sandbox, target, stage, pending, action, null))
        {
            var output = await process.StandardOutput.ReadToEndAsync();
            var error = await process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new InvalidOperationException("the kit helper exited with " + process.ExitCode + ": " + output + error);
            return process.ExitCode;
        }
    }

    private static string ReadJournal(string sandbox)
    {
        var journal = Path.Combine(sandbox, "swap-journal.txt");
        return File.Exists(journal) ? File.ReadAllText(journal) : string.Empty;
    }
}
