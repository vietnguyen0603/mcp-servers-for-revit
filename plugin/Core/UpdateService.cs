using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using revit_mcp_plugin.UI;
using revit_mcp_plugin.Utils;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;

namespace revit_mcp_plugin.Core
{
    public enum UpdateStatus { NotConfigured, Checking, UpToDate, Available, Downloading, Staged, Unreachable, NotInstalled }

    public sealed class UpdateComponent
    {
        public string InstalledVersion { get; set; }
        public string LatestVersion { get; set; }
        public UpdateStatus Status { get; set; }
    }

    public sealed class UpdateSnapshot
    {
        public UpdateComponent Server { get; } = new UpdateComponent();
        public UpdateComponent Plugin { get; } = new UpdateComponent();
        public UpdateComponent CommandSet { get; } = new UpdateComponent();
        public bool AutoUpdate { get; set; }
        public DateTime? LastChecked { get; set; }
        public bool FeedUnavailable { get; set; }
    }

    public sealed class UpdateService
    {
        public const string DefaultFeedUrl = UpdateLogic.DefaultFeedUrl;
        private const int CheckTimeoutMilliseconds = 10000;
        private readonly string _pluginDirectory;
        private readonly string _commandsDirectory;
        private readonly string _settingsPath;
        private readonly object _gate = new object();
        private readonly UpdateSnapshot _snapshot = new UpdateSnapshot();
        private string _revitYear;
        private bool _started;
        private string _pluginAsset;
        private string _pluginHash;
        private string _serverLatest;

        public static UpdateService Instance { get; } = new UpdateService(PathManager.GetAppDataDirectoryPath(), PathManager.GetCommandsDirectoryPath());
        public event EventHandler Changed;

        private UpdateService(string pluginDirectory, string commandsDirectory)
        {
            _pluginDirectory = pluginDirectory;
            _commandsDirectory = commandsDirectory;
            _settingsPath = Path.Combine(pluginDirectory, CommandSetUpdater.SettingsFileName);
            _snapshot.AutoUpdate = ReadAutoUpdate();
            _snapshot.Plugin.InstalledVersion = Assembly.GetExecutingAssembly().GetName().Version.ToString(3);
            _snapshot.Server.Status = UpdateStatus.Checking;
            _snapshot.Plugin.Status = UpdateStatus.Checking;
            _snapshot.CommandSet.Status = UpdateStatus.NotConfigured;
        }

        public UpdateSnapshot Snapshot { get { return _snapshot; } }

        public void Start(string revitYear)
        {
            lock (_gate)
            {
                if (_started) return;
                _started = true;
                _revitYear = revitYear;
            }
            _ = Task.Run(async () =>
            {
                RunStartupRecovery();
                await Task.Delay(2000).ConfigureAwait(false);
                if (ReadAutoUpdate()) await CheckAndDownloadAsync(true).ConfigureAwait(false);
            });
        }

        public void SetAutoUpdate(bool enabled)
        {
            try
            {
                JObject settings = File.Exists(_settingsPath) ? JObject.Parse(File.ReadAllText(_settingsPath)) : new JObject();
                settings["autoUpdate"] = enabled;
                var temporary = _settingsPath + ".tmp";
                File.WriteAllText(temporary, settings.ToString(Formatting.Indented));
                if (File.Exists(_settingsPath)) File.Replace(temporary, _settingsPath, null); else File.Move(temporary, _settingsPath);
                _snapshot.AutoUpdate = enabled;
                NotifyChanged();
            }
            catch { }
        }

        public async Task CheckAsync()
        {
            try
            {
                SetChecking();
                var feed = ReadFeedUrl();
                var serverUrl = ReadServerUrl();
                if (string.IsNullOrEmpty(feed))
                {
                    _snapshot.Server.Status = UpdateStatus.NotConfigured;
                    _snapshot.Plugin.Status = UpdateStatus.NotConfigured;
                    SetCommandSetNotConfigured();
                    CompleteCheck();
                    return;
                }

                var feedTask = ReadLatestAsync(feed);
                var serverVersionTask = Task.Run(() => ReadServerVersion());
                var commandTask = string.IsNullOrEmpty(serverUrl) || string.IsNullOrEmpty(_revitYear)
                    ? Task.FromResult<CommandManifest>(null)
                    : ReadCommandManifestAsync(serverUrl, _revitYear);
                await serverVersionTask.ConfigureAwait(false);
                _snapshot.Server.InstalledVersion = serverVersionTask.Result;
                try
                {
                    ApplyFeed(await feedTask.ConfigureAwait(false));
                }
                catch
                {
                    _snapshot.FeedUnavailable = true;
                    _snapshot.Server.Status = string.IsNullOrEmpty(_snapshot.Server.InstalledVersion) ? UpdateStatus.NotInstalled : UpdateStatus.Unreachable;
                    _snapshot.Plugin.Status = UpdateStatus.Unreachable;
                }
                try
                {
                    ApplyCommandManifest(await commandTask.ConfigureAwait(false), serverUrl);
                }
                catch
                {
                    if (!string.IsNullOrEmpty(serverUrl)) _snapshot.CommandSet.Status = UpdateStatus.Unreachable;
                }
                CompleteCheck();
            }
            catch { CompleteCheck(); }
        }

        public async Task CheckAndDownloadAsync(bool automatic)
        {
            await CheckAsync().ConfigureAwait(false);
            if (_snapshot.FeedUnavailable) return;
            if (_snapshot.CommandSet.Status == UpdateStatus.Available) await UpdateCommandSetAsync(automatic).ConfigureAwait(false);
            if (_snapshot.Server.Status == UpdateStatus.Available) await UpdateServerAsync(automatic).ConfigureAwait(false);
            if (_snapshot.Plugin.Status == UpdateStatus.Available) await UpdatePluginAsync(automatic).ConfigureAwait(false);
        }

        public async Task UpdateServerAsync(bool automatic)
        {
            if (_snapshot.Server.Status != UpdateStatus.Available || string.IsNullOrEmpty(_serverLatest)) return;
            _snapshot.Server.Status = UpdateStatus.Downloading;
            NotifyChanged();
            bool started = await Task.Run(() => StartDetached(ServerExecutablePath, "upgrade")).ConfigureAwait(false);
            _snapshot.Server.Status = started ? UpdateStatus.Staged : UpdateStatus.Unreachable;
            NotifyChanged();
            if (started && automatic) ShowToast("Server " + _serverLatest + " staged — applies on next start", PluginToastKind.Warning);
        }

        public async Task UpdatePluginAsync(bool automatic)
        {
            if (_snapshot.Plugin.Status != UpdateStatus.Available || string.IsNullOrEmpty(_pluginAsset)) return;
            _snapshot.Plugin.Status = UpdateStatus.Downloading;
            NotifyChanged();
            bool staged = await Task.Run(() => DownloadAndStagePlugin(ReadFeedUrl(), _pluginAsset, _pluginHash)).ConfigureAwait(false);
            _snapshot.Plugin.Status = staged ? UpdateStatus.Staged : UpdateStatus.Unreachable;
            NotifyChanged();
            if (staged && automatic) ShowToast("Plugin " + _snapshot.Plugin.LatestVersion + " downloaded — installs when Revit restarts", PluginToastKind.Warning);
        }

        public async Task UpdateCommandSetAsync(bool automatic)
        {
            if (_snapshot.CommandSet.Status != UpdateStatus.Available) return;
            _snapshot.CommandSet.Status = UpdateStatus.Downloading;
            NotifyChanged();
            var previous = _snapshot.CommandSet.InstalledVersion;
            await Task.Run(() => { try { new CommandSetUpdater(_pluginDirectory, _commandsDirectory, _ => { }).EnsureLatest(_revitYear); } catch { } }).ConfigureAwait(false);
            var source = new CommandSetUpdater(_pluginDirectory, _commandsDirectory, _ => { }).GetSource(_revitYear);
            bool installed = source.IsManaged && string.Equals(source.Version, _snapshot.CommandSet.LatestVersion, StringComparison.OrdinalIgnoreCase);
            _snapshot.CommandSet.InstalledVersion = source.Version;
            _snapshot.CommandSet.Status = installed ? UpdateStatus.Staged : UpdateStatus.Unreachable;
            NotifyChanged();
            if (installed && automatic && !string.Equals(previous, source.Version, StringComparison.OrdinalIgnoreCase)) ShowToast("Command Set " + source.Version + " installed — applies next Revit session", PluginToastKind.Success);
        }

        public void SchedulePluginInstallOnShutdown()
        {
            try
            {
                var version = ReadStagedPluginVersion();
                var staged = UpdateLogic.GetStagingKitPath(PluginStageRoot, version);
                var loadedDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                if (string.IsNullOrEmpty(staged) || !Directory.Exists(staged) || CompareVersion(version, _snapshot.Plugin.InstalledVersion) <= 0 || string.IsNullOrEmpty(loadedDirectory)) return;
                var script = WriteHelperScript(staged);
                var process = new ProcessStartInfo("powershell.exe", HelperArguments(script, staged, loadedDirectory, false)) { UseShellExecute = true, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                Process.Start(process);
            }
            catch { }
        }

        private void RunStartupRecovery()
        {
            try
            {
                var target = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
                var paths = UpdateLogic.GetPluginSwapPaths(target);
                if (paths == null) return;
                var targetExists = Directory.Exists(paths.Target);
                var targetHealthy = targetExists && File.Exists(Path.Combine(paths.Target, "RevitMCPPlugin.dll"));
                var backupExists = Directory.Exists(paths.Backup);
                var candidates = UpdateLogic.FindCandidateFolders(paths);
                var action = UpdateLogic.GetPluginRecoveryAction(targetExists, targetHealthy, backupExists, candidates.Count > 0);
                LogKit("startup recovery action " + action + " for " + paths.Target);
                if (action == PluginRecoveryAction.CleanStaleArtifacts)
                {
                    RemoveBestEffort(paths.Backup, "stale backup");
                    foreach (var candidate in candidates) RemoveBestEffort(candidate, "stale candidate");
                    return;
                }
                if (action == PluginRecoveryAction.None) return;
                var script = WriteHelperScript(null);
                var process = new ProcessStartInfo("powershell.exe", HelperArguments(script, null, paths.Target, true)) { UseShellExecute = true, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                Process.Start(process);
                LogKit("startup recovery delegated to the detached helper");
            }
            catch (Exception error) { LogKit("startup recovery failed: " + error.Message); }
        }

        private static string WriteHelperScript(string staged)
        {
            Directory.CreateDirectory(PluginStageRoot);
            var script = Path.Combine(string.IsNullOrEmpty(staged) ? PluginStageRoot : Path.GetDirectoryName(staged), "apply-plugin-update.ps1");
            File.WriteAllText(script, UpdateScript.ApplyKit);
            return script;
        }

        private static string HelperArguments(string script, string staged, string target, bool recoverOnly)
        {
            var arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\" -Target \"" + target + "\" -Pending \"" + PluginPendingPath + "\" -Log \"" + Path.Combine(PluginStageRoot, "apply.log") + "\" -Journal \"" + PluginJournalPath + "\" -Action \"" + (recoverOnly ? "recover" : "apply") + "\"";
            if (!string.IsNullOrEmpty(staged)) arguments += " -Stage \"" + staged + "\"";
            return arguments;
        }

        private static void RemoveBestEffort(string path, string label)
        {
            try { if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) return; Directory.Delete(path, true); LogKit(label + " removed: " + path); }
            catch (Exception error) { LogKit(label + " retained (" + error.Message + "): " + path); }
        }

        private static void LogKit(string message)
        {
            try
            {
                Directory.CreateDirectory(PluginStageRoot);
                File.AppendAllText(Path.Combine(PluginStageRoot, "apply.log"), DateTime.Now.ToString("o") + " " + message + Environment.NewLine);
            }
            catch { }
        }

        private void SetChecking()
        {
            _snapshot.FeedUnavailable = false;
            _snapshot.Plugin.Status = UpdateStatus.Checking;
            _snapshot.Server.Status = string.IsNullOrEmpty(_snapshot.Server.InstalledVersion) ? UpdateStatus.NotInstalled : UpdateStatus.Checking;
            _snapshot.CommandSet.Status = string.IsNullOrEmpty(ReadServerUrl()) ? UpdateStatus.NotConfigured : UpdateStatus.Checking;
            NotifyChanged();
        }

        private void ApplyFeed(LatestManifest manifest)
        {
            _serverLatest = manifest.Version;
            _snapshot.Server.LatestVersion = manifest.Version;
            _snapshot.Plugin.LatestVersion = manifest.Version;
            _pluginAsset = "mcp-servers-for-revit-" + manifest.Version + "-Revit" + _revitYear + ".zip";
            _pluginHash = manifest.FindHash(_pluginAsset);
            _snapshot.Server.Status = string.IsNullOrEmpty(_snapshot.Server.InstalledVersion) ? UpdateStatus.NotInstalled : (CompareVersion(manifest.Version, _snapshot.Server.InstalledVersion) > 0 ? UpdateStatus.Available : UpdateStatus.UpToDate);
            _snapshot.Plugin.Status = string.IsNullOrEmpty(_pluginHash) ? UpdateStatus.Unreachable : (CompareVersion(manifest.Version, _snapshot.Plugin.InstalledVersion) > 0 ? UpdateStatus.Available : UpdateStatus.UpToDate);
        }

        private void ApplyCommandManifest(CommandManifest manifest, string serverUrl)
        {
            if (manifest == null) { SetCommandSetNotConfigured(); return; }
            var source = new CommandSetUpdater(_pluginDirectory, _commandsDirectory, _ => { }).GetSource(_revitYear);
            _snapshot.CommandSet.InstalledVersion = source.Version;
            _snapshot.CommandSet.LatestVersion = manifest.Version;
            _snapshot.CommandSet.Status = CompareVersion(manifest.Version, source.Version) > 0 ? UpdateStatus.Available : UpdateStatus.UpToDate;
        }

        private void SetCommandSetNotConfigured() { _snapshot.CommandSet.Status = UpdateStatus.NotConfigured; }
        private void CompleteCheck() { _snapshot.LastChecked = DateTime.Now; NotifyChanged(); }

        private string ReadFeedUrl()
        {
            return ReadConfiguration().FeedUrl;
        }

        private string ReadServerUrl()
        {
            return ReadConfiguration().ServerUrl;
        }

        private bool ReadAutoUpdate()
        {
            return ReadConfiguration().AutoUpdate;
        }

        private UpdateConfiguration ReadConfiguration()
        {
            try { return UpdateLogic.ReadConfiguration(File.Exists(_settingsPath) ? File.ReadAllText(_settingsPath) : null); }
            catch { return UpdateLogic.ReadConfiguration(null); }
        }

        private async Task<LatestManifest> ReadLatestAsync(string feed)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(CheckTimeoutMilliseconds) })
            {
                var response = await http.GetAsync(feed + "/latest.yml").ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return LatestManifest.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        private async Task<CommandManifest> ReadCommandManifestAsync(string serverUrl, string year)
        {
            using (var http = new HttpClient { Timeout = TimeSpan.FromMilliseconds(CheckTimeoutMilliseconds) })
            {
                var response = await http.GetAsync(serverUrl + "/commandset/" + year + "/manifest.json").ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return JsonConvert.DeserializeObject<CommandManifest>(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            }
        }

        private bool DownloadAndStagePlugin(string feed, string asset, string expectedHash)
        {
            try
            {
                var version = _snapshot.Plugin.LatestVersion;
                if (!UpdateLogic.IsValidVersion(version)) return false;
                var root = Path.Combine(PluginStageRoot, version);
                var kit = Path.Combine(root, "kit");
                Directory.CreateDirectory(root);
                using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) })
                {
                    var bytes = http.GetByteArrayAsync(feed + "/" + asset).GetAwaiter().GetResult();
                    if (!FixedEquals(Sha512Base64(bytes), expectedHash)) return false;
                    var temporary = Path.Combine(root, ".staging-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        using (var stream = new MemoryStream(bytes)) using (var archive = new ZipArchive(stream, ZipArchiveMode.Read)) archive.ExtractToDirectory(temporary);
                        var content = Directory.Exists(Path.Combine(temporary, "revit_mcp_plugin")) ? Path.Combine(temporary, "revit_mcp_plugin") : temporary;
                        if (!File.Exists(Path.Combine(content, "RevitMCPPlugin.dll"))) return false;
                        if (Directory.Exists(kit)) Directory.Delete(kit, true);
                        Directory.Move(content, kit);
                        if (!string.Equals(content, temporary, StringComparison.OrdinalIgnoreCase) && Directory.Exists(temporary)) Directory.Delete(temporary, true);
                        WriteStagedPluginVersion(version);
                        return true;
                    }
                    finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
                }
            }
            catch { return false; }
        }

        private static string Sha512Base64(byte[] bytes) { using (var hash = SHA512.Create()) return Convert.ToBase64String(hash.ComputeHash(bytes)); }
        private static bool FixedEquals(string actual, string expected) { return !string.IsNullOrEmpty(expected) && string.Equals(actual, expected.Trim(), StringComparison.Ordinal); }
        private static bool StartDetached(string file, string arguments)
        {
            try { if (!File.Exists(file)) return false; Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = true, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden }); return true; } catch { return false; }
        }
        private static int CompareVersion(string latest, string installed) { return UpdateLogic.CompareVersion(latest, installed); }
        private static string ReadServerVersion()
        {
            try
            {
                if (!File.Exists(ServerExecutablePath)) return null;
                using (var process = Process.Start(new ProcessStartInfo(ServerExecutablePath, "--version") { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true }))
                {
                    if (!process.WaitForExit(CheckTimeoutMilliseconds)) { try { process.Kill(); } catch { } return null; }
                    return process.StandardOutput.ReadToEnd().Trim().TrimStart('v');
                }
            }
            catch { return null; }
        }
        private static string ServerExecutablePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "revit-mcp", "revit-mcp.exe"); } }
        private static string PluginStageRoot { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "revit-mcp", "plugin-updates"); } }
        private static string PluginPendingPath { get { return Path.Combine(PluginStageRoot, "pending.json"); } }
        private static string PluginJournalPath { get { return Path.Combine(PluginStageRoot, "swap-journal.txt"); } }
        private static void WriteStagedPluginVersion(string version)
        {
            Directory.CreateDirectory(PluginStageRoot);
            var temporary = PluginPendingPath + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(new { version = version }));
            if (File.Exists(PluginPendingPath)) File.Replace(temporary, PluginPendingPath, null); else File.Move(temporary, PluginPendingPath);
        }
        private static string ReadStagedPluginVersion()
        {
            try
            {
                var version = JObject.Parse(File.ReadAllText(PluginPendingPath)).Value<string>("version");
                var kit = UpdateLogic.GetStagingKitPath(PluginStageRoot, version);
                return kit == null || !Directory.Exists(kit) ? null : version;
            }
            catch { return null; }
        }
        private void NotifyChanged()
        {
            var handler = Changed;
            if (handler == null) return;
            Action notify = () => { try { handler(this, EventArgs.Empty); } catch { } };
            var dispatcher = System.Windows.Application.Current == null ? null : System.Windows.Application.Current.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) notify(); else dispatcher.BeginInvoke(notify);
        }
        private static void ShowToast(string message, PluginToastKind kind)
        {
            Action show = () => { try { ToastNotifier.Show(message, kind); } catch { } };
            var dispatcher = System.Windows.Application.Current == null ? null : System.Windows.Application.Current.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess()) show(); else dispatcher.BeginInvoke(show);
        }

        private sealed class CommandManifest { [JsonProperty("version")] public string Version { get; set; } }
        private sealed class LatestManifest
        {
            public string Version { get; set; }
            public JObject Files { get; } = new JObject();
            public string FindHash(string asset) { return Files.Value<string>(asset); }
            public static LatestManifest Parse(string content)
            {
                var result = new LatestManifest();
                string current = null;
                foreach (var line in content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None))
                {
                    var version = Regex.Match(line, "^version:\\s*['\\\"]?([^'\\\"\\r\\n]+)");
                    if (version.Success) result.Version = version.Groups[1].Value.Trim();
                    var file = Regex.Match(line, "^\\s*- url:\\s*['\\\"]?([^'\\\"\\r\\n]+)");
                    if (file.Success) current = file.Groups[1].Value.Trim();
                    var hash = Regex.Match(line, "^\\s+sha512:\\s*['\\\"]?([^'\\\"\\r\\n]+)");
                    if (hash.Success && current != null) result.Files[current] = hash.Groups[1].Value.Trim();
                }
                if (!UpdateLogic.IsValidVersion(result.Version)) throw new InvalidDataException("latest.yml has no valid version");
                return result;
            }
        }

    }
}
