using System.Windows.Controls;
using System.Windows.Threading;

namespace QuickTranslate.Helpers;

/// <summary>Drives the temporary visibility flag used by the shared thin scrollbars.</summary>
internal sealed class ScrollBarHint
{
    private readonly ScrollViewer _viewer;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1.2) };

    public ScrollBarHint(ScrollViewer viewer)
    {
        _viewer = viewer;
        _timer.Tick += (_, _) => Hide();
        viewer.IsVisibleChanged += (_, _) =>
        {
            if (!viewer.IsVisible)
                Hide();
        };
    }

    public void Reveal()
    {
        _viewer.Tag = true;
        _timer.Stop();
        _timer.Start();
    }

    private void Hide()
    {
        _timer.Stop();
        _viewer.Tag = false;
    }
}
