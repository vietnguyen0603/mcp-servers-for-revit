using Newtonsoft.Json;
using revit_mcp_plugin.Configuration;
using revit_mcp_plugin.Core;
using revit_mcp_plugin.Utils;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
namespace revit_mcp_plugin.UI
{
    /// <summary>
    /// Interaction logic for CommandSetSettingsPage.xaml
    /// </summary>
    public partial class CommandSetSettingsPage : Page
    {
        private ObservableCollection<CommandSet> commandSets;
        private ObservableCollection<CommandConfig> currentCommands;
        private string pageStatusDetails;
        private readonly string revitYear;

        public CommandSetSettingsPage(string revitYear)
        {
            this.revitYear = revitYear;
            InitializeComponent();
            // Initialize data collections
            commandSets = new ObservableCollection<CommandSet>();
            currentCommands = new ObservableCollection<CommandConfig>();
            // Set data bindings
            CommandSetListBox.ItemsSource = commandSets;
            FeaturesListView.ItemsSource = currentCommands;
            UpdateCommandSource();
            // Load command sets
            LoadCommandSets();
            // Initial state
            NoSelectionTextBlock.Visibility = Visibility.Visible;
        }

        private void LoadCommandSets()
        {
            try
            {
                commandSets.Clear();
                string commandsDirectory = PathManager.GetCommandsDirectoryPath();
                string registryFilePath = PathManager.GetCommandRegistryFilePath();
                // 1. First load all command set folders, establish available command collections
                Dictionary<string, CommandSet> availableCommandSets = new Dictionary<string, CommandSet>();
                HashSet<string> availableCommandNames = new HashSet<string>();
                // Get all command set directories
                string[] commandSetDirectories = Directory.GetDirectories(commandsDirectory);
                foreach (var directory in commandSetDirectories)
                {
                    // Skip special folders or hidden folders
                    if (Path.GetFileName(directory).StartsWith("."))
                        continue;
                    string commandJsonPath = Path.Combine(directory, "command.json");
                    // If there's a command.json, load it
                    if (File.Exists(commandJsonPath))
                    {
                        string commandJson = File.ReadAllText(commandJsonPath);
                        var commandSetData = JsonConvert.DeserializeObject<CommandJson>(commandJson);
                        if (commandSetData != null)
                        {
                            var newCommandSet = new CommandSet
                            {
                                Name = commandSetData.Name,
                                Description = commandSetData.Description,
                                Commands = new List<CommandConfig>()
                            };

                            // Detect supported Revit versions from the year subfolders
                            List<string> supportedVersions = new List<string>();
                            var versionDirectories = Directory.GetDirectories(directory)
                                .Select(Path.GetFileName)
                                .Where(name => int.TryParse(name, out _))
                                .ToList();

                            // Loop through each command
                            foreach (var command in commandSetData.Commands)
                            {
                                // Create a command config, determining supported versions by checking the folders
                                List<string> supportedCommandVersions = new List<string>();
                                string dllBasePath = null;

                                foreach (var version in versionDirectories)
                                {
                                    string versionDirectory = Path.Combine(directory, version);
                                    string versionDllPath = null;

                                    if (!string.IsNullOrEmpty(command.AssemblyPath))
                                    {
                                        // If a relative path is specified, look in the version subfolder
                                        versionDllPath = Path.Combine(versionDirectory, command.AssemblyPath);
                                        if (File.Exists(versionDllPath))
                                        {
                                            // Record the base path template
                                            if (dllBasePath == null)
                                            {
                                                // Extract the relative path to build the template
                                                dllBasePath = Path.Combine(commandSetData.Name, "{VERSION}", command.AssemblyPath);
                                            }
                                            supportedCommandVersions.Add(version);
                                        }
                                    }
                                    else
                                    {
                                        // If no path is specified, look for any DLL in the version subfolder
                                        var dllFiles = Directory.GetFiles(versionDirectory, "*.dll");
                                        if (dllFiles.Length > 0)
                                        {
                                            versionDllPath = dllFiles[0]; // Use the first DLL found
                                            if (dllBasePath == null)
                                            {
                                                // Extract the DLL file name
                                                string dllFileName = Path.GetFileName(versionDllPath);
                                                dllBasePath = Path.Combine(commandSetData.Name, "{VERSION}", dllFileName);
                                            }
                                            supportedCommandVersions.Add(version);
                                        }
                                    }
                                }

                                // If at least one version supports this command
                                if (supportedCommandVersions.Count > 0 && dllBasePath != null)
                                {
                                    // Create the command config
                                    var commandConfig = new CommandConfig
                                    {
                                        CommandName = command.CommandName,
                                        Description = command.Description,
                                        // Use the path with the version placeholder
                                        AssemblyPath = dllBasePath,
                                        Enabled = false,
                                        // Record all supported versions
                                        SupportedRevitVersions = supportedCommandVersions.ToArray()
                                    };

                                    // Add to the command list
                                    newCommandSet.Commands.Add(commandConfig);
                                    availableCommandNames.Add(command.CommandName);
                                }
                            }

                            // If there are available commands, add to the command set list
                            if (newCommandSet.Commands.Any())
                            {
                                availableCommandSets[commandSetData.Name] = newCommandSet;
                            }
                        }
                    }
                }
                // 2. Load registry, update command enabled status, and clean up non-existent commands
                if (File.Exists(registryFilePath))
                {
                    string registryJson = File.ReadAllText(registryFilePath);
                    var registry = JsonConvert.DeserializeObject<CommandRegistryJson>(registryJson);
                    if (registry?.Commands != null)
                    {
                        // Keep only valid commands
                        List<CommandConfig> validCommands = new List<CommandConfig>();
                        foreach (var registryItem in registry.Commands)
                        {
                            if (availableCommandNames.Contains(registryItem.CommandName))
                            {
                                validCommands.Add(registryItem);
                                // Update the enabled status of this command in all command sets
                                foreach (var commandSet in availableCommandSets.Values)
                                {
                                    var command = commandSet.Commands.FirstOrDefault(c => c.CommandName == registryItem.CommandName);
                                    if (command != null)
                                    {
                                        command.Enabled = registryItem.Enabled;
                                    }
                                }
                            }
                        }
                        // If there are invalid commands, update the registry file
                        if (validCommands.Count != registry.Commands.Count)
                        {
                            registry.Commands = validCommands;
                            string updatedJson = JsonConvert.SerializeObject(registry, Formatting.Indented);
                            File.WriteAllText(registryFilePath, updatedJson);
                        }
                    }
                }
                // 3. Add command sets to the UI collection
                foreach (var commandSet in availableCommandSets.Values)
                {
                    commandSets.Add(commandSet);
                }
                // If no command sets found, display a message
                if (commandSets.Count == 0)
                {
                    SetPageStatus("No command sets found. Check the CommandSet folder.", null, false);
                }
                else
                {
                    SetPageStatus($"Loaded {commandSets.Count} command set(s).", null, false);
                }
            }
            catch (Exception ex)
            {
                SetPageStatus("Unable to load command sets.", ex.ToString(), true);
            }
        }

        private void CommandSetListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            currentCommands.Clear();
            var selectedCommandSet = CommandSetListBox.SelectedItem as CommandSet;
            if (selectedCommandSet != null)
            {
                NoSelectionTextBlock.Visibility = Visibility.Collapsed;
                FeaturesHeaderTextBlock.Text = $"{selectedCommandSet.Name} - Command List";
                // Load commands from selected command set
                foreach (var command in selectedCommandSet.Commands)
                {
                    currentCommands.Add(command);
                }
            }
            else
            {
                NoSelectionTextBlock.Visibility = Visibility.Visible;
                FeaturesHeaderTextBlock.Text = "Command List";
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            // Save current selection state
            var selectedIndex = CommandSetListBox.SelectedIndex;
            // Reload command sets
            LoadCommandSets();
            UpdateCommandSource();
            // Restore selection
            if (selectedIndex >= 0 && selectedIndex < commandSets.Count)
            {
                CommandSetListBox.SelectedIndex = selectedIndex;
            }
        }

        private void SelectAllButton_Click(object sender, RoutedEventArgs e)
        {
            // Only operate on the currently displayed commands
            if (currentCommands.Count > 0)
            {
                foreach (var command in currentCommands)
                {
                    command.Enabled = true;
                }

                // Refresh the UI
                FeaturesListView.Items.Refresh();
            }
        }

        private void UnselectAllButton_Click(object sender, RoutedEventArgs e)
        {
            // Only operate on the currently displayed commands
            if (currentCommands.Count > 0)
            {
                foreach (var command in currentCommands)
                {
                    command.Enabled = false;
                }

                // Refresh the UI
                FeaturesListView.Items.Refresh();
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string registryFilePath = PathManager.GetCommandRegistryFilePath();
                // Read the existing registry to preserve full command information
                Dictionary<string, CommandConfig> existingCommandsDict = new Dictionary<string, CommandConfig>();
                CommandRegistryJson existingRegistry = null;
                if (File.Exists(registryFilePath))
                {
                    string registryJson = File.ReadAllText(registryFilePath);
                    existingRegistry = JsonConvert.DeserializeObject<CommandRegistryJson>(registryJson);
                    if (existingRegistry?.Commands != null)
                    {
                        foreach (var cmd in existingRegistry.Commands)
                        {
                            existingCommandsDict[cmd.CommandName] = cmd;
                        }
                    }
                }
                // Create a new registry object
                CommandRegistryJson registry = new CommandRegistryJson();
                registry.Commands = new List<CommandConfig>();
                registry.Settings = existingRegistry?.Settings ?? new ServiceSettings();
                // Collect all enabled commands
                foreach (var commandSet in commandSets)
                {
                    // Try to get developer info from command.json
                    var commandSetDeveloper = new DeveloperInfo { Name = "Unspecified", Email = "Unspecified" };
                    string commandJsonPath = Path.Combine(PathManager.GetCommandsDirectoryPath(),
                        commandSet.Name, "command.json");
                    if (File.Exists(commandJsonPath))
                    {
                        try
                        {
                            string commandJson = File.ReadAllText(commandJsonPath);
                            var commandSetData = JsonConvert.DeserializeObject<CommandJson>(commandJson);
                            if (commandSetData != null)
                            {
                                commandSetDeveloper = commandSetData.Developer ?? commandSetDeveloper;
                            }
                        }
                        catch { /* Use defaults if parsing fails */ }
                    }

                    foreach (var command in commandSet.Commands)
                    {
                        // Only add enabled commands to the registry
                        if (command.Enabled)
                        {
                            CommandConfig newConfig;
                            // Check whether the command already exists in the previous registry
                            if (existingCommandsDict.ContainsKey(command.CommandName))
                            {
                                // If it exists, keep the existing info and only update the enabled state and path template
                                newConfig = existingCommandsDict[command.CommandName];
                                newConfig.Enabled = true;
                                newConfig.AssemblyPath = command.AssemblyPath;
                                newConfig.SupportedRevitVersions = command.SupportedRevitVersions;
                            }
                            else
                            {
                                // For a new command, create a new config
                                newConfig = new CommandConfig
                                {
                                    CommandName = command.CommandName,
                                    AssemblyPath = command.AssemblyPath ?? "",
                                    Enabled = true,
                                    Description = command.Description,
                                    SupportedRevitVersions = command.SupportedRevitVersions,
                                    Developer = commandSetDeveloper
                                };
                            }
                            registry.Commands.Add(newConfig);
                        }
                    }
                }
                int enabledCount = registry.Commands.Count;
                string json = JsonConvert.SerializeObject(registry, Formatting.Indented);
                File.WriteAllText(registryFilePath, json);
                SetPageStatus($"Saved {DateTime.Now:HH:mm} · {enabledCount} commands enabled", null, false);
                SaveButton.Focus();
            }
            catch (Exception ex)
            {
                SetPageStatus("Unable to save command selection.", ex.ToString(), true);
            }
        }

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("explorer.exe", PathManager.GetCommandsDirectoryPath());
            }
            catch (Exception ex)
            {
                SetPageStatus("Unable to open the CommandSet folder.", ex.ToString(), true);
            }
        }

        private void UpdateCommandSource()
        {
            try
            {
                var updater = new CommandSetUpdater(
                    PathManager.GetAppDataDirectoryPath(),
                    PathManager.GetCommandsDirectoryPath(),
                    _ => { });
                var source = updater.GetSource(revitYear);
                if (source.IsManaged)
                {
                    CommandSourceText.Text = $"Managed by {source.ServerUrl} · version {source.Version} · applies next Revit session · Using installed version";
                    var style = ResolveStyle("Plugin.Status.Warning");
                    if (style != null) CommandSourceBorder.Style = style;
                    SaveButton.IsEnabled = false;
                    SelectAllButton.IsEnabled = false;
                    UnselectAllButton.IsEnabled = false;
                    FeaturesListView.IsEnabled = false;
                }
                else if (!string.IsNullOrEmpty(source.ServerUrl))
                {
                    CommandSourceText.Text = "Using local selection";
                    var style = ResolveStyle("Plugin.Status.Warning");
                    if (style != null) CommandSourceBorder.Style = style;
                    SetCommandSelectionEnabled(true);
                }
                else
                {
                    CommandSourceText.Text = "Local selection";
                    var style = ResolveStyle("Plugin.Status.Stopped");
                    if (style != null) CommandSourceBorder.Style = style;
                    SetCommandSelectionEnabled(true);
                }
            }
            catch (Exception ex)
            {
                CommandSourceText.Text = "Using local selection";
                SetPageStatus("Unable to determine command source.", ex.ToString(), true);
            }
        }

        private void SetCommandSelectionEnabled(bool isEnabled)
        {
            SaveButton.IsEnabled = isEnabled;
            SelectAllButton.IsEnabled = isEnabled;
            UnselectAllButton.IsEnabled = isEnabled;
            FeaturesListView.IsEnabled = isEnabled;
        }

        private void SetPageStatus(string message, string details, bool isError)
        {
            pageStatusDetails = details;
            PageStatusText.Text = message;
            PageStatusBorder.Visibility = Visibility.Visible;
            var style = ResolveStyle(isError ? "Plugin.Status.Error" : "Plugin.Status.Stopped");
            if (style != null) PageStatusBorder.Style = style;
            CopyDetailsButton.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
            OpenLogButton.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
        }

        private Style ResolveStyle(string key)
        {
            try
            {
                return FindResource(key) as Style;
            }
            catch (ResourceReferenceKeyNotFoundException)
            {
                return null;
            }
        }

        private void CopyDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(pageStatusDetails))
                Clipboard.SetText(pageStatusDetails);
        }

        private void OpenLogButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Process.Start("explorer.exe", PathManager.GetLogsDirectoryPath());
            }
            catch (Exception ex)
            {
                SetPageStatus("Unable to open the MCP log.", ex.ToString(), true);
            }
        }
    }

    // Data models
    public class CommandSet
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public List<CommandConfig> Commands { get; set; } = new List<CommandConfig>();
    }
    // Configuration files
    public class CommandRegistryJson
    {
        public List<CommandConfig> Commands { get; set; } = new List<CommandConfig>();
        public ServiceSettings Settings { get; set; } = new ServiceSettings();
    }

    public class CommandJson
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public List<CommandItemJson> Commands { get; set; } = new List<CommandItemJson>();
        public DeveloperInfo Developer { get; set; }
        public List<string> SupportedRevitVersions { get; set; } = new List<string>();
    }

    public class CommandItemJson
    {
        public string CommandName { get; set; }
        public string Description { get; set; }
        public string AssemblyPath { get; set; }
    }
}
