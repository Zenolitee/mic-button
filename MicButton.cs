// Mic mute button that lives on the Windows 11 taskbar.
// Left click: mute/unmute every active microphone. Drag: move along the taskbar. Right click: volume and menu.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

public enum MicState { None, Live, Muted }

// ---------- Windows Core Audio ----------

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    void EnumAudioEndpoints(int flow, int stateMask, out IMMDeviceCollection devices);
    void GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection { void GetCount(out int count); void Item(int index, out IMMDevice device); }

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice { void Activate(ref Guid iid, int clsCtx, IntPtr param, [MarshalAs(UnmanagedType.IUnknown)] out object instance); }

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume
{
    void _1(); void _2(); void _3(); void _4(); // _N are unused vtable slots
    void SetMasterVolumeLevelScalar(float level, IntPtr context);
    void _6();
    void GetMasterVolumeLevelScalar(out float level);
    void _8(); void _9(); void _10(); void _11();
    void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, IntPtr context);
    void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

public static class Mic
{
    static IMMDeviceEnumerator Enumerator()
    {
        return (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
    }

    static IAudioEndpointVolume Open(IMMDevice device)
    {
        object volume;
        var iid = typeof(IAudioEndpointVolume).GUID;
        device.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out volume);
        return (IAudioEndpointVolume)volume;
    }

    // Volume is the Windows default microphone only, 0 to 100. Throws when there is none.
    static IAudioEndpointVolume Default()
    {
        IMMDevice device;
        Enumerator().GetDefaultAudioEndpoint(1 /* capture */, 0 /* console */, out device);
        return Open(device);
    }

    public static int GetVolume() { float v; Default().GetMasterVolumeLevelScalar(out v); return (int)Math.Round(v * 100); }
    public static void SetVolume(int percent) { Default().SetMasterVolumeLevelScalar(percent / 100f, IntPtr.Zero); }

    static List<IAudioEndpointVolume> Devices()
    {
        IMMDeviceCollection found;
        Enumerator().EnumAudioEndpoints(1 /* capture */, 1 /* active */, out found);
        int count;
        found.GetCount(out count);
        var list = new List<IAudioEndpointVolume>();
        for (int i = 0; i < count; i++)
        {
            IMMDevice device;
            found.Item(i, out device);
            list.Add(Open(device));
        }
        return list;
    }

    // Muted only when every active mic is muted, so the icon never claims silence that isn't there.
    public static MicState Read()
    {
        var devices = Devices();
        if (devices.Count == 0) return MicState.None;
        foreach (var d in devices)
        {
            bool muted;
            d.GetMute(out muted);
            if (!muted) return MicState.Live;
        }
        return MicState.Muted;
    }

    public static void Toggle()
    {
        bool mute = Read() == MicState.Live;
        foreach (var d in Devices()) d.SetMute(mute, IntPtr.Zero);
    }
}

// ---------- The button ----------

// Dark colours for the right-click menu, to match a dark taskbar.
class DarkColors : ProfessionalColorTable
{
    public static readonly Color Back = Color.FromArgb(44, 44, 44);
    static readonly Color Hot = Color.FromArgb(62, 62, 62), Line = Color.FromArgb(75, 75, 75), Check = Color.FromArgb(96, 180, 240);
    public override Color ToolStripDropDownBackground { get { return Back; } }
    public override Color ImageMarginGradientBegin { get { return Back; } }
    public override Color ImageMarginGradientMiddle { get { return Back; } }
    public override Color ImageMarginGradientEnd { get { return Back; } }
    public override Color MenuItemSelected { get { return Hot; } }
    public override Color MenuItemBorder { get { return Hot; } }
    public override Color MenuBorder { get { return Line; } }
    public override Color SeparatorDark { get { return Line; } }
    public override Color CheckBackground { get { return Check; } }
    public override Color CheckSelectedBackground { get { return Check; } }
}

class MicButton : NativeWindow
{
    const int WM_PAINT_STATE = 0x8001; // WM_APP + 1, posted by the audio thread
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "MicButton", PosKey = @"HKEY_CURRENT_USER\Software\MicButton";

    readonly Host host;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    volatile MicState state = MicState.None;
    volatile bool toggleRequested;
    volatile int volume = -1, volumeRequested = -1; // percent, -1 = none
    bool hover, pressed, dragging;
    int left = Convert.ToInt32(Registry.GetValue(PosKey, "Left", 8) ?? 8); // unscaled pixels from the taskbar's left end
    int grabX, grabLeft;
    IntPtr tray;
    string drawn;

    public MicButton(Host host)
    {
        this.host = host;
        Attach();
        // Audio calls stay off the UI thread: that thread shares input with Explorer's taskbar and must never block.
        var audio = new Thread(AudioLoop) { IsBackground = true };
        audio.SetApartmentState(ApartmentState.MTA);
        audio.Start();
        var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += delegate { Attach(); };
        timer.Start();
    }

    // ponytail: polls twice a second to notice changes made elsewhere; use RegisterControlChangeNotify if that ever shows up in CPU.
    void AudioLoop()
    {
        while (true)
        {
            MicState now;
            try
            {
                if (toggleRequested) { toggleRequested = false; Mic.Toggle(); }
                int wanted = volumeRequested;
                if (wanted >= 0) { Mic.SetVolume(wanted); if (volumeRequested == wanted) volumeRequested = -1; }
                now = Mic.Read();
                volume = now == MicState.None ? -1 : Mic.GetVolume();
            }
            catch (Exception) { now = MicState.None; volume = volumeRequested = -1; } // device unplugged mid-call or audio service restarting; retried next pass
            if (now != state)
            {
                state = now;
                PostMessage(Handle, WM_PAINT_STATE, IntPtr.Zero, IntPtr.Zero);
            }
            wake.WaitOne(500);
        }
    }

    // Creates the button, and puts it back after Explorer restarts or the taskbar changes size.
    void Attach()
    {
        var current = FindWindow("Shell_TrayWnd", null);
        if (current == IntPtr.Zero) return;
        if (Handle == IntPtr.Zero || !IsWindow(Handle) || current != tray)
        {
            if (Handle != IntPtr.Zero) { if (IsWindow(Handle)) DestroyHandle(); else ReleaseHandle(); }
            tray = current;
            drawn = null;
            hover = pressed = dragging = false;
            CreateHandle(new CreateParams
            {
                Caption = "Microphone button",
                Parent = tray,
                Style = 0x40000000 | 0x10000000 | 0x04000000, // CHILD | VISIBLE | CLIPSIBLINGS
                ExStyle = 0x00080000 | 0x08000000             // LAYERED | NOACTIVATE
            });
        }
        Draw();
    }

    void Draw()
    {
        if (Handle == IntPtr.Zero) return;
        RECT bar;
        GetClientRect(tray, out bar);
        float scale = GetDpiForWindow(tray) / 96f;
        int size = (int)(40 * scale), x = Math.Max(0, Math.Min((int)(left * scale), bar.Right - size)), y = (bar.Bottom - size) / 2;
        bool light = LightTheme();

        SetWindowPos(Handle, IntPtr.Zero /* HWND_TOP */, x, y, size, size, 0x0010 /* NOACTIVATE */);
        string key = state + "|" + hover + pressed + light + size;
        if (key == drawn) return;

        Color ink = light ? Color.Black : Color.White;
        Color icon = state == MicState.Muted ? (light ? Color.FromArgb(196, 43, 28) : Color.FromArgb(255, 99, 97))
                   : state == MicState.None ? Color.FromArgb(110, ink) : ink;

        using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            using (var font = new Font("Segoe Fluent Icons", 18 * scale, GraphicsUnit.Pixel))
            using (var brush = new SolidBrush(icon))
            using (var back = new SolidBrush(Color.FromArgb(pressed ? 16 : 28, ink)))
            using (var round = Rounded(size, 5 * scale))
            using (var center = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            {
                g.Clear(Color.FromArgb(1, 255, 255, 255)); // invisible, but alpha 0 would let clicks fall through
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                if (hover) g.FillPath(back, round);
                g.DrawString(state == MicState.Live ? "" : "", font, brush, new RectangleF(0, 0, size, size), center);
            }
            Push(bmp);
        }
        SetWindowText(Handle, state == MicState.Muted ? "Microphone muted, click to unmute"
                            : state == MicState.Live ? "Microphone on, click to mute" : "No microphone found");
        drawn = key;
    }

    static GraphicsPath Rounded(int size, float r)
    {
        var p = new GraphicsPath();
        float d = 2 * r, e = size - 1 - d;
        p.AddArc(0, 0, d, d, 180, 90); p.AddArc(e, 0, d, d, 270, 90);
        p.AddArc(e, e, d, d, 0, 90); p.AddArc(0, e, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    void Push(Bitmap bmp)
    {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero), hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(dc, hbmp);
        var size = new SIZE { W = bmp.Width, H = bmp.Height };
        var src = new POINT();
        var blend = new BLEND { Alpha = 255, Format = 1 };
        UpdateLayeredWindow(Handle, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref src, 0, ref blend, 2);
        SelectObject(dc, old);
        DeleteObject(hbmp);
        DeleteDC(dc);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_PAINT_STATE: Draw(); return;
            case 0x0021: m.Result = (IntPtr)3; return; // WM_MOUSEACTIVATE: don't steal focus
            case 0x0200: // WM_MOUSEMOVE
                if (pressed) Drag();
                else if (!hover) { hover = true; TrackLeave(); Draw(); }
                return;
            case 0x02A3: if (!pressed) { hover = false; Draw(); } return; // WM_MOUSELEAVE
            case 0x0201: // WM_LBUTTONDOWN
                pressed = true;
                grabX = Cursor.Position.X;
                grabLeft = left;
                SetCapture(Handle);
                Draw();
                return;
            case 0x0202: // WM_LBUTTONUP
                if (!pressed) return;
                bool moved = dragging;
                pressed = dragging = false;
                ReleaseCapture();
                if (moved) Registry.SetValue(PosKey, "Left", left);
                else { toggleRequested = true; wake.Set(); }
                TrackLeave(); // clears the hover at once if the pointer ended up elsewhere
                Draw();
                return;
            case 0x0215: // WM_CAPTURECHANGED: something interrupted the press, so neither click nor save
                if (pressed) { if (dragging) left = grabLeft; pressed = dragging = hover = false; Draw(); }
                return;
            case 0x0205: Menu(); return; // WM_RBUTTONUP
        }
        base.WndProc(ref m);
    }

    void Drag()
    {
        float scale = GetDpiForWindow(tray) / 96f;
        int dx = Cursor.Position.X - grabX;
        if (!dragging && Math.Abs(dx) < 5 * scale) return; // a shaky click is still a click
        dragging = true;
        RECT bar;
        GetClientRect(tray, out bar);
        left = (int)Math.Round(Math.Max(0, Math.Min(grabLeft + dx / scale, bar.Right / scale - 40)));
        Draw();
    }

    void TrackLeave()
    {
        var t = new TRACK { Size = Marshal.SizeOf(typeof(TRACK)), Flags = 2, Window = Handle };
        TrackMouseEvent(ref t);
    }

    void Menu()
    {
        bool light = LightTheme();
        float scale = GetDpiForWindow(tray) / 96f;
        var menu = new ContextMenuStrip { Font = new Font("Segoe UI", 9) };
        Color back = light ? SystemColors.Menu : DarkColors.Back;
        if (!light)
        {
            menu.Renderer = new ToolStripProfessionalRenderer(new DarkColors()) { RoundedEdges = false };
            menu.ForeColor = Color.White;
        }

        int now = volume;
        var label = new ToolStripLabel(now < 0 ? "No microphone found" : "Microphone volume: " + now + "%") { ForeColor = light ? SystemColors.MenuText : Color.White };
        menu.Items.Add(label);
        if (now >= 0)
        {
            var slider = new TrackBar
            {
                Maximum = 100, Value = now, SmallChange = 1, LargeChange = 10, TickStyle = TickStyle.None, AutoSize = false,
                Size = new Size((int)(200 * scale), (int)(30 * scale)), BackColor = back, AccessibleName = "Microphone volume"
            };
            slider.ValueChanged += delegate
            {
                label.Text = "Microphone volume: " + slider.Value + "%";
                volumeRequested = slider.Value;
                wake.Set();
            };
            menu.Items.Add(new ToolStripControlHost(slider) { AutoSize = false, Size = slider.Size, BackColor = back });
        }
        menu.Items.Add(new ToolStripSeparator());

        string path = "\"" + Application.ExecutablePath + "\"";
        bool starts = path.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\" + RunKey, RunName, null) as string, StringComparison.OrdinalIgnoreCase);
        menu.Items.Add(new ToolStripMenuItem("Start with Windows", null, delegate
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                if (starts) run.DeleteValue(RunName, false); else run.SetValue(RunName, path);
        }) { Checked = starts });
        menu.Items.Add("Quit", null, delegate { DestroyHandle(); Application.Exit(); });

        // Clicking the taskbar doesn't deactivate the menu, so watch for outside clicks as well as lost focus.
        var watch = new System.Windows.Forms.Timer { Interval = 50 };
        menu.Closed += delegate { watch.Dispose(); host.Later(menu.Dispose); }; // item clicks are still being handled at this point
        menu.Show(Cursor.Position, ToolStripDropDownDirection.AboveRight);
        bool focused = SetForegroundWindow(menu.Handle);
        MousePressed(); // forget the click that opened the menu
        watch.Tick += delegate
        {
            bool outside = MousePressed() && !menu.Bounds.Contains(Cursor.Position) && GetCapture() == IntPtr.Zero; // capture = slider being dragged
            if (outside || (focused && GetForegroundWindow() != menu.Handle)) menu.Close();
        };
        watch.Start();
    }

    // True if the left or right button is down, or was pressed since the last call.
    static bool MousePressed() { return (GetAsyncKeyState(1) | GetAsyncKeyState(2)) != 0; }

    static bool LightTheme()
    {
        return Convert.ToInt32(Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0)) == 1;
    }

    // ---------- Win32 ----------
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct SIZE { public int W, H; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct BLEND { public byte Op, Flags, Alpha, Format; }
    [StructLayout(LayoutKind.Sequential)] struct TRACK { public int Size, Flags; public IntPtr Window; public int Hover; }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32")] static extern int GetDpiForWindow(IntPtr h);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, int flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool SetWindowText(IntPtr h, string text);
    [DllImport("user32")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
    [DllImport("user32")] static extern bool TrackMouseEvent(ref TRACK t);
    [DllImport("user32")] static extern IntPtr SetCapture(IntPtr h);
    [DllImport("user32")] static extern bool ReleaseCapture();
    [DllImport("user32")] static extern IntPtr GetCapture();
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pos, ref SIZE size, IntPtr src, ref POINT at, int key, ref BLEND b, int flags);
    [DllImport("gdi32")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32")] static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32")] static extern bool DeleteDC(IntPtr dc);
}

// Hidden control used only to run something after the current click has finished.
class Host : Control
{
    public Host() { CreateHandle(); }
    public void Later(Action action) { BeginInvoke(action); }
}

static class Program
{
    [STAThread]
    static void Main()
    {
        bool first;
        using (new Mutex(true, "MicButton.SingleInstance", out first))
        {
            if (!first) return;
            Application.EnableVisualStyles();
            var host = new Host();
            var button = new MicButton(host);
            Application.Run();
            GC.KeepAlive(button);
        }
    }
}
