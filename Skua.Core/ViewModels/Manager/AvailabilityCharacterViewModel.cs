using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Utils;

namespace Skua.Core.ViewModels.Manager;

public partial class AvailabilityCharacterViewModel : ObservableObject
{
    public AvailabilityCharacterViewModel(AvailabilityCharacterData data)
    {
        Key = data.Key;
        Apply(data);
    }

    // The state file name, which identifies the character.
    public string Key { get; }

    [ObservableProperty]
    private string _name = string.Empty;

    // "Client running, updated 1m ago" or "Last seen 2h 03m ago (client closed)".
    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isLive;

    [ObservableProperty]
    private int _availableCount;

    public string Display => $"{Name}  ({AvailableCount} available)";

    // "2 back": quests that came back and are still highlighted; empty when none.
    [ObservableProperty]
    private string _returnedText = string.Empty;

    public void SetReturned(int count)
    {
        ReturnedText = count > 0 ? $"{count} back since you looked" : string.Empty;
    }

    public void Apply(AvailabilityCharacterData data)
    {
        Name = data.Name;
        StatusText = data.ConnectionText;
        IsLive = data.ClientRunning;
        AvailableCount = data.AvailableCount;
    }

    partial void OnNameChanged(string value)
    {
        OnPropertyChanged(nameof(Display));
    }

    partial void OnAvailableCountChanged(int value)
    {
        OnPropertyChanged(nameof(Display));
    }
}
