using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BossPilot;

[Flags]
internal enum Trap { None=0, Ring=1, DeadEnd=2, Narrowing=4, Pinch=8 }

// Compare simultaneous openings, not the union of all points a moving
// enemy visits. Otherwise a single fast pass can look like an enclosure.
internal readonly record struct Confinement(Trap Kind,Vector2 Exit,int Deadline) {
    const float Reach=192;
    static readonly Vector2[] axes={Vector2.UnitX,new(.7071f,.7071f),Vector2.UnitY,new(-.7071f,.7071f),
        -Vector2.UnitX,new(-.7071f,-.7071f),-Vector2.UnitY,new(.7071f,-.7071f)};

    static float Distance(Vector2 delta,Vector2 box,Vector2 axis) {
        float near=0,far=Reach;
        return Clip(delta.X,box.X,axis.X,ref near,ref far) &&
               Clip(delta.Y,box.Y,axis.Y,ref near,ref far) ? near:Reach;
    }
    static bool Clip(float d,float half,float a,ref float near,ref float far) {
        if(a==0) return Math.Abs(d)<=half;
        float lo=(d-half)/a,hi=(d+half)/a;
        near=Math.Max(near,Math.Min(lo,hi));
        far=Math.Min(far,Math.Max(lo,hi));
        return near<=far;
    }
    public static Confinement Scan(ITerrain terrain,in Motion m,List<Hazard> now,List<Hazard> soon,List<Hazard> later) {
        Span<float> walls=stackalloc float[8],initial=stackalloc float[8],space=stackalloc float[8];
        Span<int> owners=stackalloc int[8];
        int blocked=0;
        for(int i=0;i<8;i++) {
            float length=Reach;
            for(int d=16;d<=Reach;d+=16) {
                if(terrain.Open(m.Center+axes[i]*d)) continue;
                length=d-16;
                break;
            }
            walls[i]=length;
            if(length<=64) blocked++;
        }
        Trap result=blocked>=5?Trap.DeadEnd:Trap.None;
        int deadline=24;
        Vector2 exit=default;
        float best=-1;
        for(int time=0;time<=24;time+=12) {
            walls.CopyTo(space);
            owners.Fill(-1);
            int sectors=0,index=0;
            foreach(var h in time==0?now:time==12?soon:later) {
                index++;
                if(h.Projected || h.LandingOnly || time==0 && (h.Wait>0 || h.Last<1)) continue;
                Vector2 delta=h.Center-m.Center,half=h.HalfBox;
                if(Math.Abs(delta.X)>Reach+half.X || Math.Abs(delta.Y)>Reach+half.Y ||
                   Math.Abs(delta.X)<=half.X && Math.Abs(delta.Y)<=half.Y) continue;
                for(int i=0;i<8;i++) {
                    float distance=Distance(delta,half,axes[i]);
                    if(distance>=space[i]) continue;
                    space[i]=distance;
                    sectors|=1<<i;
                    owners[i]=!h.Body?-1:h.Family>=0?h.Family:h.Npc>=0?h.Npc:10000+index;
                }
            }
            // Cut lanes along beams and irregular hurt areas as well.
            if(m.Rays?.Count>0 || m.Zones!=null) {
                var half=new Vector2(m.HalfWidth>0?m.HalfWidth:10,m.HalfHeight);
                int t=Math.Max(1,time);
                for(int i=0;i<8;i++) {
                    for(int d=16;d<space[i];d+=16) {
                        var point=m.Center+axes[i]*d;
                        bool hit=m.Zones?.Check(point,default,half,t)==2;
                        if(!hit && m.Rays!=null) foreach(var ray in m.Rays) {
                            if(t<ray.ArmedAt || t>ray.LastTick || ray.Tracking>0 ||
                               ray.Clearance(point,default,half,t)>0) continue;
                            hit=true;
                            break;
                        }
                        if(!hit) continue;
                        space[i]=d;
                        sectors|=1<<i;
                        owners[i]=-1;
                        break;
                    }
                }
            }
            if(time==0) space.CopyTo(initial);
            Trap found=Trap.None;
            if(sectors==255) found|=Trap.Ring;
            for(int i=0;i<4;i++) {
                float width=space[i]+space[i+4];
                if(width>=245) continue;
                // Ignore a grazing shot opposite an ordinary flat floor.
                bool opposed=(sectors&(17<<i))==(17<<i);
                bool endWall=walls[i]<Reach || walls[i+4]<Reach;
                if(time>0 && (opposed || endWall && (i==0 || !m.Grounded)) &&
                    initial[i]+initial[i+4]-width>54 && space[i]<Reach && space[i+4]<Reach)
                    found|=Trap.Narrowing;
                if(owners[i]>=0 && owners[i+4]>=0 && owners[i]!=owners[i+4]) found|=Trap.Pinch;
            }
            if(found!=Trap.None) {
                deadline=Math.Min(deadline,Math.Max(6,time));
                result|=found;
            }
            if(result==Trap.None) continue;
            // Favor a wide lane that can be entered from the current cell.
            for(int i=0;i<8;i++) {
                if(axes[i].Y<0 && !m.Grounded && m.AirJumps==0 && m.WingTime<=0 && m.Hold<=0) continue;
                float room=Math.Min(initial[i],space[i]);
                if(room<24) continue;
                float score=room+.22f*(space[(i+7)%8]+space[(i+1)%8])+Vector2.Dot(axes[i],m.Velocity);
                if(score>best) { best=score; exit=axes[i]; }
            }
        }
        return new(result,exit,deadline);
    }

    public float Cost(Vector2 offset,int t) {
        if(Kind==Trap.None || Exit==default || t>Deadline+8) return 0;
        float forward=Vector2.Dot(offset,Exit);
        return Math.Clamp(t*4-forward,0,100)*.85f;
    }
}
