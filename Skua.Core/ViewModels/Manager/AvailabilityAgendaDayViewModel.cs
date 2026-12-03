using Skua.Core.Utils;

namespace Skua.Core.ViewModels.Manager;

public class AvailabilityAgendaDayViewModel
{
    public AvailabilityAgendaDayViewModel(AvailabilityAgendaDayData data)
    {
        Title = data.Title;
        Entries = data.Entries;
    }

    public string Title { get; }

    public IReadOnlyList<AvailabilityAgendaEntryData> Entries { get; }
}
