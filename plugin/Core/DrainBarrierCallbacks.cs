using System;
using System.Collections.Generic;

namespace revit_mcp_plugin.Core
{
    internal sealed class DrainBarrierCallbacks
    {
        private readonly List<Action> _callbacks = new List<Action>();
        private bool _requestPending;

        internal void Enqueue(Action callback)
        {
            _callbacks.Add(callback);
        }

        internal void RequestAccepted()
        {
            _requestPending = true;
        }

        internal Action[] RequestFailed()
        {
            return _requestPending ? Array.Empty<Action>() : TakeAll();
        }

        internal void Executed()
        {
            _requestPending = false;
        }

        internal Action[] Complete()
        {
            return TakeAll();
        }

        internal Action[] Deactivate()
        {
            _requestPending = false;
            return TakeAll();
        }

        private Action[] TakeAll()
        {
            Action[] callbacks = _callbacks.ToArray();
            _callbacks.Clear();
            return callbacks;
        }
    }
}
