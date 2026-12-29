using System;
using System.IO;
using System.Text;
using System.Diagnostics;
using System.ComponentModel;
using System.Collections.Generic;

namespace SleepLights
{
    internal static class Log
    {
        public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"FifineSleepLights");
        public static readonly string FileName = Path.Combine(Folder,"events.log");
        public static void Note(string line)
        {
            try {
                Directory.CreateDirectory(Folder);
                if (File.Exists(FileName) && new FileInfo(FileName).Length>131072) {
                    File.Copy(FileName,FileName+".old",true);
                    File.WriteAllText(FileName,"");
                }
                File.AppendAllText(FileName,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")+"  "+line+Environment.NewLine,Encoding.UTF8);
            } catch (IOException) {} catch (UnauthorizedAccessException) {}
        }
    }

    // Only the session's fully off display counts. Dimming is not a request to change lights.
    internal sealed class SleepState
    {
        public bool Asleep, DisplayOff, Testing, FollowDisplay, Paused;
        public bool Dark { get { return Testing || (!Paused && (Asleep || (FollowDisplay && DisplayOff))); } }
        public string Observe(int code, int value)
        {
            switch(code) {
                case 4: Asleep=true; return "suspend";
                case 7: Asleep=false; DisplayOff=false; return "interactive resume";
                case 18: Asleep=false; return "automatic resume";
                case 0x8013:
                    if (value==0) { DisplayOff=true; return "display off"; }
                    if (value==1) { DisplayOff=false; Asleep=false; return "display on"; }
                    break;
            }
            return null;
        }
    }

    internal sealed class Lights
    {
        public string Status = "Ожидание";
        public string Hardware = "Проверка устройств…";
        public bool MicEnabled=true, ArmEnabled=true;
        public bool Retry;
        public int MicCount,ArmCount;
        public readonly Slot Mic, Arm;
        public readonly RgbNight Rgb = new RgbNight();
        public Lights() {
            Mic = new Slot("AM8 Pro",true);
            Arm = new Slot("BM38",false);
        }
        public void Scan()
        {
            var all=Hid.List();
            var m=all.FindAll(e=>e.Mic);
            var a=all.FindAll(e=>e.Arm);
            Mic.Device=m.Count==1 ? m[0] : null;
            Arm.Device=a.Count==1 ? a[0] : null;
            Hardware="AM8 Pro "+Found(m.Count)+"   ·   BM38 "+Found(a.Count);
        }
        static string Found(int n) { return n==1?"✓":(n==0?"—":"(несколько)"); }
        public void Apply(bool dark)
        {
            Scan();
            bool micOk=Mic.Change(dark && MicEnabled);
            bool armOk=Arm.Change(dark && ArmEnabled);
            MicCount=Mic.Writes; ArmCount=Arm.Writes;
            bool rgbOk=Rgb.Apply(dark);
            Retry=!micOk || !armOk || !rgbOk;
            Status = Retry ? "Проверь подключение устройств" : (dark ? "Ночной режим" : "Ожидание сна");
            Log.Note(Hardware+" / "+Status);
        }
    }

    // Save a restore marker before each OFF command. Recovery is scoped to the same USB interface.
    internal sealed class Slot
    {
        public Endpoint Device;
        public int Writes;
        public readonly string Name;
        readonly string file;
        readonly bool mic;
        bool attempted;
        public Slot(string name,bool microphone)
        {
            Name=name; mic=microphone;
            file=Path.Combine(Log.Folder,mic?"mic.pending":"stand.pending");
        }
        public static string Key(Endpoint endpoint)
        {
            using(var h=System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(endpoint.Path.ToUpperInvariant())));
        }
        public bool Pending { get {return File.Exists(file);} }
        public bool Change(bool dark)
        {
            try {
                bool pending=Pending;
                if(!dark) attempted=false;
                if(!dark && !pending) return true;
                if(Device==null) { attempted=false;return !pending; }
                if(pending && File.ReadAllText(file)!=Key(Device)) {
                    Log.Note(Name+" different interface, restoration skipped");
                    return false;
                }
                if(dark && attempted) return true;
                if(dark && mic && !pending) {
                    bool? before=Hid.QueryMic(Device);
                    if(!before.HasValue) {
                        Log.Note("AM8 Pro state unknown, skipped");
                        return false;
                    }
                    if(!before.Value) {
                        Log.Note("AM8 Pro already off, leave unchanged");
                        attempted=true;
                        return true;
                    }
                }
                if(dark && !pending) {
                    Directory.CreateDirectory(Log.Folder);
                    File.WriteAllText(file,Key(Device));
                }
                Hid.Write(Device,!dark);
                Writes++;
                Log.Note(Name+" RGB "+(dark?"OFF":"ON")+" write OK");
                if(mic) {
                    System.Threading.Thread.Sleep(35);
                    bool? actual=Hid.QueryMic(Device);
                    Log.Note("AM8 Pro readback "+(actual.HasValue?(actual.Value?"ON":"OFF"):"unavailable"));
                    if(actual!=!dark) return false;
                }
                if(!dark) File.Delete(file);
                attempted=dark;
                return true;
            } catch(Win32Exception ex) { Log.Note(Name+" error "+ex.NativeErrorCode); }
              catch(Exception ex) { Log.Note(Name+" error "+ex.GetType().Name); }
            return false;
        }
    }

    internal static class Test
    {
        static void Check(bool success,string label)
        {
            if(!success) throw new InvalidOperationException("Failed: "+label);
        }
        public static int Run()
        {
            var sensor=new SleepState {FollowDisplay=true};
            Check(!sensor.Dark,"initial");
            sensor.Observe(0x8013,2); Check(!sensor.Dark,"dim");
            sensor.Observe(0x8013,0); Check(sensor.Dark,"screen off");
            sensor.Observe(4,0); sensor.Observe(18,0);Check(sensor.Dark,"background wake");
            sensor.Observe(0x8013,1);Check(!sensor.Dark,"screen on");
            sensor.FollowDisplay=false; sensor.Observe(0x8013,0);Check(!sensor.Dark,"sleep only");
            sensor.Observe(4,0); Check(sensor.Dark,"sleep");
            sensor.Observe(7,0); Check(!sensor.Dark,"wake");
            sensor.Paused=true;sensor.Observe(4,0);Check(!sensor.Dark,"pause");
            sensor.Testing=true; Check(sensor.Dark,"manual");
            var mic=new Endpoint{Vid=0x3142,Pid=0x01a8,Usage=0x55aa,Page=0xff00,Input=257,Output=257,Path="device&mi_04"};
            var arm=new Endpoint{Vid=0x3142,Pid=0x0038,Usage=1,Page=0xff,Output=65,Path="device&mi_00"};
            var f=Hid.SwitchReport(mic,false);
            Check(f.Length==257&&f[0]==0&&f[5]==17&&f[6]==0&&f[7]==22,"AM8 off");
            f=Hid.SwitchReport(arm,true);
            Check(f.Length==65&&f[6]==1&&f[64]==0,"BM38 on");
            arm.Page=12; Check(!arm.Arm,"consumer control denied");
            bool denied=false;
            try { Hid.SwitchReport(arm,false); } catch(InvalidOperationException) {denied=true;}
            Check(denied,"reject report");
            mic.Output=256; Check(!mic.Mic,"wrong length");
            Check(!Hid.ParseMic(new byte[3]).HasValue,"truncated reply");
            var bytes=new byte[257]; bytes[1]=165;bytes[2]=90;bytes[3]=254;bytes[4]=114;bytes[119]=22;
            Check(Hid.ParseMic(bytes)==false,"off reply");
            bytes[118]=1; Check(Hid.ParseMic(bytes)==true,"on reply");
            bytes[118]=2; Check(!Hid.ParseMic(bytes).HasValue,"malformed reply");
            Log.Note("PASS: state, HID bounds, unrelated interfaces and readback");
            return 0;
        }
        public static int Physical()
        {
            var lights=new Lights();
            lights.Rgb.Enabled=false; // Hardware CLI test is scoped to the FIFINE pair.
            lights.Scan();
            if(lights.Mic.Device==null || lights.Arm.Device==null || lights.Mic.Pending || lights.Arm.Pending) return 4;
            bool ok=false;
            try {
                lights.Apply(true);
                System.Threading.Thread.Sleep(6000);
                ok=!lights.Retry && Hid.QueryMic(lights.Mic.Device)==false;
            } finally { lights.Apply(false); }
            bool valid=ok && !lights.Retry && lights.MicCount==2 && lights.ArmCount==2 && Hid.QueryMic(lights.Mic.Device)==true;
            Log.Note("Device test: "+valid+" (arm write only)");
            return valid?0:5;
        }
    }
}
