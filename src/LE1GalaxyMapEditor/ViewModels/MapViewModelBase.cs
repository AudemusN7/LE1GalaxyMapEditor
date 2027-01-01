using LE1GalaxyMapEditor.Infrastructure;

namespace LE1GalaxyMapEditor.ViewModels;

public abstract class MapViewModelBase : ObservableObject
{
    private int _refreshToken;

    protected MapViewModelBase(Action<HierarchyNodeViewModel> select)
    {
        SelectCommand = new RelayCommand<HierarchyNodeViewModel>(node =>
        {
            if (node is not null) select(node);
        });
    }

    public RelayCommand<HierarchyNodeViewModel> SelectCommand { get; }
    public abstract string Summary { get; }

    protected static string CountLabel(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    public int RefreshToken { get => _refreshToken; private set => SetProperty(ref _refreshToken, value); }

    public void Refresh() => RefreshToken++;
}
