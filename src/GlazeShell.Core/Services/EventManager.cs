using System.Diagnostics;
using GlazeShell.Core.Diagnostics;
using GlazeShell.Core.Events;
using GlazeShell.Core.Interfaces;

namespace GlazeShell.Core.Services;

public sealed class EventManager : IEventManager
{
    private readonly Dictionary<Type, Subscription[]> _subscriptions = [];
    private readonly Action<Exception>? _exceptionHandler;
    private readonly EventLatencyRecorder? _latency;
    private readonly object _sync = new();

    /// <summary>
    /// <paramref name="latency"/> необязателен: пока он не передан, доставка событий не
    /// измеряется и не получает дополнительных операций на горячем пути.
    /// </summary>
    public EventManager(Action<Exception>? exceptionHandler = null, EventLatencyRecorder? latency = null)
    {
        _exceptionHandler = exceptionHandler;
        _latency = latency;
    }

    public IDisposable Subscribe<TEvent>(Action<TEvent> handler)
        where TEvent : GlazeEvent
    {
        ArgumentNullException.ThrowIfNull(handler);

        var eventType = typeof(TEvent);
        var subscription = new Subscription(
            this,
            eventType,
            value => handler((TEvent)value));

        lock (_sync)
        {
            _subscriptions[eventType] = _subscriptions.TryGetValue(eventType, out var subscriptions)
                ? [.. subscriptions, subscription]
                : [subscription];
        }

        return subscription;
    }

    public bool HasSubscribers<TEvent>()
        where TEvent : GlazeEvent
    {
        lock (_sync)
        {
            return _subscriptions.ContainsKey(typeof(TEvent));
        }
    }

    public void Publish<TEvent>(TEvent glazeEvent)
        where TEvent : GlazeEvent
    {
        ArgumentNullException.ThrowIfNull(glazeEvent);

        var eventType = glazeEvent.GetType();
        Subscription[] subscriptions;

        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(eventType, out subscriptions!))
            {
                return;
            }
        }

        var measure = _latency is not null;
        var startTimestamp = measure ? Stopwatch.GetTimestamp() : 0L;

        try
        {
            foreach (var subscription in subscriptions)
            {
                try
                {
                    subscription.Invoke(glazeEvent);
                }
                catch (Exception exception)
                {
                    if (_exceptionHandler is null)
                    {
                        throw;
                    }

                    _exceptionHandler(exception);
                }
            }
        }
        finally
        {
            if (measure)
            {
                _latency!.Record(Stopwatch.GetElapsedTime(startTimestamp));
            }
        }
    }

    private void Remove(Type eventType, Subscription subscription)
    {
        lock (_sync)
        {
            if (!_subscriptions.TryGetValue(eventType, out var subscriptions))
            {
                return;
            }

            var index = Array.IndexOf(subscriptions, subscription);
            if (index < 0) return;
            if (subscriptions.Length == 1)
            {
                _subscriptions.Remove(eventType);
                return;
            }

            var remaining = new Subscription[subscriptions.Length - 1];
            Array.Copy(subscriptions, remaining, index);
            Array.Copy(subscriptions, index + 1, remaining, index, remaining.Length - index);
            _subscriptions[eventType] = remaining;
        }
    }

    private sealed class Subscription : IDisposable
    {
        private readonly EventManager _owner;
        private readonly Type _eventType;
        private readonly Action<GlazeEvent> _handler;
        private int _disposed;

        public Subscription(EventManager owner, Type eventType, Action<GlazeEvent> handler)
        {
            _owner = owner;
            _eventType = eventType;
            _handler = handler;
        }

        public void Invoke(GlazeEvent glazeEvent)
        {
            if (Volatile.Read(ref _disposed) == 0)
            {
                _handler(glazeEvent);
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                _owner.Remove(_eventType, this);
            }
        }
    }
}
