// SPDX-License-Identifier: AGPL-3.0-only
// FRU Personal · NAUR DPS. Based on the LesBin presentations, the Splatoon
// guides by NightmareXIV, Garume, mirage, redmoon, Smoothtalk and Errer, and the
// personal Dancing Mad display. See personal/README.md for sources.
// Ice Veil targeting adapted from Garume's P2 AutoTargetCrystal and FRU Crystal Priority.
// P5 geometry adapted from the personal Pandora guide and awgil/ffxiv_bossmod.
// The original BSD-3-Clause notice is included with the P5 code below.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.Config;
using ECommons;
using ECommons.Configuration;
using ECommons.CSExtensions;
using ECommons.DalamudServices;
using ECommons.GameFunctions;
using ECommons.GameFunctions.VirtualTableClassifier;
using ECommons.GameHelpers;
using ECommons.Hooks;
using ECommons.Hooks.ActionEffectTypes;
using ECommons.ImGuiMethods;
using ECommons.Logging;
using ECommons.PartyFunctions;
using FFXIVClientStructs.FFXIV.Client.Game;
using Splatoon;
using Splatoon.Serializables;
using Splatoon.SplatoonScripting;
using Splatoon.SplatoonScripting.Priority;
using Splatoon.Utility;
using NativeActionType = FFXIVClientStructs.FFXIV.Client.Game.ActionType;
using NativeBattleChara = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;

namespace FRU.Personal;

public sealed class FRU_Personal : SplatoonScript
{
    public override HashSet<uint> ValidTerritories => [1238,179];
    public override Metadata Metadata => new(17,"NAUR personal guide | based on NightmareXIV, Garume, mirage, redmoon, Smoothtalk, Errer and awgil");

    // Keep the saved AnoMech values independent of the live position picker.
    public enum Dps { R2, R1, M1, M2 }
    public enum LiveDps { Auto, M1, M2, R1, R2 }
    public enum BoundPlan { Fixed_tethers, Role_only }
    public enum CrystalMode { Off, Lights_only, Veil_only, Lights_then_Veil }
    public enum PreviewColor { Pink, Gold, White }
    public sealed class Config
    {
        public Dps Slot=Dps.R2;
        public LiveDps LiveSlot=LiveDps.Auto;
        public BoundPlan Bound=BoundPlan.Fixed_tethers;
        public CrystalMode CrystalTarget=CrystalMode.Lights_then_Veil;
        public bool RoleConga, Preview=true, Countdowns=true, LogCues=true, GazeArrow=true, AutoFaceReturn=true;
        public bool LightPartyStacks, RemindManaward=true;
        public bool Mitigation=true, MitigationOnly;
        public bool Distance=true;
        public PreviewColor FollowUp=PreviewColor.Pink;
    }
    Config C => Controller.GetConfig<Config>();
    public override void OnSettingsDraw()
    {
        var c=C;
        if (Practice) {
            Dps before=c.Slot;
            ImGuiEx.EnumCombo("AnoMech DPS slot",ref c.Slot);
            if (before!=c.Slot && !betweenPulls) OnReset();
        } else {
            ImGuiEx.EnumCombo("DPS position",ref c.LiveSlot);
            ImGui.TextUnformatted("Auto · follow /splatoon p");
        }
        bool locked=!Practice && zone==Svc.ClientState.TerritoryType && inPull && liveSlot.HasValue;
        if (BasePlayer is { } me && (locked || Svc.Party.Length==8)) {
            // After a wipe, sample the next pull without rearming the encounter.
            long stamp=Environment.TickCount64;
            if (stamp>=assignmentAt || assignmentSlot!=c.Slot || assignmentChoice!=c.LiveSlot ||
                assignmentPlayer!=me.EntityId || assignmentSolo!=Practice) {
                if (locked) {
                    assignment=$"Locked: {liveSlot} · changes apply next pull.\n"+AssignmentStatus(liveSlot,me.EntityId,seats);
                } else {
                    Span<uint> roster=stackalloc uint[8];
                    ResolveSeats(roster,me.EntityId);
                    if (Practice) assignment=Seat(c.Slot)>=0 && roster[Seat(c.Slot)]==me.EntityId
                        ? "Party check: solo roster matched." : "Check the NA solo roster and DPS slot.";
                    else {
                        var slot=SelectedSlot(c.LiveSlot,PrioritySlot(me.EntityId,roster));
                        assignment=(slot.HasValue?$"Current: {slot}\n":"CHECK /splatoon p\n")+AssignmentStatus(slot,me.EntityId,roster);
                    }
                }
                assignmentAt=stamp+250;
                assignmentSlot=c.Slot;
                assignmentChoice=c.LiveSlot;
                assignmentPlayer=me.EntityId;
                assignmentSolo=Practice;
            }
            ImGui.TextUnformatted(assignment);
        } else ImGui.TextUnformatted(Practice?"Party check: start a solo drill.":"CHECK /splatoon p · join a full party.");
        ImGui.Checkbox("Live DPS mitigation · FRU Mit but Good",ref c.Mitigation);
        ImGui.Checkbox("Mitigation only · no movement, facing or targeting",ref c.MitigationOnly);
        if (c.Mitigation) ImGui.TextUnformatted("Live only · match /splatoon p · fake melee use Addle on their Feint timings.");
        if (c.MitigationOnly) {
            ImGui.TextUnformatted("No practice or replay guidance. Leave this off for the unified guide.");
            return;
        }
        ImGuiEx.EnumCombo("Bound of Faith",ref c.Bound);
        ImGui.TextUnformatted(c.Bound==BoundPlan.Fixed_tethers ? "Short tether south, long north. T1 / M1 flex." :
            "Supports north, DPS south. T1 / M1 flex with highest-priority tether.");
        ImGui.Checkbox("Fall of Faith · alternate role conga",ref c.RoleConga);
        ImGui.TextUnformatted(c.RoleConga ? "West to east: H1 H2 T1 T2 M1 M2 R1 R2." :
            "West to east: R1 H1 M1 T1 T2 M2 H2 R2.");
        ImGui.TextUnformatted(Practice ? "AnoMech: use the NA strategies and match the DPS slot." :
            "Match all eight slots in /splatoon p. P2: Partner Swap, 4/4 + E/W.");
        if (!Practice) {
            ImGuiEx.EnumCombo("P2 · Ice Veil targeting (live only)",ref c.CrystalTarget);
            if (c.CrystalTarget!=CrystalMode.Off)
                ImGui.TextUnformatted("Uses your DPS position. Leave separate crystal targeting scripts off.");
        }
        ImGui.TextUnformatted("P3: G1 adjusts · multi-swap Water · static spreads.");
        ImGui.TextUnformatted("P4: healer NW · Early Pop · G1 left / G2 right facing out.");
        ImGui.Checkbox("P4 · 4:4 Akh Morn (G1 north, G2 south)",ref c.LightPartyStacks);
        ImGui.TextUnformatted(Practice ? "P4 NA drills use center for DPS." : "Leave off for P4 center stacks (7:1 or 6:2).");
        ImGui.TextUnformatted("P5: First tower south · G1 left / G2 right · lines T-M-R-H.");
        if (!Practice) ImGui.Checkbox("BLM · Manaward before Quietus at 45% HP or less",ref c.RemindManaward);
        ImGui.Checkbox("Shining Armor / Return · blue facing arrow",ref c.GazeArrow);
        ImGui.Checkbox("Automatically face before Return (live P3 only)",ref c.AutoFaceReturn);
        if (c.AutoFaceReturn) ImGui.TextUnformatted("Needs saved Shadoweye positions and Automatically face target when using action.");
        ImGui.Checkbox("Distance left to the destination (yalms)",ref c.Distance);
        ImGui.TextUnformatted("Amber ring = assigned spot only. Check the path before moving.");
        ImGui.Checkbox("Small next spot (no arrow)",ref c.Preview);
        if (c.Preview) ImGuiEx.EnumCombo("Follow-up color",ref c.FollowUp);
        ImGui.Checkbox("Countdown on current cue",ref c.Countdowns);
        if (c.Countdowns) ImGui.TextUnformatted("BY = get there · HIT = resolution · LOCK = facing · NEXT = wait");
        ImGui.Checkbox("Log personal cue changes locally",ref c.LogCues);
    }

    internal const uint Boss=0x459B, Image=0x459C;
    internal static readonly Vector2 Centre=new(100,100);
    internal static Vector2 Rotate(Vector2 v,float radians) => Vector2.Transform(v,Matrix3x2.CreateRotation(radians));
    internal static Vector2 Clock(int octant,float radius) => Centre+Rotate(new(0,-radius),octant*(MathF.PI/4));
    internal static bool Inside(Vector2 p) => Vector2.DistanceSquared(p,Centre)<400;
    static Vector2 Xz(Vector3 p) => new(p.X,p.Z);
    internal static Vector2? PlayerAt(uint id)
    {
        if (id==0 || id.GetObject() is not IPlayerCharacter { IsDead:false } pc) return null;
        var p=Xz(pc.Position);
        return Inside(p)?p:null;
    }
    internal static int Seat(Dps slot) => slot switch { Dps.M1=>4, Dps.M2=>5, Dps.R1=>6, Dps.R2=>7, _=>-1 };
    internal const float HoldSlack=.15f;
    internal enum Deadline { Auto, Move, Resolve, Face }
    internal enum AimCheck { None, Beam, Eyes }
    internal readonly record struct Cue(string Text,Vector2? To=null,Vector2? Later=null,string After="",
        long Due=0,bool KeepMoving=false,float Arrival=.4f,Vector2? Look=null,
        Deadline Timer=Deadline.Auto,AimCheck Check=AimCheck.None,
        long PreviewAt=0,bool Rapid=false,Vector2? Bend=null,Vector2? Bend2=null)
    {
        // A bend is part of this move. Later is a separate move that
        // cannot start until the current mechanic releases.
        internal Cue Via(Vector2 first,Vector2? second=null) =>
            this with { Bend=first, Bend2=second, KeepMoving=true };

        // A known assignment is useful even when we can't certify the walk.
        // This is never permission to cross a hazard or an arrival verdict.
        internal bool MarkerOnly { get; init; }
        internal Vector2? Candy { get; init; }
        internal Cue MarkOnly(string warning) => this with {
            Text=Text.Length==0?warning:Text+" · "+warning, MarkerOnly=true, Timer=Deadline.Resolve,
            Later=null, After="", Bend=null, Bend2=null, KeepMoving=false, Candy=null
        };
    }

    // Draw a single logical destination. The second stroke is its contrast
    // outline, not another instruction. No AoEs, bait lines or party labels.
    const uint Mint=0xFFE1FF5A, Ink=0xFF211208, Amber=0xFF45CCFF, Pink=0xFFD85BFF;
    public override void OnSetup()
    {
        Register("AfterOutline",Ink,.65f,11);
        Register("After",Pink,.65f,6);
        Register("CandyOutline",Ink,Tides.CandyRadius,14);
        Controller.RegisterElement("Candy",new Element(0) {
            Enabled=false, radius=Tides.CandyRadius, thicc=8, color=0xFF00FFFF,
            Filled=true, fillIntensity=.22f, tether=false
        });
        Register("Outline",Ink,.6f,12);
        Register("Move",Mint,.6f,7);
        Register("Message",Amber,0,0);
        foreach (var name in new[]{"Look","LookLeft","LookRight"})
            Controller.RegisterElement(name,new Element(2) { Enabled=false,radius=0,thicc=6,color=0xFFFFB858,tether=false });
    }
    void Register(string key,uint color,float radius,int stroke) => Controller.RegisterElement(key,new Element(0) {
        Enabled=false, radius=radius, Filled=false, thicc=stroke, color=color,
        overlayBGColor=0xED211208, overlayTextColor=key=="Move"?0xFFFFFFFF:color,
        overlayVOffset=key=="Message"?1.8f:1f, overlayFScale=key=="After"?.9f:1.05f
    });
    (uint Ring,uint Text)? moveColors;
    void Show(string key,Vector2 p,string text="",bool tether=false,float? radius=null,uint? tint=null)
    {
        if (!Controller.TryGetElementByName(key,out var e)) return;
        if (radius is float r) e.radius=r;
        if (tint is uint color) {
            if (key=="Move") moveColors??=(e.color,e.overlayTextColor);
            e.color=e.overlayTextColor=color;
        } else if (key=="Move" && moveColors is { } saved) {
            (e.color,e.overlayTextColor)=saved;
            moveColors=null;
        }
        e.SetRefPosition(new Vector3(p.X,0,p.Y));
        e.tether=tether;
        e.LineEndA=tether && key=="Move"?LineEnd.Arrow:default;
        e.overlayText=text;
        e.Enabled=true;
    }
    // Point along the first clear leg. The quieter continuation leads
    // to the same destination ring; a corner is never a second stop.
    readonly List<(Element Border,Element Line)> routeLines=[];
    float Leg(int index,Vector2 from,Vector2 to,bool measure)
    {
        if (index==routeLines.Count) {
            var border=new Element(2) { radius=0,thicc=index==0?14:6,color=Ink };
            var line=new Element(2) { radius=0,thicc=index==0?8:3,color=Mint,LineEndA=index==0?LineEnd.Arrow:default };
            Controller.RegisterElement($"RouteOutline{index}",border);
            Controller.RegisterElement($"Route{index}",line);
            routeLines.Add((border,line));
        }
        var (outline,stroke)=routeLines[index];
        var a=new Vector3(from.X,0,from.Y);
        var b=new Vector3(to.X,0,to.Y);
        outline.SetOffPosition(a); stroke.SetOffPosition(a);
        outline.SetRefPosition(b); stroke.SetRefPosition(b);
        outline.Enabled=stroke.Enabled=true;
        return measure?Vector2.Distance(from,to):0;
    }

    int Walk(in Cue cue,Vector2 here,Vector2 goal,bool measure)
    {
        if (cue.Bend is not Vector2 a)
            return measure?(int)MathF.Ceiling(Vector2.Distance(here,goal)):0;
        float length=Leg(0,here,a,measure);
        if (cue.Bend2 is Vector2 b) {
            length+=Leg(1,a,b,measure);
            length+=Leg(2,b,goal,measure);
        } else length+=Leg(1,a,goal,measure);
        return (int)MathF.Ceiling(length);
    }

    Vector2? previewed;
    string? previewLabel;
    void Preview(in Cue cue,Vector2 here,long t,Config c)
    {
        // The active countdown can be earlier than the actual handoff.
        // Gate only a new preview, never the move itself or a valid ring
        // the player is already using.
        long release=cue.PreviewAt!=0?cue.PreviewAt:cue.Due;
        if (!c.Preview || cue.Later is not Vector2 next || !Inside(next) ||
            Vector2.DistanceSquared(next,cue.To??here)<=2.25f ||
            release>0 && release-t<=400 && (next!=previewed || cue.After!=previewLabel)) {
            previewed=null;
            return;
        }
        Show("AfterOutline",next);
        Show("After",next,cue.After,tint:c.FollowUp switch {
            PreviewColor.Gold=>0xFF37E1FF, PreviewColor.White=>0xFFFFFFFF, _=>Pink
        });
        previewed=next;
        previewLabel=cue.After;
    }

    Vector2 lastBearing;
    // Facing is a short blue chevron, never a second destination. Reuse
    // the one existing caption for the correction and the countdown.
    string Facing(Vector2 here,Vector2 direction,bool rewind)
    {
        float length=3.5f;
        if (!Inside(here+length*direction)) {
            float along=Vector2.Dot(here-Centre,direction);
            length=.95f*(MathF.Sqrt(along*along+400-Vector2.DistanceSquared(here,Centre))-along);
        }
        var tip=here+length*direction;
        var wing=direction*Math.Min(1f,.45f*length);
        var side=new Vector2(-wing.Y,wing.X)*.72f;
        void Line(string key,Vector2 from)
        {
            if (!Controller.TryGetElementByName(key,out var line)) return;
            line.SetRefPosition(new Vector3(tip.X,0,tip.Y));
            line.SetOffPosition(new Vector3(from.X,0,from.Y));
            line.Enabled=true;
        }
        Line("Look",here); Line("LookLeft",tip-wing-side); Line("LookRight",tip-wing+side);
        if (BasePlayer is not { } pc || !float.IsFinite(pc.Rotation)) return rewind?"FACE OUT":"LOOK AWAY";
        var facing=Forward(pc.Rotation);
        float dot=Vector2.Dot(facing,direction);
        if (dot>=(rewind?ReturnAligned:.70710678f)) return rewind?"RETURN · ALIGNED":"LOOK · ALIGNED";
        // Near 180 degrees either turn is fine. Retain only the displayed
        // choice, never the chevron, alignment check or automatic heading.
        const float cos5=.9961947f;
        string left=rewind?"RETURN · TURN LEFT":"LOOK · TURN LEFT";
        string right=rewind?"RETURN · TURN RIGHT":"LOOK · TURN RIGHT";
        bool same=dot<=-cos5 && Vector2.Dot(lastBearing,direction)>=cos5;
        lastBearing=direction;
        if (same && (lastText==left || lastText==right)) return lastText;
        return facing.X*direction.Y-facing.Y*direction.X<-.0001f?left:right;
    }
    const float ReturnAligned=.995f;
    Vector2? held;
    float heldArrival;
    string? lastText,lastClock;
    string caption="",label="";
    int lastTick,lastYards,pendingYards,lastWater;
    bool lastHold;
    long pendingSince;
    Vector2? lastTarget,lastBend,lastBend2;

    // Compare what changed on screen, not each yard, timer tick or
    // frame's position for a hold at our feet.
    readonly record struct Shown(Dps? Slot,string Text,Vector2? To,bool Hold,bool Marker,
        Vector2? Bend,Vector2? Bend2,Vector2? Next,string? After,string? Clock,bool Water,Vector2? Look);
    Shown? logged;
    long loggedDue;

    void ClearDisplay()
    {
        if (logged is Shown prior && C.LogCues)
            PluginLog.Information($"[FRU personal] {prior.Slot?.ToString()??"?"} {last} cue ended");
        logged=null;
        held=lastTarget=previewed=null;
        lastText=null;
        lastYards=pendingYards=0;
    }

    // Filter one-yalm oscillation only on a steady walk. A new destination,
    // shortcut, urgent dodge or arrival always takes effect this frame.
    int DistanceLabel(in Cue cue,long t,int yards,bool changed)
    {
        if (!changed && !cue.Rapid && yards>0 && lastYards>0 && Math.Abs(yards-lastYards)==1 &&
            (cue.Due==0 || cue.Due-t>400) && cue.To==lastTarget && cue.Bend==lastBend && cue.Bend2==lastBend2) {
            if (pendingYards!=yards) { pendingYards=yards; pendingSince=t; }
            if (t-pendingSince<200) return lastYards;
        }
        lastTarget=cue.To; lastBend=cue.Bend; lastBend2=cue.Bend2;
        pendingYards=0;
        return yards;
    }
    // Only the local status owns this clock. A party stack deadline can
    // differ from our own Water, particularly during Apocalypse.
    int PersonalWater()
    {
        if (third is not { Lost:false } && fourth is not { Lost:false, Step:DuoStep.Song or DuoStep.Time }) return 0;
        if (BasePlayer is not { } me || Raising(me) || EffectiveSlot is not Dps slot ||
            Practice && (Seat(slot)<0 || seats[Seat(slot)]!=me.EntityId)) return 0;
        foreach (var s in me.StatusList)
            if (s.StatusId==2461 && s.RemainingTime is >0 and <=45)
                return (int)MathF.Ceiling(s.RemainingTime*1000);
        return 0;
    }

    void Render(Cue? output,Vector2 here,long t,Config c)
    {
        int water=c.Countdowns?PersonalWater():0;
        if (water>0 && output==null) output=new Cue("WATER");
        if (output is not Cue cue) { ClearDisplay(); return; }
        if (cue.To is Vector2 bad && !Inside(bad)) cue=new("CHECK POSITION");
        else if (cue.Bend is Vector2 a && !Inside(a) || cue.Bend2 is Vector2 b && !Inside(b))
            cue=cue.MarkOnly("CHECK PATH");
        // During an overlapping dodge, keep the facing instruction in the
        // movement caption. Never draw two competing directions.
        Vector2? look=null;
        if (cue.To==null && cue.Look is Vector2 aim && c.GazeArrow && aim.LengthSquared() is >.99f and <1.01f) {
            look=aim;
            string facing=Facing(here,aim,third?.Flow!=null);
            if (cue.Check==AimCheck.None) cue=cue with { Text=facing };
        }
        // A change of precision at the same point is a new arrival, not
        // permission to carry a wide stack's drift into a tight bait.
        float r=cue.Arrival+(cue.To==held && heldArrival==cue.Arrival ? HoldSlack : 0);
        bool hold=!cue.MarkerOnly && !cue.KeepMoving && cue.To is Vector2 dest && Vector2.DistanceSquared(here,dest)<=r*r;
        held=hold?cue.To:null;
        heldArrival=cue.Arrival;
        long left=cue.Due-t;
        int tick=c.Countdowns && cue.Due>0 && left is >0 and <=10000 ? (int)((left+99)/100) : 0;
        string clock=cue.Timer switch {
            Deadline.Face=>"LOCK",
            Deadline.Resolve=>"HIT",
            Deadline.Move=>hold?"NEXT":"BY",
            _ when cue.To!=null=>hold?"HIT":"BY",
            _=>cue.Look!=null?"LOCK":"NEXT"
        };
        if (water>0 && tick>0 && Math.Abs(left-water)<=350 && cue.Text.Contains("WATER",StringComparison.Ordinal))
            water=0;
        int waterSeconds=(water+999)/1000;
        bool changed=lastText!=cue.Text || lastHold!=hold || lastClock!=clock;
        int yards=!hold && !cue.MarkerOnly && cue.To is Vector2 end?Walk(cue,here,end,c.Distance):0;
        yards=DistanceLabel(cue,t,yards,changed);
        Preview(cue,here,t,c);
        bool update=changed || lastYards!=yards;
        if (update) {
            lastText=cue.Text; lastHold=hold; lastClock=clock; lastYards=yards;
            string text=hold && !cue.Text.Contains("HOLD",StringComparison.OrdinalIgnoreCase)?"HOLD · "+cue.Text:cue.Text;
            caption=yards>0?$"{text} · {yards}y":text;
        }
        if (update || lastTick!=tick || lastWater!=waterSeconds) {
            lastTick=tick;
            lastWater=waterSeconds;
            label=tick==0?caption:$"{caption} · {clock} {tick/10}.{tick%10}s";
            if (waterSeconds!=0) label=label=="WATER"?$"WATER {waterSeconds}s":$"{label} · WATER {waterSeconds}s";
        }
        if (cue.To is Vector2 p) {
            // Keep both strokes concentric. The preview starts at least
            // 1.5y away; never let a large stack ring cover its rim.
            float radius=Math.Min(.85f,cue.Arrival+(hold?HoldSlack:0));
            if (cue.Candy is Vector2 pool) {
                // Highlight the beacon, not the safe lip. Keep just one ring
                // when they coincide, and a small mint aim point otherwise.
                Show("CandyOutline",pool);
                Show("Candy",pool);
                radius=p==pool?0:.25f;
            }
            bool direct=!hold && !cue.MarkerOnly && cue.Bend==null;
            Show("Outline",p,tether:direct,radius:radius);
            Show("Move",p,label,direct,radius,cue.MarkerOnly?Amber:null);
        } else {
            Show("Message",here,label);
            if (Controller.TryGetElementByName("Message",out var message))
                message.overlayTextColor=cue.Text is "LOOK · ALIGNED" or "RETURN · ALIGNED"?0xFF79EF6C:Amber;
        }
        if (!c.LogCues) { logged=null; return; }
        var shown=new Shown(EffectiveSlot,cue.Text,hold && cue.To==here?null:cue.To,hold,cue.MarkerOnly,
            cue.Bend,cue.Bend2,previewed,previewed==null?null:previewLabel,tick==0?null:clock,waterSeconds!=0,look);
        if (logged==shown && Math.Abs(cue.Due-loggedDue)<100) return;
        logged=shown; loggedDue=cue.Due;
        bool arrow=cue.To!=null && !hold && !cue.MarkerOnly;
        string route=cue.Bend==null?"":$" via={cue.Bend:F1}";
        if (cue.Bend2!=null) route+=$" via={cue.Bend2:F1}";
        PluginLog.Information($"[FRU personal] {shown.Slot?.ToString()??"?"} {t} {label} here={here:F1} to={cue.To:F1} next={previewed:F1} arrow={arrow} marker={cue.MarkerOnly} due={cue.Due} clock=[{shown.Clock}] after=[{shown.After}] look={look:F2}{route}");
    }

    // FRU Mit but Good, phase tabs I–L. Only schedule a new button press,
    // not each hit it covers. Times in ms from the confirmed boss cast.
    readonly record struct MitWindow(uint Source,uint Boss,uint Cast,long At,long Until);
    MitWindow? mit;
    long mitReady;
    long? cyclonicAt,fallAt,boxAt;
    (uint Action,uint Boss,int Tick) mitLabel;
    string mitText="";

    static (uint Action,string Name,uint Debuff) MitSkill(Dps slot,uint job) => (slot,job) switch {
        (Dps.R1,23)=>(7405,"TROUBADOUR",0),
        (Dps.R1,31)=>(16889,"TACTICIAN",0),
        (Dps.R1,38)=>(16012,"SHIELD SAMBA",0),
        (Dps.M1 or Dps.M2,20 or 22 or 30 or 34 or 39 or 41)=>(7549,"FEINT",1195),
        (Dps.M1 or Dps.M2 or Dps.R2,25 or 27 or 35 or 42)=>(7560,"ADDLE",1203),
        _=>default
    };

    bool ConfirmedSlot(Dps slot) => PrioritySlot(player,seats)==slot && Svc.Party.Length==8;
    static bool Raising(IPlayerCharacter me) => me.IsDead || me.CurrentHp==0 || me.HasStatus(418) || me.HasStatus(2648);

    void MitCast(long t,uint source,uint id,uint boss)
    {
        if (zone!=1238 || replay || !inPull || source.GetObject() is not IBattleNpc npc || npc.BaseId!=boss) return;
        if (id is 40144 or 40148) cyclonicAt=t;
        if (id is 40137 or 40140) fallAt=t;
        if (id==40326) boxAt=t;
        if (liveSlot is not Dps slot || !ConfirmedSlot(slot) || !C.Mitigation ||
            BasePlayer is not { } me || Raising(me)) return;

        // The same Glory, Banish and Pulsar cast IDs occur twice. Require
        // the preceding mechanic, not a count that drifts on lost packets.
        (int at,int end)=(id,slot) switch {
            (40144 or 40148,Dps.M1 or Dps.R1)=>(4000,6100),
            (40170,Dps.M2 or Dps.R2) when t-cyclonicAt is >=65000 and <=82000 && fallAt==null=>(2000,4500),
            (40137 or 40140,Dps.R1)=>(16500,18000),
            (40170,Dps.M1) when t-fallAt is >=20000 and <=28000=>(3300,4500),

            // Slap gives advance notice; Mirror Image owns the press.
            (40191,Dps.M2 or Dps.R2)=>(15700,18700),
            (40180,Dps.M2 or Dps.R2)=>(0,3000),
            (40197,Dps.R1)=>(18500,20100),
            (40210,Dps.M1)=>(2000,4500),
            (40220 or 40221,Dps.M2 or Dps.R2) when second?.Mirrors!=null && t-second.Start is >=24000 and <=33000=>(2000,4500),
            (40212,Dps.R1)=>(18000,21300),
            (40224,Dps.M1)=>(7000,9500),

            (40266,Dps.M1 or Dps.R2)=>(4000,9500),
            (40266,Dps.R1)=>(19000,21300),
            (40286,Dps.M2)=>(1000,2500),
            (40282,Dps.M1 or Dps.R1 or Dps.R2) when third?.Apoc!=null && t-third.ApocAt is >=32000 and <=38000=>(3600,4500),

            // Only one of each paired cast is the assigned target. The
            // second set may only come off cooldown during Morn Afah.
            (40247,Dps.M1 or Dps.R1) when fourth?.Stacks!=null=>(2000,13600),
            (40298,Dps.M2 or Dps.R2) when fourth?.Time!=null=>(6000,9500),

            (40306,Dps.M1) when boxAt==null || t-boxAt>30000=>(3000,5500),
            (40326,Dps.M1)=>(10000,11500),
            (40310,Dps.M2 or Dps.R2) when fifth?.Blades!=null && fifth.BossId==source=>(5000,7500),
            (40316,Dps.R1)=>(6000,6600),
            _=>(0,0)
        };
        if (end==0 || mit is { } w && w.Source==source && w.Cast==id && Math.Abs(w.Until-t-end)<1000) return;
        mit=new(source,boss,id,t+at,t+end);
    }

    void MitUsed(uint id,ActionEffectSet set)
    {
        if (!inPull || replay || zone!=1238 || set.Source?.EntityId!=player || BasePlayer is not { } me ||
            liveSlot is not Dps slot || MitSkill(slot,me.ClassJob.RowId).Action!=id) return;
        long t=Environment.TickCount64;
        if (t+1000<mitReady) return;
        mitReady=t+90000;
        mit=null;
    }

    bool MitPhase(uint boss) => boss switch {
        Boss=>!p1Over, Shiva=>!p2Over, Oracle=>!p3Over, Ryne or Gaia=>!p4Over, Pandora=>!finished, _=>false
    };
    public override void OnEnable() => Svc.PluginInterface.UiBuilder.Draw+=DrawMitigation;

    // Quietus hits the whole party about two seconds before Return is
    // saved. The local Delay Return status, not a Quietus icon, is the clock.
    static unsafe bool CanWard(IPlayerCharacter me)
    {
        if (me.ClassJob.RowId!=25 || me.CurrentHp>me.MaxHp*.45f || me.HasStatus(168)) return false;
        foreach (var s in me.StatusList) {
            if (s.StatusId!=4208 || s.RemainingTime is not (>2.05f and <=7)) continue;
            var actions=ActionManager.Instance();
            return actions!=null && actions->GetActionStatus(NativeActionType.Action,157)==0;
        }
        return false;
    }

    unsafe void DrawMitigation()
    {
        if (mit==null && fourth?.Time==null) return;
        if (Svc.ClientState.TerritoryType!=1238 || replay || Svc.Condition[ConditionFlag.DutyRecorderPlayback] ||
            finished || BasePlayer is not { } me || me.EntityId!=player || Raising(me)) {
            mit=null;
            return;
        }
        long t=Environment.TickCount64;
        // The standalone CT script owns this reminder in companion mode.
        if (fourth is { Time:not null, Solo:false, WardClosed:false, Lost:false } ct &&
            t-ct.Start is >=35000 and <44000 && !C.MitigationOnly && C.RemindManaward &&
            Inside(Xz(me.Position)) && CanWard(me)) {
            DrawBadge(me,"MANAWARD · QUIETUS",true);
            return;
        }
        if (mit is not { } w) return;
        if (t>=w.Until || !C.Mitigation || !MitPhase(w.Boss) || liveSlot is not Dps slot || !ConfirmedSlot(slot)) {
            mit=null;
            return;
        }
        long press=Math.Max(w.At,mitReady);
        if (press>=w.Until || press-t>10000 || !Inside(Xz(me.Position))) return;
        var skill=MitSkill(slot,me.ClassJob.RowId);
        if (skill.Action==0 || me.HasStatus(4163) || me.HasStatus(2304) || me.HasStatus(1150)) return;

        // The native recast also covers a reload or a missed local effect.
        var am=ActionManager.Instance();
        const NativeActionType action=NativeActionType.Action;
        if (am!=null && am->IsRecastTimerActive(action,skill.Action)) {
            float left=am->GetRecastTime(action,skill.Action)-am->GetRecastTimeElapsed(action,skill.Action);
            press=Math.Max(press,t+(long)Math.Ceiling(left*1000));
        }
        if (press>=w.Until || press-t>10000) return;
        if (skill.Debuff!=0) {
            if (w.Source.GetObject() is not IBattleNpc { IsTargetable:true, IsDead:false, CurrentHp:>0 } target ||
                target.BaseId!=w.Boss) return;
            foreach (var status in target.StatusList) {
                if (status.StatusId==775) return;
                if (status.StatusId!=skill.Debuff) continue;
                if (status.RemainingTime<=0) return;
                press=Math.Max(press,t+(long)Math.Ceiling(status.RemainingTime*1000));
            }
        } else {
            foreach (var status in me.StatusList) {
                if (status.StatusId is not (1826 or 1934 or 1951)) continue;
                if (status.RemainingTime<=0) return;
                press=Math.Max(press,t+(long)Math.Ceiling(status.RemainingTime*1000));
            }
        }
        if (press>=w.Until || press-t>10000) return;
        int tick=press>t?(int)((press-t+99)/100):0;
        if (mitLabel!=(skill.Action,w.Boss,tick)) {
            string target=skill.Debuff==0?"":w.Boss switch { Ryne=>" SHIVA", Gaia=>" GAIA", _=>"" };
            mitText=tick==0?$"{skill.Name}{target} NOW":$"{skill.Name}{target} · {tick/10}.{tick%10}s";
            mitLabel=(skill.Action,w.Boss,tick);
        }

        DrawBadge(me,mitText,tick==0);
    }

    // One compact badge, separate from the movement layer.
    static unsafe void DrawBadge(IPlayerCharacter me,string text,bool now)
    {
        var view=ImGui.GetMainViewport();
        float font=ImGui.GetFontSize(), ui=font/16f;
        var pad=new Vector2(9,4)*ui;
        var margin=new Vector2(4*ui);
        var available=view.Size-2*(margin+pad);
        if (available.X<=0 || available.Y<=0) return;
        var measure=ImGui.CalcTextSize(text);
        float scale=MathF.Min(now?1.5f:1.2f,MathF.Min(available.X/measure.X,available.Y/measure.Y));
        var size=measure*scale+2*pad;
        var feet=me.Position;
        if (!Svc.GameGui.WorldToScreen(feet+Vector3.UnitY*me.Struct()->Height,out var head) &&
            !Svc.GameGui.WorldToScreen(feet,out head)) head=view.Pos+view.Size*.5f;
        var pos=head-new Vector2(size.X*.5f,size.Y+32*ui);
        if (pos.Y<view.Pos.Y+margin.Y && Svc.GameGui.WorldToScreen(feet,out var bottom))
            pos=bottom+new Vector2(-size.X*.5f,32*ui);
        pos=Vector2.Clamp(pos,view.Pos+margin,view.Pos+view.Size-margin-size);
        var draw=ImGui.GetForegroundDrawList(view);
        draw.AddRectFilled(pos,pos+size,now?0xFF00FFFF:Amber,5*ui);
        draw.AddText(ImGui.GetFont(),font*scale,pos+pad,Ink,text);
    }

    Cyclonic? cones;
    Sky? sky;
    Heavens? heavens;
    Faith? faith;
    Towers? towers;
    bool betweenPulls,finished,replay;
    uint player;
    long last=-1,wall,scanAt,seatsAt,cloneAt=-1;
    float speed;
    static readonly RolePosition[] Roles=[RolePosition.T1,RolePosition.T2,RolePosition.H1,RolePosition.H2,
        RolePosition.M1,RolePosition.M2,RolePosition.R1,RolePosition.R2];
    readonly uint[] seats=new uint[8];
    readonly JobbedPlayer resolver=new();
    bool inPull,rosterLocked;
    Dps? liveSlot;
    Dps? EffectiveSlot => Practice ? C.Slot : liveSlot;
    LiveDps sampledChoice,assignmentChoice;
    bool assignmentSolo;
    long assignmentAt=-1;
    uint assignmentPlayer;
    Dps assignmentSlot;
    string assignment="";

    public override void OnReset()
    {
        Controller.Hide();
        mit=null; mitReady=0;
        cyclonicAt=fallAt=boxAt=null;
        cones=null; sky=null; heavens=null; faith=null; towers=null;
        RetireLights();
        second=null; third=null; fourth=null; fifth=null;
        zone=Svc.ClientState.TerritoryType; nextReplayScan=waitShiva=0;
        betweenPulls=finished=p1Over=p2Over=p3Over=p4Over=false;
        inPull=rosterLocked=false;
        liveSlot=null;
        ClearDisplay();
        player=0; last=cloneAt=assignmentAt=-1; scanAt=seatsAt=0;
        Array.Clear(seats);
    }
    public override void OnDisable()
    {
        Svc.PluginInterface.UiBuilder.Draw-=DrawMitigation;
        OnReset();
    }
    public override void OnCombatStart()
    {
        OnReset();
        if (zone==1238) ReadLive(Environment.TickCount64,true);
    }
    public override void OnCombatEnd() { OnReset(); betweenPulls=true; }
    public override void OnDirectorUpdate(DirectorUpdateCategory category)
    {
        if (category==DirectorUpdateCategory.Wipe) OnCombatEnd();
        else if (category is DirectorUpdateCategory.Commence or DirectorUpdateCategory.Recommence) OnReset();
    }

    // The recorder exposes PositionMs in seconds on this client. Freeze
    // countdowns on pause and discard old assignments when seeking.
    unsafe long Now()
    {
        if (zone!=Svc.ClientState.TerritoryType) OnReset();
        if (zone is not (1238 or 179)) return -1;
        bool playing=Svc.Condition[ConditionFlag.DutyRecorderPlayback];
        long stamp=Environment.TickCount64,t=stamp;
        float rate=1;
        if (playing) {
            var r=ContentsReplayManager.Instance();
            if (r==null || (r->PlaybackControls & ContentsReplayPlaybackControl.InPlayback)==0 ||
                !float.IsFinite(r->PositionMs) || r->PositionMs<0 || !float.IsFinite(r->PlaybackSpeed) || r->PlaybackSpeed<0) {
                OnReset(); return -1;
            }
            t=(long)Math.Round(1000d*r->PositionMs); rate=r->PlaybackSpeed;
        }
        if (last>=0 && (playing!=replay || t<last || playing && t-last>(stamp-wall)*(double)Math.Max(rate,speed)+700))
            OnReset();
        replay=playing; speed=rate; wall=stamp; last=t;
        if (betweenPulls) return -1;
        if (!Practice && !rosterLocked) {
            bool combat=playing || Svc.Condition[ConditionFlag.InCombat];
            if (combat || inPull || GuideActive) ReadLive(stamp,combat);
        }
        return t;
    }

    bool GuideActive => cones!=null || sky!=null || heavens!=null || faith!=null || towers!=null ||
        second!=null || third!=null || fourth!=null || fifth!=null;
    static int InvalidSeat(ReadOnlySpan<uint> roster)
    {
        for (int i=0;i<8;i++)
            if (roster[i]==0 || roster[..i].Contains(roster[i])) return i;
        return -1;
    }
    static Dps? PrioritySlot(uint me,ReadOnlySpan<uint> roster)
    {
        int i=roster.IndexOf(me);
        if (me==0 || i<0 || roster.LastIndexOf(me)!=i) return null;
        return Roles[i] switch {
            RolePosition.M1=>Dps.M1, RolePosition.M2=>Dps.M2,
            RolePosition.R1=>Dps.R1, RolePosition.R2=>Dps.R2, _=>null
        };
    }
    static Dps? SelectedSlot(LiveDps choice,Dps? priority) => choice switch {
        LiveDps.Auto=>priority, LiveDps.M1=>Dps.M1, LiveDps.M2=>Dps.M2,
        LiveDps.R1=>Dps.R1, LiveDps.R2=>Dps.R2, _=>null
    };
    static string AssignmentStatus(Dps? slot,uint me,ReadOnlySpan<uint> roster)
    {
        int i=InvalidSeat(roster);
        if (i>=0) {
            if (roster[i]==0) return $"Party check: missing or wrong role for {Roles[i]} in /splatoon p.";
            int other=roster[..i].IndexOf(roster[i]);
            return $"Party check: {Roles[other]} and {Roles[i]} are the same player. Check /splatoon p.";
        }
        int actual=roster.IndexOf(me);
        if (actual<0) return "Party check: you are missing from /splatoon p.";
        if (slot is not Dps selected) return "Party check: choose a DPS position.";
        return Seat(selected)==actual ? "Party check: all 8 positions matched, including your DPS slot." :
            $"Party check: selected {slot}, but /splatoon p has you at {Roles[actual]}.";
    }

    // Read the applied list again at pull time, even when a pre-pull sample
    // is fresh. Our slot can lock before a complete roster is available;
    // never insert the player there or move anyone else to accommodate it.
    void ReadLive(long stamp,bool combat)
    {
        if (!inPull && combat) {
            inPull=true;
            liveSlot=null;
            seatsAt=0;
        }
        if (stamp<seatsAt && (inPull && liveSlot.HasValue || sampledChoice==C.LiveSlot)) return;
        if (BasePlayer is not { } me || me.GetRole()!=CombatRole.DPS || player!=0 && player!=me.EntityId) return;
        player=me.EntityId;
        sampledChoice=C.LiveSlot;
        seatsAt=stamp+250;
        ResolveSeats(seats,player);
        var priority=PrioritySlot(player,seats);
        if (!inPull || !liveSlot.HasValue) liveSlot=SelectedSlot(sampledChoice,priority);
        rosterLocked=inPull && liveSlot.HasValue && priority==liveSlot && InvalidSeat(seats)<0;
        if (inPull) assignmentAt=-1;
    }
    void ResolveSeats(Span<uint> roster,uint me)
    {
        if (Practice) {
            if (!SoloSeats(C.Slot,me,roster)) roster.Clear();
            return;
        }
        roster.Clear();
        var party=Controller.GetPartyMembers();
        for (int i=0;i<8;i++) {
            uint id=resolver.ResolveByRole(Roles[i])?.IGameObject?.EntityId??0;
            if (id is 0 or 0xE0000000) continue;
            foreach (var pc in party) {
                if (pc.EntityId!=id) continue;
                var expected=i<2?CombatRole.Tank:i<4?CombatRole.Healer:CombatRole.DPS;
                if (pc.GetRole()==expected) roster[i]=id;
                break;
            }
        }
    }
    public override void OnStartingCast(uint source,uint id) => Cast(source,id,null);
    public override unsafe void OnStartingCast(uint source,Splatoon.Memory.PacketActorCast* packet)
    {
        if (packet!=null && packet->ActionType==1) Cast(source,packet->ActionID,Xz(packet->Position),packet->Rotation);
    }
    void Cast(uint source,uint id,Vector2? packet,float? rotation=null)
    {
        if (id is 40306 or 40307 or 40118 or 40310 or 40319 or 40233 or 40313 or
            40316 or 40234 or 40317 or 40318 or 40326 or 40327 or 40328) {
            CastFifth(source,id,packet,rotation);
            return;
        }
        if (id is 40245 or 40305) { FinishFourth(); return; }
        if (id==40300) {
            if (!Practice && Now()>=0 && !p3Over) EndThird();
            return;
        }
        if (id is 40246 or 40237 or 40239 or 40301 or 40240 or 40298 or 40247 or 40302 or 40249 or 40304 or
            40187 or 40227 or 40228 or 40283 or 40299 or 40251 or 40252 or 40253 or 40229 or 40230 or 40332 ||
            id==40288 && fourth!=null) {
            CastFourth(source,id,packet,rotation);
            return;
        }
        if (id is 40266 or 40293 or 40291 or 40286 or 40269 or 40270 or 40296 or 40288 or 40273 or 40181 or 40282) {
            CastThird(source,id);
            return;
        }
        if (id is 40179 or 40180 or 40189 or 40191 or 40193 or 40194 or 40197 or 40198 or
            >=40200 and <=40203 or 40205 or 40208 or 40210 or 40212 or >=40219 and <=40221 or
            40224 or 40256 or 40258 or 40259 or 40262 or 40265) {
            CastSecond(source,id,packet,rotation);
            return;
        }
        if (Practice || id is not (>=40122 and <=40170 or 40329 or 40330)) return;
        long t=Now();
        if (t<0 || finished || p1Over) return;
        if (id is 40144 or 40148 or 40137 or 40140 or 40170) MitCast(t,source,id,Boss);
        switch (id) {
            case 40128:
                EndFirst(); return;
            case 40144 or 40148:
                if (cones?.Active(t)!=true) cones=new(t,id);
                break;
            case 40154 or 40155:
                if (sky?.Active(t)!=true) { sky=new(t,id); cones=null; scanAt=0; }
                break;
            case 40329 or 40330:
                // The image casts while Sky's last stack/spread is still armed.
                if (cones?.Active(t)!=true) { cloneAt=t; cones=new(t,id); }
                break;
            case >=40150 and <=40153 or >=40161 and <=40165:
                if (id is 40150 or 40151 or 40163 or 40164 && heavens==null) {
                    heavens=new(t); scanAt=0;
                }
                if (heavens!=null) {
                    var actor=source.GetObject();
                    heavens.Cast(t,id,actor==null?packet:Xz(actor.Position));
                }
                break;
            case 40170:
                cones=null; sky=null; heavens=null; faith=null;
                break;
            case 40137 or 40140:
                var caster=source.GetObject();
                if (faith==null && caster?.BaseId==Boss) faith=new(t);
                faith?.Cast(t,source,id,caster==null?packet:Xz(caster.Position));
                break;
            case 40129 or 40130 or 40133 or 40134:
                (towers??=new(t)).Element(id);
                break;
            default:
                if (Towers.Capacity(id)!=0) {
                    var tower=source.GetObject();
                    (towers??=new(t)).Cast(source,id,tower==null?packet:Xz(tower.Position));
                }
                break;
        }
    }
    public override void OnTetherCreate(uint source,uint target,uint data2,uint data3,uint data5)
    {
        if (fifth?.Wings!=null && data3 is 1 or 2) {
            WingTether(source,target,data3);
            return;
        }
        if (fourth!=null && data3 is 110 or 111 or 133) {
            long when=Now();
            if (when<0 || fourth==null) return;
            if (data3==133 && source.GetObject() is IBattleNpc { BaseId:TimeGlass } clock)
                fourth.Time?.Early.Slow(when,Xz(clock.Position));
            else if (data3 is 110 or 111) fourth.Song?.Link(when,source,target,data3);
            return;
        }
        if (data3 is 133 or 134 && third?.Clocks!=null) {
            long now=Now();
            if (now>=0 && GlassAt(source) is Vector2 p) third?.Clocks?.Speed(now,p,data3==134);
            return;
        }
        if (data3 is 110 or 111 or 8 or 37 or 84 or 112) {
            long when=Now();
            if (when>=0 && second!=null && target!=0) {
                if (data3 is 110 or 111) second.Rampant?.Chain(when,source,target,data3);
                else second.Veil?.Tether(when,source,target,data3);
            }
            return;
        }
        if (Practice || p1Over) return;
        if (data3 is not (249 or 287) || target==0 || source.GetObject() is not { } npc ||
            npc.BaseId is not (Boss or Image)) return;
        long t=Now();
        if (t<0 || finished) return;
        var pos=Xz(npc.Position);
        // Bound uses the same fire tether. The later conga always starts
        // from Fatebreaker himself, just before his Fall of Faith cast.
        if (npc.BaseId==Boss && faith==null) faith=new(t);
        if (faith?.Active(t)==true) faith.Tether(t,source,target,data3==249,pos);
        else if (data3==249 && heavens?.Active(t)==true) heavens.Tether(t,source,target,pos);
    }
    public override void OnTetherRemoval(uint source,uint data2,uint data3,uint data5)
    {
        if (fifth?.Wings!=null && data3 is 1 or 2) { WingTether(source,0,data3); return; }
        if (data3==111) { fourth?.Song?.LostFate(source); return; }
        if (second?.Veil==null || data3!=84) return;
        long t=Now();
        if (t>=0) second?.Veil?.Tether(t,source,0,84);
    }
    public override void OnActionEffectEvent(ActionEffectSet set)
    {
        if (set.Action?.RowId is not uint id) return;
        if (id is 7549 or 7560 or 7405 or 16889 or 16012) { MitUsed(id,set); return; }
        if (id is 157 or 40281) {
            if (fourth is { Time:not null } ct && (id==40281 || set.Source?.EntityId==player)) ct.WardClosed=true;
            return;
        }
        if (id is >=40306 and <=40321 or 40118 or 40119 or 40120 or 40233 or 40234 or
            39879 or 39880 or 40326 or 40327 or 40328 || id==40114 && fifth?.Wings!=null) {
            HitFifth(id,set);
            return;
        }
        if (id is 40336 or 40231 or 40232 or 40245 or 40305 or 40263) {
            FinishFourth(id is 40336 or 40263);
            return;
        }
        if (id is 40300 or 40335) {
            long now=Now();
            if (!Practice && now>=0 && !p4Over && fourth==null) {
                EndThird();
                waitShiva=now+15000;
            }
            return;
        }
        if (id is 40246 or 40186 or 40237 or 40238 or 40239 or 40301 or 40240 or 40298 or
            >=40247 and <=40250 or >=40302 and <=40304 ||
            fourth!=null && id is 40187 or 40190 or 40213 or >=40227 and <=40230 or 40241 or 40244 or
                >=40251 and <=40253 or 40271 or 40274 or 40277 or 40279 or 40280 or >=40283 and <=40285 or
                40288 or 40289 or 40295 or 40299 or 40332) {
            HitFourth(id,set);
            return;
        }
        if (id is 40235 or >=40266 and <=40279 or 40286 or 40287 or 40288 or 40289 or
            >=40291 and <=40297 or 40181 or 40182 or 40183) {
            HitThird(id,set);
            return;
        }
        if (id is 40121 or >=40179 and <=40226 or >=40255 and <=40262 or 40265 or 40333 or 40334) {
            HitSecond(id,set);
            return;
        }
        if (Practice || p1Over || id is not (>=40122 and <=40173 or 40331)) return;
        long t=Now();
        if (t<0 || finished) return;
        if (id is 40145 or 40146 or 40147 or 40149) {
            if (id==40145) sky=null;
            cones?.Hit(t,id,id is 40145 or 40146 ? EffectAngle(set) : null);
        }
        if (id is 40157 or 40159 or 40160 or 40169) {
            sky?.Hit(t,id);
            if (id is 40159 or 40160) cloneAt=-1;
        }
        if (id is 40138 or >=40141 and <=40143 or >=40150 and <=40153 or 40156 or
            >=40161 and <=40167 or 40171 or 40172 or 40331) {
            uint target=set.Target is IPlayerCharacter pc ? pc.EntityId : (uint)set.Header.AnimationTargetId;
            if (id is 40171 or 40172 or 40138 or 40141 or 40142 or 40166 && target.GetObject() is not IPlayerCharacter) {
                foreach (var hit in set.TargetEffects) {
                    uint who=(uint)hit.TargetID;
                    if (who.GetObject() is IPlayerCharacter) { target=who; break; }
                }
            }
            if (faith?.Active(t)==true) faith.Hit(t,id,target);
            else if (heavens!=null) {
                heavens.Hit(t,id,target);
                // Bound can report both fetters together. Only reported
                // players are locked; one target does not freeze the other.
                if (id is 40171 or 40166 && set.TargetEffects!=null)
                    foreach (var hit in set.TargetEffects) {
                        uint who=(uint)hit.TargetID;
                        if (who!=target && who.GetObject() is IPlayerCharacter) heavens.Hit(t,id,who);
                    }
            }
        }
        if (id is >=40122 and <=40136) towers?.Hit(t,id);
    }

    // Only sample actors for the current mechanic. Blasting Zone helpers
    // report center: the raised-hand image at the edge determines the axis.
    unsafe void Observe(long t)
    {
        bool hands=sky?.Active(t)==true, halos=heavens?.Active(t)==true;
        bool scanTowers=towers?.Collecting(t)==true || (replay && towers==null && !hands && !halos);
        if (t<scanAt || (!hands && !halos && !scanTowers)) return;
        float progress=float.PositiveInfinity;
        bool castingLine=false,castingPush=false;
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc()) {
            if (hands && npc.BaseId==Image && npc.GetTransformationID()==4) {
                var pos=Xz(npc.Position);
                if (Vector2.DistanceSquared(pos,Centre)>=18*18) sky!.Line(t,npc.EntityId,pos);
            }
            if (halos && npc.BaseId is 0x459D or 0x459E) heavens!.Halo(npc.BaseId,Xz(npc.Position));
            if (halos && npc.BaseId==Image) heavens!.ObserveSource(npc.EntityId,Xz(npc.Position));
            if (!scanTowers || npc.BaseId is not (0x233C or Boss) || npc.Address==0) continue;
            var cast=((NativeBattleChara*)npc.Address)->GetCastInfo();
            if (cast==null || !cast->IsCasting) continue;
            castingLine|=cast->ActionId==40129;
            castingPush|=cast->ActionId==40130;
            if (Towers.Capacity(cast->ActionId)==0) continue;
            // Recover the same line epoch after seeking into the tower cast.
            var elapsed=cast->CurrentCastTime;
            if (elapsed is not (>=0 and <=10.5f)) continue;
            towers??=new(t-(long)(elapsed*1000));
            towers.Cast(npc.EntityId,cast->ActionId,Xz(npc.Position));
            progress=Math.Min(progress,elapsed);
        }
        if (float.IsFinite(progress) && !castingLine) towers?.Progress(t,progress,castingPush);
        // A replay seek may have just revealed towers. Don't keep the idle
        // polling delay for the short window between the line and the push.
        scanAt=t+(hands || halos || towers!=null?70:300);
    }
    public override void OnUpdate()
    {
        long t=Now();
        if (lastText!=null) Controller.Hide();
        if (t<0 || finished || BasePlayer is not { } me) { ClearDisplay(); return; }
        if (player!=0 && me.EntityId!=player) { OnReset(); return; }
        player=me.EntityId;
        if (me.GetRole()!=CombatRole.DPS) { ClearDisplay(); return; }
        var c=C;
        if (mit!=null && Raising(me)) mit=null;
        if (me.IsDead && second!=null) second.Lost=true;
        if (me.IsDead && third!=null) third.Lost=true;
        if (me.IsDead && fourth!=null) fourth.Lost=true;
        if (c.MitigationOnly) { ClearDisplay(); return; }
        var here=Xz(me.Position);
        if (!Inside(here)) { ClearDisplay(); return; }
        RecoverCast(t,me);
        if (EffectiveSlot is not Dps slot || Seat(slot)<0) {
            Render(!Practice && (inPull || GuideActive) && !me.IsDead ? new Cue("CHECK /splatoon p") : null,here,t,c);
            return;
        }
        if (Practice && t>=seatsAt && (second!=null || third!=null || fourth!=null || fifth!=null)) {
            seatsAt=t+250;
            ResolveSeats(seats,player);
        }
        if (fifth!=null) {
            Render(FifthGuide(fifth,t,me,slot,here),here,t,c);
            return;
        }
        if (fourth!=null) {
            Render(FourthGuide(fourth,t,me,slot,here),here,t,c);
            return;
        }
        if (third!=null) {
            Render(ThirdGuide(third,t,me,slot,here),here,t,c);
            return;
        }
        if (second!=null) {
            Render(SecondGuide(second,t,me,slot,here),here,t,c);
            return;
        }
        if (Practice || p1Over) { Render(null,here,t,c); return; }
        Observe(t);
        if (me.IsDead) { Render(null,here,t,c); return; }
        Cue? cue=null;
        if (sky?.Active(t)==true) cue=sky.Read(t,slot);
        else if (cones?.Active(t)==true) {
            if (cloneAt<0 || t-cloneAt>=1600) cue=cones.Read(t,slot);
        } else if (heavens?.Active(t)==true) {
            cue=heavens.Read(t,slot,player,seats,c.Bound,here);
        } else if (faith?.Active(t)==true) {
            cue=faith.Read(t,slot,player,seats,here,c.RoleConga);
        } else if (towers!=null) cue=towers.Read(t,slot,here);
        Render(cue,here,t,c);
    }

    // P2 sub-sequences can also start independently in Duty Recorder. The
    // two NA practice scenarios run in the inn, sharing one user profile.
    const uint Shiva=0x459F, Reflection=0x45A0, MirrorActor=0x45A1, Orb=0x45A2;
    const uint LightCrystal=0x45A3, IceVeil=0x45A5, EndlessIceAge=40259;
    static bool Practice => Svc.ClientState.TerritoryType==179;
    internal static int DpsClock(Dps slot) => slot switch { Dps.R2=>1, Dps.M2=>3, Dps.M1=>5, _=>7 };
    internal static Vector2 Forward(float radians) => new(MathF.Sin(radians),MathF.Cos(radians));
    Second? second;
    bool p1Over,p2Over,p3Over,p4Over;
    uint zone;
    long nextReplayScan,waitShiva;

    void EndFirst()
    {
        p1Over=true;
        cones=null; sky=null; heavens=null; faith=null; towers=null;
        seatsAt=0;
        if (lastText!=null) Controller.Hide();
        ClearDisplay();
    }
    void EndSecond()
    {
        EndFirst();
        second=null; p2Over=true;
    }
    void BeginSecond(long t,uint opener)
    {
        if (second?.Opener==opener && t-second.Start<1500) return;
        EndFirst();
        second=new(t,opener,Practice);
    }

    // Only the standard solo roster can stand in for /splatoon p. The
    // removed bot must match the selected seat, not merely a caster job.
    static readonly uint[] BotJobs=[21,19,24,28,22,20,23,25];
    static readonly string[] BotNames=["Warrior","Paladin","White Mage","Scholar","Dragoon","Monk","Bard","Black Mage"];
    static bool SoloSeats(Dps slot,uint me,Span<uint> roster)
    {
        if (Svc.Party.Length!=8 || Svc.Party[0]?.EntityId!=me) return false;
        for (int i=0,j=1;i<8;i++) {
            if (i==Seat(slot)) { roster[i]=me; continue; }
            var bot=Svc.Party[j++];
            if (bot==null || bot.ClassJob.RowId!=BotJobs[i] || bot.Name.ToString()!=BotNames[i]) return false;
            roster[i]=bot.EntityId;
        }
        return InvalidSeat(roster)<0;
    }

    public override void OnMessage(string message)
    {
        if (!Practice) return;
        if (message.StartsWith("[AnoMech] Starting:",StringComparison.Ordinal)) {
            OnReset();
            if (message.Contains("Darklit",StringComparison.OrdinalIgnoreCase)) waitShiva=Now()+6500;
        }
        if (message.StartsWith("[AnoMech] Run failed:",StringComparison.Ordinal)) OnCombatEnd();
    }
    public override void OnMapEffect(uint position,ushort data1,ushort data2)
    {
        if (second?.Mirrors==null && third?.Clocks==null && fourth?.Time==null && fifth?.Wings==null) return;
        long t=Now();
        if (t<0) return;
        second?.Mirrors?.Map(t,position,data1,data2);
        third?.Clocks?.Map(t,position,data1,data2);
        fourth?.Time?.Early.Map(t,position,data1,data2);
        fifth?.Wings?.Map(t,position,data1,data2);
    }
    public override void OnVFXSpawn(uint target,string path)
    {
        if (path=="vfx/lockon/eff/tag_ae5m_8s_0v.avfx") MarkSecond(target,345);
        else if (path=="vfx/lockon/eff/target_ae_s7k1.avfx") MarkSecond(target,375);
    }
    public override void OnActorControl(uint sourceId,uint command,uint p1,uint p2,uint p3,
        uint p4,uint p5,uint p6,uint p7,uint p8,ulong targetId,byte replaying)
    {
        if (command!=0x22) return;
        if (p1 is 345 or 375) MarkSecond(sourceId,p1);
        else if (p1==525 && !Practice && sourceId.GetObject()?.BaseId==Shiva) {
            long t=Now();
            if (t<0 || p2Over) return;
            // The ray marker originates on Shiva, not on the selected player.
            uint who=p2.GetObject() is IPlayerCharacter?p2:(uint)targetId;
            if (who.GetObject() is not IPlayerCharacter) return;
            if (second?.Ray==null) BeginSecond(t,40210);
            second!.Ray!.Mark(who,sourceId);
        }
    }
    void MarkSecond(uint who,uint icon)
    {
        if (second==null || who.GetObject() is not IPlayerCharacter pc) return;
        long t=Now();
        if (t<0) return;
        if (icon==345) second?.Dust?.Mark(t,who,pc.GetRole()==CombatRole.DPS);
        else second?.Rampant?.Mark(t,who);
    }
    public override void OnGainBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (sourceId==player && status.StatusId is 418 or 2648) mit=null;
        if (fifth!=null) {
            if (fifth.Lines!=null && status.StatusId is 4164 or 3323 && BasePlayer?.EntityId==sourceId) {
                long when=Now();
                if (when>=0) fifth?.Lines?.Status(when,status.StatusId,status.RemainingTime);
            }
            return;
        }
        if (Practice && status.StatusId==2273 && status.Param==547 && fourth==null &&
            sourceId.GetObject()?.BaseId==Ryne) {
            betweenPulls=false;
            long now=Now();
            if (now>=0) BeginFourth(now,DuoStep.Open);
        }
        if (fourth!=null) {
            long when=Now();
            if (when>=0) fourth?.Status(when,sourceId,status.StatusId,status.RemainingTime,BasePlayer?.EntityId??0);
            return;
        }
        if (third!=null) {
            long when=Now();
            if (when<0 || third==null) return;
            if (status.StatusId==2970 && GlassAt(sourceId) is Vector2 at)
                third.Clocks?.Turn(when,at,status.Param);
            else third.Status(when,sourceId,status.StatusId,status.RemainingTime);
            return;
        }
        if (second?.Rampant==null || status.StatusId is not (4157 or 4158 or 4159 or 2257)) return;
        long t=Now();
        if (t>=0) second?.Rampant?.Status(t,sourceId,status.StatusId,status.Param);
    }

    void CastSecond(uint source,uint id,Vector2? packet,float? rotation)
    {
        var obj=source.GetObject();
        if (Practice && id is 40197 or 40212) {
            if (obj?.BaseId!=Shiva) return;
            if (p2Over) OnReset();
            betweenPulls=false;
        }
        long t=Now();
        if (t<0 || p2Over) return;
        if (Practice && id is not (40197 or 40212) && second==null) return;
        if (id is 40191 or 40180 or 40197 or 40210 or 40220 or 40221 or 40212 or 40224) MitCast(t,source,id,Shiva);
        if (!Practice && id==40265) { EndSecond(); return; }
        if (id is 40180 or 40191) { if (!Practice) EndFirst(); return; }
        if (id is 40197 or 40212 || !Practice && id is 40179 or 40210 or 40224) BeginSecond(t,id);
        if (!Practice && id==40259 && second?.Veil==null) BeginSecond(t-36800,40224);
        // Both P2 Banish casts use the same pair/spread tells. Without the
        // preceding mechanic recover the tell, never guess a destination.
        if (!Practice && id is 40220 or 40221 && second?.Active(t)!=true && obj?.BaseId==Shiva)
            BeginSecond(t,id);
        if (!Practice && id is 40193 or 40194 && second?.Ice==null && obj?.BaseId==Reflection)
            BeginSecond(t-35986,40197);
        if (!Practice && second?.Mirrors==null && second?.Rampant==null &&
            (id==40203 && obj?.BaseId==Shiva || id==40205 && obj?.BaseId==MirrorActor))
            BeginSecond(t-(id==40203?11155:17228),40179);
        if (second==null) return;
        bool ground=id is 40198 or 40200 or 40201 or 40256 or 40262;
        Vector2? p=packet;
        if (p is not Vector2 loc || !(Vector2.DistanceSquared(loc,Centre)<23*23)) p=null;
        // Helpers get reused: old actor positions for these casts can belong
        // to an earlier mechanic. The packet or the active cast owns the aim.
        if (id==40219 && obj?.BaseId!=Orb) return;
        if (!ground && obj!=null && p==null) p=Xz(obj.Position);
        // Remember an unlocated Storm or Blizzard as a pending hazard. Actor
        // facing can be a frame behind the packet, notably on Twin Silence.
        second.Cast(t,source,id,p,rotation);
    }
    void HitSecond(uint id,ActionEffectSet set)
    {
        long t=Now();
        if (t<0 || p2Over) return;
        if (id is 40226 or 40265) { if (!Practice) EndSecond(); return; }
        if (second==null) return;
        uint me=BasePlayer?.EntityId??0, source=set.Source?.EntityId??0;
        uint target=(uint)set.Header.AnimationTargetId;
        if (id is 40218 or 40257 && target.GetObject() is not IPlayerCharacter) {
            target=set.Target is IPlayerCharacter pc ? pc.EntityId :
                set.TargetEffects is { Length:1 } ? (uint)set.TargetEffects[0].TargetID : 0;
        }
        bool mine=me!=0 && (target==me || id!=40257 && Includes(set,me));
        // A Ray can kill its target. Their position at impact still locates
        // the puddle, but neither a splash victim nor the helper does.
        Vector2? pos;
        if (id==40257) {
            pos=target.GetObject() is IPlayerCharacter victim?Xz(victim.Position):null;
            if (pos is Vector2 drop && !Inside(drop)) pos=null;
        } else pos=set.Source is { } actor?Xz(actor.Position):null;
        second.Hit(t,id,source,target,pos,mine);
    }

    static Cue BanishTell(uint id,long cast) =>
        new(id==40220 ? "BANISH · PAIR" : "BANISH · SPREAD",Due:cast+5100,Timer:Deadline.Resolve);

    sealed class Second
    {
        internal readonly long Start;
        internal readonly uint Opener;
        internal readonly Diamond? Dust;
        internal readonly Frost? Ice;
        internal readonly HallowedRay? Ray;
        internal readonly Mirrors? Mirrors;
        internal readonly Rampant? Rampant;
        internal readonly Veil? Veil;
        internal readonly bool Solo;
        internal Vector2? BossAt;
        internal long ScanAt;
        internal bool Lost,HasBoss;
        internal readonly Vector2[] Pools=new Vector2[16];
        internal int Count;
        bool holy;
        uint banishOnly;
        internal Second(long start,uint opener,bool practice)
        {
            Start=start; Opener=opener; Solo=practice;
            switch (opener) {
                case 40197: Dust=new(start,practice); Ice=new(start,practice); break;
                case 40210: Ray=new(start); break;
                case 40179: Mirrors=new(start); break;
                case 40212: Rampant=new(start,practice); break;
                case 40220 or 40221: banishOnly=opener; break;
                case 40224: Veil=new(start); break;
            }
        }
        internal bool Active(long t) => t>=Start && t-Start<(Opener switch {
            40197=>46000, 40210=>6600, 40179=>35000, 40212=>44500, 40224=>79000,
            40220 or 40221 when banishOnly!=0=>6000, _=>0
        }) && Ice?.Done!=true && Ray?.Done!=true;

        internal void Cast(long t,uint source,uint id,Vector2? pos,float? angle)
        {
            switch (id) {
                case 40198 or 40200 or 40201 or 40202 or 40203 or 40208:
                    Dust?.Cast(t,source,id,pos,angle);
                    if (id==40208) Ice?.Cast(t,id,pos,angle);
                    if (id==40203) Mirrors?.Cast(t,source,id,pos);
                    break;
                case 40193 or 40194: Ice?.Cast(t,id,pos,angle); break;
                case 40210: Ray?.Cast(t); break;
                case 40205: Mirrors?.Cast(t,source,id,pos); break;
                case 40220 or 40221:
                    if (banishOnly!=id) banishOnly=0;
                    Mirrors?.Cast(t,source,id,pos);
                    Rampant?.Cast(t,source,id,pos);
                    break;
                case 40189 or 40219: Rampant?.Cast(t,source,id,pos); break;
                case 40256 or 40258 or 40259 or 40262: Veil?.Cast(t,source,id,pos,angle); break;
            }
        }
        internal void Hit(long t,uint id,uint source,uint target,Vector2? pos,bool mine)
        {
            if (Dust!=null) {
                Dust.Hit(t,id,pos);
                Ice!.Hit(t,id,pos);
                if (id==40209) holy=true;
            } else if (Ray!=null) Ray.Hit(t,id,pos);
            else if (Mirrors!=null) Mirrors.Hit(t,id,mine);
            else if (Rampant!=null) Rampant.Hit(t,id,source,target,mine);
            else if (id is 40222 or 40223) banishOnly=0;
            else Veil?.Hit(t,id,source,target,pos,mine);
        }
        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,Vector2 here)
        {
            var pools=Pools.AsSpan(0,Count);
            // An observed eye or Twin cast remains useful even if the
            // recorder dropped every Needle and Holy damage callback.
            if (Dust!=null) return Dust.Cleared || holy || t>Start+24500
                ? Ice!.Read(t,slot,here,Dust.Axis,pools) : Dust.Read(t,slot,here);
            if (banishOnly!=0) return BanishTell(banishOnly,Start);
            if (Mirrors!=null) return Mirrors.Read(t,slot,here,BossAt);
            if (Rampant!=null) return Rampant.Read(t,slot,me,seats,here,pools,Lost);
            return Veil?.Read(t,slot,me,here,pools);
        }
    }

    // Hallowed Ray is a 6y-wide line from Shiva through the selected
    // character. The marker arrives just before the 5s cast. Don't chase a
    // player who moves after the cast; wait for the actual line to resolve.
    internal sealed class HallowedRay(long start)
    {
        uint holder,shiva;
        bool conflict;
        Vector2 anchor;
        Vector2? lane,proposed;
        long cast=-1,lockedAt=-1;
        internal bool Done { get; private set; }
        internal void Cast(long t) { if (cast<0) cast=t; }
        internal void Mark(uint who,uint source)
        {
            if (lockedAt>=0) return;
            if (holder!=0 && holder!=who) conflict=true;
            if (holder!=who) proposed=null;
            holder=who;
            shiva=source;
        }
        Vector2? Bearing(Vector2 origin) =>
            PlayerAt(holder) is Vector2 p && Vector2.DistanceSquared(p,origin)>=1 ? Vector2.Normalize(p-origin) : null;

        internal void Hit(long t,uint id,Vector2? pos)
        {
            if (id==40210 && lockedAt<0) {
                // Snapshot both actors on the visual, even between frames.
                // A proposed correction or an iconless consensus isn't a lock.
                lockedAt=t;
                anchor=pos??(shiva.GetObject() is { } boss?Xz(boss.Position):default);
                lane=Bearing(anchor);
            }
            if (id==40211) Done=true;
        }
        const float AimRadius=6;
        static bool Covers(Vector2 dir,Vector2 v) =>
            Vector2.Dot(dir,v)>=0 && MathF.Abs(dir.X*v.Y-dir.Y*v.X)<3;

        // Aim through the group, not the outermost player. Without an icon
        // we need a line that works whichever of the eight is the target.
        Vector2? Aim(Vector2 origin,ReadOnlySpan<Vector2> party,Vector2 offset,out bool aligned)
        {
            aligned=false;
            if (holder==0 && party.Length!=7) return null;
            Vector2 sum=default;
            int count=0;
            foreach (var p in party) {
                var v=p-origin;
                if (!Inside(p) || v.LengthSquared()<1) {
                    if (holder==0) return null;
                    continue;
                }
                sum+=Vector2.Normalize(v);
                ++count;
            }
            if (count<3) return null;
            int required=holder==0 ? count : Math.Max(3,(2*count+2)/3);
            for (int i=0;i<3;i++) {
                var v=i==0 ? offset : i==1 ? proposed.GetValueOrDefault()*AimRadius : sum;
                if (v.LengthSquared()<1) continue;
                var dir=Vector2.Normalize(v);
                int covered=0;
                foreach (var p in party) {
                    var member=p-origin;
                    if (!Inside(p) || member.LengthSquared()<1 || !Covers(dir,member)) continue;
                    if (holder==0 && !Covers(Vector2.Normalize(member),i==0?offset:dir*AimRadius)) continue;
                    ++covered;
                }
                if (covered<required) continue;
                aligned=i==0;
                return dir;
            }
            return null;
        }

        internal Cue? Read(long t,uint me,Vector2 here,Vector2 origin,ReadOnlySpan<Vector2> party)
        {
            if (Done || t-start>6500) return null;
            long due=(cast>=0?cast:start+90)+5000;
            if (lockedAt>=0) {
                origin=anchor;
                due=lockedAt+625;
            } else if (t>=due) return new("CHECK RAY · LINE STACK");
            if (conflict || !Inside(origin)) return new("CHECK RAY · LINE STACK",Due:due);
            var offset=here-origin;
            if (lockedAt<0 && (holder==me || holder==0)) {
                var aim=Aim(origin,party,offset,out bool aligned);
                proposed=aim;
                if (aim is not Vector2 heading) return new("CHECK RAY · LINE STACK",Due:due);
                return new(holder==0?"RAY · LINE STACK":"RAY · AIM WITH PARTY",
                    aligned?here:origin+heading*AimRadius,Due:due,KeepMoving:!aligned);
            }
            if ((lockedAt<0?Bearing(origin):lane) is not Vector2 dir) {
                proposed=null;
                return new("CHECK RAY · LINE STACK",Due:due);
            }
            if (Covers(dir,offset)) return new("RAY · LINE STACK",here,Due:due,Rapid:lockedAt>=0);
            // Step sideways at the player's depth. Behind Shiva, use a
            // forward stack point instead of projecting onto the rear line.
            Vector2 Project(Vector2 heading) {
                float along=Vector2.Dot(offset,heading);
                return heading*(along>0 ? along : AimRadius);
            }
            if (lockedAt<0) {
                if (proposed is Vector2 prior && Covers(dir,prior*AimRadius)) {
                    var steady=Project(prior);
                    if (Covers(dir,steady) && Inside(origin+steady))
                        return new("RAY · LINE STACK",origin+steady,Due:due,KeepMoving:true);
                }
                proposed=dir;
            }
            return new("RAY · LINE STACK",origin+Project(dir),Due:due,KeepMoving:true,Rapid:lockedAt>=0);
        }
    }

    // Recover from an identifiable cast after a seek or live Ice Veil reload.
    // Idle mirrors, hourglasses and lights alone can belong to a prior pull.
    unsafe void RecoverCast(long t,IPlayerCharacter me)
    {
        if (second!=null || third!=null || fourth!=null || fifth!=null || t<nextReplayScan) return;
        bool waiting=waitShiva>t;
        bool liveGap=!replay && inPull && !p2Over && !GuideActive;
        if (!waiting && !liveGap && (!replay || Practice)) return;
        nextReplayScan=t+(waiting?100:300);
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc()) {
            if (npc.BaseId==Ryne && waiting && npc.IsTargetable) { BeginFourth(t,DuoStep.Open); return; }
            if (liveGap && npc is { BaseId:IceVeil, IsDead:false, CurrentHp:>0, IsCasting:true,
                CastActionId:EndlessIceAge, CurrentCastTime:>=0 and <40 }) {
                long ice=t-(long)(1000*npc.CurrentCastTime);
                BeginSecond(ice-36800,40224);
                second!.Cast(ice,npc.EntityId,EndlessIceAge,null,null);
                return;
            }
            if (!replay || Practice) continue;
            if (npc.BaseId==Pandora && RecoverFifth(t,npc)) return;
            if (p4Over) continue;
            if (npc.BaseId is Ryne or Gaia) {
                if (RecoverFourth(t,npc,me)) return;
                continue;
            }
            bool mirror=!p2Over && npc.BaseId==MirrorActor && npc.NameId==9317;
            bool shiva=!p2Over && npc.BaseId is Shiva or Reflection;
            if (p3Over || (!mirror && !shiva && npc.BaseId!=Oracle) || npc.Address==0) continue;
            var cast=((NativeBattleChara*)npc.Address)->GetCastInfo();
            if (cast==null || !cast->IsCasting || cast->ActionType!=1 || cast->CurrentCastTime is not (>=0 and <10)) continue;
            long began=t-(long)(cast->CurrentCastTime*1000);
            if (mirror && cast->ActionId==40205) BeginSecond(began-17228,40179);
            else if (shiva) {
                if (npc.BaseId==Reflection && cast->ActionId is 40193 or 40194) BeginSecond(began-35986,40197);
                else if (npc.BaseId!=Shiva) continue;
                else if (cast->ActionId is 40197 or 40179 or 40210 or 40212 or 40220 or 40221 or 40224)
                    BeginSecond(began,cast->ActionId);
                else if (cast->ActionId==40203) BeginSecond(began-11155,40179);
                else if (cast->ActionId==40259) BeginSecond(began-36800,40224);
                else continue;
            }
            else if (!mirror && cast->ActionId is 40266 or 40293 or 40286 or 40269 or 40270 or 40296)
                StartThird(began,cast->ActionId);
            else continue;
            return;
        }
    }

    // One observation of the same actors used for movement. Never retain a
    // Dalamud actor between scans or let an old target decide the next one.
    struct CrystalTargets
    {
        public IBattleNpc? Barrier;
        IBattleNpc? light;
        int rank;
        bool spawning;

        public void Consider(IBattleNpc actor,int cardinal,Dps slot)
        {
            if (cardinal<0) { spawning=true; return; }
            // NAUR: assigned Light, adjacent tank, adjacent melee, opposite.
            const int north=0,east=1,south=2,west=3;
            ReadOnlySpan<int> order=slot switch {
                Dps.M1=>[west,north,south,east],
                Dps.M2=>[south,east,west,north],
                Dps.R1=>[north,east,west,south],
                _=>[east,north,south,west]
            };
            int priority=order.IndexOf(cardinal);
            if (light!=null && rank<=priority) return;
            light=actor;
            rank=priority;
        }

        public readonly void Apply(CrystalMode mode)
        {
            // Lights can enter the object table on different frames. Only the
            // assigned one can be selected immediately, before the wave settles.
            bool settled=Barrier is { IsCasting:true, CastActionId:EndlessIceAge, CurrentCastTime:>=2 and <40 };
            if (light!=null) {
                if (mode==CrystalMode.Veil_only || rank!=0 && (!settled || spawning)) return;
            } else if (mode==CrystalMode.Lights_only || spawning || !settled) return;

            // A living but untargetable higher priority is not a kill.
            var target=light??Barrier;
            if (target is not { IsTargetable:true } || target.EntityId==Svc.Targets.Target?.EntityId) return;
            foreach (var s in target.StatusList) if (s.StatusId==775) return;
            Svc.Targets.Target=target;
        }
    }

    unsafe void ObserveSecond(Second phase,long t,IPlayerCharacter me,Dps slot)
    {
        if (t<phase.ScanAt) return;
        phase.ScanAt=t+80;
        phase.Count=0; phase.BossAt=null; phase.HasBoss=false;
        uint poolId=phase.Veil!=null?0x1EA1CBu:0x1EBC4Fu;
        var mode=phase.Veil?.Active(t)==true && zone==1238 && inPull && !replay &&
            Svc.Condition[ConditionFlag.InCombat] && !Raising(me) ? C.CrystalTarget : CrystalMode.Off;
        var targets=new CrystalTargets();
        foreach (var obj in Svc.Objects) {
            var kind=obj.BaseId;
            if (kind==poolId && obj is IEventObj pool && pool.Struct()->EventState!=7) {
                var p=Xz(obj.Position);
                if (Inside(p) && phase.Count<phase.Pools.Length) phase.Pools[phase.Count++]=p;
                continue;
            }
            if (obj is not IBattleNpc npc) continue;
            if (kind==Shiva) {
                phase.HasBoss=true;
                var p=Xz(npc.Position);
                if (Vector2.DistanceSquared(p,Centre)<22*22) phase.BossAt=p;
                phase.Ice?.Gaze(t,p);
            }
            if (kind==LightCrystal && phase.Veil!=null) {
                bool alive=!npc.IsDead && npc.CurrentHp>0;
                int cardinal=phase.Veil.Light(npc.EntityId,Xz(npc.Position),alive);
                if (alive && mode is not CrystalMode.Off) targets.Consider(npc,cardinal,slot);
                continue;
            }
            if (kind==IceVeil && !npc.IsDead && npc.CurrentHp>0) targets.Barrier=npc;
            bool mirror=phase.Mirrors!=null && kind==MirrorActor && npc.NameId==9317;
            if (!mirror && kind!=Shiva && kind!=Orb && kind!=Reflection && kind!=0x233C) continue;
            var cast=npc.Address==0?null:((NativeBattleChara*)npc.Address)->GetCastInfo();
            uint id=cast!=null && cast->IsCasting && cast->ActionType==1?cast->ActionId:0;
            if (mirror) phase.Mirrors!.Observe(t,Xz(npc.Position),id==40205);
            if (kind==Shiva) {
                if (id is not (40189 or 40203 or 40210 or 40220 or 40221 or 40259)) continue;
            } else if (kind==Reflection) {
                if (id is not (40193 or 40194 or 40198 or 40200 or 40201 or 40202 or 40203 or 40208)) continue;
            } else if (id is not (40198 or 40200 or 40201 or 40205 or 40208 or 40219 or 40256 or 40262)) continue;
            float elapsed=cast->CurrentCastTime;
            if (elapsed is not (>=0 and <=10)) continue;
            long began=t-(long)(1000*elapsed);
            if (began<phase.Start-300) continue;
            if (id is 40256 or 40262) {
                phase.Veil?.Cast(began,npc.EntityId,id,Xz(cast->TargetLocation),cast->Rotation,
                    observed:true,actor:id==40262?Xz(npc.Position):null);
                continue;
            }
            Vector2 at;
            if (id is 40198 or 40200 or 40201) {
                at=Xz(cast->TargetLocation);
                if (!Inside(at)) continue;
            } else at=Xz(npc.Position);
            if (id!=40219 || kind==Orb) phase.Cast(began,npc.EntityId,id,at,cast->Rotation);
        }
        if (phase.Veil!=null) phase.Veil.Freeze(t,me.HasStatus(1150));
        if (mode is CrystalMode.Lights_only or CrystalMode.Veil_only or CrystalMode.Lights_then_Veil)
            targets.Apply(mode);
        if (phase.Rampant is not Rampant lr) return;
        // Observe the actual party first. Priority rows determine the order,
        // not which actors are allowed to contribute chain evidence.
        void ReadChains(IPlayerCharacter pc)
        {
            foreach (var status in pc.StatusList)
                if (status.StatusId is 4157 or 4158 or 4159 || status.StatusId==2257 && pc.EntityId==me.EntityId)
                    lr.Status(t,pc.EntityId,status.StatusId,status.Param);
        }
        ReadChains(me);
        foreach (var pc in Controller.GetPartyMembers())
            if (pc.EntityId!=me.EntityId) ReadChains(pc);
    }

    Cue? SecondGuide(Second phase,long t,IPlayerCharacter me,Dps slot,Vector2 here)
    {
        if (!phase.Active(t) || phase.Solo!=Practice) { second=null; return null; }
        ObserveSecond(phase,t,me,slot);
        if (phase.Solo && !phase.HasBoss) {
            if (t-phase.Start>=750) second=null;
            return null;
        }
        if (me.IsDead) { phase.Lost=true; return null; }
        if (phase.Solo && seats[Seat(slot)]!=me.EntityId) return new("CHECK SLOT · NA DRILL");
        if (phase.Ray!=null) {
            if (me.HasStatus(911)) return new("WAIT · THIN ICE");
            Span<Vector2> party=stackalloc Vector2[7];
            int count=0;
            foreach (var pc in Controller.GetPartyMembers())
                if (pc.EntityId!=me.EntityId && !pc.IsDead && count<7) party[count++]=Xz(pc.Position);
            return phase.Ray.Read(t,me.EntityId,here,phase.BossAt??Centre,party[..count]);
        }
        return phase.Read(t,slot,me.EntityId,seats,here);
    }

    internal sealed class Diamond(long start,bool practice)
    {
        internal int Axis { get; private set; }=-1;
        internal bool Cleared { get; private set; }
        int iceMask;
        bool badIce,badSplit;
        bool? marked;
        uint kick;
        long kickAt,needleAt=-1,pushAt=-1;
        bool kicked,cones,dropped;
        readonly Vector2[] stars=new Vector2[4];
        int count,cachedSide=-1;
        Vector2? cachedRim;

        static int Octant(Vector2 p,float radius)
        {
            var v=p-Centre;
            int n=(int)MathF.Round(MathF.Atan2(v.X,-v.Y)*(4/MathF.PI))&7;
            return Vector2.DistanceSquared(p,Clock(n,radius))<=1?n:-1;
        }

        // Cast batches are 2 / 4 / 2 at +7.6 / 11.6 / 15.6. A late first
        // observation of the four-way wave must never set the push axis.
        void Ice(long age,Vector2 p)
        {
            int n=Octant(p,16);
            if (badIce || n<0 || (iceMask&(1<<n))!=0) return;
            iceMask|=1<<n;
            int axis=n&3;
            if (age<9600 && Axis<0) Axis=axis;
            if (Axis<0) return;
            bool matches=age<9600 ? axis==Axis : age<13600 ? ((axis^Axis)&1)!=0 : axis==(Axis^2);
            if (!matches) { badIce=true; Axis=-1; }
        }

        internal void Cast(long t,uint source,uint id,Vector2? pos,float? rotation)
        {
            long age=t-start;
            if (Cleared || age<0) return;
            switch (id)
            {
                case 40198 when age<18000 && pos is Vector2 ice:
                    Ice(age,ice);
                    break;
                case 40202 or 40203 when age<15000:
                    if (kick==0) { kick=id; kickAt=t; }
                    else if (kick!=id) badSplit=true;
                    break;
                case 40208:
                    dropped=true;
                    break;
                case 40200 or 40201:
                    dropped=true;
                    if (needleAt<0) needleAt=t;
                    if (pos is not Vector2 star || !Inside(star) || count>4) return;
                    // One circle and two crosses share a centre. Packet and
                    // actor coordinates can differ by a few hundredths.
                    for (int i=0;i<count;++i)
                        if (Vector2.DistanceSquared(stars[i],star)<.04f) return;
                    if (count<4) stars[count]=star;
                    ++count;
                    break;
            }
        }

        internal void Mark(long t,uint target,bool dps)
        {
            if (target is 0 or 0xE0000000 || t<start || dropped) return;
            if (marked.HasValue && marked!=dps) badSplit=true;
            marked=dps;
        }

        internal void Hit(long t,uint id,Vector2? pos)
        {
            if (Cleared || t<start) return;
            switch (id)
            {
                case 40202 or 40203:
                    if (kick!=0 && id!=kick) badSplit=true;
                    kicked=true;
                    break;
                case 40206:
                    kicked=cones=true;
                    break;
                case 40199:
                case 40198 when t-start is >=15000 and <18500:
                    dropped=true;
                    break;
                case 40207:
                    dropped=true;
                    if (pushAt<0) pushAt=t;
                    break;
                case 40200 or 40201:
                    Cleared=true;
                    break;
            }
        }

        internal Cue? Read(long t,Dps slot,Vector2 here)
        {
            if (t<start || Cleared || t-start>24500) return null;
            int home=DpsClock(slot);
            // First ice and Kick start at ~7.6s; the role icon follows at
            // 8.03–8.09s. Retire CLOCK on the first tell, not on the last.
            if (!dropped && !kicked && !badIce && !badSplit && t-start<8200 &&
                (kick==0 || Axis<0 || marked==null))
                return kick==0 && iceMask==0 && marked==null ? new Cue("CLOCK",Clock(home,3)) : null;
            if (Axis<0) return new Cue("CHECK ICE");
            int side=Axis==0?4:Axis;
            if (slot is Dps.M1 or Dps.R1) side^=4;
            var launch=Clock(side,practice?3:5.2f);
            if (dropped) return Push(t,here,side,launch);
            if (badSplit || kick==0 || marked is not bool stone || t-start>17100 || !kicked && t>kickAt+6900)
                return new Cue("CHECK DUST");

            // Baits use the first wave's parity; stone drops use the other.
            // Every DPS adjusts clockwise to their colour partner if needed.
            int lane=(home+((Axis&1)==(stone?1:0)?1:0))&7;
            bool axe=kick==40202;
            float bait=practice?1:1.25f;
            var drop=Clock(lane,stone?(axe?19:8):(axe?4:bait));
            long stoneDue=kickAt+(practice?8350:8550);
            if (!kicked)
            {
                var spot=Clock(lane,axe?(stone?19:17):(stone?3:bait));
                string text=axe?(stone?"OUT · STONE":"OUT · BAIT"):(stone?"IN · STONE":"IN · BAIT");
                return new Cue(text,spot,drop,stone?"DROP":"IN",kickAt+6000,Arrival:.3f);
            }
            // Move radially only: the four nearest are sampled ~0.8s after
            // Kick. Axe baiters must already be leaving the first icicles.
            if (!stone && !cones)
                return new Cue(axe?"IN · BAIT":"BAIT",drop,launch,"PUSH",axe?stoneDue:kickAt+6800,
                    Arrival:.3f,PreviewAt:stoneDue,Rapid:true);
            return new Cue(stone?"DROP STONE":"DODGE ICE",drop,launch,"PUSH",stoneDue,Rapid:true);
        }

        Cue Push(long t,Vector2 here,int side,Vector2 launch)
        {
            long pushDue=start+(practice?20500:20534);
            if (pushAt<0 && t>pushDue+800) return new Cue("CHECK PUSH");
            Vector2? rim=Rim(side);
            if (pushAt<0)
            {
                if (practice && rim is Vector2 edge) launch=Centre+(edge-Centre)*(3f/19);
                return new Cue("PUSH",launch,rim,"STARS",pushDue,Arrival:practice?.2f:.35f);
            }
            // Heavenly Strike snapshots well before the displacement. Never
            // tell the player to run outward while still awaiting the push.
            if (Vector2.DistanceSquared(here,Centre)<144)
                return new Cue(t-pushAt<1800?"HOLD · PUSH":"CHECK PUSH");
            long due=needleAt<0?start+23250:needleAt+5000;
            if (rim==null || t>due+700 || Vector2.Dot(here-Centre,launch-Centre)<=0) return new Cue("CHECK STARS");
            return new Cue("STARS",rim,Due:due,Arrival:.35f,Rapid:true);
        }

        Vector2? Rim(int side)
        {
            if (count!=4) return null;
            if (side==cachedSide) return cachedRim;
            cachedSide=side;
            cachedRim=null;
            // Keep the assigned ice ray unless an actual star clips it.
            // The Reflection determines the later Holy, not this pocket.
            var radial=Clock(side,19)-Centre;
            for (int step=0;step<=90;++step)
            {
                int angle=(step%2==1?1:-1)*((step+1)/2);
                var point=Centre+Rotate(radial,angle*(MathF.PI/360));
                float clearance=float.MaxValue;
                foreach (var origin in stars)
                {
                    // Each star sends a cardinal and diagonal cross, both 5y wide.
                    var d=Vector2.Abs(point-origin);
                    float line=MathF.Min(MathF.Min(d.X,d.Y),MathF.Abs(d.X-d.Y)*.70710678f);
                    clearance=MathF.Min(clearance,MathF.Min(d.Length()-5,line-2.5f));
                }
                if (clearance>.55f) return cachedRim=point;
            }
            return cachedRim;
        }
    }

    internal sealed class Frost(long start,bool practice)
    {
        // Holy's caster stays at 10y for Twins. Its two damage helpers stand on the
        // first ice axis, NOT on the healers, and neither is the gaze source.
        Vector2? mirror,eye,approach;
        Vector2 back,stackRay,approachRay;
        int stackArc;
        bool conflict,badEye,stars;
        const float SlideMargin=.35f;
        int waves;
        uint twin;
        long holyAt=-1,frostAt=-1,gazeAt=-1,castAt=-1,firstAt=-1;
        internal bool Done { get; private set; }
        long HolyStart => start+(practice?24600:24588);
        long GazeDue => start+(practice?32950:32958);

        void Mirror(Vector2? pos)
        {
            // Holy and both cleaves use the same stationary Reflection.
            // A missing position can be filled later; a poll isn't a new boss.
            if (mirror!=null || pos is not Vector2 p || Vector2.DistanceSquared(p,Centre) is not (>=81 and <=121)) return;
            mirror=p;
            back=Vector2.Normalize(p-Centre);
        }

        internal void Gaze(long t,Vector2 pos)
        {
            if (t<start+24000 || gazeAt>=0 || twin!=0 || Vector2.DistanceSquared(pos,Centre) is not (>=324 and <=484)) return;
            if (eye is Vector2 seen && Vector2.DistanceSquared(pos,seen)>1) badEye=true;
            eye=pos;
        }

        internal void Cast(long t,uint id,Vector2? pos,float? rotation)
        {
            if (id==40208) { Mirror(pos); return; }
            if (id is not (40193 or 40194) || Done) return;
            // The action selects the safe side of the radial. Cast rotation
            // can be the attack's aim, stale actor facing or simply zero.
            Mirror(pos);
            if (twin!=0 && twin!=id) conflict=true;
            twin=id;
            if (castAt<0) castAt=t;
        }

        internal void Hit(long t,uint id,Vector2? pos)
        {
            switch (id) {
                case 40200 or 40201: stars=true; break;
                case 40208: Mirror(pos); break;
                case 40209:
                    // Bin both LPs and all targets by snapshot, not packet count.
                    // A later hit also resynchronizes after a dropped wave.
                    long elapsed=t-HolyStart;
                    if (elapsed is < -700 or >5400 || holyAt>=0 && t-holyAt<900) break;
                    int wave=1+(int)((elapsed+780)/1565);
                    if (wave>waves) { waves=wave; holyAt=t; }
                    break;
                case 40184: if (frostAt<0) frostAt=t; break;
                case 40185: if (gazeAt<0) gazeAt=t; break;
                case 40193 or 40194:
                    Cast(t,id,pos,null);
                    if (firstAt<0) firstAt=t;
                    break;
                case 40195 or 40196: Done=true; break;
            }
        }

        internal Cue? Read(long t,Dps slot,Vector2 here,int axis,ReadOnlySpan<Vector2> puddles)
        {
            if (Done || t>start+43000) return null;
            if (twin!=0 || gazeAt>=0) return Ice(t,here,axis,puddles);
            if (!stars && waves==0 && eye==null && frostAt<0) return null;
            if (t>GazeDue+600) return new Cue("CHECK ICE");
            if (frostAt>=0 || t>=GazeDue) return Look(here);
            if (waves<4 && t<GazeDue-2600) {
                long due=waves==0 ? HolyStart : holyAt+(practice?1567:1560);
                if (t>due+350 || !Route(slot,axis,out var ray,out int turn,out _)) return new Cue("CHECK HOLY");
                string label=waves switch {
                    0=>turn>0?"HOLY 1 · CW":"HOLY 1 · CCW",
                    1=>turn>0?"HOLY 2 · CW":"HOLY 2 · CCW",
                    2=>turn>0?"HOLY 3 · CW":"HOLY 3 · CCW",
                    _=>turn>0?"HOLY 4 · CW":"HOLY 4 · CCW"
                };
                var stack=Rotate(ray*18,turn*waves*MathF.PI/8);
                // Stay with this stack until its own hit. A small adjustment
                // is preferable to walking through an earlier drop.
                if (stack!=stackRay) { stackRay=stack; stackArc=0; }
                for (int i=0;i<=4;i++) {
                    int arc=i==0?stackArc:i==stackArc?0:i;
                    var spot=Arc(stack,arc);
                    if (!Walk(here,spot,puddles,6)) continue;
                    stackArc=arc;
                    Vector2? next=null;
                    if (waves<3) {
                        var step=Centre+Rotate(ray*18,turn*(waves+1)*MathF.PI/8);
                        if (Vector2.DistanceSquared(spot,step)>36 && Walk(spot,step,puddles,6)) next=step;
                    }
                    return new Cue(label,spot,next,"HOLY",due,KeepMoving:Clearance(here,Vector2.Zero,puddles)<=0,Arrival:.8f,Rapid:true);
                }
                return new Cue(label,Arc(stack,stackArc),Due:due).MarkOnly("CHECK PUDDLES");
            }
            if (waves<4 || !Route(slot,axis,out var dir,out int sign,out bool cursed)) return Look(here);
            // The first slide includes its launch point. Don't retire the
            // clear cue on arrival tolerance alone, even in the gaze window.
            bool gaze=t>=GazeDue-900;
            bool clear=Clearance(here,Vector2.Zero,puddles)>SlideMargin;
            var end=Rotate(dir,sign*(cursed?5:4)*MathF.PI/8);
            if (end!=approachRay) { approachRay=end; approach=null; }
            // An adjusted stage may be more than a yalm from the nominal
            // one. Don't pull back across the rim after a safe arrival.
            if (clear && (gaze || approach is Vector2 prior && Vector2.DistanceSquared(prior,here)<=.64f)) return Look(here);
            // One more step after stack four (two on cursed). Late arrivals
            // can clear sideways without running all the way to the 17y rim.
            float radius=gaze ? Math.Clamp(Vector2.Dot(here-Centre,end),14,17) : 17;
            // Keep a safe walk. The Twin variant and the pools remaining
            // when we actually tap aren't known yet.
            bool reuse=approach is Vector2 last && MathF.Abs(Vector2.Distance(last,Centre)-radius)<=.8f;
            for (int pass=0;pass<2;pass++) {
                for (int i=pass==0 && reuse?-1:0;i<=12;i++) {
                    var spot=i<0?approach!.Value:Arc(end*radius,i);
                    if (!Walk(here,spot,puddles,6+SlideMargin)) continue;
                    approach=spot;
                    if (clear && Vector2.DistanceSquared(spot,here)<=.64f) return Look(here);
                    if (gaze) {
                        var look=Look(here);
                        return look with { Text=look.Look!=null?"CLEAR · LOOK AWAY":"CLEAR · CHECK GAZE", To=spot, KeepMoving=true, Rapid=true };
                    }
                    return new Cue(cursed?"CLEAR · CW":"CLEAR · ICE",spot,Due:GazeDue-900,KeepMoving:true,Timer:Deadline.Move,Rapid:true);
                }
                if (radius==17) break;
                radius=17;
            }
            return gaze?Look(here):new Cue("CLEAR · ICE",Centre+end*17,Due:GazeDue-900).MarkOnly("CHECK PUDDLES");
        }

        static Vector2 Arc(Vector2 ray,int i)
        {
            int degrees=(i%2==1?1:-1)*((i+1)/2)*2;
            return Centre+Rotate(ray,degrees*MathF.PI/180);
        }

        // The shortest distance must be measured on this walk, not the
        // fixed 32y ice chord. If already overlapping, the nearest point
        // must be our feet and we must finish outside every drop.
        static bool Walk(Vector2 from,Vector2 to,ReadOnlySpan<Vector2> puddles,float radius)
        {
            var travel=to-from;
            float length2=travel.LengthSquared();
            foreach (var p in puddles) {
                var v=p-from;
                float dot=Vector2.Dot(v,travel);
                float u=dot<=0 ? 1 : MathF.Min(1,dot/length2);
                if ((v-u*travel).LengthSquared()<=radius*radius) return false;
            }
            return true;
        }

        Cue Look(Vector2 here) => !badEye && eye is Vector2 p && Vector2.DistanceSquared(here,p)>.01f
            ? new("LOOK AWAY",Due:GazeDue,Look:Vector2.Normalize(here-p),Timer:Deadline.Face) : new("CHECK GAZE",Due:GazeDue);

        bool Cursed(int axis) => MathF.Abs(Vector2.Dot(Clock(axis,1)-Centre,back))>.98f;

        bool Route(Dps slot,int axis,out Vector2 dir,out int turn,out bool cursed)
        {
            dir=default; turn=0; cursed=false;
            if (axis is <0 or >3 || mirror==null) return false;
            int groupOne=axis==0 ? 0 : axis+4;
            dir=Clock(groupOne+(slot is Dps.M1 or Dps.R1?0:4),1)-Centre;
            cursed=Cursed(axis);
            if (cursed) { dir=Rotate(dir,MathF.PI/12); turn=1; }
            else {
                float toward=dir.X*back.Y-dir.Y*back.X;
                if (MathF.Abs(toward)<.5f) return false;
                turn=toward>0 ? -1 : 1;
            }
            return true;
        }

        int planned=-1,launched=-1;
        Vector2 launch;
        Vector2? target;

        Cue Ice(long t,Vector2 here,int axis,ReadOnlySpan<Vector2> puddles)
        {
            if (conflict || mirror is not Vector2 boss) return new("CHECK ICE");
            int step=firstAt>=0 ? 2 : twin!=0 ? 1 : 0;
            long due=step switch { 0=>start+(practice?35900:35986), 1=>castAt+3500, _=>firstAt+2100 };
            if (t>due+400) return new("CHECK TWIN");
            // Measure from the proposed tap, not an earlier HOLD. Allow a
            // yalm of drift; a paused position update isn't a landing.
            if (planned>=0) {
                float moved=Vector2.DistanceSquared(launch,here);
                if (moved>1) {
                    launched=planned;
                    if (moved<31*31) return new("HOLD · ICE",Due:due);
                    planned=-1;
                }
            }
            if (Clearance(here,Vector2.Zero,puddles)<=0) return new("CHECK PUDDLES",Due:due);
            bool behind=step==1 ? twin==40193 : step==2 && twin==40194;
            if (step==0) {
                if (axis is <0 or >3) return new("CHECK ICE");
                if (t<Math.Max(gazeAt,frostAt)+(practice?320:350) || !Cursed(axis) || Vector2.Dot(here-Centre,back)<=0)
                    return new("HOLD · ICE",Due:due);
            } else {
                float safe=RearMargin(here-boss)*(behind?1:-1);
                if (safe>0) return new(behind?"HOLD · BEHIND":"HOLD · FRONT",Due:due);
            }
            if (launched==step) return new("CHECK ICE");
            // A fading puddle doesn't invalidate a good aim. Conversely,
            // puddle count alone can't certify the chord from our actual feet.
            if (planned!=step) { launch=here; target=null; }
            target=Slide(here,boss,behind,puddles,step==0,target);
            planned=target!=null ? step : -1;
            if (target==null) return new("CHECK SLIDE",Due:due);
            return new(step==0?"SLIDE · ACROSS":behind?"SLIDE · BEHIND":"SLIDE · FRONT",target,Due:due,Rapid:true);
        }

        // Signed distance to the nearer edge of the 90-degree rear wedge.
        float RearMargin(Vector2 v) => (Vector2.Dot(v,back)-MathF.Abs(v.X*back.Y-v.Y*back.X))*.70710678f;

        static float Clearance(Vector2 from,Vector2 travel,ReadOnlySpan<Vector2> puddles)
        {
            float min=400;
            foreach (var p in puddles) {
                var v=p-from;
                float u=Math.Clamp(Vector2.Dot(v,travel)/(32*32),0,1);
                min=MathF.Min(min,(v-u*travel).LengthSquared());
            }
            return MathF.Sqrt(min)-6;
        }

        Vector2? Slide(Vector2 from,Vector2 boss,bool behind,ReadOnlySpan<Vector2> puddles,bool setup,Vector2? prior)
        {
            if (Vector2.DistanceSquared(from,Centre)<13*13) return null;
            var inward=Vector2.Normalize(Centre-from)*32;
            float best=SlideMargin;
            Vector2? aim=null;
            // Only the inward arc can end within 19y. Test this whole tap,
            // not a hypothetical second tap through today's puddles.
            for (int i=prior!=null?-1:0;i<=144;i++) {
                int halfDegrees=(i%2==1?1:-1)*((i+1)/2);
                var travel=i<0?Vector2.Normalize(prior!.Value-from)*32:Rotate(inward,halfDegrees*MathF.PI/360);
                var end=from+travel;
                float wall=20-Vector2.Distance(Centre,end);
                if (wall<1 || wall<=best || setup && Vector2.Dot(end-Centre,back)>=0) continue;
                float cone=RearMargin(end-boss)*(behind?1:-1);
                if (cone<=best) continue;
                float margin=MathF.Min(MathF.Min(wall,cone),Clearance(from,travel,puddles));
                if (margin<=best) continue;
                if (i<0) return prior;
                best=margin; aim=end;
            }
            return aim;
        }
    }

    internal sealed class Mirrors(long start)
    {
        // Sockets are zero-based, north then CW. Idle actors have no colour:
        // only eliminate the two confirmed reds from a complete rim snapshot.
        uint rim,blues,reds;
        int blue=-1,rangedRed=-1,meleeRed=-1;
        bool conflict,badBlue,badBanish,redObserved,firstCone,secondCone,done;
        uint redSource,redSocket,banish;
        long? scythe,redCast,firstKick,secondKick,banishCast;
        Vector2? scytheBoss,banishBoss,blueBait;

        void Record(uint bit,bool? red)
        {
            rim|=bit;
            if (red==true) reds|=bit;
            if (red==false) blues|=bit;
            int count=BitOperations.PopCount(reds);
            // A broken second-wave layout invalidates the preview, not a
            // separately announced blue. A colour collision invalidates both.
            badBlue=(reds&blues)!=0 || BitOperations.PopCount(blues)>1;
            conflict|=badBlue || count>2 || BitOperations.PopCount(rim)>3;
            if (blues!=0) blue=BitOperations.TrailingZeroCount(blues);
            if (conflict) return;
            if (count==2 && blues==0 && BitOperations.PopCount(rim)==3)
                blue=BitOperations.TrailingZeroCount(rim&~reds);
            if (count!=2) return;
            int a=BitOperations.TrailingZeroCount(reds), b=BitOperations.Log2(reds);
            if (b-a is not (2 or 6)) { conflict=true; return; }
            if (blue<0) return;
            // Opposite origins always pick different mirrors, including both ties.
            int da=(a-blue)&7, db=(b-blue)&7;
            int nearA=Math.Min(da,8-da), nearB=Math.Min(db,8-db);
            (rangedRed,meleeRed)=nearA<nearB || nearA==nearB && da<db ? (a,b) : (b,a);
        }

        internal void Map(long t,uint position,ushort a,ushort b)
        {
            if (t<start || position is <1 or >8) return;
            uint bit=1u<<((int)position-1);
            if (a==1 && b==2) Record(bit,false);
            else if (a==256 && b==512) Record(bit,true);
        }

        static uint Socket(Vector2 pos)
        {
            var v=pos-Centre;
            if (v.LengthSquared() is <342.25f or >462.25f) return 0;
            int octant=(int)MathF.Round(MathF.Atan2(v.X,-v.Y)/(MathF.PI/4))&7;
            return Vector2.DistanceSquared(pos,Clock(octant,20))<=2.25f ? 1u<<octant : 0;
        }

        internal void Observe(long t,Vector2 pos,bool red)
        {
            if (t<start || done || banish!=0) return;
            uint bit=Socket(pos);
            if (bit==0) return;
            redObserved|=red;
            if (((red?reds:rim)&bit)==0) Record(bit,red?true:null);
        }

        internal void Cast(long t,uint source,uint id,Vector2? pos)
        {
            if (t<start || done) return;
            switch (id) {
                case 40203:
                    scythe??=t;
                    if (pos is Vector2 s && Inside(s)) scytheBoss??=s;
                    break;
                case 40205:
                    redCast??=t;
                    firstKick??=t;
                    uint bit=pos is Vector2 p ? Socket(p) : 0;
                    if (bit==0) break;
                    if (source!=0) {
                        if (redSource==0) (redSource,redSocket)=(source,bit);
                        else if ((source==redSource)!=(bit==redSocket)) conflict=true;
                    }
                    Record(bit,true);
                    break;
                case 40220 or 40221:
                    if (banish!=0 && banish!=id) badBanish=true;
                    banish=id;
                    banishCast??=t;
                    if (pos is Vector2 b && Inside(b)) banishBoss??=b;
                    break;
            }
        }

        long FirstDue => firstKick ?? (scythe ?? start+11150)+6000;
        long SecondDue => secondKick ?? (redCast ?? FirstDue)+10000;

        internal void Hit(long t,uint id,bool mine)
        {
            if (t<start || done) return;
            switch (id) {
                case 40203 or 40204: firstKick??=t; break;
                case 40205: secondKick??=t; break;
                case 40206 when mine:
                    // A split or repeated blue hit is not the second wave. Allow
                    // a missing red donut callback near its recorded deadline.
                    if (secondKick!=null || t>=SecondDue-1000) secondCone=true;
                    else firstCone=true;
                    break;
                case 40220 or 40221:
                    if (banish!=0 && banish!=id) badBanish=true;
                    break; // visual only; wait for the helper's damage
                case 40222 or 40223: done=true; break;
            }
        }

        static Vector2 Right(Vector2 v) => new(-v.Y,v.X);

        // The ring alone can't certify a bait: keep the entire other party
        // outside our cone, as well as staying inside our own donut hole.
        static readonly float ConeCos=MathF.Cos(23*MathF.PI/180);
        static bool SafeBait(Vector2 at,Vector2 source,Vector2 other)
        {
            var v=at-source;
            var toward=other-source;
            return Inside(at) && v.LengthSquared() is >4 and <16 && Vector2.DistanceSquared(at,other)>20.5f*20.5f &&
                Vector2.Dot(v,toward)<ConeCos*MathF.Sqrt(v.LengthSquared()*toward.LengthSquared());
        }

        internal Cue? Read(long t,Dps slot,Vector2 here,Vector2? boss)
        {
            if (done || t<start || t>=start+35000) return null;
            bool ranged=slot is Dps.R1 or Dps.R2;
            int side=slot is Dps.R1 or Dps.M1 ? -1 : 1; // left/right facing wall
            int red=ranged?rangedRed:meleeRed, other=ranged?meleeRed:rangedRed;
            bool towardOther=((other-red)&7)==(side==1?2:6);
            if (banishCast is long cast) {
                if (t>=cast+6000) return null;
                if (badBanish) return new("CHECK BANISH");
                if (conflict || red<0) return BanishTell(banish,cast);
                var axis=(Clock(red,20)-Centre)/20;
                var across=side*Right(axis);
                bool pair=banish==40220;
                Vector2 goal;
                if (ranged) {
                    // In live pulls both ranged pairs normally stay near their
                    // own marker regardless of which red was adjacent.
                    goal=pair ? Centre+14.5f*axis+4.25f*across : Centre+17*axis+4*across;
                } else {
                    if (banishBoss is not Vector2 anchor || Vector2.Dot(anchor-Centre,axis)<6) {
                        if (boss is not Vector2 live || !Inside(live) || Vector2.Dot(live-Centre,axis)<6)
                            return BanishTell(banish,cast);
                        banishBoss=anchor=live;
                    }
                    // Melee take the inner two corners around Shiva, tanks out.
                    goal=pair ? anchor+5*across : anchor-4*axis+4*across;
                }
                if (Vector2.DistanceSquared(goal,Centre)>361) return BanishTell(banish,cast);
                string text=pair ? slot switch {
                    Dps.R1=>"Pair · H1", Dps.R2=>"Pair · H2", Dps.M1=>"Pair · T1", _=>"Pair · T2"
                } : ranged ? "Spread · out" : "Spread · in";
                return new(text,goal,Due:cast+5100);
            }
            if (secondCone || t>=SecondDue+2000)
                return t>=SecondDue+2000 && t<SecondDue+7000 ? new("CHECK BANISH") : null;
            // The opener precedes the coloured sockets by ~5.05s. Never
            // make an actual cast, conflicting sockets or a late seek wait.
            if (!conflict && blue<0 && t-start<5150 && scythe==null && firstKick==null && !redObserved && !firstCone)
                return null;
            if (badBlue || blue<0 || conflict && blues==0) return new("CHECK MIRRORS");

            // Red casts start on the blue donut, ~0.65s BEFORE the cone.
            // A replay can omit the hit: require an active red cast and the
            // legacy two-second guard before recovering wave two by time.
            long recovery=(redCast??FirstDue)+2000;
            bool second=firstCone || secondKick!=null || (redCast!=null || redObserved) && t>=recovery;
            Vector2? next=null;
            if (red>=0 && !conflict) {
                var mirror=Clock(red,20);
                var outward=(mirror-Centre)/20;
                // The DPS next to the other party points through centre; the
                // other opens 45 degrees away. Both stay inside the 4y hole.
                next=towardOther ? mirror-3*outward : mirror+2.15f*(side*Right(outward)-outward);
            }
            if (second) {
                if (next==null) return new("CHECK RED");
                return new("Red · bait",next,Due:SecondDue+(t>=SecondDue?650:0),
                    KeepMoving:!SafeBait(here,Clock(red,20),Clock(other,20)),Rapid:t>=SecondDue);
            }
            if (t>=recovery) return new("CHECK RED");
            var bluePoint=Clock(blue,20);
            var origin=bluePoint;
            var direction=(bluePoint-Centre)/20;
            Vector2? far=null;
            if ((boss??scytheBoss) is Vector2 shiva && Inside(shiva)) {
                if (Vector2.DistanceSquared(shiva,bluePoint)>=23*23) {
                    direction=Vector2.Normalize(bluePoint-shiva);
                    far=ranged?shiva:bluePoint;
                    if (!ranged) { origin=shiva; direction=-direction; }
                } else if (scythe!=null || firstKick!=null) return new("CHECK MIRRORS");
            }
            if (!ranged && far==null) {
                // The approach is independent of Shiva's final position.
                // Never drag a melee back to a temporary five-yalm stop.
                if (scythe!=null || firstKick!=null) return new("CHECK BOSS");
                if (Vector2.Dot(here-Centre,direction)<=-4) return null;
                return new("Opposite blue",Clock((blue+4)&7,5),KeepMoving:true);
            }
            var bait=origin-2.6f*direction+side*1.6f*Right(direction);
            if (far is Vector2 otherSource) {
                if (blueBait is Vector2 prior && Vector2.DistanceSquared(prior,bait)<=.16f && SafeBait(prior,origin,otherSource))
                    bait=prior;
                else if (!SafeBait(bait,origin,otherSource)) return new("CHECK MIRRORS");
            }
            blueBait=bait;
            // The donut deadline changes the countdown, not the assignment.
            // Red becomes current only on the personal cone (or replay recovery).
            return new(ranged?"Blue · bait":"Boss · bait",bait,next,"Red",FirstDue+(t>=FirstDue?650:0),
                KeepMoving:far is Vector2 source && !SafeBait(here,origin,source),PreviewAt:FirstDue+650,Rapid:t>=FirstDue);
        }
    }

    internal sealed class Rampant(long start,bool practice)
    {
        // Read the hexagon clockwise from NW, then swap the two northern
        // corners and the two cardinals. Even indices end up in the N group.
        static readonly int[] Ring=[2,3,0,1,5,4,7,6];
        static readonly Vector2[] Towers=[new(113.8564f,92),new(100,116),new(86.1436f,92),
            new(113.8564f,108),new(100,84),new(86.1436f,108)];
        static readonly string[] TowerNames=["NE TOWER","S TOWER","NW TOWER","SE TOWER","N TOWER","SW TOWER"];
        const float Scale=1f/2.358f;
        static readonly Vector2[] Hex=[new(-13.7f,-7),new(0,-16.1f),new(13.7f,-7),
            new(13.7f,7),new(0,16.1f),new(-13.7f,7)];
        static readonly Vector2[] Lane=[new(-45,0),new(-30,0),new(-15,0),new(-15,-15),new(-15,-30)];
        static readonly string[] West=["W BAIT 1/5","IN 2/5","IN 3/5","LEFT · N 4/5","N 5/5"];
        static readonly string[] East=["E BAIT 1/5","IN 2/5","IN 3/5","LEFT · S 4/5","S 5/5"];

        sealed class Member
        {
            internal bool Bait,Owner,Curse,Linked,LateWeight;
            internal int Drops,Stacks;
        }
        readonly Dictionary<uint,Member> members=[];
        long firstTell;
        Member Get(long t,uint id)
        {
            if (members.Count==0) firstTell=t;
            if (!members.TryGetValue(id,out var m)) members.Add(id,m=new());
            return m;
        }
        static bool PlayerId(uint id) => id is not (0 or 0xE0000000);
        bool outer,myStack,firstBurst,secondBurst,center,banished,done;
        int wall=-1,joined=-1;
        long powerful,banish,house,fastCast,slowCast;
        uint banishId;
        int firstCamp;
        readonly Dictionary<uint,int> orbs=[];

        internal void Mark(long t,uint who)
        {
            if (PlayerId(who) && t-start is >=4200 and <=12500) Get(t,who).Bait=true;
        }
        internal void Chain(long t,uint source,uint target,uint id)
        {
            if (id is not (110 or 111) || t-start is <4200 or >25000 || !PlayerId(source) || !PlayerId(target)) return;
            // Only membership matters. Direction and packet order can change
            // when the same party gets the curse.
            if (source!=target) Get(t,source).Linked=Get(t,target).Linked=true;
        }
        internal void Status(long t,uint who,uint id,int stacks)
        {
            if (!PlayerId(who) || t-start<4200) return;
            if (id==2257)
            {
                // Initial or first-tower stacks can also be 2. Only a fresh
                // reading after Powerful Light can authorize a center soak.
                if (!center && t-start is >=22200 and <=32000 && (powerful==0 || t>=powerful+250))
                    Get(t,who).Stacks=stacks;
            }
            else if (t-start<=25000)
            {
                if (id==4157) Get(t,who).Owner=true;
                if (id==4158) Get(t,who).Curse=true;
                if (id==4159 && t-start>=18000) Get(t,who).LateWeight=true;
            }
        }

        internal void Cast(long t,uint source,uint id,Vector2? pos)
        {
            long age=t-start;
            if (id==40189 && age is >=35500 and <=39000 && house==0) house=t;
            if (id is 40220 or 40221 && age is >=27500 and <=30500)
            {
                if (banish==0) { banish=t; banishId=id; }
                else if (banishId!=id) banishId=0;
            }
            if (id!=40219 || pos is not Vector2 p) return;
            // A missing first wave is not evidence that the next cast is fast.
            // N/SE/SW are one triangle, S/NE/NW the other. Any of the three
            // casters locates the cardinal, even if the cardinal isn't loaded.
            bool first=age is >=18000 and <=20650;
            if (!first && age is not (>=21000 and <=23700)) return;
            int i=0;
            while (i<Towers.Length && !(Vector2.DistanceSquared(p,Towers[i])<4)) ++i;
            if (i==Towers.Length) return;
            int camp=(i is 3 or 4 or 5)==first ? 1 : -1;
            if (source!=0 && orbs.TryGetValue(source,out int seen) && seen!=i) { firstCamp=2; return; }
            if (source!=0) orbs[source]=i;
            if (firstCamp!=0 && firstCamp!=camp) { firstCamp=2; return; }
            firstCamp=camp;
            if (first && fastCast==0) fastCast=t;
            if (!first && slowCast==0) slowCast=t;
        }

        long Hammer(int wave) => start+(practice ? 12850+1580*wave : 12913+1560*wave);
        internal void Hit(long t,uint id,uint source,uint target,bool mine)
        {
            long age=t-start;
            switch (id)
            {
                case 40218:
                    // Bucket by the snapshot, not the number of helpers or the
                    // hit list: clipping the other bait must not advance mine.
                    for (int i=0;i<5;++i)
                    {
                        if (Math.Abs(t-Hammer(i))>700) continue;
                        if (PlayerId(target))
                        {
                            var m=Get(t,target);
                            m.Bait=true;
                            m.Drops=Math.Max(m.Drops,i+1);
                        }
                        break;
                    }
                    break;
                case 40213 when age is >=14500 and <=17750: outer=true; break;
                case 40217 when age is >=20500 and <=23300:
                    if (powerful==0) powerful=t;
                    myStack|=mine;
                    break;
                case 40219 when age is >=23000 and <=25650: firstBurst=true; break;
                case 40219 when age is >=26000 and <=28700: secondBurst=true; break;
                case 40213 when age is >=29300 and <=32300: center=true; break;
                case 40222 or 40223 when age is >=32500 and <=35600: banished=true; break;
                case 40188 when age is >=41300 and <=44500: done=true; break;
            }
        }

        // The two rows read W to E: H1 H2 T1 T2 / R1 R2 M1 M2.
        // H1 R1 R2 H2 is the west-side adjustment priority, except that
        // within ANY single column the DPS rotates west and support east.
        static int WestRank(int seat) => seat switch { 6=>0,2=>1,7=>2,3=>3,4=>4,0=>5,5=>6,_=>7 };
        static int Duty(int seat,int mask)
        {
            if ((mask & (1<<seat))!=0)
            {
                int other=BitOperations.TrailingZeroCount((uint)(mask^(1<<seat)));
                return WestRank(seat)<WestRank(other) ? 6 : 7;
            }
            // Two supports baiting: R1 moves from the tail into NW. Two DPS
            // baiting: T2 already falls into SE in this clockwise ordering.
            int n=(mask&0xF0)==0 ? 1 : 0;
            foreach (int s in Ring)
            {
                if (s==seat) return n%6;
                if ((mask&(1<<s))==0) ++n;
            }
            return -1;
        }

        // Manual slot: an unseated tank can be T1 or T2, never a DPS.
        // Count available seats instead of guessing the missing names.
        struct Unseated
        {
            int count,tanks,healers,dps;
            internal void Add(uint id)
            {
                ++count;
                if (id.GetObject() is not IPlayerCharacter pc) return;
                switch (pc.GetRole()) {
                    case CombatRole.Tank: ++tanks; break;
                    case CombatRole.Healer: ++healers; break;
                    case CombatRole.DPS: ++dps; break;
                }
            }
            internal readonly bool Fits(int free) => count==0 ||
                BitOperations.PopCount((uint)free)>=count && BitOperations.PopCount((uint)free&3)>=tanks &&
                BitOperations.PopCount((uint)free&12)>=healers && BitOperations.PopCount((uint)free&240)>=dps;
        }

        const int Incomplete=-2;
        int Assignment(long t,int seat,uint me,uint[] seats,Vector2 here,bool group)
        {
            int owners=0,withCurse=0,baits=0;
            foreach (var (_,m) in members)
            {
                if (m.Owner) ++owners;
                if (m.Owner || m.Curse) ++withCurse;
                if (m.Bait) ++baits;
            }
            if (owners>6) return -1;
            // Six chain statuses are the assignment. Never let a replayed
            // tether, Weight, icon or Hammer hit change those six owners.
            bool complete=owners==6 || withCurse==6;
            int linked=0,marked=0,free=0;
            Unseated chains=default,marks=default;
            for (int i=0;i<8;i++)
            {
                if (seats[i]==0) { if (i!=seat) free|=1<<i; }
                else if (seats.AsSpan(0,i).Contains(seats[i])) return -1;
            }
            foreach (var (id,m) in members)
            {
                bool chain=m.Owner || owners<6 && m.Curse || !complete && baits<2 && m.Linked;
                bool mark=!complete && m.Bait;
                if (!chain && !mark) continue;
                if (chain && mark) return -1;
                int s=id==me ? seat : Array.IndexOf(seats,id);
                if (s<0) { if (chain) chains.Add(id); else marks.Add(id); }
                else if (chain) linked|=1<<s;
                else marked|=1<<s;
            }
            if (free==0)
            {
                if (!chains.Fits(0) || !marks.Fits(0)) return -1;
                if (BitOperations.PopCount((uint)linked)==6) return Duty(seat,255^linked);
                if (BitOperations.PopCount((uint)marked)==2) return Duty(seat,marked);
            }

            // Accept only the personal answer shared by every possible pair.
            // After the towers, different towers can still mean the same camp.
            int duty=-1;
            for (int a=1;a<128;a<<=1)
            for (int b=a<<1;b<256;b<<=1)
            {
                int mask=a|b;
                if ((mask&linked)!=0 || (mask&marked)!=marked ||
                    !chains.Fits(free&~mask) || !marks.Fits(free&mask)) continue;
                int candidate=Duty(seat,mask);
                if (duty<0) duty=candidate;
                else if (candidate!=duty && (!group || candidate%2!=duty%2))
                {
                    // A personal snapshot at the wall or at a stack can
                    // establish that lane without the opening assignment.
                    if (myStack) {
                        if (joined<0 && t-powerful<=700 && MathF.Abs(here.Y-100)>12) joined=here.Y<100?0:1;
                        if (joined>=0) return joined;
                    }
                    if ((marked&(1<<seat))!=0) {
                        if (wall<0 && members[me].Drops==1 && t<=Hammer(0)+700 &&
                            MathF.Abs(here.Y-100)<4 && MathF.Abs(here.X-100)>16) wall=here.X<100 ? 6 : 7;
                        if (wall>=0) return wall;
                    }
                    return Incomplete;
                }
            }
            return duty;
        }

        // Only the triangle about to resolve is forbidden. The four-stack
        // deliberately starts in a future Burst and the next dodge swaps gaps.
        readonly ref struct Floor(ReadOnlySpan<Vector2> puddles,bool outside=false,int burst=0)
        {
            readonly ReadOnlySpan<Vector2> pools=puddles;
            readonly int first=outside ? -1 : 0;
            readonly int count=puddles.Length+(burst==0 ? 0 : 3);
            readonly int triangle=burst>0 ? 3 : 0;
            (Vector2 At,float Radius) Zone(int i) => i<0 ? (Centre,4) :
                i<pools.Length ? (pools[i],6) : (Towers[triangle+i-pools.Length],11);

            internal bool Clear(Vector2 from,Vector2 to) => Clear(from,to,out _);
            internal bool Clear(Vector2 from,Vector2 to,out int flank)
            {
                flank=1;
                if (!Inside(to)) return false;
                var step=to-from;
                float length=step.LengthSquared();
                for (int i=first;i<count;++i)
                {
                    var (p,r)=Zone(i);
                    float dot=Vector2.Dot(p-from,step);
                    // Leave a drop underfoot, but never step deeper into it
                    // or stop in it. Check this separately for every overlap.
                    var nearest=dot<=0 || dot>=length ? to : from+step*(dot/length);
                    if (Vector2.DistanceSquared(nearest,p)<=(r+.06f)*(r+.06f)) {
                        if (step.X*(p.Y-from.Y)>step.Y*(p.X-from.X)) flank=-1;
                        return false;
                    }
                }
                return true;
            }

            internal float Arrival(Vector2 goal,float requested,bool soak)
            {
                float radius=Vector2.Distance(goal,Centre);
                float room=soak ? 4-radius : 20-radius;
                for (int i=first;i<count;++i)
                {
                    var (p,r)=Zone(i);
                    float d=Vector2.DistanceSquared(p,goal);
                    if (d<(r+requested+HoldSlack+.02f)*(r+requested+HoldSlack+.02f))
                        room=MathF.Min(room,MathF.Sqrt(d)-r);
                }
                return MathF.Min(requested,room-HoldSlack-.02f);
            }

            // In route coordinates, the tangent from the origin towards
            // +Y has direction (x*h-y*r, x*r+y*h), h = tangent length.
            // Its X/Y slope bounds how far forward we can move per yard
            // sideways. Already in the circle? Only allow outward travel.
            static float Slope(float x,float y,float r)
            {
                float h=x*x+y*y-r*r;
                if (h<=0) return -y/x-.01f;
                h=MathF.Sqrt(h);
                return (x*h-y*r)/(x*r+y*h);
            }

            // Two tangents joined by a short parallel leg, once per flank.
            // Fit the envelope of all blocking circles, then validate every
            // leg against the full field, including off-axis pools and rim.
            internal Route? Around(Vector2 from,Vector2 goal,Vector2 along,float length,int sign)
            {
                var across=new Vector2(-along.Y,along.X)*sign;
                float width=0,enter=float.PositiveInfinity,exit=float.PositiveInfinity;
                for (int i=first;i<count;++i)
                {
                    var (p,r)=Zone(i);
                    float x=Vector2.Dot(p-from,along),y=Vector2.Dot(p-from,across);
                    r+=.18f;
                    if (x<=0 || x>=length || MathF.Abs(y)>=r) continue;
                    width=MathF.Max(width,y+r);
                    enter=MathF.Min(enter,Slope(x,y,r));
                    exit=MathF.Min(exit,Slope(length-x,y,r));
                }
                if (width==0) return null;
                var a=from+width*(across+enter*along);
                var b=goal+width*(across-exit*along);
                if (Vector2.DistanceSquared(a,Centre)>19.8f*19.8f || Vector2.DistanceSquared(b,Centre)>19.8f*19.8f) return null;
                return new(a,b,goal);
            }
        }

        readonly record struct Route(Vector2 A,Vector2 B,Vector2 End);
        Route? route;
        Vector2 routeGoal;
        long routeDue;

        static Cue? Guide(Floor floor,Route path,Vector2 here,Cue cue,bool soak)
        {
            var (a,b,end)=path;
            float arrival=floor.Arrival(end,cue.Arrival,soak);
            if (arrival<.05f) return null;
            var move=cue with { To=end,Arrival=arrival,Rapid=true };
            if (floor.Clear(here,end)) return move;
            if (!floor.Clear(b,end)) return null;
            if (floor.Clear(here,b)) return move.Via(b);
            return floor.Clear(here,a) && floor.Clear(a,b) ? move.Via(a,b) : null;
        }

        Cue Safe(Cue cue,Vector2 here,ReadOnlySpan<Vector2> puddles,bool outside=false,bool soak=false,int burst=0)
        {
            var floor=new Floor(puddles,outside,burst);
            var goal=cue.To!.Value;
            float room=floor.Arrival(goal,cue.Arrival,soak);
            // Keep the first clear flank until it is blocked. The clock
            // describes the snapshot, not whether we can make the walk.
            if (routeGoal==goal && routeDue==cue.Due && route is Route old &&
                Guide(floor,old,here,cue,soak) is Cue saved) return saved;
            route=null;
            if (room>=.05f) {
                if (floor.Clear(here,goal,out int flank)) return cue with { Arrival=room };
                float length=Vector2.Distance(here,goal);
                var along=(goal-here)/length;
                for (int i=0;i<2;i++,flank=-flank)
                {
                    if (floor.Around(here,goal,along,length,flank) is not Route path) continue;
                    // On a detour the near edge of Bright Hunger is enough.
                    var last=path.B-goal;
                    if (soak && last.LengthSquared()>3.4f*3.4f)
                        path=path with { End=goal+3.4f*Vector2.Normalize(last) };
                    if (Guide(floor,path,here,cue,soak) is not Cue move) continue;
                    routeGoal=goal;
                    routeDue=cue.Due;
                    route=path;
                    return move;
                }
            }
            return cue.MarkOnly(puddles.IsEmpty ? "CHECK PATH" : "CHECK PUDDLES");
        }

        Vector2 Conga(Dps slot)
        {
            if (practice) return Centre+(slot switch {
                Dps.R1=>new Vector2(-7.1f,4.3f), Dps.R2=>new Vector2(-3,7.45f),
                Dps.M1=>new Vector2(2.45f,7.45f), _=>new Vector2(6.45f,4.4f) });
            return Centre+(slot switch {
                Dps.R1=>new Vector2(-7.2f,4.8f), Dps.R2=>new Vector2(-2.9f,8),
                Dps.M1=>new Vector2(2.9f,8), _=>new Vector2(7.2f,4.8f) });
        }
        Vector2 Dodge(int side,bool wide) => Centre+side*(practice
            ? Scale*(wide ? new Vector2(26.6f,-36.2f) : new Vector2(16.7f,-42))
            : wide ? new Vector2(12.7f,-14.1f) : new Vector2(5.9f,-18));

        Cue Group(long t,int duty,uint me,Vector2 here,ReadOnlySpan<Vector2> puddles)
        {
            int side=duty%2==0 ? 1 : -1;
            long stackAt=start+(practice ? 22000 : 21911);
            long burstAt=fastCast!=0 ? fastCast+5000 : start+(practice ? 24430 : 24315);
            var group=Centre+new Vector2(0,-45*Scale*side);
            bool known=firstCamp is 1 or -1,fast=side==firstCamp;
            // Weight can vanish just before Powerful Light. A late loss on
            // a living holder can recover a missed hit, not move the stack.
            if (powerful==0 && !firstBurst && fastCast!=0 && t>=stackAt+250)
                foreach (var (id,m) in members)
                    if (m.LateWeight && id.GetObject() is IPlayerCharacter { IsDead:false } pc && !pc.HasStatus(4159))
                    { powerful=stackAt; break; }
            if (powerful==0 && !firstBurst)
            {
                if (t>stackAt+650) return new("CHECK STACK");
                var meet=group;
                if (practice && (duty>=6 || known)) meet=Centre+new Vector2(10.8f,-43)*(side*Scale);
                if (!practice && known) meet=Centre+side*(fast ? new Vector2(9.5f,-16.3f) : new Vector2(5.9f,-18));
                string label=known ? fast ? "FAST · STACK CW" : "SLOW · STACK CW" :
                    firstCamp==2 || t>stackAt-1650 ? side>0 ? "N STACK · CHECK ORBS" : "S STACK · CHECK ORBS" :
                    side>0 ? "N STACK" : "S STACK";
                return Safe(new(label,meet,known ? Dodge(side,fast) : null,"DODGE",stackAt,Rapid:known),here,puddles);
            }
            if (!known) return new("CHECK ORBS");
            long secondAt=slowCast!=0 ? slowCast+5000 : burstAt+3000;
            if (t>(firstBurst ? secondAt : burstAt)+650) return new("CHECK ORBS");
            var first=Dodge(side,fast);
            var second=Dodge(side,!fast);
            bool outside=firstBurst && members.TryGetValue(me,out var mine) && mine.Stacks==3;
            int active=firstBurst ? -firstCamp : firstCamp;
            var burstFloor=new Floor(puddles,outside,active);
            if (!practice && fast)
            {
                // The vacated cardinal opens a return toward center, not
                // another trip to the rim. Keep the rim route if the inside
                // cut would run deeper into the pending flank or a drop.
                var inner=Centre+side*new Vector2(.5f,-12);
                var nextFloor=firstBurst ? burstFloor : new Floor(puddles,false,-firstCamp);
                if (nextFloor.Clear(firstBurst ? here : first,inner) && nextFloor.Arrival(inner,.12f,false)>=.05f)
                    second=inner;
            }
            var goal=firstBurst ? second : first;
            // An orb is a dodge, not a precision bait. Already clear in
            // the assigned gap? Don't pull back out to its exact waypoint.
            if (!practice && (100-here.Y)*side>5 && (here.X-100)*side>0 &&
                (Vector2.DistanceSquared(here,goal)<=4 || firstBurst && fast && Vector2.DistanceSquared(here,Centre)<=144) &&
                burstFloor.Arrival(here,.4f,false)>=.4f) goal=here;
            return Safe(firstBurst ? new(fast ? "BACK IN" : "CW INTO GAP",goal,Due:secondAt,Arrival:.12f,Rapid:true)
                : new(fast ? "FAST · CW" : "SLOW · CW",goal,second,"GAP",burstAt,Arrival:.12f,Rapid:true),here,puddles,
                outside:outside,burst:active);
        }

        Cue Middle(long t,Dps slot,uint me,uint[] seats,Vector2 here,ReadOnlySpan<Vector2> puddles,Vector2 clock,string plan)
        {
            if (!members.TryGetValue(me,out var m) || m.Stacks is not (2 or 3)) return new("CHECK STACKS");
            var goal=Centre;
            if (m.Stacks==3)
            {
                // Three stays out regardless of the old chains or orb order.
                goal=Clock(DpsClock(slot),6);
                int duty=firstCamp is 1 or -1 ? Assignment(t,Seat(slot),me,seats,here,true) : -1;
                if (duty>=0)
                {
                    int side=duty%2==0 ? 1 : -1;
                    if (practice || (100-goal.Y)*side<=0)
                        goal=Centre+side*Scale*(side==firstCamp ? new Vector2(0,-16.1f) : new Vector2(12,-7));
                }
                // Wait anywhere clear along the assigned outward lane.
                var lane=Vector2.Normalize(goal-Centre);
                var offset=here-Centre;
                if (Vector2.Dot(offset,lane)>0 && MathF.Abs(lane.X*offset.Y-lane.Y*offset.X)<=2 &&
                    new Floor(puddles,true,0).Arrival(here,.4f,false)>=.4f) goal=here;
            }
            return Safe(new(m.Stacks==2 ? "2 · CENTER" : "3 · WAIT OUT",goal,banishId==0 ? null : clock,
                plan,start+(practice ? 30800 : 30817)),here,puddles,outside:m.Stacks==3,soak:m.Stacks==2);
        }

        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,Vector2 here,ReadOnlySpan<Vector2> puddles,bool lost=false)
        {
            long age=t-start;
            if (done || age<0 || age>44400 || house!=0 && t>house+6800) return null;
            int seat=Seat(slot);
            if (seat<0 || !PlayerId(me) || seats.Length!=8 || (lost || seats[seat]!=0) && seats[seat]!=me ||
                seats.AsSpan(0,seat).Contains(me) || seats.AsSpan(seat+1).Contains(me)) return new("CHECK SLOT");
            int octant=DpsClock(slot);
            if (house!=0 || banished)
                return Safe(new("HOUSE · CLOCK",Clock(octant,practice ? 12*Scale*MathF.Sqrt(2) : 7),
                    Due:house==0 ? 0 : house+(practice ? 5720 : 5872)),here,puddles);
            // A raise cannot recover a chain, bait lane or Lightsteeped
            // count. Only independent snapshots may resume the clock calls.
            if (lost && !center) return new("CHECK LR · assignment lost");
            if (age>35000) return new("CHECK BANISH");
            if (center || secondBurst || banish!=0)
            {
                string plan=banishId==40220 ? "PAIR" : "SPREAD";
                var clock=Clock(octant,practice ? 12*Scale*MathF.Sqrt(2) : banishId==40220 ? 7.5f : 11);
                if (center) return banishId==0 || t>banish+5800 ? new("CHECK BANISH") :
                    Safe(new(plan,clock,Due:banish+5100),here,puddles);
                if (age>31500) return new("CHECK TOWER");
                return Middle(t,slot,me,seats,here,puddles,clock,plan);
            }
            if (age>28100) return new("CHECK ORBS");
            if (age<6400 && members.Count==0) return new("LR · LINE UP",Conga(slot),Due:start+(practice ? 5750 : 5834));
            bool group=powerful!=0 || firstBurst || fastCast!=0 || slowCast!=0;
            int duty=Assignment(t,seat,me,seats,here,group);
            // The two marks and six links need not share a frame. Give
            // only an incomplete opening set one object scan to finish.
            if (duty==Incomplete && age<6400 && t-firstTell<80) return null;
            if (duty<0) return new("CHECK CHAINS");
            if (!group)
            {
                if (duty>=6)
                {
                    int n=members.TryGetValue(me,out var m) ? m.Drops : 0;
                    if (n<5)
                    {
                        if (t>Hammer(n)+700) return new("CHECK BAIT");
                        float factor=duty==6 ? Scale : -Scale;
                        return Safe(new((duty==6 ? West : East)[n],Centre+factor*Lane[n],
                            n<4 ? Centre+factor*Lane[n+1] : null,n==2 ? "LEFT" : "NEXT",
                            Hammer(n)-(practice ? 350 : 0),Arrival:.18f,PreviewAt:Hammer(n),Rapid:n!=0),here,puddles);
                    }
                }
                else if (!outer)
                {
                    if (age>16900) return new("CHECK TOWER");
                    if (age<9300) return Safe(new("HEX",Centre+Scale*Hex[duty],Towers[duty],TowerNames[duty],start+9300),here,puddles);
                    return Safe(new(TowerNames[duty],Towers[duty],Due:start+(practice ? 16000 : 16165),Arrival:.8f),here,puddles);
                }
            }
            return Group(t,duty,me,here,puddles);
        }
    }

    internal sealed class Veil(long start)
    {
        // Live clocks: thrust 2.32s after Zero's damage, thaw ~16.46s later.
        long pushDue=start+13200,ice=start+36800;
        bool zero,pushed,frozen,thawed,casting,finished,lightsGone;
        long cone=-1,coneHit=-1,helper=-1,storm=-1,visual=-1;
        long dodgeDue;
        bool dodgeRay;
        Vector2 sidestep;
        struct Shape
        {
            public uint Source;
            public long At;
            public bool Cone,Done,Conflict,PacketOrigin,PacketDirection;
            public Vector2? Origin,OtherOrigin,Direction,OtherDirection;
        }
        // Up to four cones plus two Storm waves (next casts can precede the old hits).
        readonly Shape[] shapes=new Shape[12];
        readonly uint[] light=new uint[4];
        readonly bool[] dead=new bool[4];
        readonly int[] side=[1,1,1,1];
        readonly (uint Source,uint Target,long Changed)[] links=new (uint,uint,long)[4];
        long linked=-1,ray=-1,cornerAt=-1,unknownDropUntil;
        int rays;
        uint rayCrystal;
        readonly (long At,Vector2 Pos,bool Mine)[] drops=new (long,Vector2,bool)[12];
        int dropCount;
        Vector2? corner,firstDrop,approach,exitBait;
        readonly record struct Lane(Vector2 Drop,Vector2 Edge,Vector2 Launch,Vector2 End,Vector2 Exit);
        Lane? wide;

        internal void Freeze(long t,bool active)
        {
            if (active) {
                if (!pushed) { pushed=true; pushDue=t-600; }
                frozen=true;
            } else if (frozen) { frozen=false; thawed=true; }
        }

        static int Cardinal(Vector2 p)
        {
            var d=p-Centre;
            return MathF.Abs(d.X)>MathF.Abs(d.Y)?(d.X>0?1:3):(d.Y>0?2:0);
        }
        internal bool Active(long t) => !finished && t<ice+40000;
        internal int Light(uint actor,Vector2 pos,bool alive)
        {
            int k=Cardinal(pos);
            if (!(Vector2.DistanceSquared(pos,Clock(k*2,15))<=1)) return -1;
            light[k]=actor; dead[k]=!alive;
            return k;
        }
        bool Gone(uint source)
        {
            if (lightsGone) return true;
            for (int i=0;i<4;i++) if (light[i]==source && dead[i]) return true;
            return false;
        }

        // Dark crystals sit on the four diagonals, 8y from centre. A reused
        // helper's ground target can still be the target of its last spell.
        static bool AtDark(Vector2 p) =>
            Vector2.DistanceSquared(Vector2.Abs(p-Centre),new Vector2(MathF.Sqrt(32)))<1;

        internal void Cast(long t,uint source,uint id,Vector2? pos,float? rotation,
            bool observed=false,Vector2? actor=null)
        {
            if (id==40259) {
                if (!casting) { ice=t; casting=thawed=true; }
                return;
            }
            if (id is not (40256 or 40258 or 40262)) return;
            thawed=true;
            bool blizzard=id!=40256;
            if (blizzard) {
                if (cone<0 || t-cone>4000) cone=t;
                // The crystal visual always points out, even for a misbait. Only the
                // helper's cast coordinates and facing describe the actual cone.
                if (id==40258) return;
                helper=t;
                if (pos is not Vector2 at || !AtDark(at))
                    pos=actor is Vector2 from && AtDark(from)?from:null;
            } else if (storm<0 || t-storm>3000) storm=t;
            int index=-1;
            for (int i=0;i<shapes.Length;i++) {
                ref var old=ref shapes[i];
                if (old.Source==source && old.Cone==blizzard && t-old.At<=3700) { index=i; break; }
                if (index<0 && (old.Source==0 || t-old.At>3700)) index=i;
            }
            if (index<0 || source==0) return;
            ref var s=ref shapes[index];
            if (s.Source==0 || t-s.At>3700) s=new() { Source=source,At=t,Cone=blizzard };
            // Polls can fill either missing field, never revise a locked cast.
            // A real cast packet takes priority even if the poll arrived first.
            if (pos is Vector2 p && Inside(p) && (!observed || s.Origin==null)) {
                if (s.PacketOrigin) {
                    if (s.Origin is Vector2 prev && Vector2.DistanceSquared(prev,p)>.25f) {
                        if (s.OtherOrigin is Vector2 alt && Vector2.DistanceSquared(alt,p)>.25f) s.Conflict=true;
                        else s.OtherOrigin=p;
                    }
                } else {
                    s.Origin=p;
                    s.PacketOrigin=!observed;
                    if (!blizzard) {
                        int k=Cardinal(p);
                        var axis=Clock(2*k,1)-Centre;
                        if (Vector2.DistanceSquared(p,Centre+axis*15)<49)
                            side[k]=Vector2.Dot(p-Centre,new(-axis.Y,axis.X))>=0?-1:1;
                    }
                }
            }
            if (blizzard && rotation is float r && float.IsFinite(r) &&
                (!observed || s.Direction==null && s.Origin!=null)) {
                var dir=Forward(r);
                if (!s.PacketDirection) {
                    s.Direction=dir;
                    s.PacketDirection=!observed;
                } else if (s.Direction is Vector2 prev && Vector2.Dot(prev,dir)<.998f) {
                    if (s.OtherDirection is Vector2 alt && Vector2.Dot(alt,dir)<.998f) s.Conflict=true;
                    else s.OtherDirection=dir;
                }
            }
        }

        internal void Tether(long t,uint source,uint target,uint id)
        {
            if (id==37) { lightsGone=true; return; }
            // 8 reappears ~90ms BEFORE Ray lands; it isn't a pass or cancellation.
            if (id!=84 || source==0) return;
            if (target!=0 && linked<0) linked=t;
            for (int i=0;i<links.Length;i++) {
                ref var link=ref links[i];
                if (link.Source!=0 && link.Source!=source) continue;
                if (target==0 && (link.Source==0 || t-linked>=4600 || t-link.Changed<150)) return;
                if (link.Target!=target) link=(source,target,t);
                return;
            }
        }

        internal void Hit(long t,uint id,uint source,uint target,Vector2? pos,bool mine)
        {
            switch (id) {
                case 40333:
                    if (!zero && !pushed) { pushDue=t+2320; zero=true; }
                    break;
                case 40334: case 40121: case 40226: finished=true; break;
                case 40225:
                    if (!pushed) { pushed=true; pushDue=t; }
                    break;
                case 40258: case 40262:
                    if (cone>=0 && t-cone>2500 && coneHit<cone) coneHit=t;
                    break;
                case 40255:
                    if (visual<0 || t-visual>3000) visual=t;
                    break;
                case 40256:
                    foreach (ref var s in shapes.AsSpan())
                        if (!s.Cone && s.Source==source && t-s.At>2500) s.Done=true;
                    break;
                case 40257:
                    // A new object is visible only ~0.6-0.9s AFTER the snapshot.
                    if (mine && ray>=0 && t-ray<1200) return;
                    if (pos==null) unknownDropUntil=t+1200;
                    else if (dropCount<drops.Length) drops[dropCount++]=(t,pos.Value,mine);
                    if (!mine) return;
                    ray=t; rays++;
                    if (rays==1) firstDrop=pos;
                    foreach (var link in links) if (link.Target==target) rayCrystal=link.Source;
                    break;
            }
        }

        static bool ClearPath(Vector2 here,Vector2 to,Vector2 pool)
        {
            var offset=pool-here;
            // Waiting at the current point has no destination or arrival
            // drift. Require the same clearance as any point on a run.
            if (here==to) return offset.LengthSquared()>4.25f*4.25f;
            if (Vector2.DistanceSquared(to,pool)<4.65f*4.65f) return false;
            var delta=to-here;
            float along=Vector2.Dot(offset,delta);
            // Object and snapshot coordinates can differ slightly even at rest.
            // Moving out of the puddle underfoot is fine; crossing another isn't.
            return offset.LengthSquared()<.36f || along<=0 || along>=delta.LengthSquared() ||
                Vector2.DistanceSquared(here+delta*(along/delta.LengthSquared()),pool)>4.25f*4.25f;
        }
        bool ClearPools(long t,Vector2 here,Vector2 to,ReadOnlySpan<Vector2> puddles)
        {
            foreach (var p in puddles) if (!ClearPath(here,to,p)) return false;
            for (int i=0;i<dropCount;i++) {
                var drop=drops[i];
                // Keep our own snapshots through the return and next dodge, even
                // if a puddle object goes missing during the run.
                if ((t-drop.At<1500 || drop.Mine && corner!=null && t-ray<4300) &&
                    !ClearPath(here,to,drop.Pos)) return false;
            }
            return true;
        }
        static bool InCone(Vector2 offset,Vector2 dir)
        {
            // Ten-degree half angle plus clearance for the hold radius.
            float forward=Vector2.Dot(dir,offset);
            return forward>-.6f && MathF.Abs(dir.X*offset.Y-dir.Y*offset.X)<forward*.177f+.65f;
        }
        static bool Blocks(in Shape s,Vector2 origin,Vector2 here,Vector2 to,bool checkLeg)
        {
            var offset=to-origin;
            if (s.Cone) return s.Direction is Vector2 dir &&
                (InCone(offset,dir) || s.OtherDirection is Vector2 other && InCone(offset,other));
            if (offset.LengthSquared()<7.6f*7.6f) return true;
            // A Ray leg can end beyond a Storm that lands during this
            // move. Leave a circle underfoot, never cut across it.
            if (!checkLeg) return false;
            var leg=to-here;
            float along=Vector2.Dot(origin-here,leg);
            return along>0 && along<leg.LengthSquared() &&
                Vector2.DistanceSquared(here+leg*(along/leg.LengthSquared()),origin)<7.6f*7.6f;
        }
        bool Safe(long t,Vector2 here,Vector2 to,ReadOnlySpan<Vector2> puddles,bool imminentOnly=false,long through=long.MaxValue)
        {
            if (!ClearPools(t,here,to,puddles)) return false;
            foreach (ref readonly var s in shapes.AsSpan()) {
                if (s.Done || t-s.At>3700 || s.At+3300>through || imminentOnly && t-s.At<2000 || s.Origin is not Vector2 origin ||
                    (s.Cone?coneHit>=s.At:lightsGone)) continue;
                // Test both reported hazards, not a guessed average or a
                // blanket veto on every other player's unrelated route.
                if (Blocks(s,origin,here,to,through!=long.MaxValue) ||
                    s.OtherOrigin is Vector2 alt && Blocks(s,alt,here,to,through!=long.MaxValue)) return false;
            }
            return true;
        }

        Cue FirstRay(long t,Vector2 here,Vector2 axis,bool locked,ReadOnlySpan<Vector2> puddles)
        {
            long hit=linked+5120;
            long aim=cone>=0?cone+5380:ice+15840;
            long due=!locked && aim>t?Math.Min(aim,hit):hit;
            // Extend a new tether to the outer ray. During the final lock
            // window keep the normal cone bait instead of changing the drop.
            var inner=Centre+axis*10.4f;
            var goal=approach??(t-linked>=4600?inner:Centre+axis*16);
            if (goal!=inner && !Safe(t,here,goal,puddles,through:hit+100)) goal=inner;
            var cue=new Cue("Bait · ray tether",goal,Due:due,Arrival:.12f,Rapid:true);
            if (goal==inner && !Safe(t,here,inner,puddles,through:hit+100)) return cue.MarkOnly("CHECK PATH");
            approach=goal;
            return cue;
        }

        // A pool on the normal bait seals the inside return. Go around
        // it on one side, stopping short of Storm 4 until it resolves.
        // The next cast will need a separate exit on the cone lock.
        Cue WideRay(long t,Vector2 here,Vector2 axis,Vector2 across,bool dodging,ReadOnlySpan<Vector2> puddles)
        {
            const float arrival=.12f;
            if (corner==null || firstDrop==null) return new("CHECK · ray");
            if (rays==1 && wide==null) {
                for (int side=1;side>=-1;side-=2) {
                    var lateral=across*side;
                    var to=Centre+axis*3.56f+lateral*1.15f;
                    if (!Safe(t,here,to,puddles)) continue;
                    wide=new Lane(to,Centre+axis*6.94f+lateral*4.8f,Centre+axis*9.48f+lateral*5.9f,
                        Centre+axis*16.2f+lateral*1.7f,Centre+axis*17.8f-lateral*1.1f);
                    break;
                }
            }
            if (wide is not Lane path) return new("CHECK · ray path");
            var (drop,edge,launch,end,exit)=path;
            if (rays==3 && dodging) {
                long dodge=cone+3300;
                foreach (ref readonly var s in shapes.AsSpan())
                    if (!lightsGone && !s.Cone && !s.Done && s.Source!=0 && s.At+3300>t)
                        dodge=Math.Min(dodge,s.At+3300);
                var cue=new Cue("Dodge cone",exit,Due:dodge,Arrival:arrival,Rapid:true);
                return Safe(t,here,exit,puddles)?cue:cue.MarkOnly("CHECK CONE");
            }

            // These are mandatory stops. Check only this leg: a later
            // Storm or a future Ray drop isn't part of the current move.
            long release=cornerAt+3470,depart=cornerAt+4140,due=cornerAt+5380;
            bool edgeWait=rays==2 && (t<release || t<depart && !Safe(t,here,launch,puddles,through:due));
            Cue move=rays==1 ? new("Leave puddle · next ray",drop,Due:ray+2080,Arrival:arrival,Rapid:true) :
                edgeWait ? new("Leave puddle · Storm edge",edge,Due:release,Arrival:arrival,Timer:Deadline.Move,Rapid:true) :
                rays==2 && t<depart ? new("Stage · next ray",launch,Due:depart,Arrival:arrival,Timer:Deadline.Move,Rapid:true) :
                new(rays==2?"Run through ray":"Leave puddle",end,Due:due,Arrival:arrival,Rapid:true);
            return Safe(t,here,move.To!.Value,puddles,through:due+1200)?move:move.MarkOnly("CHECK PATH");
        }

        Cue LastRay(long t,Vector2 here,Vector2 axis,Vector2 across,ReadOnlySpan<Vector2> puddles)
        {
            if (corner is not Vector2 dark) return new("CHECK · cone");
            var bait=dark+axis*2.4f;
            // Stage inside cone 3, then run through the third snapshot.
            // The departure is fixed; it doesn't depend on walking speed.
            long depart=ray+1700,due=cornerAt+5380;
            if (rays==2 && t<depart) {
                var stage=bait-axis*6.25f-across*3.15f;
                var cue=new Cue("Leave puddle · next ray",stage,Due:depart,Arrival:.12f,Timer:Deadline.Move,Rapid:true);
                return Safe(t,here,stage,puddles,through:due+3300)?cue:cue.MarkOnly("CHECK PATH");
            }
            // A delayed sample can put pool 3 farther up the run. Retain a
            // clear correction through the return and the next cone bait.
            var goal=exitBait??bait;
            if (!Safe(t,here,goal,puddles,through:due+3300)) {
                var other=goal==bait?bait+axis*.8f+across*.7f:bait;
                if (!Safe(t,here,other,puddles,through:due+3300))
                    return new Cue("Bait cone",goal,Due:due).MarkOnly("CHECK PATH");
                goal=other;
            }
            exitBait=goal;
            return new(rays==2?"Run through ray":"Leave puddle",goal,Due:due,Arrival:.12f,Rapid:true);
        }

        internal Cue? Read(long t,Dps slot,uint me,Vector2 here,ReadOnlySpan<Vector2> puddles)
        {
            if (!Active(t)) return null;
            bool ranged=slot is Dps.R1 or Dps.R2;
            int k=slot==Dps.M1?3:2;
            var axis=Clock(ranged?DpsClock(slot):2*k,1)-Centre;
            var tangent=new Vector2(-axis.Y,axis.X);
            if (frozen || !thawed) {
                if (!pushed && t<=pushDue+600) {
                    var from=ranged?axis*1.7f:axis*5.7f+tangent*1.55f;
                    return new("Frost · knockback",Centre+from,Due:pushDue);
                }
                if (frozen || t<pushDue+16460) return new("HOLD · freeze",Due:pushDue+16460);
            }

            bool dodging=cone>=0 && cone>coneHit && t-cone<=3700;
            bool circle=false,ownCone=false;
            long circleDue=0;
            uint tether=0;
            if (linked>=0 && t<linked+5650 && ray<0) {
                foreach (var link in links) {
                    if (link.Target!=me || link.Source==0 || Gone(link.Source)) continue;
                    if (tether!=0) return new("CHECK · ray tethers");
                    tether=link.Source;
                }
            }
            bool nextRay=ray>=0 && rays<3 && t-ray<2550 && !Gone(rayCrystal);
            bool exiting=ray>=0 && t-ray<1800;
            bool dropping=nextRay || tether!=0;
            if (!ranged && (dead[k] || lightsGone) && !exiting && !dropping) return null;
            bool missingCircle=!lightsGone && visual>=0 && visual>storm+500 && t-visual<3500;
            bool active=false;
            string? warning=t<unknownDropUntil?"CHECK PUDDLES":null;
            // A missing snapshot cannot change the assignment or certify the
            // walk. Keep the marker and deadline, never an arrow or HOLD.
            Cue Guard(Cue cue) => warning==null || cue.MarkerOnly ? cue :
                cue.To==null ? new(warning,Due:cue.Due) : cue.MarkOnly(warning);
            foreach (ref readonly var s in shapes.AsSpan()) {
                if (s.Source==0 || s.Done || t-s.At>3700 || (s.Cone ? !dodging : lightsGone)) continue;
                active=true;
                if (s.Cone) {
                    // Only the assigned dark crystal supplies our dodge. All
                    // known cones, including cross-aimed baits, still gate Safe.
                    if (s.Conflict) warning="CHECK CONE";
                    if (!ranged || s.Origin is not Vector2 dark) continue;
                    bool assigned=Vector2.DistanceSquared(dark,Centre+axis*8)<1;
                    if (s.OtherOrigin is Vector2 alt && (assigned || Vector2.DistanceSquared(alt,Centre+axis*8)<1))
                        return new("CHECK · cone");
                    if (!assigned) continue;
                    if (s.OtherDirection!=null) return new("CHECK · cone");
                    if (s.Direction!=null) { ownCone=true; corner=dark; cornerAt=cone; }
                } else {
                    if (s.Conflict) warning="CHECK CIRCLE";
                    if (s.Origin is not Vector2 p) { missingCircle=true; continue; }
                    if (!ranged && s.OtherOrigin is Vector2 alt &&
                        (Vector2.DistanceSquared(p,Centre+axis*15)<49 || Vector2.DistanceSquared(alt,Centre+axis*15)<49))
                        return new("CHECK · circle");
                    if (Vector2.DistanceSquared(p,Centre+axis*15)<49) { circle=true; circleDue=s.At+3300; }
                }
            }
            if (ranged && ray>=0 && firstDrop==null && (nextRay || exiting)) return new("CHECK · puddles");
            // Other crystals can start the next wave first. Keep the third
            // Ray's own cone clock until our helper or the bait deadline.
            bool returning=ranged && (rays==2 && nextRay || rays==3 && exiting) &&
                cornerAt>=0 && cornerAt<ray && t<cornerAt+5380;
            if (returning && cone>cornerAt && !ownCone) dodging=false;
            if (missingCircle && ranged && (dropping || exiting)) {
                warning="CHECK CIRCLE";
                missingCircle=false;
            }
            bool missingCone=ranged && dodging && !ownCone;
            if (missingCircle || missingCone) {
                // The crystal visual can beat the helper to the client.
                // Never wait on actual cast data, a live dodge or a Ray.
                if (!active && !dropping && !exiting && (!missingCircle || t-visual<80) &&
                    (!missingCone || helper<cone && t-cone<80) && ClearPools(t,here,here,puddles)) return null;
                return new(missingCircle?"CHECK · circle":"CHECK · cone");
            }
            // Cone 3 and Storm 4 snapshot just before the first Ray. Leave the
            // pool where we baited, never a step or two into the escape route.
            if (ranged && tether!=0 && (!dodging || cone>=linked+4000))
                return Guard(FirstRay(t,here,axis,dodging,puddles));
            if (!ranged && tether!=0 && t-linked>=4600 && Safe(t,here,here,puddles,true))
                return Guard(new("HOLD · ray",Due:linked+5120));

            // NAUR: intercardinal cone bait just beyond the dark crystal. If a
            // tether passes in, extend that bait so Ray doesn't seal the return.
            Span<Vector2> options=stackalloc Vector2[10];
            int count=0;
            long due;
            string text;
            if (ranged) {
                due=dodging?cone+3300:cone>=0?cone+5380:ice+5070;
                if (!dodging && t>due+650 && !dropping && !exiting) return new("CHECK · cone");
                text=dodging?"Dodge cone":slot==Dps.R2?"Bait cone · NE":"Bait cone · NW";
                float sign=slot==Dps.R2?1:-1;
                if ((nextRay || rays==3 && (exiting || dodging && cone>ray && cone-ray<2000)) &&
                    (wide!=null || firstDrop is Vector2 first &&
                        Vector2.DistanceSquared(first,(corner??Centre+axis*8)+axis*2.4f)<4.65f*4.65f))
                    return Guard(WideRay(t,here,axis,tangent*sign,dodging,puddles));
                if (returning || rays==2 && nextRay && cone<ray || rays==3 && exiting && !dodging)
                    return Guard(LastRay(t,here,axis,tangent*sign,puddles));
                if (dodging || nextRay) {
                    if (dropping) options[count++]=new(7*sign,-2);
                    options[count++]=new(7.1f*sign,-4.9f);
                    options[count++]=new(4.9f*sign,-7.1f);
                    options[count++]=axis*5.7f;
                    // The last pool can cover the usual inside sidesteps.
                    if (rays==3 && corner is Vector2 dark) {
                        var from=dark-Centre;
                        options[count++]=from+axis*2.5f-tangent*1.35f;
                        options[count++]=from+axis*2.5f+tangent*1.35f;
                        options[count++]=from+axis*2.85f-tangent*1.2f;
                        options[count++]=from+axis*2.85f+tangent*1.2f;
                        options[count++]=from+axis*3-tangent*2.4f;
                        options[count++]=from+axis*3+tangent*2.4f;
                        options[count++]=from+axis*3.6f+tangent*(sign*3.8f);
                    }
                } else {
                    options[count++]=axis*10.4f;
                    options[count++]=axis*9.5f;
                    options[count++]=axis*11.5f;
                    options[count++]=axis*15.5f;
                }
            } else {
                due=circle?circleDue:storm<0?ice+6100:storm+3300;
                if (!circle && t>due+650 && !dropping && !exiting) return new("CHECK · circle");
                text=circle?"Dodge circle":slot==Dps.M1?"Bait circle · W":"Bait circle · S";
                // Alternate sides of the light crystal on each observed ground
                // target. Once pools cover both sides, leave toward the inside.
                var across=tangent*side[k];
                options[count++]=axis*15.65f+across*4.15f;
                options[count++]=axis*15.1f+across*4.4f;
                options[count++]=axis*17+across*5.5f;
                options[count++]=axis*15.65f-across*4.15f;
                options[count++]=axis*10.75f;
                options[count++]=axis*9;
                options[count++]=axis*5.5f;
            }
            if (dropping || exiting) {
                text=nextRay?"Leave puddle · next ray":exiting?"Leave puddle":circle?"Dodge circle · ray":dodging?"Dodge cone · ray":"Bait · ray tether";
                long snapshot=nextRay?ray+2080:linked+5120;
                if (dropping && (due<=t || due>snapshot)) due=snapshot;
            }
            // Don't reverse a valid sidestep just because the first choice
            // reopened. Recheck the whole approach against each new hazard.
            bool dodge=ranged?dodging:circle;
            Vector2? goal=null;
            bool retain=dodge || !dropping && !exiting;
            if (retain && dodgeDue==due && dodgeRay==dropping && options[..count].Contains(sidestep) &&
                Safe(t,here,Centre+sidestep,puddles)) goal=Centre+sidestep;
            for (int i=0;goal==null && i<count;i++) {
                var to=Centre+options[i];
                if (!Safe(t,here,to,puddles)) continue;
                goal=to;
                if (retain) { sidestep=options[i]; dodgeDue=due; dodgeRay=dropping; }
            }
            if (goal is Vector2 dest) {
                float arrival=ranged && rays==3 && dodging?.12f:.4f;
                // An outward escape can be clear even while our feet are
                // still wet within the renderer's retained arrival radius.
                bool escape=Vector2.DistanceSquared(here,dest)<=(arrival+HoldSlack)*(arrival+HoldSlack) &&
                    !ClearPools(t,here,here,puddles);
                return Guard(new(text,dest,Due:due,KeepMoving:escape,Arrival:arrival,
                    Rapid:dodge || dropping || exiting || escape || ranged && cone>=0));
            }
            // A late third pool can close the inner sidesteps while both
            // adjacent Storms still cover the outer ones. Don't cross a
            // live circle; wait only if there is time for the dodge after it.
            if (ranged && rays==3 && dodging && t<storm+3300 && storm+3300<cone+2000 &&
                Safe(t,here,here,puddles,true)) return Guard(new("WAIT · STORM",Due:storm+3300));
            return new("CHECK · ice");
        }
    }

    // P3 · Oracle of Darkness. Only an Oracle opener starts one of the two
    // drills; Eruption, Water and Spirit Taker recur in later phases.
    const uint Oracle=17831, Hourglass=17832, ApocLight=2011391;
    Third? third;
    static Vector2? GlassAt(uint id) => id.GetObject() is IBattleNpc { BaseId:Hourglass } glass ? Xz(glass.Position) : null;
    static float EffectAngle(ActionEffectSet set) => set.Header.Rotation*(2*MathF.PI/65535f)-MathF.PI;
    static bool Includes(ActionEffectSet set,uint who)
    {
        if (set.TargetEffects!=null)
            foreach (var hit in set.TargetEffects) if ((uint)hit.TargetID==who) return true;
        return false;
    }

    sealed class Third
    {
        internal readonly long Start;
        internal readonly bool Solo;
        internal readonly Relativity? Flow;
        internal readonly Glasses? Clocks;
        internal readonly Waters? Water;
        internal Apocalypse? Apoc;
        internal long ScanAt,FaceAt,ApocAt;
        internal bool HasBoss,Lost;
        internal Vector2? BossAt;
        internal Third(long start,bool practice,bool relativity)
        {
            Start=start; Solo=practice;
            if (relativity) { Flow=new(start,practice); Clocks=new(start,practice); }
            else Water=new(practice);
        }
        internal void Status(long t,uint who,uint id,float remaining)
        {
            if (id is 2452 or 2454 or 2455 or 2456 or 2460 or 2461 or 2462 or 2464 or 4163) {
                if (Flow!=null) Flow.Status(t,who,id,remaining);
                else if (id==2461) Water!.Status(t,who,remaining);
            }
        }
    }

    // Apocalypse lights and Fulgent seams cannot overlap. A wipe can leave
    // old actors visible; rewinding the same cast legitimately reuses IDs.
    readonly HashSet<uint> seenLights=[],oldLights=[];
    long? recordedPattern;
    void BeginPattern(long t)
    {
        if (replay && recordedPattern is long earlier && Math.Abs(t-earlier)<500) oldLights.Clear();
        recordedPattern=replay?t:null;
    }
    void RetireLights()
    {
        if (seenLights.Count==0) return;
        oldLights.UnionWith(seenLights);
        seenLights.Clear();
    }
    void EndThird()
    {
        EndSecond();
        RetireLights();
        third=null;
        p3Over=true;
    }
    void StartThird(long t,uint id)
    {
        if (id is 40266 or 40293 or 40286) {
            if (third?.Flow==null || id==40266 && t-third.Start>1500) {
                EndSecond(); RetireLights();
                long age=id switch { 40293=>14100,40286=>54800,_=>0 };
                third=new(t-age,Practice,true);
            }
            third.Flow!.Cast(t,id);
            return;
        }
        if (id is not (40269 or 40270 or 40296)) return;
        if (third?.Water==null || id==40269 && t-third.Start>1500) {
            EndSecond(); RetireLights();
            third=new(t,Practice,false);
        }
        if (id!=40296 || third.Apoc!=null) return;
        BeginPattern(t);
        third.ApocAt=t;
        third.Water!.Anchor(t);
        third.Apoc=new(t,Practice);
        third.ScanAt=0;
    }

    void CastThird(uint source,uint id)
    {
        bool opener=id is 40266 or 40269 or 40270 or 40296;
        if (id!=40291) {
            var actor=source.GetObject();
            if ((Practice || actor!=null) && actor?.BaseId!=Oracle) return;
            if (Practice && opener) {
                if (p3Over) OnReset();
                betweenPulls=false;
            }
        }
        long t=Now();
        if (t<0 || p3Over || Practice && third==null && !opener) return;
        if (id is 40266 or 40286 or 40282) MitCast(t,source,id,Oracle);
        if (opener || id is 40293 or 40286) StartThird(t,id);
        else if (id==40282) { RetireLights(); third=null; }
        else if (id==40291) {
            if (third?.Clocks!=null && GlassAt(source) is Vector2 p) {
                third.Clocks.Cast(t,p);
                third.Flow!.Cast(t,id);
            }
        } else third?.Apoc?.Cast(t,id);
    }

    void HitThird(uint id,ActionEffectSet set)
    {
        long t=Now();
        if (t<0 || p3Over) return;
        if (set.Source?.BaseId==Oracle) {
            bool seek=replay && !Practice;
            if (id==40266 && seek && third?.Flow==null) StartThird(t-10000,id);
            // A confirmed Water opener plus Gaia's cast completion is also
            // enough outside DVR. Keep the original timer pairs and swaps.
            if (id==40296 && third?.Apoc==null && (seek || third?.Water!=null)) StartThird(t-4000,id);
        }
        if (third==null) return;
        uint me=BasePlayer?.EntityId??0;
        uint target=(uint)set.Header.AnimationTargetId;
        if (target is 0 or 0xE0000000) target=set.Target?.EntityId??0;
        Vector2? from=set.Source is { } actor?Xz(actor.Position):null;
        if (third.Flow!=null) {
            if (id is 40294 or 40295) {
                var loc=GlassAt(target) ?? (set.Target is IBattleNpc { BaseId:Hourglass } g ? Xz(g.Position) : null);
                if (loc is Vector2 p) third.Clocks!.Speed(t,p,id==40294);
                return;
            }
            if (id is 40291 or 40235 or 40292) {
                third.Clocks!.Hit(t,id,from,EffectAngle(set));
                if (id==40292) return;
            }
            third.Flow.Hit(t,id,me!=0 && (target==me || Includes(set,me)));
            if (id==40287) third=null;
            return;
        }
        if (id is 40271 or 40289) third.Water!.Hit(t,id,me,seats);
        if (third.Apoc==null) return;
        Vector2? to=null;
        if (id==40182) {
            to=PlayerAt(target);
            if (to==null && set.Target is IPlayerCharacter pc) to=PlayerAt(pc.EntityId);
            if (to==null && set.TargetEffects is { Length:1 }) to=PlayerAt((uint)set.TargetEffects[0].TargetID);
        }
        third.Apoc.Hit(t,id,from,to);
    }

    unsafe void ObserveThird(Third phase,long t,IPlayerCharacter me)
    {
        if (t<phase.ScanAt) return;
        phase.ScanAt=t+80;
        phase.BossAt=null; phase.HasBoss=false;
        bool foundMe=false;
        foreach (var pc in Controller.GetPartyMembers()) {
            if (pc.EntityId==me.EntityId) foundMe=true;
            foreach (var status in pc.StatusList) phase.Status(t,pc.EntityId,status.StatusId,status.RemainingTime);
        }
        if (!foundMe) foreach (var status in me.StatusList) phase.Status(t,me.EntityId,status.StatusId,status.RemainingTime);
        if (oldLights.Count!=0) oldLights.RemoveWhere(static id=>id.GetObject()?.BaseId!=ApocLight);
        foreach (var actor in Svc.Objects) {
            if (actor.BaseId==Oracle) {
                phase.HasBoss=true;
                var pos=Xz(actor.Position);
                if (Inside(pos)) phase.BossAt=pos;
            } else if (actor.BaseId==Hourglass && phase.Clocks!=null && actor is IBattleNpc glass) {
                var pos=Xz(glass.Position);
                foreach (var status in glass.StatusList)
                    if (status.StatusId==2970) phase.Clocks.Turn(t,pos,status.Param);
                if (glass.Address==0) continue;
                var cast=((NativeBattleChara*)glass.Address)->GetCastInfo();
                if (cast!=null && cast->IsCasting && cast->ActionType==1 && cast->ActionId==40291 &&
                    cast->CurrentCastTime is >=0 and <=4)
                    phase.Clocks.Cast(t-(long)(cast->CurrentCastTime*1000),pos);
            } else if (actor.BaseId==ApocLight && phase.Apoc!=null) {
                if (oldLights.Contains(actor.EntityId)) continue;
                seenLights.Add(actor.EntityId);
                phase.Apoc.Light(t,Xz(actor.Position),actor.Rotation);
            }
        }
    }

    const int LiveRewind=50840;
    // Only the actual saved Return timer can authorize a live turn.
    static unsafe void FaceReturn(Third phase,long t,IPlayerCharacter me,Vector2 direction)
    {
        if (t<phase.FaceAt || Raising(me) || !float.IsFinite(me.Rotation) || !float.IsFinite(me.Position.Y) || me.HasStatus(4163) ||
            direction.LengthSquared() is not (>.99f and <1.01f) || Vector2.Dot(Forward(me.Rotation),direction)>=ReturnAligned) return;
        foreach (var status in me.StatusList) {
            if (status.StatusId!=2452 || status.RemainingTime is not (>0 and <=1.5f) ||
                Math.Abs(t-phase.Start+status.RemainingTime*1000-LiveRewind)>2000) continue;
            if (me.IsCasting && status.RemainingTime>.65f) return;
            phase.FaceAt=t+100;
            if (!Svc.GameConfig.TryGet(UiControlOption.AutoFaceTargetOnAction,out bool enabled) || !enabled) return;
            var manager=ActionManager.Instance();
            if (manager==null) return;
            var aim=me.Position+new Vector3(direction.X,0,direction.Y)*10;
            manager->AutoFaceTargetPosition(&aim);
            return;
        }
    }

    Cue? ThirdGuide(Third phase,long t,IPlayerCharacter me,Dps slot,Vector2 here)
    {
        // 40269 can precede the Apocalypse completion by 17.3s.
        bool timedOut=phase.Apoc!=null ? t-phase.ApocAt>38000 : t-phase.Start>(phase.Flow!=null?62000:18500);
        if (phase.Solo!=Practice || timedOut) {
            RetireLights(); third=null; return null;
        }
        ObserveThird(phase,t,me);
        if (phase.Solo && !phase.HasBoss) {
            if (t-phase.Start>=750) { RetireLights(); third=null; }
            return null;
        }
        if (me.IsDead) return null;
        if (phase.Solo && seats[Seat(slot)]!=me.EntityId) return new("CHECK SLOT · NA DRILL");
        if (phase.Flow!=null) {
            // A raise before debuffs cannot invalidate a future assignment.
            // A death after assignment still retires the old role and turn.
            if (t-phase.Start<8500) phase.Lost=false;
            if (phase.Lost && t-phase.Start<54000) return null;
            var cue=phase.Flow.Read(t,slot,me.EntityId,seats,here,phase.Clocks!);
            if (cue is { Look:Vector2 direction, Check:not AimCheck.Eyes } && C.AutoFaceReturn && !replay && !phase.Solo && !phase.Lost)
                FaceReturn(phase,t,me,direction);
            return cue;
        }
        var stack=phase.Water!.Read(t,slot,me.EntityId,seats);
        if (phase.Apoc==null) return stack;
        if (!phase.Apoc.AfterSpirit(t)) {
            // Water previews Spirit; only its hit opens the Eruption preview.
            return C.Preview && phase.Water.Stacked && stack is { To:not null } spread && phase.Apoc.Spread(slot) is Vector2 next
                ? spread with { Later=next,After="ERUPTION",PreviewAt=spread.Due } : stack;
        }
        return phase.Apoc.Read(t,slot,phase.Water.West,here,phase.BossAt);
    }

    internal sealed class Relativity(long start,bool practice)
    {
        // These are DPS assignments. Blizzard replaces the 30s fire, not
        // the 20s fire that explodes alongside its donut.
        [Flags] enum Job { Short=1, Water=2, Fire=4, Ice=8, Late=Fire|Ice, Early=Short|Water, Any=Early|Late }
        sealed class Member
        {
            internal Job Options=Job.Any;
            internal int Darkness;
            internal long FireDue, SaveDue, Saved, Stun, Wake;
            internal bool Eye;
            internal Vector2? ReturnPos;
        }
        readonly Dictionary<uint,Member> members=[];
        readonly long first=start+(practice ? 21800 : 21876);
        readonly long rewind=start+(practice ? 50750 : LiveRewind);
        long shell=start+58200;
        long fireHit;
        int stacked, passed, locked, saved;
        bool final, done, centering;

        // Use the drill's tighter bot ring, not the live group's outer drop.
        float FireRadius => practice ? 32.5f/2.358f : 17.5f;
        float RewindRadius => practice ? 22f/2.358f : 10.7f;
        long Fire(int wave) => first+10000*(wave-1);
        long Save(int wave) => start+26800+10000*(wave-1);
        int Wave(long at)
        {
            // Bucket by *expiry*, not remaining duration at the time of a
            // poll. One wave can send several fires, plus ice and a stack.
            for (int w=1;w<=3;w++) if (Math.Abs(at-Fire(w))<=2000) return w;
            return 0;
        }

        internal void Status(long t,uint who,uint id,float remaining)
        {
            if (who==0 || done || t<start+8500 || t>start+56000 || !(remaining is >0 and <=46)) return;
            long due=t+(long)MathF.Round(remaining*1000);
            if (!members.TryGetValue(who,out var p)) members[who]=p=new();
            switch (id) {
                case 2455:
                    var fire=Wave(due) switch { 1=>Job.Short, 2=>Job.Water, 3=>Job.Fire, _=>Job.Any };
                    if (fire==Job.Any) return;
                    p.Options&=fire;
                    if (p.FireDue==0) p.FireDue=due;
                    break;
                case 2462 when Wave(due)==2: p.Options&=Job.Ice; break;
                case 2454:
                    int stack=Wave(due);
                    if (stack==0) return;
                    if (p.Darkness!=0 && p.Darkness!=stack) p.Options=0;
                    p.Darkness=stack;
                    p.Options&=~(stack switch { 1=>Job.Short, 2=>Job.Water, _=>Job.Fire });
                    break;
                case 2456 or 2460 or 2461 when Math.Abs(due-rewind-3050)<=2200:
                    p.Options&=id switch { 2456=>Job.Late, 2460=>Job.Short, _=>Job.Water };
                    if (id==2456 && !p.Eye) { p.Eye=true; aimClock=-1; }
                    break;
                case 2464:
                    if (Math.Abs(due-Save(1))<=2000) p.Options&=Job.Early;
                    else if (Math.Abs(due-Save(2))<=2000) p.Options&=Job.Late;
                    else return;
                    if (p.SaveDue==0) p.SaveDue=due;
                    break;
                case 2452 when t>=Save(1)-1500 && Math.Abs(due-rewind)<=2000:
                    // The saved Return is personal; its expiry is the stun,
                    // not the time at which this player may leave the marker.
                    if (p.Saved==0) { p.Saved=t; p.Stun=due; }
                    // The actor can be unavailable at gain. Retry in this
                    // save window only; never borrow the next wave's position.
                    if (p.ReturnPos==null && t-p.Saved<=350 &&
                        (Math.Abs(t-Save(1))<=350 || Math.Abs(t-Save(2))<=350) &&
                        PlayerAt(who) is Vector2 point) {
                        p.ReturnPos=point;
                        aimClock=-1;
                    }
                    break;
                case 4163 when Math.Abs(due-rewind-4050)<=2000:
                    if (p.Wake==0) p.Wake=due;
                    break;
            }
        }

        internal void Cast(long t,uint id)
        {
            if (id==40291) passed=Math.Max(passed,Wave(t-1400));
            if (id==40286) { final=true; shell=t+(practice ? 3500 : 3350); }
        }

        internal void Hit(long t,uint id,bool mine)
        {
            switch (id) {
                case 40276 when mine && Wave(t)!=0: fireHit=Math.Max(fireHit,t); break;
                case 40277: stacked=Math.Max(stacked,Wave(t)); break;
                case 40279 when Wave(t)==2: stacked=Math.Max(stacked,2); break;
                case 40267 or 40268 when mine:
                    if (Math.Abs(t-Save(1))<=1200) saved=Math.Max(saved,1);
                    if (Math.Abs(t-Save(2))<=1200) saved=2;
                    break;
                case 40291 or 40235:
                    locked=Math.Max(locked,Wave(t-5500));
                    passed=Math.Max(passed,locked);
                    break;
                case 40278 or 40271 or 40274 when Math.Abs(t-rewind-3050)<=2000: final=true; break;
                case 40286: final=true; shell=t+(practice ? 500 : 360); break;
                case 40287: done=true; break;
            }
        }

        // Only the two short fires flex. Of those, the first in this
        // order takes SW. A partial replay may already prove our side.
        static ReadOnlySpan<int> WestFirst => [7,6,4,5];
        int Assignment(int seat,uint me,uint[] seats)
        {
            Span<Job> jobs=stackalloc Job[8];
            for (int i=4;i<8;i++) {
                uint who=i==seat ? me : seats[i];
                if (who!=0 && (Array.IndexOf(seats,who,0,i)>=0 || i!=seat && who==me)) return -1;
                jobs[i]=members.TryGetValue(who,out var p) ? p.Options : Job.Any;
            }
            int agreed=-1;
            foreach (int partner in WestFirst) {
                if (partner==seat || (jobs[partner]&Job.Short)==0) continue;
                int a=-1,b=-1;
                for (int i=4;i<8;i++) {
                    if (i==seat || i==partner) continue;
                    if (a<0) a=i; else b=i;
                }
                if (!((jobs[a]&Job.Water)!=0 && (jobs[b]&Job.Late)!=0 ||
                      (jobs[b]&Job.Water)!=0 && (jobs[a]&Job.Late)!=0)) continue;
                int clock=WestFirst.IndexOf(seat)<WestFirst.IndexOf(partner)?5:3;
                if (agreed>=0 && clock!=agreed) return -2;
                agreed=clock;
            }
            return agreed;
        }

        static readonly string[] Face=["FACE OUT · N","FACE OUT · NE","FACE OUT · E","FACE OUT · SE",
            "FACE OUT · S","FACE OUT · SW","FACE OUT · W","FACE OUT · NW"];
        static readonly string[] DodgeFace=["IN · FACE N","IN · FACE NE","IN · FACE E","IN · FACE SE",
            "IN · FACE S","IN · FACE SW","IN · FACE W","IN · FACE NW"];

        int aimClock=-1;
        Member? aimed;
        Vector2? aim;
        bool verified;
        string faceText="", dodgeText="", beamText="";

        // Resolve from the recorded points, not where the players happen
        // to be standing at stun. The three Shadoweyes resolve together.
        // A player's own eye is harmless. Keep the usual clock if clear;
        // otherwise bisect the widest gap between the other eye bearings.
        void PlanFacing(Member me,int clock)
        {
            if (aimClock==clock && aimed==me) return;
            aimClock=clock; aimed=me;
            var radial=Vector2.Normalize(Clock(clock,10)-Centre);
            Span<float> angles=stackalloc float[3];
            int count=0, eyes=0;
            bool outward=true, conflict=false;
            foreach (var eye in members.Values) {
                if (!eye.Eye) continue;
                if (++eyes>3) { conflict=true; break; }
                if (eye==me) continue;
                if (me.ReturnPos is not Vector2 from || eye.ReturnPos is not Vector2 to) continue;
                var delta=to-from;
                if (delta.LengthSquared()<.04f || Math.Abs(eye.Saved-Save(2))>350) {
                    conflict=true;
                    break;
                }
                // 45 degrees is lethal. Allow ten more for packet and
                // position error, including the client's alignment tolerance.
                if (Vector2.Dot(radial,Vector2.Normalize(delta))>=.5735764f) outward=false;
                angles[count++]=MathF.Atan2(delta.Y,delta.X);
            }
            verified=!conflict && eyes==3 && me.ReturnPos!=null && count==(me.Eye?2:3) &&
                Math.Abs(me.Saved-Save(me.Eye?2:1))<=350;
            if (!verified) {
                // A known bad direction is never even a visual suggestion.
                aim=outward && !conflict ? radial : null;
                faceText=aim==null?"CHECK EYES":"CHECK EYES · "+Face[clock];
                dodgeText="IN · CHECK EYES";
                beamText="CHECK BEAM + EYES";
                return;
            }
            if (outward) {
                aim=radial;
                faceText=Face[clock];
                dodgeText=DodgeFace[clock];
            } else {
                angles=angles[..count];
                angles.Sort();
                float width=0,mid=0;
                for (int i=0;i<count;i++) {
                    float next=i+1<count?angles[i+1]:angles[0]+MathF.Tau;
                    float gap=next-angles[i];
                    if (gap>width) { width=gap; mid=angles[i]+gap*.5f; }
                }
                aim=new(MathF.Cos(mid),MathF.Sin(mid));
                int bearing=((int)MathF.Round(mid*180/MathF.PI)+450)%360;
                faceText=$"FACE {bearing}°";
                dodgeText="IN · "+faceText;
            }
            beamText="CHECK BEAM · "+faceText;
        }

        Cue ReturnCue(Member me,int clock,long stun,Cue? escape=null)
        {
            PlanFacing(me,clock);
            var check=verified?AimCheck.None:AimCheck.Eyes;
            if (escape is Cue beam) {
                if (beam.To==null && verified) check=AimCheck.Beam;
                return beam with { Text=beam.To==null?beamText:dodgeText, Look=aim, Check=check,
                    Due=Math.Min(beam.Due,stun), Timer=Deadline.Move };
            }
            return new(faceText,Due:stun,Look:aim,Timer:Deadline.Face,Check:check);
        }

        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,Vector2 here,Glasses glasses)
        {
            if (done || t<start+8500 || t>shell+1400) return null;
            members.TryGetValue(me,out var p);
            long stun=p is { Stun:>0 } ? p.Stun : rewind;
            long wake=p is { Wake:>0 } ? p.Wake : stun+(practice ? 4050 : 4000);
            if (p is { Wake:>0 } || t>=stun || final) {
                if (t<wake) return new("HOLD · REWIND",Later:final || p is { Wake:>0 } ? Centre : null,
                    After:"SHELL",Due:wake,PreviewAt:wake);
                if (!final && p is not { Wake:>0 }) return new("CHECK · SHELL");
                return new("SHELL CRUSHER · STACK",Centre,Due:shell>t ? shell : 0,Arrival:1f);
            }
            int seat=Seat(slot);
            if (seat<0 || me==0 || seats[seat]!=0 && seats[seat]!=me) return new("CHECK SLOT");
            // The 10.8s batch can begin with Return or Darkness. A partial
            // assignment is normal here; two incompatible statuses never are.
            if (p==null || p.Options is not (Job.Short or Job.Water or Job.Fire or Job.Ice or Job.Late)) {
                if (t<start+11500 && p?.Options!=0) return null;
                return new("CHECK · FIRE / ICE");
            }
            // Only the short fires share a job. A missing or conflicting
            // partner must not cancel a personal Water, late fire or stack.
            int relative=p.Options switch { Job.Short=>Assignment(seat,me,seats), Job.Water=>2, _=>4 };
            if (relative==-2 && t<start+11500) return null;
            int north=glasses.North;
            // Short fire needs the Y; the others can stack immediately.
            // The first tethers arrive with the 14s cast, not the statuses.
            if (relative>=0 && north<0 && p.Options==Job.Short && !glasses.Conflict && t<start+14300) return null;
            int clock=relative<0 ? relative : north<0 ? -1 : (north+relative)&7;
            if (Solve(t,p,clock,here,glasses,stun) is not Cue cue) return null;
            return cue.Due>0 && cue.Due<=t ? cue with { Due=0 } : cue;
        }

        Cue? Solve(long t,Member p,int clock,Vector2 here,Glasses glasses,long stun)
        {
            int spread=p.Options switch { Job.Short=>1, Job.Water=>2, Job.Fire=>3, _=>0 };
            int bait=p.Options switch { Job.Short=>2, Job.Water=>3, _=>1 };
            int drop=bait==1 ? 2 : 1;
            const float inside=8.7f;
            long save=p.SaveDue!=0 ? p.SaveDue : Save(drop);
            bool placed=p.Saved>=save-1500 || saved==drop || locked>=drop && t>=save+300;
            // A splash on an earlier wave cannot release my spread. Conversely,
            // a fire on somebody else is not a snapshot of my Unholy stack.
            int wave=passed;
            if (placed) wave=Math.Max(wave,drop);
            if (stacked!=spread) wave=Math.Max(wave,stacked);
            if (spread!=0 && Wave(fireHit)==spread && fireHit>=(p.FireDue!=0 ? p.FireDue : Fire(spread))-500)
                wave=Math.Max(wave,spread);
            bool turning=t>=stun-1800;
            if (turning) wave=3;
            if (wave<3 && t>Fire(wave+1)+1600) return new("CHECK · FIRE / STACK");
            // An unresolved short-fire partner or Y must not hide the
            // known center stack after saving or after the bait locks.
            var missingClock=clock==-2 || glasses.North>=0 ? "CHECK · DPS PRIORITY" : "CHECK · Y NORTH";
            if (wave==drop && !placed) {
                if (clock<0) return new(missingClock);
                if (t>save+500) return new("CHECK · RETURN");
                if (spread==1) return new("REWIND OUT · ERUPTION",Clock(clock,RewindRadius),Centre,"STACK",save,PreviewAt:save);
                return new(spread==2 ? "REWIND IN · WATER" : "REWIND IN · EYE",Clock(clock,1.25f),
                    spread==0 ? null : Clock(clock,inside),"INSIDE",save,Arrival:.25f,PreviewAt:save);
            }
            if (wave==bait && t<stun && (locked<bait || bait==3)) {
                if (clock<0) return new(missingClock);
                if (glasses.Bait(t,clock,here) is Cue beam) {
                    if (!turning) return beam;
                    // Keep a missing/ambiguous escape visible during Return.
                    // Never point back to the old bait or turn CHECK into ALIGNED.
                    if (beam.KeepMoving || beam.To==null) return ReturnCue(p,clock,stun,beam);
                } else if (!turning && bait==3 && glasses.AwaitingRay(t)) return null;
            }
            if (wave==3) {
                // Come back in from a late spread, then plant. Avoid switching
                // between travel and facing on small steps at the 1.5y edge.
                if (bait!=3 && t<stun-3500) {
                    float stop=centering?1.5f-HoldSlack:1.5f;
                    centering=Vector2.DistanceSquared(here,Centre)>stop*stop;
                    if (centering) return new("CENTER · FACE NEXT",Centre,Due:stun-3500,Arrival:1f,Timer:Deadline.Move);
                }
                if (clock<0) return new(missingClock);
                return ReturnCue(p,clock,stun);
            }
            int next=wave+1;
            long due=Fire(next);
            if (next==3 && p.Options==Job.Late) return new("CHECK · 30s FIRE / ICE");
            if (spread==next) {
                if (clock<0) return new(missingClock);
                Vector2 outside=Clock(clock,FireRadius);
                // After the save start moving immediately, but don't cross
                // the outgoing sweep before its second shot has turned away.
                if (next>1 && t<due-2500) return new("FIRE · INSIDE GLASS",Clock(clock,inside),outside,"OUT",due-2500,Timer:Deadline.Move);
                return new(next==1 ? "10s FIRE · OUT" : next==2 ? "20s FIRE · OUT" : "30s FIRE · OUT",
                    outside,next==1 ? Clock(clock,RewindRadius) : Centre,next==1 ? "REWIND" : "CENTER",due,Arrival:.8f,
                    PreviewAt:due,Rapid:next>1);
            }
            bool mine=p.Darkness==next;
            string text=next==2 ? (mine ? "MY STACK + ICE · MID" : "UNHOLY + ICE · MID") :
                (mine ? "MY STACK · MID" : "UNHOLY · MID");
            return new(text,Centre,Due:due,Arrival:.9f);
        }
    }

    internal sealed class Glasses(long start,bool practice)
    {
        const float Step=MathF.PI/12;
        struct Glass
        {
            internal Vector2 Pos,Bait;
            internal int Turn; // +1 clockwise, -1 counterclockwise, 2 conflicting
            internal int Pulse;
            internal long At;
            internal float Angle;
            internal bool Verified;
        }
        readonly Glass[] glasses=new Glass[8];
        readonly long[] armed=new long[3],cast=new long[3],locked=new long[3];
        int possible=255;
        internal bool Conflict => possible==0;
        internal int North => BitOperations.IsPow2((uint)possible) ? BitOperations.TrailingZeroCount((uint)possible) : -1;

        static int Socket(Vector2 p)
        {
            var v=p-Centre;
            int n=(int)MathF.Round(MathF.Atan2(v.X,-v.Y)*(4/MathF.PI))&7;
            return Vector2.DistanceSquared(p,Clock(n,9.5f))<=.5625f ? n : -1;
        }
        static int Wave(int relative) => (relative&7) switch { 7 or 1 or 4=>0, 0 or 3 or 5=>1, _=>2 };

        // Intersect possible upright Ys, never count callbacks. The lone fast
        // glass is SOUTH. A pair of purple tethers alone still has two solutions.
        void Observe(int n,int wave)
        {
            if (n<0 || wave<0) return;
            for (int north=0;north<8;north++)
                if (Wave(n-north)!=wave) possible&=~(1<<north);
        }
        internal void Speed(long t,Vector2 pos,bool fast)
        {
            if (t>=start && t<start+23000) Observe(Socket(pos),fast ? 0 : 2);
        }
        static int Batch(long age) => age switch {
            >=24500 and <=29500=>0, >=34500 and <=39500=>1, >=45500 and <=50500=>2, _=>-1
        };
        internal void Map(long t,uint position,ushort a,ushort b)
        {
            if (position is <0x1A or >0x21) return;
            int n=(int)position-0x1A;
            // Draining starts five seconds apart; emptying coincides with 2970.
            if (a==0x40 && b==0x80)
                Observe(n,(t-start) switch {
                    >=19000 and <=22700=>0, >=24000 and <=27700=>1, >=29000 and <=32700=>2, _=>-1
                });
            else if (a==0x100 && b==0x200) Arm(t,n,false);
        }
        void Arm(long t,int n,bool casting)
        {
            int wave=Batch(t-start+4000);
            if (n<0 || wave<0) return;
            Observe(n,wave);
            var times=casting ? cast : armed;
            if (times[wave]==0) times[wave]=t;
        }
        internal void Cast(long t,Vector2 pos) => Arm(t,Socket(pos),true);
        internal void Turn(long t,Vector2 pos,int param)
        {
            int n=Socket(pos);
            if (n<0 || param is not (0x15C or 0x10D) || Batch(t-start+4000)<0) return;
            int sign=param==0x15C ? 1 : -1;
            ref var g=ref glasses[n];
            if (g.Turn!=0) {
                if (g.Turn!=sign) {
                    g.Turn=2;
                    if (g.Pulse!=9 && North>=0 && Wave(n-North)==1) approach=null;
                }
                return;
            }
            Arm(t,n,false);
            g.Pos=pos; g.Turn=sign;
            var axis=Clock(n,1)-Centre;
            g.Bait=practice ? Centre+(23*axis-sign*4.1f*new Vector2(-axis.Y,axis.X))/2.358f
                : Centre+Rotate(Clock(n,11)-Centre,-sign*Step);
        }
        long Due(int wave)
        {
            if (cast[wave]!=0) return cast[wave]+(practice && wave!=1 ? 4050 : 4000);
            if (armed[wave]!=0) return armed[wave]+(practice && wave==1 ? 4000 : 4050);
            return start+(wave switch { 0=>26950, 1=>37000, _=>48000 });
        }

        // 40291 locks the whole simultaneous batch (often only one visual is
        // logged). 40235 is damage; its helper may still appear at arena center.
        readonly (int Socket,Vector2 Ray)[] shots=new (int,Vector2)[2];
        int shotCount;
        bool conflictingRays;
        long rayUntil;
        internal bool AwaitingRay(long t) => t<rayUntil;
        internal void Hit(long t,uint id,Vector2? pos,float? angle)
        {
            int n=pos is Vector2 p ? Socket(p) : -1;
            if (id==40292) {
                if (n>=0) Repeat(t,n,angle);
                return;
            }
            int wave=Batch(t-start);
            if (wave<0 || id is not (40291 or 40235)) return;
            if (id==40291) Observe(n,wave);
            if (locked[wave]==0) {
                locked[wave]=t;
                // The final visual (47.914) releases the bait before damage
                // (48.003) supplies a heading. Never wait on damage itself.
                if (wave==2 && id==40291) rayUntil=Math.Min(t,Due(2))+120;
            }
            if (wave!=2 || id!=40235) return;
            rayUntil=0;
            if (angle is not float heading || !float.IsFinite(heading) || conflictingRays) return;
            var ray=Forward(heading);
            for (int i=0;i<shotCount;i++)
                if (shots[i].Socket==n && Vector2.DistanceSquared(shots[i].Ray,ray)<.0001f) return;
            if (shotCount==shots.Length) { conflictingRays=true; return; }
            shots[shotCount++]=(n,ray);
        }

        // The third pair arms between middle repeats 5 and 6. Verify cadence
        // AND signed heading change before projecting any of the nine repeats.
        // Packet headings run opposite to clockwise XZ rotation.
        void Repeat(long t,int n,float? heading)
        {
            if (North<0 || Wave(n-North)!=1) return;
            ref var g=ref glasses[n];
            if (g.Pulse==9) return;
            long elapsed=t-(locked[1]!=0 ? locked[1] : Due(1));
            int pulse=1+(int)Math.Round((elapsed-2090)/1073d);
            if (pulse is <1 or >9 || Math.Abs(elapsed-2090-(pulse-1)*1073)>360) return;
            // The ninth hit retires only this socket. There is no next ray
            // to project, even if earlier packets or this heading were lost.
            if (pulse==9) {
                g.Pulse=9;
                routePending=approach==null;
                return;
            }
            if (g.Turn is not (1 or -1) || heading is not float angle || !float.IsFinite(angle)) return;
            int count=pulse-g.Pulse;
            float delta=MathF.IEEERemainder(angle-g.Angle,MathF.Tau);
            if (count<0 || count==0 && MathF.Abs(delta)<.01f) return;
            g.Verified=g.Pulse>0 && count is 1 or 2 && t-g.At>=850*count && t-g.At<=1270*count &&
                MathF.Abs(delta+g.Turn*count*Step)<.02f;
            // Keep a clear route through matching repeats. A blocked route
            // can open as a sweep passes, never just because we took a step.
            if (!g.Verified) approach=null;
            routePending=approach==null && g.Verified;
            g.Pulse=pulse; g.At=t; g.Angle=angle;
        }

        // Clip the entire route against the front of the 5y-wide beam, with
        // .55y extra clearance. Both endpoints can be safe on opposite sides.
        static bool Clears(Vector2 from,Vector2 to,Vector2 origin,Vector2 ray)
        {
            var a=from-origin; var b=to-origin;
            float u=Vector2.Dot(a,ray)+.55f,v=Vector2.Dot(b,ray)+.55f;
            if (u<0 && v<0) return true;
            if (u<0) a=Vector2.Lerp(a,b,u/(u-v));
            else if (v<0) b=Vector2.Lerp(b,a,v/(v-u));
            var side=new Vector2(ray.Y,-ray.X);
            float x=Vector2.Dot(a,side),y=Vector2.Dot(b,side);
            return MathF.Min(x,y)>=3.05f || MathF.Max(x,y)<=-3.05f;
        }
        Vector2? approach,dodge;
        bool routePending,finished;
        void ChooseRoute(long t,Vector2 here,in Glass last)
        {
            routePending=false;
            // Shorten along the SAME ray so the entire outgoing sweep is unchanged.
            var close=Vector2.Lerp(last.Pos,last.Bait,practice?.74f:.42f);
            bool full=true,compact=Vector2.DistanceSquared(close,last.Pos) is >=1.44f and <=2.25f;
            for (int i=0;i<8;i++) {
                if (Wave(i-North)!=1) continue;
                ref var g=ref glasses[i];
                if (g.Pulse==9) continue;
                if (!g.Verified || g.Turn is not (1 or -1) || g.Pulse<4 || t-g.At is <0 or >1950) return;
                for (int j=1;j<=9-g.Pulse;j++) {
                    var ray=Forward(g.Angle-j*g.Turn*Step);
                    if (full) full=Clears(here,last.Bait,g.Pos,ray);
                    if (compact) compact=Clears(here,close,g.Pos,ray);
                }
            }
            approach=full ? last.Bait : compact ? close : null;
        }

        bool AtBait(Vector2 here,in Glass g)
        {
            float distance=Vector2.DistanceSquared(here,g.Pos);
            return Vector2.DistanceSquared(here,approach??g.Bait)<=6.25f && distance<=49 &&
                distance>=(approach!=null && approach!=g.Bait ? .5625f : 1f);
        }

        Vector2? Escape(int n,Vector2 here,in Glass g)
        {
            if (!AtBait(here,g)) return null;
            var aim=Vector2.Normalize(here-g.Pos);
            // Prefer a located first hit. With stale helpers only accept a
            // unique match to our actual bait bearing across the final pair.
            Vector2? match=null;
            bool located=shots[0].Socket==n || shotCount==2 && shots[1].Socket==n;
            if (!located && shotCount<2) return null;
            for (int i=0;i<shotCount;i++) {
                var (socket,ray)=shots[i];
                if (located ? socket!=n : socket>=0) continue;
                float alignment=Vector2.Dot(aim,ray);
                if (alignment<.8f) continue;
                if (match!=null || !located && alignment<.94f) return null;
                match=ray;
            }
            if (match is not Vector2 beam) return null;
            var safe=g.Turn*new Vector2(beam.Y,-beam.X);
            var inward=Vector2.Normalize(Centre-here);
            if (Vector2.Dot(inward,safe)<=0) return null;
            if (Vector2.Dot(g.Pos-Centre,beam)>=0 && Vector2.Dot(Centre-g.Pos,safe)>=4) return Centre;
            var side=here+7*Vector2.Normalize(inward+safe);
            return Inside(side) ? side : null;
        }

        internal Cue? Bait(long t,int octant,Vector2 here)
        {
            if (North<0 || octant is <0 or >7) return new("CHECK · HOURGLASS");
            int wave=Wave(octant-North);
            long due=Due(wave);
            ref var g=ref glasses[octant];
            if (locked[wave]==0 && t<due+120) {
                long deadline=t<due ? due : 0;
                if (g.Turn==0) return new(t<due-3000 ? "WAIT · GLASS TURN" : "CHECK · GLASS TURN",Due:deadline);
                if (g.Turn==2) return new("CHECK · GLASS TURN");
                if (wave!=2) return new("BAIT · BEAM",g.Bait,Centre,"STACK",deadline,Arrival:.3f,PreviewAt:due);
                if (routePending) ChooseRoute(t,here,g);
                if (approach==null) return new Cue("BAIT",g.Bait,Due:deadline).MarkOnly("CHECK BEAMS");
                return approach==g.Bait ? new("BAIT · BEAM",g.Bait,Due:deadline,Arrival:.3f,Rapid:true) :
                    new("BAIT CLOSE · BEAM",approach,Due:deadline,Arrival:.2f,Rapid:true);
            }
            if (wave!=2 || finished) return null;
            // Retire on arrival or before the next sweep. Return can be
            // aimed while this escape is still in progress.
            long leave=Math.Min((locked[2]!=0 ? locked[2] : due)+2000,start+(practice ? 49800 : 49950));
            if (t>=leave) return null;
            // Exact duplicates are removed in Hit. Different headings from
            // our own socket revoke even a dodge that was already visible.
            if (g.Turn is not (1 or -1) || conflictingRays ||
                shotCount==2 && shots[0].Socket==octant && shots[1].Socket==octant)
                return new("CHECK · DODGE BEAM",Due:leave,Timer:Deadline.Move);
            if (AwaitingRay(t) && approach!=null && AtBait(here,g)) return null;
            if (shotCount!=0) dodge??=Escape(octant,here,g);
            if (dodge is not Vector2 goal) return new("CHECK · DODGE BEAM",Due:leave,Timer:Deadline.Move);
            const float arrival=1;
            if (Vector2.DistanceSquared(here,goal)<=arrival*arrival) { finished=true; return null; }
            return new(goal==Centre ? "DODGE · CENTER" : "DODGE · IN",goal,Due:leave,KeepMoving:true,Arrival:arrival,Timer:Deadline.Move,Rapid:true);
        }
    }

    internal sealed class Waters(bool practice)
    {
        readonly Dictionary<uint,(int Timer,long Seen)> timers=new(8);
        long? epoch,setup;
        long firstTimer;
        internal bool Stacked { get; private set; }
        bool spirit;
        int observedMoves, lastKey=-1, options;
        internal bool? West { get; private set; }

        internal void Anchor(long start) => epoch=start;
        internal void Status(long t,uint who,float remaining)
        {
            if (who==0 || !(remaining>0 && remaining<=39)) return;
            // Polls count down across the short/medium thresholds. Compare expiry
            // against the cast, not the number still displayed on a late poll.
            long expiry=t+(long)MathF.Round(remaining*1000);
            // The first statuses arrive ~2.55s BEFORE 40296 starts.
            int timer=(expiry-(epoch ?? t+2550)) switch {
                >=4000 and <=10800=>1, >=23000 and <=29800=>2, >=32000 and <=38800=>3, _=>-1
            };
            if (timer<0) return;
            epoch ??= expiry-(timer switch { 1=>7450, 2=>26450, _=>35450 });
            if (timers.Count==0) firstTimer=t;
            if (timers.TryGetValue(who,out var old) && old.Timer!=timer) timer=-1;
            timers[who]=(timer,t);
        }

        // A bit per possible support corner, plus Stay. Complete missing
        // observations in every legal way: only unanimous answers are usable.
        // In particular a missing packet is NOT evidence of a no-water pair.
        const int Stay=16;
        static int Choices(Span<int> group,Span<int> left,int self,int from,int moves=0)
        {
            for (int i=from;i<8;i++) {
                if (group[i]!=-1) continue;
                int possible=0;
                for (int g=0;g<4;g++) {
                    if (left[g]==0) continue;
                    group[i]=g;
                    left[g]--;
                    possible|=Choices(group,left,self,i+1,moves);
                    left[g]++;
                    if ((possible&Stay)!=0 && possible!=Stay) break; // even the side varies
                }
                group[i]=-1;
                return possible;
            }
            // NA: first seat of each same-role pair moves. Pair the movers
            // by timer order on EACH side (none, short, medium, long), not by
            // actor, seat or packet order. Two independent swaps are possible.
            if (!group[(self+1)..].Contains(group[self])) return Stay;
            Span<int> support=stackalloc int[2];
            int n=0,rank=0;
            for (int g=0;g<4;g++) {
                int first=group.IndexOf(g);
                if (group.LastIndexOf(g)<4) support[n++]=first;
                else if (first>=4) {
                    if (g<group[self]) rank++;
                } else continue;
                if (moves!=0 && (moves&(1<<first))==0) return 0;
            }
            if (moves!=0 && BitOperations.PopCount((uint)moves)!=2*n) return 0;
            return 1<<support[rank];
        }

        int Resolve(int self,uint[] seats)
        {
            if (self==7) return Stay; // R2 never adjusts, even with missing timers
            if (timers.Count==0) return 0;
            Span<int> group=stackalloc int[8];
            Span<int> left=stackalloc int[] { 2,2,2,2 };
            int key=self;
            for (int i=0;i<8;i++) {
                int g=-1;
                if (timers.TryGetValue(seats[i],out var v)) {
                    g=v.Timer;
                    if (g<0 || --left[g]<0) return 0;
                }
                group[i]=g;
                key=key*5+g+1;
            }
            if (key!=lastKey) {
                options=Choices(group,left,self,0);
                // A Water snapshot can distinguish legal exchanges only
                // after the timers themselves require us to move west.
                if (observedMoves!=0 && options is >0 and <Stay && !BitOperations.IsPow2((uint)options)) {
                    int matching=Choices(group,left,self,0,observedMoves);
                    if (matching!=0) options=matching;
                }
                lastKey=key;
            }
            return options;
        }

        static bool Unique(uint[] seats)
        {
            for (int i=0;i<8;i++)
                if (seats[i]!=0 && Array.IndexOf(seats,seats[i],0,i)>=0) return false;
            return true;
        }

        internal void Hit(long t,uint id,uint me,uint[] seats)
        {
            if (id==40289 && epoch is long start && t-start is >=8000 and <14500) { spirit=true; return; }
            if (id!=40271 || Stacked || spirit || epoch is long a && (t-a is <4000 or >10500)) return;
            epoch ??= t-7450;
            Stacked=true;
            int self=Array.IndexOf(seats,me);
            if (self<4 || !Unique(seats)) return;
            int choices=Resolve(self,seats);
            if (choices is <=0 or >=Stay || BitOperations.IsPow2((uint)choices)) return;
            // Record the whole exchange at Water 1, never a lone visitor
            // whose partner or priority may contradict the known timers.
            int moves=0;
            for (int i=0;i<8;i++) {
                if (PlayerAt(seats[i]) is not Vector2 p || MathF.Abs(p.X-Centre.X)<1.5f) return;
                if ((p.X<Centre.X)!=(i<4)) moves|=1<<i;
            }
            observedMoves=moves;
            lastKey=-1;
        }

        bool ShortsGone(long t,uint[] seats)
        {
            // Duty Recorder can omit 40271. Require a fresh four-timer poll
            // after the original two shorts disappeared, not just elapsed time.
            int expired=0,active=0;
            foreach (uint id in seats) {
                if (!timers.TryGetValue(id,out var v)) continue;
                if (v.Timer==1 && t-v.Seen>=300) expired++;
                if (v.Timer>1 && t-v.Seen<250) active++;
            }
            return expired==2 && active==4;
        }

        Vector2 Box(int seat,bool spread)
        {
            // World-relative until Spirit connects. AnoMech scales a 47.4u
            // reference radius to 20u and uses tighter boxes than live NAUR.
            bool west=seat<4,outer=seat%4>=2,north=(seat%2==0)==west;
            float x=spread?(outer?12:4):(outer?9:6), z=spread?4:2;
            if (practice) {
                x=(spread?(outer?27:9):(outer?16:8))*(20f/47.4f);
                z=(spread?8:4)*(20f/47.4f);
            }
            return Centre+new Vector2(west?-x:x,north?-z:z);
        }

        internal Cue? Read(long t,Dps slot,uint me,uint[] seats)
        {
            int self=Seat(slot);
            bool valid=self>=4 && me!=0 && (seats[self]==me || self==7 && seats[self]==0 && Array.IndexOf(seats,me)<0) && Unique(seats);
            int choices=valid?Resolve(self,seats):0;
            West=choices==Stay?false:choices is >0 and <Stay?true:null;
            if (spirit || epoch is long a && t-a>=10000) return null;
            if (!valid) return new("Water · CHECK slots");
            if (epoch is not long start) {
                setup ??= t;
                if (t-setup.Value>=15000) return null;
                return new("Water · setup east",Box(self,false));
            }
            long elapsed=t-start,waterAt=start+(practice?7500:7460),spiritAt=start+(practice?9500:9385);
            int box=choices switch { 1=>0, 2=>1, 4=>2, 8=>3, _=>-1 };
            if (!Stacked && elapsed>=7800 && ShortsGone(t,seats)) Stacked=true;
            if (Stacked) {
                int seat=West==false ? self : box;
                if (seat<0) return new("Spirit Taker · CHECK swaps");
                return new("Spirit Taker · spread",Box(seat,true),Due:t<spiritAt?spiritAt:0,Rapid:true);
            }
            if (elapsed>=7800) return new("CHECK Water hit · then spread");
            // The six timers arrive together ~2.55s before Apocalypse.
            // Competing legal splits can still settle; a conflict cannot.
            if (choices>Stay && elapsed< -2350 && t-firstTimer<200) return null;
            if (West is not bool west) return new("Water 1 · CHECK swaps");
            // Once assigned there is no snapshot in the setup box. Go
            // straight to Water, even if the exact exchange is still pending.
            int adjusted=west?box:self;
            var stack=Centre+new Vector2((west?-1:1)*(practice?12*20f/47.4f:8),0);
            return new(west?"Water 1 · stack west":"Water 1 · stack east",stack,
                adjusted>=0?Box(adjusted,true):null,"Spirit · spread",t<waterAt?waterAt:0,Arrival:1f,PreviewAt:waterAt);
        }
    }

    // NAUR static Eruptions (Errer / NightmareXIV Apocalypse geometry), then
    // back to the player's original Water group. Times are from 40296, not
    // from the first light or the first helper seen in a recording.
    internal sealed class Apocalypse(long start,bool practice)
    {
        const float Scale=20f/47.4f,Diagonal=.70710678f;
        int axis=-1,turn;
        bool conflict,spirit,second,done;
        long? spiritCast,eruptionCast,eruption,thirdDue,third,danceCast,danceEnd,jump,spin;
        Vector2 line,across;
        Vector2? before,aim,landed,launch;
        bool conflictingAim,waiting;

        internal void Light(long t,Vector2 pos,float angle)
        {
            if (conflict || t<start || t-start>=21000 || !float.IsFinite(angle)) return;
            // The centre pair faces opposite directions along one diameter.
            // Any outer light gives the same tangent, even if north is missing.
            var radial=pos-Centre;
            float r2=radial.LengthSquared();
            if (r2<1) {
                float heading=angle/(MathF.PI/4);
                if (MathF.Abs(heading-MathF.Round(heading))>.25f) return;
                int next=(-(int)MathF.Round(heading))&3;
                if (axis>=0) { conflict=axis!=next; return; }
                axis=next;
            } else if (r2 is >=169 and <=225) {
                var tangent=Forward(angle);
                float cross=radial.X*tangent.Y-radial.Y*tangent.X;
                if (cross*cross<.95f*r2) return;
                int next=cross>0?1:-1;
                if (turn!=0) { conflict=turn!=next; return; }
                turn=next;
            } else return;
            if (axis<0 || turn==0) return;
            // Wave three leaves the diameter one step BEFORE the starting
            // spoke clear. Choose the yellow/blue end: 2, B, 3 or C.
            int safe=((axis-turn+3)&3)+1;
            line=Clock(safe,1)-Centre;
            across=new(-line.Y,line.X);
        }

        internal bool AfterSpirit(long t) => spirit || eruptionCast.HasValue ||
            t>=(spiritCast??(start+6200))+3800;

        internal void Cast(long t,uint id)
        {
            long age=t-start;
            switch (id) {
                case 40288 when age is >=4500 and <9000: spiritCast??=t; break;
                case 40273 when age is >=13500 and <18000: eruptionCast??=t; break;
                case 40181 when age is >=22000 and <26500: danceCast??=t; break;
            }
        }

        internal void Hit(long t,uint id,Vector2? source,Vector2? target)
        {
            long age=t-start;
            switch (id) {
                case 40289 when age is >=8000 and <14500: spirit=true; break;
                case 40274 when age is >=19000 and <22500: eruption??=t; break;
                case 40297 when third==null:
                    // Repeated helpers share diameters with earlier waves. Only the
                    // new pair perpendicular to the opening axis proves wave three.
                    long remaining=ThirdAt-t;
                    if (Math.Abs(remaining)<200 && axis>=0 && source is Vector2 point) {
                        var radial=point-Centre;
                        var fresh=Clock(axis+2,14)-Centre;
                        if ((radial-fresh).LengthSquared()<1 || (radial+fresh).LengthSquared()<1) third=t;
                    } else if (thirdDue==null) {
                        long advance=remaining>3000?2*Beat:Beat;
                        if (Math.Abs(remaining-advance)<200) thirdDue=t+advance;
                    }
                    break;
                case 40271 when t>=WaterTwoAt-400 && age<28500: second=true; break;
                case 40271 when age is >=33000 and <38000: done=true; break;
                case 40181 when age is >=26500 and <30000: danceEnd??=t; break;
                case 40182 when age is >=27000 and <31000:
                    jump??=t;
                    if (source is Vector2 from && Vector2.DistanceSquared(from,Centre)<16) before=from;
                    if (target is Vector2 p && Away(p)) {
                        if (aim is Vector2 old && Vector2.DistanceSquared(old,p)>1) conflictingAim=true;
                        aim??=p;
                    }
                    break;
                case 40183 when age is >=29500 and <33500:
                    if (source is Vector2 origin && Away(origin) &&
                        (spin==null || landed is not Vector2 prior || Vector2.DistanceSquared(prior,origin)>HoldSlack*HoldSlack))
                        landed=origin;
                    spin??=t;
                    break;
            }
        }

        long EruptionAt => (eruptionCast??(start+(practice?15600:15550)))+(practice?5100:5000);
        // Recorded wave three → four: 21.946 → 23.955; drill: 22 → 24.
        long Beat => practice?2000:2009;
        long ThirdAt => third??thirdDue??(start+(practice?22000:21946));
        long WaterTwoAt => start+(practice?26500:26460);
        long JumpAt => jump??(danceEnd+(practice?500:270))??(danceCast+(practice?5500:5270))??(start+(practice?28700:28500));
        static long Due(long t,long at) => at>t?at:0;

        bool Known => !conflict && axis>=0 && turn!=0;
        internal Vector2? Spread(Dps slot)
        {
            if (!Known) return null;
            // Local coordinates facing out along the safe marker. Melees use
            // the inner spokes; ranged are at the rim. No Water swaps here.
            if (practice) {
                var offset=slot switch {
                    Dps.R1=>44*line+8*across, Dps.R2=>44*line-8*across,
                    Dps.M1 when turn<0=>16.23f*(line+across),
                    Dps.M2 when turn>0=>16.23f*(line-across),
                    _=>23*line
                };
                return Centre+Scale*offset;
            }
            return Centre+(slot switch {
                Dps.R1=>turn>0?18.5f*line+6*across:19*line+4*across,
                Dps.R2=>turn>0?19*line-4*across:18.5f*line-6*across,
                Dps.M1 when turn<0=>6.5f*line+7*across,
                Dps.M2 when turn>0=>6.5f*line-7*across,
                _=>9.5f*line
            });
        }

        // Fold left/right onto one flank. Outside the ranged waypoint only
        // the near diagonal can reach this leg. If a late start cuts it,
        // move perpendicular to the spoke until the straight route clears.
        // Never send the player back out.
        static bool CutsFlank(float along,float side,float lane)
        {
            if (along<=lane) return false;
            var offset=new Vector2(lane-14*Diagonal,-14*Diagonal);
            var leg=new Vector2(along-lane,side);
            float u=Math.Clamp(-Vector2.Dot(offset,leg)/leg.LengthSquared(),0,1);
            return (offset+u*leg).LengthSquared()<=9.02f*9.02f;
        }

        bool Exposed(Vector2 here,int wave)
        {
            // Three active diameters per wave. The largest projection puts
            // the nearest of the six 14y helpers closest to the player.
            var offset=here-Centre;
            float distance2=offset.LengthSquared();
            if (distance2<25-.001f) return false;
            float x=Vector2.Dot(offset,line), y=Vector2.Dot(offset,across);
            float nearest=wave==4
                ? MathF.Max(MathF.Max(MathF.Abs(x),MathF.Abs(y)),MathF.Abs(x-turn*y)*Diagonal)
                : MathF.Max(MathF.Abs(wave==3?y:x),(MathF.Abs(x)+MathF.Abs(y))*Diagonal);
            return distance2+14*14-28*nearest<=9*9+.001f;
        }

        Cue Eruptions(long t,Dps slot,bool? west,Vector2 here)
        {
            bool ranged=slot is Dps.R1 or Dps.R2;
            float stack=practice?10*Scale:4;
            float lane=ranged?(practice?33*Scale:14):stack;
            long blast=ThirdAt;
            bool cleared=third!=null || t>=blast+200;
            if (!Known && !cleared) return new("CHECK · APOCALYPSE LIGHTS");
            if (!cleared && eruption==null && t<EruptionAt+250) {
                string text=ranged && t>=EruptionAt-3500?"ERUPTION · SPREAD + SPRINT":"ERUPTION · SPREAD";
                // The 18.5/6 flank is only .29y from the tangent through
                // the waypoint. Budget .25y for the whole retained HOLD.
                bool tight=!practice && (slot==Dps.R1 && turn>0 || slot==Dps.R2 && turn<0);
                return new(text,Spread(slot),Centre+lane*line,"AFTER HIT",Due(t,EruptionAt),
                    Arrival:tight?.25f-HoldSlack:.2f,PreviewAt:EruptionAt);
            }
            Vector2? water=Known && west is bool cross ? Centre+(cross?-stack:stack)*line : null;
            // A flank correction is a bend, but the third blast is a real
            // stop. Discard even an unfinished approach on that snapshot.
            if (!cleared && (ranged || west!=false || Exposed(here,3))) {
                float along=Vector2.Dot(here-Centre,line);
                float side=MathF.Abs(Vector2.Dot(here-Centre,across));
                float slack=waiting?HoldSlack:0;
                if (along>0 && (along>lane+.5f+slack || side>.6f+slack)) {
                    waiting=false;
                    // If we've already passed the outer stop, correct inward
                    // on the same spoke. Never drag the goal along with us.
                    float stop=along<lane-.5f ? stack : lane;
                    var move=new Cue(ranged?"RUN TO SAFE LINE":"MOVE IN · DPS LINE",
                        Centre+stop*line,water,"WATER 2",Due(t,blast),KeepMoving:true,
                        Timer:Deadline.Move,PreviewAt:blast,Rapid:true);
                    return ranged && CutsFlank(along,side,lane) ? move.Via(Centre+along*line) : move;
                }
                if (Exposed(here,3)) return new("CHECK · THIRD BLAST");
                if (along>stack+.5f || west!=false) {
                    waiting=true;
                    return new("WAIT · THIRD BLAST",Later:water,After:"WATER 2",Due:Due(t,blast),Timer:Deadline.Resolve,PreviewAt:blast);
                }
            }
            // The stack stays fixed. A caster still in the next blast has
            // only one beat to leave, not the whole Water countdown.
            long next=blast+Beat;
            int wave=t<next?4:5;
            if (wave==5) next+=Beat;
            bool escape=cleared && t<next && (Known ? Exposed(here,wave) : Vector2.DistanceSquared(here,Centre)>=25);
            if (water==null) {
                // Waves four and five both leave the inner five yalms
                // clear. Don't wait on a swap or point at a guessed stack.
                if (escape) return new("IN · CHECK WATER 2",Centre,Due:next,KeepMoving:true,Timer:Deadline.Move,Rapid:true);
                return new(Known?"CHECK · WATER 2 GROUP":"CHECK · APOCALYPSE LIGHTS");
            }
            return new(west==true?"WATER 2 · CROSS + STACK":"WATER 2 · STACK",
                water,Centre,"CENTER",escape?next:Due(t,WaterTwoAt),KeepMoving:escape,
                Timer:escape?Deadline.Move:Deadline.Auto,PreviewAt:WaterTwoAt,Rapid:escape);
        }

        static bool Away(Vector2 p) => Vector2.DistanceSquared(p,Centre) is >=16 and <400;

        static Vector2 Right(Vector2 inward,bool west) => new Vector2(inward.Y,-inward.X)*(west?-1:1);
        Vector2 Regroup(Vector2 point,bool west)
        {
            var inward=Vector2.Normalize(Centre-point);
            return point+(practice?2:8)*inward+(practice?4:4.5f)*Right(inward,west);
        }

        static bool SafePush(Vector2 from,Vector2 origin) =>
            Vector2.DistanceSquared(from+21*Vector2.Normalize(from-origin),Centre)<=19*19;

        Cue Dance(long t,bool? west,Vector2 here,Vector2? boss)
        {
            long at=JumpAt;
            long push=spin??(at+2800);
            bool riding=spin.HasValue || t>=push+(jump.HasValue?150:500);
            // Do not mistake Gaia's earlier Spirit Taker position for a jump.
            // A missing 40182 needs an observed displacement, not just a timer.
            if ((!riding || landed==null) && boss is Vector2 b && Away(b) && (jump!=null || t>=at) &&
                (before is Vector2 old?Vector2.DistanceSquared(old,b)>9:jump!=null || spin!=null)) landed=b;
            if (jump==null && landed==null && !riding && t<at+350)
                return new("CENTER · PREP KNOCKBACK",Centre,Due:Due(t,at));
            if (riding && t<push+1550 && (spin!=null || jump!=null || landed!=null))
                return new("RIDE KNOCKBACK",Later:landed is Vector2 actual && west is bool side ? Regroup(actual,side) : null,
                    After:"WATER 3",Due:push+1550);
            if (west==null) return new(riding?"CHECK · WATER 3 GROUP":"CHECK · KNOCKBACK SIDE");

            Vector2? origin=landed;
            // The live bait only establishes a direction for setup. It
            // cannot certify Gaia's position for the post-push stack.
            if (origin==null && !practice && riding) return new("CHECK · GAIA JUMP");
            if (origin==null && !conflictingAim && aim is Vector2 target) {
                // 40182 targets the bait before the boss actor moves. In the
                // simulator the jump stops exactly 6.3y short of that target.
                var from=before??Centre;
                if (!practice) origin=target;
                else if (Vector2.DistanceSquared(target,from)>6.3f*6.3f)
                    origin=target-6.3f*Vector2.Normalize(target-from);
            }
            if (origin is not Vector2 point || !Away(point)) return new("CHECK · GAIA JUMP");
            if (riding) return new("WATER 3 · REGROUP",Regroup(point,west.Value),
                Due:Due(t,start+(practice?35500:35460)),Rapid:true);
            var inward=Vector2.Normalize(Centre-point);
            var right=Right(inward,west.Value);
            // Back-right facing Gaia for DPS; back-left after a Water swap.
            // Budget the entire 21y push, including a margin for small baits.
            float radius=Vector2.Distance(point,Centre);
            // A short landing can put the usual 2y setup too far inward
            // for the 21y push. Keep the same angle, closer to Gaia.
            float gap=practice?2:Math.Min(Math.Clamp(radius-5,2,7),radius-2.5f);
            float angle=practice?MathF.PI/6:MathF.PI/8;
            // The live target is not the spin origin. Start in the correct
            // direction, but don't run past a short landing while Gaia moves.
            var setup=!practice && landed==null && radius>11 ? Centre-5.5f*inward+2.4f*right :
                point+gap*(MathF.Cos(angle)*inward+MathF.Sin(angle)*right);
            if (!SafePush(setup,point)) return new("CHECK · KNOCKBACK ANGLE");
            // Ignore small actor corrections only if the old marker still
            // survives this push. Check the player's actual ray before HOLD.
            if (launch is not Vector2 oldLaunch || Vector2.DistanceSquared(oldLaunch,setup)>HoldSlack*HoldSlack ||
                !SafePush(oldLaunch,point)) launch=setup;
            const float arrival=.25f, limit=arrival+HoldSlack;
            bool ready=landed!=null && Vector2.DistanceSquared(here,setup)<=limit*limit && SafePush(here,point);
            return new(west.Value?"KNOCKBACK · LEFT":"KNOCKBACK · RIGHT",launch,
                Due:Due(t,push),KeepMoving:!ready,Arrival:arrival,Rapid:true);
        }

        internal Cue? Read(long t,Dps slot,bool? west,Vector2 here,Vector2? boss)
        {
            if (done || t-start>=35750 || !AfterSpirit(t)) return null;
            if (t-start is >=23000 and <28000 && jump==null && boss is Vector2 b && Inside(b)) before=b;
            if (second || jump!=null || spin!=null || danceEnd!=null || t-start>=26750) return Dance(t,west,here,boss);
            return Eruptions(t,slot,west,here);
        }
    }

    // P4 · Roommates. The bosses announce most stages in pairs. Both
    // announcements, both cast hooks and split damage belong to one epoch.
    const uint Ryne=17833, Gaia=17835, Wanderer=17836, TimeGlass=17837, Beacon=0x1EBD41;
    enum DuoStep { Open, Song, FirstStack, Time, LastStack }
    internal enum CtRole { Unknown, IceWest, IceEast, AeroWest, AeroEast, Eruption, Ice, Darkness, Water }
    Fourth? fourth;

    sealed class Fourth
    {
        internal readonly DuoStep Step;
        internal readonly long Start;
        internal readonly bool Solo;
        internal readonly Opener? Open;
        internal readonly Darklit? Song;
        internal readonly Morns? Stacks;
        internal readonly CrystalRoute? Time;
        internal long ScanAt;
        internal bool Lost,HasRyne,WardClosed;

        internal Fourth(DuoStep step,long start,bool practice)
        {
            Step=step; Start=start; Solo=practice;
            switch (step) {
                case DuoStep.Open: Open=new(start,practice); break;
                case DuoStep.Song: Song=new(start,practice); break;
                case DuoStep.Time: Time=new(start,practice); break;
                default: Stacks=new(start,practice); break;
            }
        }
        internal void Status(long t,uint who,uint id,float remaining,uint me)
        {
            if (Song!=null && id is 2461 or 2253 or 2255 or 2257) Song.Status(t,who,id,remaining);
            else Time?.Status(t,who,id,remaining,me);
        }
        internal void Cast(long t,uint id,Vector2? pos,float? angle)
        {
            if (id is 40246 or 40237) Open?.Cast(t,id,pos);
            else if (id is 40247 or 40302 or 40249 or 40304) Stacks?.Cast(t,id);
            else if (Song!=null && id is 40187 or 40288 or 40227 or 40228 or 40283) Song.Cast(t,id);
            else Time?.Cast(t,id,pos,angle);
        }
    }

    void EndFourth()
    {
        EndThird();
        fourth=null; waitShiva=0; p4Over=true;
    }
    void FinishFourth(bool failed=false)
    {
        if (Practice || Now()<0 || finished || fifth!=null) return;
        if (!p4Over) EndFourth();
        if (failed) finished=true;
    }
    void BeginFourth(long t,DuoStep stage)
    {
        if (fourth!=null && stage<=fourth.Step) return;
        EndThird(); waitShiva=0;
        fourth=new(stage,t,Practice);
    }
    void AnchorFourth(long t,uint id,bool hit)
    {
        switch (id) {
            case 40246 or 40237 or 40186 or 40238: BeginFourth(t,DuoStep.Open); break;
            case 40239 or 40301: BeginFourth(hit?t-5000:t,DuoStep.Song); break;
            case 40240 or 40298: BeginFourth(hit?t-10000:t,DuoStep.Time); break;
            case 40247 or 40302 or 40249 or 40304 or 40248 or 40303:
                bool next=fourth?.Step is DuoStep.Time or DuoStep.LastStack;
                if (next && fourth?.Time!=null && t-fourth.Start<59000) break;
                if (fourth?.Song!=null && t-fourth.Start<31500) break;
                BeginFourth(t,next?DuoStep.LastStack:DuoStep.FirstStack);
                break;
        }
    }
    static uint Announcer(uint id) => id switch {
        40246 or 40239 or 40240 or 40247 or 40249=>Ryne,
        40301 or 40298 or 40302 or 40304=>Gaia,
        _=>0
    };
    void CastFourth(uint source,uint id,Vector2? packet,float? rotation)
    {
        var obj=source.GetObject();
        uint boss=Announcer(id);
        if (boss!=0 && (Practice || obj!=null) && obj?.BaseId!=boss) return;
        if (Practice && id is 40239 or 40301 or 40240 or 40298) {
            if (p4Over) OnReset();
            betweenPulls=false;
        }
        long t=Now();
        if (t<0 || p4Over) return;
        if (Practice && fourth==null && boss==0 && (id!=40237 || !Svc.Objects.OfTypeIBattleNpc().Any(o=>o.BaseId==Ryne))) return;
        AnchorFourth(t,id,false);
        if (fourth==null) return;
        if (id is 40247 or 40298) MitCast(t,source,id,boss);
        // Old helpers still stand at prior AoEs on the typed callback. The
        // paired raw cast supplies the new coordinates, including wall casts.
        if (packet is Vector2 p && !(Vector2.DistanceSquared(p,Centre)<22*22)) packet=null;
        if (packet==null && id is 40299 or 40251 && obj!=null) packet=Xz(obj.Position);
        fourth.Cast(t,id,packet,rotation);
    }
    void HitFourth(uint id,ActionEffectSet set)
    {
        long t=Now();
        if (t<0 || p4Over || Practice && fourth==null) return;
        uint boss=Announcer(id);
        if (boss!=0 && set.Source is { } src && src.BaseId!=boss) return;
        AnchorFourth(t,id,true);
        if (fourth==null) return;
        if (fourth.Stacks!=null) { fourth.Stacks.Hit(t,id); return; }
        if (fourth.Song!=null) { fourth.Song.Hit(t,id); return; }
        Vector2? origin=set.Source is { } actor ? Xz(actor.Position) : null;
        if (fourth.Open!=null) fourth.Open.Hit(t,id,origin);
        else if (fourth.Time is { } ct) {
            uint target=(uint)set.Header.AnimationTargetId;
            bool mine=false;
            if (id==40295) {
                if (target.GetObject() is IBattleNpc { BaseId:TimeGlass } clock) ct.Early.Slow(t,Xz(clock.Position));
                else if (set.Target is IBattleNpc { BaseId:TimeGlass } slow) ct.Early.Slow(t,Xz(slow.Position));
                return;
            }
            if (id==40241) {
                // Longing also hits bystanders. Only a nearby personal blast
                // can bridge the delay before Wyrmclaw actually disappears.
                var at=Xz(set.Position);
                origin=Vector2.DistanceSquared(at,Centre) is >=64 and <=256 ? at : null;
                uint me=BasePlayer?.EntityId??0;
                mine=me!=0 && (target==me || set.Target?.EntityId==me || Includes(set,me)) &&
                    (origin!=null ? PlayerAt(me) is Vector2 here && Vector2.DistanceSquared(here,at)<=16 :
                    set.TargetEffects is { Length:1 } && (uint)set.TargetEffects[0].TargetID==me);
            }
            ct.Hit(t,id,origin,mine);
        }
    }
    public override void OnRemoveBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (status.StatusId==2255) { fourth?.Song?.LostFate(sourceId); return; }
        if (fourth?.Time==null || status.StatusId is not (3263 or 3264 or 4163) || BasePlayer?.EntityId!=sourceId) return;
        long t=Now();
        if (t>=0) fourth?.Time?.LostStatus(t,status.StatusId);
    }

    unsafe bool RecoverFourth(long t,IBattleNpc npc,IPlayerCharacter me)
    {
        // 4208 is unique to the P4 player rewind. Reconstruct from its
        // expiry, never from the generic Return shared with Relativity.
        if (npc.BaseId==Ryne) foreach (var status in me.StatusList) {
            if (status.StatusId==4208 && status.RemainingTime is >0 and <=34) {
                BeginFourth(t-43800+(long)(status.RemainingTime*1000),DuoStep.Time);
                return true;
            }
        }
        if (npc.Address==0) return false;
        var cast=((NativeBattleChara*)npc.Address)->GetCastInfo();
        if (cast==null || !cast->IsCasting || cast->ActionType!=1 || cast->CurrentCastTime is not (>=0 and <=10)) return false;
        uint id=cast->ActionId;
        long at=t-(long)(cast->CurrentCastTime*1000);
        if (Announcer(id)==npc.BaseId) AnchorFourth(at,id,false);
        else if (id==40187 && npc.BaseId==Ryne) BeginFourth(at-8100,DuoStep.Song);
        else if (id is 40227 or 40228 && npc.BaseId==Ryne) BeginFourth(at-19200,DuoStep.Song);
        else if (id==40251 && npc.BaseId==Ryne) {
            var pos=Xz(npc.Position)-Centre;
            if (pos.LengthSquared() is not (>=361 and <=441)) return false;
            BeginFourth(at-(MathF.Abs(pos.X)>18?28300:34700),DuoStep.Time);
        } else return false;
        fourth!.Cast(at,id,Xz(npc.Position),cast->Rotation);
        return true;
    }

    unsafe void ObserveFourth(Fourth phase,long t,IPlayerCharacter me)
    {
        if (t<phase.ScanAt) return;
        phase.ScanAt=t+70;
        if (phase.Song!=null || phase.Time!=null) {
            bool sawMe=false;
            foreach (var pc in Controller.GetPartyMembers()) {
                if (pc.EntityId==me.EntityId) sawMe=true;
                foreach (var s in pc.StatusList) phase.Status(t,pc.EntityId,s.StatusId,s.RemainingTime,me.EntityId);
            }
            if (!sawMe) foreach (var s in me.StatusList) phase.Status(t,me.EntityId,s.StatusId,s.RemainingTime,me.EntityId);
            phase.Song?.RecoverLinks(t);
        }
        if (!phase.Solo && phase.Song==null && phase.Time==null && phase.Open==null) return;
        phase.HasRyne=false;
        var ct=phase.Time;
        ct?.Sample(t,me);
        int marked=0;
        foreach (var actor in Svc.Objects) {
            uint kind=actor.BaseId;
            if (kind==Ryne) phase.HasRyne=true;
            if (ct!=null && kind==Beacon && actor is IEventObj pool && pool.Struct()->EventState!=7) {
                ct.Pool(Xz(pool.Position));
                continue;
            }
            if (actor is not IBattleNpc npc) continue;
            if (ct!=null && kind==Wanderer && !npc.IsDead) ct.Head(Xz(npc.Position));
            // In the drill the puddle helpers acquire Gaia's name together
            // at lock, even when the ground-cast packet was dropped.
            if (phase.Solo && phase.Open!=null && kind==0x233C && npc.NameId==12809) marked++;
            if (npc.Address==0 || kind is not (Ryne or Gaia or TimeGlass or 0x233C)) continue;
            var cast=((NativeBattleChara*)npc.Address)->GetCastInfo();
            if (cast==null || !cast->IsCasting || cast->ActionType!=1 || cast->CurrentCastTime is not (>=0 and <=10)) continue;
            long began=t-(long)(cast->CurrentCastTime*1000);
            if (began<phase.Start-300) continue;
            uint id=cast->ActionId;
            if (id is 40237 or 40252 or 40253) {
                var ground=Xz(cast->TargetLocation);
                if (Vector2.DistanceSquared(ground,Centre)<22*22) phase.Cast(began,id,ground,cast->Rotation);
            } else if (id is 40251 or 40299 or 40227 or 40228 or 40288)
                phase.Cast(began,id,Xz(npc.Position),cast->Rotation);
        }
        if (phase.Solo) phase.Open?.Helpers(t,marked);
    }

    Cue? FourthGuide(Fourth phase,long t,IPlayerCharacter me,Dps slot,Vector2 here)
    {
        long age=t-phase.Start;
        if (age<0 || age>(phase.Step switch { DuoStep.Open=>39000,DuoStep.Song=>39000,DuoStep.Time=>66000,_=>18000 })) return null;
        ObserveFourth(phase,t,me);
        if (phase.Solo && !phase.HasRyne) {
            if (age>=750) fourth=null;
            return null;
        }
        if (me.IsDead || phase.Lost && (phase.Song!=null || phase.Time!=null)) return null;
        if (phase.Solo && seats[Seat(slot)]!=me.EntityId) return new("CHECK SLOT · NA DRILL");
        if (phase.Open!=null) return phase.Open.Read(t,slot,here);
        bool split=!phase.Solo && C.LightPartyStacks;
        if (phase.Stacks!=null) return phase.Stacks.Read(t,slot,split);
        if (phase.Song!=null) {
            var cue=phase.Song.Read(t,slot,me.EntityId,seats,here);
            if (cue!=null || age<29500) return cue;
        } else if (phase.Time is { } ct && !ct.Released(t)) return ct.Read(t,slot,me.EntityId,seats,here);
        return new("AKH MORN · REGROUP",Morns.Spot(slot,split));
    }

    internal sealed class Opener(long start,bool practice)
    {
        long? wings,snap;
        readonly Vector2[] puddles=new Vector2[8];
        int count;
        bool uncertain,unmarked;

        internal void Helpers(long t,int marked)
        {
            if (snap!=null) return;
            if (marked<4) unmarked=true;
            else if (unmarked) snap=t;
        }

        internal void Cast(long t,uint id,Vector2? pos)
        {
            if (id==40246) wings??=t+14200;
            if (id!=40237) return;
            // A typed start can precede the packet with the ground target.
            // All helpers lock together, but each can add a different puddle.
            snap??=t;
            if (pos is not Vector2 p || !Inside(p)) return;
            for (int i=0;i<count;i++) if (Vector2.DistanceSquared(p,puddles[i])<.01f) return;
            if (count==puddles.Length) uncertain=true;
            else puddles[count++]=p;
        }

        internal void Hit(long t,uint id,Vector2? pos)
        {
            // Effect actors are not ground targets. A visual finish or the
            // first observed pulse can nevertheless recover a missed lock.
            switch (id) {
                case 40246: wings??=t+11200; break;
                case 40186: snap??=t; break;
                case 40237: case 40238: snap??=t-2500; break;
            }
        }

        static bool Clear(Vector2 here,Vector2 to,Vector2 pool)
        {
            // Allow the initial escape from underfoot, but don't point back
            // through an active 4y puddle from the far side of the arena.
            if (Vector2.DistanceSquared(to,pool)<4.65f*4.65f) return false;
            var offset=pool-here;
            if (offset.LengthSquared()<=16) return true;
            var delta=to-here;
            float along=Vector2.Dot(offset,delta),length=delta.LengthSquared();
            return along<=0 || along>=length || Vector2.DistanceSquared(here+delta*(along/length),pool)>4.2f*4.2f;
        }

        internal Cue? Read(long t,Dps slot,Vector2 here)
        {
            bool west=slot is Dps.R1 or Dps.R2;
            Vector2 spot=new(slot switch { Dps.R1=>91.5f, Dps.R2=>95f, Dps.M1=>105f, _=>108.5f },106);
            if (snap is not long at) {
                // Spawn can precede Materialization by ~9s. Don't show a
                // countdown until the cast, or release on a clock alone.
                long? due=practice ? start+6600 : wings;
                if (t>=(due??start+23300)+10000) return null;
                // The live lock can follow Materialization's estimate by one
                // scan (~42ms recorded). Keep an established bait, never point
                // back into the middle after the estimate or infer a release.
                if (t>=(due??start+19300) && (practice || due==null || t>=due.Value+100 ||
                    Vector2.DistanceSquared(here,Centre)>.6f*.6f)) return new("CHECK · RHAI WINGS");
                return new(west?"RHAI MID · THEN SW":"RHAI MID · THEN SE",Centre,spot,west?"SW":"SE",due??0,Arrival:.6f);
            }
            if (t>=at+10000) return null;
            var dodge=new Cue(west?"RHAI · SW":"RHAI · SE",spot,Due:at+2500,Rapid:true);
            if (t<at+8300) {
                if (uncertain || !Clear(here,spot,Centre)) return dodge.MarkOnly("CHECK PUDDLES");
                for (int i=0;i<count;i++)
                    if (!Clear(here,spot,puddles[i])) return dodge.MarkOnly("CHECK PUDDLES");
            }
            return dodge;
        }
    }

    internal sealed class Morns(long start,bool practice)
    {
        static readonly string[] Mid=["AKH MORN 1/4 · MID","AKH MORN 2/4 · MID","AKH MORN 3/4 · MID","AKH MORN 4/4 · MID"];
        static readonly string[] North=["AKH MORN 1/4 · G1 N","AKH MORN 2/4 · G1 N","AKH MORN 3/4 · G1 N","AKH MORN 4/4 · G1 N"];
        static readonly string[] South=["AKH MORN 1/4 · G2 S","AKH MORN 2/4 · G2 S","AKH MORN 3/4 · G2 S","AKH MORN 4/4 · G2 S"];
        long? first,afah;
        int hits;
        bool done;
        int Interval => practice ? 1050 : 1070;

        internal void Cast(long t,uint id)
        {
            if (id is 40247 or 40302) first??=t+(practice?4850:4875);
            else if (!practice && id is 40249 or 40304) afah??=t+6900;
        }

        internal void Hit(long t,uint id)
        {
            if (id==40250) done=true;
            if (done || afah!=null) return;
            if (id is 40249 or 40304) {
                if (!practice) afah=t+900;
                return;
            }
            if (id is 40247 or 40302) { first??=t+900; return; }
            if (id is not (40248 or 40303)) return;

            // Both helpers fire on each beat. Match impacts to their time
            // slots, not callback count; a missed pair can skip a slot, but
            // elapsed time alone never authorizes leaving a light party.
            first??=t;
            long elapsed=t-first.Value;
            int beat=(int)((elapsed+Interval/2)/Interval);
            if (beat<hits || beat>3 || Math.Abs(elapsed-beat*Interval)>300) return;
            if (hits==0) first=t-beat*Interval;
            hits=beat+1;
            if (hits==4) {
                if (practice) done=true;
                else afah=t+7000;
            }
        }

        internal static Vector2 Spot(Dps slot,bool fourFour) =>
            fourFour ? new(100,slot is Dps.M1 or Dps.R1 ? 95 : 105) : Centre;

        internal Cue? Read(long t,Dps slot,bool fourFour)
        {
            if (done) return null;
            if (afah is long end) return t<end+1200 ? new("MORN AFAH · ALL MID",Centre,Due:end,Arrival:.8f) : null;
            if (first is not long at || t>=at+4500 || t>=start+10000) return null;
            bool split=fourFour && !practice;
            var spot=Spot(slot,split);
            bool north=spot.Y<Centre.Y;
            long due=at+hits*Interval;
            bool missed=t>due+450;
            string text=missed?"CHECK · HOLD STACK":!split?Mid[hits]:north?North[hits]:South[hits];
            return new(text,spot,split?Centre:null,"AFTER 4",missed?0:due,Arrival:.8f,PreviewAt:at+3*Interval);
        }
    }

    // Darklit Dragonsong · NA horizontal lineup. The healer plants NW. The
    // only valid tower partner is the one NOT connected to that healer.
    internal sealed class Darklit(long start,bool practice)
    {
        readonly uint[] chain=new uint[4], water=new uint[2], roster=new uint[8];
        readonly int[] links=new int[4];
        bool dirty=true, badChain, badWater, fateLost;
        long? fateEnd;
        uint actor;
        Dps role;
        readonly record struct Plan(bool East,bool? North,uint AcrossA=0,uint AcrossB=0)
        {
            internal bool Chained => AcrossA!=0;
        }
        Plan? plan;

        int AddChain(uint who)
        {
            for (int i=0;i<chain.Length;i++) {
                if (chain[i]==who) return i;
                if (chain[i]!=0) continue;
                chain[i]=who;
                dirty=true;
                return i;
            }
            badChain=dirty=true;
            return -1;
        }
        // All four links harden and expire together. A later status-list
        // sample can refine the duration, never restart a resolved link.
        internal void LostFate(uint who)
        {
            if (who!=0 && Chained(who)) fateLost=true;
        }
        internal void Status(long t,uint who,uint id,float remaining)
        {
            if (who==0) return;
            if (id is 2253 or 2255 && remaining>0) {
                AddChain(who);
                if (id==2255)
                    fateEnd=Math.Min(fateEnd??t+14000,t+(long)MathF.Round(remaining*1000));
            } else if (id==2461 && remaining>0 && t-start+remaining*1000 is >=22500 and <=25500 &&
                who!=water[0] && who!=water[1]) {
                if (water[0]==0) water[0]=who;
                else if (water[1]==0) water[1]=who;
                else badWater=true;
                dirty=true;
            }
            // Lightsteeped (2257) is universal and refreshes after the baits.
        }
        internal void Link(long t,uint from,uint to,uint id)
        {
            if (id is not (110 or 111) || from==0 || to==0) return;
            if (id==111) fateEnd??=t+14000;
            int a=AddChain(from), b=AddChain(to);
            if (a<0 || b<0) return;
            if (a==b) { badChain=dirty=true; return; }
            if ((links[a]&(1<<b))!=0) return;
            links[a]|=1<<b;
            links[b]|=1<<a;
            dirty=true;
        }
        // A seek or drill reload can miss all four creates. Only accept a
        // complete current ring on the four marked actors, never an old slot
        // zero, mixed 110/111 samples or a cycle contradicting the packets.
        internal unsafe void RecoverLinks(long t)
        {
            if (chain[3]==0 || badChain || fateLost || t-start is <5000 or >24500) return;
            int complete=0;
            foreach (int mask in links) if (BitOperations.PopCount((uint)mask)==2) complete++;
            if (complete==4) return;
            Span<int> ring=stackalloc int[4];
            ring.Clear();
            int seen=0,i=0;
            uint kind=0;
            for (int k=0;k<4;k++) {
                if ((seen&(1<<i))!=0 || chain[i].GetObject() is not IPlayerCharacter { IsDead:false } pc || pc.Address==0) return;
                seen|=1<<i;
                var tether=((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)pc.Address)->Vfx.Tethers[0];
                if (k==0) {
                    kind=tether.Id;
                    if (kind is not (110 or 111) || (kind==110 ? t-start>13100 : t-start<12500)) return;
                }
                if (tether.Id!=kind || !pc.HasStatus((ushort)(kind==110?2253:2255))) return;
                int next=Array.IndexOf(chain,tether.TargetId.ObjectId);
                if (next<0) return;
                ring[i]|=1<<next;
                ring[next]|=1<<i;
                i=next;
            }
            if (i!=0) return;
            for (int k=0;k<4;k++) if ((links[k]&~ring[k])!=0) return;
            ring.CopyTo(links);
            dirty=true;
        }
        bool Chained(uint who) => Array.IndexOf(chain,who)>=0;
        bool Linked(uint a,uint b) => (links[Array.IndexOf(chain,a)]&(1<<Array.IndexOf(chain,b)))!=0;

        Plan? Solve()
        {
            int seat=Seat(role);
            if (badChain || chain[3]==0 || seat<0 || actor==0 || roster[seat]!=actor) return null;
            bool chained=Chained(actor);
            for (int i=0;i<8;i++)
                if (roster[i]!=0 && Array.IndexOf(roster,roster[i])!=i) return null;
            uint west=0,east=0;
            int freeWest=-1,freeEast=-1;
            ReadOnlySpan<int> order=[6,7,4,5]; // R1 R2 M1 M2
            foreach (int i in order) {
                uint who=roster[i];
                if (Chained(who)) {
                    if (west==0) west=who; else east=who;
                } else {
                    if (freeWest<0) freeWest=i; else freeEast=i;
                }
            }
            if (east==0 || freeEast<0) return null;
            // The two chained DPS fix both free columns, even if the other
            // bait's seat is empty. Water can change only the row.
            if (freeEast==7) (freeWest,freeEast)=(freeEast,freeWest);
            bool right=seat==freeEast;
            Plan unknown=new(right,null);
            if (!chained && (roster.AsSpan().Contains(0u) || badWater || water[1]==0)) return unknown;

            foreach (uint who in chain) if (Array.IndexOf(roster,who)<0) return null;
            if (Chained(roster[0])==Chained(roster[1]) || Chained(roster[2])==Chained(roster[3])) return null;
            uint tank=Chained(roster[0])?roster[0]:roster[1];
            uint healer=Chained(roster[2])?roster[2]:roster[3];

            // A four-cycle has exactly two absent edges (its diagonals).
            // Check both in each candidate so partial 110/111 replays can
            // still solve a unique shape, but never pick one arbitrarily.
            bool bow=!Linked(healer,tank) && !Linked(west,east);
            bool box=!Linked(healer,east) && !Linked(tank,west);
            bool hourglass=!Linked(healer,west) && !Linked(tank,east);
            int shapes=(bow?1:0)+(box?1:0)+(hourglass?1:0);
            if (shapes==0) return null;
            uint ne=bow?tank:box?east:west;
            if (chained) {
                if (shapes!=1) return null;
                // After the swap the two links are exactly the opposite row,
                // even if only a subset of the four edges was observed.
                return actor==ne ? new(true,true,tank,actor==west?east:west) : new(actor==east,false,healer,ne);
            }

            if (Array.IndexOf(roster,water[0])<0 || Array.IndexOf(roster,water[1])<0 ||
                Chained(water[0])==Chained(water[1])) return unknown;
            var (tower,bait)=Chained(water[0])?(water[0],water[1]):(water[1],water[0]);
            // The free healer starts NW, free tank NE. Only the column
            // containing the free Water can swap, and only if both Waters
            // would otherwise stack in the same row.
            bool baitNorth=bait!=roster[freeEast] && bait!=roster[freeWest];
            bool baitEast=bait==roster[freeEast] || bait==roster[0] || bait==roster[1];
            if (baitEast!=right) return new(right,false);
            if (shapes!=1 && tower!=healer) return unknown;
            bool towerNorth=tower==healer || tower==ne;
            return new(right,baitNorth==towerNorth);
        }

        long? pathDue, spreadDue, wingDue, regroupDue;
        bool towerHit, pathHit, spiritHit, waterHit, wingHit, dance, regroup;
        int wing;
        void Wings(long t,uint id)
        {
            wing|=id==40227?1:2;
            wingDue??=t+5000;
            pathHit=true;
        }
        internal void Cast(long t,uint id)
        {
            switch (id) {
                case 40187: pathDue??=t+8850; break;
                case 40288: spreadDue??=t+3400; pathDue??=t+850; break;
                case 40227 or 40228: Wings(t,id); break;
                case 40283: spiritHit=true; regroupDue??=t+8600; break;
            }
        }
        internal void Hit(long t,uint id)
        {
            switch (id) {
                case 40187: pathDue??=t+850; break;
                case 40213: towerHit=true; pathDue??=t+850; break;
                case 40190: pathHit=true; break;
                case 40288: pathHit=true; spreadDue??=t+400; break;
                case 40289: spiritHit=true; break;
                case 40271: waterHit=true; wingDue??=t+150; break;
                case 40227 or 40228: wingDue??=t; Wings(t,id); wingHit=true; break;
                case 40283: dance=true; break;
                case 40284: dance=true; regroupDue??=t+3250; break;
                case 40285: regroup=true; break;
            }
        }

        const float FateMin=9.5f;
        // Test the whole straight leg, not just its ends. If already short,
        // keep an escape that increases separation all the way to safety.
        static bool ClearLeg(Vector2 from,Vector2 to,Vector2 other)
        {
            var step=to-from;
            var offset=from-other;
            float approach=-Vector2.Dot(offset,step);
            if (approach<=0) return Vector2.DistanceSquared(to,other)>=FateMin*FateMin;
            float u=MathF.Min(1,approach/step.LengthSquared());
            return (offset+step*u).LengthSquared()>=FateMin*FateMin;
        }
        Cue Guard(long t,Vector2 here,Cue cue)
        {
            if (fateLost || fateEnd is not long end || t>=end || plan is not { Chained:true } p || cue.To is not Vector2 to) return cue;
            if (PlayerAt(p.AcrossA) is not Vector2 a || PlayerAt(p.AcrossB) is not Vector2 b)
                return cue.MarkOnly("CHECK CHAINS");
            // Only a live minimum on this leg matters. Neither the next
            // spread nor a guessed maximum changes this assignment.
            bool close=MathF.Min(Vector2.DistanceSquared(here,a),Vector2.DistanceSquared(here,b))<FateMin*FateMin;
            if (!ClearLeg(here,to,a) || !ClearLeg(here,to,b))
                return cue.MarkOnly(close?"CHAIN · APART":"CHECK CHAINS");
            return close ? cue with { Text="CHAIN · APART",KeepMoving=true } : cue;
        }

        Vector2 Lineup(Dps slot)
        {
            bool inner=slot is Dps.R2 or Dps.M1;
            var p=practice ? (inner?new Vector2(5,25.5f):new Vector2(11.3f,21.2f))/2.358f :
                inner?new Vector2(4.95f,6.15f):new Vector2(6.15f,4.95f);
            if (slot is Dps.R1 or Dps.R2) p.X=-p.X;
            return Centre+p;
        }
        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,Vector2 here)
        {
            if (t<start || t>=start+37500) return null;
            long regroupAt=regroupDue??start+30900;
            if (regroup || t>=regroupAt+400) return null; // hand off to the configured Morn regroup
            // The first 110s arrive at +5806 in the live sequence. Don't
            // flash CHECK between the lineup clock and those callbacks.
            if (chain[0]==0 && !badWater && t<start+5900 && pathDue==null && !pathHit && !spiritHit && !dance)
                return new(slot is Dps.R1 or Dps.R2?"LINE UP · SW":"LINE UP · SE",Lineup(slot),Due:start+5800);
            if (dirty || actor!=me || role!=slot || !seats.AsSpan().SequenceEqual(roster)) {
                actor=me; role=slot;
                seats.CopyTo(roster,0);
                plan=Solve();
                dirty=false;
            }
            long cleave=wingDue??start+24200;
            if (dance || waterHit && wingHit || t>=cleave+350) {
                dance=true;
                if (plan?.North is not bool top) return new("CHECK · STAY N/S");
                return Guard(t,here,new("STAY CLEAR",new(100,top?93.5f:106.5f),Due:regroupAt));
            }
            if (plan is not Plan p) return new("CHECK CHAINS");
            bool north=p.North==true;
            float xSign=p.East?1:-1, zSign=north?-1:1;
            var stack=Centre+new Vector2(wing==1?7.07f:-7.07f,zSign*7.07f);
            long soak=start+(practice?16100:16136);
            long cones=pathDue??start+(practice?16950:16984), spread=spreadDue??start+19500;
            // Neither the tower hit nor the Spirit cast locks the cones.
            // Likewise the wing telegraph precedes the Spirit leap by ~300ms.
            if (!spiritHit && !waterHit && !wingHit && t<spread+250) {
                var spot=p.Chained?Centre+new Vector2(xSign*7.3f,zSign*8):p.East?Centre:new Vector2(92,100);
                if (pathHit || t>=cones+250) {
                    pathHit=true;
                    Vector2? later=wing is 1 or 2 && p.North!=null ? stack : null;
                    return Guard(t,here,new("SPIRIT · SPREAD",spot,later,"STACK 4",spread,Rapid:true));
                }
                if (p.Chained) {
                    var tower=Centre+new Vector2(practice?xSign*2.2f:0,zSign*8);
                    if (fateEnd==null && t<start+12800)
                        return new(north?"CHAIN · N TOWER":"CHAIN · S TOWER",tower,spot,"SPREAD",start+12800,
                            Timer:Deadline.Move,PreviewAt:cones);
                    bool path=towerHit || t>=soak;
                    string text=path?(north?"PATH · N":"PATH · S"):(north?"SOAK · N":"SOAK · S");
                    return Guard(t,here,new(text,tower,spot,"SPREAD",path?cones:soak,PreviewAt:cones));
                }
                if (p.North==null) return new("CHECK WATER");
                var bait=Centre+(practice?new Vector2(xSign*14.6f,zSign*6.7f)/2.358f:new Vector2(xSign*3,zSign*1.3f));
                return new(north?(p.East?"BAIT · NE":"BAIT · NW"):(p.East?"BAIT · SE":"BAIT · SW"),
                    bait,spot,"SPREAD",cones,Arrival:.25f);
            }
            spiritHit=true;
            if (wing is not (1 or 2)) return new("CHECK WING");
            if (p.North==null) return new("CHECK WATER");
            return Guard(t,here,new(north?"STACK 4 · N":"STACK 4 · S",stack,Due:cleave));
        }
    }

    // Early Pop. The north end of the purple diagonal is the Eruption / Unholy
    // corner; its south end is the Water / launch corner. Reds keep true E/W.
    internal sealed class Crystals(long start,bool practice)
    {
        [Flags] enum Mark : byte
        {
            ClawIce=1, Aero=2, Ice=4, Eruption=8, Darkness=16, Water=32,
            Red=ClawIce|Aero, Blue=Ice|Eruption|Darkness|Water
        }
        readonly Dictionary<uint,Mark> marks=new(8);
        internal CtRole Role { get; private set; }
        int north, spentHeads;
        long? firstDue, secondDue, fire, caught, aimed;
        Vector2 launch;
        bool first, second, water, unholy, rimDone, northStep;
        long WaterAt => start+22900;
        long FireAt => start+24900;
        long StackAt => start+(practice ? 27800 : 27900);
        long FirstAt => firstDue ?? start+(practice ? 22000 : 21950);
        long SecondAt => secondDue ?? start+(practice ? 27500 : 27450);

        internal void Status(long t,uint who,uint id,float remaining)
        {
            if (who==0 || t<start || !(remaining>0)) return;
            // In a partial replay the short and long claws still expire at +28
            // and +51. A late 14s *remaining* claw is not necessarily red Ice.
            var mark=id switch {
                3263=>(t-start+remaining*1000) switch { <33000=>Mark.ClawIce, >42000=>Mark.Aero, _=>Mark.Red },
                3264=>Mark.Blue, 2462=>Mark.ClawIce|Mark.Ice, 2463=>Mark.Aero,
                2454=>Mark.Darkness, 2460=>Mark.Eruption, 2461=>Mark.Water, _=>(Mark)0
            };
            if (mark==0) return;
            if (marks.TryGetValue(who,out var old)) {
                mark&=old;
                if (old==mark) return;
            }
            marks[who]=mark;
            Role=CtRole.Unknown;
        }
        internal CtRole Blue(uint who) => marks.GetValueOrDefault(who) switch {
            Mark.Ice=>CtRole.Ice, Mark.Eruption=>CtRole.Eruption, Mark.Darkness=>CtRole.Darkness,
            Mark.Water=>CtRole.Water, _=>CtRole.Unknown
        };
        internal CtRole Resolve(Dps slot,uint me,uint[] seats) =>
            Role==CtRole.Unknown ? Role=Assign(slot,me,seats) : Role;
        CtRole Assign(Dps slot,uint me,uint[] seats)
        {
            var mine=marks.GetValueOrDefault(me);
            if (mine is not (Mark.ClawIce or Mark.Aero)) return Blue(me);
            int local=Seat(slot);
            if (local<0) return CtRole.Unknown;
            uint partner=0;
            foreach (var (who,mark) in marks) {
                if (who==me || mark!=mine) continue;
                if (partner!=0) return CtRole.Unknown;
                partner=who;
            }
            // H2 H1 T2 T1 all outrank every DPS, then M1 M2 R1 R2.
            // R2 is east even if the other red's callbacks were lost.
            bool west=false;
            if (slot!=Dps.R2) {
                if (partner==0) return CtRole.Unknown;
                int other=Array.IndexOf(seats,partner);
                if (other>=0) {
                    if (other==local || other!=Array.LastIndexOf(seats,partner)) return CtRole.Unknown;
                    west=local<other;
                } else {
                    bool earlier=false,later=false;
                    for (int i=0;i<8;i++) if (seats[i]==0) {
                        earlier|=i<local;
                        later|=i>local;
                    }
                    if (earlier==later) return CtRole.Unknown;
                    west=later;
                }
            }
            return mine==Mark.Aero ? (west ? CtRole.AeroWest : CtRole.AeroEast)
                                   : (west ? CtRole.IceWest : CtRole.IceEast);
        }

        // Either end fixes the axis. The untethered pair is its complement.
        static int Axis(Vector2 pos)
        {
            var d=pos-Centre;
            return MathF.Abs(d.X) is >=6 and <=12 && MathF.Abs(d.Y) is >=4 and <=10
                ? (d.X*d.Y<0 ? 1 : -1) : 0;
        }
        void Observe(int axis)
        {
            if (axis!=0) north=north==0 || north==axis ? axis : 2;
        }
        internal void Slow(long t,Vector2 pos)
        {
            if (t>=start && t<start+25000) Observe(Axis(pos));
        }
        internal void Map(long t,uint index,ushort a,ushort b)
        {
            if (index is <0x22 or >0x27) return;
            int axis=index switch { 0x23 or 0x26=>1, 0x24 or 0x27=>-1, _=>0 };
            long age=t-start;
            if (a==0x40 && b==0x80) {
                if (age is >=20100 and <21800) Observe(-axis);
                if (age is >=22100 and <23800) Observe(axis);
            } else if (a==0x100 && b==0x200) Glass(t+1600,axis,false);
        }
        void Glass(long due,int axis,bool hit)
        {
            // Bucket by snapshot, not by callback count: each pair has two
            // actors, duplicate cast sources and sometimes just one hit.
            switch (due-start) {
                case >=20900 and <23200:
                    firstDue??=due;
                    first|=hit;
                    break;
                case >=26400 and <28700:
                    Observe(-axis);
                    secondDue??=due;
                    second|=hit;
                    break;
                case >=31400 and <33700:
                    Observe(axis);
                    break;
            }
        }
        internal void Cast(long t,uint id,Vector2? pos)
        {
            if (id==40299) Glass(t+1500,pos is Vector2 p ? Axis(p) : 0,false);
        }
        static int HeadBit(int side) => side<0 ? 1 : 2;
        internal void Hit(long t,uint id,Vector2? pos,bool mine)
        {
            if (t<start) return;
            switch (id) {
                case 40299: Glass(t,pos is Vector2 p ? Axis(p) : 0,true); break;
                case 40271: water=true; break;
                case 40274 or 40279 or 40280: fire??=t; break;
                case 40277: unholy=true; break;
                case 40241 or 40244:
                    if (mine && id==40241) caught??=t;
                    // In practice the shrinking/despawning actor remains visible
                    // for several seconds after its second Longing.
                    if (pos is Vector2 head && head.Y>=106 && MathF.Abs(head.X-100)>.2f &&
                        (id==40244 || t>=start+27000)) spentHeads|=HeadBit(head.X<100 ? -1 : 1);
                    break;
            }
        }

        static Vector2 Wind(int side) => new(100+side*9.6f,116.68f);
        Vector2 Stack => new(100+north*13,87);
        Cue StackCue() => new("STACK · UNHOLY",Stack,Due:StackAt);
        bool Stacked(long t) => unholy || t>=StackAt+300;
        bool PastSecond(long t) => second || t>=SecondAt+180 || unholy;
        bool Fired(long t) => fire.HasValue || t>=FireAt+150 || second || unholy;

        bool Aim(long t,Vector2 here,out bool escape)
        {
            escape=false;
            // Pick the live, living wind on our side, not the nearest player or
            // a fixed dot. Two overlapping winds invalidate the push entirely.
            var expected=Wind(-north);
            Vector2? wind=null,other=null;
            foreach (var (who,mark) in marks) {
                if (mark!=Mark.Aero || PlayerAt(who) is not Vector2 p) continue;
                if ((100-p.X)*north>=4 && p.Y>=108 && Vector2.DistanceSquared(expected,p)<=25) {
                    if (wind!=null) return false;
                    wind=p;
                } else other=p;
            }
            if (wind is not Vector2 origin) return false;
            // Stay inside the 3y Blizzard donut. The non-Ice pair stands just
            // ahead of Ice on the very same knockback line.
            var point=origin+Vector2.Normalize(Stack-origin)*(Role==CtRole.Ice ? 2.4f : 4f);
            bool keep=aimed.HasValue && Vector2.DistanceSquared(launch,point)<=.01f;
            if (other is Vector2 blocker) {
                if (Vector2.DistanceSquared(blocker,point)<=225) return false;
                // The live line can clear the other wind while our old
                // launch or the player's actual HOLD position no longer does.
                if (keep && Vector2.DistanceSquared(launch,blocker)<=225) keep=false;
                escape=Vector2.DistanceSquared(here,blocker)<=225;
            }
            if (!keep) launch=point;
            aimed=t;
            return true;
        }
        Cue? BlueMove(long t,Vector2 here,Vector2? northHead)
        {
            if (Stacked(t)) return null;
            if (Role==CtRole.Eruption) {
                if (Fired(t)) return StackCue();
                // Fit the entire retained HOLD between the north glass, wall
                // and first Longing (even the early drops near Z=97).
                const float hold=.45f, blast=12+hold;
                var point=new Vector2(100+north*11.65f,84.4f);
                // After the glass, an approaching head leaves room to step
                // farther north for an early catch at Z=96. Don't chase the
                // actor back south or undo the step on a missed sample.
                if (!northStep && (first || water || t>=FirstAt+150) && northHead is Vector2 p &&
                    (p.X-100)*north>=6 && Vector2.DistanceSquared(point,p)<=blast*blast) northStep=true;
                if (northStep) point=new(100+north*10.25f,83.45f);
                return new("ERUPTION · NORTH",point,Stack,"STACK",FireAt,Arrival:hold-HoldSlack);
            }
            if (!water && !Fired(t) && t<WaterAt+150)
                return new("STACK · WATER",new(100-north*12,115),Due:WaterAt);
            // Do not follow the Aero carrier south after the snapshot. Keep a
            // recent launch sample through impact, never pull a flying player back.
            long snapshot=fire ?? FireAt;
            bool escape=false;
            if (!Fired(t) && t<FireAt) {
                if (!Aim(t,here,out escape)) {
                    aimed=null;
                    return new("CHECK · AERO");
                }
            } else if (here.Y<108 || t>=snapshot+650 || second) return StackCue();
            else if (aimed is not long sample || snapshot-sample>350) return new("CHECK · AERO PUSH");
            return new("AERO · UNTIL PUSH",launch,Stack,"STACK",snapshot,KeepMoving:escape,Arrival:.18f,Rapid:true);
        }

        Cue? RedIce(long t,int side,Vector2 here,Vector2? head,bool clean)
        {
            var intercept=new Vector2(100+side*13,100);
            if (!Fired(t)) return new(clean ? "CAUGHT · WAIT FOR ICE" : "ICE · LET HEAD COME",intercept,Due:FireAt);
            if (!clean) {
                if (t<start+26000 && head is Vector2 p && (p.X-100)*side>=9 && p.Y is >=96 and <=101)
                    return new("ICE · CATCH HEAD",intercept);
                return new("CHECK · WYRMCLAW");
            }
            if (north is not (-1 or 1)) return new("CHECK · PURPLE GLASS");
            if (side==north) return Stacked(t) ? null : StackCue();
            // Leave over .6y on both sides of the lane: wall at 20,
            // neutral Maelstrom at (±9.53,-5.5) with a 12y radius.
            if (!PastSecond(t)) return new("ICE · WIDE FOR GLASS",new(100+side*19.2f,102.6f),
                new(100+side*19,96.5f),"NORTH",SecondAt);
            // The direct chord to the middle of north clips the second pop.
            // First step north along the wall, never back south into the head.
            if (here.Y<=98.8f) rimDone=true;
            if (!rimDone) return t<start+29800 ? new Cue("ICE · NORTH ON RIM",new(100+side*19,96.5f),Rapid:true)
                                               : new Cue("CHECK · NORTH RIM");
            return Stacked(t) ? null : new Cue("HOLD · NORTH RIM",Due:StackAt);
        }

        Cue? RedAero(long t,int side,Vector2 here,Vector2? head,Vector2? opposite,bool clean)
        {
            if (!first && !water && !Fired(t) && t<FirstAt+150)
                return new("AERO · SOUTH WIDE",new(100+side*12,115),Wind(side),"AERO",FirstAt);
            if (!Fired(t)) return new(north is not (-1 or 1) ? "AERO · CHECK PURPLE GLASS" :
                side==north ? "AERO · SOLO" : "AERO · WATER STACK",Wind(side),Due:FireAt,Arrival:.2f);
            bool otherLive=(spentHeads&HeadBit(-side))==0 && opposite!=null;
            if (clean) {
                if (t>=start+30300) return otherLive ? new Cue("CHECK · OTHER HEAD") : null;
                return new("CAUGHT · SOUTH YOUR SIDE",new(100+side*6.65f,116.8f),Due:start+30300);
            }
            if ((spentHeads&HeadBit(side))!=0 || t>=start+30900) return new("CHECK · WYRMCLAW");
            if (!PastSecond(t)) return new("AERO · DODGE GLASS",new(100+side*7.1f,118),Due:SecondAt,Rapid:true);
            if (head is not Vector2 p || p.Y is <106 or >113.5f || (p.X-100)*side is <.5f or >14 ||
                here.Y<108 || (here.X-100)*side<.5f) return new("CHECK · SOUTH HEAD");
            // Intercept the arc, not the lagging actor. The solo Aero has the
            // shorter approach window; meet its head a little farther out.
            if (north is not (-1 or 1)) return new("CHECK · PURPLE GLASS");
            var meet=side==north ? new Vector2(100+side*7.1f,110.2f) : new Vector2(100+side*6.5f,110.25f);
            var cue=new Cue("AERO · CATCH HEAD",meet,Due:start+30300,Arrival:.25f,Rapid:true);
            return otherLive && opposite is Vector2 other && Vector2.DistanceSquared(meet,other)<=144
                ? cue.MarkOnly("CHECK OTHER HEAD") : cue;
        }

        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,Vector2 here,Vector2? westHead,Vector2? eastHead,bool clean)
        {
            Resolve(slot,me,seats);
            // A late seek can still recover the shared wave exit and save
            // even when the individual spells and glass actors are gone.
            if (t>=start+30900 || Stacked(t) && Blue(me)!=CtRole.Unknown) return null;
            if (Role==CtRole.Unknown) return new(t<start+11100 ? "HOLD · DEBUFFS" : "CHECK · CT DEBUFFS");
            int side=Role is CtRole.IceWest or CtRole.AeroWest ? -1 : 1;
            var head=side<0 ? westHead : eastHead;
            // The effect leads real claw loss by ~0.6s. Beyond that short
            // bridge trust actual status loss, never a stale hit or actor despawn.
            clean|=caught is long hit && t-hit is >=0 and <=1100;
            if (Role is CtRole.IceWest or CtRole.IceEast) return RedIce(t,side,here,head,clean);
            if (Role is CtRole.AeroWest or CtRole.AeroEast)
                return RedAero(t,side,here,head,side<0 ? eastHead : westHead,clean);
            if (north is not (-1 or 1)) return new(north==0 && t<start+14500 ? "HOLD · PURPLE GLASS" : "CHECK · PURPLE GLASS");
            return BlueMove(t,here,north<0 ? westHead : eastHead);
        }
    }

    internal sealed class Tides(long start,bool practice)
    {
        // Signed coordinate toward Shiva: [10,20], [0,10], [-10,0], [-20,-10].
        // A new strip's cast proves the previous one hit. A deadline alone never does.
        struct Wave
        {
            int sign,quality;
            internal int Passed;
            internal long Due;
            internal bool Conflict;
            internal readonly int Side => Conflict?0:sign;

            internal void Observe(int side,int source,int passed,long due)
            {
                if (side!=0 && source>=quality) {
                    if (source>quality) { sign=side; quality=source; Conflict=false; }
                    else if (sign!=side) Conflict=true;
                }
                if (passed>Passed || Due==0) { Passed=passed; Due=due; }
            }

            internal readonly bool Behind(float offset) => Passed==4 || Passed>0 && offset*Side>20.5f-10*Passed;
            // Leave an active strip on either side, but never cross it
            // from safety or end the leg inside it.
            internal readonly bool Allows(float from,float to)
            {
                if (Passed==4) return true;
                if (Side==0) return false;
                float edge=20-10*Passed;
                return Behind(to) ? from*Side>=edge-10 : from*Side<=edge && to*Side<edge-10.5f;
            }

            // A diagonal that clears within one strip width needs no bend.
            // Cutting earlier on the outside lane can run into the E/W pool.
            internal readonly Vector2? Exit(Vector2 here,Vector2 to,bool vertical)
            {
                float from=vertical?here.Y:here.X, end=vertical?to.Y:to.X;
                if (Passed is 0 or 4 || !Behind(end-100) || Behind(from-100)) return null;
                float across=vertical?here.X:here.Y, delta=(vertical?to.X:to.Y)-across;
                const float slope=5f/8;
                if (MathF.Abs(delta)<=slope*MathF.Abs(end-from)) return null;
                float exit=100+Side*(20.55f-10*Passed);
                float depth=MathF.Abs(exit-from);
                float drift=delta*depth/(end-from);
                if (depth*depth+drift*drift<=10.55f*10.55f) return null;
                // For longer diagonals, clear the lip first at 5:8 or steeper.
                float along=across+MathF.CopySign(slope*depth,delta);
                return vertical?new(along,exit):new(exit,along);
            }
        }

        Wave ew,ns;
        long lastGlass;
        bool glassHit;
        internal const float CandyRadius=1;
        int exitLane;
        float? escapeX;
        Vector2? orphan,assignedCandy;
        (Vector2 Spot,Vector2 Goal,long At,long Due,bool BeforeWave)? heldCandy;
        internal bool Taking { get; private set; }
        internal long SaveAt { get; set; }=start+43800;
        internal bool Decision(long t) => glassHit || t>=SaveAt-11500;
        (Vector2 Goal,Vector2 Via)? detour;
        internal int Corner => (ew.Side,ns.Side) switch {
            (1,-1)=>1, (1,1)=>3, (-1,1)=>5, (-1,-1)=>7, _=>-1
        };
        internal void Orphan(Vector2? pool) => orphan=pool;
        internal void Cast(long t,uint id,Vector2? pos,float? rotation) => Observe(t,id,pos,rotation,false);
        internal void Hit(long t,uint id,Vector2? pos) => Observe(t,id,pos,null,true);

        void Observe(long t,uint id,Vector2? pos,float? rotation,bool hit)
        {
            long age=t-start;
            if (id==40299) {
                if (hit && age is >=31500 and <=34000) glassHit=true;
                else if (!hit && age is >=30000 and <=32500 && lastGlass==0) lastGlass=t+1500;
                return;
            }
            if (id is not (40251 or 40252 or 40253)) return;
            // Helpers can still be standing at a dragon pool, the previous
            // origin, or the shared center. Identify the *event* by its slot
            // on the CT clock, not by incrementing a callback count.
            int interval=practice?2000:2060;
            long first=28300+(id==40253?3100:0)+(hit?(id==40253?2000:3000):0);
            bool vertical=age-first> (id==40253?5250:3200);
            long delta=age-first-(vertical?6400:0);
            int step=id==40253?1+(int)MathF.Round((float)delta/interval):0;
            if ((id==40253 && step is <1 or >3) || Math.Abs(delta-Math.Max(0,step-1)*interval)>900) return;
            ref var wave=ref (vertical?ref ns:ref ew);
            int side=0,quality=hit && id!=40251?1:3;
            if (pos is Vector2 point && step!=2) {
                var p=point-Centre;
                float along=vertical?p.Y:p.X,across=vertical?p.X:p.Y;
                if (MathF.Abs(across)<1 && MathF.Abs(MathF.Abs(along)-(step==0?20:10))<1)
                    side=Math.Sign(along)*(step==3?-1:1);
            }
            if (side==0 && id!=40251 && rotation is float angle) {
                float travel=vertical?MathF.Cos(angle):MathF.Sin(angle);
                if (MathF.Abs(travel)>.99f) { side=-Math.Sign(travel); quality=2; }
            }
            int passed=step+(hit && id!=40251?1:0);
            long due=hit?t+(id==40251?0:practice && step==0?2100:interval):t+(step==0?3000:2000);
            wave.Observe(side,quality,passed,due);
        }

        // Fixed NA sectors. Sorting surviving puddles would silently reassign
        // everyone to the right of a consumed or missing one.
        internal static CtRole Owner(Vector2 pool)
        {
            var d=pool-Centre;
            if (d.LengthSquared() is <36 or >256) return CtRole.Unknown;
            float x=MathF.Abs(d.X);
            if (MathF.Abs(d.Y)<.414214f*x) return d.X<0?CtRole.Eruption:CtRole.Darkness;
            if (d.Y>.414214f*x && x>.414214f*d.Y) return d.X<0?CtRole.Ice:CtRole.Water;
            return CtRole.Unknown;
        }

        bool Path(long t,Vector2 here,Vector2 to)
        {
            if (!Inside(to) || !ew.Allows(here.X-100,to.X-100)) return false;
            return ns.Side!=0 ? ns.Allows(here.Y-100,to.Y-100) : t<start+36000;
        }

        static bool Blocked(Vector2 here,Vector2 to,ReadOnlySpan<Vector2> pools,Vector2? taking,out Vector2 obstacle)
        {
            var leg=to-here;
            float length=leg.LengthSquared();
            foreach (var pool in pools) {
                if (pool==taking) continue;
                var offset=pool-here;
                float dot=Vector2.Dot(offset,leg);
                if (dot<=0) continue; // already leaving this pool
                if ((offset-leg*MathF.Min(1,dot/length)).LengthSquared()<2.25f) { obstacle=pool; return true; }
            }
            obstacle=default;
            return false;
        }

        bool ClearBend(long t,Vector2 here,Vector2 via,Vector2 to,ReadOnlySpan<Vector2> pools,Vector2? taking) =>
            Path(t,here,via) && Path(t,via,to) &&
            !Blocked(here,via,pools,taking,out _) && !Blocked(via,to,pools,taking,out _);

        Cue Move(long t,Vector2 here,ReadOnlySpan<Vector2> pools,string text,Vector2 to,long due,Vector2? taking=null,bool rapid=false)
        {
            var move=new Cue(text,to,Due:due,Rapid:rapid);
            if (!Path(t,here,to) || t>ew.Due+300 && !ew.Behind(to.X-100))
                return move.MarkOnly("CHECK TIDAL LIGHT");
            bool blocked=Blocked(here,to,pools,taking,out var obstacle);
            // A shorter remaining chord is not a release. Finish a verified
            // escape until we're behind the edge, unless a pool blocks it.
            if (detour is { } old && old.Goal==to &&
                (blocked || ew.Behind(to.X-100) && !ew.Behind(here.X-100) ||
                    ns.Behind(to.Y-100) && !ns.Behind(here.Y-100)) &&
                ClearBend(t,here,old.Via,to,pools,taking)) return move.Via(old.Via);
            detour=null;
            var horizontal=ew.Exit(here,to,false);
            var exit=horizontal??ns.Exit(here,to,true);
            if (!blocked && exit==null) return move;
            if (exit is Vector2 step && ClearBend(t,here,step,to,pools,taking)) {
                detour=(to,step);
                return move.Via(step);
            }
            // An obstruction of the diagonal exit may leave a perpendicular
            // exit free. Never use the direct chord to bypass a blocked bend.
            if (exit!=null) {
                var lip=horizontal!=null ? new Vector2(to.X,here.Y) : new Vector2(here.X,to.Y);
                if (ClearBend(t,here,lip,to,pools,taking)) {
                    detour=(to,lip);
                    return move.Via(lip);
                }
                if (!blocked) return move.MarkOnly("CHECK TIDAL LIGHT");
            }
            var normal=Vector2.Normalize(new Vector2(here.Y-to.Y,to.X-here.X))*2.5f;
            if (Vector2.Dot(normal,obstacle-here)>0) normal=-normal;
            for (int i=0;i<2;i++,normal=-normal) {
                var via=obstacle+normal;
                if (!ClearBend(t,here,via,to,pools,taking)) continue;
                detour=(to,via);
                return move.Via(via);
            }
            // Clear the E/W strip before passing the pool.
            var corner=new Vector2(to.X,here.Y);
            if (horizontal==null && ClearBend(t,here,corner,to,pools,taking)) {
                detour=(to,corner);
                return move.Via(corner);
            }
            // Never point at a pickup while its approach is blocked.
            return move.MarkOnly("AVOID POOL");
        }

        bool Clear(Vector2 p) => ew.Behind(p.X-100) && ns.Behind(p.Y-100);
        internal bool ClearReturn(Vector2 from,Vector2 save,ReadOnlySpan<Vector2> pools) =>
            Clear(from) && Clear(save) && !Blocked(from,save,pools,null,out _);

        static bool AtCandy(Vector2 here,Vector2 pool,Vector2 goal) =>
            Vector2.DistanceSquared(here,goal)<=.8f*.8f && Vector2.DistanceSquared(here,pool)<=CandyRadius*CandyRadius;

        Cue Pickup(long t,Vector2 here,Vector2 pool,Cue route,bool spare=false)
        {
            if (route.To is not Vector2 goal || route.MarkerOnly) return route;
            if (!spare) assignedCandy=pool;
            Taking=true;
            // A southern pickup can be offset to the cleared lip. Don't
            // grant HOLD on the dangerous side of that same beacon.
            bool hold=route.Bend==null && AtCandy(here,pool,goal) && (route.Timer==Deadline.Move || Path(t,here,here));
            if (hold && !spare) heldCandy=(pool,goal,t,route.Due,route.Timer==Deadline.Move);
            string action=hold?"HOLD ON CANDY":Owner(pool) switch {
                CtRole.Eruption=>spare?"EAT CANDY · SPARE W":"EAT CANDY · W",
                CtRole.Darkness=>spare?"EAT CANDY · SPARE E":"EAT CANDY · E",
                CtRole.Ice=>spare?"EAT CANDY · SPARE SW":"EAT CANDY · SW",
                _=>spare?"EAT CANDY · SPARE SE":"EAT CANDY · SE"
            };
            return route with { Text=action,KeepMoving=!hold,Arrival=.8f,Candy=pool };
        }

        internal Cue? Read(long t,CtRole role,Vector2 here,bool clean,ReadOnlySpan<Vector2> pools,Vector2? rewind)
        {
            var previous=heldCandy;
            heldCandy=null;
            Taking=false;
            bool aero=role is CtRole.AeroWest or CtRole.AeroEast;
            bool red=aero || role is CtRole.IceWest or CtRole.IceEast;
            bool south=role is CtRole.Ice or CtRole.Water;
            int x=ew.Side,y=ns.Side;
            if (ew.Conflict || ns.Conflict) return new("CHECK TIDAL LIGHT");
            if (role==CtRole.Unknown && (ns.Passed<2 || ew.Passed<2)) return new("CHECK · CT DEBUFFS");
            if (x==0) {
                if (t>=start+29000) return new("CHECK E/W WAVE");
                return new("TIDAL · STAGE",new(100,aero?116.8f:83.2f));
            }
            if (y!=0 && ns.Passed<2 && t>ns.Due+300) return new("CHECK N/S WAVE");
            int side=role is CtRole.Ice or CtRole.Eruption?-1:1;
            bool far=!red && !clean && side!=x;
            // The last pair fires together. If both hit callbacks drop, the
            // second E/W hit is later than either glass, never the first.
            bool glass=glassHit || ew.Passed>=2 && (lastGlass==0 || t>lastGlass+150);
            if (!glass || ew.Passed<(far?1:2)) {
                var wait=new Vector2(100-x*(far?7.2f:1.8f),aero?116.8f:far?81.9f:83.2f);
                long due=far && !glass?(lastGlass==0?start+32450:lastGlass):ew.Due;
                return Move(t,here,pools,far?"FAR · WAIT FOR MAELSTROM":"TIDAL · DODGE E/W",wait,due,rapid:!far);
            }

            bool missing=!red && !clean && role!=CtRole.Unknown;
            if (missing) {
                Vector2? target=null;
                bool ambiguous=false;
                foreach (var pool in pools) {
                    if (Owner(pool)!=role) {
                        if (previous!=null && Vector2.DistanceSquared(here,pool)<2.25f) previous=null;
                        continue;
                    }
                    if (target!=null) { ambiguous=true; break; }
                    target=pool;
                }
                // The object can vanish a fraction before Wyrmfang. Bridge
                // only a stationary, safe hold, never point at a missing pool.
                if (target==null && previous is { } held && Owner(held.Spot)==role && t<held.Due && t<SaveAt &&
                    t-held.At is >=0 and <=650 && AtCandy(here,held.Spot,held.Goal) &&
                    (t<=ew.Due+300 || ew.Behind(here.X-100)) &&
                    (Path(t,here,here) || held.BeforeWave && ew.Passed==3 && ns.Allows(here.Y-100,here.Y-100))) {
                    heldCandy=held;
                    Taking=true;
                    return new("HOLD ON CANDY",Due:held.Due);
                }
                // The current pickup is independent of the later Return leg.
                if (!ambiguous && target is Vector2 spot && (ns.Passed<2 || Clear(spot))) {
                    exitLane=0;
                    escapeX=null;
                    // Far south runs outside the *other* blue's E/W pool,
                    // cutting back only after the third strip has fired.
                    if (far && south && ew.Passed<3) {
                        if (ew.Passed==2 && (here.X-100)*x> -5)
                            return Move(t,here,pools,"WAIT INSIDE · WAVE",new(100+x*1.5f,104),ew.Due,rapid:true);
                        return Move(t,here,pools,"FAR · RUN OUTSIDE",new(100-x*15.2f,100),ew.Due,rapid:true);
                    }
                    if (south && (ew.Passed<4 && (spot.X-100)*x<=-9.5f || ns.Passed==0 && y==1 && spot.Y>=109.5f)) {
                        var lip=new Vector2(Math.Clamp(spot.X,91.5f,108.5f),108.5f);
                        return Move(t,here,pools,"DODGE · WAIT FOR WAVE",lip,ew.Passed<4?ew.Due:ns.Due,spot,rapid:true);
                    }
                    // Between strips three and four, finish a pickup already
                    // underfoot. Step inside for the final second of the cast.
                    float depth=(spot.X-100)*x;
                    if (far && !south && ew.Passed==3 && depth< -9.5f) {
                        var lip=new Vector2(100-8.5f*x,spot.Y);
                        long leave=ew.Due-1000;
                        if (t<leave && Vector2.DistanceSquared(here,spot)<=.8f*.8f &&
                            ns.Allows(here.Y-100,spot.Y-100) && !Blocked(here,spot,pools,spot,out _))
                            return Pickup(t,here,spot,new("",spot,Due:leave,Timer:Deadline.Move));
                        return Move(t,here,pools,"STEP IN · WAIT FOR WAVE",lip,ew.Due,spot,rapid:true);
                    }
                    // A southern beacon can straddle strip two. Aim inside
                    // both the pickup disc and the cleared side of the wave.
                    var collect=spot;
                    if (south && y==1 && ns.Passed==1 && !ns.Behind(spot.Y-100)) {
                        float limit=spot.Y+CandyRadius;
                        if (!ns.Behind(limit-100)) {
                            if (Path(t,here,here)) return new("HOLD · WAIT FOR WAVE",Due:ns.Due);
                            return Move(t,here,pools,"DODGE · WAIT FOR WAVE",new(spot.X,111.5f),ns.Due,spot,rapid:true);
                        }
                        collect.Y=Math.Min(110.55f,(110.5f+limit)*.5f);
                    }
                    return Pickup(t,here,spot,Move(t,here,pools,"",collect,SaveAt,spot));
                }
                if (!ambiguous && pools.Length==1 && pools[0]==orphan && Owner(pools[0])!=CtRole.Unknown &&
                    Corner>=0 && Clear(here) && Clear(pools[0]))
                    return Pickup(t,here,pools[0],new("",pools[0],Due:SaveAt,Timer:Deadline.Move),true);
                if (ew.Passed<2) return new("CHECK POOL · WATCH WAVE");
            }
            bool warning=red && !clean && t>=start+31500;
            if (ew.Passed==2 && (here.X-100)*x < -10 && t<=ew.Due+300)
                return new("HOLD · WAIT FOR WAVE",Due:ew.Due);
            if (ns.Passed>=2) {
                if (rewind is not Vector2 save || Corner<0 || !Clear(save)) return new("CHECK RETURN");
                return Move(t,here,pools,warning?"RETURN · CHECK CLAW":"RETURN · SNAPSHOT",save,SaveAt);
            }
            // Red Ice leaves north, Aero south. A blue's exit depends on the
            // actual collection point, not which half their puddle nominally
            // belongs to. Keep the lane when they cross a strip boundary.
            if (exitLane==0) exitLane=red?(aero?1:-1):here.Y>100?1:-1;
            float lane=exitLane*(y==0?6.5f:y!=exitLane?1.8f:ns.Passed==0?7.8f:11.8f);
            float column=100+x*(exitLane==1?3.8f:6.5f);
            if (y==exitLane && ns.Passed==1) {
                // Lock the escape column on this hit, not on every footstep.
                if (escapeX==null || Blocked(here,new(escapeX.Value,100+lane),pools,null,out _))
                    escapeX=Math.Clamp(here.X,92,108);
                column=escapeX.Value;
            }
            // Wyrmfang can clear just before the consumed beacon despawns.
            // Only the assigned southern pickup underfoot is behind us.
            Vector2? spent=clean && south && ns.Passed==1 && y==exitLane && assignedCandy is Vector2 pickupAt &&
                Vector2.DistanceSquared(here,pickupAt)<2.25f ? pickupAt : null;
            return Move(t,here,pools,warning?"DODGE · CHECK CLAW":"TIDAL · DODGE N/S",new(column,100+lane),
                y==0?ew.Due:ns.Due,spent,rapid:true);
        }
    }

    internal sealed class CrystalRoute(long start,bool practice)
    {
        internal readonly Crystals Early=new(start,practice);
        internal readonly Tides Waves=new(start,practice);
        readonly Vector2[] pools=new Vector2[4];
        int count;
        Vector2? westHead,eastHead;
        uint mark;
        bool observedMark,clean,handedOff,saved,spirit,stun,awake,waitingSave,timed;
        (string Step,string Hint,bool Tight,string Label) caption;
        long? spreadDue;

        internal void Cast(long t,uint id,Vector2? pos,float? rotation)
        {
            if (id==40299) Early.Cast(t,id,pos);
            if (id is 40251 or 40252 or 40253 or 40299) Waves.Cast(t,id,pos,rotation);
            // 40289 lands 3.357s after this cast, not on the visual hit.
            if (id==40288 && t-start is >=42000 and <46500) spreadDue??=t+3350;
        }
        internal void Hit(long t,uint id,Vector2? pos,bool mine)
        {
            if (id is 40251 or 40252 or 40253 or 40299) Waves.Hit(t,id,pos);
            if (id is 40241 or 40244 or 40271 or 40274 or 40277 or 40279 or 40280 or 40299)
                Early.Hit(t,id,pos,mine);
            if (id==40289 && t-start>=45000) spirit=true;
            if (id==40332) stun=true;
        }
        internal void Status(long t,uint who,uint id,float remaining,uint me)
        {
            if (id is 3263 or 3264 or 2454 or 2460 or 2461 or 2462 or 2463) Early.Status(t,who,id,remaining);
            if (who!=me || me==0) return;
            if (id is 3263 or 3264 && remaining>0 && t>=start)
                mark=mark==0 || mark==id?id:uint.MaxValue;
            if (id==4208 && !timed && remaining>0 && t-start+remaining*1000 is >=42800 and <=44800) {
                Waves.SaveAt=t+(long)MathF.Round(remaining*1000);
                timed=true;
            }
            if (id==2452 && t-start is >=42000 and <51000) saved=true;
            if (id==4163 && t-start>=49000) stun=true;
        }
        internal void LostStatus(long t,uint id)
        {
            if (id==mark && t-start is >=22000 and <50500) clean=true;
            if (id==4163 && t-start>=58500) awake=true;
        }
        internal void Sample(long t,IPlayerCharacter me)
        {
            westHead=eastHead=null; count=0;
            // A gain callback can precede the actor's status list. Absence is
            // only evidence of a cleanse after seeing the mark in that list.
            if (!clean && mark is 3263 or 3264) {
                if (me.HasStatus((ushort)mark)) observedMark=true;
                else if (observedMark) LostStatus(t,mark);
            }
            waitingSave=me.HasStatus(4208);
            if (stun && t-start>=59800 && !me.HasStatus(4163)) LostStatus(t,4163);
        }
        internal void Head(Vector2 p)
        {
            if (Vector2.DistanceSquared(p,Centre) is not (>=100 and <=225)) return;
            if (p.X<100) westHead=p;
            else if (p.X>100) eastHead=p;
        }
        internal void Pool(Vector2 p)
        {
            if (count<pools.Length && Inside(p)) pools[count++]=p;
        }

        // One remaining beacon is NOT necessarily free. Identify the fallen
        // owner and account for all four blue marks before considering it.
        Vector2? Spare(uint me,uint[] seats,CtRole role)
        {
            if (count!=1 || clean || mark!=3264 || Early.Blue(me)!=role) return null;
            var pool=pools[0];
            CtRole owner=Tides.Owner(pool);
            if (owner==role || owner==CtRole.Unknown) return null;
            int blues=0;
            bool orphan=false;
            foreach (uint id in seats) {
                if (id==0 || id.GetObject() is not IPlayerCharacter pc) return null;
                var assigned=Early.Blue(id);
                if (assigned!=CtRole.Unknown) blues|=1<<(int)assigned;
                if (id==me) continue;
                if (pc.IsDead) { if (assigned==owner) orphan=true; continue; }
                if (pc.HasStatus(3264)) return null;
            }
            return orphan && BitOperations.PopCount((uint)blues)==4 ? pool : null;
        }

        // Start with the NW marker facing the wall. G1 takes left, G2 right.
        // Rotate the entire pair (not just the signs) into the shared corner.
        internal static Vector2? Rewind(int corner,Dps slot,bool solo)
        {
            if (corner is not (1 or 3 or 5 or 7)) return null;
            bool one=slot is Dps.R1 or Dps.M1;
            Vector2 nw=solo ? (one?new Vector2(-20.5f,-15.4f):new Vector2(-15.4f,-20.5f))*(10f/23.74f) :
                one ? new(-9,-6.5f) : new(-6.804f,-8.853f);
            return Centre+Rotate(nw,((corner+1)&7)*MathF.PI/4);
        }
        static readonly Vector2 Fragment=new(100,84);
        const float SplitClearance=9.6f;
        internal static Vector2? Split(int corner,Dps slot)
        {
            if (corner is not (1 or 3 or 5 or 7)) return null;
            // NAUR personal profile's NE fan. Ranged far walls, melee far mid.
            Vector2 offset=slot switch {
                Dps.R1=>new(-13,-13),Dps.R2=>new(13,13),Dps.M1=>new(-7.5f,-2.5f),_=>new(3.25f,7.75f)
            };
            var point=Centre+Rotate(offset,(corner-1)*MathF.PI/4);
            // The Fragment stays true north even as the fan rotates. Keep
            // the 5y hit, the Fragment's 3.5y radius and our HOLD margin clear.
            var away=point-Fragment;
            return away.LengthSquared()<SplitClearance*SplitClearance ? Fragment+Vector2.Normalize(away)*SplitClearance : point;
        }
        internal bool Released(long t) => awake || !stun && t-start>=60500;

        Cue Caption(long t,Cue cue,bool tight=false)
        {
            // A spell can identify the assignment but never grant permission
            // to collect. Keep the original claw through the pool decision.
            if (t>=Waves.SaveAt) return cue;
            string hint=mark switch {
                3263=>"NO CANDY",
                3264 when !clean && !Waves.Taking=>Waves.Decision(t)?"CANDY NEEDED":"CANDY LATER",
                _=>""
            };
            if (hint=="" && !tight) return cue;
            if (caption.Step!=cue.Text || caption.Hint!=hint || caption.Tight!=tight) {
                string label=hint==""?cue.Text:cue.Text+" · "+hint;
                if (tight) label+=" · RETURN TIGHT";
                caption=(cue.Text,hint,tight,label);
            }
            return cue with { Text=caption.Label };
        }

        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,Vector2 here)
        {
            long age=t-start;
            if (age<10500 || spirit || stun || age>=48200) return null;
            int corner=Waves.Corner;
            // The last Tidal hit can follow the save. Do not wait for that
            // hit or move before this player's own Return was recorded.
            if (saved || spreadDue!=null && !waitingSave && age>=44300) {
                long due=spreadDue??start+47500;
                if (Split(corner,slot) is not Vector2 spot || t>due+400) return new("CHECK · SPIRIT SPREAD");
                return new("SPIRIT · SPREAD",spot,Due:due,Arrival:.8f);
            }
            if (t>=Waves.SaveAt+300) return new("CHECK · RETURN SAVE");
            if (!handedOff) {
                var first=Early.Read(t,slot,me,seats,here,westHead,eastHead,clean);
                if (first is Cue step) return Caption(t,step);
                handedOff=true;
            }
            var back=Rewind(corner,slot,practice);
            var role=Early.Resolve(slot,me,seats);
            bool cleared=clean || t>=Waves.SaveAt || mark!=3264 && Early.Blue(me)!=CtRole.Unknown;
            Waves.Orphan(Spare(me,seats,role));
            if (Waves.Read(t,role,here,cleared,pools.AsSpan(0,count),back) is not Cue route) return null;
            if (route.MarkerOnly || back is not Vector2 save || route.To is not Vector2 goal) return Caption(t,route);
            // The last diagonal can consume the entire window. Include the
            // actual bend and outstanding dodge/pickup, at 6y/s without Sprint.
            float run=route.Bend is Vector2 via ? Vector2.Distance(here,via)+Vector2.Distance(via,goal)
                                               : Vector2.Distance(here,goal);
            if (goal!=save) run+=Vector2.Distance(goal,save);
            bool tight=run>.75f && (Waves.SaveAt-t)*.006f<=run+7.5f;
            if (goal!=save || Waves.Taking) {
                // A pending pickup is not a release. Preview only a clear
                // follow-up leg, never a line through a live strip or pool.
                if (Waves.Taking && Waves.ClearReturn(goal,save,pools.AsSpan(0,count)))
                    route=route with { Later=save,After="RETURN" };
                return Caption(t,route,tight);
            }
            if (tight) route=route with { Text="RETURN · MOVE NOW",Rapid=true };
            route=route with { Later=Split(corner,slot),After="SPREAD",PreviewAt=Waves.SaveAt };
            return Caption(t,route);
        }
    }

    // P5 · Pandora. Each opener starts a new observation window. The two
    // loops have different gaps (the second has no pre-line autoattack).
    const uint Pandora=0x45AF, SeamObject=0x1EBBF7;
    Fifth? fifth;

    sealed class Fifth
    {
        internal readonly uint BossId,Opener;
        internal readonly long Start;
        internal readonly bool Solo;
        internal readonly Fulgent? Blades;
        internal readonly Paradise? Wings;
        internal readonly Polarizing? Lines;
        internal long ScanAt;
        internal long? TurnAt;
        internal (bool Left,Vector2 Spot)? Lineup;
        // A raw cast is authoritative. Poll only missing casts; the actor
        // can still be at a different (and otherwise valid) seam or facing.
        readonly Dictionary<uint,long> packets=new();
        internal bool Received(uint source,long began) =>
            packets.TryGetValue(source,out long stamp) && Math.Abs(stamp-began)<1200;

        internal Fifth(long start,uint boss,uint opener,bool solo,bool replay)
        {
            Start=start; BossId=boss; Opener=opener; Solo=solo;
            switch (opener) {
                case 40306: Blades=new(start,solo,replay); break;
                case 40319: Wings=new(start,solo); break;
                case 40316: Lines=new(start,solo); break;
            }
        }
        internal void Cast(long t,uint source,uint id,Vector2? pos,float? angle,bool packet=false)
        {
            if (packet && pos!=null && angle is float a && float.IsFinite(a)) packets[source]=t;
            if (id is 40118 or 40307 or 40310) Blades?.Cast(t,source,id,pos,angle);
            else if (id is 40233 or 40313) Wings?.Cast(t,id);
            else if (id is 40316 or 40234 or 40317 or 40318) Lines?.Cast(t,id,pos,angle);
        }
    }

    void RetireFifth()
    {
        if (fifth==null) return;
        if (fifth.Blades!=null) RetireLights();
        fifth=null;
        Controller.Hide(); ClearDisplay();
    }
    void BeginFifth(long t,uint source,uint opener)
    {
        if (fifth is { } previous && previous.BossId==source && previous.Opener==opener && t-previous.Start<1500) return;
        if (!p4Over) EndFourth();
        RetireFifth();
        if (opener==40306) BeginPattern(t);
        fifth=new(t,source,opener,Practice,replay);
        seatsAt=0;
    }
    void EndPandora(uint id)
    {
        if (!p4Over) EndFourth();
        RetireFifth();
        // Pandora's Box is a break between loops, not the end of the fight.
        if (id!=40326) finished=true;
    }
    static bool FifthOpener(uint id) => id is 40306 or 40319 or 40316;
    void CastFifth(uint source,uint id,Vector2? pos,float? angle)
    {
        bool helper=id is 40118 or 40307 or 40317 or 40318 or 40328;
        if (!helper && source.GetObject() is not IBattleNpc { BaseId:Pandora }) return;
        if (Practice && id is 40306 or 40319) betweenPulls=false;
        long t=Now();
        if (t<0 || finished) return;
        if (id is 40306 or 40310 or 40316 or 40326) MitCast(t,source,id,Pandora);
        if (id is 40326 or 40327 or 40328) {
            if (!Practice && (id!=40328 || fifth!=null)) EndPandora(id);
            return;
        }
        if (FifthOpener(id)) BeginFifth(t,source,id);
        else if (replay && fifth==null) {
            if (id==40310) BeginFifth(t-24850,source,40306);
            if (id is 40233 or 40313) BeginFifth(t-7150,source,40319);
        }
        if (fifth==null || !helper && fifth.BossId!=source) return;
        if (pos is Vector2 point && !Inside(point)) pos=null;
        fifth.Cast(t,source,id,pos,angle,packet:true);
    }
    void WingTether(uint source,uint target,uint kind)
    {
        long t=Now();
        if (t>=0 && fifth?.BossId==source) fifth.Wings?.Tether(t,target,kind);
    }
    void HitFifth(uint id,ActionEffectSet set)
    {
        long t=Now();
        if (t<0 || finished) return;
        uint source=set.Source?.EntityId??0;
        if (id is 40326 or 40327 or 40328) {
            if (!Practice && (fifth!=null || set.Source?.BaseId==Pandora)) EndPandora(id);
            return;
        }
        if (FifthOpener(id) && fifth?.Opener!=id && set.Source is IBattleNpc { BaseId:Pandora }) {
            long elapsed=id switch { 40306=>6000,40319=>4000,_=>6500 };
            BeginFifth(t-elapsed,source,id);
        }
        if (fifth==null) return;
        if (id==40114) {
            // A missing last tower effect (and hide) needn't cost the setup.
            // Only Pandora's actual post-tower auto can recover that handoff.
            if (source==fifth.BossId && fifth.Wings!=null && !fifth.Solo && t-fifth.Start>22200)
                fifth.TurnAt??=t;
            return;
        }
        Vector2? origin=set.Source is { } actor?Xz(actor.Position):null;
        if (fifth.Blades!=null) {
            if (id is 40118 or 40307 or 40308 or 40309 or 40310 or 40311 or 40312)
                fifth.Blades.Hit(t,id,origin);
            return;
        }
        uint me=BasePlayer?.EntityId??0;
        bool mine=me!=0 && ((uint)set.Header.AnimationTargetId==me || set.Target?.EntityId==me || Includes(set,me));
        if (id is 40319 or 40233 or 40313 or 40320 or 40321 or 40314 or 40315 or 39879 or 39880)
            fifth.Wings?.Hit(t,id,origin,mine);
        if (id is 40316 or 40234 or 40317 or 40318 or 40119 or 40120)
            fifth.Lines?.Hit(t,id,mine,set.Header.Rotation==0?null:EffectAngle(set));
    }

    // A seek may land in the opening cast or in the following boss cast.
    // Never infer the current round from an isolated repeating Paths cast.
    unsafe bool RecoverFifth(long t,IBattleNpc npc)
    {
        if (npc.Address==0 || npc.IsDead) return false;
        var cast=((NativeBattleChara*)npc.Address)->GetCastInfo();
        if (cast==null || !cast->IsCasting || cast->ActionType!=1 || cast->CurrentCastTime is not (>=0 and <=8)) return false;
        uint id=cast->ActionId;
        long began=t-(long)(cast->CurrentCastTime*1000);
        if (FifthOpener(id)) BeginFifth(began,npc.EntityId,id);
        else if (id==40310) BeginFifth(began-24850,npc.EntityId,40306);
        else if (id is 40233 or 40313) BeginFifth(began-7150,npc.EntityId,40319);
        else return false;
        fifth!.Cast(began,npc.EntityId,id,Xz(npc.Position),cast->Rotation);
        return true;
    }

    static unsafe void ActiveFifthCast(Fifth phase,long t,IBattleNpc npc)
    {
        if (npc.Address==0) return;
        var cast=((NativeBattleChara*)npc.Address)->GetCastInfo();
        if (cast==null || !cast->IsCasting || cast->ActionType!=1 || cast->CurrentCastTime is not (>=0 and <=8)) return;
        uint id=cast->ActionId;
        long at=t-(long)(1000*cast->CurrentCastTime);
        if (at<phase.Start-300 || phase.Received(npc.EntityId,at)) return;
        Vector2 origin;
        if (npc.EntityId==phase.BossId) {
            if (id is not (40310 or 40233 or 40313 or 40316 or 40234)) return;
            origin=Xz(npc.Position);
        } else {
            if (id is not (40307 or 40118)) return;
            // The helper may not have moved from the previous phase yet.
            // Trust the packet before falling back to a settled cast actor.
            origin=Xz(cast->TargetLocation);
            if (Vector2.DistanceSquared(origin,Centre) is not (>=4 and <=324)) {
                if (cast->CurrentCastTime<.25f) return;
                origin=Xz(npc.Position);
                if (Vector2.DistanceSquared(origin,Centre) is not (>=4 and <=324)) return;
            }
        }
        phase.Cast(at,npc.EntityId,id,origin,cast->Rotation);
    }
    void ObserveFifth(Fifth phase,long t,IBattleNpc boss,IPlayerCharacter me)
    {
        if (t<phase.ScanAt) return;
        phase.ScanAt=t+80;
        ActiveFifthCast(phase,t,boss);
        if (phase.Lines!=null) {
            foreach (var s in me.StatusList)
                if (s.StatusId is 4164 or 3323) phase.Lines.Status(t,s.StatusId,s.RemainingTime);
        }
        if (phase.Blades==null || t-phase.Start>25200) return;
        if (oldLights.Count!=0) oldLights.RemoveWhere(static id=>id.GetObject()?.BaseId!=SeamObject);
        foreach (var obj in Svc.Objects) {
            if (obj.BaseId==SeamObject) {
                if (oldLights.Contains(obj.EntityId)) continue;
                seenLights.Add(obj.EntityId);
                phase.Blades.Seam(t,Xz(obj.Position));
            } else if (obj is IBattleNpc { BaseId:0x233C } helper) ActiveFifthCast(phase,t,helper);
        }
    }
    Cue? FifthGuide(Fifth phase,long t,IPlayerCharacter me,Dps slot,Vector2 here)
    {
        long age=t-phase.Start;
        if (phase.Solo!=Practice || age>(phase.Opener switch { 40306=>34500,40319=>29900,_=>24600 })) {
            RetireFifth(); return null;
        }
        if (phase.BossId.GetObject() is not IBattleNpc { BaseId:Pandora, IsDead:false } boss) {
            if (age>750) RetireFifth();
            return null;
        }
        ObserveFifth(phase,t,boss,me);
        if (me.IsDead) return null;
        if (phase.Solo && seats[Seat(slot)]!=me.EntityId) return new("CHECK SLOT · NA DRILL");
        var center=Xz(boss.Position);
        if (phase.Blades!=null) return phase.Blades.Read(t,slot,here,center,boss.Rotation);
        if (phase.Lines!=null) return phase.Lines.Read(t,slot,here,center,boss.Rotation);
        if (!phase.Wings!.Cleared && phase.TurnAt==null)
            return phase.Wings.Read(t,slot,me.EntityId,here,me.ClassJob.RowId==25);
        // The first loop has time for Pandora to turn toward the tank. The
        // faster second loop goes straight to Strikes: don't chase a stale wing.
        bool left=slot is Dps.R1 or Dps.M1;
        if (phase.Solo) return age>=24200 ? new Cue("LINE UP",new(left?94:106,106)) : null;
        if (phase.TurnAt is not long turn || t-turn<700) return null;
        // Sample the post-auto flank once. Strikes supplies its own cast pose.
        if (phase.Lineup is not { } mark || mark.Left!=left) {
            if (!float.IsFinite(boss.Rotation) || !Inside(center)) return null;
            var flank=center+Forward(boss.Rotation+(left?1:-1)*MathF.PI/2)*6;
            if (!Inside(flank)) return new("CHECK POSITION");
            phase.Lineup=mark=(left,flank);
        }
        return new(left?"LINE UP · LEFT":"LINE UP · RIGHT",mark.Spot,Arrival:1);
    }

    internal sealed class Fulgent(long start,bool practice,bool replay=false)
    {
        // Four possible pockets 7y from centre. Starting with a cardinal, the
        // six seam normals run through consecutive octants in either direction.
        // Each seam is ~10y from the pocket, not from arena centre. Intersect
        // these 4 x 4 x 2 hypotheses as objects and timed helper origins arrive.
        // One complete cast pair can solve even a replay without line objects.
        const float Diagonal=.70710678f;
        static readonly Vector2[] Axes=[new(0,-1),new(Diagonal,-Diagonal),new(1,0),new(Diagonal,Diagonal),
            new(0,1),new(-Diagonal,Diagonal),new(-1,0),new(-Diagonal,-Diagonal)];
        static int First(int layout) => 2*(layout&3);
        static int Turn(int layout) => (layout&4)==0 ? 1 : -1;
        static Vector2 Outward(int layout) => Axes[2*(layout>>3)];
        static float Radius(int layout,int octant) => 10+7*Vector2.Dot(Outward(layout),Axes[octant]);
        uint layouts=uint.MaxValue;
        readonly float[] radii=new float[8];
        readonly uint[] sources=new uint[16];
        int timed;
        int Layout => timed!=0 && BitOperations.IsPow2(layouts) ? BitOperations.TrailingZeroCount(layouts) : -1;
        static int Octant(int layout,int seam) => (First(layout)+Turn(layout)*seam)&7;
        float Edge(int layout,int octant) => radii[octant]>0 ? radii[octant] : Radius(layout,octant);

        void Observe(Vector2 pos,int group,uint source=0,bool light=false)
        {
            var v=pos-Centre;
            if (layouts==0 || !(v.LengthSquared() is >6 and <310)) return;
            int oct=(int)MathF.Round(MathF.Atan2(v.X,-v.Y)*(4/MathF.PI))&7;
            float r=Vector2.Dot(v,Axes[oct]);
            if (Vector2.DistanceSquared(v,r*Axes[oct])>.0625f) return;
            // Reject unplaced helpers and unrelated coordinates. Recorded
            // diagonals can be ~0.12y off their mathematical projections.
            float delta=MathF.Abs(r-10);
            if ((oct&1)==0 ? delta>.25f && MathF.Abs(delta-7)>.25f : MathF.Abs(delta-7*Diagonal)>.25f) return;
            bool known=MathF.Abs(radii[oct]-r)<.35f;
            if (group>=0) {
                ref uint previous=ref sources[2*oct+(light?1:0)];
                // A sampled 7s cast can overlap the following 4s opener.
                if (known && source!=0 && previous==source) return;
                previous=source;
                int bit=1<<(8*group+oct);
                if (known && (timed&bit)!=0) return;
                timed|=bit;
            } else if (known) return;
            if (!known) { radii[oct]=r; assignedStack=null; }
            for (uint choices=layouts;choices!=0;choices&=choices-1) {
                int layout=BitOperations.TrailingZeroCount(choices);
                int seam=((oct-First(layout))*Turn(layout))&7;
                if (seam>=6 || group>=0 && seam/2!=group || MathF.Abs(Radius(layout,oct)-r)>.25f)
                    layouts&=~(1u<<layout);
            }
        }
        uint botOpener;
        long botCast;
        internal void Seam(long t,Vector2 pos)
        {
            if (t-start>=27000) return;
            Observe(pos,-1);
            // Some NA drill helpers have only a typed cast callback. Require
            // a settled actor on an actual seam, before it can be recycled.
            if (botOpener!=0 && timed==0 && t-botCast>=250 && t-start<17000 &&
                botOpener.GetObject() is IBattleNpc { BaseId:0x233C } bot &&
                Vector2.DistanceSquared(Xz(bot.Position),pos)<.01f)
                Observe(pos,0,botOpener);
        }

        long? akh;
        Vector2? origin;
        (bool Left,Vector2 Spot)? assignedStack;
        float? rotation;
        bool finished;
        internal void Cast(long t,uint source,uint id,Vector2? pos,float? angle)
        {
            long age=t-start;
            if (id==40310 && age is >=23300 and <=26600) {
                akh??=t;
                if (angle is float a && float.IsFinite(a)) {
                    if (rotation==null) { rotation=a; assignedStack=null; }
                    if (origin==null && pos is Vector2 p && Inside(p)) { origin=p; assignedStack=null; }
                }
            } else if (id is 40118 or 40307) {
                int group=age switch { >=8700 and <=11500=>0, >=12700 and <=15500=>1, >=16700 and <=19500=>2, _=>-1 };
                if (group>=0 && pos is Vector2 point) Observe(point,group,source,id==40307);
                else if (practice && group==0 && botOpener==0) { botOpener=source; botCast=t; }
            }
        }

        // A bundle is a set of simultaneous rolls, not a packet count. Later
        // pairs start 4s apart while individual rolls are ~2.05s apart; the
        // fifth bundle can span almost 300ms. Don't move on its first hit.
        int hits,previousHits;
        long settled;
        long Impact(int wave) => start+17100+2050*wave;
        static int Settle(int wave) => wave switch { 0 or 1=>150, 4=>350, _=>230 };
        long StackAt => (akh??(start+24850))+(practice?7700:8000);
        internal void Hit(long t,uint id,Vector2? pos)
        {
            if (id is 40311 or 40312) {
                if (t>=StackAt-650) finished=true;
                return;
            }
            if (id is not (40118 or 40307 or 40308 or 40309)) return;
            int wave=(int)Math.Round((t-Impact(0))/2050d);
            if (wave is <0 or >7 || Math.Abs(t-Impact(wave))>750) return;
            if (id is 40118 or 40307) {
                if (wave is not (0 or 2 or 4)) return;
                // Hit actors can lag their packets. Only use the initial
                // helper to recover a missing opener, never to replace one.
                if (wave==0 && timed==0 && pos.HasValue) Observe(pos.Value,0);
            } else if (wave==0) return;
            if (wave<hits) return;
            previousHits=hits;
            hits=wave+1;
            settled=t+Settle(wave);
        }
        int Cleared(long t) => t<settled ? previousHits : hits;
        // Only a seventh bundle still settling can veto the two-clock
        // fallback. The eighth can arrive without us ever seeing the seventh.
        bool SplitReady(long t,int cleared) => cleared>=7 ||
            hits!=7 && akh is long cast && t>=cast+4900 && t>=Impact(6)+400;
        bool Ended(long t) => finished || t>(akh??(start+24850))+8500;
        bool Overdue(long t,int cleared) => t>Impact(cleared)+550;

        // The two relevant strips roll across the pocket between their second
        // and third hits. Cross BOTH boundaries, then set up for the next pair.
        // The bisector's projection on each normal is just over one yalm.
        static Vector2 Spot(int layout,int step)
        {
            int first=step&~1;
            var bisector=Axes[Octant(layout,first)]+Axes[Octant(layout,first+1)];
            return Centre+7*Outward(layout)+((step&1)==0?-.68f:.68f)*bisector;
        }
        Vector2? Stack(int layout,bool left,Vector2? boss,float? facing)
        {
            if (assignedStack is { } locked && locked.Left==left) return locked.Spot;
            float side=left?-1:1;
            if (practice) {
                // Standard NA bots split relative to the cardinal pocket.
                var axis=Outward(layout);
                return Centre+(14.6f*axis+side*9.6f*new Vector2(axis.Y,-axis.X))*(5f/11.855f);
            }
            if ((origin??boss) is not Vector2 p || !Inside(p) || (rotation??facing) is not float a || !float.IsFinite(a)) return null;
            const float room=SplitArrival+HoldSlack,share=4-room;
            var outward=Outward(layout);
            var across=side*new Vector2(outward.Y,-outward.X);
            var group=Centre+6*outward+4*across;
            var flank=side*Forward(a+MathF.PI/2);
            var forward=Forward(a);
            float shift=2.05f-Vector2.Dot(group-p,flank);
            // A seek may identify the pocket but not the last pair. Keep
            // the group stop only if every possible fourth roll clears it.
            if (!BitOperations.IsPow2(layouts)) {
                var stop=group+Math.Max(0,shift)*flank;
                if (shift>share || Vector2.Dot(stop-p,forward)<=room) return null;
                var pocket=Centre+7*outward;
                foreach (var n in Axes)
                    if (Vector2.Dot(pocket-stop,n)>=5-.25f-room) return null;
                return stop;
            }
            var target=p+5*Forward(a+side*MathF.PI/4);
            // A tilted boss can put the outside stack right in the last
            // pair's fourth roll. Stay on the pocket side of both edges.
            Span<(Vector2 Normal,float Min)> bounds=stackalloc (Vector2,float)[3];
            for (int seam=4;seam<6;seam++) {
                int oct=Octant(layout,seam);
                var n=Axes[oct];
                // Unseen edges can be .25y farther out than their projection.
                float limit=radii[oct]>0 ? 14.32f : 15-.25f-SplitArrival-HoldSlack-.05f;
                float min=Edge(layout,oct)-limit;
                bounds[seam-4]=(n,min);
                float shortfall=min-Vector2.Dot(target-Centre,n);
                if (shortfall>0) target+=n*shortfall;
            }
            // A projection can clear both blades but miss the actual group.
            // Keep the normal stop if the entire HOLD still shares. Otherwise
            // start at the NA pocket stack, 6y out and 4y to our side.
            bounds[2]=(across,2+room+.05f);
            if (Vector2.Dot(target-p,flank)>2 && Vector2.Dot(target-Centre,across)>=bounds[2].Min &&
                Vector2.DistanceSquared(target,group)<=share*share) return target;

            // The pocket stack itself clears every roll (maximum depth
            // 14y plus seam error). If behind the boss-side boundary, slide
            // along that boundary only as far as the blade constraints need.
            target=group;
            if (shift>0) {
                target+=shift*flank;
                float low=float.NegativeInfinity,high=float.PositiveInfinity;
                foreach (var (n,min) in bounds) {
                    float need=min-Vector2.Dot(target-Centre,n),slope=Vector2.Dot(forward,n);
                    if (slope>.0001f) low=Math.Max(low,need/slope);
                    else if (slope<-.0001f) high=Math.Min(high,need/slope);
                    else if (need>0) return null;
                }
                if (low>high) return null;
                target+=Math.Clamp(0f,low,high)*forward;
            }
            return Vector2.Dot(target-p,forward)>room && Vector2.DistanceSquared(target,group)<=share*share
                ? target : null;
        }
        const float SplitArrival=.4f;
        bool ClearSplit(long t,int cleared,Vector2 here,Vector2 target)
        {
            // Only the part of the walk occupied during each bundle matters.
            // Cover the spread of the helpers around the roll clock at 6y/s.
            var travel=target-here;
            float distance=travel.Length();
            if (distance==0) return true;
            var direction=travel/distance;
            for (int wave=7;wave<=8;wave++) {
                if (wave==7 && cleared>=8) continue;
                long impact=Impact(wave);
                bool settling=wave==7 && hits==8;
                long end=settling ? settled : impact+400;
                if (wave==7 && hits<8 && akh is long cast) end=Math.Max(end,cast+6950);
                if (t>=end) continue;
                float first=settling?0:Math.Max(0,impact-400-t)*.006f;
                if (first>=distance) break; // already at the verified stack
                var from=here-Centre+direction*first;
                var to=here-Centre+direction*Math.Min(distance,(end-t)*.006f);
                for (uint choices=layouts;choices!=0;choices&=choices-1) {
                    int layout=BitOperations.TrailingZeroCount(choices);
                    for (int seam=wave==7?0:2;seam<6;seam++) {
                        int oct=Octant(layout,seam);
                        float edge=Edge(layout,oct);
                        float a=Vector2.Dot(from,Axes[oct])-edge,b=Vector2.Dot(to,Axes[oct])-edge;
                        float low=Math.Min(a,b),high=Math.Max(a,b);
                        float margin=SplitArrival+HoldSlack+(radii[oct]>0?0:.25f);
                        float roll=5*(wave-2*(seam/2));
                        if (high>=roll-margin && low<=roll+5+margin ||
                            low<=-roll+margin && high>=-roll-5-margin) return false;
                    }
                }
            }
            return true;
        }
        static readonly string[] Moves=["Fulgent · stage 1","Fulgent · in 1","Fulgent · stage 2",
            "Fulgent · in 2","Fulgent · stage 3","Fulgent · in 3"];
        internal Cue? Read(long t,Dps slot,Vector2 here,Vector2? boss,float? facing)
        {
            if (Ended(t) || t<start+8700) return null;
            int layout=Layout,cleared=Cleared(t);
            bool left=slot is Dps.M1 or Dps.R1;
            string label=left?"Akh Morn · left":"Akh Morn · right";
            bool split=SplitReady(t,cleared);
            if (layout<0) {
                if (replay && !practice && layouts!=0 && origin!=null && rotation!=null) {
                    if (!split) return new(left?"Dodge · then Akh left":"Dodge · then Akh right");
                    // The cast proves the side, not the group location. All
                    // surviving layouts must agree on the cardinal pocket.
                    layout=BitOperations.TrailingZeroCount(layouts);
                    if (Outward(layout)!=Outward(31-BitOperations.LeadingZeroCount(layouts)))
                        return new(label,Due:StackAt);
                } else if (split) return new(left?"CHECK BLADES · Akh left":"CHECK BLADES · Akh right",Due:StackAt);
                else return t<start+11500 && layouts!=0 ? null : new("CHECK FULGENT");
            }
            if (split) {
                if (Stack(layout,left,boss,facing) is not Vector2 stack)
                    return replay && !practice && timed==0 ? new(label,Due:StackAt) : new("CHECK AKH MORN");
                // Commit at the split, not on arrival. Later cast or seam
                // evidence can correct the pose; actor turns alone cannot.
                assignedStack=(left,stack);
                var cue=new Cue(label,stack,Due:StackAt,Arrival:SplitArrival,Rapid:true);
                return ClearSplit(t,cleared,here,stack)?cue:cue.MarkOnly("CHECK BLADES");
            }
            // A late but observed bundle still has its own settle window.
            // Don't revive a stale step if an earlier bundle was missed.
            if (Overdue(t,cleared) && hits!=cleared+1) return new("CHECK FULGENT");
            int step=Math.Max(0,cleared-1);
            // The first two rolls share a stage. Its first HIT is not the
            // release for the preview; the second bundle must finish first.
            int release=step+1;
            long handoff=hits==release+1 ? settled : Impact(release)+Settle(release);
            var next=step<5 ? Spot(layout,step+1) : practice || akh!=null ? Stack(layout,left,boss,facing) : null;
            return new(Moves[step],Spot(layout,step),next,step<5?Moves[step+1]:label,Impact(cleared),
                PreviewAt:handoff,Rapid:step>0);
        }
    }

    // Paradise Regained. First tower is relative south; both DPS pairs cross
    // on the first tether damage, regardless of which DPS tower lights first.
    internal sealed class Paradise(long start,bool practice)
    {
        struct Tower
        {
            internal uint Slot;
            internal long? Hidden,Hit;
            internal bool Mine;
        }
        struct Wing
        {
            internal uint Target;
            internal long? Cleave;
            internal bool Fired,Mine;
        }
        readonly Tower[] towers=new Tower[3];
        readonly Wing[] wings=new Wing[2];
        bool? lightFirst;
        bool badMap,badWing,secondLink;
        internal bool Cleared { get; private set; }

        static Vector2 Direction(uint slot) => slot switch {
            51=>new(-.8660254f,-.5f), 52=>new(.8660254f,-.5f), _=>Vector2.UnitY
        };
        static int Wave(long age,long first,int period,int count)
        {
            for (int n=0;n<count;++n)
                if (Math.Abs(age-first-n*period)<=1100) return n;
            return -1;
        }

        void Record(int n,uint slot)
        {
            if (towers[n].Slot!=0 && towers[n].Slot!=slot) { badMap=true; return; }
            towers[n].Slot=slot;
            // Two different time slots determine the entire permutation.
            int a=(n+1)%3,b=(n+2)%3;
            if (towers[a].Slot==0) (a,b)=(b,a);
            if (towers[a].Slot!=0 && towers[b].Slot==0)
                towers[b].Slot=156u-slot-towers[a].Slot;
        }

        internal void Map(long t,uint position,ushort a,ushort b)
        {
            long age=t-start;
            // Each spawn sends both the tower and its base, three indices apart.
            bool pedestal=a==4 && b==1 && position is >=48 and <=50;
            if (pedestal) position+=3;
            if (position is <51 or >53) return;
            if (a==4 && b==8) {
                int n=Wave(age,14350,3500,3);
                if (n<0) return;
                for (int i=0;i<3;++i) {
                    if (towers[i].Slot!=position) continue;
                    if (towers[i].Hidden!=null) return;
                    if (i!=n) { badMap=true; return; }
                }
                Record(n,position);
                if (towers[n].Slot==position) towers[n].Hidden=age;
                return;
            }
            // Occupancy cycles repeatedly. It identifies a spawn only while
            // exactly the healer tower can exist; never count it as a new one.
            bool occupied=(a,b) is (0x10,0x20) or (0x40,0x80);
            int index=pedestal || (a==1 && b==2) ? Wave(age,practice?4700:4800,3500,3) :
                occupied && age is >=4700 and <=7000 ? 0 : -1;
            if (index<0) return;
            foreach (var tower in towers) if (tower.Slot==position) return;
            Record(index,position);
        }

        void Order(bool light)
        {
            if (lightFirst!=null && lightFirst!=light) badWing=true;
            lightFirst??=light;
        }
        internal void Cast(long t,uint id)
        {
            if (id is 40233 or 40313 && t-start is >=5800 and <=14600) Order(id==40313);
        }
        internal void Tether(long t,uint target,uint id)
        {
            long age=t-start;
            if (id is not (1 or 2) || age is <5800 or >20000) return;
            bool light=id==2;
            if (target==0) {
                if (lightFirst!=null) wings[lightFirst==light?0:1].Target=0;
                return; // retargets and removals are NOT damage snapshots
            }
            if (age<15000) Order(light);
            else if (age>=15400 && lightFirst==null) Order(!light);
            if (lightFirst==null) return;
            int n=lightFirst==light?0:1;
            if (n==0 ? age>=15400 : age<15400) return;
            wings[n].Target=target;
            if (n==1) secondLink=true;
        }

        internal void Hit(long t,uint id,Vector2? pos,bool mine)
        {
            long age=t-start;
            if (id==40320) {
                int n=Wave(age,14400,3500,3);
                if (n<0) return;
                // A live helper can still be standing at the previous tower.
                // Only the simulator places a fresh helper at the exact origin.
                if (practice && pos is Vector2 p && towers[n].Slot==0) {
                    for (uint s=51;s<=53;++s)
                        if (Vector2.DistanceSquared(p,Centre+Direction(s)*7)<.01f &&
                            towers[(n+1)%3].Slot!=s && towers[(n+2)%3].Slot!=s) Record(n,s);
                }
                towers[n].Hit??=age;
                towers[n].Mine|=mine;
                if (n==2) Cleared=true;
            } else if (id is 40233 or 40313 && age is >=12900 and <=15100) {
                Order(id==40313);
            } else if (id is 40314 or 40315 or 39879 or 39880) {
                bool buster=id is 39879 or 39880;
                int n=Wave(age,buster?15200:14400,3700,2);
                if (n<0) return;
                Order((id is 40314 or 39879) ^ (n==1));
                if (buster) {
                    wings[n].Fired=true;
                    wings[n].Mine|=mine;
                } else wings[n].Cleave??=age;
            }
            // 40321 is a delayed failure, not evidence of another tower expiring.
        }

        long Snapshot(int n) => Math.Max(wings[n].Cleave??0,Math.Max(towers[n].Hit??0,towers[n].Hidden??0));
        bool Released(int n,long age)
        {
            if (wings[n].Fired || n==0 && (secondLink || wings[1].Fired || Snapshot(1)>0)) return true;
            // Cleave and tower precede the corresponding tether by up to ~1.1s.
            // If damage was lost, require actual wave evidence AND a late margin.
            long at=Snapshot(n);
            return at>0 && age>=at+1150 && age>=15600+n*3700;
        }

        internal Cue? Read(long t,Dps slot,uint me,Vector2 here,bool blm=false)
        {
            long age=t-start;
            // Live hides precede the action effect by ~90ms. Keep the soak
            // through that gap, including when the last effect never arrives.
            if (towers[2].Hidden is long hidden && age>=hidden+200 && age>=21550) Cleared=true;
            if (Cleared || age is <0 or >22200) return null;
            if (badMap || age>21800 && towers[2].Hidden is null or >21800) return new("CHECK TOWERS");
            if (towers[0].Slot==0) return age<5900 ? null : new Cue("CHECK FIRST TOWER");
            if (towers[0].Mine) return new("CHECK · Already soaked");
            bool stage=!Released(0,age),done=Released(1,age);
            if (stage && age>15800) return new("CHECK FIRST TETHER");

            var south=Direction(towers[0].Slot);
            var east=new Vector2(south.Y,-south.X);
            bool left=slot is Dps.M1 or Dps.R1;
            bool? second=towers[1].Slot==0 ? null : (Vector2.Dot(Direction(towers[1].Slot),east)<0)==left;
            if (towers[1].Mine) {
                if (second==false) return new("CHECK · Already soaked");
                second=true;
            }
            if (done && second==true) return null;
            if (wings[1].Mine || wings[0].Mine && second!=false) return new("CHECK · Magic vuln");
            if (age>19500 && !done && second!=false) return new("CHECK SECOND TETHER");
            if (second==null && done) return new("CHECK LAST TOWER");

            // The drill's bots fan out deeper than live players. Split straight
            // to the safe flanks, never stop under the healers' tower.
            bool ranged=practice && slot is Dps.R1 or Dps.R2;
            var side=left ? -east : east;
            var tower=Centre+side*(ranged?5.2f:5f)-south*(ranged?4.7f:4.5f);
            if (done || age>19500) return new("Tower 3",tower,Due:done?start+21400:0);
            var to=stage ? Centre+side*(practice?(ranged?3.8f:3.5f):4.5f)+south*(practice?(ranged?9.7f:9.5f):6.5f) : tower;
            int wave=stage?0:1;
            bool? light=stage?lightFirst:!lightFirst;
            bool wait=Snapshot(wave)>0 || age>=(stage?14000:17900);
            string label;
            if (badWing) label="CHECK WING";
            else if (me!=0 && wings[wave].Target==me) {
                // The tether can briefly track a DPS in transit. Keep the
                // assigned spot; don't tell them to reverse the crossing.
                // Inside the retained arrival band a change of a few inches
                // is not a reason to switch between CHECK and a radial move.
                float diff=Vector2.Distance(here,Centre)-Vector2.Distance(to,Centre);
                float slack=(stage?.6f:.4f)+HoldSlack;
                label=light==true ? (diff>slack?"Your tether · IN":"Check light tether") :
                    (diff< -slack?"Your tether · OUT":"Check dark tether");
            } else if (wait) {
                label=light switch { true=>"Wait tether · IN",false=>"Wait tether · OUT",_=>"Wait for tether" };
            } else if (blm && stage && age>=12200 && Vector2.DistanceSquared(here,to)<=(.6f+HoldSlack)*(.6f+HoldSlack)) {
                label=light switch { true=>"Instants · Light IN",false=>"Instants · Dark OUT",_=>"Instants · Wait tether" };
            } else if (stage) {
                label=light switch {
                    true=>left?"Left of 1 · Light IN":"Right of 1 · Light IN",
                    false=>left?"Left of 1 · Dark OUT":"Right of 1 · Dark OUT",
                    _=>left?"Left of first tower":"Right of first tower"
                };
            } else if (light==null) {
                label=second switch { true=>"Tower 2",false=>"Tower 3",_=>"DPS tower" };
            } else {
                label=second switch {
                    true=>light==true?"Tower 2 · Light IN":"Tower 2 · Dark OUT",
                    false=>light==true?"Tower 3 · Light IN":"Tower 3 · Dark OUT",
                    _=>light==true?"DPS tower · Light IN":"DPS tower · Dark OUT"
                };
            }
            // Both groups have to cross before the second wing, even if
            // their own tower won't explode until after the second tether.
            long due=wait?0:start+(stage?14400:17900);
            return stage ? new Cue(label,to,tower,"After tether",due,Arrival:.6f,PreviewAt:start+15200)
                : new Cue(label,to,Due:due,Rapid:true);
        }
    }

    internal sealed class Polarizing(long start,bool practice)
    {
        // Paths begins *before* the preceding echo. Index each kind of evidence
        // from Strikes, not from a count of packets (two helpers, many targets).
        const int Period=4600;
        struct Beam
        {
            public Vector2? Ray;
            public bool Packet,Conflict;
            public void Observe(float? angle,bool packet)
            {
                if (Packet && !packet || angle is not float a || !float.IsFinite(a)) return;
                var ray=Forward(a);
                if (Ray is Vector2 saved && Packet==packet) {
                    if (Vector2.Dot(saved,ray)<.995f) Conflict=true;
                    return;
                }
                Ray=ray; Packet=packet; Conflict=false;
            }
        }
        struct Pair
        {
            public Beam Light,Dark;
            public int Lines,Mine,Echoes;
            public long? AimAt,HitAt,NextCast,EchoAt;
            public Vector2 Origin,Rear;
            public int PositionSource,FacingSource;
        }
        readonly Pair[] pairs=new Pair[4];
        int round,vulnerable,taken=-1,conflictFrom=4;

        int Index(long t,int first)
        {
            long delta=t-start-first, i=(delta+Period/2)/Period;
            return i is >=0 and <4 && Math.Abs(delta-i*Period)<=1150 ? (int)i : -1;
        }

        // Raw cast > action header > actor sampled after the turn. Never track
        // a moving actor once the axis is known, including on the faster repeat.
        void Lock(Vector2? pos,float? angle,int source,int from=0)
        {
            // Carry the best pose forward, never backward into an active
            // echo. Paths can already correct the preview for the next line.
            if (pos is Vector2 point && !Inside(point)) pos=null;
            Vector2? back=angle is float a && float.IsFinite(a)?-Forward(a):null;
            for (int i=from;i<conflictFrom;i++) {
                ref var pair=ref pairs[i];
                if (pos is Vector2 p) {
                    if (source>pair.PositionSource) { pair.Origin=p; pair.PositionSource=source; }
                    else if (source==3 && Vector2.DistanceSquared(pair.Origin,p)>1) conflictFrom=i;
                }
                if (back is Vector2 rear) {
                    if (source>pair.FacingSource) { pair.Rear=rear; pair.FacingSource=source; }
                    else if (source==3 && Vector2.Dot(pair.Rear,rear)<.995f) conflictFrom=i;
                }
            }
        }

        internal void Cast(long t,uint id,Vector2? pos,float? angle)
        {
            if (id==40316) { Lock(pos,angle,3); return; }
            if (id==40234) {
                int previous=Index(t,practice?8600:8640);
                if (previous is <0 or >=3) return;
                // A conflicting Paths bearing invalidates the next stack,
                // not the dodge from the rays already fired.
                Lock(pos,angle,3,previous+1);
                pairs[previous].NextCast??=t;
                round=Math.Max(round,previous);
                return;
            }
            if (id is not (40317 or 40318)) return;
            int i=Index(t,practice?6550:6580);
            if (i<0) return;
            round=Math.Max(round,i);
            ref var pair=ref pairs[i];
            pair.AimAt??=t;
            if (id==40317) pair.Light.Observe(angle,true);
            else pair.Dark.Observe(angle,true);
        }

        internal void Hit(long t,uint id,bool mine,float? angle)
        {
            if (id is 40316 or 40234) {
                int visual=Index(t,6500);
                if (visual<0 || (visual==0)!=(id==40316)) return;
                Lock(null,angle,2,visual);
                round=Math.Max(round,visual);
                return;
            }
            bool echo=id is 40119 or 40120;
            if (!echo && id is not (40317 or 40318)) return;
            int i=Index(t,(practice?7050:7070)+(echo?2100:0));
            if (i<0) return;
            round=Math.Max(round,i);
            ref var pair=ref pairs[i];
            int bit=id is 40317 or 40119 ? 1 : 2;
            if (echo) {
                pair.EchoAt??=t;
                pair.Echoes|=bit;
            } else {
                pair.HitAt??=t;
                pair.Lines|=bit;
                if (mine) pair.Mine|=bit;
                if (bit==1) pair.Light.Observe(angle,false);
                else pair.Dark.Observe(angle,false);
            }
        }

        internal void Status(long t,uint id,float remaining)
        {
            if (id is not (4164 or 3323) || remaining is not (>0 and <=17)) return;
            int bit=id==4164?1:2;
            if ((vulnerable&bit)!=0) return;
            // A real front gets 16s, about 0.62s after the line. Reconstruct
            // acquisition on replay instead of moving the swap on every poll.
            int i=Index(t+(long)(remaining*1000)-16000,7700);
            if (i<0 || t<start+6500+i*Period) return;
            vulnerable|=bit;
            if (taken<0 || i<taken) taken=i;
            round=Math.Max(round,i);
        }

        static string Stack(int i,bool left,bool front) => i switch {
            0=>left?"LINE 1/4 · LEFT · BACK":"LINE 1/4 · RIGHT · BACK",
            1 when front=>left?"LINE 2/4 · LEFT · FRONT":"LINE 2/4 · RIGHT · FRONT",
            1=>left?"LINE 2/4 · LEFT · BACK":"LINE 2/4 · RIGHT · BACK",
            2 when front=>left?"LINE 3/4 · LEFT · FRONT":"LINE 3/4 · RIGHT · FRONT",
            2=>left?"LINE 3/4 · LEFT · BACK":"LINE 3/4 · RIGHT · BACK",
            _=>left?"LINE 4/4 · LEFT · BACK":"LINE 4/4 · RIGHT · BACK"
        };
        static string Dodge(int i,bool swap) => i switch {
            0=>swap?"DODGE 1/4 · SWAP":"DODGE 1/4 · REAR",
            1=>swap?"DODGE 2/4 · SWAP":"DODGE 2/4 · REAR",
            2=>swap?"DODGE 3/4 · SWAP":"DODGE 3/4 · REAR",
            _=>"DODGE 4/4 · REAR"
        };

        Vector2 StackOffset(Vector2 rear,int side,bool front) =>
            (rear+side*new Vector2(rear.Y,-rear.X))*(practice ? (front?4:6) : (front?5:9)*.70710678f);
        static bool InBeam(Vector2 offset,Vector2 ray,float width) =>
            Vector2.Dot(offset,ray)>0 && MathF.Abs(offset.X*ray.Y-offset.Y*ray.X)<width;

        internal Cue? Read(long t,Dps slot,Vector2 here,Vector2? boss,float? facing)
        {
            if (t<start || t>start+24500) return null;
            while (round<4) {
                ref var pair=ref pairs[round];
                long beat=start+round*Period;
                long line=beat+(practice?7050:7070);
                long echo=practice ? beat+9150 : (pair.HitAt??line)+2100;
                // Give a lost second helper a short grace. A new Paths cast
                // alone must not send anyone back through an active echo.
                if (pair.Echoes==3 || pair.EchoAt is long first && t>=first+160 ||
                    pair.Echoes==0 && pair.NextCast is long next && t>=next+800 && t>=echo+150) {
                    round++;
                    continue;
                }
                // An on-time first echo already started the paired release
                // above. Keep dodging through that gap, not through a lost set.
                if (t>echo+500 && (pair.EchoAt==null || pair.EchoAt>echo+500))
                    return round==3 || t>start+23500 ? null : new Cue("CHECK ECHO");
                bool dodge=pair.Lines==3 || pair.HitAt is long hit && t>=hit+100 ||
                    pair.AimAt is long aim && t>=aim+650 && (pair.HitAt==null || pair.HitAt>aim+650) ||
                    pair.NextCast!=null || pair.Echoes!=0 || taken==round;
                if (!dodge && t>line+300 && pair.HitAt==null && pair.AimAt==null) return new("CHECK LINE");
                if (pair.PositionSource==0 || pair.FacingSource==0) {
                    if (practice) Lock(Centre,MathF.PI,1,round);
                    else if (t>=start+300) Lock(boss,facing,1,round);
                    else if (round<conflictFrom) return null; // typed opener precedes the cast pose
                }
                if (round>=conflictFrom || pair.PositionSource==0 || pair.FacingSource==0) return new("CHECK FACING");
                var origin=pair.Origin;
                var rear=pair.Rear;

                // Tanks, melee, ranged, healers. Only the front crosses. A
                // local resistance loss outranks both the plan and hit list.
                int turn=taken>=0 ? taken : slot is Dps.M1 or Dps.M2 ? 1 : 2;
                int group=slot is Dps.M1 or Dps.R1 ? -1 : 1;
                int element=taken>=0 ? vulnerable : pairs[turn].Mine;
                int crossed=element switch { 0=>-group,1=>1,2=>-1,_=>0 };
                int side=round>turn ? crossed : group;
                int after=round>=turn ? crossed : group;
                bool front=round==turn, upNext=round+1==turn;
                if (!dodge && side==0) return new("CHECK ELEMENT");

                var right=new Vector2(rear.Y,-rear.X);
                var leftRay=(rear-right)*.70710678f;
                var rightRay=(rear+right)*.70710678f;
                var light=pair.Light.Ray??leftRay;
                var dark=pair.Dark.Ray??rightRay;
                bool conflict=pair.Light.Conflict || pair.Dark.Conflict;
                bool leftAligned=Vector2.Dot(light,leftRay)>=.7f, rightAligned=Vector2.Dot(dark,rightRay)>=.7f;
                long aimDue=beat+(practice?6450:6500);
                if (!dodge && (side<0 ? pair.Light.Conflict || !leftAligned : pair.Dark.Conflict || !rightAligned))
                    return new("CHECK LINE",Due:aimDue);

                // Clap at the rear, not centre. Leave clearance for both 6y
                // strips even if a bait leaned into the normal meeting point.
                var gap=practice ? rear*(upNext?6.2f:8.5f)+right*after*(upNext ? .6f : 1.8f) : rear*9;
                bool Clear(Vector2 v) => !InBeam(v,light,3.8f) && !InBeam(v,dark,3.8f);
                Vector2? escape=!conflict && Clear(gap)?origin+gap:null;
                if (escape==null && !conflict && leftAligned && rightAligned && (light+dark).LengthSquared()>=.01f) {
                    gap=Vector2.Normalize(light+dark)*9;
                    if (Clear(gap)) escape=origin+gap;
                }
                string move=Dodge(round,front && after!=0);
                if (dodge) {
                    if (escape==null) return new("CHECK ECHO",Due:echo);
                    bool preview=round+1<conflictFrom && after!=0;
                    return new(move,escape,preview?pairs[round+1].Origin+StackOffset(pairs[round+1].Rear,after,upNext):null,
                        preview?Stack(round+1,after<0,upNext):"",echo,Arrival:.55f,Rapid:true);
                }
                var spot=StackOffset(rear,side,front);
                var mine=side<0 ? light : dark;
                if (!InBeam(spot,mine,2.2f)) spot=mine*spot.Length();
                // The opposite bait can lean away without affecting our line.
                // Conflicting headings leave the assignment, not an all-clear.
                if (!conflict && InBeam(spot,side<0?dark:light,3.8f)) return new("CHECK LINE",Due:aimDue);
                var stack=new Cue(Stack(round,side<0,front),origin+spot,escape,escape==null?"":move,
                    aimDue,Arrival:.55f,PreviewAt:line,Rapid:round>0 || pair.AimAt!=null);
                return conflict ? stack.MarkOnly("CHECK LINE") : stack;
            }
            return null;
        }
    }

/*
BSD 3-Clause License
Copyright (c) 2022-2024, Andrew Gilewsky
Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:
1. Redistributions of source code must retain the above copyright notice,
   this list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.
3. Neither the name of the copyright holder nor the names of its contributors
   may be used to endorse or promote products derived from this software
   without specific prior written permission.
THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
*/

    internal sealed class Cyclonic(long start,uint action)
    {
        const long Interval=2050, Grace=500;
        const float HalfStep=MathF.PI/8, Cone=11.5f*MathF.PI/180, MaxShift=8*MathF.PI/180;
        readonly (float Min,float Max)?[] offsets=new (float,float)?[8];
        Dps cachedSlot;
        Cue? cached;
        float currentShift,nextShift;
        bool Clone => action is 40329 or 40330;
        bool Spread => action is 40148 or 40330;
        long First => start+(Clone?7600:7100);
        int hits;
        long last;
        long Due => hits==0?First:last+Interval;

        internal bool Active(long t) => hits<4 && t>=start && t<=First+3*Interval+Grace;

        internal void Hit(long t,uint id,float? angle=null)
        {
            if (!Active(t)) return;
            // Every volley is a bundle. Only its first helper moves the
            // deadline; a late repeat cannot stand in for a missed wave.
            if (hits>0 && t<=last+Grace) {
                if (t<last || id!=(hits==1?40145u:40146u)) return;
            } else {
                if (id!=(hits==0?40145u:40146u) || t<Due-800 || t>Due+Grace) return;
                ++hits;
                last=t;
                currentShift=nextShift;
                nextShift=0;
                cached=null;
            }
            if (angle is not float a || !float.IsFinite(a)) return;

            // Facing increases CCW from south. Undo the accumulated CW turn
            // (0, 0, 22.5, 45 degrees) before grouping by original bait clock.
            float bearing=MathF.IEEERemainder(MathF.PI-a,2*MathF.PI)-Math.Max(0,hits-2)*HalfStep;
            int clock=(int)MathF.Round(bearing/(2*HalfStep));
            float delta=bearing-clock*(2*HalfStep);
            ref var bin=ref offsets[clock&7];
            if (bin is { } b) {
                // The initial baits can share a sector. Repeats only fill
                // holes; never let a contradictory helper move a known edge.
                if (hits!=1 || delta>=b.Min && delta<=b.Max) return;
                bin=(MathF.Min(b.Min,delta),MathF.Max(b.Max,delta));
            } else bin=(delta,delta);
            cached=null;
        }

        static bool Ranged(Dps slot) => slot is Dps.R1 or Dps.R2;
        static float BaitRadius(Dps slot) => Ranged(slot)?10:6;
        static int Octant(Dps slot) => slot switch { Dps.R2=>1, Dps.M2=>3, Dps.M1=>5, _=>7 };
        internal static Vector2 Bait(Dps slot) => Clock(Octant(slot),BaitRadius(slot));

        Cue Step(Dps slot,int wave,ref float shown)
        {
            if (wave==0) return new Cue(Spread?"BAIT · THEN SPREAD":"BAIT · THEN PAIR",Bait(slot),Due:Due);

            // Resolve in the CW gap. The saved cones repeat, then rotate CW
            // one half-step per wave. Take the previous gap for the return;
            // on the image R2/M1 take one more gap back to exit north/south.
            bool ranged=Ranged(slot);
            bool ccw=wave==3 && Clone && slot is Dps.R2 or Dps.M1;
            int left=Octant(slot)-(wave==1?0:ccw?2:1);
            float radius=wave==1?(!ranged?6:Spread?15:8):!Clone?BaitRadius(slot):wave==2?11:13;

            // Stay on the clock (or the already shown adjustment) while the
            // entire retained HOLD fits. Missing helpers use nominal clocks.
            float lo=(offsets[left&7]?.Max??0)-HalfStep;
            float hi=(offsets[(left+1)&7]?.Min??0)+HalfStep;
            float Room(float angle) => radius*MathF.Sin(MathF.Min(angle-lo,hi-angle)-Cone)-HoldSlack-.02f;
            float shift=shown,arrival=.4f;
            if (Room(shift)<arrival) {
                // Bisect a pinched gap without losing melee spread separation
                // or moving the image exits into the Burnout stripe.
                shift=Math.Clamp((lo+hi)*.5f,-MaxShift,MaxShift);
                arrival=MathF.Min(arrival,Room(shift));
                if (arrival<.1f) return new Cue("CHECK CONES");
                shown=shift;
            }

            var spot=Centre+Rotate(new(0,-radius),(2*left+wave)*HalfStep+shift);
            string text=wave switch {
                1=>!Spread?"CW · PAIR":ranged?"CW · SPREAD OUT":"CW · SPREAD IN",
                2=>"DODGE BACK",
                _=>!Clone?"LAST GAP":ranged?"NORTH GAP":"SOUTH GAP"
            };
            return new Cue(text,spot,Due:Due,Arrival:arrival,Rapid:true);
        }

        internal Cue? Read(long t,Dps slot)
        {
            if (!Active(t)) return null;
            if (action is not (40144 or 40148 or 40329 or 40330) || t>Due+Grace)
                return new Cue("CHECK CONES");

            if (cachedSlot==slot && cached!=null) return cached;
            if (cachedSlot!=slot) currentShift=nextShift=0;
            cachedSlot=slot;
            var current=Step(slot,hits,ref currentShift);
            if (hits<3 && current.To!=null && Step(slot,hits+1,ref nextShift) is { To:Vector2 next } preview)
                current=current with { Later=next,After=preview.Text };
            return cached=current;
        }
    }

    internal sealed class Sky(long start,uint action)
    {
        // NAUR 7-9. A raised hand removes BOTH ends of a diameter. Only the
        // rim images carry direction; the 40158 visual helpers cast at center.
        readonly (uint Source,int Clock)[] images=new (uint,int)[3];
        int count,open=0b1111;
        bool conflict,done;
        long? marked,blasted;
        Vector2 melee,ranged; // Group 2 offsets; group 1 is diametrically opposite.

        internal bool Active(long t) => !done && t>=start && t-start<20500;

        internal void Line(long t,uint source,Vector2 pos)
        {
            if (!Active(t) || conflict || blasted!=null) return;
            var d=pos-Centre;
            float radius=d.Length();
            if (source is 0 or 0xE0000000 || !(radius is >=18 and <=22)) {
                conflict=true;
                return;
            }
            int clock=(int)MathF.Round(MathF.Atan2(d.X,-d.Y)*(4/MathF.PI)) & 7;
            if (Vector2.DistanceSquared(pos,Clock(clock,radius))>.04f) { conflict=true; return; }
            // The same hand seen farther out on its ray is still one hand.
            for (int i=0;i<count;i++) {
                if (images[i].Source!=source) continue;
                if (images[i].Clock!=clock) conflict=true;
                return;
            }
            int axis=1<<(clock & 3);
            if (count==3 || (open & axis)==0) { conflict=true; return; }
            images[count++]=(source,clock);
            open&=~axis;
            if (count!=3) return;

            int safe=BitOperations.TrailingZeroCount((uint)open);
            var ray=Clock(safe==0 ? 4 : safe,1)-Centre; // S, NE, E, SE
            if (action==40154) {
                melee=ranged=14*ray;
            } else {
                // Four wall notches: 17.6 degrees at r=19. Across the ray
                // from supports by 5.75y; nearest stripe is 12.35/sqrt(2)
                // yards away from its centerline (8y half-width).
                var cw=new Vector2(-ray.Y,ray.X)*5.75f;
                melee=18.1f*ray+cw;
                ranged=18.1f*ray-cw;
            }
        }

        internal void Hit(long t,uint id)
        {
            if (!Active(t)) return;
            switch (id) {
                case 40169: marked??=t; break;
                case 40157: blasted??=t; break;
                case 40159 or 40160: done=true; break;
            }
        }

        internal Cue? Read(long t,Dps slot)
        {
            if (!Active(t)) return null;
            int home=slot switch { Dps.R2=>2,Dps.R1=>7,Dps.M1=>5,Dps.M2=>3,_=>-1 };
            if (home<0 || action is not (40154 or 40155)) return new Cue("CHECK SKY");
            bool fire=action==40154;
            if (marked is not long mark) {
                // Both 10y Burn Marks snapshot at ~9.3s. An estimated time
                // can retire the clock cue, never release it into the party.
                if (t-start>=10000 || blasted!=null) return new Cue("CHECK SKY · EDGE");
                string watch=home switch {
                    2=>fire?"E · CLONE · THEN STACK":"E · CLONE · THEN SPREAD",
                    7=>fire?"NW · CLONE · THEN STACK":"NW · CLONE · THEN SPREAD",
                    5=>fire?"SW · CLONE · THEN STACK":"SW · CLONE · THEN SPREAD",
                    _=>fire?"SE · CLONE · THEN STACK":"SE · CLONE · THEN SPREAD"
                };
                return new Cue(watch,Clock(home,18.5f),Due:start+9300);
            }
            if (conflict) return new Cue("CHECK SKY");
            bool signal=blasted==null && t<mark+2800;
            string inward=fire?"IN · SIGNAL · THEN STACK":"IN · SIGNAL · THEN SPREAD";
            bool stay=(open & (1<<(home & 3)))!=0;
            // One raised hand proves this diameter unsafe. Only the full
            // set can prove a safe edge or supply a stack/spread preview.
            if (count!=3) {
                if (signal && !stay) return new Cue(inward,Clock(home,6.5f),Due:mark+2800,Timer:Deadline.Move);
                // Burn Mark can land between the 70ms image scans. Don't
                // call the edge safe, or flash CHECK for a scan in flight.
                if (signal && t-mark<140 && t-start<10000) return null;
                return new Cue(fire?"CHECK CLONES · STACK":"CHECK CLONES · SPREAD");
            }

            var offset=slot is Dps.M1 or Dps.M2 ? melee : ranged;
            bool first=slot is Dps.R1 or Dps.M1;
            var goal=first ? Centre-offset : Centre+offset;
            string call=fire ? (first?"G1 · STACK":"G2 · STACK") : "Lightning · SPREAD";
            // Leave the safe pair visible on the rim. Allow 2s to run 12y
            // inward plus reaction time; ~6s remain to reach the safe lane.
            if (signal) {
                return new Cue(stay ? (fire?"EDGE · THEN STACK":"EDGE · THEN SPREAD") : inward,
                    Clock(home,stay ? 18.5f : 6.5f),goal,call,mark+2800,Timer:Deadline.Move);
            }
            // Image Cyclonic starts before the lines, which themselves land
            // ~0.8s before Sinbound. Neither releases the final position.
            return new Cue(call,goal,Cyclonic.Bait(slot),"THEN CLOCK",blasted is long hit ? hit+800 : mark+9800);
        }
    }

    internal sealed class Heavens(long start)
    {
        enum Step { Lightning, Wide, Fire, Knockback, Circles, Stack, Done }
        struct Link
        {
            internal uint Source,Target;
            internal int Side;
            internal bool Locked;
            internal Vector2 Stack;
        }

        Step step;
        Link a,b;
        int turn,flame,small;
        bool conflict;
        long pushed;
        Dps dodgeSlot;
        bool? dodgeNorth;
        Vector2 dodgeSpot;

        internal bool Active(long t) => step!=Step.Done && t>=start && t-start<23_000;

        void Learn(ref int field,int value)
        {
            if (field!=0 && field!=value) conflict=true;
            field=value;
        }

        // Only the six lateral halos identify a side. N and S can belong to either color.
        static int HaloSide(Vector2 pos)
        {
            var d=Vector2.Abs(pos-Centre);
            return Vector2.DistanceSquared(d,new(15,0))<1 || Vector2.DistanceSquared(d,new(10.61f,10.61f))<1
                ? (pos.X<Centre.X ? -1 : 1) : 0;
        }

        internal void Halo(uint baseId,Vector2 pos)
        {
            int side=HaloSide(pos);
            if (side!=0 && baseId is 0x459D or 0x459E) Learn(ref flame,baseId==0x459D ? side : -side);
        }

        internal void Cast(long t,uint id,Vector2? pos)
        {
            if (!Active(t)) return;
            // Lightning enlarges Levin: take Flame. Fire enlarges Flame: take Levin.
            if (id is 40150 or 40151) Learn(ref turn,id==40151 ? 1 : -1);
            if (id is 40152 or 40153 && pos is { } p) {
                int side=HaloSide(p);
                if (side!=0) Learn(ref small,id==40152 ? side : -side);
            }
        }

        internal void Tether(long t,uint source,uint target,Vector2? pos)
        {
            if (!Active(t) || source==0 || target==0) return;
            ref var link=ref (a.Source==0 || a.Source==source ? ref a : ref b);
            if (link.Source!=0 && (link.Source!=source || link.Target!=target)) {
                conflict=true;
                return;
            }
            link.Source=source;
            link.Target=target;
            if (pos is { } p) ObserveSource(source,p);
        }

        // A tether can arrive before its source has moved out of the shared
        // spawn. Latch SW/SE on the rim, never reclassify it during the charge.
        internal void ObserveSource(uint source,Vector2 p)
        {
            if (source==0 || source!=a.Source && source!=b.Source) return;
            ref var link=ref (a.Source==source ? ref a : ref b);
            if (link.Side==0 && Vector2.DistanceSquared(new(MathF.Abs(p.X-100),p.Y-100),new(14.14f,14.14f))<1)
                link.Side=p.X<100 ? -1 : 1;
        }

        internal void Hit(long t,uint id,uint target)
        {
            if (!Active(t)) return;
            if (id is 40150 or 40151) Cast(t,id,null);
            if (id is 40171 or 40166) {
                if (target!=0 && target==a.Target) a.Locked=true;
                else if (target!=0 && target==b.Target) b.Locked=true;
                else conflict=true;
            }
            // Each wave can generate multiple callbacks. A later effect also proves
            // earlier strikes are over; neither a cast nor a countdown releases one.
            var next=id switch {
                40163 => Step.Wide,
                40164 => Step.Fire,
                40161 => Step.Knockback,
                40162 => Step.Circles,
                40152 or 40153 => Step.Stack,
                40167 or 40331 => Step.Done,
                _ => step
            };
            if (next>step) {
                step=next;
                if (step==Step.Circles) pushed=t;
            }
        }

        // Incomplete tethers are different from contradictory ones: the
        // small-halo side can already be used to dodge Fire's first line.
        bool Groups(uint[] seats,BoundPlan plan,int side,uint me,Dps slot,out uint north,out uint south,out bool? laneNorth)
        {
            north=south=0;
            laneNorth=null;
            if (a.Target==0) return true;
            if (a.Target==b.Target || a.Side!=0 && a.Side==b.Side) return false;
            bool mine=me==a.Target || me==b.Target;
            bool fixedLinks=plan==BoundPlan.Fixed_tethers;
            if (!mine && b.Target!=0 && slot!=Dps.M1) laneNorth=false;
            if (b.Target!=0 && (!fixedLinks || !mine && slot==Dps.M1)) {
                // Only M1 flexes on two supports. Everyone else without a
                // tether stays south, even if a priority row is missing.
                int i=Array.IndexOf(seats,a.Target),j=Array.IndexOf(seats,b.Target);
                if (i!=Array.LastIndexOf(seats,a.Target)) i=-1;
                if (j!=Array.LastIndexOf(seats,b.Target)) j=-1;
                if (!mine && slot==Dps.M1 && (i>=4 || j>=4 || i>=0 && j>=0)) laneNorth=i<4 && j<4;
                if (!fixedLinks) {
                    if (i<0 || j<0) return laneNorth!=null;
                    // Mixed: support north. Same role: higher-priority tether swaps.
                    bool first=i<4 && j<4 ? i>j : i<j;
                    north=first?a.Target:b.Target;
                    south=first?b.Target:a.Target;
                }
            }
            // The long tether goes north. Its source, not the target's
            // priority row, proves both fixed lanes and the actual stack IDs.
            if (fixedLinks && (a.Side!=0 || b.Side!=0)) {
                bool first=a.Side!=0 ? a.Side!=side : b.Side==side;
                north=first?a.Target:b.Target;
                south=first?b.Target:a.Target;
            }
            if (mine && (north!=0 || south!=0)) laneNorth=me==north;
            return true;
        }

        internal Cue? Read(long t,Dps slot,uint me,uint[] seats,BoundPlan plan,Vector2 here)
        {
            if (!Active(t)) return null;
            long age=t-start;
            if ((a.Locked || b.Locked) && step!=Step.Stack) return new("CHECK CIRCLES");
            if (step is Step.Lightning or Step.Wide) {
                if (age>10_500) return new("CHECK LIGHTNING LINE");
                bool n=dodgeSlot==slot && dodgeNorth is bool prior && MathF.Abs(here.Y-Centre.Y)<=HoldSlack
                    ? prior : here.Y<Centre.Y || here.Y==Centre.Y && slot is Dps.R1 or Dps.R2;
                // The final image gaps already clear the wide stripe. Don't
                // pull a player across it or five yalms along it to a cardinal.
                bool clear=MathF.Abs(here.Y-Centre.Y)>=10.6f && Vector2.DistanceSquared(here,Centre)<=19.4f*19.4f;
                if (dodgeSlot!=slot || dodgeNorth!=n || clear && Vector2.DistanceSquared(here,dodgeSpot)>.55f*.55f)
                    dodgeSpot=clear ? here : new(Math.Clamp(here.X,85,115),n ? 88 : 112);
                dodgeSlot=slot;
                dodgeNorth=n;
                return new(n ? "N · DODGE LINE" : "S · DODGE LINE",dodgeSpot,
                    Due:start+(step==Step.Lightning && age<8000 ? 8000 : 9700));
            }

            int side=turn*flame;
            if (conflict || side!=0 && small!=0 && side!=small) return new("CHECK HALOS / TETHERS");
            if (side==0) side=small;
            if (me==0 || seats[Seat(slot)]!=me || !Groups(seats,plan,side,me,slot,out var north,out var south,out var laneNorth))
                return new("CHECK TETHERS");
            // If the color tell was missing, the lateral Brightfire casts
            // identify the side at ~10.12s, just after the wide hit at ~9.67s.
            if (side==0) return step==Step.Fire && age<10_200 ? null : new("CHECK SMALL HALOS");
            if (step==Step.Fire && age>14_750) return new("CHECK FIRE LINE");
            if (laneNorth is not bool up)
                return step==Step.Fire ? new(side<0?"W · DODGE FIRE":"E · DODGE FIRE",
                    Centre+new Vector2(6.5f*side,0),Due:start+14_000) : new("CHECK TETHERS");
            float lane=up ? -5.7f : 5.7f;
            var launch=Centre+new Vector2(2*side,lane);
            if (step==Step.Fire) {
                string text=side<0 ? (up ? "W · N LANE" : "W · S LANE") : (up ? "E · N LANE" : "E · S LANE");
                return new(text,Centre+new Vector2(6.5f*side,lane),launch,"AFTER LINE",start+14_000);
            }

            // Blastburn pushes 15y sideways. At (17,5.7) the wall is >2y away
            // and the nearest 5y halo is >6y away, on either side of the arena.
            var pocket=Centre+new Vector2(17*side,lane);
            if (step==Step.Knockback) {
                if (age>16_750) return new("CHECK KNOCKBACK");
                return new(up ? "IN · N KNOCKBACK" : "IN · S KNOCKBACK",launch,
                    pocket,"LAND",start+16_000,Rapid:true);
            }
            if (step==Step.Circles) {
                if (age>19_000) return new("CHECK CIRCLES");
                float outwards=(here.X-Centre.X)*side;
                if (outwards< -5 || (here.Y-Centre.Y)*lane<0) return new("CHECK CIRCLES");
                // The effect precedes actual displacement. Don't tell the player to run out.
                if (outwards<10) return new("RIDE KNOCKBACK",Later:pocket,After:"LAND",PreviewAt:pushed);
                return new(up ? "N GAP · DODGE CIRCLES" : "S GAP · DODGE CIRCLES",pocket,Due:start+18_100,Rapid:true);
            }

            long due=start+22_000;
            if (me==a.Target && a.Locked || me==b.Target && b.Locked)
                return new(up ? "FETTERED · N STACK" : "FETTERED · S STACK",Due:due);
            uint holder=up ? north : south;
            // A split fetter bundle must not freeze the other tether or
            // turn its still-moving player into a live stack destination.
            ref var link=ref (holder==a.Target ? ref a : ref b);
            if (holder==0 || !link.Locked) {
                if (age>19_400 || holder==0 && (a.Locked || b.Locked)) return new("CHECK STACK");
                return new(up ? "IN · N STACK" : "IN · S STACK",Centre+new Vector2(3*side,up ? -5 : 5),Due:due);
            }
            if (PlayerAt(holder) is not { } stack || (stack.Y-Centre.Y)*lane<=0) return new("CHECK STACK");
            if (Vector2.DistanceSquared(link.Stack,stack)>HoldSlack*HoldSlack) link.Stack=stack;
            var cue=new Cue(up ? "N STACK" : "S STACK",link.Stack,Due:due);
            // Only a second actual fetter can establish an overlapping stack.
            if (a.Locked && b.Locked && PlayerAt(up ? south : north) is { } other &&
                (Vector2.DistanceSquared(stack,other)<6.5f*6.5f || Vector2.DistanceSquared(link.Stack,other)<6.5f*6.5f))
                return cue.MarkOnly("CHECK STACK");
            return cue;
        }
    }

    internal sealed class Faith(long start)
    {
        private struct Turn
        {
            internal uint Source, Target;
            internal bool Fire, Locked, Done, ElementConflict;
            internal long Seen;
            internal Vector2 Anchor;
        }

        // Boss, NW, N, NE. The first tether can precede cast start by a frame or two.
        private static ReadOnlySpan<int> Delays => [0, 3100, 5650, 8150];
        private static ReadOnlySpan<int> LightParties => [6, 2, 4, 0, 1, 5, 3, 7];
        private static ReadOnlySpan<int> RolesFirst => [2, 3, 0, 1, 4, 5, 6, 7];
        private readonly Turn[] turns = new Turn[4];
        private bool conflict;

        internal bool Active(long t) => t >= start && t - start < 22_500 && !turns[3].Done;

        internal void Cast(long t, uint source, uint id, Vector2? pos)
        {
            if (id is 40137 or 40140) Observe(t, source, 0, id == 40137, pos);
        }

        internal void Tether(long t, uint source, uint target, bool fire, Vector2? pos)
        {
            if (target != 0) Observe(t, source, target, fire, pos);
        }

        private void Observe(long t, uint source, uint target, bool fire, Vector2? pos)
        {
            if (!Active(t) || conflict || source == 0) return;
            int index = -1;
            if (pos is { } p)
            {
                if (Vector2.DistanceSquared(p, Centre) < 9) index = 0;
                else if (Vector2.DistanceSquared(p, Clock(7, 20)) < 9) index = 1;
                else if (Vector2.DistanceSquared(p, Clock(0, 20)) < 9) index = 2;
                else if (Vector2.DistanceSquared(p, Clock(1, 20)) < 9) index = 3;
                else return;
            }
            for (int i = 0; i < turns.Length; ++i)
            {
                if (turns[i].Source == source)
                {
                    if (index >= 0 && index != i) conflict = true;
                    index = i;
                }
                else if (target != 0 && turns[i].Target == target) conflict = true;
            }
            if (index < 0) return;
            ref var turn = ref turns[index];
            if (turn.Source != 0 && (turn.Source != source ||
                (target != 0 && turn.Target != 0 && turn.Target != target))) conflict = true;
            if (turn.Source != 0 && turn.Fire != fire) turn.ElementConflict = true;
            if (conflict) return;
            if (turn.Source == 0) turn.Seen = t;
            turn.Source = source;
            turn.Fire = fire;
            if (target != 0) turn.Target = target;
        }

        private int TetherIndex(uint player)
        {
            for (int i = 0; i < turns.Length; ++i)
                if (turns[i].Target == player) return i;
            return -1;
        }

        private long BaitDue(int i) => start + 13_100 + Delays[i];

        internal void Hit(long t, uint id, uint target)
        {
            if (!Active(t) || conflict || turns[0].Source == 0) return;
            if (id is 40143 or 40156)
            {
                // Sinblaze reports the stack; Bow Shock reports three separate cones.
                // Match the volley, not a callback count or an arbitrary helper target.
                for (int i = 0; i < turns.Length; ++i)
                {
                    if (Math.Abs(t - BaitDue(i)) > 1100) continue;
                    if (turns[i].Target == 0 || turns[i].Fire != (id == 40156)) turns[i].ElementConflict = true;
                    else if (!turns[i].ElementConflict) turns[i].Done = true;
                    return;
                }
                return;
            }
            if (target == 0 || id is not (40171 or 40172 or 40138 or 40141 or 40142)) return;
            int index = TetherIndex(target);
            if (index < 0) { conflict = true; return; }
            if (id is 40138 or 40141 or 40142 && turns[index].Fire != (id == 40138))
            {
                turns[index].ElementConflict = true;
                return;
            }
            // Charge also confirms a missed fetter. Sinsmite hits the owner ~300 ms
            // before the lightning cones; neither event releases the other baiters.
            turns[index].Locked = true;
        }

        private static bool OnSide(Vector2 at, int side) =>
            (at.X - Centre.X) * (side == 0 ? -1 : 1) > MathF.Abs(at.Y - Centre.Y);

        internal Cue? Read(long t, Dps slot, uint me, uint[] seats, Vector2 here, bool roleConga=false)
        {
            if (!Active(t) || turns[0].Source == 0 || !Inside(here) || me == 0 || PlayerAt(me) == null) return null;
            if (conflict) return new Cue("CHECK tethers");
            int seat = Seat(slot);
            if (seats.Length != 8 || seats[seat] != me || seats.AsSpan().Count(me) != 1) return new Cue("CHECK party");
            // A lost link prevents ranking the fillers, not moving an owner
            // to a confirmed side. W3/E4 still require their own W1/E2 bait.
            int mine = TetherIndex(me);
            int rank = -1, lastRank = -1;
            if (mine < 0)
            {
                int count = 0;
                for (int i = 0; i < turns.Length; ++i)
                {
                    if (turns[i].Target == 0)
                    {
                        // Cast and link can straddle a frame (~45–90ms apart).
                        if (turns[i].Source != 0 ? t - turns[i].Seen >= 150 : t > start + Delays[i] + 1000)
                            return new Cue("CHECK tethers");
                        continue;
                    }
                    if (i != count) return new Cue("CHECK tethers");
                    ++count;
                }
                if (count == 0) return null;
                var priority = roleConga ? RolesFirst : LightParties;
                if (count < 4)
                    return new Cue("Conga", Centre + new Vector2((2 * priority.IndexOf(seat) - 7) * 1.25f, 2.5f));

                // There are exactly three other fillers. Bound our rank by
                // placing the unknown ones on either side of our conga seat.
                int before = 0, after = 0, gapsBefore = 0, gapsAfter = 0;
                bool left = true;
                foreach (int i in priority)
                {
                    if (i == seat) { left = false; continue; }
                    uint player = seats[i];
                    if (player == 0 || seats.AsSpan().Count(player) != 1)
                    {
                        if (left) ++gapsBefore; else ++gapsAfter;
                    }
                    else if (TetherIndex(player) < 0)
                    {
                        if (left) ++before; else ++after;
                    }
                }
                int missing = 3 - before - after;
                if (missing < 0 || missing > gapsBefore + gapsAfter) return new Cue("CHECK party");
                rank = before + Math.Max(0, missing - gapsAfter);
                lastRank = before + Math.Min(missing, gapsBefore);
                if (rank < 2 && lastRank >= 2) return new Cue("CHECK party");
            }
            int side = mine >= 0 ? mine % 2 : rank < 2 ? 0 : 1;
            int current = turns[side].Done ? side + 2 : side;
            ref var turn = ref turns[current];
            if (turn.Done) return null;
            if (turn.Target == 0 || turn.ElementConflict || mine >= 0 && turns[mine].ElementConflict)
                return new Cue("CHECK tethers");
            // North/south distinguishes lightning baits, not a shared fire.
            if (!turn.Fire && rank != lastRank) return new Cue("CHECK party");

            Vector2 forward = Centre + new Vector2(side == 0 ? -5 : 5, 0);
            Vector2 anchor = forward;
            if (turn.Locked)
            {
                if (PlayerAt(turn.Target) is not Vector2 locked) return new Cue("CHECK bait");
                anchor = locked;
            }

            long due = BaitDue(current);
            long lockDue = due - 3500;
            float outward = side == 0 ? -2 : 2;
            if (t > due + 1100 || (!turn.Locked && t > lockDue + 750) ||
                (turn.Locked && !OnSide(anchor, side)))
                return new Cue("CHECK bait");
            // Follow a real lock correction, not every position packet.
            // The live owner still decides bait clearance and HOLD below.
            if (!turn.Locked || Vector2.DistanceSquared(turn.Anchor, anchor) > HoldSlack * HoldSlack ||
                !OnSide(turn.Anchor, side)) turn.Anchor = anchor;
            if (current == mine)
            {
                string text = current switch
                {
                    0 => turn.Fire ? "W1 · Your fire" : "W1 · Your lightning",
                    1 => turn.Fire ? "E2 · Your fire" : "E2 · Your lightning",
                    2 => turn.Fire ? "W3 · Your fire" : "W3 · Your lightning",
                    _ => turn.Fire ? "E4 · Your fire" : "E4 · Your lightning"
                };
                return new Cue(text, turn.Anchor, Due: turn.Locked ? due : lockDue);
            }

            // Both fire and the other tether's middle bait are directly out.
            // The two outermost *remaining* conga members take north, not west/east.
            bool west = side == 0;
            bool north = rank is 0 or 3;
            Vector2 offset = turn.Fire || mine >= 0 ? new Vector2(outward, 0) : new Vector2(0, north ? -2 : 2);
            Vector2 live = anchor + offset;
            if (!Inside(live)) return new Cue("CHECK bait");
            Vector2 to = turn.Anchor + offset;
            if (!Inside(to)) to = live;
            string action = turn.Fire ? (west ? "W · Stack fire" : "E · Stack fire")
                : mine >= 0 ? (west ? "W · Bait middle" : "E · Bait middle")
                : north ? (west ? "W · Bait north" : "E · Bait north")
                : west ? "W · Bait south" : "E · Bait south";
            // Only the active, fettered owner fixes our bait. Bow Shock's
            // other aims are not known from players moving into position.
            float arrival = turn.Fire ? .4f : .33f - HoldSlack;
            bool keepMoving = !turn.Fire && to != live && Vector2.DistanceSquared(here, live) > .33f * .33f;
            return mine > current
                ? new Cue(action, to, forward, "Your turn", due, KeepMoving: keepMoving, Arrival: arrival)
                : new Cue(action, to, Due: due, KeepMoving: keepMoving, Arrival: arrival);
        }
    }

    // H1, R2, H2 anchor one spot each. M1, M2, R1 take the remaining
    // spaces from north to south, regardless of which side has towers.
    internal sealed class Towers(long start)
    {
        readonly record struct Tower(uint Source,Vector2 Spot,int Count);
        readonly Tower[] rows=new Tower[3];
        int seen,side,element;
        long pushed=-1;
        bool line,wide,conflict,done;

        internal static int Capacity(uint id) => id switch {
            40131 or 40135=>1, 40122 or 40125=>2, 40123 or 40126=>3, 40124 or 40127=>4, _=>0
        };
        internal static int Assignment(Dps slot,int north,int mid,int south)
        {
            if (north<1 || mid<1 || south<1 || north+mid+south!=6) return -1;
            if (slot==Dps.R2) return 1;
            int rank=Seat(slot)-4;
            if (rank is <0 or >2) return -1;
            return rank<north-1 ? 0 : rank<north+mid-2 ? 1 : 2;
        }
        internal bool Collecting(long t) => !done && !conflict && t-start<10500 &&
            (seen!=3 || element==1 && pushed<0 && t-start>=(line?8800:6700));
        internal void Element(uint id)
        {
            int type=id is 40129 or 40130 or 40131 or >=40122 and <=40124 ? 1 : 2;
            if (element!=0 && type!=element) conflict=true;
            element=type;
        }
        internal void Cast(uint source,uint id,Vector2? pos)
        {
            int capacity=Capacity(id);
            if (done || capacity==0 || source==0 || pos is not Vector2 p) return;
            Element(id);
            // The first packet can still have the shared center location.
            // Accept only a tower actor on one of the six observed sockets.
            int row=p.Y<95?0:p.Y>105?2:1;
            int sign=p.X<100?-1:1;
            var anchor=Centre+new Vector2(sign*(row==1?16:13.11f),(row-1)*9.18f);
            if (!(Vector2.DistanceSquared(p,anchor)<1)) return;
            if (side!=0 && sign!=side) conflict=true;
            side=sign;
            for (int i=0;i<3;i++) {
                if (rows[i].Source!=source) continue;
                if (i!=row || rows[i].Count!=capacity) conflict=true;
                return;
            }
            if (rows[row].Source!=0) { conflict=true; return; }
            rows[row]=new(source,p,capacity);
            ++seen;
        }
        internal void Hit(long t,uint id)
        {
            if (Capacity(id)>0 || id is 40132 or 40136) { done=true; return; }
            if (id is not (40129 or 40130 or 40133 or 40134)) return;
            Element(id);
            if (id is 40129 or 40133 or 40134) line=true;
            if (id==40134) wide=true;
            if (id==40130 && pushed<0) pushed=t;
        }
        // In a seek into an active tower cast we may have missed the fire
        // effects. Only a still-casting tower can corroborate the elapsed time.
        internal void Progress(long t,float elapsed,bool castingPush)
        {
            if (element!=1) return;
            if (elapsed>=6.9f) line=true;
            if (!castingPush && elapsed>=9f && pushed<0) pushed=t-(long)((elapsed-8.5f)*1000);
        }
        int KnownRow(Dps slot)
        {
            int n=rows[0].Count,m=rows[1].Count,s=rows[2].Count;
            // Even one actual socket can prove an anchor or an end fill.
            // Two reveal the remaining capacity, never its actor position.
            if (seen<2) {
                if (slot==Dps.R2) return m>0 ? 1 : -1;
                int rank=Seat(slot)-4;
                if (n>=rank+2) return 0;
                if (s>=4-rank) return 2;
                // A three-person middle always includes M2: the one
                // remaining fill can be north (M1) or south (R1).
                return m==4 || m==3 && slot==Dps.M2 ? 1 : -1;
            }
            int left=6-n-m-s;
            return Assignment(slot,n==0?left:n,m==0?left:m,s==0?left:s);
        }
        internal Cue? Read(long t,Dps slot,Vector2 here)
        {
            if (done || t<start || t-start>10700) return null;
            int row=KnownRow(slot);
            if (conflict || rows[0].Count+rows[1].Count+rows[2].Count+3-seen>6) return new Cue("CHECK TOWERS");
            if (row<0 || rows[row].Source==0) return seen<3 && t-start<450?null:new Cue("CHECK TOWERS");
            string soak=row switch { 0=>"N · SOAK", 1=>"MID · SOAK", _=>"S · SOAK" };
            var tower=rows[row].Spot;
            float arrival=MathF.Min(3.5f,19.8f-Vector2.Distance(tower,Centre));
            if (element==1) {
                // Normally X±1. Keep even the outer-row push within 3.4y
                // of the measured socket, including its slightly inset casts.
                float launch=MathF.Min(1,MathF.Abs(tower.X-100)-15+3.4f);
                var setup=new Vector2(100+side*launch,tower.Y);
                if (!line && pushed<0) return t-start>6950?new Cue("CHECK LINE"):
                    new Cue(row switch { 0=>"N · DODGE LINE", 1=>"MID · DODGE LINE", _=>"S · DODGE LINE" },
                        new(100+6.5f*side,tower.Y),setup,"AFTER LINE",start+6500);
                var landing=setup+new Vector2(15*side,0);
                if (pushed<0) {
                    if (t-start>8950) return new Cue("CHECK PUSH");
                    // Allow a slightly wider launch on a good line, but the
                    // full retained HOLD must clear centre, tower and wall.
                    float margin=MathF.Min(launch-.3f,MathF.Min(3.8f-Vector2.Distance(landing,tower),
                        19.8f-Vector2.Distance(landing,Centre)));
                    return new Cue(row switch { 0=>"N · IN FOR PUSH", 1=>"MID · IN FOR PUSH", _=>"S · IN FOR PUSH" },
                        setup,landing,"LAND",start+8500,Arrival:margin,Rapid:true);
                }
                if (t-pushed<1200 && (here.X-100)*side<10)
                    return new("RIDE PUSH",Later:landing,After:"LAND",PreviewAt:pushed);
                // The outer sockets are ~2.9y in from a good landing. No
                // recentering inside a safe soak; keep drift off the wall.
                return new Cue(soak,tower,Due:start+10500,Arrival:arrival,Rapid:true);
            }
            // Lightning soaks from the outset. A valid tower position can
            // still be in the second stripe; relax only on the actual hit.
            if (!wide) arrival=MathF.Min(arrival,MathF.Abs(tower.X-100)-10.2f);
            long due=!line && t-start<6500 ? 6500 : !wide && t-start<8200 ? 8200 : 10500;
            return new Cue(soak,tower,Due:start+due,Arrival:arrival);
        }
    }
}
