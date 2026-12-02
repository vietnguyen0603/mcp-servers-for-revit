namespace revit_mcp_plugin.Core
{
    public enum ServiceState
    {
        Stopped,
        Starting,
        Listening,
        ClientConnected,
        CommandRunning,
        Error
    }

    public sealed class ServiceStatus
    {
        public ServiceStatus(ServiceState state, int port, int clientCount, string activeCommand, string message)
        {
            State = state;
            Port = port;
            ClientCount = clientCount;
            ActiveCommand = activeCommand;
            Message = message;
        }

        public ServiceState State { get; private set; }
        public int Port { get; private set; }
        public int ClientCount { get; private set; }
        public string ActiveCommand { get; private set; }
        public string Message { get; private set; }
    }

    public sealed class SocketStartResult
    {
        private SocketStartResult(bool succeeded, string errorMessage)
        {
            Succeeded = succeeded;
            ErrorMessage = errorMessage;
        }

        public bool Succeeded { get; private set; }
        public string ErrorMessage { get; private set; }

        public static SocketStartResult Success() => new SocketStartResult(true, null);
        public static SocketStartResult Failure(string errorMessage) => new SocketStartResult(false, errorMessage);
    }
}
