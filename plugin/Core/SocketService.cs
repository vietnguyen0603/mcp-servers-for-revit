using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Reflection;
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
        private int _preferredPort = 8080;
        private UIApplication _uiApp;
        private ICommandRegistry _commandRegistry;
        private ILogger _logger;
        private CommandExecutor _commandExecutor;
        private readonly CommandGate _commandGate = new CommandGate();
        private readonly ExternalEventDrainBarrier _drainBarrier = new ExternalEventDrainBarrier();
        private SessionService _sessionService;
        private readonly object _statusLock = new object();
        private readonly object _clientsLock = new object();
        private readonly System.Collections.Generic.HashSet<TcpClient> _clients = new System.Collections.Generic.HashSet<TcpClient>();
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
            _sessionService = new SessionService(_logger);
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
            set
            {
                _preferredPort = value;
                if (!_isRunning)
                    _port = value;
            }
        }

        // Initialization.
        public void Initialize(UIApplication uiApp)
        {
            _uiApp = uiApp;

            // Initialize ExternalEventManager
            ExternalEventManager.Instance.Initialize(uiApp, _logger);
            _drainBarrier.Initialize(uiApp, _logger);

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
                _preferredPort = _port = configuredPort;
            else
            {
                _preferredPort = _port = 8080;
                _logger.Warning("Invalid configured port {0}; using port 8080.", configuredPort);
            }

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
                _port = _preferredPort;
                PublishStatus(ServiceState.Starting, $"Starting on port {_port}.");
                _listener = CreateListener();
                _commandGate.Start();
                _isRunning = true;

                _sessionService.Start(_port,
                    _uiApp.Application.VersionNumber,
                    Assembly.GetExecutingAssembly().GetName().Version.ToString(),
                    GetActiveDocumentName(), GetOpenDocumentNames());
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
                CleanupService();
                string message = $"Unable to listen on preferred port and ports 8080-8089: {ex.Message}";
                _logger.Error(message);
                PublishStatus(ServiceState.Error, message);
                return SocketStartResult.Failure(message);
            }
        }

        public void Stop()
        {
            bool wasRunning = _isRunning || _listener != null || _listenerThread != null;
            CleanupService();
            if (!wasRunning)
                return;

            _port = _preferredPort;
            PublishStatus(ServiceState.Stopped, "Stopped; not listening.");
        }

        private void CleanupService()
        {
            _isRunning = false;
            try { _sessionService.Stop(); } catch { }
            try { _listener?.Stop(); } catch { }
            _listener = null;
            try { CloseClients(); } catch { }
            try { _commandGate.Stop(); } catch { }
            try { _drainBarrier.Shutdown(); } catch { }
            try
            {
                if (_listenerThread != null && _listenerThread.IsAlive)
                    _listenerThread.Join(1000);
            }
            catch { }
            _listenerThread = null;
        }

        private void ListenForClients()
        {
            try
            {
                while (_isRunning)
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    lock (_clientsLock)
                        _clients.Add(client);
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

                        string response = ProcessJsonRPCRequest(message, tcpClient);

                        if (response == null)
                            return;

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
                lock (_clientsLock)
                    _clients.Remove(tcpClient);
                Interlocked.Decrement(ref _clientCount);
                if (Status.State != ServiceState.Error)
                    PublishConnectedStatus();
            }
        }

        private string ProcessJsonRPCRequest(string requestJson, TcpClient tcpClient)
        {
            JsonRPCRequest request;

            try
            {
                JObject rawRequest = JObject.Parse(requestJson);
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

                if (string.Equals(request.Method, "mcp_session_info", StringComparison.Ordinal))
                    return CreateSuccessResponse(request.Id, new JObject
                    {
                        ["session"] = _sessionService.GetCurrent(_commandGate.IsBusy),
                        ["sessions"] = _sessionService.GetSessions(_commandGate.IsBusy)
                    });

                JToken requestedSessionId = rawRequest["sessionId"];
                string actualSessionId = _sessionService.GetCurrent(false).Value<string>("sessionId");
                if (requestedSessionId?.Type == JTokenType.String &&
                    !string.Equals(requestedSessionId.Value<string>(), actualSessionId, StringComparison.Ordinal))
                {
                    return CreateErrorResponse(request.Id, -32001, "Revit session mismatch", new
                    {
                        expectedSessionId = requestedSessionId.Value<string>(),
                        actualSessionId
                    });
                }

                if (!_commandRegistry.TryGetCommand(request.Method, out var command))
                {
                    return CreateErrorResponse(request.Id, JsonRPCErrorCodes.MethodNotFound,
                        $"Method '{request.Method}' not found");
                }

                int waitLimit = GetWaitLimit(rawRequest);
                var queueWait = Stopwatch.StartNew();
                CommandGateAcquireResult acquireResult = _commandGate.Acquire(
                    () => IsClientConnected(tcpClient), waitLimit, out CommandGateLease lease);
                if (acquireResult == CommandGateAcquireResult.Disconnected)
                    return null;
                if (acquireResult != CommandGateAcquireResult.Acquired)
                {
                    return IsClientConnected(tcpClient)
                        ? CreateErrorResponse(request.Id, -32002, "Revit is busy; the call was not started")
                        : null;
                }

                bool drain = false;
                bool commandFailed = false;
                try
                {
                    if (!IsClientConnected(tcpClient))
                        return null;
                    if (queueWait.ElapsedMilliseconds >= waitLimit)
                        return CreateErrorResponse(request.Id, -32002, "Revit is busy; the call was not started");

                    CommandStarted(request.Method);
                    using (var scope = McpCommandScope.Enter(request.Method))
                    {
                        try
                        {
                            object result = command.Execute(request.GetParamsObject(), request.Id);
                            JToken resultToken = result as JToken ?? (result == null ? JValue.CreateNull() : JToken.FromObject(result));
                            drain = CommandTimeoutDetector.IsTimeout(resultToken);
                            return CreateSuccessResponse(request.Id, AttachFailureReport(resultToken, scope));
                        }
                        catch (Exception ex)
                        {
                            drain = CommandTimeoutDetector.IsTimeout(ex);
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
                finally
                {
                    if (drain)
                        lease.Drain(release => _drainBarrier.BeginDrain(() =>
                        {
                            release();
                            PublishConnectedStatus();
                        }));
                    else
                    {
                        lease.Dispose();
                        if (!commandFailed)
                            PublishConnectedStatus();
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

        internal void RefreshSession()
        {
            if (!_isRunning || _uiApp == null)
                return;

            _sessionService.Update(GetActiveDocumentName(), GetOpenDocumentNames());
        }

        private TcpListener CreateListener()
        {
            return PortBinding.Bind(PortBinding.GetCandidates(_preferredPort), IPAddress.Any, out _port);
        }

        private int GetWaitLimit(JObject request)
        {
            JToken token = request["timeoutMs"];
            return token != null && token.Type == JTokenType.Integer && token.Value<long>() > 0 && token.Value<long>() <= int.MaxValue
                ? (int)token.Value<long>()
                : 120000;
        }

        private static bool IsClientConnected(TcpClient client)
        {
            try
            {
                Socket socket = client.Client;
                return client.Connected && !(socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0);
            }
            catch
            {
                return false;
            }
        }

        private string GetActiveDocumentName()
        {
            try { return _uiApp.ActiveUIDocument?.Document?.Title; } catch { return null; }
        }

        private System.Collections.Generic.List<string> GetOpenDocumentNames()
        {
            var names = new System.Collections.Generic.List<string>();
            try
            {
                foreach (Autodesk.Revit.DB.Document document in _uiApp.Application.Documents)
                    if (!document.IsLinked)
                        names.Add(document.Title);
            }
            catch { }
            return names;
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
        }

        private void ListenerFailed(string message)
        {
            _isRunning = false;
            _listener = null;
            CloseClients();
            _commandGate.Stop();
            _drainBarrier.Deactivate();
            _sessionService.Stop();
            ReportError(message);
        }

        private void CloseClients()
        {
            TcpClient[] clients;
            lock (_clientsLock)
            {
                clients = new TcpClient[_clients.Count];
                _clients.CopyTo(clients);
            }

            foreach (TcpClient client in clients)
            {
                try { client.Close(); } catch { }
            }
        }

        private void PublishConnectedStatus()
        {
            if (!_isRunning)
                return;

            if (_commandGate.IsDraining)
            {
                PublishStatus(ServiceState.CommandRunning, "Waiting for Revit to finish a timed-out command.");
            }
            else if (_commandGate.IsBusy)
            {
                string commandName;
                lock (_statusLock)
                    commandName = _activeCommand;
                PublishStatus(ServiceState.CommandRunning, $"Running {commandName ?? "command"}.");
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
        private JToken AttachFailureReport(JToken result, McpCommandScope scope)
        {
            if (!scope.HasFailures) return result;

            if (result is JObject obj)
            {
                obj["revitFailures"] = scope.GetReport();
                return result;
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
