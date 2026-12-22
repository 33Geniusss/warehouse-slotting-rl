using System;
using System.Globalization;

namespace QF {
    public static class Entry {
        static string Option(string[] args,string name,string fallback) {
            int i=Array.IndexOf(args,name);
            if(i>=0 && i+1<args.Length) return args[i+1];
            if(fallback==null) throw new ArgumentException("Missing "+name);
            return fallback;
        }
        public static void Execute(string[] args) {
            if(Array.IndexOf(args,"--check")>=0) { Checks.Run(); return; }
            var culture=CultureInfo.InvariantCulture;
            if(Array.IndexOf(args,"--interrack-times")>=0) {
                var model=new ModelInput(Option(args,"--input",null));
                var roads=new Roads(false,model.RowEnds,model.Bidirectional);
                foreach(var a in model.Racks) {
                    var times=Array.ConvertAll(model.Racks,b=>Clock.S(roads.Estimate(a,b)).ToString(culture));
                    Console.WriteLine(string.Join(",",times));
                }
                return;
            }
            if(Array.IndexOf(args,"--slot-times")>=0) {
                var model=new ModelInput(Option(args,"--input",null));
                var roads=new Roads(false,model.RowEnds,model.Bidirectional);
                Console.WriteLine("rack,roundtrip_s");
                foreach(var rack in model.Racks) {
                    int ticks=roads.FreeFlow(null,rack)+roads.FreeFlow(rack,null);
                    Console.WriteLine(rack.Id+","+Clock.S(ticks).ToString(culture));
                }
                return;
            }
            string policy=Option(args,"--policy","adaptive");
            if(policy!="adaptive" && policy!="dedicated") throw new ArgumentException("Unknown allocation policy: "+policy);
            if(Option(args,"--bins","1")!="1") throw new ArgumentException("Only one order per trip is supported");
            Replay.Run(Option(args,"--input",null),Option(args,"--out",null),
                int.Parse(Option(args,"--pick","12")),int.Parse(Option(args,"--supply","6")),
                int.Parse(Option(args,"--bag","2")),double.Parse(Option(args,"--promise","30"),culture),
                double.Parse(Option(args,"--latency","0.2"),culture),int.Parse(Option(args,"--stops","4")),policy=="adaptive",
                double.Parse(Option(args,"--vehicle-cost","2"),culture),Array.IndexOf(args,"--day-only")>=0,
                charging:Array.IndexOf(args,"--opportunity-charging")>=0);
        }
#if !UNITY_5_3_OR_NEWER
        public static int Main(string[] args) {
            try { Execute(args); return 0; }
            catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        }
#endif
    }
}
