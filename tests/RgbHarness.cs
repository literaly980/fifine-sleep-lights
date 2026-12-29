using System;
namespace SleepLights
{
    static class Log { public static void Note(string line) {Console.WriteLine(line);} }
    static class RgbHarness
    {
        static int Main(string[] args)
        {
            var night=new RgbNight(Int32.Parse(args[0]),false);
            if(args[1]=="reject") return !night.Apply(true) && night.Pending==0 ? 0 : 1;
            night.Enabled=false;
            if(!night.Apply(true)||night.Pending!=0)return 2;
            night.Enabled=true;
            if(!night.Apply(true)||night.Pending!=4||!night.Display.Contains("5 из 8"))return 3;
            if(!night.Apply(true)||night.Pending!=4)return 4;
            if(night.Apply(false)||night.Pending!=1)return 5; // Mouse temporarily disconnected.
            if(!night.Apply(false)||night.Pending!=0)return 6;
            if(!night.Apply(false)||night.Pending!=0)return 7;
            return 0;
        }
    }
}
