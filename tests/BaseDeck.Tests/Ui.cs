using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace BaseDeck.Tests;

/// <summary>One WPF thread for all window tests; windows are shown far off screen and never take the focus.</summary>
internal static class Ui
{
    private static readonly Lazy<Dispatcher> Thread = new(() =>
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var t = new System.Threading.Thread(() =>
        {
            var app = new App();
            app.InitializeComponent();
            app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            ready.SetResult(Dispatcher.CurrentDispatcher);
            Dispatcher.Run();
        }) { IsBackground = true };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return ready.Task.Result;
    });

    public static Task Run(Func<Task> action) => Thread.Value.InvokeAsync(action).Task.Unwrap();

    public static void ShowOffScreen(Window w)
    {
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Left = w.Top = -6000;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Show();
    }

    public static async Task Idle(int ms = 0)
    {
        if (ms > 0) await Task.Delay(ms);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    public static void Save(Window w, string file, double scale = 1)
    {
        w.UpdateLayout();
        var content = (FrameworkElement)w.Content;
        var size = new Size(w.ActualWidth, w.ActualHeight);
        if (content.ActualWidth > 0) size = new Size(content.ActualWidth + content.Margin.Left + content.Margin.Right, content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(w.Background is SolidColorBrush { Color.A: 255 } b ? b : new SolidColorBrush(Color.FromRgb(0x1C, 0x1F, 0x26)), null, new Rect(size));
            dc.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                null, new Rect(content.Margin.Left, content.Margin.Top, content.ActualWidth, content.ActualHeight));
        }
        var bmp = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(visual);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        using var f = File.Create(file);
        png.Save(f);
    }
}
