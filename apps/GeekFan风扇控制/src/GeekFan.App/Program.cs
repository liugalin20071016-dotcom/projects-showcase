namespace GeekFan.App;

internal static class Program
{
    private const string InstanceMutex = @"Local\GeekFan.App";
    private const string ShowEvent = @"Local\GeekFan.App.Show";

    [STAThread]
    private static void Main(string[] args)
    {
        using var mutex = new Mutex(true, InstanceMutex, out var first);
        if (args.Contains("--gpu-reset"))
        {
            // Registered in RunOnce while 独显独占 has changes: the first sign-in after a restart puts
            // every program's GPU setting back, even when GeekFan does not start with Windows.
            // A running GeekFan already did this when it started.
            if (first)
                GpuSwitch.ResetAfterRestart();
            return;
        }
        if (!first)
        {
            // Second launch: bring the running window forward instead.
            try
            {
                using var show = EventWaitHandle.OpenExisting(ShowEvent);
                show.Set();
            }
            catch
            {
            }
            return;
        }

        using var showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
        ApplicationConfiguration.Initialize();
        var form = new MainForm(startHidden: args.Contains("--tray"));
        var listener = new Thread(() =>
        {
            while (showSignal.WaitOne())
            {
                if (form.IsDisposed)
                    return;
                form.BeginInvoke(form.ShowMainWindow);
            }
        })
        {
            IsBackground = true,
            Name = "GeekFan show signal"
        };
        listener.Start();
        Application.Run(form);
    }
}
