using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
namespace revit_mcp_plugin.Core
{
    public static class UpdateLogic
    {
        public const string DefaultFeedUrl = "http://172.16.20.5/opencode-updates/mcp-revit/win/";
        public const string BackupSuffix = ".old";
        public const string CandidateInfix = ".update-";
        public static UpdateConfiguration ReadConfiguration(string json)
        {
            var result = new UpdateConfiguration { AutoUpdate = true, FeedUrl = NormalizeUrl(DefaultFeedUrl) };
            if (string.IsNullOrWhiteSpace(json)) return result;
            try { var settings = JObject.Parse(json); result.AutoUpdate = settings.Value<bool?>("autoUpdate") != false; var feedUrl = settings.Value<string>("feedUrl"); result.FeedUrl = feedUrl != null && feedUrl.Trim().Length == 0 ? null : NormalizeUrl(feedUrl ?? DefaultFeedUrl); result.ServerUrl = NormalizeUrl(settings.Value<string>("serverUrl")); } catch { }
            return result;
        }
        public static string NormalizeUrl(string value) { if (string.IsNullOrWhiteSpace(value)) return null; Uri uri; if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null; return uri.AbsoluteUri.TrimEnd('/'); }
        public static bool IsStrictlyNewer(string candidate, string installed) { return CompareVersion(candidate, installed) > 0; }
        public static int CompareVersion(string candidate, string installed) { SemVer a, b; return SemVer.TryParse(candidate, out a) && SemVer.TryParse(installed, out b) ? a.CompareTo(b) : -1; }
        public static string GetStagingKitPath(string stageRoot, string version) { return IsValidVersion(version) ? Path.Combine(stageRoot, version, "kit") : null; }
        public static bool IsValidVersion(string version) { SemVer parsed; return SemVer.TryParse(version, out parsed); }

        public static PluginSwapPaths GetPluginSwapPaths(string target)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            var trimmed = target.TrimEnd('\\', '/');
            var separator = LastSeparator(trimmed);
            var name = separator < 0 ? trimmed : trimmed.Substring(separator + 1);
            return new PluginSwapPaths
            {
                Target = trimmed,
                Backup = trimmed + BackupSuffix,
                CandidatePrefix = name + CandidateInfix,
                Parent = separator < 0 ? string.Empty : trimmed.Substring(0, separator),
                Name = name
            };
        }

        private static int LastSeparator(string value)
        {
            for (var index = value.Length - 1; index >= 0; index--)
            {
                var character = value[index];
                if (character == '\\' || character == '/') return index;
            }
            return -1;
        }

        public static bool IsCandidateFolderName(string name, PluginSwapPaths paths)
        {
            if (paths == null || string.IsNullOrEmpty(name) || string.IsNullOrEmpty(paths.CandidatePrefix)) return false;
            return name.StartsWith(paths.CandidatePrefix, StringComparison.OrdinalIgnoreCase);
        }

        public static List<string> FindCandidateFolders(PluginSwapPaths paths)
        {
            var result = new List<string>();
            if (paths == null || string.IsNullOrEmpty(paths.Parent) || !Directory.Exists(paths.Parent)) return result;
            foreach (var directory in Directory.GetDirectories(paths.Parent))
            {
                if (IsCandidateFolderName(Path.GetFileName(directory), paths)) result.Add(directory);
            }
            result.Sort(StringComparer.OrdinalIgnoreCase);
            return result;
        }

        public static PluginRecoveryAction GetPluginRecoveryAction(bool targetExists, bool targetHealthy, bool backupExists, bool candidateExists)
        {
            if (!targetExists)
            {
                if (backupExists) return PluginRecoveryAction.RestoreBackup;
                if (candidateExists) return PluginRecoveryAction.PromoteCandidate;
                return PluginRecoveryAction.PreserveForManualRecovery;
            }
            if (!targetHealthy) return backupExists ? PluginRecoveryAction.RestoreBackup : PluginRecoveryAction.PreserveForManualRecovery;
            if (backupExists || candidateExists) return PluginRecoveryAction.CleanStaleArtifacts;
            return PluginRecoveryAction.None;
        }

        public static PluginSwapStep[] GetSwapSteps()
        {
            return new[] { PluginSwapStep.MoveTargetToBackup, PluginSwapStep.MoveCandidateToTarget, PluginSwapStep.DeleteBackup };
        }

        private sealed class SemVer : IComparable<SemVer>
        {
            private readonly int _major, _minor, _patch; private readonly string[] _preRelease;
            private SemVer(int major, int minor, int patch, string[] preRelease) { _major = major; _minor = minor; _patch = patch; _preRelease = preRelease; }
            public static bool TryParse(string value, out SemVer result) { result = null; if (string.IsNullOrWhiteSpace(value)) return false; var parts = value.Split('+')[0].Split(new[] { '-' }, 2); var core = parts[0].Split('.'); int major, minor, patch; if (core.Length != 3 || !Number(core[0], out major) || !Number(core[1], out minor) || !Number(core[2], out patch)) return false; string[] pre = null; if (parts.Length == 2) { pre = parts[1].Split('.'); foreach (var item in pre) if (item.Length == 0 || !Identifier(item) || (Digits(item) && item.Length > 1 && item[0] == '0')) return false; } result = new SemVer(major, minor, patch, pre); return true; }
            public int CompareTo(SemVer other) { var value = _major.CompareTo(other._major); if (value != 0) return value; value = _minor.CompareTo(other._minor); if (value != 0) return value; value = _patch.CompareTo(other._patch); if (value != 0) return value; if (_preRelease == null) return other._preRelease == null ? 0 : 1; if (other._preRelease == null) return -1; for (var i = 0; i < _preRelease.Length && i < other._preRelease.Length; i++) { value = PreCompare(_preRelease[i], other._preRelease[i]); if (value != 0) return value; } return _preRelease.Length.CompareTo(other._preRelease.Length); }
            private static bool Number(string value, out int number) { number = 0; return !string.IsNullOrEmpty(value) && !(value.Length > 1 && value[0] == '0') && int.TryParse(value, out number) && number >= 0; }
            private static int PreCompare(string left, string right) { var leftNumeric = Digits(left); var rightNumeric = Digits(right); if (leftNumeric && rightNumeric) return int.Parse(left).CompareTo(int.Parse(right)); if (leftNumeric) return -1; if (rightNumeric) return 1; return string.CompareOrdinal(left, right); }
            private static bool Digits(string value) { foreach (var character in value) if (character < '0' || character > '9') return false; return value.Length > 0; }
            private static bool Identifier(string value) { foreach (var character in value) if (!(character >= '0' && character <= '9') && !(character >= 'A' && character <= 'Z') && !(character >= 'a' && character <= 'z') && character != '-') return false; return true; }
        }
    }
    public sealed class UpdateConfiguration { public bool AutoUpdate { get; set; } public string FeedUrl { get; set; } public string ServerUrl { get; set; } }
    public sealed class PluginSwapPaths { public string Target { get; set; } public string Backup { get; set; } public string CandidatePrefix { get; set; } public string Parent { get; set; } public string Name { get; set; } }
    public enum PluginRecoveryAction { None, RestoreBackup, PromoteCandidate, CleanStaleArtifacts, PreserveForManualRecovery }
    public enum PluginSwapStep { MoveTargetToBackup, MoveCandidateToTarget, DeleteBackup }
}
