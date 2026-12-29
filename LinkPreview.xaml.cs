using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Windows.System;

namespace Inow;

public partial class LinkPreview : Window
{
    readonly WebTarget[] links;
    int index;
    bool launching;
    internal Func<Uri, Task<bool>> Browse { get; set; } = async address =>
        await Launcher.LaunchUriAsync(address, new LauncherOptions { IgnoreAppUriHandlers = true });

    internal LinkPreview(WebTarget[] targets)
    {
        links = targets;
        InitializeComponent();
        ReviewArea.MaxHeight = Math.Clamp(SystemParameters.WorkArea.Height - 240, 120, 360);
        Pager.Visibility = links.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        Loaded += (_, _) => { Cancel.Focus(); Motion.FadeIn(Sheet); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Display();
    }

    void Display()
    {
        var link = links[index];
        IndexLabel.Text = $"{index + 1} / {links.Length}";
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < links.Length;
        Host.Text = link.Address.IdnHost;
        Address.Text = link.Address.AbsoluteUri;
        Risk.Text = link.Warning;
        Warning.Visibility = Acknowledge.Visibility = Risk.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Acknowledge.IsChecked = false;
        Error.Visibility = Visibility.Collapsed;
        ReviewArea.ScrollToTop();
        UrlScroll.ScrollToTop();
        Open.IsEnabled = CanLaunch;
        Cancel.Focus();
    }

    bool CanLaunch => !launching && (links[index].Warning.Length == 0 || Acknowledge.IsChecked == true);
    void ConfirmChanged(object sender, RoutedEventArgs e) => Open.IsEnabled = CanLaunch;
    void Move(object sender, RoutedEventArgs e)
    {
        index += sender == Next ? 1 : -1;
        Display();
        Motion.FadeIn(LinkContent, 110);
    }
    void Dismiss(object sender, RoutedEventArgs e) => Close();
    async void Launch(object sender, RoutedEventArgs e)
    {
        if (!CanLaunch) return;
        launching = true;
        Open.IsEnabled = Pager.IsEnabled = Acknowledge.IsEnabled = false;
        bool opened;
        try { opened = await Browse(links[index].Address); }
        catch (Exception) { opened = false; }
        if (!IsVisible) return;
        if (opened) { Close(); return; }
        launching = false;
        Open.IsEnabled = Pager.IsEnabled = Acknowledge.IsEnabled = true;
        Error.Text = "无法打开链接，请检查默认浏览器设置。";
        Error.Visibility = Visibility.Visible;
    }
}
