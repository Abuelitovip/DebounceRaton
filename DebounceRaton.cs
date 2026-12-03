// DebounceRaton - evita dobles clics fantasma (rebote del pulsador del ratón).
// Compilar: ejecuta compilar.bat (mete los textos de la carpeta idiomas dentro del .exe).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

// Datos que Windows muestra en Propiedades > Detalles del .exe
[assembly: AssemblyTitle("DebounceRaton - filtro anti doble clic para el ratón")]
[assembly: AssemblyDescription("DebounceRaton - filtro anti doble clic para el ratón")]
[assembly: AssemblyProduct("DebounceRaton")]
[assembly: AssemblyCompany("Abuelitovip")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Abuelitovip - Licencia MIT - github.com/Abuelitovip/DebounceRaton")]
[assembly: AssemblyVersion("1.2.0.0")]
[assembly: AssemblyFileVersion("1.2.0.0")]

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        int ei = Array.IndexOf(args, "/exportar-icono");
        if (ei >= 0 && ei + 1 < args.Length)
        {
            File.WriteAllBytes(args[ei + 1], IconArt.BuildIco(Array.IndexOf(args, "pausado") < 0, 64));
            return;
        }
        bool created;
#if TEST_MODE
        Mutex mutex = new Mutex(true, "DebounceRaton_SingleInstance_Test", out created);
#else
        Mutex mutex = new Mutex(true, "DebounceRaton_SingleInstance", out created);
#endif
        if (!created)
        {
            Lang.Load(Settings.ReadValue("lang"));
            MessageBox.Show(Lang.T("already_running"), "DebounceRaton");
            return;
        }
        Lang.Load(Settings.ReadValue("lang"));
        bool startHidden = Array.IndexOf(args, "/tray") >= 0;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm(startHidden));
        GC.KeepAlive(mutex);
    }
}

class Btn
{
    public string Key;
    public string Name { get { return Lang.T("btn_" + Key); } }
    public bool On;
    public uint LastUp;
    public bool HasUp, SuppressUp;
    public bool LogicalDown;   // lo que cree Windows: botón pulsado
    public bool PendingUp;     // hay un "soltar" retenido esperando
    public uint PendingUpTime;
    public HiResDelay HoldTimer;
    public int Blocked;
    public CheckBox Chk;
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
    readonly object sync = new object(); // el hook (hilo de la ventana) y los temporizadores comparten el estado de los botones

    // ---------- estado ----------
    Btn[] btns;
    bool globalOn = true;
    int clickMs = 300;   // anti doble clic: tiempo mínimo entre soltar y volver a pulsar, igual para todos los botones
    int holdMs = 50;     // cuánto se retiene cada "soltar", igual para todos los botones; 0 = no retener
    bool loading;
    List<string> pendingLog = new List<string>();
    string cfgPath = Settings.Path;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "DebounceRaton";

    // ---------- UI ----------
    NotifyIcon tray;
    ToolStripMenuItem trayToggle, trayOpen, trayQuit;
    CheckBox chkGlobal, chkStartup;
    ListBox log;
    System.Windows.Forms.Timer uiTimer;
    Icon iconOn, iconOff;
    bool reallyExit;
    bool startHidden;

    public MainForm(bool startHidden)
    {
        this.startHidden = startHidden;

        btns = new Btn[] {
            new Btn { Key = "left",   On = true },
            new Btn { Key = "right",  On = true },
            new Btn { Key = "middle", On = true },
            new Btn { Key = "x1",     On = false },
            new Btn { Key = "x2",     On = false },
        };
        LoadConfig();
        for (int i = 0; i < btns.Length; i++)
        {
            Btn tb = btns[i]; int ti = i;
            tb.HoldTimer = new HiResDelay(delegate (int g) { if (ReleasePending(tb, ti, g)) SendUp(ti); });
        }

        iconOn = MakeIcon(true);
        iconOff = MakeIcon(false);
        BuildUi();
        BuildTray();
        uiTimer = new System.Windows.Forms.Timer { Interval = 100 };
        uiTimer.Tick += delegate { RefreshUi(); };
        uiTimer.Start();
        ApplyGlobal();

        hookProc = HookCallback;
        using (Process p = Process.GetCurrentProcess())
            hook = SetWindowsHookEx(WH_MOUSE_LL, hookProc, GetModuleHandle(p.MainModule.ModuleName), 0);
        if (hook == IntPtr.Zero)
            MessageBox.Show(Lang.T("hook_error", Marshal.GetLastWin32Error()), "DebounceRaton");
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
                lock (sync)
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
#if TEST_MODE
                            Trace.Log("merged idx=" + idx);
#endif
                            b.Blocked++;
                            AddLog(Lang.T("log_merged", b.Name, g));
                            return (IntPtr)1;
                        }
                        if (b.On && b.HasUp)
                        {
                            uint gap = unchecked(now - b.LastUp);
                            if (gap < (uint)clickMs)
                            {
                                b.SuppressUp = true;
                                b.Blocked++;
                                AddLog(Lang.T("log_blocked", b.Name, gap));
                                return (IntPtr)1;
                            }
                            AddLog(Lang.T("log_ok_gap", b.Name, gap));
                        }
                        else AddLog(Lang.T("log_ok", b.Name));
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
                        if (b.On && holdMs > 0 && b.LogicalDown && !b.PendingUp)
                        {
                            // retener el "soltar" unos ms por si viene un "pulsar" falso detrás
                            b.PendingUp = true;
                            b.PendingUpTime = now;
                            b.HoldTimer.Start(holdMs);
#if TEST_MODE
                            Trace.Log("hold start idx=" + idx + " ms=" + holdMs);
#endif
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
    // Se llama desde el hilo del temporizador (timerGen = generación que disparó) o desde la ventana (-1).
    // Importante: SendInput NUNCA desde el hilo que tiene el hook del ratón; Windows puede quedarse
    // esperando a ese hilo hasta agotar el tiempo del hook (y si pasa a menudo, quita el hook).
    bool ReleasePending(Btn b, int idx, int timerGen)
    {
        lock (sync)
        {
            if (timerGen >= 0)
            {
                if (!b.HoldTimer.IsCurrent(timerGen)) return false;
                // por si el aviso era de una retención anterior: si aún no ha pasado el tiempo, esperar al siguiente
                if (b.PendingUp && unchecked((uint)clock.ElapsedMilliseconds - b.PendingUpTime) + 2 < (uint)holdMs) return false;
            }
            b.HoldTimer.Stop();
            if (!b.PendingUp) return false;
            b.PendingUp = false;
            b.LogicalDown = false;
            b.LastUp = b.PendingUpTime; b.HasUp = true; // el anti doble clic cuenta desde el soltar real
        }
        return true;
    }

    static void SendUp(int idx)
    {
        INPUT[] inp = new INPUT[1];
        inp[0].type = 0; // INPUT_MOUSE
        inp[0].mi.dwFlags = UpFlags[idx];
        inp[0].mi.mouseData = UpData[idx];
        inp[0].mi.extra = (IntPtr)0xDEB0;
        uint sent = SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
#if TEST_MODE
        Trace.Log("SendUp idx=" + idx + " SendInput=" + sent);
#endif
    }

    // Desde la ventana (pausar, desactivar un botón): el envío va en otro hilo para no bloquear el hook.
    void ReleasePendingFromUi(Btn b, int idx)
    {
        if (ReleasePending(b, idx, -1)) ThreadPool.QueueUserWorkItem(delegate { SendUp(idx); });
    }

    void ReleaseAllPending()
    {
        for (int i = 0; i < btns.Length; i++) ReleasePendingFromUi(btns[i], i);
    }

    void AddLog(string s)
    {
        if (pendingLog.Count < 500) pendingLog.Add(DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s);
    }

    // ---------- interfaz ----------
    void BuildUi()
    {
        SuspendLayout();
        List<Control> old = new List<Control>();
        foreach (Control c in Controls) old.Add(c);
        Controls.Clear();
        foreach (Control c in old) c.Dispose();

        Text = Lang.T("title");
        Icon = iconOn;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoScaleMode = AutoScaleMode.Font;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(560, 660);
        StartPosition = FormStartPosition.CenterScreen;

        chkGlobal = new CheckBox { Text = Lang.T("filter_on"), Left = 14, Top = 12, Width = 280, Checked = globalOn, Font = new Font("Segoe UI", 10f, FontStyle.Bold) };
        chkGlobal.CheckedChanged += delegate { if (loading) return; globalOn = chkGlobal.Checked; ApplyGlobal(); SaveConfig(); };
        Controls.Add(chkGlobal);

        Label langLbl = new Label { Text = Lang.T("language"), Left = 300, Top = 15, Width = 90, TextAlign = ContentAlignment.TopRight };
        ComboBox langBox = new ComboBox { Left = 394, Top = 11, Width = 150, DropDownStyle = ComboBoxStyle.DropDownList };
        foreach (KeyValuePair<string, string> l in Lang.Available) langBox.Items.Add(l.Value);
        langBox.SelectedIndex = Lang.Available.FindIndex(delegate (KeyValuePair<string, string> l) { return l.Key == Lang.Code; });
        langBox.SelectedIndexChanged += delegate
        {
            if (langBox.SelectedIndex < 0) return;
            string code = Lang.Available[langBox.SelectedIndex].Key;
            if (code == Lang.Code) return;
            Lang.Load(code);
            SaveConfig();
            BeginInvoke((MethodInvoker)delegate { BuildUi(); UpdateTrayTexts(); });
        };
        Controls.Add(langLbl);
        Controls.Add(langBox);

        Label help = new Label
        {
            Left = 14, Top = 42, Width = 530, Height = 50,
            Text = Lang.T("help")
        };
        Controls.Add(help);

        loading = true;
        Label clickLbl = new Label { Text = Lang.T("click_all"), Left = 14, Top = 102, Width = 280 };
        NumericUpDown clickNum = new NumericUpDown { Left = 300, Top = 100, Width = 70, Minimum = 5, Maximum = 1000, Increment = 5, Value = Math.Max(5, Math.Min(1000, clickMs)) };
        Label clickMsLbl = new Label { Text = "ms", Left = 374, Top = 102, Width = 30 };
        clickNum.ValueChanged += delegate { if (loading) return; clickMs = (int)clickNum.Value; SaveConfig(); };

        Label holdLbl = new Label { Text = Lang.T("hold_all"), Left = 14, Top = 136, Width = 280 };
        NumericUpDown holdNum = new NumericUpDown { Left = 300, Top = 134, Width = 70, Minimum = 0, Maximum = 500, Increment = 5, Value = Math.Max(0, Math.Min(500, holdMs)) };
        Label holdMsLbl = new Label { Text = "ms", Left = 374, Top = 136, Width = 30 };
        holdNum.ValueChanged += delegate { if (loading) return; holdMs = (int)holdNum.Value; SaveConfig(); };
        Controls.AddRange(new Control[] { clickLbl, clickNum, clickMsLbl, holdLbl, holdNum, holdMsLbl });

        Label h1 = new Label { Text = Lang.T("col_button"), Left = 14, Top = 174, Width = 150, ForeColor = Color.DimGray };
        Label h4 = new Label { Text = Lang.T("col_blocked"), Left = 300, Top = 174, Width = 110, ForeColor = Color.DimGray };
        Controls.AddRange(new Control[] { h1, h4 });

        for (int i = 0; i < btns.Length; i++)
        {
            Btn b = btns[i];
            int top = 198 + i * 32;
            b.Chk = new CheckBox { Text = b.Name, Left = 14, Top = top, Width = 170, Checked = b.On };
            b.Lbl = new Label { Text = "0", Left = 300, Top = top, Width = 100 };
            Btn bb = b;
            b.Chk.CheckedChanged += delegate { if (loading) return; bb.On = bb.Chk.Checked; bb.SuppressUp = false; if (!bb.On) ReleasePendingFromUi(bb, Array.IndexOf(btns, bb)); SaveConfig(); };
            Controls.AddRange(new Control[] { b.Chk, b.Lbl });
        }
        loading = false;

        int y = 198 + btns.Length * 32 + 6;
        Button reset = new Button { Text = Lang.T("reset"), Left = 14, Top = y, Width = 200, Height = 28 };
        reset.Click += delegate { foreach (Btn b in btns) b.Blocked = 0; log.Items.Clear(); };
        Controls.Add(reset);

        chkStartup = new CheckBox { Text = Lang.T("startup"), Left = 230, Top = y + 4, Width = 300, Checked = IsStartupOn() };
        chkStartup.CheckedChanged += delegate { SetStartup(chkStartup.Checked); };
        Controls.Add(chkStartup);

        y += 40;
        Label lt = new Label
        {
            Left = 14, Top = y, Width = 530, Height = 34,
            Text = Lang.T("log_help")
        };
        Controls.Add(lt);
        y += 38;
        ListBox oldLog = log;
        log = new ListBox { Left = 14, Top = y, Width = 530, Height = ClientSize.Height - y - 50, IntegralHeight = false, Font = new Font("Consolas", 9f) };
        Controls.Add(log);
        if (oldLog != null) { foreach (object o in oldLog.Items) log.Items.Add(o); log.TopIndex = Math.Max(0, log.Items.Count - 1); }

        Button hide = new Button { Text = Lang.T("hide"), Left = 14, Top = ClientSize.Height - 40, Width = 200, Height = 28 };
        hide.Click += delegate { Hide(); };
        Button quit = new Button { Text = Lang.T("quit"), Left = 444, Top = ClientSize.Height - 40, Width = 100, Height = 28 };
        quit.Click += delegate { ExitApp(); };
        Controls.AddRange(new Control[] { hide, quit });
        ResumeLayout();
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
        string tip = Lang.T("tray_tip", Lang.T(globalOn ? "state_on" : "state_off"), total);
        if (tip.Length > 63) tip = tip.Substring(0, 63);
        if (tray.Text != tip) tray.Text = tip;
    }

    void BuildTray()
    {
        ContextMenuStrip menu = new ContextMenuStrip();
        trayOpen = new ToolStripMenuItem("", null, delegate { ShowSettings(); });
        menu.Items.Add(trayOpen);
        trayToggle = new ToolStripMenuItem("") { CheckOnClick = true, Checked = globalOn };
        trayToggle.CheckedChanged += delegate { if (chkGlobal.Checked != trayToggle.Checked) chkGlobal.Checked = trayToggle.Checked; };
        menu.Items.Add(trayToggle);
        menu.Items.Add(new ToolStripSeparator());
        trayQuit = new ToolStripMenuItem("", null, delegate { ExitApp(); });
        menu.Items.Add(trayQuit);
        UpdateTrayTexts();

        tray = new NotifyIcon { Icon = new Icon(iconOn, SystemInformation.SmallIconSize), Text = "DebounceRaton", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ShowSettings(); };
    }

    void UpdateTrayTexts()
    {
        trayOpen.Text = Lang.T("tray_open");
        trayToggle.Text = Lang.T("filter_on");
        trayQuit.Text = Lang.T("quit");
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
        if (tray != null) tray.Icon = new Icon(ic, SystemInformation.SmallIconSize);
        Icon = ic;
        if (trayToggle != null && trayToggle.Checked != globalOn) trayToggle.Checked = globalOn;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!reallyExit && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            tray.ShowBalloonTip(2000, "DebounceRaton", Lang.T("balloon"), ToolTipIcon.Info);
            return;
        }
        base.OnFormClosing(e);
    }

    void ExitApp()
    {
        reallyExit = true;
        // primero quitar el hook; así se puede enviar aquí mismo sin riesgo y antes de cerrar
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        for (int i = 0; i < btns.Length; i++) if (ReleasePending(btns[i], i, -1)) SendUp(i);
        tray.Visible = false;
        Application.Exit();
    }

    static Icon MakeIcon(bool on)
    {
        // en memoria, dibujado justo a los tamaños que usa este PC (bandeja y ventana): nítido sin guardar más tamaños
        int small = SystemInformation.SmallIconSize.Width, big = SystemInformation.IconSize.Width;
        byte[] ico = small == big ? IconArt.BuildIco(on, small) : IconArt.BuildIco(on, small, big);
        return new Icon(new MemoryStream(ico));
    }

    // ---------- configuración ----------
    void LoadConfig()
    {
        try
        {
            if (!File.Exists(cfgPath)) return;
            bool haveClick = false;
            foreach (string line in File.ReadAllLines(cfgPath))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                if (k == "enabled") globalOn = v == "1";
                int hv;
                if (k == "hold" && int.TryParse(v, out hv)) holdMs = Math.Max(0, Math.Min(500, hv));
                if (k == "click_ms" && int.TryParse(v, out hv)) { clickMs = Math.Max(5, Math.Min(1000, hv)); haveClick = true; }
                // configuración antigua (un tiempo por botón): se usa el del botón izquierdo
                if (k == "left_ms" && !haveClick && int.TryParse(v, out hv)) clickMs = Math.Max(5, Math.Min(1000, hv));
                foreach (Btn b in btns)
                {
                    if (k == b.Key + "_on") b.On = v == "1";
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
            lines.Add("lang=" + Lang.Code);
            lines.Add("click_ms=" + clickMs);
            lines.Add("hold=" + holdMs);
            foreach (Btn b in btns) lines.Add(b.Key + "_on=" + (b.On ? "1" : "0"));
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
        catch (Exception ex) { MessageBox.Show(Lang.T("startup_error", ex.Message)); }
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
    readonly Action<int> action;
    volatile int gen;

    // action se ejecuta en el hilo del temporizador y recibe la generación que disparó
    public HiResDelay(Action<int> action)
    {
        this.action = action;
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

    public bool IsCurrent(int g) { return g == gen; }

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
#if TEST_MODE
            Trace.Log("timer fired g=" + g);
#endif
            try { action(g); }
            catch { }
        }
    }
}

// Ruta del archivo de configuración y lectura de un valor suelto (para el idioma antes de abrir la ventana).
static class Settings
{
#if TEST_MODE
    public static readonly string Path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "config_test.ini");
#else
    public static readonly string Path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DebounceRaton", "config.ini");
#endif

    public static string ReadValue(string key)
    {
        try
        {
            if (!File.Exists(Path)) return null;
            foreach (string line in File.ReadAllLines(Path))
            {
                int eq = line.IndexOf('=');
                if (eq > 0 && line.Substring(0, eq).Trim() == key) return line.Substring(eq + 1).Trim();
            }
        }
        catch { }
        return null;
    }
}

// Textos de la interfaz. Se leen de los archivos idiomas\xx.txt que compilar.bat mete en el .exe
// (recurso "lang.xx.txt"). Si junto al .exe hay una carpeta "idiomas", sus archivos tienen prioridad,
// así se puede probar una traducción sin recompilar.
static class Lang
{
    public static string Code = "en";
    public static List<KeyValuePair<string, string>> Available = new List<KeyValuePair<string, string>>(); // código, nombre
    static Dictionary<string, Dictionary<string, string>> all;
    static Dictionary<string, string> cur, fallback;

    static void LoadAll()
    {
        if (all != null) return;
        all = new Dictionary<string, Dictionary<string, string>>();
        Assembly asm = Assembly.GetExecutingAssembly();
        foreach (string res in asm.GetManifestResourceNames())
        {
            if (!res.StartsWith("lang.") || !res.EndsWith(".txt")) continue;
            string code = res.Substring(5, res.Length - 9).ToLowerInvariant();
            using (Stream st = asm.GetManifestResourceStream(res))
            using (StreamReader r = new StreamReader(st, System.Text.Encoding.UTF8))
                all[code] = Parse(r.ReadToEnd());
        }
        try
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "idiomas");
            if (Directory.Exists(dir))
                foreach (string f in Directory.GetFiles(dir, "*.txt"))
                    all[System.IO.Path.GetFileNameWithoutExtension(f).ToLowerInvariant()] = Parse(File.ReadAllText(f, System.Text.Encoding.UTF8));
        }
        catch { }
        foreach (KeyValuePair<string, Dictionary<string, string>> kv in all)
        {
            string name;
            if (!kv.Value.TryGetValue("_name", out name)) name = kv.Key;
            Available.Add(new KeyValuePair<string, string>(kv.Key, name));
        }
        Available.Sort(delegate (KeyValuePair<string, string> a, KeyValuePair<string, string> b)
        {
            return string.Compare(a.Value, b.Value, StringComparison.CurrentCultureIgnoreCase);
        });
    }

    static Dictionary<string, string> Parse(string text)
    {
        Dictionary<string, string> d = new Dictionary<string, string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart((char)0xFEFF);
            if (line.Length == 0 || line[0] == '#') continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            d[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Replace(@"\n", "\n"); // \n escrito en el archivo = salto de línea
        }
        return d;
    }

    // Elige: el guardado en la configuración > el idioma de Windows > inglés > el primero que haya.
    public static void Load(string preferred)
    {
        LoadAll();
        string sys = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
        string[] tries = { preferred, sys, "en" };
        string pick = null;
        foreach (string t in tries) if (t != null && all.ContainsKey(t)) { pick = t; break; }
        if (pick == null && Available.Count > 0) pick = Available[0].Key;
        Code = pick ?? "en";
        cur = pick != null ? all[pick] : new Dictionary<string, string>();
        if (!all.TryGetValue("en", out fallback)) fallback = new Dictionary<string, string>();
    }

    // Busca el texto en el idioma elegido; si falta, en inglés; si tampoco, devuelve la clave.
    public static string T(string key, params object[] args)
    {
        string s;
        if (cur == null || !cur.TryGetValue(key, out s))
            if (fallback == null || !fallback.TryGetValue(key, out s)) s = key;
        if (args.Length > 0) { try { s = string.Format(s, args); } catch (FormatException) { } }
        return s;
    }
}

// Icono del programa: un ratón con el botón izquierdo resaltado. Verde = activo, gris = pausado.
// Se dibuja en código; "DebounceRaton.exe /exportar-icono icono.ico" guarda la versión activa en un .ico
// de 64x64 (compilar.bat lo usa como icono del .exe).
static class IconArt
{

    public static void Draw(Graphics g, int size, bool on)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);
        float s = size;
        float outline = Math.Max(1f, s * 0.045f);
        float w = s * 0.62f, h = s * 0.92f;
        float x = (s - w) / 2f, y = (s - h) / 2f;
        float split = y + h * 0.42f;                     // línea entre botones y cuerpo

        Color top = on ? Color.FromArgb(70, 200, 110) : Color.FromArgb(185, 185, 185);
        Color bottom = on ? Color.FromArgb(20, 130, 65) : Color.FromArgb(115, 115, 115);
        Color edge = on ? Color.FromArgb(10, 85, 40) : Color.FromArgb(80, 80, 80);

        using (GraphicsPath body = new GraphicsPath())
        {
            body.AddArc(x, y, w, w, 180, 180);
            body.AddLine(x + w, y + w / 2f, x + w, y + h - w / 2f);
            body.AddArc(x, y + h - w, w, w, 0, 180);
            body.CloseFigure();

            using (LinearGradientBrush br = new LinearGradientBrush(new RectangleF(x, y, w, h), top, bottom, 90f))
                g.FillPath(br, body);

            // botón izquierdo resaltado
            Region old = g.Clip;
            g.SetClip(body, CombineMode.Intersect);
            using (SolidBrush hi = new SolidBrush(Color.FromArgb(on ? 120 : 90, 255, 255, 255)))
                g.FillRectangle(hi, x, y, w / 2f, split - y);
            g.Clip = old;

            using (Pen p = new Pen(Color.FromArgb(235, 255, 255, 255), Math.Max(1f, s * 0.035f)))
            {
                g.DrawLine(p, x + w * 0.04f, split, x + w * 0.96f, split);
                g.DrawLine(p, x + w / 2f, y + w * 0.04f, x + w / 2f, split);
            }

            // rueda
            if (size >= 24)
            {
                float rw = w * 0.16f, rh = h * 0.17f;
                RectangleF wheel = new RectangleF(x + (w - rw) / 2f, y + h * 0.12f, rw, rh);
                using (GraphicsPath wp = new GraphicsPath())
                {
                    wp.AddArc(wheel.X, wheel.Y, rw, rw, 180, 180);
                    wp.AddArc(wheel.X, wheel.Bottom - rw, rw, rw, 0, 180);
                    wp.CloseFigure();
                    using (SolidBrush wb = new SolidBrush(edge)) g.FillPath(wb, wp);
                }
            }

            using (Pen p = new Pen(edge, outline)) g.DrawPath(p, body);
        }
    }

    // .ico con los tamaños pedidos, como mapa de bits de 32 bits (256 px o más irían en PNG),
    // que es lo que entienden bien tanto Windows como System.Drawing.
    public static byte[] BuildIco(bool on, params int[] Sizes)
    {
        List<byte[]> pngs = new List<byte[]>();
        foreach (int sz in Sizes)
        {
            using (Bitmap bmp = new Bitmap(sz, sz, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp)) Draw(g, sz, on);
                using (MemoryStream ms = new MemoryStream())
                {
                    if (sz >= 256) bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    else WriteDib(bmp, ms);
                    pngs.Add(ms.ToArray());
                }
            }
        }
        using (MemoryStream o = new MemoryStream())
        using (BinaryWriter bw = new BinaryWriter(o))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)Sizes.Length);
            int offset = 6 + 16 * Sizes.Length;
            for (int i = 0; i < Sizes.Length; i++)
            {
                bw.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                bw.Write((byte)(Sizes[i] >= 256 ? 0 : Sizes[i]));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((short)1); bw.Write((short)32);
                bw.Write(pngs[i].Length); bw.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (byte[] p in pngs) bw.Write(p);
            bw.Flush();
            return o.ToArray();
        }
    }

    // Imagen de icono clásica: BITMAPINFOHEADER + píxeles BGRA de abajo arriba + máscara AND (vacía, manda el alfa).
    static void WriteDib(Bitmap bmp, Stream s)
    {
        int n = bmp.Width;
        BinaryWriter bw = new BinaryWriter(s);
        bw.Write(40); bw.Write(n); bw.Write(n * 2);
        bw.Write((short)1); bw.Write((short)32);
        bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
        for (int yy = n - 1; yy >= 0; yy--)
            for (int xx = 0; xx < n; xx++)
            {
                Color c = bmp.GetPixel(xx, yy);
                bw.Write(c.B); bw.Write(c.G); bw.Write(c.R); bw.Write(c.A);
            }
        int maskRow = ((n + 31) / 32) * 4;
        bw.Write(new byte[maskRow * n]);
        bw.Flush();
    }
}

#if TEST_MODE
static class Trace
{
    static readonly Stopwatch sw = Stopwatch.StartNew();
    public static void Log(string s)
    {
        lock (sw) File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.ExecutablePath), "trace.txt"),
            sw.ElapsedMilliseconds + "  " + s + Environment.NewLine);
    }
}
#endif
