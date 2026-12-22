using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace QF {
    // The Windows player and the headless model share the continuous traffic kernel.
    internal sealed class TwoWayTraffic : SafeHandleZeroOrMinusOneIsInvalid {
        const string Library="qf_traffic";
        [StructLayout(LayoutKind.Sequential)]
        struct Address {
            public int Id,Row,Column,Side;
            public Address(Rack r) {
                Id=r==null?-1:r.Id; Row=r==null?0:r.Row; Column=r==null?0:r.Col; Side=r==null?0:r.Side;
            }
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Motion {
            public double X0,Y0,X1,Y1,Heading,Turn;
            public int Start,End;
            public Motion(Move m) {
                X0=m.A.X; Y0=m.A.Y; X1=m.B.X; Y1=m.B.Y;
                Heading=m.Heading; Turn=m.Turn; Start=m.Start; End=m.End;
            }
            public Move Unpack() { return new Move(new Point(X0,Y0),new Point(X1,Y1),Start,End,Heading,Turn); }
        }
        [DllImport(Library)] static extern IntPtr qf_roads(int supply,double[] ends,int count);
        [DllImport(Library)] static extern void qf_close(IntPtr roads);
        [DllImport(Library)] static extern IntPtr qf_error();
        [DllImport(Library)] static extern int qf_plan(TwoWayTraffic roads,Address a,Address b,int operation,
            int earliest,int ready,out int start,out int dock,[Out] Motion[] moves,int capacity);
        [DllImport(Library)] static extern int qf_touch(ref Motion a,ref Motion b,int lo,int hi,double length,double width);
        readonly Motion[] buffer=new Motion[32];
        internal TwoWayTraffic(bool supply,double[] ends) : base(true) {
            SetHandle(qf_roads(supply?1:0,ends,ends.Length));
            if(IsInvalid) throw Failure();
        }
        protected override bool ReleaseHandle() { qf_close(handle); return true; }
        static Exception Failure() { return new InvalidOperationException(Marshal.PtrToStringAnsi(qf_error())); }
        internal int Time(Rack a,Rack b,bool estimate) {
            int start,dock;
            int ticks=qf_plan(this,new Address(a),new Address(b),estimate?1:0,0,0,out start,out dock,null,0);
            if(ticks<0) throw Failure();
            return ticks;
        }
        internal Booking Reserve(Rack a,Rack b,int earliest,int ready) {
            int start,dock;
            int count=qf_plan(this,new Address(a),new Address(b),2,earliest,ready,out start,out dock,buffer,buffer.Length);
            if(count<=0) throw Failure();
            var leg=new Leg{Duration=buffer[count-1].End,DockTicks=dock};
            for(int i=0;i<count;i++) leg.Moves.Add(buffer[i].Unpack());
            return new Booking{Start=start,Leg=leg};
        }
        internal static bool Touch(Move a,Move b,int lo,int hi,double length,double width) {
            var first=new Motion(a); var second=new Motion(b);
            return qf_touch(ref first,ref second,lo,hi,length,width)!=0;
        }
    }
}
