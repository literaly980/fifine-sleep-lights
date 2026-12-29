using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using System.Reflection;
using System.Collections.Generic;
using Timer = System.Windows.Forms.Timer;
[assembly: AssemblyTitle("FIFINE Sleep Lights")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyProduct("FIFINE Sleep Lights")]

namespace SleepLights
{
    internal sealed class SleepWindow : Form
    {
        const string NameApp="FIFINE Sleep Lights";
        const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Settings=@"Software\FifineSleepLights";
        static readonly Guid DisplayGuid = new Guid("2b84c20e-ad23-4ddf-93db-05ffbd7efca5");
        [DllImport("user32.dll",SetLastError=true)]
        static extern IntPtr RegisterPowerSettingNotification(IntPtr window,ref Guid setting,int flags);
        [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(IntPtr handle);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterWindowMessage(string name);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool PostMessage(IntPtr handle, uint msg, IntPtr wp, IntPtr lp);
        static readonly uint ShowRequest=RegisterWindowMessage("FifineSleepLights.Show.1.D67B8CA0");
        readonly SleepState state = new SleepState();
        readonly Lights lights = new Lights();
        readonly Timer preview = new Timer { Interval=6000 };
        readonly Timer refresh = new Timer { Interval=1600 };
        readonly NotifyIcon tray = new NotifyIcon();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly ToolStripMenuItem title = new ToolStripMenuItem(), status = new ToolStripMenuItem(), check = new ToolStripMenuItem();
        readonly ToolStripMenuItem rgbStatus = new ToolStripMenuItem { Enabled=false };
        IntPtr notification;
        Icon icon;
        bool closing, started;
        int retries;

        static bool Get(string name,bool fallback)
        {
            using (var key=Registry.CurrentUser.OpenSubKey(Settings))
                return key==null?fallback:Convert.ToString(key.GetValue(name,fallback?1:0))=="1";
        }
        static void Set(string name,bool flag)
        {
            using (var key=Registry.CurrentUser.CreateSubKey(Settings)) key.SetValue(name,flag?1:0,RegistryValueKind.DWord);
        }
        public static string StartCommand {get {return "\""+Application.ExecutablePath+"\" --tray";}}
        public static bool Auto
        {
            get {
                using(var key=Registry.CurrentUser.OpenSubKey(RunKey))
                    return key!=null && String.Equals(Convert.ToString(key.GetValue("FifineSleepLights")), StartCommand, StringComparison.OrdinalIgnoreCase);
            }
            set {
                using(var key=Registry.CurrentUser.CreateSubKey(RunKey)) {
                    if(value) key.SetValue("FifineSleepLights",StartCommand);
                    else if(Auto) key.DeleteValue("FifineSleepLights",false);
                }
            }
        }
        static Icon Moon()
        {
            using(var bmp=new Bitmap(48,48))
            using(var g=Graphics.FromImage(bmp)) {
                g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillEllipse(Brushes.MidnightBlue,1,1,46,46);
                g.FillEllipse(Brushes.Gold,9,7,30,32);
                g.FillEllipse(Brushes.MidnightBlue,19,3,26,27);
                g.FillEllipse(Brushes.White,30,10,7,7);
                IntPtr handle=bmp.GetHicon();
                try { using (var source=Icon.FromHandle(handle)) return (Icon)source.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
        void Toggle(string text,string key,bool value,Action<bool> apply)
        {
            var item = new ToolStripMenuItem(text) { Checked=value, CheckOnClick=true };
            item.Click+=delegate {
                try {
                    if(key!=null) Set(key,item.Checked);
                    apply(item.Checked);
                    UpdateLights();
                } catch (Exception ex) {
                    item.Checked=!item.Checked;
                    Log.Note("Setting failed "+ex.GetType().Name);
                    tray.ShowBalloonTip(3000,NameApp,"Не удалось изменить настройку.",ToolTipIcon.Warning);
                }
            };
            menu.Items.Add(item);
        }
        public SleepWindow(bool quiet)
        {
            ShowInTaskbar=false;
            Text=NameApp;
            state.FollowDisplay=Get("Display",true);
            lights.MicEnabled=Get("Mic",true);
            lights.ArmEnabled=Get("Arm",true);
            lights.Rgb.Enabled=Get("OpenRGB",true);
            menu.Font=new Font("Segoe UI",11f);
            menu.Items.Add(title); menu.Items.Add(status); menu.Items.Add(rgbStatus);
            menu.Items.Add(new ToolStripSeparator());
            check.Click+=delegate {
                state.Testing=!state.Testing;
                if(state.Testing) preview.Start(); else preview.Stop();
                UpdateLights();
            };
            menu.Items.Add(check);
            Toggle("Гасить микрофон AM8 Pro","Mic",lights.MicEnabled,delegate(bool x){ lights.MicEnabled=x; });
            Toggle("Гасить стойку BM38","Arm",lights.ArmEnabled,delegate(bool x){ lights.ArmEnabled=x; });
            Toggle("Клавиатура, мышь и другие RGB (OpenRGB)","OpenRGB",lights.Rgb.Enabled,delegate(bool x){ lights.Rgb.Enabled=x; });
            Toggle("Также при выключении экрана","Display",state.FollowDisplay,delegate(bool x){ state.FollowDisplay=x; });
            Toggle("Запускать при входе в Windows",null,Auto,delegate(bool x){ Auto=x; });
            Toggle("Пауза до перезапуска",null,false,delegate(bool x){ state.Paused=x; });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Обновить список",null,delegate { UpdateLights(); });
            menu.Items.Add("Показать журнал",null,delegate {
                try { System.Diagnostics.Process.Start("notepad.exe", "\""+Log.FileName+"\""); }
                catch(Exception ex) {Log.Note("Log viewer "+ex.GetType().Name);}
            });
            menu.Items.Add("Как это работает",null,delegate {
                MessageBox.Show("Управление только RGB, без отключения звука и USB.\n\nAM8 Pro сохраняет исходное состояние. Свет выключится при сне и вернётся после пробуждения.\n\nBM38 получает команду выключения и включения. Если ты держишь стойку выключенной вручную, сними её галочку. Для проверки выбери тест на 6 секунд.\n\nДля клавиатуры, мыши и других совместимых устройств включите локальный SDK Server в OpenRGB на порту 6742. Выберите тест и проверьте свет. Результат виден в меню.\n\nЖурнал хранится в %LOCALAPPDATA%\\FifineSleepLights\\events.log.",NameApp,MessageBoxButtons.OK,MessageBoxIcon.Information);
            });
            menu.Items.Add("Выйти",null,delegate { Shutdown(); Application.ExitThread(); });
            menu.Opening+=delegate { lights.Scan(); lights.Rgb.Detect(); UpdateStatus(); };
            icon=Moon(); tray.Icon=icon; tray.ContextMenuStrip=menu;
            tray.MouseClick+=delegate(object sender,MouseEventArgs e) { if(e.Button==MouseButtons.Left) menu.Show(Cursor.Position); };
            preview.Tick+=delegate { preview.Stop(); state.Testing=false; Log.Note("Test complete"); UpdateLights(); };
            refresh.Tick+=delegate { refresh.Stop(); Apply(); };
            Guid display=DisplayGuid;
            notification=RegisterPowerSettingNotification(Handle,ref display,0);
            Log.Note("Start v1.1.0, display notifications="+(notification!=IntPtr.Zero)+", follow display="+state.FollowDisplay);
            started=true;
            UpdateLights();
            tray.Visible=true;
            if(!quiet) tray.ShowBalloonTip(4000,NameApp,lights.Hardware+"\nМеню и тест — нажми на луну в трее.",ToolTipIcon.Info);
        }
        void UpdateStatus()
        {
            title.Text=lights.Hardware;
            rgbStatus.Text=lights.Rgb.Display;
            status.Text=state.Testing ? "Тест подсветки" : state.Paused ? "На паузе" : lights.Status;
            if(notification==IntPtr.Zero) status.Text+=" · нет событий экрана";
            check.Enabled=state.Testing || (!state.Dark && !state.Paused && (lights.MicEnabled || lights.ArmEnabled || lights.Rgb.Enabled));
            check.Text=state.Testing ? "Завершить проверку" : "Проверка на 6 секунд";
            tray.Text=NameApp+" · "+status.Text.Substring(0,Math.Min(40,status.Text.Length));
        }
        void UpdateLights() { retries=0; refresh.Stop(); Apply(); }
        void Apply()
        {
            if(closing) return;
            lights.Apply(state.Dark);
            if(lights.Retry && retries++<2) refresh.Start();
            UpdateStatus();
        }
        protected override void WndProc(ref Message m)
        {
            if(started && !closing) {
                if(m.Msg==0x218) {
                    int code=m.WParam.ToInt32(),value=-1;
                    if(code==0x8013 && m.LParam!=IntPtr.Zero &&
                       (Guid)Marshal.PtrToStructure(m.LParam,typeof(Guid))==DisplayGuid &&
                       Marshal.ReadInt32(m.LParam,16)==4)
                        value=Marshal.ReadInt32(m.LParam,20);
                    string change=state.Observe(code,value);
                    if(change!=null) {
                        Log.Note(change);
                        if(code==4){state.Testing=false;preview.Stop();}
                        UpdateLights();
                    }
                } else if(m.Msg==0x219 && m.WParam.ToInt32()==7) {
                    retries=0;refresh.Stop();refresh.Start();
                } else if(m.Msg==ShowRequest && ShowRequest!=0) {
                    menu.Show(Cursor.Position);
                } else if(m.Msg==0x16 && m.WParam!=IntPtr.Zero) {
                    Shutdown();
                }
            }
            base.WndProc(ref m);
        }
        void Shutdown()
        {
            if(closing) return;
            closing=true;
            refresh.Stop();preview.Stop();
            if(!state.Asleep) lights.Apply(false);
            if(notification!=IntPtr.Zero) UnregisterPowerSettingNotification(notification);
            tray.Visible=false;
            Log.Note("Exit");
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing && started) {
                Shutdown();
                tray.Dispose();menu.Dispose();icon.Dispose();refresh.Dispose();preview.Dispose();
                started=false;
            }
            base.Dispose(disposing);
        }
        [STAThread]
        static int Main(string[] args)
        {
            SetProcessDPIAware();
            string mode=args.Length==0?"":args[0];
            try {
                if(mode=="--self-test") return Test.Run();
                if(mode=="--probe") {
                    foreach(var ep in Hid.List()) Log.Note(ep.ToString());
                    return 0;
                }
                bool first;
                using(var single=new Mutex(true,@"Local\FifineSleepLights.v1",out first)) {
                    if(!first) {
                        if(mode=="" && ShowRequest!=0) PostMessage(new IntPtr(0xffff),ShowRequest,IntPtr.Zero,IntPtr.Zero);
                        return 2;
                    }
                    if(mode=="--test-lights") return Test.Physical();
                    if(mode=="--enable-startup") {Auto=true;return Auto?0:1;}
                    if(mode=="--disable-startup") {Auto=false;return Auto?1:0;}
                    if(mode=="--trial") {
                        Application.EnableVisualStyles();
                        using(var window=new SleepWindow(true)) {
                            var timer=new Timer{Interval=3000};
                            timer.Tick+=delegate {timer.Stop();Application.ExitThread();};
                            timer.Start();Application.Run();timer.Dispose();
                        }
                        return 0;
                    }
                    if(mode!="" && mode!="--tray") return 3;
                    Application.EnableVisualStyles();
                    using(var window=new SleepWindow(mode=="--tray")) Application.Run();
                }
                return 0;
            } catch(Exception ex) {
                Log.Note("Fatal: "+ex.GetType().Name+" "+ex.Message);
                return 1;
            }
        }
    }
}
