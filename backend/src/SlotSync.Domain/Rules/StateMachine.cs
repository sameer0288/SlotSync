using SlotSync.Domain.Exceptions;

namespace SlotSync.Domain.Rules;

/// <summary>
/// Allowed status transitions for a document type (purchase order, shipment, ...), declared once as data.
/// Example: new StateMachine&lt;ShipmentStatus&gt;(new() { [Created] = [Confirmed, Cancelled], ... }).
/// </summary>
public sealed class StateMachine<TStatus>(Dictionary<TStatus, TStatus[]> transitions) where TStatus : struct, Enum
{
    public bool CanTransition(TStatus from, TStatus to) =>
        transitions.TryGetValue(from, out var next) && next.Contains(to);

    public IReadOnlyList<TStatus> NextStates(TStatus from) =>
        transitions.TryGetValue(from, out var next) ? next : [];

    public void EnsureCanTransition(TStatus from, TStatus to)
    {
        if (!CanTransition(from, to))
            throw new DomainException($"Cannot change status from {from} to {to}.");
    }
}
