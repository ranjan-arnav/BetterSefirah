using Microsoft.UI.Windowing;
using Sefirah.UserControls;
using Sefirah.ViewModels;
using Windows.Graphics;
namespace Sefirah.Views.WindowViews;

public sealed partial class CallWindow : Window
{
    private const int WindowWidth = 350;
    private const int SingleCallWindowHeight = 160;
    private const int DualCallWindowHeight = 230;
    private readonly CallView callView;
#if WINDOWS
    private XamlRoot? xamlRoot;
    private double rasterizationScale = 1;
    private bool hasSecondarySession;
#endif

    public CallWindowViewModel ViewModel { get; }

    public CallWindow()
    {
        ViewModel = new CallWindowViewModel();
        InitializeComponent();
        callView = new CallView(ViewModel);
        Content = callView;

        Title = "Call window";
        this.SetWindowIcon();

        var overlapped = (AppWindow.Presenter as OverlappedPresenter) ?? OverlappedPresenter.Create();
        overlapped.IsResizable = false;
        overlapped.IsMaximizable = false;
        overlapped.IsMinimizable = true;
        overlapped.IsAlwaysOnTop = true;
#if WINDOWS
        ExtendsContentIntoTitleBar = true;
        callView.Loaded += OnCallViewLoaded;
#endif
        UpdateWindowSize(false);
        Ioc.Default.GetRequiredService<IAppThemeModeService>().ManageAppearance(this);
        Closed += OnClosed;
        Activate();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        Closed -= OnClosed;
#if WINDOWS
        callView.Loaded -= OnCallViewLoaded;
        if (xamlRoot is not null)
            xamlRoot.Changed -= OnXamlRootChanged;
#endif
        ViewModel.Dispose();
    }

    public void UpdateWindowSize(bool hasSecondarySession)
    {
        var height = hasSecondarySession ? DualCallWindowHeight : SingleCallWindowHeight;
#if WINDOWS
        this.hasSecondarySession = hasSecondarySession;
        var size = new SizeInt32
        {
            Width = (int)Math.Ceiling(WindowWidth * rasterizationScale),
            Height = (int)Math.Ceiling(height * rasterizationScale),
        };
        if (AppWindow.ClientSize.Width != size.Width || AppWindow.ClientSize.Height != size.Height)
            AppWindow.ResizeClient(size);
#else
        AppWindow.Resize(new SizeInt32 { Width = WindowWidth, Height = height });
#endif
    }

#if WINDOWS
    private void OnCallViewLoaded(object sender, RoutedEventArgs args)
    {
        callView.Loaded -= OnCallViewLoaded;
        xamlRoot = callView.XamlRoot;
        if (xamlRoot is null) return;

        xamlRoot.Changed += OnXamlRootChanged;
        OnXamlRootChanged(xamlRoot, null);
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs? args)
    {
        if (rasterizationScale == sender.RasterizationScale) return;

        rasterizationScale = sender.RasterizationScale;
        UpdateWindowSize(hasSecondarySession);
    }
#endif
}
