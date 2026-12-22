using System;
using System.Collections.Generic;
using System.Linq;

namespace QF {
    public static class Clock {
        public static int T(double seconds) { return (int)Math.Ceiling(seconds*5-1e-9); }
        public static double S(int tick) { return tick/5.0; }
    }
    public class Rack {
        public int Id,Row,Col,Side,Ready;
        public string Zone;
    }
    public class Roads {
        const double Right=43.968, RowGap=4.42, HalfWidth=.90;
        const double BayWidth=1.008, BayDepth=1.110, BayCenter=1.455;
        const double WallGap=.05, VehicleGap=.10, DockSpeed=.5;
        const int West=1000,East=1001,Gate=1002;
        readonly double[] ends;
        double EastBetween(int a,int b) {
            double x=0;
            for(int r=Math.Min(a,b);r<=Math.Max(a,b);r++) x=Math.Max(x,ends[r]);
            return x;
        }
        readonly Dictionary<int,List<Leg>> cached=new Dictionary<int,List<Leg>>();
        readonly Calendar calendar;
        readonly double speed,length,width,half;
        public double Radius { get; private set; }
        readonly TwoWayTraffic twoWay;
        public bool Bidirectional { get { return twoWay!=null; } }
        public double Length {get {return length;}}
        public double Width {get {return width;}}
        public void Close() { if(twoWay!=null) twoWay.Dispose(); }
        public Roads(bool supply,double[] rowEnds=null,bool bidirectional=false) {
            ends=rowEnds??Enumerable.Repeat(Right,8).ToArray();
            if(bidirectional) twoWay=new TwoWayTraffic(supply,ends);
            speed=supply?1.2:1.6;
            length=supply?.780:.650;
            width=supply?.640:.600;
            Radius=Math.Sqrt(length*length+width*width)/2;
            half=HalfWidth-Radius-WallGap;
            calendar=new Calendar(2*Radius+VehicleGap);
        }
        static double X(Rack r) { return 1.904+(r.Col-1)*2.008; }
        static Point Home { get {return new Point(-1.7,3*RowGap);} }
        Point Approach(Rack r) {return new Point(X(r),r.Row*RowGap+r.Side*.68*half);}
        Point Bay(Rack r) {return new Point(X(r),r.Row*RowGap+r.Side*BayCenter);}
        Region Area(int corridor,double turnX) {
            if(corridor==Gate) return new Region(Home.X,half,Home.Y-half,Home.Y+half);
            if(corridor==West || corridor==East) {
                double x=corridor==West?0:turnX;
                return new Region(x-half,x+half,-half,(ends.Length-1)*RowGap+half);
            }
            double y=corridor*RowGap;
            return new Region(-half,Math.Max(ends[corridor],turnX)+half,y-half,y+half);
        }
        static double Angle(double a) {return Math.Atan2(Math.Sin(a),Math.Cos(a));}
        void Drive(Leg leg,Point a,Point b,double velocity,bool reverse,ref double heading) {
            double distance=a.Distance(b);
            if(distance<1e-8) return;
            double target=Angle(Math.Atan2(b.Y-a.Y,b.X-a.X)+(reverse?Math.PI:0));
            double rotation=double.IsNaN(heading)?0:Angle(target-heading);
            if(Math.Abs(rotation)>1e-7) {
                int stop=leg.Duration+Clock.T(Math.Abs(rotation)/(Math.PI/2));
                leg.Moves.Add(new Move(a,a,leg.Duration,stop,heading,rotation));
                leg.Duration=stop;
            }
            heading=target;
            int end=leg.Duration+Math.Max(1,Clock.T(distance/velocity));
            leg.Moves.Add(new Move(a,b,leg.Duration,end,heading));
            leg.Duration=end;
        }
        void Dock(Leg leg,Rack r,bool inward,ref double heading) {
            // A straight aligned manoeuvre uses the physical rectangle. Rotation
            // finishes in the aisle before entry (and starts after reversing out).
            if(width/2+WallGap>BayWidth/2 || length/2+WallGap>BayDepth/2)
                throw new InvalidOperationException("Loaded vehicle cannot clear dock walls");
            Point p=Approach(r),q=Bay(r);
            int start=leg.Duration;
            Drive(leg,inward?p:q,inward?q:p,DockSpeed,!inward,ref heading);
            if(inward) leg.DockTicks=leg.Duration-start;
        }
        Leg Compile(Rack from,Rack to,int[] channel,bool passRight) {
            int turn=Array.IndexOf(channel,East);
            double turnX=turn<0?0:EastBetween(channel[turn-1],channel[turn+1]);
            var points=new Point[channel.Length+1];
            points[0]=from==null?Home:Approach(from);
            points[channel.Length]=to==null?Home:Approach(to);
            var portals=new Region[channel.Length-1];
            for(int i=0;i<portals.Length;i++) {
                Region p=Area(channel[i],turnX).Intersect(Area(channel[i+1],turnX));
                portals[i]=p;
                points[i+1]=new Point((p.X0+p.X1)/2,(p.Y0+p.Y1)/2);
            }
            // Continuous string pulling: each portal may be crossed anywhere in
            // its rectangle. No cell centres or discretised portal samples.
            for(int sweep=0;sweep<6;sweep++) {
                for(int j=0;j<portals.Length;j++) {
                    int i=sweep%2==0?j:portals.Length-1-j;
                    points[i+1]=portals[i].ShortestBend(points[i],points[i+2]);
                }
            }
            var leg=new Leg();
            double heading=double.NaN;
            if(from!=null) Dock(leg,from,false,ref heading);
            for(int i=0;i<channel.Length;i++) {
                Region area=Area(channel[i],turnX);
                Point a=points[i],b=points[i+1];
                if(!area.Contains(a) || !area.Contains(b))
                    throw new InvalidOperationException("Path leaves the drivable polygon");
                bool aisle=channel[i]<West;
                if(aisle && (b.X-a.X)*(channel[i]%2==0?1:-1)<-1e-7)
                    throw new InvalidOperationException("Wrong way in a one-way aisle");
                if(passRight && a.Distance(b)>5) {
                    // A lateral alternative in the interior, connected by two
                    // oblique segments. Lane offset scales with the actual body.
                    Point mid=Point.Blend(a,b,.5);
                    if(aisle) mid.Y=channel[i]*RowGap-(channel[i]%2==0?1:-1)*half*.82;
                    else mid.X=(channel[i]==East?turnX:0)+Math.Sign(b.Y-a.Y)*half*.82;
                    if(!area.Contains(mid)) throw new InvalidOperationException("Invalid lateral clearance");
                    Drive(leg,a,mid,speed,false,ref heading);
                    a=mid;
                }
                Drive(leg,a,b,speed,false,ref heading);
            }
            if(to!=null) Dock(leg,to,true,ref heading);
            return leg;
        }

        // The directed topology chooses a corridor sequence; all geometry and
        // all traffic grants inside it use metric coordinates.
        IEnumerable<int[]> Channels(Rack from,Rack to) {
            int exit=from==null?West:(from.Row%2==0?East:West);
            int entry=to==null?West:(to.Row%2==0?West:East);
            if(from!=null && to!=null && from.Row==to.Row &&
                (to.Col-from.Col)*(from.Row%2==0?1:-1)>=0) {
                yield return new[]{from.Row};yield break;
            }
            int head=from==null?Gate:from.Row, tail=to==null?Gate:to.Row;
            if(exit==entry) { yield return new[]{head,exit,tail};yield break; }
            for(int cross=exit==West?0:1;cross<ends.Length;cross+=2)
                yield return new[]{head,exit,cross,entry,tail};
        }
        List<Leg> Routes(Rack from,Rack to) {
            int key=(from==null?0:from.Id+1)*512+(to==null?0:to.Id+1);
            List<Leg> options;
            if(cached.TryGetValue(key,out options)) return options;
            options=new List<Leg>();
            foreach(int[] channel in Channels(from,to)) {
                options.Add(Compile(from,to,channel,false));
                options.Add(Compile(from,to,channel,true));
            }
            return cached[key]=options.OrderBy(l=>l.Duration).ToList();
        }
        public int FreeFlow(Rack a,Rack b) {return Bidirectional?twoWay.Time(a,b,false):Routes(a,b)[0].Duration;}
        public int EstimatedDockLead(Rack rack) {
            return Clock.T(1+(Bidirectional?BayCenter:Approach(rack).Distance(Bay(rack)))/DockSpeed);
        }
        public int Estimate(Rack from,Rack to) {
            if(Bidirectional) return twoWay.Time(from,to,true);
            if(from==null || to==null) return FreeFlow(from,to);
            double x1=X(from),x2=X(to),distance;
            int dir=from.Row%2==0?1:-1, turns=2;
            if(from.Row==to.Row && (x2-x1)*dir>=0) distance=Math.Abs(x2-x1);
            else {
                bool eastExit=dir==1,eastEntry=to.Row%2!=0;turns=4;
                if(eastExit==eastEntry) {
                    double end=eastExit?EastBetween(from.Row,to.Row):0;
                    distance=Math.Abs(end-x1)+Math.Abs(end-x2)+RowGap*Math.Abs(from.Row-to.Row);
                } else {
                    distance=double.PositiveInfinity;turns=6;
                    for(int r=eastExit?1:0;r<ends.Length;r+=2) {
                        double end=EastBetween(r,eastExit?from.Row:to.Row);
                        double approach=eastExit?end-x1+x2:x1+end-x2;
                        distance=Math.Min(distance,approach+end+RowGap*(Math.Abs(from.Row-r)+Math.Abs(to.Row-r)));
                    }
                }
            }
            return Clock.T(distance/speed+turns+2*Approach(from).Distance(Bay(from))/DockSpeed);
        }
        Booking Reserve(Rack from,Rack to,int earliest,int dockReady) {
            if(Bidirectional) return twoWay.Reserve(from,to,earliest,dockReady);
            Booking best=null;
            foreach(var route in Routes(from,to)) {
                int depart=Math.Max(earliest,dockReady+route.DockTicks-route.Duration);
                int limit=best==null?int.MaxValue:best.End;
                int start=calendar.Fit(route,depart,limit);
                if(start>=0) best=new Booking{Leg=route,Start=start};
            }
            if(best==null) throw new InvalidOperationException("Unreachable destination");
            calendar.Add(best);return best;
        }
        public Booking Plan(Rack rack,bool inward,int earliest,int dockReady) {
            return inward?Reserve(null,rack,earliest,dockReady):Reserve(rack,null,earliest,0);
        }
        public Booking Next(Rack from,Rack to,int earliest,int dockReady) {
            return Reserve(from,to,earliest,dockReady);
        }
        public int Audit() {return calendar.Violations;}
    }
}
