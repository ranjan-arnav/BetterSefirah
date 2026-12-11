using Microsoft.UI.Xaml.Input;
using Sefirah.Data.Models;
using Sefirah.ViewModels;
using Windows.System;

namespace Sefirah.Views;

public sealed partial class PhotosPage : Page
{
    private const double MinPhotoSize = 170;

    public PhotosViewModel ViewModel { get; }

    public PhotosPage()
    {
        ViewModel = Ioc.Default.GetRequiredService<PhotosViewModel>();
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.OnPageOpened();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        ViewModel.OnPageClosed();
    }

    private void PhotosGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not RemotePhoto photo) return;

        ViewModel.Open(photo);
        // For the arrow keys and Escape, once the viewer is visible.
        DispatcherQueue.TryEnqueue(() => Viewer.Focus(FocusState.Programmatic));
    }

    private void PhotosPanel_Loaded(object sender, RoutedEventArgs e) => UpdatePhotoSize();

    private void PhotosGridView_SizeChanged(object sender, SizeChangedEventArgs e) => UpdatePhotoSize();

    /// <summary>Square photos in as many columns as fit, filling the width.</summary>
    private void UpdatePhotoSize()
    {
        if (PhotosGridView.ItemsPanelRoot is not ItemsWrapGrid panel) return;

        var width = PhotosGridView.ActualWidth - PhotosGridView.Padding.Left - PhotosGridView.Padding.Right;
        if (width <= 0) return;

        var columns = Math.Max(2, (int)(width / MinPhotoSize));
        // Rounding up by a fraction would push the last column to the next row.
        panel.ItemWidth = panel.ItemHeight = Math.Floor(width / columns);
    }

    private void Viewer_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var command = e.Key switch
        {
            VirtualKey.Escape => ViewModel.CloseViewerCommand,
            VirtualKey.Left => ViewModel.ShowPreviousCommand,
            VirtualKey.Right => ViewModel.ShowNextCommand,
            _ => null,
        };
        if (command is null) return;

        e.Handled = true;
        if (command.CanExecute(null)) command.Execute(null);
    }
}
