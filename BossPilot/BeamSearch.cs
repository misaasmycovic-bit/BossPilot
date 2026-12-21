using System;

namespace BossPilot;

// Four controls, one dash at most. The low nibble is the only input sent.
// Each later prefix is simulated from the same snapshot, including the
// continuous velocity, resources and seeker positions of its earlier legs.
internal readonly record struct Chain(int Inputs,int Depth,int DashAt,int Elapsed=0) {
    public int Current=>Elapsed<5?0:Elapsed<12?1:Elapsed<24?2:3;
    public static int Start(int leg)=>leg switch { 0=>0, 1=>5, 2=>12, 3=>24, _=>Navigation.Horizon };
    public int Side(int leg)=>((Inputs>>(leg*4))&3)-1;
    public bool Up(int leg)=>(Inputs&(4<<(leg*4)))!=0;
    public Chain Append(int side,bool up,bool dash) =>
        new(Inputs|((side+1+(up?4:0))<<(Depth*4)),Depth+1,dash?Start(Depth):DashAt);
}

// Keep several lanes alive. A cheaper version of the same input suffix
// cannot occupy all the slots just by starting its jump one leg earlier.
internal sealed class BeamSearch {
    internal const int Width=4, Depth=4;
    readonly record struct Entry(Chain Path,float Cost);
    Entry[] current=new Entry[Width],next=new Entry[Width];
    int used;
    public int Count {get;private set;}
    public Chain this[int i]=>current[i].Path;
    public void Start() {
        current[0]=new(new(0,0,-1),0);
        Count=1;
        used=0;
    }
    public void Keep(Chain path,float cost) {
        if(!float.IsFinite(cost) || cost==float.MaxValue) return;
        int leg=path.Depth-1;
        int replace=used;
        for(int i=0;i<used;i++) {
            var old=next[i].Path;
            if(old.Side(leg)==path.Side(leg) && old.Up(leg)==path.Up(leg) &&
                old.Side(0)==path.Side(0) && old.Up(0)==path.Up(0) && old.DashAt==path.DashAt) {
                if(next[i].Cost<=cost) return;
                replace=i;
                break;
            }
        }
        if(replace==Width) {
            if(cost>=next[Width-1].Cost) return;
            replace--;
        } else if(replace==used) used++;
        while(replace>0 && next[replace-1].Cost>cost) {
            next[replace]=next[replace-1];
            replace--;
        }
        next[replace]=new(path,cost);
    }
    public void Advance() {
        (current,next)=(next,current);
        Count=used;
        used=0;
    }
}
