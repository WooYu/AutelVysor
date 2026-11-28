using System.IO;
using System.Windows;
using System.Windows.Controls;
using AutelVysor.Controls;
using AutelVysor.Models;
using AutelVysor.Services;

internal static partial class Program
{
    private static async Task ApkDowngrade()
    {
        var path = Path.Combine(StateDirectory, "older app 中文.apk");
        Check(await Bridge().InstallAsync("test-device", path) == "Success", "Downgrade did not succeed");
        Check(File.ReadAllLines(State("install-args")).SequenceEqual(new[] { "-s", "test-device", "install", "-r", "-d", path }), "APK path or install flags lost at process boundary");
        File.WriteAllText(State("reject-downgrade"), "1");
        try
        {
            try { await Bridge().InstallAsync("test-device", path); throw new Exception("Android rejection was reported as success"); }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.Contains("INSTALL_FAILED_VERSION_DOWNGRADE") && ex.Message.Contains("even with -d"), "Downgrade rejection lost diagnostics or explanation");
            }
        }
        finally { File.Delete(State("reject-downgrade")); }
    }

    private static Task SessionListCloseButtons()
    {
        var window = new AutelVysor.MainWindow();
        try
        {
            var first = TestDevice() with { ApiLevel = 19 };
            DebugCallMain(window, "OpenSession", first);
            DebugCallMain(window, "OpenSession", first with { Serial = "other-device" });
            var tabs = (TabControl)window.FindName("SessionTabs");
            var survivor = tabs.Items[1];
            var list = (ListBox)window.FindName("SessionList");
            for (var remaining = 2; remaining > 0; remaining--)
            {
                var row = (DockPanel)list.ItemTemplate.LoadContent();
                row.DataContext = list.Items[0];
                var button = (Button)row.Children[0];
                Check(button.Visibility == Visibility.Visible, "Session close is hidden");
                // Raise the real XAML handler on a template row without loading mirror processes.
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Check(tabs.Items.Count == remaining - 1 && list.Items.Count == remaining - 1, "Sidebar and tabs diverged after close");
                if (remaining == 2) Check(ReferenceEquals(tabs.Items[0], survivor), "Sidebar close removed active rather than requested session");
            }
            Check(((FrameworkElement)window.FindName("EmptyWorkspace")).Visibility == Visibility.Visible, "Last close did not restore empty workspace");
        }
        finally { window.Close(); }
        return Task.CompletedTask;
    }

    private static async Task ScreenRecoveryGuard()
    {
        var settings = new AppSettings();
        using (var view = new MirrorSessionControl(Bridge(), null, null, settings, TestDevice()))
        {
            ((Button)view.FindName("ScreenOnButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(((TextBlock)view.FindName("StatusText")).Text.Contains("was not sent"), "Unattached mirror falsely reported screen-on success");
        }
        var before = File.Exists(State("calls")) ? File.ReadAllLines(State("calls")).Length : 0;
        using (var view = new MirrorSessionControl(Bridge(), null, null, settings, TestDevice() with { ApiLevel = 19 }))
        {
            ((Button)view.FindName("ScreenOnButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var until = DateTime.UtcNow.AddSeconds(3);
            string[] calls;
            do
            {
                await Task.Delay(25);
                calls = File.Exists(State("calls")) ? File.ReadAllLines(State("calls")).Skip(before).ToArray() : [];
            } while (!calls.Any(line => line.Contains("keyevent 224")) && DateTime.UtcNow < until);
            Check(calls.Any(line => line.Contains("keyevent 224")) && !calls.Any(line => line.Contains("keyevent 26")), "Legacy recovery must wake rather than toggle power");
        }
    }

    private static async Task ScreenRecovery()
    {
        using (var unattached = new NativeWindowHost())
            Check(!unattached.TurnDeviceScreenOn(), "Screen recovery injected keys without a mirror");
        File.Delete(State("native-hwnd"));
        File.Delete(State("native-screen-on"));
        var settings = new AppSettings();
        var view = new MirrorSessionControl(Bridge(), new ScrcpyService(Environment.ProcessPath!, settings), null, settings, TestDevice());
        var window = new Window { Width = 700, Height = 800, Content = view, ShowInTaskbar = false };
        try
        {
            window.Show();
            var host = (NativeWindowHost)view.FindName("ScrcpyHost");
            var until = DateTime.UtcNow.AddSeconds(8);
            while (!host.HasChild && DateTime.UtcNow < until) await Task.Delay(25);
            Check(host.HasChild, "Fake scrcpy did not attach");
            window.Activate();
            await Task.Delay(150);
            Check(window.IsActive && host.FocusEmbeddedWindow(), "Interactive desktop could not activate/focus the native child; screen-on shortcut cannot be tested");
            ((Button)view.FindName("ScreenOnButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            until = DateTime.UtcNow.AddSeconds(3);
            while (!File.Exists(State("native-screen-on")) && DateTime.UtcNow < until) await Task.Delay(25);
            Check(File.Exists(State("native-screen-on")), "Screen-on button did not deliver MOD+Shift+O");
            Check(host.HasChild, "Screen recovery stopped the mirror");
        }
        finally { view.Dispose(); window.Close(); }
    }
}
