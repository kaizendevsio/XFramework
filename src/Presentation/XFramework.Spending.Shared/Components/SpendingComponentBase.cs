using Microsoft.AspNetCore.Components;
using XFramework.Spending.Shared.Services;

namespace XFramework.Spending.Shared.Components;

/// <summary>Re-renders when <see cref="SpendingState"/> changes.</summary>
public abstract class SpendingComponentBase : ComponentBase, IDisposable
{
    [Inject] protected SpendingState State { get; set; } = default!;

    protected override void OnInitialized() => State.Changed += OnStateChanged;

    private void OnStateChanged() => _ = InvokeAsync(StateHasChanged);

    public virtual void Dispose()
    {
        State.Changed -= OnStateChanged;
        GC.SuppressFinalize(this);
    }
}
