using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace revit_mcp_plugin.Core
{
    internal enum CommandGateAcquireResult
    {
        Acquired,
        Disconnected,
        Expired,
        Stopped
    }

    internal sealed class CommandGate
    {
        private readonly object _sync = new object();
        private readonly Queue<long> _waiters = new Queue<long>();
        private long _nextTicket;
        private int _generation;
        private long _ownerToken;
        private bool _held;
        private bool _draining;
        private bool _stopped = true;

        internal bool IsBusy
        {
            get { lock (_sync) return _held; }
        }

        internal bool IsDraining
        {
            get { lock (_sync) return _draining; }
        }

        internal void Start()
        {
            lock (_sync)
            {
                _generation++;
                _held = false;
                _ownerToken = 0;
                _draining = false;
                _stopped = false;
                _waiters.Clear();
                Monitor.PulseAll(_sync);
            }
        }

        internal void Stop()
        {
            lock (_sync)
            {
                _generation++;
                _held = false;
                _ownerToken = 0;
                _draining = false;
                _stopped = true;
                _waiters.Clear();
                Monitor.PulseAll(_sync);
            }
        }

        internal CommandGateAcquireResult Acquire(Func<bool> isConnected, int waitLimitMilliseconds, out CommandGateLease lease)
        {
            lease = null;
            var stopwatch = Stopwatch.StartNew();
            long ticket;
            lock (_sync)
            {
                if (_stopped)
                    return CommandGateAcquireResult.Stopped;
                ticket = ++_nextTicket;
                _waiters.Enqueue(ticket);
            }

            while (true)
            {
                lock (_sync)
                {
                    if (_stopped)
                        return RemoveWaiter(ticket, CommandGateAcquireResult.Stopped);
                    if (!isConnected())
                        return RemoveWaiter(ticket, CommandGateAcquireResult.Disconnected);
                    if (stopwatch.ElapsedMilliseconds >= waitLimitMilliseconds)
                        return RemoveWaiter(ticket, CommandGateAcquireResult.Expired);
                    if (!_held && _waiters.Count > 0 && _waiters.Peek() == ticket)
                    {
                        _waiters.Dequeue();
                        _held = true;
                        _ownerToken = ticket;
                        lease = new CommandGateLease(this, _generation, ticket);
                        return CommandGateAcquireResult.Acquired;
                    }
                    Monitor.Wait(_sync, 20);
                }
            }
        }

        private CommandGateAcquireResult RemoveWaiter(long ticket, CommandGateAcquireResult result)
        {
            if (_waiters.Count > 0)
            {
                var remaining = new Queue<long>();
                while (_waiters.Count > 0)
                {
                    long queued = _waiters.Dequeue();
                    if (queued != ticket)
                        remaining.Enqueue(queued);
                }
                while (remaining.Count > 0)
                    _waiters.Enqueue(remaining.Dequeue());
            }
            Monitor.PulseAll(_sync);
            return result;
        }

        internal void Drain(int generation, long ownerToken, Action<Action> beginDrain)
        {
            lock (_sync)
            {
                if (_stopped || generation != _generation || ownerToken != _ownerToken || !_held || _draining)
                    return;
                _draining = true;
            }
            beginDrain(() => Release(generation, ownerToken));
        }

        internal void Release(int generation, long ownerToken)
        {
            lock (_sync)
            {
                if (_stopped || generation != _generation || ownerToken != _ownerToken || !_held)
                    return;
                _held = false;
                _ownerToken = 0;
                _draining = false;
                Monitor.PulseAll(_sync);
            }
        }
    }

    internal sealed class CommandGateLease : IDisposable
    {
        private CommandGate _gate;
        private readonly int _generation;
        private readonly long _ownerToken;

        internal CommandGateLease(CommandGate gate, int generation, long ownerToken)
        {
            _gate = gate;
            _generation = generation;
            _ownerToken = ownerToken;
        }

        internal void Drain(Action<Action> beginDrain)
        {
            var gate = Interlocked.Exchange(ref _gate, null);
            gate?.Drain(_generation, _ownerToken, beginDrain);
        }

        public void Dispose()
        {
            var gate = Interlocked.Exchange(ref _gate, null);
            gate?.Release(_generation, _ownerToken);
        }
    }
}
