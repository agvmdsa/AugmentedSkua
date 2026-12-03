using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Models.Availability;
using Skua.Core.Utils;

namespace Skua.Core.ViewModels.Manager;

public partial class AvailabilityRowViewModel : ObservableObject
{
    public AvailabilityRowViewModel(AvailabilityRowData data)
    {
        QuestId = data.QuestId;
        Name = data.Name;
        Kind = data.Kind == ResetKind.Weekly ? "Weekly" : "Daily";
        Apply(data);
    }

    public int QuestId { get; }

    public string Name { get; }

    public string Kind { get; }

    [ObservableProperty]
    private AvailabilityStatus _status;

    [ObservableProperty]
    private string _statusText = string.Empty;

    // Why the quest is locked or unknown, or that the status is projected because the client is closed.
    [ObservableProperty]
    private string _reasonText = string.Empty;

    // When a done quest comes back, in local and server time.
    [ObservableProperty]
    private string _availableAtText = string.Empty;

    [ObservableProperty]
    private string _countdownText = string.Empty;

    // The last read failed: the status is from an earlier good read.
    [ObservableProperty]
    private bool _isStale;

    // The quest came back since the user last looked (set by the tab from the notifier's events, not by Apply).
    [ObservableProperty]
    private bool _isHighlighted;

    public void Apply(AvailabilityRowData data)
    {
        Status = data.Status;
        StatusText = data.StatusText;
        ReasonText = data.ReasonText;
        AvailableAtText = data.AvailableAtText;
        CountdownText = data.CountdownText;
        IsStale = data.IsStale;
    }
}
