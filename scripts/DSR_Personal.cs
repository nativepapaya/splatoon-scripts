// SPDX-License-Identifier: AGPL-3.0-only
// Dragonsong's Reprise (Ultimate) · UltiStrats / NAUR personal DPS guide.
// Splatoon integration based on this repository's UWU, FRU and DMU guides.
// Optional gaze and Westhogg facing. No movement, targeting, ability use or placement of marks.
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
using Battle = FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara;

namespace DSR.Personal;

public sealed class DSR_Personal : SplatoonScript
{
    const uint Raid=968,Inn=179;
    public override HashSet<uint> ValidTerritories => [Raid,Inn];
    public override Metadata Metadata => new(11,"Personal guides | DSR | UltiStrats + NAUR");
    const string LogTag="[DSR personal v11]";
    public enum Dps { M1,M2,R1,R2 }
    public enum LiveDps { Auto,M1,M2,R1,R2 }
    public sealed class Config
    {
        public LiveDps LiveSlot=LiveDps.Auto;
        public Dps Slot=Dps.R2;
        public Dps Caster=Dps.R2,BreathAnchor=Dps.M1,VowMelee=Dps.M1,VowCaster=Dps.R2;
        internal bool ValidVowMelee => VowMelee is Dps.M1 or Dps.M2;
        public bool FixedConga,AutoFaceGaze,AutoFaceWest;
        public bool Distances=true,Countdowns=true,Previews=true,Mitigation=true,LogChanges=true;
    }
    Config C => Controller.GetConfig<Config>();
    public override void OnSettingsDraw()
    {
        var c=C;
        ImGui.TextUnformatted("DSR · UltiStrats / NAUR · M1 + R1 group 1, M2 + R2 group 2");
        if (Svc.ClientState.TerritoryType==Inn) {
            var old=c.Slot;
            ImGuiEx.EnumCombo("AnoMech DPS slot",ref c.Slot);
            if (old!=c.Slot) OnReset();
            ImGui.TextUnformatted("Match your drill position and use the standard solo bots.");
        } else {
            ImGuiEx.EnumCombo("DPS position",ref c.LiveSlot);
            ImGui.TextUnformatted("Auto · set your position in /splatoon p and Apply before pulling.");
            if (locked) ImGui.TextUnformatted($"Locked for this pull: {f.Slot}");
            else if (BasePlayer is { } me && Svc.Party.Length==8) {
                Span<uint> seats=stackalloc uint[8];
                priority.Resolve(seats,Controller.GetPartyMembers());
                var current=Position(c.LiveSlot,seats,me.EntityId);
                ImGui.TextUnformatted(current.HasValue?$"Current: {current}":"Check your DPS row in /splatoon p.");
                if (!CompleteRoster(seats) || current is Dps role && seats[4+(int)role]!=me.EntityId)
                    ImGui.TextUnformatted("Check all 8 rows for ranked mechanics.");
            }
        }
        ImGui.Checkbox("P5 fixed conga: H1 R1 M1 T1 T2 M2 R2 H2 (off = actual line)",ref c.FixedConga);
        ImGuiEx.EnumCombo("P5 meteor caster",ref c.Caster);
        ImGuiEx.EnumCombo("P6 Wyrmsbreath 1 anchor",ref c.BreathAnchor);
        if (c.BreathAnchor is not (Dps.M1 or Dps.M2)) ImGui.TextUnformatted("Choose M1 or M2 for the anchor.");
        ImGuiEx.EnumCombo("P6 Mortal Vow after tanks",ref c.VowMelee);
        if (!c.ValidVowMelee) ImGui.TextUnformatted("Choose M1 or M2 to take Mortal Vow after the tanks.");
        ImGuiEx.EnumCombo("P6 Mortal Vow last",ref c.VowCaster);
        if (c.VowMelee==c.VowCaster) ImGui.TextUnformatted("Choose different players for the two passes.");
        ImGui.Checkbox("Automatic gaze facing (P2 / P5)",ref c.AutoFaceGaze);
        ImGui.Checkbox("Automatic west facing (P3 arrows)",ref c.AutoFaceWest);
        if (c.AutoFaceGaze || c.AutoFaceWest)
            ImGui.TextUnformatted(GameAutoFaceEnabled
                ? "Turns in the final 1.5s. Duty Recorder is visual only."
                : "Visual only · check ‘Automatically face target when using action’ in FFXIV.");
        ImGui.Checkbox("NAUR personal mitigation (live)",ref c.Mitigation);
        ImGui.Checkbox("Next spot (pink ring)",ref c.Previews);
        ImGui.Checkbox("Walking distance",ref c.Distances);
        ImGui.Checkbox("Countdowns",ref c.Countdowns);
        ImGui.Checkbox("Log instruction changes locally",ref c.LogChanges);
    }

    internal enum Phase { None,Vault,Thordan,Nidhogg,Eyes,Rewind,Dark,Dragons,King }
    internal enum Kind { Cast,Hit,Icon,Link,Unlink,Gain,Lose,Timeline,Map,Object }
    internal readonly record struct Signal(long T,Kind Kind,uint Id,uint Source=0,uint Target=0,
        Vector2? Pos=null,float? Rotation=null,uint Base=0,int Param=0,float Remaining=0,uint[]? Targets=null)
    {
        internal bool Has(uint who) => who!=0 && (Target==who || Targets!=null && Array.IndexOf(Targets,who)>=0);
    }
    internal sealed record Cue(string Text,Vector2? To=null,Vector2? Later=null,string After="",long Due=0,
        float Arrival=.65f,bool MarkerOnly=false)
    {
        // A safe area or a real collision can override the usual distance test.
        internal bool? Reached { get; init; }
        internal bool PassThrough { get; init; }
        internal bool FaceWest { get; init; }
        internal bool QuietFinish { get; init; }
        internal Vector2? Via { get; init; }
        // This deadline is when to act, not when the next ground effect hits.
        internal string? ActionText { get; init; }
        internal long ActionDue { get; init; }
        internal bool SharedTimer => ActionText!=null && ActionDue>0 && ActionDue==Due;
    }
    internal readonly record struct Actor(uint Id,uint Base,Vector2 Pos,float Rotation=0,bool Dead=false,
        bool Targetable=true,uint Target=0,float Radius=0);
    internal interface IMechanic
    {
        void Event(in Signal e,Frame f);
        Cue? Read(Frame f);
    }
    internal static readonly Vector2 Centre=new(100,100);
    internal static bool Inside(Vector2 p,float radius=19.6f) => Vector2.DistanceSquared(p,Centre)<=radius*radius;
    static Vector2 Xz(Vector3 p) => new(p.X,p.Z);
    internal static Vector2 Forward(float radians) => new(MathF.Sin(radians),MathF.Cos(radians));
    internal static Vector2 Rotate(Vector2 v,float radians)
    {
        var (s,c)=MathF.SinCos(radians);
        return new(v.X*c-v.Y*s,v.X*s+v.Y*c);
    }
    internal static Vector2 Clock(int octant,float radius) => Centre+Rotate(new(0,-radius),(octant&7)*(MathF.PI/4));
    internal static int Oct(Vector2 p) => (int)MathF.Round(MathF.Atan2(p.X-100,100-p.Y)*4/MathF.PI)&7;
    internal static float Segment(Vector2 point,Vector2 start,Vector2 end)
    {
        Vector2 d=end-start;
        float n=d.LengthSquared();
        return Vector2.Distance(point,n==0 ? start : start+d*Math.Clamp(Vector2.Dot(point-start,d)/n,0,1));
    }
    internal sealed class Frame
    {
        internal long T;
        internal uint Me,Job;
        internal Dps Slot;
        internal Phase Phase;
        internal Vector2 Here;
        internal bool Practice,JoinedLate;
        internal bool? Scholar;
        internal int KingSet; // Confirmed Akh / following Giga set, or zero after a seek.
        internal Config C=new();
        internal readonly uint[] Seats=new uint[8];
        internal readonly List<Actor> Actors=new(48);
        internal readonly Dictionary<uint,Vector2> Players=new(8);
        internal readonly HashSet<(uint,uint)> Statuses=new();
        internal readonly Dictionary<uint,int> Marks=new(8);
        internal int Mark(uint who) => Marks.GetValueOrDefault(who);
        internal bool Complete => Seats[Index]==Me && CompleteRoster(Seats);
        internal int Index => 4+(int)Slot;
        internal bool First => Slot is Dps.M1 or Dps.R1;
        internal bool Melee => Slot is Dps.M1 or Dps.M2;
        internal bool Has(uint actor,uint id) => Statuses.Contains((actor,id));
        internal int Seat(uint id)
        {
            if (id==0) return -1;
            if (Me==id) return Index;
            int i=Array.IndexOf(Seats,id);
            return i!=Index && i==Array.LastIndexOf(Seats,id)?i:-1;
        }
        internal Vector2? At(uint id)
        {
            if (id==Me) return Here;
            if (Players.TryGetValue(id,out var point)) return point;
            foreach (var a in Actors) if (a.Id==id) return a.Pos;
            return null;
        }
        internal Actor? Npc(uint baseId)
        {
            Actor? found=null;
            foreach (var a in Actors) if (!a.Dead && a.Base==baseId) {
                if (a.Targetable) return a;
                found=a;
            }
            return found;
        }
    }

    // Splatoon discovers this field directly. The editor and live assignments
    // must use the same eight roles, including when a caster plays melee.
    sealed class PartyPriority : PriorityData
    {
        readonly PriorityList order=new() { IsRole=true,List=[
            new(){Role=RolePosition.T1},new(){Role=RolePosition.T2},new(){Role=RolePosition.H1},new(){Role=RolePosition.H2},
            new(){Role=RolePosition.M1},new(){Role=RolePosition.M2},new(){Role=RolePosition.R1},new(){Role=RolePosition.R2}] };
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
            foreach (var pc in party) for (int i=0;i<8;i++)
                if (ids[i]==pc.EntityId && pc.GetRole()==(i<2?CombatRole.Tank:i<4?CombatRole.Healer:CombatRole.DPS)) seats[i]=ids[i];
        }
    }
    readonly PartyPriority priority=new();
    static bool CompleteRoster(ReadOnlySpan<uint> ids)
    {
        for (int i=0;i<ids.Length;i++) if (ids[i]==0 || ids[..i].Contains(ids[i])) return false;
        return true;
    }
    static Dps? Position(LiveDps choice,ReadOnlySpan<uint> seats,uint me)
    {
        if (choice!=LiveDps.Auto) return choice is >=LiveDps.M1 and <=LiveDps.R2 ? (Dps)((int)choice-1) : null;
        int i=seats.IndexOf(me);
        return me!=0 && i>=4 && seats.LastIndexOf(me)==i?(Dps)(i-4):null;
    }
    static readonly uint[] BotJobs=[21,19,24,28,22,20,23,25];
    bool PracticeParty()
    {
        if (Svc.Party.Length!=8 || Svc.Party[0]?.EntityId!=f.Me || (uint)f.C.Slot>=4) return false;
        f.Slot=f.C.Slot;
        for (int i=0,j=1;i<8;i++) {
            if (i==f.Index) { f.Seats[i]=f.Me; continue; }
            var bot=Svc.Party[j++];
            if (bot==null || bot.ClassJob.RowId!=BotJobs[i]) return false;
            f.Seats[i]=bot.EntityId;
        }
        return f.Complete;
    }
    readonly Frame f=new();
    IMechanic? mechanic;
    DragonsGaze? gaze;
    Mitigation mitigation=new();
    uint zone;
    bool locked,rosterLocked,betweenPulls,replay;
    long last=-1,wall,seatsAt,snapshotAt,nextTurn;
    float speed;
    public override void OnReset()
    {
        zone=Svc.ClientState.TerritoryType;
        last=-1; seatsAt=snapshotAt=nextTurn=0;
        f.Me=0; f.Phase=Phase.None; f.Scholar=null;
        f.KingSet=0;
        Array.Clear(f.Seats); f.Actors.Clear(); f.Players.Clear(); f.Statuses.Clear(); f.Marks.Clear();
        locked=rosterLocked=betweenPulls=replay=readingMarks=false;
        mechanic=null; mitigation=new(); gaze=null; ClearBanner();
        casts.Clear(); icons.Clear(); markerOffset=null; firstIcon=0;
        ClearDisplay();
    }
    public override void OnEnable() => Svc.PluginInterface.UiBuilder.Draw+=DrawReminder;
    public override void OnDisable()
    {
        Svc.PluginInterface.UiBuilder.Draw-=DrawReminder;
        OnReset();
    }
    public override void OnCombatStart()
    {
        if (betweenPulls || zone!=Svc.ClientState.TerritoryType) OnReset();
        seatsAt=0;
        if (zone==Raid) Ready(true);
    }
    public override void OnCombatEnd() { OnReset(); betweenPulls=true; }
    public override void OnDirectorUpdate(DirectorUpdateCategory category)
    {
        if (category==DirectorUpdateCategory.Wipe) OnCombatEnd();
        else if (category is DirectorUpdateCategory.Commence or DirectorUpdateCategory.Recommence) OnReset();
    }
    public override void OnMessage(string message)
    {
        // Simulator lifecycle messages have no encounter action ID. Never
        // use chat (or localized ability names) to resolve a mechanic.
        if (Svc.ClientState.TerritoryType!=Inn) return;
        if (message.StartsWith("[AnoMech] Starting:",StringComparison.Ordinal)) OnReset();
        else if (message.StartsWith("[AnoMech] Run failed:",StringComparison.Ordinal)) OnCombatEnd();
    }
    unsafe bool ClockReady()
    {
        long stamp=Environment.TickCount64,t=stamp;
        float rate=1;
        bool playing=Svc.Condition[ConditionFlag.DutyRecorderPlayback];
        if (playing) {
            var r=ContentsReplayManager.Instance();
            if (r==null || (r->PlaybackControls & ContentsReplayPlaybackControl.InPlayback)==0 ||
                !float.IsFinite(r->PositionMs) || r->PositionMs<0 || !float.IsFinite(r->PlaybackSpeed) || r->PlaybackSpeed<0) return false;
            // This client exposes PositionMs in seconds. Pausing a replay
            // must also pause its cues, and a seek cannot reuse old marks.
            t=(long)Math.Round(1000d*r->PositionMs); rate=r->PlaybackSpeed;
        }
        if (last>=0 && (playing!=replay || t<last || playing && t-last>(stamp-wall)*(double)Math.Max(rate,speed)+700)) OnReset();
        replay=playing; speed=rate; wall=stamp; last=f.T=t;
        return true;
    }
    bool Ready(bool engage=false)
    {
        if (zone!=Svc.ClientState.TerritoryType) OnReset();
        if (zone is not (Raid or Inn) || BasePlayer is not { } me || me.GetRole()!=CombatRole.DPS) return false;
        if (f.Me!=0 && f.Me!=me.EntityId) OnReset();
        if (!ClockReady() || betweenPulls) return false;
        f.C=C; f.Me=me.EntityId; f.Here=Xz(me.Position); f.Job=me.ClassJob.RowId;
        f.Practice=zone==Inn;
        if (f.Practice) {
            if (!PracticeParty()) { if (locked) OnReset(); return false; }
            locked=true;
        } else {
            if (!locked && !engage && !replay && !Svc.Condition[ConditionFlag.InCombat]) return false;
            if (!rosterLocked && f.T>=seatsAt) {
                priority.Resolve(f.Seats,Controller.GetPartyMembers());
                seatsAt=f.T+250;
                if (!locked && Position(f.C.LiveSlot,f.Seats,f.Me) is Dps slot) { f.Slot=slot; locked=true; }
                // A manual choice is authoritative for personal mechanics.
                // Don't invent the displaced player's rank in a partial list.
                if (locked && f.Seats[f.Index]!=f.Me) {
                    for (int i=4;i<8;i++) if (f.Seats[i]==f.Me) f.Seats[i]=0;
                    f.Seats[f.Index]=f.Me;
                }
                rosterLocked=locked && f.Complete;
            }
            if (!locked) return false;
        }
        if (f.T>=snapshotAt) Snapshot(me);
        return true;
    }

    // Anchors double as entry points for the checkpoint, a fresh drill or a
    // recorder seek. Shared attacks (Faith, Heavensflame, Quaga, quakes)
    // belong to the current boss; they do not rewind the encounter.
    static Phase Enter(in Signal e,Phase current)
    {
        if (e.Kind is Kind.Cast or Kind.Hit) return e.Id switch {
            25313 or 25314 or 25316 or 25366 or 25369 or 25370 => current==Phase.Vault?Phase.Vault:Phase.Rewind,
            26971 or 25367 => Phase.Rewind,
            25300 or 25301 or 25302 or 25303 or 25307 or 25309 or 25321 or 25365 or 25294 or 25296 => Phase.Vault,
            25544 or 25555 or 25556 or 25550 or 25563 or 25565 or 25566 or 25567 or 25569 or 25570 or 25571 or
                25574 or 25576 or 28590 or 29563 or 29564 or 28650 or 28651 or 25534 or 25536 or 25537 => Phase.Thordan,
            >=26376 and <=26396 or 29750 => Phase.Nidhogg,
            29050 or 26810 when current>=Phase.Dragons => current,
            29050 or >=26810 and <=26823 or 26402 => Phase.Eyes,
            >=27526 and <=27544 or 25546 or 25547 or 29346 => Phase.Dark,
            26215 => Phase.Dark, // Surrender: stop attacking until the dragons arrive.
            >=27937 and <=27975 or 26409 or 28903 or >=29739 and <=29741 => Phase.Dragons,
            29156 or 29752 or >=28049 and <=28065 or 28114 or 28115 or >=29452 and <=29457 or >=28206 and <=28209 => Phase.King,
            _ when current==Phase.None => e.Base switch {
                0x313C=>Phase.Thordan,0x3143=>Phase.Dark,0x3148=>Phase.King,0x3139 or 0x313A or 0x313B=>Phase.Vault,_=>current },
            _ => current
        };
        if (e.Kind==Kind.Gain) return e.Id switch {
            562=>Phase.Thordan, >=2755 and <=2757 or >=3004 and <=3006=>Phase.Nidhogg,
            2775 or 2776=>Phase.Eyes, 2976 or 2833=>Phase.Dark,
            2896 or 2898 or 2899 or 2758 or 2759=>Phase.Dragons,
            2056 when e.Base==0x3148 && e.Param is 0x12A or 0x12B=>Phase.King,
            _=>current
        };
        if (e.Kind==Kind.Icon) return e.Id switch {
            234=>Phase.Vault, 330 or 50 or 51 or 285=>Phase.Thordan, >=319 and <=321=>Phase.Nidhogg,
            286 or 287=>Phase.Eyes, 14 or 20=>Phase.Dark,_=>current
        };
        if (e.Kind==Kind.Link) return e.Id switch {
            51 or 52=>Phase.Eyes,5=>Phase.Dark,194 or 195 or 196=>Phase.Dragons,_=>current
        };
        return current;
    }
    void Dispatch(in Signal e)
    {
        Phase next=Enter(e,f.Phase);
        if (next<f.Phase && !(next==Phase.Thordan && f.Phase==Phase.Rewind && e.Kind is Kind.Cast or Kind.Hit && e.Id==25544)) return;
        if (next!=f.Phase) {
            f.JoinedLate=f.Phase==Phase.None && next==Phase.King && e.Id is not (29156 or 29752);
            f.Phase=next; firstIcon=0; ClearBanner();
            gaze=next is Phase.Thordan or Phase.Dark?new():null;
            mechanic=next switch {
                Phase.Vault=>new Vault(),Phase.Thordan=>new Thordan(),Phase.Nidhogg=>new Nidhogg(),
                Phase.Eyes=>new Eyes(),Phase.Rewind=>new Rewind(),Phase.Dark=>new Dark(),
                Phase.Dragons=>new Dragons(),Phase.King=>new King(),_=>null
            };
            ClearDisplay();
        }
        if (e.Kind is Kind.Cast or Kind.Hit) {
            if (f.Phase==Phase.Vault && mechanic is Vault && e.Id is 25313 or 25314 or 25316 or 25366)
                mechanic=new Rewind();
            if (e.Id==25302) firstIcon=234;
            if (e.Id==25555) firstIcon=330;
            if (e.Id is 25303 or 25565 or 25569 or 25310) firstIcon=0;
        }
        // A reload may first see the flame statuses or Akh Morn. Baseline
        // existing marks once, before accepting any later live assignments.
        if (!readingMarks && (e.Kind,e.Id) is (Kind.Cast or Kind.Hit,27973 or 27974) or (Kind.Gain,2758 or 2759))
            StartMarks();
        mechanic?.Event(e,f);
        gaze?.Event(e);
        if (!f.Practice) mitigation.Event(e,f);
    }
    static bool ActionId(uint id) => id is >=25292 and <=25316 or 25321 or >=25365 and <=25370 or
        >=25531 and <=25588 or 26215 or >=26376 and <=26396 or 26402 or 26409 or 26416 or
        >=26810 and <=26823 or 26971 or >=27526 and <=27544 or >=27937 and <=27975 or
        >=28049 and <=28065 or 28114 or 28115 or >=28206 and <=28209 or 28531 or 28532 or
        >=28590 and <=28592 or 28650 or 28651 or 28903 or 29050 or 29156 or 29346 or 29365 or
        >=29452 and <=29457 or >=29563 and <=29564 or >=29739 and <=29741 or >=29750 and <=29752;
    static bool StatusId(uint id) => id is 160 or 562 or 769 or 860 or 960 or 1195 or 1203 or 1209 or 1826 or 1934 or 1951 or 2056 or 2661 or 2707 or 2733 or 2748 or 2749 or
        >=2755 and <=2759 or >=2775 and <=2777 or 2833 or >=2896 and <=2903 or 2976 or >=3004 and <=3006 or 3131 or 3133;
    static bool Ground(uint id) => id is 25294 or 25321 or 25370 or 25564 or 25567 or 25570 or 25573 or
        27537 or 27542 or 28591 or 29564 or 28651 or 28061;
    static Vector2? Point(Vector3 p) => Inside(Xz(p),50)?Xz(p):null;
    static bool RelevantNpc(uint id) => id is 0x233C or 0x2E22 or 0x312F or 0x3130 or >=0x3139 and <=0x3148 or
        >=0x3156 and <=0x315F or >=0x3166 and <=0x3168 or 0x330E or 0x330F or 0x333D or 0x333E or 0x333F or
        0x33B6 or 0x35C9 or 0x3660;

    // Wroth may use player-placed party signs. Never mistake a sign left
    // from a previous mechanic for a new instruction. Read only, no marking.
    readonly (ulong Target,long Stamp)[] oldMarks=new (ulong,long)[10];
    bool readingMarks;
    unsafe void StartMarks()
    {
        if (f.Practice || replay) return;
        var controller=FFXIVClientStructs.FFXIV.Client.Game.UI.MarkingController.Instance();
        if (controller==null) return;
        for (int i=0;i<10;i++) oldMarks[i]=(controller->Markers[i].Id,controller->MarkerTimes[i]);
        readingMarks=true;
    }
    unsafe void CaptureMarks()
    {
        f.Marks.Clear();
        if (!readingMarks) return;
        var controller=FFXIVClientStructs.FFXIV.Client.Game.UI.MarkingController.Instance();
        if (controller==null) return;
        for (int i=0;i<10;i++) {
            if (i is 4 or 7) continue;
            ulong id=controller->Markers[i].Id;
            if (id==0 || id>uint.MaxValue || !f.Players.ContainsKey((uint)id)) continue;
            if (id!=oldMarks[i].Target || controller->MarkerTimes[i]>oldMarks[i].Stamp) f.Marks[(uint)id]=i+1;
        }
    }
    void Member(IPlayerCharacter player)
    {
        if (!f.Players.TryAdd(player.EntityId,Xz(player.Position))) return;
        foreach (var status in player.StatusList) if (StatusId(status.StatusId)) f.Statuses.Add((player.EntityId,status.StatusId));
    }
    readonly List<Signal> observed=new(16);
    unsafe void Snapshot(IPlayerCharacter me)
    {
        snapshotAt=f.T+50;
        f.Players.Clear(); f.Actors.Clear(); f.Statuses.Clear(); observed.Clear();
        Member(me);
        int healers=0;
        bool sch=false;
        foreach (var pc in Controller.GetPartyMembers()) {
            Member(pc);
            if (pc.GetRole()==CombatRole.Healer && pc.ClassJob.RowId!=0) {
                healers++; sch|=pc.ClassJob.RowId==28;
            }
        }
        f.Scholar=healers==2?sch:null;
        if (f.Practice) foreach (var bot in Svc.Party) {
            if (!f.Players.ContainsKey(bot.EntityId) && bot.EntityId.GetObject() is IPlayerCharacter pc) Member(pc);
            foreach (var status in bot.Statuses) if (StatusId(status.StatusId)) f.Statuses.Add((bot.EntityId,status.StatusId));
        }
        CaptureMarks();
        foreach (var obj in Svc.Objects) {
            uint b=obj.BaseId;
            if (b is 0x1E8910 or >=0x1EB682 and <=0x1EB687 && obj is IEventObj floor) {
                if (floor.Struct()->EventState!=7 && Point(floor.Position) is Vector2 p)
                    f.Actors.Add(new(floor.EntityId,b,p,floor.Rotation));
                continue;
            }
            if (!RelevantNpc(b) || obj is not IBattleNpc n) continue;
            if (Point(n.Position) is Vector2 at)
                f.Actors.Add(new(n.EntityId,b,at,n.Rotation,n.IsDead,n.IsTargetable,(uint)n.TargetObjectId,n.HitboxRadius));
            foreach (var status in n.StatusList) if (StatusId(status.StatusId)) f.Statuses.Add((n.EntityId,status.StatusId));
            if (!n.IsCasting || n.Address==0) continue;
            var info=((Battle*)n.Address)->GetCastInfo();
            if (info!=null && info->IsCasting && info->ActionType==1 && ActionId(info->ActionId))
                observed.Add(CastData(n.EntityId,info->ActionId,n));
        }
        // A reload mid-mechanic can still see a cast on the actor. Process
        // those only after all actors for this frame are available.
        foreach (var e in observed) Cast(e);
    }
    readonly Dictionary<(uint,uint),long> casts=new();
    unsafe Signal CastData(uint source,uint id,IBattleNpc? actor,Splatoon.Memory.PacketActorCast* packet=null)
    {
        long t=f.T;
        uint target=0;
        Vector2? pos=actor==null || Ground(id)?null:Point(actor.Position);
        float? facing=actor?.Rotation;
        if (actor!=null && actor.Address!=0) {
            var info=((Battle*)actor.Address)->GetCastInfo();
            if (info!=null && info->IsCasting && info->ActionType==1 && info->ActionId==id) {
                if (Ground(id)) pos=Point(info->TargetLocation);
                facing=info->Rotation; target=(uint)info->TargetId;
                if (info->CurrentCastTime is >0 and <45) t-=(long)(info->CurrentCastTime*1000);
            }
        }
        if (packet!=null) {
            if (Ground(id) || pos==null) pos=Point(packet->Position)??pos;
            if (packet->TargetID!=0) target=packet->TargetID;
            facing=packet->Rotation;
        }
        return new(t,Kind.Cast,id,source,target==0xE0000000?0:target,pos,
            facing is float r && float.IsFinite(r)?r:null,actor?.BaseId??0);
    }
    void Cast(in Signal e)
    {
        if (Ground(e.Id) && e.Pos==null) return; // wait for the actual target, not a stale helper
        var key=(e.Source,e.Id);
        if (e.Source!=0 && casts.TryGetValue(key,out long when) && e.T-when<1000) return;
        casts[key]=e.T;
        Dispatch(e);
    }
    public override unsafe void OnStartingCast(uint source,uint id)
    {
        if (ActionId(id) && Ready(true)) Cast(CastData(source,id,source.GetObject() as IBattleNpc));
    }
    public override unsafe void OnStartingCast(uint source,Splatoon.Memory.PacketActorCast* packet)
    {
        if (packet!=null && packet->ActionType==1 && ActionId(packet->ActionID) && Ready(true))
            Cast(CastData(source,packet->ActionID,source.GetObject() as IBattleNpc,packet));
    }
    public override void OnActionEffectEvent(ActionEffectSet set)
    {
        if (set.Action?.RowId is not uint id) return;
        if (id is 7549 or 7560 or 7405 or 16889 or 16012 or 2887 or 25857) {
            if (set.Source?.EntityId==BasePlayer?.EntityId && Ready() && !f.Practice)
                mitigation.Event(new(f.T,Kind.Hit,id,f.Me),f);
            return;
        }
        if (id is 7548 or 7559) {
            if (mechanic is Vault or Thordan && set.Source?.EntityId==BasePlayer?.EntityId && Ready())
                Dispatch(new(f.T,Kind.Hit,id,f.Me));
            return;
        }
        if (id is 7551 or 7538 && mechanic is Vault && Ready()) {
            uint interrupted=set.Target?.EntityId??(uint)set.Header.AnimationTargetId;
            Dispatch(new(f.T,Kind.Hit,id,Target:interrupted));
            return;
        }
        if (id==204 && f.Phase==Phase.Dark && Ready()) {
            Dispatch(new(f.T,Kind.Hit,id,set.Source?.EntityId??0));
            return;
        }
        if (!ActionId(id) || set.Source is IPlayerCharacter || !Ready(true)) return;
        var src=set.Source;
        uint source=src?.EntityId??set.SourceCharacter?.GameObject.EntityId??0;
        uint target=set.Target?.EntityId??(uint)set.Header.AnimationTargetId;
        uint[]? victims=null;
        if (set.TargetEffects is {Length:>0} hits) {
            Span<uint> players=stackalloc uint[8];
            int count=0;
            foreach (var hit in hits) {
                uint who=(uint)hit.TargetID;
                if (who==0 || players[..count].Contains(who) || f.Seat(who)<0 && who.GetObject() is not IPlayerCharacter) continue;
                players[count++]=who;
                if (count==8) break;
            }
            if (count==1 && (target is 0 or 0xE0000000 || target==source)) target=players[0];
            if (count>1 || count==1 && target!=players[0]) victims=players[..count].ToArray();
        }
        Vector2? pos=Ground(id)?Point(set.Position):src!=null?Point(src.Position):f.At(source);
        Dispatch(new(f.T,Kind.Hit,id,source,target,pos,src?.Rotation,src?.BaseId??0,Targets:victims));
    }
    void Observe(Kind kind,uint source,uint id,uint target=0,int param=0,float remaining=0)
    {
        if (!Ready()) return;
        var obj=source.GetObject();
        if (kind==Kind.Gain) f.Statuses.Add((source,id));
        if (kind==Kind.Lose) f.Statuses.Remove((source,id));
        Dispatch(new(f.T,kind,id,source,target,obj!=null?Point(obj.Position):f.At(source),obj?.Rotation,obj?.BaseId??0,param,remaining));
    }
    public override void OnGainBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (StatusId(status.StatusId)) Observe(Kind.Gain,sourceId,status.StatusId,sourceId,status.Param,status.RemainingTime);
    }
    public override void OnUpdateBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status) => OnGainBuffEffect(sourceId,status);
    public override void OnRemoveBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (StatusId(status.StatusId)) Observe(Kind.Lose,sourceId,status.StatusId,sourceId);
    }
    public override void OnTetherCreate(uint source,uint target,uint data2,uint data3,uint data5) => Observe(Kind.Link,source,data3,target);
    public override void OnTetherRemoval(uint source,uint data2,uint data3,uint data5) => Observe(Kind.Unlink,source,data3);
    public override void OnMapEffect(uint position,ushort data1,ushort data2) => Observe(Kind.Map,0,position,data2,data1);
    public override void OnObjectEffect(uint target,uint data1,uint data2) => Observe(Kind.Object,target,data1,param:(int)data2);

    // The game shifts overhead icon IDs per instance. Only calibrate on
    // the two unambiguous opening waves. Stable VFX paths let late joins
    // resolve shapes without treating an arbitrary icon as the first one.
    uint? markerOffset;
    uint firstIcon;
    readonly Dictionary<(uint,uint),long> icons=new();
    void Icon(uint target,uint id)
    {
        if (id is not (14 or 20 or 50 or 51 or 234 or >=281 and <=287 or >=319 and <=321 or 330)) return;
        if (icons.TryGetValue((target,id),out long time) && f.T-time<900) return;
        icons[(target,id)]=f.T;
        Dispatch(new(f.T,Kind.Icon,id,target,target,f.At(target)));
    }
    public override void OnActorControl(uint sourceId,uint command,uint p1,uint p2,uint p3,uint p4,
        uint p5,uint p6,uint p7,uint p8,ulong targetId,byte replaying)
    {
        if (command==407 && p1==0x1E43) Observe(Kind.Timeline,sourceId,p1);
        if (command!=34 || !Ready() || f.Seat(sourceId)<0 && sourceId.GetObject() is not IPlayerCharacter) return;
        if (markerOffset==null && firstIcon!=0) markerOffset=unchecked(p1-firstIcon);
        if (markerOffset is uint offset) Icon(sourceId,unchecked(p1-offset));
    }
    public override void OnVFXSpawn(uint target,string path)
    {
        uint id=path switch {
            "vfx/lockon/eff/lockon6_t0t.avfx"=>234,
            "vfx/lockon/eff/r1fz_firechain_01x.avfx"=>281,
            "vfx/lockon/eff/r1fz_firechain_02x.avfx"=>282,
            "vfx/lockon/eff/r1fz_firechain_03x.avfx"=>283,
            "vfx/lockon/eff/r1fz_firechain_04x.avfx"=>284,
            "vfx/lockon/eff/r1fz_skywl_s9x.avfx"=>330,
            "vfx/lockon/eff/m0244trg_a1t.avfx"=>50,
            "vfx/lockon/eff/m0244trg_a2t.avfx"=>51,
            "vfx/lockon/eff/r1fz_holymeteo_s12x.avfx"=>285,
            "vfx/lockon/eff/r1fz_lockon_num01_s5x.avfx"=>319,
            "vfx/lockon/eff/r1fz_lockon_num02_s5x.avfx"=>320,
            "vfx/lockon/eff/r1fz_lockon_num03_s5x.avfx"=>321,
            "vfx/lockon/eff/m0005sp_19o0t.avfx"=>14,
            "vfx/lockon/eff/bahamut_wyvn_glider_target_02tm.avfx"=>20,
            _=>0
        };
        if (id!=0 && Ready()) Icon(target,id);
        if (path is "vfx/common/eff/m0678_firesword_stlp_c0x.avfx" or "vfx/common/eff/m0678_icesword_stlp_c0x.avfx"
            && target.GetObject()?.BaseId==0x3148)
            Observe(Kind.Gain,target,2056,target,path.Contains("firesword",StringComparison.Ordinal)?0x12A:0x12B);
    }

    // Sacred Sever and Faith Unmoving have their own movement cues and clocks.
    // Neither arriving at the stack nor being knocked back resolves the gaze.
    internal sealed class DragonsGaze
    {
        static readonly string[] Faces=["FACE N","FACE NE","FACE E","FACE SE","FACE S","FACE SW","FACE W","FACE NW"];
        static readonly Vector2[] Bearings=Enumerable.Range(0,8).Select(i=>Rotate(-Vector2.UnitY,i*MathF.PI/4)).ToArray();
        const float GazeCos=.70710678f; // 45 degrees either side of the gaze source
        Vector2? eye,king,origin,landing;
        bool resolved,knocked;
        int heading=-1;
        internal long Due { get; private set; }

        internal void Event(in Signal e)
        {
            switch (e.Kind,e.Id) {
                case (Kind.Map,<=7) when e.Param==1 && e.Target==2:
                    eye=Clock((int)e.Id,40);
                    break;
                case (Kind.Cast,25552):
                    // Both recorded Sanctities hit 5.14s after cast start, not at the 4s visual.
                    if (Due==0) Due=e.T+5150;
                    if (e.Pos is { } pos && !Inside(pos,10)) king=pos;
                    break;
                case (Kind.Hit,25308) when Due!=0: knocked=true; break;
                case (Kind.Hit,25553 or 25554): resolved=true; break;
            }
        }

        // Minimize the worst sight line. Opposite sources still leave two
        // perpendicular choices; summing their vectors loses that information.
        static int Safest(Vector2 from,Vector2? end,Vector2 eye,Vector2 king)
        {
            var a=Vector2.Normalize(eye-from);
            var b=Vector2.Normalize(king-from);
            var c=end.HasValue?Vector2.Normalize(eye-end.Value):a;
            var d=end.HasValue?Vector2.Normalize(king-end.Value):b;
            int best=-1;
            float limit=GazeCos;
            for (int i=0;i<Bearings.Length;i++) {
                var face=Bearings[i];
                float worst=Math.Max(Vector2.Dot(face,a),Vector2.Dot(face,b));
                if (end.HasValue) worst=Math.Max(worst,Math.Max(Vector2.Dot(face,c),Vector2.Dot(face,d)));
                if (worst<limit) { limit=worst; best=i; }
            }
            return best;
        }

        internal string? Read(Frame f,Cue? move)
        {
            if (Due==0 || resolved || f.T>Due+750) return null;
            if (king==null && f.Npc(f.Phase==Phase.Dark?0x3143u:0x313Cu) is { } boss && !Inside(boss.Pos,10))
                king=boss.Pos;
            if (eye is { } e && king is { } k && (!knocked || heading<0)) {
                var from=knocked?f.Here:move?.To??f.Here;
                // In Death the two effects are about 100ms apart. Pick a bearing
                // good at both ends, and don't retarget it to the cleanse pool.
                var end=f.Phase==Phase.Dark && !knocked?move?.Later:null;
                if (from!=origin || end!=landing) {
                    origin=from; landing=end;
                    heading=Safest(from,end,e,k);
                }
            }
            return heading<0?"LOOK AWAY · EYE + KING":Faces[heading];
        }

        bool Safe(Vector2 at,Vector2 direction) =>
            Vector2.Dot(Vector2.Normalize(eye!.Value-at),direction)<GazeCos &&
            Vector2.Dot(Vector2.Normalize(king!.Value-at),direction)<GazeCos;

        internal Vector2? Correction(Frame f,float rotation)
        {
            if (heading<0) return null;
            var current=Forward(rotation);
            if (Safe(f.Here,current) && Safe(origin!.Value,current) && (landing==null || Safe(landing.Value,current))) return null;
            var direction=Bearings[heading];
            return Safe(f.Here,direction) ? direction : null;
        }
    }

    unsafe void TryFace(IPlayerCharacter me,long due,bool west)
    {
        // The arrow's status clock can expire slightly before its jump effect.
        // Keep correcting intervening attacks until the hit, with a bounded grace.
        long left=due-f.T;
        if (replay || due==0 || left>1500 || (west ? left < -500 : left<=0) || f.T<nextTurn ||
            !f.Practice && !Svc.Condition[ConditionFlag.InCombat] || left>650 && me.IsCasting ||
            !float.IsFinite(me.Rotation) || !Inside(f.Here,21) || !float.IsFinite(me.Position.Y)) return;
        var correction=west ? -Vector2.UnitX : gaze!.Correction(f,me.Rotation);
        if (correction is not Vector2 direction) return;
        nextTurn=f.T+100;
        if (!GameAutoFaceEnabled) return;
        var manager=ActionManager.Instance();
        if (manager==null) return;
        var aim=me.Position+new Vector3(direction.X,0,direction.Y)*10;
        manager->AutoFaceTargetPosition(&aim);
    }

    static bool GameAutoFaceEnabled =>
        Svc.GameConfig.TryGet(UiControlOption.AutoFaceTargetOnAction,out bool enabled) && enabled;

    const uint Mint=0xFFE1FF5A,Ink=0xFF211208,Amber=0xFF45CCFF,Pink=0xFFD85BFF;
    const string WestReady="WEST OK";
    static readonly Cue MissingSlot=new("CHECK DPS POSITION · /splatoon p");
    Cue? previous;
    bool pointed;
    string? banner;
    (string? Action,string? Reminder,int Ticks,bool Urgent) lastBanner;
    (string Text,int Yards,int Ticks,bool Holding) lastLabel;
    string label="";

    public override void OnSetup()
    {
        void Ring(string name,uint color,float width) => Controller.RegisterElement(name,new Element(0) {
            Enabled=false,Filled=false,color=color,thicc=width,radius=width==0?0:.56f,
            overlayTextColor=color,overlayBGColor=0xF3211208,overlayVOffset=width==0?1.8f:.95f,overlayFScale=1.15f
        });
        Ring("AfterOutline",Ink,14); Ring("After",Pink,8);
        Ring("Outline",Ink,12); Ring("Move",Mint,7); Ring("Message",Amber,0);
        Controller.RegisterElement("Turn",new Element(2) { Enabled=false,color=Mint,thicc=7,radius=0,LineEndA=LineEnd.Arrow });
        Controller.RegisterElement("Exit",new Element(2) { Enabled=false,color=Mint,thicc=3,radius=0 });
    }
    void Show(string key,Vector2 pos,uint color,string text="",bool line=false)
    {
        if (!Controller.TryGetElementByName(key,out var e)) return;
        e.SetRefPosition(new Vector3(pos.X,0,pos.Y));
        e.Enabled=true; e.color=e.overlayTextColor=color; e.overlayText=text;
        e.tether=line; e.LineEndA=line && key=="Move"?LineEnd.Arrow:LineEnd.None;
    }
    void ClearDisplay()
    {
        Controller.Hide();
        if (previous!=null && f.C.LogChanges) PluginLog.Information($"{LogTag} {f.T} cue ended");
        previous=null;
    }
    static bool OnFloor(Vector2 p,Phase phase) => phase switch {
        Phase.Vault => MathF.Abs(p.X-100)<22 && MathF.Abs(p.Y-100)<22,
        Phase.Dragons or Phase.Nidhogg or Phase.Eyes or Phase.King => MathF.Abs(p.X-100)<21 && MathF.Abs(p.Y-100)<21,
        _ => Inside(p,20.99f)
    };
    internal void Render(Cue? cue,Frame frame)
    {
        if (cue==null) { if (previous!=null) ClearDisplay(); return; }
        if (previous!=null) Controller.Hide();
        if (cue.To is Vector2 outside && !OnFloor(outside,frame.Phase)) cue=new(cue.Text+" · CHECK POSITION",Due:cue.Due);
        bool line=false,hold=false;
        int yards=0;
        if (cue.To is Vector2 end && !cue.MarkerOnly) {
            float distance=Vector2.Distance(frame.Here,end);
            // Once on the ring, small position corrections shouldn't toggle
            // the arrow each frame. A changed target never inherits the hold.
            bool staying=!pointed && previous is {MarkerOnly:false,To:Vector2 old} &&
                old==end && previous.Arrival==cue.Arrival && previous.Text==cue.Text;
            float radius=cue.Arrival+(staying?MathF.Min(.2f,cue.Arrival*.5f):0);
            // Only generous bait/spread spots opt in. Do not recapture a
            // sub-yalm drift just before release, or delay a new destination.
            if (staying && cue.QuietFinish && cue.Due>0 && cue.Due-frame.T is >=-200 and <=200)
                radius=Math.Max(radius,1);
            hold=cue.Reached ?? distance<=radius;
            line=!hold;
            if (line && frame.C.Distances) {
                if (cue.Via is Vector2 turn) distance=Vector2.Distance(frame.Here,turn)+Vector2.Distance(turn,end);
                yards=(int)MathF.Ceiling(distance);
            }
        }
        int ticks=frame.C.Countdowns && !cue.SharedTimer && cue.Due>frame.T?(int)((cue.Due-frame.T+99)/100):0;
        bool showHold=hold && !cue.PassThrough;
        if (lastLabel!=(cue.Text,yards,ticks,showHold)) {
            lastLabel=(cue.Text,yards,ticks,showHold);
            label=showHold && !cue.Text.StartsWith("HOLD",StringComparison.Ordinal) && !cue.Text.StartsWith("WAIT",StringComparison.Ordinal)
                ? "HOLD · "+cue.Text : cue.Text;
            if (yards>0) label+=$" · {yards}y";
            if (ticks>0) label+=$" · {ticks/10}.{ticks%10}s";
        }
        if (frame.C.Previews && !cue.MarkerOnly && cue.Later is Vector2 later && OnFloor(later,frame.Phase) &&
            Vector2.DistanceSquared(later,cue.To??frame.Here)>=1) {
            Show("AfterOutline",later,Ink);
            Show("After",later,Pink,string.IsNullOrEmpty(cue.After)?"NEXT":cue.After);
        }
        if (cue.To is Vector2 goal) {
            // A knight on the route changes the first leg, not the blue
            // destination or tower preview. Only that first leg gets an arrow.
            bool direct=line && cue.Via==null;
            Show("Outline",goal,Ink,line:direct);
            Show("Move",goal,cue.MarkerOnly?Amber:Mint,label,direct);
            if (line && cue.Via is Vector2 via && Controller.TryGetElementByName("Turn",out var turnLine) &&
                Controller.TryGetElementByName("Exit",out var exitLine)) {
                var corner=new Vector3(via.X,0,via.Y);
                turnLine.SetOffPosition(new Vector3(frame.Here.X,0,frame.Here.Y));
                turnLine.SetRefPosition(corner);
                exitLine.SetOffPosition(corner);
                exitLine.SetRefPosition(new Vector3(goal.X,0,goal.Y));
                turnLine.Enabled=exitLine.Enabled=true;
            }
        } else Show("Message",frame.Here,Amber,label);
        if (frame.C.LogChanges && (previous!=cue || pointed!=line))
            PluginLog.Information($"{LogTag} {frame.T} {frame.Slot} {frame.Phase} {cue.Text} here={frame.Here:F1} to={cue.To:F1} next={cue.Later:F1} arrow={line} due={cue.Due} via={cue.Via:F1}");
        previous=cue; pointed=line;
    }
    public override void OnUpdate()
    {
        bool ready=Ready();
        var me=BasePlayer;
        if (me is not {IsDead:false,CurrentHp:>0} || !ready || !Inside(f.Here,32)) {
            ClearBanner();
            if (!ready && !locked && !betweenPulls && zone==Raid && Svc.Condition[ConditionFlag.InCombat] &&
                me is { IsDead:false } && me.GetRole()==CombatRole.DPS) Render(MissingSlot,f);
            else ClearDisplay();
            return;
        }
        var move=mechanic?.Read(f);
        Render(move,f);
        string? face=gaze?.Read(f,move);
        string? action=face ?? move?.ActionText;
        if (move is { FaceWest:true } drop) {
            // Within 4° of west the heading contributes <1y of error at 14y.
            // Confirm observed rotation, never a requested turn or arrival.
            bool aligned=MathF.Sin(me.Rotation)<=-.99756405f;
            action=aligned ? WestReady : "FACE WEST";
            if (!aligned && f.C.AutoFaceWest) TryFace(me,drop.Due,west:true);
        } else if (face!=null && f.C.AutoFaceGaze) TryFace(me,gaze!.Due,west:false);
        string? reminder=mechanic switch {
            Vault vault=>vault.Interrupt(f) ?? vault.Knockback(f),
            Thordan thordan=>thordan.Departure(f) ?? thordan.Knockback(f),
            _=>null
        };
        if (reminder==null && f.C.Mitigation && !f.Practice) reminder=mitigation.Read(f);
        long due=face!=null ? gaze!.Due : move?.ActionDue ?? 0;
        bool timed=action!=null && due>0;
        bool urgent=action!=null && (face!=null || !timed || due<=f.T);
        int ticks=!timed || due<=f.T ? 0 : f.C.Countdowns ? (int)((due-f.T+99)/100) : -1;
        if (lastBanner==(action,reminder,ticks,urgent)) return;
        if (f.C.LogChanges) {
            if (action!=lastBanner.Action || urgent!=lastBanner.Urgent)
                PluginLog.Information($"{LogTag} {f.T} {f.Slot} {f.Phase} {action??"action ended"}{(timed && due<=f.T?" NOW":"")} due={due}");
            if (reminder!=null && reminder!=lastBanner.Reminder &&
                (lastBanner.Reminder==null || reminder.EndsWith(" NOW",StringComparison.Ordinal)))
                PluginLog.Information($"{LogTag} {f.T} {f.Slot} {f.Phase} {reminder}");
        }
        lastBanner=(action,reminder,ticks,urgent);
        if (ticks>0) action+=face==null && move is { SharedTimer:true }
            ? $" IN {ticks/10}.{ticks%10}s" : $" · {ticks/10}.{ticks%10}s";
        else if (face==null && timed) action+=ticks<0?" SOON":" NOW";
        // A second physical ranged can have a Sacred Sever mit due during the gaze.
        banner=action==null?reminder:reminder==null?action:$"{action}  |  {reminder}";
    }
    void ClearBanner() { banner=null; lastBanner=default; }

    // Facing, interrupts and mitigation never replace the movement instruction.
    unsafe void DrawReminder()
    {
        if (banner is not string text || Svc.ClientState.TerritoryType!=zone ||
            BasePlayer is not {IsDead:false,CurrentHp:>0} me || me.EntityId!=f.Me || me.ClassJob.RowId!=f.Job) return;
        var view=ImGui.GetMainViewport();
        float font=ImGui.GetFontSize(),ui=font/16f;
        var pad=new Vector2(9,4)*ui;
        var available=view.Size-2*pad;
        if (available.X<=0 || available.Y<=0) return;
        bool now=lastBanner.Urgent || text.EndsWith(" NOW",StringComparison.Ordinal) ||
            mechanic is Vault && text.StartsWith("HEAD GRAZE",StringComparison.Ordinal);
        var measure=ImGui.CalcTextSize(text);
        float scale=MathF.Min(now?1.85f:1.5f,MathF.Min(available.X/measure.X,available.Y/measure.Y));
        var size=measure*scale+2*pad;
        var head=me.Position+Vector3.UnitY*me.Struct()->Height;
        if (!Svc.GameGui.WorldToScreen(head,out var anchor) && !Svc.GameGui.WorldToScreen(me.Position,out anchor))
            anchor=view.Pos+view.Size*.5f;
        var p=anchor-new Vector2(size.X/2,size.Y+40*ui);
        if (p.Y<view.Pos.Y && Svc.GameGui.WorldToScreen(me.Position,out var feet)) p.Y=feet.Y+24*ui;
        p=Vector2.Clamp(p,view.Pos,view.Pos+view.Size-size);
        var draw=ImGui.GetForegroundDrawList(view);
        uint fill=lastBanner.Action==WestReady ? 0xFF70F555u : now ? 0xFF00FFFFu : Amber;
        draw.AddRectFilled(p,p+size,fill,5*ui);
        draw.AddText(ImGui.GetFont(),font*scale,p+pad,0xFF000000,text);
    }

    // Shared by the door's first Faith and the outer Sanctity soaks.
    // The PlayStation launches intentionally never request immunity.
    struct Immunity
    {
        internal bool Used;
        (string Action, int Tick) label;
        string? text;

        internal string? Read(Frame f, long press, long impact)
        {
            if (Used || f.T >= impact || f.Has(f.Me,1209) || f.Has(f.Me,160)) return null;
            string action = f.Job switch {
                25 or 27 or 35 or 42 => "SURECAST",
                20 or 22 or 23 or 30 or 31 or 34 or 38 or 39 or 41 => "ARM'S LENGTH",
                _ => "KB IMMUNE"
            };
            int tick = press <= f.T ? 0 : f.C.Countdowns ? (int)((press - f.T + 99) / 100) : -1;
            if (label != (action,tick)) {
                label = (action,tick);
                text = tick == 0 ? action + " NOW" : tick < 0 ? action + " SOON" :
                    $"{action} · {tick/10}.{tick%10}s";
            }
            return text;
        }
    }

    // Ulti Strats Vault Toolbox 802461081524561; door preset 1-4 north, A-D south.
    internal sealed class Vault : IMechanic
    {
        enum Step { Start, Opener, Donut, Blaze, Loose, North, South, Opposite, Dash, Tip, West, Shapes, Spread, Regroup, Dimension, Done }
        Step step;
        long due, until, firstSlash, faithCast, flightUntil;
        Immunity immunity;
        Vector2? grinnaux, away, tip, exit;
        bool full, heldOut;
        readonly HashSet<uint> north = new(), south = new();
        readonly Dictionary<uint,(Vector2 Pos,long Since)> claims = new(3);
        Vector2 start;
        bool staged;
        long spacingUntil;
        int lane = -1;
        uint shape, circle, partner, eastCandidate;
        int circleSide = -1;
        Vector2 eastSample;
        long eastSince, shapeStart;
        bool circleLocked;
        uint interruptCaster;
        long interruptDue;
        int interruptTick;
        string? interruptText;

        void Begin(Step next, long expires, long countdown = 0)
        {
            step = next;
            until = expires;
            due = countdown;
        }

        // Only Adelphel's wall spawn is a tell. Quantize away the small spawn offset:
        // a 16y push needs to land precisely between the two tears.
        static Vector2? Cardinal(Vector2? p)
        {
            if (p is not { } wall) return null;
            int dir = Oct(wall);
            return (dir & 1) == 0 && Vector2.DistanceSquared(wall, Clock(dir, 22)) < 4
                ? Clock(dir, 1) - Centre : null;
        }

        void Second(long t)
        {
            firstSlash = t;
            claims.Clear();
            spacingUntil = 0;
            lane = -1;
            Begin(Step.South, t + 9000, t + 7100);
        }

        public void Event(in Signal e, Frame f)
        {
            long t = e.T;
            if (e.Kind == Kind.Icon)
            {
                uint who = e.Target != 0 ? e.Target : e.Source;
                if (e.Id == 234 && step <= Step.South)
                {
                    if (who == 0 || f.Seat(who) < 0 && !f.Players.ContainsKey(who)) return;
                    if (step < Step.North) Begin(Step.North, t + 8500);
                    if (step == Step.North && north.Count < 4) north.Add(who);
                    else if (!north.Contains(who)) south.Add(who);
                }
                else if (e.Id is >= 281 and <= 284 && step <= Step.Shapes)
                {
                    if (step != Step.Shapes)
                    {
                        grinnaux = null;
                        Begin(Step.Shapes, t + 9500);
                    }
                    if (who == f.Me && shape == 0)
                    {
                        shape = e.Id;
                        shapeStart = t;
                    }
                    else if (e.Id == 281 && who != f.Me && f.Seat(who) >= 4 && circle == 0)
                    {
                        circle = who;
                        if (circle != partner) eastCandidate = 0;
                    }
                }
                return;
            }
            if (e.Kind == Kind.Link)
            {
                if (e.Id == 84 && step < Step.Opener) Begin(Step.Opener, t + 10000);
                if (e.Id == 9 && partner == 0 && (e.Source == f.Me || e.Target == f.Me))
                {
                    uint other = e.Source == f.Me ? e.Target : e.Source;
                    if (other != f.Me && f.Seat(other) >= 4) partner = other;
                }
                return;
            }
            if (e.Kind == Kind.Cast)
            {
                switch (e.Id)
                {
                    case 25300 when step == Step.Start:
                        Begin(Step.Opener, t + 15000);
                        break;
                    case 25306 when step < Step.Donut:
                        grinnaux = e.Pos;
                        Begin(Step.Donut, t + 6500, t + 5000);
                        break;
                    case 25309 when step <= Step.Blaze:
                        Begin(Step.Blaze, t + 6500, t + 5000);
                        break;
                    case 25302 when step <= Step.North && due == 0:
                        Begin(Step.North, t + 8000, t + 6100);
                        break;
                    case 25300 when step is Step.Opposite or Step.Dash:
                        away ??= -Cardinal(e.Pos);
                        break;
                    case 25308 when step < Step.West:
                        grinnaux = e.Pos;
                        away ??= -Cardinal(f.Npc(0x3139)?.Pos);
                        if (step < Step.Opposite || step == Step.Opposite && due == 0) {
                            faithCast = t;
                            Begin(Step.Opposite, t + 5500, t + 4000);
                        }
                        break;
                    case 25296 when step < Step.West:
                        Begin(Step.West, t + 11000);
                        break;
                    case 25310 when step <= Step.Shapes:
                        if (step < Step.Shapes)
                        {
                            grinnaux = null;
                            Begin(Step.Shapes, t + 9000);
                        }
                        break;
                    case 25308 when step is Step.West or Step.Shapes && due == 0:
                        grinnaux = e.Pos ?? f.Npc(0x313A)?.Pos;
                        Begin(Step.Shapes, t + 6800, t + 4000);
                        break;
                    case 25296 when step is Step.Spread or Step.Regroup && interruptDue == 0:
                        interruptCaster = e.Source;
                        interruptDue = t + 4000;
                        break;
                    case 25306 or 25307 when step < Step.Dimension && step != Step.Donut && step != Step.Blaze:
                        full = e.Id == 25307;
                        grinnaux = e.Pos ?? f.Npc(0x313A)?.Pos;
                        if (full && grinnaux is Vector2 origin)
                        {
                            heldOut = Vector2.DistanceSquared(f.Here, origin) >= 49;
                            exit = heldOut ? f.Here : FullExit(origin, f);
                        }
                        Begin(Step.Dimension, t + 6200, t + 5000);
                        break;
                }
                return;
            }
            if (e.Kind != Kind.Hit) return;
            switch (e.Id)
            {
                case 25306 when step == Step.Donut:
                    Begin(Step.Blaze, t + 6500, t + 5000);
                    break;
                case 25309 when step < Step.Loose:
                    Begin(Step.Loose, t + 11500);
                    break;
                case 25302 when step <= Step.North:
                    Begin(Step.North, t + 3000, t + 1100);
                    break;
                case 25365 when step <= Step.South:
                    if (step < Step.South) Second(t - 6000);
                    due = t + 1100;
                    break;
                case 25303 or 25582 when step <= Step.South:
                    // Four lasers and one cone share a snapshot; don't count helpers.
                    if (step < Step.South) Second(t);
                    else if (t - firstSlash > 3500)
                    {
                        grinnaux = null;
                        // In the seven recorded door sequences, the cast started
                        // 3.92–3.94s after the second set of slashes.
                        faithCast = t + 3930;
                        Begin(Step.Opposite, t + 9800);
                    }
                    break;
                case 7548 or 7559 when step == Step.Opposite && e.Source == f.Me:
                    immunity.Used = true;
                    break;
                case 25308 when step <= Step.Opposite:
                    away ??= -Cardinal(f.Npc(0x3139)?.Pos);
                    if (!immunity.Used && !f.Has(f.Me,1209) && !f.Has(f.Me,160)) flightUntil = t + 1100;
                    Begin(Step.Dash, t + 5500);
                    break;
                case 25294 when step is Step.Opposite or Step.Dash:
                    // Only dash one decides the safe quadrant; later dashes cross both axes.
                    if (away is { } back && Cardinal(e.Pos) is { } side && Vector2.Dot(back, side) == 0)
                        tip = Centre + (back + side) * 10.6f;
                    Begin(Step.Tip, t + 9000);
                    break;
                case 25308 when step is Step.Shapes or Step.West:
                    flightUntil = t + 1100;
                    Begin(Step.Spread, t + 3700, t + 2600);
                    break;
                case 25311 when step < Step.Regroup:
                    Begin(Step.Regroup, t + 6500);
                    break;
                case 25296 when e.Source == interruptCaster:
                case 7551 or 7538 when interruptCaster != 0 && e.Target == interruptCaster:
                    interruptDue = 0;
                    break;
                case 25306 or 25307 when step == Step.Dimension:
                case 25292 or 25293:
                    Begin(Step.Done, t);
                    break;
            }
        }

        internal string? Knockback(Frame f) => step == Step.Opposite
            ? immunity.Read(f,faithCast,faithCast + 4000) : null;

        internal string? Interrupt(Frame f)
        {
            if (interruptDue <= f.T || f.Job is not (23 or 31 or 38)) return null;
            const string action = "HEAD GRAZE · ADELPHEL NOW";
            if (!f.C.Countdowns) return action;
            int tick = (int)((interruptDue - f.T + 99) / 100);
            if (interruptTick != tick)
            {
                interruptTick = tick;
                interruptText = $"{action} · {tick / 10}.{tick % 10}s LEFT";
            }
            return interruptText;
        }

        // Full Dimension is a 6y circle. Pick one exit at cast start, not a
        // new radial every frame. Keep the player on their side where possible.
        static Vector2? FullExit(Vector2 boss, Frame f)
        {
            Vector2 offset = f.Here - boss;
            var outwards = offset.LengthSquared() < .01f ? Vector2.UnitY : Vector2.Normalize(offset);
            for (int i = 0; i < 8; i++)
            {
                int turn = (i % 2 == 0 ? -i : i + 1) / 2;
                var point = boss + Rotate(outwards, turn * MathF.PI / 4) * 7.5f;
                if (MathF.Abs(point.X - 100) >= 21 || MathF.Abs(point.Y - 100) >= 21) continue;
                if (offset.LengthSquared() >= 36 && Segment(boss, f.Here, point) <= 6) continue;
                bool blocked = false;
                foreach (var a in f.Actors)
                    if (a.Base == 0x330F && !a.Dead && Segment(a.Pos, f.Here, point) <= 9) { blocked = true; break; }
                if (!blocked) return point;
            }
            return null;
        }
        static Vector2 Ray(int i, bool second)
        {
            float z = second ? 1 : -1;
            return Centre + new Vector2(i switch { 0 => -2, 1 => -1, 2 => 1, _ => 2 }, z * (i is 0 or 3 ? 1 : 2)) * 3.5f;
        }

        // A body crossing between two rays is not two settled lane claims.
        // The 2y claim circles don't intersect. The wider beams can, so
        // test actual collision risk separately from who owns which spot.
        bool Settled(Frame f, uint id, out Vector2 point)
        {
            if (f.At(id) is not Vector2 p || Vector2.DistanceSquared(p, Centre) < 36)
            {
                claims.Remove(id);
                point = default;
                return false;
            }
            point = p;
            if (!claims.TryGetValue(id, out var prior) || Vector2.DistanceSquared(prior.Pos, p) > .25f)
            {
                claims[id] = (p, f.T);
                return false;
            }
            return f.T - prior.Since >= 300;
        }

        static int Claim(Vector2 p, bool second)
        {
            for (int i = 0; i < 4; i++)
                if (Vector2.DistanceSquared(p, Ray(i, second)) <= 4) return i;
            return -1;
        }

        static bool Overlap(Vector2 mine, Vector2 other) =>
            Segment(mine, Centre, Centre + (other - Centre) * 2) < 4 ||
            Segment(other, Centre, Centre + (mine - Centre) * 2) < 4;

        // Allow half a second to react and the full walk at 6y/s.
        static bool Reachable(Frame f, Vector2 goal, long remaining) =>
            remaining >= 500 + Vector2.Distance(f.Here, goal) * (1000f / 6);

        Cue Slash(Frame f)
        {
            bool second = step == Step.South;
            bool marked = second ? south.Contains(f.Me) : north.Contains(f.Me);
            bool stack = second && north.Contains(f.Me);
            if (!marked && !stack)
            {
                if (north.Count == 4) marked = second;
                else if (!second || south.Count != 4) return new("CHECK LASER MARK", Due: due);
                stack = !marked;
            }
            if (stack) return new(second ? "STACK N" : "STACK S", Clock(second ? 0 : 4, 4.5f), Due: due);

            if (lane < 0)
            {
                start = f.Here;
                staged = Inside(start, 5.5f);
                // A real ray or a wide lateral setup is deliberate. A small
                // offset in the stack (or a distant previous spot) isn't.
                lane = Claim(start, second);
                if (lane < 0)
                {
                    lane = f.Melee ? (f.First ? 1 : 2) : (f.First ? 0 : 3);
                    if (staged && MathF.Abs(start.X - Centre.X) >= 3)
                        for (int i = 0; i < 4; i++)
                            if (Vector2.DistanceSquared(start, Ray(i, second)) < Vector2.DistanceSquared(start, Ray(lane, second)))
                                lane = i;
                }
            }
            if (second && south.Count < 4 && north.Count == 4)
                foreach (uint id in f.Seats)
                    if (id != 0 && !north.Contains(id)) south.Add(id);

            // Only flex while still staged, and only for three distinct,
            // stationary claims. Starting the walk locks it through impact.
            if (staged && Vector2.DistanceSquared(start, f.Here) > .25f) staged = false;
            int occupied = 0;
            Span<Vector2> others = stackalloc Vector2[3];
            int count = 0;
            foreach (uint id in second ? south : north)
            {
                if (id == f.Me || !Settled(f, id, out var p)) continue;
                others[count++] = p;
                if (staged)
                {
                    int slot = Claim(p, second);
                    if (slot >= 0) occupied |= 1 << slot;
                }
                if (count == 3) break;
            }
            if (due != 0 && BitOperations.PopCount((uint)occupied) == 3)
            {
                int open = BitOperations.TrailingZeroCount(~(uint)occupied);
                if (Reachable(f, Ray(open, second), due - f.T))
                {
                    if (lane != open) spacingUntil = 0;
                    lane = open;
                }
                staged = false;
            }

            var goal = Ray(lane, second);
            bool correct = false;
            foreach (var other in others[..count])
            {
                if (Overlap(goal, other))
                {
                    // Warn immediately; bridge short clear samples at the beam boundary.
                    spacingUntil = f.T + 180;
                    break;
                }
                if (Vector2.DistanceSquared(f.Here, goal) < 1 && Overlap(f.Here, other)) correct = true;
            }
            if (f.T < spacingUntil) return new("LASER • CHECK SPACING", goal, Due: due, MarkerOnly: true);
            return new Cue(second ? "FLEX S • LASER" : "FLEX N • LASER", goal, second ? null : Clock(0, 4.5f),
                second ? "" : "STACK N", due, .25f) { Reached = correct ? false : null };
        }

        static Vector2? Launch(int dir, Vector2 boss)
        {
            Vector2 landing = Clock(dir, dir is 2 or 6 ? 19.5f : 21);
            Vector2 delta = landing - boss;
            return delta.LengthSquared() < 17 * 17 ? null : landing - Vector2.Normalize(delta) * 16;
        }

        int ShapeSide(Frame f, Vector2? origin)
        {
            if (shape == 282) return 7;
            if (shape == 283) return 5;
            if (shape != 281) return -1;
            if (circleLocked || step == Step.Spread) return circleSide;

            uint other = circle != 0 ? circle : partner;
            int seat = f.Seat(other);
            if (seat < 4) return -1;

            // West is the common staging point, not a claim. Give both DPS
            // complementary instructions immediately, even before either moves.
            circleSide = f.Index < seat ? 6 : 2;
            long remaining = (due != 0 ? due : shapeStart + 4000) - f.T;
            // Leave time for a full W/E exchange, even if I'm already east.
            if (remaining < 1800)
            {
                circleLocked = true;
                return circleSide;
            }
            if (origin is not Vector2 boss || !f.Players.TryGetValue(other, out var peer) ||
                Launch(2, boss) is not Vector2 east)
            {
                eastCandidate = 0;
                return circleSide;
            }
            bool mineEast = Vector2.DistanceSquared(f.Here, east) <= 2.25f;
            bool otherEast = Vector2.DistanceSquared(peer, east) <= 2.25f;
            if (mineEast == otherEast)
            {
                eastCandidate = 0;
                return circleSide;
            }

            // A single circle must actually stop at the launch, not just
            // pass through it. Keep that declaration through the regroup.
            uint claimant = mineEast ? f.Me : other;
            Vector2 point = mineEast ? f.Here : peer;
            if (eastCandidate != claimant || Vector2.DistanceSquared(eastSample, point) > .25f)
            {
                eastCandidate = claimant;
                eastSample = point;
                eastSince = f.T;
            }
            else if (f.T - eastSince >= 300)
            {
                int side = mineEast ? 2 : 6;
                if (Launch(side, boss) is Vector2 goal && Reachable(f, goal, remaining)) circleSide = side;
                circleLocked = true;
            }
            return circleSide;
        }

        Cue Shapes(Frame f)
        {
            // Use the fixed formation while Grinnaux is moving. Only Faith
            // Unmoving supplies the actual launch origin; never chase him.
            Vector2? origin = due == 0 ? Centre : grinnaux;
            int dir = ShapeSide(f, origin);
            Vector2? edge = dir < 0 ? null : Clock(dir, dir is 2 or 6 ? 20.5f : 25);
            if (step == Step.Spread)
                return new("BREAK • SPREAD", edge, Due: due, MarkerOnly: f.T < flightUntil);
            string label = dir switch
            {
                7 => "TRIANGLE NW · TAKE KB", 5 => "SQUARE SW · TAKE KB",
                6 => "CIRCLE W · TAKE KB", 2 => "CIRCLE E · TAKE KB",
                _ => shape == 281 ? "CIRCLE • SPLIT E/W · TAKE KB" : "CHECK SHAPE · TAKE KB"
            };
            if (dir < 0 || origin is not { } boss) return new(label, Due: due);
            // Aim from the cast origin, then stretch out after the forced push.
            if (Launch(dir, boss) is not Vector2 launch) return new(label, edge, Due: due, MarkerOnly: true);
            return new(label, launch, edge, "THEN SPREAD", due, .32f);
        }

        public Cue? Read(Frame f)
        {
            if (f.T >= until) return null;
            switch (step)
            {
                case Step.Opener: return new("STACK S", Clock(4, 4.4f));
                case Step.Donut:
                case Step.Blaze:
                    Vector2? boss = grinnaux ?? f.Npc(0x313A)?.Pos;
                    return new(step == Step.Blaze ? "STACK S" : "IN • STACK S", boss + new Vector2(0, 4.4f), Due: due);
                case Step.Loose: return new("LOOSE SPREAD");
                case Step.North:
                case Step.South: return Slash(f);
                case Step.Opposite:
                    away ??= -Cardinal(f.Npc(0x3139)?.Pos);
                    return away == null && due == 0 ? null : new("ANTI-KB • OPPOSITE", (grinnaux ?? Centre) + away * 3.8f, Due: due, Arrival: .28f);
                case Step.Dash: return new("WATCH FIRST DASH", Centre + away * 10.6f, MarkerOnly:f.T < flightUntil);
                case Step.Tip:
                    if (tip is not { } to) return new("STAR TIP • FIRST DASH SIDE");
                    foreach (var a in f.Actors)
                    {
                        if (a.Base != 0x330F || a.Dead) continue;
                        if (Vector2.DistanceSquared(a.Pos, to) <= 81) return new("STAR TIP • STAY INSIDE RIFT");
                        if (Segment(a.Pos, f.Here, to) <= 9) return new("CURVE IN • STAR TIP", to, MarkerOnly: true);
                    }
                    return new("STAR TIP", to, Arrival: .45f);
                case Step.West: return new("SHAPES • PREP W", Clock(6, 3.5f));
                case Step.Shapes:
                case Step.Spread: return Shapes(f);
                case Step.Regroup: return new("REGROUP", Centre);
                case Step.Dimension:
                    if (!full) return new("IN", grinnaux, Due: due, Arrival: 5);
                    if (grinnaux is not Vector2 centre) return new("OUT", Due: due);
                    float radiusSq = Vector2.DistanceSquared(f.Here, centre);
                    if (radiusSq >= 49) heldOut = true;
                    else if (heldOut && radiusSq < 6.8f * 6.8f)
                    {
                        // Only a new departure from safety can require another
                        // exit. Never point across the disk to the original side.
                        heldOut = false;
                        if (exit is not Vector2 old || Vector2.Dot(f.Here - centre, old - f.Here) < 0)
                            exit = FullExit(centre, f);
                    }
                    return new Cue("OUT", exit, Due: due) { Reached = heldOut };
                default: return null;
            }
        }
    }

    // Both prisons use HMRT, E/W/E/W (Toolboxes 802461081524561 and 999851866521561).
    internal sealed class Rewind : IMechanic
    {
        static readonly Vector2 Prison = new(89, 100);
        readonly HashSet<uint> skyblind = new();
        Vector2? charibert;
        int wave, carriedWave;
        long until, next, lastCone, carriedAt, dropDue, spearDue;
        bool dropped, pureEnded;

        void Cone(long t)
        {
            if (wave != 0 && t - lastCone <= 2500) return;
            ++wave;
            lastCone = t;
            next = t + 5000;
        }

        void Carry()
        {
            if (carriedWave != 0) return;
            carriedAt = lastCone;
            carriedWave = wave;
        }

        public void Event(in Signal e, Frame f)
        {
            long t = e.T;
            switch (e.Kind, e.Id)
            {
                case (Kind.Hit, 25313) when until == 0:
                    until = t + 40000;
                    break;
                case (Kind.Cast, 25316) when next == 0 && wave == 0:
                    charibert = e.Pos;
                    next = t + 15400;
                    until = t + 37500;
                    break;
                case (Kind.Hit, 25369):
                    // Two simultaneous cones, five seconds between pairs.
                    Cone(t);
                    if (e.Has(f.Me) && !dropped) Carry();
                    break;
                case (Kind.Gain, 2661):
                    // Status updates can refine the timer but are not another pair of cones.
                    if (skyblind.Add(e.Target)) Cone(t);
                    if (e.Target == f.Me && !dropped)
                    {
                        Carry();
                        if (e.Remaining > 0) dropDue = t + (long)(e.Remaining * 1000);
                    }
                    break;
                case (Kind.Lose, 2661) when e.Target == f.Me:
                case (Kind.Cast, 25370) when carriedWave != 0 && t - carriedAt > 3000 && e.Pos is { } p && Vector2.DistanceSquared(p, f.Here) < 9:
                    dropped = true;
                    break;
                case (Kind.Hit, 25316):
                    pureEnded = true;
                    break;
                case (Kind.Cast, 26971):
                    pureEnded = true;
                    spearDue = t + 11000;
                    break;
                case (Kind.Hit, 26971 or 25367):
                    spearDue = -1;
                    break;
            }
        }

        public Cue? Read(Frame f)
        {
            if (pureEnded)
            {
                if (f.Phase != Phase.Rewind || spearDue < 0) return null;
                if (f.Npc(0x2E22) is { } spear)
                    return spear.Targetable ? new("KILL SPEAR", spear.Pos, Due: spearDue, MarkerOnly: true) : null;
                if (f.T >= spearDue) return null;
                // Npc omits corpses. Remember a confirmed kill through despawn,
                // but don't treat a missing actor during Pierce as a kill.
                foreach (var actor in f.Actors)
                    if (actor.Base == 0x2E22 && actor.Dead)
                    {
                        spearDue = -1;
                        return null;
                    }
                return new("KILL SPEAR", Due: spearDue);
            }
            if (f.T >= until) return null;
            // Stand north of Charibert at the pull-in point. Split the baits on
            // his south side inside the prison; both DPS of a pair drop together.
            charibert ??= f.Npc(0x313B)?.Pos;
            float baitY = charibert is { Y: > 100 } c ? MathF.Min(c.Y + 1.8f, Prison.Y + 8.1f) : Prison.Y + 8.1f;
            Vector2 bait = new(Prison.X + (f.First ? -2.4f : 2.4f), baitY);
            int turn = f.Melee ? 2 : 3;
            // If we actually caught an earlier cone, alternate with its pair.
            bool west = carriedWave == 0 ? f.Melee : carriedWave % 2 == 0;
            Vector2 drop = Prison + new Vector2(west ? -5.5f : 5.5f, 3);
            if (!dropped && (carriedWave != 0 || f.Has(f.Me, 2661)))
                return new(west ? "DROP W" : "DROP E", drop, Prison, "BACK IN", dropDue, .5f);
            if (!dropped && wave < turn)
            {
                string label = f.Melee ? (f.First ? "BAIT 2/4 SW" : "BAIT 2/4 SE") : (f.First ? "BAIT 3/4 SW" : "BAIT 3/4 SE");
                if (wave == turn - 1)
                    return new(label, bait, drop, west ? "DROP W" : "DROP E", next, .4f);
                return new("STACK N", Prison, bait, label, next > 0 ? next + 5000 * (turn - 2 - wave) : 0);
            }
            return new("BACK IN", Prison);
        }
    }

    internal sealed class Thordan : IMechanic
    {
        // NDX-6bF2djrDMB-v (Strength), 2CYKJu6IHzBdolZu (DRK), Src8CpFxCAUUuZEM (role adjust).
        enum Part { Start, Bait, Side, Cleaves, Lightning, Rings, Dodge, Leaps, Soak, Rest, Swords, Middle, Ice, First, Run, Land, End, Swing, Done }
        const float Degree = MathF.PI / 180, Edge = 19.5f;
        Part part;
        long expires, mercy, coneDue, lineDue, lightning, ringAt, blueDue, stackDue, soakDue, iceDue, firstDue, secondDue, push, swing;
        int thrusts, lane = -1, ring, north = -1, blueSide = -1, soak = -1;
        readonly StackSignal[] stackSignals = new StackSignal[8];
        int stackCall = -1;
        long blueSince;
        Vector2? impact, blueTurn;
        Vector2 pendingBlue;
        bool lightningHit, blueClaimed, regrouping;
        Vector2 opener = Centre;
        readonly HashSet<uint> blue = new();
        readonly Vector2?[] leapTowers = new Vector2?[8];
        readonly uint[] swords = new uint[2];
        readonly HashSet<uint> flares = new();
        int drk = -1, turn, severs;
        long severAt, gazeStart;
        bool orbClear;
        readonly HashSet<uint> prey = new();
        // Each quadrant owns three possible edge towers (middle, CW, CCW). 12..15 are NE, SE, SW, NW.
        readonly Vector2?[] first = new Vector2?[16], second = new Vector2?[8];
        static readonly string[] TowerNames = [
            "OUTER N", "OUTER N CW", "OUTER N CCW", "OUTER E", "OUTER E CW", "OUTER E CCW",
            "OUTER S", "OUTER S CW", "OUTER S CCW", "OUTER W", "OUTER W CW", "OUTER W CCW",
            "INNER NE", "INNER SE", "INNER SW", "INNER NW"
        ];
        static readonly string[] Ride = [
            "RIDE KB · N", "RIDE KB · NE", "RIDE KB · E", "RIDE KB · SE",
            "RIDE KB · S", "RIDE KB · SW", "RIDE KB · W", "RIDE KB · NW"
        ];
        const int SoakToPush = 10400, CometInterval = 1430;
        int quadrant = -1, picked = -1, oppositeStart = -1, drops;
        uint firstLayout, checkedLayout, signallingPlayer;
        Vector2 signalPosition;
        long lastDrop, runStart, signalSince;
        bool markedRole, signalled, showedSide, restacked;
        bool? ride;
        string? firstLabel;
        MeteorPath? meteors;
        Immunity immunity;
        Vector2? back, flank;
        int cuts;
        bool right;
        long lastCut;

        void Advance(Part next, long now, int lifetime = 0)
        {
            if (next < part) return;
            // A later cast in the same step can outlast the opening visual or icon.
            expires = next == part ? Math.Max(expires, now + lifetime) : now + lifetime;
            part = next;
        }

        public void Event(in Signal e, Frame f)
        {
            switch (e.Kind)
            {
                case Kind.Timeline when e.Id == 0x1E43 && part <= Part.Lightning:
                    if (e.Base is >= 0x3159 and <= 0x315B) Thrust(e.Pos ?? f.At(e.Source));
                    if (e.Base == 0x315D && (e.Pos ?? f.At(e.Source)) is Vector2 quake && Inside(quake, 9))
                        impact ??= quake;
                    break;
                case Kind.Icon when e.Id == 330 && part <= Part.Leaps:
                    if (e.Target == 0 || !blue.Add(e.Target)) break;
                    // All three icons are one wave. In the live logs, Leap,
                    // Rage and Conviction hit at +9.12, +9.57 and +12.87s.
                    if (blueDue == 0)
                    {
                        blueDue = e.T + 9100;
                        if (stackDue == 0) stackDue = e.T + 9550;
                        if (soakDue == 0) soakDue = e.T + 12850;
                    }
                    if (part != Part.Dodge || e.T > expires) Advance(Part.Leaps, e.T, 13500);
                    break;
                case Kind.Icon when e.Id is 50 or 51:
                    Advance(Part.Swords, e.T, 18000);
                    swords[e.Id - 50] = e.Target;
                    IdentifyKnights(f);
                    break;
                case Kind.Icon when e.Id == 285:
                case Kind.Gain when e.Id == 562:
                    prey.Add(e.Target);
                    Advance(Part.Ice, e.T, 13000);
                    break;
                case Kind.Cast: Cast(e, f); break;
                case Kind.Hit: Hit(e, f); break;
            }
        }

        void Cast(in Signal e, Frame f)
        {
            long t = e.T;
            switch (e.Id)
            {
                case 25544:
                    if (part < Part.Lightning)
                    {
                        opener = e.Pos ?? f.Npc(0x313C)?.Pos ?? Centre;
                        mercy = t + 3000;
                        Advance(Part.Bait, t, 5000);
                    }
                    else lineDue = t + 3000;
                    break;
                case 25545: Dodge(t); break;
                case 25555: Advance(Part.Lightning, t, 19000); break;
                case 25556:
                    Advance(Part.Lightning, t, 7500);
                    Thrust(e.Pos ?? f.At(e.Source));
                    break;
                case 25548:
                    Advance(Part.Lightning, t, 7500);
                    if (lightning == 0) lightning = t + 6170;
                    break;
                case 25557: case 25558:
                    if ((e.Pos ?? f.At(e.Source)) is Vector2 centre && Inside(centre, 9)) impact = centre;
                    break;
                case 25563: case 25564: case 25550: case 25566: case 25567:
                    // Collapse can start during Mercy. Cache the tells, but stay out of the cones.
                    if (part is not (Part.Rings or Part.Dodge) || t > expires) Advance(Part.Leaps, t, 12000);
                    // Dragon's Rage's 4.7s cast is only a visual. Do not
                    // release the stack until the 25551 damage packet.
                    if (e.Id == 25550)
                    {
                        stackDue = t + 6100;
                        if (north < 0 && e.Pos is Vector2 bossPos && !Inside(bossPos, 15)) north = Oct(bossPos);
                    }
                    if (e.Id == 25566 && north < 0 && e.Pos is Vector2 herald && !Inside(herald, 15))
                        north = (Oct(herald) + 4) & 7;
                    if (e.Id == 25567 && e.Pos is { } tower && !Inside(tower, 9) && Inside(tower, 15))
                    {
                        leapTowers[Oct(tower)] = tower;
                        soakDue = t + 11000;
                    }
                    break;
                case 25542: case 25543: Advance(Part.Rest, t); break;
                case 25569:
                    Advance(Part.Swords, t, 26000);
                    if (gazeStart == 0) gazeStart = t + 16630;
                    break;
                case 25552:
                    Advance(Part.Swords, t, 14000);
                    if (severs == 0) gazeStart = t;
                    IdentifyKnights(f);
                    break;
                case 25574: case 28590: case 28591: case 28592: case 29564:
                    Advance(Part.Ice, t, 13000);
                    if (e.Id == 29564 && e.Pos is { } spot)
                    {
                        int index = TowerIndex(spot);
                        firstLayout |= 1u << index;
                        first[index] = spot;
                        if (firstDue == 0) firstDue = t + 12000;
                    }
                    else if (iceDue == 0 && e.Id != 29564) iceDue = t + (e.Id is 28591 or 28592 ? 7500 : 7000);
                    break;
                case 28651 when e.Pos is { } end:
                    int direction = Oct(end);
                    // Keep the original launch point through sub-yalm packet rounding.
                    if (second[direction] is not { } prior || Vector2.DistanceSquared(prior,end) > .05f * .05f)
                        second[direction] = end;
                    if (secondDue == 0) {
                        secondDue = t + 11000;
                        StartRun(f,t,8050);
                    }
                    break;
                case 25308:
                    StartRun(f,t,4000);
                    if (part == Part.Run) push = t + 4000;
                    break;
                case 25536: case 25537:
                    if (part == Part.Done || (part == Part.Swing && t - swing < 6000)) break;
                    part = Part.Swing;
                    swing = t;
                    expires = t + 6500;
                    right = e.Id == 25536;
                    cuts = 0;
                    lastCut = 0;
                    var boss = f.Npc(0x313C);
                    back = flank = null;
                    if ((e.Pos ?? boss?.Pos) is { } at && (e.Rotation ?? boss?.Rotation) is { } facing)
                    {
                        var front = Forward(facing) * 3.5f;
                        if (Inside(at - front)) back = at - front;
                        var side = at + Rotate(front, (right ? 60 : -60) * Degree);
                        if (Inside(side)) flank = side;
                    }
                    break;
                case 25539: Advance(Part.Done, t); break;
            }
        }

        Vector2 OpeningDodge(Dps slot) => opener + new Vector2(slot == Dps.M2 ? -5 : 5, 2);

        void Dodge(long t)
        {
            if (part < Part.Lightning) Advance(Part.Side, t, 2200);
            else if (part == Part.Rings) Advance(Part.Dodge, t, 2200);
            else return;
            coneDue = t + 1560;
        }

        void Hit(in Signal e, Frame f)
        {
            long t = e.T;
            switch (e.Id)
            {
                case 25531 when part == Part.Start:
                    opener = f.Npc(0x313C)?.Pos ?? Centre;
                    Advance(Part.Bait, t, 13000);
                    break;
                case 25544: Dodge(t); break;
                case 25545:
                    if (part < Part.Lightning) Advance(Part.Cleaves, t, 5300);
                    else Advance(Part.Leaps, t, 11500);
                    break;
                case 25555: Advance(Part.Lightning, t, 15000); break;
                case 25549: lightningHit = true; break;
                case >= 25558 and <= 25562:
                    if (e.Id - 25557 <= ring) break;
                    ring = (int)e.Id - 25557;
                    ringAt = t;
                    // Near groups move on ring 2, about 180ms before the
                    // next cast starts. The opener's clock is unrelated.
                    if (lineDue == 0) lineDue = t + 5100 - (ring - 1) * 1900;
                    Advance(Part.Rings, t, 6700);
                    if (ring >= 2) IdentifyNorth(f);
                    if (ring == 5) Advance(Part.Leaps, t, 10000);
                    break;
                case 25565 when part == Part.Leaps && blue.Contains(f.Me):
                case 25551 when part == Part.Leaps:
                    IdentifyNorth(f);
                    if (north >= 0)
                    {
                        bool marked = blue.Contains(f.Me);
                        // Rage releases the tower already shown, not a new rank from the pile.
                        int side = marked ? BlueSide(f, true) : StackSide(f);
                        if (side >= 0) soak = (north + side) & 7;
                    }
                    Advance(Part.Soak, t, 5000);
                    break;
                case 25567: case 25568: Advance(Part.Rest, t); break;
                case 25569: Advance(Part.Swords, t, 21500); break;
                case 25571:
                    if (severs == 0 && gazeStart == 0) gazeStart = t - 4920;
                    if (severs == 0 || t - severAt > 900) { ++severs; severAt = t; }
                    FinishSever(t);
                    break;
                case 25295:
                    if (e.Source != 0) flares.Add(e.Source);
                    // A missed explosion elsewhere must not hide the local safe spot. The
                    // third flare is on the rim; the fifth is on the chord between charges.
                    if (!orbClear && turn != 0 && drk >= 0 && (e.Pos ?? f.At(e.Source)) is { } orb)
                    {
                        bool third = ((drk + turn) & 2) == 0;
                        var target = Wall(drk, turn * 33.75f);
                        if (third == !Inside(orb, 18) && (Vector2.DistanceSquared(orb, target) < 64 ||
                            Vector2.DistanceSquared(orb, 2 * Centre - target) < 64)) orbClear = true;
                    }
                    FinishSever(t);
                    break;
                case 25575: case 28591: case 28592:
                    // The ice pair hits ~180ms after the fire. Neither releases Prey.
                    if (firstDue == 0) firstDue = t + (e.Id == 25575 ? 4250 : 4420);
                    Advance(Part.First, t, 5800);
                    break;
                case 29564: StartRun(f,t,SoakToPush); break;
                case 25577:
                    if (part < Part.Run) StartRun(f,t,SoakToPush - CometInterval);
                    if (drops == 0 || t - lastDrop > 700) { ++drops; lastDrop = t; }
                    break;
                case 7548 or 7559 when part == Part.Run && e.Source == f.Me:
                    immunity.Used = true;
                    break;
                case 25308 when part < Part.Land:
                    push = t;
                    Advance(Part.Land, t, 4100);
                    break;
                case 28651: case 25534: Advance(Part.End, t); break;
                case 25538 when part == Part.Swing:
                    if (cuts == 0 || t - lastCut > 500) { ++cuts; lastCut = t; }
                    break;
            }
        }

        void FinishSever(long t)
        {
            if (flares.Count >= 18 && severs >= 4) Advance(Part.Middle, t, 6500);
        }

        void Thrust(Vector2? point)
        {
            if (lane >= 0 || point is not { } p || Inside(p, 16)) return;
            thrusts |= 1 << (Oct(p) & 3);
            // The intact axis runs between the numbered half (SW through NW plus S) and letters.
            lane = thrusts switch { 14 => 0, 13 => 1, 11 => 2, 7 => 3, _ => -1 };
        }

        static Vector2 Wall(int oct, float degrees) => Centre + Rotate(Clock(oct, Edge) - Centre, degrees * Degree);

        Vector2 ConeExit(Frame f) => Clock(lane + (f.First ? 4 : 0) + (f.Melee ? 1 : 7), 6);

        Cue? Strength(Frame f)
        {
            if (lane < 0) return part == Part.Lightning ? null : new("DODGE RINGS · BAIT IN LINE");
            int axis = lane + (f.First ? 4 : 0);
            var dodge = ConeExit(f);
            if (part == Part.Dodge) return new Cue("DODGE CONES", dodge, Due:coneDue) { QuietFinish = true };
            bool spreading = part == Part.Lightning || ring == 1 && !lightningHit && lightning != 0;
            Vector2? stage = null;
            bool far = false;
            if (impact is Vector2 epicentre)
            {
                // Project the appropriate safe band onto the party's axis.
                // Ring 2 covers 6–12y, ring 3 covers 12–18y from the knight.
                var unit = Clock(axis, 1) - Centre;
                var offset = epicentre - Centre;
                float along = Vector2.Dot(offset, unit);
                far = Vector2.DistanceSquared(Clock(axis, 6.5f), epicentre) > 121;
                float radius = far ? 19.25f : 13.5f;
                float r = along + MathF.Sqrt(radius * radius - offset.LengthSquared() + along * along);
                stage = Clock(axis, Math.Clamp(r, 12, Edge));
            }
            if (spreading)
                return new Cue("LIGHTNING · SPREAD", Wall(axis, f.Melee ? 17 : -17), stage,
                    stage == null ? "" : far ? "WAIT 3" : "WAIT 2", lightning, .45f) { QuietFinish = true };

            // On the far side only ~1.3s separates ring 3 and the cone
            // snapshot. Bait on the same line farther out, inside ring 4.
            var bait = Clock(axis, far ? 9.5f : 6.5f);
            if (stage == null && ring < 3) return new("DODGE RINGS · BAIT IN LINE", Later: bait);
            int release = far ? 3 : 2;
            if (ring < release)
                return new Cue(far ? "REGROUP · WAIT FOR 3" : "REGROUP · WAIT FOR 2", stage, bait,
                    far ? "AFTER 3" : "AFTER 2", ringAt + (release - ring) * 1900, .3f) {
                    // A small drift can cross the near ring's 12y boundary.
                    QuietFinish = impact is { } source && Vector2.DistanceSquared(f.Here,source) > (far ? 18*18 : 12*12)
                };
            return new("LINE BAIT", bait, dodge, "THEN SIDE", lineDue);
        }

        void IdentifyNorth(Frame f)
        {
            if (north >= 0) return;
            if (f.Npc(0x3139) is { } a && f.Npc(0x3158) is { } b && !Inside(a.Pos, 5) && !Inside(b.Pos, 5))
            {
                int diff = (Oct(a.Pos) - Oct(b.Pos)) & 7;
                if (diff is 2 or 6) north = Oct(Centre * 3 - a.Pos - b.Pos);
            }
            if (north < 0 && part == Part.Leaps && f.Npc(0x313C) is { } boss && !Inside(boss.Pos, 15)) north = Oct(boss.Pos);
            if (north < 0 && part == Part.Leaps)
            {
                // A missing knight on reload need not lose the soak. Only
                // the two southern diagonals lack towers in a complete set.
                int missing = 0;
                for (int i = 0; i < 8; i++) if (leapTowers[i] == null) missing |= 1 << i;
                for (int i = 0; i < 8; i++)
                    if (missing == ((1 << ((i + 3) & 7)) | (1 << ((i + 5) & 7)))) { north = i; break; }
            }
        }

        // NAUR leaves lanes open. Offer the three marked and unmarked
        // players separate M1 M2 R1 R2 H1 H2 orders, not a PF assignment.
        int Preference(Frame f)
        {
            if (blue.Count != 3) return -1;
            int before = 0;
            foreach (uint id in blue)
            {
                int seat = f.Seat(id);
                if (seat < 2) return -1;
                if (seat >= 4 && seat < f.Index) ++before;
            }
            return blue.Contains(f.Me) ? before : (int)f.Slot - before;
        }

        Vector2 BlueSpot(int side) => Wall(north + side, side == 4 ? 0 : side == 2 ? 8 : -8);

        int BlueSide(Frame f, bool hit)
        {
            // Only our own feet can replace the offer. Require a settled
            // edge early, but honor the actual wall choice at Leap.
            if (!blueClaimed || hit)
            {
                int chosen = (Oct(f.Here) - north) & 7;
                if (chosen is 2 or 4 or 6 && !Inside(f.Here, 17) && Vector2.DistanceSquared(f.Here, BlueSpot(chosen)) <= 9)
                {
                    if (Vector2.DistanceSquared(f.Here, pendingBlue) > .25f)
                    {
                        pendingBlue = f.Here;
                        blueSince = f.T;
                    }
                    if (hit || f.T >= blueDue - 3500 || f.T - blueSince >= 250)
                    {
                        blueClaimed = true;
                        blueSide = chosen;
                        blueTurn = null;
                    }
                }
                else pendingBlue = default;
            }
            if (blueClaimed) return blueSide;
            int rank = Preference(f);
            // A personal icon can arrive one frame ahead of the other two.
            // A marked melee can already offer W, a ranged player S.
            int side = rank >= 0 ? 6 - 2 * rank : f.Melee ? 6 : 4;
            if (blueSide != side)
            {
                blueSide = side;
                blueTurn = null;
                var target = BlueSpot(side);
                foreach (var knight in f.Actors)
                {
                    if (knight.Base is not (0x3139 or 0x3158) || knight.Dead || Segment(knight.Pos, f.Here, target) >= 3) continue;
                    // Pass behind the knight instead of cutting over its tether.
                    float sign = Vector2.Dot(knight.Pos - Centre, Clock(north + 2, 1) - Centre);
                    blueTurn = Centre + Rotate(Clock(north + 4, 14) - Centre, (sign > 0 ? -35 : 35) * Degree);
                    break;
                }
            }
            return blueSide;
        }

        // Read each player's deliberate offset from the king's axis, not
        // their order inside the final stack. Returning to mid isn't a new call.
        struct StackSignal
        {
            Vector2 anchor;
            long since;
            internal float? Offset;

            internal void Observe(Vector2? pos, Vector2 forward, Vector2 right, long now)
            {
                if (pos is not { } p || Vector2.Dot(p - Centre, forward) < 16 ||
                    MathF.Abs(Vector2.Dot(p - Centre, right)) > 6.5f)
                {
                    anchor = default;
                    return;
                }
                if (Vector2.DistanceSquared(p, anchor) > .25f)
                {
                    anchor = p;
                    since = now;
                    return;
                }
                if (now - since < 250) return;
                float x = Vector2.Dot(p - Centre, right);
                if (MathF.Abs(x) >= 1.5f) Offset = x;
                else if (MathF.Abs(x) <= .75f) Offset ??= 0;
            }
        }

        void ReadStackSignals(Frame f, Vector2 stack)
        {
            if (regrouping) return;
            // Give the party time to close up. In particular, never reinterpret
            // the final few steps or the positions in the damage packet.
            if (stackDue != 0 && f.T >= stackDue - 2000 ||
                stackCall is 0 or 2 && Vector2.DistanceSquared(f.Here, stack) <= 1)
            {
                regrouping = true;
                return;
            }
            if (stackCall == 1 || stackDue != 0 && f.T >= stackDue - 2500) return;

            var forward = Clock(north, 1) - Centre;
            var right = new Vector2(-forward.Y, forward.X);
            ref var mine = ref stackSignals[f.Index];
            mine.Observe(f.Here, forward, right, f.T);
            float leftmost = float.PositiveInfinity, rightmost = float.NegativeInfinity;
            for (int i = 2; i < 8; i++)
            {
                uint id = f.Seats[i];
                if (i == f.Index || blue.Contains(id) || f.Seat(id) != i) continue;
                ref var peer = ref stackSignals[i];
                peer.Observe(f.At(id), forward, right, f.T);
                if (peer.Offset is not float x) continue;
                leftmost = Math.Min(leftmost, x);
                rightmost = Math.Max(rightmost, x);
            }
            if (mine.Offset is not float own) return;
            // Two separated calls bracketing us leave the middle. A side
            // needs our own lean; two people bunched to our left cannot send us right.
            if (own - leftmost >= 1.1f && rightmost - own >= 1.1f) stackCall = 1;
            else if (own != 0) stackCall = 1 + Math.Sign(own);
        }

        int StackSide(Frame f)
        {
            if (blue.Count != 3) return -1;
            int rank = stackCall >= 0 ? stackCall : Preference(f);
            return rank < 0 ? -1 : (rank + 7) & 7;
        }

        // Six fixed 12y sockets rotate with the king. A verified cast
        // refines its socket but is not required to preview the next spot.
        Vector2 Tower(int octant) => leapTowers[octant] ?? Clock(octant, 12);

        Cue? Leaps(Frame f)
        {
            if (part == Part.Soak)
                return soak < 0 ? new("TAKE CALLED TOWER", Due: soakDue) :
                    new(!blue.Contains(f.Me) && stackCall < 0 ? "PREF · TAKE TOWER" : "TAKE TOWER", Tower(soak), Due: soakDue);
            IdentifyNorth(f);
            if (!blue.Contains(f.Me))
            {
                if (blue.Count != 3) {
                    // Cones resolve ~0.4s before the icons. Keep the previous
                    // ring as a reference, never a return command or a guessed lane.
                    return lane >= 0 && coneDue != 0 && f.T <= coneDue + 1200
                        ? new Cue("WAIT FOR MARK",ConeExit(f)) { Reached = true } : null;
                }
                if (north < 0) return new("STACK · FIND KING", Due: stackDue);
                var stack = Clock(north, Edge);
                ReadStackSignals(f, stack);
                int side = StackSide(f);
                if (side < 0) return new("STACK · SIGNAL L / MID / R", stack, Due: stackDue, Arrival: 2);
                // Show the side about 2.5y off center, on the same safe arc.
                // The tower stays pink until Rage hits, including during regroup.
                var signal = regrouping || side == 0 ? stack : Wall(north, side == 7 ? -7.5f : 7.5f);
                var (label, next) = side switch
                {
                    7 => (regrouping ? "STACK · THEN LEFT" : stackCall < 0 ? "STACK · OFFER LEFT" : "STACK · LEFT", "THEN LEFT"),
                    1 => (regrouping ? "STACK · THEN RIGHT" : stackCall < 0 ? "STACK · OFFER RIGHT" : "STACK · RIGHT", "THEN RIGHT"),
                    _ => (regrouping ? "STACK · THEN MID" : stackCall < 0 ? "STACK · OFFER MID" : "STACK · MID", "THEN MID")
                };
                return new(label, signal, Tower((north + side) & 7), next, stackDue, regrouping ? 1.1f : .75f);
            }
            if (north < 0) return new("BLUE · FIND KING", Due: blueDue);
            int laneSide = BlueSide(f, false);
            var point = BlueSpot(laneSide);
            if (blueTurn is Vector2 via && (Vector2.DistanceSquared(f.Here, via) < 1 ||
                Vector2.Dot(f.Here - via, point - via) >= 0 && !Inside(f.Here, 13))) blueTurn = null;
            string dir = laneSide == 6 ? "W" : laneSide == 4 ? "S" : "E";
            return new Cue((blueClaimed ? "BLUE · " : "BLUE · PREF ") + dir, point,
                Tower((north + laneSide) & 7), "THEN TOWER", blueDue, .45f) { Via = blueTurn };
        }

        void IdentifyKnights(Frame f)
        {
            if (severs > 0) return;
            if (drk < 0 && f.Npc(0x3130) is { } knight && !Inside(knight.Pos, 8) && (Oct(knight.Pos) & 1) != 0)
                drk = Oct(knight.Pos);
            // Janlenoux always dashes north, Adelphel south. They start at +/-5 on the E-W line.
            if (turn != 0) return;
            foreach (var a in f.Actors)
            {
                if (a.Base is not (0x3158 or 0x3139) || MathF.Abs(a.Pos.Y - 100) > 1 || MathF.Abs(MathF.Abs(a.Pos.X - 100) - 5) > 1) continue;
                turn = (a.Pos.X < 100) == (a.Base == 0x3158) ? 1 : -1;
                break;
            }
        }

        int SwordSide(Frame f)
        {
            if (swords[0] == f.Me) return 0;
            if (swords[1] == f.Me) return 1;
            uint partner = f.Seats[f.Index ^ 1];
            if (partner != 0 && swords[0] == partner) return 1;
            if (partner != 0 && swords[1] == partner) return 0;
            if (swords[0] == 0 || swords[1] == 0) return -1;
            if (partner == 0 && (f.Seat(swords[0]) < 0 || f.Seat(swords[1]) < 0)) return -1;
            return f.First ? 0 : 1;
        }

        Cue? Sever(Frame f)
        {
            if (swords[0] == 0 && swords[1] == 0) return null;
            if (drk < 0 || turn == 0) IdentifyKnights(f);
            int group = SwordSide(f);
            if (group < 0 || drk < 0) return null;
            if (turn == 0) return new(group == 0 ? "AWAY FROM DRK" : "BEHIND DRK");
            int axis = (drk + (group == 0 ? 4 : 0)) & 7;
            // Towards N/S the third pair of flares clears the next notch. Towards E/W it is
            // the fifth pair. The latter start is the narrow gap midway between adjacent orbs.
            bool early = ((axis + turn) & 2) == 0;
            var start = Wall(axis, turn * (early ? 14 : 11.25f));
            var next = Wall(axis, turn * 33.75f);
            // Measured from Dragon's Gaze: flare pairs 3, 5 and 9. The
            // timers are previews; only the actual hits release movement.
            if (orbClear || flares.Count >= (early ? 6 : 10))
                return new Cue(turn > 0 ? "CW · STACK" : "CCW · STACK", next, Centre, "AFTER FLARES",
                    gazeStart == 0 ? 0 : gazeStart + 11270, .4f) { QuietFinish = true };
            string text = group == 0 ? "STACK 1 · WAIT FOR ORB" : "STACK 2 · WAIT FOR ORB";
            return new(text, start, next, turn > 0 ? "THEN CW" : "THEN CCW",
                gazeStart == 0 ? 0 : gazeStart + (early ? 8090 : 9350), .35f);
        }

        static int DefaultQuadrant(int seat) => seat switch { 0 or 6 => 0, 3 or 5 => 1, 1 or 7 => 2, _ => 3 };

        void ResolveRole(Frame f)
        {
            if (quadrant >= 0) return;
            int marked = 0;
            foreach (uint id in prey)
            {
                int seat = id == f.Me ? f.Index : f.Seat(id);
                if (seat < 0) continue;
                if (seat < 4) { quadrant = DefaultQuadrant(f.Index); return; }
                marked |= 1 << DefaultQuadrant(seat);
            }
            if (marked == 0) return;
            markedRole = true;
            int q = DefaultQuadrant(f.Index);
            bool mine = (marked & (1 << q)) != 0;
            if (mine && (q & 1) == 0) { quadrant = q; return; }
            if (BitOperations.PopCount((uint)marked) != 2) return;
            if (!mine && (q & 1) == 1) quadrant = q;
            else
            {
                // Both melees marked: swap within light parties. One marked: swap with the
                // unmarked ranged, even when they belong to different light parties.
                if (marked == 10) quadrant = 3 - q;
                else if (mine) quadrant = (marked & 1) == 0 ? 0 : 2;
                else quadrant = (marked & 2) != 0 ? 1 : 3;
            }
        }

        static int TowerIndex(Vector2 point)
        {
            if (Inside(point, 7)) return Oct(point) / 2 + 12;
            var v = point - Centre;
            int q = ((int)MathF.Round(MathF.Atan2(v.X, -v.Y) / (MathF.PI / 2))) & 3;
            float x = Vector2.Dot(v, Clock((q * 2 + 2) & 7, 1) - Centre);
            return q * 3 + (MathF.Abs(x) < 4 ? 0 : x > 0 ? 1 : 2);
        }

        static int AssignedTower(uint layout, int mine, bool priority)
        {
            // Each quadrant has one or two outer towers. A pair with only
            // one outer tower must send the non-meteor role to an inner.
            int waiting = 0, free = (int)(layout >> 12);
            for (int q = 0; q < 4; q++)
            {
                int count = BitOperations.PopCount((layout >> (3 * q)) & 7);
                if (count is 0 or 3) return -1;
                if (count == 1) waiting |= 1 << q;
            }
            int start = 3 * mine;
            uint outer = (layout >> start) & 7;
            // Prefer a diametrically opposite N/S pair, then middle, CW, CCW.
            uint aligned = (mine & 1) == 0 ? outer & (layout >> (3 * (mine ^ 2))) : 0;
            int primary = BitOperations.TrailingZeroCount(aligned != 0 ? aligned : outer);
            if (priority) return start + primary;
            outer &= ~(1u << primary);
            if (outer != 0) return start + BitOperations.TrailingZeroCount(outer);

            // Award adjacent clockwise towers first, then continue clockwise past claimed ones.
            for (int step = 0; step < 4; step++)
                for (int q = 0; q < 4; q++)
                {
                    int dest = (q + step) & 3;
                    if ((waiting & (1 << q)) == 0 || (free & (1 << dest)) == 0) continue;
                    if (q == mine) return 12 + dest;
                    waiting &= ~(1 << q);
                    free &= ~(1 << dest);
                }
            return -1;
        }

        static int CertainTower(uint seen, int q, bool priority)
        {
            int count = BitOperations.PopCount(seen);
            if (count >= 8) return count == 8 ? AssignedTower(seen, q, priority) : -1;
            // A partial cast batch is enough only if all legal completions
            // select the same observed tower. Stop on the first disagreement.
            int choice = -1;
            bool Agree(uint layout, int from, int missing)
            {
                if (missing == 0)
                {
                    int tower = AssignedTower(layout, q, priority);
                    if (tower < 0) return true;
                    if ((seen & (1u << tower)) == 0) return false;
                    if (choice < 0) choice = tower;
                    return choice == tower;
                }
                for (int i = from; i <= 16 - missing; ++i)
                {
                    uint bit = 1u << i;
                    if ((layout & bit) == 0 && !Agree(layout | bit, i + 1, missing - 1)) return false;
                }
                return true;
            }
            return Agree(seen, 0, 8 - count) ? choice : -1;
        }

        void PickTower()
        {
            if (quadrant < 0 || firstLayout == checkedLayout) return;
            checkedLayout = firstLayout;
            if (picked < 0) picked = CertainTower(firstLayout, quadrant, markedRole);
            if (markedRole && (quadrant & 1) == 0 && oppositeStart < 0)
                oppositeStart = CertainTower(firstLayout, quadrant ^ 2, true);
        }

        void ReadSignal(Frame f, bool eastWest)
        {
            if (signalled || picked is < 0 or >= 12 || (eastWest ? prey.Count != 2 : markedRole)) return;
            var rightAxis = Clock(quadrant * 2 + 2, 1) - Centre;
            bool Lean(uint id, Vector2 pos)
            {
                float x = Vector2.Dot(pos - Centre, rightAxis);
                if (MathF.Abs(x) < 2) return false;
                int called = 3 * quadrant + (x > 0 ? 1 : 2);
                if (first[called] == null) return false;
                if (signallingPlayer != id || Vector2.DistanceSquared(pos, signalPosition) > .25f)
                {
                    signallingPlayer = id;
                    signalPosition = pos;
                    signalSince = f.T;
                }
                if (f.T - signalSince >= 300)
                {
                    signalled = true;
                    if (picked == called)
                    {
                        showedSide = false;
                        for (int i = 3 * quadrant; i < 3 * quadrant + 3; ++i)
                            if (i != called && first[i] != null) { picked = i; break; }
                    }
                }
                return true;
            }

            if (eastWest)
            {
                // Support adjustments can put a tank here. Even a centered second
                // support makes the pairing ambiguous; don't pick the louder lean.
                uint partner = 0;
                Vector2 feet = default;
                for (int i = 0; i < 4; ++i)
                {
                    uint id = f.Seats[i];
                    if (f.Seat(id) != i || prey.Contains(id) || !f.Players.TryGetValue(id, out var pos) ||
                        Oct(pos) != quadrant * 2 || Inside(pos, 9)) continue;
                    if (partner != 0) { signallingPlayer = 0; return; }
                    partner = id;
                    feet = pos;
                }
                if (partner != 0 && Lean(partner, feet)) return;
            }
            else
            {
                // Only Prey leads a north/south pair.
                foreach (uint id in prey)
                    if (f.At(id) is { } pos && Oct(pos) == quadrant * 2 && !Inside(pos, 9) && Lean(id, pos)) return;
            }
            signallingPlayer = 0;
        }

        Cue? Ice(Frame f)
        {
            ResolveRole(f);
            bool meteor = prey.Contains(f.Me);
            if (quadrant < 0 && part == Part.Ice)
                return new Cue("CHECK PREY · PAIR UP") { ActionText = meteor ? "METEORS" : null };
            PickTower();
            Vector2 spot = default;
            string text = meteor ? "PREY · ICE PAIR" : "ICE · PAIR";
            float arrival = .65f;
            if (part == Part.Ice)
            {
                spot = Clock(2 * quadrant, 11.25f);
                bool pair = !meteor && (quadrant & 1) != 0 && picked is >= 0 and < 12 &&
                    BitOperations.PopCount((firstLayout >> (3 * quadrant)) & 7) == 2;
                if (pair)
                {
                    // Fire can release the pair 4.42s before tower one. Leave a
                    // full second to show a trade, then 2.5s to stack for real.
                    long snapshot = firstDue - 4420;
                    if (iceDue != 0) snapshot = Math.Min(snapshot, iceDue);
                    if (showedSide && Vector2.DistanceSquared(f.Here, spot) <= 1) restacked = true;
                    if (!restacked && snapshot - f.T > 3500) ReadSignal(f, true);
                    if (!restacked && snapshot - f.T > 2500 && picked % 3 != 0)
                    {
                        bool cw = picked % 3 == 1;
                        spot = Centre + Rotate(spot - Centre, (cw ? 11.25f : -11.25f) * Degree);
                        text = cw ? "ICE · PAIR · CW" : "ICE · PAIR · CCW";
                        if (Vector2.DistanceSquared(f.Here, spot) <= 1) showedSide = true;
                    }
                    else arrival = 1;
                }
                else if ((quadrant & 1) == 0) ReadSignal(f, false);
            }
            var tower = picked >= 0 ? first[picked] : null;
            if (meteor && meteors == null && tower is { } start)
                meteors = PlanMeteors(f,start,false);
            if (part == Part.Ice)
                return new Cue(text, spot, meteors?.First ?? tower,
                    picked < 0 ? "" : meteor ? "DROP 1/7" : TowerNames[picked], iceDue, arrival)
                {
                    ActionText = !meteor ? null : quadrant == 0 ? "METEORS · NORTH" : "METEORS · SOUTH"
                };
            if (meteor) return MeteorPath.Soak(f,firstDue,meteors,tower);
            if (picked < 0) return new("TAKE TOWER", Due:firstDue);
            // The first ring stays active until the soak. The pink setup point
            // belongs to the ice quadrant, not necessarily the inner tower.
            bool inside = picked >= 12;
            int dir = SecondDirection(false);
            firstLabel ??= TowerNames[picked] + (inside ? " · THEN " + Ride[dir] : " · IMMUNE LATER");
            return new(firstLabel, tower, inside ? Clock(dir, 2) : null, "KB SETUP", firstDue);
        }

        int SecondDirection(bool meteor) => (2 * quadrant + (meteor ? 4 : markedRole ? 0 : 1)) & 7;

        // Tower 1 is also the first placement. Comet damage follows the
        // placement by a full beat: do not wait for it to start running.
        sealed class MeteorPath
        {
            const float Rim = 19.9f, Stride = 22.5f * Degree;
            static readonly string[] Numbers = ["1/7","2/7","3/7","4/7","5/7","6/7","7/7"];
            readonly Vector2[] points;
            readonly string pace, finish;
            readonly bool continuous;
            Vector2? approach;
            int exit = 7;
            int lastIndex = -1;
            string caption = "";

            static float Angle(Vector2 a, Vector2 b) =>
                MathF.Atan2(a.X * b.Y - a.Y * b.X, Vector2.Dot(a,b));

            internal MeteorPath(Vector2 start, Vector2 other, int dest, bool staging)
            {
                var axis = Vector2.Normalize(start - Centre);
                float span = Angle(axis,other - Centre);
                if (span < 0) span += MathF.Tau;
                // In the 120/240 pattern start toward the side of the tower
                // that gives the short runner more room. Stay inside the soak.
                if (staging && (span < 135 * Degree || span > 225 * Degree)) {
                    float bias = (span < MathF.PI ? -3 : 3) * Degree;
                    axis = Rotate(axis,bias);
                    span -= bias;
                }
                // Reserve one full interval before the other first meteor.
                // Cap the stride even on the long side: no Sprint required.
                float step = Math.Min(Stride,span / 7);
                continuous = span >= 165 * Degree;
                pace = continuous ? "RUN CW" : span < 135 * Degree ? "STEP CW" : "PACE CW";
                finish = dest == 0 ? "CW · N TOWER" : "CW · S TOWER";
                // Go out from the ice pair before turning toward a side
                // tower. A straight diagonal can graze the intercardinal fire.
                if (staging && MathF.Abs(axis.X) > .25f) approach = Clock(dest + 4,16);
                var end = Clock(dest,Rim) - Centre;
                float tail = Angle(Rotate(axis,6 * step),end);
                int legs = Math.Max(1,(int)MathF.Ceiling(tail / Stride));
                points = new Vector2[7 + legs];
                for (int i=0;i<7;i++) points[i] = Centre + Rim * Rotate(axis,i * step);
                // Reach the outer half of the final tower without drawing
                // a chord through the fire/ice puddles after the seventh drop.
                for (int i=1;i<=legs;i++) points[6+i] = Centre + Rotate(end,tail * (i-legs) / legs);
            }

            internal Vector2 First => points[0];

            internal static Cue Soak(Frame f, long due, MeteorPath? path, Vector2? tower)
            {
                // The departure clock is personal even if the other start is missing.
                // Never turn an expired estimate into an instruction to leave early.
                if (path != null)
                {
                    if (path.lastIndex < 0) { path.lastIndex = 0; path.caption = "1/7 · THEN " + path.pace; }
                    if (path.approach is { } via && (Vector2.Dot(f.Here - via,via - Centre) >= -4 ||
                        Vector2.DistanceSquared(f.Here,path.First) <= 9)) path.approach = null;
                }
                bool timed = f.C.Countdowns && due > f.T;
                return new Cue(path?.caption ?? "1/7 · THEN CW", path?.First ?? tower, path?.points[1], Numbers[1], due, .4f)
                {
                    Via = path?.approach,
                    ActionText = timed ? "RUN CW" : due > 0 && due <= f.T ? "WAIT FOR SOAK" : "RUN CW AFTER SOAK",
                    ActionDue = timed ? due : 0
                };
            }

            static bool Passed(Vector2 here, Vector2 point)
            {
                var a = point - Centre;
                var b = here - Centre;
                return Vector2.Dot(a,b) > 0 && a.X * b.Y > a.Y * b.X;
            }

            internal Cue Read(Frame f, int index, long due, long towerDue)
            {
                if (index >= 7) {
                    while (exit < points.Length-1 && (Passed(f.Here,points[exit]) ||
                        Vector2.DistanceSquared(f.Here,points[exit]) <= 1)) ++exit;
                    index = exit;
                }
                bool dropping = index < 7;
                bool final = index == points.Length-1;
                if (lastIndex != index) {
                    lastIndex = index;
                    caption = dropping ? pace + " · " + Numbers[index] : finish;
                }
                var spot = points[index];
                // Don't send someone who is a little ahead backwards into a
                // previous drop. A late approach follows the rim, never mid.
                bool passed = dropping && Passed(f.Here,spot);
                Vector2? via = null;
                if (!passed && Vector2.DistanceSquared(f.Here,spot) > 100) {
                    var prior = points[index-1];
                    if (Vector2.DistanceSquared(f.Here,prior) > 100) {
                        // More than a beat behind: the nearest forward rim leg
                        // is still useful, but never claim it as a drop site.
                        int next = 1;
                        while (next < index && (Passed(f.Here,points[next]) ||
                            Vector2.DistanceSquared(f.Here,points[next]) <= 1)) ++next;
                        var ahead = points[next];
                        return new("CW · EDGE",ahead,spot,caption,dropping ? due : towerDue,
                            MarkerOnly:Vector2.DistanceSquared(f.Here,ahead) > 100) { PassThrough = true };
                    }
                    via = prior;
                }
                bool inTower = final && Vector2.DistanceSquared(f.Here,Centre + (spot - Centre) * (18 / Rim)) <= 2.4f * 2.4f;
                return new Cue(caption,spot,final ? null : points[index+1],index < 6 ? Numbers[index+1] : "NEXT",
                    dropping ? due : towerDue,final ? 1 : .45f) {
                    Via = via, Reached = passed || inTower ? true : null, PassThrough = !final && (!dropping || continuous)
                };
            }
        }

        MeteorPath? PlanMeteors(Frame f, Vector2 from, bool onSoak)
        {
            Vector2? opposite = oppositeStart < 0 ? null : first[oppositeStart];
            // Only the other starting drop bounds our available arc. Never
            // chase either runner once the first towers have resolved.
            if (onSoak)
                foreach (uint id in prey) {
                    if (id == f.Me || f.At(id) is not { } pos) continue;
                    int slot = TowerIndex(pos);
                    if (slot / 3 == (quadrant ^ 2) && first[slot] is { } tower &&
                        Vector2.DistanceSquared(pos,tower) <= 9) opposite = pos;
                }
            return opposite is { } b ? new MeteorPath(from,b,SecondDirection(true),!onSoak) : null;
        }

        void StartRun(Frame f, long t, int untilPush)
        {
            // First soak -> Faith was 10.37s in both live patterns. The second
            // ring and Faith casts also allow recovery after a missed soak event.
            if (part >= Part.Run) return;
            Advance(Part.Run,t,untilPush + 4100);
            push = t + untilPush;
            runStart = push - SoakToPush;
            ResolveRole(f);
            if (markedRole) ride = false;
            if (quadrant < 0) return;
            PickTower();
            if (!prey.Contains(f.Me)) {
                // Snapshot a communicated swap once. It changes how to get
                // there, never which second tower belongs to this player.
                if (picked >= 0) ride = picked >= 12;
                foreach (var p in first)
                    if (p is { } tower && Vector2.DistanceSquared(f.Here, tower) <= 9) { ride = Inside(tower, 7); break; }
                return;
            }
            if (untilPush == SoakToPush && !Inside(f.Here,14))
                meteors = PlanMeteors(f,f.Here,true) ?? meteors;
            else if (meteors == null && picked >= 0 && first[picked] is { } start)
                meteors = PlanMeteors(f,start,false);
        }

        // Recovered runs start at least one beat in; only the actual first soak
        // gets a GO call. The immunity deadline continues under this banner.
        internal string? Departure(Frame f) =>
            part == Part.Run && f.T - runStart is >= 0 and < 1100 && prey.Contains(f.Me) ? "GO CLOCKWISE NOW" : null;

        internal string? Knockback(Frame f)
        {
            if (part != Part.Run || ride != false) return null;
            // Fourth paired comet or the equivalent clock if packets are missed.
            long press = drops >= 4 && push - f.T <= 5000 ? f.T : push - 4600;
            return immunity.Read(f,press,push);
        }

        Cue Run(Frame f)
        {
            bool meteor = prey.Contains(f.Me);
            int dir = SecondDirection(meteor);
            // All eight second towers are at 18y. Don't wait 2.3s for their casts.
            Vector2? end = quadrant < 0 ? null : (second[dir] ??= Clock(dir,18));
            long towerDue = secondDue != 0 ? secondDue : push + 3000;
            if (meteor && meteors != null) {
                // Each 25577 pair corresponds to the next placement, not the
                // one just resolved on screen. A missed pair cannot stall the route.
                int index = part == Part.Land ? 7 : 1 + Math.Max(drops,(int)((f.T - runStart) / CometInterval));
                return meteors.Read(f,index,runStart + index * CometInterval,towerDue);
            }
            if (part == Part.Land) {
                // The effect precedes movement by ~0.5s and landing by ~1.15s.
                bool flying = ride == true && f.T < push + 1200;
                return new(flying ? "LAND HERE" : "SOAK TOWER", end, Due:towerDue,
                    Arrival:2.4f, MarkerOnly:flying);
            }
            if (ride == true && end is { } target)
                return new(Ride[dir], target - 16 * Vector2.Normalize(target - Centre), target, "LAND HERE", push, .22f);
            if (ride == null) return new("CHECK KB · TOWER", end, Due:push, MarkerOnly:true);
            if (meteor) return new("PREY · RUN CW ON EDGE",Due:push);
            bool arc = end is { } p && Segment(Centre, f.Here, p) < 18;
            return new("FOLLOW EDGE · TOWER", end, Due:push, MarkerOnly:arc);
        }

        public Cue? Read(Frame f)
        {
            if (f.T > expires) return null;
            switch (part)
            {
                case Part.Bait: return new Cue("BAIT SOUTH", opener + new Vector2(0, 4), OpeningDodge(f.Slot),
                    f.Slot == Dps.M2 ? "THEN WEST" : "THEN EAST", mercy) { QuietFinish = true };
                case Part.Side: return new Cue("DODGE CONES", OpeningDodge(f.Slot), Due:coneDue) { QuietFinish = true };
                case Part.Cleaves: return new("BEHIND KING", opener + new Vector2(0, 4));
                case Part.Lightning: case Part.Rings: case Part.Dodge: return Strength(f);
                case Part.Leaps: case Part.Soak: return Leaps(f);
                case Part.Swords: return Sever(f);
                case Part.Middle: return new("IN · TRUE NORTH", Centre);
                case Part.Ice: case Part.First: return Ice(f);
                case Part.Run: case Part.Land: return Run(f);
                case Part.Swing when cuts == 0: return new("BEHIND KING", back, flank, right ? "THEN RIGHT" : "THEN LEFT", swing + 3800);
                case Part.Swing when cuts < 3: return new(right ? "DODGE RIGHT" : "DODGE LEFT", flank, Due: swing + 5800);
                default: return null;
            }
        }
    }

    // UltiStrats 442165647202561: claim by preposition; arrows override the claim.
    internal sealed class Nidhogg : IMechanic
    {
        private enum Lane { Unknown, West, South, East }
        private static readonly int[] FlexOrder = { 1, 3, 2 };
        private sealed class Declaration
        {
            internal int Number;
            internal uint Symbol;
            internal Lane Confirmed;
            internal Lane Candidate { get; private set; }
            private Vector2 anchor;
            private long since;

            internal void SetNumber(int n)
            {
                if (Number == n) return;
                Number = n;
                Candidate = Confirmed = Lane.Unknown;
            }

            internal Lane Observe(Vector2? position, long now)
            {
                // Returning to stack ends the sample, not the declaration.
                // A missing player, unlike a visible player at mid, releases the lane.
                if (position is not Vector2 p)
                    return Candidate = Confirmed = Lane.Unknown;
                Lane here = Vector2.DistanceSquared(p, Centre) < 16 ? Lane.Unknown : (Number, Oct(p)) switch
                {
                    (2, 7) or (1 or 3, 6) => Lane.West,
                    (2, 1) or (1 or 3, 2) => Lane.East,
                    (1 or 3, 4) => Lane.South,
                    _ => Lane.Unknown
                };
                if (Candidate != here || Vector2.DistanceSquared(anchor, p) > .75f * .75f)
                {
                    Candidate = here;
                    anchor = p;
                    since = now;
                }
                if (here != Lane.Unknown && now - since >= 300) Confirmed = here;
                return Confirmed;
            }
        }

        private readonly Declaration mine = new();
        private readonly Dictionary<uint, Declaration> peers = new(7);
        private int number => mine.Number;
        private uint symbol => mine.Symbol;
        private readonly (uint Source, Vector2? Position)[] towers = new (uint, Vector2?)[4];
        private Vector2? personalTower;
        private readonly Vector2?[] corners = new Vector2?[4]; // NE, SE, SW, NW
        private readonly int[] poles = new int[4];
        private int missingPoles;
        private readonly uint[] drakes = new uint[4];
        private Lane claim;
        private uint occupied;
        private int wave, combo, eyes, wheels, soaked, aimed, fired;
        private uint firstWheel, tetherDrake;
        private long jumpDue, stackDue, wheelDue, towerDue, aimDue, lineDue, lastJump, lastEvent;
        private bool towerCasting, enumerating, resolved, collapsed, finished, preparing;
        private Vector2? lance;
        private long lanceDue;

        // The second combo begins during wave 2. Never carry the first order into wave 3.
        private void Land(int set, long t)
        {
            wave = set;
            lastJump = t;
            Array.Clear(towers);
            personalTower = null;
            towerCasting = false;
            towerDue = t + 6600;
            aimDue = 0;
            if (set != 2 && combo != set)
            {
                combo = set;
                firstWheel = 0;
                wheels = 0;
                stackDue = 0;
                wheelDue = t + (set == 1 ? 3600 : 4100);
            }
        }

        private Declaration Player(uint id, Frame f)
        {
            if (id == f.Me) return mine;
            if (!peers.TryGetValue(id, out var peer)) peers.Add(id, peer = new());
            return peer;
        }

        public void Event(in Signal e, Frame f)
        {
            if (e.Kind == Kind.Icon && e.Id is >= 319 and <= 321 || e.Kind == Kind.Gain && e.Id is >= 3004 and <= 3006)
            {
                int n = (int)e.Id - (e.Kind == Kind.Icon ? 318 : 3003);
                if (e.Target == f.Me && number != n)
                {
                    claim = Lane.Unknown;
                    occupied = 0;
                }
                Player(e.Target, f).SetNumber(n);
            }
            else if (e.Kind == Kind.Gain && e.Id is >= 2755 and <= 2757)
            {
                var player = Player(e.Target, f);
                // Symbols normally arrive with 9/19/30 seconds left. Prefer the actual number.
                if (player.Number == 0 && e.Remaining > 0)
                    player.SetNumber(e.Remaining < 15 ? 1 : e.Remaining < 25 ? 2 : 3);
                if (e.Target == f.Me)
                {
                    // A late declaration can settle between the last frame and the symbol.
                    if (symbol == 0 && wave == 0 && combo == 0 && number != 0) Prepare(f);
                    if (e.Remaining > 0 && (jumpDue == 0 || symbol != e.Id))
                        jumpDue = e.T + (long)(e.Remaining * 1000);
                }
                player.Symbol = e.Id;
            }
            else if (e.Kind == Kind.Cast && e.Id is 26386 or 26387)
            {
                int set = wave >= 2 || aimed >= 1 ? 3 : 1;
                if (combo == set) return;
                if (symbol == 0 && wave == 0 && combo == 0 && number != 0) Prepare(f);
                combo = set;
                firstWheel = e.Id == 26386 ? 26389u : 26390u;
                wheels = 0;
                // Eye is ~0.3s after the visual, not the jump or the end of the cast.
                stackDue = e.T + 7900;
                wheelDue = stackDue + 3400;
            }
            else if (e.Kind == Kind.Hit && e.Id is >= 26382 and <= 26384)
            {
                // Three, two, three simultaneous drakes. The third jumps before Eye.
                if (wave >= 3 || wave != 0 && e.T - lastJump < 5000) return;
                Land(combo == 3 ? 3 : wave + 1, e.T);
            }
            else if (e.Kind == Kind.Hit && e.Id == 26388)
            {
                int set = wave >= 2 || combo == 3 ? 3 : 1;
                if (eyes == set) return;
                if (wave < set) Land(set, e.T);
                eyes = set;
                wheelDue = e.T + 3400;
            }
            else if (e.Kind == Kind.Hit && e.Id is 26389 or 26390)
            {
                if (combo == 0) return;
                if (wave < combo) Land(combo, e.T);
                if (wave != combo || wheels == 2 || wheels == 1 && e.Id == firstWheel) return;
                // A missing visual leaves the order unknown until a real wheel hits.
                // A late second hit must not start another pair after a missed first hit.
                bool late = soaked == wave || e.T > wheelDue + 1500;
                if (firstWheel == 0)
                    firstWheel = !late ? e.Id : e.Id == 26389 ? 26390u : 26389u;
                if (wheels == 0 && e.Id != firstWheel && !late) return;
                eyes = wave;
                wheels = e.Id == firstWheel ? 1 : 2;
                wheelDue = wheels == 1 ? e.T + 3100 : 0;
            }
            else if (e.Kind == Kind.Cast && e.Id == 26385)
            {
                if (wave == 0 || wave == soaked) return;
                if (!towerCasting) towerDue = e.T + 2500;
                towerCasting = true;
                if (e.Pos is Vector2 p && p != Centre)
                {
                    var offset = p - Centre;
                    var lane = wave != 2 && offset.Y > MathF.Abs(offset.X) ? Lane.South : offset.X < 0 ? Lane.West : Lane.East;
                    towers[(int)lane] = (e.Source, p);
                }
            }
            else if (e.Kind == Kind.Hit && e.Id == 26385)
            {
                // A sibling can start the shared clock first. Only my own impact
                // can correct the tower for this wheel and bait, never my drop.
                if (aimed < wave && personalTower == null && e.Has(f.Me))
                {
                    if (e.Source != 0)
                        foreach (var tower in towers)
                            if (tower.Source == e.Source) { personalTower = tower.Position; break; }
                    if (e.Pos is Vector2 pos && pos != Centre) personalTower ??= pos;
                }
                if (soaked == wave) return;
                soaked = wave;
                // The second soak also proves the first lines are gone if their hit was missed.
                if (wave == 2) fired = 1;
                aimDue = e.T + 2600;
            }
            else if (e.Kind == Kind.Cast && e.Id == 26378)
            {
                if (resolved)
                {
                    if (collapsed) return;
                    collapsed = true;
                }
                else
                {
                    if (aimed == wave || soaked != wave && e.T - lastJump < 5000) return;
                    aimed = wave;
                }
                lineDue = e.T + 4500;
            }
            else if (e.Kind == Kind.Hit && e.Id == 26378)
            {
                if (resolved) collapsed = true;
                else
                {
                    fired = aimed = Math.Max(aimed, soaked);
                    // The middle pair has no Eye packet. Its jumps precede the first
                    // line damage by ~3.7s; recover here if neither jump was observed.
                    if (wave == 1 && fired == 1) Land(2, e.T - 3700);
                }
            }
            else if (e.Kind == Kind.Cast && e.Id == 26380)
            {
                if (lanceDue != 0 && e.T <= lanceDue && lance != null) return;
                lance = null;
                if (e.Rotation is float rotation)
                {
                    var side = Rotate(Forward(rotation), MathF.PI / 2);
                    lance = Centre + side * (Vector2.Dot(f.Here - Centre, side) < 0 ? -7 : 7);
                }
                lanceDue = e.T + 3500;
            }
            else if (e.Kind == Kind.Hit && e.Id == 26380)
            {
                lanceDue = 0;
                preparing = !enumerating;
            }
            else if (e.Kind == Kind.Cast && e.Id is >= 26391 and <= 26394 && e.Pos is Vector2 corner)
            {
                if (corner.X == Centre.X || corner.Y == Centre.Y) return;
                if (!enumerating) towerDue = e.T + 5000;
                enumerating = true;
                preparing = false;
                int index = corner.X > Centre.X ? (corner.Y < Centre.Y ? 0 : 1) : (corner.Y > Centre.Y ? 2 : 3);
                corners[index] = corner;
                poles[index] = (int)e.Id - 26390;
                drakes[index] = e.Source;

                // Count distinct corners, not packets. Eight soakers constrain
                // the fourth count, but tell us nothing about its exact position.
                int seen = 0, left = 8;
                foreach (int count in poles)
                {
                    if (count != 0) seen++;
                    left -= count;
                }
                missingPoles = seen == 3 && left is >= 1 and <= 4 ? left : 0;
            }
            else if (e.Kind == Kind.Hit && e.Id is >= 26391 and <= 26394)
            {
                if (resolved) return;
                resolved = true;
                aimDue = e.T + 2600;
                lineDue = 0;
            }
            else if (e.Kind == Kind.Link && e.Id == 84 && enumerating && e.Source != f.Npc(0x313D)?.Id) tetherDrake = e.Source;
            else if (e.Kind == Kind.Hit && e.Id == 26396) finished = true;
            else return;
            lastEvent = e.T;
        }

        private static uint Bit(Lane lane) => lane == Lane.Unknown ? 0 : 1u << (int)lane;

        private void Prepare(Frame f)
        {
            // A lane is taken once, even if two peers overlap. One remaining
            // lane is a solution; two are still a choice for the player.
            occupied = 0;
            foreach (var (id, peer) in peers)
                if (peer.Number == number) occupied |= Bit(peer.Observe(f.At(id), f.T));
            uint free = Bit(Lane.West) | Bit(Lane.East);
            if (number != 2) free |= Bit(Lane.South);
            free &= ~occupied;

            // Only a personal declaration survives loss of the evidence for an
            // inferred lane. Never count a spot occupied by a same-number peer.
            Lane declared = mine.Observe(f.Here, f.T);
            if ((free & Bit(declared)) == 0) mine.Confirmed = Lane.Unknown;
            claim = BitOperations.IsPow2(free) ? (Lane)BitOperations.TrailingZeroCount(free) : mine.Confirmed;
        }

        private Lane Assignment(Frame f)
        {
            if (symbol == 2756) return Lane.East;
            if (symbol == 2757) return Lane.West;
            if (symbol != 2755) return Lane.Unknown;
            if (number != 2)
                foreach (var peer in peers.Values)
                    if (peer.Number == number && peer.Symbol is 2756 or 2757) return Lane.South;

            // Never sample the group during a stack or a tower. If setup was
            // missed, an unassigned circle can still declare at its own spot.
            bool placing = wave == 0 && number == 1 ||
                wave == 1 && (number == 2 && wheels == 2 || number == 3 && eyes == 1 && soaked == 0);
            if (claim == Lane.Unknown && placing)
            {
                Lane here = mine.Observe(f.Here, f.T);
                if ((occupied & Bit(here)) == 0) claim = here;
            }
            return claim;
        }

        private Cue Claim() => new((number, claim) switch
        {
            (1, Lane.West) => "1 · WEST", (1, Lane.South) => "1 · SOUTH", (1, Lane.East) => "1 · EAST",
            (2, Lane.West) => "2 · NW", (2, Lane.East) => "2 · NE",
            (3, Lane.West) => "3 · WEST", (3, Lane.South) => "3 · SOUTH", (3, Lane.East) => "3 · EAST",
            (1, _) => "1 CLAIM W / S / E", (2, _) => "2 CLAIM NW / NE", _ => "3 CLAIM W / S / E"
        }, claim != mine.Confirmed && claim != mine.Candidate ? Spot(claim, number == 2) : null);

        private static Vector2? Spot(Lane lane, bool north = false) => lane switch
        {
            // The two arrows transfer a tower 14y west/east when both face west.
            Lane.East => Centre + new Vector2(north ? 7 : 8, north ? -8 : 0),
            Lane.West => Centre + new Vector2(north ? -7 : -8, north ? -8 : 0),
            Lane.South => Clock(4, 8),
            _ => null
        };

        private Cue Drop(Lane lane)
        {
            long due = jumpDue;
            if (due == 0)
            {
                if (number == 2) due = lastJump + 10000;
                else if (combo == number && stackDue != 0) due = stackDue - (number == 1 ? 200 : 700);
            }
            if (lane == Lane.Unknown)
                return new(number switch { 1 => "1 DROP • W / S / E", 2 => "2 DROP • NW / NE", _ => "3 DROP • W / S / E" }, Due: due);

            var text = number switch { 1 => "1 DROP", 2 => "2 DROP", _ => "3 DROP" };
            var next = number == 2 ? Clock(0, 9) : NextWheel(lane, number);
            return new Cue(text, Spot(lane, number == 2), next,
                next == null ? "" : number == 2 ? "STACK NORTH" : firstWheel == 26389 ? "OUT" : "IN", due)
            {
                FaceWest = symbol is 2756 or 2757
            };
        }

        // The next two jumps land NW/NE just after the first clones aim.
        // Keep first-jump players in the southern gaps until the lines lock.
        private static Vector2? FirstGap(Lane lane,float radius) => lane switch
        {
            Lane.East => Clock(3,radius),
            Lane.West or Lane.South => Clock(5,radius),
            _ => null
        };

        private bool Taking(Lane lane, int set) => set == 1 ? number == 3 : number == 2 || number == 1 && lane == Lane.South;

        private Vector2? Tower(Lane lane, int set) =>
            (wave == set ? personalTower ?? towers[(int)lane].Position : null) ?? Spot(lane, set == 2);

        private Vector2? WheelPoint(Lane lane, int set, bool outside, bool second)
        {
            float radius = outside ? 9.5f : 6.5f;
            if (Taking(lane, set))
            {
                if (Tower(lane, set) is not Vector2 t) return null;
                float r = Vector2.Distance(t, Centre);
                if (outside ? r >= radius : r <= radius) return t;
                return MathF.Abs(r - radius) < 5 ? Centre + (t - Centre) * (radius / r) : null;
            }
            // South 1 soaks the third set; an unclaimed 1 cannot assume a free gap.
            if (set == 3 && number == 1 && lane == Lane.Unknown) return null;
            if (second && !outside) return Centre;
            if (number == 2) return Clock(0, radius);
            if (set == 1 && number == 1) return FirstGap(lane, radius);
            return lane == Lane.Unknown ? null : Clock(lane == Lane.West ? 7 : lane == Lane.East ? 1 : 5, radius);
        }

        private Vector2? NextWheel(Lane lane, int set) => combo == set && firstWheel != 0
            ? WheelPoint(lane, set, firstWheel == 26389, false) : null;

        private static string WheelText(bool outside, int tower) => tower switch
        {
            1 => outside ? "OUT • TOWER 1" : "IN • TOWER 1",
            3 => outside ? "OUT • TOWER 3" : "IN • TOWER 3",
            _ => outside ? "OUT" : "IN"
        };

        private Cue Stack(Lane lane, int set)
        {
            var text = number switch
            {
                1 => "1 STACK NORTH", 2 => "2 STACK NORTH",
                _ when lane == Lane.East => "3 STACK NORTH · EAST NEXT",
                _ when lane == Lane.West => "3 STACK NORTH · WEST NEXT",
                _ when lane == Lane.South => "3 STACK NORTH · SOUTH NEXT",
                _ => "3 STACK NORTH"
            };
            var next = NextWheel(lane, set);
            return new(text, Clock(0, 9), next, next == null ? "" : WheelText(firstWheel == 26389, Taking(lane, set) ? set : 0),
                combo == set ? stackDue : 0);
        }

        private Vector2? Bait(Lane lane)
        {
            if (Tower(lane, wave) is not Vector2 p) return null;
            var away = wave == 2 ? new Vector2(0, -1) : Vector2.Normalize(p - Centre);
            return p + 1.8f * away;
        }

        private Cue Wheels(Lane lane)
        {
            bool taking = Taking(lane, wave);
            if (firstWheel == 0)
                return new(!taking ? "CHECK IN / OUT" : wave == 1 ? "CHECK IN / OUT • TOWER 1" : "CHECK IN / OUT • TOWER 3", Due: wheelDue);
            bool outside = (firstWheel == 26389) == (wheels == 0);
            var to = WheelPoint(lane, wave, outside, wheels == 1);
            if (wave == 3 && number == 1 && lane == Lane.Unknown)
                return new(outside ? "OUT • SOUTH 1 SOAK 3" : "IN • SOUTH 1 SOAK 3", Due: wheelDue);
            string text = WheelText(outside, taking ? wave : 0);
            if (wheels == 0)
                return new(text, to, WheelPoint(lane, wave, !outside, true), WheelText(!outside, taking ? wave : 0), wheelDue);
            if (taking)
            {
                // The tower usually snapshots just BEFORE wheel two. Neither timer
                // releases the bait: wait for both effects in either packet order.
                bool separate = towerCasting && soaked != wave && towerDue != wheelDue;
                return new Cue(text, to, Bait(lane), "BAIT OUT", wheelDue)
                {
                    ActionText = !separate ? null : wave == 1 ? "SOAK 1" : "SOAK 3",
                    ActionDue = separate ? towerDue : 0
                };
            }
            if (wave == 1 && number == 2) return new(text, to, Spot(lane, true), "2 DROP", wheelDue);
            return new(text, to, Due: wheelDue);
        }

        private Cue Soak(Lane lane)
        {
            var bait = Bait(lane);
            if (soaked != wave)
            {
                // If the wheel packet wins the race, hold the same safe part of the tower.
                var tower = wave == 2 ? Tower(lane, wave) : WheelPoint(lane, wave, firstWheel == 26390, true);
                return new(wave switch { 1 => "SOAK TOWER 1", 2 => "SOAK TOWER 2", _ => "SOAK TOWER 3" },
                    tower, bait, "BAIT OUT", towerDue);
            }
            return new(wave switch { 1 => "1 BAIT OUT", 2 => "2 BAIT OUT", _ => "3 BAIT OUT" },
                bait, wave == 2 ? Clock(0, 9) : Centre, wave == 2 ? "STACK NORTH" : "CLEAR MID", aimDue);
        }

        private static int Home(Dps slot) => slot switch { Dps.R1 => 0, Dps.M2 => 1, Dps.R2 => 2, _ => 3 };

        private Cue Setup(Dps slot) => new(slot switch
        {
            Dps.M1 => "SET UP NW", Dps.M2 => "SET UP SE", Dps.R1 => "SET UP NE", _ => "SET UP SW"
        }, Clock(2 * Home(slot) + 1, 10), Due: enumerating ? towerDue : 0);

        private Cue Enumeration(Frame f)
        {
            int Count(int i) => poles[i] == 0 ? missingPoles : poles[i];
            int home = Home(f.Slot), dest = home;
            if (f.Melee && Count(home) == 1)
            {
                foreach (int offset in FlexOrder)
                {
                    int candidate = (home + offset) % 4;
                    int count = Count(candidate);
                    if (count == 0)
                    {
                        if (resolved) return new("CHECK SIDE");
                        return new Cue(home == 3 ? "NW 1 • FLEX" : "SE 1 • FLEX", Due: towerDue)
                        {
                            ActionText = offset switch { 1 => "CHECK CW", 3 => "CHECK CCW", _ => "CHECK ACROSS" }
                        };
                    }
                    if (count > 2) { dest = candidate; break; }
                }
                if (dest == home) return new(resolved ? "CHECK SIDE" : "CHECK FLEX", Due: towerDue);
            }
            else if (corners[home] == null)
            {
                if (!resolved) return Setup(f.Slot);
                if (Count(home) == 0) return new("CHECK SIDE");
            }
            var side = Clock(dest < 2 ? 2 : 6, 9);
            if (!resolved)
            {
                string text = ((dest - home + 4) % 4) switch
                {
                    1 => home == 3 ? "NW 1 • FLEX CW" : "SE 1 • FLEX CW",
                    3 => home == 3 ? "NW 1 • FLEX CCW" : "SE 1 • FLEX CCW",
                    2 => home == 3 ? "NW 1 • FLEX ACROSS" : "SE 1 • FLEX ACROSS",
                    _ => "SOAK TOWER"
                };
                if (corners[dest] is not Vector2 tower) return new(text, Due: towerDue);
                var outward = Vector2.Normalize(tower - Centre);
                return new(text, tower + outward * (f.Melee ? -3 : 0.9f), f.Melee ? side : null, "THEN SIDE", towerDue);
            }
            if (!f.Melee && !collapsed && (tetherDrake == 0 || tetherDrake != drakes[dest]))
            {
                if (corners[dest] is not Vector2 tower) return new("CHECK SIDE");
                return new("BAIT OUT", tower + Vector2.Normalize(tower - Centre) * 1.6f, side, "THEN SIDE", aimDue);
            }
            return new("STACK SIDE", side, Due: lineDue);
        }

        public Cue? Read(Frame f)
        {
            if (lanceDue != 0 && f.T <= lanceDue + 1000)
                return new("DODGE CLEAVE", lance, Due: lanceDue);
            if (finished || f.T - lastEvent > 13000) return null;
            if (preparing) return Setup(f.Slot);
            if (enumerating) return Enumeration(f);
            if (number == 0 || wave == 3 && aimed == 3 && fired == 3) return null;
            if (wave == 0 && symbol == 0 && combo == 0)
            {
                Prepare(f);
                return Claim();
            }
            var lane = Assignment(f);
            if (wave == 0 && number == 1) return Drop(lane);
            if (wave <= 1)
            {
                if (eyes == 0 && number != 1) return Stack(lane, 1);
                if (wheels < 2 && aimed < 1) return Wheels(lane);
                if (number == 2) return Drop(lane);
                if (number == 3 && aimed < 1) return Soak(lane);
                if (number == 1 && firstWheel == 26390 && aimed < 1)
                    return new("CLEAR BAITS", FirstGap(lane, 9.5f), Centre, "THEN MID", aimDue);
                if (number == 3) return new("CLEAR BAITS", Centre, Spot(lane), "3 DROP", lineDue);
                return new("CLEAR BAITS", Centre, Due: aimed == 1 ? lineDue : aimDue);
            }
            if (wave == 2 && number == 1 && aimed < 2)
            {
                if (lane == Lane.Unknown) return new("SIDE 1 SOAK 2 • SOUTH 1 STACK");
                if (lane != Lane.South) return Soak(lane);
            }
            if (number == 3 && wave == 2)
                return fired < 1 ? new("CLEAR BAITS", Centre, Spot(lane), "3 DROP", lineDue) : Drop(lane);
            if (number != 3 && eyes != 3) return Stack(lane, 3);
            if (wheels < 2 && aimed < 3) return Wheels(lane);
            if (number == 1 && lane == Lane.Unknown && aimed < 3) return new("SOUTH 1 SOAK 3 • BAIT OUT");
            if (Taking(lane, 3) && aimed < 3) return Soak(lane);
            return new("CLEAR BAITS", Centre, Due: aimed == 3 ? lineDue : aimDue);
        }
    }

    // UltiStrats Eyes (Toolbox 613699253336171): DPS west; group 1 north, group 2 south.
    internal sealed class Eyes : IMechanic
    {
        enum Stage { Buffs, Eye, Tethers, Pass, Dives, Done }
        enum Swap { None, Give, Take, Box }
        const uint Red = 2775, Blue = 2776;
        const int DiveGap = 5100, DiveWindow = 1000;
        static readonly Vector2 Eye = new(90,100);
        Stage stage;
        bool friendship,devotion;
        uint colour;
        long buffsDue,expires,diveDue;

        // A dive is a pair of simultaneous, separately targeted 26820 hits.
        int wave;
        (uint Id,Vector2? Point) firstHit,pickup;
        Vector2? corner;
        Vector2 adjustment;
        long adjustmentSince;
        bool paired,firstDiver,adjusted;
        bool? firstPriority;
        Swap swap;
        string? diveLabel;

        public void Event(in Signal e,Frame f)
        {
            if(stage==Stage.Done) return;
            if(e.Source==f.Me)
            {
                if(e.Kind==Kind.Gain)
                {
                    if(e.Id==2748) friendship=true;
                    if(e.Id==2749) devotion=true;
                    if(e.Id is Red or Blue) Tether(e.Id,e.T);
                }
                if(e.Kind==Kind.Link && e.Id is 51 or 52) Tether(e.Id==52 ? Red : Blue,e.T);
            }
            if(e.Kind!=Kind.Hit && e.Kind!=Kind.Cast) return;
            if(e.Id is 26813 or 26823 or 26402)
            {
                stage=Stage.Done;
                return;
            }
            if(e.Id==26819 && wave==0)
            {
                BeginDives(f);
                if(e.Kind==Kind.Hit) diveDue=e.T+800;
                else if(diveDue==0) diveDue=e.T+3800;
            }
            if(e.Id==26814 && stage<=Stage.Tethers)
            {
                stage=Stage.Tethers;
                expires=e.T+(e.Kind==Kind.Hit ? 27000 : 30000); // through the first dive
            }
            if(e.Kind!=Kind.Hit) return;
            switch(e.Id)
            {
                case 29050 when buffsDue==0:
                    buffsDue=e.T+3000;
                    expires=e.T+20000;
                    break;
                case 26821: friendship=true; break;
                case 26822: devotion=true; break;
                case 26810 when stage<=Stage.Eye:
                    stage=Stage.Eye;
                    expires=e.T+10000;
                    break;
                case 26817 or 26818 when stage<Stage.Pass:
                    // The eastern pair can finish first. Only release on the west orb.
                    if((e.Pos ?? f.At(e.Source)) is { } p ? p.X<Centre.X :
                        e.Id==26817 && (e.Has(f.Me) || f.Seats[4]!=0 && e.Has(f.Seats[4]) || f.Seats[5]!=0 && e.Has(f.Seats[5])))
                        stage=Stage.Pass;
                    break;
                case 26815 or 26816 when stage<Stage.Dives:
                    if(!f.Melee && ((e.Pos ?? f.At(e.Source)) is { } q ? OwnBlue(q,f.First) :
                        e.Id==26815 && e.Has(f.Me))) BeginDives(f);
                    break;
                case 26820: Dive(e,f); break;
            }
        }

        void Tether(uint status,long now)
        {
            colour=status;
            diveLabel=null;
            if(stage<Stage.Tethers)
            {
                stage=Stage.Tethers;
                expires=now+27000;
            }
            if(swap==Swap.Give && status==Blue)
            {
                corner=null;
                swap=Swap.None;
            }
            else if(swap==Swap.Take && status==Red) swap=Swap.Box;
        }

        static bool OwnBlue(Vector2 p,bool north) => p.X<Centre.X && (north ? p.Y<Centre.Y : p.Y>Centre.Y);
        static Vector2 Box(int rank) => Eye+new Vector2(rank<2 ? -5 : 5,rank is 0 or 3 ? -5 : 5);
        static Vector2 Box(Frame f) => Box(f.First ? 0 : 1);

        void BeginDives(Frame f)
        {
            if(stage==Stage.Dives) return;
            stage=Stage.Dives;
            if(!f.Melee)
            {
                corner=Box(f);
                swap=Swap.Box;
            }
        }

        // Only rank a player actually at a box corner (within one dive radius).
        // Never substitute the planned corner, an NPC or a later player position.
        static Vector2? Impact(Frame f,uint id)
        {
            Vector2 p=f.Here;
            if(id!=f.Me && !f.Players.TryGetValue(id,out p)) return null;
            return (Vector2.Abs(p-Eye)-new Vector2(5)).LengthSquared()<=4*4 ? p : null;
        }

        // NW -> SW -> SE -> NE. The first divers' order, not their light
        // parties, determines the third swap.
        static int Rank(Vector2 p) => p.X<Eye.X ? (p.Y<Eye.Y ? 0 : 1) : (p.Y<Eye.Y ? 3 : 2);

        void Dive(in Signal e,Frame f)
        {
            BeginDives(f);
            // A delayed duplicate between pairs must not start the next dive early.
            if(wave==0 || e.T>=diveDue-DiveWindow)
            {
                wave+=diveDue==0 ? 1 : 1+Math.Max(0,(int)((e.T-diveDue+DiveGap/2)/DiveGap));
                if(wave>=4)
                {
                    stage=Stage.Done;
                    return;
                }
                diveDue=e.T+DiveGap;
                diveLabel=null;
                firstHit=default;
                paired=false;
            }
            else if(e.T-(diveDue-DiveGap) is <0 or >DiveWindow) return;
            uint id=e.Target!=0 ? e.Target : e.Targets is { Length: 1 } hits ? hits[0] : 0;
            if(id==0 || paired || id==firstHit.Id) return;
            diveLabel=null;
            Vector2? point=Impact(f,id);
            if(id==f.Me)
            {
                swap=Swap.Give;
                if(wave==1) firstDiver=true;
            }
            if(firstHit.Id==0)
            {
                firstHit=(id,point);
                return;
            }
            paired=true;
            // A single observed endpoint fixes the order, not the missing
            // destination. Two impacts at the same corner are still ambiguous.
            int? first=firstHit.Point is { } a ? Rank(a) : null;
            int? second=point is { } b ? Rank(b) : null;
            bool? firstIsNW=(first,second) switch
            {
                (int x,int y) when x!=y => x<y,
                (0,null) or (null,3) => true,
                (3,null) or (null,0) => false,
                _ => null
            };
            if(wave==1 && firstDiver) firstPriority=firstHit.Id==f.Me ? firstIsNW : !firstIsNW;
            if(swap!=Swap.Give && ((wave==2 && f.Melee) || (wave==3 && firstDiver)))
            {
                bool? priority=wave==2 ? f.First : firstPriority;
                pickup=priority==null || firstIsNW==null ? default : priority==firstIsNW ? firstHit : (id,point);
                // Overlap the holder for the exchange, then park clear of the stack.
                corner=pickup.Point is { } hit ? Box(Rank(hit)) : null;
                adjustmentSince=0;
                adjusted=false;
                swap=Swap.Take;
            }
        }

        Vector2? Pickup(Frame f)
        {
            if(pickup.Point is not { } impact || corner is not { } box) return null;
            // A 3y disk around the assigned corner excludes both the 4y pile
            // and every other corner. Never use a different red or re-rank.
            if(!f.Has(pickup.Id,Red) || f.Has(pickup.Id,Blue) || !f.Players.TryGetValue(pickup.Id,out var p) ||
                Vector2.DistanceSquared(p,box)>9 || Vector2.DistanceSquared(p,impact)>9)
            {
                adjustmentSince=0;
                return impact;
            }
            if(adjusted) return adjustment;
            if(Vector2.DistanceSquared(p,impact)<=.5f*.5f)
            {
                adjustmentSince=0;
                return impact;
            }
            if(adjustmentSince==0 || Vector2.DistanceSquared(p,adjustment)>.25f*.25f)
            {
                adjustment=p;
                adjustmentSince=f.T;
            }
            if(f.T-adjustmentSince<250) return impact;
            adjusted=true;
            return adjustment=p;
        }

        string DiveLabel(string action) => diveLabel ??= $"{action} · DIVE {wave+1}/4";

        static Actor? Orb(Frame f)
        {
            foreach(var orb in f.Actors)
                if(!orb.Dead && (f.Melee ? orb.Base==0x3140 && orb.Pos.X<Centre.X :
                    orb.Base==0x313F && OwnBlue(orb.Pos,f.First))) return orb;
            return null;
        }

        public Cue? Read(Frame f)
        {
            if(stage==Stage.Done) return null;
            if(expires==0) expires=f.T+27000;
            if(f.T>(diveDue!=0 ? diveDue+DiveGap/2 : expires)) return null;
            if(colour==0)
            {
                if(f.Has(f.Me,Red)) Tether(Red,f.T);
                else if(f.Has(f.Me,Blue)) Tether(Blue,f.T);
            }
            if(stage==Stage.Buffs)
            {
                friendship|=f.Has(f.Me,2748);
                devotion|=f.Has(f.Me,2749);
                if(!friendship || !devotion) return new("BUFFS / 1",Clock(4,10),Due:buffsDue,Arrival:1.5f);
                stage=Stage.Eye;
            }
            int side=f.First ? -1 : 1;
            if(stage==Stage.Eye || (stage==Stage.Tethers && colour==0))
            {
                var start=Eye+(f.Melee ? new Vector2(4.5f,side*2) : new Vector2(6,side*5));
                return new(stage==Stage.Eye ? "BLUE EYE" : f.Melee ? "BLUE EYE / WANT RED" : "BLUE EYE / WANT BLUE",start);
            }
            if(stage==Stage.Tethers && colour!=(f.Melee ? Red : Blue))
                return new(f.Melee ? "SWAP / GET RED" : "SWAP / GET BLUE",Centre,Arrival:.4f);

            var pass=Eye+new Vector2(0,4*side);
            if(stage==Stage.Pass && f.Melee && colour==Blue) BeginDives(f);
            if(stage==Stage.Dives)
            {
                if(swap==Swap.Give) return new Cue(DiveLabel("HOLD / PASS RED"),Later:Eye,After:"ON BLUE",Due:diveDue)
                    { ActionText="PASS RED" };
                if(swap==Swap.Take)
                {
                    bool? priority=wave==2 ? f.First : firstPriority;
                    string text=corner!=null || priority==null ? "TAKE RED" :
                        priority==true ? "TAKE RED / NW CCW" : "TAKE RED / NE CW";
                    return new Cue(DiveLabel(text),Pickup(f),corner,"ON RED",Due:diveDue,Arrival:.4f) { ActionText="TAKE RED" };
                }
                return swap==Swap.Box ? new(DiveLabel("BOX"),corner,Due:diveDue) : new(DiveLabel("STACK"),Eye,Due:diveDue);
            }
            if(stage==Stage.Tethers && !f.Melee) return new("WAIT / BLUE TETHER",pass);
            if(stage==Stage.Pass && f.Melee) return new Cue("PASS RED",pass,Eye,"ON BLUE",Arrival:.4f) { ActionText="PASS RED" };
            var own=Orb(f);
            if(stage==Stage.Pass && colour!=Red)
                return new Cue("TAKE RED",pass,own?.Pos,"ON RED + GROWTH",Arrival:.4f) { ActionText="TAKE RED" };

            // The orbs grow at different times. Use the full-size hitbox, not a
            // guessed delay from Hatebound, to send the player inside the orb.
            if(own is not { } orb)
                return new(f.Melee ? "WEST YELLOW ON GROWTH" : f.First ? "NW BLUE ON 2ND GROWTH" : "SW BLUE ON 2ND GROWTH");
            if(orb.Radius>1.501f)
                return new Cue(f.Melee ? "POP NOW / YELLOW" : "POP NOW / BLUE",orb.Pos,f.Melee ? pass : Box(f),
                    f.Melee ? "PASS RED" : "BOX") { PassThrough=true, ActionText="POP NOW" };
            if(orb.Radius>0)
                return new(f.Melee ? "WAIT / YELLOW" : "WAIT / BLUE",f.Melee ? orb.Pos+new Vector2(3.5f,0) : pass,
                    orb.Pos,"ON GROWTH");
            return new(f.Melee ? "YELLOW ON GROWTH" : "BLUE ON 2ND GROWTH",orb.Pos,MarkerOnly:true);
        }
    }

    internal sealed class Dark : IMechanic
    {
        // UltiStrats Wrath 143466228734561, Dooms North & Anchor 655564591965561.
        private enum Step { Start, Wrath, Twisters, Baits, Break, Conga, Spread, Dodge, Shapes, Knocked, Meteors, Done, Spare }
        private Step step;
        private long expires, due;
        private Vector2? diveNorth, knightOrigin, warrior, quakeNorth;
        private readonly Dictionary<uint,uint> pierces = new();
        private readonly HashSet<uint> thunder = new(), dooms = new();
        private readonly Dictionary<uint,Vector2> baitStart = new(), line = new();
        private readonly Dictionary<uint,uint> icons = new();
        private readonly List<Vector2> cleanses = new(4);
        private readonly List<(Vector2 Point, float Radius, long End)> hazards = new(9);
        private readonly List<(Vector2 Origin, Vector2 Dir, long Due)> dives = new(2);
        private readonly Trail liquid = new("LIQUID",5,6,1100), flare = new("FLARE",4,8,1500);
        private uint blue, green, mine, partner;
        private int ring;
        private bool greenLocked, dimensionHit, thunderHit, landed, cleansed, chained, sawMeteors, usedLB;
        private long twisterUntil, lastShape, doomDue, knock;
        private Vector2? landing, returnVia;
        private XClaim myLaunch, theirLaunch;
        private bool xSettled;
        private static readonly int[] FixedLine = { 2, 6, 4, 0, 1, 5, 7, 3 };
        private static readonly int[] EastLine = { 0, 1, 4, 5, 6, 7, 2, 3 };

        private void Enter(Step next, long end, long timer = 0)
        {
            if (step > next) return;
            if (step == next) { expires = Math.Max(expires,end); return; }
            step = next;
            expires = end;
            due = timer;
        }

        private static Vector2 Right(Vector2 north) => new(-north.Y, north.X);
        private static Vector2? Axis(Vector2? point) => point is { } p && Vector2.DistanceSquared(p,Centre) > 25
            ? Clock(Oct(p),1) - Centre : null;
        private static Vector2 Arc(Vector2 north, float degrees, float radius) => Centre + Rotate(north,degrees * (MathF.PI / 180)) * radius;

        public void Event(in Signal e, Frame f)
        {
            long t = e.T;
            if (e.Kind is Kind.Cast or Kind.Hit)
            {
                switch (e.Id)
                {
                    case 27526 or 27527 when step == Step.Start: expires = t + 24000; break;
                    case 27529: Enter(Step.Wrath,t + 19000); break;
                    case 27538 or 27540: Enter(Step.Conga,t + 16000); break;
                    case 25542: Enter(step < Step.Conga ? Step.Break : Step.Done,t); break;
                    case 26215: Enter(Step.Spare,t + 6500); break;
                }
            }
            if (e.Kind==Kind.Gain && e.Id==2976) Enter(Step.Conga,t+16000);
            if (step < Step.Break) WrathEvent(e,f);
            else if (step >= Step.Conga && step < Step.Done) DeathEvent(e,f);
        }

        private void WrathEvent(in Signal e, Frame f)
        {
            long t = e.T;
            switch (e.Kind,e.Id)
            {
                case (Kind.Icon,14):
                    blue = e.Target;
                    Enter(Step.Wrath,t + 9000);
                    if (due == 0 && step == Step.Wrath) due = t + 6400;
                    break;
                case (Kind.Link,5):
                    Enter(Step.Wrath,t + 9000);
                    pierces[e.Source] = e.Target;
                    if (e.Target == f.Me)
                    {
                        if (mine != e.Source) knightOrigin = null;
                        mine = e.Source;
                        knightOrigin ??= e.Pos ?? f.At(mine);
                    }
                    break;
                case (Kind.Cast,27531):
                    Enter(Step.Wrath,t + 9000);
                    if (step != Step.Wrath) break;
                    diveNorth = Axis(e.Pos ?? f.At(e.Source)) ?? diveNorth;
                    due = t + 6000;
                    break;
                case (Kind.Timeline,0x1E43) when e.Base == 0x313A:
                    if ((e.Pos ?? f.At(e.Source)) is { } war && Axis(war) != null) warrior = war;
                    break;
                case (Kind.Hit,27535):
                    if (e.Targets != null) foreach (var id in e.Targets) if (id != 0) thunder.Add(id);
                    if (e.Has(f.Me)) thunder.Add(f.Me);
                    if (f.Seat(e.Target) >= 0) thunder.Add(e.Target);
                    break;
                case (Kind.Gain,2833): thunder.Add(e.Target); break;
                case (Kind.Icon,20): green = e.Target; break;
                case (Kind.Unlink,_) when pierces.ContainsKey(e.Source):
                case (Kind.Hit,27530 or 27531 or 29346):
                    if (step < Step.Twisters) twisterUntil = t + 1200;
                    Enter(Step.Twisters,t + 8500,t + 6200);
                    break;
                case (Kind.Cast,25546):
                case (Kind.Hit,25546):
                    // 3.3s visual, then ~0.8s to the actual protean snapshots.
                    Enter(Step.Twisters,t + 5500);
                    if (step == Step.Twisters) due = t + (e.Kind == Kind.Cast ? 4100 : 800);
                    break;
                case (Kind.Hit,25547):
                    StartBaits(f,t);
                    break;
                case (Kind.Cast,27533 or 27534):
                    greenLocked = true;
                    StartBaits(f,t);
                    if (e.Pos is { } start && e.Rotation is float angle) dives.Add((start,Forward(angle),t + 6000));
                    break;
                case (Kind.Cast,25573): Drop(f,e,flare); break;
                case (Kind.Hit,27537): Drop(f,e,liquid); break;
                case (Kind.Cast,25306):
                    StartBaits(f,t);
                    if ((e.Pos ?? f.At(e.Source)) is { } origin && Axis(origin) != null) warrior = origin;
                    due = t + 5000;
                    expires = Math.Max(expires,due + 1000);
                    break;
                case (Kind.Hit,25306): dimensionHit = true; break;
                case (Kind.Hit,27536): thunderHit = true; break;
            }
        }

        private void StartBaits(Frame f, long t)
        {
            if (step >= Step.Baits) return;
            Enter(Step.Baits,t + 10500);
            foreach (var (id,p) in f.Players) baitStart[id] = p;
            baitStart[f.Me] = f.Here;
        }

        // Each packet locks one location. #1 is the spread itself; only that
        // snapshot can identify the baiter. Never promote someone running past #2.
        private sealed class Trail(string name, int total, float radius, int interval)
        {
            internal readonly string Name = name;
            internal readonly int Total = total, Interval = interval;
            internal readonly float Radius = radius;
            internal int Count, Turn;
            internal long Last;
            internal bool Mine, Interrupted;
            internal Vector2? Origin, Next, Preview;
        }

        private void Drop(Frame f, in Signal e, Trail trail)
        {
            if (trail.Count == trail.Total || trail.Count != 0 && e.T - trail.Last < trail.Interval * .7f) return;
            StartBaits(f,e.T);
            ++trail.Count;
            trail.Last = e.T;
            trail.Interrupted = false;
            trail.Next = trail.Preview = null;
            trail.Origin = e.Pos;
            if (e.Pos is not { } drop) return;
            hazards.Add((drop,trail.Radius,e.T + (trail == flare ? 4000 : 10000)));
            if (trail.Count != 1) return;
            // Ground effects need not name the baiter. Allow for movement between
            // the snapshot and the packet, but reject close calls as well as ties.
            float local = Math.Min(Vector2.Distance(f.Here,drop),Vector2.Distance(baitStart[f.Me],drop));
            if (local > 4) return;
            foreach (var (id,p) in baitStart)
                if (id != f.Me && Vector2.Distance(p,drop) <= local + .75f) return;
            foreach (var (id,p) in f.Players)
                if (id != f.Me && Vector2.Distance(p,drop) <= local + .75f) return;
            trail.Mine = true;
        }

        private Cue? Wrath(Frame f)
        {
            if (step == Step.Start) return new("NORTH • BEHIND THORDAN",Clock(0,4));
            if (step == Step.Wrath && blue == 0 && pierces.Count == 0 && due == 0) return new("WRATH • MID",Centre);
            if (step >= Step.Twisters)
            {
                warrior ??= f.Npc(0x313A) is { } war && Axis(war.Pos) != null ? war.Pos : null;
                if (step == Step.Baits) return Baits(f);
                if (green == f.Me)
                    return new Cue("GREEN • WALL BEHIND MAGE",Axis(warrior) is { } w ? Centre - 19.3f * w : null,Due:due)
                        { ActionText = Twister(f), PassThrough = f.T < twisterUntil };
            }
            if (step == Step.Wrath) diveNorth ??= Axis(f.Npc(0x3166)?.Pos);
            if (diveNorth is not { } n) return new Cue(step == Step.Twisters ? "PROTEAN • SPREAD" : "FIND WHITE DRAGON",Due:due)
                { ActionText = Twister(f) };
            if (mine != 0) knightOrigin ??= f.At(mine);
            int tetherSide = knightOrigin is { } knight ? -Math.Sign(Vector2.Dot(knight - Centre,Right(n))) : 0;
            bool party = mine == 0 && blue != f.Me && blue != 0 && pierces.Count == 2;
            if (step == Step.Wrath)
            {
                if (blue == f.Me) return new("BLUE • NW",Arc(n,-60,19.3f),Due:due,Arrival:.45f);
                if (mine != 0) return new("CROSS TETHER",tetherSide == 0 ? null : Arc(n,180 - 30 * tetherSide,19.3f),Due:due,Arrival:.45f);
                if (!party) return new("CHECK TETHER / BLUE",Due:due);
                int rank = EastRank(f,false);
                return new("RIGHT WALL • SPREAD",rank < 0 ? null : Arc(n,60 + rank * 15,19.2f),Due:due);
            }

            // Both tethers rotate west; don't move for thunder until cleaves snapshot.
            Vector2? spread = null;
            if (blue == f.Me) spread = Arc(n,-57,15);
            else if (mine != 0 && tetherSide != 0) spread = Arc(n,tetherSide > 0 ? -127 : -90,15);
            else if (party && EastRank(f,true) is var lane && lane >= 0)
                spread = Arc(n,green == 0 ? 54 + lane * 18 : 48 + lane * 28,14);
            return new Cue(thunder.Contains(f.Me) ? "SPREAD • THUNDER NEXT" : "PROTEAN • SPREAD",spread,Due:due)
                { ActionText = Twister(f), PassThrough = f.T < twisterUntil };
        }

        private string? Twister(Frame f) => f.T < twisterUntil ? "MOVE · TWISTER" : null;

        // The right wall is a free spread. Space the remaining five, then four,
        // in tank / melee / ranged / healer order, never by who happens to move first.
        private int EastRank(Frame f, bool cleaves)
        {
            int rank = 0;
            foreach (var i in EastLine)
            {
                if (i == f.Index) return rank;
                uint id = f.Seats[i];
                if (f.Seat(id) != i) return -1;
                if (id != blue && (!cleaves || id != green) && !pierces.ContainsValue(id)) ++rank;
            }
            return -1;
        }

        // Starting inside a freshly dropped circle is normal. Only allow
        // escaping outwards, never cutting through its centre to the far side.
        private bool Clear(Frame f, Vector2 from, Vector2 to)
        {
            bool Crosses(Vector2 p, float r)
            {
                if (Vector2.DistanceSquared(from,p) > r*r) return Segment(p,from,to) <= r;
                return Vector2.DistanceSquared(to,p) <= r*r || Vector2.Dot(from-p,to-from) < 0;
            }
            foreach (var h in hazards) if (h.End > f.T && Crosses(h.Point,h.Radius)) return false;
            foreach (var a in f.Actors)
                if (a.Base == 0x1EB684 && Crosses(a.Pos,6) || a.Base == 0x1E8910 && Crosses(a.Pos,2)) return false;
            return true;
        }

        // The lane is lethal at the snapshot, not throughout the telegraph.
        // At normal walking speed the player may still be mid-leg when it hits.
        private const float WalkPerMs = .006f;
        private const int ReactionMs = 300;
        private bool AvoidsDives(Vector2 from, Vector2 to, long start, long until = long.MaxValue)
        {
            foreach (var d in dives)
            {
                if (d.Due < start || d.Due > until) continue;
                float distance = Vector2.Distance(from,to);
                float fraction = distance > 0 ? Math.Min(1,(d.Due - start) * WalkPerMs / distance) : 1;
                var atHit = Vector2.Lerp(from,to,fraction) - d.Origin;
                if (Vector2.Dot(atHit,d.Dir) is >= 0 and <= 48 &&
                    Math.Abs(Vector2.Dot(atHit,Right(d.Dir))) <= 10) return false;
            }
            return true;
        }

        private bool DropClear(Frame f, Trail trail, Vector2 from, Vector2 to, int count)
        {
            bool preview = count > trail.Count;
            var start = preview ? from : f.Here;
            if (!Clear(f,start,to)) return false;
            if (dives.Count == 0) return true;
            long depart = f.T;
            if (preview)
                depart = Math.Max(trail.Last + trail.Interval, f.T + (long)(Vector2.Distance(f.Here,from) / WalkPerMs));
            long arrival = depart + (long)(Vector2.Distance(start,to) / WalkPerMs);
            long placement = trail.Last + (preview ? 2 : 1) * trail.Interval;
            return AvoidsDives(start,to,depart,Math.Max(arrival,placement));
        }

        private bool ReturnClear(Frame f, Vector2 end, Vector2? via = null)
        {
            var from = f.Here;
            long start = f.T;
            if (via is { } bend)
            {
                long atBend = start + (long)(Vector2.Distance(from,bend) / WalkPerMs);
                if (!Clear(f,from,bend) || !AvoidsDives(from,bend,start,atBend)) return false;
                from = bend;
                start = atBend;
            }
            return Clear(f,from,end) && AvoidsDives(from,end,start);
        }

        // Choose a short chord from the real drop, not an ideal party spot.
        // Favour open wall space first, then curl in to leave a clear exit.
        private Vector2? Chord(Frame f, Trail trail, Vector2 from, int count, Vector2? exit = null)
        {
            if (Inside(from,1)) return null;
            Vector2 radial = Vector2.Normalize(from - Centre);
            Vector2? stack = warrior is { } w && Axis(w) is { } n ? w - 3.5f * n : null;
            Vector2? best = null;
            float high = float.NegativeInfinity;
            int turn = trail.Turn;
            bool first = count == 1;
            for (int sign = -1; sign <= 1; sign += 2)
            {
                if (trail.Turn != 0 && sign != trail.Turn) continue;
                for (int angle = 45; angle <= 150; angle += 15)
                {
                    var p = from + Rotate(radial,sign * angle * (MathF.PI / 180)) * (trail.Radius + .5f);
                    if (!Inside(p)) continue;
                    float score;
                    if (exit is { } end)
                    {
                        if (!ReturnClear(f,end,p)) continue;
                        score = -Vector2.Distance(f.Here,p) - Vector2.Distance(p,end);
                    }
                    else
                    {
                        if (!DropClear(f,trail,from,p,count)) continue;
                        score = -Math.Abs(Vector2.Distance(p,Centre) - (first ? 17 : 13));
                        if (warrior is { } war && stack is { } group)
                        {
                            float space = Math.Min(Vector2.Distance(war,p),Vector2.Distance(group,p));
                            if (space < trail.Radius + 2) continue;
                            score += first ? Math.Min(space,18) : -Math.Abs(Vector2.Distance(group,p) - 12);
                        }
                    }
                    if (first)
                        foreach (var (id,other) in baitStart)
                            if (id != f.Me) score -= Math.Max(0,9 - Vector2.Distance(other,p));
                    if (score <= high) continue;
                    high = score;
                    best = p;
                    turn = sign;
                }
            }
            trail.Turn = turn;
            return best;
        }

        private Cue Loop(Frame f, Trail trail)
        {
            if (trail.Next is not { } next || !DropClear(f,trail,f.Here,next,trail.Count))
            {
                if (trail.Next != null) trail.Interrupted = true;
                trail.Next = trail.Origin is { } origin ? Chord(f,trail,origin,trail.Count) : null;
                trail.Preview = null;
            }
            int number = trail.Count + 1;
            long timer = trail.Last + trail.Interval;
            string label = $"{trail.Name} {number}/{trail.Total}";
            if (trail.Next is not { } drop) {
                trail.Interrupted = true;
                foreach (var dive in dives)
                    if (dive.Due >= f.T && dive.Due <= timer) return new(label + " · DODGE DIVE",Due:dive.Due);
                return new(label + " · DODGE POOLS",Due:timer);
            }
            // A normal reaction can put the nominal drop just out of reach.
            // Keep the clear chord as a bearing only, never as a preview origin.
            // A green hold or dodge needs a reachable leg before guiding again.
            string move = trail.Turn > 0 ? "MOVE CW" : "MOVE CCW";
            float reach = Math.Max(0,timer - f.T) * WalkPerMs;
            float distanceSq = Vector2.DistanceSquared(f.Here,drop);
            if (distanceSq > reach * reach)
            {
                float bearing = reach + ReactionMs * WalkPerMs;
                if (!trail.Interrupted && reach > 0 && distanceSq <= bearing * bearing)
                    return new Cue($"{move} • {label}",drop,Due:timer,Arrival:.35f) { PassThrough = true, ActionText = move };
                return new Cue(label,Due:timer) { PassThrough = true, ActionText = move };
            }
            trail.Interrupted = false;
            if (number < trail.Total && (trail.Preview is not { } after || !DropClear(f,trail,drop,after,number)))
                trail.Preview = Chord(f,trail,drop,number);
            return new Cue(label,drop,trail.Preview,$"DROP {number+1}",timer,.35f)
                { PassThrough = true, ActionText = move };
        }

        private Cue? Baits(Frame f)
        {
            bool lightning = thunder.Contains(f.Me);
            if (dimensionHit && (!lightning || thunderHit)) return null;
            var pending = liquid.Mine && liquid.Count < liquid.Total ? liquid :
                flare.Mine && flare.Count < flare.Total ? flare : null;
            if (green == f.Me && !greenLocked && due == 0)
            {
                if (pending != null) pending.Interrupted = true;
                return new Cue("HOLD GREEN • WALL",Axis(warrior) is { } wall ? Centre - 19.3f * wall : null)
                    { ActionText = pending == null ? null : pending == liquid ? "PREP LIQUID" : "PREP FLARE" };
            }
            if (pending != null) return Loop(f,pending);
            if (warrior is not { } war || Axis(war) is not { } n) return new(lightning ? "THUNDER • BEHIND WAR" : "FIND WAR • STACK",Due:due);
            Vector2 stack = war - 3.5f * n;
            // The second debuff or the WAR cast can arrive after the proteans. Split
            // using the cleave snapshot, never the two players' paths to the donut.
            int lightningSide = 0;
            if (lightning && thunder.Count == 2)
                foreach (var id in thunder)
                    if (id != f.Me && baitStart.TryGetValue(id,out var other))
                        lightningSide = Math.Sign(Vector2.Dot(baitStart[f.Me] - other,Right(n)));
            if (lightning && lightningSide == 0) return new("THUNDER • SPLIT BEHIND WAR",Due:due);
            Vector2 end = lightning ? war + 3.3f * n + lightningSide * 3.4f * Right(n) : stack;
            bool returning = liquid.Mine || flare.Mine;
            if (!returning && !lightning && (mine != 0 || blue == f.Me || green == f.Me ? flare.Count == 0 : liquid.Count == 0) && due == 0)
                return new("WATCH BAIT • KEEP OFF WAR",stack,MarkerOnly:true);
            // Round the last pool on the same side only until the direct leg clears.
            if (ReturnClear(f,end)) returnVia = null;
            else
            {
                if (returning && (returnVia == null || !ReturnClear(f,end,returnVia)))
                {
                    var trail = liquid.Mine ? liquid : flare;
                    returnVia = trail.Origin is { } origin ? Chord(f,trail,origin,trail.Count,end) : null;
                }
                if (!returning || returnVia == null)
                    return new(lightning ? "DODGE TO THUNDER" : "DODGE TO STACK",end,Due:due,MarkerOnly:true);
            }
            return new Cue(lightning ? "THUNDER • BEHIND WAR" : "STACK • INSIDE WAR",end,Due:due)
                { ActionText = returning ? "RETURN TO WAR" : null, Via = returnVia };
        }

        private void DeathEvent(in Signal e, Frame f)
        {
            long t = e.T;
            switch (e.Kind,e.Id)
            {
                case (Kind.Timeline,0x1E43) when e.Base == 0x315D: quakeNorth = Axis(e.Pos ?? f.At(e.Source)) ?? quakeNorth; break;
                case (Kind.Hit,27540):
                    SnapshotLine(f,t);
                    if (e.Targets != null) foreach (var id in e.Targets) if (f.Seat(id) >= 0 || line.ContainsKey(id)) dooms.Add(id);
                    if (f.Seat(e.Target) >= 0 || line.ContainsKey(e.Target)) dooms.Add(e.Target);
                    break;
                case (Kind.Gain,2976):
                    SnapshotLine(f,t);
                    dooms.Add(e.Target);
                    if (e.Target == f.Me && e.Remaining > 0) doomDue = t + (long)(e.Remaining * 1000);
                    break;
                case (Kind.Lose,2976) when e.Target == f.Me: cleansed = true; break;
                case (Kind.Cast,25557 or 25558): quakeNorth = Axis(e.Pos) ?? quakeNorth; break;
                case (Kind.Cast,27531 or 27539) when step == Step.Spread: due = t + 6000; break;
                case (Kind.Hit,25558): quakeNorth ??= Axis(e.Pos); break;
                case (Kind.Hit,25559 or 25560 or 25561 or 25562 or 25549 or 27531 or 27539):
                    int wave = e.Id is >= 25559 and <= 25562 ? (int)e.Id - 25557 : 2;
                    Enter(Step.Dodge,t + 11500);
                    if (step != Step.Dodge || wave <= ring) break;
                    ring = wave;
                    if (wave == 2) twisterUntil = t + 1200;
                    due = t + 1900;
                    if (wave >= 4) Enter(Step.Shapes,t + 12500);
                    break;
                case (Kind.Cast,27542) when e.Pos is { } p:
                    if (!cleanses.Contains(p)) cleanses.Add(p);
                    break;
                case (Kind.Icon,>= 281 and <= 284):
                    Enter(Step.Shapes,t + 7500);
                    if (icons.TryAdd(e.Target,e.Id)) lastShape = t;
                    break;
                case (Kind.Link,9) when e.Source == f.Me || e.Target == f.Me:
                    partner = e.Source == f.Me ? e.Target : e.Source;
                    chained = true;
                    break;
                case (Kind.Gain,769) when e.Target == f.Me: chained = true; break;
                case (Kind.Lose,769) when e.Target == f.Me: chained = false; break;
                case (Kind.Unlink,9) when e.Source == f.Me || partner != 0 && e.Source == partner:
                    chained = false;
                    break;
                case (Kind.Cast,25552): Enter(Step.Shapes,t + 7500); break;
                case (Kind.Cast,25308):
                    Enter(Step.Shapes,t + 6500);
                    if (step == Step.Shapes) due = t + 4000;
                    break;
                case (Kind.Hit,25308) when step == Step.Shapes:
                    knock = t;
                    Enter(Step.Knocked,t + 5500,t + 2600);
                    break;
                case (Kind.Hit,25311) when step == Step.Knocked && (e.Has(f.Me) || e.Target == 0 && e.Targets == null):
                case (Kind.Hit,27543) when step >= Step.Knocked:
                    Enter(Step.Meteors,t + 21000);
                    break;
                case (Kind.Cast or Kind.Hit,204): usedLB = true; break;
                case (Kind.Hit,27544): Enter(Step.Done,t); break;
            }
        }

        private void SnapshotLine(Frame f, long t)
        {
            if (step != Step.Conga) return;
            Enter(Step.Spread,t + 13000,t + 10100);
            if (f.C.FixedConga) return;
            // Live conga uses actual party positions, not the configured job order.
            foreach (var (id,pos) in f.Players) line[id] = pos;
            line[f.Me] = f.Here;
        }

        private int Rank(Frame f, uint who, Vector2 north)
        {
            if (who == 0 || dooms.Count != 4) return -1;
            bool doom = dooms.Contains(who);
            int rank = 0;
            if (f.C.FixedConga)
            {
                foreach (var i in FixedLine)
                {
                    uint id = f.Seats[i];
                    if (f.Seat(id) != i) return -1;
                    if (id == who) return rank;
                    if (dooms.Contains(id) == doom) ++rank;
                }
                return -1;
            }
            if (!line.TryGetValue(who,out var pos)) return -1;
            int peers = 0;
            foreach (var (id,other) in line)
            {
                if (id == who || dooms.Contains(id) != doom) continue;
                ++peers;
                float delta = Vector2.Dot(other - pos,Right(north));
                if (Math.Abs(delta) < .1f) return -1;
                if (delta < 0) ++rank;
            }
            return peers == 3 ? rank : -1;
        }

        private Cue? Death(Frame f)
        {
            if (step == Step.Meteors && (cleansed || !dooms.Contains(f.Me) || doomDue <= f.T && !f.Has(f.Me,2976))) return Meteors(f);
            if (step >= Step.Knocked) return AfterKnock(f);
            if (step <= Step.Spread) quakeNorth ??= Axis(f.Npc(0x315D)?.Pos);
            if (quakeNorth is not { } n) return new(step == Step.Conga ? "LINE UP • FACE WAR" : "FIND WAR • NEW NORTH");
            var east = Right(n);
            if (step == Step.Conga)
                return new("LINE UP • FACE WAR",f.C.FixedConga ? Centre + east * ((Array.IndexOf(FixedLine,f.Index) - 3.5f) * 2.5f) : null);
            bool doom = dooms.Contains(f.Me);
            int rank = Rank(f,f.Me,n);
            int side = rank < 2 ? -1 : 1;
            bool outer = rank is 0 or 3;
            Vector2 Place(float x, float y) => Centre + side * x * east + y * n;
            if (step == Step.Spread || step == Step.Dodge)
            {
                if (rank < 0)
                {
                    if (step == Step.Dodge) return new Cue(doom ? "IN TOWARD WAR" : "DODGE RINGS") { ActionText = Twister(f) };
                    return new(doom ? "DOOM • NORTH ROW" : dooms.Count == 4 ? "CLEAN • SOUTH ROW" : "CHECK DOOM",Due:due);
                }
                // Ring 2 + dives: dooms cross into the cleared ring; cleanses stay
                // between 18 and 24y from Guerrique until the third impact.
                Vector2 dodge = doom ? Place(7,outer ? 4 : 11) : outer ? Place(15,-8.5f) : Place(9,-10.5f);
                if (step == Step.Spread)
                {
                    Vector2 spread = outer ? Place(doom ? 12 : 19.2f,0) : Place(12.1f,doom ? 15 : -15);
                    return new(doom ? "DOOM • SPREAD" : "CLEAN • DROP PUDDLE",spread,dodge,"TWISTER",due,.45f);
                }
                if (ring < 3) return new Cue("QUAKE • DODGE",dodge,Due:due) { ActionText = Twister(f), PassThrough = f.T < twisterUntil };
                if (!doom) return new("QUAKE • IN",Place(outer ? 6 : 3,0),Due:due);
            }
            return Chains(f,n,doom,rank);
        }

        private const float WaitArrival = .65f;
        private static Vector2 WaitNorth(Vector2 north, int rank) =>
            Centre + north * 3.5f + Right(north) * ((rank - 1.5f) * 2.8f);

        // Only the two X launch spots count, not the north waiting row or
        // someone passing through a spot on the way across the centre.
        private struct XClaim
        {
            private Vector2 anchor;
            private long since;

            internal int Observe(Vector2? position, Vector2 north, int rank, long now)
            {
                if (position is { } p)
                {
                    int side = Math.Sign(Vector2.Dot(p - Centre,north));
                    // Include the renderer's hold slack. With no line snapshot,
                    // only the nearer inner wait can overlap a north launch.
                    const float wait = WaitArrival + .2f;
                    if (rank < 0) rank = Vector2.Dot(p - Centre,Right(north)) < 0 ? 1 : 2;
                    if (side != 0 && Vector2.DistanceSquared(p,Centre + side * 2.7f * north) <= 1 &&
                        (side < 0 || Vector2.DistanceSquared(p,WaitNorth(north,rank)) > wait * wait))
                    {
                        if (since == 0 || Vector2.DistanceSquared(anchor,p) > .25f)
                        {
                            anchor = p;
                            since = now;
                        }
                        return now - since >= 300 ? side : 0;
                    }
                }
                since = 0;
                return 0;
            }
        }

        private Cue Chains(Frame f, Vector2 n, bool doom, int rank)
        {
            var east = Right(n);
            bool outer = rank is 0 or 3;
            int side = rank < 2 ? -1 : 1;
            uint shape = icons.GetValueOrDefault(f.Me,icons.GetValueOrDefault(partner));
            bool launching = step == Step.Shapes && due != 0;
            if (shape == 0 && !(launching && doom))
            {
                if (!doom && icons.Count == 6 && !icons.ContainsValue(284) && f.T - lastShape > 500)
                    return new("UNMARKED • N OR S",Due:due);
                if (rank < 0) return new(doom ? "ANCHOR YOUR CLEANSE" : "WAIT NORTH • CHECK SHAPE");
                if (!doom) return new("WAIT NORTH • ADJUST",WaitNorth(n,rank),Arrival:WaitArrival);
                if (outer) return new("BAIT CIRCLE",Centre + side * 6.5f * east);
                return new("ANCHOR",Centre + Vector2.Normalize(side * east - n) * 2.7f,Arrival:.25f);
            }
            Vector2? dir = null;
            if (doom && rank >= 0) dir = side * east - (outer ? 0 : 1) * n;
            if (!doom && shape != 0 && !xSettled)
            {
                uint match = partner;
                if (match == 0)
                    foreach (var (id,icon) in icons)
                        if (id != f.Me && icon == shape) { match = id; break; }
                int other = Rank(f,match,n);
                if (shape == 284 && match != 0 && dooms.Count == 4 && !dooms.Contains(match))
                {
                    if (rank >= 0 && other >= 0) landing ??= Centre + (rank < other ? 18.7f : -18.7f) * n;
                    // Freeze even an unclaimed conga choice once a switch from
                    // our actual position would arrive too late for Faith.
                    if (launching && landing is { } current &&
                        Vector2.Distance(f.Here,Centre - (current - Centre) * (2.7f / 18.7f)) > (due - f.T - ReactionMs) * WalkPerMs)
                        xSettled = true;
                    else
                    {
                        int us = myLaunch.Observe(f.Here,n,rank,f.T);
                        int them = theirLaunch.Observe(f.At(match),n,other,f.T);
                        if (us != them)
                        {
                            xSettled = true;
                            landing = Centre + (us != 0 ? us : -them) * 18.7f * n;
                        }
                    }
                }
                if (shape is 282 or 283 && dooms.Contains(match) && other is 1 or 2)
                    dir = n + (other == 1 ? east : -east);
            }
            if (dir is { } v) landing ??= Centre + 18.7f * Vector2.Normalize(v);
            string label = doom ? "ANCHOR" : shape == 284 ? "X • N/S" : "OPPOSITE MATCH";
            if (launching) label = "TAKE KB • " + label;
            return new(label,landing is { } end ? Centre + (end - Centre) * (2.7f / 18.7f) : null,landing,"LAND",due,.22f);
        }

        private Cue AfterKnock(Frame f)
        {
            if (!landed)
            {
                // Gaze resolves in flight. Once out, the actual push wins over
                // every predicted assignment, even a last-second X swap.
                if (Inside(f.Here,f.T < knock + 1000 ? 18 : 8))
                    return new("KB • LANDING",landing,MarkerOnly:true);
                landing = Centre + 18.7f * Vector2.Normalize(f.Here - Centre);
                landed = true;
            }
            if (dooms.Contains(f.Me) && !cleansed)
                return Cleanse(f) is { } pool ? new Cue(chained ? "WHITE • THEN OUT" : "CLEANSE IN WHITE",pool,Due:doomDue,Arrival:1.2f)
                    { PassThrough = chained } : new("CHECK WHITE",landing,Due:doomDue,MarkerOnly:true);
            if (chained)
            {
                var wall = Centre + 19.5f * Vector2.Normalize(f.Here - Centre);
                return new Cue("OUT • BREAK CHAIN",wall,Due:due,Arrival:.25f)
                    { PassThrough = true, Reached = !Inside(f.Here,19.25f) ? true : null };
            }
            return new("SPREAD",landing,Due:due,Arrival:2);
        }

        private Vector2? Cleanse(Frame f)
        {
            if (landing is not { } expected) return null;
            Vector2? pool = null;
            float best = 49;
            void Consider(Vector2 p)
            {
                float d = Vector2.DistanceSquared(expected,p);
                if (d < best) { best = d; pool = p; }
            }
            foreach (var a in f.Actors) if (a.Base == 0x1EB685) Consider(a.Pos);
            if (pool == null) foreach (var p in cleanses) Consider(p);
            return pool;
        }

        private Cue? Meteors(Frame f)
        {
            Vector2? north = null;
            bool active = false;
            foreach (var a in f.Actors)
            {
                if (a.Base != 0x3660 || !a.Targetable || a.Dead) continue;
                active = true;
                if (Oct(a.Pos) == 0) north = a.Pos;
            }
            if (!active) return sawMeteors ? null : new("MID • METEORS",Centre);
            sawMeteors = true;
            if (f.Slot == f.C.Caster && f.Job is 25 or 27 or 35 or 42 && !usedLB && north != null)
                return new("AIM LB2 • NORTH THREE",north,MarkerOnly:true);
            return new("KILL REMAINING METEORS");
        }

        public Cue? Read(Frame f)
        {
            if (f.T >= expires) return null;
            if (step == Step.Spare) return new("STOP DPS • SPARE THORDAN");
            if (step < Step.Break) return Wrath(f);
            return step >= Step.Conga && step < Step.Done ? Death(f) : null;
        }
    }

    internal sealed class Dragons : IMechanic
    {
        // UltiStrats Double Dragons (Toolbox 426762112878561), fixed WB2 diagram.
        // The arena here is a square: the J and Touchdown use its edges, not a 20y circle.
        enum Part { Triangle, Spread, Afah1, Middle1, Wings1, Pass1, Wroth, Pass2, Afah2, Middle2, Wings2, Pass3, Fixed, Dive, North, Pass4, Done }
        const uint Nid=0x3144, Hrae=0x3145, Orb=0x33B6, Puddle=0x1EB683;
        const int DropGap=1600;
        Part part;
        long since,triangleSeen,breathDue,stackDue,wingDue;
        uint wing,vow,initial;
        long vowDue;
        Vector2? vowOut;
        readonly Dictionary<uint,uint> links=new();
        int nidDive,iceDive,startCol,startRow;
        bool? hotTail;
        int drops,waves;
        readonly Dictionary<uint,int> flameMarks=new();
        uint stackTarget;
        Vector2? previousDrop;
        long lastDrop,lastWave,firstDropDue,flameDue;
        readonly HashSet<uint> spreads=new(),pairs=new();
        uint element;
        long changeDue,diveDue,pyretic;
        bool sawPyretic;

        void Advance(Part next,long t)
        {
            if (part>=next) return;
            if (part<=Part.Wroth && next>Part.Wroth) hotTail=null;
            // A later cast can recover after a missed transfer. Don't carry an old
            // holder or their expired timer into the next handoff.
            if (vowDue<=t && (part<=Part.Pass1 && next>Part.Pass1 || part<=Part.Pass2 && next>Part.Pass2 ||
                part<=Part.Pass3 && next>Part.Pass3))
            {
                vow=0;
                vowDue=0;
            }
            part=next;
            since=t;
            vowOut=null;
            if (next==Part.Afah2) stackDue=0;
            if (next==Part.Fixed) breathDue=0;
        }

        static int DiveColumn(Vector2? p)
            => p is Vector2 v && MathF.Abs(v.Y-100)>20 && MathF.Abs(v.X-100) is >5 and <16 ? Math.Sign(v.X-100) : 0;

        void Pass(long t)
        {
            var next=part switch
            {
                Part.Pass1=>Part.Wroth, Part.Pass2=>Part.Afah2, Part.Pass3=>Part.Fixed, Part.Pass4=>Part.Done, _=>part
            };
            if (next==part) return;
            Advance(next,t);
            vow=0;
            vowDue=t+34000;
        }

        // On a seek the first charge cast can arrive with the status already
        // present in the snapshot, before its duration-bearing update.
        void ObserveElement(Frame f)
        {
            if (part>Part.Dive || element!=0) return;
            element=f.Has(f.Me,2898) ? 2898u : f.Has(f.Me,2899) ? 2899u : 0;
            if (element!=0) Advance(Part.Dive,f.T);
        }

        void Cleansed(long t)
        {
            pyretic=0;
            sawPyretic=false;
            // The ice charge can remove Pyretic before its hit reaches us.
            if (part==Part.Dive && element==2898) Advance(Part.North,t);
        }

        public void Event(in Signal e,Frame f)
        {
            var t=e.T;
            var id=e.Id;
            if (id is 27966 or 27967 && e.Kind is Kind.Cast or Kind.Hit) ObserveElement(f);
            if (e.Kind==Kind.Link && part==Part.Triangle && id is 194 or 195 or 196)
            {
                // 196 is a short tether of either colour. The dragon endpoint still identifies it.
                uint boss=id==194 ? Nid : id==195 ? Hrae : 0;
                foreach (var a in f.Actors)
                    if (a.Id==e.Target && a.Base is Nid or Hrae) { boss=a.Base; break; }
                if (boss!=0) links[e.Source]=boss;
                return;
            }
            if (e.Kind==Kind.Gain)
            {
                long expiry=e.Remaining>0 ? t+(long)(1000*e.Remaining) : 0;
                switch (id)
                {
                    case 2896:
                        // Pass effects originate on a helper, not on the recipient. A new status
                        // may arrive before the action effect; never advance twice for that pass.
                        // A fresh 34s debuff during the short pass window also
                        // identifies a transfer if we missed the prior holder.
                        if (vow!=e.Target && (vow!=0 || e.Remaining>18)) Pass(t);
                        if (part<=Part.Afah1 && initial==0) initial=e.Target;
                        if (part==Part.Spread) Advance(Part.Afah1,t);
                        if (expiry!=0 && (vow!=e.Target || vowDue==0 || expiry<vowDue)) vowDue=expiry;
                        vow=e.Target;
                        break;
                    case 2758 or 2759 when part<=Part.Wroth:
                        Advance(Part.Wroth,t);
                        (id==2758 ? spreads : pairs).Add(e.Target);
                        if (expiry!=0) flameDue=expiry;
                        break;
                    case 2898 or 2899 when e.Target==f.Me && part<=Part.Dive:
                        Advance(Part.Dive,t);
                        if (element!=id || changeDue==0 || expiry!=0 && expiry<changeDue) changeDue=expiry;
                        element=id;
                        break;
                    case 960 when e.Target==f.Me:
                        pyretic=expiry!=0 ? expiry : t+30000;
                        break;
                }
                return;
            }
            if (e.Kind==Kind.Lose && e.Target==f.Me)
            {
                if (id==960) Cleansed(t);
                if (id==2898 && part==Part.Dive && element==2898 && (changeDue==0 || changeDue>t)) changeDue=t;
                return;
            }
            if (e.Kind==Kind.Cast)
            {
                switch (id)
                {
                    case >=27954 and <=27957 or 27960:
                        if (part>=Part.Wroth) Advance(Part.Fixed,t);
                        if (breathDue==0) breathDue=t+(id==27960 ? 7000 : 6300);
                        break;
                    case 27969 or 27971:
                        Advance(part>=Part.Wroth ? Part.Afah2 : Part.Afah1,t);
                        if (stackDue==0) stackDue=t+8000;
                        break;
                    case 27939 or 27940 or 27942 or 27943:
                        var second=part>=Part.Wroth;
                        if (part==(second ? Part.Wings2 : Part.Wings1)) break;
                        Advance(second ? Part.Wings2 : Part.Wings1,t);
                        wing=id;
                        wingDue=t+7500;
                        break;
                    case 27966 when part<=Part.Wings1:
                        int column=DiveColumn(e.Pos);
                        if (column!=0) nidDive=column;
                        break;
                    case 27973:
                        Advance(Part.Wroth,t);
                        break;
                    case 27974:
                        Advance(Part.Wroth,t);
                        if (firstDropDue==0) firstDropDue=t+8000;
                        if (f.Seat(e.Target)>=0) stackTarget=e.Target;
                        break;
                    case 27967 when part==Part.Wroth:
                        SetWrothSide(e.Pos);
                        break;
                    case 26409 when part==Part.Wroth:
                        // Backup for late object creation: the first off-centre cast is wave 2.
                        if (startRow==0 && e.Pos is Vector2 eye && MathF.Abs(eye.Y-100)>5 && drops<2)
                            startRow=-Math.Sign(eye.Y-100);
                        break;
                    case >=27947 and <=27950:
                        hotTail=id is 27949 or 27950;
                        // Hot Wing/Tail starts after the fourth stack and second cross.
                        if (part==Part.Wroth) { drops=4; waves=Math.Max(waves,2); }
                        break;
                    case 27966 or 27967 when part is Part.Fixed or Part.Dive:
                        Advance(Part.Dive,t);
                        int side=DiveColumn(e.Pos);
                        if (side!=0) iceDive=id==27967 ? side : -side;
                        if (diveDue==0) diveDue=t+5000;
                        break;
                }
                return;
            }
            if (e.Kind!=Kind.Hit) return;
            switch (id)
            {
                case 27958 or 27959 when part==Part.Triangle:
                    Advance(Part.Spread,t);
                    break;
                case 27952 when part<=Part.Afah1:
                    if (initial==0 && (e.Target==f.Me || f.Seat(e.Target)>=0)) initial=vow=e.Target;
                    if (vowDue==0) vowDue=t+34000;
                    Advance(Part.Afah1,t);
                    break;
                case 27953:
                    Pass(t);
                    break;
                case 27970 or 27972:
                    Advance(part>=Part.Wroth ? Part.Middle2 : Part.Middle1,t);
                    break;
                case 27966 when part==Part.Wings1:
                    Advance(Part.Pass1,t);
                    break;
                case 27973:
                    Advance(Part.Wroth,t);
                    break;
                case 27974 when part==Part.Wroth && drops==0:
                    RecordDrop(f,e,1);
                    break;
                case 27975 when part==Part.Wroth && drops<4:
                    // An actual hit, not a timer, releases each stack. A gap of
                    // two beats recovers a lost effect; multi-target echoes don't count.
                    long anchor=drops<=0 ? firstDropDue : lastDrop;
                    if (anchor==0) drops=-1; // No first cast or impact: this could be any repeat.
                    else if (t-anchor>900)
                        RecordDrop(f,e,Math.Min(4,Math.Max(1,drops)+(int)((t-anchor+DropGap/2)/DropGap)));
                    break;
                case 26409 when part==Part.Wroth && (waves==0 || t-lastWave>1000):
                    // Three Scarlet Prices per wave, often received as three separate effects.
                    ++waves;
                    lastWave=t;
                    if (waves>=2) drops=4;
                    else if (drops<3)
                    {
                        // Cross one lands just after stack three.
                        drops=3;
                        lastDrop=t-100;
                        previousDrop=startRow!=0 && startCol!=0 ? Drop(2) : null;
                    }
                    break;
                case 27947 or 27949 when part==Part.Wroth:
                    hotTail=id==27949;
                    drops=4;
                    waves=3;
                    break;
                case 29739 or 29740 when part==Part.Wroth:
                    Advance(Part.Pass2,t);
                    break;
                case 27948 or 27950 when part==Part.Wings2:
                    Advance(Part.Pass3,t);
                    break;
                case 27958 or 27959 when part==Part.Fixed:
                    Advance(Part.Dive,t);
                    break;
                case 27966 or 27967 when part==Part.Dive:
                    if (element==0 || id==(element==2898 ? 27967u : 27966u)) Advance(Part.North,t);
                    break;
                case 28903:
                    Advance(Part.Pass4,t);
                    break;
            }
        }

        public Cue? Read(Frame f)
        {
            ObserveElement(f);
            if (f.Has(f.Me,960)) sawPyretic=true;
            else if (sawPyretic) Cleansed(f.T);
            if (sawPyretic || pyretic>f.T) return Stop();
            if (part==Part.Triangle)
            {
                if (breathDue==0 && links.Count==0 && f.Npc(Nid) is not { Targetable:true }) return null;
                if (triangleSeen==0) triangleSeen=f.T;
                return f.T>(breathDue!=0 ? breathDue+2000 : triangleSeen+23000) ? null : Triangle(f);
            }
            long end=part switch
            {
                Part.Wroth=>Math.Max(since+34000,flameDue+1000),
                Part.Pass2 or Part.Pass4=>Math.Max(since+6000,vowDue+1000),
                _=>since+18000
            };
            if (f.T>end) return null;
            switch (part)
            {
                case Part.Spread:
                    return new("VOW • SPREAD",new Vector2(f.First ? 93 : 108,f.Melee ? 101 : 111),Due:since+7200);
                case Part.Afah1 or Part.Afah2:
                    var stack=new Cue(f.First ? "STACK • NORTH" : "STACK • SOUTH",Clock(f.First ? 0 : 4,5),Due:stackDue);
                    return part==Part.Afah2 ? AvoidPuddles(f,stack) : stack;
                case Part.Middle1 or Part.Middle2:
                    return new("WINGS • MIDDLE",Centre);
                case Part.Wings1 or Part.Wings2:
                    return Wings(f);
                case Part.Pass1 or Part.Pass3 or Part.Pass4:
                    return Transfer(f);
                case Part.Pass2:
                    return AvoidPuddles(f,Transfer(f));
                case Part.Wroth:
                    return AvoidPuddles(f,Wroth(f));
                case Part.Fixed:
                    return new("WB2 • STATIC",FixedSpot(f.Slot),Due:breathDue,Arrival:.25f);
                case Part.Dive:
                    return Dive(f);
                case Part.North:
                    return Touchdown(f);
                default:
                    return null;
            }
        }

        Cue Triangle(Frame f)
        {
            if (f.C.BreathAnchor is not (Dps.M1 or Dps.M2)) return new("WB1 • CHECK MELEE ANCHOR",Due:breathDue);
            int anchor=4+(int)f.C.BreathAnchor;
            uint Link(int seat)=>links.GetValueOrDefault(seat==f.Index ? f.Me : f.Seats[seat]);
            uint Plant(int group)=>Link(group==0 ? anchor : group+1);
            uint Flex(int group)=>Link(group==0 ? 9-anchor : group+5);
            int home=f.Melee ? 0 : f.First ? 1 : 2;
            int group=home;
            uint mine=Link(f.Index);
            if (mine!=0 && f.Index!=anchor && Plant(home)==mine)
            {
                for (int i=0;i<3;i++)
                    if (i!=home && Plant(i)!=0 && Plant(i)!=mine && Plant(i)==Flex(i)) group=i;
                if (group==home) return new("MATCH • SWAP WITH MATCH",Due:breathDue);
            }
            // Opposite corners of 1 stretch the melee pair; the outer pairs hug the donut.
            var spot=group switch
            {
                1=>new Vector2(95,118.5f), 2=>new Vector2(105,118.5f),
                _=>new Vector2(mine==Nid ? 100.9f : mine==Hrae ? 99.1f : 100,108.5f)
            };
            bool ready=f.Index==anchor || (mine!=0 && Plant(home)!=0);
            return new(!ready ? "WB1 • START" : group==home ? "WB1 • PAIR" : "WB1 • SWAP",spot,Due:breathDue,Arrival:.35f);
        }

        // Explicit WB2 image, not the reversed group labels on the older summary sheet.
        static Vector2 FixedSpot(Dps slot)=>slot switch
        {
            Dps.M1=>new(103.8f,89.7f), Dps.M2=>new(96.8f,110.1f),
            Dps.R1=>new(107.2f,81.9f), _=>new(92.9f,118.1f)
        };

        Cue Wings(Frame f)
        {
            // Hraesvelgr faces west. Left wing hits south. Head up: party near (east).
            int row=wing is 27939 or 27940 ? -1 : 1;
            int side=wing is 27940 or 27943 ? 1 : -1;
            string label=row<0 ? (side>0 ? "NORTH • NEAR" : "NORTH • FAR") : (side>0 ? "SOUTH • NEAR" : "SOUTH • FAR");
            if (part==Part.Wings2)
                return new(label,hotTail.HasValue ? Centre+new Vector2(side*18, row*(hotTail.Value ? 13.5f : 2)) : null,Due:wingDue);
            if (nidDive==0) nidDive=DiveColumn(f.Npc(Nid)?.Pos);
            return new(label,nidDive==0 ? null : Centre+new Vector2(-10.5f*nidDive+8.5f*side,6.5f*row),Due:wingDue);
        }

        static readonly Vector2 NorthWall=new(100,80), LeaveWall=new(100,96);
        bool Giving(Frame f)=>vow==f.Me || (vow==0 && f.Has(f.Me,2896));

        Cue Touchdown(Frame f)
        {
            bool giving=Giving(f);
            long due=since+7000;
            // The handoff is at the wall itself. Only bystanders have another
            // position to preview; nobody leaves on the visual or the clock.
            if (!giving && f.Slot!=f.C.VowCaster)
                return new("TOUCHDOWN • NORTH WALL",NorthWall,LeaveWall,"LEAVE WALL",due);
            if (vowDue<=Math.Max(f.T,due))
                return new(giving ? "WALL • THEN GIVE" : "WALL • THEN TAKE",NorthWall,Due:due);
            return new Cue("TOUCHDOWN • NORTH WALL",NorthWall,Due:due)
                { ActionText=giving ? "GIVE VOW" : "TAKE VOW", ActionDue=vowDue };
        }

        Cue Transfer(Frame f)
        {
            bool giving=Giving(f);
            bool taking=false;
            Vector2 point=Centre;
            if (part==Part.Pass3 && f.Melee && !giving)
            {
                if (!f.C.ValidVowMelee) return new("VOW • CHECK M1 / M2",Due:vowDue);
                var priority=f.C.VowMelee;
                uint primary=priority==f.Slot ? f.Me : f.Seats[4+(int)priority];
                bool blocked=primary!=0 && (initial==primary || f.Has(primary,2897) || primary==vow);
                if (!blocked && (initial==0 || primary==0) && initial!=f.Me)
                    return new("VOW • FREE MELEE IN",Due:vowDue);
                taking=!f.Has(f.Me,2897) && initial!=f.Me && ((f.Slot==priority)!=blocked);
            }
            if (part==Part.Pass4)
            {
                point=NorthWall;
                // First-holder Atonement wears off before this pass, so the caster can take again.
                taking=f.Slot==f.C.VowCaster;
            }
            if (part==Part.Pass2)
            {
                if (startRow==0) return giving
                    ? new Cue("CHECK SIDE") { ActionText="GIVE VOW", ActionDue=vowDue }
                    : new("VOW • STAY CLEAR",Due:vowDue);
                point.Y-=6*startRow;
            }
            if (giving || taking)
                return new Cue(part==Part.Pass4 ? "NORTH WALL" : part==Part.Pass2 ? "VOW • SIDE" : "VOW • MIDDLE",point)
                    { ActionText=giving ? "GIVE VOW" : "TAKE VOW", ActionDue=vowDue };
            if (part==Part.Pass1 && vow==0) return new("VOW • HOLDER IN",Due:vowDue);
            if (part==Part.Pass3)
            {
                var fixedSpot=FixedSpot(f.Slot);
                return new("CLEAR MID • WB2",fixedSpot,Due:vowDue,Arrival:.25f,MarkerOnly:Segment(point,f.Here,fixedSpot)<5.5f);
            }
            if (part==Part.Pass4) return new("VOW • LEAVE WALL",LeaveWall,Due:vowDue);
            // Pick an exit once per pass. Don't send a player who is already clear
            // back toward the handoff, or route through it after a side change.
            var away=f.Here-point;
            if (away.LengthSquared()>49 && (vowOut is not Vector2 exit || Vector2.DistanceSquared(exit,f.Here)>1))
                return new("VOW • STAY CLEAR",Due:vowDue);
            if (vowOut==null)
            {
                var direction=away==Vector2.Zero ? (f.First ? -Vector2.UnitX : Vector2.UnitX) : Vector2.Normalize(away);
                vowOut=point+direction*8;
            }
            var goal=vowOut.Value;
            bool inside=away.LengthSquared()<=25;
            bool crosses=inside ? Vector2.Dot(away,goal-f.Here)<0 : Segment(point,f.Here,goal)<=5;
            return new(crosses && !inside ? "VOW • STAY CLEAR" : "VOW • OUT",goal,Due:vowDue,MarkerOnly:crosses);
        }

        void SetWrothSide(Vector2? p)
        {
            // West is preferred even for a middle dive; only a west dive forces downtime.
            if (p is Vector2 v && MathF.Abs(v.Y-100)>20) startCol=v.X<95 ? 1 : -1;
        }

        // J: three stacks along the edge, bend on the fourth, then run straight in.
        Vector2 Drop(int n)=>Centre+new Vector2(startCol*(n switch { 0=>19.5f, 1=>13, 2=>6.5f, _=>2 }),startRow*(n==3 ? 10 : 15));
        static string DropLabel(int n)=>n switch { 0=>"STACK 1/4", 1=>"STACK 2/4", 2=>"STACK 3/4", _=>"STACK 4/4 • TURN" };

        void RecordDrop(Frame f,in Signal e,int count)
        {
            drops=count;
            lastDrop=e.T;
            // 27974/5 are targeted, not ground effects: e.Pos is the dragon.
            // Snapshot the stack target once; never follow them after the hit.
            uint id=stackTarget!=0 ? stackTarget : e.Target;
            previousDrop=f.Seat(id)>=0 ? f.At(id) : null;
            if (previousDrop==null && startRow!=0 && startCol!=0) previousDrop=Drop(count-1);
        }

        enum Route { Clear, Exit, Cross, Blocked }
        static Route PuddleRoute(Frame f,Vector2 goal,Vector2? previous=null)
        {
            var route=Route.Clear;
            void Check(Vector2 p)
            {
                if (Vector2.DistanceSquared(goal,p)<=36) route=Route.Blocked;
                else if (Vector2.DistanceSquared(f.Here,p)<=36)
                {
                    // A segment starting inside always intersects. Only allow an
                    // outward exit, and override arrival slack until actually clear.
                    if (Vector2.Dot(f.Here-p,goal-f.Here)<0) route=Route.Cross;
                    else if (route==Route.Clear) route=Route.Exit;
                }
                else if (Segment(p,f.Here,goal)<=6) route=Route.Cross;
            }
            foreach (var a in f.Actors)
            {
                if (a.Base!=Puddle) continue;
                Check(a.Pos);
                if (route==Route.Blocked) return route;
                // Once the corresponding object is visible its center supersedes
                // the impact snapshot (adjacent drops are more than 6y apart).
                if (previous is Vector2 hit && Vector2.DistanceSquared(a.Pos,hit)<9) previous=null;
            }
            if (previous is Vector2 last) Check(last);
            return route;
        }

        Cue AvoidPuddles(Frame f,Cue cue)
        {
            if (cue.To is not Vector2 goal) return cue;
            var route=PuddleRoute(f,goal,part==Part.Wroth && waves<3 ? previousDrop : null);
            if (route==Route.Clear) return cue;
            if (route==Route.Exit) return cue with { Reached=false };
            if (part==Part.Afah2)
            {
                // The last bend can still cover the north/south stack after
                // the tank pass. Stage only on a clear approach to middle.
                var middle=PuddleRoute(f,Centre);
                if (middle is Route.Clear or Route.Exit)
                    return new Cue("STAGE • MIDDLE",Centre,Due:cue.Due) { Reached=middle==Route.Exit ? false : null };
                return new("AVOID PUDDLES",Due:cue.Due);
            }
            return cue with { Text=cue.Text+" • AVOID PUDDLE", To=route==Route.Cross ? goal : null, MarkerOnly=true, Later=null };
        }

        Cue Wroth(Frame f)
        {
            int lane=FlameLane(f);
            string? assignment=lane switch
            {
                >=0 and <4=>"SPREAD", 4=>"PAIR • INNER", 5=>"PAIR • WALL",
                _ when spreads.Contains(f.Me)=>"SPREAD",
                _ when pairs.Contains(f.Me) || spreads.Count==4=>"PAIR",
                _=>null
            };
            // The personal flame clock is separate from the next J impact.
            // With no clock, make it explicit that this is not a release.
            Cue Prepare(string text,Vector2? to=null,Vector2? later=null,string after="",long due=0)
                =>new Cue(text,to,later,after,due)
                {
                    ActionText=flameDue>f.T ? assignment : assignment switch
                    {
                        "SPREAD"=>"THEN SPREAD", "PAIR • INNER"=>"THEN PAIR • INNER",
                        "PAIR • WALL"=>"THEN PAIR • WALL", "PAIR"=>"THEN PAIR", _=>null
                    },
                    ActionDue=assignment!=null && flameDue>f.T ? flameDue : 0
                };
            if (startCol==0) SetWrothSide(f.Npc(Hrae)?.Pos);
            if (startRow==0 && drops==0)
            {
                int row=0;
                foreach (var a in f.Actors)
                {
                    if (a.Base!=Orb || MathF.Abs(a.Pos.Y-100)<5) continue;
                    int safe=-Math.Sign(a.Pos.Y-100);
                    if (row!=0 && row!=safe) { row=0; break; } // Both corners already present: order unknown.
                    row=safe;
                }
                startRow=row;
            }
            if (drops<0) return Prepare("WROTH • WATCH STACKS");
            if (drops<4)
            {
                long due=drops==0 ? firstDropDue : lastDrop+DropGap;
                if (startCol==0) return Prepare("WROTH • GROUP",drops==0 ? Centre : null,due:due);
                if (startRow==0) return Prepare("WROTH • SAFE WALL",drops==0 ? Centre+new Vector2(19.5f*startCol,0) : null,due:due);
                return Prepare(DropLabel(drops),Drop(drops),drops==3 ? Centre : Drop(drops+1),drops==3 ? "IN" : DropLabel(drops+1),due);
            }
            Vector2? dest=null;
            if (lane>=0 && hotTail.HasValue && (!hotTail.Value || startRow!=0))
            {
                // Attack 1..4 west to middle, Ignore inside east, Bind at the east wall.
                float x=lane switch { 0=>80.5f, 1=>87.5f, 2=>94.5f, 3=>101.5f, 4=>110, _=>119 };
                dest=new Vector2(x,hotTail.Value ? 100-startRow*15 : 100);
            }
            if (waves<3) return Prepare("CROSSES • MIDDLE",Centre,dest);
            if (dest!=null && assignment!=null) return new(assignment,dest,Due:flameDue);
            string rowHint=hotTail==true ? "OUT" : hotTail==false ? "MID" : "";
            string hint=assignment switch { "SPREAD"=>"SPREAD WEST", "PAIR"=>"PAIR EAST", _=>assignment ?? "CHECK FLAMES" };
            return new(rowHint.Length==0 ? hint : rowHint+" • "+hint,Due:flameDue);
        }

        int FlameLane(Frame f)
        {
            // CaptureMarks filters out old signs. Keep cleared assignments, but
            // moving a sign to another party member revokes its previous owner.
            if (f.Marks.Count!=0)
            {
                foreach (var (id,mark) in flameMarks)
                    if (f.Mark(id)==0 && f.Marks.ContainsValue(mark)) flameMarks.Remove(id);
                foreach (var (id,mark) in f.Marks) flameMarks[id]=mark;
            }
            if (spreads.Count<4 || pairs.Count<2)
            {
                foreach (uint player in f.Seats)
                {
                    if (player==0) continue;
                    if (f.Has(player,2758)) spreads.Add(player);
                    else if (f.Has(player,2759)) pairs.Add(player);
                }
            }
            int SignedLane(uint id,int mark)=>mark switch
            {
                >=1 and <=4 when !pairs.Contains(id) && (spreads.Count<4 || spreads.Contains(id))=>mark-1,
                9 or 10 when !spreads.Contains(id)=>4,
                6 or 7 when !spreads.Contains(id)=>5,
                _=>-1
            };
            bool spread=spreads.Contains(f.Me),white=pairs.Contains(f.Me);
            int mine=SignedLane(f.Me,flameMarks.GetValueOrDefault(f.Me));
            if (!spread && !white && (spreads.Count<4 || pairs.Count<2)) return mine;

            // One place per spread lane, one white AND one unmarked per pair
            // lane. A sign can reserve a place even for a lower-priority player.
            int open=spread ? 0b001111 : 0b110000;
            foreach (var (id,mark) in flameMarks)
            {
                int lane=SignedLane(id,mark);
                if (lane<0 || spread!=(lane<4)) continue;
                if (!spread && white!=pairs.Contains(id))
                {
                    // An unidentified partner might still be the other white.
                    if (white && pairs.Count<2 && mine<0) return -1;
                    continue;
                }
                int bit=1<<lane;
                if ((open&bit)==0) return -1; // Conflicting signs within one group.
                open&=~bit;
            }
            if (mine>=0) return mine;

            // MRHT, G1 before G2. Only unsigned DPS ahead of us consume
            // remaining lanes; the priority among supports cannot affect us.
            for (int i=4;i<f.Index;i++)
            {
                uint id=f.Seats[i];
                if (id==0 || f.Seat(id)!=i) return -1;
                if (SignedLane(id,flameMarks.GetValueOrDefault(id))>=0) continue;
                if ((spread && spreads.Count<4 || white && pairs.Count<2) && !spreads.Contains(id) && !pairs.Contains(id)) return -1;
                if (spread==spreads.Contains(id) && white==pairs.Contains(id)) open&=open-1;
            }
            return open==0 ? -1 : BitOperations.TrailingZeroCount((uint)open);
        }

        const string StopText="STOP · ESC TWICE";
        static Cue Stop(long due=0)=>new Cue("NO ACTIONS") { ActionText=StopText, ActionDue=due };
        Cue Dive(Frame f)
        {
            bool fire=element==2898;
            long stopDue=fire && changeDue!=0 ? changeDue-1000 : 0;
            if (stopDue!=0 && f.T>=stopDue) return Stop(stopDue);
            // A cast can refine the initial staging tell. Later actor movement
            // (including the dragons crossing the arena) cannot rotate the lanes.
            if (iceDive==0) iceDive=DiveColumn(f.Npc(Hrae)?.Pos);
            if (iceDive==0) iceDive=-DiveColumn(f.Npc(Nid)?.Pos);
            bool known=element!=0 && iceDive!=0;
            var spot=new Vector2(known ? 100+(fire ? iceDive : -iceDive)*9 : 100,87);
            string text=element==0 ? "NORTH • CHECK ELEMENT" : !known ? (fire ? "NORTH • FIND HRAE" : "NORTH • FIND NID")
                : fire ? "HRAE • BEHIND TANK" : "NID • BEHIND TANK";
            if (stopDue!=0) return new Cue(text,spot) { ActionText=StopText, ActionDue=stopDue };
            if (fire && known && Vector2.DistanceSquared(f.Here,spot)<1) return Stop();
            return new(fire && known ? "HRAE • THEN STOP" : text,spot,Due:changeDue!=0 ? changeDue : diveDue);
        }
    }

    internal sealed class King : IMechanic
    {
        private enum Edge { None, Exa, Akh, Giga, Afah }
        private const int Fire = 0x12A, Ice = 0x12B;
        private Edge edge;
        private readonly Vector2?[] spots = new Vector2?[3];
        private Vector2? back;
        private int sword, minSet, hits, autos;
        private long start, swordAt, lastHit, lastAuto, autoDue;
        private long? firstAkhHit, lastAkhVisual, lastGiga;
        private bool swordDone, castFacing, joinedInTower;

        public void Event(in Signal e, Frame f)
        {
            if (e.Kind == Kind.Gain && e.Id == 2056 && e.Base == 0x3148 && e.Param is Fire or Ice)
            {
                sword = e.Param;
                swordAt = e.T;
                return;
            }
            // Even a lone explosion proves the next Akh cannot be the split.
            // Two distinct Gigas (or two Akhs before Giga) identify set two.
            if (e.Kind is Kind.Cast or Kind.Hit && e.Id is 28057 or 28058 or 28114 or 28115 &&
                (lastGiga == null || e.T - lastGiga > 30000))
            {
                minSet = Math.Max(minSet, lastGiga == null ? 1 : 2);
                lastGiga = e.T;
                if (minSet == 2) f.KingSet = 2;
            }
            if (e.Kind == Kind.Cast)
            {
                var next = e.Id switch
                {
                    28059 or 28060 => Edge.Exa,
                    28051 or 29452 or 29453 or 29454 => Edge.Akh,
                    28057 or 28058 or 28114 or 28115 => Edge.Giga,
                    28206 or 29455 or 29456 or 29457 => Edge.Afah,
                    _ => Edge.None
                };
                if (next == Edge.None) return;
                if (edge != next || e.T - start > 30000)
                {
                    edge = next;
                    if (next == Edge.Akh)
                    {
                        ++minSet;
                        if (!f.JoinedLate || f.KingSet != 0 || minSet == 3) f.KingSet = minSet;
                        firstAkhHit = lastAkhVisual = null;
                        joinedInTower = false;
                    }
                    start = e.T;
                    hits = autos = 0;
                    lastHit = lastAuto = autoDue = 0;
                    // Only seed a newly discovered Giga from an ongoing helper.
                    // CastData backdates start; subsequent steps require actual hits.
                    if (next == Edge.Giga && e.Id is 28114 or 28115 && f.T - start >= 9000)
                    {
                        if (e.Id == 28115 && f.T - start >= 13000) Wave(start + 13000, 2);
                        else Wave(start + 9000, 1);
                    }
                    swordDone = castFacing = false;
                    if (start - swordAt > 2000) sword = 0;
                    back = null;
                    Array.Clear(spots, 0, spots.Length);
                }
                if (e.Id is 28059 or 28051 or 28057 or 28206)
                {
                    if (!castFacing && hits == 0 && e.Rotation is float angle)
                    {
                        back = -Forward(angle);
                        castFacing = true;
                    }
                    else if (back == null && hits == 0 && f.Npc(0x3148) is { } king)
                        back = -Forward(king.Rotation);
                    return;
                }
                if (e.Pos is not Vector2 p || Vector2.DistanceSquared(p, Centre) < 1) return;
                // Helper origins, not the order in which their casts arrive.
                if (next == Edge.Exa)
                {
                    // Helpers can precede the boss cast. Keep all three origins so
                    // the confirmed facing picks the rear, not a stale actor pose.
                    for (int i = 0; i < spots.Length; ++i)
                    {
                        if (spots[i] is not Vector2 origin) { spots[i] = p; break; }
                        if (Vector2.DistanceSquared(origin, p) < 1) break;
                    }
                }
                else if (next == Edge.Giga)
                    spots[e.Id == 28058 ? 0 : e.Id == 28114 ? 1 : 2] ??= p;
                else
                    spots[e.Id - (next == Edge.Akh ? 29452u : 29455u)] ??= p;
                return;
            }
            if (e.Kind != Kind.Hit) return;
            if (edge == Edge.None)
            {
                // The recorder can resume between tower impacts, with no cast or facing.
                if (!f.JoinedLate || e.Id is not (28052 or 28053 or 28054 or 28055 or 29452 or 29453 or 29454)) return;
                edge = Edge.Akh;
                ++minSet;
                joinedInTower = true;
                start = e.T;
            }
            switch (e.Id)
            {
                case 28049 or 28050:
                    swordDone = true;
                    break;
                case 28060 when edge == Edge.Exa && hits == 0:
                    Wave(e.T, 1);
                    break;
                case 28061 when edge == Edge.Exa && hits < 3 && e.T - lastHit > 1000:
                    // Nine concurrent lines per pulse. Crossing back through mid is safe after #3.
                    Wave(e.T, Math.Max(2, hits + 1));
                    break;
                case 29452 or 29453 or 29454 when edge == Edge.Akh && hits == 0:
                    firstAkhHit = e.T;
                    Wave(e.T, 1);
                    break;
                case 28053 when edge == Edge.Akh:
                    // 6D95 replaces 6D94 for the last wave. The visual itself is not damage.
                    lastAkhVisual ??= e.T;
                    break;
                case 28054 or 28055 when edge == Edge.Akh && autoDue == 0:
                    AkhImpact(e.T, f);
                    break;
                case 28058 or 28114 or 28115 when edge == Edge.Giga:
                    var n = e.Id == 28058 ? 1 : e.Id == 28114 ? 2 : 3;
                    if (n > hits) Wave(e.T, n);
                    break;
                case 29455 or 29456 or 29457 when edge == Edge.Afah && hits == 0:
                    Wave(e.T, 1);
                    break;
                case 28208 when edge == Edge.Afah && hits < 2:
                    Wave(e.T, 2);
                    break;
                case 28062 when edge != Edge.Afah && autos < 2:
                    // Trinity's visual precedes the damage. Do not exchange baits on the visual.
                    autoDue = e.T + 1100;
                    break;
                case 28063 or 28064 or 28065 when edge != Edge.Afah && e.T - lastAuto > 2000:
                    lastAuto = e.T;
                    autoDue = e.T + 4000;
                    ++autos;
                    break;
            }
        }

        private void AkhImpact(long t, Frame f)
        {
            // Three helpers share each wave. Wave two is 2.2s after the opener,
            // then 1.1s per wave. Reject impossible counts; never fill in a gap.
            if (hits != 0 && t - lastHit <= 650) return;
            if (firstAkhHit is long opener && t - opener < (hits + 1) * 1100 - 500) return;
            Wave(t, hits + 1);

            // 6D95 can precede the only surviving helper of the penultimate wave.
            // Count that damage, but require a separate impact for visual recovery.
            // After a seek the set may be longer than the earliest possible finish.
            if (hits != 7 && (f.KingSet == 0 || hits != 4 + f.KingSet))
            {
                if (lastAkhVisual is not long visual || t - visual <= 650) return;
                if (firstAkhHit is long first && t - first < (4 + minSet) * 1100 - 500) return;
            }

            autoDue = t + 6400;
            // Only a complete sequence can establish the next set's count.
            if (f.KingSet == 0 && hits is 5 or 6 && hits >= 4 + minSet && firstAkhHit is long startHit &&
                Math.Abs(t - startHit - hits * 1100) < 500)
                f.KingSet = minSet = hits - 4;
        }

        private void Wave(long t, int wave)
        {
            hits = wave;
            lastHit = t;
        }

        public Cue? Read(Frame f)
        {
            // The second Trinity after Giga lands about 31 seconds after cast start.
            if (edge == Edge.None || f.T - start > 34000 || autos >= 2) return null;
            if (edge == Edge.Afah) return Enrage(f);
            if (autoDue != 0) return Trinity(f, autoDue);
            return edge switch
            {
                Edge.Exa when hits < 3 => Exaflare(f),
                Edge.Exa => Trinity(f, lastHit + 4400),
                Edge.Akh => Akh(f),
                Edge.Giga when hits < 3 => Giga(),
                _ => Trinity(f, lastHit + 10100)
            };
        }

        private Cue Exaflare(Frame f)
        {
            if (back is not Vector2 rear)
                return new(hits switch { 0 => Sword("1/3 REAR EXA"), 1 => "2/3 REAR EXA CENTER", _ => "3/3 STRAIGHT BACK" });
            // Toolbox JP dodge. Stand beside the rear circle, then take its center and run straight back.
            var dot = Centre + rear * 8;
            foreach (var spot in spots)
                if (spot is Vector2 p && Vector2.Dot(rear, Vector2.Normalize(p - Centre)) > .9f)
                {
                    dot = p;
                    break;
                }
            var axis = Vector2.Normalize(dot - Centre);
            var exit = Centre + axis * 14;
            if (hits == 2)
            {
                var (next, label) = FirstTrinity(f, Centre + rear * 10);
                return new("3/3 STRAIGHT BACK", exit, next, label, lastHit + 1900, .45f);
            }
            if (hits == 1) return new("2/3 EXA CENTER", dot, exit, "3/3 BACK", lastHit + 1900, .35f);
            // Intersection of the in/out ring and a circle just outside the 6y telegraph.
            var r = sword == Fire ? 9f : sword == Ice ? 7f : 8f;
            var d = Vector2.Distance(dot, Centre);
            var along = (r * r + d * d - 6.9f * 6.9f) / (2 * d);
            var startPoint = Centre + along * axis + new Vector2(axis.Y, -axis.X) * MathF.Sqrt(r * r - along * along);
            return new(Sword("1/3 EXA"), startPoint, dot, "2/3 CENTER", start + 6900, .45f, sword == 0);
        }

        private string Sword(string move) => sword switch
        {
            Fire => move + " OUT",
            Ice => move + " IN",
            _ => move + " · CHECK SWORD"
        };

        private static Vector2? Radial(Vector2? p, float radius) =>
            p is Vector2 v ? Centre + radius * Vector2.Normalize(v - Centre) : null;

        private Vector2? Tower(bool left)
        {
            // The blue Akh tower identifies the rear even if the boss has already turned.
            // The two party towers also define the same axis, independent of cast order.
            var rear = back;
            if (edge == Edge.Akh)
            {
                if (spots[2] is Vector2 tank) rear = Vector2.Normalize(tank - Centre);
                else if (rear == null && spots[0] is Vector2 a && spots[1] is Vector2 c)
                    rear = Vector2.Normalize(Centre - (a + c) * .5f);
            }
            if (rear is not Vector2 b) return null;
            var side = new Vector2(-b.Y, b.X) * (left ? 1 : -1);
            for (var i = 0; i < (edge == Edge.Akh ? 2 : 3); ++i)
                if (spots[i] is Vector2 p && Vector2.Dot(side, p - Centre) > 4) return p;
            return null;
        }

        private Vector2? AkhTower(Frame f)
        {
            // A sixth impact rules out the split even if we missed the phase start.
            if (minSet == 1 && hits < 6)
                return f.KingSet == 0 && !f.First ? null : Tower(f.First);
            // Party takes NW. If the tank faced south instead, Toolbox uses boss-left.
            for (var i = 0; i < 2; ++i)
                if (spots[i] is Vector2 p && p.X < Centre.X && p.Y < Centre.Y) return p;
            return Tower(true);
        }

        private Cue Akh(Frame f)
        {
            var tower = AkhTower(f);
            // Keep the marker stable while the personal counter changes.
            var count = (f.KingSet == 0 ? 0 : 4 + f.KingSet - hits) switch
            {
                7 => "7 HITS LEFT", 6 => "6 HITS LEFT", 5 => "5 HITS LEFT", 4 => "4 HITS LEFT",
                3 => "3 HITS LEFT", 2 => "2 HITS LEFT", 1 => "1 HIT LEFT", _ => null
            };
            if (!joinedInTower && (hits == 0 || hits == 1 && !swordDone))
            {
                if (minSet == 1 && f.KingSet == 0 && !f.First)
                    return new(Sword("CHECK SET · 1 NE / 2–3 NW"), Due: start + 6700);
                var side = minSet == 1 ? (f.First ? "LEFT" : "RIGHT") : "PARTY";
                return new Cue(Sword(side + " TOWER"), Radial(tower, sword == Fire ? 9.5f : sword == Ice ? 6.5f : 8),
                    Due: start + 6700, MarkerOnly: sword == 0) { ActionText = count };
            }
            var (next, label) = FirstTrinity(f, Radial(tower, 10));
            return new Cue(tower == null ? "STAY IN TOWER" : "STACK IN TOWER", Radial(tower, 6.5f), next, label)
                { ActionText = count };
        }

        private Cue Giga()
        {
            // Opposite each real epicenter. Ice leaves only a narrow strip inside the 8y hitbox.
            var first = hits == 0;
            var r = first ? (sword == Ice ? 7.55f : sword == Fire ? 10f : 8f) : 10f;
            var to = Radial(spots[hits], -r);
            var next = hits < 2 ? Radial(spots[hits + 1], -10) : null;
            return new(first ? Sword("1/3 GIGA") : hits == 1 ? "2/3 GIGA" : "3/3 GIGA", to, next,
                next.HasValue ? (first ? "2/3 GIGA" : "3/3 GIGA") : "", first ? start + 9000 : lastHit + 4000,
                first && sword == Ice ? .25f : .65f, first && sword == 0);
        }

        private bool Baits(Frame f) => edge == Edge.Exa && f.Melee || edge == Edge.Akh && !f.Melee;

        private (Vector2? To, string Label) FirstTrinity(Frame f, Vector2? away) =>
            f.First && Baits(f) ? (Centre, "THEN BAIT 1") : (away, "THEN OUT");

        private Cue Trinity(Frame f, long due)
        {
            var bait = Baits(f);
            var away = edge switch
            {
                Edge.Exa => Centre + back * 10,
                Edge.Akh => Radial(AkhTower(f), 10),
                _ => Radial(spots[2], -10)
            };
            if (bait && f.First == (autos == 0))
                return new(autos == 0 ? "BAIT 1 CENTER" : "BAIT 2 CENTER", Centre, autos == 0 ? away : null,
                    autos == 0 ? "THEN OUT" : "", due, .45f);
            var next = bait && autos == 0;
            return new(autos == 0 ? "TRINITY 1 OUT" : "TRINITY 2 OUT", away, next ? Centre : null, next ? "THEN BAIT 2" : "", due);
        }

        private Cue? Enrage(Frame f)
        {
            if (f.Melee) return new("BURN · SKIP TOWERS", Centre);
            if (hits >= 2) return null;
            var tower = Tower(f.First);
            if (hits == 1) return new(f.First ? "SOAK LEFT" : "SOAK RIGHT", tower, Due: lastHit + 3200);
            return new("WAIT OUTSIDE", Radial(tower, 2.5f), tower, "SOAK SECOND", start + 10700);
        }
    }

    internal sealed class Mitigation
    {
        // NAUR DSR Mitty, columns I:N and job-specific Extras (O). Vault only lists tanks.
        // https://docs.google.com/spreadsheets/d/1YJX933Fe6MeNv06QVQfRUI3oJVfCvm4OqOyLCSjcAJk/edit?gid=1960553822
        enum Column { None,M1,M2,Phys,DoublePhys,Caster,DoubleCaster }
        const uint Feint=7549,Addle=7560,Troubadour=7405,Tactician=16889,Samba=16012,Barrier=25857,Dismantle=2887;
        static (Column Seat,uint Action) Assignment(Frame f) => (f.Slot,f.Job) switch {
            (Dps.M1 or Dps.M2,20 or 22 or 30 or 34 or 39 or 41)=>(f.First?Column.M1:Column.M2,Feint),
            (Dps.M1 or Dps.M2 or Dps.R2,25 or 27 or 35 or 42)=>(f.Melee?Column.DoubleCaster:Column.Caster,Addle),
            (Dps.M1 or Dps.M2 or Dps.R1,23 or 31 or 38)=>(f.Melee?Column.DoublePhys:Column.Phys,
                f.Job==23?Troubadour:f.Job==31?Tactician:Samba),
            _=>default
        };

        // Slot and job are both required. A job extra can be due independently, even on
        // the same cast as a role action. Recasts survive phase changes, windows do not.
        readonly record struct Use(Phase Phase,Dps Slot,uint Job,uint Action,long At,long Until,uint Hit,uint Source,uint Boss);
        Use role,extra;
        long roleReady,extraReady;
        long? dive,wrath,death,wroth,alternative;
        (uint First,uint Second,uint Boss,int Tick) label;
        string text="";

        public void Event(in Signal e,Frame f)
        {
            if (e.Kind is not (Kind.Hit or Kind.Cast)) return;
            var (seat,action)=Assignment(f);
            if (seat==Column.None) return;
            uint bonus=f.Job==35?Barrier:f.Job==31?Dismantle:0;
            long t=e.T;
            uint source=e.Source;
            if (e.Kind==Kind.Hit) {
                if (e.Id==role.Hit) role=default;
                if (e.Id==extra.Hit) extra=default;
                if (source==f.Me && source!=0) {
                    // At 90 the level 88 ranged recast traits apply, but the level 98
                    // extensions to Feint and Addle do not: 90s recast, 10s debuff.
                    if (e.Id==action && t>=roleReady) { roleReady=t+90000; role=default; }
                    if (bonus!=0 && e.Id==bonus && t>=extraReady) { extraReady=t+120000; extra=default; }
                    return;
                }
            }

            // Delays are from the packet, not pull time. Close at the actual hit or
            // just before its expected snapshot. Paired actors can't move a deadline.
            void Plan(uint skill,int press,int end,uint hit,uint boss=0)
            {
                if (skill==0) return;
                ref var pending=ref (skill==action?ref role:ref extra);
                if (pending.Phase==f.Phase && pending.Hit==hit && t<pending.Until) return;
                pending=new(f.Phase,f.Slot,f.Job,skill,t+press,t+end,hit,source,boss);
            }

            switch (f.Phase,e.Kind,e.Id) {
                // Dragon's Rage starts after the blue markers. Delay the 15s party
                // buff until ~2s before stacks to reach the Quaga 12.9s later.
                case (Phase.Thordan,Kind.Cast,25550):
                    if (seat==Column.Phys) Plan(action,2800,4300,25550);
                    if (bonus==Barrier) Plan(bonus,2500,4300,25550);
                    break;
                case (Phase.Thordan,Kind.Cast,25542):
                    if (seat is Column.M1 or Column.M2 or Column.Caster)
                        Plan(action,seat==Column.M2?3500:1800,5500,25542,0x313C);
                    if (bonus==Dismantle) Plan(bonus,2500,5500,25542,0x313C);
                    break;
                case (Phase.Thordan,Kind.Cast,25552): // Sanctity gaze -> Sacred Severs
                    if (seat==Column.DoublePhys) Plan(action,1800,4900,25571);
                    break;
                case (Phase.Thordan,Kind.Hit,25533): // Ultimate End visual, then 8.4s to damage
                    if (seat is Column.M1 or Column.Caster) Plan(action,4500,7900,25534,0x313C);
                    break;
                case (Phase.Nidhogg,Kind.Hit,26376): // Final Chorus visual, 2.3s to damage
                    if (seat==Column.Phys) Plan(action,0,2000,26377);
                    if (bonus==Barrier) Plan(bonus,0,2000,26377);
                    break;
                case (Phase.Nidhogg,_,26381):
                    dive=t+(e.Kind==Kind.Cast?5000:0);
                    break;
                case (Phase.Nidhogg,Kind.Cast,26386 or 26387):
                    // Both Gnash/Lash orders can occur at either stack. Identify
                    // the stack by its offset from Dive from Grace, not cast count.
                    if (t-dive is >=0 and <6000 && seat==Column.DoublePhys) Plan(action,3500,7100,26388);
                    if (t-dive is >=19000 and <28000) {
                        if (seat is Column.M2 or Column.DoubleCaster) Plan(action,4000,7100,26388,0x313D);
                        if (bonus==Dismantle) Plan(bonus,4000,7100,26388,0x313D);
                    }
                    break;
                case (Phase.Nidhogg,Kind.Hit,>=26391 and <=26394): // enumerations -> Soul Tether in 7.1s
                    if (seat is Column.M1 or Column.Caster) Plan(action,3500,6500,26396,0x313D);
                    break;
                case (Phase.Eyes,Kind.Hit,26821 or 26822): // ally buffs -> Resentment in 7.2s
                    if (bonus==Barrier) Plan(bonus,3500,6600,26810);
                    break;
                case (Phase.Eyes,Kind.Hit,26814): // Hatebound -> yellow, then blue pops
                    if (seat==Column.Phys) Plan(action,4000,6500,26817);
                    break;
                case (Phase.Eyes,Kind.Cast,26819):
                    if (seat==Column.DoublePhys) Plan(action,1800,3400,26820);
                    break;
                case (Phase.Eyes,Kind.Cast,26813):
                    if (seat==Column.M1) Plan(action,2200,5500,26813);
                    break;
                case (Phase.Rewind,Kind.Cast,25316):
                    // Brightwing HMRT at ~15/20/25/30s; Pure of Heart at 35.5s.
                    if (seat is Column.DoublePhys or Column.DoubleCaster) Plan(action,17000,19800,25316,0x313B);
                    if (seat==Column.Phys) Plan(action,22500,24700,25316);
                    if (seat is Column.M2 or Column.Caster) Plan(action,28500,35000,25316,0x313B);
                    Plan(bonus,31500,35000,25316,0x313B);
                    break;
                case (Phase.Dark,_,27529):
                    wrath=t;
                    if (e.Kind==Kind.Cast && seat==Column.DoublePhys) Plan(action,5000,15000,27531);
                    break;
                case (Phase.Dark,Kind.Cast,25546): // walk to safety after proteans
                    wrath=t;
                    if (seat==Column.Phys) Plan(action,5000,10500,25306);
                    break;
                case (Phase.Dark,_,27538 or 27540 or 27543):
                    death=t;
                    break;
                case (Phase.Dark,Kind.Cast,25548): // Death of the Heavens lightning spreads
                    if (bonus==Barrier) Plan(bonus,2500,5300,25548);
                    break;
                case (Phase.Dark,Kind.Cast,25542):
                    if (t-death is >=0 and <70000) {
                        if (seat is Column.M2 or Column.Phys or Column.Caster) Plan(action,2200,5500,25542,0x3143);
                    } else if (t-wrath is >=0 and <40000 && seat is Column.M1 or Column.DoubleCaster)
                        Plan(action,1400,5500,25542,0x3143);
                    break;
                case (Phase.Dark,Kind.Cast,25543) when t-death is >=0 and <80000:
                    if (seat==Column.M1) Plan(action,2800,3700,25543,0x3143); // second Heel, late
                    break;
                case (Phase.Dragons,Kind.Cast,>=27954 and <=27957): // both Wyrmsbreaths
                    if (seat==Column.DoublePhys) Plan(action,3000,5900,27960);
                    break;
                case (Phase.Dragons,_,27973):
                    wroth=t;
                    break;
                case (Phase.Dragons,Kind.Cast,27974): // Wroth Flames: Akh Morn on Nidhogg
                    wroth=t;
                    if (seat is Column.M2 or Column.Caster or Column.Phys)
                        Plan(action,seat==Column.Phys?3000:4200,7500,27974,0x3144);
                    Plan(bonus,5500,7500,27974,0x3144);
                    break;
                case (Phase.Dragons,Kind.Cast,27939 or 27940 or 27942 or 27943) when t-wroth is >=35000 and <60000:
                    // The sheet allows the second caster either here or WB2; use the
                    // explicitly targeted Hraesvelgr window alongside M1 on Wings 2.
                    if (seat is Column.M1 or Column.DoubleCaster) Plan(action,4000,7000,e.Id,0x3145);
                    break;
                case (Phase.King,Kind.Hit,29156): // second bleed, then 15.8s to Alternative End
                    alternative=t+15800;
                    if (seat==Column.Phys) Plan(action,12500,15300,29752);
                    if (bonus==Barrier) Plan(bonus,12500,15300,29752);
                    break;
                case (Phase.King,Kind.Hit,29752):
                    alternative=t;
                    break;
                // Time from Alternative End identifies the set even after a lost cast.
                // Without that clock, use only a set confirmed by King.
                // The *actual* 6s/8s cast anchors the press. Late 10s actions cover
                // successive hits; Giga's three snapshots are ~9/13/17s from start.
                case (Phase.King,Kind.Cast,28051):
                    switch (t-alternative) {
                        case >=28000 and <41000:
                        case null when f.KingSet==1:
                            if (seat is Column.M1 or Column.Caster || seat==Column.DoublePhys && f.Scholar==true)
                                Plan(action,4500,5700,28051,0x3148);
                            break;
                        case >=107000 and <120000:
                        case null when f.KingSet==2:
                            if (seat==Column.Phys) Plan(action,3500,5700,28051);
                            break;
                        case >=187000 and <200000:
                        case null when f.KingSet==3:
                            if (seat is Column.M2 or Column.DoubleCaster) Plan(action,4600,5700,28051,0x3148);
                            if (bonus==Dismantle) Plan(bonus,4600,5700,28051,0x3148);
                            break;
                    }
                    break;
                case (Phase.King,Kind.Cast,28057):
                    switch (t-alternative) {
                        case >=53000 and <66000:
                        case null when f.KingSet==1:
                            if (seat is Column.M2 or Column.DoubleCaster) Plan(action,6400,7800,28057,0x3148);
                            if (seat==Column.DoublePhys && f.Scholar==false) Plan(action,3500,7800,28057);
                            if (bonus==Dismantle) Plan(bonus,6400,7800,28057,0x3148);
                            break;
                        case >=132000 and <146000:
                        case null when f.KingSet==2:
                            if (seat is Column.M1 or Column.Caster) Plan(action,6400,7800,28057,0x3148);
                            if (seat==Column.DoublePhys) Plan(action,3500,7800,28057);
                            if (bonus==Barrier) Plan(bonus,7000,8100,28058);
                            break;
                    }
                    break;
            }
        }

        static bool Visible(Frame f,in Use u,long ready,out long at)
        {
            at=Math.Max(ready,u.At);
            if (u.Action==0 || u.Phase!=f.Phase || u.Job!=f.Job || u.Slot!=f.Slot ||
                f.T>=u.Until || at>=u.Until || at-f.T>8000) return false;
            if (u.Action is Troubadour or Tactician or Samba)
                return !f.Has(f.Me,1934) && !f.Has(f.Me,1951) && !f.Has(f.Me,1826);
            if (u.Action==Barrier) return !f.Has(f.Me,2707);
            uint target=u.Source;
            if (u.Boss!=0 && f.Npc(u.Boss) is Actor actor) {
                if (actor.Dead || !actor.Targetable) return false;
                target=actor.Id;
            }
            return target==0 || !f.Has(target,u.Action==Feint?1195u:u.Action==Addle?1203u:860u);
        }

        static string Name(uint action) => action switch {
            Feint=>"FEINT",Addle=>"ADDLE",Troubadour=>"TROUBADOUR",Tactician=>"TACTICIAN",
            Samba=>"SHIELD SAMBA",Barrier=>"MAGICK BARRIER",Dismantle=>"DISMANTLE",_=>""
        };

        public string? Read(Frame f)
        {
            bool main=Visible(f,role,roleReady,out long at);
            bool other=Visible(f,extra,extraReady,out long then);
            if (!main && !other) return null;
            bool first=main && (!other || at<=then);
            var use=first?role:extra;
            long left=(first?at:then)-f.T;
            int tick=left<=0?0:f.C.Countdowns?(int)((left+99)/100):-1;
            // Advertise both when the player must weave two skills together. Each
            // leaves independently on the local action effect or its own deadline.
            uint second=main && other && (Math.Abs(at-then)<=1500 || Math.Max(at,then)<=f.T)
                ?(first?extra.Action:role.Action):0;
            if (label!=(use.Action,second,use.Boss,tick)) {
                label=(use.Action,second,use.Boss,tick);
                string ability=Name(use.Action);
                if (second!=0) ability+=" + "+Name(second);
                if (use.Boss==0x3145) ability+=" HRAESVELGR";
                if (use.Boss==0x3144 && (use.Action is Feint or Addle or Dismantle || second==Dismantle)) ability+=" NIDHOGG";
                text=tick==0?$"{ability} NOW":tick<0?$"{ability} SOON":$"{ability} · {tick/10}.{tick%10}s";
            }
            return text;
        }
    }
}
