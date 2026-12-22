using System;
using System.Collections.Generic;

namespace QF {
    public struct Point {
        public double X, Y;
        public Point(double x, double y) { X=x; Y=y; }
        public double Distance(Point p) {
            double dx=X-p.X, dy=Y-p.Y;
            return Math.Sqrt(dx*dx+dy*dy);
        }
        public static Point Blend(Point a,Point b,double f) {
            return new Point(a.X+(b.X-a.X)*f,a.Y+(b.Y-a.Y)*f);
        }
    }

    // Convex region of admissible body centres. Shrinking corridor boundaries
    // by the rotating footprint radius makes every straight chord safe.
    public struct Region {
        public double X0,X1,Y0,Y1;
        public Region(double x0,double x1,double y0,double y1) {
            X0=x0;X1=x1;Y0=y0;Y1=y1;
        }
        public bool Contains(Point p) {
            return p.X>=X0-1e-8 && p.X<=X1+1e-8 && p.Y>=Y0-1e-8 && p.Y<=Y1+1e-8;
        }
        public Region Intersect(Region b) {
            var p=new Region(Math.Max(X0,b.X0),Math.Min(X1,b.X1),Math.Max(Y0,b.Y0),Math.Min(Y1,b.Y1));
            if(p.X0>p.X1 || p.Y0>p.Y1) throw new InvalidOperationException("Disconnected corridor regions");
            return p;
        }
        static double Clamp(double v,double lo,double hi) { return Math.Max(lo,Math.Min(hi,v)); }
        // Minimize |a-p|+|p-b| on each portal edge. Reflection about the edge
        // gives its continuous optimum, including a straight crossing when feasible.
        static double Along(double a,double b,double da,double db,double lo,double hi) {
            double sum=da+db;
            return Clamp(sum<1e-12?(a+b)/2:(db*a+da*b)/sum,lo,hi);
        }
        public Point ShortestBend(Point a,Point b) {
            Point best=new Point(); double length=double.PositiveInfinity;
            foreach(double x in new[]{X0,X1}) {
                Point p=new Point(x,Along(a.Y,b.Y,Math.Abs(x-a.X),Math.Abs(x-b.X),Y0,Y1));
                double d=a.Distance(p)+p.Distance(b);
                if(d<length) {best=p;length=d;}
            }
            foreach(double y in new[]{Y0,Y1}) {
                Point p=new Point(Along(a.X,b.X,Math.Abs(y-a.Y),Math.Abs(y-b.Y),X0,X1),y);
                double d=a.Distance(p)+p.Distance(b);
                if(d<length) {best=p;length=d;}
            }
            if(Contains(a)) return a;
            if(Contains(b)) return b;
            return best;
        }
    }

    public class Move {
        public Point A,B;
        public int Start,End;
        // Heading in radians; a reverse exit keeps the body facing into the dock.
        public double Heading,Turn;
        public readonly double StopDistance;
        public Move(Point a,Point b,int start,int end,double heading=0,double turn=0) {
            A=a;B=b;Start=start;End=end;Heading=heading;Turn=turn;
            double speed=end>start?a.Distance(b)/Clock.S(end-start):0;
            StopDistance=.2*speed+speed*speed/(2*1.5);
        }
        public Move Shift(int delta) { return new Move(A,B,Start+delta,End+delta,Heading,Turn); }
        public Point At(double tick) { return Point.Blend(A,B,(tick-Start)/(End-Start)); }
    }
    public class Leg {
        public readonly List<Move> Moves=new List<Move>();
        public int Duration,DockTicks;
    }
    public class Booking {
        public Leg Leg;
        public int Start;
        public int End { get { return Start+Leg.Duration; } }
    }
    public class Calendar {
        // Time buckets only accelerate lookup. Spatial conflicts are decided in metres.
        const int Bucket=25;
        readonly Dictionary<int,List<Move>> windows=new Dictionary<int,List<Move>>();
        readonly double separation;
        public Calendar(double separation) { this.separation=separation; }
        static bool Conflict(Move a,int shift,Move b,double gap) {
            int lo=Math.Max(a.Start+shift,b.Start), hi=Math.Min(a.End+shift,b.End);
            if(hi<=lo) return false;
            if(Math.Max(a.A.X,a.B.X)+gap<Math.Min(b.A.X,b.B.X) ||
               Math.Max(b.A.X,b.B.X)+gap<Math.Min(a.A.X,a.B.X) ||
               Math.Max(a.A.Y,a.B.Y)+gap<Math.Min(b.A.Y,b.B.Y) ||
               Math.Max(b.A.Y,b.B.Y)+gap<Math.Min(a.A.Y,a.B.Y)) return false;
            Point pa=a.At(lo-shift),pb=b.At(lo);
            double x=pa.X-pb.X,y=pa.Y-pb.Y;
            double vx=(a.B.X-a.A.X)/(a.End-a.Start)-(b.B.X-b.A.X)/(b.End-b.Start);
            double vy=(a.B.Y-a.A.Y)/(a.End-a.Start)-(b.B.Y-b.A.Y)/(b.End-b.Start);
            double norm=vx*vx+vy*vy;
            double dt=norm==0?0:Math.Min(hi-lo,Math.Max(0,-(x*vx+y*vy)/norm));
            x+=vx*dt;y+=vy*dt;
            return x*x+y*y<gap*gap;
        }
        int NextStart(Leg leg,int start) {
            int next=start;
            foreach(var move in leg.Moves) {
                int first=(move.Start+start)/Bucket, last=(move.End+start-1)/Bucket;
                for(int k=first;k<=last;k++) {
                    List<Move> list;
                    if(!windows.TryGetValue(k,out list)) continue;
                    foreach(var other in list) {
                        double gap=separation+Math.Max(move.StopDistance,other.StopDistance);
                        if(k!=Math.Max(first,other.Start/Bucket) || !Conflict(move,start,other,gap)) continue;
                        // For a pair of constant-velocity segments the forbidden
                        // departure times form an interval (projection of a convex set).
                        int lo=start,hi=other.End-move.Start;
                        while(hi-lo>1) {
                            int mid=lo+(hi-lo)/2;
                            if(Conflict(move,mid,other,gap)) lo=mid; else hi=mid;
                        }
                        next=Math.Max(next,hi);
                    }
                }
            }
            return next;
        }
        public int Fit(Leg leg,int time,int limit) {
            while(time+leg.Duration<limit) {
                int next=NextStart(leg,time);
                if(time==next) return time;
                time=next;
            }
            return -1;
        }
        public int Violations {get;private set;}
        public void Add(Booking b) {
            if(NextStart(b.Leg,b.Start)!=b.Start) {
                Violations++;throw new InvalidOperationException("Overlapping continuous trajectories");
            }
            foreach(var relative in b.Leg.Moves) {
                Move m=relative.Shift(b.Start);
                for(int k=m.Start/Bucket;k<=(m.End-1)/Bucket;k++) {
                    List<Move> list;
                    if(!windows.TryGetValue(k,out list)) windows[k]=list=new List<Move>();
                    list.Add(m);
                }
            }
        }
    }
}
