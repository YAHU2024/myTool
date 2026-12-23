using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using QuickTranslate.Core;
using QuickTranslate.Models;
using QuickTranslate.UI;

internal partial class DemoToolbar : UserControl
{
    private readonly FloatingWindow _window;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private readonly long _presentation;
    private Guid _session;
    private int _length;
    private LogViewerWindow? _logs;
    internal bool IsStreaming => _timer.IsEnabled;
    private Scene Current => (Scene)Scenes.SelectedItem;

    public DemoToolbar(FloatingWindow window, Scene initial)
    {
        InitializeComponent();
        _window = window;
        _presentation = window.BeginReplacement();
        Scenes.ItemsSource = Samples.Scenes;
        Scenes.SelectedItem = initial;
        Scenes.SelectionChanged += (_, _) => Load(Current.Id == "stream");
        Widths.SelectionChanged += (_, _) =>
        {
            double[] widths = [400, 560, 840];
            var area = SystemParameters.WorkArea;
            window.Width = Math.Min(widths[Widths.SelectedIndex], area.Width);
            if (window.IsVisible)
                window.Left = Math.Clamp(window.Left, area.Left, Math.Max(area.Left, area.Right - window.Width));
        };
        Widths.SelectedIndex = 1;
        Reload.Click += (_, _) => Load(false);
        Stream.Click += (_, _) => Load(!_timer.IsEnabled);
        Speed.Click += (_, _) =>
        {
            var (label, interval) = Speed.Content switch
            {
                "1×" => ("2×", 32),
                "2×" => ("0.5×", 130),
                _ => ("1×", 65)
            };
            Speed.Content = label;
            _timer.Interval = TimeSpan.FromMilliseconds(interval);
        };
        Logs.Click += (_, _) => ShowLogs();
        window.RefreshRequested += () => Load(false);
        window.Closed += (_, _) => Stop();
        _timer.Tick += NextFrame;
        Load(initial.Id == "stream");
    }

    private void ShowLogs()
    {
        if (_logs is null)
        {
            _logs = Samples.LogPreview();
            _logs.Owner = _window;
            _logs.Closed += (_, _) => _logs = null;
            _logs.Show();
        }
        _logs.WindowState = WindowState.Normal;
        _logs.Activate();
    }

    private void Stop()
    {
        _timer.Stop();
        Stream.Content = "流式";
        Stream.ToolTip = "分片播放当前内容";
    }

    private void Load(bool streaming)
    {
        _length = 0;
        _session = Guid.NewGuid();
        if (!streaming)
        {
            Complete();
            return;
        }

        Stop();
        _window.SetSessionView(_session, ContentType.Translation,
            new ModeResultState(ModeResultStatus.Loading, "", null, 1, 0, true));
        Stream.Content = "完成";
        Stream.ToolTip = "立即显示全部内容";
        _timer.Start();
    }

    private void NextFrame(object? sender, EventArgs e)
    {
        var text = Current.Text;
        _length = Math.Min(text.Length, _length + Math.Max(4, text.Length / 120));
        _window.UpdateTranslation(_presentation, text[.._length]);
        if (_length == text.Length)
        {
            _window.FlushStreamingUpdate();
            Complete();
        }
    }

    private void Complete()
    {
        Stop();
        _window.SetSessionView(_session, ContentType.Translation,
            new ModeResultState(ModeResultStatus.Completed, Current.Text, null, 1, 0, false));
        if (Current.Thought is { } thought)
        {
            _window.BeginRootThought(_presentation);
            _window.UpdateRootThought(_presentation, thought, false);
            _window.CompleteRootThought(_presentation, false);
        }
    }
}
