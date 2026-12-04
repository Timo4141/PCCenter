using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace PCCenter
{
    /// <summary>Makes the title bar match the app (dark, Windows 11 style) using the DWM, and reads the Windows accent color.</summary>
    public static class WindowTheme
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        const int DWMWA_BORDER_COLOR = 34;
        const int DWMWA_CAPTION_COLOR = 35;
        const int DWMWA_TEXT_COLOR = 36;
        const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

        static int Bgr(byte r, byte g, byte b) => r | (g << 8) | (b << 16);

        public static void Apply(Window w)
        {
            w.SourceInitialized += (s, e) =>
            {
                var h = new WindowInteropHelper(w).Handle;
                int on = 1, round = 2, mica = 2;
                int cap = Bgr(0x0E, 0x0F, 0x13), txt = Bgr(0xEC, 0xEE, 0xF3), border = Bgr(0x2A, 0x2D, 0x38);
                DwmSetWindowAttribute(h, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, 4);
                DwmSetWindowAttribute(h, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, 4);
                DwmSetWindowAttribute(h, DWMWA_CAPTION_COLOR, ref cap, 4);
                DwmSetWindowAttribute(h, DWMWA_TEXT_COLOR, ref txt, 4);
                DwmSetWindowAttribute(h, DWMWA_BORDER_COLOR, ref border, 4);
                DwmSetWindowAttribute(h, DWMWA_SYSTEMBACKDROP_TYPE, ref mica, 4);
            };
        }

        /// <summary>Windows accent color (Settings > Personalization > Colors), or null.</summary>
        public static Color? SystemAccent()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM"))
                {
                    var v = k?.GetValue("ColorizationColor");
                    if (v == null) return null;
                    uint argb = unchecked((uint)(int)v);
                    return Color.FromRgb((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
                }
            }
            catch { return null; }
        }
    }
}
