using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Globalization;

namespace QF {
    public class Tray {
        public int Id,Rack,Units;
        public double Z,Kg;
        public HashSet<int> Occupied=new HashSet<int>();
    }
    public class Demand {
        public int Id,Release,Units,Missing,Bag,Last,Picked;
        public double Delivery;
    }
    public class Request {
        public int Order,Tray,First,Second;
        public double Weight,Volume;
    }
    public class ModelInput {
        public Rack[] Racks;
        public double[] RowEnds;
        public bool Bidirectional;
        public Tray[] Trays;
        public byte[] OpeningCells;
        public List<Demand> Orders;
        public List<Request> Requests;
        static IEnumerable<string[]> Rows(string dir,string name) {
            return File.ReadLines(Path.Combine(dir,name+".csv")).Skip(1).Select(s=>s.Split(','));
        }
        static int I(string s){ return int.Parse(s,CultureInfo.InvariantCulture); }
        static double D(string s){ return double.Parse(s,CultureInfo.InvariantCulture); }
        public ModelInput(string dir,string geometryDir=null) {
            var cabinetRows=Rows(geometryDir??dir,"racks").ToArray();
            Racks=cabinetRows.Select(r=>new Rack{Id=I(r[0]),Row=I(r[1]),Col=I(r[2]),Side=I(r[3]),Zone=r[4]}).ToArray();
            Bidirectional=cabinetRows[0].Length==8;
            if(cabinetRows.Any(r=>r.Length!=cabinetRows[0].Length || r.Length>8 || (Bidirectional && r[7]!="two_way")))
                throw new InvalidDataException("Invalid rack traffic mode");
            if(cabinetRows[0].Length>=7) {
                RowEnds=new double[Racks.Max(r=>r.Row)+1];
                foreach(var r in cabinetRows) {
                    int row=I(r[1]),columns=I(r[6]);double end=1.8+2.008*columns;
                    if(I(r[2])<1 || I(r[2])>columns || (RowEnds[row]!=0 && RowEnds[row]!=end))
                        throw new InvalidDataException("Invalid compact aisle geometry");
                    RowEnds[row]=end;
                }
                if(RowEnds.Contains(0d)) throw new InvalidDataException("Missing aisle length");
            }
            Trays=Rows(geometryDir??dir,"trays").Select(r=>new Tray{Id=I(r[0]),Rack=I(r[1]),Z=(I(r[2])+.5)*I(r[3])/1000,Units=I(r[4]),Kg=D(r[5])}).ToArray();
            if(geometryDir!=null) {
                OpeningCells=File.ReadAllBytes(Path.Combine(dir,"opening.bin"));
                if(OpeningCells.Length!=Trays.Length*2) throw new InvalidDataException("Invalid opening inventory");
            }
            foreach(var t in Trays) for(int i=0;i<t.Units;i++)
                if(OpeningCells==null || (OpeningCells[t.Id*2+i/8] & (1<<(i%8)))!=0) t.Occupied.Add(i);
            Orders=Rows(dir,"orders").Select(r=>new Demand{Id=I(r[0]),Release=Clock.T(D(r[1])),Units=I(r[2]),Missing=I(r[3]),Delivery=D(r[4]),Bag=Clock.T(D(r[5]))}).ToList();
            Requests=Rows(dir,"tasks").Select(r=>new Request{Order=I(r[0]),Tray=I(r[1]),First=I(r[2]),Second=I(r[3]),Weight=D(r[4]),Volume=D(r[5])}).ToList();
        }
    }
    public class Handshake {
        readonly Dictionary<int,int> acks=new Dictionary<int,int>();
        readonly HashSet<int> completed=new HashSet<int>();
        public void Ack(int id,bool isRobot) {
            int previous; acks.TryGetValue(id,out previous);
            acks[id]=previous|(isRobot?1:2);
        }
        public bool Commit(int id,bool docked,bool ready,Action change) {
            int flags;
            if(completed.Contains(id) || !acks.TryGetValue(id,out flags) || flags!=3 || !docked || !ready) return false;
            change(); completed.Add(id); return true;
        }
    }
    public class TaskNotice {
        public int Id,Vehicle,Rack,Tray,Order,FirstCell,SecondCell;
    }
    // In-process publish/subscribe transport shared by both ends of a task.
    // Calendar time carries the command/confirmation delay; no real radios required.
    public class CommandBus {
        public event Action<TaskNotice> Assigned;
        public void Publish(TaskNotice task) {
            if(Assigned!=null) Assigned(task);
        }
    }
    public class Radio {
        // Replay all independent motion plans as simultaneous 5 Hz broadcasts.
        readonly List<List<Move>> paths;
        public IReadOnlyList<Move> Track(int vehicle) { return paths[vehicle]; }
        public double Closest=double.PositiveInfinity;
        public int Encounters,Frames,SweptOverlaps;
        public Radio(int num) { paths=Enumerable.Range(0,num).Select(i=>new List<Move>()).ToList(); }
        public void Travel(int robot,Booking b) {
            foreach(var m in b.Leg.Moves)
                paths[robot].Add(m.Shift(b.Start));
        }
        public void Dwell(int robot,Booking b,int until) {
            var last=b.Leg.Moves.Last();
            paths[robot].Add(new Move(last.B,last.B,b.End,until,last.Heading+last.Turn));
        }
        public void WriteExample(string path) {
            using(var file=new StreamWriter(path)) {
                file.WriteLine("start_s,end_s,x0_m,y0_m,x1_m,y1_m,heading0_deg,turn_deg");
                var trip=paths.FirstOrDefault(p=>p.Count>0);
                if(trip==null) return;
                foreach(var m in trip) {
                    if(m.End>m.Start) file.WriteLine(string.Join(",",new object[]{Clock.S(m.Start),Clock.S(m.End),
                        m.A.X,m.A.Y,m.B.X,m.B.Y,m.Heading*180/Math.PI,m.Turn*180/Math.PI}));
                    if(m.B.Distance(trip[0].A)<1e-8 && m.B.Distance(m.A)>1e-8) break;
                }
            }
        }
        public void Audit(double diameter,double length=0,double width=0) {
            // Exact closest approach for the piecewise linear trajectories, including
            // all instants between radio frames. Turns are enclosed by the body circle.
            for(int a=0;a<paths.Count;a++) for(int b=0;b<a;b++) {
                int left=0,right=0;
                while(left<paths[a].Count && right<paths[b].Count) {
                    Move m=paths[a][left], n=paths[b][right];
                    int start=Math.Max(m.Start,n.Start),until=Math.Min(m.End,n.End);
                    if(until>start) {
                        double ux=(m.B.X-m.A.X)/(m.End-m.Start),uy=(m.B.Y-m.A.Y)/(m.End-m.Start);
                        double vx=(n.B.X-n.A.X)/(n.End-n.Start),vy=(n.B.Y-n.A.Y)/(n.End-n.Start);
                        double dx=m.A.X+ux*(start-m.Start)-n.A.X-vx*(start-n.Start);
                        double dy=m.A.Y+uy*(start-m.Start)-n.A.Y-vy*(start-n.Start);
                        double rx=ux-vx,ry=uy-vy,norm=rx*rx+ry*ry;
                        double t=norm==0?0:Math.Min(until-start,Math.Max(0,-(dx*rx+dy*ry)/norm));
                        double minX=dx+t*rx,minY=dy+t*ry;
                        if(length>0 ? TwoWayTraffic.Touch(m,n,start,until,length,width) : minX*minX+minY*minY<diameter*diameter) SweptOverlaps++;
                    }
                    if(m.End<=n.End) left++;
                    if(n.End<=m.End) right++;
                }
            }
            int end=paths.Max(p=>p.Count==0?0:p.Last().End);
            int[] cursor=new int[paths.Count]; double[] x=new double[paths.Count], y=new double[paths.Count];
            bool[] active=new bool[paths.Count];
            for(int tick=0;tick<end;tick++) {
                for(int r=0;r<paths.Count;r++) {
                    var p=paths[r]; int i=cursor[r];
                    while(i<p.Count && tick>=p[i].End) i++;
                    cursor[r]=i;
                    active[r]=i<p.Count && tick>=p[i].Start;
                    if(!active[r]) continue;
                    Frames++;
                    Move m=p[i]; double f=(tick-m.Start)/(double)(m.End-m.Start);
                    x[r]=m.A.X+f*(m.B.X-m.A.X); y[r]=m.A.Y+f*(m.B.Y-m.A.Y);
                    for(int j=0;j<r;j++) if(active[j]) {
                        double dx=x[r]-x[j],dy=y[r]-y[j], dd=dx*dx+dy*dy;
                        if(dd<Closest) Closest=dd;
                        if(dd<diameter*diameter && (length==0 || TwoWayTraffic.Touch(m,paths[j][cursor[j]],tick,tick,length,width))) Encounters++;
                    }
                }
            }
            Closest=Math.Sqrt(Closest);
        }
    }
    public class Service {
        public int Prep,Transfer,Reset;
        public Service(double distance,bool supply,bool retrieve) {
            Prep=Clock.T(supply && !retrieve?2:2+2*distance/.4);
            Transfer=Clock.T(supply?4:2);
            Reset=Clock.T(retrieve?2:2+2*distance/.4);
        }
    }
    public class Stop {
        public bool Retrieve;
        public Rack Rack; public Tray Tray; public int Count,First=-1,Second=-1,Order=-1;
        public Action Transfer;
    }
    public class Fleet {
        public Roads Traffic;
        public Radio Positions;
        public int[] Available;
        public readonly FleetBattery Battery;
        public long Wait, Busy;
        public int Finish,Trips,Visits;
        public int PeakActive;
        public readonly Dictionary<int,int> Delivered=new Dictionary<int,int>();
        public readonly HashSet<int> ParallelOrders=new HashSet<int>();
        readonly Dictionary<int,List<int>> activeReturns=new Dictionary<int,List<int>>();
        readonly bool supply;
        readonly ReplayPhase recording;
        readonly Handshake bus=new Handshake();
        readonly CommandBus commands=new CommandBus();
        readonly HashSet<int> rackEndpoints=new HashSet<int>();
        public Fleet(int size,bool inbound,ReplayPhase recording=null,double[] rowEnds=null,bool bidirectional=false,bool charging=false) {
            supply=inbound; Traffic=new Roads(inbound,rowEnds,bidirectional); Positions=new Radio(size); Available=new int[size];
            this.recording=recording;
            if(charging) Battery=new FleetBattery(size,inbound,recording!=null);
            if(recording!=null) { recording.Radio=Positions; recording.VehicleCount=size; recording.Battery=Battery; }
            for(int i=0;i<size;i++) {
                int address=i;
                commands.Assigned+=m=>{ if(m.Vehicle==address) bus.Ack(m.Id,true); };
            }
        }
        public int Send(Rack rack,Tray tray,int release,int count,int lag,Action transfer,StreamWriter trace,int order,
                        bool retrieve=false,int firstCell=-1,int secondCell=-1) {
            var stop=new Stop{Rack=rack,Tray=tray,Count=count,Transfer=transfer,First=firstCell,Second=secondCell};
            return Tour(new[]{stop},release,lag,trace,order,retrieve);
        }
        public int Tour(IList<Stop> stops,int release,int lag,StreamWriter trace,int order,bool retrieve=false) {
            if(!supply && (order<0 || stops.Count==0 || stops.Any(stop=>stop.Order!=order)))
                throw new ArgumentException("Every pickup on a tour must belong to the assigned order");
            int vehicle=Array.IndexOf(Available,Available.Min());
            int dispatch=Math.Max(release,Available[vehicle]);
            int trip=++Trips, earliest=dispatch+lag;
            var legs=new List<Booking>(); var receipts=new List<int>(); var services=new List<Service>();
            var readyStarts=recording!=null?new int[stops.Count]:null;
            for(int i=0;i<stops.Count;i++) {
                Stop stop=stops[i]; Rack rack=stop.Rack; int task=++Visits;
                if(rackEndpoints.Add(rack.Id)) {
                    int address=rack.Id;
                    commands.Assigned+=m=>{ if(m.Rack==address) bus.Ack(m.Id,false); };
                }
                commands.Publish(new TaskNotice{Id=task,Vehicle=vehicle,Rack=rack.Id,Tray=stop.Tray.Id,
                    Order=stop.Order<0?order:stop.Order,FirstCell=stop.First,SecondCell=stop.Second});
                var service=new Service(Math.Abs(stop.Tray.Z-(supply?.75:1.2)),supply,retrieve || stop.Retrieve);
                int ready=Math.Max(dispatch+lag,rack.Ready)+service.Prep;
                if(readyStarts!=null) readyStarts[i]=ready-service.Prep;
                Booking go=i==0?Traffic.Plan(rack,true,earliest,ready):
                    Traffic.Next(stops[i-1].Rack,rack,earliest,ready);
                if(go.End-go.Leg.DockTicks<ready) throw new Exception("Lift/robot ingress conflict");
                int received=go.End+service.Transfer+lag;
                if(!bus.Commit(task,true,true,stop.Transfer)) throw new Exception("Unconfirmed transfer");
                Wait+=go.Start-earliest;
                legs.Add(go); receipts.Add(received); services.Add(service);earliest=received;
            }
            Booking back=Traffic.Plan(stops.Last().Rack,false,earliest,0);
            legs.Add(back); Wait+=back.Start-earliest; Busy+=back.End-dispatch;
            for(int i=0;i<stops.Count;i++) {
                Stop stop=stops[i]; Booking go=legs[i],exit=legs[i+1];
                int bayClear=exit.Start+exit.Leg.Moves[0].End;
                stop.Rack.Ready=bayClear+services[i].Reset;
                Finish=Math.Max(Finish,stop.Rack.Ready);
                Positions.Travel(vehicle,go);Positions.Dwell(vehicle,go,exit.Start);
                if(recording!=null) recording.Visits.Add(new ReplayVisit {
                    Vehicle=vehicle, Order=order, Rack=stop.Rack.Id, Tray=stop.Tray.Id,
                    Units=stop.Count, First=stop.First, Second=stop.Second, Retrieve=retrieve || stop.Retrieve,
                    PrepStart=readyStarts[i], PrepEnd=readyStarts[i]+services[i].Prep,
                    Dispatch=dispatch, Start=go.Start, Dock=go.End, Transfer=receipts[i],
                    Clear=bayClear, Reset=stop.Rack.Ready, Return=back.End
                });
                if(trace!=null) trace.WriteLine(string.Join(",",new object[]{trip,stop.Order<0?order:stop.Order,vehicle,stop.Rack.Id,stop.Tray.Id,stop.Count,
                    Clock.S(release),Clock.S(dispatch),Clock.S(go.Start),Clock.S(go.End-go.Leg.DockTicks),Clock.S(go.End),
                    Clock.S(receipts[i]),Clock.S(exit.Start),Clock.S(bayClear),Clock.S(stop.Rack.Ready),Clock.S(back.End),stop.First,stop.Second}));
            }
            if(!supply) {
                // The same vehicle carries every pickup through the final return leg.
                // Only this handoff credits the order with delivered units.
                int prior;
                Delivered.TryGetValue(order,out prior);
                Delivered[order]=prior+stops.Sum(stop=>stop.Count);
                List<int> ends;
                if(!activeReturns.TryGetValue(order,out ends)) activeReturns[order]=ends=new List<int>();
                ends.RemoveAll(t=>t<=dispatch);
                if(ends.Count>0) ParallelOrders.Add(order);
                ends.Add(back.End);
            }
            Finish=Math.Max(Finish,back.End);Available[vehicle]=Battery==null?back.End:Battery.Return(vehicle,dispatch,back.End);Positions.Travel(vehicle,back);
            PeakActive=Math.Max(PeakActive,Available.Count(t=>t>dispatch));
            return back.End;
        }
    }

    public static class Replay {
        static void Write(StreamWriter s,string phase,string metric,object value) { s.WriteLine(phase+","+metric+","+value); }
        static double P(List<double> a,double q) { return a.Count==0?double.NaN:a.OrderBy(x=>x).ElementAt((int)Math.Ceiling(q*a.Count)-1); }
        static void Stats(StreamWriter s,string phase,Fleet f) {
            f.Positions.Audit(2*f.Traffic.Radius,f.Traffic.Bidirectional?f.Traffic.Length:0,f.Traffic.Width);
            f.Traffic.Close();
            Write(s,phase,"missions",f.Trips);
            if(f.Battery!=null) {
                var battery=f.Battery;
                Write(s,phase,"fleet_size",f.Available.Length);
                Write(s,phase,"min_return_charge_pct",100.0*battery.Minimum/battery.Capacity);
                Write(s,phase,"low_charge_returns",battery.Holds);
                Write(s,phase,"credited_operating_s",battery.Credited/5.0);
                Write(s,phase,"all_full_at_s",Clock.S(battery.FullAt));
            }
            Write(s,phase,"last_finish_s",Clock.S(f.Finish));
            Write(s,phase,"traffic_or_gate_wait_mean_s",Clock.S((int)(f.Wait/Math.Max(1,f.Trips))));
            Write(s,phase,"reservation_overlaps",f.Traffic.Audit());
            Write(s,phase,"body_overlap_samples",f.Positions.Encounters);
            Write(s,phase,"continuous_overlap_intervals",f.Positions.SweptOverlaps);
            Write(s,phase,"min_center_distance_m",f.Positions.Closest);
            Write(s,phase,"pose_broadcasts",f.Positions.Frames);
        }
        public static Stop PickStop(Request req,ModelInput data,Demand order) {
            Tray tray=data.Trays[req.Tray];int n=req.Second>=0?2:1;
            return new Stop{Rack=data.Racks[tray.Rack],Tray=tray,Count=n,First=req.First,Second=req.Second,
                Order=order.Id,Transfer=delegate {
                    if(!tray.Occupied.Remove(req.First) || (n==2 && !tray.Occupied.Remove(req.Second))) throw new Exception("Repeated unit");
                    order.Picked+=n;
                }};
        }
        static void Dispatch(Demand order,List<Request> pending,ModelInput data,Fleet day,int maxStops,int lag,StreamWriter trace) {
            Func<Request,Rack> rackOf=q=>data.Racks[data.Trays[q.Tray].Rack];
            while(pending.Count>0) {
                var batch=new List<Stop>(); var used=new HashSet<int>();
                Request next=pending[0];double weight=0,volume=0;
                while(next!=null) {
                    Request req=next;Rack rack=rackOf(req);
                    batch.Add(PickStop(req,data,order));
                    pending.Remove(req);used.Add(rack.Id);weight+=req.Weight;volume+=req.Volume;
                    next=batch.Count>=maxStops?null:pending.Where(q=>!used.Contains(rackOf(q).Id) &&
                        rackOf(q).Zone==rack.Zone && weight+q.Weight<=19 && volume+q.Volume<=45)
                        .OrderBy(q=>day.Traffic.FreeFlow(rack,rackOf(q))).FirstOrDefault();
                }
                int returned=day.Tour(batch,order.Release,lag,trace,order.Id);
                order.Last=Math.Max(order.Last,returned);
            }
        }
        public const string TwoStationScenario="FAST_R99_two_station_2h";
        static void Enqueue(SortedDictionary<int,Queue<Tray>> queue,int time,Tray t) {
            if(!queue.TryGetValue(time,out var batch)) queue[time]=batch=new Queue<Tray>();
            batch.Enqueue(t);
        }
        static Tray Dequeue(SortedDictionary<int,Queue<Tray>> queue) {
            var first=queue.First();
            var tray=first.Value.Dequeue();
            if(first.Value.Count==0) queue.Remove(first.Key);
            return tray;
        }
        public sealed class Change {
            public int Expired, Received, Target, Handled;
        }
        static int Mask(Tray t) { return t.Occupied.Aggregate(0,(mask,c)=>mask|(1<<c)); }
        static int CountBits(int mask) {
            int count=0;
            for(;mask!=0;mask&=mask-1) count++;
            return count;
        }
        public static Dictionary<int,Change> LoadNight(ModelInput data,string file,byte[] nextOpening) {
            var changes=new Dictionary<int,Change>();
            foreach(string line in File.ReadLines(file).Skip(1)) {
                var p=line.Split(',').Select(int.Parse).ToArray();
                changes.Add(p[0],new Change{Expired=p[1],Received=p[2],Handled=CountBits(p[1])+CountBits(p[2])});
            }
            foreach(var t in data.Trays) {
                int current=Mask(t),target=nextOpening[2*t.Id]|(nextOpening[2*t.Id+1]<<8);
                if(changes.TryGetValue(t.Id,out var c)) {
                    if((current&c.Expired)!=c.Expired || ((current&~c.Expired)&c.Received)!=0)
                        throw new InvalidDataException("Invalid stock operation on tray "+t.Id);
                    current=(current&~c.Expired)|c.Received;
                    c.Target=target;
                }
                if(current!=target || target>=(1<<t.Units)) throw new InvalidDataException("Opening mismatch on tray "+t.Id);
            }
            return changes;
        }
        public static void PairedRefill(ModelInput data,Fleet fleet,int now,int lag,HashSet<int> installed,Dictionary<int,Change> changes=null) {
            int[] desks={now,now};
            var outstanding=data.Trays.Where(t=>changes==null?t.Occupied.Count<t.Units:changes.ContainsKey(t.Id)).ToList();
            var arrivals=new SortedDictionary<int,Queue<Tray>>();
            var filled=new SortedDictionary<int,Queue<Tray>>();
            while(outstanding.Count+arrivals.Count+filled.Count>0) {
                now=Math.Max(now,fleet.Available.Min());
                while(arrivals.Count>0 && arrivals.First().Key<=now) {
                    int at=arrivals.First().Key;
                    var t=Dequeue(arrivals);
                    int desk=desks[0]<=desks[1]?0:1;
                    int handled=changes==null?t.Units-t.Occupied.Count:changes[t.Id].Handled;
                    desks[desk]=Math.Max(at,desks[desk])+Clock.T(10+3*handled);
                    Enqueue(filled,desks[desk],t);
                }
                var stops=new List<Stop>();
                Tray put=null,get=null;
                if(filled.Count>0 && filled.First().Key<=now) {
                    put=Dequeue(filled);
                    int target=changes==null?(1<<put.Units)-1:changes[put.Id].Target;
                    stops.Add(new Stop{Rack=data.Racks[put.Rack],Tray=put,Count=CountBits(target),Transfer=()=>{
                        if(!installed.Add(put.Id)) throw new Exception("Duplicate tray insertion");
                        put.Occupied.Clear();
                        for(int c=0;c<put.Units;c++) if((target&(1<<c))!=0) put.Occupied.Add(c);
                    }});
                }
                int best=int.MaxValue;
                foreach(var t in outstanding) {
                    var rack=data.Racks[t.Rack];
                    if(put!=null && put.Rack==t.Rack) continue;
                    int rank=put==null?0:Math.Abs(rack.Row-data.Racks[put.Rack].Row)*100+Math.Abs(rack.Col-data.Racks[put.Rack].Col);
                    rank+=Math.Max(0,rack.Ready-now)/5;
                    if(rank<best) {best=rank;get=t;}
                }
                if(get!=null) {
                    outstanding.Remove(get);
                    stops.Add(new Stop{Rack=data.Racks[get.Rack],Tray=get,Count=get.Occupied.Count,Retrieve=true,Transfer=()=>{
                        if(!installed.Remove(get.Id)) throw new Exception("Duplicate tray retrieval");
                    }});
                }
                if(stops.Count==0) {
                    now=Math.Min(arrivals.Count>0?arrivals.First().Key:int.MaxValue,filled.Count>0?filled.First().Key:int.MaxValue);
                    continue;
                }
                int back=fleet.Tour(stops,now,lag,null,-1);
                if(get!=null) Enqueue(arrivals,back,get);
            }
            if(installed.Count!=data.Trays.Length) throw new InvalidDataException("Outstanding trays at end of night");
        }
        public static void Run(string input,string output,int pickers,int supply,int baggers,double promise,double latency,int maxStops,bool adaptive,double vehicleCost,bool dayOnly=false,ReplayRecording recording=null,bool charging=false,bool twoStations=false,string geometryDir=null,byte[] nextOpening=null) {
            System.Threading.Thread.CurrentThread.CurrentCulture=CultureInfo.InvariantCulture;
            if(pickers<1||supply<1||baggers<1||promise<=0||latency<0||maxStops<1||vehicleCost<=0) throw new ArgumentException("Invalid run parameters");
            Directory.CreateDirectory(output);
            var data=new ModelInput(input,geometryDir); int lag=Clock.T(latency);
            int openingUnits=data.Trays.Sum(t=>t.Occupied.Count);
            if(recording!=null) recording.Model=data;
            using(var summary=new StreamWriter(Path.Combine(output,"metrics.csv")))
            using(var trace=new StreamWriter(Path.Combine(output,"pick_missions.csv")))
            using(var detail=new StreamWriter(Path.Combine(output,"orders.csv"))) {
                summary.WriteLine("phase,metric,value");
                trace.WriteLine("trip,order,robot,rack,tray,units,decision_floor_s,dispatch_s,go_s,dock_start_s,docked_s,drop_s,exit_s,bay_clear_s,rack_reset_s,returned_s,cell1,cell2");
                var night=new Fleet(supply,true,recording==null?null:recording.Initial,data.RowEnds,data.Bidirectional,charging);
                var installed=new HashSet<int>();
                foreach(var tray in data.Trays.OrderBy(t=>t.Id)) {
                    if(tray.Kg+4>100) throw new Exception("Inbound overload");
                    if(dayOnly) continue;
                    night.Send(data.Racks[tray.Rack],tray,0,tray.Units,lag,delegate {
                        if(!installed.Add(tray.Id)) throw new Exception("Duplicate tray");
                    },null,-1);
                }
                if(!dayOnly) {
                    Stats(summary,"cold_start",night);
                    Write(summary,"cold_start","window_s",16*3600);
                    Write(summary,"cold_start","all_installed_by_open",night.Finish<=Clock.T(16*3600)?1:0);
                }
                // Separate daytime experiment conditioned on full opening stock.
                foreach(var rack in data.Racks) rack.Ready=0;
                var day=new Fleet(pickers,false,recording==null?null:recording.Day,data.RowEnds,data.Bidirectional,charging);
                var orders=data.Orders.ToDictionary(o=>o.Id);
                if(adaptive) new Allocator(data,orders,day,lag,promise,maxStops,vehicleCost).Dispatch(trace);
                else foreach(var group in data.Requests.GroupBy(q=>q.Order))
                    Dispatch(orders[group.Key],group.ToList(),data,day,maxStops,lag,trace);
                Stats(summary,"day",day);
                day.Positions.WriteExample(Path.Combine(output,"trajectory.csv"));
                int[] desks=new int[baggers]; int fast4=0,fast5=0,onTime=0;
                var stage=new List<double>();var auto=new List<double>();
                detail.WriteLine("order,units,missing,release_s,assembled_s,staged_s,deadline_s");
                foreach(var o in data.Orders.OrderBy(o=>o.Last).ThenBy(o=>o.Id)) {
                    int delivered; day.Delivered.TryGetValue(o.Id,out delivered);
                    if(delivered!=o.Picked || o.Picked+o.Missing!=o.Units) throw new Exception("Demand ledger mismatch");
                    double deadline=Clock.S(o.Release)+(promise-o.Delivery)*60;
                    if(o.Missing>0) {
                        detail.WriteLine(string.Join(",",new object[]{o.Id,o.Units,o.Missing,Clock.S(o.Release),"","",deadline}));
                        continue;
                    }
                    int desk=Array.IndexOf(desks,desks.Min());
                    int staged=Math.Max(o.Last,desks[desk])+o.Bag; desks[desk]=staged;
                    if(recording!=null) recording.Packing[o.Id]=new PackTime {Start=staged-o.Bag,End=staged};
                    double elapsed=Clock.S(staged-o.Release);
                    if(elapsed<=240) fast4++; if(elapsed<=300) fast5++;if(Clock.S(staged)<=deadline) onTime++;
                    auto.Add(Clock.S(o.Last-o.Release));stage.Add(elapsed);
                    detail.WriteLine(string.Join(",",new object[]{o.Id,o.Units,0,Clock.S(o.Release),Clock.S(o.Last),Clock.S(staged),deadline}));
                }
                int total=orders.Count, units=orders.Values.Sum(o=>o.Units),missing=orders.Values.Sum(o=>o.Missing);
                Write(summary,"day","orders",total);Write(summary,"day","complete_orders",stage.Count);
                Write(summary,"day","units",units);Write(summary,"day","missing_units",missing);
                Write(summary,"day","delivered_units",day.Delivered.Values.Sum());
                Write(summary,"day","orders_with_concurrent_robots",day.ParallelOrders.Count);
                Write(summary,"day","vehicle_busy_h",day.Busy/18000.0);
                Write(summary,"day","two_unit_missions",data.Requests.Count(t=>t.Second>=0));
                Write(summary,"day","opening_units",openingUnits);
                Write(summary,"day","closing_units",data.Trays.Sum(t=>t.Occupied.Count));
                Write(summary,"day","ots4_pct",100.0*fast4/total);Write(summary,"day","ots5_pct",100.0*fast5/total);
                Write(summary,"day","ontime_pct",100.0*onTime/total);Write(summary,"day","assembled_p50_s",P(auto,.5));
                Write(summary,"day","staged_p50_s",P(stage,.5));Write(summary,"day","staged_p95_s",P(stage,.95));
                if(recording!=null) {
                    recording.BusyTicks=day.Busy; recording.Complete=stage.Count;
                    recording.Late5=stage.Count-fast5; recording.LateDeadline=stage.Count-onTime;
                }
                if(dayOnly && nextOpening==null) {day.Traffic.Close();night.Traffic.Close();return;}
                // Nightly recovery sensitivity: fetch every touched physical tray,
                // register/refill its vacated cells at the boundary, then put it back.
                // Respect the actual clearance time of daytime work spilling past 18:00.
                int close=Clock.T(8*3600);
                int spill=Math.Max(0,day.Finish-close);
                foreach(var rack in data.Racks) rack.Ready=0;
                var refill=new Fleet(supply,true,recording==null?null:recording.Refill,data.RowEnds,data.Bidirectional,charging);
                if(nextOpening!=null) {
                    installed.UnionWith(data.Trays.Select(t=>t.Id));
                    PairedRefill(data,refill,spill,lag,installed,LoadNight(data,Path.Combine(input,"night.csv"),nextOpening));
                } else if(twoStations) PairedRefill(data,refill,spill,lag,installed);
                else {
                int boundaryFree=spill;
                var pending=new SortedDictionary<int,List<Tray>>();
                foreach(var t in data.Trays.Where(t=>t.Occupied.Count<t.Units)) {
                    int returned=refill.Send(data.Racks[t.Rack],t,spill,t.Occupied.Count,lag,
                        delegate {if(!installed.Remove(t.Id)) throw new Exception("Tray retrieved twice");},null,-1,true);
                    if(!pending.ContainsKey(returned)) pending[returned]=new List<Tray>();
                    pending[returned].Add(t);
                }
                foreach(var group in pending) foreach(var t in group.Value) {
                    // One registration station, provisional 10 s/tray + 3 s/item.
                    boundaryFree=Math.Max(group.Key,boundaryFree)+Clock.T(10+3*(t.Units-t.Occupied.Count));
                    refill.Send(data.Racks[t.Rack],t,boundaryFree,t.Units,lag,delegate {
                        if(!installed.Add(t.Id)) throw new Exception("Tray inserted twice");
                        for(int c=0;c<t.Units;c++) t.Occupied.Add(c);
                    },null,-1);
                }
                }
                Stats(summary,"refill",refill);
                Write(summary,"refill","day_spill_s",Clock.S(spill));
                Write(summary,"refill","restored_units",data.Trays.Sum(t=>t.Occupied.Count));
                Write(summary,"refill","all_installed_by_open",refill.Finish<=Clock.T(16*3600)?1:0);
                if(twoStations && nextOpening==null) {
                    Write(summary,"refill","stations",2);
                    Write(summary,"refill","all_restored_within_2h",refill.Finish<=Clock.T(7200) && installed.Count==data.Trays.Length?1:0);
                }
                day.Traffic.Close();night.Traffic.Close();refill.Traffic.Close();
            }
        }
    }
}
