using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Controls;

public sealed record SimpleLinerListHeaderItem(Control Content);
public sealed record SimpleLinerListFooterItem(Control Content);

public partial class SimpleLinerList : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();

    public static readonly StyledProperty<ObservableCollection<SimpleListItem>?> ListItemsProperty =
        AvaloniaProperty.Register<SimpleLinerList, ObservableCollection<SimpleListItem>?>(nameof(ListItems));

    public static readonly StyledProperty<Control?> ListHeaderProperty =
        AvaloniaProperty.Register<SimpleLinerList, Control?>(nameof(ListHeader));

    public static readonly StyledProperty<Control?> FooterProperty =
        AvaloniaProperty.Register<SimpleLinerList, Control?>(nameof(Footer));

    public ObservableCollection<object> FlattenedItems { get; } = [];

    public SimpleLinerList()
    {
        InitializeComponent();
        ListItems = [];
    }

    public Control? ListHeader
    {
        get => GetValue(ListHeaderProperty);
        set => SetValue(ListHeaderProperty, value);
    }

    public Control? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    public ObservableCollection<SimpleListItem>? ListItems
    {
        get => GetValue(ListItemsProperty);
        set => SetValue(ListItemsProperty, value);
    }

    public bool ItemBackgroundAcrylicBlur => _setting.itemOfListBackgroundAcrylicBlur;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ListItemsProperty)
        {
            if (change.OldValue is ObservableCollection<SimpleListItem> oldItems)
                oldItems.CollectionChanged -= ListItems_CollectionChanged;
            if (change.NewValue is ObservableCollection<SimpleListItem> newItems)
                newItems.CollectionChanged += ListItems_CollectionChanged;
            RebuildFlattenedItems();
        }
        else if (change.Property == ListHeaderProperty || change.Property == FooterProperty)
        {
            RebuildFlattenedItems();
        }
    }

    private void ListItems_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        RebuildFlattenedItems();

    private void RebuildFlattenedItems()
    {
        FlattenedItems.Clear();
        if (ListHeader is not null)
            FlattenedItems.Add(new SimpleLinerListHeaderItem(ListHeader));
        foreach (var item in ListItems ?? [])
            FlattenedItems.Add(item);
        if (Footer is not null)
            FlattenedItems.Add(new SimpleLinerListFooterItem(Footer));
    }

    private void ItemList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ItemList.SelectedItem is not SimpleListItem item)
            return;

        _ = Ioc.Default.GetRequiredService<INavigationService>()
            .NavigateToResourceAsync(item.ResourceId);
    }
}
