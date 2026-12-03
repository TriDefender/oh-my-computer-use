using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Drawing;
using System.IO;
using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class Program
{
    private static Mutex single;
    private static EventWaitHandle showEvent;

    [STAThread]
    private static void Main()
    {
        bool created;
        single = new Mutex(true, "omo-pip-host", out created);
        if (!created)
        {
            try
            {
                EventWaitHandle.OpenExisting("omo-pip-show").Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
            }
            return;
        }
        showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "omo-pip-show");
        Application.EnableVisualStyles();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs args)
        {
            MessageBox.Show(args.Exception.Message, "omo pip");
        };
        PipForm form = new PipForm();
        Thread watcher = new Thread(new ThreadStart(delegate
        {
            while (showEvent.WaitOne())
            {
                form.BeginInvoke(new Action(delegate
                {
                    form.Show();
                    form.WindowState = FormWindowState.Normal;
                    form.Activate();
                }));
            }
        }));
        watcher.IsBackground = true;
        watcher.Start();
        Application.Run(form);
    }
}

[ComImport]
[Guid("302D8188-0052-4807-806A-362B628F9AC5")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpExtendedSettings
{
    void put_Property([MarshalAs(UnmanagedType.BStr)] string name, ref object value);
    void get_Property([MarshalAs(UnmanagedType.BStr)] string name, out object value);
}

[ComImport]
[Guid("4606850E-76A7-4E28-A47E-C7174F619351")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpInputSink
{
    [PreserveSig]
    int SendMouseButtonEvent(int buttonType, short buttonDown, uint x, uint y);

    [PreserveSig]
    int SendMouseMoveEvent(uint x, uint y);

    [PreserveSig]
    int SendMouseWheelEvent(ushort wheelRotation);

    [PreserveSig]
    int SendKeyboardEvent(int codeType, ushort keycode, short keyUp, short repeat, short extended);

    [PreserveSig]
    int SendSyncEvent(uint syncFlags);
}

// The control's own credential prompt UI is switched by
// IMsRdpClientNonScriptable5.AllowPromptingForCredentials (default true).
// It is not on the control's IDispatch, so set it through the raw vtable.
// Slot order dumped from this machine's mstscax.dll type library: the NS5
// vtable is one flat chain (IMsTscNonScriptable -> NS -> NS2 -> NS3 -> NS4
// -> NS5), no IDispatch slots, and every property's PROPERTYPUT slot comes
// before its PROPERTYGET slot. Only the AllowPromptingForCredentials pair is
// ever called; the rest exist to keep the vtable offsets correct.
[ComImport]
[Guid("4F6996D5-D7B1-412C-B0FF-063718566907")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMsRdpClientNonScriptable5
{
    // IMsTscNonScriptable
    void put_ClearTextPassword([MarshalAs(UnmanagedType.BStr)] string value);
    void put_PortablePassword([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_PortablePassword();
    void put_PortableSalt([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_PortableSalt();
    void put_BinaryPassword([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_BinaryPassword();
    void put_BinarySalt([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_BinarySalt();
    void ResetPassword();
    // IMsRdpClientNonScriptable
    void NotifyRedirectDeviceChange(UIntPtr wParam, IntPtr lParam);
    void SendKeys(int numKeys, IntPtr pbArrayKeyUp, IntPtr plKeyData);
    // IMsRdpClientNonScriptable2
    void put_UIParentWindowHandle(IntPtr value);
    IntPtr get_UIParentWindowHandle();
    // IMsRdpClientNonScriptable3
    void put_ShowRedirectionWarningDialog([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_ShowRedirectionWarningDialog();
    void put_PromptForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_PromptForCredentials();
    void put_NegotiateSecurityLayer([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_NegotiateSecurityLayer();
    void put_EnableCredSspSupport([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_EnableCredSspSupport();
    void put_RedirectDynamicDrives([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_RedirectDynamicDrives();
    void put_RedirectDynamicDevices([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_RedirectDynamicDevices();
    object get_DeviceCollection();
    object get_DriveCollection();
    void put_WarnAboutSendingCredentials([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_WarnAboutSendingCredentials();
    void put_WarnAboutClipboardRedirection([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_WarnAboutClipboardRedirection();
    void put_ConnectionBarText([MarshalAs(UnmanagedType.BStr)] string value);
    [return: MarshalAs(UnmanagedType.BStr)] string get_ConnectionBarText();
    // IMsRdpClientNonScriptable4
    void put_RedirectionWarningType(int value);
    int get_RedirectionWarningType();
    void put_MarkRdpSettingsSecure([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_MarkRdpSettingsSecure();
    void put_PublisherCertificateChain(object value);
    object get_PublisherCertificateChain();
    void put_WarnAboutPrinterRedirection([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_WarnAboutPrinterRedirection();
    void put_AllowCredentialSaving([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_AllowCredentialSaving();
    void put_PromptForCredsOnClient([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_PromptForCredsOnClient();
    void put_LaunchedViaClientShellInterface([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_LaunchedViaClientShellInterface();
    void put_TrustedZoneSite([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_TrustedZoneSite();
    // IMsRdpClientNonScriptable5
    void put_UseMultimon([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_UseMultimon();
    int get_RemoteMonitorCount();
    void GetRemoteMonitorsBoundingBox(out int left, out int top, out int right, out int bottom);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_RemoteMonitorLayoutMatchesLocal();
    void put_DisableConnectionBar([MarshalAs(UnmanagedType.VariantBool)] bool value);
    void put_DisableRemoteAppCapsCheck([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_DisableRemoteAppCapsCheck();
    void put_WarnAboutDirectXRedirection([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_WarnAboutDirectXRedirection();
    void put_AllowPromptingForCredentials([MarshalAs(UnmanagedType.VariantBool)] bool value);
    [return: MarshalAs(UnmanagedType.VariantBool)] bool get_AllowPromptingForCredentials();
}

internal sealed class RdpAx : AxHost
{
    public RdpAx() : base("{1DF7C823-B2D4-4B54-975A-F2AC5D7CF8B8}")
    {
    }

    public object Ocx()
    {
        return GetOcx();
    }
}

internal sealed partial class PipForm : Form, IHostCommandTarget
{
    // Keep hit testing outside of mstscax: its input and DirectX painter
    // windows keep their native styles for the lifetime of the connection.
    private sealed class InputShield : Form
    {
        internal InputShield()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Opacity = 1.0 / 255.0; // alpha zero would pass mouse hits through
        }
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams p = base.CreateParams; p.ExStyle |= 0x08000080; return p; }
        }
    }
    private readonly InputShield shield = new InputShield();
    private readonly RdpAx rdp;
    private readonly Label status;
    private readonly Button enableButton;
    private readonly Button connectButton;
    private readonly Button killButton;
    private readonly Button loginButton;
    private readonly Panel chrome;
    // The host's own sign-in prompt. Windows' logon UI inside the RDP view is
    // a native control the agent can neither see nor drive, so the person
    // signs in here instead; see AuthPopup and StartConnect(password).
    private AuthPopup authPopup;
    private System.Windows.Forms.Timer authTimer;
    private bool authDeclined;
    private bool authSubmitted;
    private bool connected;
    private string connectionReason = "connecting";
    // Set by the shutdown command: the close that follows is a stop request
    // from cua_down, not a user click on the title bar (which only hides).
    private bool shuttingDown;
    private readonly InputGate gate = new InputGate();
    private bool armed { get { return gate.Armed; } }
    private int desktopWidth = 1920;
    private int desktopHeight = 1080;

    public PipForm()
    {
        Text = "omo pip";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = true;
        BackColor = Color.FromArgb(12, 12, 14);
        MinimumSize = new Size(280, 180);
        Width = 480;
        Height = 302;
        Rectangle area = Screen.PrimaryScreen.WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Bottom - Height - 16);

        enableButton = new Button();
        connectButton = new Button();
        connectButton.Click += OnConnect;

        chrome = new Panel();
        chrome.Dock = DockStyle.Top;
        chrome.Height = 32;
        chrome.BackColor = Color.FromArgb(20, 20, 22);
        chrome.MouseDown += OnChromeDown;

        status = new Label();
        status.Dock = DockStyle.Fill;
        status.ForeColor = Color.FromArgb(220, 220, 220);
        status.TextAlign = ContentAlignment.MiddleLeft;
        status.Padding = new Padding(10, 0, 0, 0);
        status.Text = "omo  1920×1080";
        status.MouseDown += OnChromeDown;

        killButton = new Button();
        killButton.AccessibleName = "Toggle agent control";
        killButton.Text = "切断";
        killButton.Dock = DockStyle.Right;
        killButton.Width = 64;
        killButton.FlatStyle = FlatStyle.Flat;
        killButton.ForeColor = Color.White;
        killButton.BackColor = Color.FromArgb(176, 48, 40);
        killButton.FlatAppearance.BorderSize = 0;
        killButton.Click += OnKill;

        // Shown only while the child session has not finished signing in. A
        // person can reopen the prompt from here after cancelling it.
        loginButton = new Button();
        loginButton.AccessibleName = "Sign in to the child session";
        loginButton.Text = "登录";
        loginButton.Dock = DockStyle.Right;
        loginButton.Width = 52;
        loginButton.FlatStyle = FlatStyle.Flat;
        loginButton.ForeColor = Color.White;
        loginButton.BackColor = Color.FromArgb(58, 110, 210);
        loginButton.FlatAppearance.BorderSize = 0;
        loginButton.Visible = false;
        loginButton.Click += delegate { ShowAuthPopup(authSubmitted ? "重新输入 Windows 密码。" : null); };

        chrome.Controls.Add(status);
        chrome.Controls.Add(CreateModeIndicator());
        chrome.Controls.Add(loginButton);
        chrome.Controls.Add(killButton);

        rdp = new RdpAx();
        rdp.Dock = DockStyle.Fill;

        Controls.Add(rdp);
        Controls.Add(chrome);
        shield.MouseDown += delegate(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            IntPtr hit = SendMessage(Handle, 0x84, IntPtr.Zero, IntPtr.Zero);
            ReleaseCapture();
            SendMessage(Handle, 0xA1, hit, IntPtr.Zero);
        };
        LocationChanged += delegate { ApplyShield(); };
        VisibleChanged += delegate { ApplyShield(); };
        rdp.SizeChanged += delegate { ApplyShield(); };
        rdp.LocationChanged += delegate { ApplyShield(); };
        gateLeaseMirror = gate.Lease;
        Load += OnLoad;
        FormClosing += OnFormClosing;
    }

    private void OnFormClosing(object sender, FormClosingEventArgs e)
    {
        if (shuttingDown)
        {
            return;
        }
        if (e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            status.Text = "会话保持中  再次打开会回到这个桌面";
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams cp = base.CreateParams;
            cp.Style |= 0x00040000;
            return cp;
        }
    }

    private void OnLoad(object sender, EventArgs e)
    {
        try
        {
            // Launch the startup-marker helper before anything connects: it
            // writes the volatile session markers the moment the RDP connect
            // creates the child-session object, which is the only timing that
            // reliably precedes that session's delayed startup pass.
            string marker = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "omo-pip-marker.exe");
            if (File.Exists(marker))
            {
                Process.Start(marker);
            }
            object ocx = rdp.Ocx();
            PipIpc.Start(this);
            status.Text = "mstscax 已嵌入。CUA 管道 omo-pip 已开。" + ReadChildStatus();
            if (ChildSessionsEnabled())
            {
                BeginInvoke(new Action(delegate() { OnConnect(this, EventArgs.Empty); }));
            }
        }
        catch (Exception ex)
        {
            status.Text = "mstscax 嵌入失败: " + ex.Message;
        }
    }

    private void OnEnable(object sender, EventArgs e)
    {
        string exe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "omo-pip-enable.exe");
        if (!File.Exists(exe))
        {
            status.Text = "找不到 " + exe;
            return;
        }
        ProcessStartInfo psi = new ProcessStartInfo();
        psi.FileName = exe;
        psi.UseShellExecute = true;
        psi.Verb = "runas";
        try
        {
            Process.Start(psi);
            status.Text = "已请求管理员权限。点允许后，再点一次本按钮刷新状态，或直接点连接。";
        }
        catch (Exception ex)
        {
            status.Text = "提权取消或失败: " + ex.Message;
        }
    }

    private void OnConnect(object sender, EventArgs e)
    {
        // Fresh-run machines can sit on this window for minutes before the
        // first Connect (Enable first, UAC, then Connect) — longer than the
        // marker helper's own run window — so respawn it per connect attempt
        // unless it is already polling. Duplicate attempts are idempotent.
        try
        {
            string markerExe = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "omo-pip-marker.exe");
            if (File.Exists(markerExe) && Process.GetProcessesByName("omo-pip-marker").Length == 0)
            {
                Process.Start(markerExe);
            }
        }
        catch (Exception)
        {
        }
        if (!ChildSessionsEnabled())
        {
            status.Text = "子会话功能还没开。" + ReadChildStatus() + " 先点启用并允许 UAC。";
            return;
        }
        try
        {
            StartConnect(null);
        }
        catch (Exception ex)
        {
            status.Text = "连接失败: " + ex.GetBaseException().Message;
        }
    }

    // Sets every connection property, then asks the control to connect.
    // A non-null password goes into ClearTextPassword for this attempt only:
    // the logon step needs it when the child session cannot reuse the current
    // token. Both paths are otherwise identical, so a retry after the person
    // signs in never drifts from the first attempt.
    private void StartConnect(string password)
    {
        object ocx = rdp.Ocx();
        Set(ocx, "Server", "localhost");
        Set(ocx, "UserName", Environment.UserName);
        desktopWidth = 1920;
        desktopHeight = 1080;
        Set(ocx, "DesktopWidth", desktopWidth);
        Set(ocx, "DesktopHeight", desktopHeight);
        object advanced = Get(ocx, "AdvancedSettings7");
        if (advanced == null)
        {
            advanced = Get(ocx, "AdvancedSettings2");
        }
        if (advanced != null)
        {
            Set(advanced, "SmartSizing", true);
            Set(advanced, "EnableCredSspSupport", true);
            TrySet(advanced, "allowBackgroundInput", 1);
            if (!string.IsNullOrEmpty(password))
            {
                Set(advanced, "ClearTextPassword", password);
            }
        }
        object basic = Get(ocx, "AdvancedSettings");
        if (basic != null)
        {
            TrySet(basic, "allowBackgroundInput", 1);
        }
        IMsRdpExtendedSettings ext = (IMsRdpExtendedSettings)ocx;
        object child = true;
        ext.put_Property("ConnectToChildSession", ref child);
        object readBack;
        ext.get_Property("ConnectToChildSession", out readBack);
        // A retry must drop the attempt that is still waiting at the logon
        // step: Connect on a control that is already connecting is a no-op,
        // and the new password would never be read.
        if (password != null)
        {
            try
            {
                Invoke(ocx, "Disconnect");
            }
            catch (Exception)
            {
            }
        }
        connected = false;
        connectionReason = "connecting";
        DisableNativeCredentialPrompt(ocx);
        Invoke(ocx, "Connect");
        loginButton.Visible = true;
        status.Text = "正在连接子会话，ConnectToChildSession=" + readBack + "。登录完成前不接受输入。";
        BeginReadyPoll();
        BeginAuthTimeout();
    }

    // Kill the control's native credential dialogs (the initial "enter your
    // credentials" sheet and the "your credentials did not work" retry sheet
    // that CredSSP pops on a failed loopback logon). Without this the native
    // dialog appears on top of the host's own AuthPopup and steals the input.
    // Best effort: if the query interface or the write ever fails, the
    // connect still proceeds, just with the old native prompt.
    private void DisableNativeCredentialPrompt(object ocx)
    {
        try
        {
            IMsRdpClientNonScriptable5 ns = (IMsRdpClientNonScriptable5)ocx;
            ns.put_AllowPromptingForCredentials(false);
        }
        catch (Exception)
        {
        }
    }

    private System.Windows.Forms.Timer readyTimer;

    private void BeginReadyPoll()
    {
        if (readyTimer == null)
        {
            readyTimer = new System.Windows.Forms.Timer();
            readyTimer.Interval = 400;
            readyTimer.Tick += OnReadyTick;
        }
        readyTimer.Start();
    }

    private void OnReadyTick(object sender, EventArgs e)
    {
        try
        {
            object flag = Get(rdp.Ocx(), "Connected");
            if (Convert.ToInt32(flag) == 0)
            {
                connectionReason = "connecting";
                return;
            }
            // Readiness depends on the RDP link and child sign-in. The input
            // sink can refuse a move while the host is in the background.
            string pendingReason = ChildConnectionReason();
            if (pendingReason != null)
            {
                connectionReason = pendingReason;
                return;
            }
            connected = true;
            connectionReason = null;
            readyTimer.Stop();
            // A finished sign-in ends the whole auth episode: a later drop
            // may prompt again, and no old refusal is remembered.
            if (authPopup != null && !authPopup.IsDisposed) authPopup.Close();
            authPopup = null;
            if (authTimer != null) authTimer.Stop();
            authDeclined = false;
            authSubmitted = false;
            loginButton.Visible = false;
            status.Text = "会话保持中  关闭窗口不会注销";
            ApplyShield();
        }
        catch (Exception ex)
        {
            connectionReason = "connecting";
            status.Text = "正在连接: " + ex.GetBaseException().Message;
        }
    }

    // ---- sign-in prompt ----------------------------------------------------------
    //
    // The child session's logon step is the one place the agent must not go:
    // it is a native Windows credential UI, invisible to UIA and unsafe to
    // drive. The host waits eight seconds for an automatic sign-in; if the
    // session is still not usable, it asks the person in its own window and
    // hands the answer to the RDP client's ClearTextPassword.
    //
    // The password is never written anywhere: the text box is cleared as the
    // dialog closes, the string lives only until the client has copied it,
    // and nothing here is logged.

    private const int AuthPromptDelayMs = 8000;

    private void BeginAuthTimeout()
    {
        if (authTimer == null)
        {
            authTimer = new System.Windows.Forms.Timer();
            authTimer.Interval = AuthPromptDelayMs;
            authTimer.Tick += OnAuthTimeout;
        }
        authTimer.Stop();
        authTimer.Start();
    }

    private void OnAuthTimeout(object sender, EventArgs e)
    {
        if (connected || authDeclined)
        {
            authTimer.Stop();
            return;
        }
        if (connectionReason != "wait_auth_login" && connectionReason != "connecting") return;
        // A localhost loopback that is still not usable after the delay is an
        // auth problem, not a slow link: CredSSP refusal (no child session at
        // all, or a silent failure the ready-poll can only see as
        // "connecting") belongs to the host's AuthPopup, the same as a child
        // session stuck at its logon screen.
        authTimer.Stop();
        ShowAuthPopup(authSubmitted ? "上次登录未完成，请重新输入密码。" : null);
    }

    // UI thread. One prompt at a time; calling again brings the open one to
    // the front. Guarded for the test seam and for a form without a handle.
    private void ShowAuthPopup(string problem)
    {
        if (seamUi != null || IsDisposed || !IsHandleCreated) return;
        if (authPopup != null && !authPopup.IsDisposed)
        {
            authPopup.Activate();
            return;
        }
        AuthPopup popup = new AuthPopup(Environment.UserName, problem, OnAuthPassword, OnAuthCancelled);
        if (!Visible) popup.StartPosition = FormStartPosition.CenterScreen;
        authPopup = popup;
        status.Text = "等待登录  请在弹窗输入密码";
        popup.Show(this);
    }

    private void OnAuthPassword(string password)
    {
        authPopup = null;
        authSubmitted = true;
        try
        {
            StartConnect(password);
            status.Text = "正在用密码登录子会话…";
        }
        catch (Exception ex)
        {
            status.Text = "登录失败: " + ex.GetBaseException().Message;
        }
    }

    private void OnAuthCancelled()
    {
        authPopup = null;
        authDeclined = true;
        SetStatus("已取消登录，子会话仍未连接");
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSGetChildSessionId(out uint sessionId);

    [DllImport("wtsapi32.dll", EntryPoint = "WTSQuerySessionInformationW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out uint bytes);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    // WTS_INFO_CLASS.WTSUserName: the account signed in to a session. Empty
    // while the session is still at its logon step.
    private const int WtsUserName = 5;

    private string ChildConnectionReason()
    {
        uint session;
        if (!WTSGetChildSessionId(out session) || session == 0 || session == uint.MaxValue
            || session == (uint)Process.GetCurrentProcess().SessionId)
        {
            return "connecting";
        }
        IntPtr buffer;
        uint bytes;
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, WtsUserName, out buffer, out bytes) || buffer == IntPtr.Zero)
        {
            return HelperRunning() ? null : "connecting";
        }
        try
        {
            string user = bytes >= 2 ? Marshal.PtrToStringUni(buffer) : "";
            return !string.IsNullOrEmpty(user) || HelperRunning() ? null : "wait_auth_login";
        }
        finally
        {
            WTSFreeMemory(buffer);
        }
    }

    private static bool ChildSessionsEnabled()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "omo-pip", "child-session.txt");
        if (!File.Exists(path))
        {
            return false;
        }
        string text = File.ReadAllText(path);
        return text.IndexOf("enabled=True") >= 0;
    }

    private static string ReadChildStatus()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "omo-pip", "child-session.txt");
        if (!File.Exists(path))
        {
            return " 子会话尚未启用。";
        }
        return " " + File.ReadAllText(path).Replace("\r\n", " | ");
    }

    private static bool TryReadSid(out uint sid)
    {
        sid = 0;
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "omo-pip", "child-session.txt");
        if (!File.Exists(path))
        {
            return false;
        }
        string[] lines = File.ReadAllLines(path);
        bool enabled = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].StartsWith("enabled=True"))
            {
                enabled = true;
            }
            if (lines[i].StartsWith("sid="))
            {
                uint.TryParse(lines[i].Substring(4), out sid);
            }
        }
        return enabled && sid != 0 && sid != 4294967295;
    }

    private static void Set(object target, string name, object value)
    {
        target.GetType().InvokeMember(name, BindingFlags.SetProperty, null, target, new object[] { value });
    }

    private static object Get(object target, string name)
    {
        return target.GetType().InvokeMember(name, BindingFlags.GetProperty, null, target, null);
    }

    private static object Invoke(object target, string name)
    {
        return target.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, target, null);
    }

    // cua_down: answer first, then close on the UI thread. The short delay lets
    // the pipe worker write the reply before the process exits.
    private string Shutdown()
    {
        shuttingDown = true;
        Thread closer = new Thread(delegate()
        {
            Thread.Sleep(300);
            try
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    shuttingDown = true;
                    try
                    {
                        // A connected mstscax can stall disposal indefinitely;
                        // tell it to drop the session first so the close below
                        // is trivial.
                        Invoke(rdp.Ocx(), "Disconnect");
                    }
                    catch (Exception)
                    {
                    }
                    Close();
                });
            }
            catch (Exception)
            {
                // No handle any more: the process exits on its own.
            }
            // Watchdog: disposal of a connected RDP view has been observed to
            // block the UI thread, which would leave a frozen window behind a
            // dead bridge. The session stays logged on and the next cua_up
            // reattaches, so a guaranteed exit here is strictly better.
            Thread.Sleep(6000);
            Environment.Exit(0);
        });
        closer.IsBackground = true;
        closer.Start();
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["shuttingDown"] = true;
        return PipJson.Ok(result);
    }

    internal string HandleCommand(string line)
    {
        string inner;
        string refusal = HostIngress.Open(line, out inner);
        if (refusal != null) return refusal;
        if (inner == null)
        {
            // Legacy clients can use Fast or observe; Human requires an envelope.
            refusal = HostIngress.Admit(line);
            if (refusal != null) return refusal;
        }
        else line = inner;
        string lifecycle;
        try
        {
            lifecycle = PipJson.String(PipJson.Parse(line), "cmd", "");
        }
        catch (Exception)
        {
            lifecycle = "";
        }
        if (lifecycle == "shutdown")
        {
            return Shutdown();
        }
        if (seamUi != null || InvokeRequired)
        {
            // The pipe worker waits between units; the UI thread remains free
            // to process the physical cut button. Never restamp this request.
            try
            {
                Dictionary<string, object> request = PipJson.Parse(line);
                string command = PipJson.String(request, "cmd", "");
                // Third check of the per-action mode contract (schema, bridge, host),
                // then the one shared route choice. Both are pure (HostRouter): a
                // violation is answered before anything below can send input, and
                // every other command lands on exactly one named route.
                HostModeDecision decision = HostModeDecision.Decide(command, request);
                return HostRouter.Run(this, decision, line);
            }
            catch (Exception ex)
            {
                return PipJson.Fail("error", ex.GetBaseException().Message);
            }
        }
        try
        {
            Dictionary<string, object> cmd = PipJson.Parse(line);
            string name = PipJson.String(cmd, "cmd", "");
            // The UI thread is the second entry of the same route choice: the
            // routes the worker defers, plus status and observation.
            HostModeDecision verdict = HostModeDecision.Decide(name, cmd);
            HostRoute route = HostRouter.Select(verdict);
            switch (route)
            {
                case HostRoute.Refused:
                    return verdict.ToJson();
                case HostRoute.Status:
                    return StatusReply(null);
                case HostRoute.FastMove:
                case HostRoute.FastClick:
                case HostRoute.FastScroll:
                case HostRoute.FastKey:
                    {
                        string denied = RejectInput(PipJson.String(cmd, "lease", ""));
                        if (denied != null) return denied;
                        if (!connected)
                        {
                            return NotConnectedReply("Child session is not connected.");
                        }
                        if (route == HostRoute.FastMove)
                        {
                            uint dx;
                            uint dy;
                            ToDesktop(PipJson.Int(cmd, "x", 0), PipJson.Int(cmd, "y", 0), out dx, out dy);
                            MoveAgentPointer(dx, dy);
                            return PipJson.Ok(PointResult(cmd, dx, dy));
                        }
                        if (route == HostRoute.FastClick)
                        {
                            return DoClick(cmd);
                        }
                        if (route == HostRoute.FastScroll)
                        {
                            return DoScroll(cmd);
                        }
                        return DoKey(cmd);
                    }
                case HostRoute.Observe:
                    if (!connected)
                    {
                        return NotConnectedReply("Child session is not connected.");
                    }
                    return AskHelper(line);
                case HostRoute.Deferred:
                    if (!connected)
                    {
                        return NotConnectedReply("Child session is not connected.");
                    }
                    return AskHelper(name == "window_shot" ? line.Replace("\"cmd\":\"window_shot\"", "\"cmd\":\"shot\"") : line);
            }
            // Worker-only routes (drag, the human actions) and anything the host
            // does not know never run from here.
            return PipJson.Fail("unknown_cmd", name);
        }
        catch (Exception ex)
        {
            return PipJson.Fail("error", ex.GetBaseException().Message);
        }
    }

    // ---- IHostCommandTarget: what each worker route runs on this form ------------

    void IHostCommandTarget.ShowMode(string mode)
    {
        ShowModeIndicator(mode);
    }

    // Worker thread. Admits one input action for lease. Order matters:
    //   1. the request itself must be valid (armed, connected, current
    //      lease) - a stale or cut request sends nothing at all, not even an
    //      owed key-up;
    //   2. everything an earlier action still owes is released, but only to
    //      the destination it went to (CleanupOwed);
    //   3. if anything is still owed the action is refused input_stuck.
    // The report of step 2 is kept for EndInput, which adds it to the reply.
    // The lane is held until EndInput, so a second input command is refused
    // at once instead of being queued.
    string IHostCommandTarget.BeginInput(string lease)
    {
        if (!inputLane.TryEnter()) return PipJson.Fail(StopCodes.InputBusy, StopCodes.Message(StopCodes.InputBusy));
        admissionCleanup = null;
        holdContext = null;
        string refused;
        try
        {
            refused = OnUi(delegate
            {
                string invalid = RejectCode(lease);
                if (invalid != null)
                {
                    return invalid == StopCodes.NotConnected
                        ? NotConnectedReply(StopCodes.Message(invalid))
                        : PipJson.Fail(invalid, StopCodes.Message(invalid));
                }
                Dictionary<string, object> report = CleanupOwed(CleanupAuthority.Request);
                if (report != null) admissionCleanup = report;
                return InputStuck() ? PipJson.Fail(StopCodes.InputStuck, StopCodes.Message(StopCodes.InputStuck)) : null;
            });
        }
        catch (Exception ex)
        {
            inputLane.Exit();
            return PipJson.Fail("error", ex.GetBaseException().Message);
        }
        if (refused != null)
        {
            // The refusal carries the cleanup report: what was tried, what
            // was withheld and why.
            Dictionary<string, object> report = admissionCleanup;
            inputLane.Exit();
            admissionCleanup = null;
            return report == null ? refused : WithCleanup(refused, report);
        }
        return null;
    }

    string IHostCommandTarget.EndInput(string reply)
    {
        Dictionary<string, object> report = admissionCleanup;
        admissionCleanup = null;
        holdContext = null;
        inputLane.Exit();
        return reply != null && report != null ? WithCleanup(reply, report) : reply;
    }

    private static string WithCleanup(string reply, Dictionary<string, object> report)
    {
        Dictionary<string, object> root;
        try
        {
            root = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(reply) as Dictionary<string, object>;
        }
        catch (Exception)
        {
            return reply;
        }
        if (root == null) return reply;
        root["cleanup"] = report;
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }
    string IHostCommandTarget.Status()
    {
        // The helper round trip runs here, never on the UI thread.
        string helper = ObserveChildCursor();
        object cursor = HostStatus.CursorFromHelperReply(helper);
        return OnUi(delegate
        {
            Dictionary<string, object> info = StatusInfo(cursor);
            info["inputHealth"] = connected ? HostStatus.InputHealthFromHelperReply(helper) : null;
            return PipJson.Ok(info);
        });
    }

    string IHostCommandTarget.Observe(string line)
    {
        string denied = OnUi(delegate { return connected ? null : NotConnectedReply("Child session is not connected."); });
        return denied ?? AskHelper(line);
    }

    string IHostCommandTarget.Defer(string line)
    {
        return (string)Invoke(new Func<string>(delegate() { return HandleCommand(line); }));
    }

    string IHostCommandTarget.Drag(Dictionary<string, object> request)
    {
        // Fast and human drag: DoDragOnWorker reads the mode from this request.
        return DoDragOnWorker(request);
    }

    string IHostCommandTarget.HumanPointer(HostRoute action, Dictionary<string, object> request)
    {
        return HumanPointerAction(action, request);
    }

    string IHostCommandTarget.FastType(Dictionary<string, object> request)
    {
        return FastTypeOnWorker(request);
    }

    string IHostCommandTarget.HumanType(Dictionary<string, object> request)
    {
        return TypePaced(request);
    }

    string IHostCommandTarget.HumanKey(Dictionary<string, object> request)
    {
        return KeyPaced(request);
    }

    // UI thread. `cursor` is the child session's real pointer as observed by
    // the caller (a worker that could afford the helper round trip), or null
    // when it could not be observed: failed or hidden. Null is reported as
    // null; the host keeps no older position to repeat.
    private string StatusReply(object cursor)
    {
        return PipJson.Ok(StatusInfo(cursor));
    }

    private Dictionary<string, object> StatusInfo(object cursor)
    {
        return HostStatus.Info(connected, rdp.ClientSize.Width, rdp.ClientSize.Height, desktopWidth, desktopHeight, armed,
            armed && connected ? gate.Lease : null, cursor, connectionReason);
    }

    // Pipe worker. Fast typing. Pure ASCII goes out as unicode key events one
    // code unit per beat. Anything non-ASCII goes through the child clipboard
    // instead: some targets (WeChat's rich edit) deterministically replace an
    // injected character that follows a full-width punctuation with a copy of
    // that punctuation (，这 arrives as ，,), and neither pacing nor the IME
    // mode changes it, while a paste is exact everywhere.
    private string FastTypeOnWorker(Dictionary<string, object> request)
    {
        string text = PipJson.String(request, "text", "");
        string lease = PipJson.String(request, "lease", "");
        if (HasNonAscii(text))
        {
            return PasteText(text, lease);
        }
        return KeystrokeType(text, lease);
    }

    private static bool HasNonAscii(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] > 0x7F) return true;
        }
        return false;
    }

    // The keystroke route: one unicode key event pair per code unit, 12 ms
    // apart, the lease re-checked before every unit on the UI thread.
    private string KeystrokeType(string text, string lease)
    {
        int offset = 0;
        do
        {
            int count = offset == text.Length ? 0 :
                (char.IsSurrogatePair(text, offset) ? 2 : 1);
            string part = text.Substring(offset, count);
            string failure = OnUi(delegate
            {
                string denied = RejectInput(lease);
                return denied ?? SendText(part);
            });
            if (failure != null) return failure;
            offset += count;
            if (offset < text.Length) Thread.Sleep(12);
        } while (offset < text.Length);
        return PipJson.Ok(new Dictionary<string, object> { { "length", text.Length } });
    }

    private string PasteText(string text, string lease)
    {
        Dictionary<string, object> clip = new Dictionary<string, object> { { "cmd", "clip" }, { "text", text } };
        Dictionary<string, object> parsed = ParseReply(AskHelper(PipJson.Of(clip), 8000, true, false));
        if (parsed == null || !IsTrue(parsed, "ok")) return KeystrokeType(text, lease);

        Dictionary<string, object> prepared = parsed["result"] as Dictionary<string, object>;
        string token = prepared == null ? "" : PipJson.String(prepared, "token", "");
        if (token.Length == 0) return PipJson.Fail("paste_unverified", "Restart the child helper to enable paste verification.");
        string failure = OnUi(delegate
        {
            string denied = RejectInput(lease);
            if (denied != null) return denied;
            return KeyboardReply(new[] { 0x11, 0x56, -0x56, -0x11 }, false, token, null);
        });
        if (failure != null) return failure;

        // Poll off the UI thread. A timeout is ambiguous, so never repeat Ctrl+V.
        string verify = PipJson.Of(new Dictionary<string, object> { { "cmd", "clip_verify" }, { "token", token } });
        Stopwatch clock = Stopwatch.StartNew();
        do
        {
            parsed = ParseReply(AskHelper(verify, 180, false, false));
            if (parsed != null && IsTrue(parsed, "ok"))
            {
                return PipJson.Ok(new Dictionary<string, object>
                    { { "length", text.Length }, { "via", "clipboard" }, { "verified", true } });
            }
            Thread.Sleep(30);
        } while (clock.ElapsedMilliseconds < 650);
        return PipJson.Fail("paste_unverified", "The focused control did not confirm the paste. Inspect it before retrying.");
    }

    internal void SetStatus(string text)
    {
        // Test seam: a form without a window has no status bar to update.
        if (seamUi != null) return;
        if (InvokeRequired)
        {
            BeginInvoke(new Action(delegate() { status.Text = text; }));
            return;
        }
        status.Text = text;
    }


    private string DoClick(Dictionary<string, object> cmd)
    {
        int x = PipJson.Int(cmd, "x", 0);
        int y = PipJson.Int(cmd, "y", 0);
        string button = PipJson.String(cmd, "button", "left");
        int buttonType = button == "right" ? 1 : button == "middle" ? 2 : 0;
        long hwnd = Convert.ToInt64(cmd.ContainsKey("hwnd") ? cmd["hwnd"] : null);
        uint dx;
        uint dy;
        try
        {
            // Supplying a positive shot dimension explicitly selects the
            // legacy image-space form. Otherwise x/y are desktop pixels.
            if (hwnd != 0 && (PipJson.Int(cmd, "shotWidth", 0) > 0 || PipJson.Int(cmd, "shotHeight", 0) > 0))
                MapWindowPoint(cmd, hwnd, x, y, out dx, out dy);
            else
                ToDesktop(x, y, out dx, out dy);
        }
        catch (Exception ex)
        {
            return PipJson.Fail("invalid_argument", ex.GetBaseException().Message);
        }
        if (hwnd != 0)
        {
            // Window-shot points are native child pixels, including the caption.
            // Let the child desktop perform the non-client or app hit test.
            var request = new Dictionary<string, object> {
                { "cmd", "window_click" }, { "hwnd", cmd["hwnd"] },
                { "x", dx }, { "y", dy }, { "button", buttonType }
            };
            Dictionary<string, object> reply = ParseReply(AskHelper(PipJson.Of(request), 500, false, false));
            if (reply == null) return PipJson.Fail("input_sink_dead", "The child did not confirm the window click.");
            if (!IsTrue(reply, "ok")) return PipJson.Of(reply);
            MarkRealPointer((int)dx, (int)dy);
            return PipJson.Ok(PointResult(cmd, dx, dy));
        }
        MoveAgentPointer(dx, dy);
        Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(buttonType, -1, dx, dy); }, "down");
        // Keep the press across an input frame before releasing it.
        System.Threading.Thread.Sleep(40);
        Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseButtonEvent(buttonType, 0, dx, dy); }, "up");
        return PipJson.Ok(PointResult(cmd, dx, dy));
    }

    private string DoScroll(Dictionary<string, object> cmd)
    {
        int x = PipJson.Int(cmd, "x", desktopWidth / 2);
        int y = PipJson.Int(cmd, "y", desktopHeight / 2);
        int delta = PipJson.Int(cmd, "delta", 120);
        uint dx;
        uint dy;
        ToDesktop(x, y, out dx, out dy);
        MoveAgentPointer(dx, dy);
        Input(delegate(IMsRdpInputSink sink) { return sink.SendMouseWheelEvent(unchecked((ushort)delta)); }, "wheel");
        return PipJson.Ok(PointResult(cmd, dx, dy));
    }

    private string RejectInput(string lease)
    {
        string code = RejectCode(lease);
        if (code == null) return null;
        if (code == StopCodes.NotConnected) return NotConnectedReply(StopCodes.Message(code));
        return PipJson.Fail(code, StopCodes.Message(code));
    }

    private string NotConnectedReply(string message)
    {
        return PipJson.FailReason(StopCodes.NotConnected, message, connectionReason);
    }

    private string SendText(string text)
    {
        if (text.Length == 0) return null;
        int[] events = new int[text.Length * 2];
        for (int i = 0; i < text.Length; i++)
        {
            events[2 * i] = text[i] + 1;
            events[2 * i + 1] = -events[2 * i];
        }
        return KeyboardReply(events, true, null, null);
    }

    private string DoKey(Dictionary<string, object> cmd)
    {
        // Fast key: the same strict request shape as the human chord. A
        // malformed vk (true, "65", 0, 1.5) is refused; it is never coerced.
        KeyRequest request;
        string problem;
        if (!KeyRequest.TryParse(cmd, out request, out problem))
        {
            return PipJson.Fail("invalid_argument", problem);
        }
        KeyChord chord = request.Chord();
        int[] events = new int[chord.Steps.Count];
        for (int i = 0; i < events.Length; i++)
            events[i] = chord.Steps[i].Down ? chord.Steps[i].Vk : -chord.Steps[i].Vk;
        string failure = KeyboardReply(events, false, null, null);
        if (failure != null) return failure;
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["vk"] = request.Vk;
        return PipJson.Ok(result);
    }

    // ---- human keyboard ----------------------------------------------------------
    // Both run on the pipe worker through HumanKeyboard (human-keyboard.cs):
    // the original lease, the child session, console, helper and foreground
    // window are captured when the action starts and re-checked before every
    // unit or chord step and after every wait. Text is paced by PacedTyping
    // one grapheme cluster per beat; there is no UTF-16 fallback.

    private string TypePaced(Dictionary<string, object> request)
    {
        string text = PipJson.String(request, "text", "");
        string lease = PipJson.String(request, "lease", "");
        ActionContext context;
        string refused = CaptureKeyboardContext(lease, out context);
        if (refused != null) return refused;
        return HumanKeyboard.Type(text, new FormHumanHost(this, context));
    }

    private string KeyPaced(Dictionary<string, object> request)
    {
        string lease = PipJson.String(request, "lease", "");
        KeyRequest key;
        string problem;
        // Refused before anything is read or sent: vk:true is not a key.
        if (!KeyRequest.TryParse(request, out key, out problem))
        {
            return PipJson.Fail("invalid_argument", problem);
        }
        ActionContext context;
        string refused = CaptureKeyboardContext(lease, out context);
        if (refused != null) return refused;
        return HumanKeyboard.Key(key, new FormHumanHost(this, context));
    }

    // Worker thread. The context a keyboard action is planned for: the
    // session facts plus one verified focus reading. Null, or the reply that
    // says why nothing can be sent. A missing/stale lease is refused here so
    // the request never reaches a send.
    private string CaptureKeyboardContext(string lease, out ActionContext context)
    {
        context = null;
        string code = HumanCancelReason(lease) ?? OnUi(delegate { return RejectCode(lease); });
        if (code != null)
        {
            return HumanKeyboardStop(code, null);
        }
        context = ReadContextBase(out code);
        if (context == null) return HumanKeyboardStop(code, null);
        RealCursor focus = ReadRealCursor(context.Session);
        if (focus != null && focus.Session != context.Session)
        {
            return HumanKeyboardStop(StopCodes.HelperChanged, null);
        }
        // Explicit FocusKnown guard: the helper must have resolved the
        // foreground window AND a focused control distinct from it.
        if (focus == null || focus.Pid <= 0 || !focus.FocusKnown || !focus.FocusResolved)
        {
            return HumanKeyboardStop(StopCodes.FocusUnverified, null);
        }
        context.Lease = lease;
        context.FillFocus(focus.Pid, focus.Session, focus.Foreground, focus.ForegroundPid, focus.ForegroundThread,
            focus.FocusHwnd, focus.FocusClass, focus.FocusCtrlId, focus.FocusResolved);
        return null;
    }

    private static string HumanKeyboardStop(string code, Dictionary<string, object> extra)
    {
        Dictionary<string, object> root = new Dictionary<string, object>();
        root["ok"] = false;
        root["code"] = code;
        root["message"] = StopCodes.Message(code);
        if (extra != null)
        {
            foreach (KeyValuePair<string, object> pair in extra)
            {
                root[pair.Key] = pair.Value;
            }
        }
        return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(root);
    }

    private static Dictionary<string, object> Point(int x, int y)
    {
        Dictionary<string, object> point = new Dictionary<string, object>();
        point["x"] = x;
        point["y"] = y;
        return point;
    }

    // Keyboard input goes to the active input desktop inside the child session.
    // The RDP surface and its pointer position are only relevant to mouse input.
    private string KeyboardReply(int[] events, bool unicode, string pasteToken, ActionContext focus)
    {
        Dictionary<string, object> request = new Dictionary<string, object>
            { { "cmd", "keyboard" }, { "events", events }, { "unicode", unicode } };
        if (pasteToken != null) request["pasteToken"] = pasteToken;
        if (focus != null)
        {
            request["foregroundHwnd"] = focus.Foreground;
            request["focusHwnd"] = focus.FocusHwnd;
            request["helperPid"] = focus.HelperPid;
            request["foregroundPid"] = focus.ForegroundPid;
            request["foregroundThread"] = focus.ForegroundThread;
            request["focusClass"] = focus.FocusClass;
            request["focusCtrlId"] = focus.FocusCtrlId;
        }
        Dictionary<string, object> reply = ParseReply(AskHelper(PipJson.Of(request), pasteToken == null ? 500 : 1200, holdContext == null && pasteToken == null && events[0] > 0, false));
        object raw;
        if (reply != null && IsTrue(reply, "ok") && reply.TryGetValue("result", out raw))
        {
            Dictionary<string, object> result = raw as Dictionary<string, object>;
            if (result != null && PipJson.Int(result, "sent", 0) == events.Length) return null;
        }
        string code = reply == null ? "" : PipJson.String(reply, "code", "");
        if (code == "input_refused" || code == "focus_changed" || code == "paste_unverified" || code == "input_elevation_denied" || code == "input_degraded" || code == "input_partial")
            return PipJson.Of(reply);
        return PipJson.Fail("input_sink_dead", "The child keyboard transport did not confirm input. Inspect the target before retrying.");
    }

    private void SendChildKey(int code, bool unicode, bool down)
    {
        string failure = KeyboardReply(new[] { down ? code : -code }, unicode, null, down ? holdContext : null);
        if (failure == null) return;
        string reason = PipJson.String(ParseReply(failure), "code", "");
        if (reason == "input_refused" || reason == "focus_changed" || reason == "input_elevation_denied" || reason == "input_degraded")
            throw new ChildKeyRefusedException(reason);
        throw new IOException(failure);
    }

    // UI thread. Tracks what is held so a cut can release it.
    private void SendScan(int vk, bool down)
    {
        if (seamSink == null) SendChildKey(vk, false, down);
        else
        {
            uint scanEx = PipInput.MapVirtualKey((uint)vk, 4);
            ushort scan = (ushort)(scanEx & 0xFF);
            short extended = (short)(((scanEx & 0xFF00) != 0) ? -1 : 0);
            short keyUp = (short)(down ? 0 : -1);
            Input(delegate(IMsRdpInputSink sink) { return sink.SendKeyboardEvent(0, scan, keyUp, 0, extended); }, down ? "scan-down" : "scan-up");
        }
        if (down) Owe(new OwedRelease(OwedKind.Scan, vk));
        else Forget(OwedKind.Scan, vk);
    }

    private IMsRdpInputSink Sink()
    {
        if (seamSink != null) return seamSink();
        return (IMsRdpInputSink)rdp.Ocx();
    }

    private void Input(Func<IMsRdpInputSink, int> call, string action)
    {
        int hr = call(Sink());
        if (hr < 0 && holdContext == null)
        {
            // Test seam: a form without a window has no Handle to bring to front.
            if (seamSink == null) SetForegroundWindow(Handle);
            hr = call(Sink());
        }
        Require(hr, action);
    }

    private static void TrySet(object target, string name, object value)
    {
        try
        {
            Set(target, name, value);
        }
        catch (MissingMethodException)
        {
        }
        catch (TargetInvocationException)
        {
        }
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    private static void Require(int hr, string action)
    {
        if (hr < 0)
        {
            throw new InvalidOperationException(action + " hr=0x" + hr.ToString("X8"));
        }
    }

    private void ToDesktop(int x, int y, out uint dx, out uint dy)
    {
        if (x < 0 || x >= desktopWidth || y < 0 || y >= desktopHeight)
            throw new ArgumentOutOfRangeException("point", "Outside native child desktop.");
        dx = (uint)x;
        dy = (uint)y;
    }

    private static Dictionary<string, object> PointResult(Dictionary<string, object> cmd, uint dx, uint dy)
    {
        Dictionary<string, object> result = new Dictionary<string, object>();
        result["x"] = PipJson.Int(cmd, "x", 0);
        result["y"] = PipJson.Int(cmd, "y", 0);
        result["desktopX"] = dx;
        result["desktopY"] = dy;
        return result;
    }

    private void MapWindowPoint(Dictionary<string, object> cmd, long hwnd, int x, int y, out uint dx, out uint dy)
    {
        string reply = AskHelper("{\"cmd\":\"rect\",\"hwnd\":" + hwnd + "}");
        Dictionary<string, object> parsed = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(reply) as Dictionary<string, object>;
        if (parsed == null || !parsed.ContainsKey("ok") || !Convert.ToBoolean(parsed["ok"]))
        {
            throw new InvalidOperationException("window rect unavailable");
        }
        Dictionary<string, object> rect = parsed["result"] as Dictionary<string, object>;
        if (rect == null)
        {
            throw new InvalidOperationException("window rect unavailable");
        }
        string problem = WindowMap.TryMap(Convert.ToInt32(rect["x"]), Convert.ToInt32(rect["y"]), Convert.ToInt32(rect["w"]), Convert.ToInt32(rect["h"]),
            x, y, PipJson.Int(cmd, "shotWidth", 0), PipJson.Int(cmd, "shotHeight", 0), desktopWidth, desktopHeight, out dx, out dy);
        if (problem != null)
        {
            throw new InvalidOperationException(problem);
        }
    }

    private void OnKill(object sender, EventArgs e)
    {
        gate.Toggle();
        // Publish the new gate to the pipe workers: a human action sleeping
        // between units wakes on the event and its next check reports the
        // cut (disarmed) or the handback (stale_input, a fresh lease).
        gateArmedMirror = armed;
        gateLeaseMirror = gate.Lease;
        gateChanged.Set();
        if (!armed)
        {
            // Everything this process still owes is let go where it was
            // pressed - only to the same child - without a lease.
            ReleaseHeldKeys();
            AbortHelperSessions();
        }
        killButton.Text = armed ? "切断" : "恢复";
        killButton.BackColor = armed ? Color.FromArgb(176, 48, 40) : Color.FromArgb(40, 120, 70);
        chrome.BackColor = armed ? Color.FromArgb(20, 20, 22) : Color.FromArgb(90, 28, 24);
        status.Text = armed ? "omo  1920×1080  拖动边缘可缩放" : "已切断 AI 操控";
        ApplyShield();
        if (!armed && connected) rdp.Focus();
        else RefreshMarkerFromRealCursor();
    }

    private void OnChromeDown(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
    }

    protected override void WndProc(ref Message m)
    {
        const int WmNcHitTest = 0x84;
        const int HtLeft = 10;
        const int HtRight = 11;
        const int HtTop = 12;
        const int HtTopLeft = 13;
        const int HtTopRight = 14;
        const int HtBottom = 15;
        const int HtBottomLeft = 16;
        const int HtBottomRight = 17;
        const int HtCaption = 2;
        if (m.Msg == WmNcHitTest && armed)
        {
            Point local = PointToClient(Cursor.Position);
            int edge = 6;
            bool left = local.X <= edge;
            bool right = local.X >= ClientSize.Width - edge;
            bool top = local.Y <= edge;
            bool bottom = local.Y >= ClientSize.Height - edge;
            if (top && left)
            {
                m.Result = (IntPtr)HtTopLeft;
                return;
            }
            if (top && right)
            {
                m.Result = (IntPtr)HtTopRight;
                return;
            }
            if (bottom && left)
            {
                m.Result = (IntPtr)HtBottomLeft;
                return;
            }
            if (bottom && right)
            {
                m.Result = (IntPtr)HtBottomRight;
                return;
            }
            if (left)
            {
                m.Result = (IntPtr)HtLeft;
                return;
            }
            if (right)
            {
                m.Result = (IntPtr)HtRight;
                return;
            }
            if (top)
            {
                m.Result = (IntPtr)HtTop;
                return;
            }
            if (bottom)
            {
                m.Result = (IntPtr)HtBottom;
                return;
            }
            if (local.Y > chrome.Height)
            {
                m.Result = (IntPtr)HtCaption;
                return;
            }
        }
        base.WndProc(ref m);
    }

    private void ApplyShield()
    {
        if (shield.IsDisposed || Disposing) return;
        if (!armed || !Visible || !connected || WindowState == FormWindowState.Minimized || rdp.IsDisposed)
        {
            if (shield.Visible) shield.Hide();
            SyncPointer();
            return;
        }
        Rectangle bounds = rdp.RectangleToScreen(rdp.ClientRectangle);
        if (shield.Bounds != bounds) shield.Bounds = bounds;
        if (!shield.Visible) shield.Show(this);
        SyncPointer();
    }

    private string AskHelper(string line)
    {
        return AskHelper(line, 4000, true, false);
    }

    // A helper request in flight that a cut may abort. `Thread` is a real handle
    // to the pipe worker, so the UI thread can cancel its pending read without
    // waiting: CancelSynchronousIo returns at once. Guarded by helperLock.
    private sealed class HelperSession
    {
        public NamedPipeClientStream Pipe;
        public IntPtr Thread;
        public volatile bool Aborted;
    }
    // A connect-phase failure: the request was not written, so a retry is safe.
    private sealed class HelperConnectException : IOException
    {
        internal HelperConnectException(string message, Exception inner) : base(message, inner)
        {
        }
    }
    private readonly object helperLock = new object();
    private readonly List<HelperSession> helperSessions = new List<HelperSession>();

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess, IntPtr sourceThread, IntPtr targetProcess, out IntPtr target, uint access, bool inherit, uint options);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CancelSynchronousIo(IntPtr thread);

    // One request/reply with the child session helper. The helper must be the
    // one in the WTS child session: its pid is checked after connecting.
    // `abortable` registers the pipe so OnKill can signal it; the helper then
    // stops a relative move within one step and answers stopReason "aborted".
    private string AskHelper(string line, int timeoutMs, bool startHelper, bool abortable)
    {
        if (seamHelper != null) return seamHelper(line, timeoutMs, startHelper, abortable);
        uint sid;
        if (!WTSGetChildSessionId(out sid) || sid == uint.MaxValue || sid == Process.GetCurrentProcess().SessionId)
            return PipJson.Fail("no_child", "No separate child session.");
        if (!HelperRunning())
        {
            if (!startHelper) return PipJson.Fail("no_helper", "The child session helper is not running.");
            StartHelperInChild(sid);
        }
        Dictionary<string, object> request = PipJson.Parse(line);
        request["expectedSession"] = sid;
        Stopwatch clock = Stopwatch.StartNew();
        HelperSession session = new HelperSession();
        session.Pipe = null;
        while (true)
        {
            // A helper that was just started may not have created its pipe yet;
            // a busy one (one command at a time) makes Connect fail at once.
            // Both are retried until the deadline, so the caller decides by timeout.
            try
            {
                return AskHelperOnce(request, sid, timeoutMs - (int)clock.ElapsedMilliseconds, abortable, session);
            }
            catch (IOException ex)
            {
                // Only a failure to CONNECT is retried (helper still starting
                // or busy): nothing has been sent yet. Once the request was
                // written, a broken pipe is answered and never repeated - a
                // relative move must not be replayed on a guess.
                if (!(ex is HelperConnectException))
                {
                    return PipJson.Fail("helper_unavailable", "The child session helper closed the connection; the request was not repeated.");
                }
                if (clock.ElapsedMilliseconds >= timeoutMs - 50)
                {
                    return PipJson.Fail("helper_unavailable", "The child session helper did not answer in time.");
                }
                Thread.Sleep(50);
            }
            catch (TimeoutException)
            {
                return PipJson.Fail("helper_unavailable", "The child session helper did not answer in time.");
            }
        }
    }

    private string AskHelperOnce(Dictionary<string, object> request, uint sid, int connectMs, bool abortable, HelperSession session)
    {
        if (connectMs < 1)
        {
            connectMs = 1;
        }
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", HelperPipe, PipeDirection.InOut,
            abortable ? PipeOptions.None : PipeOptions.Asynchronous))
        {
            session.Pipe = pipe;
            try
            {
                pipe.Connect(connectMs);
            }
            catch (IOException ex)
            {
                throw new HelperConnectException(ex.Message, ex);
            }
            uint serverPid, serverSid;
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out serverPid) ||
                !ProcessIdToSessionId(serverPid, out serverSid) || serverSid != sid)
                return PipJson.Fail("wrong_session", "Helper is not in the selected child session.");
            bool registered = false;
            try
            {
                if (abortable)
                {
                    IntPtr thread;
                    if (DuplicateHandle(GetCurrentProcess(), GetCurrentThread(), GetCurrentProcess(), out thread, 0, false, 2))
                    {
                        session.Thread = thread;
                        lock (helperLock)
                        {
                            helperSessions.Add(session);
                        }
                        registered = true;
                    }
                }
                if (!abortable)
                {
                    // The UI-thread guard has one deadline for connect, write AND reply.
                    // Dispose the overlapped pipe on timeout; never resend a written request.
                    var json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(request);
                    byte[] bytes = Encoding.UTF8.GetBytes(json + "\n");
                    var write = pipe.WriteAsync(bytes, 0, bytes.Length);
                    if (!write.Wait(Math.Max(0, connectMs - (int)elapsed.ElapsedMilliseconds)))
                        throw new TimeoutException("Helper write timed out.");
                    var read = new StreamReader(pipe, Encoding.UTF8).ReadLineAsync();
                    if (!read.Wait(Math.Max(0, connectMs - (int)elapsed.ElapsedMilliseconds)))
                        throw new TimeoutException("Helper reply timed out.");
                    return read.Result ?? PipJson.Fail("empty", "helper returned nothing");
                }
                StreamWriter writer = new StreamWriter(pipe, new UTF8Encoding(false));
                writer.AutoFlush = true;
                writer.WriteLine(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(request));
                StreamReader reader = new StreamReader(pipe, Encoding.UTF8);
                string reply = reader.ReadLine();
                return reply == null ? PipJson.Fail("empty", "helper returned nothing") : reply;
            }
            catch (IOException)
            {
                if (session.Aborted) throw new OperationCanceledException("The helper request was cancelled by a cut.");
                throw;
            }
            finally
            {
                if (registered)
                {
                    lock (helperLock)
                    {
                        helperSessions.Remove(session);
                    }
                    CloseHandle(session.Thread);
                }
            }
        }
    }

    // UI thread, on a cut. The pipe worker waiting for a relative move gets its
    // read cancelled (CancelSynchronousIo never waits); its `using` then closes
    // the pipe and the helper, which polls the pipe between sends, stops
    // moving. If the worker is between requests the lease check stops it instead.
    private void AbortHelperSessions()
    {
        List<HelperSession> snapshot;
        lock (helperLock)
        {
            snapshot = new List<HelperSession>(helperSessions);
        }
        foreach (HelperSession session in snapshot)
        {
            session.Aborted = true;
            CancelSynchronousIo(session.Thread);
        }
    }

    // ---- child session's real cursor ---------------------------------------------

    // The helper's pipe name. A QA host may pass a suffix to talk to a temp helper.
    private static readonly string HelperPipe = "omo-pip-uia" + (Environment.GetCommandLineArgs().Length > 1 ? "-" + Environment.GetCommandLineArgs()[1] : "");

    // Worker only. Reads the child session's real pointer and foreground
    // window through the guarded helper command. Null when it cannot be
    // confirmed: failed, hidden, or (when `expectedSession` is given) read
    // by a helper in another session. Nothing is cached: the next action
    // reads the cursor again, and a status that could not observe it reports
    // no cursor.
    private RealCursor ReadRealCursor(uint? expectedSession)
    {
        return ReadRealCursor(expectedSession, 4000, true);
    }

    // A bounded reading that never starts a helper: for calls inside a UI turn.
    private RealCursor ReadRealCursor(uint? expectedSession, int timeoutMs, bool startHelper)
    {
        Dictionary<string, object> reply = ParseReply(AskHelper("{\"cmd\":\"cursor\"}", timeoutMs, startHelper, false));
        if (reply == null || !IsTrue(reply, "ok")) return null;
        Dictionary<string, object> result = reply["result"] as Dictionary<string, object>;
        if (result == null || !result.ContainsKey("x") || !result.ContainsKey("y")) return null;
        RealCursor cursor = new RealCursor();
        cursor.X = Convert.ToInt32(result["x"]);
        cursor.Y = Convert.ToInt32(result["y"]);
        cursor.Visible = IsTrue(result, "visible");
        cursor.Session = result.ContainsKey("sessionId") ? Convert.ToInt32(result["sessionId"]) : -1;
        cursor.Pid = result.ContainsKey("pid") ? Convert.ToInt32(result["pid"]) : 0;
        // Focus identity: only a helper that reports the foreground window,
        // its thread and a focused control DISTINCT from that window can
        // vouch for it. Anything missing leaves the focus unknown.
        bool foregroundKnown = result.ContainsKey("foregroundHwnd") && result.ContainsKey("foregroundPid") && result.ContainsKey("foregroundThread");
        bool controlKnown = result.ContainsKey("focusHwnd") && result.ContainsKey("focusClass") && result.ContainsKey("focusCtrlId") && result.ContainsKey("focusResolved");
        cursor.FocusQuerySucceeded = IsTrue(result, "focusQuerySucceeded");
        cursor.ForegroundKnown = foregroundKnown && IsTrue(result, "foregroundKnown");
        cursor.FocusKnown = foregroundKnown && controlKnown && IsTrue(result, "focusResolved") && IsTrue(result, "foregroundKnown");
        cursor.Foreground = foregroundKnown ? Convert.ToInt64(result["foregroundHwnd"]) : 0;
        cursor.ForegroundPid = foregroundKnown ? Convert.ToInt32(result["foregroundPid"]) : 0;
        cursor.ForegroundThread = foregroundKnown ? Convert.ToInt32(result["foregroundThread"]) : 0;
        cursor.FocusResolved = cursor.FocusKnown && Convert.ToInt64(result["focusHwnd"]) != cursor.Foreground && Convert.ToInt64(result["focusHwnd"]) != 0;
        cursor.FocusHwnd = controlKnown ? Convert.ToInt64(result["focusHwnd"]) : 0;
        cursor.FocusClass = controlKnown ? Convert.ToString(result["focusClass"]) : null;
        cursor.FocusCtrlId = controlKnown ? Convert.ToInt32(result["focusCtrlId"]) : 0;
        if (expectedSession.HasValue && cursor.Session != expectedSession.Value) return null;
        return cursor;
    }

    // Worker only, for cua_status: a cheap look at the real pointer, or null
    // (= unavailable: no helper, no answer, failed or hidden) so the reply
    // reports no cursor rather than an older one.
    private string ObserveChildCursor()
    {
        if (!HelperRunning()) return null;
        return AskHelper("{\"cmd\":\"cursor\"}", 800, false, false);
    }

    private static Dictionary<string, object> ParseReply(string reply)
    {
        try
        {
            Dictionary<string, object> parsed = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(reply) as Dictionary<string, object>;
            return parsed != null && parsed.ContainsKey("ok") ? parsed : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsTrue(Dictionary<string, object> map, string key)
    {
        return HostStatus.IsTrue(map, key);
    }

    // After a resume the person may have left the child pointer anywhere: the
    // marker follows the real cursor, read-only, never a sent position.
    private void RefreshMarkerFromRealCursor()
    {
        if (!connected || !armed) return;
        ThreadPool.QueueUserWorkItem(new WaitCallback(delegate(object state)
        {
            try
            {
                RealCursor cursor = ReadRealCursor(null);
                if (cursor == null || !cursor.Visible) return;
                int x = cursor.X;
                int y = cursor.Y;
                if (IsDisposed || !IsHandleCreated || Disposing) return;
                BeginInvoke(new Action(delegate { MarkRealPointer(x, y); }));
            }
            catch (Exception)
            {
                // Read-only refresh; the next human action reads the cursor itself.
            }
        }));
    }

    private sealed class RealCursor
    {
        public int X;
        public int Y;
        public bool Visible;
        public int Session;
        public int Pid;
        // The child foreground window and the focused control as the helper
        // saw them; meaningful only when FocusKnown (a helper that does not
        // report them, or that cannot resolve a control, cannot vouch).
        public bool FocusKnown;
        public bool ForegroundKnown;
        public bool FocusQuerySucceeded;
        public long Foreground;
        public int ForegroundPid;
        public int ForegroundThread;
        public bool FocusResolved;
        public long FocusHwnd;
        public string FocusClass;
        public int FocusCtrlId;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint pid, out uint sid);

    private bool HelperRunning()
    {
        uint sid;
        if (!WTSGetChildSessionId(out sid) || sid == 4294967295)
        {
            return false;
        }
        foreach (Process process in Process.GetProcessesByName("omo-pip-uia"))
        {
            if ((uint)process.SessionId == sid)
            {
                return true;
            }
        }
        return false;
    }

    private static void StartHelperInChild(uint sid)
    {
        // Interactive token, no elevation, credentials, triggers or console-side input.
        dynamic scheduler = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true));
        scheduler.Connect();
        dynamic folder = scheduler.GetFolder("\\");
        dynamic task = scheduler.NewTask(0);
        string account = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        task.Principal.UserId = account;
        task.Principal.LogonType = 3;
        task.Settings.ExecutionTimeLimit = "PT0S";
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Actions.Create(0).Path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "omo-pip-uia.exe");
        string name = "omo-pip-helper-" + Guid.NewGuid().ToString("N");
        dynamic registered = folder.RegisterTaskDefinition(name, task, 2, account, null, 3);
        try { registered.RunEx(null, 4, (int)sid, null); }
        finally { folder.DeleteTask(name, 0); }
    }


    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);


}

// ---- shared host route ---------------------------------------------------------
// The ONE place the host chooses what a pipe command runs. PipForm.HandleCommand
// calls it from the pipe worker (Run) and from the UI thread (Select), so both
// entries share one explicit table. Pure: the decision the contract already
// made, no UI, no pipe, no input, so qa/host-route-test.cs drives the same
// code with a recording target.

internal enum HostRoute
{
    // The contract refused the command; the reply is the verdict.
    Refused,
    // Not a command this host runs. Always answered unknown_cmd.
    Unknown,
    Status,
    // screenshot, shot, windows, tree: forwarded to the helper as they are.
    Observe,
    // rect, window_shot: only the UI thread entry serves them.
    Deferred,
    // Worker routes. DoDragOnWorker reads fast or human from the request.
    FastDrag,
    HumanDrag,
    FastType,
    HumanType,
    HumanKey,
    // Human pointer actions. Exactly these three exist; there is no default.
    HumanMove,
    HumanClick,
    HumanScroll,
    // UI-thread routes, deferred by the worker.
    FastMove,
    FastClick,
    FastScroll,
    FastKey
}

// What the routes run on. PipForm implements it; a test records what was reached.
internal interface IHostCommandTarget
{
    // Called once for every valid input tool, before its route runs.
    void ShowMode(string mode);
    // Null when this target may run one input action now for the request's lease, else
    // the refusal (input_busy: another input action is running; stale_input /
    // disarmed / not_connected: the request itself is not valid and sends
    // nothing, not even an owed key-up; input_stuck: earlier input is still
    // owed and could not be released to its own destination). Never queues.
    string BeginInput(string lease);
    // Ends the input action BeginInput admitted and returns the reply, carrying
    string EndInput(string reply);
    string Status();
    string Observe(string line);
    string Defer(string line);
    string Drag(Dictionary<string, object> request);
    string HumanPointer(HostRoute action, Dictionary<string, object> request);
    string FastType(Dictionary<string, object> request);
    string HumanType(Dictionary<string, object> request);
    string HumanKey(Dictionary<string, object> request);
}

internal static class HostRouter
{
    // The route of one contract decision. Every command name the host knows is
    // listed; everything else, drag included in the wrong group, is Unknown.
    internal static HostRoute Select(HostModeDecision decision)
    {
        if (!decision.IsValid) return HostRoute.Refused;
        bool human = decision.Mode == ModeContract.Human;
        switch (decision.Command)
        {
            case "status":
                return HostRoute.Status;
            case "screenshot":
            case "shot":
            case "windows":
            case "tree":
            case "element_at":
            case "find":
            case "hash":
                return HostRoute.Observe;
            case "rect":
            case "window_shot":
                return HostRoute.Deferred;
            case "drag":
                return human ? HostRoute.HumanDrag : HostRoute.FastDrag;
            case "type":
                return human ? HostRoute.HumanType : HostRoute.FastType;
            case "key":
                return human ? HostRoute.HumanKey : HostRoute.FastKey;
            case "move":
                return human ? HostRoute.HumanMove : HostRoute.FastMove;
            case "click":
                return human ? HostRoute.HumanClick : HostRoute.FastClick;
            case "scroll":
                return human ? HostRoute.HumanScroll : HostRoute.FastScroll;
        }
        return HostRoute.Unknown;
    }

    // The human pointer action a route names: "move", "click" or "scroll".
    // Null for every other route: the host has no human pointer action for it,
    // and nothing is ever read as a scroll by default.
    internal static string HumanPointerName(HostRoute action)
    {
        if (action == HostRoute.HumanMove) return "move";
        if (action == HostRoute.HumanClick) return "click";
        if (action == HostRoute.HumanScroll) return "scroll";
        return null;
    }

    // Pipe worker. Runs one command on `target` and returns the pipe reply.
    // `line` is passed on untouched: this request is never restamped.
    internal static string Run(IHostCommandTarget target, HostModeDecision decision, string line)
    {
        HostRoute route = Select(decision);
        if (route == HostRoute.Refused) return decision.ToJson();
        // One input action at a time. It is admitted or refused here, before
        // anything is shown or read; a refusal is never queued for later.
        bool input = decision.IsInputTool;
        if (input)
        {
            string lease = PipJson.String(PipJson.Parse(line), "lease", "");
            string refused = target.BeginInput(lease);
            if (refused != null) return refused;
        }
        try
        {
            return RunAdmitted(target, decision, line, route, input);
        }
        catch
        {
            // An exception must not leave the lane held.
            if (input) target.EndInput(null);
            throw;
        }
    }

    private static string RunAdmitted(IHostCommandTarget target, HostModeDecision decision, string line, HostRoute route, bool input)
    {
        if (input) target.ShowMode(decision.Mode);
        Dictionary<string, object> request = PipJson.Parse(line);
        string reply = RunRouted(target, route, request, line, decision.Command);
        return input ? target.EndInput(reply) : reply;
    }

    private static string RunRouted(IHostCommandTarget target, HostRoute route, Dictionary<string, object> request, string line, string command)
    {
        switch (route)
        {
            case HostRoute.Status:
                return target.Status();
            case HostRoute.Observe:
                return target.Observe(line);
            case HostRoute.Deferred:
            case HostRoute.FastMove:
            case HostRoute.FastClick:
            case HostRoute.FastScroll:
            case HostRoute.FastKey:
                return target.Defer(line);
            case HostRoute.FastDrag:
            case HostRoute.HumanDrag:
                return target.Drag(request);
            case HostRoute.HumanType:
                return target.HumanType(request);
            case HostRoute.HumanKey:
                return target.HumanKey(request);
            case HostRoute.FastType:
                return target.FastType(request);
            case HostRoute.HumanMove:
            case HostRoute.HumanClick:
            case HostRoute.HumanScroll:
                return target.HumanPointer(route, request);
        }
        return PipJson.Fail("unknown_cmd", command);
    }
}

// The body of a status reply. Pure, so the cursor rule is testable: the reply
// reports exactly what was observed, null when the child cursor could not be
// read or is hidden.
internal static class HostStatus
{
    internal static object InputHealthFromHelperReply(string reply)
    {
        Dictionary<string, object> result = HelperResult(reply);
        object value;
        return result != null && result.TryGetValue("inputHealth", out value) ? value as Dictionary<string, object> : null;
    }

    // The pointer a status reply reports for one helper "cursor" observation.
    // Null unless the reply is ok and says the cursor is visible with x and y.
    internal static object CursorFromHelperReply(string reply)
    {
        Dictionary<string, object> result = HelperResult(reply);
        if (result == null || !IsTrue(result, "visible") || !result.ContainsKey("x") || !result.ContainsKey("y")) return null;
        try
        {
            return Point(Convert.ToInt32(result["x"]), Convert.ToInt32(result["y"]));
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Dictionary<string, object> HelperResult(string reply)
    {
        if (reply == null) return null;
        Dictionary<string, object> parsed;
        try
        {
            parsed = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(reply) as Dictionary<string, object>;
        }
        catch (Exception)
        {
            return null;
        }
        if (parsed == null || !IsTrue(parsed, "ok")) return null;
        return parsed.ContainsKey("result") ? parsed["result"] as Dictionary<string, object> : null;
    }

    internal static Dictionary<string, object> Info(bool connected, int width, int height, int desktopWidth, int desktopHeight, bool armed, string lease, object cursor, string connectionReason)
    {
        Dictionary<string, object> info = new Dictionary<string, object>();
        info["running"] = true;
        info["connected"] = connected;
        info["width"] = width;
        info["height"] = height;
        info["desktopWidth"] = desktopWidth;
        info["desktopHeight"] = desktopHeight;
        info["armed"] = armed;
        info["lease"] = lease;
        info["input"] = "IMsRdpInputSink";
        info["keyboardInput"] = "child SendInput";
        info["reason"] = connected ? null : connectionReason;
        // Kept for compatibility. There is no global input mode any more: mode
        // is chosen per action and sent with every input call.
        info["humanInput"] = false;
        info["modeModel"] = "per-action";
        info["humanMode"] = "supported";
        info["cursor"] = cursor;
        return info;
    }

    internal static bool IsTrue(Dictionary<string, object> map, string key)
    {
        object value;
        if (map == null || !map.TryGetValue(key, out value) || value == null) return false;
        if (value is bool) return (bool)value;
        try
        {
            return Convert.ToString(value) == "true";
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Dictionary<string, object> Point(int x, int y)
    {
        Dictionary<string, object> point = new Dictionary<string, object>();
        point["x"] = x;
        point["y"] = y;
        return point;
    }
}

// The one rule that decides whether a linked child session is past its logon
// step. Pure, so qa/host-boundary-test.cs can table-test it without a session:
// an unreadable user name is unknown, never proof of a logon screen; an empty
// one is, unless a helper already runs inside that session.
// The host's own sign-in prompt for the child session.
//
// Why not the Windows logon UI inside the RDP view: it is a native credential
// control. UI Automation cannot read it, synthesized input is not a reliable
// way to fill it, and a password should never travel through the agent's tool
// calls at all. So the person types it here, in a normal WinForms window, and
// the host hands it straight to the RDP client's ClearTextPassword.
//
// The value is not stored: the text box is cleared before the dialog closes,
// the callback receives the string once, and PipForm drops it as soon as the
// client has copied it. Nothing is logged.
internal sealed class AuthPopup : Form
{
    private readonly TextBox input;
    private readonly Label error;
    private readonly Action<string> accepted;
    private readonly Action declined;
    private bool decided;

    internal AuthPopup(string user, string problem, Action<string> accepted, Action declined)
    {
        this.accepted = accepted;
        this.declined = declined;

        Text = "登录子会话";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.CenterParent;
        TopMost = true;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(24, 24, 27);
        ClientSize = new Size(384, 216);
        KeyPreview = true;

        Label title = new Label();
        title.Text = "登录子会话";
        title.Font = new Font("Segoe UI", 11F, FontStyle.Bold);
        title.ForeColor = Color.FromArgb(240, 240, 240);
        title.SetBounds(20, 16, 344, 26);

        Label who = new Label();
        who.Text = "Windows 账户 " + user;
        who.ForeColor = Color.FromArgb(165, 165, 172);
        who.SetBounds(20, 44, 344, 20);

        Label hint = new Label();
        hint.Text = "密码只用于本机子会话登录，不保存。";
        hint.ForeColor = Color.FromArgb(128, 128, 136);
        hint.SetBounds(20, 64, 344, 20);

        input = new TextBox();
        input.UseSystemPasswordChar = true;
        input.AccessibleName = "Windows password";
        input.AccessibleDescription = "Used once for this child session sign-in. Cleared when the dialog closes and never stored.";
        input.BorderStyle = BorderStyle.FixedSingle;
        input.BackColor = Color.FromArgb(38, 38, 43);
        input.ForeColor = Color.White;
        input.Font = new Font("Segoe UI", 11F);
        input.SetBounds(20, 92, 344, 28);

        error = new Label();
        error.Text = problem == null ? "" : problem;
        error.ForeColor = Color.FromArgb(240, 112, 102);
        error.SetBounds(20, 126, 344, 20);

        Button cancel = new Button();
        cancel.Text = "取消";
        cancel.FlatStyle = FlatStyle.Flat;
        cancel.FlatAppearance.BorderColor = Color.FromArgb(72, 72, 80);
        cancel.BackColor = Color.FromArgb(40, 40, 45);
        cancel.ForeColor = Color.FromArgb(224, 224, 228);
        cancel.SetBounds(196, 158, 80, 34);
        cancel.Click += OnCancel;

        Button submit = new Button();
        submit.Text = "登录";
        submit.FlatStyle = FlatStyle.Flat;
        submit.FlatAppearance.BorderSize = 0;
        submit.BackColor = Color.FromArgb(58, 110, 210);
        submit.ForeColor = Color.White;
        submit.SetBounds(284, 158, 80, 34);
        submit.Click += OnSubmit;

        Controls.Add(title);
        Controls.Add(who);
        Controls.Add(hint);
        Controls.Add(input);
        Controls.Add(error);
        Controls.Add(cancel);
        Controls.Add(submit);

        // The window has no title bar, so its body drags it.
        MouseDown += OnDrag;
        title.MouseDown += OnDrag;
        who.MouseDown += OnDrag;
        hint.MouseDown += OnDrag;
        error.MouseDown += OnDrag;

        Shown += delegate
        {
            Activate();
            input.Focus();
        };
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        ControlPaint.DrawBorder(e.Graphics, ClientRectangle, Color.FromArgb(66, 66, 74), ButtonBorderStyle.Solid);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            OnCancel(this, EventArgs.Empty);
            return true;
        }
        if (keyData == Keys.Enter)
        {
            OnSubmit(this, EventArgs.Empty);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void OnSubmit(object sender, EventArgs e)
    {
        string value = input.Text;
        if (value.Length == 0)
        {
            error.Text = "请输入密码。";
            input.Focus();
            return;
        }
        input.Text = "";
        decided = true;
        Close();
        accepted(value);
    }

    private void OnCancel(object sender, EventArgs e)
    {
        input.Text = "";
        decided = true;
        Close();
        declined();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Any close that did not come from one of the two buttons is a
        // cancellation, so the host never waits on a dialog that is gone.
        if (!decided)
        {
            decided = true;
            input.Text = "";
            declined();
        }
        base.OnFormClosing(e);
    }

    private void OnDrag(object sender, MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        ReleaseCapture();
        SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();
}
