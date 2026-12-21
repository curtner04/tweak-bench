using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using TweakBench.App;
using TweakBench.Core;

// Run via tests\TrayUi.ps1. Use real WPF caption messages on a new desktop which is
// never made active. Fake the tray boundary, including Explorer restart and add failure.
public sealed class TrayUi
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr mode, int flags, int access, IntPtr attributes);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr hwnd, int message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessageW(string name);

    public static string Run()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TWEAKBENCH_DATA")) ||
            File.Exists(Paths.SettingsFile)) throw new InvalidOperationException("Use a new isolated data folder.");
        var desktop = CreateDesktopW("TBTest-" + Guid.NewGuid().ToString("N"), IntPtr.Zero, IntPtr.Zero, 0, 0x1ff, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        string result = "";
        Exception failure = null;
        var thread = new Thread(delegate()
        {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new Win32Exception(Marshal.GetLastWin32Error());
                result = new TrayUi().Exercise();
            }
            catch (Exception e) { failure = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(30000)) throw new TimeoutException("The test desktop did not return to idle.");
        CloseDesktop(desktop);
        if (failure != null) throw new Exception(failure.ToString(), failure);
        return result;
    }

    readonly List<string> passes = new List<string>();
    bool icon, unavailable, closed, failDelete;
    int menuChoice, removes;
    AppWindow host;
    IntPtr handle;

    void Check(bool pass, string name)
    {
        if (!pass) throw new Exception("Failed: " + name + " after " + passes.Count + " checks.");
        passes.Add("Passed " + name);
    }

    bool Icon(IntPtr hwnd, bool visible)
    {
        if (hwnd != handle) throw new Exception("Wrong owner");
        if (!visible) removes++;
        if (!visible && failDelete) { failDelete = false; return false; }
        icon = visible && !unavailable;
        return !visible || icon;
    }

    void Invoke(string method, params object[] args)
    {
        typeof(AppWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(host, args);
    }

    static void Pump()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
    }

    void Open(AppSettings settings)
    {
        host = new AppWindow(MemorySystem.Demo(), settings, true) { SkipAutoRefresh = true };
        closed = false;
        host.Window.ShowInTaskbar = false;
        host.Window.Closed += delegate { closed = true; };
        host.Window.Show();
        Pump();
        handle = new WindowInteropHelper(host.Window).Handle;
        Invoke("AttachTray", new Func<IntPtr, bool, bool>(Icon), new Func<IntPtr, int>(owner => menuChoice));
    }

    void Message(int msg, int wp, int lp)
    {
        SendMessageW(handle, msg, new IntPtr(wp), new IntPtr(lp));
        Pump();
    }

    void Caption() { Message(0x112, 0xf060, 0x02000200); }
    void Callback(int code) { Message(0x8351, 0, (42 << 16) | code); }
    bool Hidden { get { return icon && !closed && !host.Window.IsVisible; } }
    bool Restored { get { return !icon && !closed && host.Window.IsVisible && new WindowInteropHelper(host.Window).Handle == handle; } }

    RadioButton[] Options(SettingsDialog dialog)
    {
        var panel = (StackPanel)((ScrollViewer)dialog.Window.Content).Content;
        return panel.Children.OfType<WrapPanel>().SelectMany(w => w.Children.OfType<RadioButton>())
            .Where(r => r.GroupName == "closeAction").ToArray();
    }

    string Exercise()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        try
        {
            Open(new AppSettings { Theme = "dark", LastPage = "storage", CheckForUpdates = false });
            Caption();
            Check(closed && !icon && removes == 0, "default X closes with no icon");
            Open(AppSettings.Load());
            var dialog = new SettingsDialog(host.Ctx, delegate { });
            var options = Options(dialog);
            Check(options.Length == 2 && options[0].IsChecked == true && options[1].IsChecked == false, "normal settings default");
            options[1].IsChecked = true;
            var saved = AppSettings.Load();
            Check(saved.MinimizeToTrayOnClose && saved.Theme == "dark" && !saved.CheckForUpdates && saved.LastPage == "storage",
                "tray preference persisted immediately without changing other settings");
            dialog.Window.Close();
            using (host.Ctx.BeginBusy("synthetic job"))
            {
                Caption();
                Check(Hidden && host.Ctx.IsBusy, "X hides and keeps active work alive");
                Callback(0x400);
                Check(Restored && host.Ctx.IsBusy && host.Ctx.Settings.LastPage == "storage", "click restores the same page and HWND");
            }
            Caption();
            failDelete = true;
            Callback(0x202);
            Check(Restored && !failDelete, "packed mouse click and retry after a shell deletion failure");
            host.Window.WindowState = WindowState.Maximized;
            Caption();
            host.BringForward();
            Pump();
            Check(Restored && host.Window.WindowState == WindowState.Maximized, "second launch signal restores maximized window");
            Caption();
            Callback(0x401);
            Check(Restored, "keyboard tray activation restores");
            Caption();
            Message(0x8351, 42, 0x202);
            Check(Restored, "legacy click restores");
            Caption();
            menuChoice = 0;
            Callback(0x7b);
            Check(Hidden, "dismissed menu leaves icon");
            menuChoice = 1;
            Callback(0x7b);
            Check(Restored, "tray menu restore");
            Caption();
            int shell = RegisterWindowMessageW("TaskbarCreated");
            icon = false;
            Message(shell, 0, 0);
            Check(Hidden, "Explorer restart re-adds icon");
            unavailable = true;
            Message(shell, 0, 0);
            Check(Restored, "Explorer outage restores the window");
            Caption();
            Check(Restored, "failed registration never strands the user");
            unavailable = false;
            Caption();
            menuChoice = 2;
            int before = removes;
            Message(0x8351, 42, 0x205);
            Check(closed && !icon && removes == before + 1, "tray exit closes and removes exactly one icon");
            host.BringForward();
            Pump();
            Check(closed && !icon, "delayed activation cannot revive a closed window");

            Open(AppSettings.Load());
            dialog = new SettingsDialog(host.Ctx, delegate { });
            options = Options(dialog);
            Check(options[1].IsChecked == true, "tray option selected on reopening settings");
            options[0].IsChecked = true;
            dialog.Window.Close();
            Check(!AppSettings.Load().MinimizeToTrayOnClose, "switching back persists immediately");
            Caption();
            Check(closed && !icon, "switching back changes the next X");
            Open(saved);
            Invoke("ExitWindow");
            Check(closed && !icon, "explicit main menu exit");
            Open(saved);
            Message(0x10, 0, 0);
            Check(closed && !icon, "direct Windows close request bypasses tray");
            Open(saved);
            var history = host.Pages.OfType<HistoryPage>().Single();
            var checkHistory = typeof(HistoryPage).GetMethod("ReadyForHistory", BindingFlags.NonPublic | BindingFlags.Instance);
            Func<bool> ready = () => (bool)checkHistory.Invoke(history, null);
            host.Ctx.Engine.WrongUserReason = "Different account";
            Check(!ready(), "History rejects an account mismatch");
            host.Ctx.Engine.WrongUserReason = null;
            using (host.Ctx.BeginBusy("fixture")) Check(!ready(), "History waits for pending work");
            host.Ctx.UpdatePending = true;
            Check(!ready(), "History waits for an update");
            host.Ctx.UpdatePending = false;
            Check(ready(), "History is ready after blockers clear");
            string blocked = Paths.SettingsFile + ".tmp";
            Directory.CreateDirectory(blocked);
            bool replacement = false;
            try
            {
                Invoke("RestartWith", new Func<IDisposable>(delegate { replacement = true; return new MemoryStream(); }));
                Check(!replacement && Restored, "failed settings write keeps the original window and skips replacement");
                bool rejected = false;
                try { Invoke("LeaveForUpdate", new Action(delegate { replacement = true; })); }
                catch (TargetInvocationException e) { rejected = e.InnerException is IOException || e.InnerException is UnauthorizedAccessException; }
                Check(rejected && !replacement && Restored, "failed settings write prevents an update handoff");
            }
            finally { Directory.Delete(blocked); }
            Caption();
            bool prepared = false;
            Invoke("RestartWith", new Func<IDisposable>(delegate { prepared = true; return new MemoryStream(); }));
            Check(prepared && closed && !icon && AppSettings.Load().MinimizeToTrayOnClose, "restart saves and closes after preparing a replacement");
            Open(saved);
            Caption();
            bool handedOff = false;
            Invoke("LeaveForUpdate", new Action(delegate { handedOff = true; }));
            Check(handedOff && closed && !icon, "update handoff exits cleanly while hidden");
            Open(saved);
            Caption();
            Invoke("EndSession");
            host.Window.Close();
            Check(closed && !icon, "session end exits while hidden");
            Open(saved);
            Caption();
            host.ForceClose();
            Check(closed && !icon, "forced close leaves no icon");
            return string.Join(Environment.NewLine, passes) + Environment.NewLine + passes.Count + " tray checks passed.";
        }
        finally { application.Shutdown(); }
    }
}
