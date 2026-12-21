using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Sparse time slices in world coordinates. Rasterize only cells reachable by
// candidates, once per scan. These values never report a confirmed collision.
internal sealed class RiskMap {
    public const int Interval=12;
    const int Limit=Navigation.PositionHorizon;
    readonly record struct Sweep(Vector2 End,Vector2 Step,Vector2 Half,float Confidence);
    sealed class Layer {
        public Vector2 Min,Max;
        public readonly List<Sweep> Objects=new();
        public readonly List<RayFrame> Rays=new();
        public readonly Dictionary<Vector2,float> Cells=new();
    }
    readonly Layer[] layers=new Layer[Limit/Interval+1];
    readonly Dictionary<Vector2,bool> open=new();
    readonly record struct Cell(float Here,float Left,float Right,float Above,float Below);
    readonly Dictionary<(Vector2,int),Cell> exits=new();
    ITerrain terrain;
    ShapeMap zones;
    Vector2 half,origin;
    public RiskMap() {
        for(int i=1;i<layers.Length;i++) layers[i]=new();
    }
    public void Begin(ITerrain map,in Motion m) {
        terrain=map;
        zones=m.Zones?.Any==true ? m.Zones : null;
        half=new(m.HalfWidth>0?m.HalfWidth:10,m.HalfHeight);
        origin=m.Center;
        open.Clear();
        exits.Clear();
        for(int i=1;i<layers.Length;i++) {
            var layer=layers[i];
            layer.Min=new(float.MaxValue);
            layer.Max=new(float.MinValue);
            layer.Objects.Clear();
            layer.Cells.Clear();
            layer.Rays.Clear();
            if(m.Rays==null) continue;
            int end=i*Interval;
            foreach(var ray in m.Rays) {
                int t=Math.Min(end,ray.LastTick);
                if(t<=end-Interval || t<ray.ArmedAt) continue;
                var start=ray.Frame(Math.Max(end-Interval+1,ray.ArmedAt));
                layer.Rays.Add(ray.Frame(t) with {Old=start.Old, Before=start.Before, OldLength=start.OldLength});
            }
        }
    }
    public void Add(int t,in Hazard h,Vector2 previous) {
        if(h.LandingOnly) return;
        var layer=layers[(t+Interval-1)/Interval];
        layer.Min=Vector2.Min(layer.Min,Vector2.Min(previous,h.Center)-h.HalfBox);
        layer.Max=Vector2.Max(layer.Max,Vector2.Max(previous,h.Center)+h.HalfBox);
        layer.Objects.Add(new(h.Center,h.Center-previous,h.HalfBox,h.Reliability));
    }
    float Pressure(Layer layer,Vector2 point,int t) {
        if(layer.Objects.Count==0 && layer.Rays.Count==0 && zones==null) return 0;
        if(layer.Cells.TryGetValue(point,out float value)) return value;
        foreach(var h in layer.Objects) {
            Vector2 delta=point-h.End;
            if(Math.Abs(delta.X)>h.Half.X+Math.Abs(h.Step.X)+32 ||
               Math.Abs(delta.Y)>h.Half.Y+Math.Abs(h.Step.Y)+32) continue;
            if(Navigation.Crosses(delta,-h.Step,h.Half)) value+=h.Confidence;
            else if(Navigation.Crosses(delta,-h.Step,h.Half+new Vector2(32))) value+=.35f*h.Confidence;
        }
        foreach(var ray in layer.Rays) {
            float gap=ray.Clearance(point,default,half);
            if(gap<32) value+=(ray.Tracking>0?.25f:1)*Math.Clamp((32-gap)/32,0,1);
        }
        if(zones!=null) value+=zones.Check(point,default,half,t)*.5f;
        return layer.Cells[point]=Math.Min(1,value);
    }
    bool Open(Vector2 point) {
        if(!open.TryGetValue(point,out bool free)) open[point]=free=terrain.Open(point);
        return free;
    }
    float Exit(Layer layer,Vector2 p,Vector2 dir,int t) {
        if(!Open(p+dir*16) || !Open(p+dir*32) || !Open(p+dir*48)) return 1;
        return Math.Max(Pressure(layer,p+dir*16,t),Pressure(layer,p+dir*48,t));
    }
    // Compare holding this sector with leaving it horizontally or vertically.
    // A narrow dead end is most costly while the dash cannot be repeated.
    public float At(Vector2 pos,int t,bool rise,bool fall) {
        var layer=layers[t/Interval];
        // Keep the early and final terrain probes. Skip other slices when
        // even the nearest swept box misses the exits and their margin.
        if(t!=Interval && t!=Navigation.Horizon && layer.Rays.Count==0 && zones==null &&
           (pos.X<layer.Min.X-96 || pos.X>layer.Max.X+96 ||
            pos.Y<layer.Min.Y-96 || pos.Y>layer.Max.Y+96)) return 0;
        Vector2 offset=(pos-origin)/16;
        Vector2 p=origin+new Vector2(MathF.Round(offset.X),MathF.Floor(offset.Y))*16;
        if(!exits.TryGetValue((p,t),out var cell)) {
            cell=new(Pressure(layer,p,t),Exit(layer,p,-Vector2.UnitX,t),Exit(layer,p,Vector2.UnitX,t),
                Exit(layer,p,-Vector2.UnitY,t),Exit(layer,p,Vector2.UnitY,t));
            exits[(p,t)]=cell;
        }
        float best=Math.Min(cell.Left,cell.Right);
        if(rise) best=Math.Min(best,cell.Above);
        if(fall) best=Math.Min(best,cell.Below);
        return cell.Here+.65f*best+.18f*(cell.Left+cell.Right);
    }
}
