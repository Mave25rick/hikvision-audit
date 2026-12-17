using System;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;

namespace VideoRetentionPro.Application.Common;

/// <summary>
/// Bus de eventos en memoria seguro para múltiples hilos para desacoplar componentes UI y servicios de fondo.
/// </summary>
public interface IEventAggregator
{
    void Subscribe<TEvent>(Action<TEvent> action);
    void Unsubscribe<TEvent>(Action<TEvent> action);
    void Publish<TEvent>(TEvent eventToPublish);
}

public class EventAggregator : IEventAggregator
{
    private readonly ConcurrentDictionary<Type, ImmutableArray<Delegate>> _subscribers = new();

    public void Subscribe<TEvent>(Action<TEvent> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var type = typeof(TEvent);
        _subscribers.AddOrUpdate(
            type,
            _ => ImmutableArray.Create<Delegate>(action),
            (_, existing) => existing.Contains(action) ? existing : existing.Add(action));
    }

    public void Unsubscribe<TEvent>(Action<TEvent> action)
    {
        if (action == null) return;
        var type = typeof(TEvent);
        while (_subscribers.TryGetValue(type, out var existing))
        {
            var updated = existing.Remove(action);
            if (updated.IsEmpty)
            {
                if (_subscribers.TryRemove(System.Collections.Generic.KeyValuePair.Create(type, existing)))
                    return;
            }
            else if (_subscribers.TryUpdate(type, updated, existing))
            {
                return;
            }
        }
    }

    public void Publish<TEvent>(TEvent eventToPublish)
    {
        if (!_subscribers.TryGetValue(typeof(TEvent), out var snapshot))
            return;

        foreach (var subscriber in snapshot)
        {
            if (subscriber is Action<TEvent> typedAction)
            {
                try
                {
                    typedAction(eventToPublish);
                }
                catch (Exception ex)
                {
                    Trace.TraceError("Error no controlado en suscriptor de {0}: {1}", typeof(TEvent).Name, ex);
                }
            }
        }
    }
}
