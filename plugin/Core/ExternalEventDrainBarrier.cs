using System;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using RevitMCPSDK.API.Interfaces;

namespace revit_mcp_plugin.Core
{
    internal sealed class ExternalEventDrainBarrier
    {
        private readonly object _sync = new object();
        private readonly DrainBarrierCallbacks _callbacks = new DrainBarrierCallbacks();
        private UIApplication _uiApp;
        private ExternalEvent _externalEvent;
        private DrainHandler _handler;
        private ILogger _logger;
        private bool _active;
        private bool _awaitingIdling;

        internal void Initialize(UIApplication uiApp, ILogger logger)
        {
            Shutdown();
            _uiApp = uiApp;
            _logger = logger;
            _handler = new DrainHandler(this);
            _externalEvent = ExternalEvent.Create(_handler);
            _uiApp.Idling += OnIdling;
            _active = true;
        }

        internal void BeginDrain(Action callback)
        {
            Action[] callbacks = null;
            Exception failure = null;
            lock (_sync)
            {
                if (!_active)
                {
                    callbacks = new[] { callback };
                }
                else
                {
                    _callbacks.Enqueue(callback);
                    try
                    {
                        ExternalEventRequest request = _externalEvent.Raise();
                        if (request == ExternalEventRequest.Accepted || request == ExternalEventRequest.Pending)
                            _callbacks.RequestAccepted();
                        else
                            callbacks = _callbacks.RequestFailed();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        callbacks = _callbacks.RequestFailed();
                    }
                }
            }
            if (failure != null)
                try { _logger.Warning("Unable to raise the command drain barrier: {0}", failure.Message); } catch { }
            Invoke(callbacks);
        }

        internal void Deactivate()
        {
            Action[] callbacks;
            lock (_sync)
            {
                _active = false;
                _awaitingIdling = false;
                callbacks = _callbacks.Deactivate();
            }
            Invoke(callbacks);
        }

        internal void Shutdown()
        {
            Deactivate();
            if (_uiApp != null)
                _uiApp.Idling -= OnIdling;
            try { _externalEvent?.Dispose(); } catch { }
            _uiApp = null;
            _externalEvent = null;
            _handler = null;
        }

        private void Executed()
        {
            lock (_sync)
            {
                if (_active)
                {
                    _callbacks.Executed();
                    _awaitingIdling = true;
                }
            }
        }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            Action[] callbacks;
            lock (_sync)
            {
                if (!_active || !_awaitingIdling)
                    return;
                _awaitingIdling = false;
                callbacks = _callbacks.Complete();
            }
            Invoke(callbacks);
        }

        private static void Invoke(Action[] callbacks)
        {
            if (callbacks == null)
                return;
            foreach (Action callback in callbacks)
                callback();
        }

        private sealed class DrainHandler : IExternalEventHandler
        {
            private readonly ExternalEventDrainBarrier _owner;

            internal DrainHandler(ExternalEventDrainBarrier owner)
            {
                _owner = owner;
            }

            public void Execute(UIApplication app)
            {
                _owner.Executed();
            }

            public string GetName()
            {
                return "MCP command drain barrier";
            }
        }
    }
}
