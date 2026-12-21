using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using RevitMcp.Core;

namespace RevitMcp.Mcp
{
    /// <summary>A unit of work queued for the Revit API thread.</summary>
    public sealed class RevitWorkItem
    {
        private const int Queued = 0, Running = 1, Done = 2, Cancelled = 3;
        private int _state = Queued;

        internal Func<UIApplication, object> Func;
        internal readonly TaskCompletionSource<object> Tcs = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<object> Task => Tcs.Task;
        public bool HasStarted => Volatile.Read(ref _state) >= Running && Volatile.Read(ref _state) != Cancelled;

        /// <summary>Cancel if Revit has not started executing it yet. Returns false if already running/finished.</summary>
        public bool TryCancel()
        {
            if (Interlocked.CompareExchange(ref _state, Cancelled, Queued) != Queued) return false;
            Tcs.TrySetCanceled();
            return true;
        }

        internal bool TryStart() => Interlocked.CompareExchange(ref _state, Running, Queued) == Queued;
        internal void Finish() => Volatile.Write(ref _state, Done);
    }

    /// <summary>
    /// Marshals work from the HTTP threads onto Revit's API thread via an ExternalEvent.
    /// App.OnIdling calls SetRaiseWithoutDelay() while work is pending, so requests are processed even when
    /// the Revit window has no focus / the mouse is not moving.
    /// </summary>
    public sealed class RevitDispatcher : IExternalEventHandler
    {
        private readonly ConcurrentQueue<RevitWorkItem> _queue = new ConcurrentQueue<RevitWorkItem>();
        private ExternalEvent _event;

        /// <summary>Must be called in a Revit API context (OnStartup).</summary>
        public void Initialize() => _event = ExternalEvent.Create(this);

        public bool HasPending => !_queue.IsEmpty;

        public RevitWorkItem Enqueue(Func<UIApplication, object> func)
        {
            if (_event == null) throw new InvalidOperationException("Dispatcher is not initialised.");
            var item = new RevitWorkItem { Func = func };
            _queue.Enqueue(item);
            var req = _event.Raise();
            if (req == ExternalEventRequest.Denied || req == ExternalEventRequest.TimedOut)
                Logger.Info("ExternalEvent.Raise returned " + req + " (request stays queued).");
            return item;
        }

        public void Execute(UIApplication app)
        {
            while (_queue.TryDequeue(out var item))
            {
                if (!item.TryStart()) continue; // cancelled while queued
                try { item.Tcs.TrySetResult(item.Func(app)); }
                catch (Exception ex) { item.Tcs.TrySetException(ex); }
                finally { item.Finish(); }
            }
        }

        public string GetName() => "Revit MCP Dispatcher";
    }
}
