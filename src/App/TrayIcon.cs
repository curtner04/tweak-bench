using System;
using System.Reflection;
using System.Runtime.InteropServices;
using TweakBench.Tools;

namespace TweakBench.App
{
    /// <summary>The shell identifies this icon by the main window and Id. No helper window or timer.</summary>
    internal static class TrayIcon
    {
        internal const int Callback = 0x8000 + 0x351, Id = 42;
        const int NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetFocus = 3, NimSetVersion = 4;
        const int NifMessage = 1, NifIcon = 2, NifTip = 4, NifShowTip = 0x80;
        const int NotifyIconVersion4 = 4, WmGetIcon = 0x7f;
        const int TpmRightButton = 0x2, TpmNoNotify = 0x80, TpmReturnCmd = 0x100;

        static TrayNotifier.NotifyIconData Data(IntPtr hwnd) => new TrayNotifier.NotifyIconData
        {
            cbSize = Marshal.SizeOf(typeof(TrayNotifier.NotifyIconData)),
            hWnd = hwnd, uID = Id, szTip = "Tweak Bench", szInfo = "", szInfoTitle = ""
        };

        internal static bool SetVisible(IntPtr hwnd, bool show)
        {
            if (hwnd == IntPtr.Zero) return false;
            var data = Data(hwnd);
            if (!show) return TrayNotifier.Shell_NotifyIcon(NimDelete, ref data);

            // Borrow the small window icon. Only an extracted fallback belongs to us.
            data.hIcon = SendMessageW(hwnd, WmGetIcon, IntPtr.Zero, IntPtr.Zero);
            IntPtr extracted = IntPtr.Zero;
            try
            {
                if (data.hIcon == IntPtr.Zero)
                {
                    if (ExtractIconExW(Assembly.GetExecutingAssembly().Location, 0, IntPtr.Zero, out extracted, 1) != 1 ||
                        extracted == IntPtr.Zero) return false;
                    data.hIcon = extracted;
                }
                data.uCallbackMessage = Callback;
                data.uFlags = NifMessage | NifIcon | NifTip | NifShowTip;
                if (!TrayNotifier.Shell_NotifyIcon(NimAdd, ref data) &&
                    !TrayNotifier.Shell_NotifyIcon(NimModify, ref data)) return false;

                // An unsupported version leaves the registered icon using legacy callbacks.
                // The window accepts either the v4 packed lParam or the legacy wParam ID.
                data.uTimeoutOrVersion = NotifyIconVersion4;
                TrayNotifier.Shell_NotifyIcon(NimSetVersion, ref data);
                return true;
            }
            finally
            {
                if (extracted != IntPtr.Zero) DestroyIcon(extracted);
            }
        }

        internal static int Menu(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !GetCursorPos(out Point cursor)) return 0;
            // Keyboard invocation may leave the pointer on a different monitor.
            var id = new IconId { Size = Marshal.SizeOf(typeof(IconId)), Owner = hwnd, Id = Id };
            if (Shell_NotifyIconGetRect(ref id, out Rect rect) == 0 && rect.Right > rect.Left && rect.Bottom > rect.Top &&
                (cursor.X < rect.Left || cursor.X >= rect.Right || cursor.Y < rect.Top || cursor.Y >= rect.Bottom))
            {
                cursor.X = (rect.Left + rect.Right) / 2;
                cursor.Y = (rect.Top + rect.Bottom) / 2;
            }
            IntPtr popup = CreatePopupMenu();
            if (popup == IntPtr.Zero) return 0;
            try
            {
                if (!AppendMenuW(popup, 0, new UIntPtr(1), "&Restore Tweak Bench") ||
                    !AppendMenuW(popup, 0, new UIntPtr(2), "&Exit Tweak Bench")) return 0;
                SetMenuDefaultItem(popup, 1, false);
                // Foreground ownership and the subsequent WM_NULL let repeated menus dismiss normally.
                SetForegroundWindow(hwnd);
                int choice = TrackPopupMenu(popup, TpmRightButton | TpmNoNotify | TpmReturnCmd,
                    cursor.X, cursor.Y, 0, hwnd, IntPtr.Zero);
                PostMessageW(hwnd, 0, IntPtr.Zero, IntPtr.Zero);
                if (choice == 0)
                {
                    var data = Data(hwnd);
                    TrayNotifier.Shell_NotifyIcon(NimSetFocus, ref data);
                }
                return choice;
            }
            finally { DestroyMenu(popup); }
        }

        [StructLayout(LayoutKind.Sequential)] struct IconId { public int Size; public IntPtr Owner; public int Id; public Guid Guid; }
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
        [DllImport("shell32.dll", ExactSpelling = true)] static extern int Shell_NotifyIconGetRect(ref IconId icon, out Rect rect);
        [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
        [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int ExtractIconExW(string path, int index, IntPtr large, out IntPtr small, int count);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out Point cursor);
        [DllImport("user32.dll")] static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool AppendMenuW(IntPtr menu, int flags, UIntPtr command, string text);
        [DllImport("user32.dll")] static extern bool SetMenuDefaultItem(IntPtr menu, int item, bool byPosition);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr menu, int flags, int x, int y, int reserved, IntPtr hwnd, IntPtr rect);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool DestroyMenu(IntPtr menu);
    }
}
