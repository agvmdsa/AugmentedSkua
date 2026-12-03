using CommunityToolkit.Mvvm.ComponentModel;
using Skua.Core.Utils;

namespace Skua.Core.ViewModels.Manager;

public partial class AvailabilityGroupViewModel : ObservableObject
{
    public AvailabilityGroupViewModel(string name)
    {
        Name = name;
    }

    public string Name { get; }

    public RangedObservableCollection<AvailabilityRowViewModel> Rows { get; } = new();

    [ObservableProperty]
    private string _summary = string.Empty;
}
