using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace TweakBench.App
{
    public sealed partial class AppWindow
    {
        const int WmSysCommand = 0x0112, ScClose = 0xF060, WmDestroy = 2;
        Func<IntPtr, bool, bool> setIcon;
        Func<IntPtr, int> trayMenu;
        IntPtr trayOwner;
        int taskbarCreated;
        bool inTray, menuActive, closed, removalPending;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int RegisterWindowMessageW(string name);
        [DllImport("user32.dll")]
        static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, int message, int action, IntPtr filter);

        // Use the main HWND. No second window, thread or process keeps the app alive.
        void AttachTray(Func<IntPtr, bool, bool> icon, Func<IntPtr, int> popup)
        {
            trayOwner = new WindowInteropHelper(Window).Handle;
            setIcon = icon;
            trayMenu = popup;
            taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            if (Ctx.IsElevated)
            {
                // Explorer normally runs unelevated. Allow only the two shell notifications.
                ChangeWindowMessageFilterEx(trayOwner, TrayIcon.Callback, 1, IntPtr.Zero);
                if (taskbarCreated != 0) ChangeWindowMessageFilterEx(trayOwner, taskbarCreated, 1, IntPtr.Zero);
            }
            HwndSource.FromHwnd(trayOwner).AddHook(TrayMessage);
        }

        IntPtr TrayMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == WmDestroy) RemoveTrayIcon();
            if (closed || leaving || allowClose) return IntPtr.Zero;

            // Catch the caption command before WPF starts closing. Window.Close, WM_CLOSE,
            // application shutdown and the app's handoffs never pass through this branch.
            if (message == WmSysCommand && (wParam.ToInt64() & 0xfff0) == ScClose &&
                Ctx.Settings.MinimizeToTrayOnClose && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
            {
                handled = true;
                if (inTray || !Window.IsVisible) return IntPtr.Zero;
                if (!ShowTrayIcon())
                {
                    SetStatus("Windows could not add the tray icon. Tweak Bench stayed open. Use the ⋯ menu to exit.", true);
                    return IntPtr.Zero;
                }
                inTray = true;
                removalPending = false;
                try { Window.Hide(); }
                catch (InvalidOperationException ex) { RemoveTrayIcon(); SetStatus(ex.Message, true); }
            }
            else if (inTray && taskbarCreated != 0 && message == taskbarCreated)
            {
                // Explorer restarted. If the shell still isn't ready, leave a visible way back.
                if (!ShowTrayIcon()) RestoreWindow();
            }
            else if (inTray && message == TrayIcon.Callback)
            {
                int code = (int)(lParam.ToInt64() & 0xffff);
                int id = (int)((lParam.ToInt64() >> 16) & 0xffff);
                bool legacy = id == 0 && wParam.ToInt64() == TrayIcon.Id;
                if (id != TrayIcon.Id && !legacy) return IntPtr.Zero;
                handled = true;
                // NOTIFYICON_VERSION_4 sends NIN_SELECT / NIN_KEYSELECT and WM_CONTEXTMENU.
                if (code == 0x202 || code == 0x203 || (!legacy && (code == 0x400 || code == 0x401)))
                    RestoreWindow();
                else if (!menuActive && (legacy ? code == 0x205 : code == 0x7b))
                {
                    int choice;
                    menuActive = true;
                    try { choice = trayMenu(hwnd); }
                    finally { menuActive = false; }
                    if (inTray && !leaving && !closed)
                    {
                        if (choice == 1) RestoreWindow();
                        else if (choice == 2) ExitWindow();
                    }
                }
            }
            return IntPtr.Zero;
        }

        bool ShowTrayIcon()
        {
            try { return setIcon(trayOwner, true); }
            catch (Exception ex) { AppLog.Warn("Tray icon unavailable: " + ex.Message); return false; }
        }

        void RemoveTrayIcon()
        {
            if (!inTray && !removalPending) return;
            inTray = false;
            // A busy shell can reject a delete. Retry on the UI thread and again at teardown.
            bool retry = !removalPending;
            removalPending = true;
            try { removalPending = !setIcon(trayOwner, false); }
            catch (Exception ex) { AppLog.Warn("Tray icon removal failed: " + ex.Message); }
            if (retry && removalPending && !closed && !Window.Dispatcher.HasShutdownStarted)
                Window.Dispatcher.BeginInvoke(new Action(() => { if (!inTray && !closed && removalPending) RemoveTrayIcon(); }));
        }

        void RestoreWindow()
        {
            if (closed || leaving || Window.Dispatcher.HasShutdownStarted) return;
            bool hidden = inTray;
            if (hidden) Window.Show();
            if (Window.WindowState == WindowState.Minimized) Window.WindowState = WindowState.Normal;
            Window.Activate();
            if (!hidden) return;
            RemoveTrayIcon();
            // Only these two pages stop their sampling timer when the window is hidden.
            if (current is ResourcesPage || current is GpuPowerPage) current.Shown();
        }

        void ExitWindow()
        {
            if (closed || leaving) return;
            // Keep the ordinary busy/cleanup protections and make their prompts visible.
            if (inTray && Ctx.IsBusy) RestoreWindow();
            Window.Close();
        }

        internal void EndSession()
        {
            if (closed || leaving) return;
            leaving = allowClose = true;
            RemoveTrayIcon();
            SaveEverything(false);
        }
    }
}
