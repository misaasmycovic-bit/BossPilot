using System;
using Microsoft.Xna.Framework;
using BossPilot;

// World-space queries for a route that was never probed in the original game.
// Full tile envelopes are conservative for slopes, half blocks and shallow lava.
internal sealed class RecordedTerrain : ITerrain {
    readonly TileWindow map;
    readonly float w,h,hookReach;
    public bool ClippedByWindow,Partial;
    internal RecordedTerrain(TileWindow map,Motion m) {
        this.map=map;
        w=m.HalfWidth>0?m.HalfWidth:10;
        h=m.HalfHeight;
        hookReach=m.HookReach;
    }
    int At(int x,int y) {
        x-=map.X;
        y-=map.Y;
        if((uint)x>=TileWindow.Side || (uint)y>=TileWindow.Side) {
            ClippedByWindow=true;
            return 0; // Unknown terrain cannot be credited as a landing.
        }
        int tile=map.Tiles[y*TileWindow.Side+x];
        if((tile&8)!=0) Partial=true;
        return (tile&16)!=0?1:tile;
    }
    static int T(float p)=>TileWindow.Tile(p);
    static int Last(float p)=>(int)MathF.Ceiling(p/16)-1;
    bool Any(float left,float top,float right,float bottom,int mask) {
        int x1=Last(right),y1=Last(bottom);
        for(int y=T(top);y<=y1;y++)
            for(int x=T(left);x<=x1;x++)
                if((At(x,y)&mask)!=0) return true;
        return false;
    }
    public bool Lava(Vector2 c)=>Any(c.X-w,c.Y-h,c.X+w,c.Y+h,4);
    public bool Open(Vector2 c)=>!Any(c.X-w,c.Y-h,c.X+w,c.Y+h,5);
    public bool Clear(float x,float feet)=>!Any(x-w,feet-2*h-32,x+w,feet,5);
    public bool Support(float x,float feet,int depth) {
        for(int y=T(feet-5);y<=T(feet+depth);y++)
            if((At(T(x),y)&3)!=0) return true;
        return false;
    }
    public Vector2 Clip(Vector2 c,Vector2 v,bool through=false) {
        float dx=v.X,dy=v.Y;
        if(dx!=0) {
            int sign=Math.Sign(dx);
            float side=c.X+w*sign;
            int first=sign>0?Last(side)+1:T(side)-1;
            int end=sign>0?Last(side+dx):T(side+dx);
            for(int x=first;sign*(x-end)<=0;x+=sign) {
                if(!Any(x*16,c.Y-h,x*16+16,c.Y+h,1)) continue;
                dx=(sign>0?x:x+1)*16-side;
                break;
            }
        }
        if(dy!=0) {
            int sign=Math.Sign(dy);
            float edge=c.Y+h*sign;
            int first=sign>0?Last(edge)+1:T(edge)-1;
            int end=sign>0?Last(edge+dy):T(edge+dy);
            for(int y=first;sign*(y-end)<=0;y+=sign) {
                if(!Any(c.X+dx-w,y*16,c.X+dx+w,y*16+16,sign>0 && !through?3:1)) continue;
                dy=(sign>0?y:y+1)*16-edge;
                break;
            }
        }
        return new(dx,dy);
    }
    public bool TryDrop(Vector2 c,out float landing) {
        landing=0;
        int x=T(c.X),y=(int)MathF.Round((c.Y+h)/16);
        if(Math.Abs(c.Y+h-y*16)>1 || (At(x,y)&2)==0) return false;
        for(int i=1;i<=20;i++) {
            int tile=At(x,y+i);
            if((tile&4)!=0) return false;
            if((tile&3)==0) continue;
            if(i<4) return false;
            landing=(y+i)*16;
            for(int j=-3;j<=3;j++)
                if(!Support(c.X+j*16,landing,4) || !Clear(c.X+j*16,landing)) return false;
            return true;
        }
        return false;
    }
    public bool Sight(Vector2 a,Vector2 b) {
        int n=Math.Clamp((int)MathF.Ceiling(Vector2.Distance(a,b)/6),1,1024);
        for(int i=0;i<=n;i++) {
            var p=Vector2.Lerp(a,b,i/(float)n);
            if((At(T(p.X),T(p.Y))&1)!=0) return false;
        }
        return true;
    }
    public bool HookPoint(Vector2 from,Vector2 aim,out Vector2 anchor) {
        anchor=default;
        for(int d=12;d<=hookReach;d+=6) {
            var p=from+aim*d;
            int x=T(p.X),y=T(p.Y),tile=At(x,y);
            if((tile&4)!=0) return false;
            if((tile&3)==0) continue;
            anchor=new(x*16+8,y*16+8);
            return d>=48;
        }
        return false;
    }
}
