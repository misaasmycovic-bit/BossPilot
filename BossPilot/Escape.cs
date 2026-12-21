using System;
using Microsoft.Xna.Framework;

namespace BossPilot;

internal readonly record struct Escape(Vector2 Origin, Vector2 Waypoint, int Side, bool Leaving) {
    public bool Active => Side!=0;
    public float Cost(Vector2 position) {
        if (!Active) return 0;
        if (Leaving) {
            float retreat=(position.X-Origin.X)*Side;
            return Math.Max(0,208-retreat)*.35f;
        }
        float x=Math.Max(0,Side*(Waypoint.X-position.X));
        return x*.72f + Math.Abs(position.Y-Waypoint.Y)*.34f;
    }
}

// Look for a path out through air cells the size of the character. This only
// supplies a waypoint: the normal planner still verifies motion and all attacks.
internal sealed class EscapePlanner {
    const int Width=49, Height=23, Start=12*Width+Width/2;
    readonly int[] fifo=new int[Width*Height], parent=new int[Width*Height];
    readonly int[] offsets={1,-1,-Width,Width};
    int cooldown, stalled, covered, memory;
    Vector2 sample;
    Escape current;
    public void Reset() {
        cooldown=stalled=covered=memory=0;
        sample=default;
        current=default;
    }

    static bool Roof(ITerrain map,Vector2 pos) {
        for (int i=1;i<=5;i++) if (!map.Open(pos-new Vector2(0,i*32))) return true;
        return false;
    }
    static bool Wall(ITerrain map,Vector2 pos,int sign) =>
        !map.Open(pos+new Vector2(24*sign,0)) && !map.Open(pos+new Vector2(24*sign,-48));

    public Escape Update(ITerrain map,Motion m) {
        Vector2 pos=m.Center;
        if (memory>0 && --memory==0) current=default;
        if (cooldown-->0) return current;
        cooldown=5;
        bool roof=Roof(map,pos), left=Wall(map,pos,-1), right=Wall(map,pos,1);
        if (Vector2.DistanceSquared(pos,sample)<64 && (m.LastDirection!=0 || roof)) stalled+=6;
        else stalled=0;
        covered=roof ? covered+6 : 0;
        sample=pos;
        bool underBranch=roof && (left || right || covered>=18);
        if (!underBranch && !(stalled>=12 && (left || right))) {
            if (current.Active && !current.Leaving && !roof && !left && !right) {
                current=current with {Leaving=true,Origin=pos};
                memory=150;
            }
            return current;
        }
        int best=FindExit(map,m);
        if (best==Start) return current;
        Vector2 goal=Cell(best,pos);
        int direction=Math.Sign(goal.X-pos.X);
        if (direction==0) direction=left ? 1 : right ? -1 : current.Side;
        if (direction==0) return current;
        int step=best;
        // Aim through the first bend, not through a solid trunk.
        for (;parent[step]!=Start && Vector2.DistanceSquared(Cell(step,pos),pos)>80*80;step=parent[step]) {}
        Vector2 next=Cell(step,pos);
        current=new(pos,next,Math.Sign(next.X-pos.X) is 0 ? direction : Math.Sign(next.X-pos.X),false);
        memory=54;
        return current;
    }

    static Vector2 Cell(int i,Vector2 start) =>
        start+new Vector2(i%Width-Width/2,i/Width-12)*16;

    int FindExit(ITerrain map,Motion m) {
        Array.Fill(parent,-1);
        int head=0, tail=1;
        fifo[0]=parent[Start]=Start;
        int best=Start;
        float score=float.MaxValue;
        int rise=m.WingTime>10*m.Burn ? 12 : m.ExtraJump ? 10 : 7;
        while (head<tail) {
            int id=fifo[head++];
            Vector2 p=Cell(id,m.Center);
            float dx=p.X-m.Center.X,dy=p.Y-m.Center.Y;
            if (Math.Abs(dx)>=64 && !Roof(map,p) && !Wall(map,p,-1) && !Wall(map,p,1)) {
                bool safe=map.Support(p.X,p.Y+m.HalfHeight,Math.Max(0,m.EscapeDepth-(int)Math.Max(0,dy)));
                if (safe || m.WingTime>24*m.Burn) {
                    float cost=Math.Abs(dx)+1.4f*Math.Abs(dy)+(safe?0:180);
                    if (!map.Open(p+new Vector2(48*Math.Sign(dx),0))) cost+=100;
                    if (current.Active && dx*current.Side<0) cost+=110;
                    if (cost<score) { score=cost; best=id; }
                }
            }
            if (Math.Abs(dx)+Math.Abs(dy)>score) continue;
            foreach (int d in offsets) {
                int to=id+d;
                if (to<0 || to>=parent.Length || parent[to]>=0 ||
                    Math.Abs(to%Width-id%Width)>1 || to/Width<12-rise) continue;
                Vector2 cell=Cell(to,m.Center);
                if (!map.Open(cell)) continue;
                parent[to]=id;
                fifo[tail++]=to;
            }
        }
        return best;
    }
}
