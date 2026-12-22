using System;
using System.IO;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using QF;

namespace QF.Viewer {
    internal sealed class ViewerDay {
        public readonly ReplayRecording Recording = new ReplayRecording();
        public ReplayPhase[] Phases;
        public int[] Ends;
        public string[] RackTypes;
        public double[] AisleEnds;
        public string[] Zones;
        public int[] Levels;
        public Dictionary<int, string[]> Cells;
        public Dictionary<int, Tray[]> RackTrays;
        public Dictionary<int, ReplayVisit[]> PicksByTray, RefillByTray, InstallByTray;
        public Dictionary<int, ReplayVisit[]> OrderVisits;
        public Dictionary<int, Demand> Orders;
        public string Date;
        byte[] opening,nextOpening;
        public bool HasNight { get { return nextOpening!=null; } }

        static Dictionary<int, ReplayVisit[]> ByTray(ReplayPhase phase) {
            return phase.Visits.GroupBy(v => v.Tray).ToDictionary(g => g.Key, g => g.OrderBy(v => v.Transfer).ToArray());
        }
        public static ViewerDay Load(string root, int day, string date,bool charging,bool twoStations,bool dedicated,int pickers) {
            var result = new ViewerDay { Date = date };
            string dir = Path.Combine(root, "day_" + day.ToString("D3"));
            string geometry = dedicated?root:dir;
            if(dedicated && File.Exists(Path.Combine(dir,"night.csv")))
                result.nextOpening=File.ReadAllBytes(Path.Combine(root,"day_"+(day+1).ToString("D3"),"opening.bin"));
            string temp = Path.Combine(Path.GetTempPath(), "qf-view-" + Guid.NewGuid().ToString("N"));
            try {
                Replay.Run(dir, temp, pickers, 6, 2, 30, .2, 4, true, 2, dedicated, result.Recording,charging,twoStations,dedicated?geometry:null,result.nextOpening);
            } finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
            var rec = result.Recording;
            if(dedicated) {
                var expected=File.ReadLines(Path.Combine(root,"best_daily.csv")).Skip(day+1).First().Split(',').Select(long.Parse).ToArray();
                var actual=new long[]{day,rec.BusyTicks,rec.Complete,rec.Late5,rec.LateDeadline};
                if(!actual.SequenceEqual(expected))
                    throw new InvalidDataException("Daily replay mismatch: "+string.Join(",",actual)+" vs "+string.Join(",",expected));
                result.opening=rec.Model.OpeningCells;
            }
            result.AisleEnds=rec.Model.RowEnds??Enumerable.Repeat(43.968,8).ToArray();
            result.Zones=rec.Model.Racks.GroupBy(r=>r.Row).OrderBy(g=>g.Key).Select(g=>g.First().Zone).ToArray();
            result.Phases = new[] {rec.Initial, rec.Day, rec.Refill};
            result.Ends = result.Phases.Select(p => p.Visits.Select(v => Math.Max(v.Reset,v.Return)).DefaultIfEmpty(0).Max()).ToArray();
            result.Ends[1] = Math.Max(8*3600*5, Math.Max(result.Ends[1],rec.Packing.Values.Select(p=>p.End).DefaultIfEmpty(0).Max()));
            if(charging) for(int i=0;i<result.Ends.Length;i++)
                if(result.Phases[i].Battery!=null && !(i==2 && result.HasNight)) result.Ends[i]=Math.Max(result.Ends[i],result.Phases[i].Battery.FullAt);
            result.RackTypes = File.ReadLines(Path.Combine(geometry,"racks.csv")).Skip(1).Select(l=>l.Split(',')[5]).ToArray();
            result.Levels = new int[rec.Model.Trays.Length];
            foreach(var line in File.ReadLines(Path.Combine(geometry,"trays.csv")).Skip(1)) {
                var p=line.Split(','); result.Levels[int.Parse(p[0])]=int.Parse(p[2])+1;
            }
            result.Cells=File.ReadLines(Path.Combine(root,"cells.csv")).Skip(1).Select(l=>l.Split(','))
                .GroupBy(p=>int.Parse(p[0])).ToDictionary(g=>g.Key,g=>g.OrderBy(p=>int.Parse(p[1])).Select(p=>p[2]).ToArray());
            result.RackTrays=rec.Model.Trays.GroupBy(t=>t.Rack).ToDictionary(g=>g.Key,g=>g.OrderBy(t=>result.Levels[t.Id]).ToArray());
            result.InstallByTray=ByTray(rec.Initial); result.PicksByTray=ByTray(rec.Day); result.RefillByTray=ByTray(rec.Refill);
            result.OrderVisits=rec.Day.Visits.GroupBy(v=>v.Order).ToDictionary(g=>g.Key,g=>g.OrderBy(v=>v.Transfer).ToArray());
            result.Orders=rec.Model.Orders.ToDictionary(o=>o.Id);
            return result;
        }
        // A replenishment tray becomes available after the cabinet has reset at its shelf.
        public bool Present(int tray,int phase,double tick) {
            if(phase==0) return InstallByTray[tray][0].Reset<=tick;
            ReplayVisit[] visits;
            if(phase==1 || !RefillByTray.TryGetValue(tray,out visits)) return true;
            return !visits.Any(v=>v.Retrieve && v.Transfer<=tick) || visits.Any(v=>!v.Retrieve && v.Reset<=tick);
        }
        public bool HasCell(int tray,int cell,int phase,double tick) {
            if(!Present(tray,phase,tick)) return false;
            ReplayVisit[] visits;
            if(phase==2 && RefillByTray.TryGetValue(tray,out visits) && visits.Any(v=>!v.Retrieve && v.Reset<=tick))
                return nextOpening==null || (nextOpening[tray*2+cell/8] & (1<<(cell%8)))!=0;
            if(opening!=null && (opening[tray*2+cell/8] & (1<<(cell%8)))==0) return false;
            if(phase==0 || !PicksByTray.TryGetValue(tray,out visits)) return true;
            return !visits.Any(v=>(phase==2 || v.Transfer<=tick) && (v.First==cell || v.Second==cell));
        }
        public string OrderState(Demand o,double tick) {
            if(tick<o.Release) return "Not released";
            if(o.Missing>0) return "Items missing";
            var pack=Recording.Packing[o.Id];
            if(tick>=pack.End) return "Ready";
            if(tick>=pack.Start) return "Bagging";
            if(tick>=o.Last) return "Awaiting bagging";
            ReplayVisit[] visits;
            if(OrderVisits.TryGetValue(o.Id,out visits) && visits.Any(v=>v.Dispatch<=tick)) return "Picking";
            return "Awaiting dispatch";
        }
        public static string WallTime(double tick,int phase) {
            int t=(int)(tick/5)+(phase==1?10:18)*3600;
            return (t>=86400?"Next day ":"")+TimeSpan.FromSeconds(t%86400).ToString(@"hh\:mm\:ss",CultureInfo.InvariantCulture);
        }
    }
}
