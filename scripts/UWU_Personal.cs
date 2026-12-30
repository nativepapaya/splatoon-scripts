// SPDX-License-Identifier: AGPL-3.0-only
// The Weapon's Refrain (Ultimate) · personal DPS guide. Icy Veins / Clees and NA Party Finder.
// Display and integration based on the personal DMU and FRU guides.
// See README.md for assignments and credits. No input, targeting or marker placement.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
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
using NativeBattleChara = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;

namespace UWU.Personal;

public sealed class UWU_Personal : SplatoonScript
{
    public override HashSet<uint> ValidTerritories => [777,179];
    public override Metadata Metadata => new(23,"Personal guides | UWU | Icy Veins + NA PF");

    public enum Dps { M1, M2, R1, R2 }
    public enum LiveDps { Auto, M1, M2, R1, R2 }
    public enum Strategy { Icy_Veins, NA_Party_Finder }
    public enum SistersStack { Southeast, Southwest }
    public enum Priority { Tanks_Healers_DPS, Tanks_DPS_Healers, Melees_Tanks_Ranged_Healers, Custom, Melees_Tanks_Healers_Ranged }
    public enum Pickup { Healer_Caster_Melee, Healer_Melee_Caster, Caster_Healer_Melee, Caster_Melee_Healer, Melee_Healer_Caster, Melee_Caster_Healer }
    public enum Helper { None, M1, M2, R1, R2 }
    public enum PreviewColor { Pink, Gold, White }
    public enum MitigationSize { Standard, Compact, Large }
    public enum SeatName { T1, T2, H1, H2, M1, M2, R1, R2 }
    public sealed class Config
    {
        public LiveDps LiveSlot=LiveDps.Auto;
        public Strategy Route=Strategy.Icy_Veins;
        public Dps Slot=Dps.R2; // Keep the saved position for the solo bot roster.
        public Dps FirstCleanse=Dps.M1, SecondCleanse=Dps.M2;
        public Dps GarudaTether=Dps.R2, AnnihilationTether=Dps.R1;
        public bool GarudaEast;
        public SistersStack Sisters=SistersStack.Southeast;
        public Dps LeftBait=Dps.R1, RightBait=Dps.R2;
        public Dps Caster=Dps.R2, Melee=Dps.M1;
        public Pickup Lights=Pickup.Healer_Caster_Melee;
        public Helper FirstOrb=Helper.M1, SecondOrb=Helper.M1;
        public bool UseGaolMarkers=true;
        public bool Mitigation=true, MitigationSound;
        public MitigationSize MitSize=MitigationSize.Standard;
        public int MitigationGap=32;
        public Priority Gaols=Priority.Tanks_Healers_DPS;
        public SeatName[] Order=[SeatName.T1,SeatName.T2,SeatName.H1,SeatName.H2,SeatName.M1,SeatName.M2,SeatName.R1,SeatName.R2];
        public bool Distances=true,ArrivalHold=true,Countdowns=true,CastWindow=true,Previews=true,LogChanges=true;
        public bool TetherHighlight=true;
        public PreviewColor FollowUp=PreviewColor.Pink;
        public bool SharedViscous=true;
        // A preset selects the route, never rewrites the group's saved assignments.
        internal bool NA => Route==Strategy.NA_Party_Finder;
        internal bool DpsEast => NA || GarudaEast;
        internal bool StackSE => NA || Sisters==SistersStack.Southeast;
        internal bool ThermalPlan => FirstCleanse!=SecondCleanse && GarudaTether!=AnnihilationTether &&
            FirstCleanse!=GarudaTether && FirstCleanse!=AnnihilationTether && SecondCleanse!=GarudaTether && SecondCleanse!=AnnihilationTether;
    }
    Config C => Controller.GetConfig<Config>();
    public override void OnSettingsDraw()
    {
        var c=C;
        var current=PositionSettings(c);
        ImGui.TextUnformatted("Live assignments · agree with the group before pulling");
        if (inPull) ImGui.TextUnformatted($"Live strategy: {c.Route} · change between pulls");
        else ImGuiEx.EnumCombo("Live strategy",ref c.Route);
        ImGui.TextUnformatted(c.NA
            ? "Active I north · Suppression B-4-B · Titan Roulette north edge"
            : "Active I south · Suppression southeast · Titan Roulette NW / inner");
        ImGuiEx.EnumCombo("Garuda · first cleanse",ref c.FirstCleanse);
        ImGuiEx.EnumCombo("Garuda · second cleanse",ref c.SecondCleanse);
        ImGuiEx.EnumCombo("Garuda · DPS Mesohigh",ref c.GarudaTether);
        if (c.NA) ImGui.TextUnformatted("Garuda · Sisters southeast · DPS takes east");
        else {
            ImGuiEx.EnumCombo("Garuda · Sisters stack",ref c.Sisters);
            ImGui.Checkbox("DPS takes east (off = west / D)",ref c.GarudaEast);
        }
        ImGuiEx.EnumCombo("Keep Thermal Low for Annihilation",ref c.AnnihilationTether);
        if (!c.ThermalPlan) ImGui.TextUnformatted("Use four different DPS. Thermal assignments are ambiguous.");
        ImGuiEx.EnumCombo("Ifrit and Active I · left bait",ref c.LeftBait);
        ImGuiEx.EnumCombo("Ifrit and Active I · right bait",ref c.RightBait);
        if (c.LeftBait==c.RightBait) ImGui.TextUnformatted("Choose two different baiters.");
        ImGui.Checkbox("Titan · follow confirmed attack markers 1–3",ref c.UseGaolMarkers);
        ImGuiEx.EnumCombo("Titan gaols · nearest to farthest",ref c.Gaols);
        if (c.Gaols==Priority.Custom) {
            if (c.Order is not {Length:8}) c.Order=Enum.GetValues<SeatName>();
            for (int i=0;i<8;i++) ImGuiEx.EnumCombo($"Gaol rank {i+1}",ref c.Order[i]);
            if (!ValidOrder(c.Order)) ImGui.TextUnformatted("Use each slot once. No gaol ranking until corrected.");
        }
        ImGuiEx.EnumCombo("Lights · Garuda / Ifrit / Titan",ref c.Lights);
        ImGuiEx.EnumCombo("Caster LB3 · Bits",ref c.Caster);
        ImGuiEx.EnumCombo("Melee LB3 · Lahabrea",ref c.Melee);
        var duty=Required(c,current);
        if (c.Caster==c.Melee) ImGui.TextUnformatted("Assign different players for the two Limit Breaks.");
        else if (BasePlayer is { } me && duty!=Duty.Healer && !CanLB(duty,me.ClassJob.RowId))
            ImGui.TextUnformatted("Your job cannot use the assigned LB. Change your group's LB slots.");
        ImGui.Checkbox("Share the first Viscous Aetheroplasm before Predation",ref c.SharedViscous);
        if (c.NA) ImGui.TextUnformatted("Annihilation · 2-2-1-1 · tanks only");
        else {
            ImGuiEx.EnumCombo("Annihilation · third soaker, orb 1",ref c.FirstOrb);
            ImGuiEx.EnumCombo("Annihilation · third soaker, orb 2",ref c.SecondOrb);
            ImGui.TextUnformatted("Both tanks + selected DPS. None = tanks only. Solo drills always use tanks only.");
            if ((int)c.FirstOrb==(int)c.AnnihilationTether+1 || (int)c.SecondOrb==(int)c.AnnihilationTether+1)
                ImGui.TextUnformatted("Do not assign the south tether to soak east orbs.");
        }
        ImGui.Checkbox("Ethel · personal mitigation (live)",ref c.Mitigation);
        if (c.Mitigation) {
            ImGuiEx.EnumCombo("Mitigation text size",ref c.MitSize);
            ImGui.SliderInt("Gap above character",ref c.MitigationGap,0,120);
            ImGui.Checkbox("Play a sound at NOW",ref c.MitigationSound);
            if (current is Dps seat && BasePlayer is { } player) {
                var skill=MitigationSkill(player.ClassJob.RowId,seat);
                ImGui.TextUnformatted(skill.Id!=0?$"{seat} · {skill.Name} · up to 10s warning":
                    "R1 party mitigation needs BRD, MCH or DNC.");
            }
        }
        ImGui.Checkbox("Show walking distance",ref c.Distances);
        ImGui.Checkbox("HOLD at your assigned spot",ref c.ArrivalHold);
        ImGui.Checkbox("Countdown for timed actions",ref c.Countdowns);
        if (c.Countdowns) ImGui.Checkbox("Casters · show time left to cast on the movement arrow",ref c.CastWindow);
        ImGui.TextUnformatted("Amber arrow = move now. Amber ring without a line = reference only.");
        ImGui.TextUnformatted("Ifrit: short blue pointer = gap direction only. CHECK PATH before moving.");
        ImGui.TextUnformatted("Nails: green = attack, red = stop. The movement arrow is for your feet.");
        ImGui.Checkbox("Highlight personal Mesohigh tether",ref c.TetherHighlight);
        if (c.TetherHighlight) ImGui.TextUnformatted("Yellow = your line. GRAB HERE = verified pickup, not a second movement arrow.");
        ImGui.Checkbox("Preview the following spot (ring only)",ref c.Previews);
        if (c.Previews) ImGuiEx.EnumCombo("Follow-up color",ref c.FollowUp);
        ImGui.Checkbox("Log instruction changes locally",ref c.LogChanges);
    }

    internal enum Phase { None, Garuda, Ifrit, Titan, Lahabrea, Predation, Annihilation, Suppression, Finale, Done }
    internal enum Kind { Cast, Hit, Icon, Link, Unlink, Gain, Lose, Timeline, Spawn, Despawn, Dispute }
    internal readonly record struct Signal(long T,Kind Kind,uint Id,uint Source=0,uint Target=0,
        Vector2? Pos=null,float? Rotation=null,uint Base=0,int Param=0,float Remaining=0,uint[]? Targets=null,bool EstimatedFacing=false)
    {
        internal bool Has(uint who) => who!=0 && (Target==who || (Targets!=null && Array.IndexOf(Targets,who)>=0));
    }
    internal readonly record struct Actor(uint Id,uint Base,Vector2 Pos,float Rotation=0,bool Dead=false,bool Targetable=true,uint Target=0);
    internal enum NailAction { Stop, Surge, Kill }
    // Shared by all frames of the same instruction. The nail and the safe
    // movement destination are deliberately independent, even in melee.
    internal sealed record NailFocus(Vector2 At,string Name,int Count,NailAction Action)
    {
        internal string Caption { get; } = $"{Name} · {Count}/2 · "+
            (Action==NailAction.Kill ? "KILL" : Action==NailAction.Surge ? "WAIT · SURGE" : "STOP");
    }

    // A new action during a walk (e.g. receiving Crush on the way to 4)
    // changes the call, not the path. Each solver rechecks its own geometry.
    internal enum WalkId {
        None, FloorEscape, TankSplash, HomingSolo, ViscousSolo, ViscousShare, ViscousExit,
        GarudaMove, GarudaEscape, GarudaPickupEast, GarudaPickupWest,
        IfritFire, IfritWind, IfritSpot, IfritNail,
        TitanMove, TitanSlide, TitanKart,
        PredationAim, PredationBait, AnnihilationMove, AnnihilationPickup, AnnihilationHoming,
        SuppressionStep, SuppressionOut, SuppressionBack, SuppressionBreak,
        RouletteWeight, RouletteGroup, WheelShareFirst, WheelTornadoFirst
    }
    internal enum LineDuty { None, Take, Owned, Pass, Check }
    internal readonly record struct PersonalLine(LineDuty Duty,uint Source,uint Holder,Vector2? Origin,Vector2? Contact);

    internal readonly record struct Cue(string Text,Vector2? To=null,Vector2? Later=null,string After="",long Due=0,
        float Arrival=.4f,bool KeepMoving=false,long PreviewAt=0,bool Rapid=false,bool Immediate=false)
    {
        internal WalkId Walk { get; init; }
        internal Vector2? Bend { get; init; }
        internal Vector2? Bend2 { get; init; }
        internal Vector2? WalkFrom { get; init; }
        internal string? OnSpot { get; init; }
        internal bool Precise { get; init; }
        internal bool MarkerOnly { get; init; }
        internal bool ActionRequired { get; init; }
        internal string? Badge { get; init; }
        internal Vector2? GapHint { get; init; }
        internal NailFocus? Focus { get; init; }
        internal long NailUnlock { get; init; }
        internal PersonalLine Line { get; init; }

        internal Cue WithLine(LineDuty duty,uint source,uint holder,Vector2? origin=null,Vector2? contact=null) =>
            this with {
                Line=new(duty,source,holder,origin,duty==LineDuty.Take && !MarkerOnly ? contact : null),
                ActionRequired=ActionRequired || duty is LineDuty.Take or LineDuty.Pass or LineDuty.Check
            };
        internal Cue CheckPath(string reason) => this with {
            Text=reason+" · "+Text,MarkerOnly=true,ActionRequired=true,
            Bend=null,Bend2=null,Later=null,GapHint=null,Line=Line with {Contact=null}
        };
        internal Cue Via(Vector2 first,Vector2? second=null) => this with { Bend=first, Bend2=second, KeepMoving=true };
        internal float DistanceFrom(Vector2 from)
        {
            if (To is not Vector2 goal) return 0;
            float length=0;
            if (Bend is Vector2 a) { length=Vector2.Distance(from,a); from=a; }
            if (Bend2 is Vector2 b) { length+=Vector2.Distance(from,b); from=b; }
            return length+Vector2.Distance(from,goal);
        }
    }
    static readonly Cue CheckSlot=new("CHECK · match slot in /splatoon p");
    internal interface IMechanic
    {
        void Event(in Signal e,Frame f);
        Cue? Read(Frame f);
    }
    internal static readonly Vector2 Centre=new(100,100);
    internal static bool Inside(Vector2 p,float radius=19.4f) => Vector2.DistanceSquared(p,Centre)<=radius*radius;
    static Vector2 Xz(Vector3 v) => new(v.X,v.Z);
    internal static Vector2 Rotate(Vector2 v,float radians)
    {
        var (s,c)=MathF.SinCos(radians);
        return new(v.X*c-v.Y*s,v.X*s+v.Y*c);
    }
    internal static Vector2 Forward(float radians) => new(MathF.Sin(radians),MathF.Cos(radians));
    internal static Vector2 Clock(int octant,float radius) => Centre+Rotate(new(0,-radius),(octant&7)*(MathF.PI/4));
    static int Oct(Vector2 p) => ((int)MathF.Round(MathF.Atan2(p.X-100,100-p.Y)*4/MathF.PI)+8)%8;
    internal static Vector2 NearestInDisc(Vector2 from,Vector2 center,float radius)
    {
        var v=from-center;
        return v.LengthSquared()<=radius*radius?from:center+Vector2.Normalize(v)*radius;
    }
    internal static float Segment(Vector2 p,Vector2 from,Vector2 to)
    {
        var v=to-from;
        float d=v.LengthSquared();
        return Vector2.Distance(p,d==0?from:from+v*Math.Clamp(Vector2.Dot(v,p-from)/d,0,1));
    }
    // The mark is the assignment. Its tolerance decides when to stop,
    // not where to point from each new approach angle.
    internal static Cue Near(string text,Vector2 here,Vector2 center,float radius,long due=0,bool rapid=false) =>
        new(text,center,Due:due,Arrival:radius,Rapid:rapid,
            KeepMoving:Vector2.DistanceSquared(here,center)>radius*radius);
    static bool ValidOrder(SeatName[]? order)
    {
        if (order is not { Length:8 }) return false;
        int mask=0;
        foreach (var s in order) if ((uint)s<8) mask|=1<<(int)s;
        return mask==255;
    }

    internal sealed class Frame
    {
        internal long T,Start;
        internal bool Practice,Replay,Lost;
        internal uint Me,Job;
        internal Vector2 Here;
        internal Config C=new();
        internal readonly uint[] Seats=new uint[8];
        internal readonly Field Floor;
        internal Frame() => Floor=new(this);

        // Distances are in yalms, timestamps in encounter milliseconds. Only
        // count the part of a leg actually covered by the observed speed buff.
        const float Run=.006f, Sprint=.0078f;
        long sprintUntil;
        internal float Reach(long until,long? depart=null)
        {
            long from=depart??T;
            if (until<=from) return 0;
            long fast=Math.Max(0,Math.Min(until,sprintUntil)-from);
            return fast*Sprint+(until-from-fast)*Run;
        }
        internal long StartBy(float length,long by)
        {
            if (by<=T) return T;
            // Invert Reach backwards from the deadline. Sprint keeps ticking
            // during a cast; don't budget a full-speed run after it falls off.
            float tail=Math.Max(0,by-Math.Max(T,sprintUntil))*Run;
            if (sprintUntil<=T || tail>=length) return by-(long)Math.Ceiling(length/Run);
            return Math.Min(by,sprintUntil)-(long)Math.Ceiling((length-tail)/Sprint);
        }
        internal Vector2 WalkAt(Vector2 from,Vector2 to,long at,Vector2? bend=null,Vector2? bend2=null,long? depart=null)
        {
            float budget=Reach(at,depart);
            static bool Advance(ref Vector2 p,Vector2 end,ref float left)
            {
                Vector2 delta=end-p;
                float length=delta.Length();
                if (length>left) { p+=delta*(left/length); return false; }
                p=end; left-=length; return true;
            }
            if (bend is Vector2 a && !Advance(ref from,a,ref budget)) return from;
            if (bend2 is Vector2 b && !Advance(ref from,b,ref budget)) return from;
            Advance(ref from,to,ref budget);
            return from;
        }
        internal Dps? Slot;
        internal long Age => T-Start;
        // An extra caster filling M2 still hits at range; never infer personal
        // assignments from that fact. A missing position is not a contradiction.
        internal bool Ranged => Job is 23 or 31 or 38 || CanLB(Duty.Caster,Job);
        internal bool SlotConflict {
            get {
                if (Practice || Me==0) return false;
                if (Slot is not Dps slot) return true;
                int chosen=4+(int)slot;
                if (Seats[chosen]!=0 && Seats[chosen]!=Me) return true;
                for (int i=4;i<8;i++) if (i!=chosen && Seats[i]==Me) return true;
                return false;
            }
        }
        internal long RaisedAt;
        internal Cue? Previous;
        internal void ObserveLife(bool dead)
        {
            if (dead) { Lost=true; RaisedAt=0; Previous=null; }
            else if (Lost && RaisedAt==0) RaisedAt=T;
        }
        internal bool Witnessed(long at) => !Dead(Me) && (!Lost || RaisedAt>0 && at>=RaisedAt);
        internal bool ImmuneAt(long due) => due>=T &&
            (Covers(160,due) || Covers(1209,due));
        bool Covers(uint id,long due) => statuses.TryGetValue((Me,id),out var buff) &&
            buff.End!=long.MaxValue && buff.End>due;
        // Callers recheck their current assignment, hazards and deadline.
        // A shorter alternative alone never invalidates an existing walk.
        internal bool Retain(WalkId walk,out Vector2 prior)
        {
            prior=default;
            if (walk==WalkId.None || Previous is not { To:Vector2 p,Bend:null,MarkerOnly:false } last ||
                last.Walk!=walk || p==Here || last.Due>0 && last.Due<T) return false;
            prior=p;
            return true;
        }
        internal readonly List<Actor> Actors=new(48),Party=new(8);
        internal readonly Dictionary<uint,CombatRole> Roles=new(8);
        readonly Dictionary<uint,float> health=new(8);
        readonly Dictionary<(uint,uint),(int Stacks,long End)> statuses=new();
        // Effects and draws can arrive between object snapshots. A clock
        // tick alone is never a new sample of the party's health.
        internal long HealthRevision { get; private set; }
        internal void SetHealth(uint id,float fraction)
        {
            health[id]=fraction;
            HealthRevision++;
        }
        internal float Health(uint id) => health.GetValueOrDefault(id);
        // A zero-HP snapshot can precede the death flag. Missing HP is not a KO.
        internal bool KnockedOut(uint id) => Dead(id) || health.TryGetValue(id,out float hp) && hp==0;
        internal void SetStatus(uint who,uint id,int stacks,float remaining=10)
        {
            long end=remaining>0 && remaining<10000 ? T+(long)(remaining*1000):long.MaxValue;
            if (stacks<=0) statuses.Remove((who,id));
            else statuses[(who,id)]=(stacks,end);
            if (id==50 && who==Me) sprintUntil=stacks>0 && end!=long.MaxValue ? end : 0;
        }
        internal int Status(uint who,uint id) => statuses.TryGetValue((who,id),out var s) && s.End>T?s.Stacks:0;
        internal float Remaining(uint who,uint id) => statuses.TryGetValue((who,id),out var s) && s.End!=long.MaxValue?
            Math.Max(0,s.End-T)*.001f:0;
        internal void ClearSnapshot()
        {
            Party.Clear(); Actors.Clear(); health.Clear(); HealthRevision++; Roles.Clear(); statuses.Clear(); sprintUntil=0;
        }
        internal int Seat(uint id)
        {
            if (id==0) return -1;
            int i=Array.IndexOf(Seats,id);
            return i>=0 && Array.LastIndexOf(Seats,id)==i?i:-1;
        }
        internal int Rank(uint id)
        {
            if (id==0 || Slot is not Dps slot || SlotConflict || Seats[4+(int)slot]!=Me || InvalidSeat(Seats)>=0) return -1;
            int index=Array.IndexOf(Seats,id);
            if (index<0 || Practice) return index;
            return C.Gaols switch {
                Priority.Tanks_Healers_DPS => index,
                Priority.Tanks_DPS_Healers => index switch { <2=>index, <4=>index+4, _=>index-2 },
                Priority.Melees_Tanks_Ranged_Healers => index switch { <2=>index+2, <4=>index+4, <6=>index-4, _=>index-2 },
                Priority.Melees_Tanks_Healers_Ranged => index switch { <4=>index+2, <6=>index-4, _=>index },
                Priority.Custom when ValidOrder(C.Order) => Array.IndexOf(C.Order,(SeatName)index),
                _=>-1
            };
        }
        internal bool IsDps(uint id) => Roles.TryGetValue(id,out var r)?r==CombatRole.DPS:Seat(id)>=4;
        internal bool IsTank(uint id) => Roles.TryGetValue(id,out var r)?r==CombatRole.Tank:Seat(id) is 0 or 1;
        internal Vector2? AtIncludingKO(uint id)
        {
            if (id==Me) return Here;
            foreach (var p in Party) if (p.Id==id) return p.Pos;
            return null;
        }
        internal Vector2? At(uint id)
        {
            if (id==Me && !Dead(id)) return Here;
            foreach (var p in Party) if (p.Id==id && !p.Dead) return p.Pos;
            foreach (var p in Actors) if (p.Id==id && !p.Dead) return p.Pos;
            return null;
        }
        internal bool Dead(uint id)
        {
            foreach (var p in Party) if (p.Id==id) return p.Dead;
            foreach (var p in Actors) if (p.Id==id) return p.Dead;
            return false;
        }
        internal Actor? Find(uint baseId)
        {
            Actor? first=null;
            foreach (var a in Actors) {
                if (a.Base!=baseId || a.Dead) continue;
                if (a.Targetable) return a;
                first??=a;
            }
            return first;
        }
    }

    // Splatoon discovers PriorityData on the script, not inside Config. The
    // same list drives the entry editor, preflight and live gaol ranking.
    sealed class PartyPriority : PriorityData
    {
        readonly PriorityList order=new() {
            IsRole=true,List=[new(){Role=RolePosition.T1},new(){Role=RolePosition.T2},
                new(){Role=RolePosition.H1},new(){Role=RolePosition.H2},new(){Role=RolePosition.M1},
                new(){Role=RolePosition.M2},new(){Role=RolePosition.R1},new(){Role=RolePosition.R2}]
        };
        internal PartyPriority() => PriorityLists.Add(order);
        public override int GetNumPlayers() => order.List.Count;
        internal void Resolve(Span<uint> seats,IEnumerable<IPlayerCharacter> party)
        {
            Span<uint> ids=stackalloc uint[8];
            for (int i=0;i<8;i++) {
                var row=order.List[i];
                ids[i]=row.ResolveByRole(row.Role)?.IGameObject?.EntityId??0;
            }
            seats.Clear();
            foreach (var pc in party) {
                for (int i=0;i<8;i++) if (ids[i]==pc.EntityId && pc.GetRole()==Role(i)) seats[i]=ids[i];
            }
        }
    }
    readonly PartyPriority priority=new();
    static CombatRole Role(int i) => i<2?CombatRole.Tank:i<4?CombatRole.Healer:CombatRole.DPS;
    static readonly uint[] BotJobs=[21,19,24,28,22,20,23,25];
    static readonly string[] BotNames=["Warrior","Paladin","White Mage","Scholar","Dragoon","Monk","Bard","Black Mage"];
    static bool SoloSeats(Dps slot,uint me,Span<uint> roster)
    {
        if (Svc.Party.Length!=8 || Svc.Party[0]?.EntityId!=me) return false;
        for (int i=0,j=1;i<8;i++) {
            if (i==4+(int)slot) { roster[i]=me; continue; }
            var bot=Svc.Party[j++];
            if (bot==null || bot.ClassJob.RowId!=BotJobs[i] || bot.Name.ToString()!=BotNames[i]) return false;
            roster[i]=bot.EntityId;
        }
        return InvalidSeat(roster)<0;
    }

    static int InvalidSeat(ReadOnlySpan<uint> ids)
    {
        for (int i=0;i<8;i++) if (ids[i]==0 || ids[..i].Contains(ids[i])) return i;
        return -1;
    }
    static Dps? Position(LiveDps choice,ReadOnlySpan<uint> ids,uint me)
    {
        if (choice!=LiveDps.Auto)
            return choice is >=LiveDps.M1 and <=LiveDps.R2 ? (Dps)((int)choice-1) : null;
        int own=ids.IndexOf(me);
        return me==0 || own<4 || ids.LastIndexOf(me)!=own ? null : (Dps)(own-4);
    }
    Dps? PositionSettings(Config c)
    {
        Span<uint> ids=stackalloc uint[8];
        if (Svc.ClientState.TerritoryType==179) {
            var before=c.Slot;
            ImGuiEx.EnumCombo("AnoMech DPS slot",ref c.Slot);
            if (before!=c.Slot) OnReset();
            ImGui.TextUnformatted(BasePlayer is { } solo && SoloSeats(c.Slot,solo.EntityId,ids)
                ? "Solo roster matched." : "Match the AnoMech position. Use standard bots.");
            return null;
        }

        ImGuiEx.EnumCombo("DPS position",ref c.LiveSlot);
        if (c.LiveSlot==LiveDps.Auto) ImGui.TextUnformatted("Auto · follow /splatoon p");
        if (inPull && f.Slot is Dps locked && f.Me==BasePlayer?.EntityId) {
            ImGui.TextUnformatted($"Locked: {locked} · changes apply next pull.");
            if (!rosterLocked) ImGui.TextUnformatted("Check /splatoon p · assignments incomplete or mismatched.");
            return locked;
        }
        if (BasePlayer is not { } me || Svc.Party.Length!=8) {
            ImGui.TextUnformatted("Join a full party to verify assignments.");
            return null;
        }
        priority.Resolve(ids,Controller.GetPartyMembers());
        int bad=InvalidSeat(ids);
        var slot=Position(c.LiveSlot,ids,me.EntityId);
        if (slot!=null) ImGui.TextUnformatted($"Current: {slot}");
        if (bad>=0) ImGui.TextUnformatted(ids[bad]==0
            ? $"Check /splatoon p · missing or wrong role for {(SeatName)bad}."
            : $"Check /splatoon p · {(SeatName)bad} duplicates another player.");
        else if (slot is not Dps chosen || ids[4+(int)chosen]!=me.EntityId)
            ImGui.TextUnformatted("Check /splatoon p · your DPS position does not match.");
        return slot;
    }

    readonly Frame f=new();
    readonly Encounter guide=new();
    readonly Dictionary<uint,Actor> previous=new(48);
    readonly List<Signal> observations=new(48);
    readonly Dictionary<uint,Signal> casts=new(32);
    readonly HashSet<uint> pendingRemovals=new();
    uint ultimaLink;
    uint zone;
    long last=-1,wall,snapshotAt,seatsAt;
    bool replay,betweenPulls,inPull,rosterLocked;
    float speed;
    public override void OnReset()
    {
        zone=Svc.ClientState.TerritoryType;
        snapshotAt=seatsAt=0; last=-1; betweenPulls=inPull=rosterLocked=false;
        f.Slot=null;
        guide.Reset(f); previous.Clear(); observations.Clear(); casts.Clear();
        mitReady=mitSoundUntil=0;
        mitLabel=default;
        pendingRemovals.Clear(); ultimaLink=0;
        f.ClearSnapshot(); Array.Clear(f.Seats); f.Me=0;
        Hide(f);
    }
    public override void OnEnable() => Svc.PluginInterface.UiBuilder.Draw+=DrawMitigation;
    public override void OnDisable()
    {
        Svc.PluginInterface.UiBuilder.Draw-=DrawMitigation;
        OnReset();
    }
    public override void OnCombatStart()
    {
        // A drill opener can precede the first combat flag.
        if (betweenPulls || guide.Current is Phase.None or Phase.Done || zone!=Svc.ClientState.TerritoryType) OnReset();
        if (zone==777) {
            // Read again even if the final swap was inside the pre-pull refresh interval.
            inPull=true; rosterLocked=false; seatsAt=0; f.Slot=null;
            Ready(Now());
        }
    }
    public override void OnCombatEnd() { OnReset(); betweenPulls=true; }
    public override void OnDirectorUpdate(DirectorUpdateCategory category)
    {
        if (category==DirectorUpdateCategory.Wipe) OnCombatEnd();
        else if (category is DirectorUpdateCategory.Commence or DirectorUpdateCategory.Recommence) OnReset();
    }
    public override void OnMessage(string message)
    {
        if (Svc.ClientState.TerritoryType!=179) return;
        if (message.StartsWith("[AnoMech] Starting:",StringComparison.Ordinal)) OnReset();
        else if (message.StartsWith("[AnoMech] Run failed:",StringComparison.Ordinal)) OnCombatEnd();
    }

    // The recorder exposes PositionMs in seconds on this client. Freeze
    // countdowns on pause and discard old assignments when seeking.
    unsafe long Now()
    {
        if (zone!=Svc.ClientState.TerritoryType) OnReset();
        if (zone is not (777 or 179)) return -1;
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
        return betweenPulls?-1:t;
    }

    bool Ready(long now)
    {
        if (now<0 || BasePlayer is not { } me || me.GetRole()!=CombatRole.DPS) return false;
        if (f.Me!=0 && f.Me!=me.EntityId) OnReset();
        f.T=now; f.Practice=zone==179; f.Replay=replay;
        if (f.Me==0) f.C=C;
        f.Here=Xz(me.Position); f.Me=me.EntityId; f.Job=me.ClassJob.RowId;
        f.ObserveLife(me.IsDead);
        if (f.Practice) {
            if ((uint)f.C.Slot>=4) return false;
            f.Slot=f.C.Slot;
            if (now>=seatsAt) {
                seatsAt=now+250;
                if (!SoloSeats(f.C.Slot,f.Me,f.Seats)) Array.Clear(f.Seats);
            }
            return f.Seats[4+(int)f.C.Slot]==f.Me;
        }
        // A mid-fight reload or recorder seek may have no combat-start callback.
        if (!inPull && (Svc.Condition[ConditionFlag.InCombat] || guide.Current!=Phase.None)) {
            inPull=true; seatsAt=0; f.Slot=null;
        }
        if (!rosterLocked && now>=seatsAt) {
            seatsAt=now+250;
            priority.Resolve(f.Seats,Controller.GetPartyMembers());
            int bad=InvalidSeat(f.Seats);
            if (!inPull || f.Slot==null) f.Slot=Position(f.C.LiveSlot,f.Seats,f.Me);
            // Keep resolving the gaol roster without changing our personal position.
            rosterLocked=inPull && bad<0 && !f.SlotConflict;
        }
        return true;
    }
    static bool Relevant(uint id) => id is >=11073 and <=11155 or 11189 or 11190 or 11288 or 11289 or
        >=11295 and <=11298 or 11448 or >=11475 and <=11477 or 11508 or 11509 or 11517 or 11596 or 11597 or 11704 or 461;
    static bool RelevantStatus(uint id) => id is 50 or 160 or 210 or 292 or 377 or 380 or 1195 or 1203 or 1209 or 1510 or >=1525 and <=1532 or 1544 or 1578;
    static bool Ground(uint id) => id is 11073 or 11085 or 11098 or 11100 or 11105 or 11109 or 11139;
    static bool PacketPose(uint id) => id is 11091 or 11119 or 11120 or 11121 or 11134 or 11135 or 11298;
    static bool Enemy(uint id) => id is >=8722 and <=8736 or 9020;
    // Read authoritative locations only. In particular, the position of a
    // helper is NOT the target location of a ground cast.
    static Vector2? Point(Vector3 p) => Inside(Xz(p),34)?Xz(p):null;
    unsafe Signal CastData(long now,uint source,uint id,IBattleNpc? npc,Splatoon.Memory.PacketActorCast* packet=null)
    {
        // Live slide helpers can still be at their previous mechanic. Their
        // actor callbacks establish the clock only. Garuda herself and solo
        // drills can supply a provisional pose until the cast packet arrives.
        bool locked=PacketPose(id);
        bool actorPose=!locked || id==11091 || packet==null && f.Practice;
        Vector2? pos=actorPose && !Ground(id) && npc!=null?Point(npc.Position):null;
        uint target=0;
        float? angle=null;
        if (npc!=null && npc.Address!=0) {
            var info=((NativeBattleChara*)npc.Address)->GetCastInfo();
            if (info!=null && info->IsCasting && info->ActionType==1 && info->ActionId==id) {
                if (Ground(id)) pos=Point(info->TargetLocation);
                if (actorPose) angle=info->Rotation;
                if (id==11103 && packet==null) {
                    // The actor carries the locked cast bearing. CastInfo.Rotation
                    // can disagree with the packet on the next framework tick.
                    // An uninitialized/outward native sample is not a second
                    // authoritative cast of this center-crossing dash.
                    angle=((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)npc.Address)->CastRotation;
                    if (!float.IsFinite(angle.Value) || pos is Vector2 from && !Inside(from,15) &&
                        Vector2.Dot(Forward(angle.Value),Vector2.Normalize(Centre-from))<.995f)
                        angle=null;
                }
                target=(uint)info->TargetId;
                if (packet==null && info->CurrentCastTime is >0 and <=18) now-=(long)(info->CurrentCastTime*1000);
            }
        }
        if (packet!=null) {
            if (locked || Ground(id) || id==11103) pos=Point(packet->Position)??pos;
            angle=packet->Rotation;
            if (packet->TargetID!=0) target=packet->TargetID;
        }
        bool estimated=actorPose && angle==null && id is not (11141 or 11142) && npc!=null;
        if (estimated) angle=npc!.Rotation;
        if (angle is float a && !float.IsFinite(a)) angle=null;
        if (target==0xE0000000) target=0;
        return new(now,Kind.Cast,id,source,target,pos,angle,npc?.BaseId??0,EstimatedFacing:locked?packet==null:estimated);
    }
    void Submit(in Signal e)
    {
        if (e.Kind==Kind.Hit && e.Id==11081) {
            pendingRemovals.Remove(e.Source);
            if (ultimaLink==e.Source) ultimaLink=0;
        }
        if (e.Kind==Kind.Cast && e.Source!=0) {
            if (casts.TryGetValue(e.Source,out var prior) && prior.Id==e.Id && Math.Abs(prior.T-e.T)<Field.DuplicateWindow(e.Id)) {
                if (prior.Kind==Kind.Dispute) return;
                // Replace both origin and bearing on the original clock.
                // A late native poll must not dispute or complete a packet.
                bool locked=PacketPose(e.Id);
                if (locked && !prior.EstimatedFacing && e.EstimatedFacing) return;
                bool replace=locked && prior.EstimatedFacing && !e.EstimatedFacing;
                bool refine=replace || e.Rotation!=null && (prior.Rotation==null || prior.EstimatedFacing && !e.EstimatedFacing);
                if ((Ground(e.Id) || locked && !prior.EstimatedFacing) &&
                    e.Pos is Vector2 pos && prior.Pos is Vector2 old && Vector2.DistanceSquared(pos,old)>.01f ||
                    Field.Directional(e.Id) && !e.EstimatedFacing && !prior.EstimatedFacing && e.Rotation is float a && prior.Rotation is float b &&
                    a!=b && Vector2.DistanceSquared(Forward(a),Forward(b))>.0001f) {
                    // Revoke selections made from this exact snapshot as well
                    // as the floor marker. A third copy cannot restore trust.
                    if (f.C.LogChanges && guide.Current==Phase.Ifrit && e.Id is 11103 or 11105)
                        PluginLog.Information($"[UWU personal] Ifrit cast conflict {e.Id}/{e.Source:X} old={prior.Pos}/{prior.Rotation} new={e.Pos}/{e.Rotation}");
                    var dispute=prior with { Kind=Kind.Dispute };
                    casts[e.Source]=dispute;
                    guide.Event(dispute,f);
                    return;
                }
                var merged=prior with { Target=prior.Target==0?e.Target:prior.Target,Pos=replace?e.Pos:prior.Pos??e.Pos,
                    Rotation=refine?e.Rotation:prior.Rotation,EstimatedFacing=refine?e.EstimatedFacing:prior.EstimatedFacing,
                    Base=prior.Base==0?e.Base:prior.Base };
                if (merged==prior) return;
                casts[e.Source]=merged;
                guide.Event(merged,f);
                return;
            }
            casts[e.Source]=e;
        }
        guide.Event(e,f);
    }
    public override unsafe void OnStartingCast(uint source,uint id)
    {
        if (Relevant(id) && Ready(Now())) Submit(CastData(f.T,source,id,source.GetObject() as IBattleNpc));
    }
    public override unsafe void OnStartingCast(uint source,Splatoon.Memory.PacketActorCast* packet)
    {
        if (packet==null || packet->ActionType!=1 || !Relevant(packet->ActionID) || !Ready(Now())) return;
        Submit(CastData(f.T,source,packet->ActionID,source.GetObject() as IBattleNpc,packet));
    }
    public override void OnActionEffectEvent(ActionEffectSet set)
    {
        if (set.Action?.RowId is not uint id) return;
        if (id is 7549 or 7560 or 7405 or 16889 or 16012) {
            if (set.Source?.EntityId==BasePlayer?.EntityId && Ready(Now()) && !f.Practice) {
                // UWU syncs to level 70, before the physical ranged recast trait.
                mitReady=f.T+(id is 7549 or 7560?90000:120000);
                mitVisible=false;
            }
            return;
        }
        if (!Relevant(id) || !Ready(Now())) return;
        var src=set.Source;
        uint source=src?.EntityId??0;
        if (source is 0 or 0xE0000000) {
            // ECommons also copies the character. A despawn can already have
            // removed the helper or nail from the object table at effect time.
            source=set.SourceCharacter?.GameObject.EntityId??0;
            if (source==0xE0000000) source=0;
        }
        uint target=set.Target?.EntityId??(uint)set.Header.AnimationTargetId;
        uint[]? victims=null;
        if (set.TargetEffects is { Length:>0 } hits) {
            Span<uint> players=stackalloc uint[8];
            int count=0;
            foreach (var hit in hits) {
                uint who=(uint)hit.TargetID;
                if (who==0 || players[..count].Contains(who) || (f.Seat(who)<0 && who.GetObject() is not IPlayerCharacter)) continue;
                players[count++]=who;
                if (count==8) break;
            }
            if (count==1 && (target==0 || target==0xE0000000 || target==source)) target=players[0];
            if (count>1 || count==1 && target!=players[0]) victims=players[..count].ToArray();
        }
        Vector2? pos=Ground(id)?Point(set.Position):src!=null?Point(src.Position):null;
        Submit(new(f.T,Kind.Hit,id,source,target,pos,src?.Rotation,src?.BaseId??0,Targets:victims));
    }
    void Observe(Kind kind,uint source,uint id,uint target=0,int stacks=0,float remaining=0)
    {
        if (!Ready(Now())) return;
        var actor=source.GetObject();
        if (kind==Kind.Link && id==4) {
            if (actor is IPlayerCharacter) return;
            pendingRemovals.Remove(source);
            if (guide.Current is Phase.Annihilation or Phase.Suppression) ultimaLink=source;
        }
        Submit(new(f.T,kind,id,source,target,actor!=null?Point(actor.Position):null,actor?.Rotation,actor?.BaseId??0,stacks,remaining));
    }
    public override void OnTetherCreate(uint source,uint target,uint data2,uint data3,uint data5)
    {
        if (data3 is 1 or 4 or 9 or 17) Observe(Kind.Link,source,data3,target);
    }
    public override void OnTetherRemoval(uint source,uint data2,uint data3,uint data5)
    {
        if (data3==4) {
            // Splatoon does not supply the old target. Resolve after this
            // frame's link changes, before drawing any handoff instruction.
            if (guide.Current==Phase.Garuda || source==ultimaLink) pendingRemovals.Add(source);
        } else if (data3 is 1 or 9 or 17) Observe(Kind.Unlink,source,data3);
    }
    static unsafe uint MesohighHolder(IBattleNpc? npc)
    {
        if (npc==null || npc.BaseId is not (8722 or 8723) || npc.Address==0) return 0;
        uint holder=0;
        foreach (var link in ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)npc.Address)->Vfx.Tethers) {
            if (link.Id!=4) continue;
            uint id=link.TargetId.ObjectId;
            if (id is 0 or 0xE0000000) continue;
            if (holder!=0 && holder!=id || id.GetObject() is not IPlayerCharacter { IsDead:false }) return 0;
            holder=id;
        }
        return holder;
    }
    void ResolveRemovals()
    {
        foreach (uint source in pendingRemovals) {
            if (guide.Current!=Phase.Garuda && source!=ultimaLink) continue;
            var npc=source.GetObject() as IBattleNpc;
            uint holder=MesohighHolder(npc);
            if (holder==0 && source==ultimaLink) ultimaLink=0;
            Submit(new(f.T,holder==0?Kind.Unlink:Kind.Link,4,source,holder,
                npc!=null?Point(npc.Position):null,Base:npc?.BaseId??0));
        }
        pendingRemovals.Clear();
    }
    public override void OnActorControl(uint sourceId,uint command,uint p1,uint p2,uint p3,uint p4,
        uint p5,uint p6,uint p7,uint p8,ulong targetId,byte replaying)
    {
        if (command==34 && p1 is 16 or 117) Observe(Kind.Icon,sourceId,p1,sourceId);
        if (command==407 && p1 is >=7737 and <=7748 or 1097 or 1411 or 1412) Observe(Kind.Timeline,sourceId,p1);
    }
    public override void OnVFXSpawn(uint target,string path)
    {
        if (path=="vfx/lockon/eff/d1014trg_a0h.avfx") Observe(Kind.Icon,target,16,target);
        else if (path=="vfx/lockon/eff/bahamut_kakyu_target_t01i.avfx") Observe(Kind.Icon,target,117,target);
    }
    public override void OnGainBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (RelevantStatus(status.StatusId)) Observe(Kind.Gain,sourceId,status.StatusId,sourceId,Math.Max(1,(int)status.Param),status.RemainingTime);
    }
    public override void OnUpdateBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status) => OnGainBuffEffect(sourceId,status);
    public override void OnRemoveBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (RelevantStatus(status.StatusId)) Observe(Kind.Lose,sourceId,status.StatusId,sourceId);
    }

    void Member(IPlayerCharacter pc)
    {
        uint who=pc.EntityId;
        if (!f.Roles.TryAdd(who,pc.GetRole())) return;
        f.Party.Add(new(who,0,Xz(pc.Position),pc.Rotation,pc.IsDead));
        if (pc.MaxHp!=0) f.SetHealth(who,(float)pc.CurrentHp/pc.MaxHp);
        foreach (var s in pc.StatusList) if (RelevantStatus(s.StatusId))
            f.SetStatus(who,s.StatusId,Math.Max(1,(int)s.Param),s.RemainingTime);
    }
    void ActorSeen(in Actor a)
    {
        f.Actors.Add(a);
        if (!previous.Remove(a.Id,out var old) || old.Base!=a.Base || old.Dead!=a.Dead) {
            if (!a.Dead) observations.Add(new(f.T,Kind.Spawn,a.Base,a.Id,Pos:a.Pos,Rotation:a.Rotation,Base:a.Base));
            else if (old.Id!=0) observations.Add(new(f.T,Kind.Despawn,a.Base,a.Id,Pos:a.Pos,Rotation:a.Rotation,Base:a.Base));
        }
    }
    unsafe void Snapshot(IPlayerCharacter me)
    {
        f.ClearSnapshot(); observations.Clear();
        Member(me);
        foreach (var p in Controller.GetPartyMembers()) Member(p);
        if (f.Practice) {
            foreach (var bot in Svc.Party) {
                if (bot.EntityId==me.EntityId) continue;
                if (!f.Roles.ContainsKey(bot.EntityId) && bot.EntityId.GetObject() is IPlayerCharacter pc) Member(pc);
                foreach (var s in bot.Statuses) if (RelevantStatus(s.StatusId))
                    f.SetStatus(bot.EntityId,s.StatusId,Math.Max(1,(int)s.Param),s.RemainingTime);
            }
        }
        foreach (var obj in Svc.Objects) {
            uint kind=obj.BaseId;
            if (kind is 0x1E8F68 or 0x1EA988 or 0x1EA989 && obj is IEventObj pool) {
                if (pool.Struct()->EventState!=7 && Point(pool.Position) is Vector2 p)
                    ActorSeen(new(pool.EntityId,kind,p,pool.Rotation));
                continue;
            }
            if (!Enemy(kind) || obj is not IBattleNpc npc) continue;
            uint who=npc.EntityId;
            if (Point(npc.Position) is Vector2 at) {
                var actor=new Actor(who,kind,at,npc.Rotation,npc.IsDead,npc.IsTargetable,
                    kind==8722 ? (uint)npc.TargetObjectId : 0);
                foreach (var s in npc.StatusList) if (RelevantStatus(s.StatusId))
                    f.SetStatus(who,s.StatusId,Math.Max(1,(int)s.Param),s.RemainingTime);
                ActorSeen(actor);
                if (kind is 8722 or 8730 or 8727 or 8734) guide.Primal(actor,npc.CurrentHp,f);
            }
            // Recover casts already running on a replay seek, zone load or
            // missed packet. Use original start, not the time of the scan.
            if (npc.Address==0 || !npc.IsCasting) continue;
            var info=((NativeBattleChara*)npc.Address)->GetCastInfo();
            if (info!=null && info->IsCasting && info->ActionType==1 && Relevant(info->ActionId))
                observations.Add(CastData(f.T,who,info->ActionId,npc));
        }
        foreach (var a in previous.Values) if (!a.Dead) {
            observations.Add(new(f.T,Kind.Despawn,a.Base,a.Id,Pos:a.Pos,Rotation:a.Rotation,Base:a.Base));
            casts.Remove(a.Id);
        }
        previous.Clear();
        foreach (var a in f.Actors) previous[a.Id]=a;
        foreach (var e in observations) Submit(e);
    }
    public override void OnUpdate()
    {
        if (!Ready(Now()) || BasePlayer is not { } me) {
            if (zone==179 && !betweenPulls && guide.Current!=Phase.None) OnReset();
            Hide(f); return;
        }
        if (guide.Current==Phase.Done) { Hide(f); return; }
        if (f.T>=snapshotAt) {
            Snapshot(me);
            snapshotAt=f.T+(guide.Current==Phase.None?125:40);
        }
        if (pendingRemovals.Count!=0) ResolveRemovals();
        var cue=guide.Read(f);
        if (me.IsDead || f.Status(f.Me,292)>0 || f.Status(f.Me,1510)>0 || !Inside(f.Here,22)) { Hide(f); return; }
        Render(cue,f);
        if (me.CurrentHp!=0) ShowMitigation(cue?.Badge!=null);
    }

    const uint Mint=0xFFE1FF5A, Ink=0xFF211208, Amber=0xFF45CCFF, Pink=0xFFD85BFF, Green=0xFF79EF6C, Red=0xFF5353FF;
    const uint Yellow=0xFF00FFFF, Black=0xFF000000, TetherGold=0xFF38F5FF;
    public override void OnSetup()
    {
        Controller.RegisterElement("TetherOutline",new Element(2) { Enabled=false,radius=0,thicc=22,color=Ink });
        Controller.RegisterElement("TetherHighlight",new Element(2) { Enabled=false,radius=0,thicc=14,color=TetherGold });
        Register("TetherGrabOutline",Ink,14);
        Register("TetherGrab",TetherGold,8);
        Register("AfterOutline",Ink,13);
        Register("After",Pink,7);
        Register("NailOutline",Ink,14,1.35f);
        Register("Nail",Green,8,1.35f);
        Register("Outline",Ink,11);
        Register("Move",Mint,6);
        Register("Message",Amber,0);
        Register("Gaol",Amber,0);
        Controller.RegisterElement("GapBearing",new Element(2) {
            Enabled=false, radius=0, thicc=6, color=0xFFFFB858, tether=false, LineEndA=LineEnd.Arrow
        });
    }
    void Register(string name,uint color,float width,float radius=.55f) => Controller.RegisterElement(name,new Element(0) {
        Enabled=false,radius=width==0?0:radius,Filled=false,thicc=width,color=color,
        overlayTextColor=color,overlayBGColor=0xED211208,overlayVOffset=name=="Nail"?3.2f:width==0?1.8f:.9f,overlayFScale=1.1f
    });
    static Vector3 GroundPoint(Vector2 p) => new(p.X,0,p.Y);
    // The encounter supplies the duty. Only actual endpoints can color a
    // line; a predicted flank or an old holder isn't a physical tether.
    enum TetherArt { None, Line, Grab }
    TetherArt DrawTether(in Cue cue,Frame frame)
    {
        var link=cue.Line;
        if (!frame.C.TetherHighlight || link.Duty is not (LineDuty.Take or LineDuty.Owned) ||
            link.Source==0 || link.Holder==0 || (link.Duty==LineDuty.Owned)!=(link.Holder==frame.Me) ||
            frame.KnockedOut(link.Holder) || frame.Dead(link.Source) ||
            (link.Origin??frame.At(link.Source)) is not Vector2 from || !Inside(from,34) ||
            frame.At(link.Holder) is not Vector2 to || !Inside(to,22) || Vector2.DistanceSquared(from,to)<.01f ||
            !Controller.TryGetElementByName("TetherHighlight",out var line) ||
            !Controller.TryGetElementByName("TetherOutline",out var outline)) return TetherArt.None;

        var start=GroundPoint(from); var end=GroundPoint(to);
        line.SetRefPosition(start); outline.SetRefPosition(start);
        line.SetOffPosition(end); outline.SetOffPosition(end);
        line.Enabled=outline.Enabled=true;
        if (link.Duty!=LineDuty.Take || cue.MarkerOnly || link.Contact is not Vector2 contact ||
            !Inside(contact) || Segment(contact,from,to)>.1f ||
            !Controller.TryGetElementByName("TetherGrab",out var ring)) return TetherArt.Line;

        float radius=.9f-.15f*MathF.Cos(frame.T%800*(MathF.PI/400));
        // At a close catch, lift the label, not the intercept itself.
        ring.overlayVOffset=Vector2.DistanceSquared(frame.Here,contact)<4 ||
            cue.To is Vector2 goal && Vector2.DistanceSquared(goal,contact)<4 ? 3.6f : .9f;
        Show("TetherGrabOutline",contact,"",Ink,radius:radius);
        Show("TetherGrab",contact,"GRAB HERE",TetherGold,radius:radius);
        return TetherArt.Grab;
    }
    void Show(string id,Vector2 p,string text,uint color,bool line=false,uint? stroke=null,float? radius=null)
    {
        if (!Controller.TryGetElementByName(id,out var e)) return;
        if (stroke is uint tint) e.color=tint;
        if (radius.HasValue) e.radius=radius.Value;
        e.Enabled=true; e.tether=line; e.LineEndA=line && id=="Move"?LineEnd.Arrow:default;
        e.SetRefPosition(GroundPoint(p)); e.overlayText=text; e.overlayTextColor=color;
    }
    void Alert(string id,Vector2 here,string text,uint foreground,uint background,float scale,float height)
    {
        if (!Controller.TryGetElementByName(id,out var e)) return;
        e.SetRefPosition(GroundPoint(here));
        e.overlayText=text; e.overlayTextColor=foreground; e.overlayBGColor=background;
        e.overlayFScale=scale; e.overlayVOffset=height; e.Enabled=true;
    }

    static (uint Id,string Name,uint Debuff) MitigationSkill(uint job,Dps slot) => job switch {
        23 => (7405,"TROUBADOUR",0),
        31 => (16889,"TACTICIAN",0),
        38 => (16012,"SHIELD SAMBA",0),
        _ when slot!=Dps.R1 && CanLB(Duty.Melee,job) => (7549,"FEINT",1195),
        _ when slot!=Dps.R1 && CanLB(Duty.Caster,job) => (7560,"ADDLE",1203),
        _ => (0,"",0)
    };
    long mitReady,mitSoundUntil;
    (uint Skill,uint Boss,int Tick) mitLabel;
    string mitText="";
    bool mitVisible,mitGaol;
    const int MitWarning=10000;
    void ShowMitigation(bool gaol)
    {
        if (f.Practice || !f.C.Mitigation || f.Slot is not Dps slot ||
            guide.Mitigation.Window(f.T,slot) is not MitWindow w || mitReady>=w.Until ||
            mitReady-f.T>MitWarning || f.SlotConflict) return;
        var skill=MitigationSkill(f.Job,slot);
        if (skill.Id==0) return;
        long press=Math.Max(mitReady,w.At);
        if (skill.Debuff!=0 && w.Boss!=0) {
            if (guide.MitigationTarget(f,w.Boss) is not {Targetable:true} target) return;
            // Don't spend another Feint/Addle over the same coverage.
            if (f.Status(target.Id,skill.Debuff)>0) {
                float left=f.Remaining(target.Id,skill.Debuff);
                if (left<=0) return;
                press=Math.Max(press,f.T+(long)Math.Ceiling(left*1000));
            }
        }
        if (press>=w.Until || press-f.T>MitWarning) return;
        int tick=press>f.T?(int)((press-f.T+99)/100):0;
        if (mitLabel!=(skill.Id,w.Boss,tick)) {
            string target=skill.Debuff!=0 && w.Boss==8731?" NAIL":"";
            mitText=tick==0?$"{skill.Name}{target} NOW":$"{skill.Name}{target} · {tick/10}.{tick%10}s";
            mitLabel=(skill.Id,w.Boss,tick);
        }
        mitGaol=gaol;
        mitVisible=true;
        if (tick==0 && f.T>=mitSoundUntil) {
            mitSoundUntil=w.Until;
            if (f.C.MitigationSound && !f.Replay) FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.PlayChatSoundEffect(1);
        }
    }
    const float GaolHeight=4.4f;
    unsafe void DrawMitigation()
    {
        if (!mitVisible) return;
        if (!f.C.Mitigation || BasePlayer is not { IsDead:false, CurrentHp:>0 } me || me.EntityId!=f.Me ||
            me.ClassJob.RowId!=f.Job || Svc.ClientState.TerritoryType!=zone) {
            mitVisible=false;
            return;
        }
        bool now=mitLabel.Tick==0;
        float scale=f.C.MitSize switch {
            MitigationSize.Compact=>now?1.5f:1.2f,
            MitigationSize.Large=>now?2.2f:1.9f,
            _=>now?1.8f:1.5f
        };
        var view=ImGui.GetMainViewport();
        float fontSize=ImGui.GetFontSize(), ui=fontSize/16f;
        var pad=new Vector2(9,4)*ui;
        var min=view.Pos+new Vector2(4*ui);
        var available=view.Size-2*(min-view.Pos+pad);
        if (available.X<=0 || available.Y<=0) return;
        var measure=ImGui.CalcTextSize(mitText);
        scale=MathF.Min(scale,MathF.Min(available.X/measure.X,available.Y/measure.Y));
        var size=measure*scale+2*pad;
        var max=min+available-measure*scale;

        var feet=me.Position;
        bool haveBottom=Svc.GameGui.WorldToScreen(feet,out var bottom);
        bool haveTop=Svc.GameGui.WorldToScreen(feet+Vector3.UnitY*me.Struct()->Height,out var top);
        if (!haveTop && !haveBottom) top=bottom=view.Pos+view.Size*.5f;
        else if (!haveTop) top=bottom;
        else if (!haveBottom) bottom=top;
        float gap=Math.Clamp(f.C.MitigationGap,0,120)*ui;
        float up=top.Y-gap-size.Y, down=bottom.Y+gap;
        // Reserve the badge's projected row as well as the model's head.
        if (mitGaol) {
            float row=Svc.GameGui.WorldToScreen(GroundPoint(f.Here)+Vector3.UnitY*GaolHeight,out var badge)
                ? badge.Y : top.Y-gap;
            up=Math.Min(up,row-32*ui-size.Y);
            down=Math.Max(down,row+32*ui);
        }
        bool above=haveTop || !haveBottom;
        if (above && up<min.Y && down<=max.Y) above=false;
        else if (!above && down>max.Y && up>=min.Y) above=true;
        var pos=new Vector2((above?top.X:bottom.X)-size.X*.5f,above?up:down);
        pos=Vector2.Clamp(pos,min,max);
        var draw=ImGui.GetForegroundDrawList(view);
        draw.AddRectFilled(pos,pos+size,now?Yellow:Amber,5*ui);
        draw.AddText(ImGui.GetFont(),fontSize*scale,pos+pad,Black,mitText);
    }
    // A bend changes only the path, never the destination or the instruction.
    readonly List<(Element Border,Element Line)> strokes=new(3);
    void DrawRoute(Vector2 here,in Cue c,uint color)
    {
        Span<Vector2> points=stackalloc Vector2[3];
        int n=0;
        if (c.Bend is Vector2 a) points[n++]=a;
        if (c.Bend2 is Vector2 b) points[n++]=b;
        points[n++]=c.To!.Value;
        for (int i=0;i<n;i++) {
            if (i==strokes.Count) {
                var border=new Element(2) {radius=0,thicc=i==0?14:6,color=Ink};
                var stroke=new Element(2) {radius=0,thicc=i==0?8:3,color=Mint,LineEndA=i==0?LineEnd.Arrow:default};
                Controller.RegisterElement($"RouteOutline{i}",border);
                Controller.RegisterElement($"Route{i}",stroke);
                strokes.Add((border,stroke));
            }
            var (outline,line)=strokes[i];
            outline.SetRefPosition(GroundPoint(points[i])); line.SetRefPosition(GroundPoint(points[i]));
            outline.SetOffPosition(GroundPoint(here)); line.SetOffPosition(GroundPoint(here));
            line.color=color;
            outline.Enabled=line.Enabled=true;
            here=points[i];
        }
    }
    enum Timer { None, Hit, Cast, Go }
    Timer lastTimer;
    bool lastHoldLabel;
    Vector2? previewed,lastTo,lastBend,lastBend2;
    string? lastText,previewText;
    NailFocus? lastFocus;
    int nailTick;
    string nailLabel="";
    bool holding;
    int lastYards,pendingYards,lastTick;
    long pendingAt;
    string label="";
    // Record decisions rather than timer ticks, yards or the movement of
    // a tether's endpoints. The grab point is part of the decision.
    readonly record struct Shown(Dps? Slot,Phase Phase,string Text,Vector2? To,bool Arrow,bool Arrived,bool Hold,
        bool Marker,bool Urgent,bool Action,Timer Clock,Vector2? Bend,Vector2? Bend2,Vector2? Next,string? After,
        Vector2? Bearing,NailFocus? Focus,bool NailWait,string? Badge,LineDuty Duty,uint Source,uint Holder,
        TetherArt Highlight,Vector2? Contact);
    Shown? logged;
    long loggedDue;
    void Hide(Frame frame)
    {
        frame.Previous=null;
        if (lastText!=null) Controller.Hide();
        if (logged is Shown prior && frame.C.LogChanges)
            PluginLog.Information($"[UWU personal] {prior.Slot} {prior.Phase} {frame.T} cue ended");
        logged=null;
        mitVisible=false;
        lastText=previewText=null; lastTo=previewed=lastBend=lastBend2=null;
        lastFocus=null;
        holding=false; lastYards=pendingYards=lastTick=0;
    }
    void Preview(in Cue c,Frame frame)
    {
        long due=c.PreviewAt!=0?c.PreviewAt:c.Due;
        if (!c.MarkerOnly && frame.C.Previews && c.Later is Vector2 p && Inside(p) && Vector2.DistanceSquared(c.To??frame.Here,p)>=1 &&
            (c.Precise || c.Focus!=null || due==0 || due-frame.T>400 || (previewed==p && previewText==c.After)) &&
            Controller.TryGetElementByName("After",out var ring) && Controller.TryGetElementByName("AfterOutline",out var border)) {
            float gap=Vector2.Distance(c.To??frame.Here,p);
            border.radius=ring.radius=Math.Min(.85f,gap-.65f);
            ring.overlayVOffset=gap<2?2.3f:.9f;
            ring.color=frame.C.FollowUp switch { PreviewColor.White=>0xFFFFFFFF, PreviewColor.Gold=>0xFF37E1FF, _=>Pink };
            Show("AfterOutline",p,"",Ink);
            Show("After",p,c.After,ring.color);
            previewed=p; previewText=c.After;
        } else { previewed=null; previewText=null; }
    }
    internal void Render(Cue? value,Frame frame)
    {
        if (value is not Cue c) { Hide(frame); return; }
        if (c.To is Vector2 end && !Inside(end)) c=new("CHECK · destination outside arena");
        else if (c.Bend is Vector2 a && !Inside(a) || c.Bend2 is Vector2 b && !Inside(b))
            c=c.CheckPath("CHECK PATH");
        if (lastText!=null) Controller.Hide();
        mitVisible=false;
        Preview(c,frame);
        var highlight=DrawTether(c,frame);
        if (c.Badge is string badge) {
            bool clear=badge=="NO GAOL";
            Alert("Gaol",frame.Here,badge,clear?Mint:Black,clear?Ink:Yellow,clear?1.35f:1.65f,GaolHeight);
        }
        if (c.Focus is { } nail) {
            uint color=nail.Action==NailAction.Kill?Green:Red;
            // Surge delays the attack, not the walk to the nail.
            int remaining=frame.C.Countdowns && c.NailUnlock>frame.T ? (int)((c.NailUnlock-frame.T+99)/100) : 0;
            if (lastFocus!=nail || nailTick!=remaining) {
                nailTick=remaining;
                nailLabel=remaining==0?nail.Caption:$"{nail.Caption} {remaining/10}.{remaining%10}s";
            }
            Show("NailOutline",nail.At,"",Ink);
            Show("Nail",nail.At,nailLabel,color,stroke:color);
        }
        var here=frame.Here;
        // A short compass pointer is not a walk. Never give it a destination
        // ring, an arrival HOLD, yards, or permission to cross a live line.
        Vector2? shownGap=null;
        if (c.GapHint is Vector2 gap && Vector2.DistanceSquared(here,gap)>1 &&
            Controller.TryGetElementByName("GapBearing",out var bearing)) {
            shownGap=gap;
            var toward=gap-here;
            bearing.SetOffPosition(GroundPoint(here));
            bearing.SetRefPosition(GroundPoint(here+toward*Math.Min(1,3.5f/toward.Length())));
            bearing.Enabled=true;
        }
        bool same=c.To==lastTo && lastBend==c.Bend && lastBend2==c.Bend2;
        float allowance=c.Arrival+(same && holding?.15f:0);
        bool arrived=!c.MarkerOnly && c.To is Vector2 spot && !c.KeepMoving && c.Bend==null && Vector2.DistanceSquared(here,spot)<=allowance*allowance
            && frame.Floor.SafeAt(here,c.Due);
        // A transfer is not complete just because we reached the line. Keep
        // the action visible without a HOLD or a zero-length arrow at our feet.
        bool walk=!arrived && !c.MarkerOnly && c.To is Vector2 target && (c.Bend!=null || Vector2.DistanceSquared(here,target)>.0025f);
        // Annihilation rechecks both legs against the live orb before
        // reusing a turn. Ordinary single-stop retention rejects bends.
        frame.Previous=walk && (c.Bend==null || c.Walk==WalkId.AnnihilationMove)?c:null;
        long deadline=c.Due;
        if (walk) {
            long danger=frame.Floor.DangerAt(here);
            if (danger!=0 && (deadline==0 || danger<deadline)) deadline=danger;
        }
        bool timed=walk && deadline>0;
        // A knockback still in flight isn't part of the remaining walk.
        float length=walk && (timed || frame.C.Distances)?c.DistanceFrom(c.WalkFrom??here):0;
        int yards=frame.C.Distances?(int)MathF.Ceiling(length):0;
        long left=deadline-frame.T;
        long budget=timed?frame.Floor.CastBudget(c,length,deadline):0;
        bool urgent=walk && (c.Immediate || timed && budget<100);
        uint arrow=urgent?Amber:Mint;
        if (walk && c.Bend!=null) DrawRoute(here,c,arrow);
        string text=arrived?c.OnSpot??c.Text:c.Text;
        if (same && text==lastText && !urgent && !c.Rapid && (deadline==0 || left>400) && yards>0 && lastYards>0 && Math.Abs(yards-lastYards)==1) {
            if (pendingYards!=yards) { pendingYards=yards; pendingAt=frame.T; }
            if (frame.T-pendingAt<200) yards=lastYards;
        } else pendingYards=0;
        // One clock per instruction. Round free casting time DOWN, not up like
        // a mechanic countdown. Never advertise waiting on an immediate move.
        Timer timer=Timer.None;
        int tick=0;
        bool caster=walk && frame.C.CastWindow && CanLB(Duty.Caster,frame.Job);
        if (urgent && caster && !text.EndsWith(" now",StringComparison.OrdinalIgnoreCase)) timer=Timer.Go;
        else if (frame.C.Countdowns) {
            if (caster && !urgent) {
                if (timed && budget<=10000) { timer=Timer.Cast; tick=(int)(budget/100); }
            } else if (left is >0 and <=10000) { timer=Timer.Hit; tick=(int)((left+99)/100); }
        }
        bool holdLabel=arrived && frame.C.ArrivalHold && c.OnSpot==null && !c.ActionRequired;
        if (text!=lastText || lastYards!=yards || tick!=lastTick || timer!=lastTimer || holdLabel!=lastHoldLabel) {
            label=holdLabel && !text.Contains("HOLD",StringComparison.Ordinal)?"HOLD · "+text:text;
            if (yards>0) label+=$" · {yards}y";
            if (timer==Timer.Go) label+=" · MOVE NOW";
            else if (timer==Timer.Cast) label+=$" · cast ≤{tick/10}.{tick%10}s";
            else if (timer==Timer.Hit) label+=$" · {tick/10}.{tick%10}s";
            lastTimer=timer; lastHoldLabel=holdLabel;
        }
        if (c.To is Vector2 destination && (walk || c.MarkerOnly || c.Precise)) {
            float radius=c.Precise?.30f:.55f;
            bool line=walk && c.Bend==null;
            Show("Outline",destination,"",Ink,line,radius:radius);
            Show("Move",destination,label,c.MarkerOnly?Amber:0xFFFFFFFF,line,
                c.MarkerOnly?Amber:arrived?Green:arrow,radius);
        } else Show("Message",here,label,arrived && !c.ActionRequired?Green:Amber);
        lastYards=yards; lastTick=tick; lastTo=c.To; lastText=text; holding=arrived;
        lastBend=c.Bend; lastBend2=c.Bend2; lastFocus=c.Focus;
        if (!frame.C.LogChanges) { logged=null; return; }
        var shown=new Shown(frame.Slot,guide.Current,text,arrived && !c.Precise?null:c.To,walk,arrived,holdLabel,
            c.MarkerOnly,urgent,c.ActionRequired,timer,c.Bend,c.Bend2,previewed,previewText,
            shownGap,c.Focus,c.Focus!=null && nailTick>0,c.Badge,c.Line.Duty,c.Line.Source,c.Line.Holder,
            highlight,highlight==TetherArt.Grab?c.Line.Contact:null);
        if (logged==shown && Math.Abs(deadline-loggedDue)<100) return;
        logged=shown; loggedDue=deadline;
        string detail=c.Focus!=null?$" target={nailLabel} at={c.Focus.At:F1}" :
            shownGap is Vector2 hint?$" bearing={hint:F1} {frame.Floor.GapTrace()}" : "";
        if (c.Line.Duty!=LineDuty.None)
            detail+=$" line={c.Line.Duty} source={c.Line.Source:X} holder={c.Line.Holder:X} highlight={highlight} contact={shown.Contact:F1}";
        if (c.Badge!=null) detail+=" assignment="+c.Badge;
        if (c.Bend!=null) detail+=$" via={c.Bend:F1}";
        if (c.Bend2!=null) detail+=$" via={c.Bend2:F1}";
        PluginLog.Information($"[UWU personal] {frame.Slot} {guide.Current} {frame.T} {label} here={here:F1} to={c.To:F1} next={previewed:F1} arrow={walk} marker={c.MarkerOnly} urgent={urgent} action={c.ActionRequired} due={deadline} clock=[{timer}] after=[{previewText}]{detail}");
    }

    enum Duty { Healer, Caster, Melee }
    static Duty Required(Config c,Dps? slot) => slot==c.Caster?Duty.Caster:slot==c.Melee?Duty.Melee:Duty.Healer;
    static bool CanLB(Duty duty,uint job) => duty switch {
        Duty.Caster=>job is 25 or 27 or 35 or 42,
        Duty.Melee=>job is 20 or 22 or 30 or 34 or 39 or 41,
        _=>false
    };
    static readonly Duty[][] LightOrders=[
        [Duty.Healer,Duty.Caster,Duty.Melee],[Duty.Healer,Duty.Melee,Duty.Caster],
        [Duty.Caster,Duty.Healer,Duty.Melee],[Duty.Caster,Duty.Melee,Duty.Healer],
        [Duty.Melee,Duty.Healer,Duty.Caster],[Duty.Melee,Duty.Caster,Duty.Healer]
    ];
    internal readonly record struct MitWindow(long At,long Until,uint Boss=0);

    // NAUR General Mitigation Sheet: new role presses only. The anchors are
    // encounter effects/casts, not pull times. An observed hit ends a reminder
    // even if it beats its projected snapshot.
    internal sealed class MitigationPlan
    {
        const uint Wind=8722, Fire=8730, Nail=8731, Earth=8727, Weapon=8734;
        readonly MitWindow[] windows=new MitWindow[4];
        Phase current;
        long firstFriction, feintEnd;
        enum IfritBeat { Entry, Front, Nails, Woken, Wall, Done }
        IfritBeat fire;
        long hellfire;
        bool baitSeen;
        uint lastNail;
        int surges;
        enum TitanBeat { Entry, Busters, Gaols, Middle, Short, Six, Kart, Done }
        TitanBeat earth;
        int summons;

        internal void Reset()
        {
            Array.Clear(windows);
            current=Phase.None;
            firstFriction=feintEnd=hellfire=0;
            fire=IfritBeat.Entry;
            baitSeen=false;
            lastNail=0; surges=0;
            earth=TitanBeat.Entry;
            summons=0;
        }

        internal MitWindow? Window(long t,Dps slot)
        {
            var w=windows[(int)slot];
            return w.At<w.Until && t>=w.At-MitWarning && t<w.Until ? w : null;
        }

        void Plan(Dps slot,long until,int lead,uint boss=0) =>
            windows[(int)slot]=new(until-lead,until,boss);
        void End(Dps slot) => windows[(int)slot]=default;
        void Pair(Dps melee,long until,int lead,uint boss)
        {
            Plan(melee,until,lead,boss);
            Plan(Dps.R2,until,lead,boss);
        }

        internal void Observe(in Signal e,Phase phase,Frame f)
        {
            if (phase!=current) { Reset(); current=phase; }
            switch (phase)
            {
                case Phase.Garuda: GarudaEvent(e,f); break;
                case Phase.Ifrit: IfritEvent(e,f); break;
                case Phase.Titan: TitanEvent(e); break;
                case Phase.Predation:
                case Phase.Annihilation:
                case Phase.Suppression:
                case Phase.Finale: UltimaEvent(e); break;
            }
        }

        void GarudaEvent(in Signal e,Frame f)
        {
            long t=e.T;
            if (firstFriction==0 && e is { Kind:Kind.Hit, Id:11088 })
                Plan(Dps.R2,t+14600,2800,Wind);
            if (e.Id==11092 && e.Kind is Kind.Cast or Kind.Hit)
            {
                long shriek=t+(e.Kind==Kind.Cast ? 3000 : 0);
                if (e.Kind==Kind.Cast) Plan(Dps.R2,shriek,2800,Wind);
                else End(Dps.R2);
                firstFriction=shriek+9350;
            }
            else if (firstFriction==0) return;
            else if (e.Id==11080 && e.Kind is Kind.Cast or Kind.Hit)
            {
                long impact=t+(e.Kind==Kind.Cast ? 2000 : 0);
                if (impact>firstFriction+3000)
                {
                    if (e.Kind==Kind.Hit) End(Dps.M2);
                    else Handoff(impact);
                    return;
                }
                if (windows[(int)Dps.M1].Until==0) return;
                firstFriction=impact;
                if (e.Kind==Kind.Hit) { End(Dps.M1); End(Dps.R1); }
            }
            else
            {
                long second=windows[(int)Dps.M2].Until;
                if (e.Id==1195 && e.Kind is Kind.Gain or Kind.Lose &&
                    (e.Base==Wind || f.Find(Wind)?.Id==e.Source) && t<second)
                {
                    feintEnd=e.Kind==Kind.Lose ? t : t+(e.Remaining>0 ? (long)(1000*e.Remaining) : 10000);
                    Handoff(second);
                }
                return;
            }
            if (t<firstFriction)
            {
                // Leave a real second weave before Friction 2 after the 10s debuff.
                Plan(Dps.M1,firstFriction,5600,Wind);
                Plan(Dps.R1,firstFriction,3000);
            }
            if (f.Find(Wind) is Actor boss)
            {
                float left=f.Remaining(boss.Id,1195);
                if (left>0) feintEnd=f.T+(long)(left*1000);
            }
            Handoff(firstFriction+6150);
        }

        void Handoff(long second) =>
            windows[(int)Dps.M2]=new(Math.Max(firstFriction+4400,feintEnd),second,Wind);

        void IfritEvent(in Signal e,Frame f)
        {
            long t=e.T;
            bool cast=e.Kind==Kind.Cast;
            if (e is { Kind:Kind.Spawn, Id:Nail } or { Kind:Kind.Hit, Id:461 or 11289 } && fire<IfritBeat.Nails)
            {
                fire=IfritBeat.Nails;
                Array.Clear(windows);
            }
            if (e is { Kind:Kind.Gain, Id:1529, Base:Fire } && fire<=IfritBeat.Nails)
            {
                Array.Clear(windows);
                fire=IfritBeat.Woken;
                return;
            }
            if (e is { Kind:Kind.Icon, Id:117 } && fire==IfritBeat.Wall)
            {
                Plan(Dps.M1,t+5100,3000,Fire);
                return;
            }
            if (!cast && e.Kind!=Kind.Hit) return;
            switch (e.Id)
            {
                case 11103 or 11105 when fire==IfritBeat.Entry:
                    // Only the opener's charge/plumes authorize Hellfire. A
                    // bare 11102 (including a seek to Woken) never does.
                    if (f.Status(e.Source,1529)>0) return;
                    hellfire=t+(cast ? 10300 : e.Id==11103 ? 7300 : 6300);
                    Pair(Dps.M1,hellfire,2800,Fire);
                    break;
                case 11102 when fire<=IfritBeat.Woken:
                    Array.Clear(windows);
                    if (fire==IfritBeat.Entry && hellfire!=0 &&
                        Math.Abs(t+(cast ? 3000 : 0)-hellfire)<2000 && f.Status(e.Source,1529)==0)
                    {
                        if (cast) Pair(Dps.M1,t+3000,2800,Fire);
                        else fire=IfritBeat.Front;
                    }
                    else if (fire is IfritBeat.Nails or IfritBeat.Woken || f.Status(e.Source,1529)>0 ||
                        fire==IfritBeat.Front && hellfire!=0 && t>hellfire+30000)
                    {
                        fire=IfritBeat.Wall;
                        Plan(Dps.M1,t+(cast ? 39700 : 36700),3000,Fire);
                    }
                    else fire=IfritBeat.Front;
                    break;
                case 11095 or 11094 when fire==IfritBeat.Entry:
                    fire=IfritBeat.Front;
                    Array.Clear(windows);
                    break;
                case 11289 or 11099 when fire==IfritBeat.Nails && !baitSeen:
                    Nails(t+(e.Id==11099 && !cast ? 3200 : 5200));
                    break;
                case 11097 or 11098 when cast && fire==IfritBeat.Nails && !baitSeen:
                    baitSeen=true;
                    Nails(t);
                    break;
                case 11096 when !cast && fire==IfritBeat.Nails:
                    End(Dps.M2);
                    if (lastNail!=e.Source && ++surges==4) End(Dps.R1);
                    lastNail=e.Source;
                    break;
                case 11103 when fire==IfritBeat.Wall:
                    Plan(Dps.M1,t+(cast ? 18300 : 15300),3000,Fire);
                    break;
                case 11101 when !cast:
                    End(Dps.M1);
                    fire=IfritBeat.Done;
                    break;
            }
        }

        void Nails(long bait)
        {
            // Surge is dealt by the nail, not Ifrit. Kill times are player
            // driven: retire on actual detonations, bounded by disappearance.
            if (surges==0) windows[(int)Dps.M2]=new(bait+2600,bait+10000,Nail);
            if (surges<4) windows[(int)Dps.R1]=new(bait+8000,bait+19500);
        }

        void TitanEvent(in Signal e)
        {
            bool cast=e.Kind==Kind.Cast;
            if (!cast && e.Kind!=Kind.Hit) return;
            long t=e.T;
            switch (e.Id)
            {
                case 11152 when earth==TitanBeat.Entry:
                    Plan(Dps.M2,t+(cast ? 11100 : 8100),3000,Earth);
                    if (!cast) earth=TitanBeat.Busters;
                    break;
                case 11111:
                    earth=TitanBeat.Gaols;
                    Pair(Dps.M1,t+(cast ? 17100 : 13100),2100,Earth);
                    break;
                case 11119 when earth==TitanBeat.Gaols:
                    // Two normal fans 4.5s apart; the eighth stomp lands
                    // 7.7s after the first. Don't spend a 10s debuff early.
                    long fan=t+(cast ? 2200 : 0);
                    bool first=windows[(int)Dps.M1].Until-fan>4300;
                    Pair(Dps.M1,fan+(first ? 6600 : 2100),2100,Earth);
                    break;
                case 11110 when earth is TitanBeat.Gaols or TitanBeat.Middle or TitanBeat.Short:
                    earth=TitanBeat.Short;
                    Plan(Dps.R1,t+(cast ? 24700 : 21700),3000);
                    break;
                case 11448 when cast:
                    earth=TitanBeat.Short;
                    Plan(Dps.R1,t+12000,3000);
                    break;
                case 11119 or 11121 when earth==TitanBeat.Short:
                    Plan(Dps.R1,t+(cast ? 7400 : 5200),3000);
                    break;
                case 11288 when !cast && earth==TitanBeat.Gaols:
                    End(Dps.M1); End(Dps.R2);
                    earth=TitanBeat.Middle;
                    break;
                case 11288 when !cast && earth==TitanBeat.Short:
                    End(Dps.R1);
                    earth=TitanBeat.Six;
                    Plan(Dps.M2,t+7700,2500,Earth);
                    break;
                case 11106 when !cast:
                    if (earth==TitanBeat.Kart) Plan(Dps.M1,t+4100,1800,Earth);
                    else End(Dps.M2);
                    break;
                case 11107 when !cast && earth is TitanBeat.Six or TitanBeat.Short:
                    earth=TitanBeat.Kart;
                    Plan(Dps.M1,t+24400,1800,Earth);
                    break;
                case 11119 or 11121 when earth==TitanBeat.Kart:
                    // The x8 Feint can still be cooling down at Rock Buster.
                    // Its next assigned hit is Mountain Buster ~4s later.
                    Plan(Dps.M1,t+(cast ? 14300 : 12100),1800,Earth);
                    break;
                case 11107 when !cast && earth==TitanBeat.Kart:
                    End(Dps.M1);
                    earth=TitanBeat.Done;
                    break;
            }
        }

        void UltimaEvent(in Signal e)
        {
            bool cast=e.Kind==Kind.Cast;
            if (!cast && e.Kind!=Kind.Hit) return;
            long t=e.T;
            switch (current,e.Id)
            {
                case (Phase.Predation,11112): Plan(Dps.R1,t+11400,3000); break;
                case (Phase.Predation,11133): Plan(Dps.R1,t+(cast ? 12600 : 9400),3000); break;
                case (Phase.Predation,11134): Plan(Dps.R1,t+(cast ? 6600 : 4400),3000); break;
                case (Phase.Predation,11288): End(Dps.R1); break;
                case (Phase.Annihilation,11103): Plan(Dps.M1,t+(cast ? 14100 : 11100),3000,Weapon); break;
                case (Phase.Annihilation,11143):
                    if (cast) Plan(Dps.M1,t+4000,3000,Weapon);
                    else End(Dps.M1);
                    break;
                case (Phase.Suppression,11143):
                    Pair(Dps.M2,t+(cast ? 15300 : 11300),4500,Weapon);
                    break;
                case (Phase.Finale,11147):
                    if (cast) Pair(Dps.M2,t+5000,4500,Weapon);
                    else { End(Dps.M2); End(Dps.R2); }
                    break;
                case (Phase.Finale,11475 or 11476 or 11477):
                    // Each distinct summon occurs once. Its cast, effect and
                    // duplicate packets all describe the same primal.
                    int bit=1<<(int)(e.Id-11475);
                    if ((summons&bit)!=0) break;
                    if (BitOperations.IsPow2((uint)summons))
                        Plan(Dps.R1,t+(cast ? 10500 : 8500),2500);
                    summons|=bit;
                    break;
                case (Phase.Finale,11130): End(Dps.R1); break;
            }
        }
    }

    // The three lights are party resources. Only the selected, eligible LB
    // user can get a pickup arrow. Clear it on ANY pickup, not just our own.
    internal sealed class Encounter
    {
        internal Phase Current { get; private set; }
        internal readonly MitigationPlan Mitigation=new();
        IMechanic? model;
        // Nail detonation is assigned to the first kill, not the first actor
        // in the object table. Do not borrow a different nail's debuff.
        internal Actor? MitigationTarget(Frame frame,uint boss) =>
            boss==8731 ? (model as Ifrit)?.FirstNail(frame) : frame.Find(boss);
        readonly uint[] primary=new uint[4];
        readonly bool[] awake=new bool[4];
        Vector2? light,wallSpot;
        uint lightActor;
        Phase dropped;
        long lightUntil;
        bool waitImpact;
        long lastEvent;
        internal void Reset(Frame frame)
        {
            Current=Phase.None; model=null;
            Mitigation.Reset();
            Array.Clear(primary); Array.Clear(awake);
            light=wallSpot=null; lightActor=0; dropped=Phase.None; waitImpact=false;
            frame.Floor.Clear(); frame.Lost=false; frame.RaisedAt=0; frame.Previous=null;
        }
        void Begin(Phase next,long start,Frame frame)
        {
            if (next<=Current) return;
            Current=next; frame.Start=start; lastEvent=frame.T;
            frame.Lost=frame.Dead(frame.Me); frame.RaisedAt=0; frame.Previous=null;
            if (next>Phase.Lahabrea) light=null;
            if (next!=Phase.Titan) waitImpact=false;
            model=next switch {
                Phase.Garuda=>new Garuda(), Phase.Ifrit=>new Ifrit(), Phase.Titan=>new Titan(),
                Phase.Lahabrea=>new Intermission(), Phase.Predation=>new Predation(),
                Phase.Annihilation=>new Annihilation(), Phase.Suppression=>new Suppression(),
                Phase.Finale=>new Finale(), _=>null
            };
        }
        static Phase Boss(uint oid) => oid switch { 8722=>Phase.Garuda, 8730=>Phase.Ifrit, 8727=>Phase.Titan, _=>Phase.None };
        internal void Primal(in Actor a,uint hp,Frame frame)
        {
            if (frame.Practice) return;
            if (a.Base==8734 && a.Dead && Current>=Phase.Predation) { Begin(Phase.Done,frame.T,frame); return; }
            var which=Boss(a.Base);
            if (which==Phase.None || Current>which) return;
            int i=(int)which;
            // Ignore untargetable clones and jumps. Remember the real boss
            // before it reaches 1 HP, even if Woken was removed on death.
            if (a.Targetable && hp>1) primary[i]=a.Id;
            if (primary[i]!=a.Id) return;
            awake[i]|=frame.Status(a.Id,1529)>0;
            if (Current==which && hp<=1 && !a.Targetable) Fell(which,a.Pos,awake[i],frame);
        }
        void TrackDrop(Phase which,long at,Vector2? position,uint actor=0)
        {
            dropped=which;
            light=position is Vector2 p && Inside(p)?p:null;
            lightUntil=at+18000; lightActor=actor;
            if (which==Phase.Ifrit) { waitImpact=true; wallSpot=null; }
        }
        void Fell(Phase which,Vector2 position,bool woken,Frame frame)
        {
            TrackDrop(which,frame.T,woken?position:null);
            Begin(which+1,frame.T,frame);
        }
        void Pillar(in Signal e,Frame frame)
        {
            if (e.Kind==Kind.Gain && e.Id==1530 || e.Kind==Kind.Despawn && e.Id==0x1EA989 && e.Source==lightActor) {
                light=null; lightUntil=0;
            }
            if (e.Kind!=Kind.Spawn || e.Id!=0x1EA989 || e.Pos is not Vector2 p || !Inside(p)) return;
            if (Current is >=Phase.Garuda and <=Phase.Titan && (dropped==Phase.None || frame.T>lightUntil && frame.Age>18000))
                Fell(Current,p,true,frame);
            if (frame.T<lightUntil && dropped!=Phase.None) { light=p; lightActor=e.Source; }
        }
        void Route(in Signal e,Frame frame)
        {
            if (Current==Phase.Done) return;
            if (e.Kind is Kind.Cast or Kind.Hit) {
                Phase next=e.Id switch {
                    11148 or 11154 or 11155=>Phase.Done,
                    11147 when Current==Phase.Suppression=>Phase.Finale,
                    11144 or 11145 or 11151=>Phase.Finale,
                    11597 or 11138 or 11139 or 11140 or 11141 or 11142 or 11150=>Phase.Suppression,
                    11596=>Phase.Annihilation,
                    11126=>Phase.Predation,
                    // Ultima reuses the primals, autos, Homing, Viscous and
                    // Purge. None proves the start of an earlier phase after
                    // a mid-pull load/seek. Existing models still receive them.
                    11509 or 11122 or 11123 or 11124 or 11125=>Phase.Lahabrea,
                    11517 or 11110 or 11111 or 11117 or 11106 or 11107=>Phase.Titan,
                    11112 or 11115 or 11116 or 11119 or 11288 when Current==Phase.Ifrit=>Phase.Titan,
                    11094 or 11095 or 11096 or 11089=>Phase.Ifrit,
                    11103 or 11105 or 11102 or 11099 or 11289 when Current==Phase.Garuda=>Phase.Ifrit,
                    11091 or 11074 or 11077 or 11078 or 11080 or 11088=>Phase.Garuda,
                    _=>Phase.None
                };
                if (frame.Practice) {
                    if (Current==Phase.None && (e.Base!=8734 || e.Id is not (11126 or 11596 or 11597)) &&
                        (e.Base!=8727 || e.Id is not (11110 or 11111))) return;
                    if (Current==Phase.Predation && next==Phase.Annihilation || Current==Phase.Annihilation && next==Phase.Suppression ||
                        Current==Phase.Suppression && next==Phase.Finale) next=Phase.Done;
                    else if (Current!=Phase.None) return;
                }
                if (next>Current) {
                    long delay=e.Kind==Kind.Hit && e.Id is 11126 or 11596 or 11597?3000:0;
                    Begin(next,e.T-delay,frame);
                    if (e.Kind==Kind.Cast && e.Id==11517) {
                        // After a seek, the Ifrit pillar may already exist or
                        // appear after Geocrush. Impact ends the wall hold,
                        // not the window for identifying that drop.
                        var pillar=frame.Find(0x1EA989);
                        TrackDrop(Phase.Ifrit,e.T,pillar?.Pos,pillar?.Id??0);
                    }
                }
                if (Current==Phase.Titan && (e.Kind==Kind.Hit && e.Id==11517 || e.Id is 11152 or 11110 or 11106 or 11108)) waitImpact=false;
            } else if (e.Kind==Kind.Timeline && e.Id==7737 && e.Base==8727 && frame.Practice && Current==Phase.None) {
                Begin(Phase.Titan,e.T,frame);
            } else if (!frame.Practice && Current<Phase.Predation) {
                if (e.Kind==Kind.Timeline && e.Id==1097 && e.Base==9020) Begin(Phase.Lahabrea,e.T,frame);
                else if (Current==Phase.Garuda && e.Kind==Kind.Timeline && e.Id==7747 && e.Base==8730) Begin(Phase.Ifrit,e.T,frame);
                else if (e.Kind==Kind.Icon && e.Id==16 && frame.Find(8722) is { Targetable:true } ||
                    e.Kind==Kind.Spawn && e.Base is 8725 or 8726 ||
                    e.Kind==Kind.Link && e.Id==17 && e.Base==8726) Begin(Phase.Garuda,e.T,frame);
                else if (e.Kind==Kind.Spawn && e.Base==8731) Begin(Phase.Ifrit,e.T,frame);
                Pillar(e,frame);
            }
        }
        internal void Event(in Signal e,Frame frame)
        {
            if (e.Kind==Kind.Dispute) {
                frame.Floor.Dispute(e.Source,e.Id,e.T);
                if (e.Id is 11098 or 11139 && model is Suppression or Predation) model.Event(e,frame);
                return;
            }
            if (e.Kind is Kind.Gain or Kind.Lose) {
                frame.SetStatus(e.Source,e.Id,e.Kind==Kind.Lose?0:Math.Max(1,e.Param),e.Remaining);
                var boss=Boss(e.Base);
                if (boss!=Phase.None && e.Id==1529 && e.Kind==Kind.Gain && primary[(int)boss]==e.Source) awake[(int)boss]=true;
            }
            Route(e,frame);
            if (!frame.Practice) Mitigation.Observe(e,Current,frame);
            if (model==null && (frame.Practice || Current!=Phase.None)) return;
            frame.Floor.Event(e,frame);
            if (model==null) return;
            model.Event(e,frame);
            if (e.Kind is Kind.Cast or Kind.Hit or Kind.Link or Kind.Icon or Kind.Timeline) lastEvent=frame.T;
        }
        Cue Wall(Frame frame,long due)
        {
            if (frame.Age>12000) return new("CHECK · Geocrush before light");
            Vector2 here=frame.Here;
            // The light belongs to its assigned collector *after* impact.
            // A safe wall destination must also have a clear approach now.
            bool Legal(Vector2 p)
            {
                if (!frame.Floor.Safe(p,.35f) || !frame.Floor.TravelClear(here,p,frame.T)) return false;
                if (light is not Vector2 drop) return true;
                float clearance=Math.Min(1.45f,Vector2.Distance(here,drop));
                return Vector2.DistanceSquared(p,drop)>=1.45f*1.45f && Segment(drop,here,p)>=clearance-.01f;
            }
            const string text="Geocrush · right at wall";
            if (!Inside(here,19.02f) && Inside(here) && Legal(here)) {
                wallSpot??=here;
                return new(text,here,Due:due,Rapid:true) { Precise=true };
            }
            // Any wall works. Stay on the chosen approach unless we have
            // moved to a different sector or a light has appeared in the way.
            var direction=here-Centre;
            if (wallSpot is Vector2 prior && Vector2.Dot(prior-Centre,direction)>=19.25f*MathF.Cos(MathF.PI/4)*direction.Length() && Legal(prior))
                return new(text,prior,Due:due,Rapid:true,KeepMoving:true) { Precise=true };
            if (direction.LengthSquared()<.01f && light is Vector2 avoid) direction=Centre-avoid;
            var ray=(direction.LengthSquared()<.01f?Vector2.UnitY:Vector2.Normalize(direction))*19.25f;
            // Pick the first clear approach on either side of the light.
            for (int i=0;i<180;i++) {
                int offset=(i&1)==0 ? -i/2 : (i+1)/2;
                var wall=Centre+Rotate(ray,offset*MathF.PI/90);
                if (!Legal(wall)) continue;
                wallSpot=wall;
                return new(text,wall,Due:due,Rapid:true,KeepMoving:true) { Precise=true };
            }
            return new("CHECK · wall clear of light",Due:due);
        }
        Cue? Transition(Frame frame,Cue? cue)
        {
            if (waitImpact) return Wall(frame,cue?.Due??0);
            if (light is not Vector2 p || frame.T>=lightUntil || dropped==Phase.None ||
                frame.Floor.Rain || frame.Floor.Active(11109) || !frame.Floor.Safe(p,.45f)) return cue;
            var c=frame.C;
            Duty next=LightOrders[(int)c.Lights][(int)dropped-1];
            if (next!=Duty.Healer && Required(c,frame.Slot)==next && c.Caster!=c.Melee && CanLB(next,frame.Job) && frame.Status(frame.Me,1530)==0) {
                if (cue is { Due:>0 } imminent && imminent.Due>frame.T && imminent.Due-frame.T<2200) return cue;
                if (frame.SlotConflict) return CheckSlot;
                return new(next==Duty.Caster?"Take caster light":"Take melee light",p,Arrival:.65f);
            }
            // Do not walk through somebody else's unscooped light, even if
            // the phase solver has already started drawing the next stack.
            if (Vector2.DistanceSquared(p,frame.Here)<1.45f*1.45f) {
                var away=frame.Here-p;
                if (away.LengthSquared()<.01f) away=Centre-p;
                var exit=p+(away.LengthSquared()<.01f?Vector2.UnitY:Vector2.Normalize(away))*2;
                if (!Inside(exit)) exit=p+Vector2.Normalize(Centre-p)*2;
                return new("Leave the light clear",exit,KeepMoving:true);
            }
            if (cue is { To:Vector2 end,MarkerOnly:false } move) {
                var first=move.Bend??end;
                if (Segment(p,frame.Here,first)>=1.35f && (move.Bend==null ||
                    Segment(p,first,move.Bend2??end)>=1.35f && (move.Bend2 is not Vector2 last || Segment(p,last,end)>=1.35f)))
                    return move;
                if (Vector2.DistanceSquared(end,p)<2.25f) return move.CheckPath("Leave the light clear");
                if (move.Bend!=null) return move.CheckPath("Go around the light");
                var dir=Vector2.Normalize(end-frame.Here);
                var side=new Vector2(-dir.Y,dir.X);
                if (Vector2.Dot(side,frame.Here-p)<0) side=-side;
                for (int i=0;i<2;i++,side=-side) {
                    var via=p+side*2.6f;
                    if (Inside(via) && frame.Floor.Safe(via,.45f) && Segment(p,frame.Here,via)>1.35f &&
                        Segment(p,via,end)>1.35f && frame.Floor.TravelClear(frame.Here,end,frame.T,via))
                        return move.Via(via);
                }
                return move.CheckPath("Go around the light");
            }
            return cue;
        }
        internal Cue? Read(Frame frame)
        {
            frame.Floor.Update(frame.T);
            // Without a phase anchor, warn only about observed danger at our
            // feet. Don't draw a supposed safe route or reconstruct a stack.
            if (model==null) return Current==Phase.None && !frame.Practice?frame.Floor.Read(frame):null;
            // Keep collecting casts and marks while waiting for valid priorities.
            if (frame.Slot==null) return frame.Floor.Escape(frame)??CheckSlot;
            if (frame.T-lastEvent>30000 && Current!=Phase.Lahabrea) return null;
            var cue=model.Read(frame);
            if (!frame.Practice && Current is Phase.Ifrit or Phase.Titan or Phase.Lahabrea) cue=Transition(frame,cue);
            if (frame.Floor.Due!=0) {
                // A floor-only escape cannot clear a tether, resolve an
                // assignment or override a deliberate manual path check.
                if (cue?.To==null && (cue is { ActionRequired:true } ||
                    model is Garuda garuda && garuda.TethersActive(frame.T))) return cue;
                if (cue==null || cue==CheckSlot) return frame.Floor.Escape(frame)??cue;
                if (cue.Value.To is Vector2 to && !frame.Floor.SafeAt(to,cue.Value.Due)) {
                    var current=cue.Value;
                    var dodge=frame.Floor.Escape(frame);
                    if (dodge==null && current.MarkerOnly) return current;
                    var safe=dodge??new Cue("CHECK · "+current.Text,Due:current.Due);
                    // An independent escape can replace a walk, never
                    // authorize a grab or silently cancel a pending pass.
                    if (current.Line.Duty!=LineDuty.None) {
                        string text=current.Line.Duty switch {
                            LineDuty.Pass when dodge!=null=>safe.Text+" · PASS TETHER",
                            LineDuty.Check when dodge!=null=>safe.Text+" · CHECK HANDOFF",
                            LineDuty.Take when dodge==null=>"CHECK · tether path",
                            _=>safe.Text
                        };
                        safe=safe with { Text=text,Line=current.Line with { Contact=null },ActionRequired=true };
                    }
                    return safe with { Badge=current.Badge,Focus=current.Focus,NailUnlock=current.NailUnlock };
                }
                if (cue.Value.To==null && frame.Floor.Rain && frame.Floor.Read(frame)!=null)
                    return frame.Floor.Escape(frame)??cue;
            }
            return cue;
        }
    }

    internal sealed class Intermission : IMechanic
    {
        enum Step { Group, Bits, Blight, Dark, Wait, ClearTank, Share, Finished }
        Step step;
        long deadline,applied,laserEnd;
        uint carrier,laser;
        bool sawBits,sawLaha,castLB,hadLight,laserHit;
        void Next(Step to,long due=0)
        {
            if (to<=step) return;
            step=to; deadline=due;
        }
        public void Event(in Signal e,Frame f)
        {
            if (e.Kind==Kind.Timeline && e.Id==1097 && e.Base==9020 && step==Step.Group && deadline==0) deadline=e.T+5900;
            if (e.Kind==Kind.Gain) {
                if (e.Id==1530 && e.Source==f.Me) hadLight=true;
                if (e.Id==1532) { carrier=e.Source; applied=e.T; Next(Step.Share); }
                return;
            }
            if (e.Kind==Kind.Lose && e.Id==1530 && e.Source==f.Me && step is Step.Bits or Step.Dark) castLB=true;
            if (e.Kind is not (Kind.Cast or Kind.Hit)) return;
            switch (e.Id) {
                case 11509:
                    Next(Step.Bits,e.T+14500);
                    break;
                case 11122:
                    if (e.Kind==Kind.Hit) { Next(Step.Blight); break; }
                    Next(Step.Bits,e.T+12000);
                    if (step==Step.Bits) deadline=Math.Min(deadline,e.T+12000);
                    break;
                case 11123: Next(Step.Blight); break;
                case 11124: Next(e.Kind==Kind.Cast?Step.Dark:Step.Wait,e.T+17000); break;
                case 11147: case 11125: Next(Step.Wait); break;
                case 11143: Next(Step.ClearTank,e.T+(e.Kind==Kind.Cast?6200:2200)); break;
                case 11129:
                    Next(Step.Share);
                    if (e.Target!=0) carrier=e.Target;
                    applied=e.T;
                    break;
                case 11131:
                    Next(Step.Share);
                    // The splash ends on impact. The marked tank still takes
                    // Viscous alone, even if the status arrives after Homing.
                    if (e.Kind==Kind.Cast) {
                        if (laserHit) break;
                        // One bar before Predation. A later target observation
                        // can redirect the splash, not extend the walk.
                        if (laserEnd==0 || e.T+3000<laserEnd) laserEnd=e.T+3000;
                        if (e.Target!=0) laser=e.Target;
                    } else {
                        if (laser==0) laser=e.Target;
                        laserHit=true;
                        laserEnd=0;
                    }
                    f.Floor.Homing(laser,laserEnd);
                    break;
                case 11130:
                    if (e.Kind==Kind.Hit) Next(Step.Finished);
                    break;
            }
        }
        static Cue? ClearTanks(Frame f,long due)
        {
            Vector2 near=default;
            Vector2? other=null;
            float nearest=float.MaxValue;
            foreach (var pc in f.Party) {
                if (pc.Dead || !f.IsTank(pc.Id)) continue;
                float d=Vector2.DistanceSquared(f.Here,pc.Pos);
                if (d<nearest) {
                    if (nearest<float.MaxValue) other=near;
                    near=pc.Pos; nearest=d;
                } else other=pc.Pos;
            }
            if (nearest>3*3) return null;

            const string text="Step out of splash";
            const float room=3.45f;
            bool Clear(Vector2 p) => Inside(p,19) && Vector2.DistanceSquared(p,near)>=room*room &&
                (other is not Vector2 b || Vector2.DistanceSquared(p,b)>=room*room &&
                    (Vector2.DistanceSquared(f.Here,b)<9 || Segment(b,f.Here,p)>=3)) &&
                f.Floor.Safe(p,.45f) && f.Floor.TravelWindow(f.Here,p,f.T,f.T+Field.Reaction);
            Cue Exit(Vector2 p) => new(text,p,Due:due,KeepMoving:true,Rapid:true) { Walk=WalkId.TankSplash };
            if (f.Retain(WalkId.TankSplash,out var previous) && Clear(previous)) return Exit(previous);

            // Try the near rim first, then the other tank's rim if they overlap.
            Cue? Rim(Vector2 center)
            {
                var radial=Away(f.Here,center,3.5f)-center;
                for (int i=0;i<32;i++) {
                    int step=(i&1)==0 ? -i/2 : (i+1)/2;
                    var p=center+Rotate(radial,step*MathF.PI/16);
                    if (Clear(p)) return Exit(p);
                }
                return null;
            }
            return Rim(near) ?? (other is Vector2 second ? Rim(second) : null) ??
                new Cue("CHECK · clear both tank splashes",Due:due) { ActionRequired=true };
        }
        static Cue Isolate(Frame f,long due,bool homing)
        {
            string text=homing?"Laser on you · separate":"Take Aetheroplasm alone";
            var walk=homing?WalkId.HomingSolo:WalkId.ViscousSolo;
            Cue Check() => new(homing?"CHECK · laser on you · separate":"CHECK · take Aetheroplasm alone",
                Due:due,Rapid:true) { ActionRequired=true };
            if (f.Party.Count!=8 || f.KnockedOut(f.Me) || !Inside(f.Here,20)) return Check();
            Span<Vector2> others=stackalloc Vector2[7];
            int count=0;
            bool self=false;
            float nearest=float.MaxValue;
            foreach (var pc in f.Party) {
                if (pc.Id==f.Me) { self=true; continue; }
                if (f.KnockedOut(pc.Id)) continue;
                if (pc.Id==0 || !Inside(pc.Pos,20) || count==others.Length) return Check();
                others[count++]=pc.Pos;
                nearest=Math.Min(nearest,Vector2.DistanceSquared(f.Here,pc.Pos));
            }
            if (!self) return Check();
            others=others[..count];
            const float room=4.5f;
            if (nearest>=room*room && Inside(f.Here) && f.Floor.Safe(f.Here,.45f))
                return new(text,f.Here,Due:due,Rapid:true);

            static bool Clear(ReadOnlySpan<Vector2> party,Vector2 p,float radius)
            {
                foreach (var pos in party) if (Vector2.DistanceSquared(pos,p)<radius*radius) return false;
                return true;
            }
            Cue Move(Vector2 p) => new(text,p,Due:due,KeepMoving:true,Rapid:true) { Walk=walk };
            bool Open(Vector2 p) => Inside(p,19) && f.Floor.Safe(p,.45f) && f.Floor.TravelClear(f.Here,p,f.T);
            if (f.Retain(walk,out var prior) && Clear(others,prior,room) && Open(prior)) return Move(prior);
            // Only the marked player needs clearance from the whole party.
            // Keep the first opening even if a shorter one appears later.
            for (float r=Math.Max(.5f,4.95f-MathF.Sqrt(nearest));r<=19;r+=.45f) {
                for (int i=0;i<32;i++) {
                    var p=f.Here+Rotate(new(0,r),i*MathF.PI/16);
                    if (Clear(others,p,room) && Open(p)) return Move(p);
                }
            }
            return Check();
        }
        Cue? Limit(Frame f,Duty duty)
        {
            if (castLB || Required(f.C,f.Slot)!=duty || f.C.Caster==f.C.Melee || !CanLB(duty,f.Job)) return null;
            if (f.SlotConflict) return CheckSlot;
            if (f.Status(f.Me,1530)==0) return hadLight?null:new("CHECK · missing Beyond Limits");
            return new(duty==Duty.Caster?"Caster LB3 · target center":"Melee LB3 · Lahabrea",Due:deadline,Rapid:true);
        }
        public Cue? Read(Frame f)
        {
            hadLight|=f.Status(f.Me,1530)>0;
            if (step<=Step.Bits) {
                bool bits=f.Find(8733) is { Targetable:true };
                if (bits) { sawBits=true; Next(Step.Bits,f.T+12000); }
                else if (sawBits) Next(Step.Blight);
            }
            if (step is Step.Blight or Step.Dark) {
                if (f.Find(8732) is { Targetable:true }) { sawLaha=true; Next(Step.Dark,f.T+17000); }
                else if (sawLaha) Next(Step.Wait);
            }
            switch (step) {
                case Step.Group:
                    return f.Age<13000?Near("Freefire · stack center",f.Here,Centre,1.3f,deadline):null;
                case Step.Bits:
                    if (f.T>deadline) return null;
                    if (Limit(f,Duty.Caster) is Cue lb) return lb;
                    return sawBits?new("Finish Magitek Bits",Due:deadline):null;
                case Step.Dark:
                    return f.T<deadline?Limit(f,Duty.Melee):null;
                case Step.ClearTank:
                    return f.T>deadline+1200?null:ClearTanks(f,deadline);
                case Step.Share:
                    bool pending=laserEnd>0 && f.T<laserEnd+Field.Grace;
                    if (!pending && applied>0 && f.T-applied>13000) return null;
                    if (carrier==0) foreach (var pc in f.Party) if (f.Status(pc.Id,1532)>0) { carrier=pc.Id; applied=f.T; break; }
                    var tank=carrier!=0 && !f.KnockedOut(carrier)?f.At(carrier):null;
                    bool separate=!f.C.SharedViscous || carrier==laser && laser!=0;
                    float remaining=f.Remaining(carrier,1532);
                    long due=remaining>0?f.T+(long)(remaining*1000):0;
                    if (pending && laser!=0 && laser==f.Me) {
                        var solo=Isolate(f,laserEnd,homing:true);
                        if (f.C.Previews && f.T<laserEnd && !separate && (due==0 || due>laserEnd) &&
                            tank is Vector2 next && solo.To is Vector2 stop && Inside(next) &&
                            f.Floor.SafeAfter(next,laserEnd,.45f) && f.Floor.TravelClear(stop,next,laserEnd))
                            return solo with { Later=next,After="Share Aetheroplasm",PreviewAt=laserEnd };
                        return solo;
                    }
                    var blast=pending?f.At(laser):null;
                    if (pending && (laser==0 || blast==null || f.KnockedOut(laser)))
                        return new("CHECK · avoid laser splash",Due:laserEnd) { ActionRequired=true };
                    if (separate && carrier==f.Me) return Isolate(f,due,homing:false);
                    bool inSplash=blast is Vector2 shot && Vector2.DistanceSquared(shot,f.Here)<=4.45f*4.45f;
                    // Search from our feet only when the share cannot clear the shot.
                    // Near the wall a radial fallback through the target can be too late.
                    Cue? Escape() => !inSplash ? null : f.Floor.Escape(f) ??
                        new Cue("CHECK · clear laser splash",Due:laserEnd) { ActionRequired=true };
                    if (tank is not Vector2 stack) return Escape();
                    Cue move;
                    if (separate) {
                        if (Vector2.DistanceSquared(f.Here,stack)>=4.5f*4.5f) return Escape();
                        var exit=f.Retain(WalkId.ViscousExit,out var priorExit) && Vector2.DistanceSquared(priorExit,stack)>=4.5f*4.5f &&
                            f.Floor.Safe(priorExit,.45f) ? priorExit : Away(f.Here,stack,5);
                        move=new("Clear Aetheroplasm",exit,Due:due,KeepMoving:true) { Walk=WalkId.ViscousExit };
                    } else {
                        // Keep the original stack point while the live carrier
                        // still covers it. Homing can veto either the stop or path.
                        const string text="Share Aetheroplasm";
                        bool Covered(Vector2 p) => Vector2.DistanceSquared(p,stack)<=3.3f*3.3f &&
                            (blast is not Vector2 laserAt || Vector2.DistanceSquared(p,laserAt)>=4.5f*4.5f);
                        if (Covered(f.Here)) return new(text,f.Here,Due:due);
                        var goal=f.Retain(WalkId.ViscousShare,out var old) && Covered(old) && f.Floor.Safe(old,.45f) ? old : stack;
                        if (!Covered(goal) || !Inside(goal))
                            goal=NearestInDisc(f.Here,stack,2.9f);
                        move=new(text,goal,Due:due,KeepMoving:true) { Walk=WalkId.ViscousShare };
                    }
                    if (blast is Vector2 hit && move.To is Vector2 dest && Segment(hit,f.Here,dest)<4.5f) {
                        // If the first safe crossing is after the shot, wait
                        // outside. Otherwise the floor also bounds cast time
                        // for all intermediate departures, not just "go now".
                        bool crossing=f.Retain(move.Walk,out var prior) && Vector2.DistanceSquared(prior,dest)<.25f;
                        bool canDelay=f.Floor.TravelWindow(f.Here,dest,f.T,f.T+Field.Reaction);
                        if (f.T>=laserEnd || Vector2.DistanceSquared(dest,hit)<4.5f*4.5f ||
                            !canDelay && (!crossing || !f.Floor.TravelClear(f.Here,dest,f.T)))
                            return Escape()??new Cue("Wait clear of laser",f.Here,Due:laserEnd);
                        // A player already crossing may be in the splash now
                        // but safely clear at impact. Don't flip them backwards.
                        if (!canDelay || inSplash || due==0) move=move with { Immediate=true };
                    }
                    return move;
                default: return null;
            }
        }
        static Vector2 Away(Vector2 here,Vector2 source,float radius)
        {
            var v=here-source;
            if (v.LengthSquared()<.01f) v=Centre-source;
            var spot=source+(v.LengthSquared()<.01f?Vector2.UnitY:Vector2.Normalize(v))*radius;
            return Inside(spot,19)?spot:source+Vector2.Normalize(Centre-source)*radius;
        }
    }

    internal sealed class Field(Frame owner)
    {
        const float Clearance = .45f;
        internal const int Grace = 450;

        // Width is the radius for circles and the half-width for rectangles. Reach is
        // measured from the caster; Landslide and Cyclone extend behind its centre.
        readonly record struct Shape(int Ms, float Width, float Reach = 0, float Rear = 0);
        static Shape Geometry(uint id) => id switch
        {
            11085 or 11139 => new(1000, 3),
            11073 or 11098 => new(3000, 8),
            11105 => new(4000, 8),
            11109 => new(3000, 6),
            11114 => new(3500, 6.3f),
            11084 => new(3000, 8.36f),
            11086 => new(3000, 8.7f),
            11090 => new(3000, 25),
            11091 => new(2500, 0, 11.7f),
            11150 => new(2000, 0, 21.7f),
            11103 => new(3000, 9, 49, 5),
            11119 or 11121 => new(2200, 3, 44.55f, 4.55f),
            11120 or 11135 => new(2200, 3, 40.5f, .5f),
            11298 => new(2000, 3, 40.5f, .5f),
            11134 => new(2200, 3, 46, 6),
            11140 or 11141 or 11142 => new(3000, 4, 46),
            _ => default
        };

        internal static bool Directional(uint id) => Geometry(id).Reach>0;
        // A late actor callback may have no elapsed time. The same caster
        // cannot begin another copy of this ray while its bar is running.
        internal static int DuplicateWindow(uint id) => PacketPose(id)?Geometry(id).Ms:350;

        // Homing follows the marked player. The encounter supplies its own
        // snapshot time; zero retires just the splash, not the assignment.
        internal void Homing(uint target,long end)
        {
            for (int i=count-1;i>=0;i--) if (zones[i].Id==11131) Remove(i);
            if (end!=0 && target!=0 && target!=owner.Me)
                Add(new(11131,target,end,new(3000,4),owner.At(target)));
        }

        readonly record struct Zone(uint Id, uint Source, long End, Shape Shape, Vector2? Pos,
            Vector2? Axis = null, bool Predicted = false, bool Conflict = false, bool EstimatedFacing = false)
        {
            public bool Known => !Conflict && Pos.HasValue && (Shape.Reach == 0 || Axis.HasValue);

            public bool Covers(Vector2 p, float extra)
            {
                var delta = p - Pos.GetValueOrDefault();
                if (Shape.Reach == 0)
                {
                    var radius = Shape.Width + extra;
                    if (delta.LengthSquared() > radius * radius) return false;
                    if (Id != 11090) return true;
                    var inner = MathF.Max(0, 12 - extra);
                    return delta.LengthSquared() >= inner * inner;
                }
                var dir = Axis.GetValueOrDefault();
                float along = Vector2.Dot(delta, dir), across = MathF.Abs(delta.X * dir.Y - delta.Y * dir.X);
                if (Shape.Width > 0)
                    return along >= -Shape.Rear - extra && along <= Shape.Reach + extra && across <= Shape.Width + extra;

                // Slipstream and Mistral Song: expand the two rays as well as the arc.
                var reach = Shape.Reach + extra;
                if (delta.LengthSquared() > reach * reach) return false;
                float sin = Id == 11091 ? .7071068f : .9659258f, cos = Id == 11091 ? .7071068f : .258819f;
                return delta.LengthSquared() <= extra * extra ||
                    (along * cos + across * sin >= 0 && across * cos - along * sin <= extra);
            }
        }

        // Room for the 14 helpers, bosses, boulders, and a second, still predicted rain.
        readonly Zone[] zones = new Zone[40];
        int count;
        long? scream, helpers, overflow;

        internal void Clear()
        {
            count = 0;
            scream = helpers = overflow = null;
        }

        internal bool Rain => Active(11085);
        // Extra run-out room for Garuda, not a larger hitbox for every
        // mechanic that happens to overlap a Feather Rain.
        internal bool ClearOfRain(Vector2 p,float extra)
        {
            if (overflow.HasValue) return false;
            for (int i=0;i<count;i++) {
                ref readonly var z=ref zones[i];
                if (z.Id==11085 && (!z.Known || z.Covers(p,extra))) return false;
            }
            return true;
        }
        internal bool Active(uint id)
        {
            for (int i = 0; i < count; ++i)
                if (zones[i].Id == id) return true;
            return false;
        }

        // Rebuild the exclusions from the current ground casts. A disputed
        // helper cannot continue to prove that its opposite cardinal is open.
        internal int PlumeMask(out bool uncertain)
        {
            int mask=0;
            uncertain=overflow.HasValue;
            for (int i=0;i<count;i++) {
                ref readonly var z=ref zones[i];
                if (!z.Known) uncertain=true;
                else if (z.Id==11105 && z.Pos is Vector2 p && !Inside(p,15)) mask|=1<<Oct(p);
            }
            return mask;
        }

        internal string GapTrace()
        {
            if (overflow.HasValue) return "floor=overflow";
            for (int i=0;i<count;i++) {
                ref readonly var z=ref zones[i];
                if (!z.Known) return $"floor={z.Id}/{z.Source:X} {(z.Conflict?"disputed":"incomplete")}";
            }
            return "floor=known; check cast confirmation, path and time";
        }

        internal long LatestEnd(uint id,uint other,long fallback)
        {
            long end=fallback;
            for (int i=0;i<count;i++)
                if (zones[i].Id==id || zones[i].Id==other) end=Math.Max(end,zones[i].End);
            return end;
        }
        internal long DangerAt(Vector2 p,float extra=Clearance)
        {
            long first=long.MaxValue;
            for (int i=0;i<count;i++) {
                ref readonly var z=ref zones[i];
                if (z.End<first && z.End>owner.T && z.Known && z.Covers(p,extra)) first=z.End;
            }
            return first==long.MaxValue?0:first;
        }
        // Only a positioned, directed cast can supply an escape line. The
        // destination and the walk still have to clear *all* live hazards.
        internal (long Due,Vector2 Normal,float Offset)? CycloneAt(Vector2 p)
        {
            int first=-1;
            for (int i=0;i<count;i++)
            {
                ref readonly var z=ref zones[i];
                if (z.Id==11103 && z.End>owner.T && (first<0 || z.End<zones[first].End) &&
                    z.Known && z.Covers(p,Clearance)) first=i;
            }
            if (first<0) return null;
            ref readonly var hit=ref zones[first];
            var axis=hit.Axis.GetValueOrDefault();
            var normal=new Vector2(axis.Y,-axis.X);
            return (hit.End,normal,Vector2.Dot(p-hit.Pos.GetValueOrDefault(),normal));
        }

        internal void Dispute(uint source,uint id,long began)
        {
            for (int i=0;i<count;i++) {
                ref var z=ref zones[i];
                if (z.Id==id && z.Source==source && z.End-z.Shape.Ms==began &&
                    (Ground(id) || z.Shape.Reach>0)) z=z with {Conflict=true};
            }
        }
        internal long Due
        {
            get
            {
                long earliest = overflow ?? long.MaxValue;
                for (int i = 0; i < count; ++i) earliest = Math.Min(earliest, zones[i].End);
                return earliest == long.MaxValue ? 0 : earliest;
            }
        }

        void Add(in Zone z)
        {
            if (count < zones.Length) zones[count++] = z;
            else overflow = Math.Max(overflow ?? z.End, z.End);
        }

        void Remove(int i) => zones[i] = zones[--count];

        internal void Update(long t)
        {
            for (int i = count - 1; i >= 0; --i) {
                if (t >= zones[i].End + Grace) Remove(i);
                else if (zones[i].Id==11131) zones[i]=zones[i] with { Pos=owner.At(zones[i].Source) };
            }
            if (t >= overflow + Grace) overflow = null;
        }

        static Vector2? Observed(Vector2? p) => p is { } v && Inside(v, 50) ? v : null;

        void Snapshot(long t, Vector2 p)
        {
            for (int i = 0; i < count; ++i)
                if (zones[i].Predicted && zones[i].Pos == p) return;
            Add(new(11085, 0, t + 2500, Geometry(11085), Observed(p), Predicted: true));
        }

        void RetireSnapshot()
        {
            for (int i = count - 1; i >= 0; --i)
                if (zones[i].Predicted) Remove(i);
        }

        internal void Event(in Signal e, Frame f)
        {
            // The next event may be a gaol, status or tether rather than an
            // AoE. Retire stale casts before that event queries the floor.
            Update(e.T);
            if (e.Kind == Kind.Timeline && e.Id == 7738 && e.Base is 0x2212 or 0x2213)
            {
                if (e.T < scream + 1000) return; // both sisters announce the same bait
                scream = e.T;
                RetireSnapshot();
                Snapshot(e.T, f.Here);
                foreach (var a in f.Party)
                    if (!a.Dead && a.Id != f.Me) Snapshot(e.T, a.Pos);
                return;
            }
            if (e.Kind is not (Kind.Cast or Kind.Hit)) return;
            var shape = Geometry(e.Id);
            if (shape.Ms == 0) return; // not the visual, only the damaging cast
            var pos = Observed(e.Pos);
            if (e.Kind == Kind.Hit)
            {
                // One helper resolves at a time. A missing source needs an unambiguous
                // location; the first hit must never retire a whole wave by action ID.
                int match = -1;
                for (int i = 0; i < count; ++i)
                {
                    ref readonly var z = ref zones[i];
                    // A helper can start a new circle while the previous effect is
                    // still arriving in split packets. The new bar cannot have ended.
                    if (z.Id != e.Id || z.Predicted || e.T < z.End - 500) continue;
                    if (e.Source != 0)
                    {
                        if (z.Source != e.Source) continue;
                        if (match < 0 || z.End < zones[match].End) match = i;
                    }
                    else if (pos is { } hit && z.Pos is { } at && Vector2.DistanceSquared(hit, at) < .01f)
                    {
                        if (match >= 0) return;
                        match = i;
                    }
                }
                if (match >= 0) Remove(match);
                // If we only saw the jump, retire its estimates when that
                // wave lands. An older effect cannot clear a newer bait.
                else if (e.Id==11085 && e.T>=scream+2000) RetireSnapshot();
                return;
            }

            // The cast packet carries the actual direction, including side lasers.
            Vector2? axis = shape.Reach > 0 && e.Rotation is { } r && float.IsFinite(r) ? Forward(r) : null;
            for (int i = 0; i < count; ++i)
            {
                ref var z = ref zones[i];
                if (z.Id != e.Id || z.Source != e.Source || z.Predicted || e.T >= z.End - 200) continue;
                if (e.Source!=0 && PacketPose(e.Id) && z.EstimatedFacing!=e.EstimatedFacing)
                {
                    if (!e.EstimatedFacing) z=z with { Pos=pos, Axis=axis, EstimatedFacing=false };
                    return;
                }
                bool moved = z.Pos is { } p && pos is { } q && Vector2.DistanceSquared(p, q) > .01f;
                if (e.Source!=0 && z.EstimatedFacing && !e.EstimatedFacing && axis!=null)
                    z=z with { Axis=axis, EstimatedFacing=false };
                bool turned = !e.EstimatedFacing && z.Axis is { } a && axis is { } b && Vector2.DistanceSquared(a, b) > .0001f;
                // Without a caster, a location-less observation cannot be paired
                // with a positioned one: it could be a second simultaneous helper.
                if (e.Source == 0 && (z.Pos.HasValue != pos.HasValue || moved || turned || e.T > z.End - shape.Ms + 200)) continue;
                z = z with { Pos = z.Pos ?? pos, Axis = z.Axis ?? axis, Conflict = z.Conflict || moved || turned };
                return;
            }
            if (e.Id == 11085 && (helpers == null || e.T >= helpers + 500))
            {
                // A second shriek can precede the first wave's effects in Suppression.
                helpers = e.T;
                RetireSnapshot();
            }
            Add(new(e.Id, e.Source, e.T + shape.Ms, shape, pos, axis, EstimatedFacing:e.EstimatedFacing));
        }

        static long Horizon(long due) => due > 0 && due < long.MaxValue - 200 ? due + 200 : long.MaxValue;
        // A delayed helper can cross the walk even when both endpoints are
        // clear. Permit an exit from a line we're already in, never a new cut.
        internal bool SlideCrossing(Vector2 from,Vector2 to)
        {
            if (overflow.HasValue) return true;
            static bool Clip(float p,float step,float min,float max,ref float enter,ref float exit)
            {
                if (MathF.Abs(step)<.00001f) return p>=min && p<=max;
                float a=(min-p)/step,b=(max-p)/step;
                enter=MathF.Max(enter,MathF.Min(a,b));
                exit=MathF.Min(exit,MathF.Max(a,b));
                return enter<=exit;
            }
            for (int i=0;i<count;i++) {
                ref readonly var z=ref zones[i];
                if (z.Id is not (11119 or 11120)) continue;
                if (!z.Known) return true;
                if (z.Covers(from,.32f)) continue;
                var axis=z.Axis!.Value;
                var normal=new Vector2(-axis.Y,axis.X);
                var offset=from-z.Pos!.Value;
                var delta=to-from;
                float enter=0,exit=1,width=z.Shape.Width+.32f;
                if (Clip(Vector2.Dot(offset,axis),Vector2.Dot(delta,axis),-z.Shape.Rear-.32f,z.Shape.Reach+.32f,ref enter,ref exit) &&
                    Clip(Vector2.Dot(offset,normal),Vector2.Dot(delta,normal),-width,width,ref enter,ref exit)) return true;
            }
            return false;
        }
        internal bool Safe(Vector2 p, float extra = 0, uint ignore = 0) => ClearAt(p, extra, ignore, long.MaxValue);
        internal bool SafeAt(Vector2 p, long due, float extra = 0) => ClearAt(p, extra, 0, Horizon(due));
        internal bool SafeAfter(Vector2 p, long after, float extra = 0) => ClearAt(p, extra, 0, long.MaxValue, after);

        // Estimate how long it is safe to delay departure. For an earlier
        // crossing, every intermediate departure also needs to be safe: a
        // beam may miss at both extremes but hit someone starting in between.
        internal const int Reaction=350;
        const int Sample=50; // ≤0.39y at Sprint speed, within the 0.45y clearance
        internal long CastBudget(in Cue move,float length,long deadline)
        {
            if (move.Immediate || overflow.HasValue || move.To is not Vector2 to) return 0;
            // Reserve reaction time BEFORE the walk. Removing it from the end
            // can incorrectly spend Sprint that expires during the reaction.
            long latest=owner.StartBy(length,deadline);
            for (int i=0;i<count && latest>owner.T+Reaction;i++) {
                ref readonly var z=ref zones[i];
                if (z.End>=deadline) continue;
                if (!z.Known || z.End<=owner.T) return 0;
                long start=Math.Max(owner.T,owner.StartBy(length,z.End));
                if (start<=latest && Blocked(z,owner.Here,to,start,latest,move.Bend,move.Bend2) is long hit)
                    latest=hit-Sample;
            }
            return Math.Max(0,latest-owner.T-Reaction);
        }

        long? Blocked(in Zone z,Vector2 from,Vector2 to,long start,long last,Vector2? bend,Vector2? bend2)
        {
            if (!z.Known) return start;
            for (long t=start;;t=Math.Min(last,t+Sample)) {
                if (z.Covers(owner.WalkAt(from,to,z.End,bend,bend2,t),Clearance)) return t;
                if (t>=last || t>=z.End) return null;
            }
        }
        internal bool TravelWindow(Vector2 from,Vector2 to,long start,long last,Vector2? bend=null,Vector2? bend2=null,
            long until=long.MaxValue,bool escaping=false)
        {
            if (overflow.HasValue || start>last) return false;
            for (int i=0;i<count;i++) {
                ref readonly var z=ref zones[i];
                if (z.End>until || start>owner.T && z.End<=start) continue;
                bool urgent=escaping && z.End>start && z.Known && z.Covers(from,Clearance);
                if (Blocked(z,from,to,start,urgent ? start : last,bend,bend2)!=null) return false;
            }
            return true;
        }
        internal bool TravelClear(Vector2 from, Vector2 to, long now, Vector2? bend = null, Vector2? bend2 = null,
            bool lasersOnly = false, long until = long.MaxValue, bool escaping = false)
        {
            if (overflow.HasValue) return false;
            for (int i = 0; i < count; ++i)
            {
                ref readonly var z = ref zones[i];
                if (z.End>until || now>owner.T && z.End<=now || lasersOnly && z.Id is not (11140 or 11141 or 11142)) continue;
                if (!z.Known) return false;
                if (!z.Covers(owner.WalkAt(from,to,z.End,bend,bend2,now), Clearance)) continue;
                // If the real circle (not just our padding) is already
                // impossible to exit, keep the escape arrow. Never permit
                // a shortcut through another circle or advertise a HOLD.
                // Homing follows its target through effect grace. Keep a late
                // exit (including a wall-side sidestep), not a new crossing.
                if (escaping && z.Id==11131 && z.Pos is Vector2 shot && !z.Covers(to,Clearance))
                {
                    float distance=Vector2.Distance(from,shot);
                    if (distance+owner.Reach(z.End,now)<=z.Shape.Width+Clearance &&
                        Segment(shot,from,bend??to)>=distance-Clearance) continue;
                }
                if (escaping && Ground(z.Id) && z.Pos is Vector2 center && !z.Covers(to,Clearance) &&
                    Vector2.Distance(from,center)+owner.Reach(z.End,now)<z.Shape.Width &&
                    Vector2.Dot(from-center,(bend??to)-from)>=0) continue;
                return false;
            }
            return true;
        }

        bool ClearAt(Vector2 p, float extra, uint ignore, long before, long after = long.MinValue)
        {
            if (overflow.HasValue || !float.IsFinite(p.X) || !float.IsFinite(p.Y)) return false;
            for (int i = 0; i < count; ++i)
            {
                ref readonly var z = ref zones[i];
                if (z.Id != ignore && z.End < before && z.End > after && (!z.Known || z.Covers(p, extra))) return false;
            }
            return true;
        }

        internal Vector2? Closest(Vector2 here, Vector2 preferred, float maxShift = 4, float radius = 19, long due = 0)
        {
            float wall = radius - Clearance;
            long before = Horizon(due);
            if (overflow.HasValue || wall <= 0 || maxShift < 0 || !Inside(preferred, wall + maxShift)) return null;
            var direct = NearestInDisc(here, preferred, maxShift);
            if (Inside(direct, wall) && ClearAt(direct, Clearance, 0, before)) return direct;
            if (maxShift == 0) return null;

            // Search outward from the player, not the assignment centre. Skip the
            // impossible inner rings and only scan the arc inside the assignment disc.
            var offset = preferred - here;
            float distance = offset.Length(), end = distance + maxShift;
            float start = MathF.Max(0, MathF.Max(distance - maxShift, Vector2.Distance(here, Centre) - wall));
            Vector2 towards = distance > 0 ? offset : Centre - here;
            for (int i = 0; i < count; ++i)
            {
                ref readonly var z = ref zones[i];
                if (z.End >= before) continue;
                if (!z.Known) return null;
                if (z.Shape.Reach != 0 || z.Id == 11090) continue;
                var away = here - z.Pos.GetValueOrDefault();
                float travel = z.Shape.Width + Clearance - away.Length();
                if (travel <= start) continue;
                start = travel;
                if (distance == 0 && away != Vector2.Zero) towards = away;
            }
            if (start >= end) return null;
            Vector2 axis = towards == Vector2.Zero ? -Vector2.UnitY : Vector2.Normalize(towards);
            for (float step = Math.Min(start + .04f, end); ; step = Math.Min(step + .2f, end))
            {
                var ray = axis * step;
                var centre = here + ray;
                if (Inside(centre, wall) && ClearAt(centre, Clearance, 0, before)) return centre;
                float arc = distance + step <= maxShift ? MathF.PI : MathF.Acos(Math.Clamp(
                    (distance * distance + step * step - maxShift * maxShift) / (2 * distance * step), -1, 1));
                int n = (int)MathF.Ceiling(arc * step / .35f);
                for (int i = 1; i <= n; ++i)
                {
                    float angle = arc * i / n;
                    var p = here + Rotate(ray, angle);
                    if (Inside(p, wall) && ClearAt(p, Clearance, 0, before)) return p;
                    p = here + Rotate(ray, -angle);
                    if (Inside(p, wall) && ClearAt(p, Clearance, 0, before)) return p;
                }
                if (step >= end) return null;
            }
        }

        Vector2? DodgeSpot(Frame f, Vector2 preferred, float maxShift, float radius, long pendingHit = 0)
        {
            bool Fits(Vector2 p) => Inside(p, radius - Clearance) &&
                Vector2.DistanceSquared(p, preferred) <= maxShift * maxShift && Safe(p, Clearance);
            if (Fits(f.Here)) return f.Here;
            bool keep = f.Retain(WalkId.FloorEscape,out var prior);
            // Ordinary retention ends at the deadline, but this particular
            // splash is still observed until its hit or missing-effect timeout.
            if (!keep && pendingHit != 0 && f.Previous is { Walk:WalkId.FloorEscape, To:Vector2 exit } last && last.Due == pendingHit)
            {
                prior = exit;
                keep = true;
            }
            if (keep && Fits(prior) && TravelClear(f.Here,prior,f.T,escaping:true)) return prior;
            if (preferred!=f.Here && Fits(preferred) && TravelClear(f.Here,preferred,f.T,escaping:true)) return preferred;
            var alternative=Closest(f.Here,preferred,maxShift,radius);
            return alternative is Vector2 to && TravelClear(f.Here,to,f.T,escaping:true) ? to : null;
        }

        internal Cue? Dodge(Frame f, string text, Vector2 preferred, float maxShift = 4, float radius = 19)
        {
            long due = Due;
            if (due == 0) return null;
            if (due <= f.T || DodgeSpot(f,preferred,maxShift,radius) is not { } to)
                return new Cue("CHECK floor", Due: due, Rapid: true);
            return new Cue(text, to, Due: due, KeepMoving: to != f.Here, Rapid: true) { Walk=WalkId.FloorEscape };
        }

        // Only an actual threat underfoot merits an unsolicited call. Don't override a
        // phase's chosen route or remind an already safe player about another lane.
        internal Cue? Read(Frame f)
        {
            long due = long.MaxValue;
            uint id = 0;
            for (int i = 0; i < count; ++i)
            {
                ref readonly var z = ref zones[i];
                if (z.End <= f.T && z.Id != 11131 || z.End >= due || !z.Known || !z.Covers(f.Here, Clearance)) continue;
                due = z.End;
                id = z.Id;
            }
            if (id == 0) return null;
            string text = id switch
            {
                11085 => "Dodge Feather Rain",
                11073 => "Leave Whirlwind",
                11098 => "Leave Eruption",
                11105 => "Leave Radiant Plume",
                11109 => "Leave Weight",
                11114 => "Leave bomb",
                11139 => "Dodge Light Pillar",
                11084 or 11086 => "Out of Wheel",
                11090 => "Inside the eye",
                11091 => "Dodge Slipstream",
                11150 => "Dodge Song cone",
                11103 => "Dodge Ifrit's dash",
                11131 => "Clear laser splash",
                11140 or 11141 or 11142 => "Dodge laser",
                _ => "Dodge Landslide"
            };
            return new Cue(text, Due: due, Rapid: true, Immediate: due <= f.T);
        }

        internal Cue? Escape(Frame f)
        {
            if (Read(f) is not { } danger) return null;
            // Without a phase assignment, never lead farther out onto a shrunk floor.
            bool rocks = Active(11109) || Active(11114) || Active(11119) || Active(11120) || Active(11121) || Active(11298);
            float radius = rocks ? Math.Clamp(Vector2.Distance(f.Here, Centre) + Clearance, 11.5f, 19f) : 19f;
            var to = DodgeSpot(f, f.Here, 10, radius, danger.Immediate ? danger.Due : 0);
            return danger with { To = to, KeepMoving = true, Walk=WalkId.FloorEscape };
        }
    }

    internal sealed class Garuda : IMechanic
    {
        const uint Boss=0x2212, Sister=0x2213, Satin=0x2215, Spiny=0x2216, Shield=0x1E8F68;
        const uint Low=1525, High=380, Woken=1529;
        static readonly Vector2 West=new(93.3f,100), South=new(100,103);
        long slip, cleave, song, groupWest, plumes, storm, shriek, bubbleUntil, frictionDue, frictionUntil;
        long blast, sisterWindow, sistersUntil, sisterRainUntil, wheel, tornado, eye, meso;
        const int SisterRainWait=4000, FrictionCast=2000;
        long stormHit=-1;
        long lastFriction=-10000, lastCyclone=-10000, lastExplosion=-1, firstLoss=-1;
        const int CleanseWindow=750;
        long firstTwoUntil, myTwoUntil, cleansedAt=-1;
        long otherTwoUntil, otherLoss=-1, previousExplosion=-1, lastBlast=-1;
        uint otherHadTwo, firstKO;
        long lateKO=-1;
        bool unclearKO, firstPaired, sawFirstLow, shriekHit, sawHigh, entryIssued;
        float beforeDamage, lowestHp;
        uint healer, spinyTarget, cycloneTarget, shieldId, bait, firstHadTwo, firstCleared;
        int cyclones, frictions;
        bool secondWave, seenMeso, woken, shieldGone, estimatedSlip;
        Vector2? origin, facing, explosion, bubble, lipAxis, frictionSpot, cleanseSpot, wheelAt, tornadoIn;
        readonly record struct Link(uint Source,uint Holder,Vector2 From,long Seen,uint Last=0,bool Resolved=false,bool Lost=false)
        {
            internal bool Pending => Source!=0 && !Resolved;
            internal uint Endpoint => Holder!=0 ? Holder : Last;
        }
        Link east, west;
        Dictionary<uint,uint>? unplacedLinks;

        bool NormalSisters(long t) => !woken && !seenMeso && !secondWave && (sisterWindow>t || sistersUntil>t);
        static string HoldBait(bool se) => se?"HOLD SE · NO DASH":"HOLD SW · NO DASH";

        // A late effect can straddle the predicted hit. Never extend the movement
        // deadline on a transfer, or wait indefinitely for a missing sister.
        internal bool TethersActive(long t) => meso!=0 && t<meso+500;

        static uint First(Frame f)
        {
            if ((uint)f.C.FirstCleanse>=4) return 0;
            int seat=4+(int)f.C.FirstCleanse;
            uint id=f.Seats[seat];
            return f.Seat(id)==seat && f.IsDps(id) ? id : 0;
        }
        static bool Feeder(Frame f) => f.Slot==f.C.FirstCleanse || f.Slot==f.C.SecondCleanse;
        static Cue? ThermalConflict(Frame f) => f.SlotConflict ? CheckSlot :
            !f.C.ThermalPlan ? new Cue("CHECK · THERMAL SLOTS") : null;

        // A KO across the Frictions breaks the first player's stack sequence.
        // Remember the actor through a raise, never a missing row or zero HP.
        // With two Low, distinguish a witnessed KO still holding both from
        // a simultaneous loss/blast, or a cleanse confirmed before the KO.
        void ObserveFirstKO(Frame f)
        {
            if (frictions is not (1 or 2) || bubbleUntil<=f.T || firstKO!=0 ||
                f.Slot!=f.C.SecondCleanse || ThermalConflict(f)!=null) return;
            uint id=First(f);
            if (id==0 || id==f.Me) return;
            bool dead=false;
            foreach (var a in f.Party) {
                if (a.Id!=id) continue;
                if (!a.Dead || dead) return;
                dead=true;
            }
            if (!dead) return;
            firstKO=id;
            bool holding=f.Status(id,Low)==2;
            if (firstHadTwo!=id && !holding) return;
            firstTwoUntil=0;
            if (firstPaired && firstCleared==id && firstLoss<f.T && lastExplosion<f.T) return;
            lateKO=f.T;
            unclearKO=!holding || firstCleared!=0 || lastBlast>=0 && f.T-lastBlast<=CleanseWindow;
        }

        // Low can update before the second hit packet, or before our own
        // stacks appear. Record each person's evidence independently.
        void SawTwo(Frame f,uint who,long t,float remaining)
        {
            if (who==0 || f.At(who)==null) return;
            long until=remaining>0 && remaining<10000 ? t+(long)(remaining*1000) : long.MaxValue;
            if (who==First(f)) {
                // Live stacks after a raise supersede the old KO.
                if (who==firstKO) { firstKO=0; lateKO=-1; unclearKO=false; }
                firstHadTwo=who; firstTwoUntil=until;
            }
            else if (who!=f.Me) { otherHadTwo=who; otherTwoUntil=until; }
            if (who==f.Me) myTwoUntil=until;
        }

        void PairFirst()
        {
            if (firstLoss<0) return;
            // When two losses straddle one hit, require a distinct hit for
            // each. Packet order alone can't identify the first DPS's blast.
            static bool Near(long hit,long loss) => hit>=0 && loss>=0 && Math.Abs(hit-loss)<=CleanseWindow;
            bool Matches(long hit,long other) => Near(hit,firstLoss) && (!Near(hit,otherLoss) || Near(other,otherLoss));
            firstPaired=Matches(lastExplosion,previousExplosion) || Matches(previousExplosion,lastExplosion);
        }

        void LostLow(Frame f,uint who,long t)
        {
            if (who==0 || f.At(who)==null) return;
            if (who==f.Me && t<myTwoUntil && cleansedAt<0 && t<bubbleUntil) cleansedAt=t;

            // A tank can also cleanse two stacks. Match the assigned first
            // DPS's actual loss to a nearby Super Cyclone in either order.
            // Never slide the window forward on repeated High snapshots.
            if (who==otherHadTwo && t<otherTwoUntil && otherLoss<0) {
                otherLoss=t;
                PairFirst();
            }
            if (who!=firstHadTwo || t>=firstTwoUntil || firstCleared!=0) return;
            firstCleared=who;
            firstLoss=t;
            PairFirst();
        }

        void ObserveLow(Frame f,uint who)
        {
            if (who==0) return;
            if (f.Dead(who)) {
                if (who==f.Me) myTwoUntil=0;
                if (who==firstHadTwo) firstTwoUntil=0;
                if (who==otherHadTwo) otherTwoUntil=0;
                return;
            }
            int low=f.Status(who,Low);
            if (low==2) SawTwo(f,who,f.T,f.Remaining(who,Low));
            else if (low==0 && f.Status(who,High)>0) LostLow(f,who,f.T);
        }

        void StartShield(uint id,Vector2 pos,long t)
        {
            // One shield per phase. It stops cleansing before the object is removed;
            // a duplicate observation cannot restart that window.
            if (shieldGone || bubble!=null || frictions!=0) return;
            shieldId=id; bubble=pos; bubbleUntil=t+22500;
        }

        public void Event(in Signal e,Frame f)
        {
            long t=e.T;
            var boss=f.Find(Boss);
            if (e.Kind is Kind.Gain or Kind.Lose) {
                if (e.Id==Woken && (e.Base==Boss || boss?.Id==e.Source)) woken=e.Kind==Kind.Gain;
                if (e.Id==High && e.Source==f.Me && frictions==0 && (e.Kind==Kind.Gain || !shriekHit))
                    sawHigh=e.Kind==Kind.Gain;
                if (e.Id==Low && e.Kind==Kind.Gain && e.Param==2 && frictions>=1)
                    SawTwo(f,e.Source,t,e.Remaining);
                if (e.Id==Low && e.Kind==Kind.Lose) {
                    ObserveFirstKO(f);
                    if (e.Source==firstKO && lateKO==t) unclearKO=true;
                    if (frictions==2) LostLow(f,e.Source,t);
                }
                return;
            }
            if (e.Kind==Kind.Spawn) {
                if (e.Id==Shield && e.Pos is Vector2 p && Inside(p)) StartShield(e.Source,p,t);
                if (e.Id is Satin or Spiny) {
                    plumes=t+21000;
                    if (frictions>0 || sisterWindow>0 || sistersUntil>0) secondWave=true;
                }
                return;
            }
            if (e.Kind==Kind.Despawn) {
                if (e.Id==Spiny) spinyTarget=0;
                if (east.Pending && east.Source==e.Source) east=east with { Lost=true };
                if (west.Pending && west.Source==e.Source) west=west with { Lost=true };
                if (e.Id==Shield && (shieldId==0 || e.Source==shieldId)) { shieldGone=true; bubble=null; bubbleUntil=0; }
                return;
            }
            if (e.Kind==Kind.Icon && e.Id==16) {
                if (sisterWindow>t || sistersUntil>t || f.IsDps(e.Source) || frictions>0) {
                    song=0; sistersUntil=t+5600;
                } else { healer=e.Source; song=t+5200; }
                return;
            }
            if (e.Kind is Kind.Link or Kind.Unlink) {
                if (e.Id==17) {
                    if (e.Kind==Kind.Link) {
                        spinyTarget=e.Target;
                        if (plumes<=t) plumes=t+21000;
                    } else if (e.Target==0 || e.Target==spinyTarget) spinyTarget=0;
                    return;
                }
                if (e.Id!=4 || e.Source==0 || seenMeso && !TethersActive(t)) return;
                if (east.Source==e.Source || west.Source==e.Source) {
                    ref var line=ref (east.Source==e.Source ? ref east : ref west);
                    if (line.Resolved || t<line.Seen) return;
                    if (e.Kind==Kind.Link) {
                        var pos=e.Pos??f.At(e.Source);
                        line=new(e.Source,e.Target,pos??line.From,t,Lost:pos==null && line.Lost);
                    }
                    // Removal revokes ownership, not the pending splash. Keep the
                    // last endpoint for avoidance only, until a new catch or hit.
                    else if (line.Holder!=0 && (e.Target==0 || e.Target==line.Holder))
                        line=line with { Last=line.Holder, Holder=0, Seen=t };
                    return;
                }
                if (e.Kind==Kind.Unlink) {
                    if (unplacedLinks!=null && unplacedLinks.TryGetValue(e.Source,out var holder) &&
                        (e.Target==0 || e.Target==holder)) unplacedLinks[e.Source]=0;
                    return;
                }
                var from=e.Pos;
                bool sister=e.Base==Sister || unplacedLinks?.ContainsKey(e.Source)==true;
                foreach (var a in f.Actors) if (a.Id==e.Source && a.Base==Sister) {
                    sister=true; from??=a.Pos; break;
                }
                if (!sister) return;
                if (!seenMeso) { seenMeso=true; meso=t+5100; secondWave=true; }
                // A known sister with no bearing still owns a line. Its partner's
                // valid observation must not release a blind walk or pickup.
                if (from is not Vector2 s || !Inside(s,50) || MathF.Abs(s.X-100)<12 || MathF.Abs(s.Y-100)>5 ||
                    (s.X>100 ? east : west).Source!=0) {
                    (unplacedLinks??=new())[e.Source]=e.Target;
                    return;
                }
                unplacedLinks?.Remove(e.Source);
                if (s.X>100) east=new(e.Source,e.Target,s,t); else west=new(e.Source,e.Target,s,t);
                return;
            }
            if (e.Kind==Kind.Timeline && e.Id==7738 && e.Base is Boss or Sister ||
                e.Kind is Kind.Cast or Kind.Hit && e.Id==11085) {
                sisterRainUntil=0;
                if (t<sisterWindow && !secondWave && (e.Kind==Kind.Cast || e.Kind==Kind.Timeline && e.Base==Sister))
                    sistersUntil=t+10000;
            }
            if (e.Kind==Kind.Cast) {
                switch (e.Id) {
                    case 11091:
                        // A packet can correct both parts of the cast pose, not
                        // its clock. Later actor polls cannot swivel that lock.
                        if (slip<=t) { slip=t+2500; origin=facing=null; }
                        else if (e.EstimatedFacing || estimatedSlip && (e.Pos==null || e.Rotation==null)) break;
                        estimatedSlip=e.EstimatedFacing;
                        origin=e.Pos ?? origin ?? boss?.Pos;
                        if (e.Rotation is float r) facing=Forward(r);
                        else if (facing==null && boss is Actor b) facing=Forward(b.Rotation);
                        if (plumes>t || groupWest>t) cleave=slip+3500;
                        break;
                    case 11078 when stormHit<0:
                        if (storm==0) storm=t+3000;
                        explosion=e.Pos ?? explosion ?? f.Find(Spiny)?.Pos;
                        spinyTarget=0; groupWest=plumes=0; break;
                    case 11092: shriek=t+3000; frictionUntil=t+16000; groupWest=plumes=0; break;
                    case 11080:
                        if (frictionDue==0) { frictionDue=t+FrictionCast; bait=0; }
                        if (e.Target!=0 && e.Target!=e.Source) bait=e.Target;
                        frictionUntil=t+11000; break;
                    case 11093: if (!seenMeso && !woken) blast=t+3000; break;
                    case 11090: eye=t+3000; break;
                    case 11086:
                        if (wheel<=t) { wheel=t+3000; wheelAt=null; }
                        wheelAt=e.Pos ?? wheelAt ?? boss?.Pos;
                        woken|=f.Status(e.Source,Woken)>0;
                        if (NormalSisters(t)) {
                            // Consume the approach window even if Wheel's effect is lost.
                            // The next Rain is the exit, not another trip to the stack.
                            sisterWindow=0; sistersUntil=wheel;
                            sisterRainUntil=wheel+SisterRainWait;
                        }
                        break;
                }
                return;
            }
            if (e.Kind!=Kind.Hit) return;
            switch (e.Id) {
                case 11091: slip=0; break;
                case 11088: cleave=0; break;
                case 11074: song=0; groupWest=t+11000; break;
                case 11077:
                    if (t-lastCyclone<1000) break;
                    lastCyclone=t;
                    uint tank=e.Target!=0 ? e.Target : spinyTarget;
                    cyclones=tank==cycloneTarget ? cyclones+1 : 1;
                    cycloneTarget=tank;
                    if (spinyTarget==0 && f.Seat(tank) is 0 or 1) spinyTarget=tank;
                    break;
                case 11078 when stormHit<0:
                    // Spiny can slide after starting the cast. Only the actual
                    // impact, never the cast origin or a timer, can stage entry.
                    stormHit=t; storm=0; spinyTarget=0; plumes=groupWest=0;
                    explosion=e.Pos is Vector2 hit && Inside(hit)?hit:null;
                    frictionUntil=t+20000; break;
                case 11092:
                    shriekHit=true; shriek=0; frictionUntil=t+13000;
                    sawHigh|=f.Status(f.Me,High)>0;
                    break;
                case 11080:
                    if (t-lastFriction<1000) break;
                    lastFriction=t; frictionDue=0; bait=0; frictionSpot=null;
                    frictions++; frictionUntil=t+(frictions==1 ? 9000 : 12000);
                    ObserveFirstKO(f);
                    if (frictions==2) BeginRecovery(f);
                    break;
                case 11189:
                    // A blast just before Friction 2 still deals delayed damage,
                    // but cannot count as the first player's detonation.
                    if (frictions==1) ObserveFirstKO(f);
                    if (lateKO>=0 && t-lateKO<=CleanseWindow) unclearKO=true;
                    lastBlast=t;
                    if (frictions==2) {
                        // Another blast invalidates any previously observed heal,
                        // even if we already matched the assigned first cleanser.
                        previousExplosion=lastExplosion;
                        lastExplosion=t;
                        BeginRecovery(f);
                        if (!firstPaired) PairFirst();
                    }
                    break;
                case 11093:
                    blast=0; frictionUntil=bubbleUntil=0;
                    if (!seenMeso && !woken) sisterWindow=t+25000;
                    break;
                case 11083: song=0; sistersUntil=Math.Max(wheel,t+500); break;
                case 11090: eye=0; break;
                case 11086:
                    woken|=f.Status(e.Source,Woken)>0;
                    if (wheel==0 && NormalSisters(t)) sisterRainUntil=t+SisterRainWait;
                    wheel=sistersUntil=sisterWindow=0; secondWave=true;
                    wheelAt??=e.Pos ?? boss?.Pos;
                    if (woken && tornado==0) tornado=t+2100;
                    break;
                case 11087: tornado=0; cleave=t+2800; break;
                case 11081:
                    seenMeso=true;
                    if (east.Source==e.Source && east.Pending) east=new(e.Source,0,east.From,t,Resolved:true);
                    if (west.Source==e.Source && west.Pending) west=new(e.Source,0,west.From,t,Resolved:true);
                    unplacedLinks?.Remove(e.Source);
                    if (!east.Pending && !west.Pending && unplacedLinks is not { Count:>0 }) meso=0;
                    break;
            }
        }

        bool StormActive(long t) => storm!=0 && !shieldGone && bubble==null && t<storm+500;

        bool SlipLocked(Frame f) => slip>f.T || slip!=0 && f.Floor.Active(11091);
        // The estimated deadline is for moving, not proof that the hit landed.
        // A real Downburst clears cleave immediately, even within this grace.
        bool Cleaving(long t) => cleave!=0 && t<cleave+500;
        bool PersonalBurst(Frame f,Actor? boss) => Cleaving(f.T) && !SlipLocked(f) &&
            boss is { Targetable:true, Target:>0 } live && live.Target==f.Me;

        // Rotation can lag a target swap. Only the actual live party target
        // gives a second bearing; our own bearing would move with the arrow.
        static Vector2? DownburstAim(Frame f,Actor boss)
        {
            if (boss.Target==0 || boss.Target==f.Me || !float.IsFinite(boss.Rotation) || !Inside(boss.Pos)) return null;
            foreach (var member in f.Party) {
                if (member.Id!=boss.Target) continue;
                if (member.Dead || !Inside(member.Pos)) return null;
                var aim=member.Pos-boss.Pos;
                return aim.LengthSquared()>.25f ? Vector2.Normalize(aim) : null;
            }
            return null;
        }

        static bool Frontal(Vector2 offset,Vector2 axis) => offset.LengthSquared()<149 &&
            Vector2.Dot(offset,axis)>.39f*offset.Length()-.55f;

        // Cast locks stay fixed, but Downburst and the Song lane follow their targets.
        bool Safe(Frame f,Vector2 p)
        {
            if (!Inside(p,eye>f.T || TethersActive(f.T) ? 11.5f : 19) || !f.Floor.Safe(p,.45f)) return false;
            if (StormActive(f.T) && explosion is Vector2 g && Vector2.Distance(p,g)<7) return false;
            if (wheel>f.T && wheelAt is Vector2 w && Vector2.Distance(p,w)<9.2f) return false;
            if (song>f.T && f.At(healer) is Vector2 h && (f.Find(Boss)?.Pos ?? origin) is Vector2 singer) {
                var dir=h-singer;
                if (dir.LengthSquared()>1 && Vector2.Dot(p-singer,dir)>-.65f*dir.Length()) return false;
            }
            bool locked=SlipLocked(f);
            if (locked || Cleaving(f.T) || TethersActive(f.T)) {
                // Once the effect lands, the old cast pose is not evidence
                // for a new frontal. Only the live boss can supply that.
                var at=locked ? origin : null; var face=locked ? facing : null;
                Vector2? aim=null;
                if (!locked && f.Find(Boss) is { Targetable:true } live) {
                    // Personal aggro follows us. Don't spin a tether escape
                    // around our own bearing as the model turns.
                    if (Cleaving(f.T) && live.Target!=0 && live.Target==f.Me) return true;
                    at=live.Pos; face=Forward(live.Rotation);
                    if (Cleaving(f.T)) aim=DownburstAim(f,live);
                }
                if (at is Vector2 a && face is Vector2 d) {
                    var v=p-a;
                    if (Frontal(v,d) || aim is Vector2 next && Frontal(v,next)) return false;
                }
            }
            return true;
        }

        // Only the south stack can overlap a temporary holder. A tank on its own
        // side or the assigned DPS keeps its exclusion even before moving away.
        static bool Passing(Frame f,Link line,bool dpsSide)
        {
            if (line.Holder==0) return false;
            if (line.Holder==f.Me) return true;
            int seat=f.Seat(line.Holder);
            return seat>=0 && (dpsSide ? seat!=4+(int)f.C.GarudaTether : seat>=2) &&
                f.At(line.Holder) is Vector2 p && Vector2.DistanceSquared(p,South)<=4;
        }

        const float Splash=4, SplashGoal=4.25f;
        static bool Clips(Vector2 p,Vector2 from,Vector2? end,float clearance,bool passing=false) =>
            end is Vector2 h && (!passing && Vector2.DistanceSquared(p,h)<clearance*clearance ||
                Segment(p,from,h)<(clearance==Splash ? 1.4f : 1.6f));

        // A legal landing on the far side can still steal a tether on the way.
        // Check the finite line and both ends, allowing an exit from inside it.
        static bool Cuts(Vector2 here,Vector2 p,Vector2 from,Vector2? end)
        {
            if (end is not Vector2 h || p==here) return false;
            if (Segment(h,here,p)<MathF.Min(1.4f,Vector2.Distance(here,h))-.01f ||
                Segment(from,here,p)<MathF.Min(1.4f,Vector2.Distance(here,from))-.01f) return true;
            var v=from-h;
            var normal=new Vector2(-v.Y,v.X);
            float a=Vector2.Dot(here-h,normal), b=Vector2.Dot(p-h,normal);
            if (a*b>=0) return false;
            float along=Vector2.Dot(Vector2.Lerp(here,p,a/(a-b))-h,v);
            return along>0 && along<v.LengthSquared();
        }

        // A player already inside the buffer can leave, but never cut deeper.
        static bool Outside(Vector2 shield,Vector2 from,Vector2 to) =>
            Vector2.DistanceSquared(from,shield)<=6.25f*6.25f
                ? Vector2.Dot(from-shield,to-from)>=0
                : Segment(shield,from,to)>=6.25f;

        // The mark is where to aim, not a requirement to centre. Only look
        // for an alternative when the assigned spot is actually obstructed.
        Cue Move(Frame f,string text,Vector2 focus,float radius,long due=0,int edge=0,
            Vector2? target=null,int side=0,bool handoff=false,bool isolate=false,Vector2? mark=null)
        {
            bool passEast=handoff && Passing(f,east,f.C.DpsEast);
            bool passWest=handoff && Passing(f,west,!f.C.DpsEast);
            bool active=TethersActive(f.T);
            // A dodge, a pass and the subsequent stack can all use the same
            // landing. Keep the walk, not its old label or its old permission
            // to overlap a temporary holder.
            var id=focus==f.Here && radius>=1 ? WalkId.GarudaEscape : WalkId.GarudaMove;
            Vector2? southWalk=active && focus==South && f.Previous is
                { Walk:WalkId.GarudaMove, To:Vector2 walk, KeepMoving:true, Bend:null, MarkerOnly:false } &&
                Vector2.DistanceSquared(walk,South)<=4 ? walk : null;
            Vector2? End(Link line) => active && line.Endpoint!=0 && line.Endpoint!=f.Me ? f.At(line.Endpoint) : null;
            var eastEnd=End(east);
            var westEnd=End(west);
            bool Uncertain(Link line,Vector2? end) => active && line.Pending &&
                (line.Holder==0 || line.Holder!=f.Me && end==null);
            bool Valid(Vector2 p) {
                // A correction can be outside the original search pocket.
                // The splash, shield edge and safe approach still apply.
                if (Vector2.DistanceSquared(p,focus)>radius*radius &&
                    !(edge!=0 && target!=null && p==frictionSpot)) return false;
                if (!Safe(f,p) || target is Vector2 hit && Vector2.DistanceSquared(p,hit)>20.25f) return false;
                if (bubbleUntil>f.T && bubble is Vector2 c) {
                    float dist=Vector2.Distance(p,c);
                    if (edge<0 && (dist>5.5f || frictions==2 && p!=f.Here &&
                        Vector2.Dot(f.Here-c,p-c)<Vector2.DistanceSquared(p,c))) return false;
                    if (edge>0 || edge==0 && f.Status(f.Me,Low)>0) {
                        if (dist<6.5f || !Outside(c,f.Here,p)) return false;
                    }
                }
                if (p!=f.Here && !f.Floor.TravelClear(f.Here,p,f.T)) return false;
                if (side!=0 && (p.X-100)*side<6.2f) return false;
                if (!active) return true;
                float clearance=p==f.Here ? Splash : p==f.Previous?.To ? 4.1f : SplashGoal;
                if (side!=0 || isolate) {
                    foreach (var a in f.Party)
                        if (a.Id!=f.Me && !a.Dead && Vector2.DistanceSquared(p,a.Pos)<clearance*clearance) return false;
                }
                return (passEast && p==f.Here || !Clips(p,east.From,eastEnd,clearance,passEast)) &&
                    (passWest && p==f.Here || !Clips(p,west.From,westEnd,clearance,passWest)) &&
                    !Cuts(f.Here,p,east.From,eastEnd) && !Cuts(f.Here,p,west.From,westEnd);
            }
            if (Valid(f.Here)) return new(text,f.Here,Due:due,
                KeepMoving:passEast || passWest || Uncertain(east,eastEnd) || Uncertain(west,westEnd),Rapid:true);
            Vector2 point=mark??focus;
            // Keep a safe correction until this splash resolves, without rotating the lane.
            if (target!=null && frictionSpot is Vector2 kept && Valid(kept)) point=kept;
            else if (edge!=0 && Valid(point)) return new(text,point,Due:due,KeepMoving:true,Rapid:true);
            else if (southWalk is Vector2 stackWalk && Valid(stackWalk)) point=stackWalk;
            else if (edge==0 && southWalk==null && f.Previous?.Due==due && f.Retain(id,out var prior) && Valid(prior))
                point=prior;
            else if (edge!=0 || !Valid(point)) {
                float best=float.MaxValue;
                void Consider(Vector2 p) {
                    float d=Vector2.DistanceSquared(f.Here,p);
                    if (d<best && Valid(p)) { point=p; best=d; }
                }
                if (target is Vector2 stack) {
                    var share=NearestInDisc(f.Here,stack,4.35f);
                    if (Valid(share)) return new(text,share,Due:due,KeepMoving:true,Rapid:true);
                }
                if (active && focus==f.Here) {
                    void Escape(Vector2? end) {
                        if (end is not Vector2 h) return;
                        var away=f.Here-h;
                        if (away.LengthSquared() is >.001f and <Splash*Splash)
                            Consider(h+Vector2.Normalize(away)*(SplashGoal+.05f));
                    }
                    Escape(eastEnd);
                    Escape(westEnd);
                }
                int rings=(int)MathF.Ceiling(radius/.6f);
                for (int i=1;i<=rings;i++) {
                    float r=radius*i/rings;
                    if (focus==f.Here && r*r>=best) break;
                    for (int j=0;j<24;j++) Consider(focus+r*Forward(j*MathF.PI/12));
                }
                if (best==float.MaxValue) return new("CHECK · NO SAFE STACK",Due:due);
            }
            return new(text,point,Due:due,KeepMoving:true,Rapid:true) { Walk=id };
        }

        Vector2? lastExit;
        long exitRain;
        bool predictedRain;
        // The last position on the client can be ahead of the damage snapshot.
        // Aim about one movement update past the rim; keep a tighter verified
        // exit if another mechanic or the remaining walk requires it.
        const float RainGoal=1.75f, RainHold=1.25f;

        bool RainSettled(Frame f) => f.Floor.ClearOfRain(f.Here,RainHold) ||
            lastExit is Vector2 stop && Vector2.DistanceSquared(f.Here,stop)<=.09f;

        // A scream predicts 2.5s ahead. The one-second helpers replace it,
        // often changing both deadline and label, but not the assignment.
        void RainWave(Frame f)
        {
            long rain=f.Floor.LatestEnd(11085,11085,0);
            if (rain>exitRain && (exitRain<=f.T || rain>f.T+1000 || !predictedRain && rain-exitRain>=500))
                lastExit=null;
            if (rain!=exitRain) predictedRain=rain>f.T+1000;
            exitRain=rain;
        }

        Cue Avoid(Frame f,string text,long due)
        {
            if (wheel>f.T && wheelAt is Vector2 w && !Safe(f,f.Here) && bubbleUntil<=f.T) {
                if (f.Previous?.Due==due && f.Retain(WalkId.GarudaEscape,out var prior) && Safe(f,prior) &&
                    f.Floor.TravelClear(f.Here,prior,f.T))
                    return new(text,prior,Due:due,KeepMoving:true,Rapid:true) { Walk=WalkId.GarudaEscape };
                var ray=f.Here-w;
                if (ray.LengthSquared()>.01f && ray.LengthSquared()<9.45f*9.45f) {
                    var to=w+Vector2.Normalize(ray)*9.45f;
                    if (Safe(f,to) && f.Floor.TravelClear(f.Here,to,f.T))
                        return new(text,to,Due:due,KeepMoving:true,Rapid:true) { Walk=WalkId.GarudaEscape };
                }
            }
            var blast=StormActive(f.T) ? explosion : null;
            bool rain=f.Floor.Rain;
            if (wheel>f.T || meso>f.T || !rain && blast==null)
                return Move(f,text,f.Here,13,due);
            var shield=bubbleUntil>f.T && f.Status(f.Me,Low)>0 ? bubble : null;
            if ((shield is not Vector2 centre || Vector2.DistanceSquared(f.Here,centre)>=6.5f*6.5f) &&
                Safe(f,f.Here) && (!rain || RainSettled(f)))
                return new(text,f.Here,Due:due,Rapid:true);
            bool Room(Vector2 p) => (blast is not Vector2 c || Vector2.DistanceSquared(p,c)>=7.4f*7.4f) &&
                (!rain || f.Floor.ClearOfRain(p,RainGoal));

            var offset=f.Here-blast.GetValueOrDefault();
            float range=blast!=null ? offset.Length() : 0;
            bool canExit=blast!=null && range<7 && range+f.Reach(storm)>=7;
            bool Clear(Vector2 p) {
                if (!Safe(f,p)) return false;
                // A Low carrier may already be inside when Rain starts. Exit
                // without cutting deeper through the shield or re-entering it.
                if (shield is Vector2 b && (Vector2.DistanceSquared(p,b)<6.5f*6.5f || !Outside(b,f.Here,p))) return false;
                if (blast is Vector2 c) {
                    if (range>=7 && Segment(c,f.Here,p)<7) return false;
                    if (canExit && Vector2.DistanceSquared(c,f.WalkAt(f.Here,p,storm))<49) return false;
                    if (range<7 && !canExit && Vector2.Dot(offset,p-f.Here)<0) return false;
                }
                return f.Floor.TravelClear(f.Here,p,f.T,escaping:true);
            }
            // The first circle may resolve before the walk ends. Clear checks
            // the actual crossing at each impact, including the settled Spiny.
            if (lastExit is Vector2 kept && Clear(kept))
                return new(text,kept,Due:due,KeepMoving:true,Rapid:true,Immediate:rain);
            lastExit=null;

            // Spend at most .6y extra to finish toward mid. Start each ray at
            // the actual Spiny's rim, not at a fixed west marker or the player.
            var inward=f.Here==Centre ? Vector2.UnitY : Vector2.Normalize(Centre-f.Here);
            float best=float.MaxValue;
            for (int i=0;i<24;i++) {
                var dir=Rotate(inward,i*MathF.PI/12);
                float bias=.3f*(1-Vector2.Dot(dir,inward));
                float start=.25f;
                if (blast!=null && range<7) {
                    float along=Vector2.Dot(offset,dir);
                    start=MathF.Sqrt(7.2f*7.2f-range*range+along*along)-along;
                }
                for (float d=start;d<=13;d+=.25f) {
                    float score=d+bias;
                    if (score>=best) break;
                    var point=f.Here+d*dir;
                    if (!Clear(point)) continue;
                    // Preserve a tight gap or a late exit if there's no room
                    // for another step before impact.
                    bool roomy=Room(point);
                    if (!roomy) score+=rain ? RainGoal : .6f;
                    if (score<best) { lastExit=point; best=score; }
                    if (roomy) break;
                }
            }
            return lastExit is Vector2 goal ? new(text,goal,Due:due,KeepMoving:true,Rapid:true,Immediate:rain) :
                new("CHECK · NO SAFE EXIT",Due:due) { ActionRequired=true };
        }

        // Friction and Super Cyclone hit us too. Wait for our actual damage
        // and heal; a missing row, raise or HP change elsewhere isn't a release.
        void BeginRecovery(Frame f)
        {
            entryIssued=false;
            beforeDamage=lowestHp=f.Health(f.Me);
        }

        bool Recovered(Frame f,bool first)
        {
            // The blast effect can precede damage by 0.5–0.7s.
            if (f.T<=lastFriction || lastBlast>=0 && f.T-lastBlast<500) return false;
            float hp=f.Health(f.Me);
            if (!(hp>0 && hp<=1)) return false;
            lowestHp=MathF.Min(lowestHp,hp);
            return (lastBlast<0 || f.T-lastBlast>=700) && beforeDamage-lowestHp>=.05f &&
                hp-lowestHp>=.05f && hp>=(first ? .90f : .78f);
        }

        // Pick our side once at the impact/shield. A splash correction
        // expires with its cast, not with the shield.
        Vector2 Lip(Frame f,Vector2 c,float radius)
        {
            if (lipAxis==null) {
                var dir=f.Here-c;
                if (dir.LengthSquared()<9) dir=Centre-c;
                lipAxis=dir.LengthSquared()<.01f ? Vector2.UnitX : Vector2.Normalize(dir);
            }
            return c+radius*lipAxis.Value;
        }

        // When the splash is around the shield, join one or two tangents
        // before entering the stack. Never cut through a live shield with Low.
        Cue? AroundShield(Frame f,string text,Vector2 c,Vector2 stack)
        {
            const float rim=6.26f;
            var radial=f.Here-c;
            float r=radial.Length();
            if (r<.01f) return null;
            float shortest=float.MaxValue;
            var normal=radial/r;
            float contact=MathF.Acos(MathF.Min(1,rim/r));
            Cue? best=null;
            void Try(Vector2 bend,Vector2? second=null) {
                var last=second??bend;
                // Leave a little splash margin for the outward projection at the lip.
                var goal=frictionSpot??NearestInDisc(last,stack,4.35f);
                var offset=goal-c;
                if (offset.LengthSquared()<.01f) return;
                if (frictionSpot==null && offset.LengthSquared()<6.51f*6.51f) goal=c+Vector2.Normalize(offset)*6.51f;
                if (Vector2.DistanceSquared(goal,stack)>4.5f*4.5f || Segment(c,last,goal)<6.25f) return;
                var walk=new Cue(text,goal,Due:frictionDue,Immediate:true,Rapid:true).Via(bend,second);
                float length=walk.DistanceFrom(f.Here);
                if (length>shortest || !Safe(f,goal) || !f.Floor.TravelClear(f.Here,goal,f.T,bend,second)) return;
                best=walk; shortest=length;
            }
            for (int sign=-1;sign<=1;sign+=2) {
                var touch=Rotate(normal,sign*contact)*rim;
                var tangent=new Vector2(-touch.Y,touch.X)*sign;
                for (int i=1;i<=32;i++) {
                    float angle=i*MathF.PI/72;
                    var bend=c+touch+tangent*MathF.Tan(angle/2);
                    if (Vector2.Distance(f.Here,bend)>shortest) break;
                    if (!Inside(bend,19) || !Outside(c,f.Here,bend)) continue;
                    Try(bend);
                    var second=c+Rotate(bend-c,sign*angle);
                    if (Inside(second,19) && Segment(c,bend,second)>=6.25f) Try(bend,second);
                }
            }
            return best;
        }

        Cue OutsideFriction(Frame f,Vector2 c)
        {
            Vector2? target=frictionDue!=0 && bait!=0 ? f.At(bait) : null;
            bool missing=frictionDue!=0 && target==null;
            var splash=bait!=f.Me ? target : null;
            string text=missing ? "CHECK STACK · STAY OUT" : Vector2.DistanceSquared(f.Here,c)<6.5f*6.5f ?
                "STEP OUT" : splash!=null ? "STACK OUTSIDE" : "OUTSIDE";
            var mark=Lip(f,c,6.8f);
            // A distant confirmed splash can require leaving the usual lip.
            var step=splash is Vector2 far && Vector2.DistanceSquared(far,c)>12.5f*12.5f
                ? Move(f,text,far,4.5f,frictionDue,edge:1,target:far,mark:mark)
                : Move(f,text,c,8.25f,frictionDue,edge:1,target:splash,mark:mark);
            if (step.To==null) {
                if (splash is not Vector2 stack) return new("CHECK STACK · STAY OUT",Due:frictionDue) { ActionRequired=true };
                var route=AroundShield(f,text,c,stack);
                if (route==null && frictionSpot!=null) {
                    frictionSpot=null;
                    route=AroundShield(f,text,c,stack);
                }
                if (route is not Cue around) return new("CHECK STACK · STAY OUT",Due:frictionDue) { ActionRequired=true };
                step=around;
            }
            if (missing) return step with { ActionRequired=true,Immediate=step.KeepMoving };
            if (splash!=null && step.KeepMoving) frictionSpot=step.To;
            return step.KeepMoving ? step with { Immediate=true } : step with { Text="OUTSIDE" };
        }

        Cue ShieldEntry(Frame f,Cue step,bool immediate=false,long? depart=null)
        {
            if (step.To is not Vector2 goal) return frictions==2 ? new("NO SAFE ENTRY · STAY OUT") : step;
            if (!step.KeepMoving) {
                if (frictions!=2) return step;
                return new(entryIssued ? "INSIDE · WAIT FOR CLEANSE" : "INSIDE · CHECK LOW",f.Here) { ActionRequired=true };
            }
            long until=frictions==2 ? step.Due : bubbleUntil;
            if (Vector2.Distance(f.Here,goal)>=f.Reach(until,depart))
                return new("LATE · CHECK SHIELD · STAY OUT",goal,Due:until) { MarkerOnly=true,ActionRequired=true };
            return step with { Immediate=immediate };
        }

        // A preview never authorizes entry. Only a displacement across the
        // shield changes the side; the shield and Low must both still be live.
        Cue CleanseEntry(Frame f,Vector2 c,long release)
        {
            long due=Math.Min(bubbleUntil,myTwoUntil);
            var mark=cleanseSpot??Lip(f,c,5.2f);
            var radial=f.Here-c;
            if (radial.LengthSquared()>5.45f*5.45f && Vector2.Dot(radial,mark-c)<Vector2.DistanceSquared(mark,c))
                mark=c+Vector2.Normalize(radial)*5.2f;
            var step=ShieldEntry(f,Move(f,"CLEANSE NOW",c,5.45f,due,edge:-1,mark:mark),immediate:true,depart:release);
            if (step.KeepMoving) cleanseSpot=step.To;
            return step;
        }

        Cue? Cleanse(Frame f,Vector2 c,int low)
        {
            if (f.Dead(f.Me)) { entryIssued=false; return null; }
            if (ThermalConflict(f) is Cue conflict) { entryIssued=false; return conflict; }
            if (!Feeder(f)) {
                entryIssued=false;
                if (low!=1 && f.T-lastFriction>700) return new("CHECK LOW · STAY OUT");
                return Move(f,low==1 ? "KEEP 1 LOW · STAY OUT" : "WAIT OUTSIDE",f.Here,12,edge:1);
            }
            if (cleansedAt>=0) {
                if (!f.Witnessed(cleansedAt) || Vector2.DistanceSquared(f.Here,c)>=6.5f*6.5f) return null;
                var mark=cleanseSpot is Vector2 entry && entry!=c ? c+Vector2.Normalize(entry-c)*6.8f : Lip(f,c,6.8f);
                var exit=Move(f,"STEP OUT",c,8.25f,edge:1,mark:mark);
                if (exit.To==null) return new("CHECK EXIT · STAY CLEAR");
                return exit with { Immediate=true };
            }

            bool first=f.Slot==f.C.FirstCleanse;
            uint prior=first ? f.Me : First(f);
            if (!first && otherLoss<0)
                foreach (var a in f.Party)
                    if (a.Id!=f.Me && a.Id!=prior && (a.Id==otherHadTwo || f.Status(a.Id,Low)==2)) ObserveLow(f,a.Id);
            bool disputed=!first && unclearKO && firstKO==prior;
            bool paired=firstPaired && firstCleared==prior && f.Status(prior,Low)==0;
            bool replacing=!first && prior!=0 && firstKO==prior && !disputed &&
                (firstHadTwo==0 || lateKO>=0) && f.AtIncludingKO(prior)!=null;
            // A late KO may come after a real Friction rebound. Keep sampling
            // while waiting for order; every new blast starts a fresh trend.
            bool ready=Recovered(f,first || replacing);
            long settled=lateKO>=0 ? lateKO+CleanseWindow+1 : 0;
            if (low==2 && !disputed && (first || replacing || paired) && ready && f.T>=settled) {
                var step=CleanseEntry(f,c,f.T);
                entryIssued=!step.MarkerOnly && step.To!=null && (step.KeepMoving || entryIssued);
                return step;
            }

            entryIssued=false;
            if (low==0 && myTwoUntil!=0) return new("CHECK LOW");
            bool fading=bubbleUntil-f.T<=2000;
            string text=low!=2 ? f.T-lastFriction<700 ? "WAIT · TWO LOW" : "CHECK LOW · STAY OUT" :
                disputed ? "CHECK FIRST CLEANSE · STAY OUT" :
                !first && !replacing && !paired ? fading ? "WAIT · FIRST CLEANSE · SHIELD FADES" : "WAIT · FIRST CLEANSE" :
                fading ? "WAIT · RECOVERY · SHIELD FADES" : "WAIT · RECOVERY";
            var wait=Move(f,text,c,8.25f,fading ? bubbleUntil : 0,edge:1,mark:Lip(f,c,6.8f)) with { ActionRequired=true };
            if (wait.KeepMoving && wait.To!=null) {
                return wait with {
                    Text=Vector2.DistanceSquared(f.Here,c)<6.5f*6.5f ? "STEP OUT" : "STAGE OUTSIDE", Immediate=true
                };
            }
            if (!f.C.Previews || disputed || low!=2 || wait.To!=f.Here) return wait;
            if (!first && !replacing && (prior==0 || f.At(prior)==null || firstKO!=0 && firstKO!=prior ||
                firstCleared!=0 && (firstCleared!=prior || !firstPaired && f.T-firstLoss>CleanseWindow))) return wait;

            // Even an immediate heal cannot bypass the post-blast lock.
            // Without a matchable hit the second player still needs a fresh one.
            long release=Math.Max(settled,lastBlast<0 ? f.T : Math.Max(f.T,lastBlast+700));
            if (!first && !replacing && !firstPaired && (lastExplosion<0 || f.T-lastExplosion>CleanseWindow)) release=f.T+700;
            var preview=CleanseEntry(f,c,release);
            return preview is { KeepMoving:true, To:Vector2 next } ? wait with { Later=next,After="NEXT · CLEANSE" } : wait;
        }

        Cue? Thermal(Frame f)
        {
            if (bubbleUntil<=f.T || bubble is not Vector2 c) {
                if (frictions==2 && (!Feeder(f) || cleansedAt>=0)) return null;
                if (frictions==0 && frictionDue==0 && !shieldGone && bubble==null)
                    return new(f.Status(f.Me,Low)>0 ? "LOW · STAY OUT" : "WAIT FOR SHIELD · STAY OUT");
                return new("SHIELD GONE · STAY OUT");
            }
            int low=f.Status(f.Me,Low);
            if (frictions==2) return Cleanse(f,c,low);
            bool feed=Feeder(f);
            if (frictionDue!=0 && f.T>frictionDue+600) return new("CHECK FRICTION HIT · STAY OUT");
            if (frictions==1) {
                // Low can appear well after the hit. Don't send protected players
                // out and immediately back in while that first stack settles.
                sawFirstLow|=low==1;
                bool settling=frictionDue==0 && f.T-lastFriction<1800;
                if (settling && low==1 && ThermalConflict(f) is Cue conflict) return conflict;
                bool inside=!feed && settling && (low==1 || !sawFirstLow && Vector2.DistanceSquared(f.Here,c)<=5.5f*5.5f);
                if (low>=2 || !feed && low==1 && !inside && ThermalConflict(f)==null) return new("CHECK EXTRA LOW · STAY OUT");
                if (!inside) return OutsideFriction(f,c);
                return ShieldEntry(f,Move(f,"INSIDE",c,5.5f,edge:-1,mark:Lip(f,c,5.2f)));
            }

            if (low>0) return new("CHECK LOW · STAY OUT");
            if (frictionDue!=0 || shriekHit && sawHigh) {
                if (ThermalConflict(f) is Cue conflict) return conflict;
                if (feed) {
                    if (shriekHit && sawHigh) return OutsideFriction(f,c);
                    return new(shriekHit ? "CHECK THERMAL HIGH" : "CHECK SHRIEK");
                }
            }

            long due=frictionDue!=0 ? frictionDue : shriek;
            Vector2? target=frictionDue>0 && bait!=f.Me ? f.At(bait) : null;
            bool missing=frictionDue>0 && bait!=f.Me && target==null;
            string text=missing ? "CHECK STACK · INSIDE" : "INSIDE";
            var mark=Lip(f,c,5.2f);
            var step=Move(f,text,mark,1.65f,due,edge:-1,target:target);
            if (step.To==null && target is Vector2 stack && Vector2.DistanceSquared(stack,c)>1) {
                var axis=Vector2.Normalize(stack-c);
                step=Move(f,text,c+axis*5.2f,1.65f,due,edge:-1,target:stack);
            }
            if (target!=null && step.KeepMoving) frictionSpot=step.To;
            if (missing) step=step with { ActionRequired=true };
            return ShieldEntry(f,step,immediate:frictionDue==0 && !sawHigh);
        }

        static bool Placed(Link line,int side) => !line.Lost && Inside(line.From,50) &&
            (line.From.X-100)*side>=12 && MathF.Abs(line.From.Y-100)<=5;

        static bool Located(Frame f,Link line,int side,bool liveOnly) => !line.Pending ||
            Placed(line,side) && !f.Dead(line.Source) && (!liveOnly || line.Holder!=0) &&
            line.Endpoint!=0 && !f.KnockedOut(line.Endpoint) &&
            f.At(line.Endpoint) is Vector2 p && Inside(p,50);

        // Decorate the selected walk, never a candidate discarded for a dodge.
        Cue PersonalLine(Frame f,Cue step,bool located)
        {
            int side=f.C.DpsEast ? 1 : -1;
            var mine=side>0 ? east : west;
            var other=side>0 ? west : east;
            bool assigned=f.Slot==f.C.GarudaTether && !mine.Resolved;
            bool clearing=f.T>=meso-1600 || mine.Resolved || other.Resolved;
            if (unplacedLinks!=null)
                foreach (var pair in unplacedLinks)
                    if (pair.Value==f.Me) return step.WithLine(LineDuty.Check,pair.Key,f.Me);
            if (other.Endpoint==f.Me || !assigned && mine.Endpoint==f.Me) {
                bool opposite=other.Endpoint==f.Me;
                var line=opposite ? other : mine;
                var duty=!clearing && line.Holder==f.Me && (!f.SlotConflict || opposite) ? LineDuty.Pass : LineDuty.Check;
                return step.WithLine(duty,line.Source,line.Holder,Placed(line,opposite ? -side : side) ? line.From : null);
            }
            if (!assigned) return step;
            bool current=located && mine.Pending && mine.Holder!=0 && f.Witnessed(mine.Seen) &&
                f.Status(f.Me,Low)==1 && ThermalConflict(f)==null;
            var action=current && mine.Holder==f.Me ? LineDuty.Owned :
                current && step.To!=null && step.Walk==(side>0 ? WalkId.GarudaPickupEast : WalkId.GarudaPickupWest) ?
                    LineDuty.Take : LineDuty.Check;
            return step.WithLine(action,mine.Source,mine.Holder,Placed(mine,side) ? mine.From : null,
                action==LineDuty.Take ? step.To : null);
        }

        // Keep a proven escape through the link callbacks. On a new dodge,
        // one walk to the actual assignment beats a short exit and a reversal.
        Cue SlipTether(Frame f,string dodge,bool located,bool pass,bool isolate,int side,bool pickup,bool stack,Cue? prior)
        {
            long danger=f.Floor.DangerAt(f.Here);
            long hit=danger>0 ? Math.Min(slip,danger) : slip;
            bool checkLine=false;
            if (located) {
                if (stack && f.Previous is { Walk:WalkId.GarudaMove or WalkId.GarudaEscape,
                    To:Vector2 old,Bend:null,KeepMoving:true,MarkerOnly:false } last &&
                    last.Due==hit && old!=f.Here) {
                    var kept=Move(f,dodge,old,0,hit);
                    if (kept.To!=null) return kept with { Immediate=true };
                }
                if (pickup) {
                    var take=Pickup(f,side,side>0 ? east : west,side>0 ? west : east,Math.Min(hit,meso),prior);
                    if (take is { To:not null,MarkerOnly:false }) return take with {
                        Text=side>0 ? "SLIPSTREAM · CROSS EAST TETHER" : "SLIPSTREAM · CROSS WEST TETHER",
                        Immediate=true
                    };
                    if (meso<=hit) { dodge="DODGE SLIPSTREAM · CHECK LINE"; checkLine=true; }
                }
                if (pass && !isolate || stack) {
                    // No temporary-holder exception while dodging the cone.
                    var south=Move(f,dodge,South,2,hit);
                    if (south.To!=null) return south with { Immediate=true,ActionRequired=pass };
                }
                var exit=Move(f,dodge,f.Here,13,hit,side:pickup ? 0 : side,isolate:isolate);
                if (exit.To!=null) {
                    if (exit.To==f.Here && !pass && !pickup && !isolate) return exit with { Text="CLEAR OF SLIPSTREAM" };
                    return exit with { Immediate=true,ActionRequired=pass || pickup };
                }
            }
            return new(checkLine ? dodge : dodge+" · CHECK LINE",Due:hit) { ActionRequired=true };
        }

        // The HUD retains straight walks only. Remember a bend for the next
        // tether decision, never across an intervening pass, catch or dodge.
        Cue? pickupBend;
        Cue Tether(Frame f,bool located,bool dodgeRain,bool dodgeSlip,bool personal)
        {
            var prior=f.Previous??pickupBend;
            pickupBend=null;
            int side=f.C.DpsEast ? 1 : -1;
            var mine=side>0 ? east : west;
            var other=side>0 ? west : east;
            bool assigned=f.Slot==f.C.GarudaTether && !mine.Resolved;
            bool wrong=other.Holder==f.Me || !assigned && mine.Holder==f.Me;
            long passUntil=meso-1600;
            bool clearing=f.T>=passUntil || mine.Resolved || other.Resolved;
            bool passing=!clearing && (wrong || other.Last==f.Me || !assigned && mine.Last==f.Me);
            bool isolate=wrong || mine.Holder==f.Me || clearing && (mine.Last==f.Me || other.Last==f.Me);
            bool checkPass=f.SlotConflict && mine.Holder==f.Me && other.Holder!=f.Me && !clearing;
            long due=passing ? passUntil : meso;
            bool unknownOwner=unplacedLinks?.ContainsValue(f.Me)==true;
            if (dodgeSlip || SlipLocked(f) && !assigned && !clearing && !Safe(f,South)) {
                bool trusted=ThermalConflict(f)==null;
                bool owner=assigned && !wrong && mine.Holder==f.Me;
                bool pickup=located && trusted && assigned && !wrong && !owner && mine.Holder!=0 &&
                    f.Witnessed(mine.Seen) && f.Status(f.Me,Low)==1 && meso>f.T;
                string dodge=unknownOwner || checkPass ? "DODGE SLIPSTREAM · CHECK PASS" :
                    passing ? "DODGE SLIPSTREAM · PASS TETHER" :
                    owner && f.Status(f.Me,Low)!=1 ? "DODGE SLIPSTREAM · CHECK LOW · ISOLATE" :
                    owner && trusted ? side>0 ? "DODGE SLIPSTREAM · ISOLATE EAST" : "DODGE SLIPSTREAM · ISOLATE WEST" :
                    isolate ? "DODGE SLIPSTREAM · ISOLATE" :
                    pickup ? side>0 ? "DODGE SLIPSTREAM · THEN TAKE EAST" : "DODGE SLIPSTREAM · THEN TAKE WEST" :
                    assigned && trusted && !clearing ? "DODGE SLIPSTREAM · CHECK LOW / LINE" : "DODGE SLIPSTREAM · AVOID SPLASH";
                if (dodgeRain) dodge="RAIN + "+dodge;
                // A Rain exit never gets the temporary south-stack exception.
                // Keep an assigned pickup pending until the circles are clear.
                bool cross=pickup && !dodgeRain;
                bool separate=passing ? dodgeRain || !trusted : isolate;
                bool stack=dodgeSlip && trusted && !assigned && !clearing && !passing && !isolate;
                return SlipTether(f,dodge,located,passing,separate,trusted && owner || cross ? side : 0,cross,stack,prior);
            }
            if (dodgeRain) {
                // Leave the rain without stealing either line. A missing
                // endpoint still permits a warning, never a blind escape.
                string dodge=unknownOwner || checkPass ? "DODGE RAIN · CHECK PASS" : passing ? "DODGE RAIN · PASS TETHER" :
                    isolate ? "DODGE RAIN · ISOLATE" : "DODGE RAIN · AVOID SPLASH";
                long hit=f.Floor.DangerAt(f.Here);
                if (located) {
                    var exit=Move(f,dodge,f.Here,13,hit,isolate:isolate || mine.Last==f.Me || other.Last==f.Me);
                    if (exit.To!=null) return exit with { Immediate=true };
                }
                return new(dodge,Due:hit);
            }
            string action=unknownOwner ? "TETHER · CHECK PASS" : passing ? "PASS TETHER · AVOID SPLASH" :
                isolate ? "TETHER · ISOLATE" : "AVOID TETHER SPLASH";
            // A failed position search or a gap in the handoff is not a
            // release. Keep the personal action, never the previous arrow.
            if (ThermalConflict(f) is Cue conflict) {
                if (checkPass) action="TETHER · CHECK PASS";
                return new(action+" · "+conflict.Text,Due:due);
            }
            if (!located) return new(assigned && !isolate && !passing && !unknownOwner ? "CHECK LINE · AVOID SPLASH" : action,Due:due);
            if (!clearing && !isolate && (mine.Last==f.Me || other.Last==f.Me))
                return new(passing ? "PASS TETHER · CHECK HANDOFF" : "CHECK HANDOFF · AVOID SPLASH",Due:due);
            if (wrong || !assigned || clearing && mine.Holder==0) {
                if (clearing || personal) {
                    // Don't bring a personal frontal to the south stack. Keep
                    // real pass, pickup and isolation duties until they resolve.
                    var exit=Move(f,action,f.Here,13,due,handoff:!clearing,isolate:clearing && isolate);
                    return exit.To==null ? new(action,Due:due) : exit with { Immediate=true };
                }
                string text=wrong ? "PASS TETHER · SOUTH" : "STACK SOUTH";
                var step=Move(f,text,South,2,due,handoff:true);
                return step.To==null ? new(action,Due:due) : step;
            }
            bool low=f.Status(f.Me,Low)==1;
            if (mine.Holder==f.Me) {
                string text=!low ? "CHECK LOW · ISOLATE" : side>0 ? "EAST YOURS · ISOLATE" : "WEST YOURS · ISOLATE";
                var step=Move(f,text,Centre+new Vector2(side*8.5f,0),3.8f,meso,side:side);
                return step.To==null ? new(text,Due:meso) : step with { Immediate=clearing,ActionRequired=!low };
            }
            if (!low) {
                const string warning="AVOID SPLASH · CHECK LOW";
                if (clearing) {
                    var exit=Move(f,warning,f.Here,13,meso);
                    if (exit.To!=null) return exit with { Immediate=true,ActionRequired=true };
                }
                return new(warning,Due:meso);
            }
            if (mine.Holder==0) return new(side>0 ? "FIND EAST · AVOID SPLASH" : "FIND WEST · AVOID SPLASH",Due:meso);
            return Pickup(f,side,mine,other,meso,prior);
        }

        Cue Pickup(Frame f,int side,Link mine,Link other,long due,Cue? prior)
        {
            Cue check=new("CHECK LINE · AVOID SPLASH",Due:due) { ActionRequired=true };
            if (!f.Witnessed(mine.Seen) || other.Pending && other.Holder==0 || f.At(mine.Holder) is not Vector2 end)
                return check;
            var opposite=other.Endpoint!=0 ? f.At(other.Endpoint) : null;
            // Intersect the live line at the assigned flank. Change depth
            // only for a real obstruction, never a shrinking travel budget.
            const float flank=8.5f;
            string text=side>0 ? "CROSS EAST TETHER" : "CROSS WEST TETHER";
            var id=side>0 ? WalkId.GarudaPickupEast : WalkId.GarudaPickupWest;
            float dx=mine.From.X-end.X;
            for (int i=0;i<=22 && MathF.Abs(dx)>=.01f;i++) {
                float x=flank+(i%2==0 ? i : -i-1)*.125f;
                if (x<6.5f) continue;
                float k=(100+side*x-end.X)/dx;
                if (k<=0 || k>=1) continue;
                var p=Vector2.Lerp(end,mine.From,k);
                if (!Safe(f,p) || Vector2.DistanceSquared(p,end)<2.25f || Clips(p,other.From,opposite,SplashGoal)) continue;
                if (due<=f.T) return check with { To=p,MarkerOnly=true };
                bool blocked=Cuts(f.Here,p,other.From,opposite);
                if (!blocked && f.Floor.TravelClear(f.Here,p,f.T))
                    return new(text,p,Due:due,KeepMoving:true,Rapid:true) { Walk=id };
                if (opposite is not Vector2 holder || !blocked && prior?.Bend==null) continue;
                Vector2? bend=null;
                float best=float.MaxValue;
                for (int j=0;j<8;j++) {
                    var via=holder+Clock(j,2.6f)-Centre;
                    bool keep=prior?.To==p && prior?.Bend==via;
                    float d=Vector2.Distance(f.Here,via)+Vector2.Distance(via,p);
                    if (!keep && d>=best || !Safe(f,via) || Segment(via,other.From,holder)<1.6f ||
                        Cuts(f.Here,via,other.From,holder) || Cuts(via,p,other.From,holder) ||
                        !f.Floor.TravelClear(f.Here,p,f.T,via)) continue;
                    bend=via; best=d;
                    if (keep) break;
                }
                if (bend!=null) return new(text,p,Due:due,KeepMoving:true,Rapid:true) { Bend=bend,Walk=id };
            }
            return check;
        }

        Cue SistersRain(Frame f,Vector2 focus,bool se,long due)
        {
            long hit=f.Floor.DangerAt(f.Here);
            if (hit!=0) due=hit;
            bool dry=Safe(f,f.Here) && RainSettled(f);
            if (dry && Vector2.DistanceSquared(f.Here,focus)<=1.12f*1.12f)
                return new(HoldBait(se),f.Here,Due:due);
            var toward=focus-f.Here;
            long ready=f.T+Field.Reaction;
            string after=se ? "STACK SE" : "STACK SW";
            Cue Dodge(Vector2 exit) => new("RAIN · DODGE · NO DASH",exit,focus,after,due,KeepMoving:true,Rapid:true,Immediate:true);
            bool ClearExit(Vector2 p,bool urgent) => Safe(f,p) &&
                f.Floor.TravelWindow(f.Here,p,f.T,ready,escaping:urgent);

            // Don't reverse a sound escape inside Rain. Otherwise recheck the
            // stack from our actual feet: only the crossing is due at each hit.
            if (!dry && lastExit is Vector2 kept && Vector2.Dot(kept-f.Here,toward)<=0 && ClearExit(kept,false))
                return Dodge(kept);
            if (Safe(f,focus) && f.Floor.ClearOfRain(focus,RainHold) &&
                f.Floor.TravelWindow(f.Here,focus,f.T,ready,escaping:true)) {
                lastExit=null;
                return new(se?"RAIN · SE · NO DASH":"RAIN · SW · NO DASH",focus,Due:due,
                    KeepMoving:true,Rapid:true,Immediate:true);
            }
            if (dry) return new("RAIN · WAIT CLEAR · NO DASH",f.Here,focus,after,due) { ActionRequired=true };

            var axis=toward.LengthSquared()>.01f ? Vector2.Normalize(toward) : Vector2.UnitY;
            Vector2? Exit(bool urgent) {
                if (lastExit is Vector2 prior && ClearExit(prior,urgent)) return prior;
                float reach=MathF.Min(13,f.Reach(due,urgent ? f.T : ready));
                if (reach<=0) return null;
                Vector2? tight=null;
                for (int i=0;i<48;i++) {
                    var dir=Rotate(axis,(i%2==0 ? -i : i+1)*MathF.PI/48);
                    for (float r=MathF.Min(.25f,reach);;r=MathF.Min(r+.25f,reach)) {
                        var p=f.Here+r*dir;
                        if (ClearExit(p,urgent)) {
                            if (f.Floor.ClearOfRain(p,RainGoal)) return p;
                            tight??=p;
                        }
                        if (r>=reach) break;
                    }
                }
                return tight;
            }
            lastExit=Exit(false)??Exit(true);
            return lastExit is Vector2 goal ? Dodge(goal) : new("RAIN · CHECK EXIT · NO DASH",Due:due) { ActionRequired=true };
        }

        public Cue? Read(Frame f)
        {
            var boss=f.Find(Boss);
            if (boss is Actor b && f.Status(b.Id,Woken)>0) woken=true;
            long t=f.T;
            if (!shieldGone && shieldId==0 && frictions==0 && f.Find(Shield) is Actor shield && Inside(shield.Pos)) {
                StartShield(shield.Id,shield.Pos,t);
            }
            // Keep proofs even if a higher-priority dodge owns this frame.
            ObserveFirstKO(f);
            if (frictions==0) {
                if (f.Dead(f.Me)) sawHigh=false;
                else sawHigh|=f.Status(f.Me,High)>0;
            } else if (frictions==2 && bubbleUntil>t) {
                ObserveLow(f,f.Me);
                uint first=First(f);
                if (first!=f.Me) ObserveLow(f,first);
            }
            if (tornado>0 && t<tornado+700) {
                if (wheelAt is not Vector2 at) return new("TORNADO · IN TO GARUDA");
                return Move(f,"TORNADO · IN",at,6.15f,tornado,mark:tornadoIn);
            }
            if (woken && wheel!=0 && t>=wheel && t<wheel+2400) return new("CHECK WHEEL · IN AFTER HIT");
            bool bursting=StormActive(t);
            if (bursting) {
                foreach (var a in f.Actors)
                    if (a.Base==Spiny && Inside(a.Pos)) { explosion=a.Pos; break; }
                if (explosion==null) return new("GIGASTORM · AWAY FROM SPINY");
            }
            if (wheel>t && wheelAt==null) return new("WHEEL · OUT OF GARUDA");
            bool rain=f.Floor.Rain, wind=f.Floor.Active(11073);
            if (rain) RainWave(f);
            else if (!bursting) lastExit=null;
            if (sistersUntil>t && !woken && !seenMeso) {
                bool se=f.C.StackSE;
                var stack=Clock(se?3:5,10.35f);
                long due=f.Floor.Due>t ? f.Floor.Due : sistersUntil;
                if (rain) return SistersRain(f,stack,se,due);
                var step=Move(f,se?"STACK SE · NO DASH":"STACK SW · NO DASH",stack,1.12f,due);
                if (step is { To:not null,KeepMoving:false }) return step with { Text=HoldBait(se) };
                if (step.To!=null || !wind) return step;
            }
            if (sisterRainUntil>t && wheel<=t && !woken && !seenMeso && !rain && !bursting && Safe(f,f.Here)) {
                bool se=f.C.StackSE;
                // Bait where we are. Don't send someone displaced by a cyclone
                // back across the arena or advertise a safe side under a cast.
                bool near=Vector2.DistanceSquared(f.Here,Clock(se?3:5,10.35f))<=9;
                return new(near?HoldBait(se):"HOLD · NO DASH",f.Here);
            }
            if (wheel>t && wheelAt is Vector2 w) {
                var step=Avoid(f,"WHEEL · OUT",wheel);
                if (woken && step.To is Vector2 p) {
                    tornadoIn??=NearestInDisc(p,w,5.8f);
                    if (f.C.Previews && tornadoIn is Vector2 next && Inside(next) && f.Floor.Safe(next,.45f,11086))
                        step=step with { Later=next,After="AFTER WHEEL · IN" };
                }
                return step;
            }
            if (TethersActive(t)) {
                if (f.Me==0 || f.KnockedOut(f.Me)) { pickupBend=null; return null; }
                if (east.Pending && f.At(east.Source) is Vector2 ePos) east=east with { From=ePos };
                if (west.Pending && f.At(west.Source) is Vector2 wPos) west=west with { From=wPos };
                bool locked=SlipLocked(f);
                // A last endpoint can still exclude a pending splash at
                // resolution. It never authorizes a new stack or handoff.
                bool liveOnly=locked || t<meso-1600 && !east.Resolved && !west.Resolved;
                bool located=unplacedLinks is not { Count:>0 } && (east.Pending || west.Pending) &&
                    Located(f,east,1,liveOnly) && Located(f,west,-1,liveOnly);
                bool dodgeRain=rain && !f.Floor.Safe(f.Here,.45f,locked ? 11091u : 0);
                bool dodgeSlip=locked && !Safe(f,f.Here);
                bool personal=PersonalBurst(f,boss);
                var step=Tether(f,located,dodgeRain,dodgeSlip,personal);
                if (!locked && located && !dodgeRain && step.To==null && !Safe(f,f.Here)) {
                    // The body can still be turning as the cast lands. Don't
                    // invent an opposite dodge just because south is blocked.
                    // A real floor hit or a closing Downburst still wins.
                    long danger=f.Floor.DangerAt(f.Here);
                    if (danger!=0 || Cleaving(t)) {
                        var dodge=Move(f,step.Text,f.Here,13,step.Due,isolate:east.Endpoint==f.Me || west.Endpoint==f.Me);
                        if (dodge.To!=null && (danger!=0 || dodge.DistanceFrom(f.Here)>=f.Reach(cleave,t+Field.Reaction) ||
                            boss is { Targetable:true } live && DownburstAim(f,live) is Vector2 aim && Frontal(f.Here-live.Pos,aim)))
                            step=dodge with { Immediate=true,Due=Math.Min(step.Due,danger!=0 ? danger : cleave) };
                    }
                }
                if (personal) step=step with {
                    Text="DOWNBURST ON YOU · MITIGATE · "+step.Text, Due=Math.Min(cleave,step.Due),
                    To=step.To==f.Here && step.Walk is not (WalkId.GarudaPickupEast or WalkId.GarudaPickupWest) ? null : step.To,
                    Immediate=true, ActionRequired=true
                };
                step=PersonalLine(f,step,located);
                if (step.Bend!=null && step.Line.Duty==LineDuty.Take) pickupBend=step;
                return step;
            }
            bool spiny=f.Find(Spiny) is { Targetable:true };
            bool satin=f.Find(Satin) is { Targetable:true };
            bool mine=spinyTarget!=0 && spinyTarget==f.Me && plumes>t && !secondWave;
            bool ready=spiny && f.Seat(spinyTarget) is 0 or 1 && f.Status(spinyTarget,Low)==2 &&
                (cyclones==0 || cyclones==2 && cycloneTarget==spinyTarget);
            // A finisher aimed at Garuda can tag Spiny on its first frame.
            bool protect=!secondWave && !ready && (spiny || groupWest>t && groupWest-t<=5500);
            if (rain || bursting) {
                string dodge=bursting ? rain ? "RAIN + GIGASTORM · OUT" : "GIGASTORM · OUT · NO DASH" :
                    mine ? "SPINY ON YOU · DODGE RAIN" : ready ? "RAIN · DODGE + KILL SPINY" :
                    protect ? "DODGE RAIN · NO CLEAVE" : satin ? "DODGE RAIN · FINISH SATIN" : "FEATHER RAIN · DODGE";
                return Avoid(f,dodge,bursting && !rain ? storm : f.Floor.Due);
            }
            if (storm!=0 && !shieldGone && bubble==null && t<storm+5000) return new("STAY OUT · CHECK GIGASTORM");
            if (song>t || slip>t || Cleaving(t)) {
                bool locked=SlipLocked(f);
                var at=locked ? origin : boss?.Pos;
                var dir=locked ? facing : boss is Actor a ? Forward(a.Rotation) : (Vector2?)null;
                bool marked=song>t;
                bool burst=!locked && Cleaving(t);
                bool turning=false;
                if (burst) {
                    if (PersonalBurst(f,boss))
                        return new(wind && !f.Floor.Safe(f.Here,.45f) ? "DOWNBURST ON YOU · DODGE WIND" :
                            "DOWNBURST ON YOU · MITIGATE",Due:cleave);
                    // Never certify the old rear during a gap in the target snapshot.
                    if (boss is not { Targetable:true } live || DownburstAim(f,live) is not Vector2 aim || dir is not Vector2 current)
                        return new(mine ? "SPINY ON YOU · WATCH FRONT" : protect ? "WATCH FRONT · NO CLEAVE" :
                            satin ? "KILL SATIN · WATCH FRONT" : "DOWNBURST · WATCH FRONT",Due:cleave);
                    // If aggro leaves the tanks, keep both flanks available even
                    // once the model catches up. The new target can keep moving.
                    turning=!f.IsTank(live.Target) || Vector2.Dot(current,aim)<.95f;
                }
                string text=turning ? mine ? "SPINY ON YOU · DODGE TURN" : protect ? "DODGE TURN · NO CLEAVE" :
                    satin ? "KILL SATIN · DODGE TURN" : "DOWNBURST · DODGE TURN" :
                    mine ? "SPINY ON YOU · GET BEHIND" : protect ? "BEHIND GARUDA · NO CLEAVE" :
                    satin ? "KILL SATIN · BEHIND GARUDA" : marked ? "BACK · OFF MARKED HEALER" :
                    locked ? "SLIPSTREAM · BACK" : "DOWNBURST · BACK";
                long due=locked ? slip : marked ? song : cleave;
                if (at==null || dir==null) return new(text,Due:due);
                var focus=at.Value-dir.Value*3;
                if (marked) {
                    if (f.At(healer) is Vector2 h && Vector2.DistanceSquared(h,at.Value)>1)
                        focus=at.Value-Vector2.Normalize(h-at.Value)*2.6f+new Vector2(0,2.6f);
                    else if (!locked || Safe(f,f.Here)) return new("CHECK MARKED HEALER · OFF LINE");
                }
                if (!satin && Safe(f,f.Here) && (turning || Vector2.Dot(f.Here-at.Value,dir.Value)<-.5f))
                    return mine ? new("SPINY ON YOU · MITIGATE") : new(text,f.Here,Due:due);
                // During a reversal the old rear is the new front. Search both
                // flanks instead of forcing a point behind the old heading.
                var step=turning ? Move(f,text,at.Value,4.8f,due) : Move(f,text,focus,marked ? 3.3f : 2.4f,due);
                if (step.To==null) return new(text,Due:due);
                if (mine && !step.KeepMoving) return new("SPINY ON YOU · MITIGATE");
                return burst ? step with { Immediate=true } : step;
            }
            if (mine) return new("SPINY ON YOU · MITIGATE");
            if (eye>t) return Move(f,"EYE · STAY IN",Centre,11.45f,eye);
            if (blast>t) {
                if (frictions==2 && bubbleUntil>t && Feeder(f) && Thermal(f) is Cue cleanse) return cleanse;
                return Move(f,"GROUP MID",Centre,3,blast);
            }
            if (stormHit>=0 && t-stormHit<3000 && shieldId==0 && !shieldGone && bubble==null &&
                frictions==0 && frictionDue==0 && explosion is Vector2 site && f.Status(f.Me,Low)==0 &&
                !(shriekHit && sawHigh && Feeder(f))) {
                // The shield appears at the hit position about 2.4s later,
                // sometimes after Shriek. Stage there, don't claim protection.
                var entry=Move(f,"IN · SHIELD FORMING",site,5.4f,shriek,mark:Lip(f,site,5.2f));
                if (entry.To==null) return new("CHECK SHIELD POSITION",Due:shriek);
                return entry.KeepMoving ? entry with { Immediate=true } : new("SHIELD FORMING",Due:shriek);
            }
            if (frictionUntil>t || bubbleUntil>t && frictions is 0 or 2) return Thermal(f);
            if (ready) return new("KILL SPINY · THEN OUT");
            if (wind) return Avoid(f,"WHIRLWIND · OUT",f.Floor.Due);
            if (satin && secondWave)
                return seenMeso ? new("FINISH SATIN") : Move(f,"KILL SATIN · GROUP BEHIND",South,1.8f);
            if (groupWest>t || spiny || satin) {
                string text=protect ? satin ? "D · SATIN ONLY · NO CLEAVE" : "D · NO CLEAVE" :
                    satin ? "D · KILL SATIN" : "STACK D";
                return Move(f,text,West,1.8f);
            }
            return null;
        }
    }

    internal sealed class Ifrit : IMechanic
    {
        const uint Boss=8730, Nail=8731;
        enum Step { Entry, Land, Burst, Front, Nails, Wall, Stack, Dashes, Return, Late, Finish }
        Step step;
        long since, plume, cyclone, burst, cleave, lastCleave, lastSurge;
        int entryLine, fronts;
        static readonly string[] Gaps=["NORTH (A)","EAST (B)","SOUTH (C)","WEST (D)"];
        int gapSide=-1;
        string sprintGap="",checkGap="";
        bool entryConfirmed;
        readonly Dictionary<uint,Actor> nails=new(4);
        readonly Actor[] z=new Actor[4];
        readonly List<uint> surges=new(4);
        readonly Dictionary<uint,int> charges=new(4);
        bool aligned, uncertainOrder, firstReady;
        NailFocus? focus;
        Vector2? nailStop, baitStop, wallStack, dashStop;
        const float Share=3.35f;
        float stackRadius;
        long hellfireAt, wallGo;
        uint mainIfrit;
        Kind? wallDash;
        int wallBaitSide=-1;
        int baitLane;
        long firstDrop, lastDrop;
        int drops;
        bool broken;
        uint crush;
        long crushAt;
        const float WindRadius=14.6f, WindStop=15.6f;
        readonly Dictionary<uint,(long End,long Pulse,bool Confirmed)> winds=new(2);
        Vector2? windStop;
        bool windMissing;
        uint howlTarget;
        long howlPulse;
        uint awake, blueCaster;
        readonly int[] axes=[-1,-1,-1,-1];
        readonly uint[] casters=new uint[4];
        readonly long[] dashAt=new long[4];
        int casts, hits, blue=-1;
        long lastDash, dashSpacing=1400;
        bool crossed;
        Vector2? lateStart;

        static int Origin(in Signal e) => e.Pos is { } p && !Inside(p,15) ? Oct(p) :
            e.Rotation is float a ? Oct(Centre-Forward(a)) : -1;
        static readonly string[] Names=["N","NE","E","SE","S","SW","W","NW"];
        static readonly string[] Baits=["1/4","2/4","3/4","4/4"];
        readonly string[] labels=new string[4];
        readonly string?[] previews=new string?[4];

        void Begin(Step next,long t)
        {
            step=next;
            since=t;
            if (next is Step.Nails or Step.Wall or Step.Return)
            {
                firstDrop=lastDrop=0;
                drops=0;
                baitStop=null;
                broken=false;
            }
            if (next is Step.Front or Step.Return) fronts=0;
            if (next is Step.Dashes or Step.Finish) crush=0;
        }

        void AfterHellfire(long hit)
        {
            Begin(Step.Wall,hit);
            // Ifrit is still away during the first few seconds of healing.
            // His first auto (~5s) or the next mechanic can release us sooner.
            wallGo=hit+5000;
            firstDrop=hit+11500;
            cyclone=hit+21500;
        }

        void WallEvent(in Signal e,bool timeline)
        {
            bool hit=e.Kind==Kind.Hit;
            if (e.Id==11089 && (!hit || mainIfrit!=0 && e.Source!=0 && e.Source!=mainIfrit)) return;
            long impact=step==Step.Wall ? since : hellfireAt;
            // The main actor uses the clones' animation to return to mid
            // BEFORE Hellfire. Even its position can still be the old one.
            // Only a late clone (~16.45s after impact) can announce a line.
            if (timeline && (e.Source==mainIfrit || wallDash!=null ||
                (impact!=0 ? e.T<impact+12000 : surges.Count!=4 || e.T<lastSurge+22000))) return;
            if (step==Step.Nails)
            {
                // A timer never releases center. Recover a missing effect on
                // the next mechanic; if the bar was lost too, separate the
                // nail autos/baits from the return using the fourth Surge.
                if (e.Id!=11103 && (impact!=0 ? e.T<impact : surges.Count!=4 || e.T<lastSurge+10000)) return;
                if (impact==0) impact=e.T-(e.Id switch {
                    11089=>5000, 11099=>hit ? 8300 : 6300, 11097 or 11098=>11500,
                    11103=>hit ? 21500 : 18500, _=>16400
                });
                AfterHellfire(impact);
            }
            if (e.T<since) return;
            wallGo=0;
            if (e.Id!=11103 && !timeline) return;
            if (hit) Begin(Step.Stack,e.T);
            else if (wallDash!=Kind.Cast)
            {
                // The actual bar supersedes the animation, never vice versa.
                wallDash=e.Kind;
                cyclone=e.T+(timeline ? 5100 : 3000);
            }
        }

        void NailSeen(Actor a)
        {
            if (a.Id==0 || a.Dead || Inside(a.Pos,5) || !Inside(a.Pos)) return;
            if (aligned) {
                if (nails.ContainsKey(a.Id)) nails[a.Id]=a;
                return;
            }
            nails[a.Id]=a;
            if (nails.Count!=4) return;
            // With nail 4 north, the diagram's Z is SE, W, NE, N. Require all four.
            foreach (var fourth in nails.Values)
            {
                int start=Oct(fourth.Pos), mask=0;
                foreach (var n in nails.Values)
                {
                    int i=((Oct(n.Pos)-start+8)%8) switch { 3=>0,6=>1,1=>2,0=>3,_=>-1 };
                    if (i<0) break;
                    mask|=1<<i;
                    z[i]=n;
                }
                if (mask!=15) continue;
                for (int i=0;i<4;i++) labels[i]="Nail "+(i+1)+" "+Names[Oct(z[i].Pos)];
                aligned=true;
                return;
            }
        }

        Actor? LiveNail(Frame f,int index)
        {
            uint id=z[index].Id;
            if (nails[id].Dead) return null;
            foreach (var a in f.Actors)
                if (a.Id==id && a.Base==Nail && !a.Dead) return a;
            return null;
        }

        internal Actor? FirstNail(Frame f) =>
            step==Step.Nails && aligned && surges.Count==0 ? LiveNail(f,0) : null;

        int Ordered(int index)
        {
            if (index<casts) return axes[index];
            if (!aligned || surges.Count!=4) return -1;
            // A different opener invalidates the whole predicted sequence. With
            // three distinct casts, only one of the four nail diameters remains.
            int seen=0;
            bool matches=!uncertainOrder;
            for (int i=0;i<casts;i++)
            {
                int axis=axes[i]&3;
                if (axes[i]<0 || (seen&(1<<axis))!=0) return -1;
                seen|=1<<axis;
                if ((Oct(nails[surges[i]].Pos)&3)!=axis) matches=false;
            }
            if (matches) return Oct(nails[surges[index]].Pos);
            if (casts==3)
                foreach (var nail in z)
                    if ((seen&(1<<(Oct(nail.Pos)&3)))==0) return Oct(nail.Pos);
            return -1;
        }

        void Clone(in Signal e,Frame f)
        {
            int oct=Origin(e);
            if (oct>=0 && (e.Source==awake && awake!=0 || f.Status(e.Source,1529)>0))
            {
                blue=oct;
                blueCaster=e.Source;
            }
            if (e.Kind==Kind.Timeline) return;
            if (e.Kind==Kind.Cast)
            {
                int index=Array.IndexOf(casters,e.Source,0,casts);
                if (index<0)
                {
                    if (casts==4) return;
                    index=casts++;
                    casters[index]=e.Source;
                    dashAt[index]=e.T+3000;
                    // Both ~1.4s and ~2s cadences occur. Only extrapolate from
                    // successive casts, never from a duplicate or a missing bar.
                    if (index>hits && dashAt[index]-dashAt[index-1] is >=1200 and <=2200)
                        dashSpacing=dashAt[index]-dashAt[index-1];
                }
                if (oct>=0) axes[index]=oct;
                return;
            }
            if (hits==4 || hits>0 && (e.T-lastDash<600 || e.Source!=0 && Array.IndexOf(casters,e.Source,0,hits)>=0)) return;
            if (hits>=casts)
            {
                casters[hits]=e.Source;
                casts=hits+1;
            }
            if (axes[hits]<0 && oct>=0) axes[hits]=oct;
            // Anchor the cross to its own observed hit, not the fourth hit or a cast estimate.
            dashAt[hits]=lastDash=e.T;
            dashStop=null;
            if (++hits==4) Begin(Step.Return,e.T);
        }

        public void Event(in Signal e,Frame f)
        {
            if (e.Kind is Kind.Gain or Kind.Lose)
            {
                bool gain=e.Kind==Kind.Gain;
                if (e.Id==1578)
                {
                    if (gain)
                    {
                        // A refresh on the first healer must neither restart its
                        // clock nor consume the second healer's pending Howl.
                        var prior=winds.GetValueOrDefault(e.Source);
                        bool refresh=prior.End>e.T;
                        long pulse=refresh ? prior.Pulse :
                            howlTarget==e.Source && howlPulse+350>e.T ? howlPulse : e.T+5100;
                        long duration=e.Remaining>0 ? (long)(e.Remaining*1000) : step==Step.Nails ? 18000 : 30000;
                        winds[e.Source]=(e.T+duration,pulse,refresh && prior.Confirmed);
                        if (!refresh || howlTarget==e.Source) howlTarget=0;
                    }
                    else
                    {
                        winds.Remove(e.Source);
                        if (howlTarget==e.Source) howlTarget=0;
                    }
                }
                if (e.Id==1529 && (e.Base==Boss || f.Find(Boss)?.Id==e.Source))
                    awake=gain ? e.Source : 0;
                if (e.Id==1544 && gain && (e.Base==Nail || nails.ContainsKey(e.Source)))
                    charges[e.Source]=Math.Max(charges.GetValueOrDefault(e.Source),e.Param);
                return;
            }
            if (e.Kind is Kind.Spawn or Kind.Despawn && e.Id==Nail)
            {
                // A nail can vanish with HP remaining at Hellfire. Don't
                // promote its successor or seed charge order from a despawn.
                if (e.Kind==Kind.Despawn) {
                    if (!aligned) nails.Remove(e.Source);
                    else if (nails.TryGetValue(e.Source,out var old)) nails[e.Source]=old with { Dead=true };
                } else if (step<=Step.Nails) {
                    if (step!=Step.Nails) Begin(Step.Nails,e.T);
                    if (e.Pos is { } p) NailSeen(new(e.Source,Nail,p));
                }
                return;
            }
            if (e.Kind==Kind.Icon && e.Id==117)
            {
                if (crush==0) crushAt=e.T+5100;
                crush=e.Source;
                if (step is Step.Nails or Step.Wall) Begin(Step.Stack,e.T);
                return;
            }
            bool timeline=e.Kind==Kind.Timeline && e.Id==0x1E43 && e.Base==Boss;
            if (e.Kind is not (Kind.Cast or Kind.Hit) && !timeline) return;
            bool hit=e.Kind==Kind.Hit;
            if (e.Source!=0 && (e.Id==11102 && step==Step.Nails || hit && e.Id==11089 && mainIfrit==0))
                mainIfrit=e.Source;
            if (step is Step.Nails or Step.Wall && (e.Id is 11089 or 11099 or 11097 or 11098 or 11103 || timeline))
                WallEvent(e,timeline);
            if (e.Id==11103 || timeline)
            {
                if (step==Step.Entry)
                {
                    if (timeline && entryConfirmed) return;
                    // A timeline can identify the axis but cannot validate the route.
                    // Keep contradictory axes distinct from Plume exclusions. The
                    // boss's facing after the dash is not another cast observation.
                    if (!hit || entryLine==0)
                    {
                        int o=Origin(e);
                        if (o>=0) entryLine|=1<<(o&3);
                    }
                    if (e.Kind==Kind.Cast && !e.EstimatedFacing && e.Rotation is float angle)
                    {
                        entryLine|=1<<(Oct(Centre-Forward(angle))&3);
                        entryConfirmed=true;
                    }
                    if (hit) entryConfirmed=true;
                    cyclone=e.T+(timeline ? 5200 : hit ? 0 : 3000);
                }
                else if (step==Step.Dashes) Clone(e,f);
                return;
            }
            switch (e.Id)
            {
                case 11105 when step==Step.Entry:
                    if (hit) Begin(Step.Land,e.T);
                    else if (plume==0) plume=e.T+4000;
                    break;
                case 11102:
                    if (step is Step.Return or Step.Late or Step.Finish) Begin(Step.Finish,e.T);
                    else if (step==Step.Nails)
                    {
                        if (hit) AfterHellfire(e.T);
                        else if (hellfireAt==0) hellfireAt=e.T+3000;
                    }
                    else if (step is Step.Entry or Step.Land or Step.Burst)
                    {
                        Begin(Step.Burst,e.T);
                        burst=e.T+(hit ? 8200 : 11200);
                    }
                    break;
                case 11095 when hit:
                    Begin(Step.Front,e.T);
                    cleave=e.T+2800;
                    break;
                case 11094 when hit:
                    if (lastCleave!=0 && e.T-lastCleave<800) break;
                    if (step==Step.Dashes) Begin(Step.Return,e.T);
                    if (step==Step.Return) Begin(Step.Late,e.T);
                    if (step!=Step.Late && step!=Step.Front) Begin(Step.Front,e.T);
                    lastCleave=e.T;
                    cleave=e.T+(++fronts==1 ? 3100 : 4100);
                    if (step==Step.Late) firstDrop=e.T+(fronts==1 ? 10400 : fronts==2 ? 7300 : 3200);
                    break;
                case 461 when hit && step==Step.Front:
                    Begin(Step.Nails,e.T);
                    break;
                case 11096 when hit:
                    if (nails.TryGetValue(e.Source,out var dead) && !surges.Contains(e.Source)) {
                        if (surges.Count>0 && e.T<=lastSurge) uncertainOrder=true;
                        surges.Add(e.Source);
                        lastSurge=e.T;
                        if (surges.Count==4 && !f.Practice && (!f.C.NA || !uncertainOrder))
                        {
                            // Icy Veins pulls NE. NA pulls to the final death,
                            // rounding only cardinals clockwise for the first pair of lines.
                            int side=f.C.NA ? (Oct(dead.Pos)|1) : 1;
                            wallStack=Clock(side,17.6f);
                            stackRadius=1;
                        }
                    }
                    break;
                case 11289 when hit && step==Step.Nails:
                    if (firstDrop==0) firstDrop=e.T+5200;
                    break;
                case 11099:
                    if (step is Step.Nails or Step.Wall && drops==0) firstDrop=e.T+(hit ? 3200 : 5200);
                    // The cast identifies a moving player, not a ground point.
                    // Bridge the gap to the buff packet, never invent a carrier.
                    if (!hit || e.Target!=0 && e.Target!=e.Source) howlTarget=e.Target;
                    else if (howlPulse+350<=e.T) howlTarget=0;
                    howlPulse=e.T+(hit ? 5900 : 7900);
                    break;
                case 11100 when hit:
                    // The helper and victim aren't the carrier. Re-anchor only
                    // clocks due on this beat; two healers can pulse together.
                    foreach (var a in f.Party)
                        if (winds.TryGetValue(a.Id,out var wind) && wind.End>e.T &&
                            Math.Abs(NextPulse(wind.Pulse,e.T)-e.T)<=350)
                            winds[a.Id]=(wind.End,e.T+6000,true);
                    break;
                case 11097 when !hit:
                    if (step==Step.Return) Begin(Step.Late,e.T);
                    if (drops==0) firstDrop=e.T;
                    break;
                case 11098 when !hit:
                    if (step==Step.Return) Begin(Step.Late,e.T);
                    // Two simultaneous helper casts per snapshot, not eight steps. Don't wait
                    // for both packets, nor for the hit (the next bait is already down by then).
                    if (drops!=0 && e.T-lastDrop<900) break;
                    if ((drops!=0 && e.T-lastDrop>3200) || (drops==0 && firstDrop!=0 && e.T>firstDrop+1350)) broken=true;
                    lastDrop=e.T;
                    drops++;
                    baitStop=null;
                    break;
                case 11101 when hit:
                    if (step is Step.Wall or Step.Stack) Begin(Step.Dashes,e.T);
                    else if (step==Step.Late) Begin(Step.Finish,e.T);
                    break;
                case 11104 when hit: crossed=true; break;
            }
        }

        bool HasWind(Frame f,uint id)
        {
            if (id==0) return false;
            if (id==howlTarget && howlPulse+350>f.T) return true;
            // Only an observed pulse can retire the circle before status loss.
            // A missed beat or a short poll-only duration isn't proof of safety.
            if (winds.TryGetValue(id,out var wind) && wind.End>f.T)
                return !wind.Confirmed || wind.Pulse<=wind.End;
            return f.Status(id,1578)>0;
        }

        static long NextPulse(long pulse,long now)
        {
            while (pulse+350<now) pulse+=6000;
            return pulse;
        }

        long WindDeadline(Frame f,uint id)
        {
            if (winds.TryGetValue(id,out var wind) && wind.End>f.T)
            {
                long next=NextPulse(wind.Pulse,f.T);
                return next<=wind.End ? next : 0;
            }
            if (id==howlTarget && howlPulse+350>f.T) return howlPulse;
            // Poll-only recovery: each pulse is about 0.9s before a
            // six-second boundary of this carrier's remaining duration.
            long remaining=(long)MathF.Round(f.Remaining(id,1578)*1000);
            return remaining>=900 ? f.T+(remaining-900)%6000 : 0;
        }

        bool MissingWind(Frame f)
        {
            // A carrier can drop out of the party snapshot before the buff ends.
            // A KO still has a position; a missing actor is not a cleared circle.
            bool Missing(uint id) => f.AtIncludingKO(id) is not Vector2 p || !Inside(p,50);
            if (howlTarget!=0 && howlPulse+350>f.T && Missing(howlTarget)) return true;
            foreach (var (id,wind) in winds)
                if (wind.End>f.T && HasWind(f,id) && Missing(id)) return true;
            return false;
        }

        bool WindClear(Frame f,Vector2 from,Vector2 to)
        {
            if (windMissing) return false;
            foreach (var a in f.Party) // Wind still detonates on a KO'd healer.
            {
                if (!HasWind(f,a.Id)) continue;
                // Allow a direct escape from Wind, but not a shortcut through it.
                if (!Inside(a.Pos,50) || Vector2.DistanceSquared(to,a.Pos)<WindRadius*WindRadius ||
                    Vector2.Dot(a.Pos-from,to-from)>0 && Segment(a.Pos,from,to)<WindRadius) return false;
            }
            return true;
        }

        Cue? WindPriority(Frame f,Cue? planned)
        {
            if (WindExit(f,planned?.To) is not { } wind) return planned;
            if (!wind.MarkerOnly && planned is { To:Vector2 goal } task && goal==wind.To &&
                task.Due>f.T && (wind.Due==0 || task.Due<wind.Due)) return wind with { Due=task.Due };
            return wind;
        }

        bool WindOnTime(Frame f,Vector2 q,long start)
        {
            // WindClear rules out crossings. Check each circle we're leaving
            // at its own pulse, not both at the nearest carrier's pulse.
            foreach (var a in f.Party)
            {
                float d=Vector2.DistanceSquared(f.Here,a.Pos);
                if (d>=WindRadius*WindRadius || !HasWind(f,a.Id)) continue;
                long pulse=WindDeadline(f,a.Id);
                if (pulse==0 || Vector2.DistanceSquared(a.Pos,f.WalkAt(f.Here,q,pulse,depart:start))>=WindRadius*WindRadius)
                    continue;
                // One unavoidable pulse doesn't excuse missing another.
                if (MathF.Sqrt(d)+f.Reach(pulse)>=WindRadius) return false;
            }
            return true;
        }

        Cue? WindExit(Frame f,Vector2? assignment=null)
        {
            if (windMissing)
            {
                windStop=null;
                return new("WIND · CHECK carrier") { ActionRequired=true };
            }
            // Re-evaluate the live carrier, including on a KO. Never latch the
            // healer's cast position or keep an obsolete attack destination.
            Actor carrier=default;
            float nearest=WindRadius*WindRadius;
            long due=0;
            bool canWait=true;
            foreach (var a in f.Party)
            {
                float d=Vector2.DistanceSquared(f.Here,a.Pos);
                if (d>=WindRadius*WindRadius || !HasWind(f,a.Id)) continue;
                if (d<nearest) { nearest=d; carrier=a; }
                long pulse=WindDeadline(f,a.Id);
                if (pulse==0) continue;
                if (due==0 || pulse<due) due=pulse;
                if (MathF.Sqrt(d)+f.Reach(pulse,f.T+Field.Reaction)<WindRadius) canWait=false;
            }
            if (carrier.Id==0) { windStop=null; return null; }

            long danger=f.Floor.DangerAt(f.Here);
            if (danger!=0 && (due==0 || danger<due)) due=danger;
            Cue Move(Vector2? q,bool marker=false)
            {
                windStop=q;
                return new(q==null || marker ? "WIND · CHECK PATH" : "WIND · MOVE",q,
                    Due:due,KeepMoving:!marker && q!=null,Rapid:true,Immediate:true)
                    { Walk=WalkId.IfritWind,ActionRequired=true,MarkerOnly=marker };
            }

            // Keep a compatible bait, stack or tether. Otherwise walk straight
            // out, with extra room for a moving healer. Check every Eruption
            // where we cross it at impact, not only at the final stop.
            float distance=MathF.Sqrt(nearest);
            Vector2? immediate=null, reference=null;
            bool Route(Vector2 q,bool committed=false)
            {
                if (!Clear(f,q)) return false;
                if (step==Step.Dashes && hits>=2)
                    for (int i=hits;i<4;i++)
                    {
                        int line=Ordered(i);
                        if (line>=0 && Across(q,line)<9.65f) return false;
                    }
                reference??=q;
                if (!f.Floor.TravelClear(f.Here,q,f.T) || !WindOnTime(f,q,f.T)) return false;
                if (committed || !canWait || WindOnTime(f,q,f.T+Field.Reaction) &&
                    f.Floor.TravelWindow(f.Here,q,f.T,f.T+Field.Reaction)) return true;
                immediate??=q;
                return false;
            }
            // WindStop is room for drift when choosing an exit, not a moving
            // boundary. Recheck the walk, not its old label or a fresh reaction.
            if (assignment is Vector2 goal && Route(goal,goal==windStop)) return Move(goal);
            if (windStop is Vector2 prior && Route(prior,true)) return Move(prior);
            var away=f.Here-carrier.Pos;
            if (away==Vector2.Zero) away=Centre-f.Here;
            var axis=away==Vector2.Zero ? Vector2.UnitY : Vector2.Normalize(away);
            float first=WindStop-distance;
            if (f.Floor.Due!=0)
            {
                if (f.Floor.Closest(f.Here,f.Here,38,19.4f) is not { } exit) return Move(null);
                first=Math.Max(first,Vector2.Distance(exit,f.Here));
            }
            float limit=19+Vector2.Distance(f.Here,Centre);
            for (float d=first;d<=limit;d+=.4f)
            {
                var ray=axis*d;
                for (int i=0;i<=(distance==0 ? 63 : 32);i++)
                {
                    int side=(i&1)==0 ? -i/2 : (i+1)/2;
                    var q=f.Here+Rotate(ray,side*MathF.PI/32);
                    if (Route(q)) return Move(q);
                }
            }
            if (immediate is Vector2 now) return Move(now);
            // Against the wall even the first search ring can overshoot the
            // available space. A shorter step still clears the real exclusion.
            var edge=f.Here+axis*(WindRadius-distance+.01f);
            if (Route(edge,true)) return Move(edge);
            return Move(reference,reference!=null);
        }

        bool Clear(Frame f,Vector2 p,long until=0) =>
            Inside(p,19) && f.Floor.SafeAt(p,until,.45f) && WindClear(f,f.Here,p);

        Cue ExitFire(Frame f,Vector2 toward,long danger,long due,float meleeReach=0)
        {
            // The first hit sets the countdown, not the distance to the final stop.
            // Check each earlier circle where the player will be when it explodes.
            if (due==0 || danger<due) due=danger;
            float limit=f.Reach(f.Floor.LatestEnd(11098,11098,danger));
            Vector2? immediate=null;
            bool Valid(Vector2 q) => Clear(f,q) && f.Floor.TravelClear(f.Here,q,f.T);
            bool AllowsReaction(Vector2 q)
            {
                // Prefer a line that survives a late start, but keep an immediate
                // escape when already moving or too close to impact for that margin.
                return f.Floor.TravelWindow(f.Here,q,f.T,f.T+Field.Reaction);
            }
            bool Consider(Vector2 q)
            {
                if (!Valid(q)) return false;
                if (danger<=f.T+Field.Reaction || AllowsReaction(q)) return true;
                immediate??=q;
                return false;
            }
            Cue Exit(Vector2 q) => new("Leave Eruption",q,Due:due,KeepMoving:true,Rapid:true,Immediate:true)
                { Walk=WalkId.IfritFire };
            if (meleeReach>0)
            {
                // The Eruption deadline is for crossing its edge, not for
                // reaching the nail. Keep the same attack stop through Surge.
                bool Approach(Vector2 q) => Clear(f,q) && AllowsReaction(q);
                if (nailStop is { } stop && Vector2.DistanceSquared(stop,toward)<=meleeReach*meleeReach &&
                    Approach(stop)) return Exit(stop);
                float inset=meleeReach-.45f;
                if (f.Floor.Closest(f.Here,toward,inset,19.4f) is { } near && near!=nailStop && Approach(near))
                    return Exit(near);
                // The nearest edge may cross an earlier helper or Wind.
                // Try the flanks, nearest first, before settling for a dodge.
                var offset=f.Here-toward;
                var edge=(offset==Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(offset))*inset;
                for (int i=0;i<64;i++)
                {
                    int side=(i&1)==0 ? -i/2 : (i+1)/2;
                    var q=toward+Rotate(edge,side*MathF.PI/32);
                    if (Approach(q)) return Exit(q);
                }
            }
            if (f.Retain(WalkId.IfritFire,out var prior) && f.Previous?.Due==due &&
                (f.Previous?.Focus is not { } previous || previous.At==focus?.At) &&
                Vector2.Distance(f.Here,prior)<=limit && Consider(prior)) return Exit(prior);
            if (f.Floor.Closest(f.Here,f.Here,limit,19.4f) is { } nearest)
            {
                var axis=toward-f.Here;
                axis=axis==Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(axis);
                float first=Vector2.Distance(f.Here,nearest);
                for (float d=first; ; d=MathF.Min(limit,d+.3f))
                {
                    var ray=axis*d;
                    for (int i=0;i<64;i++)
                    {
                        int side=(i&1)==0 ? -i/2 : (i+1)/2;
                        var q=f.Here+Rotate(ray,side*MathF.PI/32);
                        if (Consider(q)) return Exit(q);
                    }
                    if (d==first && Consider(nearest)) return Exit(nearest);
                    if (d>=limit) break;
                }
            }
            if (immediate is { } now) return Exit(now);
            return new("CHECK · leave Eruption",Due:due,Rapid:true);
        }

        Cue Spot(Frame f,string text,Vector2 middle,float radius,long due=0,bool rapid=false,Vector2? mark=null,
            WalkId walk=WalkId.IfritSpot)
        {
            // A staging stop on #4 lasts only until the line we're waiting for resolves.
            long until=step==Step.Dashes ? due : 0;
            bool InRange(Vector2 q) => Vector2.DistanceSquared(q,middle)<=radius*radius;
            if (InRange(f.Here) && Clear(f,f.Here,until)) return new(text,f.Here,Due:due,Rapid:rapid);
            long floorDue=f.Floor.Due;
            long danger=floorDue==0 ? 0 : f.Floor.DangerAt(f.Here);
            if (danger!=0 && (due==0 || danger<due)) due=danger;
            bool Valid(Vector2 q) => Clear(f,q,until) && (floorDue==0 ||
                f.Floor.TravelClear(f.Here,q,f.T,until:until==0 ? long.MaxValue : until));
            Cue Move(Vector2 p) => new(text,p,Due:due,KeepMoving:true,Rapid:rapid,Immediate:danger!=0 || floorDue!=0 && floorDue<due)
                { Walk=walk };

            // Aim at the assignment, not whichever edge is closest this frame.
            if (mark==null && windStop is Vector2 exit && InRange(exit) && !WindClear(f,f.Here,f.Here)) mark=exit;
            if (mark==null && f.Retain(walk,out var prior) && f.Previous?.Due==due && InRange(prior) &&
                (walk!=WalkId.IfritNail || f.Previous?.Focus?.At==focus?.At)) mark=prior;
            if (mark is { } stop && Valid(stop)) return Move(stop);
            if (Valid(middle)) return Move(middle);
            // Only a live obstruction can displace the assignment.
            float inset=MathF.Max(0,radius-.45f);
            if (f.Floor.Closest(f.Here,middle,inset,19.4f,until) is { } near && Valid(near)) return Move(near);
            if (drops==4 && danger!=0 && f.Floor.Active(11098)) return ExitFire(f,middle,danger,due);
            return new("CHECK · avoid fire / Wind",Due:due);
        }

        Cue? Opening(Frame f)
        {
            if (plume==0 && cyclone==0 && f.Age>8000 || plume!=0 && f.T>plume+700 ||
                plume==0 && cyclone!=0 && f.T>cyclone+1200) return new("CHECK · find Plume gap");
            if (plume==0 && (cyclone==0 || f.T<cyclone-3000))
                return Spot(f,"Center · watch Plumes",Centre,1.7f,cyclone==0 ? 0 : cyclone-3000);
            int open=0x55 & ~(entryLine | entryLine<<4 | f.Floor.PlumeMask(out bool uncertain));
            long due=cyclone>f.T && (plume==0 || cyclone<plume)?cyclone:plume;
            if (entryLine is not (1 or 4) || open==0 || (open&(open-1))!=0)
                return new("CHECK · Plume gap",Due:due);
            int side=BitOperations.TrailingZeroCount((uint)open);
            string gap=Gaps[side/2];
            if (gapSide!=side) {
                gapSide=side;
                sprintGap="Sprint · "+gap;
                checkGap=gap+" · CHECK PATH";
            }
            var goal=Clock(side,17.5f);
            Cue Bearing() => new(checkGap,Due:due) { GapHint=goal };
            if (!entryConfirmed || f.T>=plume || uncertain) return Bearing();
            bool InGap(Vector2 q) => Vector2.DistanceSquared(q,goal)<12 && !Inside(q,15.5f) && Clear(f,q);
            if (InGap(f.Here)) return new(gap,f.Here,Due:plume);
            var direct=Spot(f,sprintGap,goal,1.5f,plume,true);
            if (direct.To!=null) return direct with { Immediate=true };
            return TurnIntoGap(f,side,sprintGap,direct.Due)??Bearing();
        }

        Cue? TurnIntoGap(Frame f,int side,string text,long due)
        {
            // From off-axis, angling straight at the gap can leave us in the
            // dash at its snapshot. Turn there instead, spending only the
            // remaining (possibly unsprinted) distance on the second leg.
            float total=f.Reach(plume), first=f.Reach(cyclone);
            var lateral=Normals[side&3];
            for (int i=0;i<=4;i++)
            for (int j=0;j<3;j++)
            {
                float shift=(i%2==0 ? -i : i+1)*.75f;
                var to=Clock(side,16+j*1.4f)+lateral*shift;
                float length=Vector2.Distance(f.Here,to);
                if (length>total || !Inside(to,19) || !f.Floor.Safe(to,.45f) || !WindClear(f,to,to)) continue;
                var move=new Cue(text,to,Due:due,KeepMoving:true,Rapid:true,Immediate:true) { Walk=WalkId.IfritSpot };
                if (WindClear(f,f.Here,to) && f.Floor.TravelClear(f.Here,to,f.T)) return move;
                float split=first>0 && first<length ? first : length*.5f;
                float left=total-split;
                var ray=(to-f.Here)*(split/length);
                for (int k=1;k<=32;k++)
                {
                    float turn=k*MathF.PI/64;
                    var a=f.Here+Rotate(ray,turn);
                    if (Vector2.DistanceSquared(a,to)>left*left) break;
                    for (int sign=0;sign<2;sign++)
                    {
                        var via=sign==0 ? a : f.Here+Rotate(ray,-turn);
                        if (Inside(via,19) && WindClear(f,f.Here,via) && WindClear(f,via,to) &&
                            f.Floor.TravelClear(f.Here,to,f.T,via)) return move.Via(via);
                    }
                }
            }
            return null;
        }

        Cue Rear(Frame f,long due)
        {
            if (f.Find(Boss) is not { Targetable:true } boss) return new("Stay off Ifrit's front",Due:due);
            var facing=Forward(boss.Rotation);
            var v=f.Here-boss.Pos;
            if ((v.LengthSquared()>15.5f*15.5f || v.LengthSquared()>1 && Vector2.Dot(v,facing)<.35f*v.Length())
                && Clear(f,f.Here)) return new("Outside cleave",f.Here,Due:due);
            return Spot(f,"Out of cleave",boss.Pos-facing*4,3,due,true);
        }

        static int Lane(Frame f) => f.Slot==f.C.LeftBait ? 0 : f.Slot==f.C.RightBait ? 1 : -1;
        Vector2 Drop(Frame f,int lane,int i)
        {
            if (step==Step.Nails)
            {
                var a=z[lane].Pos;
                var b=z[lane+2].Pos;
                // Two 8y circles per nail; the run is along the chord, not around the ring.
                return (a+b)*.5f+Vector2.Normalize(b-a)*((i-1.5f)*9.2f);
            }
            if (step==Step.Late && lateStart==null && f.Find(Boss) is { Targetable:true } boss)
                lateStart=Inside(boss.Pos,2) ? -Forward(boss.Rotation) : Vector2.Normalize(Centre-boss.Pos);
            var start=step==Step.Late ? lateStart??Vector2.UnitY : Vector2.UnitY;
            float turn=-i*MathF.PI/6;
            if (step==Step.Wall && wallBaitSide>=0) turn+=(wallBaitSide-1)*MathF.PI/4;
            return Centre+Rotate(start,turn)*18.3f;
        }

        Cue? Bait(Frame f)
        {
            if (drops==4) return null;
            if (f.SlotConflict)
            {
                if (Dodge(f) is { } dodge) return dodge;
                if (step==Step.Late && fronts<3 && f.T<cleave+650) return Rear(f,cleave);
                return CheckSlot;
            }
            int lane=Lane(f);
            if (lane<0) return null;
            return WindPriority(f,BaitSpot(f,lane));
        }

        Cue BaitSpot(Frame f,int lane)
        {
            if (f.C.LeftBait==f.C.RightBait) return Dodge(f)??new Cue("CHECK · duplicate bait slots");
            long due=drops==0 ? firstDrop : lastDrop+2000;
            // A missing pair invalidates the sequence, not a known circle
            // under our feet. Never advance or preview from the wrong count.
            if (broken || drops>4 || due!=0 && f.T>due+900)
                return Dodge(f)??new Cue("CHECK · bait snapshots · leave fire");
            if (step==Step.Wall && f.C.NA && !f.Practice)
            {
                if (wallStack is not { } wall) return Dodge(f)??new Cue("CHECK · wall bait side",Due:due);
                // Rotate the S→E arc with the pull. Never pivot mid-sequence.
                if (drops==0 || wallBaitSide<0) wallBaitSide=Oct(wall);
            }
            var point=Drop(f,lane,drops);
            string text=(step==Step.Nails ? lane==0 ? "Left nail " : "Right nail " : "Wall bait ")+Baits[drops];
            if (f.Status(f.Me,377)>0) text+=" · tether short";
            if (step==Step.Late && fronts<3)
            {
                if (f.Find(Boss) is { Targetable:true } boss)
                {
                    var v=point-boss.Pos;
                    if (v.LengthSquared()<16*16 && Vector2.Dot(v,Forward(boss.Rotation))>.35f*v.Length())
                        return Rear(f,cleave);
                }
                text+=" · off front";
            }
            if (baitLane!=lane) { baitStop=null; baitLane=lane; }
            Cue cue;
            if (step==Step.Nails)
            {
                var nail=z[lane+(drops>=2 ? 2 : 0)].Pos;
                // The Z fixes each stop. Only a real obstruction or a displaced
                // nail warrants a correction; the next bait has no vote here.
                bool Covers(Vector2 q) => Vector2.DistanceSquared(q,nail)<=7.1f*7.1f;
                bool Open(Vector2 q) => Covers(q) && Clear(f,q) && f.Floor.TravelClear(f.Here,q,f.T);
                Vector2? Cover()
                {
                    if (windMissing) return null;
                    if (baitStop is { } prior && Open(prior)) return prior;
                    if (Open(point)) return point;
                    if (f.Floor.Closest(f.Here,nail,7.1f,19.4f) is not { } free) return null;
                    if (Open(free)) return free;
                    // The nearest floor gap may still run through Wind.
                    // Try both flanks of this nail before dropping bait.
                    var offset=f.Here-nail;
                    var axis=offset==Vector2.Zero ? Vector2.UnitX : Vector2.Normalize(offset);
                    for (float r=7.05f;r>.1f;r-=.5f)
                    for (int i=0;i<64;i++)
                    {
                        int side=(i&1)==0 ? -i/2 : (i+1)/2;
                        var q=nail+Rotate(axis*r,side*MathF.PI/32);
                        if (Open(q)) return q;
                    }
                    return Open(nail) ? nail : null;
                }
                if (Cover() is not { } stop) return Dodge(f)??new Cue("CHECK · cover nail twice",Due:due);
                baitStop=stop;
                if (Vector2.DistanceSquared(f.Here,stop)<=.65f*.65f && Covers(f.Here) && Clear(f,f.Here)) stop=f.Here;
                long danger=f.Floor.DangerAt(f.Here);
                cue=new(text,stop,Due:danger!=0 && (due==0 || danger<due) ? danger : due,
                    KeepMoving:stop!=f.Here,Rapid:true,Immediate:danger!=0) { Walk=WalkId.IfritSpot };
            }
            else
            {
                if (baitStop is { } wallStop && Vector2.DistanceSquared(wallStop,point)>.65f*.65f) baitStop=null;
                cue=Spot(f,text,point,.65f,due,true,baitStop);
                if (cue.To is Vector2 landing && landing!=f.Here) baitStop=landing;
            }
            if (!f.C.Previews || cue.To is not { } at || step==Step.Late && lateStart==null) return cue;
            Vector2 next;
            if (drops==3)
            {
                if (step!=Step.Wall || wallStack is not { } stack) return cue;
                next=stack;
            }
            else
            {
                next=Drop(f,lane,drops+1);
                if (step==Step.Nails && Vector2.DistanceSquared(next,z[lane+(drops>=1 ? 2 : 0)].Pos)>7.1f*7.1f) return cue;
            }
            if (Vector2.DistanceSquared(at,next)<8.5f*8.5f || !Inside(next,19) ||
                !WindClear(f,at,next) || !f.Floor.SafeAfter(next,due,.5f)) return cue;
            return cue with { Later=next,After=drops==3 ? "Stack with tanks" : "Next bait" };
        }

        Cue? Dodge(Frame f,Vector2? partner=null)
        {
            Vector2? assignment=null;
            if (partner is { } center && (f.Floor.DangerAt(f.Here)!=0 || !WindClear(f,f.Here,f.Here)))
            {
                if ((f.Retain(WalkId.IfritFire,out var stop) || f.Retain(WalkId.IfritWind,out stop)) &&
                    Vector2.DistanceSquared(stop,center)<=4.5f*4.5f && Clear(f,stop) &&
                    f.Floor.TravelClear(f.Here,stop,f.T)) assignment=stop;
                else assignment=Spot(f,"Fetters · stay close",center,4.5f).To;
            }
            if (WindExit(f,assignment) is { } wind) return wind;
            if (assignment!=null && f.Floor.Read(f) is { } fire)
                return fire with { To=assignment,KeepMoving=true,Immediate=true,Walk=WalkId.IfritFire };
            if (f.Floor.Escape(f) is not { } dodge) return null;
            if (dodge.To is Vector2 p && WindClear(f,f.Here,p) && f.Floor.TravelWindow(f.Here,p,f.T,f.T+Field.Reaction))
                return dodge;
            return f.Floor.Active(11098) ? ExitFire(f,Centre,dodge.Due,dodge.Due) : dodge with { To=null };
        }

        Cue Fetters(Frame f)
        {
            Vector2? partner=null;
            foreach (var a in f.Party)
            {
                if (a.Id==f.Me || a.Dead || f.Status(a.Id,377)==0) continue;
                if (partner!=null) return Dodge(f)??new Cue("CHECK · identify tether partner");
                partner=a.Pos;
            }
            if (partner is not Vector2 p) return Dodge(f)??new Cue("CHECK · stay by tether partner");
            return Dodge(f,p)??Spot(f,"Fetters · stay close",p,4.5f);
        }

        Cue? Nails(Frame f)
        {
            if (!aligned)
                foreach (var a in f.Actors) if (a.Base==Nail && a.Targetable) NailSeen(a);
            // Fetters controls the walk, not the attack target. Even when
            // assignments are disputed, never lose a verified partner or dodge.
            Cue? tether=f.Status(f.Me,377)>0 && (f.SlotConflict || Lane(f)<0 || drops==4) ? Fetters(f) : null;
            if (tether!=null && (f.SlotConflict || surges.Count==4)) return tether;
            if (surges.Count==4) {
                if (f.SlotConflict) return Dodge(f)??CheckSlot;
                if (aligned && Lane(f)>=0 && hellfireAt==0 && !broken && drops<4 && (firstDrop!=0 || drops!=0) &&
                    f.T<=(drops==0 ? firstDrop : lastDrop+2000)+900) return Bait(f);
                return f.Status(f.Me,377)>0 ? Fetters(f) : Regroup(f);
            }
            if (!aligned) return tether??Dodge(f)??new Cue("CHECK · locate four nails");
            if (Bait(f) is { } bait) return bait;
            int next=0;
            while (next<4 && surges.Contains(z[next].Id)) next++;
            if (next==4) return tether;
            var nail=z[next];
            var live=LiveNail(f,next);
            if (live is not { Targetable:true }) {
                var dodge=tether??Dodge(f);
                // All four positions precede targetability. Mark the first
                // nail in red, but never confuse a lost target with a spawn.
                if (next==0 && !firstReady && live!=null && surges.Count==0 && drops==0 && hellfireAt==0) {
                    focus??=new(nail.Pos,labels[0],0,NailAction.Stop);
                    return (dodge??new Cue("Nail spawning") { ActionRequired=true }) with { Focus=focus };
                }
                return dodge??new Cue("CHECK · "+labels[next]+" · NO SURGE");
            }
            if (next==0) firstReady=true;
            int count=charges.GetValueOrDefault(nail.Id);
            int observed=f.Status(nail.Id,1544);
            if (observed>count) charges[nail.Id]=count=observed;
            count=Math.Min(count,2);
            long unlock=surges.Count==0 ? 0 : lastSurge+1150;
            var priority=tether??WindExit(f);
            bool exposed=priority!=null && (tether==null || !WindClear(f,f.Here,f.Here));
            var action=exposed?NailAction.Stop:unlock>f.T?NailAction.Surge:count==2?NailAction.Kill:NailAction.Stop;
            if (focus?.At!=nail.Pos) nailStop=null;
            if (focus==null || focus.At!=nail.Pos || focus.Count!=count || focus.Action!=action)
                focus=new(nail.Pos,labels[next],count,action);

            // Keep the current target visible, but never invite a kill or a
            // step toward its successor while our own feet are still in Wind.
            if (exposed) return priority!.Value with { Focus=focus };
            var movement=tether??NailApproach(f,focus);
            if (f.C.Previews)
                for (int i=next+1;i<4;i++) {
                    if (surges.Contains(z[i].Id)) continue;
                    if (LiveNail(f,i) is { Targetable:true })
                        movement=movement with { Later=z[i].Pos,After=previews[i]??="NEXT · "+labels[i] };
                    break;
                }
            return movement with { Focus=focus,NailUnlock=action==NailAction.Surge ? unlock : 0 };
        }

        Cue NailApproach(Frame f,NailFocus target)
        {
            // A red target is not a reason to cross the arena. Stay in for
            // the baits and use single-target attacks on Ifrit. A fully charged
            // successor can be approached during Surge but not finished yet.
            bool charged=target.Count==2;
            bool melee=charged && !f.Ranged;
            float reach=f.Ranged ? 24 : 3.6f;
            var goal=target.At;
            long due=0;
            string text="Approach nail";
            if (!charged)
            {
                if (f.Find(Boss) is { Targetable:true } boss) {
                    goal=boss.Pos;
                    text="ATTACK IFRIT · NO CLEAVE";
                } else {
                    goal=Centre;
                    text="Center · NO CLEAVE";
                }
                if (drops<4) reach=Math.Min(reach,4);
                if (drops<2) due=drops==0 ? firstDrop : lastDrop+2000;
                if (due<=f.T) due=0;
            }
            // The nail owns the attack lock. Only a real bait setup or a
            // personal Eruption can set the movement clock.
            long danger=f.Floor.DangerAt(f.Here);
            if (charged && nailStop==null && Vector2.DistanceSquared(f.Here,goal)>reach*reach)
                nailStop=NearestInDisc(f.Here,goal,reach-.45f);
            var move=danger!=0 ? ExitFire(f,goal,danger,danger,melee ? reach : 0) :
                Spot(f,text,goal,reach,due,true,charged ? nailStop : null,WalkId.IfritNail);
            if (charged && move.To is { } stop && stop!=f.Here && Vector2.DistanceSquared(stop,goal)<=reach*reach)
                nailStop=stop;
            else if (!melee) nailStop=null;
            if (danger!=0 || move.To==null) return move;
            return move with {
                ActionRequired=target.Action!=NailAction.Kill,
                OnSpot=!charged ? text : target.Action==NailAction.Surge ? "In range · NO CLEAVE" : "In range"
            };
        }

        Cue Regroup(Frame f)
        {
            if (Dodge(f) is { } dodge) return dodge;
            bool before=step==Step.Nails;
            long due=before ? hellfireAt : wallGo;
            var center=Spot(f,before ? "Center · Hellfire" : "Center · wait for Ifrit",Centre,4,
                due>f.T ? due : 0,mark:Centre);
            if (f.C.Previews && Lane(f)<0 && center.To is { } at && wallStack is { } next &&
                f.Floor.Safe(next,.45f) && WindClear(f,at,next))
                return center with { Later=next,After="NEXT · wall stack" };
            return center;
        }

        static (Vector2 Mark,float Radius)? TankPair(Frame f)
        {
            Actor first=default, second=default;
            foreach (var p in f.Party)
            {
                if (p.Id==0 || p.Id==f.Me || p.Dead || !Inside(p.Pos,20) || !f.IsTank(p.Id)) continue;
                if (first.Id==0) first=p;
                else if (second.Id==0 && first.Id!=p.Id) second=p;
                else return null;
            }
            if (second.Id==0 || first.Pos==Centre && second.Pos==Centre) return null;
            float gap=Vector2.Distance(first.Pos,second.Pos);
            if (gap>4) return null;
            return ((first.Pos+second.Pos)*.5f,Share-gap*.5f);
        }

        // Keep the whole arrival disc clear of BOTH 9y cardinal strips,
        // even before either clone appears. A safe dot alone isn't enough.
        static float WallRoom(Vector2 p) => Math.Min(Math.Abs(p.X-Centre.X),Math.Abs(p.Y-Centre.Y))-10.15f;

        void ObserveStack(Frame f)
        {
            if (wallStack!=null || step==Step.Wall && f.T<wallGo) return;
            if (!f.Practice && !f.C.NA)
            {
                wallStack=Clock(1,17.6f);
                stackRadius=1;
                return;
            }
            foreach (var wall in f.Actors)
            {
                if (wall.Base!=Boss || wall.Dead || !wall.Targetable || mainIfrit!=0 && wall.Id!=mainIfrit ||
                    !Inside(wall.Pos,15)) continue;
                var facing=Forward(wall.Rotation);
                if (Vector2.Dot(wall.Pos-Centre,facing)<10) continue;
                var front=NearestInDisc(wall.Pos+facing*5.5f,Centre,17.6f);
                float room=WallRoom(front);
                if (room<.5f) continue;
                wallStack=front;
                stackRadius=Math.Min(2,room);
                return;
            }
            // The pair is evidence only when no strategy mark is known.
            // A transient split, tank KO or later drift cannot tow the stack.
            if (TankPair(f) is { } pair && !Inside(pair.Mark,15) && Inside(pair.Mark,19))
            {
                float room=WallRoom(pair.Mark);
                if (room<.5f) return;
                wallStack=pair.Mark;
                stackRadius=Math.Min(pair.Radius,room);
            }
        }

        Cue Stack(Frame f,bool late)
        {
            if (crush!=0)
            {
                if (f.T>crushAt+700) return new("CHECK · Crush result");
                if (crush!=f.Me && (late || wallStack==null))
                {
                    if (f.At(crush) is not { } target) return new("CHECK · stack on red marker",Due:crushAt);
                    return Spot(f,late ? "Crush · stack 8" : "Crush · stack 6",target,Share,crushAt,true);
                }
            }
            if (late)
            {
                var goal=f.Find(Boss) is { Targetable:true } boss ? boss.Pos : Centre;
                return Spot(f,crush==0 ? "Group for Crush" : "Your Crush · 8",goal,2,crush==0 ? 0 : crushAt,true);
            }
            if (crush==0 && f.Status(f.Me,377)>0) return Fetters(f);
            long due=crush!=0 ? crushAt : step==Step.Wall ? cyclone : 0;
            // Be in position at the start of the cast. The baiters only
            // leave their last snapshot about a second before that bar.
            if (step==Step.Wall && Lane(f)<0 && f.T<cyclone-3000) due-=3000;
            if (wallStack is { } anchor)
            {
                // The marker verifies the share, not the wall assignment. Close a
                // small gap to the mark if our feet would miss but the mark shares.
                bool other=crush!=0 && crush!=f.Me;
                var marker=other ? f.At(crush) : null;
                bool Shares(Vector2 p) => marker is { } at && Vector2.DistanceSquared(at,p)<=Share*Share;
                float radius=Shares(anchor) && !Shares(f.Here) ? 0 : stackRadius;
                string text=crush==0 ? "Stack with tanks" : other ? "Crush · stack 6" : "Your Crush · 6";
                var stack=Spot(f,text,anchor,radius,due,true,anchor);
                if (other && stack.To is { } stop && !Shares(stop))
                    return stack with { Text=marker==null ? "Crush · CHECK marker" : "Crush · CHECK share",ActionRequired=true };
                if (stack.To!=null || f.Floor.CycloneAt(f.Here)!=null) return stack;
                return Dodge(f)??stack;
            }
            // Cyclone solves any live lines from our feet, not a guessed compass stack.
            if (f.Floor.CycloneAt(f.Here)!=null) return new("CHECK · find tanks",Due:due);
            return Dodge(f)??(crush==0 ? new Cue("CHECK · find tanks") :
                new Cue("Your Crush · 6 · CHECK stack",Due:due) { ActionRequired=true });
        }

        // Each line is a diameter. A Woken line burns both diagonals relative to it.
        static readonly Vector2[] Normals=[Vector2.UnitX,new(.7071068f,.7071068f),Vector2.UnitY,new(-.7071068f,.7071068f)];
        static float Across(Vector2 p,int o) => MathF.Abs(Vector2.Dot(p-Centre,Normals[o&3]));
        bool BurnSafe(Vector2 p) => crossed || blue<0 ||
            (Across(p,blue+1)>5.65f && Across(p,blue+3)>5.65f);
        long Impact(int i) => i<casts ? dashAt[i] : casts==0 ? since+11500+i*dashSpacing :
            dashAt[casts-1]+(i-casts+1)*dashSpacing;

        long CrossAt(Frame f)
        {
            if (crossed) return 0;
            if (blue<0)
                for (int i=0;i<casts;i++) if (f.Status(casters[i],1529)>0 || awake!=0 && casters[i]==awake)
                {
                    blue=Ordered(i);
                    blueCaster=casters[i];
                }
            if (blue>=0)
                for (int i=0;i<4;i++) if (Ordered(i)%4==blue%4 && (i>=casts || casters[i]==blueCaster)) return Impact(i)+2200;
            return 0;
        }

        // Only a witnessed Woken charge can justify a cross reference. The
        // nail order alone is useful for staging, not proof of a late escape.
        Cue CheckDash(Frame f,Cue check,long burn)
        {
            if (dashStop is not Vector2 p || check.Due<=f.T || !Clear(f,p) || !BurnSafe(p)) return check;
            if (step is Step.Dashes or Step.Return)
            {
                if (!crossed)
                {
                    int index=Array.IndexOf(casters,blueCaster,0,casts);
                    if (burn<=f.T || blueCaster==0 || index<0 || dashAt[index]+2200!=burn) return check;
                }
                for (int i=hits;i<4;i++)
                {
                    int axis=Ordered(i);
                    if (axis<0 || Across(p,axis)<9.65f) return check;
                }
            }
            return check with { To=p,MarkerOnly=true,ActionRequired=true };
        }

        // Clip the walk toward a resolved line to the first point on the safe side
        // of every remaining strip. Leave room for stopping short of the arrow.
        static float Enter(Vector2 from,Vector2 end,int axis,float width)
        {
            var normal=Normals[axis&3];
            float b=Vector2.Dot(end-Centre,normal);
            float a=Vector2.Dot(from-Centre,normal)*MathF.Sign(b);
            return a>=width ? 0 : (width-a)/(MathF.Abs(b)-a);
        }

        // Only a walk actually shown by the HUD carries across a hit. A cached
        // reference, staging HOLD or "After dash" preview hasn't started moving.
        static Vector2? Walking(Frame f) =>
            f.Previous is { Walk:WalkId.IfritSpot or WalkId.IfritWind or WalkId.IfritFire or WalkId.FloorEscape,
                MarkerOnly:false,KeepMoving:true,Bend:null } walk ? walk.To : null;

        // All departures in the reaction window put us on the segment between
        // these two snapshots. Both ends must clear the SAME side of a strip.
        static bool Outside(Vector2 early,Vector2 late,int axis,float width)
        {
            var normal=Normals[axis&3];
            float a=Vector2.Dot(early-Centre,normal), b=Vector2.Dot(late-Centre,normal);
            return a>width && b>width || a< -width && b< -width;
        }

        bool CrossClear(Frame f,Vector2 from,Vector2 to,long now,long depart,long burn)
        {
            if (burn==0) return true;
            var late=f.WalkAt(from,to,burn,depart:depart);
            if (!BurnSafe(late)) return false;
            if (now==depart) return true;
            var early=f.WalkAt(from,to,burn,depart:now);
            return Outside(early,late,blue+1,5.65f) && Outside(early,late,blue+3,5.65f);
        }

        bool Leg(Frame f,Vector2 from,Vector2 to,long now,long depart,int resolved,long burn,out bool safeStop)
        {
            safeStop=false;
            if (!Inside(to,19) || !WindClear(f,from,to)) return false;
            // Sometimes a second turn costs the cross. Allow one continuous
            // walk into the next lane only if we won't enter it before its hit.
            bool through=resolved<casts && Across(to,Ordered(resolved))<9.65f;
            long after=through ? Impact(resolved) : now;
            if (!(after==f.T ? f.Floor.Safe(to,.5f) : f.Floor.SafeAfter(to,after,.5f))) return false;
            bool onTime=true;
            for (int i=resolved;i<4;i++)
            {
                int axis=Ordered(i);
                if (axis<0 || !(through && i==resolved) && Across(to,axis)<9.65f) return false;
                if (i>=casts) continue;
                long at=Impact(i);
                var late=f.WalkAt(from,to,at,depart:depart);
                var early=now==depart ? late : f.WalkAt(from,to,at,depart:now);
                if (!Outside(early,late,axis,9.65f)) onTime=false;
            }
            safeStop=!through && BurnSafe(to);
            if (!onTime || now==f.T && !WindOnTime(f,to,depart) ||
                !f.Floor.TravelWindow(from,to,now,depart)) return false;
            if (BurnSafe(to)) return CrossClear(f,from,to,now,depart,burn);
            // Once the blue line has hit, its cross is live. A later
            // charge cannot justify a stop inside either burning strip.
            return !through && resolved<4 && burn>Impact(resolved) &&
                Array.IndexOf(casters,blueCaster,0,resolved)<0;
        }

        Vector2? Stop(Frame f,Vector2 from,long now,int resolved,long burn,Vector2? walking)
        {
            if (BurnSafe(from) && Leg(f,from,from,now,now,resolved,burn,out _)) return from;
            // Previewing the next hit must neither reuse nor replace this dodge.
            bool current=resolved==hits;
            Vector2? best=null, reference=null;
            bool Walk(Vector2 p)
            {
                long depart=p==walking || p==from ? now : now+Field.Reaction;
                if (Leg(f,from,p,now,depart,resolved,burn,out bool safe)) return true;
                if (current && safe && p!=from && (reference==null || reference!=dashStop &&
                    Vector2.DistanceSquared(from,p)<Vector2.DistanceSquared(from,reference.Value))) reference=p;
                return false;
            }
            if (walking is { } active && (current && active==dashStop || BurnSafe(active)) && Walk(active))
            {
                if (current) dashStop=active;
                return active;
            }
            if (current && dashStop is { } prior && prior!=walking && Walk(prior)) return prior;
            float score=float.MaxValue;
            for (int i=0;i<=resolved;i++)
            {
                bool through=i==resolved;
                // If the next live charge is Woken, prefer a continuous
                // crossing over a wait inside its afterburn.
                if (through && (resolved>=casts || burn<=Impact(resolved) ||
                    best is Vector2 stage && (BurnSafe(stage) || casters[resolved]!=blueCaster))) break;
                int axis=Ordered(i);
                if (axis<0) continue;
                for (int j=0;j<2;j++)
                {
                    var end=Clock(axis+4*j,17.3f);
                    bool final=BurnSafe(end);
                    if (!final && (resolved==4 || burn<=Impact(resolved))) continue;
                    float part=0;
                    for (int k=through ? resolved+1 : resolved;k<4;k++)
                        part=Math.Max(part,Enter(from,end,Ordered(k),10.15f));
                    if (final && !crossed && blue>=0)
                    {
                        part=Math.Max(part,Enter(from,end,blue+1,6.15f));
                        part=Math.Max(part,Enter(from,end,blue+3,6.15f));
                    }
                    var p=Vector2.Lerp(from,end,part);
                    // Wind or another floor hazard may rule out the shorter stop.
                    if (!Walk(p))
                    {
                        if (!Walk(end)) continue;
                        p=end;
                    }
                    float cost=Vector2.DistanceSquared(p,from)+(BurnSafe(p) ? 0 : 2000);
                    if (cost<score) { best=p; score=cost; }
                }
            }
            if ((best==null || !BurnSafe(best.Value)) && walking is { } onward && !BurnSafe(onward) && Walk(onward))
                best=onward;
            if (current) dashStop=best??reference;
            return best;
        }

        // Keep a valid stack or cleared-lane route. When that plan is blocked
        // or the clone order is unknown, solve the observed line on its own.
        Cue Cyclone(Frame f,Cue? stack=null)
        {
            var line=f.Floor.CycloneAt(f.Here);
            bool sequence=step is Step.Dashes or Step.Return;
            long burn=sequence ? CrossAt(f) : 0;
            var plan=stack??Dash(f,burn,line!=null);
            if (sequence && plan.To!=null && !plan.MarkerOnly) return plan;
            var walking=Walking(f);
            // A missing Surge can invalidate the charge order but cannot erase
            // a Woken line we saw resolve. Leave its cross once the line passes,
            // even if no live dash covers our feet.
            bool crossOnly=line==null;
            if (line is not { } hit)
            {
                if (burn<=f.T || burn>f.T+2200 || BurnSafe(f.Here))
                {
                    if (!plan.MarkerOnly) dashStop=null;
                    return plan;
                }
                int axis=Across(f.Here,blue+1)<=5.65f ? blue+1 : blue+3;
                var normal=Normals[axis&3];
                hit=(burn,normal,Vector2.Dot(f.Here-Centre,normal));
            }
            long due=f.Floor.DangerAt(f.Here);
            if (burn>f.T && (due==0 || burn<due)) due=burn;
            string text=crossOnly ? "Clear blue cross" :
                sequence && !crossed && burn==0 ? "DODGE CYCLONE · CHECK blue" : "DODGE CYCLONE";
            var move=new Cue(text,Due:due,KeepMoving:true,Rapid:true,Immediate:true)
                { Walk=WalkId.IfritSpot,ActionRequired=true };
            bool Valid(Vector2 p)
            {
                if (!Clear(f,p) || !BurnSafe(p)) return false;
                long depart=p==walking ? f.T : f.T+Field.Reaction;
                return CrossClear(f,f.Here,p,f.T,depart,burn) && WindOnTime(f,p,depart) &&
                    f.Floor.TravelWindow(f.Here,p,f.T,depart);
            }
            Cue DodgeTo(Vector2 p)
            {
                dashStop=p;
                return move with { To=p };
            }
            if (walking is { } active && Valid(active)) return DodgeTo(active);
            if (!plan.MarkerOnly && dashStop is Vector2 prior && Valid(prior)) return DodgeTo(prior);
            if (!plan.MarkerOnly && plan.To is { } stackAt && Valid(stackAt)) return DodgeTo(stackAt);

            // Walk perpendicular to the live cast first. Near the arena rim
            // slide along that edge, trying both sides around fire and Wind.
            var along=new Vector2(-hit.Normal.Y,hit.Normal.X);
            float reach=f.Reach(hit.Due,f.T+Field.Reaction)+(crossOnly ? .5f : .4f), best=float.MaxValue;
            Vector2? stop=null;
            void Consider(Vector2 p)
            {
                float cost=Vector2.DistanceSquared(f.Here,p);
                if (cost>=best || !Valid(p)) return;
                best=cost; stop=p;
            }
            float y=Vector2.Dot(f.Here-Centre,along);
            for (int side=-1;side<=1;side+=2)
            for (float width=crossOnly ? 6.15f : 9.85f;width<=19;width+=.6f)
            {
                float shift=side*width-hit.Offset;
                if (shift*shift>=best || MathF.Abs(shift)>reach) break;
                var foot=f.Here+hit.Normal*shift;
                float x=Vector2.Dot(foot-Centre,hit.Normal);
                if (MathF.Abs(x)>19) continue;
                float limit=MathF.Sqrt(19*19-x*x);
                float start=Math.Clamp(y,-limit,limit);
                var nearest=foot+along*(start-y);
                Consider(nearest);
                for (float slide=.45f;slide<=limit+MathF.Abs(start) && shift*shift+slide*slide<best;slide+=.45f)
                {
                    if (start+slide<=limit) Consider(nearest+along*slide);
                    if (start-slide>=-limit) Consider(nearest-along*slide);
                }
            }
            if (stop is Vector2 exit) return DodgeTo(exit);
            if (plan.MarkerOnly) return plan;
            string warning=crossOnly ? "CHECK · clear blue cross" :
                sequence && !crossed && burn==0 ? text : "CHECK · DODGE CYCLONE";
            var check=CheckDash(f,new(warning,Due:due),burn);
            dashStop=check.To;
            return check;
        }

        Cue? WallCharge(Frame f,Cue? stack)
        {
            var move=WindPriority(f,stack is { } plan ? Cyclone(f,plan) : null);
            // Wind can replace a failed dodge with its own emergency exit.
            // Don't promote an instant-only reference back to a verified walk.
            if (move is not { MarkerOnly:false,To:Vector2 to } route || to==Walking(f) ||
                !f.Floor.Active(11103)) return move;
            long depart=f.T+Field.Reaction;
            if (WindOnTime(f,to,depart) && f.Floor.TravelWindow(f.Here,to,f.T,depart,route.Bend,route.Bend2)) return move;
            return new("CHECK · DODGE CYCLONE",Clear(f,to) ? to : null,Due:route.Due)
                { MarkerOnly=true,ActionRequired=true };
        }

        Cue ManualCross(Frame f,Cue check)
        {
            if (WindExit(f) is not { } wind) return check;
            return wind with { Text=wind.Text+" · CHECK blue cross" };
        }

        Cue Dash(Frame f,long burn,bool danger)
        {
            if (f.T-since>19000) return new("CHECK · remaining charges");
            int start=Ordered(3);
            long due=Impact(hits);
            if (!crossed && burn==0 && hits>=2 && !danger)
                return ManualCross(f,new("CHECK · dodge blue cross",Due:due));
            if (start<0) return new(casts==0 ? "CHECK · start on last nail" : "CHECK · dash order",Due:due);
            if (hits<casts && f.T>due+650) return new("CHECK · dash timing");
            int mask=0;
            for (int i=0;i<4;i++)
            {
                int axis=Ordered(i);
                if (axis<0 || (mask&(1<<(axis&3)))!=0) return new("CHECK · dash order",Due:due);
                mask|=1<<(axis&3);
            }

            Cue cue;
            // A perpendicular #1 leaves #4 clear through #2. Don't enter #1 early.
            bool wait=(Ordered(0)-start+8)%4==2;
            if (hits==0 || hits==1 && wait)
            {
                cue=Spot(f,hits==0 ? "Start "+Names[start]+" · wait for 1" : "Wait for second line",
                    Clock(start,17.6f),1.65f,due,true);
                if (cue.To is not { } stage) return new("CHECK · avoid charge",Due:due);
                if (hits>=casts) return cue;
                long depart=stage==Walking(f) || stage==f.Here ? f.T : f.T+Field.Reaction;
                if (Across(stage,Ordered(hits))<9.65f || !Outside(f.WalkAt(f.Here,stage,due),
                    f.WalkAt(f.Here,stage,due,depart:depart),Ordered(hits),9.65f) ||
                    !WindOnTime(f,stage,depart) || !f.Floor.TravelWindow(f.Here,stage,f.T,depart,until:due))
                    return new("CHECK · avoid charge",Due:due);
                if (hits==0 && wait) return cue;
            }
            else
            {
                long deadline=burn>f.T && burn<due ? burn : due;
                if (Stop(f,f.Here,f.T,hits,burn,Walking(f)) is not { } p)
                    return CheckDash(f,new("CHECK · dodge into cleared line",Due:deadline),burn);
                string text=crossed ? "Clear · wait for dash" : blue<0 ? "Into clear · CHECK blue" :
                    BurnSafe(p) ? "Clear · avoid cross" : "Into clear · wait for next";
                cue=new(text,p,Due:deadline,KeepMoving:p!=f.Here,Rapid:true,Immediate:p!=f.Here)
                    { Walk=WalkId.IfritSpot,ActionRequired=!crossed && burn==0 };
                if (BurnSafe(p)) return cue;
            }
            // Preview from where the player can actually get by this snapshot.
            if (!f.C.Previews || burn==0 || due<=f.T || hits>=casts || cue.To is not { } goal) return cue;
            var at=f.WalkAt(f.Here,goal,due,depart:goal==Walking(f) ? f.T : f.T+Field.Reaction);
            if (Stop(f,at,due,hits+1,burn,goal) is { } next && Vector2.DistanceSquared(next,goal)>=1)
                return cue with { Later=next,After="After dash" };
            return cue;
        }

        public Cue? Read(Frame f)
        {
            windMissing=MissingWind(f);
            if (step is Step.Wall or Step.Stack) ObserveStack(f);
            switch (step)
            {
                case Step.Entry: return Opening(f);
                case Step.Land: return f.T-since<6500 ? Spot(f,"Return for Hellfire",Centre,3.5f) : null;
                case Step.Burst:
                    if (f.T>burst+700) return new("CHECK · Burst / front");
                    if (f.T>=burst || f.ImmuneAt(burst)) return null;
                    bool caster=CanLB(Duty.Caster,f.Job);
                    if (f.T<burst-4200)
                        return Spot(f,caster ? "Center · prepare Surecast" : "Center · prepare Arm's Length",Centre,3.5f,burst);
                    // Position and cooldown availability are independent of the buff check.
                    string action=caster ? "Vulcan · SURECAST now if ready" : "Vulcan · ARM'S LENGTH now if ready";
                    var center=Spot(f,action,Centre,3.5f,burst);
                    return center with { Text=center.To==null ? action+" · CHECK floor" : action, ActionRequired=true, Immediate=true };
                case Step.Front: return fronts<3 && f.T<cleave+650 ? Rear(f,cleave) : null;
                case Step.Nails: return Nails(f);
                case Step.Wall:
                    if (f.T<wallGo && !f.SlotConflict) return f.Status(f.Me,377)>0 ? Fetters(f) : Regroup(f);
                    var wall=f.SlotConflict && f.Status(f.Me,377)>0 ? Fetters(f) : Bait(f)??Stack(f,false);
                    return WallCharge(f,wall);
                case Step.Stack: return WallCharge(f,f.T-since<17000 ? Stack(f,false) : null);
                case Step.Dashes:
                    // Both Winds can still be ticking after Crush. Let the
                    // combined charge/cross solver take over on the first bar.
                    var charge=Cyclone(f);
                    return casts==0 ? WindPriority(f,charge) : charge;
                case Step.Return:
                    if (f.T-since>11000) return null;
                    if (!crossed)
                    {
                        long burn=CrossAt(f);
                        if (burn==0) return ManualCross(f,new("CHECK · clear blue cross"));
                        if (f.T>burn+700) return new("CHECK · clear blue cross",Due:burn);
                        if (Stop(f,f.Here,f.T,4,burn,Walking(f)) is not { } p)
                            return Cyclone(f,CheckDash(f,new("CHECK · clear blue cross",Due:burn),burn));
                        return new(p==f.Here ? "Wait out cross" : "Clear blue cross",p,Due:burn,KeepMoving:p!=f.Here,Rapid:true)
                            { Walk=WalkId.IfritSpot };
                    }
                    return Rear(f,since+8200);
                case Step.Late:
                    if (f.T-since>26500) return Dodge(f);
                    // A real eight-way mark ends baiting even if a snapshot
                    // was lost. Don't announce this stack on cleaves alone.
                    if (crush!=0) return WindPriority(f,Stack(f,true));
                    if (Bait(f) is { } bait) return bait;
                    if (fronts<3 && f.T<cleave+650) return WindPriority(f,Rear(f,cleave));
                    return drops==0 ? Dodge(f) : WindPriority(f,Stack(f,true));
                case Step.Finish: return Dodge(f);
                default: return null;
            }
        }
    }

    internal sealed class Titan : IMechanic
    {
        const uint Boss = 0x2217, Boulder = 0x2218, Prison = 0x2219, Sludge = 0x1EA988;
        const long Never = -60000;
        long wall = Never, jump = Never, geo = Never, landed = Never, push = Never, pushed = Never;
        int shrinks;
        bool jumping, woken, atCrush;
        Vector2? wallMark, impact, crushMark;
        Vector2 axis, across;
        float Radius => shrinks switch { 0 => 19.35f, 1 => 15.55f, _ => 11.6f };
        Vector2 Local(float along, float lateral = 0) => Centre + along * axis + lateral * across;

        // Five of six sockets are occupied at Upheaval. Keep the measured centres,
        // including untargetable boulders, until the entire first volley resolves.
        readonly Vector2[] rocks = new Vector2[6];
        readonly uint[] rockSources = new uint[6];
        int observed, buried, exploded, side;
        bool badLayout, sixthBuried;
        Vector2? takeoff, lastRock, recovery;
        long burstDue;
        float landingDistance;
        long throwAt = Never, locked = Never, firstHit = Never, secondHit = Never;
        readonly uint[] marks = new uint[4];
        int marked, gaolOrder = -1;
        const int Recheck = -2;
        int vacancy = -1;
        uint replaced;
        Vector2? gaolDodge;
        enum GaolLeg { Unknown, EscapeBury, FirstBait, FirstDodge, SecondBait, SecondDodge, Stage, Leave, Stack, Round, Turn }
        GaolLeg gaolLeg;
        int dodgePlace;
        enum MoveLeg { Helpers, Weight, Healer, Prison, Cleave, Regroup, Tumults }
        (MoveLeg Leg, uint Target) lastMove;
        (long Wave, bool Return, uint Target) lastSlide;
        readonly record struct Sign(ulong Target, long Time);
        (Sign One, Sign Two, Sign Three)? oldSigns;
        readonly List<Vector2> prisons = new(3);
        long sludgeUntil = Never;
        uint healer, shortId;
        long single = Never, impactDue = Never;
        Vector2? shortPos;
        bool shortDone;

        long slide = Never, echo = Never;
        bool awakened, haveFan, firstResolved, echoResolved;
        Vector2 origin, direction, left, right, bisectLeft, bisectRight;
        int gaolSlide;
        long weight = Never, tremor = Never, rockBuster = Never, mountainBuster = Never, regroup = Never;
        int MountainDelay => shrinks == 2 ? 4100 : 3100;
        int wave, stomps;
        bool kart, kartDone;
        long circuit = Never, firstWeight;
        Vector2? startLine, rimGoal;
        readonly HashSet<uint> bursts = new();

        void StartJump(long t)
        {
            if (jumping && t - jump < 7000) return;
            jumping = true;
            jump = t;
            geo = Never;
            impact = crushMark = null;
            atCrush = false;
            if (woken || throwAt != Never || pushed != Never) shrinks = 1;
        }

        void Landing(Vector2? p)
        {
            if (p is not Vector2 at || !Inside(at, 16) || Inside(at, 9)) return;
            impact = at;
            axis = Vector2.Normalize(at - Centre);
            across = new(-axis.Y, axis.X);
        }

        Vector2 Socket(int i) => Local(i < 2 ? -5 : i < 4 ? -11 : -12, (i % 2 == 0 ? -1 : 1) * (i is 2 or 3 ? 11 : 5));

        void Drop(Vector2 p, uint source, bool hit = false)
        {
            if (impact == null || badLayout) return;
            float x = Vector2.Dot(p - Centre, axis), y = Vector2.Dot(p - Centre, across);
            int socket = x > -8 ? 0 : MathF.Abs(y) > 8 ? 2 : 4;
            if (y > 0) socket++;
            if (!(Vector2.DistanceSquared(Socket(socket), p) <= 1.44f)) return;
            if (pushed != Never && side != 0 && socket == (side > 0 ? 5 : 4)) { lastRock = p; return; }
            if (source != 0 && rockSources[socket] != source)
            {
                // One boulder observed in two different sockets isn't evidence of five.
                if (Array.IndexOf(rockSources, source) >= 0)
                {
                    badLayout = true;
                    side = 0;
                    return;
                }
                rockSources[socket] = source;
            }
            if (hit) buried |= 1 << socket;
            if ((observed & (1 << socket)) != 0 && Vector2.DistanceSquared(rocks[socket], p) < .0025f) return;
            rocks[socket] = p;
            observed |= 1 << socket;
            side = observed switch { 31 => 1, 47 => -1, _ => 0 };
            badLayout = observed == 63;
            if (side != 0) lastRock = Local(-12, side * 5);
        }

        // Once resolved, marks[0..3] is in Titan → middle → bomb order.
        // A KO can leave a vacancy, but cannot identify the replacement.
        void CheckVacancy(Frame f)
        {
            for (int i = 0; i < 3; i++)
                if (f.KnockedOut(marks[i])) vacancy = vacancy < 0 || vacancy == i ? i : 3;
            if (vacancy >= 0) oldSigns = null;
        }

        int Link(uint id) => marks[0] == id ? 0 : marks[1] == id ? 1 : marks[2] == id ? 2 : 3;

        void Mark(uint id, Frame f)
        {
            if (id == 0 || id == replaced || marked == marks.Length) return;
            for (int i = 0; i < marked; i++) if (marks[i] == id) return;
            // Only a fresh Rock Throw on a living player can fill the one
            // vacated link. Don't slide the other two players up the chain.
            if (marked == 3 && gaolOrder >= 0 && replaced == 0 && locked == Never &&
                f.T - throwAt < (f.Practice ? 4950 : 4800) && f.Witnessed(throwAt) &&
                !f.KnockedOut(id) && f.Rank(id) >= 0)
            {
                CheckVacancy(f);
                if (vacancy is >= 0 and < 3)
                {
                    replaced = marks[vacancy];
                    marks[vacancy] = id;
                    vacancy = -1;
                    gaolOrder = Link(f.Me);
                    return;
                }
            }
            marks[marked++] = id;
        }

        // Party Attack 1–3 are slots 0–2, not encounter lock-on icons.
        // Networked player GameObjectIds equal their EntityIds (type zero).
        // Compare the full ID and the client's own per-slot timestamp so
        // reapplying a sign counts, but leaving an old sign in place doesn't.
        static unsafe (Sign One, Sign Two, Sign Three)? AttackSigns()
        {
            var controller = FFXIVClientStructs.FFXIV.Client.Game.UI.MarkingController.Instance();
            if (controller == null) return null;
            var ids = controller->Markers;
            var times = controller->MarkerTimes;
            return (new(ids[0].Id, times[0]), new(ids[1].Id, times[1]), new(ids[2].Id, times[2]));
        }

        bool Fresh(Sign sign, Sign old) => (sign.Target != old.Target || sign.Time > old.Time) &&
            (sign.Target == marks[0] || sign.Target == marks[1] || sign.Target == marks[2]);

        void ReadNumbers(Frame f)
        {
            if (oldSigns is not { } before) return;
            if (f.Practice || f.Replay || !f.C.UseGaolMarkers ||
                gaolSlide != 0 || f.T >= throwAt + 2180)
            {
                oldSigns = null;
                return;
            }
            if (AttackSigns() is not { } now ||
                !Fresh(now.One, before.One) || !Fresh(now.Two, before.Two) || !Fresh(now.Three, before.Three) ||
                now.One.Target == now.Two.Target || now.One.Target == now.Three.Target || now.Two.Target == now.Three.Target) return;
            marks[0] = (uint)now.One.Target;
            marks[1] = (uint)now.Two.Target;
            marks[2] = (uint)now.Three.Target;
            gaolOrder = Link(f.Me);
            oldSigns = null;
        }

        void RememberPrison(Vector2 p, long t)
        {
            sludgeUntil = t + 18300;
            for (int i = 0; i < prisons.Count; i++)
                if (Vector2.DistanceSquared(p, prisons[i]) < 4) { prisons[i] = p; return; }
            prisons.Add(p);
        }

        void ExpectBusters(long first)
        {
            rockBuster = first;
            mountainBuster = first + MountainDelay;
        }

        void StartKart(long t, long bait = 0)
        {
            if (kart || kartDone) return;
            kart = true;
            circuit = t;
            firstWeight = bait;
            weight = Never;
            wave = 0;
        }

        public void Event(in Signal e, Frame f)
        {
            long t = e.T;
            var pos = e.Pos ?? f.At(e.Source);
            if (!woken && e.Base == Boss && f.Status(e.Source, 1529) > 0) woken = true;
            if (e.Kind == Kind.Timeline && e.Id == 7737 && e.Base == Boss) StartJump(t);
            if (e.Kind == Kind.Gain && e.Id == 1529 && e.Base == Boss) woken = true;
            if (e.Kind == Kind.Gain && e.Id == 292 && shrinks < 2 && t - throwAt < 7500)
            {
                if (locked == Never) locked = t;
                if (f.At(e.Source) is Vector2 prison) RememberPrison(prison, t);
            }
            if (e.Kind == Kind.Lose && e.Id == 292 && e.Source == healer) shortDone = true;
            if (e.Kind == Kind.Despawn && e.Id == Prison && e.Source == shortId) shortDone = true;
            if (e.Kind == Kind.Spawn && e.Id == Prison && pos is Vector2 jail)
            {
                if (shrinks == 2)
                {
                    shortId = e.Source;
                    shortPos = jail;
                    if (single == Never) single = t;
                }
                else if (t - throwAt < 10000) RememberPrison(jail, t);
            }
            if (e.Kind == Kind.Spawn && e.Id == Sludge && t - throwAt < 16000 && pos is Vector2 sludge) RememberPrison(sludge, t);
            if (e.Kind == Kind.Spawn && e.Id == Boulder && shrinks == 1 && pos is Vector2 bomb) Drop(bomb, e.Source);
            if (e.Kind == Kind.Cast)
            {
                switch (e.Id)
                {
                    case 11517:
                        if (wall == Never) wall = t;
                        break;
                    case 11110:
                        StartJump(t);
                        if (geo == Never) geo = t;
                        Landing(pos);
                        break;
                    case 11111:
                        shrinks = 1;
                        jumping = false;
                        Landing(pos);
                        if (push == Never) push = t;
                        break;
                    case 11114 when shrinks == 1:
                        if (pushed == Never || t - pushed < 3000)
                        {
                            if (burstDue == 0 || t + 3500 < burstDue) burstDue = t + 3500;
                            if (pos is Vector2 rock) Drop(rock, e.Source);
                        }
                        break;
                    case 11108 when !kart: regroup = t; break;
                    case 11109:
                        if (t - weight > 1000)
                        {
                            wave = t - weight > 5000 ? 1 : wave + 1;
                            weight = t;
                            rimGoal = null;
                        }
                        break;
                    case 11119:
                    case 11121:
                        if (t - slide > 1000)
                        {
                            slide = t;
                            echo = Never;
                            rimGoal = null;
                            awakened = e.Id == 11121;
                            if (awakened) woken = true;
                            firstResolved = echoResolved = haveFan = false;
                            gaolSlide = awakened || t - throwAt >= 9500 ? 0
                                : locked == Never && firstHit == Never && t - throwAt < 4000 ? 1 : 2;
                        }
                        if (pos is Vector2 p && e.Rotation is float r)
                        {
                            origin = p;
                            direction = Forward(r);
                            left = Rotate(direction, MathF.PI / 4);
                            right = Rotate(direction, -MathF.PI / 4);
                            bisectLeft = Rotate(direction, MathF.PI / 8);
                            bisectRight = Rotate(direction, -MathF.PI / 8);
                            haveFan = true;
                        }
                        break;
                    case 11298:
                        if (t - echo > 1000)
                        {
                            echo = t;
                            echoResolved = false;
                            if (t - slide > 3500) haveFan = false;
                        }
                        // Return casts can precede the boss and helper snapshots.
                        if (kart || !awakened) firstResolved = true;
                        break;
                    case 11448:
                        shrinks = 2;
                        shortId = e.Source;
                        shortPos = pos ?? shortPos;
                        if (single == Never) single = t;
                        if (impactDue == Never) impactDue = t + 7000;
                        break;
                }
            }
            if (e.Kind != Kind.Hit) return;
            switch (e.Id)
            {
                case 11517: wall = Never; break;
                case 11110:
                    if (t - landed < 1000) break;
                    if (!jumping) StartJump(t);
                    Landing(pos);
                    jumping = false;
                    shrinks = Math.Min(2, shrinks + 1);
                    landed = t;
                    break;
                case 11152 when shrinks == 0 && mountainBuster == Never: ExpectBusters(t + 8100); break;
                case 11106:
                    if (rockBuster == Never && t < mountainBuster) break;
                    rockBuster = Never;
                    mountainBuster = t + MountainDelay;
                    if (kart) { kart = false; kartDone = true; }
                    break;
                case 11107:
                    rockBuster = mountainBuster = Never;
                    regroup = t;
                    if (shrinks == 2) StartKart(t, t + 4200);
                    break;
                case 11112 when shrinks == 2: StartKart(t); break;
                case 11111:
                    if (pushed != Never) break;
                    Landing(pos);
                    shrinks = 1;
                    pushed = t;
                    if (impact is Vector2 titan)
                    {
                        float distance = Vector2.Distance(f.Here, titan);
                        if (distance is >= 1 and <= 8) landingDistance = distance + 24;
                    }
                    break;
                case 11113 when shrinks == 1 && pos is Vector2 rock:
                    Drop(rock, e.Source, hit: true);
                    if (pushed != Never && rock == lastRock) sixthBuried = true;
                    break;
                case 11114:
                    if (kart && bursts.Add(e.Source) && bursts.Count >= 4)
                    {
                        kart = false;
                        kartDone = true;
                        ExpectBusters(t + 4200);
                    }
                    else if (shrinks == 1 && t - pushed < 4000)
                    {
                        if (side == 0 && pos is Vector2 missed) Drop(missed, e.Source);
                        // The boulder can already have despawned on its hit packet.
                        int match = -1;
                        for (int i = 0; i < rocks.Length; i++)
                        {
                            if ((observed & (1 << i)) == 0) continue;
                            if (pos is Vector2 at ? Vector2.DistanceSquared(rocks[i], at) >= 1 :
                                e.Source == 0 || rockSources[i] != e.Source) continue;
                            if (match >= 0) { match = -1; break; }
                            match = i;
                        }
                        if (match >= 0) exploded |= 1 << match;
                    }
                    break;
                case 11115:
                case 11116:
                    if (shrinks == 2 || woken)
                    {
                        shrinks = 2;
                        if (single == Never) single = t;
                        healer = e.Target;
                    }
                    else
                    {
                        if (throwAt == Never)
                        {
                            throwAt = t;
                            if (!f.Practice && !f.Replay && f.C.UseGaolMarkers) oldSigns = AttackSigns();
                        }
                        if (e.Targets is not { Length: > 0 } || f.Seat(e.Target) >= 0) Mark(e.Target, f);
                        if (e.Targets != null) foreach (var id in e.Targets) Mark(id, f);
                        // Save the fallback before any KO. Signs can still arrive
                        // while the first Bursts prevent us from starting the walk.
                        Order(f);
                    }
                    break;
                case 11119:
                case 11121:
                    if (t - slide > 3300 || firstResolved) break;
                    firstResolved = true;
                    if (gaolSlide == 1) firstHit = t;
                    if (gaolSlide == 2) secondHit = t;
                    break;
                case 11298: echoResolved = true; break;
                case 11118 when pos is Vector2 jailPos: RememberPrison(jailPos, t); break;
                case 11448: shortDone = true; break;
                case 11288:
                    if (t - tremor < 500) break;
                    stomps = t - tremor > 3000 ? 1 : stomps + 1;
                    tremor = t;
                    if (shrinks == 2 && !kartDone && stomps == 6) ExpectBusters(t + 2200);
                    break;
            }
        }

        bool First(Frame f) => !firstResolved && f.T - slide < 2800;
        bool Echo(Frame f) => !echoResolved && (f.T - echo < 2500 || awakened && firstResolved && f.T - slide < 4600);
        static bool Line(Vector2 delta, Vector2 dir, float back) => Vector2.Dot(delta, dir) >= -back - .32f &&
            MathF.Abs(delta.X * dir.Y - delta.Y * dir.X) <= 3.32f;

        bool InFan(Vector2 p, bool second)
        {
            if (!haveFan) return false;
            Vector2 d = p - origin;
            if (second)
            {
                Vector2 c = new(-direction.Y, direction.X);
                return Line(d, bisectLeft, .5f) || Line(d, bisectRight, .5f) || Line(d, c, .5f) || Line(d, -c, .5f) || Line(d, -direction, .5f);
            }
            return Line(d, direction, 4.55f) || Line(d, left, .5f) || Line(d, right, .5f) || Line(d, -left, .5f) || Line(d, -right, .5f);
        }

        bool Clear(Frame f, Vector2 p, long after = 0, long firstUntil = 0)
        {
            if (!Inside(p, Radius) || kart && Inside(p, 10.9f)) return false;
            // A long rim walk may still be on the first leg at impact. Give
            // the final mark the same clearance as the timed walk itself.
            float margin = kart ? .45f : .32f;
            if (firstUntil > 0 ? !f.Floor.SafeAt(p, firstUntil, margin) || First(f) && InFan(p, false) :
                after > 0 ? !f.Floor.SafeAfter(p, after, margin) :
                !f.Floor.Safe(p, margin) || First(f) && InFan(p, false) || Echo(f) && InFan(p, true)) return false;
            if (f.T < sludgeUntil)
                foreach (var jail in prisons)
                {
                    float d = Vector2.Distance(f.Here, jail);
                    if (Vector2.DistanceSquared(p, jail) < 41 || Segment(jail, f.Here, p) < MathF.Min(6.2f, d) - .08f) return false;
                }
            if (lastRock is Vector2 rock && f.T - throwAt < 8500 && Vector2.DistanceSquared(p, rock) < (locked == Never ? 22 : 44)) return false;
            return true;
        }

        // Walk to the mark, not a new projection onto its edge each frame.
        // Search only when the mark itself is covered (including a dodge from here).
        Cue Move(Frame f, MoveLeg leg, string text, Vector2 goal, float reach, long due = 0, float search = 9, uint target = 0)
        {
            if (Vector2.DistanceSquared(f.Here, goal) <= reach * reach && Clear(f, f.Here))
                return new(text, f.Here, Due: due, Rapid: true);
            Cue Walk(Vector2 p)
            {
                lastMove = (leg, target);
                return new(text, p, Due: due, KeepMoving: true, Rapid: true) { Walk = WalkId.TitanMove };
            }
            bool Open(Vector2 p) => Clear(f, p) && f.Floor.TravelClear(f.Here, p, f.T, escaping: true);
            bool open = Open(goal);
            if (lastMove == (leg, target) && f.Retain(WalkId.TitanMove, out var prior) && f.Previous?.Due == due &&
                Vector2.DistanceSquared(prior, goal) <= (open ? reach * reach : search * search) &&
                Open(prior))
                return Walk(prior);
            if (open) return Walk(goal);

            for (float radius = .5f; radius <= search; radius += .5f)
            {
                int n = 8 + (int)(radius * 6);
                Vector2 step = Rotate(Vector2.UnitX, 2 * MathF.PI / n), v = new(radius, 0);
                for (int i = 0; i < n; i++)
                {
                    Vector2 p = goal + v;
                    if (Open(p)) return Walk(p);
                    v = new(v.X * step.X - v.Y * step.Y, v.Y * step.X + v.X * step.Y);
                }
            }
            return new("CHECK safe path · " + text);
        }

        Cue Crush(Frame f)
        {
            long due = geo == Never ? jump + 5100 : geo + 3000;
            if (impact == null && f.Find(Boss) is Actor titan)
            {
                if (geo != Never) Landing(titan.Pos);
                else if (f.T - jump >= 350 && Inside(titan.Pos, 10))
                {
                    // The jump tell is a ray from Titan, not necessarily from mid.
                    Vector2 v = Forward(titan.Rotation), d = titan.Pos - Centre;
                    float along = Vector2.Dot(d, v);
                    Vector2 predicted = titan.Pos + v * (MathF.Sqrt(196 - d.LengthSquared() + along * along) - along);
                    if (MathF.Min(MathF.Abs(predicted.X - Centre.X), MathF.Abs(predicted.Y - Centre.Y)) < 1.25f) Landing(predicted);
                }
            }
            if (impact is not Vector2 point || f.T > due + 500) return new("CHECK Geocrush · opposite Titan's jump");
            const string text = "Geocrush · opposite jump, inside new ring";
            float limit = shrinks == 0 ? 15.55f : 11.6f;
            bool ClearEdge(Vector2 p) => Inside(p, limit) && Vector2.DistanceSquared(p, point) >= 24.8f * 24.8f &&
                f.Floor.Safe(p, .45f);
            // Leave a little room to settle at the lip, without ever relaxing
            // the actual shrink or falloff check on an already accepted HOLD.
            atCrush = ClearEdge(f.Here) && (atCrush || Inside(f.Here, limit - .1f));
            if (atCrush) return new(text, f.Here, Due: due, Rapid: true) { Precise = true };

            // A cast can refine the tell. Keep the original opposite mark if it
            // still works; only a real conflict warrants a different destination.
            bool ApproachClear(Vector2 p) => f.Floor.TravelWindow(f.Here, p, f.T, f.T + Field.Reaction);
            Vector2? blocked = null;
            if (crushMark is Vector2 kept && ClearEdge(kept))
            {
                if (ApproachClear(kept)) return new(text, kept, Due: due, KeepMoving: true, Rapid: true) { Precise = true };
                blocked = kept;
            }
            float reach = Math.Clamp(24.95f - Vector2.Distance(point, Centre), shrinks == 0 ? 13.5f : 11.25f, limit - .1f);
            var ray = -axis * reach;
            for (int i = 0; i <= 18; i++)
            {
                int step = (i & 1) == 0 ? -i / 2 : (i + 1) / 2;
                var p = Centre + Rotate(ray, step * MathF.PI / 36);
                if (!ClearEdge(p)) continue;
                if (!ApproachClear(p)) { blocked ??= p; continue; }
                crushMark = p;
                return new(text, p, Due: due, KeepMoving: true, Rapid: true) { Precise = true };
            }
            crushMark = blocked;
            return blocked is Vector2 edge
                ? new("CHECK path · opposite jump", edge, Due: due) { Precise = true, MarkerOnly = true, ActionRequired = true }
                : new("CHECK far edge · dodge Weight", Due: due);
        }

        float LandingMargin(Frame f, Vector2 from, out Vector2 to)
        {
            to = default;
            if (impact is not Vector2 titan || Vector2.DistanceSquared(from, titan) < 1 ||
                !Inside(from, Radius) || !f.Floor.Safe(from, .45f)) return -1;
            to = from + Vector2.Normalize(from - titan) * 24;
            float margin = 16 - Vector2.Distance(to, Centre);
            for (int i = 0; i < rocks.Length; i++)
                if ((observed & (1 << i)) != 0) margin = MathF.Min(margin, Vector2.Distance(to, rocks[i]) - 6.3f);
            return margin >= .45f && f.Floor.Safe(to, .45f) ? margin : -1;
        }

        bool BuryClear(Vector2 from, Vector2 to)
        {
            for (int i = 0; i < rocks.Length; i++)
            {
                int bit = 1 << i;
                bool known = (observed & bit) != 0;
                if ((buried & bit) != 0 || side != 0 && !known) continue;
                if (Segment(known ? rocks[i] : Socket(i), from, to) < 4.75f) return false;
            }
            return true;
        }

        Cue Approach(Frame f, Vector2 to, long due)
        {
            Cue move = side == 0
                ? new("Under Titan · watch for gap", to, Due: due, KeepMoving: true)
                : new("Upheaval · aim inside Titan", to, Due: due, Arrival: .06f, KeepMoving: true, Rapid: true) { Precise = true };
            long bury = landed != Never ? landed + 5300 : push + 1000;
            bool pending = f.T <= bury + 400;
            bool direct = f.Floor.TravelClear(f.Here, to, f.T);
            if (direct)
            {
                if (!pending) return move;
                // Bury has no bar. Only offer cast time if the whole interval
                // of positions at its snapshot is clear of the sockets.
                var ahead = f.WalkAt(f.Here, to, bury + 400);
                long last = Math.Max(f.T + Field.Reaction, f.StartBy(Vector2.Distance(f.Here, to), due));
                if (BuryClear(f.WalkAt(f.Here, to, bury, depart: last), ahead)) return move;
                direct = BuryClear(f.WalkAt(f.Here, to, bury), ahead);
            }
            if (pending)
            {
                // Turn into the centre lane before Bury, not toward a shorter launch.
                for (int x = -5; x >= -13; x -= 2)
                {
                    var via = Local(x);
                    if (BuryClear(f.WalkAt(f.Here, to, bury, via, depart: f.T + Field.Reaction), via) &&
                        BuryClear(via, f.WalkAt(f.Here, to, bury + 400, via)) &&
                        f.Floor.TravelWindow(f.Here, to, f.T, f.T + Field.Reaction, via))
                        return move.Via(via) with { Immediate = true };
                }
            }
            if (direct) return move with { Immediate = true };
            return new("CHECK path under Titan", to, Due: due) { Precise = side != 0, MarkerOnly = true, ActionRequired = true };
        }

        Cue Knockback(Frame f)
        {
            if (impact is not Vector2 titan) return new("CHECK Upheaval · inside Titan toward gap");
            long due = push == Never ? landed + 8300 : push + 4000;
            if (f.T > due + 350 || badLayout) return new("CHECK Upheaval · aim between bombs");
            if (side == 0)
            {
                if (push != Never && f.T - push >= 1350) return new("CHECK bombs · offset toward gap");
                var approach = titan - 3.9f * axis;
                return Clear(f, approach) ? Approach(f, approach, due) : new("CHECK path under Titan");
            }
            // The far ring describes forced travel, never a second walk. Once
            // aligned, show the projection of the actual feet, not the ideal pad.
            Cue Project(Cue cue, Vector2 end) => f.C.Previews
                ? cue with { Later = end, After = "Knockback landing", PreviewAt = due + 1500 } : cue;
            if (LandingMargin(f, f.Here, out var landing) >= .45f)
                return Project(new("HOLD · TAKE KNOCKBACK", f.Here, Due: due, Rapid: true) { Precise = true }, landing);
            // Duplicate rock observations can refine a centre. Only replace a
            // chosen launch when the measured landing or launch is no longer safe.
            if (takeoff is not Vector2 launch || LandingMargin(f, launch, out landing) < .45f)
            {
                takeoff = null;
                float best = .45f;
                for (int i = 0; i <= 24; i++)
                {
                    var dir = Vector2.Normalize(Local(-13.5f, side * (2.5f + i * .125f)) - titan);
                    var p = titan + dir * 3.9f;
                    float score = LandingMargin(f, p, out var projected);
                    if (score > best) { best = score; takeoff = p; landing = projected; }
                }
            }
            if (takeoff is not Vector2 spot) return new("CHECK Upheaval · aim between bombs", Due: due);
            var move = Approach(f, spot, due);
            return move.MarkerOnly ? move : Project(move, landing);
        }

        bool BombClear(Frame f, Vector2 p)
        {
            if (!Inside(p, Radius) || !f.Floor.Safe(p, .45f)) return false;
            // Bury/spawn evidence still matters if a cast packet was lost.
            for (int i = 0; i < rocks.Length; i++)
                if ((observed & ~exploded & (1 << i)) != 0 && Vector2.DistanceSquared(p, rocks[i]) <= 6.75f * 6.75f)
                    return false;
            return true;
        }

        Cue Bombs(Frame f)
        {
            long due = burstDue != 0 ? burstDue : pushed + 2500;
            if (side == 0 || impact is not Vector2 titan || lastRock is not Vector2 gap)
                return new("CHECK bombs · find gap", Due: due);

            // Do not route from halfway through the forced slide. Keep the
            // launch radius but follow the actual bearing until the 24y push
            // finishes. Only observed feet can authorize a HOLD.
            Vector2 from = f.Here;
            bool sliding = f.T < pushed + 1500 && landingDistance >= 0;
            if (sliding)
            {
                var radial = from - titan;
                float distance = radial.Length();
                if (distance < 1 || landingDistance == 0 && distance < 24)
                    return new("CHECK Upheaval · watch landing", Due: due);
                if (landingDistance > 0 && distance >= landingDistance - .05f)
                {
                    landingDistance = -1; // walking back inward cannot restart the slide
                    sliding = false;
                }
                else if (landingDistance > 0) from = titan + radial * (landingDistance / distance);
            }
            if (BombClear(f, from))
                return sliding ? new("Upheaval · landing", Due: due)
                    : new("HOLD · clear of bombs", f.Here, Due: due, Rapid: true) { Precise = true };

            long depart = sliding ? pushed + 1500 : f.T;
            float walk = f.Reach(due, depart);
            bool Fits(Vector2 p) => Vector2.DistanceSquared(from, p) <= walk * walk;
            bool Open(Vector2 p)
            {
                if (!BombClear(f, p) || !f.Floor.TravelClear(from, p, depart, until: due - 1)) return false;
                if (Fits(p)) return true;
                // A late arrow is a best effort, not a safe route. Don't send
                // the player into an additional blast at the snapshot.
                var at = f.WalkAt(from, p, due, depart: depart);
                for (int i = 0; i < rocks.Length; i++)
                    if ((observed & ~exploded & (1 << i)) != 0 && Vector2.DistanceSquared(at, rocks[i]) <= 6.75f * 6.75f &&
                        Vector2.DistanceSquared(from, rocks[i]) > 6.75f * 6.75f) return false;
                return true;
            }

            if (recovery is not Vector2 to || !Open(to))
            {
                // Prefer the measured pocket, not a dodge from just one
                // boulder. The central pad also works with spawn-only data.
                var pad = Local(-13.5f, side * 3);
                var near = f.Floor.Closest(from, gap, 4.5f, 16);
                Vector2? escape = near is Vector2 p && Open(p) ? p : Open(pad) ? pad : null;
                if (escape is not Vector2 selected)
                {
                    if (recovery is not Vector2 prior || !BombClear(f, prior))
                        recovery = near is Vector2 spot && BombClear(f, spot) ? spot : BombClear(f, pad) ? pad : null;
                    return recovery is Vector2 marker
                        ? new("CHECK escape path · bombs", marker, Due: due) { Precise = true, MarkerOnly = true, ActionRequired = true }
                        : new("CHECK bombs · escape now", Due: due);
                }
                recovery = to = selected;
            }
            string text = !Fits(to) ? "LATE · try to clear bombs" : sliding ? "Escape bombs on landing" : "Escape bombs";
            return new(text, to, Due: due, KeepMoving: true, Rapid: true, Immediate: true)
                { WalkFrom = sliding ? from : null, Precise = true };
        }

        // -1: incomplete/unverifiable. 3: positively unmarked. Recheck:
        // originally unmarked, but a target died before Fetters.
        int Order(Frame f, bool commit = false)
        {
            if (marked != 3 || !f.Witnessed(throwAt) || f.Rank(f.Me) < 0) return -1;
            if (gaolOrder < 0)
            {
                Span<int> ranks = stackalloc int[3];
                for (int i = 0; i < 3; i++)
                {
                    ranks[i] = f.Rank(marks[i]);
                    if (ranks[i] < 0 || f.KnockedOut(marks[i])) return -1;
                }
                for (int i = 1; i < 3; i++)
                    for (int j = i; j > 0 && ranks[j] < ranks[j - 1]; j--)
                    {
                        (ranks[j], ranks[j - 1]) = (ranks[j - 1], ranks[j]);
                        (marks[j], marks[j - 1]) = (marks[j - 1], marks[j]);
                    }
                gaolOrder = Link(f.Me);
            }
            if (locked == Never) CheckVacancy(f);
            ReadNumbers(f);
            if (commit) oldSigns = null;
            return gaolOrder == 3 && vacancy >= 0 && locked == Never ? Recheck : gaolOrder;
        }

        Cue Assignment(Cue step, int order)
        {
            if (locked != Never || throwAt == Never) return step;
            string? badge = order switch {
                Recheck => "CHECK GAOL · TARGET DIED",
                3 => "NO GAOL",
                >= 0 and < 3 when oldSigns != null => "GAOL · WAIT FOR NUMBER",
                0 => "GAOL 1 · TITAN",
                1 => "GAOL 2 · MIDDLE",
                2 => "GAOL 3 · BOMB",
                _ => null
            };
            return step with { Badge = badge };
        }

        // The endpoint and the walk are different promises. A safe number
        // across a live line is not permission to draw a tether through it.
        bool GaolOpen(Frame f, Vector2 p, long after = 0)
        {
            if (!Inside(p, Radius) || (after > 0 ? !f.Floor.SafeAfter(p, after, .45f) :
                !f.Floor.Safe(p, .45f) || First(f) && InFan(p, false))) return false;
            if (f.T < sludgeUntil)
                foreach (var jail in prisons)
                    if (Vector2.DistanceSquared(p, jail) < 41) return false;
            return lastRock is not Vector2 rock || f.T - throwAt >= 8500 ||
                Vector2.DistanceSquared(p, rock) > (locked == Never ? 4.7f * 4.7f : 6.75f * 6.75f);
        }

        bool GaolRoute(Frame f, Vector2 to)
        {
            // Titan's facing is known before every helper packet arrives.
            // Opposite rays form a strip; allow walking out, not across it.
            if (First(f) && haveFan)
            {
                bool Crosses(Vector2 normal)
                {
                    float from = Vector2.Dot(f.Here - origin, normal), end = Vector2.Dot(to - origin, normal);
                    return from > 3.32f && end < -3.32f || from < -3.32f && end > 3.32f;
                }
                if (Crosses(left) || Crosses(right)) return false;
            }
            // The line test already distinguishes escaping from crossing.
            // A late start is not a reason to drop a verified exit.
            if (f.Floor.SlideCrossing(f.Here, to)) return false;
            if ((f.Floor.Active(11109) || f.Floor.Active(11114)) && !f.Floor.TravelClear(f.Here, to, f.T)) return false;
            if (f.T < sludgeUntil)
                foreach (var jail in prisons)
                    if (Segment(jail, f.Here, to) < MathF.Min(6.35f, Vector2.Distance(f.Here, jail)) - .08f) return false;
            // Sixth Bury has no cast and precedes Landslide by ~1.5s.
            // When its snapshot cuts the walk, the slide deadline alone is
            // not enough. The caller also suppresses casting across this rock.
            if (!sixthBuried && firstHit == Never && lastRock is Vector2 rock && Segment(rock, f.Here, to) < 4.7f)
            {
                long bury = throwAt + 2850;
                if (f.T >= bury || Vector2.DistanceSquared(rock, f.WalkAt(f.Here, to, bury)) <= 4.7f * 4.7f) return false;
            }
            return true;
        }

        void BeginLeg(GaolLeg leg, int place)
        {
            if (gaolLeg == leg && dodgePlace == place) return;
            gaolLeg = leg;
            dodgePlace = place;
            gaolDodge = null;
        }

        // The whole correction stays connected to the measured bomb and
        // planned middle. No prediction of how far we'll move before Fetters.
        bool BombLink(Vector2 p, Vector2 final) => lastRock is Vector2 rock &&
            Vector2.DistanceSquared(p, rock) <= 7.4f * 7.4f &&
            Vector2.DistanceSquared(p, Local(0, side * 1.2f)) <= 7.35f * 7.35f &&
            Segment(rock, p, final) >= 6.4f;

        Cue GaolStep(Frame f, GaolLeg leg, string text, Vector2 goal, float arrival, long due = 0, float search = 0,
            int place = -1, Vector2? link = null)
        {
            BeginLeg(leg, place);
            bool Open(Vector2 p) => GaolOpen(f, p) && (link is not Vector2 end ||
                (haveFan || MathF.Abs(Vector2.Dot(p - Centre, across)) >= 3.45f) && BombLink(p, end));
            Cue Commit(Vector2 p, bool clear)
            {
                gaolDodge = p;
                if (Vector2.DistanceSquared(f.Here, p) <= arrival * arrival && Open(f.Here))
                    return new(text, f.Here, Due: due, Rapid: true);
                if (!clear) return new("CHECK path/time", p, Due: due, Rapid: true) { MarkerOnly = true, ActionRequired = true };
                return new(text, p, Due: due, Arrival: arrival, KeepMoving: true, Rapid: true);
            }
            if (gaolDodge is Vector2 kept && Open(kept)) goal = kept;
            bool open = Open(goal);
            if (open && GaolRoute(f, goal)) return Commit(goal, true);
            if (open && (link == null || GaolOpen(f, f.Here))) return Commit(goal, false);

            // A turned fan can cover the usual staging pad. Search around
            // the numbered link, never around the other marked players.
            var centre = link ?? goal;
            Vector2? mark = open ? goal : null;
            for (float r = link == null ? .25f : 0; r <= search; r += .25f)
            {
                int n = r == 0 ? 1 : 8 + (int)(r * 12);
                Vector2 turn = Rotate(Vector2.UnitX, 2 * MathF.PI / n), delta = new(r, 0);
                for (int i = 0; i < n; i++)
                {
                    var p = centre + delta;
                    delta = new(delta.X * turn.X - delta.Y * turn.Y, delta.Y * turn.X + delta.X * turn.Y);
                    if (!Open(p)) continue;
                    mark ??= p;
                    if (GaolRoute(f, p)) return Commit(p, true);
                }
            }
            if (link != null && !GaolOpen(f, f.Here))
            {
                var escape = GaolStep(f, GaolLeg.Unknown, "CHECK Gaol 3 · dodge first", f.Here, 0, due, 9);
                if (escape.KeepMoving) return escape with { Immediate = true };
            }
            return mark is Vector2 safe ? Commit(safe, false) : new("CHECK safe path · " + text, Due: due);
        }

        Cue Gaols(Frame f, int place)
        {
            bool pending = First(f) || f.Floor.Active(11120) || f.Floor.Active(11119);
            long snap = gaolSlide != 0 ? slide + 2200 : throwAt + 4380;
            if (place < 0 || side == 0 || impact == null)
            {
                if (pending)
                {
                    const string avoid = "CHECK gaols · avoid slide";
                    return GaolOpen(f, f.Here) ? new(avoid, f.Here, Due: snap) : GaolStep(f, GaolLeg.Unknown, avoid, f.Here, 0, snap, 9);
                }
                var warning = place == Recheck
                    ? new Cue("Watch your mark", Due: throwAt + (f.Practice ? 4950 : 4800)) { ActionRequired = true }
                    : f.SlotConflict ? CheckSlot : new Cue("CHECK gaol marks / priority");
                // The measured gap predicts Bury even when the trio is incomplete.
                long bury = throwAt + 2850;
                if (f.T < bury && !sixthBuried && firstHit == Never && !badLayout && side != 0 && lastRock is Vector2 gap &&
                    Vector2.DistanceSquared(f.Here, gap) <= 4.7f * 4.7f)
                {
                    var exit = Local(-11);
                    if (!GaolRoute(f, exit)) exit = f.Here;
                    string escape = place == Recheck ? "Escape Bury" : f.SlotConflict
                        ? "Escape Bury · CHECK slot" : "Escape Bury · CHECK gaols";
                    var dodge = GaolStep(f, GaolLeg.EscapeBury, escape, exit, 0, bury, 6);
                    if (dodge.KeepMoving) return dodge;
                }
                return warning;
            }
            if (place == 3)
            {
                if (secondHit != Never) return Stack(f);
                // Stay on the opposite flank from the chain. The second bait
                // must clear both the bomb and the third prison once it forms.
                Vector2 flank = Local(-9, -7.2f * side), bait = Local(-12.7f, -2 * side);
                if (pending && gaolSlide == 2)
                    return GaolStep(f, GaolLeg.SecondDodge, "Dodge second · away from chain", flank, 1, snap, 3);
                bool second = firstHit != Never || locked != Never;
                if (pending && (!second || !GaolOpen(f, bait) || !GaolRoute(f, bait)))
                    return GaolStep(f, GaolLeg.FirstDodge, "Dodge first · off the line", flank, 1, snap, 3);
                if (f.T - throwAt > (second ? 7250 : 3000)) return new("CHECK Landslide · avoid gaols");
                return second ? GaolStep(f, GaolLeg.SecondBait, "Bait second · off the chain", bait, .38f, throwAt + 6640, 1.5f)
                    : GaolStep(f, GaolLeg.FirstBait, "Bait first through mid", Local(-11), .38f, throwAt + 2180, .5f);
            }

            string check = place switch { 0 => "CHECK Gaol 1 · Titan", 1 => "CHECK Gaol 2 · middle", _ => "CHECK Gaol 3 · bomb" };
            float along = place switch { 0 => 5.55f, 1 => 0, _ => -6.55f };
            Vector2 final = Local(along, side * 1.2f);
            if (place == 2 && lastRock is Vector2 rock)
            {
                float d = Vector2.Distance(final, rock);
                if (d < 6.6f || d > 7.4f) final = rock + Vector2.Normalize(final - rock) * 6.8f;
            }
            long due = throwAt + (f.Practice ? 4950 : 4800);
            if (f.T > due + 280 || gaolSlide == 2) return new(check);
            // Release on the boss hit as soon as the actual crossing clears.
            // A staggered helper elsewhere in the fan need not delay the lock.
            bool linked = place != 2 || BombLink(final, final);
            if (firstHit != Never && linked && GaolOpen(f, final))
            {
                if (Vector2.DistanceSquared(final, f.Here) <= .09f && GaolOpen(f, f.Here) &&
                    (place != 2 || BombLink(f.Here, f.Here)))
                    return new("Gaol set", f.Here, Due: due, Rapid: true) { Precise = true };
                bool clear = GaolRoute(f, final);
                if (clear || !pending)
                {
                    if (!clear)
                        return new("CHECK path/time", final, Due: due) { Precise = true, MarkerOnly = true, ActionRequired = true };
                    return new("Lock in now", final, Due: due, Arrival: .18f, KeepMoving: true, Rapid: true, Immediate: true)
                        { Precise = true };
                }
            }
            if (f.T >= due || firstHit != Never && !pending) return new(check);

            // Stage the bomb link toward mid so even a partial correction
            // stays outside Burst. If Titan turned, use the observed wedge
            // between the front line and its diagonal, not a compass offset.
            var beside = place == 2 ? Local(-5.6f, side * 3.5f) : Local(along, side * 3.55f);
            if (place != 2 && First(f) && haveFan && !GaolOpen(f, beside))
            {
                Vector2 normal = new(-direction.Y, direction.X);
                if (Vector2.Dot(normal, across) * side < 0) normal = -normal;
                float ahead = MathF.Max(8.5f, Vector2.Dot(beside - origin, direction));
                beside = origin + ahead * direction + 3.5f * normal;
            }
            long release = f.Floor.LatestEnd(11119, 11120, snap);
            var step = GaolStep(f, GaolLeg.Stage, "Dodge first Landslide", beside, .22f, snap,
                place == 2 ? 6 : 3, place, place == 2 && linked ? final : null);
            if (step.To is not Vector2 pad) return new(check, Due: snap);
            if (step.MarkerOnly || step.Immediate) return step;

            // A preview is not permission to cross. Only a hit releases it.
            if (!step.KeepMoving) step = step with { Due = release };
            if (!f.C.Previews || !linked) return step;
            long depart = Math.Max(f.T + 1, release);
            if (Vector2.DistanceSquared(pad, final) < 1 || !GaolOpen(f, final, depart) ||
                !f.Floor.TravelClear(pad, final, depart)) return step;
            string after = place switch { 0 => "Gaol 1 · after slide", 1 => "Gaol 2 · after slide", _ => "Gaol 3 · after slide" };
            return step with { Later = final, After = after, PreviewAt = release };
        }

        Cue Stack(Frame f)
        {
            if (prisons.Count == 0) return new("CHECK sludge · stack near Titan");
            float x = Vector2.Dot(f.Here - Centre, axis), y = Vector2.Dot(f.Here - Centre, across);
            Vector2 stack = Local(11.9f, -6.1f);
            bool direct = lastRock is not Vector2 rock || f.T - throwAt >= 8500 ||
                Segment(rock, f.Here, stack) >= MathF.Min(locked == Never ? 4.7f : 6.75f, Vector2.Distance(f.Here, rock));
            if (f.T < sludgeUntil)
                foreach (var p in prisons)
                {
                    if (Vector2.DistanceSquared(f.Here, p) >= 41)
                    {
                        if (Segment(p, f.Here, stack) < 6.35f) direct = false;
                        continue;
                    }
                    // Leave a live pool across the chain, never diagonally
                    // through it just because the final stack is clear.
                    float sign = y > Vector2.Dot(p - Centre, across) + .2f ? 1 : -1;
                    var exit = Local(x, sign * 8.5f);
                    if (!GaolOpen(f, exit) || !GaolRoute(f, exit))
                    {
                        var opposite = Local(x, -sign * 8.5f);
                        if (GaolOpen(f, opposite) && GaolRoute(f, opposite)) exit = opposite;
                    }
                    return GaolStep(f, GaolLeg.Leave, "Leave sludge · across the chain", exit, .4f, search: 2);
                }
            // The flank is a detour, not a stop. Retire it as soon as the
            // entire walk to Titan is clear, including a delayed departure.
            if (direct && GaolOpen(f, stack) && GaolRoute(f, stack) && f.Floor.TravelWindow(f.Here, stack, f.T, f.T + Field.Reaction))
                return GaolStep(f, GaolLeg.Stack, "Stack by Titan · avoid sludge", stack, 1.85f);
            const string round = "Round sludge · toward Titan", turn = "Round sludge · past Titan";
            if (gaolLeg is GaolLeg.Round or GaolLeg.Turn && gaolDodge is Vector2 kept && Vector2.DistanceSquared(kept, f.Here) > .16f &&
                GaolOpen(f, kept) && GaolRoute(f, kept))
                return GaolStep(f, gaolLeg, gaolLeg == GaolLeg.Round ? round : turn, kept, .4f);
            Vector2 flank = Local(8.5f, y > 0 ? 8.5f : -8.5f);
            if (x < 8.1f && GaolOpen(f, flank) && GaolRoute(f, flank))
                return GaolStep(f, GaolLeg.Round, round, flank, .4f);
            return GaolStep(f, GaolLeg.Turn, turn, Local(13.2f), .4f, search: 2);
        }

        Vector2? RimStack(Frame f)
        {
            // Only an established bait can set the opening mark, not a runner
            // or a pair of outliers. Never poll the group after choosing it.
            Vector2? stack = null;
            int best = 2;
            foreach (var player in f.Party)
            {
                if (player.Id == f.Me || player.Dead || !Inside(player.Pos, 12) || Inside(player.Pos, 9)) continue;
                int count = 0;
                Vector2 sum = default;
                foreach (var other in f.Party)
                {
                    if (other.Id == f.Me || other.Dead || !Inside(other.Pos, 12) || Inside(other.Pos, 9) ||
                        Vector2.DistanceSquared(player.Pos, other.Pos) >= 9) continue;
                    sum += other.Pos - Centre;
                    count++;
                }
                if (count <= best) continue;
                var pad = Centre + Vector2.Normalize(sum) * 11.25f;
                if (!Clear(f, pad)) continue;
                stack = pad;
                best = count;
            }
            return stack;
        }

        static bool RimChord(Vector2 from, Vector2 to)
        {
            // An approach from inside can head out, not cut back through mid.
            if (Inside(from, 10.75f)) return Inside(from, 1) || Vector2.Dot(from - Centre, to - from) >= 0;
            float inner = Segment(Centre, from, to);
            if (inner <= 10.75f) return false;
            if (inner >= 11) return true;
            // The four central sockets are at (±3, ±3). A chord that skims
            // one can still clear the inner rim. Allow exiting, not entering.
            for (int x = -3; x <= 3; x += 6)
                for (int y = -3; y <= 3; y += 6)
                {
                    Vector2 socket = Centre + new Vector2(x, y);
                    if (Segment(socket, from, to) < MathF.Min(6.75f, Vector2.Distance(socket, from))) return false;
                }
            return true;
        }

        Cue? Arc(Frame f, Cue direct, Vector2 from, Vector2 radial, float angle, bool second, long after = 0)
        {
            Vector2 to = direct.To!.Value;
            long depart = after > 0 ? after : f.T;
            bool fan = haveFan && (after > 0 || First(f) || Echo(f));
            Cue? urgent = null;

            bool Fits(in Cue route)
            {
                // A long clockwise arc may still be on its first chord when
                // the fan hits. Include rays not yet reported by the helpers.
                if (fan && second && after == 0 && slide + 2200 > depart && f.Floor.Active(11121) &&
                    InFan(f.WalkAt(from, to, slide + 2200, route.Bend, route.Bend2, depart), false)) return false;
                if (fan && InFan(f.WalkAt(from, to, route.Due, route.Bend, route.Bend2, depart), second)) return false;
                if (f.Floor.TravelWindow(from, to, depart, depart + Field.Reaction, route.Bend, route.Bend2)) return true;
                if (after == 0 && urgent == null && f.Floor.DangerAt(from) > 0 &&
                    f.Floor.TravelClear(from, to, depart, route.Bend, route.Bend2))
                    urgent = route with { Immediate = true };
                return false;
            }

            if (RimChord(from, to) && Fits(direct)) return direct;
            if (angle == 0) return urgent;
            Vector2 mid = Centre + Rotate(radial, angle / 2);
            var half = direct.Via(mid);
            if (RimChord(from, mid) && RimChord(mid, to) && Fits(half)) return half;
            Vector2 one = Centre + Rotate(radial, angle / 3), two = Centre + Rotate(radial, 2 * angle / 3);
            var thirds = direct.Via(one, two);
            return RimChord(from, one) && RimChord(one, two) && RimChord(two, to) && Fits(thirds) ? thirds : urgent;
        }

        Cue? JoinRim(Frame f, string label, Vector2 group)
        {
            if (Vector2.DistanceSquared(f.Here, group) <= 1.21f && Clear(f, f.Here) && f.Floor.TravelClear(f.Here, f.Here, f.T))
                return new(label, f.Here, Due: firstWeight, Rapid: true);
            if (!Clear(f, group)) return null;
            var route = new Cue(label, group, Due: firstWeight, KeepMoving: true, Rapid: true) { Walk = WalkId.TitanKart };
            var g = group - Centre;
            var v = Inside(f.Here, 1) ? g : Vector2.Normalize(f.Here - Centre) * 11.25f;
            float angle = MathF.Atan2(v.X * g.Y - v.Y * g.X, Vector2.Dot(v, g));
            return Arc(f, route, f.Here, v, angle, false);
        }

        Cue Kart(Frame f, bool sliding, bool second)
        {
            if (f.T - circuit > 22000) return new("CHECK bombs · stay at edge");
            if (wave == 0 && !sliding)
            {
                const string stack = "Stack at edge · clockwise next";
                // The first Weight is a shared bait. Establish the bearing
                // once, then keep it until a real hazard displaces it.
                if ((startLine ?? RimStack(f)) is Vector2 chosen && JoinRim(f, stack, chosen) is Cue join)
                {
                    startLine = chosen;
                    return join;
                }
                if (Inside(f.Here, 3)) return new("Stack together at edge · clockwise next", Due: firstWeight);
                // The first safe local mark is the bait, not a provisional
                // approach. Use the same checked rim walk if the ray is blocked.
                if (Rim(f, stack, f.Here, firstWeight, false, false, bait: true) is { To: Vector2 mark } bait)
                {
                    startLine = mark;
                    return bait;
                }
                return new("CHECK edge · bait Weight", Due: firstWeight);
            }
            bool run = !sliding && wave >= 2 && f.T - weight < 4000;
            string label = second ? "Dodge return · stay on rim" : sliding ? "Stop clear of slide · stay on rim" : run ? "Run clockwise · bait on rim" : "Clockwise · stack outside Weight";
            return Rim(f, label, f.Here, f.Floor.Due, second, run) ?? new("CHECK edge · dodge slide + Weight");
        }

        Cue? Rim(Frame f, string label, Vector2 from, long due, bool second, bool run, long after = 0, bool bait = false)
        {
            if (Inside(from, 1)) return null;
            long depart = after > 0 ? after : f.T;
            if (!run && Clear(f, from, after) && (after == 0 || !InFan(from, true)) &&
                f.Floor.TravelClear(from, from, depart))
                return new(label, from, Due: due, Rapid: true);
            Vector2 v = Vector2.Normalize(from - Centre) * (bait ? 11.25f : 11.32f);
            Cue? Route(Vector2 to, float angle)
            {
                if (!Clear(f, to, after) || after > 0 && InFan(to, true)) return null;
                var cue = new Cue(label, to, Due: due, KeepMoving: true, Rapid: true, Immediate: run) { Walk = WalkId.TitanKart };
                return Arc(f, cue, from, v, angle, second, after);
            }

            // Bent walks aren't Frame.Previous. Keep their endpoint while the
            // chords are safe; advance a running leg just before reaching it.
            if (after == 0 && rimGoal is Vector2 goal)
            {
                Vector2 g = goal - Centre;
                float angle = MathF.Atan2(v.X * g.Y - v.Y * g.X, Vector2.Dot(v, g));
                if (MathF.Abs(angle) <= 1.225f && (second || angle >= 0) && (!run || angle > .1f) &&
                    Route(goal, angle) is Cue kept) return kept;
            }
            // Reverse only for the Woken return, never to shorten a clockwise run.
            for (int i = run ? 16 : 0; i <= 35; i++)
                for (int sign = 1; sign >= (second ? -1 : 1); sign -= 2)
                {
                    float angle = sign * i * .035f;
                    var to = Centre + Rotate(v, angle);
                    if (Route(to, angle) is not Cue route) continue;
                    if (after == 0) rimGoal = to;
                    return route;
                }
            return null;
        }

        static float GaolReach(Frame f) => f.Ranged ? 24 : 4.35f;

        (long, bool, uint) SlideLeg(bool second, Vector2? prison) =>
            (slide, second, prison == null ? 0u : shortPos == null ? healer : shortId);

        // Dodge the active fan; a future return does not change the first stop.
        Cue? SlideStop(Frame f, string label, Vector2 from, long due, Vector2? prison, bool second,
            long after = 0, long firstUntil = 0)
        {
            if (kart) return Rim(f, label, from, due, second, false, after);
            float reach = GaolReach(f);
            long depart = after > 0 ? after : f.T;
            bool crossing = f.Floor.Active(11109) && f.Floor.Due < due;
            bool InRange(Vector2 p) => prison is not Vector2 jail || Vector2.DistanceSquared(p, jail) <= reach * reach;
            bool Safe(Vector2 p) => (after == 0 || !InFan(p, true)) && Clear(f, p, after, firstUntil) &&
                (!crossing || f.Floor.TravelClear(from, p, depart, until: due - 1));
            Cue Stop(Vector2 p) => new(label, p, Due: due, KeepMoving: p != from, Rapid: true)
                { Walk = WalkId.TitanSlide };
            if (InRange(from) && Safe(from)) return Stop(from);
            if (after == 0 && lastSlide == SlideLeg(second, prison) && f.Retain(WalkId.TitanSlide, out var prior) &&
                Safe(prior)) return Stop(prior);
            Vector2? escape = null;
            for (float r = 0; r <= 13.25f; r += .25f)
            {
                int n = Math.Max(1, (int)(r * 16));
                Vector2 step = Rotate(Vector2.UnitX, 2 * MathF.PI / n), offset = new(r, 0);
                for (int i = 0; i < n; i++)
                {
                    var p = from + offset;
                    offset = new(offset.X * step.X - offset.Y * step.Y, offset.Y * step.X + offset.X * step.Y);
                    bool outside = !InRange(p);
                    if (outside && escape != null || !Safe(p)) continue;
                    if (!outside) return Stop(p);
                    escape = p;
                }
            }
            return escape is Vector2 pad ? Stop(pad) : null;
        }

        Cue Slide(Frame f, bool second, Vector2? prison)
        {
            if (!haveFan && !f.Floor.Active(11298)) return new("CHECK Landslide · watch lines");
            string label = kart ? second ? "Dodge return · stay on rim" : "Stop clear of slide · stay on rim"
                : prison != null ? second ? "Dodge return · break healer gaol" : "Dodge Landslide · break healer gaol"
                : second ? "Dodge return" : "Dodge Landslide";
            long returnDue = echo != Never ? echo + 2000 : slide + 4200;
            long due = second ? returnDue : slide + 2200;
            var step = SlideStop(f, label, f.Here, due, prison, second);
            // Even a clear return endpoint can cut a diagonal at the first
            // snapshot. Helpers retire independently of the boss effect.
            long pending = second && awakened && !kart ? f.Floor.LatestEnd(11121, 11120, 0) : 0;
            if (pending > 0 && (step?.To is not Vector2 goal ||
                !f.Floor.TravelClear(f.Here, goal, f.T, until: pending)))
            {
                second = false;
                label = prison != null ? "Dodge Landslide · break healer gaol" : "Dodge Landslide";
                due = First(f) && slide + 2200 > f.T ? slide + 2200 : pending;
                step = SlideStop(f, label, f.Here, due, prison, false, firstUntil: pending);
            }
            long danger = f.Floor.DangerAt(f.Here);
            if (step is not { To: Vector2 pad } first)
                return kart && danger > 0 && danger < due && f.Floor.Active(11109)
                    ? new("CHECK rim · leave Weight now", Due: danger) : new("CHECK Landslide · watch lines");
            // The landing can be beyond Weight's snapshot; leaving Weight
            // cannot. Keep that earlier deadline on single and shared routes.
            if (danger > 0 && danger < due) first = first with { Due = danger };
            lastSlide = SlideLeg(second, prison);
            if (first.KeepMoving && danger > 0 && danger <= f.T + Field.Reaction) first = first with { Immediate = true };
            if (!f.C.Previews || !awakened || second || !InFan(pad, true)) return first;
            long release = f.Floor.LatestEnd(11121, 11120, due);
            var next = SlideStop(f, label, pad, returnDue, prison, true, after: release);
            return next is { To: Vector2 back } ? first with { Later = back, After = "After first line", PreviewAt = release } : first;
        }

        public Cue? Read(Frame f)
        {
            long t = f.T;
            if (t - wall < 3600)
            {
                const string text = "Geocrush · hug wall";
                long due = wall + 3000;
                bool Safe(Vector2 p) => !Inside(p, 19.02f) && Inside(p) && f.Floor.Safe(p, .35f);
                if (Safe(f.Here))
                {
                    wallMark ??= f.Here;
                    return new(text, f.Here, Due: due, Rapid: true) { Precise = true };
                }
                if (wallMark is Vector2 prior && Safe(prior) && f.Floor.TravelClear(f.Here, prior, t))
                    return new(text, prior, Due: due, KeepMoving: true, Rapid: true) { Precise = true };
                Vector2 radial = Inside(f.Here, .1f) ? -Vector2.UnitY : Vector2.Normalize(f.Here - Centre);
                Vector2 edge = Centre + 19.18f * radial;
                if (!Safe(edge) || !f.Floor.TravelClear(f.Here, edge, t)) return new("CHECK safe wall · Geocrush");
                wallMark = edge;
                return new(text, edge, Due: due, KeepMoving: true, Rapid: true) { Precise = true };
            }
            if (jumping && t - jump < 7500) return Crush(f);
            if (shrinks == 1 && side == 0 && !badLayout && impact != null && (pushed == Never || t - pushed < 3000))
                foreach (var actor in f.Actors) if (actor.Base == Boulder && !actor.Dead) Drop(actor.Pos, actor.Id);
            if (shrinks == 1 && pushed == Never && (t - landed < 10100 || t - push < 5100)) return Knockback(f);
            if (shrinks == 1 && (t - pushed < 4500 || t - throwAt < 10100 && secondHit == Never) &&
                (observed != exploded || side == 0 || t - pushed < 4500 && f.Floor.Active(11114)))
            {
                int selection = Order(f);
                if (t - pushed <= 3000 || t - pushed < 4500 && f.Floor.Active(11114))
                    return Assignment(Bombs(f), selection);
                // A missing hit cannot authorize a bait or a numbered link.
                // Still dodge the actual Landslide, without inventing a role.
                if (First(f) || f.Floor.Active(11120)) return Assignment(Gaols(f, -1), selection);
                return Assignment(new("CHECK Burst · avoid bombs"), selection);
            }
            if (t - throwAt < 10100 && secondHit == Never)
            {
                int order = Order(f, commit: true);
                if (locked == Never || order is 3 or -1)
                {
                    var step = Assignment(Gaols(f, order), order);
                    // The empty socket gets a no-cast Bury before the first
                    // fan. Its spawn is too late to budget a cast at the gap.
                    if (step.KeepMoving && !sixthBuried && firstHit == Never && lastRock is Vector2 rock &&
                        step.To is Vector2 to && Segment(rock, f.Here, to) < 4.7f)
                        return step with { Immediate = true };
                    return step;
                }
            }
            bool shortLive = !shortDone && t - single < 14800 && (impactDue == Never || t <= impactDue + 200);
            if (shortLive && f.Find(Prison) is Actor jail) { shortPos = jail.Pos; shortId = jail.Id; }
            var prison = shortLive ? shortPos ?? f.At(healer) : null;
            if (First(f) || Echo(f)) return Slide(f, Echo(f), prison);
            if (f.Floor.Active(11120) || f.Floor.Active(11298))
                return kart ? Kart(f, true, f.Floor.Active(11298)) : Move(f, MoveLeg.Helpers, "CHECK remaining slide lines", f.Here, 0, f.Floor.Due);
            if (kart) return Kart(f, false, false);
            if (f.Floor.Active(11109)) return Move(f, MoveLeg.Weight, "Dodge Weight · stay together", f.Here, 0, f.Floor.Due, 12);
            if (shortLive)
            {
                if (prison is not Vector2 p) return new("CHECK healer gaol · break it");
                return Move(f, shortPos == null ? MoveLeg.Healer : MoveLeg.Prison,
                    shortPos == null ? "Healer gaol · get in range" : "Break healer gaol", p, GaolReach(f),
                    impactDue != Never ? impactDue : single + 14000, GaolReach(f), shortPos == null ? healer : shortId);
            }
            if (shrinks == 2 && t - landed < 3900 && single == Never) return new("Find marked healer · break gaol");
            if (shrinks == 1 && t - throwAt < 24600 && (locked != Never || secondHit != Never || prisons.Count > 0)) return Stack(f);
            if (f.Find(Boss) is { Targetable: true } titan)
            {
                // Keep warning through a late or missing hit, but never lend
                // the caster the interval to Mountain Buster before Rock hits.
                bool dodging = t <= mountainBuster + 400;
                long cleave = rockBuster != Never ? rockBuster : mountainBuster;
                if (dodging || t - regroup < 2500)
                {
                    Vector2 facing = Forward(titan.Rotation);
                    if (dodging && Vector2.Dot(f.Here - titan.Pos, facing) < -1 && Clear(f, f.Here)) return null;
                    var move = Move(f, dodging ? MoveLeg.Cleave : MoveLeg.Regroup,
                        dodging ? "Move behind Titan" : "Stack behind Titan · bait Weight",
                        titan.Pos - facing * 5.3f, 2.1f, dodging ? cleave : 0, target: titan.Id);
                    if (dodging && move.To is Vector2 point && Vector2.Dot(point - titan.Pos, facing) > 0)
                        return new("CHECK Titan's flank · avoid cleaves");
                    return move;
                }
                if (t - tremor < 2200) return Move(f, MoveLeg.Tumults, "Stack for Tumults", titan.Pos, 7, target: titan.Id);
            }
            return null;
        }
    }

    internal sealed class Predation : IMechanic
    {
        enum Step { First, Rune, In, Baits, Plumes, Out, Slides, Split }
        Step step;
        long since, warpAt, firstDue, runeDue, cyclone, finish, rainDue, baitDue, waveAt, plumeDue;
        long titanDue, ultimaDue, secondDue, firstRain, secondRain, homingUntil, viscousUntil;
        uint viscous, homing;
        int wave;
        bool firstHit, badBaits, targetedBait, titanHit, ultimaHit, homingHit;
        HashSet<(uint Id,uint Source)>? firstSlides;
        HashSet<(uint Source, long Start)>? inferredBaits;
        readonly record struct Pose(Vector2 P, float? Angle);
        readonly Pose?[] warp = new Pose?[4];
        readonly uint[] warpId = new uint[4];
        Vector2? first, rune, runeStop, dodge, blockedStack, stackTurn;
        Vector2 alternateStack;
        readonly record struct Fan(Vector2 P, Vector2 Axis);
        Fan? titan, ultima;

        void Advance(Step next, long t)
        {
            if (step >= next) return;
            step = next;
            since = t;
        }

        // Only the Ifrit that actually warped participates; three old clones can still be present.
        static int Boss(uint id) => id switch { 8722 => 0, 8730 => 1, 8727 => 2, 8734 => 3, _ => -1 };
        static bool Placed(int i, Vector2 p)
        {
            var d = Vector2.Abs(p - Centre);
            var a = MathF.Min(d.X,d.Y);
            var b = MathF.Max(d.X,d.Y);
            return i switch
            {
                0 => a >= 1.5f && b <= 5,
                1 => a >= 12 && b <= 15.5f,
                2 => a >= 1 && a <= 5 && b >= 15 && b <= 21,
                _ => a >= 10 && b <= 15
            };
        }

        void Observe(int i, in Signal e)
        {
            if (i < 0) return;
            if (e.Source != 0) warpId[i] = e.Source;
            if (e.Pos is not { } p || !Placed(i,p))
            {
                if (e.Kind == Kind.Timeline) { warp[i] = null; first = null; }
                return;
            }
            warp[i] = new(p,e.Rotation);
            if (first is { } old && step == Step.First && !FirstSafe(old)) first = null;
        }

        bool Positions(Frame f)
        {
            if (warpAt == 0 && f.Age < 9000) return false;
            for (var i = 0; i < 4; ++i)
            {
                if (warp[i] != null) continue;
                Pose? match = null;
                foreach (var actor in f.Actors)
                {
                    if (actor.Dead || Boss(actor.Base) != i || !Placed(i,actor.Pos) ||
                        warpId[i] != 0 && warpId[i] != actor.Id) continue;
                    if (match != null) return false;
                    match = new(actor.Pos,actor.Rotation);
                }
                if (match == null) return false;
                warp[i] = match;
            }
            return true;
        }

        // Work in the forward/right basis of the cast. The five first rays are a
        // forward ray and both diagonals; the return has a rear ray and two flanks.
        static Vector2 Basis(Vector2 v, Vector2 axis) => new(Vector2.Dot(v,axis), v.X*axis.Y-v.Y*axis.X);
        static bool ClearFan(Vector2 local, bool second)
        {
            float along = local.X, side = MathF.Abs(local.Y);
            if (!second) return (along < -5 || side > 3.5f) && MathF.Abs(MathF.Abs(along)-side) > 4.95f;
            // Allow for both 22.5 degree retail rays and the 22 degree drill rays.
            return MathF.Abs(along) > 3.5f && (along < 0 ? side > 3.5f :
                MathF.Abs(along*.3826834f-side*.9238795f) > 3.5f && MathF.Abs(along*.3746066f-side*.9271839f) > 3.5f);
        }
        static Vector2 Axis(Pose pose, bool cardinal)
        {
            var inward = Centre-pose.P;
            var fixedAxis = cardinal ? (MathF.Abs(inward.X) > MathF.Abs(inward.Y) ?
                new Vector2(MathF.Sign(inward.X),0) : new Vector2(0,MathF.Sign(inward.Y))) : Vector2.Normalize(inward);
            // A warp can precede the facing update. Titan is offset, not aimed at center.
            return pose.Angle is { } a && Vector2.Dot(Forward(a),fixedAxis) > .998f ? Forward(a) : fixedAxis;
        }
        bool FirstSafe(Vector2 p)
        {
            var i = warp[1]!.Value;
            var t = warp[2]!.Value;
            return Inside(p,19.05f) && Vector2.Distance(p,warp[0]!.Value.P) > 9.2f &&
                MathF.Abs(Basis(p-i.P,Axis(i,false)).Y) > 9.5f && ClearFan(Basis(p-t.P,Axis(t,true)),false);
        }
        bool RuneSafe(Vector2 p)
        {
            var d = Vector2.Abs(p-Centre);
            var t = warp[2]!.Value;
            return Inside(p,19.05f) && MathF.Min(d.X,d.Y) > 5.45f &&
                Vector2.Distance(p,warp[0]!.Value.P) > 20.5f && Vector2.Distance(p,warp[3]!.Value.P) > 14.5f &&
                ClearFan(Basis(p-t.P,Axis(t,true)),true);
        }

        void Plan(Frame f)
        {
            var g = Centre-warp[0]!.Value.P;
            rune = runeStop = null;
            // The four bosses fix the cardinal and fourth rune. Prefer a
            // common stop when available; neither Sprint nor our approach
            // changes which rune belongs to this pattern.
            Vector2? fallback = null;
            for (var side = 0; side < 2; ++side)
            {
                var normal = side == 0 ? new Vector2(MathF.Sign(g.X),0) : new Vector2(0,MathF.Sign(g.Y));
                if (Vector2.Dot(warp[2]!.Value.P-Centre,normal) > 10) continue;
                for (int sign = -1; sign <= 1; sign += 2)
                {
                    var tangent = new Vector2(normal.Y,-normal.X)*sign;
                    var b = Centre+17.8f*normal+6*tangent;
                    bool next = RuneSafe(b);
                    for (int k = 0; k <= 60; ++k)
                    {
                        float x = 6-k*.2f;
                        // A small inset on the first snapshot buys time in the
                        // pinched pattern (Titan offset toward this cardinal).
                        var a = k == 0 ? b : Centre+MathF.Sqrt(17.7f*17.7f-x*x)*normal+x*tangent;
                        if (!FirstSafe(a) || !f.Floor.Safe(a,.4f,11298)) continue;
                        fallback ??= a;
                        if (!next || Vector2.DistanceSquared(a,b) > 9.6f*9.6f) break;
                        if (k == 0) { first = rune = b; return; }
                        if (first == null) { first = a; rune = b; }
                        break;
                    }
                }
            }
            first ??= fallback;
        }

        public void Event(in Signal e, Frame f)
        {
            long now = e.T;
            bool cast = e.Kind == Kind.Cast, hit = e.Kind == Kind.Hit;
            if (step == Step.First && e.Kind == Kind.Timeline && e.Id == 7747 && Boss(e.Base) >= 0)
            {
                if (warpAt == 0) warpAt = now;
                Observe(Boss(e.Base),e);
            }
            if (step <= Step.Rune)
            {
                if (cast && e.Id is 11086 or 11103 or 11121)
                {
                    Observe(e.Id == 11086 ? 0 : e.Id == 11103 ? 1 : 2,e);
                    firstDue = now+(e.Id == 11121 ? 2200 : 3000);
                }
                // The return cast forecasts the deadline. Neither it nor
                // expiration of a helper's cast bar proves the first hit.
                if (e.Id is 11120 or 11121)
                {
                    if (cast) (firstSlides ??= new()).Add((e.Id,e.Source));
                    if (hit)
                    {
                        firstHit = true;
                        firstSlides?.Remove((e.Id,e.Source));
                    }
                }
                if (cast && e.Id == 11298 && (runeDue == 0 || now+1900 < runeDue)) runeDue = now+1900;
                if (hit && e.Id == 11103) { cyclone = now; if (runeDue == 0) runeDue = now+1850; }
                if (hit && e.Id is 11104 or 11087) finish = now;
                if (step == Step.First && cyclone != 0 && firstHit && !FirstPending(f) && finish == 0 && now < runeDue)
                    Advance(Step.Rune,now);
            }
            if (e.Kind == Kind.Timeline && e.Id == 7738 && e.Base is 8722 or 8723 || cast && e.Id == 11085)
            {
                if (step <= Step.In) Advance(Step.In,now);
                else if (step >= Step.Slides)
                {
                    Advance(Step.Split,now);
                    if (firstRain == 0) firstRain = now;
                    else if (now-firstRain > 1900 && secondRain == 0) secondRain = now;
                }
                rainDue = now+(cast ? 1000 : 2450);
            }
            if (hit && e.Id == 11085 && step <= Step.In) Advance(Step.Baits,now);
            if (e.Kind == Kind.Dispute && e.Id == 11098) inferredBaits?.Remove((e.Source,now));
            if (cast && e.Id is 11476 or 11097 or 11098 or 11477)
            {
                Advance(Step.Baits,now);
                if (e.Id == 11476) baitDue = now+6200;
                if (e.Id == 11097) baitDue = now;
                // A position dispute revokes only that helper's inference, not
                // an explicit target or a separate drop observed at our feet.
                if (e.Id == 11098)
                {
                    if (e.Has(f.Me)) targetedBait = true;
                    else if (e.Target != 0 && e.Target != e.Source || e.Targets is { Length: > 0 })
                        inferredBaits?.Remove((e.Source,now));
                    else if (!targetedBait && e.Pos is { } drop && Vector2.DistanceSquared(drop,f.Here) <= 1.5f*1.5f)
                        (inferredBaits ??= new()).Add((e.Source,now));
                }
                if (e.Id == 11098 && (waveAt == 0 || now-waveAt > 1000))
                {
                    if (waveAt != 0 && now-waveAt > 3000 || waveAt == 0 && baitDue != 0 && now-baitDue > 1300) badBaits = true;
                    waveAt = now;
                    ++wave;
                }
            }
            if (cast && e.Id is 11133 or 11105)
            {
                Advance(Step.Plumes,now);
                plumeDue = now+4000;
            }
            if (hit && e.Id == 11105) Advance(Step.Out,now);
            if (step >= Step.Baits && cast && e.Id is 11120 or 11121 or 11134 or 11135 or 11298)
            {
                Advance(Step.Slides,now);
                if (e.Id == 11121) { titanDue = now+2200; titan = CastFan(e); }
                if (e.Id == 11134) { ultimaDue = now+2200; ultima = CastFan(e); }
                if (e.Id == 11298 && secondDue == 0) secondDue = now+2000;
            }
            if (step == Step.Slides && hit)
            {
                if (e.Id is 11121 or 11120) titanHit = true;
                if (e.Id is 11134 or 11135) ultimaHit = true;
                if (e.Id == 11298 && !f.Floor.Active(11298)) Advance(Step.Split,now);
            }
            if (cast && e.Id is 11475 or 11084 or 11092 or 11131 || hit && e.Id is 11288 or 11129)
                Advance(Step.Split,now);
            // A victim of the shared auto (11127) isn't a Viscous assignment.
            if (hit && e.Id == 11129 && e.Target != 0 || e.Kind == Kind.Gain && e.Id == 1532)
            {
                viscous = hit ? e.Target : e.Source;
                viscousUntil = now+(e.Remaining > 0 ? (long)(e.Remaining*1000) : 12500);
            }
            if (hit && e.Id == 11130) viscousUntil = -1;
            if (cast && e.Id == 11131 && !homingHit)
            {
                // A refined target doesn't start a second bar.
                if (homingUntil == 0) homingUntil = now+3200;
                if (homing == 0) homing = e.Target;
                f.Floor.Homing(homing,homingUntil);
            }
            if (hit && e.Id == 11131)
            {
                homingHit = true;
                f.Floor.Homing(0,0);
            }
        }

        // CastData already supplies the solo pose. Never fill a missing live
        // coordinate from an interpolating boss or a different helper.
        static Fan? CastFan(in Signal e) =>
            e.Pos is Vector2 p && e.Rotation is float r ? new Fan(p,Forward(r)) : null;

        bool FirstPending(Frame f) => firstSlides is { Count: > 0 } || f.Floor.Active(11121) ||
            f.Floor.Active(11120) || f.Floor.Active(11103);
        long ChargeDue(Frame f) => firstDue != 0 ? firstDue : warpAt != 0 ? warpAt+8100 : f.Start+17700;
        Cue Opening(Frame f)
        {
            if (step == Step.Rune && FirstPending(f)) return new("CHECK · confirm remaining first slides");
            if (first == null && !Positions(f))
                return f.Age < 9000 && warpAt == 0 ? Near("Predation · stage mid",f.Here,Centre,4) : new("CHECK · locate all four bosses");
            long due = ChargeDue(f);
            if (step == Step.First && (f.Floor.Active(11103) || f.Floor.Active(11086) || f.Floor.Active(11121) || f.Floor.Active(11120)))
                due = f.Floor.Due;
            long release = f.Floor.LatestEnd(11103,11086,f.Floor.LatestEnd(11121,11120,due));
            if (step == Step.First)
            {
                if (f.T > due+400 || finish != 0 || runeDue != 0 && f.T >= runeDue)
                    return new("CHECK · confirm charge + slide before rune");
                if (first is { } cached && !f.Floor.Safe(cached,.4f,11298)) first = null;
            }
            if (first == null) Plan(f);
            if (first is not { } a) return new("CHECK · find clear rim opposite Garuda");
            if (step == Step.First)
            {
                var end = rune.GetValueOrDefault();
                bool known = rune.HasValue && RuneSafe(end);
                bool onRune = known && Vector2.DistanceSquared(f.Here,end) < 2.25f &&
                    RuneSafe(f.Here) && f.Floor.Safe(f.Here,.4f);
                bool stay = FirstSafe(f.Here) && f.Floor.Safe(f.Here,.4f,11298) &&
                    (onRune || (known ? Vector2.Distance(f.Here,end) <= MathF.Max(1,Vector2.Distance(a,end)+.25f)
                        : Vector2.DistanceSquared(f.Here,a) <= 1));
                if (stay) a = f.Here;
                else if (!f.Floor.TravelClear(f.Here,a,f.T,until:release))
                    return new("CHECK · avoid charge + slide",a,Due:due) { MarkerOnly=true,ActionRequired=true };
                bool preview = f.C.Previews && known && !onRune && a != end &&
                    f.Floor.SafeAfter(end,release,.4f) && f.Floor.TravelClear(a,end,release);
                return new(cyclone == 0 ? "Predation · wait for charge" : "Predation · wait for slide",
                    a,preview ? rune : null,preview ? "Fourth rune" : "",due,.22f,!stay,PreviewAt:release,Rapid:true);
            }
            if (f.T > runeDue+5500) return new("CHECK · watch for Feather Rain");
            if (rune is not Vector2 b) return new("CHECK · locate fourth rune");
            bool safe = RuneSafe(f.Here) && f.Floor.Safe(f.Here,.4f) && Vector2.DistanceSquared(f.Here,b) <= 2.25f;
            bool pending = finish == 0 && f.T < runeDue;
            bool Open(Vector2 p) => RuneSafe(p) && f.Floor.Safe(p,.45f);
            // A real return ray can cover the rune. Keep any correction
            // inside the same rune and fixed while that ray is live.
            if (!safe && !Open(b))
            {
                if (runeStop is not Vector2 stop || !Open(stop))
                {
                    runeStop = null;
                    for (int radius=1;radius<=3 && runeStop==null;radius++)
                    for (int i=0;i<16;i++)
                    {
                        var p=b+Rotate(new(radius*.5f,0),i*MathF.PI/8);
                        if (Open(p)) { runeStop=p; break; }
                    }
                }
                if (runeStop is not Vector2 clear) return new("CHECK · dodge return slide");
                b = clear;
            }
            return new(pending ? "Fourth rune · clear cross" : "Stack · bait feathers",
                safe ? f.Here : b,Due:pending ? runeDue : 0,Arrival:.22f,KeepMoving:!safe,Rapid:true);
        }

        static bool North(Frame f) => f.Practice || f.C.NA;
        static Vector2 Stack(Frame f, float distance) => Centre+new Vector2(0,North(f) ? -distance : distance);
        // NA holds one inside mark through the fourth bait and Plumes. The
        // shorter live exit clears the rocks before the fans snapshot.
        static Vector2 EruptionStack(Frame f) => Stack(f,f.Practice ? 8 : f.C.NA ? 8.9f : 6.5f);
        static Vector2 SlideBait(Frame f) => Stack(f,f.Practice ? 17.5f : f.C.NA ? 14 : 15.5f);
        static Cue Aim(Frame f, string text, Vector2 goal, long due, float slack = .8f, bool regroup = false)
        {
            if (due <= f.T) due = 0;
            bool safe = f.Floor.Safe(f.Here,.45f);
            bool open = f.Floor.Safe(goal,.45f);
            if (!safe || !open)
            {
                // Keep the bait snapshot clock unless an older drop hits first.
                long impact = f.Floor.Due;
                if (impact <= f.T) impact = f.Floor.DangerAt(f.Here);
                if (due == 0 || impact > 0 && impact < due) due = impact;
            }
            // A drop at our feet means leave now, not change the next mark.
            // The fourth bait has its own inland turn for a blocked crossing.
            Cue Approach(Vector2 p)
            {
                if (!regroup && !f.Floor.TravelClear(f.Here,p,f.T,escaping:true))
                    return new("CHECK · dodge AoEs",p,Due:due) { MarkerOnly=true,ActionRequired=true };
                var cue = Near(text,f.Here,p,slack,due,true) with { Walk=WalkId.PredationAim };
                return safe && p == goal ? cue : cue with { KeepMoving = true };
            }
            if (open) return Approach(goal);
            if (safe && Vector2.DistanceSquared(f.Here,goal) <= slack*slack)
                return new(text,f.Here,Due:due,Rapid:true);
            var to = f.Retain(WalkId.PredationAim,out var prior) && Vector2.DistanceSquared(prior,goal) <= slack*slack &&
                Inside(prior,18.55f) && f.Floor.Safe(prior,.45f) ? prior : f.Floor.Closest(f.Here,goal,slack);
            if (to is { } point) return Approach(point);
            if (!safe && f.Floor.Escape(f) is { To: not null } exit)
                return exit with { Due=due, Immediate=true };
            return new("CHECK · dodge AoEs",Due:due);
        }

        static Cue ManualBait(Frame f, long next, Cue conflict)
        {
            const string text = "Eruption · clear the stack";
            var stack = EruptionStack(f);
            long hit = f.Floor.DangerAt(f.Here);
            if (hit == 0 && Vector2.DistanceSquared(f.Here,stack) >= 9.5f*9.5f) return conflict;
            long due = next > f.T && (hit == 0 || next < hit) ? next : hit;
            if (due <= f.T) return new(text,Rapid:true);
            // The next bait needs separation, not arrival. Keep its circle off
            // the stack from that snapshot onward, and walk each pending impact
            // independently. A late start can still clear the 3s Eruption.
            bool Legal(Vector2 p, long depart)
            {
                if (!Inside(p,18.55f) || !f.Floor.Safe(p,.45f)) return false;
                var bait = next > f.T ? f.WalkAt(f.Here,p,next,depart:depart) : p;
                return Segment(stack,bait,p) >= 9.5f && (depart == f.T
                    ? f.Floor.TravelClear(f.Here,p,f.T)
                    : f.Floor.TravelWindow(f.Here,p,f.T,depart));
            }
            // Prefer an escape with reaction room. Keep an immediate route if
            // that's all the time left; neither route implies an assigned lane.
            bool retain = f.Retain(WalkId.PredationBait,out var prior);
            Cue Escape(Vector2 to, long depart) => new(text,to,Due:due,KeepMoving:true,Rapid:true,Immediate:depart == f.T)
                { Walk=WalkId.PredationBait };
            for (long depart = f.T+Field.Reaction; depart >= f.T; depart -= Field.Reaction)
            {
                if (hit != 0 && depart >= hit) continue;
                if (retain && Legal(prior,depart)) return Escape(prior,depart);
                for (float r=.5f;r<=10;r+=.5f)
                for (int i=0;i<48;i++)
                {
                    var p = f.Here+Rotate(new(r,0),i*MathF.PI/24);
                    if (Legal(p,depart)) return Escape(p,depart);
                }
            }
            return new(text,Due:due,Rapid:true);
        }

        static Cue Regroup(Frame f, Cue cue, bool assigned)
        {
            if (cue.To is not { } goal || !f.Floor.Active(11098)) return cue;
            long delayed = f.T + Field.Reaction;
            // The third drop can resolve before we reach it. Only turn inland
            // if the direct walk actually clips a helper at its own snapshot.
            bool Clear(Vector2? via = null) => f.Floor.TravelWindow(f.Here,goal,f.T,delayed,via);
            if (Clear()) return cue;
            if (assigned && !North(f) && MathF.Abs(f.Here.X-100) > 9 && f.Here.Y < 100)
            {
                var turn = Centre+new Vector2(MathF.CopySign(4,f.Here.X-100),-5);
                if (f.Floor.Safe(turn,.45f) && Clear(turn)) return cue.Via(turn);
            }

            // A misplaced Eruption can also block the normal turn.
            for (int radius=1;radius<=12;radius++)
            for (int i=0;i<32;i++)
            {
                var bend = f.Here+Rotate(new(radius,0),i*MathF.PI/16);
                if (Inside(bend,18.55f) && f.Floor.Safe(bend,.45f) && Clear(bend)) return cue.Via(bend);
            }
            // An urgent exit can spend the reaction allowance on the circle
            // underfoot, never on a second crossing.
            if (f.Floor.TravelWindow(f.Here,goal,f.T,delayed,escaping:true))
                return cue with { Immediate=true };
            return new("CHECK · turn inside Eruptions");
        }

        Cue Eruptions(Frame f)
        {
            var left = f.Practice ? Dps.R1 : f.C.LeftBait;
            var right = f.Practice ? Dps.R2 : f.C.RightBait;
            if (step == Step.Plumes || wave == 4 && !badBaits)
            {
                if (step == Step.Plumes && f.T > plumeDue+500 || step == Step.Baits && f.T > waveAt+6200)
                    return new("CHECK · wait for outer plumes");
                var edge = Stack(f,8.9f);
                bool tether = f.Status(f.Me,377) > 0;
                var cue = Aim(f,tether ? "Fetters · stack with partner" : North(f) ? "Stack N · inside plumes" : "Stack S · inside plumes",
                    edge,plumeDue,regroup:true);
                bool assigned = !f.SlotConflict && left != right && (f.Slot == left || f.Slot == right);
                if (cue.Walk == WalkId.FloorEscape) return cue;
                cue = Regroup(f,cue,assigned && waveAt != 0 && f.T-waveAt < 1250);
                if (!f.C.Previews || tether || cue.To is not Vector2 from || !f.Floor.Active(11105)) return cue;
                var release = f.Floor.LatestEnd(11105,11105,plumeDue);
                var next = SlideBait(f);
                return release>f.T && f.Floor.SafeAfter(next,release,.45f) &&
                    f.Floor.TravelWindow(from,next,release,release+Field.Reaction)
                    ? cue with { Later=next, After="After Plumes · bait slides", PreviewAt=release } : cue;
            }
            if (badBaits || wave > 4 || waveAt != 0 && f.T-waveAt > 3000 || wave == 0 &&
                (baitDue != 0 ? f.T > baitDue+1400 : f.T-since > 13000)) return new("CHECK · count Eruptions");
            long due = wave == 0 ? baitDue : waveAt+1950;
            bool personalBait = targetedBait || inferredBaits is { Count: > 0 };
            if (f.SlotConflict || left == right)
            {
                var check = f.SlotConflict ? CheckSlot : new Cue("CHECK · assign two different baiters");
                return personalBait ? ManualBait(f,due,check) : f.Floor.Escape(f) ?? check;
            }
            if (f.Slot != left && f.Slot != right)
            {
                if (personalBait) return ManualBait(f,due,new("Eruption · stay clear of stack"));
                return Aim(f,North(f) ? "Stack N · leave baits S" : "Stack inner S · leave rim clear",EruptionStack(f),due,1);
            }
            var offset = wave switch
            {
                0 => new Vector2(4,15.5f), 1 => new Vector2(11.5f,10),
                2 => new Vector2(15.5f,1.5f), _ => new Vector2(13,-7.5f)
            };
            bool west = f.Slot == left;
            if (west) offset.X = -offset.X;
            return Aim(f,wave == 0 ? west ? "Bait SW · far from Ifrit" : "Bait SE · far from Ifrit" :
                west ? "Eruption · around west" : "Eruption · around east",Centre+offset,due,.65f);
        }

        static bool UltimaClear(Vector2 p, Fan u)
        {
            var v = Basis(p-u.P,u.Axis);
            return v.X < -1 || MathF.Abs(v.Y) >= 3.5f && MathF.Abs(v.X-MathF.Abs(v.Y)) >= 4.95f;
        }

        static bool Outer(Vector2 p) => Inside(p,18.95f) && Vector2.DistanceSquared(p,Centre) >= 13*13;
        static bool SlideZone(Frame f, Vector2 p, bool back) => Outer(p) && (North(f) ? 100-p.Y : p.Y-100) >= 11 && f.Floor.Safe(p,.45f,back ? 0u : 11298u);
        Cue Slides(Frame f)
        {
            if (f.T-since > 5500) return new("CHECK · confirm second slide");
            if (ultimaDue == 0 && !f.Floor.Active(11135) && f.T-since < 850) return new("Bait Ultima · watch both lines");
            if (titan is not { } t || ultima == null && !ultimaHit) return new("CHECK · locate both slide fans");
            // A return cast can arrive before Titan's own effect, and the
            // flanking helpers can outlive their boss bar by a few frames.
            bool titanPending = !titanHit || f.Floor.Active(11121);
            bool ultimaPending = !ultimaHit || f.Floor.Active(11134);
            long last = f.Floor.LatestEnd(11120,11135,Math.Max(titanPending ? titanDue : 0,ultimaPending ? ultimaDue : 0));
            bool back = last == 0;
            if (!back && secondDue != 0 && f.T >= secondDue) return new("CHECK · wait for both first slides");
            long due = last;
            if (back)
            {
                due = secondDue == 0 ? titanDue+2000 : secondDue;
                if (due <= f.T) due = f.Floor.LatestEnd(11298,11298,due);
            }
            if (titanPending) due = Math.Min(due,titanDue);
            if (ultimaPending) due = Math.Min(due,ultimaDue);
            long danger = f.Floor.DangerAt(f.Here);
            if (danger > f.T && danger < due) due = danger;
            // Don't cut back across a live lane. Walking out of a lane
            // we're already in is still the right dodge, however late.
            static bool Cross(float a, float b, float half) => a > half && b < -half || a < -half && b > half;
            bool FirstClear(Vector2 p, Fan fan, bool weapon)
            {
                var from = Basis(f.Here-fan.P,fan.Axis);
                var to = Basis(p-fan.P,fan.Axis);
                if (weapon ? !UltimaClear(p,fan) : !ClearFan(to,false)) return false;
                if (Cross(from.Y,to.Y,3.5f)) return false;
                return !Cross(from.X-from.Y,to.X-to.Y,4.95f) && !Cross(from.X+from.Y,to.X+to.Y,4.95f);
            }
            bool Clear(Vector2 p)
            {
                if (!SlideZone(f,p,back)) return false;
                if (back) return ClearFan(Basis(p-t.P,t.Axis),true) && f.Floor.TravelClear(f.Here,p,f.T,until:due-1);
                return (!titanPending || FirstClear(p,t,false)) && (!ultimaPending || ultima is { } u && FirstClear(p,u,true));
            }
            if (Clear(f.Here)) return new("Clear of slides",f.Here,Due:due,Rapid:true);
            if (dodge is not { } old || !Clear(old))
            {
                dodge = null;
                var bait = SlideBait(f);
                float best = float.MaxValue;
                for (int x = -22; x <= 22; ++x)
                for (int z = 22; z <= 37; ++z)
                {
                    var p = Stack(f,z*.5f)+new Vector2(x*.5f,0);
                    float distance = Vector2.DistanceSquared(bait,p);
                    if (distance >= best || !Clear(p)) continue;
                    dodge = p;
                    best = distance;
                }
            }
            if (dodge is not { } to) return new("CHECK · dodge both fans outside rocks");
            return new(back ? "Return slide · clear rocks" : "Dodge both fans",to,Due:due,KeepMoving:true,Rapid:true);
        }

        // For a marked player the moving splash must miss *everyone*. Sweep
        // the part of the route reachable at impact across all allowed starts,
        // splitting at the turn rather than cutting across its inside corner.
        static bool ClearSplash(Frame f, Vector2 to, Vector2? turn, long last, long hit, uint target, Vector2? center)
        {
            if (target == 0 || hit == 0) return true;
            var early = hit <= f.T ? to : f.WalkAt(f.Here,to,hit,turn);
            var late = f.WalkAt(f.Here,to,hit,turn,depart:last);
            if (turn is Vector2 bend && hit > f.T)
            {
                float leg = Vector2.Distance(f.Here,bend);
                if (f.Reach(hit,last) >= leg || f.Reach(hit) <= leg) turn = null;
            }
            bool Clear(Vector2 p) => turn is Vector2 via
                ? Segment(p,late,via) >= MathF.Sqrt(21) && Segment(p,via,early) >= MathF.Sqrt(21)
                : Segment(p,late,early) >= MathF.Sqrt(21);
            if (target != f.Me) return center == null || Clear(center.Value);
            foreach (var other in f.Party)
                if (!other.Dead && other.Id != f.Me && !Clear(other.Pos)) return false;
            return true;
        }

        Cue? Split(Frame f)
        {
            bool pending = !homingHit && homingUntil != 0 && f.T < homingUntil+Field.Grace;
            // Rain effects arrive per helper. Neither a single effect nor the
            // end of the normal split window releases another pending snapshot.
            bool rain = f.Floor.Rain;
            if (!rain && !pending && (secondRain != 0 || f.T-since > 23000)) return null;
            var holder = f.T < viscousUntil ? viscous : 0;
            if (holder == 0 && viscousUntil >= 0)
                foreach (var p in f.Party) if (f.Status(p.Id,1532) > 0) { holder = p.Id; break; }
            float left = holder != 0 ? f.Remaining(holder,1532) : 0;
            if (left > 0)
            {
                viscous = holder;
                viscousUntil = f.T+(long)(left*1000);
            }
            uint laser = pending ? homing : 0;
            bool solo = f.Me == holder || f.Me == laser;
            bool inward = firstRain != 0 && secondRain == 0;
            var goal = Stack(f,inward ? 7.5f : 14)+new Vector2(solo ? 5 : -5,0);
            var a = f.At(holder);
            var b = f.At(laser);
            if (pending && (laser == 0 || b == null))
                return new Cue("CHECK · locate Homing target",Due:homingUntil) { ActionRequired=true };
            bool Legal(Vector2 p)
            {
                if (!Inside(p,18.95f) || !inward && !Outer(p) || !f.Floor.Safe(p,.45f)) return false;
                if (solo)
                {
                    foreach (var other in f.Party)
                        if (!other.Dead && other.Id != f.Me && Vector2.DistanceSquared(other.Pos,p) < 21) return false;
                    return true;
                }
                return (a == null || Vector2.DistanceSquared(a.Value,p) >= 21) && (b == null || Vector2.DistanceSquared(b.Value,p) >= 21);
            }
            var text = solo ? "Isolate · buster on you" : inward ? "Feathers in" :
                secondRain != 0 ? rain ? "Feathers out" : "Clear Homing" : North(f) ? "Stack NW" : "Stack SW";
            long due = rain && f.T < rainDue ? rainDue : 0;
            long danger = f.Floor.DangerAt(f.Here);
            if (danger != 0 && (due == 0 || danger < due)) due = danger;
            if (laser == f.Me && homingUntil > f.T && (due == 0 || homingUntil < due)) due = homingUntil;
            bool safe = Legal(f.Here);
            bool open = Legal(goal);
            for (int pass = 0; pass < 2; ++pass)
            {
                bool immediate = pass != 0;
                bool Walk(Vector2 to, Vector2? turn)
                {
                    long last = immediate ? f.T : f.T+Field.Reaction;
                    if (!f.Floor.TravelWindow(f.Here,to,f.T,last,turn)) return false;
                    // Field caps the caster's delay for a moving Homing target.
                    // Include that entire allowance for the personal splash and
                    // for Viscous, which are not themselves floor circles.
                    if (!immediate && (pending && due > homingUntil || viscousUntil > f.T && due > viscousUntil))
                    {
                        var move = new Cue(text,to,Due:due) { Bend=turn };
                        last += f.Floor.CastBudget(move,move.DistanceFrom(f.Here),due);
                    }
                    return (!pending || ClearSplash(f,to,turn,last,homingUntil,laser,b)) &&
                        (viscousUntil <= f.T || ClearSplash(f,to,turn,last,viscousUntil,holder,a));
                }
                Cue Move(Vector2 to, Vector2? turn) =>
                    new(text,to,Due:due,KeepMoving:true,Rapid:true,Immediate:immediate) { Bend=turn };
                // A moving splash can briefly uncover the nominal mark.
                // Keep a legal correction for this landing, not the next bait.
                bool kept = blockedStack == goal && Legal(alternateStack) && Walk(alternateStack,stackTurn);
                if (!kept || alternateStack == goal)
                {
                    if (safe && Vector2.DistanceSquared(f.Here,goal) <= 1.44f)
                        return new Cue(text,f.Here,Due:due,Rapid:true);
                    if (open && Walk(goal,null))
                    {
                        blockedStack = null;
                        return Move(goal,null);
                    }
                }
                if (!kept)
                {
                    // Bow away from the splash on our side, then rejoin
                    // the same stack. Only a covered stack needs a new stop.
                    var side = solo ? Vector2.UnitX : -Vector2.UnitX;
                    var mid = (goal+f.Here)*.5f;
                    blockedStack = null;
                    for (float r=1;r<=5;r+=.5f)
                    {
                        var turn = mid+side*r;
                        if (open && Inside(turn,18.95f) && Walk(goal,turn))
                        {
                            alternateStack = goal;
                            stackTurn = turn;
                            blockedStack = goal;
                            break;
                        }
                        if (open) continue;
                        for (int i=0;i<16;i++)
                        {
                            var p = goal+Rotate(side*r,i*MathF.PI/8);
                            if (!Legal(p) || !Walk(p,null)) continue;
                            alternateStack = p;
                            stackTurn = null;
                            blockedStack = goal;
                            break;
                        }
                        if (blockedStack != null) break;
                    }
                    if (blockedStack == null) continue;
                }
                if (safe && Vector2.DistanceSquared(f.Here,alternateStack) <= 1.44f)
                    return new Cue(text,f.Here,Due:due,Rapid:true);
                return Move(alternateStack,stackTurn);
            }
            return new Cue("CHECK · clear tank + feathers",Due:due) { ActionRequired=true };
        }

        public Cue? Read(Frame f) => step switch
        {
            Step.First or Step.Rune => Opening(f),
            Step.In when f.T <= rainDue+600 => Aim(f,"Feathers · move mid",Centre,rainDue,3),
            Step.In => new Cue("CHECK · watch for Ifrit"),
            Step.Baits or Step.Plumes => Eruptions(f),
            Step.Out when f.T-since < 3500 => Aim(f,North(f) ? "Stack N · bait slides" : "Stack S · bait slides",SlideBait(f),since+1400,.75f),
            Step.Out => new Cue("CHECK · watch both slides"),
            Step.Slides => Slides(f),
            Step.Split => Split(f),
            _ => null
        };
    }

    // The second ring is forced travel, not another leg of the walk. An
    // aligned player keeps a launch ring exactly at their measured feet.
    static Cue TakeKnockback(Frame f,string text,Vector2 launch,Vector2 landing,long due,bool immediate=false)
    {
        bool walk=launch!=f.Here;
        if (walk && !f.Floor.TravelClear(f.Here,launch,f.T))
            return new Cue(text,launch,Due:due) { Precise=true }.CheckPath("CHECK path");
        return new(text,launch,f.C.Previews ? landing : null,"Knockback landing",due,
            Arrival:.06f,KeepMoving:walk,PreviewAt:due>0 ? due+1500 : 0,Rapid:true,Immediate:immediate) { Precise=true };
    }

    internal sealed class Annihilation : IMechanic
    {
        static readonly Vector2 West=new(94,95.5f), East=new(102.5f,96.3f), Orb=new(102,96);
        static readonly Vector2 North=new(99.2f,82.5f), Regroup=new(93.5f,92.5f);
        static readonly Vector2 SkipWest=new(86.5f,95.5f), SkipNW=new(93.5f,87.5f);
        bool? eastLane;
        bool roundedEast;
        int weight, popped, spawned, homings, bursts;
        long weightAt, firstWeightEnd, crushDue, tetherDue, firstOrb, spawnAt, firstRain, lastRain;
        long dashDue, slideDue, crossDue, secondSlideDue, eyeDue, purgeDue, windDue, windEnd;
        long laserDue, plumeDue, cleaveDue, burstDue;
        bool burstCovered;
        Vector2? burstLaunch;
        uint crush, holder, tetherSource, wind, orbId, poppedId, laser;
        bool checkPass;
        Vector2? orbPos, tetherOrigin;
        Vector2 crossAxis=Vector2.UnitX;
        bool crushed, firstOut, secondOut, secondLink, chargeDone, slideDone, crossDone, linesDone, purged, active, ended;

        public void Event(in Signal e,Frame f)
        {
            long t=e.T;
            if (e.Kind==Kind.Cast && e.Id==11597) ended=true;
            if (ended) return;
            switch (e.Kind,e.Id)
            {
                case (Kind.Icon,117) when !crushed:
                    crush=e.Source;
                    if (crushDue==0) crushDue=t+5100;
                    break;
                case (Kind.Cast,11108 or 11109) when weight<3:
                    // Four helpers share a snapshot. The Titan visual only accompanies wave one.
                    if (weight==0 || t-weightAt>1500 && e.Id==11109)
                    {
                        weight=crushed ? 3 : holder!=0 ? Math.Max(2,weight+1) : weight+1;
                        weightAt=t;
                        if (crushDue==0) crushDue=t+(weight==1 ? 5050 : 2000);
                        if (weight==3 && firstOrb==0) firstOrb=t+500;
                    }
                    if (weight==1 && e.Id==11109) firstWeightEnd=t+3000;
                    break;
                case (Kind.Hit,11101):
                    crushed=true;
                    break;
                case (Kind.Link,4) when e.Target!=0:
                    // A late copy of the first link isn't the healer's tether.
                    bool second=secondLink || dashDue!=0 || slideDue!=0 || secondSlideDue!=0 || purgeDue!=0 ||
                        (firstOut || firstRain!=0) && t>=tetherDue+450;
                    if (secondOut || firstOut && !second) break;
                    if (tetherDue==0 || second!=secondLink) tetherDue=t+5100;
                    if (second!=secondLink || tetherSource!=e.Source) tetherOrigin=null;
                    tetherOrigin=e.Pos ?? f.At(e.Source) ?? tetherOrigin;
                    secondLink=second;
                    tetherSource=e.Source;
                    holder=e.Target;
                    checkPass=false;
                    break;
                case (Kind.Despawn,_) when e.Source==tetherSource:
                case (Kind.Unlink,4) when e.Source==tetherSource && holder!=0 && (e.Target==0 || holder==e.Target):
                    // Removal alone doesn't identify who caught the line.
                    if (e.Kind==Kind.Despawn) tetherOrigin=null;
                    if (holder!=0) checkPass=holder==f.Me;
                    holder=0;
                    break;
                case (Kind.Hit,11081):
                    if (secondLink || dashDue!=0 || purgeDue!=0) secondOut=true;
                    if (!firstOut && tetherDue==0) tetherDue=t;
                    firstOut=true;
                    checkPass=false;
                    holder=0;
                    break;
                case (Kind.Cast,11099):
                    if (e.Target!=0) wind=e.Target;
                    windDue=t+7900;
                    windEnd=t+32000;
                    break;
                case (Kind.Gain,1578):
                    wind=e.Source;
                    if (windDue==0) windDue=t+5900;
                    if (e.Remaining>0) windEnd=t+(long)(e.Remaining*1000);
                    else if (windEnd==0) windEnd=t+30000;
                    break;
                case (Kind.Lose,1578) when e.Source==wind:
                    wind=0;
                    windDue=0;
                    windEnd=t; // a final effect arriving after removal cannot start a new cycle
                    break;
                case (Kind.Hit,11100):
                    // This is a ground effect, not a target change. Its victims are not the carrier.
                    windDue=t+6000;
                    if (windEnd==0) windEnd=windDue;
                    break;
                case (Kind.Cast,11090):
                    if (purged || purgeDue>0 || e.T-f.Start>43000) active=true;
                    if (eyeDue<t)
                    {
                        eyeDue=t+3000;
                        if (active && (bursts>0 || cleaveDue!=0 || homings>=2 || burstDue!=0)) burstDue=eyeDue-2000;
                    }
                    break;
                case (Kind.Hit,11090):
                    eyeDue=0;
                    break;
                case (Kind.Hit,11136):
                    // Ultima's self action precedes the orb itself by ~2.4s. It isn't a soak.
                    if (firstOrb==0 && !firstOut && firstRain==0) firstOrb=t+2400;
                    break;
                case (Kind.Spawn,8735):
                    if (spawned>0 && t-spawnAt<1000) break;
                    if (firstOrb==0 && firstRain==0 && dashDue==0) firstOrb=t;
                    spawned=Math.Max(popped+1,OrbWave(t));
                    orbId=e.Source;
                    orbPos=e.Pos;
                    spawnAt=t;
                    break;
                case (Kind.Hit,11137):
                    // A late effect from the previous orb must not release its successor.
                    if (e.Source!=0 && (e.Source==poppedId || spawned>popped && orbId!=0 && orbId!=e.Source)) break;
                    poppedId=e.Source;
                    popped=Math.Max(popped,spawned>popped ? spawned : OrbWave(t));
                    break;
                case (Kind.Timeline,7738) when e.Base==8722:
                case (Kind.Cast,11085):
                    if (dashDue!=0 || slideDue!=0 || secondLink || purgeDue!=0)
                    {
                        if (lastRain==0) lastRain=t;
                    }
                    else if (firstRain==0) firstRain=t;
                    break;
                case (Kind.Cast,11103):
                    if (dashDue==0) dashDue=t+3000;
                    if (e.Rotation is float rot) crossAxis=Forward(rot+MathF.PI/4);
                    crossDue=dashDue+2150;
                    break;
                case (Kind.Hit,11103):
                    chargeDone=true;
                    if (dashDue==0) dashDue=t;
                    if (crossDue==0) crossDue=t+2150;
                    break;
                case (Kind.Cast,11121 or 11120):
                    if (slideDue==0) slideDue=t+2200;
                    break;
                case (Kind.Hit,11121 or 11120):
                    slideDone=true;
                    if (slideDue==0) slideDue=t;
                    break;
                case (Kind.Cast,11298):
                    slideDone=true;
                    if (secondSlideDue==0) secondSlideDue=t+2000;
                    break;
                case (Kind.Hit,11104):
                    crossDone=true;
                    break;
                case (Kind.Hit,11298):
                    linesDone=true;
                    break;
                case (Kind.Cast,11143):
                    if (purgeDue==0) purgeDue=t+4000;
                    break;
                case (Kind.Hit,11143):
                    purged=true;
                    if (purgeDue==0) purgeDue=t;
                    break;
                case (Kind.Cast,11131):
                    active=true;
                    if (!Homing(t)) { ++homings; laserDue=t+3000; laser=e.Target; }
                    else if (e.Target!=0) laser=e.Target;
                    break;
                case (Kind.Hit,11131):
                    laserDue=0;
                    laser=0;
                    if (homings>=2) { burstDue=t+4100; burstCovered=false; }
                    break;
                case (Kind.Cast,11133 or 11105):
                    active=true;
                    if (plumeDue<t) plumeDue=t+4000;
                    cleaveDue=plumeDue+2500;
                    break;
                case (Kind.Hit,11105):
                    plumeDue=0;
                    break;
                case (Kind.Hit,11128):
                    active=true;
                    cleaveDue=0;
                    if (bursts==0) { burstDue=t+4000; burstCovered=false; }
                    break;
                case (Kind.Hit,11508):
                    active=true;
                    ++bursts;
                    burstDue=0;
                    burstLaunch=null;
                    if (bursts>=2 || homings>=2) cleaveDue=t+3500;
                    break;
            }
        }

        int OrbWave(long t)
        {
            if (purgeDue>0) return 4;
            if (slideDone || secondLink || secondSlideDue!=0) return 3;
            if (firstRain!=0 || firstOrb!=0 && t-firstOrb>4500) return 2;
            return 1;
        }

        bool Homing(long at) => laserDue!=0 && at<laserDue+450;
        static Dps SouthSlot(Frame f) => f.Practice ? Dps.R1 : f.C.AnnihilationTether;
        static bool Taker(Frame f) => f.Slot==SouthSlot(f);
        static Helper OrbHelper(Frame f,int wave) => f.Practice || f.C.NA ? Helper.None :
            wave switch { 1=>f.C.FirstOrb, 2=>f.C.SecondOrb, _=>Helper.None };
        static bool Soaks(Frame f,int wave) => !Taker(f) && f.Slot is Dps slot && (int)OrbHelper(f,wave)==(int)slot+1;

        long WindPulse(long at)
        {
            if (windEnd<=at) return 0;
            // Recover the cadence after a missed effect. Never extend it past the status.
            if (windDue==0) return at; // status only: no reliable gap in which to cross
            long pulse=windDue;
            while (pulse+350<at) pulse+=6000;
            return pulse-350<=windEnd ? Math.Min(pulse,windEnd) : 0;
        }

        public Cue? Read(Frame f)
        {
            if (ended) return null;
            if (wind==0 && (windEnd>f.T || windEnd==0 && f.Age is >=18000 and <=52000))
            {
                foreach (var pc in f.Party)
                    if (f.Status(pc.Id,1578)>0) { wind=pc.Id; break; }
                if (wind==0)
                    foreach (uint id in f.Seats)
                        if (id!=0 && f.Status(id,1578)>0) { wind=id; break; }
            }
            if (wind!=0 && f.Status(wind,1578)>0)
            {
                float left=f.Remaining(wind,1578);
                if (left>0) windEnd=f.T+(long)(left*1000);
                else if (windDue==0) windEnd=long.MaxValue;
            }
            else if (windEnd==long.MaxValue) windEnd=f.T;
            if (active) return Active(f);
            // The orb, Weight and Eye decide where to stand. Only the line
            // decides whether getting there completes our duty.
            bool live=tetherDue!=0 && f.T<tetherDue+450 && !(secondLink ? secondOut : firstOut);
            bool pass=live && (holder==f.Me || checkPass) && (secondLink || !f.SlotConflict && !Taker(f));
            LineDuty duty=LineDuty.None;
            Vector2? origin=null;
            (Vector2 End,Vector2 Source)? pickup=null;
            if (pass || live && !secondLink && !f.SlotConflict && Taker(f))
            {
                origin=f.At(tetherSource) ?? tetherOrigin;
                if (pass) duty=checkPass ? LineDuty.Check : LineDuty.Pass;
                else if (holder==0 || tetherSource==0 || f.Dead(tetherSource) || f.KnockedOut(holder) || f.KnockedOut(f.Me))
                    duty=LineDuty.Check;
                else if (holder==f.Me) duty=LineDuty.Owned;
                else if (f.T<tetherDue && f.Status(f.Me,1525)!=0 && origin is Vector2 source && Inside(source,34) &&
                    f.At(holder) is Vector2 end && Inside(end,22) && Vector2.DistanceSquared(source,end)>1)
                {
                    duty=LineDuty.Take;
                    pickup=(end,source);
                }
                else duty=LineDuty.Check;
            }
            var step=Position(f,duty,pickup);
            if (duty==LineDuty.None) return step;
            if (pass)
            {
                // Include the pass even if a blocked pocket or Wind escape
                // replaced the movement. An unlink is not a confirmed catch.
                string to=secondLink ? "wind healer" : SouthSlot(f).ToString();
                step=step with {
                    Text=(checkPass ? "CHECK pass to " : "Pass to ")+to+" · "+step.Text,
                    Due=f.T>=tetherDue || step.Due>f.T && step.Due<tetherDue ? step.Due : tetherDue,
                    Immediate=true
                };
            }
            return step.WithLine(duty,tetherSource,holder,origin,step.Walk==WalkId.AnnihilationPickup ? step.To : null);
        }

        Cue Position(Frame f,LineDuty duty,(Vector2 End,Vector2 Source)? pickup)
        {
            if (purgeDue!=0 || secondLink || secondOut || lastRain!=0) return Return(f);
            if (dashDue!=0 || slideDue!=0 || secondSlideDue!=0) return Lines(f);
            if (firstRain!=0 || firstOut || weight==3 || spawned>0 || windDue>0 || windEnd>f.T) return Split(f,duty,pickup);
            if (weight==0 && crushDue==0 && tetherDue==0)
            {
                if (f.Age>13300) return new("CHECK · find first Weight");
                long snap=f.Start+11800;
                var bait=Aim(f,"Bait Weight SW of Ultima",West,1,snap);
                return Follow(f,bait,"After bait · east",East,1.1f,snap,snap+2700);
            }
            if (f.T>crushDue+1800 && crushDue!=0) return new("CHECK · find third Weight");
            if (weight<2 && tetherDue==0 && !crushed)
            {
                if (weight==0) return Aim(f,"Crush · bait SW",West,1,crushDue-5100);
                var east=Aim(f,"Weight 1 · east together",East,1.1f,weightAt+2700);
                if (!f.C.Previews) return east;
                // West is still covered by the first helpers. This is only the return
                // ring; the stack instruction needs the actual second snapshot.
                long release=f.Floor.LatestEnd(11109,11109,Math.Max(weightAt+2700,firstWeightEnd));
                return Follow(f,east,"After bait · stack west",West,1.1f,release,crushDue);
            }
            if (crushed) return Aim(f,"Bait Weight 3 · west",West,1.2f,weightAt+3000);
            string text=crush==f.Me ? "Crush on YOU · west stack" : "Weight 2 · Crush west";
            var stack=Aim(f,text,West,1.1f,crushDue);
            // West is also the next Weight bait. Warn about a missing share,
            // but don't drag the party after a displaced marker.
            if (f.T>=crushDue-850 && crush!=0 && crush!=f.Me && stack.To is Vector2 stop &&
                (f.At(crush) is not Vector2 mark || Vector2.DistanceSquared(stop,mark)>3.4f*3.4f))
                return stack with { Text="CHECK Crush · west",ActionRequired=true };
            return stack;
        }

        Cue Split(Frame f,LineDuty duty,(Vector2 End,Vector2 Source)? pickup)
        {
            long t=f.T;
            bool taken=firstOut || firstRain!=0 && (tetherDue==0 || t>=tetherDue+450);
            long due=tetherDue!=0 ? tetherDue : weightAt+2200;
            int wave=Math.Max(spawned,popped+1);
            bool rain=firstRain!=0;
            if (f.SlotConflict && (!taken || !rain && spawned<2 || OrbHelper(f,wave)!=Helper.None))
            {
                // Don't choose between a handoff, a soak and a skip. Everyone must
                // still leave a Weight or Feather Rain that's actually underfoot.
                if (f.Floor.Safe(f.Here,.45f)) return CheckSlot;
                return Aim(f,"Dodge · CHECK slot",Centre,18.95f,f.Floor.Due);
            }
            if (!taken && Taker(f))
            {
                if (f.Status(f.Me,1525)==0 && t<due)
                    return Aim(f,"CHECK · no Low! Dodge NW",SkipNW,2,due) with { ActionRequired=true };
                if (duty==LineDuty.Owned)
                {
                    var solo=Aim(f,"Tether yours · solo south",new(99,106.5f),6.5f,due,isolate:true);
                    if (solo.To!=null) return solo;
                    return Aim(f,"CHECK · tether yours · isolate",Centre,18.95f,due) with { ActionRequired=true,Immediate=true };
                }
                if (pickup is { } line)
                {
                    var take=Aim(f,"Take tether · cross line S",line.End,0,due,pickupFrom:line.Source);
                    if (take.To!=null) return take;
                }
                // No verified intercept. Keep any genuine escape, never turn
                // the nominal south lineup or a dodge into a pickup arrow.
                string check=t>=due ? "CHECK · confirm tether resolved" : "CHECK tether · clear Weight";
                return Aim(f,check,Centre,18.95f,due) with { ActionRequired=true,Immediate=true };
            }
            if (t>weightAt+10900 && weightAt>0 || firstRain!=0 && t>firstRain+5800)
                return new("CHECK · find charge and slides");
            long next=firstOrb+6000*(wave-1);
            if (wave<=2 && Soaks(f,wave))
            {
                if (firstOrb==0 || t>next+5650) return new("CHECK · confirm orb number");
                bool up=spawned==wave;
                if (wave==2 && !rain && !up)
                    return Aim(f,"Bait feathers · orb 2 next",Orb+new Vector2(0,-3),2,firstOrb+3800,soak:true);
                string text=wave==1 ? "Orb 1 · soak with tanks"
                    : rain && f.Floor.Active(11085) ? "Dodge rain · soak orb 2" : "Orb 2 · soak with tanks";
                // Tank contact can pop the orb immediately. A later Weight or Rain
                // still constrains the route, but never buys casting time on entry.
                // Bait north, then step west of the next orb to dodge Rain
                // without walking through the tank's contact point.
                var ball=OrbAt(f);
                var entry=Aim(f,text,ball,5.3f,up ? 0 : next,soak:true,preferred:ball-3*(wave==1 ? Vector2.UnitY : Vector2.UnitX));
                return entry.KeepMoving ? entry with { Immediate=true } : entry;
            }
            if (rain || spawned>=2)
            {
                if (f.Practice && Taker(f) && !roundedEast && t<firstRain+4600)
                {
                    if (f.Here.Y>90) return Aim(f,"Feathers · around east",new(111.5f,89),1.5f,firstRain+4600);
                    roundedEast=true;
                }
                return Aim(f,"Feathers · behind Ultima",North,2.25f,firstRain+7050);
            }
            if (taken && Taker(f))
                return Aim(f,"Bait feathers east · avoid orb",new(112,101),2,firstOrb+3800);
            bool nw=f.Practice || Soaks(f,2);
            var skip=nw ? SkipNW : SkipWest;
            if (popped>0)
            {
                // Losing the orb exclusion isn't a new bait. Finish leaving
                // Weight on the same side, including after a fast tank pop.
                bool soaked=Soaks(f,1);
                return Aim(f,"Bait feathers",soaked ? (orbPos??Orb)-3*Vector2.UnitY : skip,
                    soaked ? 7 : 2,firstOrb+3800);
            }
            string away=nw ? "Weight 3 · NW, skip orb" : "Weight 3 · west, skip orb";
            return Aim(f,away,skip,2,weightAt+2700);
        }

        Vector2 OrbAt(Frame f)
        {
            if (spawned<=popped) return Orb;
            foreach (var a in f.Actors)
                if (a.Id==orbId && !a.Dead) return a.Pos;
            return orbPos ?? Orb;
        }

        // Pick the lane once, including for the preview. Crossing the middle
        // while approaching it doesn't change the gap or the following bait.
        bool EastLane(Frame f,Vector2 from) => eastLane??=!f.Practice && from.X>101;
        Vector2 Gap(Frame f,Vector2 from) => new(EastLane(f,from) ? 109.5f : 90.5f,87.5f);

        Cue Lines(Frame f)
        {
            bool before=dashDue!=0 && !chargeDone && (f.T<dashDue || f.Floor.Active(11103));
            if (before || dashDue==0 && !slideDone && f.T<slideDue)
            {
                var wait=Aim(f,"North gap · wait for dash",North,3,before ? dashDue : slideDue);
                if (!before || slideDue<=dashDue || wait.To is not Vector2 from) return wait;
                var gap=Gap(f,from);
                if (!f.C.Previews) return wait;
                return Follow(f,wait,"After dash · gap",gap,5,f.Floor.LatestEnd(11103,11103,dashDue),crossDue,cross:true);
            }
            bool cross=!crossDone && f.T<crossDue;
            long slideEnd=secondSlideDue!=0 ? secondSlideDue : slideDue+2050;
            if (cross || !linesDone && slideDue!=0 && f.T<slideEnd || f.Floor.Active(11298))
            {
                return Aim(f,"Into gap · dodge cross + slide",Gap(f,f.Here),5,cross ? crossDue : slideEnd,cross:cross);
            }
            return Return(f);
        }

        Cue Return(Frame f)
        {
            if (purgeDue==0 && f.T>Math.Max(tetherDue,secondSlideDue)+6500) return new("CHECK · confirm Purge");
            if (purgeDue!=0 && f.T>purgeDue+11500) return new("CHECK · find Eye of the Storm");
            bool rain=lastRain!=0 || f.Floor.Active(11085);
            if (rain || purged)
            {
                if (f.Floor.Active(11085))
                {
                    const string dodge="Rain · clear of tank orb";
                    var shared=Aim(f,dodge,Regroup,2.5f,f.Floor.Due);
                    if (shared.To!=null) return shared;
                    return Aim(f,dodge,new(95.5f,96),5,f.Floor.Due);
                }
                return Aim(f,"NW inside Eye · avoid wind",Regroup,2.5f,purgeDue+11600);
            }
            string text=purgeDue>0 ? "Bait rain · avoid orb" : "Inside Eye · stay clear";
            Vector2 corner=EastLane(f,f.Here) ? new(109,94) : Regroup;
            return Aim(f,text,corner,2.3f,eyeDue>f.T ? eyeDue : purgeDue>0 ? purgeDue-700 : 0);
        }

        static Vector2 BurstLanding(Vector2 p,Vector2 origin) => p+15*Vector2.Normalize(p-origin);

        Cue? Active(Frame f)
        {
            long t=f.T;
            bool eye=eyeDue>t || f.Floor.Active(11090);
            if (Homing(t))
            {
                if (laser==0 || f.At(laser) is not Vector2 mark) return new("CHECK · avoid Homing target");
                if (laser==f.Me || Vector2.DistanceSquared(mark,f.Here)<20.25f)
                    return Aim(f,laser==f.Me ? "Homing on YOU · solo" : "Clear Homing target",f.Here,10,laserDue,
                        walk:WalkId.AnnihilationHoming);
                // Already clear: keep any other duty, not a bystander countdown.
            }
            if (plumeDue>t || f.Floor.Active(11105))
            {
                if (eye)
                {
                    long release=f.Floor.LatestEnd(11090,11090,eyeDue);
                    bool plumes=f.Floor.Active(11105);
                    if (plumes && (Vector2.DistanceSquared(f.Here,Centre)<100 || f.Floor.Safe(f.Here,.45f)))
                    {
                        var shared=Aim(f,"Inside Eye · clear of plumes",Centre,11.5f,release,flank:true);
                        if (shared.To!=null) return shared;
                    }
                    var wait=Aim(f,"Inside Eye edge · wait",Centre,11.4f,release,stage:true);
                    if (!plumes) return wait;
                    return Follow(f,wait,"After Eye · out",Centre,18.9f,release,plumeDue,flank:true);
                }
                if (!f.Floor.Active(11105)) return new("CHECK · out of inner plumes");
                return Aim(f,"Out of plumes · avoid front",Centre,18.9f,plumeDue,flank:true);
            }
            if (burstDue>0)
            {
                // The two lead-ins vary by a tick. Eye pins the snapshot to its first
                // second. Don't reinterpret an expired buff while the hit is in flight.
                if (t>=burstDue+200) return new("CHECK · confirm Burst") { ActionRequired=true };
                if (t<=burstDue) burstCovered=f.ImmuneAt(burstDue+(eyeDue==burstDue+2000 ? 0 : 200));
                if (burstCovered)
                    return Aim(f,eye ? "Knockback immune · inside Eye" : "Knockback immune",
                        Centre,eye ? 11.55f : 18.95f,eye ? eyeDue : burstDue);
                if (f.Find(8734) is not { Targetable:true } boss || !Inside(boss.Pos) || Vector2.DistanceSquared(boss.Pos,Centre)<.1f)
                    return new("CHECK · resist push into wall",Due:burstDue) { ActionRequired=true };
                var mark=boss.Pos+Vector2.Normalize(Centre-boss.Pos);
                var step=Aim(f,"Burst · aim push inward",mark,4,burstDue,burst:boss);
                if (step.MarkerOnly || step.To is not Vector2 launch) return step with { Due=burstDue,ActionRequired=true };
                if (step.KeepMoving) burstLaunch=launch;
                return TakeKnockback(f,step.Text,launch,BurstLanding(launch,boss.Pos),burstDue,step.Immediate);
            }
            if (cleaveDue>t) return Aim(f,"Behind Ultima · avoid cleave",Centre,eye ? 11.4f : 18.9f,eye ? eyeDue : cleaveDue,flank:true);
            if (eye)
            {
                if (homings==1 && bursts==0)
                    return Aim(f,"Inside Eye edge · plumes next",Centre,11.4f,eyeDue,stage:true);
                return Aim(f,"Inside Eye · avoid wind",Centre,11.4f,eyeDue);
            }
            if (Homing(t) && (!f.Floor.Safe(f.Here,.45f) || WindPulse(t)!=0))
            {
                var escape=Aim(f,"Dodge · clear Homing",f.Here,10,laserDue,walk:WalkId.AnnihilationHoming);
                if (escape.To!=f.Here) return escape;
            }
            return null;
        }

        Cue Follow(Frame f,Cue current,string label,Vector2 center,float radius,long release,long deadline,bool cross=false,bool flank=false)
        {
            if (!f.C.Previews || current.MarkerOnly || current.To is not Vector2 from || current.Bend!=null ||
                current.Due<=f.T+400 || release<=f.T+400 || deadline<=release) return current;
            // Use the same pocket as the actual move, starting where we're waiting.
            // A ring can't communicate a detour or an intervening unsafe snapshot.
            var next=Aim(f,label,center,radius,deadline,cross:cross,flank:flank,preview:(from,release));
            if (next.To is not Vector2 p || next.Bend!=null || next.MarkerOnly || Vector2.DistanceSquared(from,p)<1) return current;
            return current with { Later=p,After=label,PreviewAt=release };
        }

        Cue Aim(Frame f,string text,Vector2 center,float radius,long due,bool soak=false,bool cross=false,bool stage=false,bool flank=false,Actor? burst=null,
            (Vector2 From,long Release)? preview=null,Vector2? preferred=null,WalkId walk=WalkId.AnnihilationMove,Vector2? pickupFrom=null,bool isolate=false)
        {
            var here=preview?.From ?? f.Here;
            long at=preview?.Release ?? f.T;
            // Once a tank has popped it, the old blast no longer cuts off the route north.
            bool pending=popped switch
            {
                0 => weight==3 || firstOut || firstRain!=0,
                1 => firstRain!=0,
                2 => dashDue!=0,
                3 => secondLink || purgeDue!=0,
                _ => false
            };
            bool skip=!active && !soak && (spawned>popped || pending) && (purgeDue==0 || at<purgeDue+5500);
            var orb=skip || soak ? OrbAt(f) : Orb;
            long pulse=WindPulse(at);
            bool windSoon=pulse!=0 && pulse<=Math.Max(at+2500,due);
            var gust=windSoon && wind!=0 ? f.AtIncludingKO(wind) : null;
            if (windSoon && (gust is not Vector2 carrier || !Inside(carrier,34))) return new("CHECK · locate Searing Wind");
            bool pendingLaser=Homing(at);
            var homing=pendingLaser && laser!=f.Me ? f.At(laser) : null;
            bool push=burst!=null;
            var boss=burst ?? (flank ? f.Find(8734) : null);
            if (flank && (boss is not { Targetable:true } ultima || !float.IsFinite(ultima.Rotation)))
                return new("CHECK · find Ultima's facing");
            bool canLandInEye=push && boss is Actor src && Vector2.DistanceSquared(src.Pos,Centre)>22;
            var facing=Forward(boss?.Rotation ?? 0);
            bool staging=stage && plumeDue>eyeDue+200;
            bool ClearWalk(Vector2 p,Vector2? bend=null)
            {
                if (gust is Vector2 g)
                {
                    if (pulse>at)
                    {
                        if (Vector2.DistanceSquared(f.WalkAt(here,p,pulse,bend,depart:at),g)<210.25f) return false;
                    }
                    else
                    {
                        // With no reliable clock, only take a clear route or walk directly out.
                        var first=bend ?? p;
                        if (Vector2.DistanceSquared(here,g)<210.25f ? Vector2.Dot(here-g,first-here)<0 :
                            Segment(g,here,first)<14.5f) return false;
                        if (bend!=null && Segment(g,first,p)<14.5f) return false;
                    }
                }
                if (cross && !ClearCross(f.WalkAt(here,p,crossDue,bend,depart:at))) return false;
                // A staged stop is deliberately vacated after Eye and before the inner plumes.
                return f.Floor.TravelClear(here,p,at,bend,until:staging ? due : long.MaxValue,escaping:preview==null);
            }
            bool ClearCross(Vector2 p)
            {
                var r=p-Centre;
                return MathF.Abs(Vector2.Dot(r,crossAxis))>=5.5f && MathF.Abs(r.X*crossAxis.Y-r.Y*crossAxis.X)>=5.5f;
            }
            bool Legal(Vector2 p)
            {
                if (!Inside(p,18.95f)) return false;
                if (preview!=null ? !f.Floor.SafeAfter(p,at,.45f) :
                    !f.Floor.Safe(p,.45f,ignore:staging ? 11105u : 0u)) return false;
                if (skip && Vector2.DistanceSquared(p,orb)<42.25f || soak && Vector2.DistanceSquared(p,orb)<4) return false;
                if (gust is Vector2 g && Vector2.DistanceSquared(p,g)<210.25f || homing is Vector2 h && Vector2.DistanceSquared(p,h)<20.25f) return false;
                if (pendingLaser && laser==f.Me)
                    foreach (var a in f.Party)
                        if (!a.Dead && a.Id!=f.Me && Vector2.DistanceSquared(p,a.Pos)<20.25f) return false;
                var r=p-Centre;
                if (stage && (r.LengthSquared()<100 || r.LengthSquared()>130)) return false;
                if (cross && !ClearCross(p)) return false;
                if (boss is Actor b)
                {
                    var v=p-b.Pos;
                    if (flank && (v.LengthSquared()<1 || Vector2.Dot(v,facing)>.3f*v.Length())) return false;
                    if (push)
                    {
                        if (v.LengthSquared()<.6f) return false;
                        var end=BurstLanding(p,b.Pos);
                        if (!Inside(end,canLandInEye ? 11.4f : 18.5f) || !f.Floor.Safe(end,.45f) ||
                            gust is Vector2 g2 && Vector2.DistanceSquared(end,g2)<210.25f) return false;
                    }
                }
                return true;
            }
            bool Direct(Vector2 p) => !skip || Segment(orb,here,p)>=6.45f;
            bool Candidate(Vector2 p) => Legal(p) && (!Direct(p) || ClearWalk(p));
            if (pickupFrom!=null || isolate)
            {
                // A pickup must be reachable even if we move now. Once we own
                // the line, keep walking clear even if the hit is already late.
                float reach=pickupFrom!=null ? f.Reach(due) : 0;
                bool Landing(Vector2 p)
                {
                    if (p.Y<100 || pickupFrom!=null && Vector2.DistanceSquared(here,p)>reach*reach) return false;
                    // Pad new marks by one search step; keep clear feet still.
                    float room=p==here ? 3 : 3.25f;
                    foreach (var pc in f.Party)
                        if (pc.Id!=f.Me && !pc.Dead && Vector2.DistanceSquared(p,pc.Pos)<=room*room) return false;
                    return Legal(p) && Direct(p) && ClearWalk(p);
                }
                Cue Stop(Vector2 p) => new(text,p,Due:due,KeepMoving:p!=here,Rapid:true,Immediate:true)
                    { Walk=isolate ? walk : WalkId.AnnihilationPickup };
                if (f.Party.Count!=8) return new("CHECK tether");
                if ((pickupFrom==null || Segment(here,center,pickupFrom.Value)<.05f) && Landing(here)) return Stop(here);
                if (f.Previous is { Line:var last,Walk:var route } && last.Source==tetherSource &&
                    (route==WalkId.AnnihilationPickup ? isolate || last.Holder==holder : isolate && last.Duty==LineDuty.Owned) &&
                    f.Retain(route,out var previous) && (pickupFrom==null || Segment(previous,center,pickupFrom.Value)<.05f) &&
                    Landing(previous)) return Stop(previous);
                static int Offset(int i) => i%2==0 ? i/2 : -(i+1)/2;
                if (pickupFrom is Vector2 start)
                {
                    var line=start-center;
                    float span=line.Length();
                    var axis=line/span;
                    // Start at the perpendicular catch, then search both ways
                    // along the actual line, never farther than we can run.
                    float closest=Math.Clamp(Vector2.Dot(here-center,axis),0,span-1);
                    for (int i=0;i<=8*reach;i++)
                    {
                        float d=closest+Offset(i)*.25f;
                        if (d<=3.25f || d>span-1) continue;
                        var p=center+axis*d;
                        if (Landing(p)) return Stop(p);
                    }
                }
                else
                {
                    // Keep the usual south depth if possible. Party positions
                    // can veto a landing, never become a moving destination.
                    int n=(int)(radius*2);
                    for (int j=0;j<=2*n;j++)
                    {
                        float y=center.Y+Offset(j)*.5f;
                        for (int i=0;i<=2*n;i++)
                        {
                            var p=new Vector2(center.X+Offset(i)*.5f,y);
                            if (Landing(p)) return Stop(p);
                        }
                    }
                }
                return new("CHECK tether");
            }
            if (due<=at) due=0;
            long danger=f.Floor.DangerAt(here);
            if (danger>at && (due==0 || danger<due)) due=danger;
            if (gust is Vector2 gale && Vector2.DistanceSquared(here,gale)<210.25f && pulse>at && (due==0 || pulse<due)) due=pulse;
            if (Vector2.DistanceSquared(here,center)<=radius*radius && Legal(here)) return new(text,here,Due:due,Rapid:true) { Walk=walk };
            var to=preferred??center;
            Vector2? keptBend=null;
            bool SameGoal(Vector2 p) => (center!=Centre || f.Previous?.Due==due) &&
                Vector2.DistanceSquared(p,center)<=radius*radius && Legal(p);
            bool ClearBend(Vector2 p,Vector2 corner) => Segment(orb,here,corner)>=6.4f &&
                Segment(orb,corner,p)>=6.4f && Legal(corner) && ClearWalk(p,corner);
            // Holding off-centre or briefly gaining immunity clears the HUD's
            // previous walk. Keep the launch itself until its geometry changes.
            if (push && burstLaunch is Vector2 saved && Vector2.DistanceSquared(saved,center)<=radius*radius &&
                Legal(saved) && ClearWalk(saved)) to=saved;
            else if (!push && preview==null && f.Retain(walk,out var prior) &&
                SameGoal(prior) && Direct(prior) && ClearWalk(prior)) to=prior;
            else if (skip && preview==null && f.Previous is { To:Vector2 goal,Bend:Vector2 held,MarkerOnly:false } lastMove &&
                lastMove.Walk==walk && (lastMove.Due==0 || lastMove.Due>=at) && SameGoal(goal) &&
                Vector2.DistanceSquared(here,orb)>=42.25f && !Direct(goal) && ClearBend(goal,held))
            {
                to=goal;
                keptBend=held;
            }
            else
            {
                if (stage) to=Centre+Vector2.Normalize(here==Centre ? Regroup-Centre : here-Centre)*11;
                // A real hazard can displace the assignment. Use the first
                // clear offset, never re-rank it by travel time or distance.
                bool dodge=to==Centre || to==here;
                if (dodge || !Candidate(to))
                {
                    var origin=dodge ? NearestInDisc(here,center,radius-.35f) : to;
                    Vector2? Offset()
                    {
                        if (dodge && Candidate(origin)) return origin;
                        for (float r=.5f;r<=2*radius;r+=.5f)
                        {
                            int rays=(int)MathF.Ceiling(4*MathF.PI*r);
                            for (int i=0;i<rays;++i)
                            {
                                var p=origin+r*Forward(MathF.Tau*i/rays);
                                if (Vector2.DistanceSquared(p,center)<=radius*radius && Candidate(p)) return p;
                            }
                        }
                        return null;
                    }
                    if (Offset() is not Vector2 safe)
                    {
                        if (gust!=null && preview==null && radius<18.95f && !push && !flank && !stage)
                            return Aim(f,"Clear Searing Wind",Centre,18.95f,pulse,cross:cross);
                        string warning=push ? "CHECK · use knockback resist" : "CHECK · "+text;
                        return !dodge && Legal(to) ? new Cue(warning,to,Due:due) { MarkerOnly=true,ActionRequired=true }
                            : new(warning);
                    }
                    to=safe;
                }
            }
            var move=new Cue(text,to,Due:due,KeepMoving:true,Rapid:true,
                Immediate:pendingLaser && laserDue<=at ||
                    gust is Vector2 source && (pulse<=at || Segment(source,here,to)<14.5f && Vector2.DistanceSquared(here,source)>=210.25f))
                { Walk=walk };
            if (Direct(to)) return move;
            if (preview!=null) return new(text);
            // The blast can go off mid-path. If caught inside, exit radially; otherwise
            // take a clear tangent around it, even when both endpoints are dry.
            if (Vector2.DistanceSquared(here,orb)<42.25f)
            {
                var d=here-orb;
                if (Vector2.Dot(d,to-here)>=0 && ClearWalk(to)) return move;
                var exit=orb+Vector2.Normalize(d)*6.8f;
                return Legal(exit) && ClearWalk(exit) ? move with { To=exit,Immediate=true } : new("CHECK · clear orb first");
            }
            if (keptBend is Vector2 corner) return move.Via(corner);
            var side=Vector2.Normalize(here-orb)+Vector2.Normalize(to-orb);
            float angle=MathF.Atan2(side.X,side.Y);
            for (int i=0;i<24;i++)
            {
                var d=Forward(angle+(i%2==0 ? i/2 : -(i+1)/2)*(MathF.PI/12));
                for (float r=7;r<=13;r+=1)
                {
                    var p=orb+d*r;
                    if (ClearBend(to,p)) return move.Via(p);
                }
            }
            return new("CHECK · go around orb",to,Due:due) { MarkerOnly=true,ActionRequired=true };
        }
    }

    internal sealed class Suppression : IMechanic
    {
        private enum Job { Unknown, Song, Eruption, Gaol, Pillar, Other }

        private readonly record struct Pick(long T, uint Action, uint Source, uint Player, bool Targeted);
        private readonly List<Pick> picks = new(4);
        private readonly HashSet<uint> opening = new(), songs = new();
        private uint gaol, prison, pillar, crush, tether, tetherSource;
        private bool checkPass, mesoDone;
        private int wave, lasers, pillars;
        private long first, songAt, lockAt, fourth, rain, impact, laser, chase, lastPillar;
        private long firstBait, myBait, mySong, gaolAt;
        private long slide, back, meso, stack, purge;
        private bool songDone, released, crushed, ended, badMarks, plumesGone;
        private Vector2? rock, lastCircle, titan, tetherOrigin;
        private uint circleSource;
        private bool circleDisputed;
        private Vector2 axis;
        private int freeSpoke = -1, ahead = -1;

        // Only the opening snapshot is spread. A helper's target is normally a
        // location, not a party ID. Never choose between near-tied players.
        private static uint Bait(in Signal e, Frame f)
        {
            if (e.Target == f.Me || f.Seat(e.Target) >= 2) return e.Target;
            if (e.Pos is not Vector2 p) return 0;
            uint match = 0;
            for (int i = 2; i < 8; ++i)
            {
                uint id = f.Seats[i];
                if (f.At(id) is not Vector2 at) return 0;
                if (Vector2.DistanceSquared(p, at) > 4) continue;
                if (match != 0) return 0;
                match = id;
            }
            return match;
        }

        // Keep the helper identity beyond the puddle's lifetime. A conflicting
        // position retracts only that inference, not a player target or another
        // helper's independent evidence. Keep a withdrawn pick for merged casts.
        private void Select(in Signal e, Frame f)
        {
            bool dispute = e.Kind == Kind.Dispute;
            uint id = dispute ? 0 : Bait(e, f);
            bool targeted = id != 0 && id == e.Target;
            int i = 0;
            for (; i < picks.Count; ++i)
            {
                var old = picks[i];
                if (old.Source != e.Source || old.T != e.T || old.Action != e.Id || e.Source == 0) continue;
                if (old.Targeted || !dispute && !targeted) return;
                break;
            }
            var pick = new Pick(e.T, e.Id, e.Source, id, targeted);
            if (i < picks.Count) picks[i] = pick;
            else if (id != 0) picks.Add(pick);
            else return;

            opening.Clear();
            firstBait = myBait = 0;
            pillar = 0;
            foreach (var p in picks)
            {
                if (p.Player == 0) continue;
                if (p.Action == 11139) { pillar = p.Player; continue; }
                if (firstBait == 0) firstBait = p.T;
                if (p.Player == f.Me && myBait == 0) myBait = p.T;
                opening.Add(p.Player);
            }
        }

        private Job Mine(Frame f)
        {
            // A new personal selection is sufficient after a raise. Elimination
            // needs the entire spread, both Songs and the gaol from this life.
            if (gaol == f.Me && !badMarks && f.Witnessed(gaolAt)) return Job.Gaol;
            if (mySong != 0 && f.Witnessed(mySong)) return Job.Song;
            if (pillar != 0 && f.Witnessed(chase)) return pillar == f.Me ? Job.Pillar : Job.Other;
            if (badMarks || gaol == 0 || !f.Witnessed(gaolAt)) return Job.Unknown;
            if (myBait != 0 && f.Witnessed(myBait)) return Job.Eruption;
            // Three puddles in each of the first two waves include the future
            // gaol. Only two players continue baiting waves three and four.
            if (!f.Witnessed(firstBait) || !f.Witnessed(songAt) || songs.Count != 2 || songs.Contains(gaol) ||
                opening.Count - (opening.Contains(gaol) ? 1 : 0) != 2) return Job.Unknown;
            uint unmarked = 0;
            for (int i = 2; i < 8; ++i)
            {
                uint id = f.Seats[i];
                if (f.Seat(id) != i || (id != gaol && f.At(id) == null)) return Job.Unknown;
                if (songs.Contains(id) && opening.Contains(id)) return Job.Unknown;
                if (id == gaol || songs.Contains(id) || opening.Contains(id)) continue;
                if (unmarked != 0) return Job.Unknown;
                unmarked = id;
            }
            return unmarked == f.Me ? Job.Pillar : Job.Unknown;
        }

        public void Event(in Signal e, Frame f)
        {
            long t = e.T;
            switch (e.Kind, e.Id)
            {
                case (Kind.Cast, 11097):
                    if (first == 0) first = t;
                    break;
                case (Kind.Dispute, 11098 or 11139):
                    Select(e, f);
                    if (e.Id == 11139 && t == lastPillar && circleSource == e.Source)
                    {
                        circleDisputed = true;
                        lastCircle = null;
                    }
                    break;
                case (Kind.Cast, 11098):
                    if (first == 0) first = t;
                    wave = Math.Max(wave, Math.Clamp(1 + (int)((t - first + 800) / 2000), 1, 4));
                    if (wave == 1 && t - first < 600 && songAt == 0 && gaol == 0)
                        Select(e, f);
                    if (wave == 4 && fourth == 0) fourth = t;
                    break;
                case (Kind.Icon, 16):
                    if (e.Source == 0 || !songs.Add(e.Source)) break;
                    if (songAt == 0) songAt = t;
                    if (e.Source == f.Me) mySong = t;
                    break;
                case (Kind.Hit, 11115 or 11116):
                case (Kind.Gain, 292):
                    uint who = e.Kind == Kind.Gain ? e.Source : e.Target;
                    if (who != f.Me && f.Seat(who) < 2)
                    {
                        who = 0;
                        for (int i = 2; i < 8; ++i)
                            if (e.Has(f.Seats[i])) { who = f.Seats[i]; break; }
                    }
                    if (who == 0 || gaol == who) break;
                    if (gaol != 0) { badMarks = true; break; }
                    gaol = who;
                    gaolAt = t;
                    lockAt = e.Kind == Kind.Gain ? t : t + 4900;
                    break;
                case (Kind.Cast, 11138):
                case (Kind.Hit, 11083):
                case (Kind.Cast, 11150):
                    if (fourth == 0) fourth = t;
                    if (e.Id != 11138) songDone = true;
                    break;
                case (Kind.Timeline, 7738) when fourth != 0 && e.Base is 8722 or 8723:
                case (Kind.Cast, 11085) when fourth != 0:
                    if (rain == 0) rain = e.Kind == Kind.Cast ? t - 1500 : t;
                    break;
                case (Kind.Spawn, 8729):
                case (Kind.Cast, 11448):
                    prison = e.Source;
                    rock = e.Pos ?? rock;
                    if (e.Kind == Kind.Cast && impact == 0) impact = t + 7000;
                    break;
                case (Kind.Despawn, 8729) when prison != 0 && prison == e.Source:
                case (Kind.Lose, 292) when e.Source == gaol:
                case (Kind.Hit, 11448):
                    released = true;
                    break;
                case (Kind.Cast, 11139):
                    if (chase == 0) chase = t;
                    // A later circle steps towards its target; proximity to it
                    // is not evidence of who is being chased.
                    if (t - chase < 450 && (e.Target == f.Me || f.Seat(e.Target) >= 2 ||
                        (lasers == 1 && t - laser < 450) || (rain != 0 && Math.Abs(t - rain - 1940) < 450) ||
                        (first != 0 && Math.Abs(t - first - 10140) < 450)))
                        Select(e, f);
                    if (lastPillar == 0 || t - lastPillar > 500) ++pillars;
                    if (t != lastPillar || circleSource != e.Source)
                    {
                        circleSource = e.Source;
                        circleDisputed = false;
                        lastCircle = null;
                    }
                    if (!circleDisputed) lastCircle ??= e.Pos;
                    lastPillar = t;
                    break;
                case (Kind.Cast, 11140 or 11141 or 11142):
                    if (laser == 0 || t - laser > 1000) ++lasers;
                    laser = t;
                    break;
                case (Kind.Link, 4) when !mesoDone && e.Target != 0:
                    tetherOrigin = e.Pos ?? (e.Source == tetherSource ? tetherOrigin : null);
                    tetherSource = e.Source;
                    tether = e.Target;
                    checkPass = false;
                    if (meso == 0) meso = t + 5050;
                    break;
                case (Kind.Unlink, 4) when e.Source == tetherSource && tether != 0 && (e.Target == 0 || e.Target == tether):
                    checkPass = tether == f.Me;
                    tether = 0;
                    break;
                case (Kind.Hit, 11081):
                    mesoDone = true;
                    checkPass = false;
                    tether = 0;
                    break;
                case (Kind.Icon, 117) when !crushed:
                    crush = e.Source;
                    if (stack == 0) stack = t + 5100;
                    break;
                case (Kind.Cast, 11119 or 11120 or 11121):
                    if (slide == 0) slide = t;
                    if (e.Id != 11120 && e.Pos is Vector2 source && e.Rotation is float rotation)
                    {
                        titan = source;
                        axis = Forward(rotation);
                    }
                    break;
                case (Kind.Hit, 11119 or 11120 or 11121):
                case (Kind.Cast, 11298):
                    if (back == 0) back = t;
                    break;
                case (Kind.Hit, 11101):
                    crushed = true;
                    crush = 0;
                    stack = t;
                    break;
                case (Kind.Cast, 11143):
                    if (purge == 0) purge = t;
                    break;
                case (Kind.Hit, 11075) when purge != 0:
                    plumesGone = true;
                    break;
                case (Kind.Hit, 11143):
                    ended = true;
                    break;
            }
        }

        private static Vector2 Spoke(int i)
        {
            float angle = i * MathF.PI / 10;
            return Centre - 18.4f * new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        }

        // The drill shuffles all six spokes. Wait for a unique vacancy, rather
        // than assigning the human a bot's destination while it is en route.
        private int Fan(Frame f)
        {
            if (f.Practice && freeSpoke < 0)
            {
                int taken = 0;
                foreach (var a in f.Party)
                {
                    if (a.Id == f.Me || a.Dead || Inside(a.Pos, 15)) continue;
                    for (int i = 0; i < 6; ++i)
                        if (Vector2.DistanceSquared(a.Pos, Spoke(i)) < 9) taken |= 1 << i;
                }
                for (int i = 0; i < 6; ++i)
                    if (taken == (63 ^ (1 << i))) freeSpoke = i;
            }
            return f.Practice ? freeSpoke : f.Slot switch { Dps.R1 => 0, Dps.M1 => 1, Dps.M2 => 4, _ => 5 };
        }

        private static bool Prior(Frame f, WalkId id, long due, out Vector2 prior) =>
            f.Retain(id, out prior) && f.Previous is { KeepMoving: true, MarkerOnly: false } last &&
            (last.Due == due || id is WalkId.SuppressionOut or WalkId.SuppressionBack &&
                last.Line.Duty is LineDuty.Pass or LineDuty.Check && last.Due < due);

        // The clock labels the assignment, not a test of whether the player
        // can make it. Fetters are the one stop that precedes a later puddle.
        private static Cue Step(Frame f, string text, Vector2 goal, float slack, long due, float radius = 14.7f,
            long safeUntil = 0, Vector2? mark = null, Vector2? orbit = null, WalkId id = WalkId.SuppressionStep,
            (Vector2 Center, long Due)? splash = null)
        {
            bool Clear(Vector2 p) => Inside(p, radius) && Vector2.DistanceSquared(p, goal) <= slack * slack &&
                (splash == null || Vector2.DistanceSquared(p, splash.Value.Center) >= 12) && f.Floor.SafeAt(p, safeUntil, .45f);
            if (Clear(f.Here)) return new(text, f.Here, Due: due);

            long until = safeUntil > 0 ? safeUntil : long.MaxValue;
            bool escaping = !f.Floor.SafeAt(f.Here, safeUntil, .45f);
            Cue? Walk(Vector2 to, Vector2? corner = null) =>
                (splash is not { } shot || Vector2.DistanceSquared(shot.Center, f.WalkAt(f.Here, to, shot.Due, corner)) >= 12 &&
                    Segment(shot.Center, f.Here, to) >= Math.Min(MathF.Sqrt(12), Vector2.Distance(shot.Center, f.Here))) &&
                f.Floor.TravelClear(f.Here, to, f.T, corner, until: until, escaping: escaping)
                    ? new Cue(text, to, Due: due, KeepMoving: true, Rapid: true, Immediate: escaping || splash != null)
                        { Walk = id, Bend = corner }
                    : null;
            Cue? Route(Vector2 to)
            {
                if (Walk(to) is Cue straight) return straight;
                if (orbit is Vector2 p && Vector2.DistanceSquared(f.Here, p) > 12.25f &&
                    Segment(p, f.Here, to) < 3.5f)
                {
                    var side = Vector2.Normalize(new Vector2(to.Y - f.Here.Y, f.Here.X - to.X));
                    if (Vector2.Dot(p - f.Here, side) > 0) side = -side;
                    for (int sign = 1; sign >= -1; sign -= 2)
                    {
                        var corner = p + sign * 5 * side;
                        if (Inside(corner, 14.7f) && f.Floor.Safe(corner, .45f) &&
                            Segment(p, f.Here, corner) >= 3.45f && Segment(p, corner, to) >= 3.45f &&
                            Walk(to, corner) is Cue around) return around;
                    }
                }
                return null;
            }

            if (Prior(f, id, due, out var prior) && Clear(prior) && Route(prior) is Cue kept) return kept;
            var aim = mark ?? goal;
            bool known = Clear(aim);
            if (known && Route(aim) is Cue direct) return direct;
            // Only search for a dodge when the cast actually blocks us.
            // A safe assignment across a blocked lane stays a reference.
            if (f.Floor.Closest(f.Here, goal, slack, radius, due: safeUntil) is Vector2 near &&
                near != aim && Clear(near) && Route(near) is Cue dodge) return dodge;
            if (splash is { } tank && goal != tank.Center)
            {
                var edge = NearestInDisc(tank.Center + Vector2.Normalize(goal - tank.Center) * 3.55f, goal, slack - .01f);
                if (Clear(edge) && Walk(edge) is Cue clear) return clear;
            }
            if (slack <= 4.35f && (escaping || splash != null || f.Floor.Active(11139)))
            {
                for (int i = 0; i < 16; i++)
                {
                    var p = goal + Forward(i * MathF.PI / 8) * (slack - .1f);
                    if (Clear(p) && Walk(p) is Cue side) return side;
                }
            }
            return known ? new("CHECK · " + text, aim, Due: due) { MarkerOnly = true, ActionRequired = true }
                : new("CHECK · " + text) { ActionRequired = true };
        }

        private static Cue Check(Frame f, string text)
        {
            if (!f.Floor.Safe(f.Here, .4f) || !Inside(f.Here, 14.7f))
                return Step(f, text, Centre, 14.7f, f.Floor.Due, mark: f.Here);
            return new(text);
        }

        private Cue Opening(Frame f, Job job)
        {
            if (first == 0 && fourth == 0 && songAt == 0 && gaol == 0)
            {
                if (f.Floor.Active(11090) || f.Floor.Active(11105))
                    return Step(f, "Dodge first · then NW", Centre, 12, f.Floor.Due, 19);
                if (f.Age > 13400) return new("CHECK Eruption baits");
                if (f.SlotConflict) return CheckSlot;
                int spoke = Fan(f);
                if (spoke < 0)
                    return f.Age > 8900 ? new("CHECK open NW fan spot") :
                        Step(f, "NW · find open spot", Clock(7, 13), 4, f.Start + 11800, 19);
                var spread = Step(f, "NW fan · spread", Spoke(spoke), 1.1f, f.Start + 11800, 18.9f);
                return f.C.Previews && !spread.MarkerOnly && spread.To is Vector2 fan && spread.Due > f.T + 400 &&
                    f.Floor.SafeAfter(Centre, spread.Due, .45f) &&
                    f.Floor.TravelClear(fan, Centre, spread.Due)
                    ? spread with { Later = Centre, After = "Bait inward" } : spread;
            }
            if ((first != 0 && f.T > first + 11200) || (fourth != 0 && f.T > fourth + 4500))
                return Check(f, "CHECK Rain / gaol");
            if (wave < 2 && gaol == 0 && fourth == 0 && first != 0 && f.T < first + 2350)
                return Step(f, job == Job.Song ? "In · then Song SW" : "In · bait Eruption", Centre, 1.2f, first + 2000);

            bool song = job == Job.Song;
            bool west = song || (f.Practice && job == Job.Pillar);
            if (west && !songDone && (fourth == 0 || f.T - fourth < 400))
            {
                long due = songAt != 0 ? songAt + 5200 : first + 6100;
                if (f.T > due + 500) return Check(f, "CHECK Song · exit SW");
                Vector2 sw = f.Practice ? new(92, 110) : new(90.5f, 110);
                return Step(f, song ? "Song · SW behind tanks" : "Pillar · with Songs SW", sw, 1.1f, due);
            }
            if (job == Job.Unknown)
                return Check(f, f.Practice ? "CHECK · Song/Pillar SW, baits SE" : "CHECK · Song SW, others SE");
            if (fourth == 0)
            {
                if (first == 0 || f.T - first > 7000) return Check(f, "CHECK Eruption count");
                bool third = wave >= 3;
                string text = job switch
                {
                    Job.Gaol => "Gaol · drop SE",
                    Job.Pillar => "Pillar · through SE",
                    _ => third ? "Eruption · last bait SE" : "Eruption · through mid"
                };
                return Step(f, text, third ? new(108.6f, 108.6f) : new(102, 102), third ? 1.2f : 2.4f,
                    first + (third ? 6000 : 4000));
            }
            if (job == Job.Gaol && !released)
            {
                // Fetters precede the fourth hit. Never ask a free player to
                // stand still in an earlier puddle, or after a missed lock.
                if (f.T > lockAt + 300) return Check(f, "CHECK fetters · dodge");
                var place = Step(f, "Gaol · lock SE", new(108.6f, 108.6f), 2, lockAt, safeUntil: lockAt);
                return place.To == f.Here ? new("Gaol · stay SE for lock", Due: lockAt) : place;
            }
            if (west && f.Practice)
                return Step(f, song ? "Song · bait Rain SW" : "Pillar · bait Rain SW", new(92, 110), 2, fourth + 2150);
            bool east = f.Practice || job == Job.Pillar;
            Vector2 exit = east ? new(112.5f, 98) : new(99, 112.8f);
            return Step(f, job == Job.Pillar ? "Pillar · exit east" : song ? "Exit Song · dodge cone" : "Exit Eruption · dodge cone",
                exit, 3, fourth + 2200);
        }

        private Cue Kite(Frame f)
        {
            // Six circles, each pursuing the player by at most three yalms.
            // Keep them across the arena from the rescue and off the plume rim.
            Vector2 aim = f.Practice
                ? pillars < 1 ? new(88, 98) : pillars < 4 ? new(96, 93) : new(106, 95)
                : pillars < 1 ? new(112, 94) : pillars < 3 ? new(101, 88) : new(92, 92);
            if (pillars >= 1 && lasers == 1 && f.T - laser < 3000 && !f.Floor.Safe(aim, .45f))
                aim = f.Practice ? new(96, 93) : new(99, 91.5f);
            long due = lastPillar != 0 ? lastPillar + 1000 : rain + 1940;
            // Once chased off this mark, don't turn back as soon as we leave
            // its arrival area. The next real Pillar starts a new interval.
            if (ahead != pillars || lastCircle == null)
            {
                var cue = Step(f, f.Practice ? "Pillar · west to north" : "Pillar · east to NW", aim, 2.4f, due);
                if (cue.To != f.Here || lastCircle is not Vector2 p || Vector2.DistanceSquared(f.Here, p) >= 49)
                    return cue;
                ahead = pillars;
            }
            Vector2 next = f.Practice
                ? pillars < 4 && f.Floor.Active(11140) ? new(100, 92) : new(106.7f, 100)
                : pillars < 3 ? new(92, 92) : new(90, 99);
            return Step(f, "Pillar · keep ahead", next, 1.5f, due);
        }

        private static readonly Vector2 EastB = new(106.8f, 100.17f), Four = new(107.5f, 105.3f);
        private static bool EastRoute(Frame f) => !f.Practice && f.C.NA;
        private static Vector2 BaitStack(Frame f) => f.Practice ? new(106.7f, 100) : f.C.NA ? EastB : new(105, 105);

        private Cue BreakGaol(Frame f, Vector2 pos)
        {
            string text = f.Floor.Active(11085) ? "Break gaol · dodge Rain" : "Break gaol · avoid laser";
            float range = f.Ranged ? 24 : 4.35f;
            // Break until release. Being on the wrong side of a future
            // regroup is not a reason to stop attacking or cross a laser.
            var mark = f.Ranged ? f.Here : NearestInDisc(BaitStack(f), pos, range - .4f);
            return Step(f, text, pos, range, impact, mark: mark, id: WalkId.SuppressionBreak);
        }

        private Cue Rescue(Frame f, Job job)
        {
            long start = chase != 0 ? chase : rain != 0 ? rain + 1940 : laser != 0 ? laser - (lasers - 1) * 4150 : impact - 5900;
            bool chasing = pillars < 6 && lasers < 3 && f.T < start + 5700;
            if (chasing && job == Job.Pillar) return Kite(f);
            if (chasing && job == Job.Unknown) return Check(f, "CHECK Pillar · break gaol");
            if (f.T > start + 10500) return Check(f, "CHECK Landslide bait");
            var gaolActor = f.Find(8729);
            if (gaolActor is { Targetable: true } a) rock = a.Pos;
            bool breaking = !released && job != Job.Gaol && (impact != 0 ? f.T < impact + 450 : gaolActor is { Targetable: true });
            if (breaking && rock is Vector2 pos)
            {
                var hit = BreakGaol(f, pos);
                if (hit.To != null && !hit.MarkerOnly || f.Ranged) return hit;
                var dodge = Step(f, "Dodge · then break gaol", pos, 11, f.Floor.Due, mark: f.Here);
                return dodge.To != null && dodge.KeepMoving ? dodge : hit;
            }
            if (lasers == 0 && chase == 0 && !released)
            {
                if (f.Practice && job == Job.Eruption)
                    return Step(f, "Dodge Rain · to gaol", new(106, 95), 4, rain + 1940);
                // Stay south while the last Eruption cuts off the B side.
                bool puddle = f.Floor.Active(11098);
                Vector2 approach = EastRoute(f) && !puddle ? NearestInDisc(EastB, rock ?? new(108.6f, 108.6f), 3.95f) : new(105, 109);
                return Step(f, "Dodge Rain · to gaol", approach, puddle ? 9 : 4, rain + 1940);
            }
            long due = lasers == 2 ? laser + 4100 : start + 8250;
            string text = f.Floor.Active(11085) ? "Dodge Rain · regroup" : EastRoute(f) ? "B · bait Landslide" : "Stack · bait Landslide";
            var regroup = Step(f, text, BaitStack(f), 1.1f, due, orbit: f.Floor.Active(11139) ? lastCircle : null);
            if (!regroup.MarkerOnly && regroup.To != null) return regroup;
            // Re-evaluate every frame: leave as soon as the crossing will be
            // clear at impact, not necessarily when the cast bar disappears.
            if (Inside(f.Here, 14.7f) && f.Floor.Safe(f.Here, .45f))
                return new("Wait clear · then regroup", f.Here);
            var escapeCue = Step(f, "Dodge · then regroup", Centre, 14.7f, f.Floor.Due, mark: f.Here);
            if (escapeCue.To != null && !escapeCue.MarkerOnly) return escapeCue;
            return new("CHECK · dodge before regroup");
        }

        private Cue Handoff(Frame f, Cue step)
        {
            if (f.T >= meso + 450 || tether != f.Me && !checkPass) return step;
            // Decorate the selected walk, including an emergency dodge. Neither
            // reaching its destination nor losing the link proves a tank caught it.
            var duty = checkPass ? LineDuty.Check : LineDuty.Pass;
            return (step with {
                Text = (checkPass ? "CHECK tank handoff · " : "PASS TO TANK · ") + step.Text,
                Due = step.Due > f.T && step.Due < meso ? step.Due : meso,
                Immediate = true
            }).WithLine(duty, tetherSource, tether, tetherOrigin);
        }

        private Vector2 FirstLane(Vector2 bait, bool east)
        {
            if (titan is not Vector2 source) return bait;
            var line = source + axis * Vector2.Dot(bait - source, axis);
            float offset = Vector2.DistanceSquared(line, bait);
            return offset < 36 && (!east || offset > 1) ? line : bait;
        }

        private Cue SlidePosition(Frame f)
        {
            Vector2 bait = BaitStack(f);
            bool east = EastRoute(f);
            if (slide == 0 && back == 0)
            {
                if (stack != 0 || (meso != 0 && f.T > meso - 4400) || (lasers >= 3 && f.T > laser + 700))
                    return Check(f, "CHECK Slide · stack Crush");
                string gather = east ? "B · bait Landslide" : "Stack · bait Landslide";
                var prebait = Step(f, gather, bait, 1, east && laser == 0 ? 0 : laser + 3000);
                return east ? prebait with { Immediate = true } : prebait;
            }
            long turn = back != 0 ? back : slide + 2200;
            long resolve = stack != 0 ? stack : turn + 3550;
            if (crushed)
            {
                if (f.T > resolve + 3500) return Check(f, "CHECK final Rain");
                if (f.Floor.Rain)
                    return Step(f, "Dodge Rain · stay inside", Centre, 8.3f, f.Floor.Due, 8.3f, mark: f.Here);
                return Step(f, east ? "B · bait Rain inside" : "Bait Rain · inside plumes",
                    bait, east ? 1.1f : 2.6f, resolve + 2250, 8.3f);
            }
            if (back == 0)
            {
                if (f.T > turn + 450) return Check(f, "CHECK first Slide · wait for return");
                string outward = east
                    ? crush == f.Me ? "4 · Crush on you" : "4 · dodge Landslide"
                    : crush == f.Me ? "OUT · Crush on you" : "Landslide OUT · together";
                var dodge = Step(f, outward, east ? Four : bait + new Vector2(1, 5), east ? 1.1f : 3, turn,
                    id: WalkId.SuppressionOut);
                if (dodge.MarkerOnly || dodge.To is not Vector2 stop)
                {
                    var escape = Step(f, "Dodge Slide + laser", bait, 9, turn);
                    return escape.KeepMoving ? escape : dodge;
                }
                if (!east) return dodge;
                dodge = dodge with { Immediate = true };
                if (!f.C.Previews || titan == null || turn <= f.T) return dodge;
                var next = FirstLane(bait, true);
                if (Inside(next, 14.7f) && f.Floor.SafeAfter(next, turn, .45f) && f.Floor.TravelClear(stop, next, turn))
                    dodge = dodge with { Later = next, After = "Back B · Crush", PreviewAt = turn };
                return dodge;
            }
            if (f.T > resolve + 450) return Check(f, "CHECK Crush · final Rain");
            bool second = f.T < turn + 2050 || f.Floor.Active(11298);
            // Return as soon as the first lane opens, even in the packet gap.
            if (second && titan != null) bait = FirstLane(bait, east);
            else if (second && !f.Floor.Active(11298))
                return Check(f, "CHECK second Slide · back in");
            string text = east
                ? crush == f.Me ? "Back B · Crush on you" : second ? "Back B · stack Crush" : "Share Flaming Crush"
                : second ? "Back IN · stack Crush" : crush == f.Me ? "Crush on you · stack" : "Stack Flaming Crush";
            long due = second ? turn + 2000 : resolve;
            bool share = !second && crush != 0 && crush != f.Me;
            float slack = share ? 3.3f : east ? 1.1f : second ? 1.6f : 3.3f;
            var id = second ? WalkId.SuppressionBack : WalkId.SuppressionStep;
            var cue = Step(f, text, bait, slack, due, id: id);
            if (east && (cue.MarkerOnly || cue.To == null))
            {
                var escape = Step(f, "Dodge · then B", bait, 9, due);
                if (escape.KeepMoving) cue = escape;
            }
            if (tether != 0 && tether != f.Me && f.T < meso + 450 && f.T >= meso - 1200 && f.At(tether) is Vector2 holder &&
                cue.To is Vector2 to && Segment(holder, f.Here, to) < MathF.Sqrt(12))
            {
                // The tank can clip one edge of B without taking away the
                // whole return. Never widen this correction to a different lane.
                cue = Step(f, text, bait, slack, due, id: id, splash: (holder, meso));
                if (cue.MarkerOnly || cue.To == null)
                    return new("CHECK tank tether · stay clear", Due: Math.Min(due, meso)) { ActionRequired = true };
            }
            if (share && cue.To is Vector2 stopAt && !cue.MarkerOnly &&
                (f.At(crush) is not Vector2 target || Vector2.DistanceSquared(stopAt, target) > 3.3f * 3.3f))
                cue = cue with { Text = "CHECK Crush · " + cue.Text, ActionRequired = true };
            return east ? cue with { Immediate = true } : cue;
        }

        public Cue? Read(Frame f)
        {
            if (ended || f.Status(f.Me, 292) != 0) return null;
            if (purge != 0)
            {
                if (f.T > purge + 4600) return null;
                float radius = plumesGone ? 14.7f : 8.3f;
                if (f.Floor.Rain && !f.Floor.Safe(f.Here, .45f))
                    return Handoff(f, Step(f, "Dodge Rain · stay inside", Centre, radius, f.Floor.Due, radius));
                if (!plumesGone && !Inside(f.Here, radius))
                    return Handoff(f, Step(f, "Inside the plume ring", Centre, radius, f.Floor.Due, radius));
                return null;
            }
            if (slide != 0 || back != 0 || meso != 0 || stack != 0 || lasers >= 3) return Handoff(f, SlidePosition(f));
            var job = Mine(f);
            if (rain != 0 || impact != 0 || laser != 0 || chase != 0 || released) return Rescue(f, job);
            return Opening(f, job);
        }
    }

    internal sealed class Finale : IMechanic
    {
        static readonly Vector2 Mid=new(96.5f,97.5f), NW=new(89.5f,89.5f);
        static readonly Vector2 EdgeN=new(100,82.5f), EdgeNW=new(92,84.5f);
        static readonly Vector2 Landing=new(109.2f,109.2f);
        static bool NorthRoute(Frame f) => !f.Practice && f.C.NA;
        // Viscous hit 266–625 ms after the third cast START in the clears.
        // Bound a lost effect packet without spending the entire dodge window.
        const int ShareLimit=800;
        const int TornadoDelay=2100;
        Vector2? boomOrigin, boomLaunch;
        long boomDue, pushed=-1, south=-1, north=-1, triple=-1;
        long healthRevision;
        Recovery recovery;
        bool hurt, recovered, boomCovered;
        uint partyOrb;
        readonly HashSet<uint> spentOrbs=new();

        enum Primal { None, Garuda, Ifrit, Titan }
        enum Zone { Stack, Wheel, Tornado, Cyclones }
        Primal first, active, next;
        int seen;
        bool finished, shared, baited, located, charged, waitRain, rainBaited;
        long last, expectBy, wheelDue, tornadoDue, puddleAt=-1, puddleEnd;
        long wheelHit=-1, viscousDue;
        uint viscous;
        Vector2? wheel;
        Cue? wheelPlan;
        int puddles;

        public void Event(in Signal e,Frame f)
        {
            if(e.Kind is not (Kind.Cast or Kind.Hit)) return;
            bool hit=e.Kind==Kind.Hit;
            if(active==Primal.None && triple<0) {
                if(e.Id is 11147 or 11144 && pushed<0) {
                    if(e.Id==11144 || boomDue==0) boomOrigin=e.Pos??f.At(e.Source);
                    if(e.Id==11144) {
                        if(hit) pushed=e.T;
                        else if(boomDue==0) boomDue=e.T+4000;
                    }
                    return;
                }
                if(hit && e.Id==11145) {
                    // Any burst proves Boom resolved, but only the orb's position
                    // identifies an east soak. A victim can be up to 8y away.
                    if(pushed<0) pushed=e.T;
                    if(e.Source!=0) spentOrbs.Add(e.Source);
                    if((e.Pos??f.At(e.Source)) is not Vector2 p || !Inside(p) || p.X<=100 || p.Y==100) return;
                    if(p.Y<100) {
                        if(north<0) north=e.T;
                    } else if(south<0) {
                        south=e.T;
                        partyOrb=0;
                        // The effect callback still has the previous party snapshot.
                        healthRevision=f.HealthRevision;
                    }
                    return;
                }
                if(hit && e.Id==11151) { triple=e.T; return; }
            }

            if(e.Id==11085) {
                waitRain=false;
                rainBaited=true;
                return;
            }
            if(e.Id==11130 && hit) {
                // A split packet from the preceding summon cannot release Garuda's stack.
                if(active==Primal.Garuda && wheelHit>=0 && e.T>=wheelHit ||
                    active==Primal.Ifrit && baited || active==Primal.Titan && (NorthRoute(f)?puddles==3:puddles>0)) shared=true;
                return;
            }
            Primal primal=e.Id switch {
                11475 or 11086 or 11087 or 11093 => Primal.Garuda,
                11476 or 11097 or 11098 or 11103 or 11102 => Primal.Ifrit,
                11477 or 11108 or 11109 or 11152 => Primal.Titan,
                _ => Primal.None
            };
            if(primal==Primal.None) return;
            if(primal!=active) {
                int bit=1<<(int)primal;
                if((seen&bit)!=0) return; // late effects from an earlier summon
                seen|=bit;
                active=primal;
                if(first==Primal.None) first=primal;
                next=(first,active) switch {
                    (Primal.Garuda,Primal.Garuda) or (Primal.Titan,Primal.Titan) => Primal.Ifrit,
                    (Primal.Ifrit,Primal.Ifrit) or (Primal.Titan,Primal.Ifrit) => Primal.Garuda,
                    (Primal.Garuda,Primal.Ifrit) or (Primal.Ifrit,Primal.Garuda) => Primal.Titan,
                    _ => Primal.None
                };
                if((seen&(1<<(int)next))!=0) next=Primal.None;
                // Only Garuda's Rain and its actual Wheel anchor carry into the next summon.
                finished=shared=baited=located=charged=false;
                wheelDue=tornadoDue=puddleEnd=0;
                viscous=0;
                puddleAt=-1;
                puddles=0;
                // A late snapshot may recover this; never execute the dodge by time.
                expectBy=e.T+(hit?0:2000)+(active==Primal.Titan?2200:4300)+1100;
            }
            last=e.T;
            switch(e.Id) {
                case 11086:
                    if(wheelHit>=0) {
                        wheel??=e.Pos??f.At(e.Source);
                        break;
                    }
                    wheel=e.Pos??wheel??f.At(e.Source);
                    if(hit) {
                        wheelHit=e.T;
                        if(tornadoDue==0) tornadoDue=e.T+TornadoDelay;
                    } else if(wheelDue==0) wheelDue=e.T+3000;
                    break;
                case 11087 when hit:
                    if(wheelHit>=0 ? e.T>=wheelHit : wheelDue>0 && e.T>=wheelDue) tornadoDue=-1;
                    break;
                case 11093:
                    if(!rainBaited) waitRain=true;
                    finished=true;
                    break;
                case 11097: case 11108:
                    // If the summon itself was missed, don't grant another full
                    // preparation window from the visual. It isn't a bait.
                    expectBy=Math.Min(expectBy,e.T+(hit?0:1100));
                    break;
                case 11098: case 11103:
                    waitRain=false;
                    baited=true;
                    if(hit && e.Id==11103) charged=true;
                    if(hit || (e.Id==11098 && e.Pos!=null)) located=true;
                    break;
                case 11109 when !hit:
                    waitRain=false;
                    // Eight helpers can describe one bait. Hits and Titan's visual
                    // are NOT the next bait, even when the next set is due.
                    if(puddleAt<0 || e.T-puddleAt>1200) {
                        // A missing wave makes the alternating side ambiguous.
                        puddles=NorthRoute(f) && puddleAt>=0 && e.T-puddleAt>4000 ? 4 : puddles+1;
                        puddleAt=e.T;
                        located=false;
                    }
                    // A duplicate from one helper does not restart its cast.
                    puddleEnd=f.Floor.LatestEnd(11109,11109,puddleAt+3000);
                    located|=e.Pos!=null;
                    break;
                case 11102: case 11152:
                    finished=true;
                    break;
            }
        }

        // ActionEffect can precede the HP update. Seeing full bars before the
        // first dip is not a heal. Once recovered, do not flip back mid-run.
        enum Recovery { Unknown, Waiting, Ready }
        Recovery ObserveRecovery(Frame f)
        {
            if(healthRevision==f.HealthRevision) return recovery;
            healthRevision=f.HealthRevision;
            bool complete=true, low=false;
            for(int i=2;i<8;i++) {
                uint id=f.Seats[i];
                if(id==0 || f.Seat(id)!=i) { complete=false; continue; }
                // A real zero is evidence of damage even before the KO flag.
                // An absent bar is neither evidence of damage nor recovery.
                if(f.KnockedOut(id)) { hurt=true; complete=false; continue; }
                float hp=f.Health(id);
                if(!(hp>0)) complete=false;
                else if(hp<.9f) low=true;
            }
            hurt|=low;
            recovery=!complete ? Recovery.Unknown : hurt && !low ? Recovery.Ready : Recovery.Waiting;
            return recovery;
        }

        static bool Clear(Frame f,Vector2 p) => Inside(p,19) && f.Floor.Safe(p,.45f);

        static bool Aligned(Frame f,Vector2 origin,Vector2 p,out Vector2 end)
        {
            end=default;
            Vector2 v=p-origin;
            if(v.LengthSquared()<1 || !Clear(f,p)) return false;
            end=p+Vector2.Normalize(v)*10;
            return Vector2.DistanceSquared(end,Landing)<=4 && Clear(f,end);
        }

        // Rank only to acquire a soak. Keep following that actor, not its
        // old position, and retire burst sources even before they despawn.
        Vector2? PartyOrb(Frame f,bool goNorth)
        {
            Vector2 quadrant=goNorth ? new(Landing.X,200-Landing.Y) : Landing;
            Actor? best=null;
            float nearest=float.MaxValue;
            foreach(var a in f.Actors) {
                if(a.Base!=0x2220 || a.Id==0 || a.Dead || spentOrbs.Contains(a.Id) ||
                    a.Pos.X<=100 || a.Pos.Y==100 || (a.Pos.Y<100)!=goNorth ||
                    !Clear(f,a.Pos) || !f.Floor.TravelClear(f.Here,a.Pos,f.T)) continue;
                if(a.Id==partyOrb) return a.Pos;
                float d=Vector2.DistanceSquared(quadrant,a.Pos);
                if(d<nearest) { nearest=d; best=a; }
            }
            if(best is not Actor chosen) return null;
            partyOrb=chosen.Id;
            return chosen.Pos;
        }

        Cue? Boom(Frame f)
        {
            if(pushed<0) {
                if(boomDue>0 ? f.T>boomDue+500 : f.Age>14000)
                    return f.Age<21000 ? new Cue("CHECK • Boom knockback SE"){ActionRequired=true} : null;
                if(boomDue==0 || f.T<=boomDue) boomCovered=f.ImmuneAt(boomDue==0 ? f.T : boomDue);
                if(boomCovered)
                    return new Cue("CHECK • knockback immune · adjust SE",Due:boomDue){ActionRequired=true};
                if(boomOrigin is not Vector2 origin || !Inside(origin) || origin==Landing)
                    return new Cue("CHECK • locate Boom",Due:boomDue){ActionRequired=true};
                Vector2 launch=f.Here;
                if(!Aligned(f,origin,launch,out var end)) {
                    if(boomLaunch is Vector2 saved && Aligned(f,origin,saved,out end)) launch=saved;
                    else {
                        launch=origin+Vector2.Normalize(Landing-origin)*3;
                        if(!Aligned(f,origin,launch,out end))
                            return new Cue("CHECK • line up SE knockback",Due:boomDue){ActionRequired=true};
                    }
                    boomLaunch=launch;
                }
                return TakeKnockback(f,"Stack SE • take knockback",launch,end,boomDue);
            }
            if(north>=0) return f.T-north<23000 ? Group(f,"Regroup near mid",Mid) : null;
            if(f.T-pushed>20000) return null;
            bool goNorth=south>=0;
            if(goNorth && !recovered) {
                var state=ObserveRecovery(f);
                if(Vector2.DistanceSquared(f.Here,Landing)>36 || !Clear(f,f.Here))
                    return new Cue("CHECK • regroup before NE"){ActionRequired=true};
                if(state!=Recovery.Ready) {
                    var nextOrb=f.C.Previews ? PartyOrb(f,true) : null;
                    return state==Recovery.Unknown
                        ? new Cue("CHECK • regroup before NE",Later:nextOrb,After:"Next • NE orb"){ActionRequired=true}
                        : new Cue("Wait SE • stay together",f.Here,nextOrb,"Next • NE orb");
                }
            }
            if(PartyOrb(f,goNorth) is not Vector2 target)
                return new Cue(goNorth?"CHECK • share NE orb":"CHECK • locate party orb"){ActionRequired=true};
            if(goNorth) recovered=true;
            return new Cue(goNorth?"Sprint together • NE orb":"Share SE orb",target,Arrival:.8f,
                KeepMoving:!Clear(f,f.Here),Rapid:true);
        }

        public Cue? Read(Frame f)
        {
            if(active==Primal.None) {
                if(triple<0) return Boom(f);
                return f.T-triple<9000 ? Group(f,"Viscous • stack near mid",Mid) : null;
            }
            if(f.T-last>13000) return null;
            if(!finished && f.T>=expectBy && wheelDue==0 && tornadoDue==0 && !baited && puddles==0)
                return new Cue("CHECK • missing primal bait");
            // Garuda can jump during the next summon. Stay put until the actual
            // Feather Rain snapshot, not Aerial Blast or the summon animation.
            if(f.Floor.Active(11085)) { rainBaited=true; waitRain=false; }
            if(waitRain) {
                if(f.T-last>9000) return new Cue("CHECK • dodge Feather Rain together");
                return Group(f,"Stack • bait Feather Rain",WheelIn);
            }
            Primal stage=finished?next:active;
            if(stage==Primal.None)
                return f.Floor.Active(11085) && !Clear(f,f.Here) ? f.Floor.Dodge(f,"Dodge Feather Rain",f.Here,7) : null;
            if(finished && f.T-last>8500) return new Cue("CHECK • next summon");
            bool opening=first==stage;
            switch(stage) {
                case Primal.Garuda:
                    if(!finished && tornadoDue!=0) {
                        if(wheel==null || (tornadoDue>0 && f.T>tornadoDue+500)) return new Cue("CHECK • stack inside Tornado");
                        var move=AfterWheel(f);
                        // A HOLD reports the player's feet, not a replacement mark.
                        if(!shared && tornadoDue>0 && !move.ActionRequired && (move.KeepMoving || move.Later!=null)) wheelPlan=move;
                        return !f.C.Previews && move.Later!=null ? move with { Later=null, After="", PreviewAt=0 } : move;
                    }
                    if(wheelDue>0 && (wheel==null || f.T>wheelDue+400)) return new Cue("CHECK • Wheel out, then in");
                    var outside=Group(f,wheelDue>0?"Wheel OUT • then in":opening?"Out • Garuda > Ifrit > Titan":"Garuda • stack outside Wheel",
                        (wheel??Centre)-new Vector2(6.7f,6.7f),Zone.Wheel,wheelDue);
                    if(wheelDue<=f.T) return outside;
                    if(!outside.MarkerOnly && outside.To is Vector2 from &&
                        AfterWheel(f,from) is { ActionRequired:false, To:Vector2 ring } preview) {
                        wheelPlan=preview;
                        return f.C.Previews ? outside with { Later=ring, After=preview.Text, PreviewAt=wheelDue } : outside;
                    }
                    wheelPlan=null;
                    return outside;
                case Primal.Ifrit:
                    if(!finished && baited) return located ? Group(f,shared?"Stack NW":"NW • dodge + Viscous stack",NW,charged?Zone.Stack:Zone.Cyclones)
                        : new Cue("CHECK • dodge Eruptions + Cyclones");
                    return Group(f,f.Floor.Active(11085)?"Dodge feathers • stack":opening?"Bait • Ifrit > Garuda > Titan":"Ifrit • bait together",
                        rainBaited?new Vector2(100,96.5f):Mid);
                default:
                    if(!finished && puddles>0 && (!located || puddles>3 || (puddles<3 && f.T-puddleAt>4000)))
                        return new Cue("CHECK • follow Weight baits");
                    if(NorthRoute(f)) return NorthWeights(f,opening);
                    if(!finished && puddles>0) {
                        return puddles switch {
                            1 => NextWeight(f,Group(f,"Weight 1 • right together",Mid),NW,"On Weight 2 bait",puddleEnd),
                            2 => NextWeight(f,Group(f,"Weight 2 • left + stack",NW),Mid,"On Weight 3 bait",puddleEnd),
                            _ => Group(f,shared?"Weight 3 • right together":"Weight 3 • right + stack",Mid)
                        };
                    }
                    return Group(f,f.Floor.Active(11085)?"Dodge feathers • NW":opening?"Bait NW • Titan > Ifrit > Garuda":"Titan • bait NW",NW);
            }
        }

        Vector2 WheelIn => (wheel??Centre)-new Vector2(4.2f,4.2f);
        const float Share=3.45f;

        // The three Viscous debuffs share one status. Only the one about to
        // expire matters; never chase a future carrier or follow one into fire.
        Vector2? Carrier(Frame f,out long due,long? at=null)
        {
            due=0;
            if(shared || finished || active==Primal.None) return null;
            // Once observed, a missing status snapshot is not a 11130 hit.
            // Keep tracking that player, not an expired position or a later stack.
            long soon=(at??f.T)+3100;
            bool track=active==Primal.Garuda && (wheelDue>0 || wheelHit>=0) ||
                active==Primal.Titan && NorthRoute(f) && puddles is 2 or 3;
            Vector2? carrier=null;
            if(track && viscous!=0) {
                var current=f.At(viscous);
                if(current==null || f.Remaining(viscous,1532)<=0) {
                    due=soon=viscousDue;
                    carrier=viscous==f.Me ? null : current;
                }
            }
            foreach(var a in f.Party) {
                if(a.Dead) continue;
                float left=f.Remaining(a.Id,1532);
                long end=f.T+(long)(left*1000);
                if(left<=0 || end>=soon) continue;
                soon=due=end;
                carrier=a.Id==f.Me ? null : a.Pos;
                if(track) {
                    viscous=a.Id;
                    viscousDue=end;
                }
            }
            return carrier;
        }

        bool InZone(Vector2 p,Zone zone) => zone switch {
            Zone.Wheel => Vector2.DistanceSquared(p,wheel??Centre)>=9.15f*9.15f,
            Zone.Tornado => Vector2.DistanceSquared(p,wheel??Centre)<=6.5f*6.5f,
            Zone.Cyclones => p.X<=90.5f && p.Y<=90.5f,
            _ => true
        };

        // Wheel releases only on hit. The inner group mark normally solves
        // both snapshots. If we're already stacked off-axis, step straight
        // in with that stack; a distant carrier never relocates the group.
        Cue AfterWheel(Frame f,Vector2? outside=null)
        {
            var from=outside??f.Here;
            long at=outside==null ? f.T : wheelDue;
            long tornado=outside==null ? tornadoDue : wheelDue+TornadoDelay;
            var holder=Carrier(f,out long stack,at);
            bool personal=stack!=0 && viscous==f.Me;
            var center=wheel!.Value;
            var plan=wheelPlan;
            bool Covers(Vector2 p) => holder is Vector2 h && Vector2.DistanceSquared(h,p)<=Share*Share;
            bool Safe(Vector2 p,long until) => Inside(p,19) &&
                (outside==null ? f.Floor.SafeAt(p,until,.45f) : f.Floor.SafeAfter(p,at,.45f)) &&
                f.Floor.TravelClear(from,p,at,until:until>0?until:long.MaxValue);
            Cue Move(string label,Vector2 goal,long due,long until=0)
            {
                if(!Safe(goal,until)) return new Cue("CHECK • "+label,Due:due){ActionRequired=true};
                return new Cue(label,goal,Due:due,KeepMoving:goal!=from,Rapid:true);
            }
            if(tornado<0) {
                if(stack==0) return Group(f,"Stack • bait Feather Rain",WheelIn);
                if(personal) return Group(f,"Share your Viscous",WheelIn);
                if(Covers(from)) return Move("Share Viscous",from,stack);
                if(plan is { Walk:WalkId.WheelTornadoFirst, Later:Vector2 share } && Covers(share))
                    return Move("Share Viscous",share,stack);
                return Group(f,"Share Viscous",WheelIn);
            }

            bool shareFirst=stack!=0 && stack<tornado;
            long due=shareFirst ? stack : tornado;
            var inside=InZone(from,Zone.Tornado) && Vector2.DistanceSquared(from,WheelIn)<=2.25f && Safe(from,0) ? from : WheelIn;
            if(shared) {
                if(InZone(from,Zone.Tornado) && Safe(from,0)) inside=from;
                else if(plan is { Walk:WalkId.WheelShareFirst, Later:Vector2 next } && Safe(next,0)) inside=next;
            }
            if(stack==0 || personal)
                return Move(personal?"IN • share your Viscous":"IN • Tornado",inside,due);
            // Missing the share doesn't change the group's inside mark.
            Cue TornadoOnly() => Move("IN • Tornado only",inside,tornado) with { ActionRequired=true };
            if(holder is not Vector2 other) {
                if(Math.Abs(stack-tornado)<=Field.Reaction) return TornadoOnly();
                return shareFirst ? new("CHECK • Viscous / Tornado") : Move("IN • Tornado",inside,tornado);
            }

            var order=shareFirst ? WalkId.WheelShareFirst : WalkId.WheelTornadoFirst;
            Vector2? prior=plan?.To;
            var plannedShare=plan?.Walk==WalkId.WheelTornadoFirst ? plan?.Later : prior;
            bool kept=plannedShare is Vector2 saved && Covers(saved);
            if(kept && prior is Vector2 stop && plan?.Later==null && InZone(stop,Zone.Tornado) && Safe(stop,0))
                inside=stop;
            if(InZone(from,Zone.Tornado) && Covers(from) && Safe(from,0)) inside=from;
            if(Covers(inside))
                return Move("IN • Viscous stack",inside,due);
            bool split=plan?.Walk==order && kept;
            if(!split && !Covers(from)) return TornadoOnly();
            var shareAt=split ? plannedShare!.Value : NearestInDisc(center,other,3);
            var inner=split ? (shareFirst ? plan?.Later : prior) ?? inside : NearestInDisc(other,center,6);
            // Small status corrections can reverse the apparent hit order.
            // Don't stage two stops unless we can actually run between them.
            float reach=f.Reach(Math.Max(stack,tornado),due);
            bool possible=Vector2.DistanceSquared(shareAt,inner)<=reach*reach;
            if(!split || !possible) {
                var rim=NearestInDisc(other,center,6.35f);
                if(!Covers(rim)) rim=NearestInDisc(other,center,6.5f);
                if(InZone(rim,Zone.Tornado) && Covers(rim) && Safe(rim,0)) return Move("IN • Viscous stack",rim,due);
                if(!possible) return TornadoOnly();
            }

            // Two distinct hits. Keep the first stop even if there's no
            // safe preview, and promote the second only on the effect.
            var first=shareFirst ? shareAt : inner;
            var later=shareFirst ? inner : shareAt;
            var cue=Move(shareFirst?"Share Viscous • then IN":"IN • Tornado",first,due,due) with { Walk=order };
            if(cue.To==null || !Inside(later,19) || !f.Floor.SafeAfter(later,due,.45f) ||
                !f.Floor.TravelClear(first,later,due)) return cue;
            return cue with { Later=later, After=shareFirst?"After Viscous · IN":"After Tornado · share Viscous", PreviewAt=due };
        }

        Cue NorthWeights(Frame f,bool opening)
        {
            // A finished Ifrit can already point at N. Garuda's overlapping
            // Rain still owns the bait until its actual snapshot in Read.
            int wave=finished?0:puddles;
            if(wave==3 && !shared && f.T<puddleAt+ShareLimit) return NorthShare(f);
            Vector2 mark=wave is 0 or 2 ? EdgeN : EdgeNW;
            long snap=wave==0 ? (finished?0:expectBy-1100) : puddleAt+3000;
            string text=wave switch {
                0 when f.Floor.Rain => "Dodge feathers • bait N",
                0 => opening?"Bait N • Titan > Ifrit > Garuda":"Titan • bait N",
                1 => "Weight 1 • NW together",
                2 => "Weight 2 • N + Viscous stack",
                _ => "Weight 3 • NW now"
            };
            // Both baiters must leave the previous circle. A carrier still
            // crossing it is not a reason to turn away from the group mark.
            Vector2? prior=f.Retain(WalkId.RouletteWeight,out var kept)?kept:null;
            if(Stop(f,prior,mark,1.5f,Zone.Stack) is not Vector2 to)
                return new Cue("CHECK • dodge together at north edge");
            long due=snap>f.T?snap:0;
            long danger=f.Floor.DangerAt(f.Here);
            if(danger>0 && (due==0 || danger<due)) due=danger;
            var move=new Cue(text,to,Due:due,KeepMoving:to!=f.Here,Rapid:true){Walk=WalkId.RouletteWeight};
            return wave switch {
                0 => NextWeight(f,move,EdgeNW,"On Weight 1 • NW",snap),
                1 => NextWeight(f,move,EdgeN,"On Weight 2 • N stack",puddleEnd),
                2 => NorthShare(f,move),
                _ => move
            };
        }

        // Preview the same NW exit while approaching N and during the short
        // share. The third cast fixes the drop, NOT permission to leave it.
        Cue NorthShare(Frame f,Cue? approach=null)
        {
            // The second impact may precede cast three by a packet or two.
            // Keep the published ring through that gap, even for a 266 ms share.
            long drop=approach!=null?Math.Max(f.T,puddleEnd):puddleAt;
            long lastShare=drop+ShareLimit;
            var other=Carrier(f,out long stack,drop);
            // Remember the actual carrier even if we don't project the exit.
            if(approach is Cue move && !f.C.Previews) return move;
            long due=stack>0 && stack<=lastShare ? stack : lastShare;
            var from=approach?.To??f.Here;
            Cue check=new("CHECK • Viscous + Weight 3",Due:due);
            if(other==null && stack!=0 && viscous!=f.Me) return approach??check;
            if(approach==null && Vector2.DistanceSquared(from,EdgeN)>1.5f*1.5f) from=EdgeN;
            if(!f.Floor.SafeAt(from,lastShare,.45f) || !f.Floor.TravelClear(f.Here,from,f.T,until:lastShare))
                return approach??check;
            var share=approach??new Cue("Viscous • stack N",from,Due:due,KeepMoving:from!=f.Here,Rapid:true);
            if(approach==null && other is Vector2 holder && Vector2.DistanceSquared(from,holder)>Share*Share)
                return share with { Text="CHECK Viscous • stack N",ActionRequired=true };
            if(!f.C.Previews || Vector2.DistanceSquared(from,EdgeNW)<=6.45f*6.45f ||
                !f.Floor.SafeAfter(EdgeNW,lastShare,.45f) || !f.Floor.TravelClear(from,EdgeNW,lastShare)) return share;
            return share with { Later=EdgeNW, After="After Viscous • NW", PreviewAt=due };
        }

        Cue NextWeight(Frame f,Cue cue,Vector2 mark,string after,long release)
        {
            if(!f.C.Previews) return cue;
            if(release<=f.T) {
                if(release==0 || !NorthRoute(f)) return cue;
                release=f.T;
            }
            if(cue.ActionRequired || cue.To is not Vector2 from || Vector2.DistanceSquared(from,mark)<=6.45f*6.45f ||
                !f.Floor.SafeAfter(mark,release,.45f) || !f.Floor.TravelClear(from,mark,release)) return cue;
            return cue with { Later=mark, After=after, PreviewAt=release };
        }

        bool Fits(Frame f,Vector2 p,Vector2 mark,float radius,Zone zone) =>
            Vector2.DistanceSquared(p,mark)<=radius*radius && InZone(p,zone) && Clear(f,p);

        Vector2? Stop(Frame f,Vector2? prior,Vector2 mark,float radius,Zone zone)
        {
            bool Walk(Vector2 p) => Fits(f,p,mark,radius,zone) && f.Floor.TravelClear(f.Here,p,f.T,escaping:true);
            if(Fits(f,f.Here,mark,radius,zone)) return f.Here;
            if(prior is Vector2 kept && Walk(kept)) return kept;
            if(Walk(mark)) return mark;
            if(f.Floor.Due!=0 && f.Floor.Closest(f.Here,mark,radius-.4f) is Vector2 edge && Walk(edge)) return edge;
            return null;
        }

        Cue Group(Frame f,string text,Vector2 mark,Zone zone=Zone.Stack,long due=0)
        {
            var holder=Carrier(f,out long stackDue,zone==Zone.Wheel && wheelDue>f.T ? wheelDue : null);
            long hazard=f.Floor.Due;
            if(hazard>f.T && (due==0 || hazard<due)) due=hazard;
            if(stackDue>0 && (due==0 || stackDue<due)) due=stackDue;
            // A stack already outside Wheel has no reason to cross the boss.
            if(zone==Zone.Wheel && wheelDue!=0 && InZone(f.Here,zone) && Clear(f,f.Here) &&
                holder is Vector2 carrier && Vector2.DistanceSquared(f.Here,carrier)<=Share*Share)
                return new Cue(text,f.Here,Due:due);
            Vector2? prior=f.Retain(WalkId.RouletteGroup,out var lastStop) ? lastStop : null;
            var goal=Stop(f,prior,mark,1.5f,zone) ?? Stop(f,prior,mark,3,zone);
            if(goal is not Vector2 step) return new Cue("CHECK • dodge and stack together");
            // Stay on the group's fixed route. During Weight both players
            // leave the same drop; one still in transit isn't a new mark.
            bool check=holder is Vector2 other && Vector2.DistanceSquared(step,other)>Share*Share &&
                (active==Primal.Ifrit && baited || active==Primal.Garuda && tornadoDue<0 ||
                 active==Primal.Titan && puddles>0 && stackDue<=puddleEnd && Vector2.DistanceSquared(f.Here,other)>Share*Share);
            return new Cue(check?"CHECK Viscous • "+text:text,step,Due:due,KeepMoving:step!=f.Here,Rapid:true)
                { ActionRequired=check,Walk=WalkId.RouletteGroup };
        }
    }
}
