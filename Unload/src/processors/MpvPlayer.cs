using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace unload {
    internal static class LibMpv {
        private const string Dll = "libmpv-2";

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_create();

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_initialize(IntPtr ctx);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_option_string(IntPtr ctx,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_property_string(IntPtr ctx,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_get_property(IntPtr ctx,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            int format, out double data);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_command(IntPtr ctx, IntPtr[] args);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_terminate_destroy(IntPtr ctx);

        public const int MPV_FORMAT_DOUBLE = 5;

        public static int Command(IntPtr ctx, params string[] args) {
            var ptrs = new IntPtr[args.Length + 1];
            try {
                for (int i = 0; i < args.Length; i++)
                    ptrs[i] = Marshal.StringToCoTaskMemUTF8(args[i]);

                ptrs[args.Length] = IntPtr.Zero;
                return mpv_command(ctx, ptrs);
            }
            finally {
                foreach (var p in ptrs)
                    if (p != IntPtr.Zero) Marshal.FreeCoTaskMem(p);
            }
        }
    }

    public sealed class MpvPlayerHost : HwndHost {
        private static bool resolverSet;
        private IntPtr mpvCtx;
        private IntPtr childHwnd;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName,
            int style, int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;

        public TimeSpan Position {
            get {
                if (mpvCtx == IntPtr.Zero) return TimeSpan.Zero;
                int err = LibMpv.mpv_get_property(mpvCtx, "time-pos", LibMpv.MPV_FORMAT_DOUBLE, out double secs);
                return err >= 0 ? TimeSpan.FromSeconds(secs) : TimeSpan.Zero;
            }
        }

        protected override HandleRef BuildWindowCore(HandleRef hwndParent) {
            int w = double.IsNaN(Width) ? (int)ActualWidth : (int)Width;
            int h = double.IsNaN(Height) ? (int)ActualHeight : (int)Height;

            if (w <= 0) w = 640;

            if (h <= 0) h = 480;

            childHwnd = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE,
                0, 0, w, h, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

            if (!resolverSet) {
                string dllDir = Path.Combine(AppContext.BaseDirectory, "mpv");
                NativeLibrary.SetDllImportResolver(typeof(LibMpv).Assembly, (name, asm, path) => {
                    if (name == "libmpv-2") {
                        string full = Path.Combine(dllDir, "libmpv-2.dll");

                        if (File.Exists(full))
                            return NativeLibrary.Load(full);
                    }

                    return IntPtr.Zero;
                });
                resolverSet = true;
            }

            mpvCtx = LibMpv.mpv_create();

            if (mpvCtx == IntPtr.Zero)
                throw new InvalidOperationException("mpv_create returned null");

            LibMpv.mpv_set_option_string(mpvCtx, "wid", childHwnd.ToString());
            LibMpv.mpv_set_option_string(mpvCtx, "pause", "yes");
            LibMpv.mpv_set_option_string(mpvCtx, "log-file",
                Path.Combine(AppContext.BaseDirectory, "mpv.log"));
            LibMpv.mpv_set_option_string(mpvCtx, "msg-level", "all=v");
            LibMpv.mpv_initialize(mpvCtx);

            LibMpv.mpv_set_property_string(mpvCtx, "volume", "100");
            LibMpv.mpv_set_property_string(mpvCtx, "mute", "no");

            LibMpv.mpv_set_property_string(mpvCtx, "osd-font-size", "72");
            LibMpv.mpv_set_property_string(mpvCtx, "osd-color", "#FF3030");
            LibMpv.mpv_set_property_string(mpvCtx, "osd-back-color", "#80000000");
            LibMpv.mpv_set_property_string(mpvCtx, "osd-align-x", "right");
            LibMpv.mpv_set_property_string(mpvCtx, "osd-align-y", "top");
            LibMpv.mpv_set_property_string(mpvCtx, "osd-bold", "yes");

            return new HandleRef(this, childHwnd);
        }

        public void Load(string path) {
            LibMpv.Command(mpvCtx, "loadfile", path);
        }

        public void SeekAsync(double seconds) {
            LibMpv.Command(mpvCtx, "seek", seconds.ToString("F3"), "absolute");
        }

        public void Resume() {
            LibMpv.mpv_set_property_string(mpvCtx, "volume", "100");
            LibMpv.mpv_set_property_string(mpvCtx, "mute", "no");
            LibMpv.mpv_set_property_string(mpvCtx, "pause", "no");
        }

        public void Pause() {
            LibMpv.mpv_set_property_string(mpvCtx, "pause", "yes");
        }

        public void ShowOsdText(string text) {
            LibMpv.Command(mpvCtx, "show-text", text, "999999");
        }

        public void HideOsdText() {
            LibMpv.Command(mpvCtx, "show-text", "", "0");
        }

        protected override void DestroyWindowCore(HandleRef hwnd) {
            if (mpvCtx != IntPtr.Zero) {
                LibMpv.mpv_terminate_destroy(mpvCtx);
                mpvCtx = IntPtr.Zero;
            }

            DestroyWindow(hwnd.Handle);
        }
    }
}
