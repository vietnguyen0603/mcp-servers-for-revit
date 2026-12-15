using revit_mcp_plugin.Core;
using System;
using System.Collections.Generic;
using System.IO;
using TUnit.Assertions;
using TUnit.Core;

namespace PluginUpdate.Tests;

public class UpdateLogicTests
{
    [Test] public async Task Configuration_Missing_UsesAutoUpdateAndDefaultFeed() { var config = UpdateLogic.ReadConfiguration(null); await Assert.That(config.AutoUpdate).IsTrue(); await Assert.That(config.FeedUrl).IsEqualTo("http://172.16.20.5/opencode-updates/mcp-revit/win"); }
    [Test] public async Task Configuration_KillSwitchAndUrls_AreRead() { var config = UpdateLogic.ReadConfiguration("{ 'autoUpdate': false, 'feedUrl': 'https://feed.example/path/', 'serverUrl': 'http://server.example/' }"); await Assert.That(config.AutoUpdate).IsFalse(); await Assert.That(config.FeedUrl).IsEqualTo("https://feed.example/path"); await Assert.That(config.ServerUrl).IsEqualTo("http://server.example"); }
    [Test] public async Task Configuration_Malformed_UsesSafeDefaults() { var config = UpdateLogic.ReadConfiguration("{"); await Assert.That(config.AutoUpdate).IsTrue(); await Assert.That(config.FeedUrl).IsEqualTo("http://172.16.20.5/opencode-updates/mcp-revit/win"); }
    [Test] public async Task VersionComparison_UsesSemVerPrereleaseOrdering() { await Assert.That(UpdateLogic.IsStrictlyNewer("1.2.3", "1.2.3-rc.1")).IsTrue(); await Assert.That(UpdateLogic.IsStrictlyNewer("1.2.3-rc.2", "1.2.3-rc.10")).IsFalse(); await Assert.That(UpdateLogic.IsStrictlyNewer("1.2.4", "1.2.3+build.9")).IsTrue(); }
    [Test] public async Task VersionComparison_RejectsInvalidAndDowngradeVersions() { await Assert.That(UpdateLogic.IsStrictlyNewer("../../escape", "1.2.3")).IsFalse(); await Assert.That(UpdateLogic.IsStrictlyNewer("1.2.2", "1.2.3")).IsFalse(); }
    [Test] public async Task StagingPath_AllowsOnlySemanticVersions() { await Assert.That(UpdateLogic.GetStagingKitPath("C:/updates", "1.2.3")).Contains("1.2.3"); await Assert.That(UpdateLogic.GetStagingKitPath("C:/updates", "../outside")).IsNull(); }

    [Test] public async Task SwapPaths_UseACanonicalBackupAndCandidatePrefix()
    {
        var paths = UpdateLogic.GetPluginSwapPaths(@"C:\Users\v\AppData\Roaming\Autodesk\Revit\Addins\2025\revit_mcp_plugin");
        await Assert.That(paths.Target).IsEqualTo(@"C:\Users\v\AppData\Roaming\Autodesk\Revit\Addins\2025\revit_mcp_plugin");
        await Assert.That(paths.Backup).IsEqualTo(@"C:\Users\v\AppData\Roaming\Autodesk\Revit\Addins\2025\revit_mcp_plugin.old");
        await Assert.That(paths.CandidatePrefix).IsEqualTo("revit_mcp_plugin.update-");
        await Assert.That(paths.Parent).IsEqualTo(@"C:\Users\v\AppData\Roaming\Autodesk\Revit\Addins\2025");
        await Assert.That(paths.Name).IsEqualTo("revit_mcp_plugin");
    }

    [Test] public async Task SwapPaths_RejectAnEmptyTarget()
    {
        await Assert.That(UpdateLogic.GetPluginSwapPaths(null)).IsNull();
        await Assert.That(UpdateLogic.GetPluginSwapPaths("   ")).IsNull();
    }

    [Test] public async Task CandidateFolders_AreMatchedByPrefixOnly()
    {
        var root = Path.Combine(Path.GetTempPath(), "plugin-update-candidates-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var target = Path.Combine(root, "revit_mcp_plugin");
            var paths = UpdateLogic.GetPluginSwapPaths(target);
            Directory.CreateDirectory(target);
            Directory.CreateDirectory(target + ".update-aaa");
            Directory.CreateDirectory(target + ".update-bbb");
            Directory.CreateDirectory(target + ".old");
            Directory.CreateDirectory(Path.Combine(root, "other_plugin"));
            var candidates = UpdateLogic.FindCandidateFolders(paths);
            await Assert.That(candidates.Count).IsEqualTo(2);
            await Assert.That(UpdateLogic.IsCandidateFolderName("revit_mcp_plugin.update-aaa", paths)).IsTrue();
            await Assert.That(UpdateLogic.IsCandidateFolderName("revit_mcp_plugin.old", paths)).IsFalse();
            await Assert.That(UpdateLogic.IsCandidateFolderName("other_plugin", paths)).IsFalse();
        }
        finally { TryDelete(root); }
    }

    [Test] public async Task RecoveryAction_RestoresTheBackupWhenTheTargetIsMissing()
    {
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(false, false, true, false)).IsEqualTo(PluginRecoveryAction.RestoreBackup);
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(false, false, false, true)).IsEqualTo(PluginRecoveryAction.PromoteCandidate);
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(false, false, false, false)).IsEqualTo(PluginRecoveryAction.PreserveForManualRecovery);
    }

    [Test] public async Task RecoveryAction_ReplacesAnUnhealthyTargetFromTheBackup()
    {
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(true, false, true, false)).IsEqualTo(PluginRecoveryAction.RestoreBackup);
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(true, false, false, false)).IsEqualTo(PluginRecoveryAction.PreserveForManualRecovery);
    }

    [Test] public async Task RecoveryAction_CleansLeftoversWhenTheTargetIsHealthy()
    {
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(true, true, true, false)).IsEqualTo(PluginRecoveryAction.CleanStaleArtifacts);
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(true, true, false, true)).IsEqualTo(PluginRecoveryAction.CleanStaleArtifacts);
        await Assert.That(UpdateLogic.GetPluginRecoveryAction(true, true, false, false)).IsEqualTo(PluginRecoveryAction.None);
    }

    [Test] public async Task SwapSteps_PutTheBackupBeforeTheCandidate()
    {
        var steps = UpdateLogic.GetSwapSteps();
        await Assert.That(steps.Length).IsEqualTo(3);
        await Assert.That(steps[0]).IsEqualTo(PluginSwapStep.MoveTargetToBackup);
        await Assert.That(steps[1]).IsEqualTo(PluginSwapStep.MoveCandidateToTarget);
        await Assert.That(steps[2]).IsEqualTo(PluginSwapStep.DeleteBackup);
    }

    internal static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
    }
}
