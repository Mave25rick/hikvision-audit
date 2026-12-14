using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace VideoRetentionPro.Application.Common;

/// <summary>
/// A lightweight Event Aggregator (Pub/Sub) used to decouple UI components and background services.
/// </summary>
public interface IEventAggregator
{
    void Subscribe<TEvent>(Action<TEvent> action);
    void Unsubscribe<TEvent>(Action<TEvent> action);
    void Publish<TEvent>(TEvent eventToPublish);
}

public class EventAggregator : IEventAggregator
{
    private readonly ConcurrentDictionary<Type, List<Delegate>> _subscribers = new();

    public void Subscribe<TEvent>(Action<TEvent> action)
    {
        var type = typeof(TEvent);
        _subscribers.AddOrUpdate(
            type,
            new List<Delegate> { action },
            (_, list) =>
            {
                list.Add(action);
                return list;
            });
    }

    public void Unsubscribe<TEvent>(Action<TEvent> action)
    {
        var type = typeof(TEvent);
        if (_subscribers.TryGetValue(type, out var list))
        {
            list.Remove(action);
            if (list.Count == 0)
            {
                _subscribers.TryRemove(type, out _);
            }
        }
    }

    public void Publish<TEvent>(TEvent eventToPublish)
    {
        var type = typeof(TEvent);
        if (_subscribers.TryGetValue(type, out var list))
        {
            foreach (var action in list)
            {
                if (action is Action<TEvent> typedAction)
                {
                    typedAction(eventToPublish);
                }
            }
        }
    }
}
