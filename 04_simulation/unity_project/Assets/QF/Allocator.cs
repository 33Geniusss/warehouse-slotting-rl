using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace QF {
    // Rolling assignment. All candidates are already released; estimates only use
    // the current reservation state, published order deadlines and known workloads.
    public class Allocator {
        readonly ModelInput data;
        readonly Dictionary<int,Demand> orders;
        readonly Fleet fleet;
        readonly int lag, maxStops;
        readonly double promise,vehicleCost;
        public Allocator(ModelInput model,Dictionary<int,Demand> demand,Fleet vehicles,int delay,double target,int stops,double cost) {
            data=model; orders=demand; fleet=vehicles; lag=delay; promise=target; maxStops=stops;vehicleCost=cost;
        }
        Rack RackOf(Request q) { return data.Racks[data.Trays[q.Tray].Rack]; }
        int Deadline(Demand o) { return o.Release+Clock.T(60*(promise-o.Delivery)); }
        int Priority(Request q) {
            Demand o=orders[q.Order];
            return Math.Min(Deadline(o),o.Release+Clock.T(300));
        }
        int AtStop(int departure,Rack previous,Request q,int decision) {
            Rack r=RackOf(q);
            var seconds=new Service(Math.Abs(data.Trays[q.Tray].Z-1.2),false,false);
            int ready=Math.Max(r.Ready,decision+lag)+seconds.Prep+fleet.Traffic.EstimatedDockLead(r);
            int arrival=departure+fleet.Traffic.Estimate(previous,r);
            return Math.Max(arrival,ready)+seconds.Transfer+lag;
        }
        double Cost(Demand o,int arrival) {
            int ready=Math.Max(o.Last,arrival)+Clock.T(25);
            return Clock.S(ready-o.Release)+1.5*Clock.S(Math.Max(0,ready-o.Release-Clock.T(300)))
                +4*Clock.S(Math.Max(0,ready-Deadline(o)));
        }
        bool Fits(List<Request> tour,Request q,double weight,double volume) {
            if(weight+q.Weight>19 || volume+q.Volume>45) return false;
            Rack r=RackOf(q);
            if(r.Zone!=RackOf(tour[0]).Zone || tour.Any(p=>RackOf(p).Id==r.Id)) return false;
            return q.Order == tour[0].Order;
        }
        List<Request> Choose(List<Request> pool,int now) {
            var first=pool.OrderBy(Priority).ThenBy(q=>orders[q.Order].Release).ThenBy(q=>q.Order).First();
            var tour=new List<Request>{first};
            var visible=pool.Where(q=>q.Order==first.Order && q!=first).ToList();
            var times=fleet.Available.OrderBy(t=>t).ToArray();
            int others=times.Count(t=>t<=now)-1;
            double pressure=1.0-(others+1.0)/times.Length;
            double vehicleWeight=vehicleCost*(.45+1.4*pressure+.5*Math.Min(1,pool.Count/(2.0*times.Length)));
            int at=AtStop(now+lag,null,tour[0],now);
            double weight=tour[0].Weight, volume=tour[0].Volume;
            while(tour.Count<maxStops) {
                Rack last=RackOf(tour.Last());
                int direct=at+fleet.Traffic.Estimate(last,null);
                int other=times.Length==1?direct:Math.Max(now,times[1]);
                Request best=null; double bestGain=0;int bestAt=0;
                foreach(var q in visible) {
                    if(!Fits(tour,q,weight,volume)) continue;
                    Rack r=RackOf(q);
                    int solo=AtStop(other+lag,null,q,other)+fleet.Traffic.Estimate(r,null);
                    int nextAt=AtStop(at,last,q,now);
                    int combined=nextAt+fleet.Traffic.Estimate(r,null);
                    double saved=Clock.S(direct-now+solo-other-(combined-now));
                    Demand order=orders[first.Order];
                    double extra=Cost(order,combined)-Cost(order,Math.Max(direct,solo));
                    double gain=vehicleWeight*saved-extra;
                    if(gain>bestGain) {best=q;bestGain=gain;bestAt=nextAt;}
                }
                if(best==null) break;
                tour.Add(best);visible.Remove(best);
                at=bestAt;weight+=best.Weight;volume+=best.Volume;
            }
            return tour;
        }
        public void Dispatch(StreamWriter trace) {
            var incoming=data.Requests;
            var waiting=new List<Request>();
            int cursor=0,now=0;
            while(cursor<incoming.Count || waiting.Count>0) {
                now=Math.Max(now,fleet.Available.Min());
                if(waiting.Count==0) now=Math.Max(now,orders[incoming[cursor].Order].Release);
                while(cursor<incoming.Count && orders[incoming[cursor].Order].Release<=now)
                    waiting.Add(incoming[cursor++]);
                var chosen=Choose(waiting,now);
                var stops=chosen.Select(q=>Replay.PickStop(q,data,orders[q.Order])).ToList();
                int returned=fleet.Tour(stops,now,lag,trace,chosen[0].Order);
                foreach(var q in chosen) {
                    waiting.Remove(q);
                    orders[q.Order].Last=Math.Max(orders[q.Order].Last,returned);
                }
            }
        }
    }
}
