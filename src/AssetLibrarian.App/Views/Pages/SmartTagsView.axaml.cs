using Avalonia;
using Avalonia.Controls;
using AssetLibrarian.App.ViewModels;

namespace AssetLibrarian.App.Views.Pages;

public partial class SmartTagsView : UserControl
{
    public SmartTagsView()
    {
        InitializeComponent();
        // Double-clicking a file opens or closes it (not when the click was on its tick box or arrow).
        FileList.DoubleTapped += (_, e) =>
        {
            if (e.Source is CheckBox or Button) return;
            if (RightClick.ItemAt(e.Source as Visual, FileList).Item is SmartFileRow f && DataContext is SmartTagsViewModel vm) vm.ToggleFile(f);
        };
        TagList.DoubleTapped += (_, e) =>
        {
            if (e.Source is CheckBox or Button) return;
            if (RightClick.ItemAt(e.Source as Visual, TagList).Item is SmartTagRow t && DataContext is SmartTagsViewModel vm) vm.ToggleTag(t);
        };
    }
}
