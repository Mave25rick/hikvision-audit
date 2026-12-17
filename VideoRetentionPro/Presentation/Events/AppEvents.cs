using System.Collections.Generic;
using VideoRetentionPro.Domain.Entities;
using VideoRetentionPro.Domain.ValueObjects;

namespace VideoRetentionPro.Presentation.Events;

/// <summary>
/// Event published when an analysis batch completely finishes.
/// </summary>
public record AnalysisCompletedEventArgs(IReadOnlyList<ChannelResult> Results);

/// <summary>
/// Event published when the store configuration (add/edit/delete/enable) is changed.
/// </summary>
public record ConfigurationChangedEventArgs;

/// <summary>
/// Event published when the active database engine or connection string is updated at runtime.
/// </summary>
public record DatabaseChangedEventArgs;

/// <summary>
/// Event published when hardware inventory is scanned, edited, or cleaned up.
/// </summary>
public record InventoryChangedEventArgs;
