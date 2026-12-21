using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Xna.Framework;

namespace BossPilot;

// Record exceptions to open space. A fingerprint detects new queries on playback.
internal readonly record struct Probe(int Kind,Vector2 A,Vector2 B,bool Flag=false);
internal readonly record struct Answer(Probe Key,Vector2 Value);
internal sealed class ReplayTerrain : ITerrain {
    readonly ITerrain live;
    readonly Dictionary<Probe,Vector2> values;
    readonly List<Answer> answers;
    [ThreadStatic] static HashSet<Probe> seen;
    public ulong Trace=14695981039346656037UL;
    public ReplayTerrain(List<Answer> data,ITerrain source=null) {
        live=source;
        answers=data;
        if(live!=null) (seen??=new()).Clear();
        if (live==null) {
            values=new();
            foreach(var a in data) values[a.Key]=a.Value;
        }
    }
    Vector2 Read(Probe p,Vector2 result,Vector2 fallback=default) {
        Trace=unchecked((Trace^(uint)p.GetHashCode())*1099511628211UL);
        if (live==null) return values.TryGetValue(p,out var value)?value:fallback;
        if (result!=fallback && seen.Add(p)) answers.Add(new(p,result));
        return result;
    }
    bool Flag(Probe p,bool value,bool normal=false) =>
        Read(p,value?Vector2.One:default,normal?Vector2.One:default).X!=0;
    public Vector2 Clip(Vector2 c,Vector2 v,bool through=false) =>
        Read(new(0,c,v,through),live?.Clip(c,v,through)??v,v);
    public bool Open(Vector2 c)=>Flag(new(1,c,default),live?.Open(c)??true,true);
    public bool Sight(Vector2 a,Vector2 b)=>Flag(new(2,a,b),live?.Sight(a,b)??true,true);
    public bool Clear(float x,float y)=>Flag(new(3,new(x,y),default),live?.Clear(x,y)??true,true);
    public bool Support(float x,float y,int d)=>Flag(new(4,new(x,y),new(d,0)),live?.Support(x,y,d)??false);
    public bool Lava(Vector2 c)=>Flag(new(5,c,default),live?.Lava(c)??false);
    public bool TryDrop(Vector2 c,out float landing) {
        float y=0;
        bool ok=live!=null && live.TryDrop(c,out y);
        var v=Read(new(6,c,default),new(ok?1:0,y));
        landing=v.Y;
        return v.X!=0;
    }
    public bool HookPoint(Vector2 c,Vector2 aim,out Vector2 anchor) {
        Vector2 a=default;
        bool ok=live!=null && live.HookPoint(c,aim,out a);
        anchor=Read(new(7,c,aim),a);
        return Flag(new(8,c,aim),ok);
    }
}

internal readonly record struct Nearby(bool Projectile,int Slot,int Identity,int Type,int Damage,
    Vector2 Center,Vector2 Velocity,Vector2 Size,float Ai0,float Ai1,float Ai2,float Ai3);

// One immutable, shared tile window per sample. Bit 0: solid, 1: platform,
// 2: lava, 3: partial block, 4: outside the world.
internal sealed class TileWindow {
    public const int Side=112;
    public int X,Y;
    public ulong Tick;
    public byte[] Tiles=new byte[Side*Side];
    public static int Tile(float x)=>(int)MathF.Floor(x/16);
    public static TileWindow Sample(ulong tick,Vector2 center,Func<int,int,byte> read) {
        var w=new TileWindow {Tick=tick,X=Tile(center.X)-Side/2,Y=Tile(center.Y)-Side/2};
        for(int y=0;y<Side;y++)
            for(int x=0;x<Side;x++) w.Tiles[y*Side+x]=read(x+w.X,y+w.Y);
        return w;
    }
    public bool Contains(Vector2 center,int margin) {
        int x=Tile(center.X)-X,y=Tile(center.Y)-Y;
        return x>=margin && x<Side-margin && y>=margin && y<Side-margin;
    }
}

internal readonly record struct HitEvent(int Damage,Vector2 Position,Vector2 Velocity,
    int ProjectileType,int ProjectileSlot,int NpcSlot,int Other);
internal sealed class ReplayFrame {
    [JsonIgnore] public TileWindow Window;
    public int MapIndex=-1;
    public float EquippedDash;
    public bool EquippedShield;
    public List<Nearby> NearbyObjects=new();
    public int Weapon,Hook,HookCooldown,RocketTime,Direction;
    public ulong Tick,Trace;
    public int Life;
    public Motion State;
    public Vector2 Boss,Speed;
    public List<Hazard> Threats=new();
    [JsonIgnore] public List<Answer> Terrain=new();
    public List<Plan> Improvements=new();
    public List<WormTrail.Link> Links=new();
    public List<ShapeMap.Area> Areas=new();
    public List<ShapeMap.Cell> Cells=new();
    public BladeArc.Sample[] Arc;
    public Reserve? MobilityBefore,MobilityAfter;
    public int LowestMobility;
    public bool KeptRoute,SavedInput;
    public Move Decision;
    public float Risk;
    public bool CollisionFree,UsedImmunity;
    public Injury Expected;
    public Spacing Range;
    public ReplayFrame Copy() {
        var f=(ReplayFrame)MemberwiseClone();
        f.NearbyObjects=new(NearbyObjects);
        f.Improvements=new(Improvements);
        f.Links=new(Links);
        f.Areas=new(Areas);
        f.Cells=new(Cells);
        f.Threats=new(Threats);
        f.Terrain=new(Terrain);
        if(State.Rays!=null) f.State.Rays=new(State.Rays);
        return f;
    }
    public Move Run(Navigation nav,ITerrain live=null) {
        var world=new ReplayTerrain(Terrain,live);
        Motion m=live==null?Restore():State;
        return Choose(nav,world,m,live!=null);
    }
    public Motion Restore() {
        Motion m=State;
        if(Links.Count>0) {
            m.Worm=new(256);
            foreach(var j in Links) m.Worm.Add(j.Id,j.Parent,j.Position,j.Speed);
        }
        if(Areas.Count>0) {
            m.Zones=new();
            m.Zones.Restore(this);
        }
        if(Arc!=null) m.Attack=m.Attack with {Tool=m.Attack.Tool with {Arc=BladeArc.Restore(Arc)}};
        return m;
    }
    Move Choose(Navigation nav,ReplayTerrain world,Motion m,bool recording) {
        if(recording) Improvements.Clear();
        var move=nav.Choose(world,m,Boss,Speed,Threats,recording?Improvements:null);
        if(recording) {
            Links.Clear();
            Areas.Clear();
            Cells.Clear();
            m.Worm?.Snapshot(Links);
            m.Zones?.Snapshot(this);
            Arc=m.Attack.Tool.Arc?.Snapshot();
            State.Worm=null;
            State.Zones=null;
            State.Attack=m.Attack with {Tool=m.Attack.Tool with {Arc=null}};
            Decision=move;
            KeptRoute=nav.KeptRoute;
            SavedInput=nav.SavedInput;
            MobilityBefore=nav.CurrentReserve;
            MobilityAfter=nav.EndReserve;
            LowestMobility=nav.LowestReserve;
        }
        Trace=world.Trace;
        Range=nav.Range;
        Expected=nav.Expected;
        UsedImmunity=nav.UsedImmunity;
        Risk=nav.ChosenRisk;
        CollisionFree=nav.CollisionFree;
        return move;
    }
}

internal sealed class ReplayHistory {
    const int Limit=180;
    readonly ReplayFrame[] ring=new ReplayFrame[Limit];
    int next,count;
    TileWindow window;
    public void ObserveTiles(ReplayFrame f,Func<int,int,byte> read) {
        if(window==null || f.Tick-window.Tick>=12 || !window.Contains(f.State.Center,40))
            window=TileWindow.Sample(f.Tick,f.State.Center,read);
        f.Window=window;
    }
    public ReplayFrame Begin(ulong tick,Motion m,Vector2 boss,Vector2 speed,List<Hazard> threats,int life) {
        var f=ring[next]??=new();
        next=(next+1)%Limit;
        count=Math.Min(Limit,count+1);
        f.Window=null;
        f.EquippedDash=m.DashSpeed;
        f.EquippedShield=m.Shield;
        f.Tick=tick;
        f.Life=life;
        f.Boss=boss;
        f.Speed=speed;
        f.Terrain.Clear();
        f.NearbyObjects.Clear();
        f.Threats.Clear();
        f.Threats.AddRange(threats);
        var rays=f.State.Rays;
        if(m.Rays!=null) {
            rays??=new();
            rays.Clear();
            rays.AddRange(m.Rays);
            m.Rays=rays;
        }
        f.State=m;
        return f;
    }
    public ReplayFile Capture(ulong tick,string hit) {
        var file=new ReplayFile { Hit=hit,Tick=tick };
        for(int i=count;i>0;i--) {
            var f=ring[(next+Limit-i)%Limit];
            if(tick<f.Tick || tick-f.Tick>=Limit) continue;
            var frame=f.Copy();
            if(frame.Window!=null) {
                if(file.Maps.Count==0 || file.Maps[^1]!=frame.Window) file.Maps.Add(frame.Window);
                frame.MapIndex=file.Maps.Count-1;
            }
            file.Frames.Add(frame);
        }
        return file;
    }
}

internal sealed class ReplayFile {
    public int Format;
    public string Hit;
    public HitEvent? Event;
    public List<TileWindow> Maps=new();
    public ulong Tick;
    public List<ReplayFrame> Frames=new();
    static readonly JsonSerializerOptions Options=new() {
        IncludeFields=true,IgnoreReadOnlyProperties=true,
        NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals
    };
    public void Save(Stream output) {
        Format=1;
        using var zip=new GZipStream(output,CompressionLevel.Fastest,true);
        using var writer=new BinaryWriter(zip,System.Text.Encoding.UTF8,true);
        writer.Write("BPR1");
        writer.Write(Frames.Count);
        foreach(var f in Frames) {
            writer.Write(f.Terrain.Count);
            foreach(var a in f.Terrain) {
                writer.Write((byte)a.Key.Kind);
                writer.Write(a.Key.Flag);
                writer.Write(a.Key.A.X);
                writer.Write(a.Key.A.Y);
                writer.Write(a.Key.B.X);
                writer.Write(a.Key.B.Y);
                writer.Write(a.Value.X);
                writer.Write(a.Value.Y);
            }
        }
        writer.Flush();
        JsonSerializer.Serialize(zip,this,Options);
    }
    public static ReplayFile Load(Stream input) {
        using var zip=new GZipStream(input,CompressionMode.Decompress,true);
        using var reader=new BinaryReader(zip,System.Text.Encoding.UTF8,true);
        if(reader.ReadString()!="BPR1") throw new InvalidDataException("Invalid replay");
        int count=reader.ReadInt32();
        if((uint)count>180) throw new InvalidDataException("Invalid frame count");
        var terrain=new List<Answer>[count];
        Vector2 Pair()=>new(reader.ReadSingle(),reader.ReadSingle());
        for(int i=0;i<count;i++) {
            terrain[i]=new();
            int n=reader.ReadInt32();
            if((uint)n>1000000) throw new InvalidDataException("Invalid probe count");
            for(int j=0;j<n;j++) {
                int kind=reader.ReadByte();
                bool flag=reader.ReadBoolean();
                terrain[i].Add(new(new(kind,Pair(),Pair(),flag),Pair()));
            }
        }
        var file=JsonSerializer.Deserialize<ReplayFile>(zip,Options);
        if(file?.Format!=1 || file.Frames==null || file.Frames.Count!=count)
            throw new InvalidDataException("Unsupported BossPilot replay");
        if(file.Maps==null || file.Maps.Count>count) throw new InvalidDataException("Invalid map count");
        foreach(var w in file.Maps)
            if(w?.Tiles?.Length!=TileWindow.Side*TileWindow.Side) throw new InvalidDataException("Invalid tile window");
        for(int i=0;i<count;i++) {
            var frame=file.Frames[i];
            frame.Terrain=terrain[i];
            if(frame.MapIndex < -1 || frame.MapIndex>=file.Maps.Count) throw new InvalidDataException("Invalid map index");
            if(frame.MapIndex>=0) frame.Window=file.Maps[frame.MapIndex];
        }
        return file;
    }
}
