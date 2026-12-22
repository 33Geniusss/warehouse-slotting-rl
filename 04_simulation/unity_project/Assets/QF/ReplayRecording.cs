using System;
using System.Collections.Generic;

namespace QF {
    public sealed class FleetBattery {
        public const string Scenario = "FAST_R99_two_way_six_charging";
        const int Delay = 30*5, Budget = 600*5;
        public readonly int Capacity, Rate;
        public int Minimum, Holds, FullAt;
        public long Credited;
        struct Trip { public int Start, End, AtStart; }
        readonly Trip[] last;
        readonly List<Trip>[] history;
        public FleetBattery(int count,bool inbound,bool record) {
            Capacity=(inbound?8*3600:90*60)*5;
            Rate=inbound?8:9;
            Minimum=Capacity;
            last=new Trip[count];
            if(record) history=new List<Trip>[count];
            for(int i=0;i<count;i++) {
                last[i].AtStart=Capacity;
                if(record) history[i]=new List<Trip>();
            }
        }
        int AtReturn(Trip trip) { return trip.AtStart-(trip.End-trip.Start); }
        double AtStation(Trip trip,double tick) {
            return Math.Min(Capacity,AtReturn(trip)+Math.Max(0,tick-trip.End-Delay)*Rate);
        }
        public int Return(int vehicle,int start,int end) {
            var previous=last[vehicle];
            int atStart=(int)AtStation(previous,start);
            if(start<previous.End || atStart<Budget || end-start>atStart)
                throw new InvalidOperationException("Insufficient battery or overlapping trip");
            var trip=new Trip{Start=start,End=end,AtStart=atStart};
            int remaining=AtReturn(trip);
            Credited+=atStart-AtReturn(previous);
            Minimum=Math.Min(Minimum,remaining);
            last[vehicle]=trip;
            if(history!=null) history[vehicle].Add(trip);
            if(remaining<Capacity)
                FullAt=Math.Max(FullAt,end+Delay+(Capacity-remaining+Rate-1)/Rate);
            if(remaining>=Budget) return end;
            Holds++;
            return end+Delay+(Budget-remaining+Rate-1)/Rate;
        }
        public double Percent(int vehicle,double tick,out string state) {
            var trips=history[vehicle];
            int lo=0,hi=trips.Count;
            while(lo<hi) {
                int mid=lo+(hi-lo)/2;
                if(trips[mid].Start<=tick) lo=mid+1; else hi=mid;
            }
            if(lo==0) { state="Fully charged"; return 100; }
            var trip=trips[lo-1];
            if(tick<trip.End) {
                state="On duty";
                return (trip.AtStart-(tick-trip.Start))*100/Capacity;
            }
            double charge=AtStation(trip,tick);
            state=charge>=Capacity?"Fully charged":tick<trip.End+Delay?"Awaiting charge":"Charging";
            return charge*100/Capacity;
        }
    }
    public sealed class ReplayVisit {
        public int Vehicle, Order, Rack, Tray, Units, First, Second;
        public int Dispatch, Start, PrepStart, PrepEnd, Dock, Transfer, Clear, Reset, Return;
        public bool Retrieve;
        public string CabinetState(double tick) {
            if(tick<PrepEnd) return "Lift preparing";
            if(tick<Dock) return "Awaiting docking";
            if(tick<Transfer) return "Transferring";
            if(tick<Clear) return "Clearing bay";
            return "Lift resetting";
        }
    }
    public struct PackTime { public int Start, End; }
    public sealed class ReplayPhase {
        public FleetBattery Battery;
        public Radio Radio;
        public int VehicleCount;
        public readonly List<ReplayVisit> Visits = new List<ReplayVisit>();

        // Times are 0.2-second simulation ticks. Gaps mean the robot is off the road.
        public Move Segment(int vehicle, double tick) {
            var track = Radio.Track(vehicle);
            int lo = 0, hi = track.Count;
            while (lo < hi) {
                int mid = lo + (hi - lo) / 2;
                if (track[mid].End <= tick) lo = mid + 1;
                else hi = mid;
            }
            return lo < track.Count && track[lo].Start <= tick ? track[lo] : null;
        }
    }
    public sealed class ReplayRecording {
        public long BusyTicks;
        public int Complete, Late5, LateDeadline;
        public ModelInput Model;
        public readonly ReplayPhase Initial = new ReplayPhase(), Day = new ReplayPhase(), Refill = new ReplayPhase();
        public readonly Dictionary<int, PackTime> Packing = new Dictionary<int, PackTime>();
    }
}
