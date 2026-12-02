using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Autodesk.Revit.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Models.JsonRPC;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Configuration;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    public class SocketService
    {
        private static SocketService _instance;
        private TcpListener _listener;
        private Thread _listenerThread;
        private volatile bool _isRunning;
        private int _port = 8080;
        private UIApplication _uiApp;
        private ICommandRegistry _commandRegistry;
        private ILogger _logger;
        private CommandExecutor _commandExecutor;
        private readonly object _statusLock = new object();
        private ServiceStatus _status = new ServiceStatus(ServiceState.Stopped, 8080, 0, null, "Stopped; not listening.");
        private int _clientCount;
        private int _activeCommandCount;
        private string _activeCommand;

        public event EventHandler<ServiceStatus> StatusChanged;

        public static SocketService Instance
        {
            get
            {
                if(_instance == null)
                    _instance = new SocketService();
                return _instance;
            }
        }

        private SocketService()
        {
            _commandRegistry = new RevitCommandRegistry();
            _logger = new Logger();
        }

        public bool IsRunning => _isRunning;

        public ServiceStatus Status
        {
            get
            {
                lock (_statusLock)
                    return _status;
            }
        }

        public int Port
        {
            get => _port;
            set => _port = value;
        }

        // Initialization.
        public void Initialize(UIApplication uiApp)
        {
            _uiApp = uiApp;

            // Initialize ExternalEventManager
            ExternalEventManager.Instance.Initialize(uiApp, _logger);

            // Get the current Revit version.
            var versionAdapter = new RevitMCPSDK.API.Utils.RevitVersionAdapter(_uiApp.Application);
            string currentVersion = versionAdapter.GetRevitVersion();
            _logger.Info("Current Revit version: {0}", currentVersion);



            // Create CommandExecutor
            _commandExecutor = new CommandExecutor(_commandRegistry, _logger);

            // Load configuration and register commands.
            ConfigurationManager configManager = new ConfigurationManager(_logger);
            configManager.LoadConfiguration();

            FailureGuard.Mode = FailureGuard.ParseMode(configManager.Config?.Settings?.FailureHandling);
            _logger.Info("Transaction failure handling: {0}", FailureGuard.Mode);
            

            int configuredPort = configManager.Config?.Settings?.Port ?? 8080;
            if (configuredPort >= 1 && configuredPort <= 65535)
                _port = configuredPort;
            else
                _logger.Warning("Invalid configured port {0}; using port 8080.", configuredPort);

            // Load command.
            CommandManager commandManager = new CommandManager(
                _commandRegistry, _logger, configManager, _uiApp);
            commandManager.LoadCommands();

            _logger.Info($"Socket service initialized on port {_port}");
        }

        public SocketStartResult Start()
        {
            if (_isRunning)
                return SocketStartResult.Success();

            try
            {
                PublishStatus(ServiceState.Starting, $"Starting on port {_port}.");
                _isRunning = true;
                _listener = new TcpListener(IPAddress.Any, _port);
                _listener.Start();

                _listenerThread = new Thread(ListenForClients)
                {
                    IsBackground = true
                };
                _listenerThread.Start();
                PublishStatus(ServiceState.Listening, $"Listening on port {_port}.");
                return SocketStartResult.Success();
            }
            catch (Exception ex)
            {
                _isRunning = false;
                try
                {
                    _listener?.Stop();
                }
                catch
                {
                }
                _listener = null;
                string message = $"Unable to listen on port {_port}: {ex.Message}";
                _logger.Error(message);
                PublishStatus(ServiceState.Error, message);
                return SocketStartResult.Failure(message);
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                _isRunning = false;

                _listener?.Stop();
                _listener = null;

                if(_listenerThread!=null && _listenerThread.IsAlive)
                {
                    _listenerThread.Join(1000);
                }

                PublishStatus(ServiceState.Stopped, "Stopped; not listening.");
            }
            catch (Exception ex)
            {
                string message = $"Unable to stop the listener: {ex.Message}";
                _logger.Error(message);
                PublishStatus(ServiceState.Error, message);
            }
        }

        private void ListenForClients()
        {
            try
            {
                while (_isRunning)
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    Interlocked.Increment(ref _clientCount);
                    PublishConnectedStatus();

                    Thread clientThread = new Thread(HandleClientCommunication)
                    {
                        IsBackground = true
                    };
                    clientThread.Start(client);
                }
            }
            catch (SocketException ex)
            {
                if (_isRunning)
                    ListenerFailed($"Listener error: {ex.Message}");
            }
            catch(Exception ex)
            {
                if (_isRunning)
                    ListenerFailed($"Listener error: {ex.Message}");
            }
        }

        private void HandleClientCommunication(object clientObj)
        {
            TcpClient tcpClient = (TcpClient)clientObj;
            NetworkStream stream = tcpClient.GetStream();

            try
            {
                byte[] buffer = new byte[8192];
                var framer = new JsonMessageFramer();

                while (_isRunning && tcpClient.Connected)
                {
                    // Read client messages.
                    int bytesRead = 0;

                    try
                    {
                        bytesRead = stream.Read(buffer, 0, buffer.Length);
                    }
                    catch (IOException)
                    {
                        // Client disconnected.
                        break;
                    }

                    if (bytesRead == 0)
                    {
                        // Client disconnected.
                        break;
                    }

                    // A request larger than the buffer arrives in several reads;
                    // only process complete JSON messages.
                    foreach (string message in framer.Append(buffer, bytesRead))
                    {
                        System.Diagnostics.Trace.WriteLine($"Received message: {message}");

                        string response = ProcessJsonRPCRequest(message);

                        // Send response.
                        byte[] responseData = Encoding.UTF8.GetBytes(response);
                        stream.Write(responseData, 0, responseData.Length);
                    }
                }
            }
            catch(Exception ex)
            {
                ReportError($"Client communication failed: {ex.Message}");
            }
            finally
            {
                tcpClient.Close();
                Interlocked.Decrement(ref _clientCount);
                if (Status.State != ServiceState.Error)
                    PublishConnectedStatus();
            }
        }

        private string ProcessJsonRPCRequest(string requestJson)
        {
            JsonRPCRequest request;

            try
            {
                // Parse JSON-RPC requests.
                request = JsonConvert.DeserializeObject<JsonRPCRequest>(requestJson);

                // Verify that the request format is valid.
                if (request == null || !request.IsValid())
                {
                    return CreateErrorResponse(
                        null,
                        JsonRPCErrorCodes.InvalidRequest,
                        "Invalid JSON-RPC request"
                    );
                }

                // Search for the command in the registry.
                if (!_commandRegistry.TryGetCommand(request.Method, out var command))
                {
                    return CreateErrorResponse(request.Id, JsonRPCErrorCodes.MethodNotFound,
                        $"Method '{request.Method}' not found");
                }

                bool commandFailed = false;
                CommandStarted(request.Method);
                // Execute command. The scope lets FailureGuard answer failure
                // dialogs raised meanwhile and report them with the result.
                using (var scope = McpCommandScope.Enter(request.Method))
                {
                    try
                    {
                        object result = command.Execute(request.GetParamsObject(), request.Id);

                        return CreateSuccessResponse(request.Id, AttachFailureReport(result, scope));
                    }
                    catch (Exception ex)
                    {
                        string message = ex.Message;
                        if (scope.HasFailures)
                            message += $" [Revit failures: {scope.GetSummary()}]";
                        commandFailed = true;
                        ReportError($"Command {request.Method} failed: {message}");
                        return CreateErrorResponse(request.Id, JsonRPCErrorCodes.InternalError, message);
                    }
                    finally
                    {
                        CommandFinished(commandFailed);
                    }
                }
            }
            catch (JsonException)
            {
                // JSON parsing error.
                return CreateErrorResponse(
                    null,
                    JsonRPCErrorCodes.ParseError,
                    "Invalid JSON"
                );
            }
            catch (Exception ex)
            {
                // Catch other errors produced when processing requests.
                return CreateErrorResponse(
                    null,
                    JsonRPCErrorCodes.InternalError,
                    $"Internal error: {ex.Message}"
                );
            }
        }

        public void ReportError(string message)
        {
            _logger.Error(message);
            PublishStatus(ServiceState.Error, message);
        }

        private void CommandStarted(string commandName)
        {
            Interlocked.Increment(ref _activeCommandCount);
            lock (_statusLock)
                _activeCommand = commandName;
            PublishStatus(ServiceState.CommandRunning, $"Running {commandName}.");
        }

        private void CommandFinished(bool failed)
        {
            if (Interlocked.Decrement(ref _activeCommandCount) <= 0)
            {
                Interlocked.Exchange(ref _activeCommandCount, 0);
                lock (_statusLock)
                    _activeCommand = null;
            }
            if (failed)
                PublishStatus(ServiceState.Error, Status.Message);
            else
                PublishConnectedStatus();
        }

        private void ListenerFailed(string message)
        {
            _isRunning = false;
            _listener = null;
            ReportError(message);
        }

        private void PublishConnectedStatus()
        {
            if (!_isRunning)
                return;

            if (Volatile.Read(ref _activeCommandCount) > 0)
            {
                string commandName;
                lock (_statusLock)
                    commandName = _activeCommand;
                PublishStatus(ServiceState.CommandRunning, $"Running {commandName}.");
            }
            else if (Volatile.Read(ref _clientCount) > 0)
            {
                PublishStatus(ServiceState.ClientConnected, "Client connected.");
            }
            else
            {
                PublishStatus(ServiceState.Listening, $"Listening on port {_port}.");
            }
        }

        private void PublishStatus(ServiceState state, string message)
        {
            ServiceStatus status;
            lock (_statusLock)
            {
                status = new ServiceStatus(state, _port, Volatile.Read(ref _clientCount), _activeCommand, message);
                _status = status;
            }

            try
            {
                StatusChanged?.Invoke(this, status);
            }
            catch (Exception ex)
            {
                _logger.Error("Unable to publish service status: {0}", ex.Message);
            }
        }

        /// <summary>
        /// Adds the failures Revit raised during the command as "revitFailures" to an
        /// object result, so the caller learns about dismissed warnings and rollbacks.
        /// </summary>
        private object AttachFailureReport(object result, McpCommandScope scope)
        {
            if (!scope.HasFailures) return result;

            JToken token = result is JToken jToken ? jToken : result == null ? null : JToken.FromObject(result);
            if (token is JObject obj)
            {
                obj["revitFailures"] = scope.GetReport();
                return obj;
            }

            _logger.Warning("Command {0}: Revit failures not attached to a non-object result: {1}",
                scope.Method, scope.GetSummary());
            return result;
        }

        private string CreateSuccessResponse(string id, object result)
        {
            var response = new JsonRPCSuccessResponse
            {
                Id = id,
                Result = result is JToken jToken ? jToken : JToken.FromObject(result)
            };

            return response.ToJson();
        }

        private string CreateErrorResponse(string id, int code, string message, object data = null)
        {
            var response = new JsonRPCErrorResponse
            {
                Id = id,
                Error = new JsonRPCError
                {
                    Code = code,
                    Message = message,
                    Data = data != null ? JToken.FromObject(data) : null
                }
            };

            return response.ToJson();
        }
    }
}
