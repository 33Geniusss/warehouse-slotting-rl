using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using QF;

internal static class NightBatch {
    static int Main(string[] args) {
        string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"QFData");
        var expected=File.ReadAllLines(Path.Combine(root,"best_daily.csv")).Skip(1)
            .Select(line=>long.Parse(line.Split(',')[1])).ToArray();
        int days=args.Length>0?int.Parse(args[0]):364;
        int workers=args.Length>1?int.Parse(args[1]):4;
        string[] rows=new string[days];
        var dates=File.ReadAllLines(Path.Combine(root,"calendar.csv")).Skip(1).Select(x=>x.Split(',')[1]).ToArray();
        Parallel.For(0,days,new ParallelOptions{MaxDegreeOfParallelism=workers},day=>{
            var dir=Path.Combine(root,"day_"+day.ToString("D3"));
            var data=new ModelInput(dir,root);
            int lag=Clock.T(.2);
            var pick=new Fleet(12,false,null,data.RowEnds,true,true);
            int spill;
            try {
                new Allocator(data,data.Orders.ToDictionary(o=>o.Id),pick,lag,30,4,2).Dispatch(null);
                if(pick.Busy!=expected[day]) throw new InvalidDataException("Daytime cost mismatch "+day);
                spill=Math.Max(0,pick.Finish-Clock.T(8*3600));
            } finally {pick.Traffic.Close();}
            var next=File.ReadAllBytes(Path.Combine(root,"day_"+(day+1).ToString("D3"),"opening.bin"));
            var changes=Replay.LoadNight(data,Path.Combine(dir,"night.csv"),next);
            foreach(var rack in data.Racks) rack.Ready=0;
            var fleet=new Fleet(6,true,null,data.RowEnds,true,true);
            try {
                Replay.PairedRefill(data,fleet,spill,lag,new HashSet<int>(data.Trays.Select(t=>t.Id)),changes);
                if(fleet.Visits!=changes.Count*2) throw new InvalidDataException("Unpaired tray movements");
                foreach(var t in data.Trays) {
                    int actual=t.Occupied.Sum(c=>1<<c);
                    if(actual!=(next[2*t.Id]|(next[2*t.Id+1]<<8))) throw new InvalidDataException("Incorrect final cells");
                }
                int received=changes.Values.Sum(c=>Bits(c.Received)),expired=changes.Values.Sum(c=>Bits(c.Expired));
                rows[day]=string.Join(",",day,dates[day],dates[day+1],received,expired,changes.Count,
                    fleet.Trips,spill,fleet.Finish);
                if(day%25==0) Console.WriteLine("Finished day "+day);
            } finally {fleet.Traffic.Close();}
        });
        string csv=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,days==364?"nights.csv":"sample.csv");
        File.WriteAllLines(csv,new[]{"day,closing_date,receipt_date,received_units,expired_units,trays,trips,day_spill_ticks,finish_ticks"}.Concat(rows));
        return 0;
    }
    static int Bits(int n) { int k=0;for(;n!=0;n&=n-1)k++;return k; }
}
