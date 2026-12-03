// DebounceRaton - evita dobles clics fantasma (rebote del pulsador del ratón).
// Compilar: C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe /target:winexe /out:DebounceRaton.exe DebounceRaton.cs
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        bool created;
        Mutex mutex = new Mutex(true, "DebounceRaton_SingleInstance", out created);
        if (!created)
        {
            MessageBox.Show("DebounceRaton ya está en marcha (búscalo en la bandeja del sistema).", "DebounceRaton");
            return;
        }
        bool startHidden = Array.IndexOf(args, "/tray") >= 0;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(startHidden));
        GC.KeepAlive(mutex);
    }
}

class Btn
{
    public string Name, Key;
    public bool On;
    public int Ms;       // tiempo mínimo entre soltar y volver a pulsar (anti doble clic)
    public int HoldMs;   // cuánto se retiene cada "soltar" (protege pulsaciones mantenidas); 0 = no retener
    public uint LastUp;
    public bool HasUp, SuppressUp;
    public bool LogicalDown;   // lo que cree Windows: botón pulsado
    public bool PendingUp;     // hay un "soltar" retenido esperando
    public uint PendingUpTime;
    public HiResDelay HoldTimer;
    public int Blocked;
    public CheckBox Chk;
    public NumericUpDown Num, HoldNum;
    public Label Lbl;
}

class MainForm : Form
{
    // ---------- Win32 ----------
    delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct MSLLHOOKSTRUCT { public int x, y; public uint mouseData, flags, time; public IntPtr extra; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc fn, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll")] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public MOUSEINPUT mi; }
    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint n, INPUT[] inputs, int size);

    static readonly uint[] UpFlags = { 0x0004, 0x0010, 0x0040, 0x0100, 0x0100 }; // L, R, M, X1, X2
    static readonly uint[] UpData  = { 0, 0, 0, 1, 2 };

    const int WH_MOUSE_LL = 14;
    const uint LLMHF_INJECTED = 1;

    static readonly Stopwatch clock = Stopwatch.StartNew();
    static LowLevelMouseProc hookProc; // referencia viva para que el GC no la borre
    IntPtr hook = IntPtr.Zero;

    // ---------- estado ----------
    Btn[] btns;
    bool globalOn = true;
    bool loading;
    List<string> pendingLog = new List<string>();
    string cfgPath;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "DebounceRaton";

    // ---------- UI ----------
    NotifyIcon tray;
    ToolStripMenuItem trayToggle;
    CheckBox chkGlobal, chkStartup;
    ListBox log;
    System.Windows.Forms.Timer uiTimer;
    Icon iconOn, iconOff;
    bool reallyExit;
    bool startHidden;

    public MainForm(bool startHidden)
    {
        this.startHidden = startHidden;
        cfgPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DebounceRaton", "config.ini");
#if TEST_MODE
        cfgPath = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "config_test.ini");
#endif

        btns = new Btn[] {
            new Btn { Name = "Botón izquierdo", Key = "left",   On = true,  Ms = 60, HoldMs = 50 },
            new Btn { Name = "Botón derecho",   Key = "right",  On = true,  Ms = 60, HoldMs = 50 },
            new Btn { Name = "Botón central",   Key = "middle", On = true,  Ms = 60, HoldMs = 50 },
            new Btn { Name = "Lateral atrás",   Key = "x1",     On = false, Ms = 60, HoldMs = 50 },
            new Btn { Name = "Lateral adelante",Key = "x2",     On = false, Ms = 60, HoldMs = 50 },
        };
        LoadConfig();
        for (int i = 0; i < btns.Length; i++)
        {
            Btn tb = btns[i]; int ti = i;
            tb.HoldTimer = new HiResDelay(this, delegate { ReleasePending(tb, ti); });
        }

        iconOn = MakeIcon(true);
        iconOff = MakeIcon(false);
        BuildUi();
        BuildTray();
        ApplyGlobal();

        hookProc = HookCallback;
        using (Process p = Process.GetCurrentProcess())
            hook = SetWindowsHookEx(WH_MOUSE_LL, hookProc, GetModuleHandle(p.MainModule.ModuleName), 0);
        if (hook == IntPtr.Zero)
            MessageBox.Show("No se pudo instalar el hook del ratón (error " + Marshal.GetLastWin32Error() + ").", "DebounceRaton");
    }

    protected override void SetVisibleCore(bool value)
    {
        if (startHidden && !IsHandleCreated) { CreateHandle(); value = false; }
        base.SetVisibleCore(value);
    }

    // ---------- núcleo: filtrar rebotes ----------
    IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && globalOn)
        {
            MSLLHOOKSTRUCT d = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
#if TEST_MODE
            // solo para pruebas automáticas: trata los clics simulados con esta marca como si fueran físicos
            if (d.extra == (IntPtr)0x7E57)
#else
            if ((d.flags & LLMHF_INJECTED) == 0)
#endif
            {
                int msg = wParam.ToInt32();
                int idx = -1; bool down = false;
                switch (msg)
                {
                    case 0x201: idx = 0; down = true; break;
                    case 0x202: idx = 0; break;
                    case 0x204: idx = 1; down = true; break;
                    case 0x205: idx = 1; break;
                    case 0x207: idx = 2; down = true; break;
                    case 0x208: idx = 2; break;
                    case 0x20B: case 0x20C:
                        idx = ((d.mouseData >> 16) & 0xFFFF) == 2 ? 4 : 3;
                        down = msg == 0x20B; break;
                }
                if (idx >= 0)
                {
                    uint now = (uint)clock.ElapsedMilliseconds;
                    Btn b = btns[idx];
                    if (down)
                    {
                        if (b.PendingUp)
                        {
                            // soltar + pulsar casi seguidos mientras lo mantenías: era un rebote.
                            // Se tiran los dos y para Windows el botón sigue pulsado.
                            uint g = unchecked(now - b.PendingUpTime);
                            b.PendingUp = false;
                            b.HoldTimer.Stop();
                            b.Blocked++;
                            AddLog(b.Name + ": REBOTE AL MANTENER, unido  (" + g + " ms)");
                            return (IntPtr)1;
                        }
                        if (b.On && b.HasUp)
                        {
                            uint gap = unchecked(now - b.LastUp);
                            if (gap < (uint)b.Ms)
                            {
                                b.SuppressUp = true;
                                b.Blocked++;
                                AddLog(b.Name + ": BLOQUEADO  (" + gap + " ms desde soltar)");
                                return (IntPtr)1;
                            }
                            AddLog(b.Name + ": ok  (" + gap + " ms desde soltar)");
                        }
                        else AddLog(b.Name + ": ok");
                        b.LogicalDown = true;
                    }
                    else
                    {
                        if (b.SuppressUp)
                        {
                            b.SuppressUp = false;
                            b.LastUp = now; b.HasUp = true;
                            return (IntPtr)1;
                        }
                        if (b.On && b.HoldMs > 0 && b.LogicalDown && !b.PendingUp)
                        {
                            // retener el "soltar" unos ms por si viene un "pulsar" falso detrás
                            b.PendingUp = true;
                            b.PendingUpTime = now;
                            b.HoldTimer.Start(b.HoldMs);
                            return (IntPtr)1;
                        }
                        b.LastUp = now; b.HasUp = true;
                        b.LogicalDown = false;
                    }
                }
            }
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    // Pasado el tiempo de retención sin rebote: el "soltar" era real, se lo enviamos a Windows.
    void ReleasePending(Btn b, int idx)
    {
        b.HoldTimer.Stop();
        if (!b.PendingUp) return;
        b.PendingUp = false;
        b.LogicalDown = false;
        b.LastUp = b.PendingUpTime; b.HasUp = true; // el anti doble clic cuenta desde el soltar real
        INPUT[] inp = new INPUT[1];
        inp[0].type = 0; // INPUT_MOUSE
        inp[0].mi.dwFlags = UpFlags[idx];
        inp[0].mi.mouseData = UpData[idx];
        inp[0].mi.extra = (IntPtr)0xDEB0;
        SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
    }

    void ReleaseAllPending()
    {
        for (int i = 0; i < btns.Length; i++) ReleasePending(btns[i], i);
    }

    void AddLog(string s)
    {
        if (pendingLog.Count < 500) pendingLog.Add(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s);
    }

    // ---------- interfaz ----------
    void BuildUi()
    {
        Text = "DebounceRaton - anti doble clic";
        Icon = iconOn;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(560, 590);
        StartPosition = FormStartPosition.CenterScreen;

        chkGlobal = new CheckBox { Text = "Filtro activado", Left = 14, Top = 12, Width = 300, Checked = globalOn, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        chkGlobal.CheckedChanged += delegate { if (loading) return; globalOn = chkGlobal.Checked; ApplyGlobal(); SaveConfig(); };
        Controls.Add(chkGlobal);

        Label help = new Label
        {
            Left = 14, Top = 42, Width = 530, Height = 50,
            Text = "Anti doble clic: se ignora una pulsación que llega antes de X ms desde que soltaste ese botón.\n" +
                   "Retener soltar: cada \"soltar\" espera X ms; si justo detrás llega un \"pulsar\", era un fallo y " +
                   "el botón sigue pulsado (protege arrastres y pulsaciones largas). 0 = no retener."
        };
        Controls.Add(help);

        Label h1 = new Label { Text = "Botón", Left = 14, Top = 100, Width = 150, ForeColor = Color.DimGray };
        Label h2 = new Label { Text = "Anti doble clic", Left = 190, Top = 100, Width = 110, ForeColor = Color.DimGray };
        Label h3 = new Label { Text = "Retener soltar", Left = 300, Top = 100, Width = 110, ForeColor = Color.DimGray };
        Label h4 = new Label { Text = "Bloqueados", Left = 430, Top = 100, Width = 110, ForeColor = Color.DimGray };
        Controls.AddRange(new Control[] { h1, h2, h3, h4 });

        loading = true;
        for (int i = 0; i < btns.Length; i++)
        {
            Btn b = btns[i];
            int top = 124 + i * 32;
            b.Chk = new CheckBox { Text = b.Name, Left = 14, Top = top, Width = 170, Checked = b.On };
            b.Num = new NumericUpDown { Left = 190, Top = top - 2, Width = 70, Minimum = 5, Maximum = 1000, Increment = 5, Value = Math.Max(5, Math.Min(1000, b.Ms)) };
            Label ms = new Label { Text = "ms", Left = 264, Top = top, Width = 30 };
            b.HoldNum = new NumericUpDown { Left = 300, Top = top - 2, Width = 70, Minimum = 0, Maximum = 500, Increment = 5, Value = Math.Max(0, Math.Min(500, b.HoldMs)) };
            Label ms2 = new Label { Text = "ms", Left = 374, Top = top, Width = 30 };
            b.Lbl = new Label { Text = "0", Left = 430, Top = top, Width = 100 };
            Btn bb = b;
            b.Chk.CheckedChanged += delegate { if (loading) return; bb.On = bb.Chk.Checked; bb.SuppressUp = false; if (!bb.On) ReleasePending(bb, Array.IndexOf(btns, bb)); SaveConfig(); };
            b.HoldNum.ValueChanged += delegate { if (loading) return; bb.HoldMs = (int)bb.HoldNum.Value; SaveConfig(); };
            b.Num.ValueChanged += delegate { if (loading) return; bb.Ms = (int)bb.Num.Value; SaveConfig(); };
            Controls.AddRange(new Control[] { b.Chk, b.Num, ms, b.HoldNum, ms2, b.Lbl });
        }
        loading = false;

        int y = 124 + btns.Length * 32 + 6;
        Button reset = new Button { Text = "Poner contadores a cero", Left = 14, Top = y, Width = 180, Height = 28 };
        reset.Click += delegate { foreach (Btn b in btns) b.Blocked = 0; log.Items.Clear(); };
        Controls.Add(reset);

        chkStartup = new CheckBox { Text = "Iniciar con Windows (en la bandeja)", Left = 230, Top = y + 4, Width = 300, Checked = IsStartupOn() };
        chkStartup.CheckedChanged += delegate { SetStartup(chkStartup.Checked); };
        Controls.Add(chkStartup);

        y += 40;
        Label lt = new Label
        {
            Left = 14, Top = y, Width = 530, Height = 34,
            Text = "Registro (clics en cualquier ventana). Haz doble clic normal aquí abajo para ver " +
                   "cuántos ms separan tus clics reales y ajustar el umbral por debajo de eso."
        };
        Controls.Add(lt);
        y += 38;
        log = new ListBox { Left = 14, Top = y, Width = 530, Height = ClientSize.Height - y - 50, IntegralHeight = false, Font = new Font("Consolas", 9f) };
        Controls.Add(log);

        Button hide = new Button { Text = "Ocultar en la bandeja", Left = 14, Top = ClientSize.Height - 40, Width = 180, Height = 28 };
        hide.Click += delegate { Hide(); };
        Button quit = new Button { Text = "Salir", Left = 464, Top = ClientSize.Height - 40, Width = 80, Height = 28 };
        quit.Click += delegate { ExitApp(); };
        Controls.AddRange(new Control[] { hide, quit });

        uiTimer = new System.Windows.Forms.Timer { Interval = 100 };
        uiTimer.Tick += delegate { RefreshUi(); };
        uiTimer.Start();
    }

    void RefreshUi()
    {
        int total = 0;
        foreach (Btn b in btns)
        {
            total += b.Blocked;
            string s = b.Blocked.ToString();
            if (b.Lbl.Text != s) b.Lbl.Text = s;
        }
        if (pendingLog.Count > 0)
        {
            if (Visible)
            {
                log.BeginUpdate();
                foreach (string s in pendingLog) log.Items.Add(s);
                while (log.Items.Count > 300) log.Items.RemoveAt(0);
                log.TopIndex = Math.Max(0, log.Items.Count - 1);
                log.EndUpdate();
            }
            pendingLog.Clear();
        }
        string tip = "DebounceRaton - " + (globalOn ? "activo" : "pausado") + " - bloqueados: " + total;
        if (tip.Length > 63) tip = tip.Substring(0, 63);
        if (tray.Text != tip) tray.Text = tip;
    }

    void BuildTray()
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("Abrir ajustes", null, delegate { ShowSettings(); });
        trayToggle = new ToolStripMenuItem("Filtro activado") { CheckOnClick = true, Checked = globalOn };
        trayToggle.CheckedChanged += delegate { if (chkGlobal.Checked != trayToggle.Checked) chkGlobal.Checked = trayToggle.Checked; };
        menu.Items.Add(trayToggle);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir", null, delegate { ExitApp(); });

        tray = new NotifyIcon { Icon = iconOn, Text = "DebounceRaton", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowSettings(); };
    }

    void ShowSettings()
    {
        startHidden = false;
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
    }

    void ApplyGlobal()
    {
        if (!globalOn) { ReleaseAllPending(); foreach (Btn b in btns) b.SuppressUp = false; }
        Icon ic = globalOn ? iconOn : iconOff;
        if (tray != null) tray.Icon = ic;
        Icon = ic;
        if (trayToggle != null && trayToggle.Checked != globalOn) trayToggle.Checked = globalOn;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(2000, "DebounceRaton", "Sigue funcionando en la bandeja. Clic derecho en el icono para salir.", ToolTipIcon.Info);
            return;
        }
        base.OnFormClosing(e);
    }

    void ExitApp()
    {
        reallyExit = true;
        ReleaseAllPending();
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        tray.Visible = false;
        Application.Exit();
    }

    static Icon MakeIcon(bool on)
    {
        using (Bitmap bmp = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                Color c = on ? Color.FromArgb(34, 160, 80) : Color.FromArgb(140, 140, 140);
                using (GraphicsPath path = new GraphicsPath())
                {
                    // silueta de ratón
                    path.AddArc(7, 2, 18, 18, 180, 180);
                    path.AddLine(25, 11, 25, 20);
                    path.AddArc(7, 12, 18, 18, 0, 180);
                    path.CloseFigure();
                    using (SolidBrush br = new SolidBrush(c)) g.FillPath(br, path);
                }
                using (Pen p = new Pen(Color.White, 2f))
                {
                    g.DrawLine(p, 16, 3, 16, 12);
                    g.DrawLine(p, 8, 12, 24, 12);
                }
            }
            IntPtr h = bmp.GetHicon();
            Icon tmp = Icon.FromHandle(h);
            Icon copy = (Icon)tmp.Clone();
            DestroyIcon(h);
            return copy;
        }
    }

    // ---------- configuración ----------
    void LoadConfig()
    {
        try
        {
            if (!File.Exists(cfgPath)) return;
            foreach (string line in File.ReadAllLines(cfgPath))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (k == "enabled") globalOn = v == "1";
                foreach (Btn b in btns)
                {
                    int n;
                    if (k == b.Key + "_on") b.On = v == "1";
                    else if (k == b.Key + "_ms" && int.TryParse(v, out n)) b.Ms = Math.Max(5, Math.Min(1000, n));
                    else if (k == b.Key + "_hold" && int.TryParse(v, out n)) b.HoldMs = Math.Max(0, Math.Min(500, n));
                }
            }
        }
        catch { }
    }

    void SaveConfig()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));
            List<string> lines = new List<string>();
            lines.Add("enabled=" + (globalOn ? "1" : "0"));
            foreach (Btn b in btns)
            {
                lines.Add(b.Key + "_on=" + (b.On ? "1" : "0"));
                lines.Add(b.Key + "_ms=" + b.Ms);
                lines.Add(b.Key + "_hold=" + b.HoldMs);
            }
            File.WriteAllLines(cfgPath, lines.ToArray());
        }
        catch { }
    }

    bool IsStartupOn()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && k.GetValue(RunName) != null;
    }

    void SetStartup(bool on)
    {
        try
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\" /tray");
                else k.DeleteValue(RunName, false);
            }
        }
        catch (Exception ex) { MessageBox.Show("No se pudo cambiar el inicio automático: " + ex.Message); }
    }
}

// Espera de alta precisión (~1 ms) que luego ejecuta la acción en el hilo de la ventana.
class HiResDelay
{
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateWaitableTimerExW(IntPtr attr, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr cb, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] static extern bool CancelWaitableTimer(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);

    const uint HIGH_RESOLUTION = 0x2, TIMER_ALL_ACCESS = 0x1F0003;
    readonly IntPtr timer;
    readonly Control owner;
    readonly MethodInvoker action;
    volatile int gen;

    public HiResDelay(Control owner, MethodInvoker action)
    {
        this.owner = owner; this.action = action;
        timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (timer == IntPtr.Zero) timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0, TIMER_ALL_ACCESS);
        Thread t = new Thread(Loop);
        t.IsBackground = true;
        t.Start();
    }

    public void Start(int ms)
    {
        gen++;
        long due = -10000L * ms; // relativo, en unidades de 100 ns
        SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
    }

    public void Stop()
    {
        gen++;
        CancelWaitableTimer(timer);
    }

    void Loop()
    {
        while (true)
        {
            WaitForSingleObject(timer, 0xFFFFFFFF);
            int g = gen;
            try
            {
                owner.BeginInvoke((MethodInvoker)delegate { if (g == gen) action(); });
            }
            catch { }
        }
    }
}
