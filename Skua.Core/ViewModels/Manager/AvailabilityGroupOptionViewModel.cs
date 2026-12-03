using CommunityToolkit.Mvvm.ComponentModel;

namespace Skua.Core.ViewModels.Manager;

public partial class AvailabilityGroupOptionViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _loading;

    public AvailabilityGroupOptionViewModel(string name, bool notify, bool beep, Action changed)
    {
        Name = name;
        _changed = changed;
        _loading = true;
        Notify = notify;
        Beep = beep;
        _loading = false;
    }

    public string Name { get; }

    // Highlight the rows of this group when they come back.
    [ObservableProperty]
    private bool _notify;

    [ObservableProperty]
    private bool _beep;

    // Sets the values read from the file without asking for a save.
    public void Load(bool notify, bool beep)
    {
        _loading = true;
        try
        {
            Notify = notify;
            Beep = beep;
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnNotifyChanged(bool value)
    {
        if (!_loading)
            _changed();
    }

    partial void OnBeepChanged(bool value)
    {
        if (!_loading)
            _changed();
    }
}
