using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace SleepLights
{
    // OpenRGB SDK protocol v3. Only talk to the local SDK. No USB scans or saved profiles.
    internal sealed class RgbLink : IDisposable
    {
        readonly TcpClient client = new TcpClient(AddressFamily.InterNetwork);
        readonly NetworkStream stream;
        readonly Stopwatch elapsed = Stopwatch.StartNew();
        const int MaxBlock=2*1024*1024;
        internal RgbLink(int port)
        {
            try {
                client.NoDelay=true;
                var task=client.ConnectAsync(IPAddress.Loopback,port);
                if(!task.Wait(220)) throw new TimeoutException();
                stream=client.GetStream();
                stream.ReadTimeout=240;stream.WriteTimeout=240;
                int version=Number(Ask(0,40,BitConverter.GetBytes(3)));
                if(version<3) throw new NotSupportedException("OpenRGB protocol <3");
                Send(0,50,Encoding.ASCII.GetBytes("FIFINE Sleep Lights\0"));
            } catch {client.Close();throw;}
        }
        static int Number(byte[] value)
        {
            if(value.Length!=4) throw new InvalidDataException();
            return BitConverter.ToInt32(value,0);
        }
        void Send(int id,int kind,byte[] data)
        {
            if(elapsed.ElapsedMilliseconds>1150) throw new TimeoutException();
            using(var buf=new MemoryStream())
            using(var w=new BinaryWriter(buf)) {
                w.Write(0x4247524f); w.Write(id); w.Write(kind); w.Write(data.Length); w.Write(data);
                stream.Write(buf.GetBuffer(),0,(int)buf.Length);
            }
        }
        byte[] Read(int size)
        {
            if(size<0||size>MaxBlock) throw new InvalidDataException();
            var data=new byte[size];
            for(int offset=0;offset<size;) {
                if(elapsed.ElapsedMilliseconds>1150) throw new TimeoutException();
                int n=stream.Read(data,offset,size-offset);
                if(n==0) throw new EndOfStreamException();
                offset+=n;
            }
            return data;
        }
        byte[] Ask(int id,int kind,byte[] data)
        {
            Send(id,kind,data);
            var head=Read(16);
            if(BitConverter.ToInt32(head,0)!=0x4247524f || BitConverter.ToInt32(head,4)!=id ||
               BitConverter.ToInt32(head,8)!=kind) throw new InvalidDataException("Unexpected reply or device change");
            return Read(BitConverter.ToInt32(head,12));
        }
        public RgbDevice Get(int id)
        {
            return RgbDevice.Decode(id,Ask(id,1,BitConverter.GetBytes(3)));
        }
        public List<RgbDevice> Devices()
        {
            int count=Number(Ask(0,0,new byte[0]));
            if(count<0||count>64) throw new InvalidDataException();
            var all=new List<RgbDevice>();
            for(int i=0;i<count;i++) all.Add(Get(i));
            return all;
        }
        public void SetMode(int id,int index,byte[] mode)
        {
            var bytes=new byte[8+mode.Length];
            BitConverter.GetBytes(bytes.Length).CopyTo(bytes,0);
            BitConverter.GetBytes(index).CopyTo(bytes,4);
            mode.CopyTo(bytes,8);
            Send(id,1101,bytes);
        }
        public void Colors(int id,byte[] colors)
        {
            var bytes=new byte[6+colors.Length];
            BitConverter.GetBytes(bytes.Length).CopyTo(bytes,0);
            BitConverter.GetBytes((ushort)(colors.Length/4)).CopyTo(bytes,4);
            colors.CopyTo(bytes,6);
            Send(id,1050,bytes);
        }
        public void Dispose(){client.Close();}
    }

    internal sealed class RgbDevice
    {
        public int Index, Active, Type;
        public string Key;
        public byte[] Colors;
        public readonly List<RgbMode> Modes=new List<RgbMode>();
        public RgbMode Current { get {return Modes[Active];} }
        static byte[] Grab(BinaryReader r,int n)
        {
            if(n<0||n>r.BaseStream.Length-r.BaseStream.Position) throw new InvalidDataException();
            return r.ReadBytes(n);
        }
        static string Text(BinaryReader r)
        {
            int length=r.ReadUInt16();
            if(length==0) return "";
            byte[] data=Grab(r,length);
            if(data[length-1]!=0) throw new InvalidDataException();
            return Encoding.UTF8.GetString(data,0,length-1);
        }
        public static RgbDevice Decode(int index,byte[] data)
        {
            var d=new RgbDevice {Index=index};
            using(var s=new MemoryStream(data))
            using(var r=new BinaryReader(s)) {
                if(r.ReadInt32()!=data.Length) throw new InvalidDataException("Invalid controller length");
                d.Type=r.ReadInt32();
                var identity=new StringBuilder(d.Type.ToString());
                for(int i=0;i<6;i++)identity.Append('\0').Append(Text(r));
                int total=r.ReadUInt16();d.Active=r.ReadInt32();
                if(total>512) throw new InvalidDataException();
                for(int i=0;i<total;i++) {
                    int start=(int)s.Position;
                    var m=new RgbMode {Name=Text(r)};
                    identity.Append('\0').Append(m.Name);
                    m.Offset=(int)s.Position-start;
                    Grab(r,12*4);Grab(r,4*r.ReadUInt16());
                    int size=(int)s.Position-start;
                    m.Raw=new byte[size];Buffer.BlockCopy(data,start,m.Raw,0,size);
                    d.Modes.Add(m);
                }
                int zones=r.ReadUInt16();
                for(int i=0;i<zones;i++) {Text(r);Grab(r,16);Grab(r,r.ReadUInt16());}
                int leds=r.ReadUInt16();
                for(int i=0;i<leds;i++) {Text(r);Grab(r,4);}
                d.Colors=Grab(r,4*r.ReadUInt16());
                if(s.Position!=s.Length) throw new InvalidDataException("Not a v3 description");
                identity.Append('\0').Append(d.Colors.Length);
                using(var hash=System.Security.Cryptography.SHA256.Create())
                    d.Key=Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(identity.ToString())));
            }
            return d;
        }
        public bool Valid {get{return Active>=0 && Active<Modes.Count;}}
        public int Find(string name){return Modes.FindIndex(m=>String.Equals(m.Name,name,StringComparison.OrdinalIgnoreCase));}
        public static bool Black(byte[] data)
        {
            if(data.Length==0)return false;
            for(int i=0;i<data.Length;i++) if(i%4!=3 && data[i]!=0)return false;
            return true;
        }
    }

    internal sealed class RgbMode
    {
        public string Name;
        public byte[] Raw;
        public int Offset;
        public int Field(int n){return BitConverter.ToInt32(Raw,Offset+4*n);}
        public bool PerLed {get {return Field(11)==1 || Name.Equals("Direct",StringComparison.OrdinalIgnoreCase);}}
        public bool Dimmable {get {return (Field(1)&16)!=0 && Field(4)==0 && Field(5)>0;}}
    }

    internal sealed class RgbNight
    {
        readonly Dictionary<string,RgbDevice> saved=new Dictionary<string,RgbDevice>();
        readonly int port;
        readonly bool requireProcess;
        public bool Enabled=true;
        public int Pending { get {return saved.Count;} }
        public string Display="OpenRGB · ожидание";
        string result;
        public RgbNight() : this(6742,true) {}
        internal RgbNight(int testPort,bool checkProcess){port=testPort;requireProcess=checkProcess;}
        static bool Running()
        {
            var processes=Process.GetProcessesByName("OpenRGB");
            foreach(var p in processes)p.Dispose();
            return processes.Length>0;
        }
        public void Detect()
        {
            if(Pending!=0) return;
            if(!Enabled) {result=null; Display="OpenRGB · выключено";}
            else if(requireProcess && !Running()) {result=null; Display="OpenRGB · не запущен";}
            else Display=result ?? "OpenRGB · готов к проверке";
        }
        static bool IsDark(RgbDevice current)
        {
            if(!current.Valid)return false;
            var mode=current.Current;
            return current.Find("Off")==current.Active ||
                   (mode.Dimmable && mode.Field(9)==0) ||
                   (mode.PerLed && RgbDevice.Black(current.Colors));
        }
        bool Darken(RgbLink api,RgbDevice d)
        {
            if(!d.Valid)return false;
            if(IsDark(d))return true;
            int off=d.Find("Off"),direct=d.Find("Direct");
            var mode=d.Current;
            if(off>=0) {
                saved[d.Key]=d;
                api.SetMode(d.Index,off,d.Modes[off].Raw);
            } else if(mode.Dimmable) {
                byte[] dim=(byte[])mode.Raw.Clone();
                Array.Clear(dim,mode.Offset+9*4,4);
                saved[d.Key]=d;
                api.SetMode(d.Index,d.Active,dim);
            } else if((mode.PerLed || direct>=0) && d.Colors.Length>0) {
                saved[d.Key]=d;
                if(!mode.PerLed) api.SetMode(d.Index,direct,d.Modes[direct].Raw);
                api.Colors(d.Index,new byte[d.Colors.Length]);
            } else return false;
            var check=api.Get(d.Index);
            return check.Key==d.Key && IsDark(check);
        }
        bool Restore(RgbLink api,RgbDevice now,RgbDevice d)
        {
            if(!now.Valid || now.Key!=d.Key) return false;
            if(!IsDark(now) && now.Active!=d.Active && now.Active!=now.Find("Direct")) {
                // A manual or vendor profile change takes precedence.
                saved.Remove(now.Key);Log.Note("OpenRGB changed externally, skipped");return true;
            }
            // Return the previous pixel buffer before leaving a temporary Direct mode.
            if(!d.Current.PerLed && now.Active!=d.Active && now.Active==now.Find("Direct") && d.Colors.Length>0)
                api.Colors(now.Index,d.Colors);
            api.SetMode(now.Index,d.Active,d.Current.Raw);
            if(d.Current.PerLed && d.Colors.Length>0) api.Colors(now.Index,d.Colors);
            var check=api.Get(now.Index);
            if(check.Key!=d.Key||check.Active!=d.Active)return false;
            if(d.Current.Dimmable && check.Current.Field(9)!=d.Current.Field(9))return false;
            if(d.Current.PerLed && !System.Linq.Enumerable.SequenceEqual(d.Colors,check.Colors))return false;
            saved.Remove(now.Key);return true;
        }
        public bool Apply(bool wantDark)
        {
            bool dark=wantDark && Enabled;
            if(!dark && Pending==0) {Detect();return true;}
            try {
                if(requireProcess && !Running()){
                    Display=Pending==0?"OpenRGB · не запущен":"OpenRGB · ожидание возврата";
                    return Pending==0;
                }
                using(var api=new RgbLink(port)) {
                    var all=api.Devices();
                    int verified=0, failed=0;
                    foreach(var d in all) {
                        if(all.FindAll(x=>x.Key==d.Key).Count!=1) continue;
                        RgbDevice old;
                        bool tracked=saved.TryGetValue(d.Key,out old);
                        if(dark) {
                            if(tracked ? IsDark(d) : Darken(api,d))verified++;
                            else if(saved.ContainsKey(d.Key))failed++;
                        } else if(tracked && Restore(api,d,old)) verified++;
                    }
                    Display=dark ? "OpenRGB · погашено "+verified+" из "+all.Count :
                        (Pending==0?"OpenRGB · возвращено "+verified:"OpenRGB · не возвращено "+Pending);
                    result=Display;
                    Log.Note(Display);
                    return dark ? failed==0 : Pending==0;
                }
            } catch(Exception e) {
                result=Display="OpenRGB · проверь SDK Server";
                Log.Note("OpenRGB "+e.GetType().Name);
                return false;
            }
        }
    }
}
