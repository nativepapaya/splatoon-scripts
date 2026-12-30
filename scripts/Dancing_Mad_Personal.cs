// SPDX-License-Identifier: AGPL-3.0-only
// Dancing Mad personal DPS guide. See README.md for strategy and source credits.
// Based on the PunishXIV/Splatoon guides by NightmareXIV, Garume, Poneglyph and mirage.
// Derived guide, December 2026. Optional facing and live P3 boss correction; no movement or action use.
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

namespace DMU.NAUR;

public sealed class Dancing_Mad_Personal : SplatoonScript
{
    const uint Raid=1363, Inn=179;
    static bool Practice => Svc.ClientState.TerritoryType==Inn;
    uint zone;
    public override HashSet<uint> ValidTerritories { get; } = [Raid,Inn];
    public override Metadata Metadata => new(105,"Personal guides | based on NightmareXIV, Garume, Poneglyph, mirage");

    public enum Dps { M1, M2, R1, R2 }
    public enum LiveDps { Auto, M1, M2, R1, R2 }
    public enum MitigationSize { Compact, Standard, Large }
    public enum MitigationPosition { Above, Below }
    public enum TetherPlan { Front_back, Left_right }
    public enum LastBait { Follow_party, North_A, Between_last_towers, Opposite_if_Future }
    public enum UmbraBait { R1=2, R2=3 }
    public enum FloodRoute { Turn_after_first, Hold_through_second }
    public enum OrchestraPlan { Tank_invulnerability, Shared_Holy }
    public enum PreviewColor { Pink, Gold, White }
    // Live fields stay at the root of each existing Splatoon profile.
    // Defaults must not depend on the territory where the file was loaded.
    public sealed class Config : Settings
    {
        public Settings AnoMech=new();
        public LiveDps LiveSlot=LiveDps.Auto;
        public bool AutoHeroTarget=true;
        public bool Mitigation=true, MitigationSound, Manaward=true;
        public MitigationSize MitigationTextSize=MitigationSize.Standard;
        public MitigationPosition MitigationAnchor=MitigationPosition.Above;
        public int MitigationGap=32;
        public Config() => WaveCannon=Trines=Bowels=P5Stacks=P5Orchestra=true;
    }

    public class Settings
    {
        public bool AutoPracticeSlot=true;
        public Dps Slot=Dps.R2; // Saved manual practice choice, including pre-v32 profiles.
        public TetherPlan Graven3=TetherPlan.Front_back;
        public bool Graven1=true, Graven2=true;
        public bool ArrowDrops=true, StatueFacing=true, WaveCannon, Towers=true, Holes=true;
        public bool P1Distance=true; // Preserve the saved distance preference across all phases.
        public bool Trines, Bowels, LimitCut=true, GiantAttacks=true, Stompies=true;
        public UmbraBait SmashBait=UmbraBait.R1;
        public bool WindFacing=true, TetherSource=true;
        public bool KefkaSays=true, ShriekFacing=true, BombBanner=true;
        public bool AutoFaceStatue=true, AutoFaceWind=true, AutoFaceShriek=true;
        public bool P5Stacks, P5Orchestra;
        public bool P5Flood=true, P5Towers=true, P5Exaflares=true, P5Forsaken=true;
        public bool Previews=true, Countdowns=true;
        public bool ArrivalHold=true, FacingFeedback=true, LogChanges=true;
        public PreviewColor FollowUp=PreviewColor.Pink;
        public LastBait AfterT8=LastBait.Between_last_towers;
        public FloodRoute FloodPlan=FloodRoute.Hold_through_second;
        public OrchestraPlan OrchestraFinish=OrchestraPlan.Tank_invulnerability;
    }
    Config Saved => Controller.GetConfig<Config>();
    Settings C => Practice?Saved.AnoMech:Saved;
    public override void OnSettingsDraw()
    {
        if (zone!=Svc.ClientState.TerritoryType) OnReset();
        var live=Saved;
        var s=Practice?live.AnoMech:live;
        ImGui.TextUnformatted(Practice?"AnoMech settings · separate from live":"Live settings · separate from AnoMech");
        if (Practice) {
            bool automatic=s.AutoPracticeSlot;
            var old=s.Slot;
            ImGui.Checkbox("Auto-detect AnoMech DPS slot",ref s.AutoPracticeSlot);
            if (!s.AutoPracticeSlot) ImGuiEx.EnumCombo("AnoMech DPS slot",ref s.Slot);
            if ((automatic!=s.AutoPracticeSlot || old!=s.Slot) && !betweenPulls) OnReset();
            DrawPracticePosition(s);
        }
        else {
            ImGuiEx.EnumCombo("DPS position",ref live.LiveSlot);
            ImGui.TextUnformatted("Auto · follow /splatoon p");
            ImGui.Checkbox("Ikuya Mitty · personal mitigation",ref live.Mitigation);
            if (live.Mitigation) {
                ImGui.Checkbox("BLM · Manaward before the second crystal",ref live.Manaward);
                ImGuiEx.EnumCombo("Mitigation position",ref live.MitigationAnchor);
                ImGui.SliderInt("Gap from character",ref live.MitigationGap,0,120);
                ImGuiEx.EnumCombo("Mitigation text size",ref live.MitigationTextSize);
                ImGui.Checkbox("Play a sound at NOW",ref live.MitigationSound);
            }
            DrawLivePosition(live.LiveSlot);
            ImGui.Checkbox("P1 Graven 1 · statue, Fire/Ice, Confetti + Ice/Thunder",ref s.Graven1);
            ImGui.Checkbox("P1 Wave Cannon · lineup and tower guidance",ref s.WaveCannon);
            ImGui.TextUnformatted("Use only for west to east: H2 H1 T2 T1 M1 M2 R1 R2.");
            ImGui.TextUnformatted(s.WaveCannon ? "Laser hit: stay out. Soakers hold through Explosion, even at a shared Confetti spot." :
                "Off: handle lasers and towers manually. Confetti uses the Graven 1 setting.");
            ImGui.Checkbox("P1 Graven 2 · quad stacks A then C, rocks, cleaves + soaks",ref s.Graven2);
            if (s.Graven2) ImGui.TextUnformatted("Rocks: M1/R1 clockwise, M2/R2 counterclockwise from the stack.");
        }
        ImGui.Checkbox("P1 Merry-Go-Round + Graven 3",ref s.ArrowDrops);
        if (s.ArrowDrops) {
            ImGui.TextUnformatted("Clockwise drops, DPS SE, fixed tethers, DPS stack NW.");
            ImGui.Checkbox("P1 statue gaze · blue facing arrow",ref s.StatueFacing);
            ImGui.Checkbox("P1 statue gaze · automatic facing",ref s.AutoFaceStatue);
        }
        if (s.ArrowDrops && Practice)
            ImGui.TextUnformatted("AnoMech: Diamond Waymarks. R2 holds outside D for both tethers.");
        if (s.ArrowDrops && !Practice) {
            ImGuiEx.EnumCombo("P1 fixed tether spots",ref s.Graven3);
            ImGui.TextUnformatted("R2 front/back = outside D (AnoMech). Left/right = just south of D.");
        }
        ImGui.Checkbox("P2 Kroxy-Rinon 341 melee flex", ref s.Towers);
        if (!Practice) {
            ImGuiEx.EnumCombo("After tower 8",ref s.AfterT8);
            ImGui.Checkbox("P2 Trines + Wings · party clockwise from north",ref s.Trines);
            if (s.Trines) ImGui.TextUnformatted("Wait near mid. Move after the first explosions, not the wing.");
            ImGui.Checkbox("P3 opening, boss splits and Bowels · tank LB3",ref s.Bowels);
            ImGui.Checkbox("P3 · correct wrong boss target (Hero debuff)",ref live.AutoHeroTarget);
            if (live.AutoHeroTarget) ImGui.TextUnformatted("Epic: Chaos · Fated: Exdeath. Cannot redirect a spell already sent.");
        }
        ImGui.Checkbox("P3 Umbra Smash, Vacuum Wave and Limit Cut",ref s.LimitCut);
        if (s.LimitCut) {
            ImGuiEx.EnumCombo("Umbra Smash bait",ref s.SmashBait);
            ImGui.Checkbox("P3 Vacuum Wave · blue facing arrow",ref s.WindFacing);
            ImGui.Checkbox("P3 Vacuum Wave · automatic facing",ref s.AutoFaceWind);
        }
        ImGui.Checkbox("P3 Old BH single tether DSA",ref s.Holes);
        if (s.Holes) {
            ImGui.TextUnformatted("Pink = upcoming. Yellow = assigned to you. Bright green = attached to you.");
            ImGui.TextUnformatted("Wait for GRAB + direction. Cross the pulsing GRAB HERE ring before TAKE BY.");
            ImGui.TextUnformatted("On green, follow the arrow. HOLD means your position is correct.");
            ImGui.TextUnformatted("Only your line gets prompts. A MID ring without an arrow is a reference, not a clear walk.");
            ImGui.Checkbox("P3 highlight tether and grab point · pink next, yellow pickup, green held",ref s.TetherSource);
        }
        ImGui.Checkbox("P3 hands, Edict, Despair and Implosion",ref s.GiantAttacks);
        ImGui.Checkbox("P3 role Stompies · DPS south, G1 west / G2 east",ref s.Stompies);
        void FacingStatus(bool shriek)
        {
            if (Svc.Condition[ConditionFlag.DutyRecorderPlayback])
                ImGui.TextUnformatted("Visual only · Duty Recorder playback.");
            else if (!GameAutoFaceEnabled)
                ImGui.TextUnformatted("Visual only · check ‘Automatically face target when using action’ in FFXIV (off or unreadable).");
            else if (Practice && !practiceMatched)
                ImGui.TextUnformatted("Visual only · match your solo slot with the seven standard AnoMech bots.");
            else
                ImGui.TextUnformatted(shriek ?
                    "Turns in the final 1.5s only with confirmed eyes and a safe heading." :
                    "Automatic facing: final 1.5s only.");
            ImGui.TextUnformatted("Hiding LOOK does not disable turns.");
        }
        ImGui.Checkbox("P4 Kefka Says · NAUR gazes mid",ref s.KefkaSays);
        if (s.KefkaSays) {
            ImGui.TextUnformatted(Practice ? "AnoMech: Kefka Says, gazes: supports N / DPS S." :
                "DPS stack south, spread east. Only gaze holders go inside.");
            ImGui.Checkbox("P4 Acceleration Bomb · above character",ref s.BombBanner);
            ImGui.Checkbox("P4 both Shrieks · blue facing arrow",ref s.ShriekFacing);
            ImGui.Checkbox("P4 both Shrieks · automatic facing",ref s.AutoFaceShriek);
            if (s.AutoFaceShriek) FacingStatus(true);
        }
        if (!Practice) {
            ImGui.Checkbox("P5 Fell Forces · DPS stack at 3",ref s.P5Stacks);
            ImGui.Checkbox("P5 Maddening Orchestra · healers south",ref s.P5Orchestra);
            if (s.P5Orchestra) {
                ImGuiEx.EnumCombo("After second Holy",ref s.OrchestraFinish);
                ImGui.TextUnformatted(s.OrchestraFinish==OrchestraPlan.Shared_Holy ?
                    "Share Holy south, outside Flare." : "Kefkabin: regroup south, clear of both tanks.");
            }
        }
        ImGui.Checkbox("P5 Chaotic Flood",ref s.P5Flood);
        if (!Practice && s.P5Flood) {
            ImGuiEx.EnumCombo("First Flood turn",ref s.FloodPlan);
            ImGui.TextUnformatted(s.FloodPlan==FloodRoute.Hold_through_second ?
                "Two turns: stay for waves 1 and 2. Turn after 2 and 3." :
                "Three turns: move after each of the first three waves.");
        }
        ImGui.Checkbox("P5 Celestriad · clockwise + Catastrophic Choice",ref s.P5Towers);
        ImGui.Checkbox("P5 Stray Apocalypse + Entropy",ref s.P5Exaflares);
        ImGui.Checkbox("P5 static Forsaken · C → 4 → 1 → 2 → 3",ref s.P5Forsaken);
        if (Practice) {
            ImGui.TextUnformatted("AnoMech: Rotate, Standard, Spread. Hold for the first two Flood hits.");
            ImGui.TextUnformatted("Forsaken Null: fixed replay, no bot AI or damage. Practice your route, not the party stack.");
        }
        ImGui.Checkbox("Distance left to the destination (yalms)",ref s.P1Distance);
        ImGui.Checkbox("Preview next spot and P3 tether (no arrow)",ref s.Previews);
        if (s.Previews) ImGuiEx.EnumCombo("Follow-up color (P3 tether previews stay pink)",ref s.FollowUp);
        ImGui.Checkbox("Hold instead of pointing when on your spot",ref s.ArrivalHold);
        ImGui.Checkbox("LOOK · show alignment and which way to turn",ref s.FacingFeedback);
        ImGui.Checkbox("Personal countdowns · up to 10s for handoffs, 7s for other tether pickups",ref s.Countdowns);
        ImGui.Checkbox("Log personal cue and position changes locally",ref s.LogChanges);
        ImGui.TextUnformatted("Mint = your assigned spot. HOLD = in position. Follow bends without stopping.");
        ImGui.TextUnformatted("CHECK = verify the mechanic. The guide does not check other players' spacing.");
        ImGui.TextUnformatted("Blue LOOK = turn your character. Wait for GRAB before taking a yellow tether.");
        if (!(s.KefkaSays && s.AutoFaceShriek) && (s.ArrowDrops && s.AutoFaceStatue || s.LimitCut && s.AutoFaceWind))
            FacingStatus(false);
        if (s.FacingFeedback) ImGui.TextUnformatted("Green ALIGNED = facing correctly now, not a confirmed hit. Amber = turn your character.");
    }

    const uint Mint=0xFFE1FF5A, Ink=0xFF211208, Amber=0xFF45CCFF, Sky=0xFFFFB858, Pink=0xFFD85BFF, Green=0xFF79EF6C;
    const uint TetherPink=0xFFF48AFF, TetherGold=0xFF38F5FF, TetherGreen=0xFF36FF22;
    const float MarkerRadius=.55f;
    const float AimCos=.70710678f; // 45° around the indicated bearing, narrower for paired inverted eyes.
    public override void OnSetup()
    {
        Controller.RegisterElement("TetherOutline",new Element(2) {
            Enabled=false, radius=0, thicc=22, color=Ink, tether=false
        });
        Controller.RegisterElement("TetherPreview",new Element(2) {
            Enabled=false, radius=0, thicc=11, color=TetherPink, tether=false
        });
        Controller.RegisterElement("TetherHighlight",new Element(2) {
            Enabled=false, radius=0, thicc=14, color=TetherGold, tether=false
        });
        DrawSetup("TetherGrabOutline",Ink,14,false);
        DrawSetup("TetherGrab",TetherGold,8,false);
        DrawSetup("AfterOutline",Ink,13,false);
        DrawSetup("After",Pink,7,false);
        DrawSetup("Outline",Ink,11,true);
        DrawSetup("Move",Mint,6,true);
        DrawSetup("Message",Amber,0,false);
        // A short chevron, not a second destination ring. Explicit wings
        // also work with Splatoon's legacy line renderer.
        foreach (string name in new[]{"Look","LookLeft","LookRight"})
            Controller.RegisterElement(name,new Element(2) {
                Enabled=false, radius=0, thicc=6, color=Sky, tether=false
            });
        Controller.RegisterElement("LookLabel",new Element(0) {
            Enabled=false, radius=0, thicc=0, tether=false, color=Sky,
            overlayTextColor=Sky, overlayBGColor=0xED211208, overlayVOffset=2.2f, overlayFScale=1.05f
        });
    }
    void DrawSetup(string name,uint color,float weight,bool line) =>
        Controller.RegisterElement(name, new Element(0) {
            Enabled=false, radius=weight==0?0:MarkerRadius, Filled=false, thicc=weight, color=color,
            tether=line, LineEndA=name=="Move"?LineEnd.Arrow:default, overlayBGColor=0xED211208,
            overlayTextColor=line?0xFFFFFFFF:color, overlayVOffset=weight==0?1.8f:.9f,
            overlayFScale=1.1f
        });
    (uint Ring,uint Text)? normalMoveColors;
    void Show(string id,Vector2 p,string text,bool line=false,uint? textColor=null,bool strategyOnly=false)
    {
        if (!Controller.TryGetElementByName(id,out var e)) return;
        e.tether=line;
        e.LineEndA=line && id=="Move"?LineEnd.Arrow:default;
        if (id=="Move") {
            // Restore the ordinary mint/white pair or the user's own marker colors.
            if (strategyOnly) {
                normalMoveColors??=(e.color,e.overlayTextColor);
                e.color=e.overlayTextColor=Amber;
            } else if (normalMoveColors is { } normal) {
                e.color=normal.Ring;
                e.overlayTextColor=normal.Text;
                normalMoveColors=null;
            }
        }
        if (textColor is uint color) e.overlayTextColor=color;
        e.SetRefPosition(new Vector3(p.X,0,p.Y)); e.overlayText=text; e.Enabled=true;
    }
    // Draw only the physical segment, never the projected laser.
    bool ShowLink(string name,in Hole h,uint color,float width)
    {
        if (!Controller.TryGetElementByName(name,out var line) ||
            !Controller.TryGetElementByName("TetherOutline",out var border)) return false;
        line.color=color;
        line.thicc=width;
        var start=new Vector3(h.Pos.X,0,h.Pos.Y);
        var end=new Vector3(h.HolderPos.X,0,h.HolderPos.Y);
        border.SetRefPosition(start); line.SetRefPosition(start);
        border.SetOffPosition(end); line.SetOffPosition(end);
        border.Enabled=line.Enabled=true;
        return true;
    }
    void ShowContact(Vector2 p,Vector2 here,in Cue cue,long t)
    {
        if (!Inside(p) || !Controller.TryGetElementByName("TetherGrab",out var grab) ||
            !Controller.TryGetElementByName("TetherGrabOutline",out var outline)) return;
        bool now=cue.ActivePickup;
        outline.radius=grab.radius=now?.9f-.15f*MathF.Cos((t%800)*(MathF.PI/400)):.45f;
        grab.color=now?TetherGold:TetherPink;
        grab.overlayFScale=now?1.1f:.9f;
        // Lift the caption, never shift the actual point on the link.
        bool crowded=Vector2.DistanceSquared(here,p)<4 ||
            cue.To is Vector2 move && Vector2.DistanceSquared(move,p)<4 ||
            cue.Later is Vector2 finish && Vector2.DistanceSquared(finish,p)<4;
        if (!crowded && cue.Route is { } route)
            for (int i=1;i<route.Count && !crowded;i++)
                crowded=Vector2.DistanceSquared(route[i],p)<4;
        grab.overlayVOffset=crowded?3.6f:.9f;
        Show("TetherGrabOutline",p,"");
        Show("TetherGrab",p,now?"GRAB HERE":"NEXT",textColor:grab.color);
    }
    Vector2? previewed;
    string? previewLabel;
    const string StackPreview="NOT YET · MID AFTER STACK";
    const string ThunderPreview="NOT YET · MID AFTER THUNDER";
    float? normalPreviewScale;
    // Gate first appearance only. A valid ring can stay until release,
    // which need not be the deadline on the current instruction.
    static bool PreviewInTime(in Cue cue,long t) => cue.PreviewAt<=0 || cue.PreviewAt-t>400;
    bool PreviewReady(in Cue cue,long t,Vector2 next) =>
        PreviewInTime(cue,t) || previewed==next && previewLabel==cue.After;
    bool ShowPreview(in Cue cue,long t,PreviewColor color)
    {
        if (cue.Later is not Vector2 next || !Inside(next) || !PreviewReady(cue,t,next)) return false;
        float gap=cue.To is Vector2 p?Vector2.Distance(p,next):float.PositiveInfinity;
        if (gap<1 || !Controller.TryGetElementByName("After",out var ring) ||
            !Controller.TryGetElementByName("AfterOutline",out var outline)) return false;
        var pos=new Vector3(next.X,0,next.Y);
        outline.SetRefPosition(pos);
        ring.SetRefPosition(pos);
        // Mid is not released until the stack or final Thunder actually hits.
        bool waiting=cue.After is StackPreview or ThunderPreview;
        bool tether=cue.PreviewId!=0;
        outline.radius=ring.radius=Math.Min(waiting?.4f:tether?.55f:.85f,gap-.65f);
        if (waiting || tether) {
            normalPreviewScale??=ring.overlayFScale;
            ring.overlayFScale=waiting?normalPreviewScale.Value*.8f:Math.Min(1f,normalPreviewScale.Value);
        } else if (normalPreviewScale is float scale) {
            ring.overlayFScale=scale;
            normalPreviewScale=null;
        }
        ring.overlayVOffset=gap<2?2.3f:.9f;
        ring.color=ring.overlayTextColor=tether?TetherPink:color switch {
            PreviewColor.Gold=>0xFF37E1FF, PreviewColor.White=>0xFFFFFFFF, _=>Pink
        };
        ring.overlayText=cue.After;
        outline.Enabled=ring.Enabled=true;
        previewed=next;
        previewLabel=cue.After;
        return true;
    }

    // Aim from the current player position, never from the movement marker.
    // From the west edge, looking at the northwest statue is slightly EAST
    // of north. The normal eye requires the opposite of the sight line.
    static Vector2 StatueDirection(Vector2 here,bool toward) =>
        Vector2.Normalize(toward?new Vector2(95,25)-here:here-new Vector2(105.25f,34));

    static bool GameAutoFaceEnabled =>
        Svc.GameConfig.TryGet(UiControlOption.AutoFaceTargetOnAction,out bool enabled) && enabled;
    long nextTurn;
    // Like FRU Return, allow an ongoing cast to finish while there is time.
    // Re-read the character heading: movement or the next spell can turn us back.
    unsafe void FaceBefore(long t,long due,IPlayerCharacter me,Vector2 direction,float minDot=AimCos,bool holdAfterDue=false)
    {
        long left=due-t;
        if (left>1500 || left<=0 && !holdAfterDue || replay || t<nextTurn || Practice && !practiceMatched ||
            left>650 && me.IsCasting || !float.IsFinite(me.Rotation) ||
            direction.LengthSquared() is not (>.99f and <1.01f) ||
            Vector2.Dot(Forward(me.Rotation),direction)>=MathF.Max(.995f,minDot)) return;
        var pos=me.Position;
        if (!Inside(Xz(pos)) || !float.IsFinite(pos.Y)) return;
        nextTurn=t+100;
        if (!GameAutoFaceEnabled) return;
        // A bot can vanish between the regular 250ms polls. Recheck only
        // when about to turn; never change a movement assignment here.
        if (Practice && seatAt!=t) {
            Span<uint> roster=stackalloc uint[8];
            practiceMatched=SoloSlot(me.EntityId,roster)==slot && roster[4..].SequenceEqual(seats);
            if (!practiceMatched) return;
        }
        var manager=ActionManager.Instance();
        if (manager==null) return;
        var aim=pos+new Vector3(direction.X,0,direction.Y)*10;
        manager->AutoFaceTargetPosition(&aim);
    }

    string? lastLook,lastTurn;
    string lookText="";
    bool drewLook,lastUrgent;
    Vector2 lastBearing;
    // All facing cues use a unit direction in world X,Z. Only the short
    // chevron follows the player; the movement target stays in world space.
    void ShowLook(Vector2 here,Vector2 direction,string label="LOOK",float minDot=AimCos,bool urgent=false)
    {
        if (!Inside(here)) return;
        float length=3.5f;
        if (!Inside(here+direction*length)) {
            // R1 can be almost against the north wall. Shorten the arrow
            // along its own axis; clamping the endpoint would change the aim.
            var offset=here-Centre;
            float along=Vector2.Dot(offset,direction);
            length=.95f*(MathF.Sqrt(along*along+400-offset.LengthSquared())-along);
        }
        var tip=here+length*direction;
        var wing=direction*Math.Min(1f,.45f*length);
        var across=new Vector2(-wing.Y,wing.X)*.72f;
        void Segment(string name,Vector2 tail)
        {
            if (!Controller.TryGetElementByName(name,out var line)) return;
            line.SetRefPosition(new Vector3(tip.X,0,tip.Y));
            line.SetOffPosition(new Vector3(tail.X,0,tail.Y));
            line.Enabled=true;
        }
        Segment("Look",here);
        Segment("LookLeft",tip-wing-across);
        Segment("LookRight",tip-wing+across);
        // Keep the arrow blue. The label compares the character's current
        // heading (not camera yaw) to this frame's desired bearing.
        uint color=Sky;
        string turn="";
        if (C.FacingFeedback && BasePlayer is { } pc && float.IsFinite(pc.Rotation)) {
            var facing=Forward(pc.Rotation);
            float dot=Vector2.Dot(facing,direction);
            if (dot>=minDot) {
                turn="ALIGNED"; color=Green;
            } else {
                // Within 5° of exactly backwards, both turns are nearly
                // equal. Keep the last turn, never a stale arrow or ALIGNED.
                const float fiveDegrees=.9961947f;
                float cross=facing.X*direction.Y-facing.Y*direction.X;
                if (dot<=-fiveDegrees && lastLook==label && lastTurn is "TURN LEFT" or "TURN RIGHT" &&
                    Vector2.Dot(lastBearing,direction)>=fiveDegrees)
                    turn=lastTurn;
                else turn=cross<-.0001f?"TURN LEFT":"TURN RIGHT";
                color=Amber;
            }
        }
        drewLook=true;
        lastBearing=direction;
        if (lastLook!=label || lastTurn!=turn || lastUrgent!=urgent) {
            lastLook=label; lastTurn=turn; lastUrgent=urgent;
            // Keep the turn itself stable across the warning boundary, including
            // the near-backwards tie. A spell can still turn us out of alignment.
            lookText=urgent ? turn switch {
                "ALIGNED"=>label+" · KEEP FACING",
                ""=>label+" NOW",
                _=>label+" · "+turn+" NOW"
            } : turn.Length==0?label:label+" · "+turn;
        }
        Show("LookLabel",tip,lookText,textColor:color);
    }
    static Vector2 Xz(Vector3 p) => new(p.X,p.Z);
    static string Point(Vector2? v) => v is Vector2 p ? FormattableString.Invariant($"({p.X:F1},{p.Y:F1})") : "-";
    // Compare the decision the player saw, not timer ticks, distance or
    // the solver's pre-arrival text. Tele reuses its path list in place.
    readonly record struct Shown(string? Text,Vector2? To,bool Arrow,bool Amber,Vector2? Next,string? After,
        string? Clock,long Due,uint Gold,uint Green,uint Pink,Vector2? Contact,string? Notice,bool Sprint,string? Look);
    Shown logged;
    readonly List<Vector2> loggedTurns=new();
    bool SameTurns(Walk? route)
    {
        if (route is not Walk walk) return loggedTurns.Count==0;
        if (loggedTurns.Count!=walk.Count-1) return false;
        for (int i=0;i<loggedTurns.Count;i++)
            if (walk[walk.Count-1-i]!=loggedTurns[i]) return false;
        return true;
    }
    Vector2? holding;
    enum DisplayStep { Message, Move, Hold }
    DisplayStep lastStep;
    string? lastLabel,lastClock;
    string instruction="", display="";
    int lastTick,lastYards,pendingYards;
    long pendingSince;
    Vector2? lastDestination,lastLeg;

    // Destination first, nearest turn last. A handoff can bend on either
    // side of the crossing; store the vertices inline rather than allocating
    // a list on every frame or exposing a mutable path to the renderer.
    internal readonly record struct Walk
    {
        readonly IReadOnlyList<Vector2>? path;
        readonly Vector2 destination;
        readonly Vector2? bend,crossing,exit;
        internal Walk(IReadOnlyList<Vector2> path) => this.path=path;
        internal Walk(Vector2 destination,Vector2? bend,Vector2? crossing=null,Vector2? exit=null) =>
            (this.destination,this.bend,this.crossing,this.exit)=(destination,bend,crossing,exit);
        internal int Count => path?.Count??(1+(exit.HasValue?1:0)+(crossing.HasValue?1:0)+(bend.HasValue?1:0));
        internal Vector2 this[int i] {
            get {
                if (path!=null) return path[i];
                if (i==0) return destination;
                if (exit is Vector2 e && --i==0) return e;
                if (crossing is Vector2 c && --i==0) return c;
                return bend!.Value;
            }
        }
    }

    // Measure the same continuous walk we draw. Only one segment gets a tip.
    readonly List<(Element Border,Element Line)> routeLines=new();
    int DrawRoute(Vector2 here,in Walk route,bool measure,bool warned)
    {
        float distance=0;
        var from=new Vector3(here.X,0,here.Y);
        for (int i=0;i<route.Count;i++) {
            if (i==routeLines.Count) {
                var border=new Element(2) { radius=0,thicc=11,color=Ink };
                var stroke=new Element(2) { radius=0,thicc=6,color=Mint };
                Controller.RegisterElement($"RouteOutline{i}",border);
                Controller.RegisterElement($"Route{i}",stroke);
                routeLines.Add((border,stroke));
            }
            var (outline,line)=routeLines[i];
            outline.thicc=i==0?14:6;
            line.thicc=i==0?8:3;
            line.color=warned?Amber:Mint;
            var end=route[route.Count-1-i];
            var to=new Vector3(end.X,0,end.Y);
            outline.SetRefPosition(to); line.SetRefPosition(to);
            outline.SetOffPosition(from); line.SetOffPosition(from);
            line.LineEndA=i==0?LineEnd.Arrow:default;
            outline.Enabled=line.Enabled=true;
            if (measure) distance+=Vector3.Distance(from,to);
            from=to;
        }
        return (int)MathF.Ceiling(distance);
    }

    // A destination can carry a future hold (e.g. through a shape). Never
    // tell the player to stop while the movement arrow is still active.
    static string Instruction(string text,DisplayStep step)
    {
        if (step==DisplayStep.Message) return text;
        if (step==DisplayStep.Hold) {
            if (text.Contains("HOLD",StringComparison.Ordinal)) return text;
            return text.Contains(" · hold",StringComparison.Ordinal)
                ? text.Replace(" · hold"," · HOLD",StringComparison.Ordinal) : "HOLD · "+text;
        }
        if (text.StartsWith("HOLD ",StringComparison.Ordinal)) return string.Concat("MOVE",text.AsSpan(4));
        return text.Replace(" · HOLD"," · then hold",StringComparison.OrdinalIgnoreCase);
    }

    // Coalesce adjacent readings only on the same walk. Never defer a
    // fast turn, new route, larger change or last correction before a hit.
    int SteadyDistance(in Cue cue,long t,int yards)
    {
        var leg=cue.Route is { } walk?walk[^1]:cue.To;
        if (!cue.Rapid && yards>0 && lastYards>0 && cue.To==lastDestination && leg==lastLeg &&
            lastLabel==cue.Text && lastClock==cue.Clock && Math.Abs(lastYards-yards)==1 && (cue.Due==0 || cue.Due-t>400)) {
            if (pendingYards!=yards) { pendingYards=yards; pendingSince=t; }
            if (t-pendingSince<200) return lastYards;
        }
        pendingYards=0;
        lastDestination=cue.To;
        lastLeg=leg;
        return yards;
    }
    string Label(in Cue cue,bool arrived,long t,Settings config,out string? clock,int yards=0)
    {
        string text=arrived?cue.OnSpot??cue.Text:cue.Text;
        var step=cue.To==null?DisplayStep.Message:!arrived?DisplayStep.Move:
            config.ArrivalHold && cue.OnSpot==null?DisplayStep.Hold:DisplayStep.Message;
        long left=cue.Due-t;
        // Only share a clock for the same event. Different deadlines
        // (e.g. STOP IN vs bomb expiry) can round to the same tenth.
        bool timedAbove=prompt!=PersonalPrompt.None && cue.Due==promptDue;
        int tick=config.Countdowns && !timedAbove && cue.Due>0 && left is >0 and <=10000?(int)((left+99)/100):0;
        clock=tick==0?null:cue.Clock;
        if (lastLabel!=text || lastStep!=step || lastClock!=cue.Clock) {
            instruction=Instruction(text,step);
            lastLabel=text; lastStep=step; lastClock=cue.Clock;
        } else if (lastTick==tick && lastYards==yards) return display;
        lastTick=tick; lastYards=yards;
        string caption=yards>0?$"{instruction} · {yards}y":instruction;
        return display=tick==0?caption:cue.Clock==null?$"{caption} · {tick/10}.{tick%10}s":
            $"{caption} · {cue.Clock} {tick/10}.{tick%10}s";
    }
    // The banner and ground marker must agree through small drifts at
    // the edge of a hold. A required exit always overrides that tolerance.
    bool Arrived(in Cue cue,Vector2 here,Vector2 goal)
    {
        float radius=cue.Arrival+(holding==goal?.15f:0);
        return !cue.StrategyOnly && !cue.KeepMoving && Vector2.DistanceSquared(here,goal)<=radius*radius;
    }

    void Render(Cue? cue,Vector2 here,long t,Hole? assignedLink=null)
    {
        string? label=null,clock=null;
        bool arrow=false;
        Vector2? contactPoint=null;
        // The line answers "which one?", independently of "can I grab it?".
        uint gold=0,green=0,preview=0;
        if (assignedLink is Hole link) {
            if (bh.Incoming) {
                if (C.Previews && cue is Cue wait && bh.WaitingOnLaser(wait) &&
                    ShowLink("TetherPreview",link,TetherPink,11)) preview=link.Id;
            } else if (link.Holder==playerId) {
                // Ownership comes from the physical link, not proximity to
                // its tip or whether the movement cue currently says HOLD.
                if (ShowLink("TetherHighlight",link,TetherGreen,16)) green=link.Id;
            } else if (ShowLink("TetherHighlight",link,TetherGold,14)) gold=link.Id;
        }
        if (cue?.To is Vector2 bad && !Inside(bad)) cue=new Cue("CHECK POSITION");
        if (cue?.To==null) lastDestination=null;
        if (cue is Cue c) {
            var config=C;
            // A turn belongs on the preview only if its ring actually drew.
            if (c.StrategyOnly || !config.Previews || !ShowPreview(c,t,config.FollowUp)) {
                previewed=null;
                if (c.Later!=null) c=c with { Later=null,After="" };
            } else if (c.WithPreview is string shorter) c=c with { Text=shorter };
            // Keep the position ring and log without repeating the banner at our feet.
            bool overhead=prompt is PersonalPrompt.BombNow or PersonalPrompt.Blizzard && c.Text==promptKey.Action;
            if (c.To is Vector2 p) {
                bool arrived=Arrived(c,here,p);
                holding=arrived?p:null;
                // Keeping the tether visible doesn't make us off-position.
                // At a warned target retain the amber label, not a flickering
                // zero-length tether or a rounded-up 1y correction.
                bool point=!c.MarkerOnly && (c.StrategyOnly?Vector2.DistanceSquared(here,p)>.05f*.05f:!arrived || !config.ArrivalHold);
                arrow=point;
                bool measure=config.P1Distance && !arrived && point;
                int yards;
                if (point && c.Route is { } route) {
                    yards=DrawRoute(here,route,measure,c.StrategyOnly);
                    point=false;
                } else yards=measure?(int)MathF.Ceiling(Vector2.Distance(here,p)):0;
                yards=SteadyDistance(c,t,yards);
                Show("Outline",p,"",point);
                Show("Move",p,overhead && !point?"":Label(c,arrived,t,config,out clock,yards),point,strategyOnly:c.StrategyOnly);
                label=overhead && !point?c.Text:instruction;
            } else {
                holding=null;
                if (!overhead && c.Text.Length!=0) {
                    Show("Message",here,Label(c,false,t,config,out clock));
                    label=instruction;
                } else if (overhead) label=c.Text;
                else if (c.Later!=null) label=c.After;
            }
            if (gold!=0) {
                if (c.ActivePickup && c.HighlightId==gold) contactPoint=c.Crossing;
                else if (config.Previews && c.PreviewId==gold) contactPoint=c.PreviewCrossing;
                if (contactPoint is Vector2 point) ShowContact(point,here,c,t);
            }
            if (c.Look is Vector2 direction) ShowLook(here,direction,minDot:c.LookCos);
            cue=c;
        } else holding=previewed=null;
        if (C.LogChanges) {
            var notice=prompt==PersonalPrompt.None?null:promptKey.Action;
            var shown=new Shown(label,cue?.To,arrow,cue?.StrategyOnly==true,cue?.Later,cue?.Later==null?null:cue.Value.After,
                clock,cue?.Due??0,gold,green,preview,contactPoint,notice,notice!=null && promptKey.Sprint,drewLook?lookText:null);
            var route=arrow?cue?.Route:null;
            if (logged==shown && SameTurns(route)) return;
            logged=shown;
            loggedTurns.Clear();
            string trace=fifth!=null?$"P5 cast={fifth.Opener} elapsed={t-fifth.Start}":fourth!=null?fourth.Trace:
                stomps?.Active(t)==true?stomps.Trace:giant?.Active(t)==true?$"volley={bh.Shot} {giant.Trace}":
                dashes?.Active(t)==true?dashes.Trace:elements?.Active(t)==true?elements.Trace:
                trine?.Active(t)==true?trine.Trace:forsaken.Active(t)?forsaken.Trace:bh.Active(t)?$"volley={bh.Shot} assignment={bh.Seat}":
                tele.Active(t)?tele.Trace:gravity?.Active(t)==true?gravity.Trace:firstTrap?.Active(t)==true?firstTrap.Trace:
                opening?.Active(t)==true?opening.Trace:wave.Start>=0&&!wave.Done?$"lasers={wave.Targets.Count} towers={wave.Towers.Count}":"";
            trace+=$" arrow={arrow} amber={shown.Amber} due={shown.Due}";
            if (shown.Clock!=null) trace+=$" clock=[{shown.Clock}]";
            if (shown.After!=null) trace+=$" after=[{shown.After}]";
            if (notice!=null || gold!=0 || green!=0 || preview!=0 || cue?.TetherSource!=null)
                trace+=$" prompt=[{(notice==null?"-":promptText)}] gold={gold:X} preview={preview:X} green={green:X}";
            if (contactPoint!=null) trace+=$" contact={Point(contactPoint)}";
            if (shown.Look!=null) trace+=$" look=[{shown.Look}]";
            if (route is Walk walk)
                for (int i=walk.Count-1;i>0;i--) {
                    loggedTurns.Add(walk[i]);
                    trace+=$" via={Point(walk[i])}";
                }
            if (bh.Active(t) && bh.Shot is >=3 and <=10)
                foreach (var h in bh.Arena)
                    if (h.Holder!=0) trace+=$" link={Point(h.Pos)}>{Point(h.HolderPos)}";
            PluginLog.Information($"[DMU {(Practice?"practice":"live")}] {t} {SlotLabel} {label??"cue ended"} here={Point(here)} to={Point(shown.To)} next={Point(shown.Next)} {trace}");
        }
    }

    Opening? opening;
    FirstTrap? firstTrap;
    Gravity? gravity;
    Trine? trine;
    KefkaSays? fourth;
    UltimaKefka? fifth;
    uint pendingStatue;
    long linkedAt;
    void ClearEarly()
    {
        opening=null; firstTrap=null; gravity=null; trine=null;
        pendingStatue=0;
    }
    Drops drops=new();
    Tele tele=new();
    Wave wave=new();
    // Double-trouble passes long before the next stack. Remember the
    // actual recipient across the gap, not just a status at stack time.
    Confetti transfer;
    int transferRound;
    long passAt;
    Forsaken forsaken=new();
    BlackHoles bh=new();
    Battle? battle;
    Elements? elements;
    Dashes? dashes;
    BlackHoleThunder? cutThunder;
    Vector2? cutStage;
    bool cutCast;
    Giant? giant;
    Stomps? stomps;
    float? lastKefka;
    long lastCharge=-1,firstThunder=-1,raisedAt=-1;
    bool betweenPulls,down,graven3,ignoreOldCarrier;
    // Unlike an assignment, this is evidence of an empty status slot.
    // Splatoon calls OnReset before OnCombatStart, even for a new drill.
    uint windClearedFor;
    // These mechanics can start from statuses alone. A wipe, death or seek
    // can leave the previous pull's statuses in the object table for a frame.
    [Flags] enum Residue { Arrows=1, Wind=2, Crust=4, Shapes=8, All=15 }
    Residue stale;

    void ClearThird(bool keepExit=false)
    {
        if (!keepExit) battle=null;
        bh=new();
        giant=null; lastKefka=null;
        elements=null; dashes=null; stomps=null;
        EndCut();
        raisedAt=-1;
    }
    void EndCut()
    {
        cutThunder=null; cutStage=null; cutCast=false;
        lastCharge=firstThunder=-1;
    }
    // Transitions retire the wave, not the pull's roster or status evidence.
    // A fresh reset instead needs a wave that can still accept assignments.
    void FinishGraven(Tele? final=null)
    {
        ClearEarly();
        wave.Done=true; drops=new(); tele=final??new();
    }
    void ClearForLatePhase(bool keepExit=false)
    {
        FinishGraven();
        forsaken.Finished=true;
        ClearThird(keepExit);
    }
    uint playerId;
    int slot=-1;
    string SlotLabel => slot<0?"?":((Dps)slot).ToString();
    long last=-1,wall,seatAt,arenaAt;
    bool replay,practiceMatched;
    float lastSpeed;
    uint[] seats=[];
    // Splatoon discovers PriorityData fields to open its editor on zone
    // entry. Use the same role rows for towers, Forsaken and diagnostics.
    // Resolve rows individually: a known partner survives an unrelated gap.
    sealed class DpsPriority : PriorityData
    {
        readonly PriorityList order=new() {
            IsRole=true, List=[new(){Role=RolePosition.M1},new(){Role=RolePosition.M2},
                new(){Role=RolePosition.R1},new(){Role=RolePosition.R2}]
        };
        internal DpsPriority() => PriorityLists.Add(order);
        public override int GetNumPlayers() => order.List.Count;
        internal uint Id(int index)
        {
            var row=order.List[index];
            return row.ResolveByRole(row.Role)?.IGameObject?.EntityId??0;
        }
    }
    readonly DpsPriority priority=new();
    bool livePull,rosterLocked;
    void ResolveRoster(Span<uint> result)
    {
        Span<uint> ids=stackalloc uint[4];
        for (int i=0;i<4;i++) ids[i]=priority.Id(i);
        ResolveParty(ids,result);
    }
    void ResolveParty(ReadOnlySpan<uint> ids,Span<uint> result)
    {
        result.Clear();
        foreach (var pc in Controller.GetPartyMembers()) {
            if (pc.EntityId is 0 or 0xE0000000 || pc.GetRole()!=CombatRole.DPS) continue;
            for (int i=0;i<4;i++) if (ids[i]==pc.EntityId) result[i]=ids[i];
        }
    }
    static int AppliedSlot(ReadOnlySpan<uint> roster,uint me,out int problem)
    {
        for (problem=0;problem<4;problem++)
            if (roster[problem]==0 || roster[..problem].Contains(roster[problem])) return -1;
        return roster.IndexOf(me);
    }
    // A personal clock needs one unique DPS row. Only shared assignments
    // need a confirmed pair or the full Wave lineup.
    static int SelectedSlot(LiveDps choice,ReadOnlySpan<uint> rows,uint me)
    {
        if (choice!=LiveDps.Auto) return choice is >=LiveDps.M1 and <=LiveDps.R2 ? (int)choice-1 : -1;
        int own=rows.IndexOf(me);
        return me!=0 && own==rows.LastIndexOf(me) ? own : -1;
    }
    // Lock our position and the Wave lineup. A manual position doesn't
    // move anyone in the list, even if our row disagrees.
    void LockLivePosition()
    {
        if (BasePlayer is not { } me || me.EntityId is 0 or 0xE0000000 ||
            me.GetRole()!=CombatRole.DPS) return;
        playerId=me.EntityId;
        if (seats.Length==0) seats=new uint[4];
        ResolveRoster(seats);
        int actual=AppliedSlot(seats,playerId,out _);
        slot=SelectedSlot(Saved.LiveSlot,seats,playerId);
        rosterLocked=slot>=0 && slot==actual;
    }
    void RefreshRoster()
    {
        if (priority.Id(slot)!=playerId || priority.Id(slot^2)==0) return;
        Span<uint> rows=stackalloc uint[4];
        ResolveRoster(rows);
        AcceptRoster(rows);
    }
    void AcceptRoster(ReadOnlySpan<uint> rows)
    {
        // An unrelated gap needn't hide a unique pair. Once we have one,
        // only a complete list with the same partner can improve it.
        uint partner=PartnerId(slot,playerId,seats);
        bool complete=AppliedSlot(rows,playerId,out _)==slot;
        if (partner!=0 && rows[slot^2]!=partner) return;
        if (!complete && (partner!=0 || PartnerId(slot,playerId,rows)==0)) return;
        rows.CopyTo(seats);
        rosterLocked=complete;
    }
    uint OpeningPartner()
    {
        // Accept a corrected pair during P1, never a change to our own
        // locked position. Don't infer assignments from where people stood.
        if (rosterLocked) {
            Span<uint> rows=stackalloc uint[4];
            ResolveRoster(rows);
            if (AppliedSlot(rows,playerId,out _)==slot) return rows[slot^2];
        } else if (PartnerId(slot,playerId,seats)==0) RefreshRoster();
        return PartnerId(slot,playerId,seats);
    }
    void DrawLivePosition(LiveDps choice)
    {
        if (BasePlayer is not { } me || me.GetRole()!=CombatRole.DPS) {
            ImGui.TextUnformatted("Join a party as DPS to verify /splatoon p.");
            return;
        }
        // Between pulls use a fresh preview, never the previous pull's
        // snapshot. Opening settings must not arm an encounter.
        if (livePull && slot<0 && (playerId==0 || me.EntityId==playerId)) LockLivePosition();
        bool snapshot=livePull && me.EntityId==playerId && seats.Length==4;
        bool locked=snapshot && slot>=0;
        Span<uint> preview=stackalloc uint[4];
        if (!snapshot || locked && !rosterLocked) {
            ResolveRoster(preview);
            if (locked) {
                AcceptRoster(preview);
                if (PartnerId(slot,playerId,seats)==0) snapshot=false;
            }
        }
        ReadOnlySpan<uint> roster=snapshot?seats:preview;
        int actual=AppliedSlot(roster,me.EntityId,out int problem);
        int selected=locked?slot:SelectedSlot(choice,roster,me.EntityId);
        if (selected>=0) ImGui.TextUnformatted(locked?
            $"Locked: {(Dps)selected} · changes apply next pull.":$"Current: {(Dps)selected}");
        if (Saved.Mitigation) {
            var skill=MitigationSkill(me.ClassJob.RowId,selected);
            if (skill.Id!=0) {
                if (selected>=0) ImGui.TextUnformatted($"Ikuya D{selected+1} · {skill.Label} · countdown to NOW, not damage. USED confirms use only.");
                if (selected==3) ImGui.TextUnformatted("EXDEATH TB · prepare at the first circle (14.6s). Wait for NOW for the two hits.");
                if (skill.Id==7560 && selected is 0 or 1)
                    ImGui.TextUnformatted("Coordinate with R2. Two Addles on the same boss don't stack.");
                if (!livePull && !Svc.Condition[ConditionFlag.InCombat] && !Svc.Condition[ConditionFlag.DutyRecorderPlayback]) {
                    var t=Environment.TickCount64;
                    if (ImGui.Button("Test mitigation (10s)")) mitTestAt=t+MitigationLead;
                    if (mitTestAt!=0 && t<mitTestAt+1150) {
                        var text=MitigationText(skill,0,mitTestAt-t,true);
                        DrawMitigation(me,text);
                    }
                }
            } else if (selected==2) ImGui.TextUnformatted("D3 party mitigation requires BRD, MCH or DNC.");
        }
        if (problem<4) {
            int duplicate=roster[..problem].IndexOf(roster[problem]);
            ImGui.TextUnformatted(duplicate>=0?
                $"CHECK /splatoon p · {(Dps)duplicate} and {(Dps)problem} are the same player.":
                $"CHECK /splatoon p · {(Dps)problem} missing or not DPS. Fill automatically, then verify.");
        } else if (actual<0) ImGui.TextUnformatted("CHECK /splatoon p · your DPS slot is missing.");
        else if (actual!=selected)
            ImGui.TextUnformatted($"CHECK /splatoon p · you are {(Dps)actual}, guide is {(Dps)selected}.");
        else {
            uint id=!snapshot?roster[actual^2]:forsaken.Partner!=0?forsaken.Partner:OpeningPartner();
            var partner=id.GetObject() as IPlayerCharacter;
            ImGui.TextUnformatted($"Forsaken partner: {partner?.Name.ToString()} ({(Dps)(actual^2)})");
        }
    }

    // The locked seat supplies the timing, never the job. D3 requires a party
    // buff: its P5 opener happens before Kefka can even be targeted.
    static (uint Id,string Label,uint Debuff) MitigationSkill(uint job,int seat) => job switch {
        25 or 27 or 35 or 42 when seat!=2 => (7560,"ADDLE",1203),
        20 or 22 or 30 or 34 or 39 or 41 when seat!=2 => (7549,"FEINT",1195),
        23 => (7405,"TROUBADOUR",0),
        31 => (16889,"TACTICIAN",0),
        38 => (16012,"SHIELD SAMBA",0),
        _ => (0,"",0)
    };

    const uint Chaos=19508, Exdeath=19509;
    static void CorrectHeroTarget(IPlayerCharacter me,uint boss)
    {
        // A controller's temporary selection takes priority. Correct only
        // that selection, without replacing the underlying hard target.
        var soft=Svc.Targets.SoftTarget;
        if ((soft??Svc.Targets.Target) is not IBattleNpc { BaseId:Chaos or Exdeath } current ||
            current.BaseId==boss || me.CurrentHp==0 || Svc.Objects.LocalPlayer?.EntityId!=me.EntityId) return;

        const uint Invincibility=775;
        IBattleNpc? match=null;
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc()) {
            if (npc.BaseId!=boss || !npc.IsTargetable || npc.IsDead || npc.CurrentHp==0 ||
                npc.EntityId is 0 or 0xE0000000 || npc.StatusList.Any(s=>s.StatusId==Invincibility)) continue;
            if (match!=null) return; // Never choose between ambiguous actors.
            match=npc;
        }
        if (match==null) return;
        if (soft!=null) Svc.Targets.SoftTarget=match;
        else Svc.Targets.Target=match;
    }

    const int MitigationLead=10000;
    static readonly (uint Id,string Label,uint Debuff) Manaward=(157,"MANAWARD",0);
    readonly MitigationTimeline mitigation=new();
    long mitReady,wardReady,mitCoveredUntil,mitSoundUntil,mitCheckAt,mitTestAt,mitUsedUntil;
    (uint Skill,uint Boss,int Tick,bool Test) mitLabel;
    (long Until,string Stage) mitLog;
    string? mitText;

    void LogMitigation(long t,long until,string stage,string label)
    {
        if (mitLog==(until,stage)) return;
        // A cast correcting its earlier forecast is still one continuous countdown.
        bool continuing=stage=="countdown" && mitLog.Stage==stage && t<mitLog.Until;
        mitLog=(until,stage);
        if (!continuing && C.LogChanges) PluginLog.Information($"[DMU mitigation] {t} {SlotLabel} {stage}: {label} until={until}");
    }
    void ClearMitigation(long t,string reason)
    {
        if (mitText==null) return;
        if (!mitLabel.Test && mitUsedUntil==0) LogMitigation(t,mitLog.Until,reason,mitText);
        mitUsedUntil=0;
        mitText=null;
    }

    bool BannerEnabled => Saved.Mitigation && (mitLabel.Skill!=Manaward.Id || Saved.Manaward);
    void DrawMitigation(IPlayerCharacter me,string text,Vector2? occupied=null)
    {
        var config=Saved;
        bool now=mitUsedUntil==0 && mitLabel.Tick==0;
        float scale=config.MitigationTextSize switch {
            MitigationSize.Compact=>now?1.5f:1.2f,
            MitigationSize.Large=>now?2.2f:1.9f,
            _=>now?1.8f:1.5f
        };
        DrawBanner(me,text,scale,mitUsedUntil!=0?Mint:now?0xFF00FFFF:Amber,
            config.MitigationAnchor==MitigationPosition.Above,config.MitigationGap,occupied);
    }

    public override void OnEnable() => Svc.PluginInterface.UiBuilder.Draw+=DrawPrompts;
    long sprintReady;
    enum PersonalPrompt { None, Tether, Blizzard, BombSoon, BombNow }
    enum PromptTone { Normal, Go, Urgent }
    PersonalPrompt prompt;
    long promptDue;
    (string Action,int Tick,bool Sprint,PromptTone Tone) promptKey;
    string promptText="";

    bool CanSprint(IPlayerCharacter me,long t) => t>=sprintReady && !me.HasStatus(50);

    // The countdown switch controls the clock, not the action itself.
    void PreparePrompt(long t,string action,long due=0,bool sprint=false,PromptTone tone=PromptTone.Normal,
        PersonalPrompt kind=PersonalPrompt.Tether)
    {
        promptDue=due;
        long left=due-t;
        int tick=left>0 && C.Countdowns?(int)((left+99)/100):0;
        if (promptKey!=(action,tick,sprint,tone)) {
            promptKey=(action,tick,sprint,tone);
            promptText=tick==0?action:$"{action} {tick/10}.{tick%10}s";
            if (sprint) promptText+=" · SPRINT IF READY";
        }
        prompt=kind;
    }
    void DrawPrompts()
    {
        // Draw can run before the first update in the new territory.
        if (zone!=Svc.ClientState.TerritoryType) return;
        bool personal=prompt switch {
            PersonalPrompt.Tether=>C.Holes || C.GiantAttacks,
            PersonalPrompt.Blizzard=>C.Stompies,
            PersonalPrompt.BombSoon or PersonalPrompt.BombNow=>C.KefkaSays && C.BombBanner,
            _=>false
        };
        bool mitigationVisible=zone==Raid && mitText!=null && !mitLabel.Test && BannerEnabled;
        if (!personal && !mitigationVisible || BasePlayer is not { IsDead:false } me) return;
        Vector2? occupied=null;
        if (personal) {
            bool urgent=prompt==PersonalPrompt.BombNow || promptKey.Tone==PromptTone.Urgent;
            bool go=promptKey.Tone==PromptTone.Go;
            occupied=DrawBanner(me,promptText,urgent || go?1.85f:1.6f,urgent?0xFF00FFFF:go?Mint:Amber,true,32);
        }
        if (mitigationVisible) DrawMitigation(me,mitText!,occupied);
    }

    // Project the model, not a point several yalms above it. Return the
    // occupied screen Y interval so a simultaneous Addle cue stays legible.
    static unsafe Vector2? DrawBanner(IPlayerCharacter me,string text,float scale,uint background,
        bool above,int spacing,Vector2? occupied=null)
    {
        var view=ImGui.GetMainViewport();
        float fontSize=ImGui.GetFontSize(), ui=fontSize/16f;
        var pad=new Vector2(9,4)*ui;
        var min=view.Pos+new Vector2(4*ui);
        var available=view.Size-2*(min-view.Pos+pad);
        if (available.X<=0 || available.Y<=0) return null;
        var measure=ImGui.CalcTextSize(text);
        scale=MathF.Min(scale,MathF.Min(available.X/measure.X,available.Y/measure.Y));
        var size=measure*scale+2*pad;
        var max=min+available-measure*scale;

        var feet=me.Position;
        bool haveBottom=Svc.GameGui.WorldToScreen(feet,out var bottom);
        bool haveTop=Svc.GameGui.WorldToScreen(feet+Vector3.UnitY*me.Struct()->Height,out var top);
        if (!haveTop && !haveBottom) top=bottom=view.Pos+view.Size*.5f;
        else if (!haveTop) { top=bottom; above=false; }
        else if (!haveBottom) { bottom=top; above=true; }
        float gap=Math.Clamp(spacing,0,120)*ui;
        float up=top.Y-gap-size.Y, down=bottom.Y+gap;
        if (occupied is Vector2 row) {
            up=Math.Min(up,row.X-size.Y-4*ui);
            down=Math.Max(down,row.Y+4*ui);
        }
        if (above && up<min.Y && down<=max.Y) above=false;
        else if (!above && down>max.Y && up>=min.Y) above=true;
        var pos=new Vector2((above?top.X:bottom.X)-size.X*.5f,above?up:down);
        pos=Vector2.Clamp(pos,min,max);

        var draw=ImGui.GetForegroundDrawList(view);
        draw.AddRectFilled(pos,pos+size,background,5*ui);
        draw.AddText(ImGui.GetFont(),fontSize*scale,pos+pad,0xFF000000,text);
        return new Vector2(pos.Y,pos.Y+size.Y);
    }

    string MitigationText((uint Id,string Label,uint Debuff) skill,uint boss,long left,bool test=false)
    {
        int tick=left>0?(int)((left+99)/100):0;
        if (mitText==null || mitLabel!=(skill.Id,boss,tick,test)) {
            string target=boss switch { Exdeath=>" EXDEATH TB", Chaos when skill.Debuff!=0=>" CHAOS", _=>"" };
            mitText=tick==0?$"{skill.Label}{target} NOW":$"{skill.Label}{target} · {tick/10}.{tick%10}s";
            if (test) mitText="TEST · "+mitText;
            mitLabel=(skill.Id,boss,tick,test);
        }
        return mitText;
    }

    // A previous row's last few seconds must not suppress a fresh use.
    static bool AlreadyCovered(uint boss,uint debuff,long needed)
    {
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc()) {
            if (npc.BaseId!=boss || npc.IsDead) continue;
            foreach (var status in npc.StatusList)
                if (status.StatusId==debuff && status.RemainingTime*1000>=needed) return true;
        }
        return false;
    }
    void LocalMitigation(long t,uint id,ActionEffectSet set)
    {
        if (playerId==0 || set.Source?.EntityId!=playerId || BasePlayer is not { } me) return;
        bool ward=id==Manaward.Id;
        if (ward && me.ClassJob.RowId!=25) return;
        var skill=ward?Manaward:MitigationSkill(me.ClassJob.RowId,slot);
        ref long ready=ref (ward?ref wardReady:ref mitReady);
        if (skill.Id!=id || t+1000<ready) return; // Duplicate effect, not another recast.
        ready=t+(ward?120000:90000);
        var window=ward?mitigation.Crystal(t,used:true):mitigation.Window(t,slot,used:true);
        if (!Saved.Mitigation || ward && !Saved.Manaward || me.IsDead || window is not { } w || w.At-t>w.Warning) {
            if (mitLabel.Skill==id) ClearMitigation(t,"used");
            return;
        }
        // Even a mistarget spends the cooldown. Only acknowledge a debuff
        // when the local action actually names the assigned enemy.
        if (skill.Debuff!=0) {
            bool matched=false;
            foreach (var hit in set.TargetEffects)
                if (((uint)hit.TargetID).GetObject()?.BaseId==w.Boss) { matched=true; break; }
            if (!matched) {
                ClearMitigation(t,"unverified target");
                return;
            }
        }
        string target=skill.Debuff==0?"":w.Boss switch { Chaos=>" · CHAOS", Exdeath=>" · EXDEATH", _=>"" };
        mitCoveredUntil=w.Until;
        mitText=$"{skill.Label} USED{target}";
        mitLabel=(id,0,0,false);
        mitUsedUntil=t+1250;
        LogMitigation(t,w.Until,"used",mitText);
    }
    void ShowMitigation(long t,IPlayerCharacter me)
    {
        if (mitUsedUntil!=0) {
            if (t<mitUsedUntil && BannerEnabled) return;
            ClearMitigation(t,"expired");
        }
        // Personal shield, independent of both the D assignment and Addle.
        var crystal=me.ClassJob.RowId==25 && Saved.Manaward?mitigation.Crystal(t):null;
        if (!livePull || t<mitCoveredUntil || (crystal??mitigation.Window(t,slot)) is not { } w) {
            ClearMitigation(t,"expired");
            return;
        }
        // In P5 the ranged party buff is used on recast, including when the
        // player pressed a little early. Never move other rows ahead of the tell.
        long ready=crystal.HasValue?wardReady:mitReady;
        long press=w.OnRecast && ready>=w.At-5000 ? ready : Math.Max(w.At,ready);
        long left=press-t;
        var live=Saved;
        if (left>w.Warning || press>=w.Until || !live.Mitigation) {
            ClearMitigation(t,live.Mitigation?"expired":"disabled");
            if (press>=w.Until && w.At-t<=w.Warning && live.Mitigation && mitLog!=(w.Until,"used"))
                LogMitigation(t,w.Until,"cooldown",crystal.HasValue?Manaward.Label:MitigationSkill(me.ClassJob.RowId,slot).Label);
            return;
        }
        var skill=crystal.HasValue?Manaward:MitigationSkill(me.ClassJob.RowId,slot);
        if (skill.Id==0) {
            ClearMitigation(t,"ineligible");
            return;
        }
        if ((crystal.HasValue || skill.Debuff!=0) && (t>=mitCheckAt || left<=0 && mitLabel.Tick!=0)) {
            mitCheckAt=t+100;
            if (crystal.HasValue?me.HasStatus(168):AlreadyCovered(w.Boss,skill.Debuff,w.Through-t)) {
                mitCoveredUntil=w.Until;
                mitText=null;
                LogMitigation(t,w.Until,"covered",skill.Label);
                return;
            }
        }
        var text=MitigationText(skill,w.Boss,left);
        LogMitigation(t,w.Until,left>0?"countdown":"press",text);
        if (left<=0 && t>=mitSoundUntil) {
            mitSoundUntil=w.Until;
            if (live.MitigationSound && !replay) FFXIVClientStructs.FFXIV.Client.UI.UIGlobals.PlayChatSoundEffect(1);
        }
    }

    public override void OnDisable()
    {
        Svc.PluginInterface.UiBuilder.Draw-=DrawPrompts;
        windClearedFor=0;
        OnReset();
    }
    public override void OnCombatEnd()
    {
        windClearedFor=0;
        OnReset();
        betweenPulls=true;
    }
    public override void OnCombatStart()
    {
        OnReset();
        if (zone is not (Raid or Inn)) return;
        if (C.LogChanges) PluginLog.Information($"[DMU {(Practice?"practice":"live")}] pull start v{Metadata.Version}");
        if (zone==Raid) {
            livePull=true;
            LockLivePosition();
        }
        if (Practice && windClearedFor!=0 && windClearedFor==BasePlayer?.EntityId)
            stale&=~Residue.Wind;
        windClearedFor=0;
    }
    public override void OnDirectorUpdate(DirectorUpdateCategory reason)
    {
        if (reason==DirectorUpdateCategory.Wipe) OnCombatEnd();
        else if (reason is DirectorUpdateCategory.Commence or DirectorUpdateCategory.Recommence) OnReset();
    }
    public override void OnReset()
    {
        if (zone!=Svc.ClientState.TerritoryType) windClearedFor=0;
        zone=Svc.ClientState.TerritoryType;
        Controller.Hide();
        ClearEarly(); ClearThird(); fourth=null; fifth=null;
        drops=new(); tele=new(); wave=new(); forsaken=new();
        transferRound=0; transfer=default;
        logged=default; loggedTurns.Clear();
        holding=lastDestination=previewed=null; lastLabel=lastTurn=null; pendingYards=0;
        drewLook=false; nextTurn=0;
        prompt=PersonalPrompt.None; sprintReady=0;
        playerId=0; seats=[]; last=seatAt=arenaAt=-1; slot=-1; practiceMatched=false;
        livePull=rosterLocked=false;
        mitigation.Reset();
        mitReady=wardReady=mitCoveredUntil=mitSoundUntil=mitCheckAt=mitTestAt=mitUsedUntil=0;
        mitLabel=default;
        mitLog=default;
        mitText=null;
        betweenPulls=down=graven3=ignoreOldCarrier=false; stale=Residue.All;
    }
    internal static bool Jump(long elapsed,long wallElapsed,bool play,float scale) =>
        elapsed<0 || (play && elapsed>wallElapsed*(double)scale+700);
    unsafe long Now()
    {
        if (zone!=Svc.ClientState.TerritoryType) OnReset();
        if (zone is not (Raid or Inn)) return -1;
        bool play=Svc.Condition[ConditionFlag.DutyRecorderPlayback];
        long stamp=Environment.TickCount64,t=stamp;
        float speed=1;
        if (play) {
            var r=ContentsReplayManager.Instance();
            if (r==null || (r->PlaybackControls & ContentsReplayPlaybackControl.InPlayback)==0 ||
                !float.IsFinite(r->PositionMs) || r->PositionMs<0 ||
                !float.IsFinite(r->PlaybackSpeed) || r->PlaybackSpeed<0) { OnReset(); return -1; }
            t=(long)Math.Round(1000d*r->PositionMs); speed=r->PlaybackSpeed;
        }
        if (last>=0 && (play!=replay || Jump(t-last,stamp-wall,play,Math.Max(speed,lastSpeed)))) {
            bool entering=play && !replay;
            windClearedFor=0;
            OnReset();
            // A new recording, unlike a seek within it, can already have
            // valid timers in its first frame.
            if (entering) stale=0;
        }
        if (betweenPulls) return -1;
        // The first cast or marker can arrive before the first OnUpdate.
        if (zone==Inn && BasePlayer is { } solo) ResolvePractice(t,solo.EntityId);
        if (zone==Raid) {
            if (playerId!=0 && BasePlayer is { } me && me.EntityId!=playerId) OnReset();
            // A reload or seek can skip OnCombatStart. Now also runs before
            // the first cast/effect packet, which may precede OnUpdate.
            if (!livePull && !play && !Svc.Condition[ConditionFlag.InCombat]) return -1;
            livePull=true;
            if (slot<0) LockLivePosition();
        }
        // A fresh tether, status or hit may precede the first living frame.
        // Invalidate pre-death evidence before accepting that callback.
        if (down && BasePlayer is { IsDead:false } revived) {
            down=false; raisedAt=t;
            firstTrap?.OnRaise();
            gravity?.OnRaise();
            tele.OnRaise();
            if (forsaken.Active(t)) forsaken.OnRaise(t,revived.EntityId);
            fourth?.OnRaise(t,revived.EntityId);
            fifth?.OnRaise(t,revived.EntityId);
        }
        replay=play; wall=stamp; lastSpeed=speed; return last=t;
    }

    void BeginForsaken(long t,bool opener)
    {
        if (!C.Towers) return;
        stale&=~Residue.Shapes;
        if ((opener && t-forsaken.Start>1200) || !forsaken.Active(t)) {
            FinishGraven(); ClearThird();
            // The impact-only recovery is already seven seconds into the
            // opener. Don't give it a fresh window long enough to catch T2.
            forsaken=new() { Start=t, FirstLightsBy=t+(opener?13000:6000) };
        }
    }
    void BeginBh(long t,bool opener)
    {
        // Volleys also time the last Despair split and the Stompies handoff,
        // even when the user has turned off the tether arrows.
        if ((opener && t-bh.Start>1200) || !bh.Active(t)) {
            // After a death, wait for a clean living status list. Neither a
            // cast while down nor its duplicate effects certify a new number.
            if (!down && raisedAt<0) stale&=~Residue.Crust;
            // Earthquake can start in the very same packet batch as hit one.
            ClearForLatePhase(keepExit:battle is { Returning:true } && battle.Active(t));
            bh.Start=t;
        }
    }
    Gravity BeginGravity(long t)
    {
        if (gravity?.Active(t)!=true) {
            ClearEarly(); wave.Done=true;
            gravity=new(t) { Trap=TakeTransfer(t,2) };
        }
        return gravity;
    }
    // The same statue actor can change jobs between sets. On live pulls
    // its coordinates followed the new tether by 4–81ms. Keep the arrival
    // timestamp for the assignment window, but sample the settled source.
    void ResolveStatue(long t)
    {
        if (pendingStatue==0 || t-linkedAt<100) return;
        if (pendingStatue.GetObject() is { BaseId:19505 } statue) {
            var p=Xz(statue.Position);
            bool rock=Vector2.DistanceSquared(p,new(126,41.5f))<=9;
            if (rock || Vector2.DistanceSquared(p,new(102.5f,27))<=9) {
                pendingStatue=0;
                gravity?.Tether(linkedAt,rock);
                return;
            }
        }
        if (t-linkedAt>=600) pendingStatue=0;
    }

    // All three statues use tether 45. Identify the source before using the
    // target: Pulse Wave hits an entire role group, Gravitas is personal.
    public override void OnTetherCreate(uint source,uint target,uint data2,uint data3,uint data5)
    {
        if (Practice || data3!=45 || source.GetObject() is not { BaseId:19505 } statue ||
            BasePlayer is not { } me || target.GetObject() is not IPlayerCharacter pc) return;
        long t=Now();
        if (t<0 || graven3) return;
        var p=Xz(statue.Position);
        if (!wave.Done && wave.Start<0 && Vector2.DistanceSquared(p,new(100,56))<=9) {
            if (!C.Graven1) return;
            if (opening?.Active(t)!=true) opening=new(t);
            opening.Tether(pc.GetRole()==CombatRole.DPS);
        } else if (!me.IsDead && target==me.EntityId && C.Graven2 &&
            (gravity?.Active(t)==true || wave.Done || Vector2.DistanceSquared(p,new(126,41.5f))<=9 ||
             Vector2.DistanceSquared(p,new(102.5f,27))<=9)) {
            if (pendingStatue==source && t-linkedAt<600) return;
            ResolveStatue(t);
            BeginGravity(t);
            pendingStatue=source;
            linkedAt=t;
        }
    }
    void ThunderLine(long t,uint source,Vector2 pos)
    {
        if (firstTrap?.Active(t)==true) firstTrap.Thunder.Line(pos);
        else tele.Line(t,source,pos);
    }
    // Solo drills can restart without a combat-start callback. Only a new
    // scenario opener can re-arm them, never an old helper or a cast impact.
    void StartDrill(uint id)
    {
        if (!Practice || id is not (47801 or 47804 or 47872 or 47891 or 50545
            or 49884 or 49471 or 47938 or 47931 or 47925)) return;
        if (betweenPulls) OnReset();
        // AnoMech can replace just the two swapped seats between runs.
        // Sample again before accepting this opener, even inside the poll interval.
        seatAt=-1;
        practiceMatched=false;
    }
    public override void OnStartingCast(uint source,uint castId) => StartCast(source,castId,null,null);
    public override unsafe void OnStartingCast(uint source,Splatoon.Memory.PacketActorCast* packet)
    {
        if (packet==null || packet->ActionType!=1) return;
        StartCast(source,packet->ActionID,Xz(packet->Position),packet->Rotation);
    }

    void StartCast(uint source,uint castId,Vector2? ground,float? facing)
    {
        bool thirdCast=ThirdCast(castId),fifthCast=FifthCast(castId);
        // Filtering a packet must not advance the replay clock or lock seats.
        // A seek inside Now() can still invalidate the current fourth phase.
        if (ground!=null && !thirdCast && !fifthCast && castId!=49884 &&
            !(fourth!=null && KefkaSays.Handles(castId)) &&
            // Mitigation-only anchors, including recovery without a P4 opener.
            (Practice || castId is not (50179 or 48370 or 47781 or 49738 or >=47902 and <=47905)) &&
            castId is not (47804 or 47826 or 47827 or 47782 or 47801 or 47803 or 47764 or 50722
                or 47765 or 49740 or 47805 or 47841 or 47839 or 47821 or 47822 or 50311
                or 47768 or 47774 or 47775 or 47777 or 47786 or 47836 or 47837)) return;

        StartDrill(castId);
        long t=Now();
        if (t<0) return;
        if (zone==Raid) mitigation.Observe(t,castId,false);
        if (fifthCast) { CastFifth(t,source,castId,ground,facing); return; }
        if (castId is 50722 or 47782 or 47801 or 47804 or 47839) fifth=null;
        if (CastFourth(t,source,castId,ground,facing)) return;
        if (thirdCast) { CastThird(t,source,castId,ground,facing); return; }
        switch (castId) {
            case 50722 when !Practice:
                ClearEarly(); wave.Done=true;
                break;
            case 47782 when !Practice && !wave.Done:
                opening=null;
                if (wave.Start<0) wave.Start=t;
                wave.Line=true;
                wave.Aim(t+800);
                break;
            case 47765 when !Practice && C.Graven2 && !graven3:
                ResolveStatue(t);
                BeginGravity(t).ConfirmFirst(t);
                break;
            case 47801:
                // Later statue tethers also use 45, even with the Tele guide off.
                graven3=true;
                stale&=~Residue.Arrows;
                // The opener can still anchor the final statue and Fire tells
                // if we were down for the personal tile timers.
                FinishGraven(Tele.FromCast(t)); ClearThird(); forsaken=new();
                break;
            case 47803:
                FinishGraven();
                break;
            case 49740: ClearEarly(); break;
            case 47764:
                tele.Magic(t);
                // Only the post-laser Mystery Magic confirms missed tower hits.
                // Its cast starts 2.7s into the first Confetti window.
                if (!Practice && wave.FollowedByMagic(t) && !tele.Active(t) && source.GetObject()?.BaseId==19504) {
                    wave.Done=true; opening=null;
                    firstTrap??=new(t-2700) { Trap=wave.Trap };
                }
                break;
            // Only damaging helpers, never the fake cone (47771) or lines (47776).
            case 47768 or 47774 when facing is float angle:
                if (gravity?.Active(t)==true) gravity.Ice.Cast(angle);
                else if (firstTrap?.Active(t)==true) firstTrap.Ice.Cast(angle);
                else if (opening?.Active(t)==true) opening.Ice.Cast(angle);
                break;
            case 47775: case 47777:
                if (ground is Vector2 line) ThunderLine(t,source,line);
                if (source.GetObject() is { } helper) ThunderLine(t,source,Xz(helper.Position));
                break;
            case 47786 or 47836 or 47837 when ground is Vector2 pos && facing is float rotation:
                // Prefer the origin and facing from the same snapshot. A
                // clone's interpolated position can still be moving at cast start.
                if (!Inside(pos) && source.GetObject() is { } actor) pos=Xz(actor.Position);
                if (castId==47786) wave.Tower(pos);
                // Cast rotation includes the 180-degree reversal for Past.
                else forsaken.LockFacing(t,castId==47836,source,pos,rotation);
                break;
            case 47804: BeginForsaken(t,true); break;
            case 47826: case 47827: forsaken.EndType(castId==47826); break;
            case 47805:
            case 47841 when !Practice:
                forsaken.Finished=true; trine=null;
                break;
            case 47839 when !Practice:
                forsaken.Finished=true;
                if (C.Trines && trine?.Active(t)!=true) trine=new(t);
                break;
            case 47821: case 47822: trine?.Wing(t,castId,false); break;
            case 50311: trine?.DoubleWing(t); break;
        }
    }
    public override void OnActorControl(uint sourceId,uint command,uint p1,uint p2,uint p3,
        uint p4,uint p5,uint p6,uint p7,uint p8,ulong targetId,byte replaying)
    {
        if (command==413) { OnObjectEffect(sourceId,p1,p2); return; }
        if (command!=0x22) return;
        if (p1 is >=675 and <=678 && fourth!=null) { FourthIcon(sourceId,p1); return; }
        if (p1 is 673 or 674 or 127 or 128) { FireIcon(sourceId,p1); return; }
        if (p1 is >=336 and <=339 or >=437 and <=440) { DashIcon(sourceId,p1); return; }
        if (p1==161 && stomps!=null) {
            long now=Now();
            if (stomps?.Active(now)==true)
                foreach (var pc in Controller.GetPartyMembers())
                    if (pc.EntityId==sourceId) { stomps.Stack(now,pc); break; }
            return;
        }
        if (p1 is <715 or >717) return;
        long t=Now();
        if (t>=0 && forsaken.Active(t) && (sourceId==playerId || forsaken.Alpha==null ||
            slot<2 && sourceId==forsaken.Partner)) forsaken.Icon(t,sourceId,(int)p1);
    }
    void DashIcon(uint target,uint id)
    {
        if (dashes==null || target!=BasePlayer?.EntityId) return;
        long t=Now();
        if (t>=0) dashes?.Icon(t,id);
    }
    public override void OnVFXSpawn(uint target,string vfxPath)
    {
        if (fourth!=null) {
            uint orb=vfxPath switch {
                "vfx/lockon/eff/m0462trg_c03c.avfx"=>675,
                "vfx/lockon/eff/m0462trg_c04c.avfx"=>676,
                "vfx/lockon/eff/m0462trg_c05c.avfx"=>677,
                "vfx/lockon/eff/m0462trg_c06c.avfx"=>678,
                _=>0
            };
            if (orb!=0) { FourthIcon(target,orb); return; }
            bool? real=vfxPath switch {
                "vfx/common/eff/z3oy_stlp4_c0c.avfx" or "vfx/common/eff/z3oy_stlp6_c0c.avfx"=>false,
                "vfx/common/eff/z3oy_stlp5_c0c.avfx" or "vfx/common/eff/z3oy_stlp7_c0c.avfx"=>true,
                _=>null
            };
            if (real.HasValue && target.GetObject()?.BaseId is uint boss && boss is 19507 or 19510) {
                long t=Now();
                fourth?.Cross.Tell(t,boss,real.Value);
            }
            return;
        }
        if (dashes!=null && target==BasePlayer?.EntityId) {
            uint icon=Dashes.Vfx(vfxPath);
            if (icon!=0) { DashIcon(target,icon); return; }
        }
        uint id=vfxPath switch {
            "vfx/lockon/eff/m0462trg_c01c.avfx"=>673,
            "vfx/lockon/eff/m0462trg_c02c.avfx"=>674,
            "vfx/lockon/eff/m0462trg_a0c.avfx"=>127,
            "vfx/lockon/eff/m0462trg_b0c.avfx"=>128,
            _=>0
        };
        if (id!=0) FireIcon(target,id);
    }
    public override void OnObjectEffect(uint target,uint data1,uint data2)
    {
        if (fifth?.Towers!=null && (data1,data2) is (16,32) or (32,16)) {
            long now=Now();
            if (target.GetObject() is { BaseId: >=2015294 and <=2015296 } tower)
                fifth?.Towers?.Tower(now,tower.BaseId,Xz(tower.Position));
            return;
        }
        if (data1==16 && data2==32 && trine!=null) {
            long now=Now();
            if (trine?.Active(now)==true && target.GetObject() is { BaseId:0x1EBFB2 or 0x1EBFB3 } prop)
                trine.Flash(now,target,prop.BaseId,Xz(prop.Position));
            return;
        }
        if (data1==256 && data2==512) {
            uint propId=target.GetObject()?.BaseId??0;
            if (propId is 2015166 or 2015167) tele.EyeResolved(Now(),propId);
            return;
        }
        if (data1!=64 || data2!=128) return;
        long t=Now();
        uint id=target.GetObject()?.BaseId??0;
        if (id is 2015164 or 2015165) {
            if (gravity?.Active(t)==true) gravity.Half(t,id);
        } else tele.Eye(t,id);
    }
    void FireIcon(uint source,uint icon)
    {
        long t=Now();
        if (opening?.Active(t)!=true && !tele.FinalWindow(t)) return;
        if (icon is 127 or 128) {
            // A shown stack only marks two people, often neither is us.
            if (!Svc.Party.Any(p=>p.EntityId==source) && !Controller.GetPartyMembers().Any(p=>p.EntityId==source)) return;
        } else if (source.GetObject()?.BaseId is not (19504 or 19506)) return;
        if (opening?.Active(t)==true) opening.Fire.Icon(icon);
        else tele.Icon(t,icon);
    }
    public override void OnMapEffect(uint position,ushort data1,ushort data2)
    {
        if (data1==16 && data2==32 && position is >=0x14 and <=0x1C && fifth?.End!=null) {
            long now=Now();
            fifth?.End?.Map(now,position);
            return;
        }
        if (data1!=1 || data2!=2 || position is <1 or >8) return;
        long t=Now();
        if (t>=0) forsaken.Map(t,(int)position);
    }
    public override void OnActionEffectEvent(ActionEffectSet set)
    {
        long t=Now();
        if (t<0) return;
        if (set.Action?.RowId is not uint id) return;
        if (id==3 && playerId!=0 && set.Source?.EntityId==playerId) sprintReady=t+60000;
        if (zone==Raid) {
            if (id is 157 or 7560 or 7549 or 7405 or 16889 or 16012) LocalMitigation(t,id,set);
            // Only the first scheduled Shriek predicts Upsurge. A death
            // can fire the same helper during Flood, before the real gaze.
            else if (id is >=47760 and <=50773 &&
                (id is not (47894 or 47895) || fourth?.FirstShriek(t)==true))
                mitigation.Observe(t,id,true);
        }
        if (id is >=47925 and <=47941 or 47946 or 47947 or >=47951 and <=47958 or 49769 or 50773) {
            // Cast-end recovery only for unique body actions, never a late
            // helper packet that might restore the previous mechanic.
            if (id is 47925 or 47936 or 47938 or 47952 && fifth?.Opener!=id)
                BeginFifth(t-(id==47925?10000:id==47936?4000:5000),id);
            fifth?.Hit(t,id,set,BasePlayer?.EntityId??0,BasePlayer is { IsDead:false });
            return;
        }
        if (id==49884) {
            if (fourth==null) BeginFourth(t-5000);
            return;
        }
        if (fourth!=null && KefkaSays.Handles(id)) {
             fourth.Hit(t,id,set.Source?.EntityId??0);
            return;
        }
        if (pendingStatue!=0) ResolveStatue(t);
        if (gravity?.Active(t)==true) {
            if (id==47791) gravity.SoakHit(t,set,BasePlayer?.EntityId??0);
            else gravity.Hit(t,id);
        }
        switch (id) {
            // Pulse Wave belongs to the first Graven Image. Later repeated
            // Graven casts and knockback targets are NOT laser assignments.
            case 47785 when wave.Start<0 && !wave.Done:
                opening?.Pulse(t);
                wave.Start=t;
                break;
            case 47778: case 47779:
                if (tele.FinalWindow(t)) { tele=new(); drops=new(); }
                if (opening!=null && wave.Start<0) wave.Start=t;
                opening=null;
                if (wave.Start>=0) { wave.Line=true; wave.Aim(t+4200); }
                break;
            case 47783:
                if (tele.Active(t)) {
                    tele.Knockback(t,set,BasePlayer);
                } else if (gravity?.Pushing==true) {
                    gravity.Trap.Impact(set,BasePlayer?.EntityId??0);
                    PassTo(3,t,gravity.Trap.Lost);
                } else if (firstTrap?.Active(t)==true) {
                    firstTrap.Knockback(t,set,BasePlayer);
                    if (!firstTrap.WaitingForStack) PassTo(2,t,firstTrap.Trap.Lost);
                }
                break;
            case 47768: case 47774: firstTrap=null; break;
            case 47775: case 47777:
                firstTrap=null;
                tele.ThunderHit(t,set.Source?.EntityId??0);
                break;
            case 47797: case 47798: tele.Will(t); break;
            case 47795: case 47796:
                if (tele.EyeHit(t) && C.ArrowDrops && C.LogChanges && BasePlayer is { IsDead:false } pc) {
                    // A callback sample is not a server verdict. It helps
                    // distinguish a facing issue from a movement issue in replays.
                    var here=Xz(pc.Position);
                    if (!Inside(here) || !float.IsFinite(pc.Rotation)) break;
                    var aim=StatueDirection(here,id==47795);
                    float error=MathF.Acos(Math.Clamp(Vector2.Dot(Forward(pc.Rotation),aim),-1f,1f))*180/MathF.PI;
                    PluginLog.Information($"[DMU {(Practice?"practice":"live")}] {t} {SlotLabel} gaze={id} here={Point(here)} aim={Point(aim)} facing offset={error:F0}° at effect");
                }
                break;
            case 47784 when !wave.Done:
                if (wave.Start<0) wave.Start=t;
                wave.Laser(t);
                foreach(var hit in set.TargetEffects) {
                    uint who=(uint)hit.TargetID;
                    if (who is not (0 or 0xE0000000)) wave.Targets.Add(who);
                }
                break;
            case 47786: case 47787:
                wave.Done=true; opening=null;
                if (!Practice) firstTrap??=new(t) { Trap=wave.Trap };
                break;
            case 47802:
                if (drops.Burst(t))
                    tele.Dropped(t,BasePlayer is { IsDead:false } atDrop?Xz(atDrop.Position):null,burst:true);
                break;
            case 47804: BeginForsaken(t,false); break;
            case 47805: forsaken.Finished=true; break;
            case 47821: case 47822: trine?.Wing(t,id,true); break;
            case 47840 when trine!=null:
                if (set.Source is { } helper) trine.Blast(t,Xz(helper.Position));
                break;
            case 47823: trine=null; break;
            case >=47806 and <=47810:
                if (forsaken.Active(t)) forsaken.Impact(t,id,set);
                break;
            case 47826: case 47827: case 47830: case 47831: case 47832: case 47833:
                if (forsaken.Active(t)) forsaken.EndType(id is 47826 or 47830 or 47832);
                break;
            case 47836: case 47837:
                if (forsaken.Active(t)) forsaken.Cleave(t,id==47836,set.Source?.EntityId??0);
                break;
            case >=47843 and <=47891:
            case 48486: case 49752: case 49753:
            case 49890: case 49891: case 49892: case 49893:
            case 50167: case 50545: case 50546: case 50718: case 50719:
                HitThird(t,id,set);
                break;
        }
    }
    static readonly Cue NeedBots=new("CHECK ANOMECH · pick DPS with seven standard bots");
    // AnoMech puts the player first, then the seven remaining bots in role
    // order. The missing bot identifies the selected role, not our job.
    static readonly uint[] BotJobs=[21,19,24,28,22,20,23,25];
    static readonly string[] BotNames=["Warrior","Paladin","White Mage","Scholar","Dragoon","Monk","Bard","Black Mage"];
    static int SoloSlot(uint me,Span<uint> roster)
    {
        var party=Svc.Party;
        if (me is 0 or 0xE0000000 || party.Length!=8 || party[0]?.EntityId!=me) return -1;
        roster.Clear();
        int previous=-1;
        for (int i=1;i<8;i++) {
            var bot=party[i];
            if (bot==null) return -1;
            uint id=bot.EntityId;
            if (id is 0 or 0xE0000000 || id==me || roster.Contains(id)) return -1;
            int role=Array.IndexOf(BotJobs,bot.ClassJob.RowId);
            if (role<=previous || bot.Name.ToString()!=BotNames[role]) return -1;
            roster[role]=id;
            previous=role;
        }
        int missing=roster.IndexOf(0u);
        if (missing<4) return -1;
        roster[missing]=me;
        return missing-4;
    }
    void ResolvePractice(long t,uint me)
    {
        var config=C;
        int manual=(int)config.Slot;
        if (playerId!=0 && playerId!=me || !config.AutoPracticeSlot && slot>=0 && slot!=manual) OnReset();
        if (seatAt>=0 && t-seatAt<250) return;

        Span<uint> roster=stackalloc uint[8];
        int found=SoloSlot(me,roster);
        int selected=config.AutoPracticeSlot ? found : (uint)manual<4 ? manual : -1;
        bool matched=found>=0 && selected==found;
        // Preserve an assignment across a gap, but never permission to turn.
        // Drill openers clear seatAt so each run must prove its own roster.
        if (seats.Length==4 && (found<0 && seatAt>=0 || matched && roster[4..].SequenceEqual(seats))) {
            practiceMatched=matched;
            seatAt=t;
            return;
        }
        if (slot>=0 && (slot!=selected || seats.Length==4)) OnReset();
        playerId=me;
        slot=selected;
        seatAt=t;
        practiceMatched=matched;
        if (!matched) { seats=[]; return; }
        if (seats.Length==0) seats=new uint[4];
        roster[4..].CopyTo(seats);
    }
    void DrawPracticePosition(Settings config)
    {
        // A settings preview must not change an active assignment or arm a run.
        if (BasePlayer is not { } me || me.GetRole()!=CombatRole.DPS) {
            ImGui.TextUnformatted("Join solo AnoMech as a DPS.");
            return;
        }
        Span<uint> preview=stackalloc uint[8];
        bool assigned=playerId==me.EntityId && seats.Length==4;
        int actual=assigned ? (practiceMatched?slot:-1) : SoloSlot(me.EntityId,preview);
        int current=config.AutoPracticeSlot ? (assigned?slot:actual) : (int)config.Slot;
        if ((uint)current<4) {
            ImGui.TextUnformatted("Current: "+(Dps)current);
            ImGui.TextUnformatted("Forsaken partner: "+(Dps)(current^2));
        }
        ImGui.TextUnformatted(actual<0 ? "Waiting for the seven standard solo bots." :
            actual==current ? "Solo roster matched." : "AnoMech role: "+(Dps)actual+" · check slot.");
    }
    internal static uint PartnerId(int seat,uint local,ReadOnlySpan<uint> ids)
    {
        if (seat is <0 or >3 || ids.Length!=4 || ids[seat]!=local || ids.IndexOf(local)!=ids.LastIndexOf(local)) return 0;
        uint other=ids[seat^2];
        return other!=0 && ids.IndexOf(other)==ids.LastIndexOf(other) ? other : 0;
    }
    static Forsaken.Mark ShapeOf(IPlayerCharacter pc)
    {
        int stacks=0;
        Shape mark=Shape.Missing;
        foreach (var s in pc.StatusList) {
            if (s.StatusId==5083) {
                if (stacks!=0 && stacks!=s.Param) return new(Shape.Missing,-1);
                stacks=s.Param;
            }
            // Practice gives everyone 5084; only the lockon identifies the shape.
            if (!Practice && s.StatusId is >=5084 and <=5086) {
                var shape=(Shape)(s.StatusId-5083);
                if (mark!=Shape.Missing && mark!=shape) return new(Shape.Missing,-1);
                mark=shape;
            }
        }
        return new(mark,stacks);
    }
    Cue? Towers(long t,IPlayerCharacter me)
    {
        forsaken.Update(t);
        var mine=forsaken.PersonalMarker(t,me);
        bool needsPartner=forsaken.NeedsPartner(slot,mine);
        if (forsaken.Partner==0 && (Practice || needsPartner || mine!=Shape.Missing && !forsaken.Alpha.HasValue)) {
            if (Practice) {
                forsaken.Partner=PartnerId(slot,playerId,seats);
                if (forsaken.Partner==0) return new Cue("CHECK ANOMECH · match slot and solo bots");
            }
            else forsaken.Partner=OpeningPartner();
            if (forsaken.Partner!=0 && forsaken.Partner.GetObject() is IPlayerCharacter member)
                forsaken.PartnerJob=member.ClassJob.RowId;
        }
        var partner=needsPartner?forsaken.PartnerMarker(t):Shape.Missing;
        return forsaken.Read(t,slot,mine,partner,
            Practice?LastBait.Between_last_towers:C.AfterT8,Xz(me.Position),holding);
    }

    static Vector2 Forward(float rotation) => new(MathF.Sin(rotation),MathF.Cos(rotation));
    static Vector2? P3Position(uint baseId)
    {
        Vector2? found=null;
        foreach (var obj in Svc.Objects) {
            if (obj.BaseId!=baseId) continue;
            var p=Xz(obj.Position);
            if (Vector2.DistanceSquared(p,Centre)>22*22 || !float.IsFinite(p.X) || !float.IsFinite(p.Y)) continue;
            if (found!=null) return null;
            found=p;
        }
        return found;
    }
    static float? GiantFacing()
    {
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc())
            if (npc.BaseId==19504 && (Practice || npc.HitboxRadius>20) && float.IsFinite(npc.Rotation))
                return npc.Rotation;
        return null;
    }

    // Both the actor poll and the raw cast hook fire. The packet supplies
    // ground targets; a puddle helper's own location is not the bait.
    static bool ThirdCast(uint id) => id is 50167 or 47842 or 49890 or 49891 or 47858 or 47890
        or 47881 or 47869 or 47870 or 47872 or 47891 or 47843 or 50545 or 50546 or 47846 or 47847
        or 47873 or 47852 or 47853 or 47854 or 48486 or 47887 or 47885 or 47855 or 47856
        or 47874 or 47877 or 47889 or 49752 or 49753 or 50718 or 50719;

    // AnoMech keeps damaging the floor after the emitters from shots
    // one and nine fade. Carry only those positions, never their links.
    (BlackHoles? Wave,Hole[] Seen) finalWave;
    bool CollectHoles(ref Hole[] holes,bool stomping,out float? rotation)
    {
        rotation=null;
        bool fadingLink=false;
        int count=Practice && stomping?holes.Length:0;
        if (Practice && count==0 && bh.Shot is 2 or 10) {
            foreach (var h in bh.Arena) {
                if (!bh.Faded(h.Id)) continue;
                if (count==holes.Length) Array.Resize(ref holes,11);
                holes[count++]=new(h.Id,h.Pos,0,default);
            }
        }
        foreach (var obj in Svc.Objects.OfTypeIBattleNpc()) {
            if (!stomping && obj.BaseId==19504 && (Practice||obj.HitboxRadius>20))
                rotation=Practice && rotation.HasValue ? float.NaN : obj.Rotation;
            if (obj.BaseId!=19512) continue;
            bool faded=Practice && bh.Faded(obj.EntityId);
            int i=faded || Practice && stomping?0:count;
            while (i<count && holes[i].Id!=obj.EntityId) i++;
            if (i==count) {
                if (count==holes.Length) Array.Resize(ref holes,Math.Max(11,count+1));
                count++;
            }
            var pos=Xz(obj.Position);
            if (stomping) {
                holes[i]=new(obj.EntityId,pos,0,default);
                continue;
            }
            var links=obj.GetTethers();
            var holder=links.FirstOrDefault()?.Pair as IPlayerCharacter;
            bool broken=links.Count>1 || (links.Count==1 && (holder==null || holder.IsDead));
            // An old emitter can stop being a movement obstacle before its
            // link disappears. Don't call the player free in that gap.
            if (faded && (broken || holder?.EntityId==playerId)) fadingLink=true;
            holes[i]=faded ? new(obj.EntityId,pos,0,default) :
                new(obj.EntityId,pos,broken?uint.MaxValue:holder?.EntityId??0,
                    broken || holder==null ? default : Xz(holder.Position));
        }
        if (count!=holes.Length) Array.Resize(ref holes,count);
        return fadingLink;
    }

    Hole[] StompHoles()
    {
        if (finalWave.Wave!=bh) finalWave=(bh,[]);
        CollectHoles(ref finalWave.Seen,true,out _);
        return finalWave.Seen;
    }

    void BeginStomps(long t)
    {
        if (!C.Stompies || stomps?.Active(t)==true) return;
        stomps=new(t,lastKefka??GiantFacing());
        if (Practice && bh.Shot==11 && bh.VolleysKnown) stomps.Holes=StompHoles();
    }

    void CastThird(long t,uint source,uint id,Vector2? ground,float? facing)
    {
        if (id is 50167 or 47842 or 47872 or 47891 or 50545) fifth=null;
        var actor=source.GetObject();
        Vector2? pos=actor==null?ground:Xz(actor.Position);
        facing??=actor?.Rotation;
        switch (id) {
            case 50167: case 47842:
                ClearEarly(); forsaken.Finished=true; wave.Done=true;
                if (!Practice && C.Bowels) {
                    if (battle?.Active(t)!=true) battle=new();
                    battle.Cast(t,id,pos);
                }
                break;
            case 49890: case 49891:
                if (Practice) break;
                if (C.Bowels) {
                    if (battle?.Active(t)!=true) battle=new();
                    // A charge also identifies this as the second split if a
                    // proximity-hit packet was missing during the approach.
                    if (lastCharge>=0 && t-lastCharge is >=0 and <16000) battle.Prepare(t);
                    battle.Cast(t,id,pos);
                }
                dashes=null; EndCut();
                break;
            case 47858 when !Practice:
                battle=null;
                if (elements?.Active(t)!=true) {
                    elements=new(t);
                    raisedAt=-1;
                }
                break;
            case 47890:
                elements?.Cast(t,id,pos,facing);
                break;
            case 47881:
                if (!Practice && C.Bowels && lastCharge>=0 && t-lastCharge is >=0 and <3600) {
                    cutCast=true;
                    (cutThunder??=new()).Cast(t,actor==null?null:pos);
                }
                if (battle?.Active(t)==true) battle.Cast(t,id,actor==null?null:pos);
                if (bh.Active(t) && bh.Shot is 2 or 3 or 6)
                    bh.Thunder.Cast(t,actor==null?null:pos);
                elements?.Cast(t,id,pos,facing);
                dashes?.Cast(t,id,pos,facing);
                break;
            case 47872: case 47891: case 47843:
                stale&=~Residue.Wind;
                elements=null;
                if (!C.LimitCut) break;
                if (dashes?.Active(t)!=true) dashes=new(t);
                if (id==47843) dashes.Hit(t,id,source,pos);
                else dashes.Cast(t,id,id==47872?ground:pos,facing);
                break;
            case 50545: case 50546:
                BeginBh(t,true);
                break;
            case 47869: case 47870:
                if (elements?.Active(t)==true) elements.Cast(t,id,pos,facing);
                else if (C.GiantAttacks && (bh.Active(t) || giant!=null))
                    (giant??=new()).Cast(t,id,pos,facing);
                break;
            case 47846: case 47847: case 47873: case 47852: case 47853: case 47854: case 48486:
                if (id is 47846 or 47847 && bh.Active(t)) bh.HandCast(t);
                // Only freeze the final facing; the first body slam is a
                // different teleport and must never anchor the Blizzard baits.
                if ((id==47853 || (id==47852 && bh.Shot==10)) && facing is float angle && float.IsFinite(angle))
                    lastKefka=angle;
                if (C.GiantAttacks) (giant??=new()).Cast(t,id,id==47873 && actor==null?null:pos,facing,packet:ground!=null);
                break;
            case 47887: case 47855:
                BeginStomps(t);
                stomps?.Cast(t,id,pos,facing);
                break;
            case 47885: case 47856: case 47874: case 47877: case 47889:
                stomps?.Cast(t,id,id==47885?ground:pos,facing);
                break;
            case 49752 or 49753 or 50718 or 50719 when !Practice:
                ClearThird();
                break;
        }
    }

    void HitThird(long t,uint id,ActionEffectSet set)
    {
        var actor=set.Source;
        uint source=actor?.EntityId??0;
        Vector2? pos=actor==null?null:Xz(actor.Position);
        switch (id) {
            case 50167: case 49890: case 49891:
                battle?.Hit(t,id);
                break;
            case 47858: case 47859: case 47860: case 47861: case 47862: case 47890:
                // A new Bowels application grants wind even after an earlier raise.
                if (id==47858) raisedAt=-1;
                if (elements?.Active(t)==true) {
                    elements.Hit(t,id,source,pos);
                    if (elements.Finished && C.LimitCut) dashes=new(t);
                }
                break;
            case 47884:
                if (battle is { Returning:true } && battle.Active(t)) battle.Hit(t,id);
                if (bh.Active(t) && bh.Shot is 2 or 3 or 6) bh.Thunder.Hit(t);
                elements?.Hit(t,id,source,pos);
                // Move to the second boss split only after both proximity
                // hits following Limit Cut. Earlier Thunder casts are unrelated.
                if (!Practice && C.Bowels && lastCharge>=0 && t-lastCharge is >=3600 and <12000) {
                    if (firstThunder<0) {
                        firstThunder=t;
                        // An observed hit can recover a missed cast, never both hits.
                        if (cutThunder==null) {
                            cutThunder=new();
                            cutThunder.Cast(t-5000,null);
                        }
                        cutThunder.Hit(t);
                    } else if (t-firstThunder>=1800) {
                        battle=new(); battle.Prepare(t);
                        EndCut();
                    }
                }
                break;
            case 47843: case 47844: case 47872: case 47891: case 47864: case 49892: case 49893:
                if (id==47844 && dashes?.AllCharges!=true) lastCharge=t;
                // A live reload can miss both cast starts. Only these unique
                // effects can open the sequence; a generic icon cannot.
                if (id is 47843 or 47872 or 47891 && C.LimitCut && dashes?.Active(t)!=true)
                    dashes=new(t);
                dashes?.Hit(t,id,source,pos,id==47891 && BasePlayer is { } player?Xz(player.Position):null);
                break;
            case 50545: case 50546:
                BeginBh(t,false);
                break;
            case 47871:
                elements?.Hit(t,id,source,pos);
                giant?.Hit(t,id,source,pos);
                break;
            case 47848: case 47849: case 47850: case 47851: case 47854: case 47873: case 48486:
                if (id is 47850 or 47851 && bh.Active(t)) bh.StackResolved(t);
                giant?.Hit(t,id,source,pos);
                break;
            case 47868:
                // Neither tracker may release the split on a rejected source.
                if (bh.RepeatNinth(t,source) || giant?.Hit(t,id,source,pos)==false) break;
                int before=bh.Shot;
                bool? local=null;
                if (BasePlayer is { } self) {
                    foreach (var hit in set.TargetEffects) {
                        uint who=(uint)hit.TargetID;
                        if (who==self.EntityId) { local=true; break; }
                        if (who.GetObject() is IPlayerCharacter) local=false;
                    }
                }
                bh.Fire(t,source,local);
                if (before==10 && bh.Shot==11 && bh.VolleysKnown) BeginStomps(t);
                break;
            case 47875:
                stomps?.KnockDown(t,set.Header.AnimationTargetId,Controller.GetPartyMembers());
                break;
            case 47885: case 47856: case 47857: case 47878: case 47889:
                stomps?.Hit(t,id,source,pos);
                break;
            case 49752: case 49753: case 50718: case 50719:
                ClearThird();
                break;
        }
    }

    static bool WindArena() => P3Position(19508)!=null && P3Position(19509)!=null && P3Position(0x1EC03C)!=null;

    Cue? ThirdGuide(long t,IPlayerCharacter me,bool crust,bool wind,int hero,out Hole? assignedLink)
    {
        assignedLink=null;
        if (C.Stompies && stomps?.Active(t)==true) {
            if (stomps.WatchingHoles(t)) stomps.Holes=StompHoles();
            if (stomps.FreezeDue(t) is long due)
                PreparePrompt(t,Stomps.Motion,due,tone:PromptTone.Urgent,kind:PersonalPrompt.Blizzard);
            return stomps.Read(t,slot,Xz(me.Position));
        }
        // Collect the final layout independently of tether and Giant cues.
        if (Practice && C.Stompies && bh.Shot==10 && bh.VolleysKnown && bh.Active(t) &&
            (finalWave.Wave!=bh || finalWave.Seen.Length<11)) StompHoles();
        if (!Practice && C.Bowels && battle is { Returning:true } && battle.Active(t))
            return battle.Read(t,slot,hero,Xz(me.Position));
        if (bh.Active(t) || crust || giant?.Active(t)==true) return BlackHoleGuide(t,me,crust,out assignedLink);
        if (Practice && C.LimitCut && dashes==null && wind && WindArena())
            dashes=new(t);
        if (C.LimitCut && dashes?.Active(t)==true) {
            var s=C;
            var call=dashes.Read(t,slot,me,(int)s.SmashBait,s.WindFacing || s.AutoFaceWind,raisedAt);
            if (s.AutoFaceWind && call is { Look:Vector2 direction } push) {
                // Live Vacuum's countdown ends before the wind check. The
                // same Look that drives the blue arrow gates late corrections.
                FaceBefore(t,push.Due,me,direction,holdAfterDue:!Practice);
                if (!s.WindFacing) return push with { Look=null };
            }
            return call;
        }
        if (!Practice && C.Bowels) {
            if (elements?.Active(t)==true) return elements.Read(t,slot,me,Controller.GetPartyMembers());
            if (battle?.Active(t)==true) return battle.Read(t,slot,hero,Xz(me.Position));
            // Charge eight frees the lane, not the split. A recovered first
            // hit alone isn't evidence that all eight charges have finished.
            if (firstThunder>=0 ? t-firstThunder<3200 :
                cutThunder?.Active(t)==true || dashes?.AllCharges==true && t-lastCharge<6200) {
                var here=Xz(me.Position);
                var ex=P3Position(19509);
                if (cutThunder?.Read(t,here,ex,[]) is { KeepMoving:true } escape) {
                    cutStage=null;
                    return escape;
                }
                cutStage=(cutCast || dashes?.AllCharges==true) && ex is Vector2 boss && Inside(boss) &&
                    Inside(here) && P3Position(19508) is Vector2 chaos && Inside(chaos)
                    ? Battle.Stage(slot>=2,here,chaos,boss,cutStage):null;
                long due=firstThunder>=0?firstThunder+3100:cutThunder?.Due??lastCharge+5700;
                return new(slot>=2?"THUNDER III · STAY OUT · THEN EXDEATH":"THUNDER III · STAY OUT · THEN CHAOS",
                    cutStage,Due:due,Clock:firstThunder>=0?"HIT 2":"HIT 1",KeepMoving:cutStage!=null);
            }
        }
        return null;
    }

    // Assignment collection cannot depend on which mechanic currently owns
    // the marker: the Earthquake cast and its debuffs can overlap.
    void SeedHoles(long t,int n,bool acc)
    {
        if (bh.Active(t) && (bh.Shot!=1 || bh.Invalid)) return;
        bool both=bh.Seat==0 && !acc && n is 1 or 2 &&
            Controller.GetPartyMembers().Count(p=>p.HasStatus(1604))==2;
        if (!bh.Active(t) && (acc||both)) BeginBh(t,true);
        if (bh.Active(t)) bh.Seed(n,acc,both);
    }

    // This is a personal warning, not a movement instruction. It shares
    // the banner slot with the handoff and never creates a crossing.
    bool PickupWarning(long t,bool sprint=false)
    {
        if (!C.Countdowns) return false;
        bool swap=bh.Incoming;
        long at=swap?bh.HandoffWarningAt(t):bh.PickupAt,left=at-t;
        if (left<=0 || left>(swap?10000:7000)) return false;
        bool ready=left<=(swap?5000:3000);
        PreparePrompt(t,"NEXT TETHER IN",at,sprint,ready?PromptTone.Urgent:PromptTone.Normal);
        return true;
    }

    void EdictSprint(long t,long due)
    {
        if (C.Countdowns) PreparePrompt(t,"EDICT",due,sprint:true);
        else PreparePrompt(t,"SPRINT IF READY",tone:PromptTone.Urgent);
    }

    void TetherResult(long t)
    {
        if (bh.ResultBanner(t) is string status) PreparePrompt(t,status);
    }

    void TetherNotice(long t,Vector2 here,Cue? cue,uint activeSource)
    {
        if (cue is Cue step) {
            var action=step.Action;
            // The escape or return arrow is already the entire instruction.
            if (action is TetherAction.Dodge or TetherAction.Released) return;
            if (action==TetherAction.Grab) {
                PreparePrompt(t,BlackHoles.GrabNotice(step.TetherSource!.Value),tone:PromptTone.Go);
                return;
            }
            if (action is TetherAction.Pull or TetherAction.Hold) {
                if (action==TetherAction.Hold && bh.Shot==5) {
                    PreparePrompt(t,"MOVE AFTER HIT",step.Due,step.Sprint);
                    return;
                }
                long left=step.Due-t;
                bool next=action==TetherAction.Hold && bh.Shot==1 && C.Countdowns && left is >0 and <=7000;
                if (bh.OwnedNotice(step,next) is string hold)
                    PreparePrompt(t,hold,next?step.Due:0,tone:next && left<=3000?PromptTone.Urgent:PromptTone.Normal);
                return;
            }

            bool arrived=step.To is Vector2 goal && Arrived(step,here,goal);
            if (!arrived && bh.MoveMidNow(t,step)) {
                PreparePrompt(t,"MOVE MID NOW",sprint:step.Sprint,tone:PromptTone.Go);
                // Don't move the displaced pickup clock onto the arrow.
                // A real TAKE BY deadline still belongs on its own marker.
                if (step.Clock=="IN") promptDue=step.Due;
                return;
            }
            // Only a pending handoff counts down. A partial volley must
            // keep its WAIT even if the next laser clock has already begun.
            if (bh.WaitingOnLaser(step) && PickupWarning(t,step.Sprint)) return;
            // The settling marker already says HOLD MID and the line is
            // visible. Keep NEXT for a real pass or a hidden assignment.
            if (step is {MarkerOnly:true,To:not null,PreviewId:>0} && step.PreviewId==activeSource) return;
            string? notice=action switch {
                TetherAction.WaitLaser3=>"WAIT FOR LASER 3",
                TetherAction.WaitLaser6=>"WAIT FOR LASER 6",
                TetherAction.BlockedPull=>bh.KeepNotice(),
                TetherAction.Pass=>"PASS TETHER",
                TetherAction.ClearHole=>"CLEAR HOLE NOW",
                TetherAction.NextNorth=>"NEXT NORTH", TetherAction.NextEast=>"NEXT EAST",
                TetherAction.NextSouth=>"NEXT SOUTH", TetherAction.NextWest=>"NEXT WEST",
                _=>null
            };
            if (notice!=null) {
                bool urgent=action is TetherAction.Pass or TetherAction.ClearHole;
                PreparePrompt(t,notice,sprint:step.Sprint,tone:urgent?PromptTone.Urgent:PromptTone.Normal);
                return;
            }
        }
        // After a pass an incomplete arena cannot certify the return.
        // Don't replace the missing-path warning with a completion banner.
        if (!PickupWarning(t) && (bh.Shot is not (4 or 7) || cue?.To!=null)) TetherResult(t);
    }

    Cue? BlackHoleGuide(long t,IPlayerCharacter me,bool crust,out Hole? assignedLink)
    {
        assignedLink=null;
        bool dodge=C.GiantAttacks && giant?.Active(t)==true;
        if (!dodge && (!C.Holes || (!bh.Active(t) && !crust)) &&
            !(Practice && bh.Shot==9 && bh.Active(t) && (C.GiantAttacks || C.Stompies))) return null;
        bool guide=C.Holes && bh.Active(t);
        if (guide) bh.Observe(t,me.HasStatus(5452),me.HasStatus(5453),crust);
        bool plan=guide && bh.Seat!=0 && !bh.Invalid;
        ref var holes=ref bh.Arena;
        bool fadingLink=CollectHoles(ref holes,false,out var rotation);
        var here=Xz(me.Position);
        // The first cast starts before laser 2. Don't abandon the line,
        // but leave mid as soon as both emitters fire. The second Thunder
        // starts during Despair: finish the stripe before taking its exit.
        if (guide && bh.ThunderWindow(t) && bh.VolleyFired && (bh.Shot==3 || !dodge) &&
            bh.Thunder.Read(t,here,P3Position(19509),holes,returnToMid:bh.Shot==6) is Cue thunder) {
            // Thunder bypasses the tether walk, not ownership updates.
            bh.ObserveRelease(t,playerId,holes,fadingLink);
            if (plan && !PickupWarning(t) &&
                !(C.Previews && thunder.Later is Vector2 next && PreviewReady(thunder,t,next))) TetherResult(t);
            return bh.WithTally(t,thunder);
        }
        bool solo=Practice && practiceMatched;
        bool canSprint=dodge && CanSprint(me,t);
        Cue? tether=null;
        if (guide) {
            tether=bh.Read(t,playerId,here,rotation,holes,solo,fadingLink);
            if (C.TetherSource) assignedLink=bh.AssignedLink(t,playerId);
        } else if (C.Holes && holes.Length!=0 && crust) tether=new Cue("CHECK BH · replay from Earthquake");

        // In solo practice Kefka has already turned before each Edict.
        // The model is a planning hint, never a hand or stripe confirmation.
        float? drillFacing=solo && bh.VolleysKnown && bh.Shot is 3 or 5 or 6 &&
            rotation is float angle && float.IsFinite(angle) ? angle : null;
        if (dodge && giant!.OnlyEdict(t) && bh.FinishingFifth(t,me.EntityId)) {
            // The cast can precede the hit by only 160ms. The physical
            // attachment still matters with guidance off or no assignment.
            if (!plan) return new Cue("EDICT · WAIT FOR LASER 5");
            if ((C.Previews || canSprint) && tether is {Action:TetherAction.Hold} held &&
                giant.PreviewEdict(Math.Max(t,held.Due),me,holes,drillFacing) is {To:Vector2 exit,KeepMoving:true} next) {
                tether=held with {
                    Later=C.Previews && !next.StrategyOnly?exit:null,After="AFTER HIT · EDICT",
                    PreviewAt=next.Due,Sprint=canSprint && next.Sprint
                };
            }
        } else if (dodge && giant!.Read(t,me,bh.Shot,holes,tether,previewMid:guide && bh.VolleysKnown && C.Previews,
            holdOnArrival:C.ArrivalHold,drillFacing:drillFacing,matchedSolo:solo && bh.VolleysKnown,canSprint:canSprint) is Cue overlap) {
            bool sprint=canSprint && overlap.Sprint;
            if (bh.Shot==3 && giant.Slapping(t) && (giant.Cleaving(t) || overlap.KeepMoving || overlap.To==null)) {
                // Don't count down to a tether while crossing the slap row.
                // An unverified walk gets its own ground warning, never GO.
                if (giant.Cleaving(t)) {
                    if (sprint && !overlap.StrategyOnly) EdictSprint(t,overlap.Due);
                } else if (overlap is {To:not null,KeepMoving:true,StrategyOnly:false,MarkerOnly:false})
                    PreparePrompt(t,giant.StackPrompt,sprint:sprint,tone:PromptTone.Go);
            } else if (giant.ImplosionOrFinalStack(t,bh.Shot)) {
                // The second dodge still owns the arrow. Only the actual
                // second hit may promote the role stack to MOVE NOW.
                bool verified=overlap is {To:not null,MarkerOnly:false,StrategyOnly:false};
                if (verified && giant.PrepareRoleStack(t,bh.Shot))
                    PreparePrompt(t,"DPS STACK AFTER HIT",overlap.Due,sprint,PromptTone.Urgent);
                else if (verified && giant.MovingToRoleStack(t,bh.Shot) && !Arrived(overlap,here,overlap.To!.Value))
                    PreparePrompt(t,giant.StackPrompt,sprint:sprint,tone:PromptTone.Go);
                else if (sprint) PreparePrompt(t,"SPRINT IF READY",tone:PromptTone.Urgent);
            } else if (plan && bh.ReleasedFifth(t) && overlap is {To:not null,KeepMoving:true,MarkerOnly:false})
                PreparePrompt(t,"MOVE NOW",sprint:sprint,tone:PromptTone.Go);
            else if (!plan || !PickupWarning(t,sprint && overlap.Later!=null)) {
                if (sprint && overlap.Later!=null) EdictSprint(t,overlap.Due);
                else if (plan && bh.Shot!=10 && overlap is {To:not null,KeepMoving:false,MarkerOnly:false,StrategyOnly:false})
                    TetherResult(t);
            }
            return plan?bh.WithTally(t,overlap):overlap;
        }
        if (plan) TetherNotice(t,here,tether,assignedLink?.Id??0);
        // The first hand can appear just after 15s. Its actual cast takes
        // over above; don't drop the center hold just before the tell.
        if (guide && tether==null && bh.Shot==1 && holes.Length==0 && t-bh.Start<(C.GiantAttacks?17500:15000)) {
            if (plan) return bh.Gather();
            // Thunder can finish four seconds before Earthquake assigns
            // numbers. Keep an existing safe pile, not a speculative walk.
            if (!bh.Invalid && raisedAt<0 && C.Bowels && battle?.ThunderCleared==true && BlackHoles.AtMid(here))
                return BlackHoles.HoldMid();
        }
        return tether;
    }

    void PassTo(int round,long t,bool lost)
    {
        if (Practice || transferRound>=round) return;
        transferRound=round; passAt=t;
        transfer=default;
        if (lost) transfer.Lose();
    }
    Confetti TakeTransfer(long t,int round)
    {
        if (transferRound!=round) return default;
        transferRound=0;
        if (t-passAt>(round==2?74000:55000)) return default;
        transfer.CheckDeath();
        return transfer;
    }
    void TrackCarrier(long t,float? carrier)
    {
        if (transferRound!=0) {
            // A new status can trail the first blast by several frames.
            // Never copy a lingering short timer to the following round.
            if (t-passAt>(transferRound==2?74000:55000)) transferRound=0;
            else {
                if (t-passAt<=2500) ObserveCarrier(ref transfer,carrier,transferRound==2?60:40);
                transfer.CheckDeath();
            }
        }
        if (gravity?.Active(t)==true && !gravity.Pushing) {
            // A fresh live/replay entry can begin at the statue instead of
            // the previous blast. Identify its carrier before anyone dies.
            if (gravity.WaitingForStack || gravity.NeedsCarrier(t)) ObserveCarrier(ref gravity.Trap,carrier);
            gravity.Trap.CheckDeath();
            if (gravity.Trap.Lost && gravity.WaitingForStack) PassTo(3,t,true);
        }
    }
    void ObserveCarrier(ref Confetti trap,float? carrier,float minimum=0)
    {
        if (carrier is float seconds && seconds>=minimum) trap.Carrier(playerId,playerId,last,seconds);
        if (Practice) {
            // Bots can have a party status before the character object exists.
            foreach (var bot in Svc.Party) {
                if (bot.EntityId==playerId) continue;
                var pc=bot.EntityId.GetObject() as IPlayerCharacter;
                if (pc?.GetRole()!=CombatRole.DPS && bot.ClassJob.RowId is not (22 or 20 or 23 or 25)) continue;
                if (pc!=null) foreach (var s in pc.StatusList)
                    if (s.StatusId==5078) trap.Carrier(bot.EntityId,playerId,last,s.RemainingTime);
                foreach (var s in bot.Statuses)
                    if (s.StatusId==5078) trap.Carrier(bot.EntityId,playerId,last,s.RemainingTime);
            }
        } else {
            foreach (var member in Controller.GetPartyMembers()) {
                if (member.EntityId==playerId || member.IsDead || member.GetRole()!=CombatRole.DPS) continue;
                foreach (var s in member.StatusList)
                    if (s.StatusId==5078 && s.RemainingTime>=minimum)
                        trap.Carrier(member.EntityId,playerId,last,s.RemainingTime);
            }
        }
    }
    void ObserveThunder(long t)
    {
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc())
            if (npc.CastActionId is 47775 or 47777) ThunderLine(t,npc.EntityId,Xz(npc.Position));
    }
    Cue? EarlyGuide(long t,Vector2 here,float? carrier)
    {
        ResolveStatue(t);
        if (C.Graven2 && gravity?.Active(t)==true) return gravity.Read(t,slot,here);
        if (C.Graven1 && firstTrap?.Active(t)==true) {
            if (firstTrap.WaitingForStack) {
                ObserveCarrier(ref firstTrap.Trap,carrier);
                firstTrap.Trap.CheckDeath();
            }
            if (firstTrap.NeedLines(t)) ObserveThunder(t);
            return firstTrap.Read(t,here);
        }
        if (C.Graven1 && opening?.Active(t)==true) {
            var current=opening.Read(t,slot,here,holding);
            if (C.WaveCannon && wave.Start>=0 && current is {To:not null,Later:null} fire)
                return fire with { Later=Wave.Lineup(slot), After="AFTER FIRE", PreviewAt=fire.Due };
            return current;
        }
        if (C.WaveCannon && !wave.Done && wave.Start>=0) {
            if (C.Graven1 && wave.Collecting(t)) {
                ObserveCarrier(ref wave.Trap,carrier);
                wave.Trap.CheckDeath();
            }
            if (!rosterLocked && slot is 1 or 2 && wave.Collecting(t) && !wave.Targets.Contains(playerId))
                RefreshRoster();
            return wave.Read(t,slot,playerId,seats,here,C.Graven1 && C.Previews);
        }
        return null;
    }

    void BeginFourth(long start)
    {
        ClearForLatePhase();
        fifth=null; fourth=new(start);
    }
    bool CastFourth(long t,uint source,uint id,Vector2? packet,float? rotation)
    {
        if (id==49884) {
            if (fourth==null || t-fourth.Start>5000) BeginFourth(t);
            return true;
        }
        if (fourth==null) return false;
        if (id is 47801 or 47804 or 47872 or 47891 or 50545 or 50167) {
            fourth=null;
            return false;
        }
        if (!KefkaSays.Handles(id)) return false;
        if (id is >=47906 and <=47909) {
            fourth.LockBait(t,source,id,packet);
            return true;
        }
        var obj=source.GetObject();
        Vector2? pos=obj==null?packet:Xz(obj.Position);
        if (id is 47775 or 47777 && packet is Vector2 p && Vector2.DistanceSquared(p,Centre)>400)
            pos=p;
        fourth.Cast(t,id,pos,rotation??obj?.Rotation);
        return true;
    }
    void FourthIcon(uint source,uint icon)
    {
        if (source.GetObject()?.BaseId!=18475) return;
        long t=Now();
        fourth?.Icon(t,icon);
    }
    public override void OnGainBuffEffect(uint sourceId,FFXIVClientStructs.FFXIV.Client.Game.Status status)
    {
        if (!Practice && status.StatusId==5078) {
            long at=Now();
            if (at<0 || BasePlayer is not { } self ||
                sourceId.GetObject() is not IPlayerCharacter { IsDead:false } receiver || receiver.GetRole()!=CombatRole.DPS) return;
            if (sourceId==self.EntityId) ignoreOldCarrier=false;
            if (status.RemainingTime is >0 and <=6 && !wave.Done && wave.Collecting(at) && C.Graven1) {
                wave.Trap.Carrier(sourceId,self.EntityId,at,status.RemainingTime);
                return;
            }
            // A seek or a disabled earlier guide may have missed the pass.
            // Accept only the 68s and 49s applications, not the 5s opener.
            int round=status.RemainingTime switch { >=65 and <=70=>2, >=45 and <=50=>3, _=>0 };
            if (round==0 || tele.Active(at) || round==2 && gravity?.Active(at)==true ||
                round==3 && transferRound==2 && at-passAt<60000) return;
            PassTo(round,at,false);
            if (transferRound==round) transfer.Carrier(sourceId,self.EntityId,at,status.RemainingTime);
            return;
        }
        if (fifth!=null && status.StatusId is 2902 or 2903 or 2998 or 2941) {
            long when=Now();
            if (sourceId.GetObject() is IPlayerCharacter { IsDead:false } member)
                fifth?.Status(when,member,sourceId==BasePlayer?.EntityId,status.StatusId);
            return;
        }
        if (fourth==null) return;
        long t=Now();
        if (fourth==null || !fourth.Active(t) || t-fourth.Start>65000 && status.StatusId is not (5543 or 452)) return;
        var obj=sourceId.GetObject();
        if (status.StatusId==2056 && obj!=null) fourth.Truth(t,obj.BaseId,status.Param);
        else if (obj is IPlayerCharacter { IsDead:false } pc)
            fourth.Status(t,sourceId,pc.GetRole()==CombatRole.DPS,sourceId==BasePlayer?.EntityId,status.StatusId,status.RemainingTime,gain:true);
    }
    void ObserveFourth(KefkaSays phase,long t,IPlayerCharacter me)
    {
        phase.RecoverDrops(t);
        if (!phase.Sample(t)) return;
        foreach (var npc in Svc.Objects.OfTypeIBattleNpc()) {
            if (npc.BaseId is 19507 or 19510)
                foreach (var st in npc.StatusList)
                    if (st.StatusId==2056) phase.Truth(t,npc.BaseId,st.Param);
        }
        if (me.IsDead) return;
        foreach (var st in me.StatusList) phase.Status(t,me.EntityId,true,true,st.StatusId,st.RemainingTime);
        foreach (var pc in Controller.GetPartyMembers()) {
            if (pc.EntityId==me.EntityId || pc.IsDead) continue;
            bool dps=pc.GetRole()==CombatRole.DPS;
            foreach (var st in pc.StatusList)
                phase.Status(t,pc.EntityId,dps,false,st.StatusId,st.RemainingTime);
        }
    }

    static bool FifthCast(uint id) => id is 47936 or 49471 or 49539 or 47952 or 47938
        or 49742 or 49743 or 47931 or 47932 or 47934 or 47925 or 47927 or 47928 or 47930;

    void BeginFifth(long t,uint opener)
    {
        if (fifth?.Opener==opener && t-fifth.Start<1200) return;
        if (fifth==null) {
            ClearForLatePhase();
            fourth=null;
        }
        fifth=new(opener,t);
    }

    void CastFifth(long t,uint source,uint id,Vector2? packet,float? facing)
    {
        // Each drill starts independently. A boss cast and the first helper
        // can also arrive in the opposite order on the same frame.
        if (id is 47936 or 49471 or 47952 or 47938 or 47931 or 47925) BeginFifth(t,id);
        else if (id==49539 && fifth?.Waves==null) BeginFifth(t,49471);
        else if (id==47932 && fifth?.Exas==null) BeginFifth(t,47931);
        else if (id==47930 && fifth?.End==null) { fifth=null; return; }
        if (fifth==null) return;
        if (id is 49742 or 49743) { fifth.Towers?.Cast(t,id); return; }
        if (id==47934) { fifth.Exas?.Cast(t,id,null,null); return; }
        if (id is 47925 or 47930) { fifth.End?.Cast(t,id,null); return; }
        if (id is not (49539 or 47932 or 47927 or 47928)) return;

        var actor=source.GetObject();
        Vector2? origin=actor==null?null:Xz(actor.Position);
        // Flood targets a point 20y behind the lane midpoint. The caster
        // and the packet agree on the transverse offset, not on the origin.
        if (id==49539) {
            if (packet is Vector2 p && Vector2.DistanceSquared(p,Centre) is >9 and <900 && facing.HasValue)
                fifth.Waves?.Line(t,p,facing.Value);
            else if (origin is Vector2 a && Vector2.DistanceSquared(a,Centre) is >9 and <900)
                fifth.Waves?.Line(t,a,actor!.Rotation);
        } else if (id==47932) {
            // A self-targeted cast may carry a zero location. The launch
            // helpers, unlike player destinations, always lie outside the arena.
            if (origin is Vector2 a && Vector2.DistanceSquared(a,Centre) is >400 and <1100)
                fifth.Exas?.Cast(t,id,a,facing??actor!.Rotation);
            else if (packet is Vector2 b && Vector2.DistanceSquared(b,Centre) is >400 and <1100)
                fifth.Exas?.Cast(t,id,b,facing);
        } else {
            Vector2? at=origin is Vector2 a && Inside(a)?a:packet;
            if (at is Vector2 p && Inside(p)) fifth.End?.Cast(t,id,p);
        }
    }

    Cue? FifthGuide(UltimaKefka phase,long t,IPlayerCharacter me)
    {
        if (phase.Poll(t)) {
            foreach (var status in me.StatusList) phase.Status(t,me,true,status.StatusId,sampled:true);
            int people=1;
            foreach (var member in Controller.GetPartyMembers()) {
                if (member.EntityId==me.EntityId) continue;
                people++;
                if (!member.IsDead) foreach (var status in member.StatusList) phase.Status(t,member,false,status.StatusId,sampled:true);
            }
            phase.Sampled(t,people);
        }
        ObserveTowers(phase,t);
        return phase.Read(t,slot,Xz(me.Position),C);
    }

    static void ObserveTowers(UltimaKefka phase,long t)
    {
        if (phase.ScanTowers(t)) {
            // Recover missed object effects only well inside a lit window:
            // the previous set may still be visible on the turnover frame.
            foreach (var obj in Svc.Objects)
                if (obj is IEventObj { BaseId: >=2015294 and <=2015296 } tower && tower.AnimationId==16)
                    phase.Towers!.Tower(t,tower.BaseId,Xz(tower.Position));
        }
    }

    public override void OnUpdate()
    {
        if (!drewLook) lastTurn=null;
        drewLook=false;
        prompt=PersonalPrompt.None;
        Controller.Hide();
        if (betweenPulls && Practice && BasePlayer is { IsDead:false } waiting) {
            // Limit Cut starts with wind at spawn, before the first cast.
            // A fresh status edge plus all three actors identifies a new drill.
            if (!waiting.HasStatus(1602) && !waiting.HasStatus(1603)) windClearedFor=waiting.EntityId;
            else if (windClearedFor==waiting.EntityId && WindArena()) {
                stale&=~Residue.Wind;
                betweenPulls=false;
            }
        }
        long t=Now();
        if (t<0 || BasePlayer is not { } me) return;
        if (me.GetRole()!=CombatRole.DPS) return;
        if (me.IsDead) {
            if (zone==Raid) ClearMitigation(t,"dead");
            if (!down) {
                down=true; stale=Residue.All; windClearedFor=pendingStatue=0;
                ignoreOldCarrier=true;
                drops=new();
                gravity?.LoseTethers();
                tele.LoseDrops();
                // Earthquake may start while down, before numbers go out.
                // Forfeit only a turn we actually had when we died.
                if (bh.Seat!=0 && bh.Active(t)) bh.LoseAssignment();
            }
            // Keep encounter clocks, casts, lights and world hazards. Only
            // personal evidence can be lost; a wipe still resets everything.
            if (transferRound!=0) transfer.CheckDeath(me.EntityId);
            if (!wave.Done) wave.Trap.CheckDeath(me.EntityId);
            if (firstTrap?.Active(t)==true) firstTrap.Trap.CheckDeath(me.EntityId);
            if (gravity?.Active(t)==true) gravity.Trap.CheckDeath(me.EntityId);
            if (tele.Active(t)) tele.Trap.CheckDeath(me.EntityId);
            if (forsaken.Active(t)) forsaken.OnDeath(t,me.EntityId);
            if (fourth?.Active(t)==true) {
                fourth.OnDeath(t,me.EntityId);
                ObserveFourth(fourth,t,me);
            }
            if (fifth?.Active(t)==true) ObserveTowers(fifth,t);
            Render(null,Xz(me.Position),t); return;
        }
        if (zone==Raid) ShowMitigation(t,me);
        if (fifth!=null && !fifth.Active(t)) fifth=null;
        if ((Practice || slot>=0) && fifth!=null) {
            if (Practice && !Svc.Objects.OfTypeIBattleNpc().Any(n=>n.BaseId==19511)) {
                if (t-Math.Max(arenaAt,fifth.Start)>750) OnReset();
                return;
            }
            arenaAt=t;
            Render(slot<0?NeedBots:FifthGuide(fifth,t,me),Xz(me.Position),t);
            return;
        }
        if (fourth!=null && !fourth.Active(t)) fourth=null;
        if ((Practice || slot>=0) && fourth!=null) {
            if (Practice && !Svc.Objects.OfTypeIBattleNpc().Any(n=>n.BaseId==18475)) {
                if (t-Math.Max(arenaAt,fourth.Start)>750) OnReset();
                return;
            }
            arenaAt=t;
            ObserveFourth(fourth,t,me);
            var here=Xz(me.Position);
            var s=C;
            var call=!s.KefkaSays?null:slot<0?NeedBots:fourth.Read(t,here,s.ShriekFacing || s.AutoFaceShriek,s.BombBanner);
            if (s.KefkaSays && s.BombBanner && slot>=0 && fourth.BombPrompt is { } bomb)
                PreparePrompt(t,bomb.Action,fourth.Cross.BombAt,kind:bomb.Urgent?PersonalPrompt.BombNow:PersonalPrompt.BombSoon);
            if (s.AutoFaceShriek && call is { Look:Vector2 direction } gaze) {
                // The movement clock can still be counting down to Thunder.
                FaceBefore(t,fourth.ShriekDue,me,direction,gaze.LookCos);
                if (!s.ShriekFacing) call=gaze with { Look=null, LookCos=AimCos };
            }
            Render(call,here,t);
            return;
        }
        Span<Drops.Mark> marks=stackalloc Drops.Mark[3];
        int count=0,number=0;
        bool acc=false,crust=false,trouble=false,wind=false;
        float? carrier=null;
        int hero=0;
        uint forced=0;
        foreach(var s in me.StatusList) {
            if (C.ArrowDrops && Drops.Direction(s.StatusId)>=0 && count<3)
                marks[count++]=new(s.StatusId,s.RemainingTime);
            if (s.StatusId is 1602 or 1603) wind=true;
            if (s.StatusId==4192) hero|=EpicHero;
            if (s.StatusId==4194) hero|=FatedHero;
            if (s.StatusId==1604) acc=true;
            if (s.StatusId==5454) crust=true;
            if (s.StatusId==5083) trouble=true;
            if (s.StatusId==5078) carrier=s.RemainingTime;
            if (s.StatusId is 1283 or 4894 or 2518) forced=s.StatusId;
            if (s.StatusId is >=3004 and <=3006) number=number!=0?-1:(int)s.StatusId-3003;
        }
        if (Practice) {
            windClearedFor=wind?0:me.EntityId;
            // Territory 179 hosts many scenarios. Require a DMU boss and
            // suppress attempts in other practice encounters.
            bool arena=Svc.Objects.OfTypeIBattleNpc().Any(x=>x.BaseId is 19504 or 19506 or 19508 or 19509);
            if (!arena) {
                if (arenaAt>=0 && t-arenaAt>750) OnReset();
                return;
            }
            arenaAt=t;
        }
        if (stale!=0) {
            if (!wind) stale&=~Residue.Wind;
            if (!crust && !acc && number==0) stale&=~Residue.Crust;
            if (!trouble) stale&=~Residue.Shapes;
            if (count==0 && C.ArrowDrops) stale&=~Residue.Arrows;
            if ((stale&Residue.Wind)!=0) wind=false;
            if ((stale&Residue.Crust)!=0) crust=false;
            if ((stale&Residue.Shapes)!=0) trouble=false;
            if ((stale&Residue.Arrows)!=0) count=0;
        }
        // Hero outlasts the split marker. Never infer it from the DPS slot
        // or keep a previous assignment across a status loss or raise.
        if (zone==Raid && hero is EpicHero or FatedHero && !replay && Saved.AutoHeroTarget && Svc.Condition[ConditionFlag.InCombat])
            CorrectHeroTarget(me,hero==EpicHero?Chaos:Exdeath);
        // Keep observing status edges and opening markers while the roster
        // loads. Never send an unresolved position to a mechanic.
        if (slot<0) {
            if (Practice) Render(NeedBots,Xz(me.Position),t);
            else Render(new Cue("CHECK /splatoon p"),Xz(me.Position),t);
            return;
        }
        if (C.Holes && number>0 && crust) SeedHoles(t,number,acc);
        Vector2 position=Xz(me.Position);
        if (ignoreOldCarrier) {
            if (carrier==null) ignoreOldCarrier=false;
            else carrier=null;
        }
        if (!Practice && (transferRound!=0 || gravity!=null)) TrackCarrier(t,carrier);
        Cue? output=null;
        if (C.ArrowDrops) {
            bool pendingSecond=drops.Second;
            var drop=drops.Read(t,marks[..count]);
            if (pendingSecond && drops.Complete) tele.Dropped(t,position);
            if (drops.Armed && !tele.Active(t)) {
                graven3=true;
                tele=tele.ArmDrops(t,!Practice && C.Graven3==TetherPlan.Left_right,TakeTransfer(t,3));
            }
            if (tele.Active(t)) {
                if (tele.WaitingForStack(t)) {
                    ObserveCarrier(ref tele.Trap,carrier);
                    tele.Trap.CheckDeath();
                }
                if (tele.FinalWindow(t) && !tele.HasLines) ObserveThunder(t);
                bool facingArrow=forced==0 && C.StatueFacing && Inside(position);
                output=tele.Read(t,slot,position,forced,drop,drops.Second,facingArrow);
                if (forced==0 && (facingArrow || C.AutoFaceStatue) && tele.LookToward is bool toward) {
                    var direction=StatueDirection(position,toward);
                    if (C.AutoFaceStatue) FaceBefore(t,tele.GazeDue,me,direction);
                    if (facingArrow) ShowLook(position,direction,toward?"LOOK NORTH":"LOOK SOUTH",urgent:tele.FaceNow(t));
                }
                // A quiet forced-movement frame still belongs to Tele.
                Render(output,position,t);
                return;
            }
            output=drop;
        }
        if (output==null && C.Trines && trine?.Active(t)==true) output=trine.Read(t,position,holding);
        if (output==null && C.Towers) {
            if (forsaken.Active(t)) output=Towers(t,me);
            else if (trouble && !forsaken.Finished) output=new Cue("CHECK FORSAKEN · need opening cast");
        }
        Hole? assignedLink=null;
        output??=ThirdGuide(t,me,crust,wind,hero,out assignedLink);
        if (output==null && !Practice) output=EarlyGuide(t,position,carrier);
        Render(output,position,t,assignedLink);
    }

    // All model coordinates are world X,Z. Time is in milliseconds on the active clock.
    internal static readonly Vector2 Centre = new(100,100);
    static readonly string[] Compass=["N","NE","E","SE","S","SW","W","NW"];
    internal enum TetherAction {
        None, WaitSpawn, WaitLaser3, WaitLaser6, BlockedPull, Pass, Released,
        NextNorth, NextEast, NextSouth, NextWest, Grab, Pull, Hold, Dodge, ClearHole
    }
    internal readonly record struct Cue(string Text, Vector2? To=null, Vector2? Later=null, string After="",
        long Due=0, bool KeepMoving=false, Vector2? Look=null, float Arrival=.25f, string? Clock=null,
        string? OnSpot=null, long PreviewAt=0, bool Rapid=false)
    {
        internal float LookCos { get; init; }=AimCos;
        internal Walk? Route { get; init; }
        internal bool StrategyOnly { get; init; }
        internal bool MarkerOnly { get; init; }
        internal string? WithPreview { get; init; }
        internal bool Sprint { get; init; }

        // A line can be assigned even when the crossing is not yet safe.
        internal TetherAction Action { get; init; }
        internal Vector2? TetherSource { get; init; }
        internal Vector2? Crossing { get; init; }
        internal uint HighlightId { get; init; }
        internal bool ActivePickup => Action==TetherAction.Grab;
        // The source is known, but the current instruction still owns the walk.
        internal uint PreviewId { get; init; }
        internal Vector2? PreviewCrossing { get; init; }
        internal int OwnedHits { get; init; }
        // Keep the next ring through forced travel without a walk, HOLD,
        // distance or second label. The normal preview switch still applies.
        internal static Cue? PushPreview(Vector2? next,string after="AFTER PUSH") =>
            next is Vector2 spot ? new Cue("",Later:spot,After:after) : null;
        internal Cue Via(Vector2 bend) =>
            this with { Route=new Walk(To!.Value,bend),KeepMoving=true };
        // Keep a known destination without drawing a shortcut through a live hazard.
        internal static Cue Unverified(string text,Vector2 spot,long due,bool markerOnly=false) =>
            new(text,spot,Due:due,KeepMoving:true,Rapid:true) { StrategyOnly=true,MarkerOnly=markerOnly };
    }
    // Only budget a walk against an observed deadline. At normal speed allow
    // six yalms per second, reserving 150 ms before the snapshot.
    const float WalkSpeed=.006f;
    const int SnapshotReserve=150;
    static float WalkReach(long t,long due) => due<=0?float.PositiveInfinity:Math.Max(0,due-t-SnapshotReserve)*WalkSpeed;
    // Only cross a future blast if a normal walk to the clear endpoint
    // fits, including 300 ms to react and the usual snapshot reserve.
    static bool CanWalkBefore(long t,long impact,Vector2 from,Vector2 to)
    {
        float reach=WalkReach(t+300,impact);
        return impact>t && Vector2.DistanceSquared(from,to)<=reach*reach;
    }
    static float ViaDistance(Vector2 from,Vector2 turn,Vector2 goal,float arrival) =>
        Vector2.Distance(from,turn)+Math.Max(0,Vector2.Distance(turn,goal)-arrival);
    static bool TurnAhead(Vector2 from,Vector2 turn,Vector2 goal) =>
        Vector2.DistanceSquared(from,turn)>.2f*.2f && Vector2.Dot(turn-from,goal-from)>0;
    internal static bool Inside(Vector2 p) =>
        float.IsFinite(p.X) && float.IsFinite(p.Y) && Vector2.DistanceSquared(p,Centre) < 400;
    internal static Vector2 Rotate(Vector2 v, float radians) =>
        Vector2.Transform(v, Matrix3x2.CreateRotation(radians));

    static Vector2 NearestInDisc(Vector2 from,Vector2 center,float radius)
    {
        var offset=from-center;
        float d=offset.LengthSquared();
        return d<=radius*radius?from:center+offset*(radius/MathF.Sqrt(d));
    }

    // A tiny sideways error near the source can become several yalms after
    // a radial push. Check the landing, not just distance to the setup ring.
    static Vector2? ProjectPush(Vector2 here,Vector2 origin,float push)
    {
        var away=here-origin;
        float lengthSq=away.LengthSquared();
        if (!Inside(here) || lengthSq<.25f) return null;
        var landing=here+away*(push/MathF.Sqrt(lengthSq));
        return Vector2.DistanceSquared(landing,Centre)<=19.5f*19.5f?landing:null;
    }

    // P5 body casts delimit independent mechanics. This also lets the four
    // isolated AnoMech drills run without an inferred full-fight timeline.
    internal sealed class UltimaKefka
    {
        internal readonly long Start;
        internal readonly uint Opener;
        internal readonly ChaoticFlood? Waves;
        internal readonly Celestriad? Towers;
        internal readonly Apocalypse? Exas;
        internal readonly FinalForsaken? End;
        readonly Orchestra? music;
        long nextPoll,nextScan;
        static readonly Vector2 Three=new(106,106);

        internal UltimaKefka(uint opener,long start)
        {
            Opener=opener; Start=start;
            switch (opener) {
                case 49471: Waves=new(start); break;
                case 47952: music=new(start); break;
                case 47938: Towers=new(start); break;
                case 47931: Exas=new(start); break;
                case 47925: End=new(start); break;
            }
        }

        internal bool Active(long t) => End?.Done!=true && t>=Start && t-Start<(Opener switch {
            47936=>22000,49471=>16000,47952=>28000,47938=>33000,
            47931=>28000,47925=>74000,_=>0
        });

        internal bool Poll(long t)
        {
            if (t<nextPoll || t-Start<5500) return false;
            if (Towers!=null?t-Start>12500:music?.NeedsFirst(t)!=true) return false;
            nextPoll=t+150;
            return true;
        }

        internal bool ScanTowers(long t)
        {
            if (Towers==null || t<nextScan || t-Start is not (>=8500 and <12500 or
                    >=14600 and <18500 or >=20500 and <24500)) return false;
            nextScan=t+250;
            return true;
        }

        internal void OnRaise(long t,uint me)
        {
            Towers?.OnRaise();
            music?.OnRaise(t,me);
            nextPoll=0;
        }

        internal void Sampled(long t,int people)
        {
            Towers?.Sampled(t,people);
            music?.Sampled(t,people);
        }

        internal void Status(long t,IPlayerCharacter member,bool mine,uint status,bool sampled=false)
        {
            if (status is 2902 or 2903 or 2998) Towers?.Status(t,member.EntityId,mine,status);
            if (status==2941 && music!=null && member.GetRole()!=CombatRole.Tank)
                music.First(t,member.EntityId,mine,sampled);
        }

        internal void Hit(long t,uint id,ActionEffectSet set,uint me,bool alive)
        {
            switch (id) {
                case 47951 or 49769: Waves?.Hit(t,id); break;
                case >=47938 and <=47941 or 47946 or 47947: Towers?.Hit(t,id); break;
                case 47955 or 47956 or 47957 or 50773: music?.Hit(t,id,set,me,alive); break;
                case 47932 or 47933 or 47935:
                    Exas?.Hit(t,id,set.Source is { } src?Xz(src.Position):null);
                    break;
                case >=47925 and <=47930: End?.Hit(t,id); break;
            }
        }

        internal Cue? Read(long t,int slot,Vector2 here,Settings c)
        {
            if (Waves?.Done==true || Exas?.Done==true) return c.P5Orchestra?Orchestra.Spread(slot,here):null;
            if (Waves!=null) return c.P5Flood?Waves.Read(t,here,c.FloodPlan):null;
            if (Towers is { Done:false }) return c.P5Towers?Towers.Read(t,here):null;
            if (Exas!=null) return c.P5Exaflares?Exas.Read(t,slot,here):null;
            if (End!=null) return c.P5Forsaken?End.Read(t,here):null;
            if (music is { Resolved:false })
                return c.P5Orchestra?music.Read(t,slot,here,c):null;
            // Repeater, the last tower and Flare all send DPS to 3.
            return c.P5Stacks?new Cue("HOLD · FELL FORCES · DPS STACK 3",Three,Arrival:2):null;
        }

        // Healers south: melee take the northern of each side's two
        // spreads, ranged the southern. R2 is east, just north of 3.
        sealed class Orchestra(long start)
        {
            readonly HashSet<uint> first=[],holySources=[];
            bool mine,second,clipped,firstSeen,firstLost,settledMiss;
            bool sampleMine=true,sampleOthers=true,staleMine,staleOthers;
            long settleAt;
            internal bool Resolved { get; private set; }
            static Vector2 Spot(int slot,float radius)
            {
                var direction=new Vector2((slot&1)==0?-.92388f:.92388f,slot<2?-.38268f:.38268f);
                return Centre+radius*direction;
            }
            // Each side owns half the 5y separation, plus a little room.
            // Test only our feet against the two fixed lane dividers.
            static bool InLane(int slot,Vector2 here)
            {
                var p=here-Centre;
                float side=(slot&1)==0?-p.X:p.X;
                float depth=slot<2?-p.Y:p.Y;
                return depth>=2.6f && (side-depth)*.70710678f>=2.6f;
            }
            static readonly Vector2 Regroup=new(103.5f,111),NearThree=new(104,109.75f);
            const float RegroupRadius=1.5f;
            // Shortest observed second Holy → Flare. M1 must be able to
            // reach the original disc from the actual stop, not just the dot.
            const float RegroupReach=RegroupRadius+(3468-SnapshotReserve)*WalkSpeed;
            const int FlareDue=12500,FlareLimit=FlareDue+500;
            internal static Cue Spread(int slot,Vector2 here,long due=0) =>
                new("ORCHESTRA · SPREAD",Spot(slot,10),Due:due,KeepMoving:!InLane(slot,here),Arrival:1.5f);

            internal void OnRaise(long t,uint me)
            {
                // First Holy is one snapshot. Neither a late copy of a helper
                // nor the remaining victims prove our assignment across it.
                if (second || Resolved) return;
                if (firstSeen || t-start>5900) { firstLost=true; return; }
                sampleMine=me.GetObject() is IPlayerCharacter self && !self.HasStatus(2941);
                sampleOthers=false;
            }

            internal bool NeedsFirst(long t) => !firstLost && !second && !mine && t-start is >=4800 and <=7600;

            internal void Sampled(long t,int people)
            {
                // A post-raise list is a snapshot, not a gain. Require a clean
                // baseline before Holy; direct gain and hit events stand alone.
                if (t-start<5900) {
                    if (!staleMine) sampleMine=true;
                    if (people==8 && !staleOthers) sampleOthers=true;
                } else if (sampleMine && !mine && !clipped && first.Count==3 && t>=settleAt)
                    settledMiss=true;
                staleMine=staleOthers=false;
            }

            bool Other(long t,uint target)
            {
                if (!first.Add(target)) return false;
                // Gains can precede the helper that reveals a clipped spread.
                // Wait for a fresh personal status poll after the burst settles.
                if (first.Count==3) settleAt=Math.Max(start+6200,t+150);
                return true;
            }

            internal void First(long t,uint target,bool local,bool sampled)
            {
                if (target==0 || !NeedsFirst(t)) return;
                if (sampled && local && !sampleMine) { staleMine=true; return; }
                if (sampled && !local && !sampleOthers) { staleOthers=true; return; }
                firstSeen=true;
                if (local) mine=true;
                else Other(t,target);
            }

            internal void Hit(long t,uint id,ActionEffectSet set,uint me,bool alive)
            {
                // Release on Flare, not the neighbouring Holy. A later role
                // hit can recover a lost packet only past the Flare window.
                if (id==47957 || (id==50773 && t-start>=FlareLimit)) { Resolved=true; return; }
                if (id is 47955 or 47956 && t-start>=7900) { second=true; return; }
                if (id!=47956 || !NeedsFirst(t)) return;
                firstSeen=true;
                if (!alive || me==0) { firstLost=true; return; }
                int targets=0;
                bool newVictim=false;
                foreach (var hit in set.TargetEffects) {
                    uint target=(uint)hit.TargetID;
                    if (target==me) { mine=true; return; }
                    if (target is 0 or 0xE0000000) continue;
                    targets++;
                    if (target.GetObject() is IPlayerCharacter member && member.GetRole()!=CombatRole.Tank)
                        newVictim|=Other(t,target);
                }
                // A clipped spread invalidates counting victims, not counting
                // three separate Holy helpers. A later personal hit still wins.
                if (targets>1) clipped=true;
                if (targets>0 && set.Source is { EntityId:>0 and not 0xE0000000 } helper &&
                    !holySources.Add(helper.EntityId) && newVictim) clipped=true;
            }

            internal Cue Read(long t,int slot,Vector2 here,Settings c)
            {
                bool share=c.OrchestraFinish==OrchestraPlan.Shared_Holy;
                // M1 approaches south from the northwest on either Holy.
                // The regroup depends on the plan and slot, not the first hit.
                bool lean=!share && slot!=0;
                var regroup=lean?NearThree:Regroup;
                if (second) {
                    if (t-start>=FlareLimit) return new(c.P5Stacks?"CHECK FLARE · stack 3 after explosion":
                        "CHECK FLARE · confirm explosion before leaving");
                    string call=share?"HOLD · REGROUP SOUTH · SHARE HOLY":"HOLD · REGROUP SOUTH";
                    // Allow the full diameter from the offset aim, but stop
                    // only inside the original disc, even on a retained hold.
                    bool outside=Vector2.DistanceSquared(here,Regroup)>RegroupRadius*RegroupRadius;
                    return new(call,regroup,c.P5Stacks?Three:null,"AFTER FLARE · STACK 3",start+FlareDue,
                        KeepMoving:outside,Arrival:lean?2*RegroupRadius:RegroupRadius,PreviewAt:start+FlareDue);
                }
                if (t-start>9800) return new("CHECK ORCHESTRA · confirm second hit");
                if (firstLost) return new("CHECK HOLY · assignment lost");
                bool missed=holySources.Count>=3 || settledMiss && !clipped;
                if (mine || missed) {
                    bool outerM1=mine && slot==0;
                    // The inward arrival disc overlaps the spread. Require
                    // a real step inside Kefka for the nearest-three bait.
                    bool clear=InLane(slot,here) && (mine ?
                        !outerM1 || Vector2.DistanceSquared(here,Centre)>=11.5f*11.5f &&
                            Vector2.DistanceSquared(here,Regroup)<=RegroupReach*RegroupReach :
                        Vector2.DistanceSquared(here,Centre)<=7.75f*7.75f);
                    return new(mine?"HOLY HIT · STAY OUT":"NO HOLY · BAIT IN",Spot(slot,outerM1?11.75f:mine?13:7.25f),
                        regroup,"AFTER SECOND HOLY",start+9000,KeepMoving:!clear,Arrival:1.5f,PreviewAt:start+9000);
                }
                return !clipped && first.Count<=3 && t-start<6300?Spread(slot,here,start+5900):
                    new("CHECK HOLY · hit OUT / no hit IN");
            }
        }
    }

    // The real Blizzard helpers face opposing diagonals. FFXIV heading zero
    // is south, positive towards east. One cone (or a third) is not a pair.
    internal struct Ice
    {
        int cones;
        internal void Cast(float rotation)
        {
            float eighths=rotation*(4/MathF.PI);
            int i=(int)MathF.Round(eighths);
            if (!float.IsFinite(eighths) || (i&1)==0 || Math.Abs(eighths-i)>.05f) cones|=16;
            else cones|=1<<((i&7)/2);
        }
        internal readonly bool Conflict => cones is not (0 or 1 or 2 or 4 or 8 or 5 or 10);
        internal int SafeEast => cones switch { 5=>-1,10=>1,_=>0 };
        // A single cone can already cover a cardinal or its seam. It
        // cannot tell us which way to adjust before the pair arrives.
        internal readonly bool ClearKnown(Vector2 offset) =>
            ((cones&1)==0 || offset.X < -1 || offset.Y < -1) &&
            ((cones&2)==0 || offset.X < -1 || offset.Y > 1) &&
            ((cones&4)==0 || offset.X > 1 || offset.Y > 1) &&
            ((cones&8)==0 || offset.X > 1 || offset.Y < -1);
    }
    internal enum BombRule { Unknown, None, Still, Move }

    // Use damaging helper casts for geometry. The rings describe how to
    // interpret the visible telegraphs, not a second inversion of those hits.
    internal sealed class KefkaSays(long start)
    {
        enum Step { Opening, Flood, Short, ThunderGaze, Bait1, Long, LastGaze, Bait2, End }
        // AnoMech snapshots these helpers at cast end, 300ms before effect
        // delivery. Keep previews on the handoff and release only on the hit.
        static long Snapshot(long effectAt) => effectAt-(Practice?300:0);
        struct Signs
        {
            internal int Ice,Thunder; // 1 real, 2 fake, 3 conflicting
            internal void Icon(uint icon)
            {
                if (icon is 675 or 676) Ice|=icon==675?2:1;
                if (icon is 677 or 678) Thunder|=icon==677?2:1;
            }
            // A second lie cancels the recorded lie, separately for each ring.
            static int Combine(int stored,int ring) => stored==3 || ring==3 ? 3 :
                stored==0 || ring==0 ? 0 : stored==ring ? 1 : 2;
            internal readonly Signs Release(Signs rings) => new() {
                Ice=Combine(Ice,rings.Ice), Thunder=Combine(Thunder,rings.Thunder)
            };
            internal readonly bool Conflicts(Signs actual) => (Ice|actual.Ice)==3 || (Thunder|actual.Thunder)==3;
            internal readonly string Call => (Ice,Thunder) switch {
                (1,1)=>"ICE + THUNDER REAL", (2,2)=>"ICE + THUNDER FAKE",
                (1,2)=>"ICE REAL · THUNDER FAKE", (2,1)=>"ICE FAKE · THUNDER REAL",
                _=>"CHECK MANA RINGS"
            };
        }
        struct Magic
        {
            internal Ice Ice;
            internal Thunder Thunder;
            internal Signs Tells;
            internal bool IceHit,ThunderHit;
            internal long IceDue,ThunderDue;
            internal readonly long Due => IceHit || IceDue==0 ? ThunderDue :
                ThunderHit || ThunderDue==0 ? IceDue : Math.Min(IceDue,ThunderDue);
            internal void Cast(long t,uint id,Vector2? pos,float? rotation)
            {
                switch (id) {
                    case 47768 or 47774 when rotation is float r:
                        if (IceDue==0) IceDue=Snapshot(t+5000);
                        Ice.Cast(r);
                        Tells.Ice|=id==47768?1:2;
                        break;
                    case 47775 or 47777 when pos is Vector2 p:
                        if (ThunderDue==0) ThunderDue=Snapshot(t+5000);
                        if (Thunder.Line(p)) Tells.Thunder|=id==47775?1:2;
                        break;
                }
            }
            internal void Hit(uint id)
            {
                if (id is 47768 or 47774) IceHit=true;
                if (id is 47775 or 47777) ThunderHit=true;
            }
            internal readonly bool Done => IceHit && ThunderHit;
            internal readonly bool IceConflict => Ice.Conflict || Tells.Ice==3;
            // One observed lane can still be completed. Two different lanes
            // that don't make a legal pair cannot be fixed by a later packet.
            internal readonly bool ThunderConflict => Tells.Thunder==3 ||
                (Thunder.Lines&(Thunder.Lines-1))!=0 && Thunder.Pattern<0;
            internal readonly bool ClearLines(Vector2 offset)
            {
                int lines=Thunder.Lines;
                if (lines==0) return ThunderDue==0;
                // Each observed 10y band vetoes independently; don't infer
                // the other band or the safe strip from a single helper.
                for (;lines!=0;lines&=lines-1) {
                    int i=BitOperations.TrailingZeroCount((uint)lines);
                    float across=((i<4?offset.X:-offset.X)+offset.Y)*.70710678f;
                    if (Math.Abs(across-(15-10*(i%4)))<=6) return false;
                }
                return true;
            }
            internal readonly Vector2? Pocket(bool outside) =>
                Tells.Ice==3 || Tells.Thunder==3 ? null : MagicSpots.Dodge(Ice.SafeEast,Thunder.Pattern,outside);
        }

        internal readonly long Start=start;
        internal readonly Crosses Cross=new(start);
        readonly Flood flood=new();
        Step step;
        Vector2? handoff;
        Magic opening,charged,final;
        Signs release;
        int round;
        long opened=-1,floodAt=-1,charge=-1,released=-1,thunderAt=-1,iceAt=-1;
        long endAt,nextPoll;
        long motionMarginUntil=-1;
        bool down;
        int residue,seen;
        internal long ShriekDue => step switch {
            Step.ThunderGaze=>Cross.GazeAt(1), Step.LastGaze=>Cross.GazeAt(2), _=>-1
        };
        internal bool Active(long t) => t>=Start && t-Start<130000 && (step!=Step.End || t<endAt);
        internal string Trace => $"P4={step} magic={round} {Cross.Trace} "+(step==Step.Flood ?
            flood.Trace : $"stored={charged.Tells.Ice}/{charged.Tells.Thunder} release={release.Ice}/{release.Thunder}");

        internal static bool Handles(uint id) => id is 47764 or 47765 or 47768 or 47771 or 47774 or 47775 or 47776 or 47777
            or 47780 or 47781 or 47803 or >=47892 and <=47909 or 49738 or >=50066 and <=50070
            or 50081 or 50082 or 50654;

        internal void OnDeath(long t,uint me)
        {
            if (down) return;
            down=true;
            handoff=null;
            motionMarginUntil=-1;
            flood.LoseAssignment();
            Cross.LoseAssignment(me);
        }
        internal void OnRaise(long t,uint me)
        {
            if (!down) return;
            down=false;
            nextPoll=t;
            // A list can still contain the previous life’s statuses. Each
            // family needs an empty live poll or an explicit new gain.
            residue=seen=-1;
        }
        internal bool Sample(long t)
        {
            // The eyes can die well after the application polls end, even
            // while the other Shriek or another mechanic owns the marker.
            Cross.TrackEyes(t);
            if (t<nextPoll || t-Start is <6500 or >63000) return false;
            nextPoll=t+150;
            if (!down && residue!=0) {
                residue&=seen;
                seen=0;
            }
            return true;
        }
        internal void Truth(long t,uint boss,int param)
        {
            if (boss==19510 && param is 0x461 or 0x462) Cross.Tell(t,boss,param==0x462);
            if (boss==19507 && param is 0x45F or 0x460) Cross.Tell(t,boss,param==0x460);
        }
        internal void Status(long t,uint who,bool dps,bool mine,uint id,float seconds,bool gain=false)
        {
            if (mine && down) return;
            if (mine && !gain && residue!=0) {
                int family=Crosses.Normalize(id) switch {
                    4887 or 4888 or 5541 or 5542=>1, 454 or 5464 or 1382=>2,
                    5543=>4, 5544 or 5545=>8, 5546=>16, 5547=>32, 5548=>64, _=>0
                };
                seen|=family;
                if ((residue&family)!=0) return;
            }
            if (mine && id is 4887 or 4888 or 5541 or 5542 or 454 or 5464 or 1382) {
                if (step<=Step.Flood) flood.Status(id);
            } else Cross.Status(t,who,dps,mine,id,seconds,gain);
        }
        internal void Icon(long t,uint icon)
        {
            // The release rings can arrive just before Mana Release starts,
            // while the second gaze is still active.
            long elapsed=t-Start;
            if (elapsed is >=99000 and <113000) release.Icon(icon);
            else if ((charge>=0 || elapsed>=66000) && elapsed<99000) charged.Tells.Icon(icon);
        }

        void Advance(Step next)
        {
            if (next<=step) return;
            if ((step,next) is not ((Step.Short,Step.ThunderGaze) or (Step.Bait1,Step.Long)))
                handoff=null;
            step=next;
        }
        // Anchor the three sets separately so a lost opener or repeated raw
        // and polled cast cannot shift the remaining assignments.
        int OpeningIndex(long t) => (t-Start) switch {
            >=5000 and <18000=>1, >=20000 and <33000=>2, >=35000 and <48000=>3, _=>0
        };
        void Open(long t)
        {
            int index=OpeningIndex(t);
            if (index<=round) return;
            round=index; opening=new(); opened=t;
        }
        void StartThunder(long t)
        {
            // Either the boss or the first helper can supply the cast start.
            if (thunderAt<0) thunderAt=t;
            Advance(Step.ThunderGaze);
        }
        internal void Cast(long t,uint id,Vector2? pos,float? rotation)
        {
            long age=t-Start;
            switch (id) {
                case 47892 or 47902 or 47903:
                    Cross.Cast(t,id);
                    break;
                case 47904 or 47905:
                    Cross.Cast(t,id-2);
                    break;
                case 47764:
                    Open(t);
                    break;
                case 47768 or 47774 or 47775 or 47777:
                    if (age<50000) {
                        Open(t);
                        if (round!=0 && round==OpeningIndex(t)) opening.Cast(t,id,pos,rotation);
                    } else if (age>=104000) {
                        Advance(Step.Bait2);
                        final.Cast(t,id,pos,rotation);
                    } else if (age>=66000) {
                        // Ice can start while the first donut is still live.
                        // Record the quadrant now; only the bait hit releases it.
                        if (id is 47775 or 47777) StartThunder(t);
                        else Advance(Step.Bait1);
                        charged.Cast(t,id,pos,rotation);
                    }
                    break;
                case >=50066 and <=50070 or 50081 or 50082:
                    if (step>Step.Flood) break;
                    if (floodAt<0) floodAt=t;
                    Advance(Step.Flood);
                    flood.Cast(id,pos,rotation);
                    break;
                case 47780:
                    if (charge<0) charge=t;
                    Advance(Step.Short);
                    break;
                case 50654:
                    StartThunder(t);
                    break;
                case 47765:
                    if (iceAt<0) iceAt=t;
                    Advance(Step.Bait1);
                    break;
                case 47781:
                    if (released<0) released=t;
                    Advance(Step.LastGaze);
                    break;
                case 49738 when age<110000:
                    Advance(Step.Bait1);
                    break;
                case 49738 or 47803:
                    if (step!=Step.End) { step=Step.End; endAt=t+5000; }
                    break;
            }
        }

        // A death discharges the player's pending debuffs. These effects
        // share IDs with the real hits; only the latter release our spot.
        // Use the observed expiry when possible. A missed status can still
        // recover from a hit near its own wave, never from the clock alone.
        static bool Resolves(long t,long expiry,long fallback) =>
            t-(expiry>0?expiry:fallback) is >=-800 and <=750;

        internal bool FirstShriek(long t) =>
            step<Step.Bait1 && Resolves(t,Cross.GazeAt(1),Start+79000);

        internal void Hit(long t,uint id,uint source=0)
        {
            long age=t-Start;
            switch (id) {
                case 50068 or 50069 or 50070: Advance(Step.Short); break;
                case >=47896 and <=47899:
                    // Only the short element releases a walk. Long elements
                    // share the Ice position until the Ice hit below.
                    if (step<Step.ThunderGaze && Resolves(t,Cross.ElementAt(1),Start+70000))
                        Advance(Step.ThunderGaze);
                    break;
                case 47894 or 47895:
                    if (FirstShriek(t)) Advance(Step.Bait1);
                    else if (Resolves(t,Cross.GazeAt(2),Start+103000)) Advance(Step.Bait2);
                    break;
                case 47768 or 47774 or 47775 or 47777:
                    if (age<50000) {
                        if (round==OpeningIndex(t)) opening.Hit(id);
                    } else if (age>=104000) {
                        final.Hit(id);
                    } else {
                        charged.Hit(id);
                        if (charged.IceHit) Advance(Step.LastGaze);
                        else if (age>=66000 && charged.ThunderHit) Advance(Step.ThunderGaze);
                    }
                    break;
                case >=47906 and <=47909:
                    HitBait(t,id,source);
                    break;
                case 49738 or 47803:
                    if (step==Step.End) endAt=t;
                    break;
            }
        }

         // Simultaneous helpers can all land on the same point.
        // Pair the two callbacks by caster, not proximity: an unknown cast
        // stays pending until its own location arrives.
        readonly (uint Source,Vector2? Point,bool Invalid,bool Hit)[] pools=new (uint,Vector2?,bool,bool)[8];
        int poolCount,pendingDrops,baitWave;
        uint baitAction;
        long locked;
        bool baitHit,badBait;

        // AnoMech samples feet at 87.36s and 110.07s, with Kefka Says
        // starting at 1.45s. Live placement can trail debuff expiry.
        long Placement(int wave) => Start+(Practice?(wave==2?108620:85910):(wave==2?108600:85900));

        int DropIndex(uint source)
        {
            for (int i=0;i<poolCount;i++)
                if (pools[i].Source==source) return i;
            return -1;
        }

        bool FirstImpact(long t) => Math.Abs(t-Placement(1)-5000)<=600 &&
            (Cross.BaitAt(1)>0 || iceAt>=0 || charged.IceDue>0);

        void HitBait(long t,uint id,uint source)
        {
            if (baitWave==0) {
                // A missed first lock can still hand off to the long Cross
                // on a corroborated impact. Never synthesize a final lock.
                if (step==Step.Bait1 && FirstImpact(t) && !Cross.BaitConflict(1,id))
                    Advance(Step.Long);
                return;
            }
            // An individual drop between waves can cross 100s on impact.
            // Its caster can even be reused in the real second set.
            if (badBait || step!=(baitWave==1?Step.Bait1:Step.Bait2)) return;
            long error=Math.Abs(t-locked-5000);
            int index=source==0?-1:DropIndex(source);
            if (baitHit && (index<0 || id!=baitAction || pools[index].Hit)) return;
            // A late first observation can shorten the measured cast. Only
            // its confirmed helper can use the corroborated encounter clock.
            if (error>600 && (baitWave!=1 || t>=locked+5000 || id!=baitAction || index<0 ||
                pools[index].Point==null || pools[index].Invalid || !FirstImpact(t))) return;
            if (source!=0 && index<0) {
                // A missed sibling start is plausible only on the shared
                // snapshot, with the cohort or the matching expiry as evidence.
                if (id!=baitAction || error>200 || poolCount==pools.Length ||
                    (poolCount<2 && Math.Abs(Cross.BaitAt(baitWave)-locked)>1800)) return;
            }
            if (id!=baitAction || Cross.BaitConflict(baitWave,id)) {
                badBait=true;
                return;
            }
            if (baitWave==1) Advance(Step.Long);
            else {
                // The first impact hands the clock to magic. Only retire the
                // actual helper's footprint; a sibling can still be live.
                baitHit=true;
                if (index>=0) pools[index].Hit=true;
                else if (source==0 && poolCount==1) pools[0].Hit=true;
            }
        }

        // Live spells target the ground. Only AnoMech moves the pooled
        // helper itself to the drop. Never retain a native pointer across frames.
        static unsafe Vector2? ActiveDrop(uint source,uint action,ref bool invalid)
        {
            if (source.GetObject() is not IBattleChara actor || actor.EntityId!=source) return null;
            if (Practice) {
                if (actor.BaseId!=9020) return null;
                var at=actor.Position;
                invalid=!float.IsFinite(at.Y) || !Inside(Xz(at));
                return invalid ? null : Xz(at);
            }
            if (actor.Address==0) return null;
            var cast=((FFXIVClientStructs.FFXIV.Client.Game.Character.BattleChara*)actor.Address)->GetCastInfo();
            if (cast==null || !cast->IsCasting || cast->ActionType!=1 || cast->ActionId!=action)
                return null;
            var target=cast->TargetLocation;
            var point=new Vector2(target.X,target.Z);
            invalid=!float.IsFinite(target.Y) || !Inside(point);
            return invalid ? null : point;
        }
        internal void RecoverDrops(long t)
        {
            if (pendingDrops==0 || badBait || baitHit || t-locked>=5000 ||
                step!=(baitWave==1?Step.Bait1:Step.Bait2)) return;
            for (int i=0;i<poolCount;i++) {
                ref var pool=ref pools[i];
                if (pool.Point==null && ActiveDrop(pool.Source,baitAction,ref pool.Invalid) is Vector2 p) {
                    pool.Point=p;
                    --pendingDrops;
                }
            }
        }
        internal void LockBait(long t,uint source,uint id,Vector2? pos)
        {
            int wave=t-Start<100000?1:2;
             var next=wave==1?Step.Bait1:Step.Bait2;
             if (step>next) return;
             if (baitWave!=wave) {
                 if (Math.Abs(t-Placement(wave))>1800) return;
                 Advance(next);
                 locked=t; baitWave=wave; baitAction=id; poolCount=pendingDrops=0; badBait=baitHit=false;
             } else if (baitHit || t-locked>=5000) return;
            if (source==0 || id!=baitAction || Cross.BaitConflict(wave,id)) {
                badBait=true;
                return;
            }
             bool invalid=pos is Vector2 p && !Inside(p);
             int i=DropIndex(source);
             if (i>=0) {
                 ref var pool=ref pools[i];
                 if (pos is not Vector2 seen) return; // RecoverDrops polls only unresolved helpers.
                pool.Invalid=invalid;
                if (invalid) return;
                if (pool.Point is Vector2 old) {
                    if (Vector2.DistanceSquared(old,seen)>.0025f) badBait=true;
                } else {
                    pool.Point=seen;
                    --pendingDrops;
                }
                return;
            }
            if (poolCount==pools.Length) { badBait=true; return; }
            if (invalid) pos=null;
            else pos??=ActiveDrop(source,id,ref invalid);
            pools[poolCount++]=(source,pos,invalid,false);
            if (pos==null) ++pendingDrops;
        }
        // Known hazards veto immediately, even when a different helper is
        // still pending. Never issue movement until every point is available.
        bool ClearKnown(Vector2 p,bool outside,bool arrival=false)
        {
            for (int i=0;i<poolCount;i++) {
                if (arrival && pools[i].Hit) continue;
                if (pools[i].Point is not Vector2 point) continue;
                float d=Vector2.DistanceSquared(p,point);
                if (outside?d<=6.25f*6.25f:d>=5.75f*5.75f) return false;
            }
            return true;
        }

        // An offset drop can just clip the selected magic pocket. Try one
        // perpendicular correction at the tightest edge, then verify *all*
        // actual drops and both spells. Never fan out around a blocked spot.
        Vector2? ClearEdge(Vector2 point,bool outside,int ice,int pattern)
        {
            Vector2 source=default;
            float limiting=outside?float.PositiveInfinity:0;
            for (int i=0;i<poolCount;i++) {
                if (pools[i].Point is not Vector2 drop) continue;
                float d=Vector2.DistanceSquared(point,drop);
                if (outside?d<limiting:d>limiting) {
                    limiting=d;
                    source=drop;
                }
            }
            float distance=MathF.Sqrt(limiting),radius=outside?6.7f:5.3f;
            if (Math.Abs(radius-distance)>1.5f) return null;
            var corrected=source+(point-source)*(radius/distance);
            return MagicSpots.InPocket(corrected,ice,pattern) && ClearKnown(corrected,outside)?corrected:null;
        }

        Cue? Opening(long t,Vector2? here)
        {
            if (opened>=0 && !opening.Done && t-opened<5600) {
                if (opening.Pocket(false) is Vector2 p) {
                    bool clear=here is Vector2 at && MagicSpots.InPocket(at,opening.Ice.SafeEast,opening.Thunder.Pattern);
                    return new Cue($"MAGIC {round} · ICE + THUNDER",p,Due:opening.Due,Arrival:1.5f,KeepMoving:!clear);
                }
                if (t-opened<400 && !opening.IceConflict && !opening.ThunderConflict) return null;
                return new Cue($"MAGIC {round} · CHECK ICE + THUNDER");
            }
            if (Cross.Spread(1)==true) return new Cue("SHORT SPREAD · east later");
            if (Cross.Spread(2)==true) return new Cue("LONG SPREAD · east later");
            if (Cross.Spread(1)==false && Cross.Spread(2)==false) return new Cue("BOTH STACKS · south later");
            return null;
        }

        bool ClearHandoff(Vector2 point) => step switch {
            Step.ThunderGaze=>charged.ClearLines(point-Centre),
            Step.Long=>ClearKnown(point,true) && charged.Ice.ClearKnown(point-Centre),
            Step.Bait2=>ClearKnown(point,false) && final.Ice.ClearKnown(point-Centre) && final.ClearLines(point-Centre),
            _=>false
        };

        // Retain only a destination we actually showed. It is a reference
        // at our feet, never permission to walk back or a solved HOLD.
        Cue Collecting(Cue cue,Vector2? here)
        {
            if (handoff is not Vector2 p) return cue;
            if (here is not Vector2 at || !Inside(at) || Vector2.DistanceSquared(at,p)>1.5f*1.5f ||
                !ClearHandoff(p) || !ClearHandoff(at)) {
                handoff=null;
                return cue;
            }
            return cue with { To=p,KeepMoving=true,MarkerOnly=true };
        }

        const int BombLead=5000, MotionLead=2500, StopLead=1600, BombGrace=200;
        const string StopBomb="STOP MOVING + ALL ACTIONS";
        internal (string Action,bool Urgent)? BombPrompt { get; private set; }

        static string MotionCall(bool? solo) => solo switch {
            false=>"KEEP MOVING INSIDE STACK", true=>"KEEP MOVING AT SPREAD", _=>"BOMB · KEEP MOVING"
        };

        Cue Element(int wave,long t,Vector2? here,bool overhead)
        {
            bool? solo=Cross.Spread(wave);
            var bomb=Cross.Bomb(wave);
            long left=Cross.BombAt-t;
            string suffix=overhead?"":bomb switch {
                BombRule.Still when left>StopLead=>" · stillness soon",
                BombRule.Move when left>MotionLead=>" · motion soon",
                BombRule.Move when left>=-BombGrace=>" · KEEP MOVING",
                BombRule.Unknown=>" · CHECK BOMB",
                _=>""
            };
            bool moving=bomb==BombRule.Move && left is >=-BombGrace and <=MotionLead;
            long due=bomb switch {
                BombRule.Still when left>StopLead=>Cross.BombAt-StopLead,
                BombRule.Move when left>=-BombGrace=>Cross.BombAt,
                _=>Math.Max(0,Cross.ElementAt(wave))
            };
            if (solo==null) {
                string dodge=Cross.Recovering && wave==2 && !charged.IceConflict ? charged.Ice.SafeEast switch {
                    1=>" · ICE SAFE SE / NW", -1=>" · ICE SAFE NE / SW", _=>""
                } : "";
                return new("CHECK WATER / LIGHTNING"+dodge+suffix,Due:due,KeepMoving:moving);
            }
            string call=solo.Value?"SPREAD EAST":"STACK SOUTH";
            int ice=wave==1?0:charged.Ice.SafeEast;
            if (wave==2 && (ice==0 || charged.IceConflict)) {
                bool collecting=!charged.IceConflict && (iceAt>=0?t-iceAt<400:t-Start<91400);
                var cue=new Cue(call+(collecting?" · DODGE ICE":" · CHECK ICE")+suffix,Due:due,KeepMoving:moving);
                return collecting && !moving && t<due && t-Start<91400 && baitWave==1 &&
                    pendingDrops==0 && !badBait && !Cross.BaitConflict(1,baitAction) &&
                    handoff==MagicSpots.Element(solo.Value,0) ? Collecting(cue,here) : cue;
            }
            if (wave==2 && !moving && t>=due && charged.IceDue>0) due=charged.IceDue;
            var spot=MagicSpots.Element(solo.Value,ice);
            bool safe=MagicSpots.ClearElement(here??Centre,solo.Value,ice);
            // During Motion a small strafe can graze the Ice buffer for a
            // frame. Bridge only a short dip on the correct side, never the
            // seam, another player's lane, a late Ice snapshot or a new walk.
            if (moving && here is Vector2 feet && spot is Vector2 goal &&
                Vector2.DistanceSquared(feet,goal)<=1.25f*1.25f) {
                if (safe) motionMarginUntil=t+150;
                if (safe || t<=motionMarginUntil && charged.IceDue-t>600 &&
                    MagicSpots.ClearElement(feet,solo.Value,ice,.5f))
                    return new(MotionCall(solo),goal,Due:due,KeepMoving:true) { MarkerOnly=true };
            }
            motionMarginUntil=-1;
            return new(call+(wave==2?" · DODGE ICE":"")+suffix,spot,Due:due,
                KeepMoving:moving || !safe,Arrival:MagicSpots.ElementRadius(solo.Value,ice),
                Clock:bomb==BombRule.Still && left>StopLead?"STOP IN":null);
        }

        Cue Gaze(int wave,long t,Vector2? here,bool showFacing)
        {
            bool? holder=Cross.GazeHolder(wave),real=Cross.GazeReal(wave);
            string face=real switch {
                true=>"LOOK AWAY",false=>holder==true?"FACE OTHER":"LOOK IN",_=>"CHECK FACING"
            };
            // The countdown changes only on the damaging line hit. Neither
            // deadline releases the gaze; status loss precedes the helper.
            bool thunder=wave==1 && !charged.ThunderHit;
            long gazeAt=Cross.GazeAt(wave);
            long due=thunder ? (thunderAt<0?0:thunderAt+(Practice?4700:4900)) : Math.Max(0,gazeAt);
            string clock=thunder?"THUNDER":"SHRIEK";
            int pattern=charged.Thunder.Pattern;
            if (holder==null) {
                // The two DPS spots share a Thunder strip. Escape a live
                // line at the hitbox edge without guessing a Shriek role.
                if (thunder && pattern>=0 && !charged.ThunderConflict && t<due &&
                    here is Vector2 at && Inside(at) && !charged.ClearLines(at-Centre))
                    return new("DODGE THUNDER · CHECK GAZE HOLDER · "+face,MagicSpots.ThunderLane(pattern,5.87f),
                        Due:due,Clock:clock,KeepMoving:true);
                return new("CHECK GAZE HOLDER · "+face,Due:due,Clock:clock);
            }
            float lookCos=AimCos;
            var look=showFacing && real is bool away && here is Vector2 from ?
                Cross.GazeLook(wave,from,away,out lookCos) : null;
            var p=MagicSpots.Gaze(wave,holder.Value,pattern);
            string spot=holder.Value?"SOUTH INSIDE":"SOUTH OUTSIDE";
            if (p==null || wave==1 && charged.ThunderConflict) {
                bool collecting=thunder && !charged.ThunderConflict && (thunderAt>=0?t-thunderAt<400:t-Start<73400);
                string role=holder.Value?"GAZE INSIDE":"GAZE OUTSIDE";
                // The short element hit gives us about three seconds before
                // Thunder. The DPS side and hitbox role are already known;
                // neither the diagonal nor a safe HOLD is known yet.
                if (collecting && thunderAt<0 && t-Start<73000 && t<gazeAt &&
                    Cross.Bomb(1)!=BombRule.Unknown && here is Vector2 at && Inside(at)) {
                    var stage=MagicSpots.SouthGaze(holder.Value);
                    if (!holder.Value && Cross.Spread(1)==false && handoff is Vector2 stack &&
                        Vector2.DistanceSquared(at,stack)<=1.5f*1.5f) stage=stack;
                    return new Cue("SET UP "+spot+" · "+face,stage,KeepMoving:true,Look:look) {
                        MarkerOnly=Vector2.DistanceSquared(at,stage)<=(stage==handoff?1.5f*1.5f:1),LookCos=lookCos
                    };
                }
                var cue=new Cue((collecting?role:"CHECK THUNDER")+" · "+face,Due:due,Look:look,Clock:clock) { LookCos=lookCos };
                return collecting && t-Start<73400 && t<gazeAt && !holder.Value && real.HasValue &&
                    Cross.Spread(1) is bool east && handoff==MagicSpots.Element(east,0) ? Collecting(cue,here) : cue;
            }
            bool mid=real.HasValue && Cross.CanBait(wave) && Cross.BaitAt(wave)>gazeAt && !Cross.BaitConflict(wave);
            // Only our feet and the live Thunder strip affect arrival. The
            // other eyes determine the facing arrow, never the movement dot.
            var feet=(here??Centre)-Centre;
            var south=wave==2?Vector2.UnitY:.70710678f*new Vector2(pattern<2?-1:1,1);
            bool clear=feet.Y>.15f && Vector2.Dot(feet,south)>1 &&
                (holder.Value?feet.LengthSquared()<5.5f*5.5f:feet.LengthSquared()>6.5f*6.5f) &&
                (!thunder || MagicSpots.ClearThunder(feet,pattern));
            return new(spot+" · "+face,p,mid?Centre:null,mid?"AFTER GAZE":"",
                Due:due,Look:look,Clock:clock,KeepMoving:!clear,Arrival:1.5f,PreviewAt:gazeAt) { LookCos=lookCos };
        }

        // A verified exit can cross a delayed circle if the entire walk
        // fits before the first snapshot. Otherwise only leave, never re-enter.
        bool CircleBlocks(long t,long impact,Vector2 from,Vector2 to)
        {
            if (baitWave==1 && charged.IceDue>0) impact=Math.Min(impact,charged.IceDue);
            if (CanWalkBefore(t,impact,from,to)) return false;
            for (int i=0;i<poolCount;i++) {
                if (pools[i].Hit) continue;
                var drop=pools[i].Point!.Value;
                float d=Vector2.DistanceSquared(from,drop);
                // Inside the blast we still need an exit. In the clearance
                // margin, allow only a walk that never gets any closer.
                if (d<6*6 || Vector2.Dot(from-drop,to-from)>=0) continue;
                if (d<=6.25f*6.25f || BlackHoles.Segment(drop,from,to)<=6.25f) return true;
            }
            return false;
        }

        Cue CircleEscape(long t,long snapshot,Vector2? here,string call)
        {
            var exit=Centre+new Vector2(5.65f);
            if (here is not Vector2 at || !Inside(at) || ClearKnown(at,true) ||
                !ClearKnown(exit,true) || CircleBlocks(t,snapshot,at,exit)) return new(call,Due:snapshot);
            return new(call,exit,Due:snapshot,KeepMoving:true);
        }

        const string FinalSetup="FINAL ICE + THUNDER · WAIT";

        Cue? Bait(long t,int wave,Vector2? here,bool overhead)
        {
            bool? predicted=Cross.Out(wave);
            bool last=wave==2;
            var verdict=charged.Tells.Release(release);
            bool? spread=Cross.Spread(2);
            if (baitWave!=wave) {
                // Conflicting shape tells cannot change a confirmed mid
                // placement. They still veto the exit and its preview.
                if (Cross.BaitAt(wave)<0 && Cross.BaitConflict(wave)) return new("CHECK BAIT · conflicting tells");
                if (!Cross.CanBait(wave)) return new(last && released>=0 ?
                    "CHECK BAIT · "+verdict.Call : "CHECK BAIT · confirm drop");
                long dropAt=Placement(wave);
                long due=Practice?dropAt:Cross.BaitAt(wave);
                // Stop pointing at mid as the drop locks. The cast can arrive
                // a few frames later, before the first direction is available.
                long elapsed=t-dropAt;
                if (elapsed>=400 || (due>0 && t>due+1800)) return new("CHECK BAIT · confirm drop");
                if (elapsed>=0) return last && handoff==Centre ? new Cue(FinalSetup) : null;
                string plan=predicted switch { true=>" → OUT",false=>" → STAY IN",_=>" · check circle / donut" };
                string spell=Cross.Fire(wave) switch { true=>"FIRE",false=>"WATER",_=>"BAIT" };
                if (last && released>=0 && (t-released>=400 || verdict.Ice!=0 && verdict.Thunder!=0))
                    plan+=" · "+verdict.Call;
                Vector2? preview=!last && predicted==true && spread is bool solo?MagicSpots.Element(solo,0):null;
                return new("STACK MID · "+spell+plan,Centre,preview,"AFTER DROP",Math.Max(0,due),
                    PreviewAt:dropAt);
            }
            if (badBait || Cross.BaitConflict(wave,baitAction)) return new("CHECK BAIT · conflicting drops");
            for (int i=0;i<poolCount;i++)
                if (pools[i].Invalid) return new("CHECK BAIT · confirm drops");
            // Typed casts can lead their position packets. All helpers share
            // the first lock's budget, including ones that join a solved drop.
            if (pendingDrops!=0 && (t-locked>=400 || baitHit)) return new("CHECK BAIT · confirm drops");
            if (pendingDrops!=0 && Cross.Recovering) return null;
            bool outside=baitAction is 47906 or 47909;
            long hitAt=locked+5000,snapshot=Snapshot(hitAt);
            if (!last) {
                if (t-locked>5600) return new("CHECK ICE + SECOND STACK / SPREAD");
                string nextBomb=overhead?"":Cross.Bomb(2) switch {
                    BombRule.Still=>" · NEXT BOMB: STILL",
                    BombRule.Move=>" · NEXT BOMB: MOTION",
                    _=>""
                };
                if (outside && spread==null)
                    return pendingDrops!=0?null:CircleEscape(t,snapshot,here,"OUT · CHECK NEXT STACK / SPREAD"+nextBomb);
                int ice=charged.Ice.SafeEast;
                bool east=spread==true;
                string call=outside?(east?"OUT · EAST":"OUT · SOUTH"):"INSIDE DONUT";
                // A donut can preview the assigned cardinal before Ice starts.
                // Once collecting cones, wait for the pair before showing the nudge.
                bool cardinal=!outside && iceAt<0 && charged.IceDue==0;
                if (charged.IceConflict) call+=" · CHECK ICE";
                Vector2? next=!charged.IceConflict && spread is bool solo && (ice!=0 || cardinal)?
                    MagicSpots.Element(solo,ice):null;
                // The drop owns this step. Only a real clip can displace the
                // cardinal; a later Ice tell normally changes just the preview.
                var p=outside?MagicSpots.Element(east,0)!.Value:Centre;
                if (!ClearKnown(p,outside)) {
                    if (!outside || pendingDrops!=0) return new("CHECK BAIT · verify drops");
                    if (next is not Vector2 shared || !ClearKnown(shared,true))
                        return CircleEscape(t,snapshot,here,(east?"OUT · CHECK EAST SPREAD":"OUT · CHECK SOUTH STACK")+nextBomb);
                    p=shared;
                }
                if (pendingDrops!=0) return null;
                if (outside && here is Vector2 from && CircleBlocks(t,snapshot,from,p))
                    return Cue.Unverified(call+" · CHECK PATH"+nextBomb,p,snapshot,markerOnly:true);
                bool clear=here is Vector2 at && ClearKnown(at,outside);
                float arrival=.6f;
                if (outside && next is Vector2 adjusted) {
                    float radius=MagicSpots.ElementRadius(east,ice);
                    bool overlap=clear && here is Vector2 feetNow &&
                        Vector2.DistanceSquared(feetNow,adjusted)<=radius*radius && MagicSpots.ClearElement(feetNow,east,ice);
                    if (p==adjusted) {
                        // A clipped cardinal forced us to use the joint spot.
                        clear=overlap;
                        arrival=radius;
                        next=null;
                    } else if (overlap) {
                        // Keep the circle clock and cardinal, but never send
                        // a safe stack or spread back onto the Ice seam.
                        arrival=Vector2.Distance(p,adjusted)+radius;
                    }
                }
                string after=next==null?"":east?"NEXT · SPREAD":"NEXT · STACK";
                return new(call+nextBomb,p,next,after,snapshot,KeepMoving:!clear,Arrival:arrival,PreviewAt:hitAt);
            }
            if (t-locked>6300) return new("CHECK FINAL MAGIC");
            if (verdict.Conflicts(final.Tells)) return new("CHECK MANA · conflicting tells");
            bool missedDonut=!outside && (here is not Vector2 feet || !ClearKnown(feet,false));
            string current=outside?"OUT · ICE + THUNDER":
                missedDonut?"MOVE IN · ICE + THUNDER":"IN · ICE + THUNDER";
            if (final.Pocket(outside) is not Vector2 safe) {
                // A known drop can exclude our feet even before the remaining
                // helpers arrive. No direction until both spells are solved.
                if (missedDonut) return new("CHECK DONUT OVERLAP · FINAL ICE + THUNDER",Due:snapshot);
                // AnoMech locks the bait ~560ms before it reveals the spell
                // geometry. Don't send the player OUT in an unknown direction
                // or call a center HOLD that the next packet will revoke.
                bool collecting=t-locked<1000 && (released<0 || t-released<7400);
                if (!collecting || final.IceConflict || final.ThunderConflict)
                    return new(outside?"CIRCLE · CHECK FINAL ICE + THUNDER":"DONUT · CHECK FINAL ICE + THUNDER",Due:snapshot);
                if (pendingDrops!=0) return null;
                var cue=new Cue(FinalSetup,Due:snapshot);
                return !outside && !baitHit && !final.IceHit && !final.ThunderHit && t<snapshot &&
                    locked-Placement(2)<400 ? Collecting(cue,here) : cue;
            }
            int quadrant=final.Ice.SafeEast,pattern=final.Thunder.Pattern;
            var goal=ClearKnown(safe,outside)?safe:ClearEdge(safe,outside,quadrant,pattern);
            if (goal==null) return new("CHECK FINAL · verify drops");
            if (pendingDrops!=0) return null;
            // Keep the verified joint destination, even if a spent drop
            // required an edge correction. Only live drops can veto arrival.
            bool hold=here is Vector2 pos && MagicSpots.InPocket(pos,quadrant,pattern) && ClearKnown(pos,outside,arrival:true);
            string text=final.Done?(baitAction<=47907?"FIRE":"WATER"):
                baitHit?"FINAL ICE + THUNDER":current;
            long deadline=final.Done?snapshot:baitHit?final.Due:Math.Min(snapshot,final.Due);
            if (outside && here is Vector2 fromDrop && CircleBlocks(t,Math.Min(snapshot,deadline),fromDrop,goal.Value))
                return Cue.Unverified(text+" · CHECK PATH",goal.Value,deadline,markerOnly:true);
            return new(text,goal,Due:deadline,Arrival:1.5f,KeepMoving:!hold);
        }

        internal Cue? Read(long t,Vector2? here=null,bool showFacing=true,bool showBomb=false)
        {
            BombPrompt=null;
            if (step==Step.End || (final.Done && baitHit)) return null;
            // The bomb has its own source cast and expiry. Prepare while
            // the current assignment still owns the movement marker.
            long left=Cross.BombAt-t;
            if (Cross.BombAt>0 && left is >=-BombGrace and <=BombLead) {
                int wave=Cross.BombWave;
                switch (Cross.Bomb(wave)) {
                    case BombRule.Still:
                        bool stop=left<=StopLead;
                        BombPrompt=(stop?StopBomb:"BOMB · PREPARE TO STOP",stop);
                        if (stop) return new Cue(StopBomb,Due:Cross.BombAt);
                        break;
                    case BombRule.Move:
                        bool move=left<=MotionLead;
                        bool assigned=step==(wave==1?Step.Short:Step.Long);
                        string action=move?MotionCall(assigned?Cross.Spread(wave):null):"BOMB · PREPARE TO MOVE";
                        BombPrompt=(action,move);
                        // The element can resolve just before the bomb. Keep
                        // the motion call but don't pull back to a spent spot.
                        if (move && !assigned) return new Cue(action,Due:Cross.BombAt,KeepMoving:true);
                        break;
                    case BombRule.Unknown when left<=MotionLead:
                        return new Cue("CHECK BOMB · STILL OR MOTION",Due:Cross.BombAt);
                }
            }
            if (step==Step.Opening) return Opening(t,here);
            // If a hit callback is late, don't keep sending players to an
            // expired position. A timer alone never certifies an AOE is safe.
            long age=t-Start;
            if (step==Step.Flood) {
                if (t-floodAt>6000) return new Cue("CHECK FLOOD · confirm beams");
                bool? spread=Cross.Spread(1);
                long hitAt=floodAt+5500,snapshot=Snapshot(hitAt);
                var f=flood.Read(t-floodAt<400,here,spread) with { Due=snapshot };
                return f.To.HasValue && spread is bool east ?
                    f with { Later=MagicSpots.Element(east,0), After="AFTER FLOOD", PreviewAt=hitAt } : f;
            }
            bool overhead=showBomb && BombPrompt!=null;
            if (step is Step.Short or Step.Long) {
                int wave=step==Step.Short?1:2;
                long due=Cross.ElementAt(wave);
                if (due>0?t>due+2400:age>(wave==1?72000:98000)) {
                    handoff=null;
                    return new Cue("CHECK ELEMENTS · confirm hits");
                }
                var element=Element(wave,t,here,overhead);
                if (wave==1) handoff=element.To;
                return element;
            }
            if (step is Step.ThunderGaze or Step.LastGaze) {
                int wave=step==Step.ThunderGaze?1:2;
                long due=Cross.GazeAt(wave);
                if (due>0?t>due+750:age>(wave==1?81000:105000)) return new Cue("CHECK GAZE · confirm hit");
                return Gaze(wave,t,here,showFacing);
            }
            var bait=Bait(t,step==Step.Bait1?1:2,here,overhead);
            if (step==Step.Bait1)
                handoff=baitWave==1 && baitAction is 47906 or 47909 ? bait?.To : null;
            else if (baitWave!=2 && bait is { To:Vector2 mid })
                handoff=mid; // Keep mid across the brief packet gap at placement.
            return bait;
        }
    }

    internal static class MagicSpots
    {
        // Thunder's inner safe strip has 0 < Side * (Hand * X + Z) / sqrt(2) < 10.
        static int Hand(int thunder) => thunder<2?1:-1;
        static int Side(int thunder) => thunder%2==0?1:-1;

        internal static bool ClearThunder(Vector2 offset,int thunder)
        {
            float across=Side(thunder)*(Hand(thunder)*offset.X+offset.Y)*.70710678f;
            return across is >1 and <9;
        }

        internal static bool InPocket(Vector2 here,int ice,int thunder)
        {
            var feet=here-Centre;
            return Math.Abs(feet.X)>1 && Math.Abs(feet.Y)>1 && ice*feet.X*feet.Y>0 &&
                feet.LengthSquared()<19*19 && ClearThunder(feet,thunder);
        }

        internal static Vector2? Dodge(int ice,int thunder,bool outside)
        {
            if (ice is not (-1 or 1) || thunder is <0 or >3) return null;
            int hand=Hand(thunder);
            // In the unmirrored strip, follow the diagonal if Ice permits it.
            // Otherwise split the angle between the Thunder edge and the Z axis.
            Vector2 spot=ice==hand ? new Vector2(outside?5.65f:2)
                : outside ? new(-3.25f,8) : new(-1.5f,3.75f);
            return Centre+Side(thunder)*new Vector2(hand*spot.X,spot.Y);
        }

        internal static Vector2 SouthGaze(bool holder) => Centre+new Vector2(0,holder?2:8);
        internal static Vector2? Gaze(int wave,bool holder,int thunder)
        {
            if (wave==2) return SouthGaze(holder);
            if (wave!=1 || thunder is <0 or >3) return null;
            return ThunderLane(thunder,holder?2.2f:8);
        }

        // One line south along the edge, offset into the safe strip.
        internal static Vector2 ThunderLane(int thunder,float along)
        {
            float inset=Side(thunder)*1.25f;
            return Centre+.70710678f*new Vector2(Hand(thunder)*(inset-along),inset+along);
        }

        internal static float ElementRadius(bool spread,int ice) =>
            !spread?1.25f:(Practice || ice!=0)?.25f:.9f;

        internal static bool ClearElement(Vector2 at,bool spread,int ice,float seamMargin=.75f)
        {
            if (ice==0) return true;
            var feet=at-Centre;
            var across=Element(!spread,ice)!.Value-Centre;
            return ice*(spread?feet.Y:feet.X)>=seamMargin &&
                Vector2.DistanceSquared(feet,across)>9.25f*9.25f &&
                Vector2.DistanceSquared(feet,-across)>9.25f*9.25f;
        }

        internal static Vector2? Element(bool spread,int ice)
        {
            if (ice is <-1 or >1) return null;
            // R6 hitbox + 3y reach in live; follow the bots' longer cross in practice.
            float reach=Practice?12:8.75f, step=ice*(Practice?1:1.5f);
            return Centre+(spread?new Vector2(reach,step):new Vector2(step,reach));
        }
    }
    internal struct FireTell
    {
        int orb,shown;
        internal void Icon(uint id)
        {
            if (id is 673 or 674) orb|=id==673?1:2;
            if (id is 127 or 128) shown|=id==127?1:2;
        }
        internal bool Seen => orb!=0 || shown!=0;
        internal bool Conflict => orb==3 || shown==3;
        internal bool? Stack => orb is 1 or 2 && shown is 1 or 2 ? (shown==2) ^ (orb==1) : null;
        internal string Trace => $"fire={orb} marker={shown}";
    }
    // Latch through status expiry. Different remote IDs agree on our
    // lineup, but cannot identify a holder for death or pass detection.
    internal struct Confetti
    {
        uint holder;
        bool conflict,mine,other;
        internal uint Holder => conflict?0:holder;
        internal long Seen { get; private set; }
        internal long Due { get; private set; }
        internal void Carrier(uint id,uint me,long t=0,float remaining=0)
        {
            if (id==0) return;
            if (holder!=0 && holder!=id) conflict=true;
            if (Lost) { Lost=false; Due=0; }
            holder=id; Seen=t;
            if (id==me) mine=true;
            else other=true;
            if (mine && other) Due=0;
            else if (Due==0 && remaining is >0 and <120)
                Due=t+(long)Math.Round(remaining*1000d);
        }
        internal bool? Mine => mine==other?null:mine;
        internal bool Lost { get; private set; }
        internal void CheckDeath(uint dead=0)
        {
            if (Holder!=0 && (Holder==dead || Holder.GetObject() is IPlayerCharacter { IsDead:true })) Lose();
            if (dead!=0) Pushed=dpsHit=false;
        }
        internal void Lose()
        {
            if (conflict) return;
            holder=0;
            mine=other=false;
            Lost=true;
        }

        bool dpsHit;
        internal bool Pushed { get; private set; }
        internal bool CanLeave => Mine==true && dpsHit && !Pushed;
        internal void Impact(ActionEffectSet set,uint me)
        {
            if (Pushed) return;
            // Both stacks use 47783. A DPS caught with the supports is
            // not proof that our stack went off. For an immediate release,
            // require a whole, nonempty DPS packet within our 6y blast.
            Vector2? origin=!dpsHit && Mine==true && me==Holder &&
                me.GetObject() is IPlayerCharacter { IsDead:false } self ? Xz(self.Position) : null;
            bool nearby=false;
            foreach (var target in set.TargetEffects) {
                uint id=(uint)target.TargetID;
                if (id==me && me!=0) { Pushed=true; return; }
                if (origin is not Vector2 at) continue;
                if (id.GetObject() is not IPlayerCharacter { IsDead:false } pc ||
                    pc.GetRole()!=CombatRole.DPS || !(Vector2.DistanceSquared(at,Xz(pc.Position))<=36))
                    origin=null;
                else nearby=true;
            }
            if (nearby && origin.HasValue) dpsHit=true;
        }
        internal string Trace => conflict?"conflict":Lost?"lost":holder==0?"unknown":mine?"self":"other";
    }

    // Real line pairs: even/odd lanes in each of the two diagonal orientations.
    // Each bit identifies one distinct helper origin. Duplicate hooks do not add lanes.
    internal struct Thunder
    {
        static readonly Vector2[] Origins=[new(24.75f,-3.54f),new(17.68f,-10.61f),
                                          new(10.61f,-17.68f),new(3.54f,-24.75f)];
        internal int Lines;
        internal bool Line(Vector2 pos)
        {
            var p=pos-Centre;
            int offset=p.X<0?4:0;
            p.X=Math.Abs(p.X);
            for (int i=0;i<4;i++)
                if (Vector2.DistanceSquared(p,Origins[i])<.25f) {
                    Lines|=1<<(i+offset); return true;
                }
            return false;
        }
        internal int Pattern => Lines switch { 5=>0,10=>1,80=>2,160=>3,_=>-1 };
    }

    // P5 Chaotic Flood. BossMod: two 40x10 strips per hit. AnoMech: the
    // helper stands halfway down the strip; the packet points at its back.
    internal sealed class ChaoticFlood(long start)
    {
        const int WaveDelay=6050, Step=1020, Window=400;
        long firstWave=start+100+WaveDelay;
        Vector2 first,second;
        readonly float[] edge=new float[4];
        int tight;
        bool throughSecond;
        int landed,rejected;
        Cue? current;
        internal bool Done => landed==4;

        // A bad later tell rules out turns using that wave, not the
        // already measured opening stack. Discard any cached preview.
        void Reject(int tick)
        {
            rejected|=1<<tick;
            current=null;
        }

        internal void Line(long t,Vector2 pos,float rotation)
        {
            long elapsed=t-start;
            if (elapsed<0 || elapsed>3700) return;
            int tick=(int)((elapsed+400)/Step);
            if (tick>=4) return;
            if ((rejected&(1<<tick))!=0) return;
            var dir=Forward(rotation);
            if (!(Math.Abs(dir.X) is >.68f and <.74f)) { Reject(tick); return; }

            // Project ACROSS the lane, so either origin works. The inner
            // strip (5y) hits its side of mid; the far strip (15y) is on
            // the opposite side. Either identifies the same safe half.
            var normal=new Vector2(Math.Sign(dir.Y),-Math.Sign(dir.X));
            float offset=Vector2.Dot(pos-Centre,normal)/MathF.Sqrt(2);
            float distance=Math.Abs(offset);
            if (!(distance is >=4.5f and <=5.5f or >=14.5f and <=15.5f) ||
                !(Math.Abs(Vector2.Dot(pos-Centre,dir))<21)) {
                Reject(tick); return;
            }
            var safe=normal*(offset>0==distance>10 ? 1 : -1);
            // Waves 3 and 4 invert 1 and 2. Validate any later telegraphs
            // against the route; never let them replace a missing opener.
            ref var side=ref ((tick&1)==0 ? ref first : ref second);
            if (tick>=2 ? side!=-safe : side!=default && side!=safe) { Reject(tick); return; }
            if (side==default) {
                if (tick==0) firstWave=t+WaveDelay;
                side=safe;
                if (Vector2.Dot(first,second)!=0) { Reject(0); return; }
            }
            // Only the near strip can reach the 5y disk around mid. Bound
            // its real edge on the snapped axis over that disk, retaining the
            // stricter of packet and actor observations. Don't widen on skew.
            if (distance<10) {
                var axis=new Vector2(dir.Y,-dir.X);
                float actual=Math.Abs(Vector2.Dot(pos-Centre,axis));
                float sweep=5*Vector2.Distance(axis,normal/MathF.Sqrt(2));
                bool skew=actual<4.5f || sweep>.1f;
                float before=edge[tick];
                int precise=tight;
                if (skew) tight|=1<<tick;
                float margin=skew?5.25f:5.5f;
                edge[tick]=Math.Max(before,Math.Max(.5f,margin-actual+sweep)*MathF.Sqrt(2));
                if (before!=edge[tick] || tight!=precise) current=null;
            }
        }

        internal void Hit(long t,uint id)
        {
            if (Done || t<start || t-start>=10000 || id!=49769) return;
            // 47951 precedes the hazards. Either strip's 49769 confirms the
            // current wave; its twin is too early for the next window. Never
            // count a later pair as both a missing release and its own.
            long delta=t-(firstWave+landed*Step);
            if (landed>0 && delta < -Window) return;
            if (Math.Abs(delta)>Window) { Reject(0); return; }
            landed++;
            current=null;
        }

        static string Mark(Vector2 v) => v.X<0?"D":v.X>0?"B":v.Y<0?"A":"C";

        Vector2 Side(int wave) => wave switch { 0=>first, 1=>second, 2=>-first, _=>-second };
        // Keep a further .4y on both diagonals beyond the measured safe
        // margins. A far strip alone cannot justify moving closer to mid.
        float Radius(int i) => Math.Max((tight&(1<<i))!=0 || edge[i]==0?2.8f:2,edge[i]+.6f);
        Vector2 Spot(int turn)
        {
            int other=(turn+1)%4;
            return (Side(turn)+Side(other))*(.5f*Math.Max(Radius(turn),Radius(other)));
        }

        bool Valid(int turn) => (rejected&((1<<turn)|(1<<((turn+1)%4))))==0;
        bool Confirmed(int turn) => edge[turn]>0 && edge[(turn+1)%4]>0;

        Cue Plan(int turn,long due)
        {
            var spot=Spot(turn);
            bool wait=throughSecond && landed==0;
            bool canTurn=landed<3 && Valid(turn+1);
            string action=wait?" · through 2":!canTurn?"":first.X*second.Y>0?" · CW":" · CCW";
            // A far strip identifies the assignment but not the near edge.
            // Don't certify a stop or preview an unmeasured overlap.
            if (!Confirmed(turn))
                return Cue.Unverified($"FLOOD {landed+1} · STACK {Mark(spot)}{action} · CHECK LANES",Centre+spot,due,markerOnly:true);
            bool preview=!wait && canTurn && Confirmed(turn+1);
            var next=preview?Spot(turn+1):default;
            string stack=$"HOLD · FLOOD {landed+1} · STACK {Mark(spot)}";
            return new(stack+action,Centre+spot,
                preview?Centre+next:null,preview?$"After wave {landed+1}{action} {Mark(next)}":"",due,
                Arrival:(tight&((1<<turn)|(1<<((turn+1)%4))))!=0?.25f:2,PreviewAt:due,Rapid:true) { WithPreview=preview?stack:null };
        }

        internal Cue? Read(long t,Vector2 here,FloodRoute plan=FloodRoute.Hold_through_second)
        {
            long elapsed=t-start;
            if (Done || elapsed<0 || elapsed>=10000) return null;
            long due=firstWave+landed*Step;
            if (!Valid(0) || t>due+Window) return new Cue("CHECK FLOOD · confirm lanes");
            if (first==default || second==default)
                return elapsed<1600?null:new Cue("CHECK FLOOD · confirm lanes");

            // Both routes start on the same overlap, but only one previews
            // a turn there. Changing cadence must invalidate even that cue.
            bool hold=Practice || plan==FloodRoute.Hold_through_second;
            int turn=hold?Math.Max(0,landed-1):landed, other=(turn+1)%4;
            if (!Valid(turn)) return new Cue("CHECK FLOOD · confirm lanes");
            if (current is not Cue cue || throughSecond!=hold) {
                throughSecond=hold;
                current=cue=Plan(turn,due);
            }
            if (cue.StrategyOnly) return cue;
            var feet=here-Centre;
            bool safe=feet.LengthSquared()<25 &&
                Vector2.Dot(feet,Side(turn))>edge[turn] && Vector2.Dot(feet,Side(other))>edge[other];
            return safe?cue:cue with { KeepMoving=true };
        }
    }

    internal sealed class Flood
    {
        bool? whiteWound,beyond;
        bool badStatus,badCast;
        uint visual;
        Vector2? forward,white,black,edge,whiteDir,blackDir,edgeDir;
        internal string Trace => $"whiteWound={whiteWound} beyond={beyond} flood={visual} forward={Point(forward)} white={Point(white)} black={Point(black)} conflict={badStatus}/{badCast}";

        internal void LoseAssignment()
        {
            whiteWound=beyond=null;
            badStatus=false;
        }

        internal void Status(uint id)
        {
            // A GC3 lie flips both the lethal color and who must take it.
            // Either pair of icons therefore reads the same way.
            if (id is 4887 or 4888 or 5541 or 5542) {
                bool light=id is 4887 or 5541;
                badStatus|=whiteWound.HasValue && whiteWound!=light;
                whiteWound=light;
            } else if (id is 454 or 5464 or 1382) {
                bool death=id!=454;
                badStatus|=beyond.HasValue && beyond!=death;
                beyond=death;
            }
        }

        void Heading(Vector2 dir)
        {
            if (forward is Vector2 old && Vector2.Dot(old,dir)<.995f) badCast=true;
            forward??=dir;
        }
        void Origin(Vector2 p)
        {
            var inward=Centre-p;
            float distance=inward.Length();
            if (distance is >=17 and <=24) Heading(inward/distance);
            else badCast=true;
        }
        internal void Cast(uint id,Vector2? pos,float? rot)
        {
            if (id is 50066 or 50067 or 50081 or 50082) {
                badCast|=visual!=0 && visual!=id;
                visual=id;
            } else if (id is not (50068 or 50069 or 50070)) return;

            if (rot is float r) {
                if (!float.IsFinite(r)) badCast=true;
                else {
                    var dir=Forward(r);
                    Heading(dir);
                    if (id==50068) whiteDir??=dir;
                    if (id==50069) blackDir??=dir;
                    if (id==50070) edgeDir??=dir;
                }
            }
            if (pos is not Vector2 p) return;
            if (id is not (50068 or 50069)) {
                // Neo and Edge of Death start on the same radius.
                if (id==50070) edge??=p;
                Origin(p);
                return;
            }
            ref var helper=ref (id==50068?ref white:ref black);
            if (helper is Vector2 old) {
                badCast|=Vector2.DistanceSquared(old,p)>1;
                return;
            }
            helper=p;
            if (white is Vector2 w && black is Vector2 b) Origin((w+b)*.5f);
        }

        // Helpers originate 9.5y either side of Neo. Their cast IDs are the
        // actual hits, even if the boss showed the opposite colors.
        bool Lane(Vector2? source,Vector2 right,int color,ref int whiteSide)
        {
            if (source is not Vector2 p) return true;
            var offset=p-Centre;
            float x=Vector2.Dot(offset,right);
            float depth=Vector2.Dot(offset,new Vector2(right.Y,-right.X));
            if (!(MathF.Abs(x) is >=7 and <=12 && depth is >=17 and <=24)) return false;
            int side=Math.Sign(x)*color;
            if (whiteSide!=0 && whiteSide!=side) return false;
            whiteSide=side;
            return true;
        }
        // Edge is 2y wide, Antilights are 21y wide and extend 47y forward.
        // The visual alone fixes the nominal split; actual helpers can put
        // the overlap or the far edge closer than that. Keep a yalm clear.
        static bool Beam(Vector2 here,Vector2? origin,Vector2 dir,bool wanted,float inset)
        {
            if (origin is not Vector2 from) return true;
            var offset=here-from;
            float x=MathF.Abs(Vector2.Dot(offset,new Vector2(dir.Y,-dir.X)));
            float depth=Vector2.Dot(offset,dir);
            return wanted ? x<9.5f-inset && depth>1+inset && depth<46-inset : x>11.5f+inset;
        }
        bool Settled(Vector2 here,Vector2 across,int side,bool needWhite,float inset=0)
        {
            var feet=here-Centre;
            if (!(feet.LengthSquared()<(19-inset)*(19-inset) && Vector2.Dot(feet,across)>2+inset)) return false;
            var dir=forward!.Value;
            var line=edgeDir??dir;
            return side*Vector2.Dot(here-(edge??Centre),new Vector2(line.Y,-line.X))>2+inset &&
                Beam(here,white,whiteDir??dir,needWhite,inset) && Beam(here,black,blackDir??dir,!needWhite,inset);
        }
        internal Cue Read(bool collecting=false,Vector2? here=null,bool? spread=null)
        {
            if (badStatus || whiteWound==null || beyond==null) return new("CHECK FLOOD · wound + Field/Beyond");
            bool needWhite=whiteWound==beyond;
            string call=needWhite?"FLOOD · WHITE":"FLOOD · BLACK";
            // Local +X is east when Neo is north. Only invert the fake visual.
            int whiteSide=visual switch { 50066 or 50082=>-1,50067 or 50081=>1,_=>0 };
            if (!badCast && forward is Vector2 dir) {
                Vector2 right=new(dir.Y,-dir.X);
                if (!Lane(white,right,1,ref whiteSide) || !Lane(black,right,-1,ref whiteSide))
                    return new("CHECK FLOOD · conflicting beams");
                if (whiteSide!=0) {
                    int side=needWhite?whiteSide:-whiteSide;
                    var across=right*side;
                    // Use the next assigned cross if it also takes this
                    // color. Otherwise stand in the middle of our lane.
                    var to=Centre+8*across;
                    float radius=1.5f;
                    if (spread is bool solo && MagicSpots.Element(solo,0) is Vector2 next &&
                        Settled(next,across,side,needWhite,.35f)) {
                        to=next;
                        radius=MagicSpots.ElementRadius(solo,0);
                    } else if (!Settled(to,across,side,needWhite,.35f)) return new("CHECK FLOOD · conflicting beams");
                    return new(call,to,KeepMoving:!Settled(here??Centre,across,side,needWhite),Arrival:radius);
                }
            }
            if (!badCast && collecting) return new(call);
            return new(needWhite?"CHECK FLOOD · need WHITE hit":"CHECK FLOOD · need BLACK hit");
        }
    }

    // Both groups use 47783. Record feet even on a support-only packet:
    // absence from its list says nothing about a subsequent 14y slide.
    struct ConfettiLanding
    {
        internal long? First { get; private set; }
        long hit,since;
        Vector2? launch,forecast;
        Vector2 sample;
        bool complete,settled;

        // Remember only an on-time lineup preview. A support-only packet
        // hides it until the personal hit, which can arrive a frame later.
        internal void Forget() => forecast=null;
        internal void Expect(long t,in Cue cue)
        {
            if (forecast!=cue.Later) forecast=PreviewInTime(cue,t)?cue.Later:null;
        }
        internal Vector2? Sliding(in Confetti trap,Vector2 here,out Vector2 from)
        {
            from=launch.GetValueOrDefault();
            return trap.Pushed && trap.Mine==false && Inside(from) && Inside(here)?forecast:null;
        }

        internal bool Impact(long t,ActionEffectSet set,IPlayerCharacter? me,ref Confetti trap)
        {
            if (trap.Pushed) return false;
            bool released=trap.CanLeave || trap.Lost || settled && trap.Mine==true;
            if (me?.IsDead==true) me=null;
            if (me!=null) trap.Impact(set,me.EntityId);
            if (First!=null && !trap.Pushed) return false;
            if (released || settled || complete) forecast=null;
            // The first blast anchors the next snapshot. A late personal
            // packet restarts only the motion gate. Don't lose the start of
            // an ongoing slide, but resample someone already free to walk.
            First??=t;
            if (me!=null) {
                var feet=Xz(me.Position);
                if (released || launch is not Vector2 at || Vector2.DistanceSquared(feet,at)<2*2) launch=feet;
            }
            hit=t;
            since=-1;
            complete=settled=false;
            return true;
        }

        // A resurrection teleport is not evidence of a 14y slide. A later
        // personal hit still starts the normal motion gate in Impact().
        internal void OnRaise()
        {
            forecast=null;
            if (First==null) return;
            launch=null;
            complete=settled=false;
            since=-1;
        }

        internal bool Ready(long t,Vector2 here,in Confetti trap,out bool resumed)
        {
            resumed=false;
            if (complete || trap.CanLeave) return true;
            if (!Inside(here)) return false;
            if (t-hit<730) return false;
            if (launch==null && !trap.Pushed) return complete=true;
            var from=launch??=here;
            float travel=Vector2.DistanceSquared(here,from);
            if (settled) {
                if (t==since) return true;
                // A short stop can be stale. Reopen only on renewed outward
                // motion faster than sprint, not a correction across mid.
                float walk=Math.Max(1.5f,(t-since)*.009f);
                if (Vector2.DistanceSquared(here,sample)<=walk*walk ||
                    travel<=Vector2.DistanceSquared(sample,from)) {
                    if (t-since>=200) { sample=here; since=t; }
                    return true;
                }
                resumed=true;
                settled=false;
                since=-1;
            }
            if (travel>=13.5f*13.5f) return complete=true;
            // A stationary holder is normally left behind. Without a
            // confirmed DPS blast this release is still reversible.
            if (!trap.Pushed && trap.Mine==true && travel<=.25f*.25f) {
                since=t; sample=here;
                return settled=true;
            }

            // A slightly short landing can settle normally. For a missing
            // hit or partial displacement require fresh still frames *after*
            // the delayed-slide window. A personal hit at launch isn't a miss.
            if (travel<12*12 && (t-hit<2000 || trap.Pushed && travel<2*2)) {
                since=-1;
                return false;
            }
            if (since<0 || Vector2.DistanceSquared(here,sample)>.2f*.2f) {
                since=t; sample=here;
                return false;
            }
            if (t-since<150) return false;
            forecast=null;
            since=t; sample=here;
            return settled=true;
        }
    }

    // The tower impacts, not Confetti's status (which passes twice), anchor
    // this window. The same Ice and Thunder casts occur in other Graven sets.
    internal sealed class FirstTrap(long start)
    {
        internal Confetti Trap;
        internal Ice Ice;
        internal Thunder Thunder;
        ConfettiLanding landing;
        Vector2 goal;
        int landed;
        internal bool Active(long t) => t>=start && t-start<9700 && (landing.First is not long push || t-push<4400);
        internal static Vector2 Lineup(bool mine) => new(mine?108:105,100);
        internal bool WaitingForStack => landing.First==null;
        internal bool NeedLines(long t) => Thunder.Pattern<0 && t-start>=2000;
        internal string Trace => $"confetti1={Trap.Trace} ice={Ice.SafeEast} lines={Thunder.Lines}";
        internal void OnRaise()
        {
            landing.OnRaise();
            landed=0;
        }
        internal void Knockback(long t,ActionEffectSet set,IPlayerCharacter? me)
        {
            if (WaitingForStack && t-start is <0 or >=5500) return;
            if (landing.Impact(t,set,me,ref Trap)) landed=0;
        }
        Vector2? Preview(bool mine,Vector2 lineup)
        {
            if (Ice.SafeEast==0 || Thunder.Pattern<0) return null;
            // Only a real landing can change the nominal 14y west push.
            return Dodge(mine?lineup:lineup-14*Vector2.UnitX,mine?1:-1);
        }

        Vector2 Normal => new Vector2(Thunder.Pattern<2?1:-1,1)*(Thunder.Pattern%2==0?.70710678f:-.70710678f);

        // Mirror one set of spots into the actual Ice quadrant. When two
        // bands are possible, don't cross a strip from an outer landing.
        Vector2 Dodge(Vector2 at,int side)
        {
            var signs=new Vector2(side,Ice.SafeEast*side);
            var normal=Normal*signs;
            bool outer=Vector2.Dot(at-Centre,Normal)<-10;
            Vector2 spot=(normal.X>0,normal.Y>0) switch {
                (true,true)=>new(8,2),
                (false,false)=>new(12,5),
                (true,false)=>outer?new(1.5f,18):new(8,2),
                (false,true)=>outer?new(18,1.5f):new(3,5.5f)
            };
            return Centre+spot*signs;
        }
        bool Safe(Vector2 here)
        {
            var feet=here-Centre;
            if (feet.X*landed<=1 || feet.Y*landed*Ice.SafeEast<=1 || feet.LengthSquared()>=19*19) return false;
            float lane=Vector2.Dot(feet,Normal);
            return lane is >1 and <9 or >-19 and <-11;
        }
        internal Cue? Read(long t,Vector2 here)
        {
            if (landing.First is not long push) {
                if (t-start>4800 || Trap.Mine is not bool mine) {
                    landing.Forget();
                    if (t-start<500) return null;
                    return new(t-start>4800 || Trap.Lost?"CHECK PUSH · ICE + THUNDER":"CHECK CONFETTI 1 · DPS EAST");
                }
                var lineup=Lineup(mine);
                // The push can beat the status timer. Gate the first display
                // against the earlier deadline, not the movement countdown.
                long pushBy=Trap.Due>0?Math.Min(Trap.Due,start+3600):start+3600;
                // Opposite lateral errors add up over the 14y push. Keep the
                // usual east/west arrival slack, never extra drift across it.
                var cue=new Cue(mine?"CONFETTI 1 · EAST OUT":"CONFETTI 1 · EAST IN",
                    lineup,Preview(mine,lineup),"AFTER PUSH",Trap.Due,
                    KeepMoving:MathF.Abs(here.Y-lineup.Y)>.15f,PreviewAt:pushBy);
                landing.Expect(t,cue);
                return cue;
            }
            bool ready=landing.Ready(t,here,in Trap,out bool resumed);
            if (resumed) landed=0;
            if (!ready) {
                if (t>=push+3900 || Ice.SafeEast==0 || Thunder.Pattern<0 ||
                    landing.Sliding(in Trap,here,out var from) is not Vector2 next) return null;
                // Don't steer from moving feet. A reversed slide or a near-full
                // landing in a different band can only withdraw the forecast.
                if (here.X>from.X+2 || Vector2.DistanceSquared(here,from)>=12*12 &&
                    (here.X>99.5f || Dodge(here,-1)!=next)) return null;
                return Cue.PushPreview(next);
            }
            int side=landed;
            if (side==0) {
                if (Math.Abs(here.X-100)<.5f) return new("CHECK ICE + THUNDER");
                side=here.X>100?1:-1;
            }
            if (!Inside(here) || Ice.SafeEast==0 || Thunder.Pattern<0) return new("CHECK ICE + THUNDER");
            if (landed==0) {
                landed=side;
                goal=Dodge(here,side);
            }
            return new("ICE + THUNDER",goal,Due:push+3900,KeepMoving:!Safe(here),Arrival:19);
        }
    }

    internal sealed class Drops
    {
        internal readonly record struct Mark(uint Id,float Seconds);
        // Indices follow the clockwise perimeter, starting with the west edge.
        internal static int Direction(uint id) => id switch {
            4876 or 5079 => 0, 4878 or 5081 => 1, 4877 or 5080 => 2, 4879 or 5082 => 3, _ => -1
        };
        static Vector2 Spot(int d, int i) => d switch {
            0 => new(88,112-6*i), 1 => new(88+6*i,88),
            2 => new(112,88+6*i), _ => new(112-6*i,112)
        };
        int stage;
        internal bool Armed => stage is 1 or 2;
        internal bool Complete => stage is 3 or 4;
        internal bool Second => stage==2;
        uint shortId, longId;
        long firstAt, secondAt, seen, finished, singleAt=-1;
        Vector2 first, second;
        // An effect can precede the next poll by seconds, or arrive after
        // a corroborated expiry (stage 3). Only its first packet sets the clock.
        internal bool Burst(long t)
        {
            if (stage==1 && Math.Abs(t-firstAt)<950) stage=2;
            else if (stage is 2 or 3 && Math.Abs(t-secondAt)<950) {
                stage=4; finished=t; return true;
            }
            return false;
        }
        internal Cue? Read(long t, ReadOnlySpan<Mark> list)
        {
            var check = new Cue("CHECK ARROWS · both timers");
            if (list.Length!=1) singleAt=-1;
            if (Complete) {
                if (t-finished<2200) return new Cue("BOTH DROPPED · leave tile for stack");
                stage=0;
            }
            if (stage!=0 && t-secondAt>=950) stage=0;
            if (list.Length>2) { stage=0; return check; }
            foreach (var m in list)
                if (!float.IsFinite(m.Seconds) || m.Seconds<0 || m.Seconds>15 || Direction(m.Id)<0)
                    { stage=0; return check; }
            if (list.Length==2) {
                var a=list[0]; var b=list[1];
                if (a.Seconds>b.Seconds) (a,b)=(b,a);
                int da=Direction(a.Id), db=Direction(b.Id), gap=(db-da+4)%4;
                // Matching arrows CAN have the same status ID. Timers identify their order.
                if (gap==2 || Math.Abs(b.Seconds-a.Seconds-3)>0.8) { stage=0; return check; }
                if (stage==0) {
                    (first,second)=gap switch {
                        0 => (Spot(da,1),Spot(db,2)),
                        1 => (Spot(da,3),Spot(db,0)),
                        _ => (Spot(da,0),Spot(db,3))
                    };
                    firstAt=t+(long)(1000*a.Seconds); secondAt=t+(long)(1000*b.Seconds);
                    shortId=a.Id; longId=b.Id; stage=1;
                }
                if (shortId!=a.Id || longId!=b.Id || Math.Abs(t+1000*b.Seconds-secondAt)>900) {
                    stage=0; return check;
                }
                seen=t;
            } else if (list.Length==1) {
                if (stage==0) {
                    if (singleAt<0) singleAt=t;
                    return t-singleAt<400?null:check;
                }
                var b=list[0];
                bool continuation=b.Id==longId && Math.Abs(t+1000*b.Seconds-secondAt)<750;
                // Losing one status early is not a drop. Let the snapshot win, with
                // a short expiry fallback only if the observed second timer agrees.
                if (continuation) {
                    seen=t;
                    if (stage==1 && t>=firstAt+160) stage=2;
                } else if (b.Id!=shortId && b.Id!=longId) return check;
            } else {
                if (stage==0) return null;
                // Only a recently observed, matching second countdown can
                // corroborate expiry. A stale pair and elapsed time cannot.
                if (stage==2 && t>=secondAt+160) {
                    if (t-seen>=800) return new("CHECK DROP 2 · confirm before moving");
                    stage=3; finished=t; return new Cue("BOTH DROPPED · leave tile for stack");
                }
            }
            if (stage==1 && t>firstAt+700) return new Cue("CHECK DROP 1 · confirm before moving");
            if (stage==2 && t>secondAt+700) return new Cue("CHECK DROP 2 · confirm before moving");
            return stage==1 ? new Cue("DROP 1 · hold for burst",first,second,"AFTER DROP 1",Due:firstAt,PreviewAt:firstAt)
                            : new Cue("DROP 2 · hold for burst",second,Due:secondAt);
        }
    }

    // Only a validated pair arms the drop/stack/tether sequence. The Tele
    // opener alone can recognize later world tells, never personal drops.
    internal sealed class Tele(long start=-1,bool sideBySide=false)
    {
        long opener=-1, dropped=-1, will=-1, magic=-1, eyeAt=-1, fireAt=-1;
        internal static Tele FromCast(long t) => new() { opener=t };
        // Pair validation can wait for priorities. Start the personal clock
        // now, retaining only this opener's pre-gaze anchor for recovery.
        internal Tele ArmDrops(long t,bool side,Confetti trap) => new(t,side) {
            Trap=trap, opener=opener>=0 && t-opener is >=0 and <22000 ? opener : -1
        };
        internal Confetti Trap;
        ConfettiLanding landing;
        FireTell fire;
        Thunder thunder;
        bool eyeDone,eyeHit,thunderHit;
        uint firstLine,secondLine;
        int eye,resolvedLines;
        Vector2? dropPoint,fireSpot;
        int fireRole=-1;
        TileRoute? route;
        internal string Trace => $"carrier={Trap.Trace} sideBySide={sideBySide} eye={eye} {fire.Trace} lines={thunder.Lines}";
        // The opener's independent world tells survive a lost pair or burst,
        // even when the eye callback itself is the first event after a gap.
        bool FinalOnly(long t) => dropped<0 && opener>=0 && t-opener>=22000;
        internal bool Active(long t) => (magic<0 || t-magic<6600) &&
            (FinalOnly(t) ? t-opener<42000 : start>=0 && t>=start && t-start<39000 &&
                (dropped<0?t-start<12000:t-dropped<27500));
        internal bool WaitingForStack(long t) => !FinalOnly(t) && landing.First==null && will<0;
        internal void LoseDrops()
        {
            if (dropped>=0) return;
            // A death can also retain the validated pair clock on a late join.
            if (opener<0) opener=start;
            start=-1;
        }
        internal void OnRaise()
        {
            landing.OnRaise();
            route=null; fireSpot=null; dropPoint=null;
        }
        internal void Dropped(long t,Vector2? point=null,bool burst=false)
        {
            if (dropped>=0 && !burst || !Active(t) || FinalOnly(t)) return;
            dropped=t; dropPoint??=point;
        }
        internal void Knockback(long t,ActionEffectSet set,IPlayerCharacter? me)
        {
            if (!Active(t) || dropped<0 || will>=0 || landing.First==null && t-dropped is <2500 or >=7500) return;
            landing.Impact(t,set,me,ref Trap);
        }
        internal void Will(long t)
        {
            if (Active(t) && dropped>=0 && t-dropped is >=8000 and <14500 && will<0) will=t;
        }
        internal bool FinalWindow(long t) => Active(t) && (FinalOnly(t)?t-opener>=27000:dropped>=0 && t-dropped>=14500);
        internal void Magic(long t) { if (FinalWindow(t) && magic<0) magic=t; }
        internal void Eye(long t,uint id)
        {
            if (!Active(t) || !FinalOnly(t) && (dropped<0 || t-dropped<9500) || eyeDone || id is not (2015166 or 2015167)) return;
            if (eyeAt<0) eyeAt=t;
            eye|=id==2015166?1:2;
        }
        internal bool? LookToward => !eyeDone && eye is 1 or 2 ? eye==2 : null;
        internal void EyeResolved(long t,uint prop)
        {
            if (FinalWindow(t) && LookToward==(prop==2015167)) eyeDone=true;
        }
        internal bool EyeHit(long t)
        {
            if (eyeHit || !FinalWindow(t)) return false;
            eyeDone=eyeHit=true;
            return true;
        }
        internal void Icon(long t,uint id)
        {
            if (!FinalWindow(t)) return;
            fire.Icon(id);
            if (fireAt<0 && fire.Seen) fireAt=t;
        }
        internal void Line(long t,uint source,Vector2 pos)
        {
            int before=thunder.Lines;
            if (!FinalWindow(t) || !thunder.Line(pos)) return;
            Magic(t);
            if (before==thunder.Lines) return;
            if (before==0) firstLine=source;
            else secondLine=source;
        }
        internal void ThunderHit(long t,uint source)
        {
            if (!FinalWindow(t) || magic<0) return;
            // One real hit advances the clock. Only both observed casters
            // resolving can retire their strips; Fire and the gaze remain.
            thunderHit=true;
            if (source is 0 or 0xE0000000) return;
            if (source==firstLine) resolvedLines|=1;
            else if (source==secondLine) resolvedLines|=2;
        }
        internal bool HasLines => thunder.Pattern>=0;
        // Rows correspond to the four distinguishable line pairs. Columns are
        // M1, M2, R1, R2 and the shared DPS stack. Ranged stay on their cardinal
        // unless covered. Move the stack just clear of the lethal strip near 1.
        static readonly Vector2[][] Spots=[
            [new(100.52f,101.93f),new(95.41f,107.41f),new(100,82),new(82,100),new(91.17f,91.17f)],
            // R2's southwest gap is a straight step south from outside D.
            // Leave 4.48y to the wall and 7.22y to the nearer Thunder axis.
            [new(94,94),new(92.59f,104.59f),new(106,82),new(85,104),new(94,94)],
            [new(92.59f,95.41f),new(94,106),new(100,82),new(82,94),new(91.88f,96.12f)],
            [new(95.41f,92.59f),new(101.93f,99.48f),new(94,82),new(82,100),new(96.12f,91.88f)]
        ];
        string Gaze => eyeDone?"":eye switch {
            1=>" · LOOK AWAY FROM STATUE",2=>" · FACE STATUE",
            0 when magic<0 && !fire.Seen=>"",_=>" · CHECK EYE"
        };
        // The statue winds up before Mystery Magic. The Fire hit is later
        // than both the real lines and the eye, so keep the spot after turning.
        internal long GazeDue => !eyeDone && eyeAt>=0 ? eyeAt+(Practice?9880:9900) : 0;
        // Allow a full GCD to face, even while the movement clock still
        // counts down to Thunder. Do not advance the actual eye or Fire hit.
        internal bool FaceNow(long t) => LookToward.HasValue && t>=GazeDue-2500;
        static Cue Watch(long due,string gaze,string clock="GAZE") => new("WATCH FIRE + THUNDER"+gaze,Due:due,Clock:clock);
        Cue Final(long t,int slot,Vector2 here,bool forced,bool facingArrow)
        {
            // Keep the same gaze call while the orb, marker and two helpers
            // arrive. The second signal must not restart the missing-packet grace.
            bool waiting=(fireAt<0 || t-fireAt<400) && (magic<0 || t-magic<400);
            // Arrive for the line snapshot, turn for the eye, stay for Fire.
            // AnoMech resolves the 5s cast at 4.70s, before effect delivery.
            // Changing clocks never releases the position or hides the eye.
            long due=GazeDue;
            string clock="GAZE";
            if (magic>=0) {
                long lines=magic+(Practice?4700:5000);
                if (!thunderHit && !eyeDone && t<lines && (due==0 || lines<due)) {
                    due=lines; clock="THUNDER";
                } else if (due==0) {
                    due=magic+(Practice?5780:5900); clock="FIRE";
                }
            }
            string gaze=facingArrow?"":Gaze;
            bool? stack=fire.Stack;
            if (stack==null && (!HasLines || Spots[thunder.Pattern][slot]!=Spots[thunder.Pattern][4]))
                return waiting?Watch(due,gaze,clock):new Cue("CHECK FIRE"+gaze,Due:due,Clock:clock);
            string call=stack switch { true=>"STACK NW",false=>"SPREAD",_=>waiting?"FIRE NW":"CHECK FIRE" };
            if (!HasLines)
                return waiting?Watch(due,gaze,clock):new Cue((forced?"":call+" · ")+"CHECK THUNDER"+gaze,Due:due,Clock:clock);
            if (forced) return Watch(due,gaze,clock);
            route??=new();
            if (!Inside(here) || !route.Observe(false)) return new Cue("CHECK TILES"+gaze,Due:due,Clock:clock);
            int role=stack switch { true=>4,false=>slot,_=>-1 };
            if (fireRole!=role || fireSpot is not Vector2 saved || !route.SafeToHold(saved)) {
                fireRole=role;
                fireSpot=FireSeat(role<0?slot:role);
                // A live tile can separate even two nominally identical seats.
                // Retain a correction only if both assignments would choose it.
                if (role<0 && fireSpot is Vector2 shared && shared!=Spots[thunder.Pattern][slot] && shared!=FireSeat(4))
                    fireSpot=null;
            }
            if (fireSpot is not Vector2 end)
                return new Cue((stack switch { true=>"CHECK STACK",false=>"CHECK SPREAD",_=>"CHECK FIRE" })+gaze,Due:due,Clock:clock);
            bool southwest=role==3 && thunder.Pattern==1;
            if (southwest) call=facingArrow?"FIRE SPREAD · SW OF D":"SPREAD · SW OF D";
            else if (facingArrow && stack is bool known) call=known?"FIRE STACK NW":"FIRE SPREAD";
            if (!facingArrow && FaceNow(t)) gaze=eye==2?" · FACE STATUE NOW":" · LOOK AWAY NOW";
            // Only the nominal pocket has room for the wider hold. A tile
            // correction must still reach its own dot. Keep the final ring
            // visible, with the single arrow on the leg to walk right now.
            var step=route.Guide(here,end,call,due,gaze);
            return step with { Clock=clock,
                Arrival=southwest && end==Spots[1][3] ? .75f : step.Arrival };
        }

        Vector2? FireSeat(int role)
        {
            int pattern=thunder.Pattern;
            var home=Spots[pattern][role];
            if (route!.SafeToHold(home)) return home;

            // A surviving tile covers the assigned dot. Try fixed offsets
            // within that same assignment, independent of anyone's position.
            float reach=role switch { 2 or 3=>3,4=>1.5f,_=>1 };
            for (float radius=.5f;radius<=reach;radius+=.5f)
                foreach (var offset in TileRoute.Rim) {
                    var p=home+offset*(radius/2.6f);
                    var d=p-Centre;
                    if (d.LengthSquared()>19.1f*19.1f || !route.SafeToHold(p)) continue;
                    if (role<4) {
                        // Fixed planes between assignments, even if both dots
                        // move. Leave >5y after BOTH .25y arrivals + .15y drift.
                        // Split spare room equally among peers; against ranged,
                        // reserve melee's full 1y adjustment first.
                        bool overlaps=false;
                        for (int i=0;i<4;i++) {
                            if (i==role) continue;
                            var axis=Spots[pattern][i]-home;
                            float gap=axis.Length(), spare=gap-5.1f-2*.4f;
                            float room=(role<2)==(i<2)?spare*.5f:role<2?1:spare-1;
                            if (Vector2.Dot(p-home,axis)>room*gap) { overlaps=true; break; }
                        }
                        if (overlaps) continue;
                    }
                    if (resolvedLines!=3) {
                        // Both real strips, mirrored to -5 and +15. Leave
                        // room for the normal arrival and release tolerances.
                        float lane=((pattern<2?d.X:-d.X)+d.Y)*.70710678f;
                        if ((pattern&1)!=0) lane=-lane;
                        if (Math.Abs(lane+5)<6.25f || Math.Abs(lane-15)<6.25f) continue;
                    }
                    return p;
                }
            return null;
        }

        static readonly Vector2[] Axes=[new(0,1),new(1,0),new(0,-1),new(-1,0)];
        static readonly Vector2[] SideOffsets=[new(1,0),new(0,-1),new(-1,0),new(0,1)];

        // Before Will, fill in unknown cells while the two waves of objects
        // spawn. After the forced ride, only surviving objects are obstacles.
        sealed class TileRoute
        {
            const int Cells=16;
            const float Radius=2.35f; // 2y trigger, plus room for a small correction
            readonly Vector2[] tiles=new Vector2[2*Cells];
            int count, observed=-1, retired;
            bool grid, changed, reserveNW;
            // Reserve waymark 1, not the support carrier's moving position.
            static readonly Vector2 Support=new(94,94);
            const float Blast=8; // 6y Confetti plus room about the mark
            Vector2? fresh;
            Vector2 from, goal;
            // Reverse travel order: the fixed assignment is always first.
            readonly List<Vector2> path=new(4);

            static Vector2 Cell(int i) => Centre+Axes[i/4]*12+SideOffsets[i/4]*(6*(i%4-2));

            internal unsafe bool Observe(bool fill,Vector2? drop=null,bool protectNW=false)
            {
                int n=0, used=0;
                bool update=fill!=grid || reserveNW!=protectNW;
                reserveNW=protectNW;
                foreach (var actor in Svc.Objects) {
                    if (actor.BaseId!=2015267) continue;
                    var p=Xz(actor.Position);
                    // A used teleporter can remain in the object table for >3s.
                    if (actor is IEventObj && actor.Struct()->EventState==7) {
                        if (fill) for (int i=0;i<Cells;i++)
                            if (Vector2.DistanceSquared(p,Cell(i))<9) used|=1<<i;
                        continue;
                    }
                    if (n==tiles.Length || !float.IsFinite(p.X) || !float.IsFinite(p.Y)) {
                        observed=-1; return false;
                    }
                    if (tiles[n]!=p) { tiles[n]=p; update=true; }
                    n++;
                }
                if (update || observed!=n || retired!=used) {
                    changed=true;
                    grid=fill;
                    retired=used;
                    count=observed=n;
                    if (grid && n<Cells) {
                        for (int i=0;i<Cells;i++) {
                            var cell=Cell(i);
                            if ((used&(1<<i))==0 && Nearest(cell,9)==null) tiles[count++]=cell;
                        }
                    }
                }
                // Only the arrow just dropped underfoot has an exit grace.
                fresh=drop is Vector2 origin ? Nearest(origin,Radius*Radius) : null;
                return true;
            }
            Vector2? Nearest(Vector2 ideal,float best)
            {
                Vector2? result=null;
                for (int i=0;i<count;i++) {
                    float d=Vector2.DistanceSquared(tiles[i],ideal);
                    if (d<best) { best=d; result=tiles[i]; }
                }
                return result;
            }
            internal bool Seen(Vector2 ideal)
            {
                for (int i=0;i<observed;i++)
                    if (Vector2.DistanceSquared(tiles[i],ideal)<9) return true;
                return false;
            }
            internal Vector2 At(Vector2 ideal) => Nearest(ideal,9)??ideal;
            internal bool SafeToHold(Vector2 here) => Clear(here,here);

            internal Cue? BeforeSupport(Vector2 here,Vector2 seat,int slot,long due)
            {
                // A between-tiles assignment can be inside the reserved blast.
                // Prefer the short radial step. If blocked, try the outside of
                // the same gap first, then the other directions around the seat.
                if (!reserveNW || Vector2.DistanceSquared(seat,Support)>=Blast*Blast) return null;
                const float standOff=Blast+.5f;
                Cue? blocked=null;
                for (int i=-1;i<Rim.Length;i++) {
                    var stage=i<0 ? Support+standOff*Vector2.Normalize(seat-Support) :
                        seat+(Axes[slot]*Rim[i].X+SideOffsets[slot]*Rim[i].Y)*(3/2.6f);
                    if (i>=0 && Vector2.DistanceSquared(stage,Support)<standOff*standOff ||
                        !Inside(stage) || !SafeToHold(stage)) continue;
                    var step=Guide(here,stage,"TETHER · WAIT OUTSIDE BLAST",due);
                    if (!step.MarkerOnly) return step;
                    blocked??=step;
                }
                return blocked??new Cue("CHECK TILES · TETHER",Due:due);
            }

            static float DistanceSq(Vector2 p,Vector2 a,Vector2 line,float lengthSq)
            {
                float u=lengthSq>0?Math.Clamp(Vector2.Dot(p-a,line)/lengthSq,0,1):0;
                return Vector2.DistanceSquared(p,a+line*u);
            }

            bool Clear(Vector2 a,Vector2 b,float radius=Radius)
            {
                var line=b-a;
                float len=line.LengthSquared();
                // Allow a direct exit if the drop itself was inside the blast.
                if (reserveNW && DistanceSq(Support,a,line,len)<Blast*Blast &&
                    (Vector2.DistanceSquared(b,Support)<Blast*Blast || Vector2.Dot(Support-a,line)>0)) return false;
                for (int i=0;i<count;i++) {
                    var tile=tiles[i];
                    if (DistanceSq(tile,a,line,len)>=radius*radius) continue;
                    // Allow leaving the margin, never cutting back into it.
                    float d=Vector2.DistanceSquared(a,tile);
                    if (d<Radius*Radius && Vector2.DistanceSquared(b,tile)>=Radius*Radius &&
                        (tile==fresh || d>4 && Vector2.Dot(tile-a,line)<=0)) continue;
                    return false;
                }
                return true;
            }

            // A* on a small visibility graph, only for blocked direct walks.
            // Compare both gaps and corner exits instead of accepting the
            // first valid one. After planning, pull bends toward the chord.
            // An octagon at 2.6y keeps even its chords outside the margin.
            internal static readonly Vector2[] Rim=[
                new(2.6f,0),new(1.84f,1.84f),new(0,2.6f),new(-1.84f,1.84f),
                new(-2.6f,0),new(-1.84f,-1.84f),new(0,-2.6f),new(1.84f,-1.84f)
            ];
            struct Node(Vector2 p)
            {
                internal Vector2 Point=p;
                internal float Cost=float.PositiveInfinity, Score=float.PositiveInfinity;
                internal float WallPenalty;
                internal int Parent;
                internal bool Closed;
            }
            bool Detour()
            {
                int blasts=reserveNW?1:0;
                Span<Node> nodes=stackalloc Node[2+(count+blasts)*Rim.Length];
                int n=2;
                nodes[0]=new(from) { Cost=0 };
                nodes[1]=new(goal);
                for (int i=-blasts;i<count;i++)
                    foreach (var offset in Rim) {
                        var p=i<0?Support+offset*(Blast/Radius):tiles[i]+offset;
                        float r2=Vector2.DistanceSquared(p,Centre);
                        if (r2>=19.5f*19.5f || !Clear(p,p)) continue;
                        // After Will, prefer rounding a remaining pad on
                        // the inside. Never discard the only legal gap.
                        nodes[n++]=new(p) { WallPenalty=!grid && r2>18*18?MathF.Sqrt(r2)-18:0 };
                    }
                int current=0;
                while (current!=1) {
                    ref var a=ref nodes[current];
                    a.Closed=true;
                    int next=-1;
                    float best=float.PositiveInfinity;
                    for (int i=1;i<n;i++) {
                        ref var b=ref nodes[i];
                        if (b.Closed) continue;
                        float cost=a.Cost+Vector2.Distance(a.Point,b.Point)+b.WallPenalty;
                        if (cost<b.Cost && Clear(a.Point,b.Point)) {
                            b.Cost=cost;
                            b.Score=cost+Vector2.Distance(b.Point,goal);
                            b.Parent=current;
                        }
                        if (b.Score<best) { best=b.Score; next=i; }
                    }
                    if (next<0) return false;
                    current=next;
                }
                for (int i=nodes[1].Parent;i>0;i=nodes[i].Parent) path.Add(nodes[i].Point);
                for (int i=path.Count-1;i>0;i--) {
                    var a=i==path.Count-1?from:path[i+1];
                    var b=path[i-1];
                    var middle=(a+b)*.5f;
                    var near=path[i];
                    for (int j=0;j<7;j++) {
                        var p=(near+middle)*.5f;
                        if (Clear(a,p,Radius+.02f) && Clear(p,b,Radius+.02f)) near=p;
                        else middle=p;
                    }
                    path[i]=near;
                }
                return true;
            }

            bool OnPath(Vector2 here)
            {
                var line=path[^1]-from;
                return DistanceSq(here,from,line,line.LengthSquared())<=.64f;
            }
            bool Plan(Vector2 here,Vector2 target)
            {
                if (!Inside(here) || !Inside(target)) return false;
                if (!changed && target==goal) {
                    if (path.Count==0 && here==from) return false;
                    if (path.Count!=0 && OnPath(here) && Clear(here,path[^1])) {
                        // Trim redundant bends, never move the destination
                        // to a turn. Re-plan immediately on a missed corner.
                        for (int i=0;i<path.Count-1;i++) {
                            if (!Clear(here,path[i])) continue;
                            path.RemoveRange(i+1,path.Count-i-1);
                            from=here;
                            break;
                        }
                        return true;
                    }
                }
                changed=false;
                from=here; goal=target;
                path.Clear();
                if (!Clear(goal,goal)) return false;
                path.Add(goal);
                if (Clear(from,goal) || Detour()) return true;
                path.Clear();
                return false;
            }
            internal Cue Guide(Vector2 here,Vector2 target,string call,long due,string gaze="")
            {
                if (Plan(here,target)) return new(call+gaze,goal,Due:due,
                    KeepMoving:path.Count>1 || !SafeToHold(here)) { Route=path.Count>1?new Walk(path):null };
                return Inside(target) && SafeToHold(target)
                    ? Cue.Unverified(call+" · CHECK TILES"+gaze,target,due,markerOnly:true)
                    : new("CHECK TILES"+gaze,Due:due);
            }
        }

        Cue Confetti(long t,int slot,Vector2 here)
        {
            if (Trap.Mine is not bool mine) return new Cue("LEAVE TILE · CHECK DPS STACK SE");
            route??=new();
            if (!route.Observe(true,t-dropped<3000?dropPoint:null)) return new Cue("CHECK TILES · STACK SE");
            var cue=route.Guide(here,mine?new(106,106):new(104,104),
                mine?"STACK SE · CARRIER":"STACK SE · FRONT",Trap.Due);
            // The second tile wave materializes ~0.8s after the burst.
            // Preview observed seats immediately, but don't flash a guessed
            // cardinal just before its displaced tile arrives.
            if (t-dropped<1000 && !SeenSeat(route,slot)) return cue;
            var seat=TetherSpot(route,slot);
            if (cue.To==null || cue.MarkerOnly || !Inside(seat) || !route.SafeToHold(seat)) return cue;
            return cue with { Later=seat,After=mine?"AFTER CONFETTI":"AFTER PUSH",PreviewAt=Trap.Due };
        }
        bool SeenSeat(TileRoute tiles,int slot)
        {
            var key=Centre+Axes[slot]*12;
            return tiles.Seen(key) && (!sideBySide || tiles.Seen(key+SideOffsets[slot]*6));
        }
        Vector2 TetherSpot(TileRoute tiles,int slot)
        {
            var axis=Axes[slot];
            var key=Centre+axis*12;
            var tile=tiles.At(key);
            return sideBySide ? (tile+tiles.At(key+SideOffsets[slot]*6))*.5f : tile+axis*(slot>=2?3:-3);
        }
        long TetherDue => (landing.First??dropped+5350)+(Practice?5680:5600);
        Cue Tether(long t,int slot,Vector2 here)
        {
            route??=new();
            bool protect=landing.First==null && t-dropped<7500;
            if (!route.Observe(true,t-dropped<3000?dropPoint:null,protect))
                return new Cue("CHECK TILES · TETHER");
            var seat=TetherSpot(route,slot);
            if (route.BeforeSupport(here,seat,slot,dropped+5350) is Cue stage) return stage;
            string call=sideBySide?"TETHER · BETWEEN TILES":slot switch {
                3=>"TETHER · OUTSIDE D",2=>"TETHER · OUTSIDE A",1=>"TETHER · INSIDE B",_=>"TETHER · INSIDE C"
            };
            return route.Guide(here,seat,call,TetherDue);
        }

        internal Cue? Read(long t,int slot,Vector2 here,uint forced,Cue? drop,bool second,bool facingArrow=false)
        {
            // Don't let a missed animation and action packet keep a stale
            // facing through Fire. Neither timeout nor gaze releases the stack.
            if (!eyeDone && eyeAt>=0 && t>GazeDue+250) eyeDone=true;
            bool locked=forced is 1283 or 4894 or 2518;
            // Only a confirmed turn on the blue chevron replaces the text.
            facingArrow=facingArrow && !locked && LookToward.HasValue;
            if (FinalOnly(t)) {
                if (FinalWindow(t) && (magic>=0 || fire.Seen)) return Final(t,slot,here,locked,facingArrow);
                return GazeDue>0?Watch(GazeDue,facingArrow?"":Gaze):null;
            }
            if (dropped<0) {
                if (locked) return null;
                if (second && drop is Cue cue && cue.To!=null && Trap.Mine is bool mine)
                    return cue with { Later=mine?new Vector2(106,106):new Vector2(104,104), After="THEN STACK SE", PreviewAt=cue.Due };
                return drop;
            }
            if (t-dropped<3000) dropPoint??=here;
            if (locked && forced!=2518) Will(t);
            if (FinalWindow(t) && (magic>=0 || fire.Seen)) return Final(t,slot,here,locked,facingArrow);
            // Will consumes the tether assignment. Keep the eye instruction
            // through forced status changes, never point back to the cardinal.
            if (locked || will>=0 && t-will<6200) return GazeDue>0?Watch(GazeDue,facingArrow?"":Gaze):null;
            if (will>=0 || t-dropped>=13500) return Watch(GazeDue,facingArrow?"":Gaze);
            if (landing.First is not long push) {
                // Confirmed loss removes only the DPS stack. Walk from the
                // drop, around the support blast, without inventing a push.
                if (Trap.Lost) {
                    landing.Forget();
                    return Tether(t,slot,here);
                }
                var stack=t-dropped>6500?new Cue("CHECK KNOCKBACK · TETHERS"):Confetti(t,slot,here);
                if (Trap.Mine==false && stack.Later!=null && route!=null && SeenSeat(route,slot))
                    landing.Expect(t,stack);
                else landing.Forget();
                return stack;
            }
            if ((!Trap.Lost || Trap.Pushed) && !landing.Ready(t,here,in Trap,out _)) {
                // No path planning from sliding feet. Recheck the actual
                // anchor(s) and clearance, never a filled-in grid cell.
                if (t>=TetherDue || landing.Sliding(in Trap,here,out _) is not Vector2 seat ||
                    route==null || !route.Observe(true) || !SeenSeat(route,slot) ||
                    TetherSpot(route,slot)!=seat || !route.SafeToHold(seat)) return null;
                return Cue.PushPreview(seat);
            }
            if (t-push>6000) return new Cue("CHECK TETHERS");
            return Tether(t,slot,here);
        }
    }

    internal sealed class Apocalypse(long start)
    {
        // BossMod P5StrayApocalypse: R6, origin + six diagonal steps. AnoMech
        // P5Exaflares and Garume's live timings: the *rolling* hits are ~0.51s apart.
        const int Gap=2500, First=4582, Interval=513, Last=First+5*Interval;
        struct Roll
        {
            internal Vector2 Along; // signed (1,1) diagonal, not a unit vector
            internal long At,End;
            internal int Lines;
            internal ulong Hits;
            internal bool Conflict;
            internal readonly bool Ready => !Conflict && Lines is 9 or 18 or 36; // 14, 25 or 36
            internal readonly Vector2 Across => new(Along.Y,-Along.X);
            internal readonly int Middle => Lines==9?-10:Lines==18?0:10;
        }
        readonly Roll[] rolls=new Roll[6];
        Vector2? firstGap;
        int heldGap=-1,assigned; // 0–5: intersections, 6: spread
        long entropy=-1;
        internal bool Done { get; private set; }

        // In X±Z the origin is at -35 along the roll. Its other coordinate
        // identifies one of the six tracks, independently of helper order.
        static int Track(float cross)
        {
            int k=(int)MathF.Round((cross+25)/10);
            return k is >=0 and <6 && MathF.Abs(cross+25-10*k)<1?1<<k:0;
        }
        internal void Cast(long t,uint id,Vector2? pos,float? rotation)
        {
            if (Done || t<start) return;
            if (id==47934) {
                if (entropy<0) entropy=t;
                return;
            }
            if (id!=47932 || pos is not Vector2 p || rotation is not float angle) return;
            long elapsed=t-start;
            int i=(int)((elapsed+Gap/2)/Gap);
            if (i>=6 || Math.Abs(elapsed-i*Gap)>900) return;
            ref Roll r=ref rolls[i];
            Vector2 facing=Forward(angle);
            Vector2 along=new(facing.X>0?1:-1,facing.Y>0?1:-1);
            int line=Track(Vector2.Dot(p-Centre,new(along.Y,-along.X)));
            if (!(Vector2.Dot(facing,along)>1.41f && MathF.Abs(Vector2.Dot(p-Centre,along)+35)<1) ||
                line==0 || (r.Lines!=0 && r.Along!=along)) {
                r.Conflict=true;
                return;
            }
            if ((r.Lines&line)!=0) return;
            for (int j=0;j<i;j++) {
                ref Roll earlier=ref rolls[j];
                if (earlier.Lines==0) continue;
                bool perpendicular=Vector2.Dot(earlier.Along,along)==0;
                if (perpendicular!=((i-j)%2!=0) || (earlier.Along==along && (earlier.Lines&line)!=0))
                    r.Conflict=true;
            }
            if (r.Lines==0) { r.Along=along; r.At=t; }
            else if ((r.Lines|line) is not (9 or 18 or 36)) r.Conflict=true;
            r.Lines|=line;
            r.End=t+Last+100;
        }

        internal void Hit(long t,uint id,Vector2? pos)
        {
            if (Done || t<start) return;
            if (id==47935) { Done=true; return; }
            if (id is not (47932 or 47933) || pos is not Vector2 p) return;
            // A missed or duplicated effect must not advance the wave. A late
            // real tile can push the release back, including the last spread.
            for (int i=0;i<6;i++) {
                ref Roll r=ref rolls[i];
                if (r.Lines==0) continue;
                float along=Vector2.Dot(p-Centre,r.Along)+35;
                int tile=(int)MathF.Round(along/10);
                if (tile is <0 or >6 || (tile==0)!=(id==47932) || MathF.Abs(along-10*tile)>1) continue;
                int delay=tile==0?4000:First+(tile-1)*Interval;
                if (Math.Abs(t-r.At-delay)>650) continue;
                int line=Track(Vector2.Dot(p-Centre,r.Across));
                if ((line&r.Lines)==0) {
                    if (id==47932 && line!=0) r.Conflict=true;
                    continue;
                }
                ulong bit=(ulong)line<<(tile*6);
                if ((r.Hits&bit)!=0) return;
                r.Hits|=bit;
                r.End=Math.Max(r.End,t+Last-delay+100);
                return;
            }
        }

        long Release(int i) => Math.Max(rolls[i].End,start+i*Gap+Last+100);

        // Two tracks at middle ±15. R6 occupies 8.49 in X±Z.
        static float Offset(in Roll r,Vector2 p) => Vector2.Dot(p-Centre,r.Across)-r.Middle;
        static bool Crosses(in Roll r,long t,Vector2 here) =>
            (r.Hits!=0 || t>=r.At+4000) && MathF.Abs(Offset(r,here))>=15;

        bool ClearExit(Vector2 here,Vector2 spot)
        {
            ref Roll last=ref rolls[5];
            float offset=Offset(last,here);
            if (MathF.Abs(offset)<=6) return true;
            if (!rolls[4].Ready) return false;
            // Only the nearer track can clip a segment ending inside the strip.
            // Keep every tile until release, with the strip's 9/√2 yalm margin.
            float track=last.Middle+(offset>0?15:-15);
            var origin=Centre+.5f*(track*last.Across-35*last.Along);
            for (int j=0;j<=6;j++)
                if (BlackHoles.Segment(origin+5*j*last.Along,here,spot)<9/MathF.Sqrt(2)) return false;
            return true;
        }

        // Enter the first inner strip once without walking along it. Each
        // subsequent pair has one fixed near-mid intersection with its prior.
        Vector2? GapAt(int i,Vector2 here)
        {
            ref Roll r=ref rolls[i];
            if (!r.Ready) return null;
            if (i==0) {
                if (firstGap.HasValue) return firstGap;
                float across=Math.Clamp(Vector2.Dot(here-Centre,r.Across),r.Middle-3.5f,r.Middle+3.5f);
                float along=Math.Clamp(Vector2.Dot(here-Centre,r.Along),-18,18);
                return firstGap=Centre+.5f*(r.Across*across+r.Along*along);
            }
            ref Roll prior=ref rolls[i-1];
            return prior.Ready?Centre+.35f*(r.Middle*r.Across+prior.Middle*prior.Across):null;
        }

        long Stop(int i,long finalStop) => i==0?rolls[0].At+First:i==5?finalStop:Release(i-1);

        // Split along the actual sixth diagonal, west end for M1/R1,
        // east for M2/R2. Ranged stay in the inner strip all the way out.
        // Melee only step in after the last fire.
        Vector2 Spread(int slot)
        {
            ref Roll last=ref rolls[5];
            var east=last.Along*last.Along.X;
            float side=(slot&1)==0?-1:1;
            return Centre+last.Across*(last.Middle*(slot<2?.2f:.35f))+east*(side*(slot<2?3.25f:11.25f));
        }

        static readonly string[] Move=["EXA 1 · MOVE","EXA 2 · MOVE","EXA 3 · MOVE",
            "EXA 4 · MOVE","EXA 5 · MOVE","EXA 6 · MOVE"];
        static readonly string[] Hold=["EXA 1 · HOLD","EXA 2 · HOLD","EXA 3 · HOLD",
            "EXA 4 · HOLD","EXA 5 · HOLD","EXA 6 · HOLD FOR LAST FIRE"];
        static readonly string[] After=["AFTER 1 CLEARS","AFTER 2 CLEARS","AFTER 3 CLEARS","AFTER 4 CLEARS"];

        internal Cue? Read(long t,int slot,Vector2 here)
        {
            int previous=heldGap;
            heldGap=-1;
            long age=t-start;
            if (Done || age<0 || age>=23500) return null;
            bool timed=entropy<0 || Math.Abs(entropy-start-16200)<=1000;
            long impact=entropy>=0?entropy+5890:start+22090;
            // An out-of-window Entropy cannot time a spread. The fires
            // still own their gaps up to the first possible overlap.
            long spreadAt=timed?Math.Max(Release(5),entropy+3650):Math.Min(Release(5),impact-200);
            if (!Inside(here) || !timed && t>=spreadAt) return new Cue("CHECK EXAS");
            long finalStop=timed && slot>=2?Release(4):spreadAt;
            bool rolling=t<spreadAt;
            if (t>=finalStop || assigned==6) {
                // The cast alone can't establish a missing pair. Until the
                // last fire, never direct a player across a rolling wall.
                if (!rolls[5].Ready) return new Cue("CHECK EXA 6",Due:rolling?spreadAt:impact,Rapid:rolling);
                assigned=6;
                var spot=Spread(slot);
                // A late tile can block a crossing, not send us back through it.
                if (t<finalStop)
                    return Cue.Unverified("CHECK EXAS · FIRE ACROSS PATH",spot,finalStop,markerOnly:true);
                if (rolling && !ClearExit(here,spot))
                    return Cue.Unverified("CHECK EXA 6 · FIRE ACROSS PATH",spot,spreadAt,markerOnly:true);
                bool arrived=Vector2.DistanceSquared(here,spot)<=.25f;
                string text=rolling?(arrived?Hold[5]:"EXA 6 · ALONG LANE"):(arrived?"SPREAD · HOLD":"SPREAD");
                return new Cue(text,spot,Due:rolling && arrived?spreadAt:impact,Arrival:.5f,
                    KeepMoving:!arrived,Rapid:rolling);
            }
            // The first two pairs can straddle a frame. Keep the first
            // usable gap until both casts of the second pair arrive.
            if (age<600 && !rolls[0].Ready && !rolls[0].Conflict && Inside(here)) return null;
            // Wall i and i-2 share an axis: don't cross it while i-2 is
            // rolling, even though i's arrows are already visible.
            int i=age>=Gap+600 || rolls[1].Ready || rolls[1].Conflict?1:0;
            while (i is >=1 and <5 && t>=Release(i-1)) i++;
            i=Math.Max(i,assigned);
            long release=Stop(i,finalStop);
            if (!timed) release=Math.Min(release,spreadAt);
            var gap=GapAt(i,here);
            bool single=gap==null;
            if (single && i>0 && rolls[i].Hits==0) {
                // Keep the known gap only before the missing wall can hit.
                release=Math.Min(Release(i-1),start+i*Gap-900+4000-650);
                if (t<release) gap=GapAt(--i,here);
            }
            if (gap is not Vector2 to) return new Cue("CHECK EXAS");
            assigned=i;
            if (i>=2 && t<Release(i-2))
                return Cue.Unverified("CHECK EXAS · FIRE ACROSS PATH",to,Release(i-2),markerOnly:true);
            long due=single && i==0?Math.Min(release,rolls[0].At+First):release;
            bool overlap=i>0 && t<Release(i-1);
            if (Crosses(rolls[i],t,here) || overlap && Crosses(rolls[i-1],t,here))
                return Cue.Unverified("CHECK EXAS · FIRE ACROSS PATH",to,due,markerOnly:true);
            Vector2? next=!single && i is >=1 and <5 && (timed || i<4 && Stop(i+1,finalStop)<=spreadAt)?
                GapAt(i+1,to):null;
            // A new preview or delayed fire doesn't undo arrival. A different
            // pair must earn its own hold, as must a return after losing the gap.
            float drift=previous==i?.15f:0;
            float arrival=(i==0?.5f:1.5f)+drift;
            bool moving=Vector2.DistanceSquared(here,to)>arrival*arrival ||
                MathF.Abs(Offset(rolls[i],here))>4+drift || overlap && MathF.Abs(Offset(rolls[i-1],here))>4+drift;
            if (!moving) heldGap=i;
            if (timed && i==5 && slot>=2 && !moving) next=Spread(slot);
            if (moving) {
                long hit=rolls[i].At+First;
                if (i>0 && rolls[i-1].At+First>t) hit=rolls[i-1].At+First;
                if (hit>t) due=single || !timed?Math.Min(hit,release):hit;
            }
            string action=moving?Move[i]:Hold[i];
            if (!moving && i==5) {
                if (!timed) action="EXA 6 · HOLD";
                else if (slot>=2) action="EXA 6 · HOLD FOR 5";
            }
            return new Cue(action,to,next,next==null?"":i==5?"AFTER 5 CLEARS · ALONG LANE":After[i-1],due,
                Arrival:moving?.25f:arrival,KeepMoving:moving,PreviewAt:next!=null?release:0,Rapid:true);
        }
    }

    internal sealed class Opening(long start)
    {
        // BossMod's effective Pulse source, not the statue model used to identify the tether.
        static readonly Vector2 PulseOrigin = new(100,65);
        const float PulseDistance = 13;
        long pulse = -1;
        int tethers;
        Vector2 planned,aim,alternate;
        Clearance inward,outward;
        internal Ice Ice;
        internal FireTell Fire;

        internal bool Active(long t) =>
            t>=start && t-start<11000 && (pulse<0 || t-pulse<4500);
        internal void Tether(bool dps) => tethers |= dps ? 1 : 2;
        internal void Pulse(long t)
        {
            if (pulse<0 && Active(t)) pulse=t;
        }

        internal string Trace =>
            $"pulse={pulse} tether={(tethers switch { 1=>"DPS", 2=>"support", 3=>"conflict", _=>"?" })} iceEast={Ice.SafeEast} fire={Fire.Stack}";

        // Stay between the possible Fire launches until BOTH tells resolve.
        // The tether alone tells us whether we need the north run.
        Cue Prep(int slot) => tethers==1
            ? new("PREP NORTH",new(slot switch { 0=>102,1=>104,2=>106,_=>107 },91),Due:start+5100,Arrival:2)
            : new("PREP EAST",new(104.5f,100),Due:start+5100,Arrival:2);

        static Vector2 Spread(int slot,int east)
        {
            // Fae slides 4–6: M1 by N/S, M2 by E/W, R1 offset, R2 far east.
            Vector2 offset=slot switch {
                0=>new(2,5.8f), 1=>new(7,1.8f), 2=>new(13,5.2f), _=>new(18.6f,1.8f)
            };
            return Centre+new Vector2(offset.X,east*offset.Y);
        }
        static Vector2 Launch(Vector2 dest) => dest-Vector2.Normalize(dest-PulseOrigin)*PulseDistance;
        static readonly Vector2 Statue = new(100,56);

        // The close pair during a correction is the outer player's statue
        // projection and the inner player's Fire spot. Split the spare space
        // between them so either player can correct first, even if both aim
        // off-centre. Compute the separating planes once per assignment.
        readonly struct Clearance
        {
            readonly Vector2 delta;
            readonly float limit;
            internal Clearance(Vector2 separation)
            {
                delta=separation;
                float length=separation.Length();
                limit=length*(length-5)*.5f;
            }
            internal bool Allows(Vector2 shift) => Vector2.Dot(shift,delta)<=limit;
        }
        bool Fits(Vector2 setup,Vector2 land,int east,bool stack)
        {
            if (Vector2.DistanceSquared(setup,Centre)>=19*19 ||
                Vector2.DistanceSquared(land,Centre)>=19*19 ||
                land.X<=101 || east*(land.Y-100)<=1 ||
                ProjectPush(setup,Statue,PulseDistance) is not Vector2 other ||
                Vector2.DistanceSquared(other,Centre)>=19*19 ||
                other.X<=101 || east*(other.Y-100)<=1) return false;
            return stack || (inward.Allows(other-alternate) && outward.Allows(land-planned));
        }

        internal Cue? Read(long t, int slot, Vector2 here,Vector2? holding=null)
        {
            if (!Active(t)) return null;
            // The tether starts about 5.1s before the hit. The hit itself can
            // precede the actual knockback by about half a second.
            // A support-only push never changes the DPS Fire assignment.
            if (pulse<0 && tethers!=2 && t-start>=6500) return new Cue("CHECK PULSE");
            bool sliding=pulse>=0 && t-pulse<850 && tethers!=2;
            if (pulse<0 && tethers is 0 or 3) return new Cue("CHECK PULSE TETHERS");

            int east=Ice.SafeEast;
            if (east==0 || Fire.Stack is not bool stack) {
                // Partial packets never choose a provisional quadrant or landing.
                if (sliding) return null;
                if (pulse<0 && t-start<3000 && !Ice.Conflict && !Fire.Conflict) return Prep(slot);
                return new Cue("CHECK ICE + FIRE");
            }

            Vector2 dest=stack?Centre+new Vector2(4.5f,east*4.5f):Spread(slot,east);
            string after=stack?"AFTER PULSE · STACK":"AFTER PULSE · SPREAD";
            if (sliding)
                return tethers==1 && Inside(here) && planned==dest && Cue.PushPreview(dest,after) is Cue preview
                    ? preview with { PreviewAt=pulse } : null;
            float radius=stack?.8f:.25f;
            if (pulse>=0 || tethers==2)
                return new Cue(stack?"FIRE STACK":"FIRE SPREAD",dest,
                    Due:pulse>=0?pulse+3100:start+8200,Arrival:radius);

            if (planned!=dest) {
                planned=dest;
                aim=Launch(dest);
                if (!stack) {
                    alternate=ProjectPush(aim,Statue,PulseDistance)!.Value;
                    inward=slot==0?default:new(Spread(slot-1,east)-alternate);
                    outward=slot==3?default:new(ProjectPush(Launch(Spread(slot+1,east)),Statue,PulseDistance)!.Value-dest);
                }
            }
            float reach=radius+(holding==aim?.15f:0);
            bool safe=ProjectPush(here,PulseOrigin,PulseDistance) is Vector2 land &&
                Vector2.DistanceSquared(land,dest)<=reach*reach && Fits(here,land,east,stack);
            if (!Inside(here)) return new Cue("CHECK POSITION");
            return new Cue("AIM PULSE",aim,dest,after,
                start+5100,KeepMoving:!safe,Arrival:radius,PreviewAt:start+5100);
        }
    }

    // NAUR Celestriad. BossMod P5Celestriad / AnoMech UmadP5Celestriad:
    // nine fixed sockets CW from 20° east of north, but randomized sector elements.
    internal sealed class Celestriad(long start)
    {
        static readonly Vector2[] Spokes=Enumerable.Range(0,9)
            .Select(i=>Rotate(-Vector2.UnitY,(2*i+1)*MathF.PI/9)).ToArray();

        sealed class Set
        {
            internal readonly int[] First=[-1,-1,-1];
            internal readonly Vector2[] Positions=new Vector2[9];
            internal int Second=-1;
            internal uint Choice;
            internal bool Invalid, ChoiceConflict, Soaked;
            internal Cue? Cue;
            internal bool Complete => !Invalid && Second>=0 && Array.IndexOf(First,-1)<0;

            internal void Light(int socket)
            {
                ref int first=ref First[socket/3];
                if (first<0) first=socket;
                else if (first!=socket && Second!=socket)
                {
                    if (Second>=0) Invalid=true;
                    else
                    {
                        Second=Math.Max(first,socket);
                        first=Math.Min(first,socket);
                    }
                }
            }
        }

        readonly Set[] sets=[new(),new(),new()];
        readonly uint[] layout=new uint[3];
        readonly Dictionary<uint,uint> initial=new(6);
        uint own;
        bool conflict, initialConflict, soloChecked, raised;
        long? applied, soloSample;
        int current;
        internal bool Done => current==3;

        internal void OnRaise()
        {
            // A recorded element or six distinct original holders survive.
            // An empty solo status list no longer distinguishes a free player.
            raised=true;
            soloChecked=false;
            if (!Done) sets[current].Cue=null;
        }

        // The soaks themselves also apply resistance down. Freeze the original
        // assignment before any of those gains, even if we missed all four hits.
        internal void Status(long t, uint player, bool mine, uint status)
        {
            if (player==0 || t-start is <4000 or >=12500) return;
            uint element=status switch { 2902=>0x1EC03E, 2903=>0x1EC03F, 2998=>0x1EC040, _=>0 };
            if (element==0) return;
            // Only the free pair needs a census. A personal resistance fixes
            // the clockwise rotation regardless of the other applications.
            if (mine) {
                if (own!=0 && own!=element) conflict=true;
                if (own==0) sets[0].Cue=null;
                own=element;
                return;
            }
            if (own!=0 || initialConflict) return;
            if (initial.TryAdd(player,element))
            {
                int count=0;
                foreach (uint e in initial.Values) if (e==element) count++;
                if (count>2) initialConflict=true;
            }
            else if (initial[player]!=element) initialConflict=true;
        }

        internal void Sampled(long t, int members)
        {
            // In a drill with only our own status list, require separate polls
            // well after application. Live needs all six distinct debuff holders.
            if (!Practice || raised || t-(applied??start+5000)<1000 || t-start>=12500) return;
            if (members!=1) soloSample=null;
            else soloSample??=t;
            soloChecked=soloSample is long first && t-first>=150;
        }

        internal void Tower(long t, uint baseId, Vector2 pos)
        {
            // Lights at +8/14/20s can precede the previous set's resolution.
            long age=t-start;
            if (baseId is <0x1EC03E or >0x1EC040 || age is <6500 or >=24500) return;
            int n=(int)((age-6500)/6000);
            if (n<current) return;
            for (int i=0;i<Spokes.Length;i++)
            {
                if (!(Vector2.DistanceSquared(pos,Centre+10*Spokes[i])<1)) continue;
                int sector=i/3, known=Array.IndexOf(layout,baseId);
                if ((known>=0 && known!=sector) || (layout[sector]!=0 && layout[sector]!=baseId)) {
                    // The next lights can arrive before this soak clears.
                    // Don't overwrite the verified layout under our feet.
                    for (int j=n;j<sets.Length;j++) sets[j].Invalid=true;
                    return;
                }
                layout[sector]=baseId;
                var set=sets[n];
                if (set.Positions[i]!=pos) {
                    set.Positions[i]=pos;
                    set.Cue=null;
                }
                set.Light(i);
                return;
            }
            sets[n].Invalid=true;
        }

        internal void Cast(long t, uint id)
        {
            if (id is not (49742 or 49743)) return;
            int n=(t-start) switch { >=7500 and <14500=>0, >=19500 and <26500=>2, _=>-1 };
            if (n<current) return;
            var set=sets[n];
            if (set.Choice!=0 && set.Choice!=id) set.ChoiceConflict=true;
            if (set.Choice!=id) set.Cue=null;
            set.Choice=id;
        }

        internal void Hit(long t, uint id)
        {
            long age=t-start;
            if (id==47938 && age is >=4000 and <6500) applied??=t;
            if (age is <12500 or >=28500) return;
            int n=(int)((age-12500)/6000);
            if (n<current) return;
            if (id is >=47939 and <=47941)
            {
                sets[n].Soaked=true;
                if (n==1) current=2;
            }
            else if (id is 47946 or 47947 && n!=1) current=n+1;
        }

        // Choice is independent of the lights and resistance census. A radial
        // arrow could pull someone into another tower or off their manual soak.
        const string Outer="OUTER through QUAKE", Inner="INNER through TORNADO";
        Cue CheckTower(Set set,string reason) => set.Choice switch {
            49742=>new(Outer+" · CHECK TOWERS",Due:start+(current==0?14260:26390)),
            49743=>new(Inner+" · CHECK TOWERS",Due:start+(current==0?14260:26390)),
            _=>new(reason)
        };

        internal Cue? Read(long t,Vector2 here)
        {
            long age=t-start;
            if (age is <0 or >=28500 || Done) return null;
            // Neither an elapsed countdown nor a later light proves a release.
            if (age>=15500+6000*current) return new Cue("CHECK CELESTRIAD · confirm hit");
            var set=sets[current];
            if (set.ChoiceConflict) return new Cue("CHECK CELESTRIAD · conflicting Choice");
            if (set.Invalid || conflict || own==0 && initialConflict)
                return CheckTower(set,"CHECK CELESTRIAD · conflicting signals");
            if (age<6500) return null;
            if (set.Second>=0)
                for (int i=0;i<current;i++)
                    if (sets[i].Complete && sets[i].Second/3==set.Second/3)
                        return CheckTower(set,"CHECK TOWERS · repeated double");
            long deadline=9000+6000*current;
            if (own==0 && initial.Count!=6 && !soloChecked)
                return age<deadline?null:CheckTower(set,"CHECK INITIAL DEBUFF · confirm tower");
            // Lights at +8.05/14.06/20.01. Allow polling through Choice
            // (+9.17/21.30) on the split sets; Choice never proves a light.
            if (!set.Complete)
                return age<deadline+(current==1?0:500)?null:CheckTower(set,"CHECK TOWERS · missing lights");

            // Start one sector CW from the initial debuff, then advance again
            // each set. The free pair takes the higher CW socket every time.
            int socket=own==0 ? set.Second : set.First[(Array.IndexOf(layout,own)+current+1)%3];
            bool pending=current!=1 && set.Choice==0;
            Vector2 tower=set.Positions[socket];
            if (!Inside(here)) return new Cue("CHECK POSITION");
            if (pending && age>=10000+6000*current)
                return Cue.Unverified("CHECK CHOICE · Earth out / Wind in",tower,start+(current==0?14060:26100),markerOnly:true);
            float approach=set.Cue is { To:null }?2.15f:2;
            bool wait=pending && Vector2.DistanceSquared(here,tower)<=approach*approach;
            long due=start+(current switch {
                0=>set.Soaked?14260:14060, 1=>20110, _=>set.Soaked?26390:26100
            });
            if (set.Cue is not Cue cue || (cue.To==null)!=wait) {
                // Use the lit socket's radial, not the side we happen to
                // approach from. The middle soak has no Choice split.
                var radial=Vector2.Normalize(tower-Centre);
                Vector2? target=wait?null:pending?tower-1.75f*radial:set.Choice switch {
                    49742=>Centre+11*radial,
                    49743=>tower-2*radial,
                    _=>tower
                };
                string element=layout[socket/3] switch { 0x1EC03E=>"FIRE", 0x1EC03F=>"ICE", _=>"THUNDER" };
                string who=own==0?"FILL":"TOWER";
                string action=set.Choice switch {
                    49742=>Outer,
                    49743=>Inner,
                    _=>!pending?"SOAK":wait?"WAIT FOR CHOICE":"APPROACH"
                };
                string verb=set.Choice!=0?"HOLD · ":"";
                set.Cue=cue=new Cue($"{verb}{who} {current+1} · {element} · {action}",target,Due:due,
                    KeepMoving:pending && !wait,Arrival:pending?.25f:4.5f);
            } else if (cue.Due!=due) set.Cue=cue=cue with { Due=due };
            if (pending) return cue;

            // Keep half a yalm clear of the actual 3y tower rim and the
            // 10y Choice boundary, even on drift and after the tower hit.
            bool safe=Vector2.DistanceSquared(here,tower)<2.5f*2.5f && (set.Choice switch {
                49742=>Vector2.DistanceSquared(here,Centre)>10.5f*10.5f,
                49743=>Vector2.DistanceSquared(here,Centre)<9.5f*9.5f,
                _=>true
            });
            return safe?cue:cue with { KeepMoving=true };
        }
    }

    internal sealed class Wave
    {
        internal readonly HashSet<uint> Targets=new();
        internal readonly List<Vector2> Towers=new();
        internal long Start=-1;
        internal bool Line, Done;
        const int TowerDelay=3600;
        long laserDue,lasers=-1;
        internal Confetti Trap;
        internal bool Collecting(long t) => lasers>=0 && t-lasers<TowerDelay+100;
        Vector2? exit,stop;
        int assigned=-1,assignedSlot=-1;
        uint neighborId;
        internal void Aim(long due) => laserDue=laserDue==0?due:Math.Min(laserDue,due);
        internal void Laser(long t)
        {
            if (lasers<0) lasers=t;
        }
        internal bool FollowedByMagic(long t) => !Done && lasers>=0 && t-lasers is >=TowerDelay and <9000;
        internal static Vector2 Lineup(int slot) => new(102.5f+slot*5,100);
        internal void Tower(Vector2 p)
        {
            if (!Inside(p)) return;
            int index=0;
            foreach (var q in Towers) {
                if (Vector2.DistanceSquared(p,q)<=1) return;
                if (q.X<p.X) index++;
            }
            Towers.Insert(index,p);
        }

        // Four distinct hit IDs establish an unhit player. The normal role
        // split matters only when inferring a missing neighbor's result.
        bool ValidHits(uint[] seats,out bool paired)
        {
            int count=0,supports=0,dps=0;
            foreach (uint id in Targets) {
                if (id is 0 or 0xE0000000) continue;
                var actor=id.GetObject();
                if (actor is not (null or IPlayerCharacter)) continue;
                count++;
                if (actor is IPlayerCharacter pc && pc.ClassJob.RowId!=0) {
                    var role=pc.GetRole();
                    if (role==CombatRole.DPS) dps++;
                    else if (role is CombatRole.Tank or CombatRole.Healer) supports++;
                } else if (Array.IndexOf(seats,id)>=0) dps++;
            }
            paired=count==4 && dps<=2 && supports<=2 && (dps==2 || supports==2);
            return count>=4;
        }

        int Soak(int slot,uint me,uint[] seats,bool paired)
        {
            // The outside priorities are unconditional. M2 needs only M1's
            // result; R1 needs only R2's. Either can also tell from the
            // other pair when their own neighbor isn't in the priority list.
            if (slot==(int)Dps.M1) return 2;
            if (slot==(int)Dps.R2) return 3;
            // Remember the relevant seat across roster gaps, not its
            // provisional unhit result. Laser packets can arrive separately.
            if (neighborId==0) {
                int neighbor=slot==1?0:3;
                uint id=neighbor<seats.Length?seats[neighbor]:0;
                if (id!=0 && id!=me && Array.IndexOf(seats,id)==Array.LastIndexOf(seats,id))
                    neighborId=id;
            }
            if (neighborId!=0) return Targets.Contains(neighborId)==(slot==1)?2:3;
            int other=slot==1?2:0;
            if (!paired || seats.Length<=other+1) return assigned;
            uint a=seats[other],b=seats[other+1];
            if (a==0 || b==0 || a==b || a==me || b==me) return -1;
            return (Targets.Contains(a) && Targets.Contains(b))==(slot==1)?3:2;
        }
        bool InTower(Vector2 here)
        {
            foreach (var tower in Towers)
                if (Vector2.DistanceSquared(here,tower)<=4*4) return true;
            return false;
        }

        // All four towers snapshot at Explosion. Check the landing, not the
        // walk through neighboring circles. Keep .75y clear for the marker
        // and .6y for HOLD; laser victims can stop outside the actual 4y rims.
        const float StopGap=4.75f;
        bool Open(Vector2 p,int index,float gap=StopGap,float wall=19)
        {
            if (Vector2.DistanceSquared(p,Centre)>wall*wall) return false;
            for (int i=0;i<Towers.Count;i++)
                if (i!=index && Vector2.DistanceSquared(p,Towers[i])<gap*gap) return false;
            return true;
        }
        bool SafeSoak(Vector2 p,int index) =>
            Vector2.DistanceSquared(p,Towers[index])<=3.4f*3.4f && Open(p,index,4.6f,19.4f);

        // Solve once from the casts, never the player's approach. The
        // closest clear point is a radial projection or the intersection
        // of two boundaries (including the wall or a support explosion).
        Vector2? SoakStop(int index)
        {
            var tower=Towers[index];
            if (tower.X-Towers[index-1].X<2 || (index==2 && Towers[3].X-tower.X<2))
                return null;
            if (Open(tower,index)) return tower;
            return ClosestOpen(tower,index,3);
        }

        Vector2? ClosestOpen(Vector2 from,int index,float reach)
        {
            Vector2? best=null;
            float distance=reach*reach;
            void Try(Vector2 p)
            {
                float d=Vector2.DistanceSquared(p,from);
                if (d>distance || !Open(p,index)) return;
                best=p;
                distance=d;
            }
            // Inset the solved boundaries a little for roundoff; verify
            // against every circle before accepting either intersection.
            // Replace the assigned tower with the wall, or append it for an exit.
            int wall=index<0?Towers.Count:index;
            int count=index<0?Towers.Count+1:Towers.Count;
            (Vector2,float) Boundary(int i) => i==wall?(Centre,18.99f):(Towers[i],StopGap+.01f);
            for (int i=0;i<count;i++) {
                var (at,r)=Boundary(i);
                var radial=from-at;
                float d=radial.Length();
                if (MathF.Abs(d-r)>reach) continue;
                if (i==wall?d>r:d<r) Try(at+(d==0?Vector2.UnitX*r:radial*(r/d)));
                for (int j=i+1;j<count;j++) {
                    var (other,s)=Boundary(j);
                    var axis=other-at;
                    float gap=axis.Length();
                    if (gap>r+s || gap<MathF.Abs(r-s)) continue;
                    axis/=gap;
                    float along=(gap*gap+r*r-s*s)/(2*gap);
                    var mid=at+axis*along;
                    var side=new Vector2(-axis.Y,axis.X)*MathF.Sqrt(Math.Max(0,r*r-along*along));
                    Try(mid+side); Try(mid-side);
                }
            }
            return best;
        }

        Vector2? Escape(Vector2 here)
        {
            // Fixed 5y offsets from the cast, including inward angles at the rim.
            ReadOnlySpan<Vector2> offsets=[new(0,-5),new(1.4f,-4.8f),new(-1.4f,-4.8f),
                new(3,-4),new(-3,-4)];
            Vector2? best=null;
            float score=float.PositiveInfinity;
            foreach (var tower in Towers) {
                if (Vector2.DistanceSquared(here,tower)>4*4) continue;
                foreach (var offset in offsets) {
                    var step=offset;
                    for (int i=0;i<4;i++,step=new(-step.Y,step.X)) {
                        var exit=tower+step;
                        float d=Vector2.DistanceSquared(here,exit);
                        if (d>6*6) continue;
                        // Break near ties toward the east Confetti stack (105 or 108).
                        float cost=d+.01f*Vector2.DistanceSquared(exit,new(106.5f,100));
                        if (cost>=score || !Open(exit,-1)) continue;
                        best=exit;
                        score=cost;
                    }
                }
            }
            // A narrow pocket between the rim and a second tower can fall between offsets.
            return best??ClosestOpen(here,-1,6);
        }
        internal Cue? Read(long t, int slot, uint me, uint[] seats,Vector2 here,bool preview=true)
        {
            if (Start<0 || Done || t-Start>37000) return null;
            if (lasers<0) {
                // A raise can land after a missed laser effect. The old
                // lineup is not a tower assignment.
                if (!Line && t-Start>4500) return null;
                if (laserDue>0 && t>laserDue+400)
                    return t>=laserDue+TowerDelay?null:new Cue("CHECK LASERS · no confirmed tower");
                Vector2 lineup=Lineup(slot);
                // Adjacent slots are 5y apart. Preserve >4y of horizontal
                // separation even if both players retain HOLD toward each other.
                return Line ? new Cue("LINE UP",lineup,Due:laserDue,
                        Arrival:.65f,KeepMoving:MathF.Abs(here.X-lineup.X)>=.5f)
                    : new Cue("RESOLVE FIRE FIRST",null,lineup,"AFTER STACK / SPREAD");
            }
            long due=lasers+TowerDelay;
            if (t>=due+100) return null; // Allow a late damage packet before retiring a missed soak.
            bool hit=Targets.Contains(me);
            const string leave="LASER HIT · leave towers";
            var manual=new Cue(leave+" manually",Due:due);
            // A personal hit is conclusive even if the other hits are
            // incomplete. Only the four actual circles constrain the exit.
            if (Towers.Count!=4 || !hit && Targets.Count<4) {
                if (t-lasers<850 && Towers.Count<=4)
                    return hit?new Cue(leave,Due:due):null;
                if (hit) return manual;
                return new Cue(Targets.Count<4?"CHECK LASERS · no confirmed tower":"CHECK TOWERS · need four casts");
            }
            if (!Inside(here)) return hit?manual:new Cue("CHECK POSITION");
            // Only attach to verified instructions. A clear laser victim has
            // no movement marker, so check overlap against the message at feet.
            Cue UntilExplosion(Cue current)
            {
                // The lineup uses the latched assignment, not the carrier's
                // current position. Death or conflicting ownership clears Mine.
                if (!preview || Trap.Mine is not bool mine || Trap.Due<=due || Trap.Due-t>6000) return current;
                var next=FirstTrap.Lineup(mine);
                if (Vector2.DistanceSquared(current.To??here,next)<1) return current;
                return current with { Later=next, After="AFTER EXPLOSION", PreviewAt=due };
            }
            if (hit) {
                if (!InTower(here)) {
                    exit=null;
                    return UntilExplosion(new Cue("LASER HIT · stay out of towers",Due:due));
                }
                // The cast positions are fixed. Keep the same clear exit
                // unless the player has already moved to the opposite edge.
                if (exit==null || Vector2.DistanceSquared(here,exit.Value)>6*6) exit=Escape(here);
                return exit==null?manual:UntilExplosion(new Cue(leave,exit,Due:due));
            }
            if (assignedSlot!=slot) {
                assignedSlot=slot;
                assigned=-1;
                neighborId=0;
            }
            bool paired=false;
            if (assigned<0 && !ValidHits(seats,out paired)) return new Cue("CHECK LASERS");
            int index=Soak(slot,me,seats,paired);
            if (index<0) return new Cue("CHECK TOWER PRIORITY");
            if (assigned!=index) {
                assigned=index;
                stop=SoakStop(index);
            }
            if (stop is not Vector2 spot) return new Cue("CHECK TOWERS");
            // Confetti is a preview only. A shifted stop can be up to 3y
            // from the cast; HOLD still uses the actual four circles.
            return UntilExplosion(new Cue(index==2?"SOAK WEST":"SOAK EAST",spot,
                Due:due,Arrival:spot==Towers[index]?3.25f:6.4f,KeepMoving:!SafeSoak(here,index),
                OnSpot:"HOLD UNTIL EXPLOSION"));
        }
    }

    internal sealed class Gravity(long start)
    {
        struct Round
        {
            internal int Tethers, Halves; // bit flags: gravity/rock, west/east hazard
            internal long? Drop, Rocks, Cleave;
        }

        static readonly Vector2 SouthMiddle=new(100,104), NorthMiddle=new(100,96), StackC=new(100,112), InsideStage=new(100,102);
        static readonly Vector2 WestOfC=StackC-new Vector2(6,0);
        // The rock lands ~4s after A. Aim two yalms short of C's row,
        // inside the same spread, not at a 24–25y sprint to its centre.
        static readonly Vector2 NearWestOfC=WestOfC-new Vector2(0,2);
        const string FirstRockWalk="SOUTH (WEST OF C)";
        static bool InWestSpread(Vector2 at) => MathF.Abs(at.X-WestOfC.X)<=1.5f &&
            Vector2.DistanceSquared(at,WestOfC)<=9 && Vector2.DistanceSquared(at,SouthMiddle)>=64;
        static bool FirstR2Rock(Round r,int round,int slot) =>
            round==1 && slot==(int)Dps.R2 && r.Tethers==2;
        Round north, south;
        HashSet<uint>? soaked;
        bool? recoverySouth;
        long? blizzard, ruin1, ruin2, push;
        long slideFrom;
        internal Ice Ice;
        internal Confetti Trap;

        internal void ConfirmFirst(long t) => blizzard??=t;
        bool Confirmed => blizzard.HasValue || Ice.SafeEast!=0;
        internal bool Active(long t) => Window(t,0,Confirmed?46000:8500) && (push is not long p || t-p<5500);
        internal bool WaitingForStack => south.Cleave.HasValue && !push.HasValue;
        internal bool Pushing => push.HasValue;
        bool interruptedPush;
        internal void LoseTethers()
        {
            north.Tethers=south.Tethers=0;
            bend=adjustedExit=null;
        }
        internal void OnRaise()
        {
            interruptedPush=push.HasValue;
            recoverySouth=null;
            soakGoal=null;
        }
        long nextScan;
        internal bool NeedsCarrier(long t)
        {
            if (Trap.Lost || Trap.Holder!=0 || t<nextScan) return false;
            nextScan=t+250;
            return true;
        }
        internal string Trace =>
            $"G2 N={north.Tethers}/{north.Drop}/{north.Rocks}/{north.Halves}/{north.Cleave} S={south.Tethers}/{south.Drop}/{south.Rocks}/{south.Halves}/{south.Cleave} iceEast={Ice.SafeEast} confetti={Trap.Trace} push={push}";

        bool Window(long t,int from,int until) => t-start>=from && t-start<until;

        bool SecondTether(long t)
        {
            // The second links arrive with the first cone, not the cleave:
            // ~15s from Blizzard, ~16.4s from the first links if only Ice confirmed.
            if (!Window(t,14000,25500)) return false;
            if (north.Cleave.HasValue || ruin2.HasValue) return true;
            if (ruin1 is long hit && Math.Abs(t-hit)<=500) return true;
            return blizzard is long cast ? t-cast is >=14000 and <23500 : Window(t,15500,23500);
        }

        internal void Tether(long t,bool rock)
        {
            int bit=rock?2:1;
            if (!north.Drop.HasValue && Window(t,-2000,6500)) north.Tethers|=bit;
            else if (Confirmed && !south.Drop.HasValue && SecondTether(t)) south.Tethers|=bit;
        }

        internal void Half(long t,uint baseId)
        {
            int bit=baseId switch { 2015164=>1,2015165=>2,_=>0 };
            if (!Confirmed || bit==0) return;
            // An early second tell can preview the dodge, never release the spread.
            if (!north.Cleave.HasValue && Window(t,11900,20500)) north.Halves|=bit;
            else if (!south.Cleave.HasValue && Window(t,24800,34200)) south.Halves|=bit;
        }

        internal void Hit(long t,uint id)
        {
            if (!Confirmed || !Active(t)) return;
            // Windows bracket BossMod's offsets from 47765 (or the slightly earlier
            // first tether). A batch of stack/spread effects is one step, not a count.
            switch (id) {
                case 47788:
                    if (Window(t,3500,9300)) north.Drop??=t;
                    else if (Window(t,20800,27200)) south.Drop??=t;
                    break;
                case 47792:
                    if (Window(t,7300,13900) && (north.Drop is not long a || t-a>=2500)) north.Rocks??=t;
                    else if (Window(t,24900,31900) && (south.Drop is not long b || t-b>=2500)) south.Rocks??=t;
                    break;
                // The two Ruin hits can recover a missed rock snapshot and
                // distinguish the second tether set. Neither needs a DPS callout.
                case 50179:
                    if (Window(t,12900,20100)) ruin1??=t;
                    break;
                case 50401:
                    if (Window(t,16300,22500)) ruin2??=t;
                    break;
                case 47793 or 47794:
                    if (Window(t,16700,22700)) north.Cleave??=t;
                    else if (Window(t,29600,36500)) south.Cleave??=t;
                    break;
                case 47783:
                    if (Window(t,33200,41400) && (south.Cleave is not long c || t-c>=2100)) {
                        push??=t;
                        // Hit precedes Trap.Impact. Freeze the slide clock
                        // on the packet that actually targeted this player.
                        if (!Trap.Pushed) slideFrom=t;
                    }
                    break;
            }
        }

        // 47783 is split by party. A support packet starts the clock, not
        // proof of our slide. If both carriers died there's no packet at all.
        // Recorded second pushes follow the cleave by 3.69-3.87s.
        long? RecoveryAt => (!Trap.Lost && !interruptedPush) || Trap.Pushed ? null :
            push is long hit ? hit+300 :
            south.Cleave is long cleave ? Math.Max(cleave+4200,Trap.Due+300) : null;

        // Gravity III has a separate helper for each circle. Objects can
        // linger for seconds after all four personal hits. A raidwide
        // failure, a duplicate callback or someone else's hit is not a soak.
        internal void SoakHit(long t,ActionEffectSet set,uint me)
        {
            if (soaked?.Count==4 || me==0 || set.Source is not { } helper ||
                helper.EntityId is 0 or 0xE0000000) return;
            if (RecoveryAt is long release) {
                if (t<release) return;
            } else if (push is not long p || t-(Trap.Pushed?slideFrom:p)<1500) return;
            var at=Xz(helper.Position);
            bool? atC=Trap.Pushed?false:Trap.Lost?recoverySouth:Trap.Mine;
            if (!Inside(at) || at.Y==100 || (atC.HasValue && atC.Value!=(at.Y>100))) return;
            foreach (var target in set.TargetEffects) {
                if (target.TargetID!=me) continue;
                (soaked??=new(4)).Add(helper.EntityId);
                break;
            }
        }

        static string TetherCheck(Round r) => r.Tethers is 1 or 2?"":" · CHECK TETHER";

        static float ExitRadius(Round r,int slot) => r.Tethers==1?2:slot<2?1:1.5f;

        static readonly Vector2[] SpreadDirections=Enumerable.Range(0,32)
            .Select(i=>Rotate(Vector2.UnitX,i*MathF.PI/16)).ToArray();

        // Adjust a wet lane relative to the assignment, not to moving feet.
        // Keep the original spread allowance and check the actual walk.
        static Vector2? DryExit(Vector2 from,Vector2 lane,float radius,float clearance,Vector2 drop)
        {
            Span<Vector2> pools=stackalloc Vector2[8];
            int n=0;
            foreach (var actor in Svc.Objects) {
                if (actor.BaseId!=2015266) continue;
                var p=Xz(actor.Position);
                if (!Inside(p)) continue;
                if (n==pools.Length || Vector2.DistanceSquared(lane,p)<(clearance-radius)*(clearance-radius))
                    return null;
                pools[n++]=p;
            }
            Vector2? best=null;
            float room=clearance*clearance;
            float inset=(clearance+.25f)*(clearance+.25f);
            for (float step=.25f;step<=radius;step+=.25f) {
                foreach (var dir in SpreadDirections) {
                    var at=lane+dir*step;
                    var line=from-at;
                    float d=line.LengthSquared();
                    if (Vector2.DistanceSquared(at,lane)>radius*radius || !Inside(at)) continue;
                    float gap=inset;
                    foreach (var p in pools[..n]) {
                        gap=Math.Min(gap,Vector2.DistanceSquared(at,p));
                        if (gap<room || Clips(at,line,d,p,5.5f,drop)) { gap=0; break; }
                    }
                    if (gap==inset) return at;
                    if (gap<room || (gap==room && best.HasValue)) continue;
                    best=at;
                    room=gap;
                }
            }
            return best;
        }

        // Preview from the stack; keep a dry correction for the actual walk
        // as long as it still fits the lane and no real pool blocks the way.
        Vector2? adjustedExit;
        (Vector2? To,string After,bool FeetClear) Exit(Round r,int round,int slot,Vector2 from,
            out Vector2 drop,out Vector2 lane)
        {
            drop=round==1?new Vector2(100,88):StackC;
            lane=default;
            if (r.Tethers is not (1 or 2)) return (null,"",false);
            // R2 takes the first west spread beside the NEXT stack, so
            // either half can be resolved along C's row after the rock.
            bool east=(slot is 0 or 2)==(round==1);
            bool melee=slot<2, middle=r.Tethers==1, byC=FirstR2Rock(r,round,slot);
            lane=middle?(round==1?SouthMiddle:NorthMiddle):byC?WestOfC:
                new Vector2(100+(east?1:-1)*(melee?8:13.5f),melee?100:round==1?90:110);
            var to=lane;
            float clearance=middle?5.5f:10.5f;
            // Stop at centre on the way out of C. Keep the old north lane
            // available when a displaced drop blocks the shorter walk.
            if (lane==NorthMiddle && Clear(Centre,clearance,from,out bool safe,drop)) to=lane=Centre;
            else if (byC && Clear(NearWestOfC,clearance,from,out safe,drop)) to=NearWestOfC;
            else if (!Clear(lane,clearance,from,out safe,drop)) {
                float radius=ExitRadius(r,slot);
                // A shifted marker must not shift the HOLD envelope with it.
                safe=Vector2.DistanceSquared(from,lane)<=radius*radius && Clear(from,clearance);
                if (adjustedExit is Vector2 saved && Vector2.DistanceSquared(saved,lane)<=radius*radius &&
                    Clear(saved,clearance,from,out _,drop)) to=saved;
                else if ((!middle || !Clear(lane,clearance)) &&
                    DryExit(from,lane,radius,clearance,drop) is Vector2 dry) adjustedExit=to=dry;
                else {
                    // If both chords clip, try bending to the nearer dry stop.
                    if (lane==NorthMiddle && Clear(Centre,clearance)) lane=Centre;
                    return (null,"",false);
                }
            }
            return (to,middle?"AFTER DROP · MIDDLE":byC?"AFTER DROP · "+FirstRockWalk:
                east?"AFTER DROP · EAST":"AFTER DROP · WEST",safe);
        }

        // Once staged, the next walk starts at our feet, not at the marker.
        static Vector2 PreviewFrom(Vector2 here,Vector2 goal,float radius,bool safe) =>
            safe && Vector2.DistanceSquared(here,goal)<=radius*radius?here:goal;

        Cue DropStack(Round r,int round,int slot,Vector2 here,Vector2 stack,string text,long due)
        {
            bool byC=FirstR2Rock(r,round,slot);
            // The longer east departure needs the south edge of A. Keep
            // that stop tight enough to walk out of the same fresh cluster.
            bool eastLaunch=byC && stack.X>100;
            if (eastLaunch) stack.Y+=.5f;
            if (!Clear(stack,5.5f,here,out bool safe))
                return Clear(stack,5.5f)?Cue.Unverified(text+" · CHECK PUDDLES",stack,due,markerOnly:true):new("CHECK PUDDLES");
            // Only a confirmed rock can stand farther from the puddle placers.
            // The Ice seam remains off limits even on a retained hold.
            if (round==1 && (here.X-100)*(stack.X-100)<.5f) safe=false;
            // After 200ms, 3.8s at 6y/s covers 22.8y. The final .2y
            // before the marker is already >8.28y clear of SouthMiddle.
            if (byC && Vector2.DistanceSquared(here,NearWestOfC)>23*23) safe=false;
            float radius=r.Tethers==2 && !eastLaunch?.9f:.5f;
            var next=Exit(r,round,slot,PreviewFrom(here,stack,radius,safe),out _,out _);
            return new(text,stack,next.To,next.After,due,KeepMoving:!safe,Arrival:radius,PreviewAt:due);
        }

        Vector2? bend;
        Vector2 bendGoal;

        // A displaced drop can just clip the direct walk. Try a bend
        // past each side of it, never an unchecked side step.
        static bool Bypass(Vector2 here,Vector2 to,Vector2 drop,out Vector2 turn)
        {
            turn=default;
            var walk=to-here;
            float length=walk.Length();
            if (length<1 || !Clear(to,5.5f)) return false;
            float best=length+4;
            walk/=length;
            var lateral=new Vector2(-walk.Y,walk.X);
            bool found=false;
            foreach (var actor in Svc.Objects) {
                if (actor.BaseId!=2015266) continue;
                var pool=Xz(actor.Position);
                if (!Inside(pool)) continue;
                float along=Vector2.Dot(pool-here,walk), side=Vector2.Dot(pool-here,lateral);
                if (along<=0 || along>=length || Math.Abs(side)>=5.5f) continue;
                for (int sign=-1;sign<=1;sign+=2) {
                    // At the pool's station, either leg must still leave
                    // 5.5y perpendicular clearance, not just clear the bend.
                    float near=Math.Min(along,length-along), gap=5.6f*5.6f-side*side;
                    if (near*near<gap) {
                        // Already clipped: only an outward first leg can
                        // pass Clear. Size the bend for the remaining walk.
                        if (near!=along || sign*side>=0) continue;
                        near=length-along;
                        if (near*near<gap) continue;
                    }
                    float divisor=5.6f*MathF.Sqrt(near*near-gap)-sign*side*near;
                    if (divisor<=0) continue;
                    float offset=near*gap/divisor;
                    var at=here+walk*along+lateral*(sign*offset);
                    if (Math.Abs(at.X-100)>4 || !Inside(at)) continue;
                    float distance=Vector2.Distance(here,at)+Vector2.Distance(at,to);
                    if (distance>=best || !Clear(at,5.5f,here,out _,drop) || !Clear(to,5.5f,at)) continue;
                    turn=at;
                    best=distance;
                    found=true;
                }
            }
            return found;
        }

        Cue AfterDrop(Round r,int round,int slot,Vector2 here)
        {
            long due=r.Drop!.Value+4000;
            var exit=Exit(r,round,slot,here,out var drop,out var lane);
            if (r.Tethers==1 && Inside(here)) {
                // The longer north chord can clear a few steps before the
                // centre chord. Keep the shorter stop while both legs are dry,
                // dropping the turn as soon as we can walk straight to it.
                if (bend is Vector2 saved && (bendGoal==lane && exit.To==null || bendGoal==Centre && lane==NorthMiddle) &&
                    TurnAhead(here,saved,bendGoal) && Clear(saved,5.5f,here,out _,drop) && Clear(bendGoal,5.5f,saved))
                    return new Cue("GRAVITY · MIDDLE",bendGoal,Due:due).Via(saved);
                if (exit.To==null && Bypass(here,lane,drop,out var turn)) {
                    bend=turn;
                    bendGoal=lane;
                    return new Cue("GRAVITY · MIDDLE",lane,Due:due).Via(turn);
                }
            }
            bend=null;
            if (r.Tethers is not (1 or 2)) return new("CHECK TETHER");
            bool byC=FirstR2Rock(r,round,slot);
            string text=r.Tethers==1?"GRAVITY · MIDDLE":byC?"ROCK · WEST OF C":lane.X>100?"ROCK · EAST":"ROCK · WEST";
            if (exit.To is not Vector2 to) {
                // The assigned side can still be a useful reference when
                // the rock would clip a pool. Never point into or through it.
                if (!Inside(here) || !Clear(lane,5.5f)) return new("CHECK PUDDLES");
                return Cue.Unverified(text+" · CHECK PUDDLES",lane,due,markerOnly:true);
            }
            // The closest rocks are 8y east/west. Even retaining both holds
            // leaves 8 - (1.15 + .15) - (1 + .15) = 5.55y at centre.
            float radius=lane==Centre?1.15f:ExitRadius(r,slot);
            bool safe=exit.FeetClear && (r.Tethers==2 || lane==Centre || (round==1?here.Y>=102:here.Y<=98));
            // The near marker must neither move the spread north nor turn a
            // dry overshoot back towards Gravity. Check feet against C's row.
            if (byC) {
                safe&=InWestSpread(here);
                radius=to==NearWestOfC?5:3;
                // West describes the stop, not the way out of A across the melee lane.
                if (!safe && here.Y<to.Y) text="ROCK · "+FirstRockWalk;
            }
            var cue=new Cue(text,to,Due:due,KeepMoving:!safe,Arrival:byC || to==lane?radius:2*radius);
            // Only an actual half tell can preview the dodge, never release the rock.
            if (r.Halves is not (1 or 2)) return cue;
            var from=PreviewFrom(here,to,radius,safe);
            var next=DodgeTarget(round,r.Halves==1?1:-1,from,byC);
            return next is Vector2 at ? cue with { Later=at, After=at.X>100?"AFTER ROCKS · SE":"AFTER ROCKS · SW", PreviewAt=due } : cue;
        }

        static bool SouthStage(Vector2 here,bool allowC=false) => here.Y>=102 && here.Y<=(allowC?115:107) &&
            Math.Abs(here.X-100)<=Math.Min(3.5f,here.Y-100) && Clear(here,5.5f);
        // Keep the original south envelopes; the actual crossing at +1.46
        // ate Gravitational Wave. No arrival tolerance applies to this seam.
        bool InHalf(Vector2 at,int sign,int round)
        {
            float depth=at.Y-100, offset=(at.X-100)*sign;
            return offset>=2.5f && depth>=2 && (round==2 || ruin2.HasValue || offset<=depth) &&
                Vector2.DistanceSquared(at,new(100+sign*3,round==1?104:103))<=(round==1?16:9);
        }

        // Rock holders enter the south wedge on their assigned side.
        // A matching cleave tell leaves that marker exactly where it is.
        static Vector2 CleaveSpot(int round,int sign) => new(100+sign*2.8f,round==1?103.5f:103);
        static Vector2 FlankC(int sign) => StackC+new Vector2(sign*2.8f,0);
        static bool OnFlankC(Vector2 here,int sign) =>
            (here.X-100)*sign>=2.5f && MathF.Abs(here.X-100)<=here.Y-100 &&
            Vector2.DistanceSquared(here,FlankC(sign))<=36 && Clear(here,5.5f);

        Cue StageSouth(int slot,Vector2 here)
        {
            // A future crossing isn't a reason to abandon the assigned side.
            var west=FlankC(-1);
            if (FirstR2Rock(north,1,slot) && Clear(west,5.5f,here))
                return new("SOUTH · WEST OF C",west,KeepMoving:!OnFlankC(here,-1) && !SouthStage(here),Arrival:12);
            var stage=north.Tethers==2?CleaveSpot(1,slot is 0 or 2?1:-1):SouthMiddle;
            if (!Clear(stage,5.5f,here)) {
                if (stage==SouthMiddle || !Clear(SouthMiddle,5.5f,here)) return new("CHECK SOUTH");
                stage=SouthMiddle;
            }
            // After the snapshot R2 can already be down by C. Don't send
            // them back north or guess a flank before the half is known.
            bool allowC=slot==(int)Dps.R2 && north.Tethers!=2;
            return new("SOUTH",stage,KeepMoving:!SouthStage(here,allowC),Arrival:allowC?12:8);
        }

        static Vector2? DodgeTarget(int round,int sign,Vector2 from,bool byC)
        {
            if (byC && Clear(FlankC(sign),5.5f,from)) return FlankC(sign);
            var spot=CleaveSpot(round,sign);
            if (Clear(spot,5.5f,from)) return spot;
            var alternate=new Vector2(100+sign*3,104);
            return Clear(alternate,5.5f,from)?alternate:null;
        }

        // Only choose the short crossing once already near C's row. Give
        // slidecasts a yard of slack without moving either fixed destination.
        bool nearC;
        bool PreferFlankC(Vector2 here)
        {
            float band=nearC?4:3;
            return nearC=MathF.Abs(here.Y-StackC.Y)<=band && MathF.Abs(here.X-StackC.X)<=band+2;
        }

        Cue Dodge(Round r,int round,int slot,long t,Vector2 here)
        {
            if (r.Halves==0 && round==1 && r.Rocks is long rock && t-rock<5500) return StageSouth(slot,here);
            if (r.Halves is not (1 or 2)) return new Cue(round==1?"CHECK CLEAVE · SOUTH":"CHECK CLEAVE");
            int sign=r.Halves==1?1:-1;
            long due=r.Rocks+(round==1?9800:4500)??0;
            bool byC=round==1 && slot==(int)Dps.R2 && (r.Tethers==2 || PreferFlankC(here));
            if (DodgeTarget(round,sign,here,byC) is not Vector2 spot) return new("CHECK PUDDLES");
            bool safe=InHalf(here,sign,round) && Clear(here,5.5f) || byC && OnFlankC(here,sign);
            var cue=new Cue(sign==1?"DODGE SE":"DODGE SW",spot,Due:due,KeepMoving:!safe,Arrival:byC?12:5);
            var from=safe?here:spot;
            if (round==1) {
                if (Clear(StackC,5.5f,from))
                    cue=cue with { Later=StackC, After="AFTER CLEAVE · STACK C", PreviewAt=due };
            } else if (Trap.Mine is bool mine && Stack(from).To is Vector2 next) {
                // The centerline is unsafe until the half-room cleave resolves.
                cue=cue with { Later=next, After=mine?"AFTER CLEAVE · OUTSIDE":"AFTER CLEAVE · INSIDE", PreviewAt=due };
            }
            return cue;
        }

        static bool Clear(Vector2 target,float clearance,Vector2? from=null) =>
            Clear(target,clearance,from,out _);

        static bool Clear(Vector2 target,float clearance,Vector2? from,out bool feetClear,Vector2? drop=null)
        {
            var feet=from.GetValueOrDefault(target);
            var line=feet-target;
            float lengthSq=line.LengthSquared();
            float walk=drop.HasValue?5.5f:clearance; // rock radius only matters at the snapshot
            feetClear=true;
            foreach (var actor in Svc.Objects) {
                if (actor.BaseId!=2015266) continue;
                var p=Xz(actor.Position);
                if (!Inside(p)) continue;
                if (Vector2.DistanceSquared(target,p)<clearance*clearance) return false;
                if (lengthSq==0) continue;
                float d=Vector2.DistanceSquared(feet,p);
                if (d<clearance*clearance) feetClear=false;
                if (Clips(target,line,lengthSq,p,walk,drop)) return false;
            }
            return true;
        }

        static bool Clips(Vector2 target,Vector2 line,float lengthSq,Vector2 p,float walk,Vector2? drop)
        {
            float u=Vector2.Dot(p-target,line)/lengthSq;
            if (!(u is >0 and <1) || Vector2.DistanceSquared(target+line*u,p)>=walk*walk) return false;
            // Allow leaving the fresh quad stack, not a shortcut through another pool.
            return drop is not Vector2 origin || Vector2.DistanceSquared(p,origin)>4 ||
                Vector2.DistanceSquared(p,target+line)>4;
        }

        const float SoakRadius=4.75f;
        (uint Id,Vector2 At)[]? confirmedPools;

        int Puddles(bool south,Span<Vector2> spots,out Vector2 centre,bool preview)
        {
            Span<uint> ids=stackalloc uint[4];
            int n=0;
            centre=default;
            foreach (var actor in Svc.Objects) {
                if (actor.BaseId!=2015266) continue;
                var p=Xz(actor.Position);
                if (!Inside(p) || (south?p.Y<=100:p.Y>=100)) continue;
                uint id=actor.EntityId;
                int seen=ids[..n].IndexOf(id);
                if (seen>=0 && spots[seen]==p) continue;
                if (seen>=0 || id is 0 or 0xE0000000 || n==ids.Length) {
                    confirmedPools=null;
                    return -1;
                }
                ids[n]=id;
                spots[n++]=p;
            }
            if (n==4) {
                confirmedPools??=new (uint,Vector2)[4];
                for (int i=0;i<n;i++) {
                    if (confirmedPools[i]!=(ids[i],spots[i])) soakGoal=null;
                    confirmedPools[i]=(ids[i],spots[i]);
                }
            } else if (n==0 || preview) confirmedPools=null;
            else if (confirmedPools is { } full) {
                // The circles can despawn one by one. Retain all four
                // constraints only while a matching subset is still live.
                int i=0;
                while (i<n && full.AsSpan().Contains((ids[i],spots[i]))) ++i;
                if (i==n) {
                    n=4;
                    for (i=0;i<n;i++) spots[i]=full[i].At;
                } else confirmedPools=null;
            }
            for (int i=0;i<n;i++) centre+=spots[i];
            if (n>0) centre/=n;
            return n;
        }

        static bool Covers(Vector2 point,ReadOnlySpan<Vector2> pools,float radius)
        {
            foreach (var p in pools)
                if (Vector2.DistanceSquared(point,p)>radius*radius) return false;
            return true;
        }

        Cue Stack(Vector2 here)
        {
            if (Trap.Mine is not bool mine) return new("CHECK CONFETTI 2");
            if (!Inside(here)) return new("CHECK POSITION");
            // The lineup and its preview depend on ownership, not the carrier's position.
            if (!mine) {
                if (!Clear(InsideStage,5.5f,here,out bool clear)) return new("CHECK SOUTH PUDDLES");
                return new("CONFETTI 2 · INSIDE",InsideStage,Due:Trap.Due,Arrival:.35f,
                    KeepMoving:!clear || MathF.Abs(here.X-InsideStage.X)>.2f,OnSpot:"HOLD for push");
            }

            // The carrier stays on the same centerline, clear of C's puddles.
            var outside=new Vector2(100,105.5f);
            foreach (var actor in Svc.Objects) {
                if (actor.BaseId!=2015266) continue;
                var p=Xz(actor.Position);
                float dx=p.X-outside.X;
                if (!Inside(p) || p.Y<=100 || Math.Abs(dx)>=6) continue;
                outside.Y=Math.Min(outside.Y,p.Y-MathF.Sqrt(6*6-dx*dx));
            }
            if (outside.Y<104.5f || !Clear(outside,5.5f,here,out bool dry))
                return new("CHECK SOUTH PUDDLES");
            // Even when C forces the carrier forward, limit the combined
            // cross-axis error to .325y without following either player.
            return new("CONFETTI 2 · OUTSIDE",outside,Due:Trap.Due,
                KeepMoving:!dry || MathF.Abs(here.X-outside.X)>.125f);
        }

        static int Coverage(Vector2 point,ReadOnlySpan<Vector2> pools,float radius)
        {
            int overlap=0;
            foreach (var p in pools)
                if (Vector2.DistanceSquared(point,p)<=radius*radius) ++overlap;
            return overlap;
        }

        struct SoakPlan(Vector2 centre)
        {
            internal Vector2 Best;
            internal int Count;
            float distance;

            internal void Try(Vector2 point,ReadOnlySpan<Vector2> pools,float radius)
            {
                if (!Inside(point)) return;
                float d=Vector2.DistanceSquared(point,centre);
                int overlap=Coverage(point,pools,radius);
                if (overlap>Count || (overlap==Count && d<distance)) {
                    Best=point; Count=overlap; distance=d;
                }
            }

            // A closest point in a disc intersection lies on one arc
            // or at the intersection of two arcs. Check the inset first.
            internal void Nearest(ReadOnlySpan<Vector2> pools,float radius)
            {
                for (int i=0;i<pools.Length;i++) {
                    Try(NearestInDisc(centre,pools[i],radius),pools,radius+.001f);
                    for (int j=0;j<i;j++) {
                        var axis=pools[j]-pools[i];
                        float sq=axis.LengthSquared();
                        if (sq<=0 || sq>4*radius*radius) continue;
                        var mid=(pools[i]+pools[j])*.5f;
                        var side=new Vector2(-axis.Y,axis.X)*MathF.Sqrt((radius*radius-.25f*sq)/sq);
                        Try(mid+side,pools,radius+.001f);
                        Try(mid-side,pools,radius+.001f);
                    }
                }
            }
        }

        Vector2? soakGoal;

        Cue Soak(bool atC,Vector2 here,bool preview=false)
        {
            Span<Vector2> spots=stackalloc Vector2[4];
            int n=Puddles(atC,spots,out var centre,preview);
            if (n<=0 || preview && n<4) return new Cue("CHECK PUDDLES");
            string side=atC?"SOUTH":"NORTH";
            var pools=spots[..n];
            bool covered=Covers(here,pools,SoakRadius);
            // Split circles can put their centre outside the overlap.
            // Resolve from the drops alone, not the direction of approach.
            if (soakGoal is not Vector2 best || n<4) {
                best=centre;
                if (!Covers(centre,pools,SoakRadius)) {
                    var plan=new SoakPlan(centre);
                    plan.Nearest(pools,4.35f);
                    if (plan.Count<n) {
                        var tight=new SoakPlan(centre);
                        tight.Nearest(pools,SoakRadius-.001f);
                        if (tight.Count>plan.Count) plan=tight;
                    }
                    if (plan.Count==0) return new("CHECK PUDDLES");
                    best=plan.Best;
                }
                soakGoal=n==4?best:null;
            }
            if (!Covers(best,pools,SoakRadius)) return Cue.Unverified($"SOAK {side} · CHECK SPLIT",best,0);
            if (n<4) return Cue.Unverified($"SOAK {side} · CHECK PUDDLES",best,0);
            return new Cue(atC?"SOAK SOUTH":"SOAK NORTH",best,
                Arrival:2*SoakRadius,KeepMoving:!covered);
        }

        internal Cue? Read(long t,int slot,Vector2 here)
        {
            if (!Active(t) || soaked?.Count==4) return null;
            if (!Confirmed) return t-start<2300?null:new Cue("CHECK GRAVEN 2 · missing Blizzard");
            if (RecoveryAt is long release) {
                if (t<release || t-release>=5200) return null;
                // Without a push, use only the observed set on the landing side.
                if (!Inside(here) || recoverySouth==null && here.Y==100) return new Cue("CHECK PUDDLES · find nearby overlap");
                recoverySouth??=here.Y>100;
                return Soak(recoverySouth.Value,here);
            }
            if (push is long p) {
                if (t-(Trap.Pushed?slideFrom:p)<1500 && !Trap.CanLeave) {
                    if (!Trap.Pushed || interruptedPush || !Inside(here)) return null;
                    var soak=Soak(false,here,preview:true);
                    return soak.StrategyOnly?null:Cue.PushPreview(soak.To);
                }
                if (!Trap.Pushed && Trap.Mine==null) return new Cue("CHECK PUDDLES");
                // After the slide, measure displacement from the inside
                // lineup in any direction. A sideways launch still owns A.
                if (!Inside(here) || (Trap.Pushed ? Vector2.DistanceSquared(here,InsideStage)<6*6 : Trap.Mine!=true || here.Y<=100))
                    return t-p<2200?null:new Cue("CHECK KNOCKBACK");
                return Soak(!Trap.Pushed,here);
            }
            if (south.Cleave is long c2) {
                // 5078 can disappear several frames before 47783. Only a carrier
                // seen during this lineup earns delivery time, not an old pass.
                long grace=Trap.Seen>=c2?200:0;
                if (t-c2>=5200 || Trap.Due>0 && t>=Math.Max(c2+3900,Trap.Due)+grace)
                    return new("CHECK CONFETTI 2");
                return Stack(here);
            }
            if (south.Rocks is long s)
                return t-s<6200?Dodge(south,2,slot,t,here):new Cue("CHECK CLEAVE 2");
            if (south.Drop is long d2)
                return t-d2<5200?AfterDrop(south,2,slot,here):new Cue("CHECK ROCK 2");
            if (north.Cleave is long c1) {
                if (t-c1>=6200) return new Cue("CHECK GRAVITAS 2");
                string details=south.Tethers==0 && t-c1<1000?"":TetherCheck(south);
                return DropStack(south,2,slot,here,StackC,"STACK C"+details,c1+4600);
            }
            if (north.Rocks.HasValue || ruin1.HasValue || ruin2.HasValue) {
                if (!Window(t,0,22700)) return new Cue("CHECK CLEAVE 1");
                return Dodge(north,1,slot,t,here);
            }
            // Neither an elapsed spread timer nor a half tell proves the hit.
            if (north.Drop is long d1 && t-d1<5200) return AfterDrop(north,1,slot,here);
            if (north.Drop.HasValue || north.Halves!=0) return new Cue("CHECK ROCK 1");
            if (!Window(t,0,7900)) return new Cue("CHECK GRAVITAS 1");
            int safe=Ice.SafeEast;
            if (safe==0 && blizzard is long cast && t-cast<500) return null;
            if (safe==0) return new Cue("STACK A · CHECK ICE"+TetherCheck(north));
            return DropStack(north,1,slot,here,new(100-safe,88),
                "STACK A"+TetherCheck(north),blizzard+5100??0);
        }
    }

    internal sealed class Crosses(long start)
    {
        // The two casters overlap. Keep each tell on its own nine-second cast,
        // including tells just before the packet, never on the next party poll.
        sealed class Caster
        {
            struct Spell
            {
                internal long At;
                internal uint Id;
                internal int Signs;
                internal readonly bool? Real => Signs switch { 1=>true,2=>false,_=>null };
            }
            readonly Spell[] spells=new Spell[4]; // slot 0 = unobserved application
            int active,pending,lastSign;
            long pendingAt,lastTell;
            internal bool? Real(int index) => spells[index].Real;
            internal int SignsFor(uint id) => (spells[1].Id==id,spells[2].Id==id) switch {
                (true,false)=>spells[1].Signs, (false,true)=>spells[2].Signs, (true,true)=>3, _=>0
            };
            internal int Applying(long t) => t-spells[active].At is >=7000 and <=13500 ? active : 0;

            internal void Cast(long t,long offset,uint id)
            {
                // Fifteen seconds apart. A missed first cast must not renumber the others.
                int n=offset switch {
                    >=-5000 and <5000=>1, >=10000 and <20000=>2, >=25000 and <35000=>3, _=>0
                };
                if (n==0) return;
                ref var spell=ref spells[n];
                if (spell.Id!=0) {
                    if (spell.Id!=id) spell.Signs=3;
                    return;
                }
                active=n; spell.At=t; spell.Id=id;
                if (t-pendingAt<=1800) spell.Signs=pending;
                pending=0;
            }
            internal void Tell(long t,bool real)
            {
                int sign=real?1:2;
                if (active!=0 && t-spells[active].At is >=0 and <=11000)
                    spells[active].Signs|=sign;
                else if (lastSign!=sign || t-lastTell>750) {
                    // Chaos can retain 2056 between casts. Only a fresh tell can
                    // lead a cast; an unchanged status can confirm it during cast.
                    if (t-pendingAt>1800) pending=0;
                    pending|=sign; pendingAt=t;
                }
                lastSign=sign; lastTell=t;
            }
        }
        readonly Caster neo=new(),chaos=new();
        internal void Cast(long t,uint id)
        {
            if (id==47892) neo.Cast(t,t-start-10000,id);
            if (id is 47902 or 47903) chaos.Cast(t,t-start-15000,id);
        }
        internal void Tell(long t,uint baseId,bool real)
        {
            if (baseId==19510) neo.Tell(t,real);
            if (baseId==19507) chaos.Tell(t,real);
        }

        struct Batch
        {
            internal long At;
            internal bool Conflict;
            internal readonly long Due => At>0 && !Conflict?At:-1;
            internal void Observe(long at)
            {
                if (At==0) At=at;
                else if (Math.Abs(at-At)>2000) Conflict=true;
            }
        }
        struct Eye
        {
            internal uint Id;
            internal long At;
            bool lost,cleared;

            readonly IPlayerCharacter? Actor(bool dps)
            {
                if (Id==0 || Id.GetObject() is not IPlayerCharacter pc || pc.EntityId!=Id) return null;
                var role=pc.GetRole();
                return (dps?role==CombatRole.DPS:role is CombatRole.Tank or CombatRole.Healer)?pc:null;
            }
            internal readonly IPlayerCharacter? Current(bool dps) =>
                !lost && Actor(dps) is { IsDead:false } pc?pc:null;
            internal void Gain(uint who,long at,bool dps)
            {
                if (Id==who && Math.Abs(at-At)<=2000 && Actor(dps) is { IsDead:false })
                    lost=cleared=false;
            }
            internal void Track(long t,bool dps)
            {
                if (Id==0 || t>At+750 || Actor(dps) is not { } pc) return;
                if (pc.IsDead) {
                    lost=true;
                    cleared=false;
                } else if (lost) {
                    // An actor becoming alive is not a new assignment. In
                    // practice a fresh status edge can replace a gain packet.
                    foreach (var st in pc.StatusList) {
                        if (st.StatusId is not (452 or 5543)) continue;
                        if (cleared && st.RemainingTime>0 && Math.Abs(t-At+st.RemainingTime*1000d)<=2000)
                            lost=cleared=false;
                        return;
                    }
                    cleared=true;
                }
            }
        }
        struct Wave
        {
            internal Batch Elements,Gaze,Bait;
            internal int Cross;
            internal uint Bolt,Water;
            internal Eye DpsEye,SupportEye;
            internal long DpsGazeAt,OwnBaitAt;
            internal bool Fire,OwnGaze,OwnFire,InheritedDpsEye;
        }
        readonly Wave[] waves=new Wave[2];
        readonly HashSet<(uint Who,uint Id)> sampled=[];
        uint me;
        internal int BombWave { get; private set; }
        int bombCross,elementWave;
        long ownElementAt;
        bool ownBolt;
        internal bool Recovering { get; private set; }
        internal void LoseAssignment(uint local)
        {
            Recovering=true;
            me=local;
            BombWave=bombCross=elementWave=0;
            BombAt=-1;
            ownElementAt=0;
            for (uint id=5543;id<=5548;id++) sampled.Remove((local,id));
            for (int i=0;i<waves.Length;i++) {
                ref var w=ref waves[i];
                if (w.Bolt==local) w.Bolt=0;
                if (w.Water==local) w.Water=0;
                if (w.OwnGaze) {
                    w.OwnGaze=false;
                    w.DpsEye=default;
                    w.DpsGazeAt=0;
                    w.Gaze.At=w.SupportEye.At;
                }
                w.InheritedDpsEye=w.DpsGazeAt>0;
                w.OwnBaitAt=0;
            }
        }
        internal void TrackEyes(long t)
        {
            for (int i=0;i<waves.Length;i++) {
                ref var w=ref waves[i];
                if (!w.OwnGaze) w.DpsEye.Track(t,true);
                w.SupportEye.Track(t,false);
            }
        }
        internal long BombAt { get; private set; }=-1;
        internal long ElementAt(int wave)
        {
            if (wave==elementWave) return ownElementAt;
            if (elementWave==3-wave && wave==BombWave) return BombAt;
            return Recovering?-1:waves[wave-1].Elements.Due;
        }
        internal long GazeAt(int wave)
        {
            ref var w=ref waves[wave-1];
            return w.DpsGazeAt!=0?w.DpsGazeAt:w.Gaze.Due;
        }
        internal long BaitAt(int wave)
        {
            ref var w=ref waves[wave-1];
            if (w.OwnBaitAt!=0) return w.OwnBaitAt;
            ref var other=ref waves[2-wave];
            return other.OwnBaitAt>0 && other.OwnFire==w.Fire?-1:w.Bait.Due;
        }
        internal bool CanBait(int wave) => !Recovering || waves[wave-1].OwnBaitAt>0;

        // Absolute expiry from Kefka Says, not remaining duration. GC2's 61s
        // and GC1's 76s resolve together; either cast can give short elements.
        static int WaveAt(long at,long first,long second,long nominal,int interval)
        {
            // Anchor both windows to the first observed deadline in either wave.
            if (first<0) first=second<0?nominal:second-interval;
            if (second<0) second=first+interval;
            return Math.Abs(at-first)<=6000?1:Math.Abs(at-second)<=6000?2:0;
        }

        internal static uint Normalize(uint id) => id switch {
            452=>5543, 587 or 3799=>5544, 1023 or 2142=>5545,
            1072 or 1384 or 2657 or 3793 or 3802 or 4144=>5546,
            1600=>5547, 1601=>5548, _=>id
        };
        internal void Status(long t,uint who,bool dps,bool mine,uint id,float seconds,bool gain=false)
        {
            if (who==0 || t<start || !float.IsFinite(seconds) || seconds<=0 || seconds>100) return;
            id=Normalize(id);
            if (id is <5543 or >5548 || (id==5546 && !mine)) return;
            if (Recovering && mine && id is >=5544 and <=5546 && neo.Applying(t) is not (1 or 2)) return;
            long at=t+(long)Math.Round(seconds*1000d);
            int wave=id switch {
                5543=>WaveAt(at,GazeAt(1),GazeAt(2),start+79000,24000),
                5547 or 5548=>WaveAt(at,mine?-1:BaitAt(1),mine?-1:BaitAt(2),start+85000,24000),
                _=>WaveAt(at,ElementAt(1),ElementAt(2),start+70000,25000)
            };
            if (wave==0) return;
            ref var w=ref waves[wave-1];
            if (id==5543) {
                if (Math.Abs(at-start-(wave==1?79000:103000))>2000 || mine && !dps) return;
                if (gain && !mine) {
                    if (dps) w.DpsEye.Gain(who,at,true);
                    else w.SupportEye.Gain(who,at,false);
                }
            }
            if (!sampled.Add((who,id))) return;
            if (mine) me=who;
            ref var other=ref waves[2-wave];
            switch (id) {
                case 5543:
                    // The DPS eye determines our lane. The full pair only
                    // determines whether a facing bearing can be trusted.
                    ref var eye=ref (dps?ref w.DpsEye:ref w.SupportEye);
                    if (mine) { w.OwnGaze=true; w.DpsGazeAt=at; }
                    else if (dps && !w.OwnGaze) w.DpsGazeAt=eye.Id==0?at:-1;
                    w.Gaze.Observe(at);
                    if (eye.Id==0) {
                        eye=new Eye { Id=who,At=at };
                        if (!mine) eye.Track(t,dps);
                    } else w.Gaze.Conflict=true;
                    break;
                case 5544: case 5545:
                    // Supports can anchor the cast before our DPS marks
                    // arrive, but their assignments cannot change our side.
                    if (w.Elements.At==0 || dps && w.Bolt==0 && w.Water==0) {
                        w.Elements.At=at;
                        if (w.Cross==0) w.Cross=neo.Applying(t);
                    } else if (dps) w.Elements.Observe(at);
                    if (!dps) break;
                    if (mine) {
                        // A personal mark beats a party inference, but two
                        // different personal elements are not a valid roll.
                        elementWave=elementWave==0?wave:-1;
                        ownElementAt=at;
                        ownBolt=id==5544;
                        // The cast applying our own mark beats an earlier
                        // party inference, including after a raise.
                        int source=neo.Applying(t);
                        if (source!=0) w.Cross=source;
                    }
                    ref uint mark=ref (id==5544?ref w.Bolt:ref w.Water);
                    if (mark!=0 || w.Bolt==who || w.Water==who) w.Elements.Conflict=true;
                    else mark=who;
                    if (other.Bolt==who || other.Water==who ||
                        (w.Cross!=0 && other.Cross==w.Cross))
                        other.Elements.Conflict=w.Elements.Conflict=true;
                    break;
                case 5546:
                    BombWave=wave; bombCross=neo.Applying(t); BombAt=at;
                    break;
                case 5547: case 5548:
                    bool fire=id==5547;
                    // Keep personal expiries independent of the party sample
                    // in both packet orders. Two personal spells in one wave
                    // are contradictory even if a helper matches one of them.
                    if (mine) {
                        w.OwnBaitAt=w.OwnBaitAt==0?at:-1;
                        w.OwnFire=fire;
                        break;
                    }
                    if (w.Bait.At==0) w.Fire=fire;
                    w.Bait.Observe(at);
                    if (w.Fire!=fire) w.Bait.Conflict=true;
                    if (other.Bait.At!=0 && other.Fire==fire)
                        other.Bait.Conflict=w.Bait.Conflict=true;
                    break;
            }
        }
        internal bool? Spread(int wave)
        {
            ref var w=ref waves[wave-1];
            if (elementWave<0 || ElementAt(wave)<0) return null;
            // Each DPS gets one elemental mark. On the opposite wave our
            // Bomb supplies the application and clock, not another DPS's solo.
            if (elementWave==3-wave && wave==BombWave && neo.Real(bombCross).HasValue) return false;
            if (neo.Real(w.Cross) is not bool real) return null;
            if (wave==elementWave) return ownBolt==real;
            return elementWave!=0 || (real?w.Bolt:w.Water)!=0?false:null;
        }
        internal BombRule Bomb(int wave)
        {
            if (BombAt<0) return BombRule.Unknown;
            if (wave!=BombWave) return BombRule.None;
            return neo.Real(bombCross) switch { true=>BombRule.Still,false=>BombRule.Move,_=>BombRule.Unknown };
        }
        internal bool? GazeHolder(int wave)
        {
            ref var w=ref waves[wave-1];
            if (w.DpsGazeAt<=0) return null;
            // Recheck an outsider inference carried over from before death.
            // A newly assigned lane doesn't depend on either eye's visibility.
            if (w.InheritedDpsEye && !w.OwnGaze && w.DpsEye.Current(true)==null) return null;
            return w.OwnGaze;
        }
        internal bool? GazeReal(int wave) => GazeAt(wave)>=0?neo.Real(wave):null;
        internal Vector2? GazeLook(int wave,Vector2 here,bool real,out float lookCos)
        {
            lookCos=AimCos;
            static Vector2? Bearing(in Eye eye,bool dps,Vector2 from)
            {
                if (eye.Current(dps) is not { } pc) return null;
                var pos=pc.Position;
                var at=Xz(pos);
                if (!float.IsFinite(pos.Y) || !Inside(at) || Vector2.DistanceSquared(at,from)<.01f) return null;
                return Vector2.Normalize(at-from);
            }
            ref var w=ref waves[wave-1];
            if (!Inside(here) || w.Gaze.Conflict || w.SupportEye.Id==me ||
                Bearing(w.SupportEye,false,here) is not Vector2 toward) return null;
            if (!w.OwnGaze) {
                if (Bearing(w.DpsEye,true,here) is not Vector2 dps) return null;
                // The negative bisector faces away from both unless opposing
                // bearings make the aim unstable. Inverted eyes must share a cone.
                float dot=Vector2.Dot(toward,dps);
                if (real ? dot<=-.99f : dot<=.00001f) return null;
                if (!real) {
                    // cos(45° - separation/2) = sqrt((1 + sin(separation))/2).
                    float sin=MathF.Abs(toward.X*dps.Y-toward.Y*dps.X);
                    lookCos=MathF.Sqrt(.5f*(1+sin));
                }
                toward=Vector2.Normalize(toward+dps);
            }
            return real?-toward:toward;
        }
        internal bool? Fire(int wave)
        {
            ref var w=ref waves[wave-1];
            if (BaitAt(wave)<0) return null;
            return w.OwnBaitAt>0?w.OwnFire:w.Fire;
        }
        int ChaosSigns(bool fire) => chaos.SignsFor(fire?47902u:47903u);
        internal bool? Out(int wave) => Fire(wave) is bool fire ? ChaosSigns(fire) switch {
            1=>fire, 2=>!fire, _=>null
        } : null;
        // Durations assign the wave. The spell's own truth determines its
        // shape, so even two different spells of the same shape can disagree.
        internal bool BaitConflict(int wave,uint action=0)
        {
            ref var w=ref waves[wave-1];
            if (w.OwnBaitAt<0) return true;
            if (action==0) return Fire(wave) is bool known && ChaosSigns(known)==3;
            // A ground helper supersedes party predictions, not our own
            // assignment in either wave or the spell's actual Chaos tell.
            ref var other=ref waves[2-wave];
            bool fire=action is 47906 or 47907;
            if (w.OwnBaitAt>0 && w.OwnFire!=fire || other.OwnBaitAt>0 && other.OwnFire==fire) return true;
            int signs=ChaosSigns(fire);
            return signs!=0 && signs!=(action is 47906 or 47908?1:2);
        }
        internal string Trace => $"GC={neo.Real(1)}/{neo.Real(2)}/{neo.Real(3)} solo={Spread(1)}/{Spread(2)} bomb={Bomb(1)}/{Bomb(2)}@{BombAt} gaze={GazeHolder(1)}/{GazeHolder(2)} fire={Fire(1)}/{Fire(2)} out={Out(1)}/{Out(2)}";
    }

    internal sealed class Stomps(long start,float? rotation)
    {
        struct Foot
        {
            internal Vector2? Position;
            internal long? Cast,First;
            internal bool Done;
            internal readonly bool Due(long t) => Cast is long c && t-c is >=950 and <=2050;
        }
        Foot west,east;
        Vector2? south=rotation is float r && float.IsFinite(r)?Forward(r):null;
        bool badFrame,thawed,outside,done;
        List<Vector2>? disputedPads;
        long? blizzard,freeze,bang;
        int bait,roles,stacks;
        uint firstMarker,secondMarker;
        Vector2? stack1,stack2,exit;
        (Vector2 Goal,Vector2 Bend)? detour;
        readonly Vector2[] pools=new Vector2[8];
        int count;
        long poolDue;
        (string Step,string Risk,string Label)? warning;
        internal Hole[] Holes=[];
        // AnoMech checks until 139.83, not the laser at 137.67 or the
        // visual fade at 138.79. Live uses the remaining actors instead.
        const int DrillHoleWindow=2160;
        const int StompRepeat=2600;
        // The closer live pair is 7.08y from south. Even the two nearest
        // edges of these stops must leave the 6y first drop clear.
        const float BaitArrival=.45f,PairArrival=.6f;
        internal bool WatchingHoles(long t) => Practice ?
            !blizzard.HasValue && t-start<DrillHoleWindow && Holes.Length<11 : bait<2 || Holes.Length!=0;

        internal string Trace => $"bait={bait} firstStack={roles} stacks={stacks} W={west.First}/{west.Done} E={east.First}/{east.Done} frame={Point(south)} conflict={badFrame}/{disputedPads!=null}";
        internal bool Active(long t) => !done && t>=start && t-start<28000 &&
            (blizzard is long b?t-b<(Practice?16000:20500):t-start<11000);

        // The last Nothingness can give us the frame six seconds before Blizzard.
        // If the opener is missing, anchor the duplicate/expiry windows on its tells.
        void Bait(int wave,Vector2? pos)
        {
            if (wave<bait) return;
            if (wave>bait) { bait=wave; count=0; poolDue=0; detour=null; }
            if (pos is not Vector2 p || !Inside(p)) return;
            for (int i=0;i<count;i++) if (p==pools[i]) return;
            if (count<pools.Length) pools[count++]=p;
        }

        internal void Cast(long t,uint id,Vector2? pos,float? facing)
        {
            if (!Active(t)) return;
            switch (id) {
                case 47887: blizzard??=t; break;
                case 47855:
                    blizzard??=t-1900;
                    if (facing is float f && float.IsFinite(f)) {
                        var direction=Forward(f);
                        if (south is Vector2 s && Vector2.Dot(s,direction)<.99f) badFrame=true;
                        south=direction;
                    }
                    break;
                case 47885:
                    blizzard??=t-3050;
                    if (t-blizzard<7300) {
                        int wave=t-blizzard<4700?1:2;
                        Bait(wave,pos);
                        // The first helper starts the impact clock for the
                        // whole cluster. Later helpers cannot extend it.
                        if (wave==bait && poolDue==0) poolDue=t+3000;
                    }
                    break;
                case 47874:
                    blizzard??=t-3500;
                    Bait(1,null);
                    break;
                case 47856:
                    // The first short tower cast starts only after both snapshots.
                    Bait(2,null);
                    Tower(t,pos);
                    break;
                case 47889 when !Practice: freeze??=t; break;
                case 47877 when !Practice: bang??=t; break;
            }
        }

        internal void Stack(long t,IPlayerCharacter pc)
        {
            if (!Active(t) || stacks==2) return;
            // The second icon can precede the first EAST stomp. It confirms
            // the opposite role, but is not itself permission to swap.
            bool second=stacks!=0 || t-blizzard>=7800;
            if (second && pc.EntityId==firstMarker) return;
            blizzard??=t-3500;
            ref uint marker=ref (second?ref secondMarker:ref firstMarker);
            marker=marker==0 || marker==pc.EntityId?pc.EntityId:uint.MaxValue;
            roles|=(pc.GetRole()==CombatRole.DPS)^second?1:2;
        }

        internal void KnockDown(long t,ulong primary,IEnumerable<IPlayerCharacter> party)
        {
            if (!Active(t) || stacks==2) return;
            bool second=t-blizzard>=11500 || freeze.HasValue || bang.HasValue;
            if (!second && stacks==1) return;
            // Big Bang repeats the main target's position at each hit, not
            // the helper or a random stack member. Never follow them afterward.
            uint marker=second?secondMarker:firstMarker;
            IPlayerCharacter? target=null;
            foreach (var pc in party) {
                if (pc.EntityId!=primary && pc.EntityId!=marker) continue;
                target=pc;
                if (pc.EntityId==primary) break;
            }
            if (target!=null) {
                roles|=(target.GetRole()==CombatRole.DPS)^second?1:2;
                var at=Xz(target.Position);
                if (!Practice && Inside(at)) {
                    if (second) stack2=at;
                    else stack1=at;
                }
            }
            stacks=second?2:1;
            done=Practice && second;
        }

        void Tower(long t,Vector2? pos,uint impact=0)
        {
            if (south is not Vector2 s || badFrame) return;
            Vector2 axis=new(s.Y,-s.X);
            // Unmitigated Impact can confirm a failed stomp, but its helper
            // doesn't place a pad or contradict the measured tower frame.
            bool failure=impact==47857;
            bool right;
            if (pos is Vector2 p && Inside(p) && (impact==0 || Vector2.DistanceSquared(p,Centre)>1)) {
                right=Vector2.Dot(p-Centre,axis)>0;
                // Allow for rounding a rotated pad at the 3y observation limit.
                if (Vector2.DistanceSquared(p,Centre+(right?10:-10)*axis)>9.0001f) {
                    // A misplaced pad cannot date either foot, but it still
                    // blocks a walk. Don't infer its expiry from the other hits.
                    if (!failure) (disputedPads??=[]).Add(p);
                    return;
                }
            } else {
                // A disappearing helper can lose its effect position. Match only
                // one observed 1.5s cast, never simply count hits across sides.
                if (impact==0 || west.Due(t)==east.Due(t)) return;
                right=east.Due(t);
                pos=null;
            }
            ref var foot=ref (right?ref east:ref west);
            // A failed tower can send both effects. The same foot repeats
            // after ~2.6s, not on the next global hit.
            if (impact!=0 && foot.First is long first && t-first<1800) return;
            if (!failure) foot.Position=pos??foot.Position;
            if (impact==0) { foot.Cast=t; return; }
            if (foot.First.HasValue || t-blizzard>=(right?11200:9900)) foot.Done=true;
            else foot.First=t;
        }

        internal void Hit(long t,uint id,uint source,Vector2? pos)
        {
            if (!Active(t)) return;
            switch (id) {
                case 47885:
                    // First hit slightly precedes the second snapshot. Don't
                    // leave the corner on it, or clear the new set of puddles.
                    if (t-blizzard>=7900) count=0;
                    break;
                case 47856: case 47857: Tower(t,pos,id); break;
                case 47889 when !Practice: thawed=true; break;
                case 47878 when !Practice: done=true; break;
            }
        }

        static float ImpactReach(long t,long due) => Math.Max(0,due-t-300)*.006f;

        // Freeze spans Knock Down 2 and the exit. Reaching a dry spot is
        // not a release. Keep the action (not a zero clock) through a late hit.
        internal const string Motion="BLIZZARD · KEEP MOVING";
        internal long? FreezeDue(long t) =>
            !thawed && freeze is long f && t-f is >=0 and <4500 ? f+4000 : null;

        Cue Exit(long t,Vector2? corner,Vector2 here,long? freezeDue,long impact)
        {
            long due=freezeDue??impact;
            bool move=freezeDue.HasValue;
            const string check="CHECK BIG BANG · OUT of stacks";
            if (stack1 is not Vector2 first || stack2 is not Vector2 second || corner is not Vector2 goal || !Inside(here))
                return new(check,Due:due,KeepMoving:move);
            string text=move?"BIG BANG · OUT":"BIG BANG · OUT of both stacks";
            bool Clear(Vector2 p,float min) => Vector2.DistanceSquared(p,Centre)<=361 &&
                Vector2.DistanceSquared(p,Centre)>=min && Vector2.DistanceSquared(p,first)>=min &&
                Vector2.DistanceSquared(p,second)>=min;
            // The exit is disposable. Freeze can carry us all the way
            // around a blast; don't run back across it when the check ends.
            if (Clear(here,outside?7.25f*7.25f:7.5f*7.5f) &&
                (Holes.Length==0 || BlackHoles.Clear(Holes,here,here))) {
                if (move) exit=null;
                else if (!outside || exit is not Vector2 hold || Vector2.DistanceSquared(here,hold)>1) exit=here;
                outside=true;
                return new(move?Motion:text,exit,Due:due,KeepMoving:move,Arrival:1);
            }

            // Prefer a flank that never cuts into another blast. Inside
            // the overlap there may be no direction away from all three.
            bool Lane(Vector2 p,Vector2 at) =>
                Vector2.Dot(here-at,p-here)>=0 || BlackHoles.Segment(at,here,p)>=7;
            bool Flank(Vector2 p) => Lane(p,Centre) && Lane(p,first) && Lane(p,second);
            bool Escape(Vector2 p) => Clear(p,7.5f*7.5f) && (Holes.Length==0 || BlackHoles.Clear(Holes,here,p));
            if (outside || exit is not Vector2 old || !Escape(old) || !Flank(old) && !CanWalkBefore(t,impact,here,old)) {
                exit=null;
                Vector2? crossing=null;
                // Keep the first legal flank if a wider one would miss Big Bang.
                bool Take(Vector2 p)
                {
                    if (!Escape(p)) return false;
                    if (!Flank(p)) {
                        if (exit==null && crossing==null && CanWalkBefore(t,impact,here,p)) crossing=p;
                        return false;
                    }
                    exit??=p;
                    if (Holes.Length!=0 && (Vector2.Distance(here,p)>WalkReach(t,impact) ||
                        BlackHoles.Corridor(Holes,here,p,null)<BlackHoles.SteeringRoom)) return false;
                    exit=p;
                    return true;
                }
                const float radius=7.65f;
                ReadOnlySpan<Vector2> blasts=stackalloc Vector2[] { Centre,first,second };
                var direction=Vector2.Normalize(goal-Centre);
                bool found=false;
                foreach (var centre in blasts) {
                    var away=here-centre;
                    if (away.LengthSquared()>=radius*radius) continue;
                    var radial=centre+radius*(away.LengthSquared()<.001f?direction:Vector2.Normalize(away));
                    if (Take(radial)) { found=true; break; }
                }
                for (int i=0;!found && i<16;i++)
                    found=Take(Centre+Rotate((i<8?radius:17)*direction,i*MathF.PI/4));
                exit??=crossing;
            }
            outside=false;
            return new(exit==null?check:text,exit,Due:due,KeepMoving:true,Rapid:true);
        }

        bool Dry(Vector2 at,float radius=6)
        {
            for (int i=0;i<count;i++)
                if (Vector2.DistanceSquared(at,pools[i])<=radius*radius) return false;
            return true;
        }

        bool ClearOfDisputedPads(Vector2 from,Vector2 to)
        {
            if (disputedPads!=null)
                foreach (var pad in disputedPads)
                    if (BlackHoles.Segment(pad,from,to)<=5.25f) return false;
            return true;
        }

        // Holes block the whole walk. Blizzard only permits crossing the
        // prefix we can finish before the earliest helper hits. The rest
        // of the leg (not just our predicted feet) must miss every drop.
        // Callers check the destination and every bend for dry ground.
        bool ClearLeg(Vector2 from,Vector2 to,float escape=0)
        {
            if (!ClearOfDisputedPads(from,to) || Holes.Length!=0 && !BlackHoles.Clear(Holes,from,to)) return false;
            if (count==0) return true;
            if (escape>0) {
                from=NearestInDisc(to,from,escape);
                if (from==to) return true;
            }
            for (int i=0;i<count;i++)
                if (BlackHoles.Segment(pools[i],from,to)<=6) return false;
            return true;
        }

        // The first tower can be later than Knock Down. Reach its side
        // of the HOLD gap before the stack and stay there through any turn.
        readonly record struct KnockLane(Vector2 Axis,float Edge,float Reach)
        {
            bool Clear(Vector2 p) => Vector2.Dot(p-Centre,Axis)>=Edge;
            internal bool Allows(Vector2 here,Vector2 goal,Vector2? via=null)
            {
                if (Edge==0) return true;
                // Never cross late through the active mid stack. An escape
                // on our own side does not need to reach the tower in time.
                float start=Vector2.Dot(here-Centre,Axis);
                if (start>=0 && (via is not Vector2 turn || Vector2.Dot(turn-Centre,Axis)>=Math.Min(start,Edge)))
                    return true;
                float reach=Reach;
                if (via is Vector2 bend) {
                    float leg=Vector2.Distance(here,bend);
                    if (reach<leg) return Clear(NearestInDisc(bend,here,reach)) && Clear(bend);
                    reach-=leg;
                    here=bend;
                }
                return Clear(NearestInDisc(goal,here,reach));
            }
        }

        // Do not let a clipped start mask a second hole ahead. A fixed
        // drop inside the steering buffer likewise can't be moved farther out.
        float Room(Vector2 here,Vector2 to,Vector2? via)
        {
            float room=BlackHoles.SteeringRoom;
            foreach (var h in Holes) {
                var p=h.Pos;
                if (Vector2.Dot(here-p,(via??to)-here)<0 && (via.HasValue || Vector2.Dot(to-p,here-to)<0))
                    room=Math.Min(room,BlackHoles.Segment(p,here,via??to));
                if (via is Vector2 turn && Vector2.Dot(to-p,turn-to)<0)
                    room=Math.Min(room,BlackHoles.Segment(p,turn,to));
            }
            return room;
        }

        // The countdown ranks legal walks; only active hazards veto one.
        // Even a late player still needs a safe line to the assigned seat.
        Vector2? Bend(long t,Vector2 here,in Cue cue,bool direct,KnockLane lane=default,float escape=0)
        {
            var pinned=detour;
            detour=null;
            if (direct && (!cue.KeepMoving || Holes.Length==0)) return null;
            var to=cue.To!.Value;
            var delta=to-here;
            float chord=delta.Length(),budget=WalkReach(t,cue.Due);
            const float wide=BlackHoles.SteeringRoom;
            float straight=direct?Room(here,to,null):0;
            if (direct && (straight>=wide || chord>=budget)) return null;
            // Only the first leg after Nothingness can leave a clipped margin.
            bool Valid(Vector2 p) => Dry(p) && lane.Allows(here,to,p) &&
                (bait==0?BlackHoles.ExitClear(Holes,here,p):ClearLeg(here,p,escape)) && ClearLeg(p,to);
            (bool Late,bool Tight,float Cost) Rank(float room,float length) => length>budget
                ? (true,true,length) : (false,room<wide,length+4*(wide-room));
            var best=direct?Rank(straight,chord):(Late:true,Tight:true,Cost:float.PositiveInfinity);
            if (pinned is { } old && old.Goal==to && (Holes.Length==0 || Vector2.Dot(old.Bend-here,delta)>0) &&
                Valid(old.Bend)) {
                float room=Room(here,to,old.Bend);
                var rank=Rank(room,Vector2.Distance(here,old.Bend)+Vector2.Distance(old.Bend,to));
                // Keep a safe pin through small corrections. If we drift
                // inward, keep it as a fallback while looking for more room.
                if (room>=BlackHoles.SteerAt && (!rank.Late || !direct && chord>=budget)) {
                    detour=old;
                    return old.Bend;
                }
                if (rank.CompareTo(best)<0) {
                    detour=old;
                    best=rank;
                }
            }
            void Consider(Vector2 p)
            {
                if (Vector2.DistanceSquared(p,Centre)>19*19) return;
                float length=Vector2.Distance(here,p)+Vector2.Distance(p,to);
                if (!best.Late && length>budget || (!best.Tight || best.Late) && length>=best.Cost || !Valid(p)) return;
                float room=Room(here,to,p);
                var rank=Rank(room,length);
                if (rank.CompareTo(best)>=0) return;
                detour=(to,p);
                best=rank;
            }

            var normal=bait==0?Vector2.UnitX:Vector2.Normalize(new Vector2(-delta.Y,delta.X));
            ReadOnlySpan<float> poolRadii=[6.5f,7.5f,9,11.5f];
            ReadOnlySpan<float> holeRadii=[wide,4,4.5f,5,5.5f,6.5f,7.5f,9,11.5f];
            for (int i=0;i<count+Holes.Length;i++) {
                bool pool=i<count;
                var obstacle=pool?pools[i]:Holes[i-count].Pos;
                if (BlackHoles.Segment(obstacle,here,to)>(pool?6:wide)) continue;
                if (!pool) {
                    // Meet the two tangents on either flank. A narrow pair
                    // can need a much wider turn than a single obstacle.
                    static float Cross(Vector2 a,Vector2 b) => a.X*b.Y-a.Y*b.X;
                    var a=obstacle-here;
                    var b=obstacle-to;
                    const float radius=wide+.001f;
                    float d=a.LengthSquared()-radius*radius,e=b.LengthSquared()-radius*radius;
                    if (d>0 && e>0) {
                        var along=MathF.Sqrt(d)*a;
                        var back=MathF.Sqrt(e)*b;
                        for (int sign=-1;sign<=1;sign+=2) {
                            var u=along+sign*radius*new Vector2(-a.Y,a.X);
                            var v=back-sign*radius*new Vector2(-b.Y,b.X);
                            float cross=Cross(u,v),distance=Cross(delta,v);
                            if (distance*cross>0 && Cross(delta,u)*cross>0)
                                Consider(here+(distance/cross)*u);
                        }
                    }
                }
                // Nearby drops, an arena edge or a clipped start may rule
                // out both tangents. Keep legal tighter alternatives too.
                var step=normal;
                for (int j=0;j<16;j++) {
                    foreach (float r in pool?poolRadii:holeRadii) Consider(obstacle+r*step);
                    step=new(.9238795f*step.X-.3826834f*step.Y,.3826834f*step.X+.9238795f*step.Y);
                }
            }
            return detour?.Bend;
        }

        Cue FirstBait(long t,Vector2 here,Vector2 target,Vector2 corner,bool right)
        {
            const string step="BLIZZARD 1 · DPS south";
            const string blocked=step+" · CHECK HOLES";
            long due=blizzard+3050??0;
            if (!BlackHoles.Clear(Holes,target,target))
                return new Cue(blocked,Due:due,KeepMoving:true,Rapid:true);
            if (!Inside(here)) return Cue.Unverified(blocked,target,due,markerOnly:true);
            bool clear=BlackHoles.Clear(Holes,here,here);
            bool ready=clear && Vector2.DistanceSquared(here,target)<=BaitArrival*BaitArrival;
            bool direct=ready || BlackHoles.ExitClear(Holes,here,target);
            if (!clear && !direct) {
                foreach (var h in Holes)
                    if (Vector2.DistanceSquared(h.Pos,here)<=BlackHoles.SparkRadius*BlackHoles.SparkRadius)
                        return Cue.Unverified(blocked+" · MOVE OUT",target,due,markerOnly:true);
            }
            var cue=BlackHoles.Clear(Holes,target,corner)
                    ? new Cue(step,target,corner,right?"Then PAIR SE":"Then PAIR SW",due,
                        KeepMoving:!ready,Arrival:BaitArrival,PreviewAt:due)
                    : new Cue(step,target,Due:due,KeepMoving:!ready,Arrival:BaitArrival);
            if (Bend(t,here,cue,direct) is Vector2 turn) return cue.Via(turn) with { Rapid=true };
            return direct?cue:Cue.Unverified(blocked,target,due,markerOnly:true);
        }

        internal Cue? Read(long t,int slot,Vector2 here)
        {
            if (!Active(t)) return null;
            if (Practice && Holes.Length!=0 && t-start>=DrillHoleWindow) Holes=[];
            long age=t-(blizzard??start);
            bool right=(slot&1)!=0;
            Vector2 s=south.GetValueOrDefault(),side=(right?1:-1)*new Vector2(s.Y,-s.X);
            bool frame=south.HasValue && !badFrame;
            // AnoMech staggers the two seats within each pair to keep both
            // clear of the 6y puddles, including the second tower approach.
            Vector2 corner=Centre+(Practice?(slot<2?8*side+10*s:10*side+9*s):6.93f*(side+s));
            long? freezeDue=FreezeDue(t);
            bool move=freezeDue.HasValue;
            var foot=right?east:west;
            var nominal=Centre+10*side;
            Vector2 tower=(foot.Position??nominal)+(Practice?(slot<2?-1.5f:1.5f)*s:Vector2.Zero);
            // Split the spare width along Kefka's east-west axis, not the
            // tangential drift. Nominal HOLD lanes end at 1.5y and start at
            // 8.5y. Even at the innermost pad (7y), mid keeps a .25y seat
            // and the two lanes stay 6.75y apart for the 6y Knock Down.
            static float Share(Vector2 pad,Vector2 axis) =>
                Math.Clamp((Vector2.Dot(pad-Centre,axis)-7)*.5f,0,1.5f);
            const float knockGap=6.75f;
            static float TowerEdge(Foot pad,Vector2 axis) =>
                pad.Position is Vector2 at?7+Share(at,axis):8.5f;
            static float MidEdge(Foot pad,Vector2 axis) =>
                pad.Position is Vector2 at?Math.Max(.25f,Share(at,axis)):.25f;
            float towerEdge=TowerEdge(foot,side);
            long secondKnock=blizzard+14060??0;
            // An anomalous pad invalidates the nominal fallback, not an
            // independently measured seat. Its footprint still blocks Guide.
            bool badTower=disputedPads!=null && !foot.Position.HasValue;
            bool stayOut=roles==1 && stacks==1 && foot.Done && frame && !thawed && age<15000;
            // Away from the assigned lane the stack can use the full
            // tangential radius. Keep the same 6.75y gap from its edge.
            const float soakRadius=2.5f, outsideRadius=soakRadius+knockGap;
            bool Outside(Vector2 p) => !badTower && Vector2.Dot(p-Centre,side)+.0001f>=towerEdge ||
                Vector2.DistanceSquared(p,Centre)>=outsideRadius*outsideRadius;
            // Once Knock Down has actually hit, mid no longer needs a tight
            // stack. Stay out of both 5y pads, including the possible 3y
            // displacement of an unseen one.
            static bool OffPad(Vector2 p,Foot pad,Vector2 axis) => pad.Done ||
                (pad.Position is Vector2 at
                    ? Vector2.DistanceSquared(p,at)>5.25f*5.25f
                    : Vector2.DistanceSquared(p,Centre+10*axis)>8.25f*8.25f);
            bool CanWait(Vector2 p,bool mid)
            {
                // An early first stomp doesn't remove the Knock Down gap.
                if (!mid) return Vector2.Dot(p-Centre,side)>=towerEdge;
                return OffPad(p,foot,side) && OffPad(p,right?west:east,-side);
            }
            bool InSoak(Vector2 p,bool mid)
            {
                float along=Vector2.Dot(p-Centre,side);
                if (mid) return along<=MidEdge(foot,side) && -along<=MidEdge(right?west:east,-side);
                if (foot.Position is not Vector2 pad)
                    return along>=8.5f && Vector2.DistanceSquared(p,nominal)<=1.85f*1.85f;
                // Tolerate float roundoff at an exactly 3y inward shift,
                // including the two solo seats perpendicular to this axis.
                return along+.0001f>=towerEdge && Vector2.DistanceSquared(p,pad)<=16;
            }
            long StompDue(Foot pad,bool eastPad) =>
                pad.First is long first && !(pad.Cast>first)?first+StompRepeat:
                pad.Cast+1500??blizzard+(eastPad?9900:8600)??0;
            Cue Guide(string text,Vector2 to,long due,Vector2? later=null,string after="",long previewAt=0,string? go=null)
            {
                bool mid=to==Centre;
                bool waiting=bait==2 && (mid?roles==1 && stacks==1:roles==2 && foot.First.HasValue);
                float radius=waiting?(mid?6:5):bait==1?PairArrival:Practice && !mid?1.5f:soakRadius;
                bool wet=!Dry(here);
                bool rapid=move || wet;
                bool ready=!rapid && (stayOut ? Outside(here) : Vector2.DistanceSquared(here,to)<=radius*radius &&
                    (bait==1 || (waiting?CanWait(here,mid):InSoak(here,mid))));
                // Wave one clears before the pair leaves. Wave two can
                // still cover the swap when the west stomp goes off.
                if (later is Vector2 next && (bait==2 && !Dry(next) || !ClearOfDisputedPads(to,next) ||
                    Holes.Length!=0 && !BlackHoles.Clear(Holes,to,next))) {
                    later=null; after=""; previewAt=0;
                }
                var cue=new Cue(ready?text:go??text,to,later,after,due,KeepMoving:!ready,Arrival:radius,
                    Clock:waiting?(mid?right?"E stomp":"W stomp":"Stack"):null,PreviewAt:previewAt,Rapid:rapid);
                Cue Warn(string risk,bool covered=false)
                {
                    if (warning is not { } old || old.Step!=text || old.Risk!=risk)
                        warning=(text,risk,text+" · "+risk);
                    return covered?new Cue(warning.Value.Label,Due:due,KeepMoving:true,Rapid:true):
                        Cue.Unverified(warning.Value.Label,to,due,markerOnly:true);
                }
                if (Holes.Length!=0 && !BlackHoles.Clear(Holes,to,to))
                    return Warn("CHECK HOLES",covered:true);
                if (!Dry(to)) return Warn("CHECK BLIZZARD",covered:true);
                if (!ClearOfDisputedPads(to,to)) return Warn("CHECK STOMPS",covered:true);
                if (!Inside(here)) return Warn("CHECK HOLES");

                // The clock only matters for crossing an active hazard.
                // Never reject a dry approach because the soak is far away.
                float escape=count==0 || poolDue==0?0:ImpactReach(t,poolDue);
                var lane=bait==2 && !mid && stacks==0
                    ? new KnockLane(side,towerEdge,ImpactReach(t,blizzard+8520??0)) : default;
                bool direct=ClearLeg(here,to,escape);
                if (direct && !lane.Allows(here,to)) return Warn("CHECK KNOCK DOWN");
                if (Bend(t,here,cue,direct,lane,wet?escape:0) is Vector2 turn)
                    return cue.Via(turn) with { Rapid=true };
                return direct?cue:Warn(!ClearOfDisputedPads(here,to)?"CHECK STOMPS":
                    BlackHoles.Clear(Holes,here,to)?"CHECK BLIZZARD":"CHECK HOLES");
            }
            if (stayOut) {
                // Stay on the same flank until the support hit, even if
                // the countdown expires. Live freeze forbids standing still.
                if (Outside(here) && Dry(here) && BlackHoles.Clear(Holes,here,here) && ClearOfDisputedPads(here,here)) {
                    if (move) return new Cue("DO NOT STACK",Due:secondKnock,KeepMoving:true);
                    if (badTower || Vector2.DistanceSquared(here,tower)>16 || !ClearLeg(here,tower))
                        return new Cue("HOLD · DO NOT STACK",Due:secondKnock);
                    return new Cue("DO NOT STACK",tower,Due:secondKnock,Arrival:4);
                }
                // Don't send someone who already crossed mid back through
                // the stack. Escape outward on their current side instead.
                var away=here-Centre;
                if (badTower && (away==Vector2.Zero || !Inside(here)))
                    return new Cue("OUT · DO NOT STACK",Due:secondKnock,KeepMoving:true);
                var aim=badTower || Vector2.Dot(away,tower-here)<0 ? Centre+10*Vector2.Normalize(away) : tower;
                return Guide("OUT · DO NOT STACK",aim,secondKnock);
            }
            if (move || bang.HasValue) {
                // Both casts start BEFORE Knock Down 2. The DPS stacking second
                // keep moving inside the stack until its actual snapshot.
                if (stacks<2 && roles!=1 && !thawed) {
                    if (roles!=2 || age>=15000) return new Cue("CHECK STACK 2");
                    return Guide("STACK 2 · mid",Centre,secondKnock);
                }
                if (bang is long b && t-b<5600) return Exit(t,frame?corner:null,here,freezeDue,b+5000);
                return freezeDue is long due?new Cue(Motion,Due:due,KeepMoving:true):null;
            }
            if (stacks==2 || freeze.HasValue) return null;
            if (!frame) return blizzard.HasValue || badFrame?new Cue("CHECK KEFKA · relative north"):null;
            if (bait==0) {
                if (blizzard.HasValue && age>3800) return new Cue("CHECK BLIZZARD 1");
                // The icon can arrive before the Knock Down cast. It gives
                // us a role, not permission to chase or leave a missed drop.
                if (roles==3) return new Cue("CHECK STACK ROLE");
                if (roles!=0) return null;
                return FirstBait(t,here,Centre+(Practice?5:5.5f)*s,corner,right);
            }

            if (bait==1) {
                if (age>6500) return new Cue("CHECK BLIZZARD 2 · leave puddles");
                string pair=right?"PAIR SE":"PAIR SW";
                long due=blizzard+6100??0;
                return roles==1 || roles==2 && !badTower
                    ? Guide(pair,corner,due,roles==1?Centre:tower,roles==1?"Then STACK mid":right?"Then TOWER E":"Then TOWER W",due)
                    : Guide(pair,corner,due);
            }
            if (roles is not (1 or 2)) return new Cue("CHECK STACK ROLE · leave puddles");
            // The pad is needed to take a tower, not to join a known
            // mid stack. Only our own stomp AND Knock Down release a swap.
            bool swapped=stacks==1 && foot.First.HasValue;
            if (badTower && (swapped?roles==1:roles==2)) return new Cue("CHECK STOMPS · tower position");
            if (!swapped) {
                if (stacks==0 && (foot.Done || age>9200)) return new Cue("CHECK SWAP · stack 1");
                if (foot.Done || age>(right?10500:9200)) return new Cue(right?"CHECK E stomp":"CHECK W stomp");
                long stomp=StompDue(foot,right);
                long stack=blizzard+8520??0;
                if (badTower) return Guide("STACK 1 · mid",Centre,stacks==0?stack:foot.Cast+1500??0);
                long swap=foot.First.HasValue?stack:stacks==0?Math.Max(stack,stomp):stomp;
                return roles==1?Guide("STACK 1 · mid",Centre,stacks==0?stack:stomp,
                        tower,right?"Next · TOWER E 2":"Next · TOWER W 2",swap):
                    Guide(right?"TOWER E 1":"TOWER W 1",tower,foot.First.HasValue?stack:stomp,
                        Centre,"Next · STACK 2",swap);
            }
            if (roles==2) return age<14600?Guide("STACK 2 · mid",Centre,secondKnock,go:"GO · STACK 2 · mid"):null;
            if (age>(right?13100:11800))
                return age<15000 ? new Cue("CHECK STOMP · DO NOT STACK",Due:secondKnock) : null;
            return Guide(right?"TOWER E 2":"TOWER W 2",tower,foot.First+StompRepeat??0,
                go:right?"GO · TOWER E 2":"GO · TOWER W 2") with { Rapid=true };
        }
    }

    internal enum Shape { Missing, Stack, Spread, Cone }
    internal readonly record struct MitWindow(long At,long Hit,uint Boss,bool OnRecast,long Through,int Warning)
    {
        // Stop calling NOW before application (~0.6–0.7s) becomes too late.
        // An action already dispatched can still report use before the hit.
        internal long Until => Hit-900;
    }
    internal sealed class MitigationTimeline
    {
        // One forward pass per pull. A landmark can skip missed mechanics;
        // a repeated cast hook, helper or target packet can't restart one.
        enum Step
        {
            Start, Graven, Mystery, TrapTell, Trap, Light, Trap2, Light2, Tele,
            EmbraceTell, Embrace, Forsaken, JudgmentTell, Judgment, Trine, Wings,
            Split, Bowels, Thunder, Blaster, Quake, Thunder5, Stomp,
            Autos, Inferno, Upsurge, Release,
            Repeater, Orchestra, Repeater2, Finale
        }
        readonly MitWindow[] windows=new MitWindow[4];
        MitWindow crystal;
        Step step;
        long impact,lastThunder,confirmBy;
        int thunders;
        bool openingMystery;

        internal void Reset()
        {
            step=Step.Start;
            impact=lastThunder=confirmBy=thunders=0;
            openingMystery=false;
            crystal=default;
            Array.Clear(windows);
        }
        // A forecast expires shortly after the expected confirmation, not
        // at the predicted hit. It can never reach NOW on its own.
        internal MitWindow? Window(long t,int slot,bool used=false) =>
            (uint)slot<4 && t<(used?windows[slot].Hit:windows[slot].Until) &&
            (confirmBy==0 || t<confirmBy) ? windows[slot] : null;

        // Bowels damage to long Fire or Water is 47.1s. The first Thunder
        // circle is a fallback; Implosion itself repeats in Black Hole.
        void LongCrystal(long hit)
        {
            if (crystal.Hit==0) crystal=new(hit-5000,hit,0,false,hit,MitigationLead);
        }
        internal MitWindow? Crystal(long t,bool used=false) =>
            step<Step.Blaster && t>=crystal.At-crystal.Warning && t<(used?crystal.Hit:crystal.Until) ? crystal : null;

        // Relative to the predicted hit, not to combat start. Schedule all
        // four seats even when the local assignment isn't known yet.
        void Plan(Step next,long due,long confirmation=0)
        {
            if (next<=step) return;
            // Mystery and Fire also pair up at the last gaze. Require the
            // opening Graven sequence even if that gaze packet was missed.
            if (next==Step.Mystery)
                openingMystery=step==Step.Graven && due-impact is >=9500 and <=12500;
            step=next;
            impact=due;
            confirmBy=confirmation;
            Array.Clear(windows);
            // For paired hits a matching debuff must last through both.
            void Set(int slot,uint boss,int lead=1500,int later=0,bool recast=false,int span=0)
            {
                long hit=due+later, press=hit-lead;
                windows[slot]=new(press,hit,boss,recast,span>0?hit+span:press+10000,
                    next==Step.Thunder?14600:MitigationLead);
            }
            void Group(int lead,int later=0,int span=0)
            {
                Set(0,19506,lead,later,span:span); Set(2,0,lead,later); Set(3,19506,lead,later,span:span);
            }

            switch (next) {
                case Step.Graven: Set(2,0,2100); break;
                case Step.Mystery: Set(0,19504); break;
                case Step.TrapTell:
                case Step.Trap: Set(3,19504,2200,span:13200); break;
                case Step.Light: Set(1,19504,1400); break;
                case Step.Trap2: Set(2,0,2400); break;
                case Step.Light2: Set(0,19504,1400); break;

                case Step.EmbraceTell:
                case Step.Embrace:
                    Set(1,19506); // M2's own press expires before the forecast opens.
                    if (confirmBy!=0) Group(1400,15200,13300);
                    break;
                case Step.Forsaken: Group(1400,span:13300); break;
                case Step.JudgmentTell:
                case Step.Judgment: Group(1500); break;
                case Step.Wings: Set(1,19506,2000); break;

                case Step.Bowels: Set(0,Chaos); break;
                case Step.Thunder: Set(3,Exdeath,span:3300); break;
                case Step.Blaster: Set(1,Chaos); Set(2,0); break;
                case Step.Quake: Set(0,Chaos); break;
                case Step.Thunder5:
                    Set(1,Chaos); Set(3,Exdeath,span:3300);
                    Set(2,0,later:13250); // Sixth laser; covers seven and eight.
                    break;
                case Step.Stomp: Set(0,Chaos); break;

                case Step.Autos: Set(1,18475,6000); break;
                case Step.Inferno: Set(2,0); break;
                case Step.Upsurge: Set(0,18475); Set(3,18475); break;

                // D3 starts in the transition dialogue, then on cooldown.
                case Step.Repeater: Set(2,0,13100); break;
                case Step.Orchestra: Set(1,19511,1000); break;
                case Step.Repeater2:
                    Set(0,19511,7400); Set(3,19511,7400); // After tower three.
                    Set(2,0,5050,recast:true);
                    break;
                case Step.Finale:
                    Set(1,19511,1150);
                    Set(0,19511,1100,16300); Set(3,19511,1100,16300);
                    Set(2,0,2000,16300,true);
                    break;
            }
        }

        internal void Observe(long t,uint action,bool hit)
        {
            // Prefer the preceding tell for a full countdown. The cast
            // itself can still start the reminder if that tell was missed.
            switch (action,hit) {
                case (50179,false): Plan(Step.Graven,t+15800); break;
                case (50401,true): Plan(Step.Graven,t+7600); break;
                case (48370,false): Plan(Step.Mystery,t+11100); break;
                case (47764,false): Plan(Step.Mystery,t+5000); break;
                // Flagrant Fire III lands ~0.8s after Mystery, ~3.38s
                // before Trap. Allow the Wave hit to confirm it as well.
                case (47778 or 47779,true) when step==Step.Mystery && openingMystery &&
                    t-impact is >=250 and <=1500:
                    Plan(Step.TrapTell,t+3380+8100,t+5000); break;
                case (47782,false): Plan(Step.Trap,t+8100); break;
                // Wave Cannon lands ~850 ms after the Trap cast. Recover a
                // missed cast without restarting the timer on other targets.
                case (47784,true): Plan(Step.Trap,t+7250); break;
                case (47783,true): Plan(Step.Light,t+13100); break;
                case (47765,false): Plan(Step.Trap2,t+35800); break;
                case (47788,true) when step==Step.Light && t-impact>30000:
                    Plan(Step.Trap2,t+12200); break;
                case (47791,true): Plan(Step.Light2,t+11500); break;
                case (50722,false):
                    Plan(step>=Step.Trap2 || step==Step.Light && t-impact>30000 ?
                        Step.Light2:Step.Light,t+5000);
                    break;

                case (47801,false): Plan(Step.Tele,t); break;

                // P1's final gaze gives the full preview; the actual P2
                // cast advances once more to correct the transition timing.
                case (47795 or 47796,true): Plan(Step.EmbraceTell,t+33700); break;
                case (49740,false):
                    // Only the transition Embrace predicts Forsaken's cast
                    // 13.2s later. An isolated Embrace could be after Wings.
                    bool first=step==Step.EmbraceTell && t-impact is >=-7000 and <=-3000;
                    Plan(Step.Embrace,t+5000,first?t+14000:0); break;
                case (47804,false): Plan(Step.Forsaken,t+7000); break;
                // The final Past's/Future's End starts ~80s after Forsaken
                // (third: ~59s). Use the boss tell, not the staggered clones.
                case (47826 or 47827,_) when step==Step.Forsaken && t-impact>70000:
                    Plan(Step.JudgmentTell,t+(hit?20650:27050)); break;
                case (47805,false): Plan(Step.Judgment,t+5000); break;
                case (47805,true): case (47839,false): Plan(Step.Trine,t); break;
                case (47821 or 47822,_): Plan(Step.Wings,t+(hit?10200:14150)); break;
                case (50311,false): Plan(Step.Wings,t+4000); break;

                case (50167,false): Plan(Step.Split,t); break;
                case (49890 or 49891,false):
                    if (step>=Step.Thunder) Plan(Step.Quake,t+17200);
                    else Plan(Step.Bowels,t+22400);
                    break;
                case (47858,_):
                    if (!hit) Plan(Step.Bowels,t+5000);
                    LongCrystal(t+(hit?47100:52100));
                    break;
                // Prepare at the circle, but time NOW to the later double TB.
                case (47890,_):
                    Plan(Step.Thunder,t+(hit?9100:16100));
                    LongCrystal(t+(hit?27900:34900));
                    break;
                case (47881,false):
                    // The five sets are at least 17s apart. Despair below
                    // identifies set five even if we missed earlier sets.
                    if (thunders!=0 && t-lastThunder<10000) break;
                    lastThunder=t;
                    if (++thunders==1) Plan(Step.Thunder,t+5000);
                    else if (thunders==5) Plan(Step.Thunder5,t+5000);
                    break;
                case (47859 or 47862,true) when step==Step.Thunder && t>impact:
                    Plan(Step.Blaster,t+11200); break;
                case (47860 or 47861,true) when step==Step.Thunder && t>impact:
                    Plan(Step.Blaster,t+10200); break;
                case (47872 or 47891,false): Plan(Step.Blaster,t+850); break;
                case (50545 or 50546,false): Plan(Step.Quake,t+5000); break;
                case (47852,false): Plan(Step.Thunder5,t+9500); break;
                case (47854,false) when step==Step.Quake && t-impact<90000:
                    Plan(Step.Thunder5,t+9400); break;
                case (47887,false): Plan(Step.Stomp,t+6800); break;
                case (47855,false): Plan(Step.Stomp,t+5000); break;

                case (50718,false): Plan(Step.Autos,t+19550); break;
                case (49884,false): Plan(Step.Autos,t+1300); break;
                case (47902 or 47903 or 47904 or 47905,false): Plan(Step.Inferno,t+9000); break;
                case (47894 or 47895,true): Plan(Step.Upsurge,t+9100); break;
                case (47781,false): Plan(Step.Release,t); break;
                case (49738,_):
                    long upsurge=hit?t:t+5000;
                    if (step==Step.Release || step==Step.Upsurge && upsurge-impact>20000)
                        Plan(Step.Repeater,upsurge+38100);
                    else Plan(Step.Upsurge,upsurge);
                    break;

                case (47936,false):
                    Plan(step==Step.Orchestra || step==Step.Repeater && t-impact>40000 ?
                        Step.Repeater2:Step.Repeater,t+4000);
                    break;
                case (49471,false): Plan(Step.Orchestra,t+18200); break;
                case (47952,false): Plan(Step.Orchestra,t+5000); break;
                case (47938,_): Plan(Step.Repeater2,t+(hit?29500:34500)); break;
                case (47925,_): Plan(Step.Finale,hit?t:t+10000); break;
            }
        }
    }

    internal sealed class Forsaken
    {
        internal long Start=-1,FirstLightsBy;
        internal int Round=1;
        internal uint Partner,PartnerJob;
        internal bool? Alpha;
        internal bool Finished;
        // The next lights or Past/Future tell can arrive before the current
        // shapes. A bad handoff must not cancel a verified soak or bait.
        int invalidFrom=int.MaxValue;
        bool Desynced => Round>=invalidFrom;
        void Invalidate(int round) => invalidFrom=Math.Min(invalidFrom,round);
        readonly int[] left=new int[10];
        readonly long[] waves=new long[10], hit=new long[10];
        readonly record struct Cone(Vector2 Origin, Vector2 Aim,long Due=0);
        readonly Dictionary<uint,Cone>[] endings=[new(),new(),new(),new()];
        readonly bool?[] future=new bool?[4];
        internal readonly record struct Mark(Shape Shape,int Stacks);
        readonly Dictionary<uint,(int Round,Shape Shape)> icons=new();
        readonly HashSet<int> pending=new();
        readonly HashSet<uint> cleaveHits=new(4);
        readonly HashSet<uint> shapeSources=new(4);
        long batchStart=-9999;
        int batch;
        Cue? anchor,withEnd,hold,strategy;
        Vector2? approach,gatherSample;
        long gatherSince;
        bool personalConflict,dead,recovering;
        Mark staleMine,stalePartner;
        int searched=-2;
        float arrivalRoom;
        int lastActive;
        Shape previousMine,previousPartner;
        Vector2? lockedFinal;
        Vector2 finalSide;
        public bool Active(long t) => Start>=0 && !Finished && t>=Start && t-Start<116000;
        internal string Trace =>
            $"round={Round} group={(Alpha==true?"A":Alpha==false?"B":"?")} maps={batch} pairJob={PartnerJob} shapes={previousMine}/{previousPartner} locks={(Round>=3&&IsOdd?endings[Group(Round-1)].Count:0)}";
        public bool IsOdd => (Round&1)!=0;
        bool OnDuty => ((Round<=3 || Round==8)==Alpha);
        long PathDue => waves[Round]+(Practice?10150:10000);
        static int Right(int l) => (l+5)%8+1;
        static int Group(int even) => even/2-1;
        static int TroubleBefore(int n) => n<=3?5-n:n<=7?8-n:1;
        int ExpectedStacks => lastActive==0?4:TroubleBefore(lastActive)-1;
        internal void OnDeath(long t,uint me)
        {
            Update(t);
            if (dead) return;
            dead=recovering=true;
            // A status list can outlive the player. Remember it only as
            // negative evidence; never carry a solved soak or flex through KO.
            Mark Stale(uint id,Shape old) {
                if (id!=0 && id.GetObject() is IPlayerCharacter pc) {
                    var mark=ShapeOf(pc);
                    if (mark.Shape!=Shape.Missing) return mark;
                }
                return new(old,ExpectedStacks);
            }
            staleMine=Stale(me,previousMine);
            stalePartner=Stale(Partner,previousPartner);
            previousMine=previousPartner=Shape.Missing;
            icons.Clear();
            ClearAssignment();
            lockedFinal=null;
            finalSide=default;
        }
        // Keep lock-ons received since the first dead frame.
        internal void OnRaise(long t,uint me) => dead=false;
        internal void Icon(long t,uint who,int id)
        {
            if (who==0 || Desynced) return;
            // Reassignments and the four shape effects can arrive in either
            // order. Date each icon to the soak, not the current UI round.
            int n=Round;
            if (n>8 || left[n]==0 || (hit[n]!=0?t-hit[n]<200:t-waves[n]<9600)) n--;
            if (n!=0 && t-(hit[n]!=0?hit[n]:waves[n]+10200)>4800) return;
            var shape=(Shape)(id-714);
            if (icons.TryGetValue(who,out var old) && old.Round==n && old.Shape!=shape)
                shape=Shape.Missing;
            icons[who]=(n,shape);
        }
        internal Shape PersonalMarker(long t,IPlayerCharacter me) =>
            Round<=8 && (!Alpha.HasValue || OnDuty) ? Marker(t,me.EntityId,ShapeOf(me),true) : Shape.Missing;

        // Only a melee flex can depend on a second marker after the opener.
        // On odd waves only a pair of stacks can flex; on evens either shape can.
        bool NeedsFlex(int slot,Shape mine) => slot<2 && lastActive!=0 && (!IsOdd || mine==Shape.Stack);
        internal bool NeedsPartner(int slot,Shape mine) =>
            mine!=Shape.Missing && anchor==null && (Alpha==null ? Round==1 && mine!=Shape.Stack :
                OnDuty && NeedsFlex(slot,mine));
        internal Shape PartnerMarker(long t) => Partner==0 ? Shape.Missing :
            Marker(t,Partner,Partner.GetObject() is IPlayerCharacter pc ? ShapeOf(pc) : default,false);

        Shape Marker(long t,uint who,Mark live,bool personal)
        {
            // After the handoff our own mark can still be valid with a
            // different Trouble count, for example after a missed soak.
            bool settled=lastActive==0 ? Round>1 : t-hit[lastActive]>1100;
            bool countConflict=live.Stacks<0 || !settled && live.Stacks!=0 && live.Stacks!=ExpectedStacks;
            Shape old=personal?previousMine:previousPartner;
            bool locked=icons.TryGetValue(who,out var icon) && icon.Round==lastActive;
            bool conflict=locked && (icon.Shape==Shape.Missing ||
                live.Shape!=Shape.Missing && icon.Shape!=live.Shape);
            // Only contradictory evidence about our own mark can invalidate
            // a solved spot. New marks can arrive before the last shape hit.
            if (personal && hit[Round]==0 && (left[Round]==0 || t-waves[Round]<9400)) {
                bool assigned=Round==1?previousMine!=Shape.Missing:anchor!=null;
                personalConflict=conflict || (Round==1 || assigned) && countConflict ||
                    assigned && (live.Shape!=Shape.Missing && live.Shape!=old || locked && icon.Shape!=old);
            }
            if (conflict || countConflict) return Shape.Missing;
            if (locked) return icon.Shape;
            if (recovering) {
                ref var stale=ref (personal?ref staleMine:ref stalePartner);
                if (live==default) stale=default;
                if (live==stale) return Shape.Missing;
            }
            // Without a dated lock-on, a flex or a raise needs this soak's
            // Trouble count even after settling. A fixed job (e.g. T1 Stack)
            // may have skipped the partner entirely: an unknown old shape
            // isn't proof of a change while the new count is arriving.
            bool flexPartner=!personal && lastActive!=0;
            if ((recovering || flexPartner) && live.Stacks!=ExpectedStacks) return Shape.Missing;
            if (flexPartner && !settled && old==Shape.Missing) return Shape.Missing;
            return lastActive==0 || live.Shape!=old || settled && live.Stacks>0 ? live.Shape : Shape.Missing;
        }
        internal void Map(long t,int i)
        {
            // Two missed opening lights must not shift every subsequent
            // assignment by a round, even if there was no update at timeout.
            if (i<1 || i>8 || !Active(t) || batch==0 && t>FirstLightsBy) return;
            if (t-batchStart>1800) {
                if (batch>0 && (left[batch]==0 || t-batchStart<6800 || t-batchStart>13800))
                    Invalidate(batch);
                if (batch>=8) return;
                batch++; pending.Clear(); waves[batch]=batchStart=t;
            }
            if (!pending.Add(i)) return;
            if (pending.Count<2) return;
            int a=pending.Min(), b=pending.Max();
            if (pending.Count!=2 || (b-a!=2 && b-a!=6)) { Invalidate(batch); return; }
            left[batch]=b-a==2?b:a;
        }
        // Path anchors the hold; shapes and River are release signals, not
        // a vote on who belongs in the tower. Never inspect their victims.
        internal void Impact(long t,uint id,ActionEffectSet set)
        {
            Update(t);
            if (Desynced || Round>8 || left[Round]==0) return;
            long elapsed=t-waves[Round];
            if (elapsed is <6500 or >13100) return;
            if (id==47806) {
                if (hit[Round]!=0 || set.Source is not { } helper) return;
                var p=Xz(helper.Position);
                int l=left[Round];
                if (Vector2.DistanceSquared(p,Tilt(l,new(0,8)))<1 ||
                    Vector2.DistanceSquared(p,Tilt(Right(l),new(0,8)))<1) hit[Round]=t;
                return;
            }
            // An empty tower can yield River with no shape at all. Its
            // damage follows the shape snapshot, even if a Path was missed.
            if (hit[Round]==0 && elapsed<9400) return;
            if (id==47807) {
                if (hit[Round]==0) hit[Round]=t-1050;
                if (t-hit[Round]>=500) Advance();
                return;
            }
            if (set.Source is not { EntityId: >0 } source) return;
            if (hit[Round]==0) hit[Round]=t-600;
            if (shapeSources.Add(source.EntityId) && shapeSources.Count==4) Advance();
        }
        internal void Update(long t)
        {
            // The normal burst ends ~600–800 ms after Path. With fewer
            // casters, hold through the burst, not until all four succeed.
            if (Round<=8 && hit[Round]!=0 && t-hit[Round]>=1200) Advance();
        }
        void ClearAssignment()
        {
            anchor=withEnd=hold=strategy=null;
            approach=gatherSample=null;
            searched=-2;
            personalConflict=false;
        }
        void Advance()
        {
            if (OnDuty) lastActive=Round;
            Round++;
            ClearAssignment();
            shapeSources.Clear();
            cleaveHits.Clear();
        }
        internal void EndType(bool f)
        {
            // A delayed odd-round reassignment can overlap the next cast.
            // Before the next even lights, a late tell still belongs to the
            // bait we're collecting, never to a future pair of towers.
            int n=IsOdd?Round+1:Round;
            if (IsOdd && batch<n) {
                if (Round==1 || endings[Group(Round-1)].Count==4) return;
                n=Round-1;
            }
            int g=Group(n);
            if (future[g]!=null && future[g]!=f) { Invalidate(n+1); return; }
            future[g]=f;
        }
        internal void LockFacing(long t,bool f,uint source,Vector2 position,float radians)
        {
            int n=IsOdd?Round-1:Round;
            if (n<2 || hit[n]==0 || t-hit[n] is <3500 or >8500 ||
                source==0 || !Inside(position) || !float.IsFinite(radians)) return;
            int g=Group(n);
            // The first clone can land over half a second before the last.
            // This is the arrive-by time, never permission to leave the bait.
            var cone=new Cone(position,Forward(radians),t+(Practice?4700:4900));
            if (future[g]!=null && future[g]!=f) { Invalidate(n+1); return; }
            future[g]=f;
            if (endings[g].TryGetValue(source,out var old)) {
                if (Vector2.DistanceSquared(old.Origin,position)>.25f || Vector2.Dot(old.Aim,cone.Aim)<.999f)
                    Invalidate(n+1);
                return;
            }
            if (endings[g].Count==4) { Invalidate(n+1); return; }
            endings[g].Add(source,cone);
        }
        long CleaveBy(int g,long deadline)
        {
            foreach (var (caster,cone) in endings[g])
                if (!cleaveHits.Contains(caster)) deadline=Math.Min(deadline,cone.Due);
            return deadline;
        }
        internal void Cleave(long t,bool f,uint source)
        {
            // Each set lands ~11s after its even tower, even if nobody is hit.
            if (!IsOdd || Round<3 || t-hit[Round-1] is <8500 or >11800) return;
            int g=Group(Round-1);
            if (future[g]!=f || !endings[g].ContainsKey(source) || !cleaveHits.Add(source)) return;
            // A resolved caster can open a blocked pocket, never invalidate
            // an already verified turn or change the tower assignment.
            searched=-2;
            strategy=null;
            if (Round==9 && cleaveHits.Count==4) Finished=true;
        }
        const float GoalRoom=1.25f, RingRoom=MarkerRadius+.1f;
        float CleaveRoom(int g,Vector2 point)
        {
            float room=float.MaxValue;
            foreach (var (caster,c) in endings[g])
                if (!cleaveHits.Contains(caster)) room=MathF.Min(room,Vector2.Dot(c.Origin-point,c.Aim));
            return room;
        }
        // Keep the job visible, never a walking line into a locked cleave.
        static Cue Assignment(string job,Vector2 spot,bool cleaves)
        {
            var v=spot-Centre;
            int octant=(int)MathF.Round(MathF.Atan2(v.X,-v.Y)*4/MathF.PI)&7;
            string warning=cleaves?"CHECK CLEAVES":"CHECK TOWER";
            return Cue.Unverified($"{job} {Compass[octant]} · {warning}",spot,0,markerOnly:cleaves);
        }
        static Vector2 Tilt(int tower, Vector2 offset) =>
            Centre + Rotate(offset,(tower+3)*MathF.PI/4);
        static Vector2 Relative(int l,Vector2 offset) => Centre+Rotate(offset,(l-2)*MathF.PI/4);
        static float Radius(bool future) => !Practice?9.25f:future?11:9.7f;
        static Vector2 Bisect(int l,bool opposite) =>
            Relative(l,new(0,opposite?Radius(true):-Radius(false)));

        Cue Lineup(int slot,Vector2 here,Vector2? holding)
        {
            // The rows and partner columns are at least 5y apart. Approach
            // the near edge of our own box, not the middle of the column.
            bool north=(slot%2==1)!=Practice;
            float east=slot<2?5:10;
            var seat=Centre+new Vector2(Practice?east-2.5f:east,(north?-1:1)*(Practice?2.5f:3));
            var to=seat-new Vector2(1,north?-.65f:.65f);
            var offset=Vector2.Abs(here-seat);
            float drift=holding==to?.15f:0;
            return new Cue(slot<2?"LINE UP · east inside":"LINE UP · east outside",to,
                KeepMoving:offset.X>1.15f+drift || offset.Y>.8f+drift,Arrival:3);
        }

        Cue Gather(long t,Cue cue,Vector2 here,Vector2? holding)
        {
            var axis=cue.To!.Value-Centre;
            var v=here-Centre;
            bool held=holding==cue.To,assigned=Vector2.Dot(v,axis)>0;
            float range=axis.Length(),drift=held?.15f:0;
            float radial=MathF.Abs(v.Length()-range),lateral=MathF.Abs(v.X*axis.Y-v.Y*axis.X)/range;
            bool ready=assigned && radial<=.25f+drift && lateral<=.6f+drift;
            // Only intermediate live baits allow a settled near-max-melee
            // stop. Never brake a run through the lane or widen T8/bot baits.
            if (!Practice && Round<9 && !ready && assigned &&
                radial<=(held?.75f:.7f) && lateral<=(held?.75f:.65f)) {
                if (held) ready=true;
                else if (gatherSample is not Vector2 sample || Vector2.DistanceSquared(sample,here)>.01f) {
                    gatherSample=here;
                    gatherSince=t;
                } else ready=t-gatherSince>=150;
            } else gatherSample=null;
            return cue with {KeepMoving=!ready,Arrival=1};
        }

        // Freeze the entire assigned side with the arrow. On odd rounds the
        // inner soaker stacks; on evens it's the cone at the waymark corner.
        readonly record struct Lane(Vector2 Inner,Vector2 Outer,Vector2 Helper,Vector2 Bait);
        enum Place { Inner, Outer, Helper, Bait }
        Lane lane;
        Place place;
        Vector2 tower,otherTower,supportCone;
        bool leftSide;
        static Lane Positions(int l,bool odd,bool useLeft)
        {
            // Kroxy-Rinon bots use the bisector as north. Live offsets use
            // a south reference tower, mirrored on the even left side.
            int side=useLeft?l:Right(l);
            Vector2 At(Vector2 p) => Practice?Relative(l,p):Tilt(side,p);
            // The live support stack is on the boss's outer ring, not at
            // the DPS stack inset. Both the cone and its HOLD must share it.
            if (odd && useLeft) return Practice?
                new(At(new(4.8f,-4.8f)),At(new(8,-8)),At(new(2.5f,-2.5f)),At(new(9.6f,-9.6f))):
                new(At(new(0,6.02f)),At(new(0,11)),At(new(-.5f,3.5f)),At(new(0,12.5f)));
            if (odd) return Practice?
                new(At(new(-5.4f,-2.4f)),At(new(-5.4f,-8.5f)),At(new(-3.5f,-1.9f)),default):
                new(At(new(1,5)),At(new(-2.5f,10.5f)),At(new(1,3.5f)),default);
            // Fixed even-wave stops in the tower frame. Inset both soakers
            // and put the ranged bait outside End but nearer than the spread.
            int sign=useLeft?-1:1;
            return Practice?
                new(At(new(-4.8f*sign,-2.2f)),At(new(-6.3f*sign,-9.2f)),At(new(-3.5f*sign,4.9f)),At(new(-10.5f*sign,0))):
                new(At(new(1.65f*sign,5.15f)),At(new(-1.55f*sign,10.95f)),At(new(6*sign,-1)),At(new(6.25f*sign,8.75f)));
        }
        Cue? Solve(int l,int slot,Shape mine,Shape partner)
        {
            if (l<1 || l>8) return null;
            if (OnDuty && (mine==Shape.Missing || !IsOdd && mine==Shape.Stack ||
                NeedsFlex(slot,mine) && (partner==Shape.Missing || !IsOdd && partner==Shape.Stack))) return null;
            bool melee=slot<2;
            // Group B's first soak still uses its matching opening marks.
            bool flex=OnDuty && (melee && Round==4 || NeedsFlex(slot,mine) && mine==partner);
            leftSide=OnDuty && (flex || IsOdd && mine==Shape.Cone);
            tower=Tilt(leftSide?l:Right(l),new(0,8));
            otherTower=Tilt(leftSide?Right(l):l,new(0,8));
            lane=Positions(l,IsOdd,leftSide);
            // A support can carry the right cone at the intersection of
            // the 5.15y inner boss ring and the 4y tower, not our DPS inset.
            if (!Practice && !IsOdd && !leftSide) supportCone=Tilt(Right(l),new(2.2f,4.66f));
            if (!OnDuty) {
                place=IsOdd || melee?Place.Helper:Place.Bait;
                string msg=IsOdd?"HELP STACK":melee?"BAIT CLONE":"BAIT CONE";
                return new Cue($"T{Round} · {msg}",place==Place.Helper?lane.Helper:lane.Bait);
            }
            place=mine==(IsOdd?Shape.Stack:Shape.Cone)?Place.Inner:Place.Outer;
            return new Cue($"T{Round} · SOAK + {mine.ToString().ToUpperInvariant()}"+(flex?" · FLEX":""),
                place==Place.Inner?lane.Inner:lane.Outer);
        }

        // Signed distance to stealing a bait or entering its 45° half-angle.
        // When the cone origin moves, *both* rays change: bound each ray's
        // rotation by half the spare angle, and use the exact bisector for rank.
        static float ConeRoom(Vector2 origin,Vector2 bait,Vector2 other,bool movingOrigin,bool movingBait=false)
        {
            var a=bait-origin;
            var b=other-origin;
            float first=a.Length(),second=b.Length();
            if (second<=first || first==0) return -1;
            float cross=MathF.Abs(a.X*b.Y-a.Y*b.X),dot=Vector2.Dot(a,b);
            if (cross<=dot) return -1;
            if (!movingOrigin)
                return MathF.Min(second-first,(cross-dot)*.70710678f/(movingBait?second:first));
            float bisector=(b.LengthSquared()-a.LengthSquared())/(2*Vector2.Distance(other,bait));
            float cos=(cross+dot)*.70710678f/(first*second);
            return MathF.Min(bisector,first*MathF.Sqrt(MathF.Max(0,(1-cos)*.5f)));
        }

        // Bound both ends of the shared right stack around one midpoint.
        // Two whole markers fit in 4.9y; two approved HOLDs fit in 4.5y.
        bool WithinStack(Vector2 p,float radius) => !IsOdd || leftSide || place==Place.Outer ||
            Vector2.DistanceSquared(p,(lane.Inner+lane.Helper)*.5f)<=radius*radius;

        float OddRoom(Vector2 p)
        {
            var (inner,outer,helper,bait)=lane;
            if (leftSide)
            {
                // The left cone carrier shares this stack, its bait does not.
                if (place==Place.Outer)
                    return MathF.Min(5-Vector2.Distance(p,inner),ConeRoom(p,bait,inner,true));
                return MathF.Min(MathF.Min(5-Vector2.Distance(p,helper),5-Vector2.Distance(p,outer)),
                    MathF.Min(Vector2.Distance(p,bait)-5,ConeRoom(outer,bait,p,false)));
            }
            if (place==Place.Helper)
                return MathF.Min(5-Vector2.Distance(p,inner),Vector2.Distance(p,outer)-5);
            // Keep the pair on opposite sides even when both move inward.
            var split=Vector2.Normalize(outer-inner);
            float apart=2*Vector2.Dot(place==Place.Inner?tower-p:p-tower,split)-5;
            return place==Place.Inner?
                MathF.Min(apart,MathF.Min(5-Vector2.Distance(p,helper),Vector2.Distance(p,outer)-5)):
                MathF.Min(apart,MathF.Min(Vector2.Distance(p,inner),Vector2.Distance(p,helper))-5);
        }

        // Even rounds: the ranged bait must be nearest to the cone but
        // outside its End circle. Neither spread nor clone bait can be hit.
        float EvenRoom(Vector2 p)
        {
            // Reserve separate bands about the same fixed support position.
            // Even with both baits drifting, ranged clears End and stays
            // at least .4y nearer than either the clone bait or the spread.
            if (!Practice && !leftSide && place!=Place.Inner) {
                float range=Vector2.Distance(p,supportCone);
                if (place==Place.Bait ? range is <5.65f or >6 : range<6.4f) return -1;
            }
            var (inner,outer,helper,bait)=lane;
            switch (place)
            {
                case Place.Inner:
                    return MathF.Min(Vector2.Distance(p,bait)-5,
                        MathF.Min(ConeRoom(p,bait,outer,true),ConeRoom(p,bait,helper,true)));
                case Place.Outer:
                    return MathF.Min(MathF.Min(Vector2.Distance(p,bait),Vector2.Distance(p,helper))-5,
                        ConeRoom(inner,bait,p,false));
                case Place.Helper:
                    // Both clone baits can drift inward. Reserve half of the
                    // 5y End separation on each side of the tower bisector.
                    float side=Vector2.Dot(p-Centre,Vector2.Normalize(tower-otherTower));
                    return MathF.Min(side-2.5f,MathF.Min(Vector2.Distance(p,outer)-5,
                        ConeRoom(inner,bait,p,false)));
                default:
                    return MathF.Min(MathF.Min(Vector2.Distance(p,inner),Vector2.Distance(p,outer))-5,
                        MathF.Min(ConeRoom(inner,p,outer,false,true),ConeRoom(inner,p,helper,false,true)));
            }
        }

        float Room(Vector2 p,int g)
        {
            float edge=Vector2.Distance(p,tower)-4;
            float room=MathF.Min(place is Place.Inner or Place.Outer?-edge:edge,Vector2.Distance(p,otherTower)-4);
            if (g>=0) room=MathF.Min(room,CleaveRoom(g,p));
            if (room<MarkerRadius) return room;
            return MathF.Min(room,IsOdd?OddRoom(p):EvenRoom(p));
        }

        // Fixed insets from the formation, independent of the approach.
        // Keep the diagram itself for checking spread, stack and bait order.
        Vector2 Stop(int l,Vector2 seat)
        {
            if (Practice) {
                if (!IsOdd) {
                    int sign=leftSide?1:-1;
                    return place switch {
                        Place.Inner=>Relative(l,new(5.3f*sign,-2.4f)),
                        Place.Outer=>Relative(l,new(6.3f*sign,-8.85f)),
                        _=>seat
                    };
                }
                if (leftSide) return Relative(l,place==Place.Inner?new(5.25f,-5.25f):new(7.8f,-7.8f));
                return Relative(l,place switch {
                    Place.Inner=>new(-5.4f,-2.65f), Place.Outer=>new(-5.4f,-8.65f), _=>new(-3.1f,-1.3f)
                });
            }
            if (!IsOdd) return seat;
            if (leftSide) return Tilt(l,new(0,place==Place.Inner?6.75f:10.2f));
            return Tilt(Right(l),place switch {
                Place.Inner=>new(1,5), Place.Outer=>new(-1.7f,10.5f), _=>new(1,2.8f)
            });
        }

        Vector2? TowerStop(Vector2 seat,int g)
        {
            var stop=Stop(left[Round],seat);
            float room=Room(stop,g);
            // Only actual locked planes can require a different point.
            // Stay within the same two-yalm pocket and the same formation.
            if (g>=0 && room<1 && CleaveRoom(g,stop)<1) {
                var radial=(tower-Centre)/8;
                var tangent=new Vector2(radial.Y,-radial.X);
                // Resolve the narrow intersection of the stack and cleave
                // margins once at lock, in tenths of a yalm.
                const int steps=20;
                for (int i=-steps;i<=steps;i++)
                for (int j=-steps;j<=steps;j++) {
                    if (i*i+j*j>steps*steps) continue;
                    var p=seat+(radial*i+tangent*j)*(2f/steps);
                    if (!WithinStack(p,2.45f-MarkerRadius)) continue;
                    float clearance=Room(p,g);
                    if (clearance<=room) continue;
                    stop=p;
                    room=clearance;
                }
            }
            arrivalRoom=!IsOdd && place==Place.Helper ? RingRoom :
                Math.Clamp(room-.2f,IsOdd || Practice?RingRoom:MarkerRadius,1);
            return room>=arrivalRoom?stop:null;
        }

        float FinalRoom(int g,Vector2 p)
        {
            var offset=p-Centre;
            float room=MathF.Min(CleaveRoom(g,p),20-offset.Length());
            return finalSide==Vector2.Zero?room:MathF.Min(room,Vector2.Dot(offset,finalSide));
        }

        // Nearest point at a fixed clearance. If a new plane excludes the
        // previous optimum, the new optimum must lie on its boundary. Clip
        // that line to the floor and every earlier plane before projecting.
        static Vector2? FinalProjection(ReadOnlySpan<Cone> planes,Vector2 here,float room)
        {
            float radius=20-room;
            var point=NearestInDisc(here,Centre,radius);
            for (int i=0;i<planes.Length;i++) {
                var (origin,aim,_)=planes[i];
                // Nearly coincident locks can differ by a few float ulps.
                // Don't turn that rounding into a long slide along a seam.
                if (Vector2.Dot(point-origin,aim)<=-room+.00005f) continue;
                float offset=Vector2.Dot(origin-Centre,aim)-room;
                if (MathF.Abs(offset)>radius) return null;
                var foot=Centre+offset*aim;
                var along=new Vector2(-aim.Y,aim.X);
                float hi=MathF.Sqrt(radius*radius-offset*offset),lo=-hi;
                for (int j=0;j<i;j++) {
                    var c=planes[j];
                    float gap=Vector2.Dot(c.Origin-foot,c.Aim)-room;
                    float slope=Vector2.Dot(along,c.Aim);
                    if (slope>0) hi=MathF.Min(hi,gap/slope);
                    else if (slope<0) lo=MathF.Max(lo,gap/slope);
                    else if (gap<-.0001f) return null;
                    if (lo>hi) return null;
                }
                point=foot+along*Math.Clamp(Vector2.Dot(here-foot,along),lo,hi);
            }
            return point;
        }

        Vector2? Escape(int g,Vector2 side)
        {
            finalSide=Vector2.Normalize(side-Centre);
            if (FinalRoom(g,side)>=GoalRoom) return side;
            Span<Cone> planes=stackalloc Cone[5];
            planes[0]=new(Centre,-finalSide);
            int n=1;
            foreach (var (caster,c) in endings[g])
                if (!cleaveHits.Contains(caster)) planes[n++]=c;
            // Clip the strategy mark to the remaining planes, not to our feet.
            var safe=FinalProjection(planes[..n],side,GoalRoom) ?? FinalProjection(planes[..n],side,RingRoom+.001f);
            return safe is Vector2 p && FinalRoom(g,p)>=RingRoom ? p : null;
        }

        static Vector2? LastSpot(LastBait plan,int l,bool? f) => plan switch {
            LastBait.North_A => new(100,88),
            LastBait.Between_last_towers => Bisect(l,false),
            LastBait.Opposite_if_Future when f is bool opposite => Bisect(l,opposite),
            _ => null
        };
        static Vector2 Cross(Vector2 spot) => Centre+Radius(true)*Vector2.Normalize(Centre-spot);
        internal Cue? Read(long t,int slot,Shape mine,Shape partner,LastBait plan,Vector2 here,Vector2? holding)
        {
            if (!Active(t)) return null;
            if (Round==9 && t-hit[8]>11800) { Finished=true; return null; }
            if (Desynced || batch>Round+1 || (Round<=8 && left[Round]!=0 && t-waves[Round]>13100))
                return new Cue("CHECK FORSAKEN · missing round signal");
            if (Alpha==null && !personalConflict && Round==1 && hit[1]==0 && mine!=Shape.Missing &&
                (mine==Shape.Stack || partner!=Shape.Missing)) {
                // Exactly one DPS starts with Stack. Its pair takes A.
                if (mine!=Shape.Stack && partner!=Shape.Stack && mine!=partner)
                    return new Cue("CHECK PAIR · conflicting markers");
                Alpha=mine==Shape.Stack || partner==Shape.Stack;
                previousMine=mine; previousPartner=partner;
            }
            if (Round<=8 && !personalConflict && anchor==null && Alpha!=null && hit[Round]==0) {
                // The opening pair can resolve before either tower lights.
                // Losing the poll isn't a reassignment. Death clears previousMine.
                anchor=Solve(left[Round],slot,Round==1 && mine==Shape.Missing?previousMine:mine,partner);
                if (anchor is Cue spot) {
                    // End selects before Path (as early as +9.16s live,
                    // +9.78s in practice). Arrival never releases the hold.
                    anchor=spot with { Due=IsOdd?PathDue:waves[Round]+(Practice?9600:9000) };
                    if (OnDuty && (Round!=1 || previousMine==Shape.Missing)) { previousMine=mine; previousPartner=partner; }
                }
            }
            int cleave=-1;
            if (IsOdd && Round>1) {
                int g=Group(Round-1);
                // All four casters (Kefka and three clones) must lock their
                // facings before releasing the next tower.
                bool waiting=endings[g].Count<4;
                // Recorded facings begin as early as +5.399s. Stop offering
                // time to approach before that; four distinct locks release us.
                long elapsed=t-hit[Round-1],due=hit[Round-1]+5200;
                if (waiting && elapsed>6800) return new Cue("CHECK CLEAVES · facing lock missing");
                if (future[g] is not bool f) {
                    // The fixed gather is known even if the tell is late.
                    // Never infer a crossing or invert a conditional plan.
                    if (Round==9 && LastSpot(plan,left[8],null) is Vector2 fixedBait)
                        return Cue.Unverified(plan==LastBait.North_A?"BAIT A · CHECK PAST / FUTURE":
                            "BAIT BETWEEN · CHECK PAST / FUTURE",fixedBait,due);
                    return elapsed<1600?null:new Cue("CHECK BAIT · Past or Future?");
                }
                if (Round==9) {
                    const string cross=" · FUTURE · CROSS ON LOCK";
                    var gather=LastSpot(plan,left[8],f);
                    if (waiting) {
                        if (gather==null) return new Cue(f?"BAIT WITH PARTY"+cross:"BAIT WITH PARTY · PAST · WAIT",Due:due);
                        string where=plan switch {
                            LastBait.North_A => f?"BAIT A"+cross:"BAIT A · PAST",
                            LastBait.Opposite_if_Future when f => "BAIT OPPOSITE"+cross,
                            _ => f?"BAIT BETWEEN"+cross:"BAIT BETWEEN · PAST"
                        };
                        return Gather(t,new Cue(where,gather,Due:due,OnSpot:f?"HOLD"+cross:"HOLD · PAST"),here,holding);
                    }
                    if (lockedFinal==null) {
                        if (strategy is Cue warning) return warning with { Due=CleaveBy(g,long.MaxValue) };
                        if (gather is Vector2 spot) {
                            var side=f?Cross(spot):spot;
                            lockedFinal=Escape(g,side);
                            if (lockedFinal==null)
                                return strategy=Assignment(f?"FUTURE · CROSS":"PAST · BAIT",side,true)
                                    with {Due=CleaveBy(g,long.MaxValue)};
                        } else {
                            // Follow-party has no fixed position to fall back to.
                            var sweep=Vector2.Zero;
                            foreach (var (caster,cone) in endings[g])
                                if (!cleaveHits.Contains(caster)) sweep+=cone.Aim;
                            if (sweep.LengthSquared()<1) return new Cue("CHECK CLEAVES · conflicting facings");
                            lockedFinal=!f && FinalRoom(g,here)>=GoalRoom?here:Escape(g,Centre-4.5f*Vector2.Normalize(sweep));
                            if (lockedFinal==null) return new Cue("CHECK CLEAVES · planned side unsafe");
                        }
                    }
                    float feet=FinalRoom(g,here);
                    bool clear=feet>=1 || feet>=RingRoom && feet>=FinalRoom(g,lockedFinal.Value);
                    return new Cue(f?"FUTURE · CROSS":"PAST · SAFE SIDE",lockedFinal,Due:CleaveBy(g,long.MaxValue),
                        KeepMoving:!clear,Arrival:40,OnSpot:f?"FUTURE · HOLD":"PAST · STAY");
                }
                if (waiting) {
                    int l=left[Round];
                    if (l==0) return elapsed<2800 && (batch<Round || t-waves[Round]<=1800)?
                        null:new Cue("CHECK BAIT · towers missing");
                    // No speculative destination ring through a partial set
                    // of cleaves, even if the first three agree.
                    return Gather(t,new Cue(f?"BAIT OPPOSITE · FUTURE":"BAIT BETWEEN · PAST",
                        Bisect(l,f),Due:due,OnSpot:f?"HOLD · FUTURE":"HOLD · PAST"),here,holding);
                }
                if (cleaveHits.Count<4 && elapsed<=11800) cleave=g;
            }
            if (personalConflict) return new Cue("CHECK YOUR MARKER");
            if (anchor is Cue c) {
                if (hit[Round]!=0)
                    c=hold??=c with {Text=c.Text+" · HOLD FOR SHAPE",Due=hit[Round]+600};
                else if (!IsOdd && Round+1<invalidFrom && future[Group(Round)] is bool f)
                    c=withEnd??=c with {Text=c.Text+(f?" · then FUTURE":" · then PAST")};
                // Retain a verified stop. Recheck a blocked one on each
                // distinct impact or expiry, not on every movement sample.
                if (approach==null && searched!=cleave)
                {
                    searched=cleave;
                    var seat=anchor.Value.To!.Value;
                    approach=TowerStop(seat,cleave);
                    strategy=approach==null?Assignment(anchor.Value.Text,seat,cleave>=0):null;
                }
                if (cleave>=0) c=c with { Due=CleaveBy(cleave,c.Due) };
                if (strategy is Cue fallback) return fallback with {Due=c.Due};
                var to=approach!.Value;
                // No hysteresis on a danger boundary. The arrow must come
                // back even inside the drawn ring when feet lose clearance.
                float radius=holding==to?.95f:.8f;
                bool ready=Vector2.DistanceSquared(here,to)<=radius*radius && WithinStack(here,2.25f) &&
                    Room(here,cleave)>=arrivalRoom;
                c=c with {To=to,KeepMoving=!ready,Arrival=1,Rapid=true};
                // A late Past/Future tell can settle the bait even during the shape hold.
                if (Round==8 && Round+1<invalidFrom && LastSpot(plan,left[8],future[3]) is Vector2 bait) {
                    string after=plan switch {
                        LastBait.North_A => "AFTER SHAPE · AT A",
                        LastBait.Opposite_if_Future when future[3]==true => "AFTER SHAPE · OPPOSITE",
                        _ => "AFTER SHAPE · BETWEEN TOWERS"
                    };
                    return c with {Later=bait,After=after,PreviewAt=(hit[8]!=0?hit[8]:PathDue)+600};
                }
                return c;
            }
            if (invalidFrom==Round+1) return new Cue("CHECK FORSAKEN · conflicting signals");
            if (NeedsPartner(slot,mine) && Partner==0) return new Cue("CHECK /splatoon p · need your DPS partner");
            // Keep lining up until T1 is actionable. Later rounds have no
            // safe interim destination once the previous shapes resolve.
            if (left[Round]==0) {
                bool late=batch>=Round?t-waves[Round]>1800:Round==1?t>FirstLightsBy:t-hit[Round-1]>2400;
                if (late) return new Cue("CHECK TOWERS · lights missing");
            } else if (hit[Round]!=0 || t-waves[Round]>=2400)
                return new Cue(NeedsPartner(slot,mine)?"CHECK PAIR · confirm markers":"CHECK YOUR MARKER");
            return Round==1?Lineup(slot,here,holding):null;
        }
    }

    // Kefkabin 23–28. BossMod's map indices are permanent 8y holes;
    // the orange bait is a separate, temporary 8y hit. AnoMech replays
    // the same helpers, but seals C rather than W on the last drop.
    internal sealed class FinalForsaken(long start)
    {
        static readonly Vector2[] Ground=[
            new(100,100), new(113.5f,100), new(100,86.5f), new(86.5f,100), new(100,113.5f),
            new(113.5f,113.5f), new(113.5f,86.5f), new(86.5f,86.5f), new(86.5f,113.5f)
        ];
        static readonly Vector2[] Spots=[
            new(100,113.5f), new(93.25f,106.75f), new(93.25f,93.25f),
            new(106.75f,93.25f), new(106.75f,106.75f)
        ];
        static readonly string[] Stack=["","STACK 4","STACK 1","STACK 2","STACK 3"];
        static readonly string[] AtStack=Stack.Select(s=>"HOLD · "+s).ToArray();
        static readonly string[] Baits=["BAIT C","BAIT 4","BAIT 1","BAIT 2"];
        static readonly string[] AtBait=Baits.Select(s=>"HOLD · "+s).ToArray();
        static readonly string[] AfterBait=["AFTER BAIT · 4 SW","AFTER BAIT · CW VIA W → 1",
            "AFTER BAIT · CW VIA N → 2","AFTER BAIT · CW VIA E → 3"];
        const float HoleRadius=8, Clearance=HoleRadius+.4f, Radius=1.5f;
        int wave,holes,forming;
        long drop,holdUntil=start+48000;
        long Impact => drop+5000;
        Vector2? bait;
        bool bad,badBait,snapshot,stacked,finalHold;
        internal bool Done {get; private set;}
        bool FloorKnown => BitOperations.PopCount((uint)forming)==2;

        // Match packets to the four windows, never advance from the clock.
        int Window(long t)
        {
            long elapsed=t-start-10000;
            int n=(int)((elapsed+4100)/8200);
            return n is >=0 and <=3 && Math.Abs(elapsed-8200*n)<=2000?n+1:0;
        }

        internal void Cast(long t,uint id,Vector2? pos)
        {
            if (Done || finalHold || t<start) return;
            if (id==47930) {
                if (wave!=4 || t-drop<5000) bad=true;
                finalHold=true;
                holdUntil=t+26000;
                return;
            }
            if (id is not (47927 or 47928)) return;
            // BOTH ground casts and an observed bait unlock the next move.
            int n=Window(t);
            if (n==0 || n<wave) return;
            if (n>wave) {
                // Only permanent terrain survives the wave. A missed puddle
                // cannot invalidate the next set of observed helpers.
                if (n!=wave+1 || wave>0 && !FloorKnown) bad=true;
                wave=n; drop=t; holes|=forming; forming=0;
                bait=null; badBait=snapshot=stacked=false;
            }
            if (pos is not Vector2 p) return;
            if (id==47928) {
                if (!Inside(p) || bait is Vector2 prev && Vector2.DistanceSquared(prev,p)>.16f) badBait=true;
                bait??=p;
                return;
            }
            for (int i=0;i<Ground.Length;i++) {
                if (!(Vector2.DistanceSquared(Ground[i],p)<=.09f)) continue;
                int bit=1<<i;
                if ((forming&bit)!=0) return;
                if ((holes&bit)!=0 || BitOperations.PopCount((uint)forming)>=2) bad=true;
                forming|=bit;
                // Mid + diagonal, two diagonals, diagonal + cardinal, two cardinals.
                int mid=wave==1?1:0,cardinals=Math.Max(0,wave-2);
                if ((forming&1)>mid || BitOperations.PopCount((uint)(forming&0x1E))>cardinals ||
                    BitOperations.PopCount((uint)forming>>5)>2-mid-cardinals) bad=true;
                return;
            }
            bad=true;
        }

        internal void Map(long t,uint index)
        {
            if (t<start || Done || index is <0x14 or >0x1C) return;
            int bit=1<<(int)(index-0x14);
            if (((holes|forming)&bit)==0) bad=true;
            holes|=bit;
        }

        internal void Hit(long t,uint id)
        {
            if (Done || t<start) return;
            if (id==47930) { Done=true; return; }
            if (wave==0 || t-drop is <3000 or >7000) return;
            // Neither floor hit releases the stack, but a late correction
            // can no longer beat a snapshot that has already happened.
            if (id is 47927 or 47928) snapshot=true;
            if (id is 47927 or 47929) holes|=forming;
            if (id==47929) stacked=true;
        }

        // Only the departure may be inside the safety margin. A positive
        // radial component guarantees increasing distance along the whole leg.
        static bool Passes(Vector2 danger,Vector2 from,Vector2 to)
        {
            var radial=from-danger;
            if (radial.LengthSquared()>=Clearance*Clearance)
                return BlackHoles.Segment(danger,from,to)>=Clearance;
            return radial.LengthSquared()>HoleRadius*HoleRadius && Vector2.Dot(radial,to-from)>0 &&
                Vector2.DistanceSquared(to,danger)>=Clearance*Clearance;
        }

        static bool Clear(int mask,Vector2 from,Vector2 to)
        {
            for (int i=0;i<Ground.Length;i++)
                if ((mask&(1<<i))!=0 && !Passes(Ground[i],from,to)) return false;
            return true;
        }

        Cue Bait(Vector2 here)
        {
            long due=wave==0?start+10000:drop+8100;
            var goal=Spots[wave];
            var next=Spots[wave+1];
            int all=holes|forming;
            if (!Clear(all,here,goal))
                return Cue.Unverified(Baits[wave]+" · CHECK HOLES",goal,due,markerOnly:true);
            // An off-centre bait at C must still leave 4 dry.
            bool ready=Vector2.DistanceSquared(here,goal)<=Radius*Radius && Clear(all,here,here) &&
                Vector2.DistanceSquared(here,next)>=Clearance*Clearance;
            bool preview=(all&(1<<(4-wave)))==0;
            return new(ready?AtBait[wave]:Baits[wave],goal,preview?next:null,preview?AfterBait[wave]:"",
                due,KeepMoving:!ready,Arrival:Radius,PreviewAt:due);
        }

        bool Safe(Vector2 p) => Vector2.DistanceSquared(p,bait!.Value)>=Clearance*Clearance &&
            Clear(holes|forming,p,p);

        Cue? Route(Vector2 here,Vector2 goal,Vector2? via=null)
        {
            if (via is Vector2 corner && !Clear(holes|1,corner,goal)) return null;
            if (!Clear(holes|1,here,via??goal)) return null;
            if (via is Vector2 bend) return new Cue(Stack[wave],goal,Due:Impact).Via(bend);
            return DirectStack(here,goal);
        }

        Cue DirectStack(Vector2 here,Vector2 goal)
        {
            // The orange may move the aim, never the stack's arrival disc.
            var stack=Spots[wave];
            bool ready=Vector2.DistanceSquared(here,stack)<=Radius*Radius && Safe(here);
            return new Cue(ready?AtStack[wave]:Stack[wave],goal,Due:Impact,KeepMoving:!ready,
                Arrival:goal==stack?Radius:2*Radius);
        }

        internal Cue? Read(long t,Vector2 here)
        {
            if (Done || t<start || t>=holdUntil) return null;
            Cue check=new("CHECK FORSAKEN");
            if (bad || !Inside(here) || wave<4 && t-start>12000+8200*wave) return check;
            if (wave==0) return Bait(here);
            // The stack hit or Null retires the temporary puddle. The floor
            // still needs both tells, including for the surviving pocket.
            bool resolved=stacked || finalHold;
            if (!resolved && badBait) return check;
            if (!FloorKnown || !resolved && bait==null)
                return t-drop<300 && Window(t)==wave && Clear(holes|1,here,here)?null:check;
            if (resolved) {
                if (wave<4) return Bait(here);
                bool southOpen=((holes|forming)&(1<<4))==0;
                var pocket=southOpen?new Vector2(103.5f,110.5f):Spots[wave];
                if (!Clear(holes|forming,here,pocket))
                    return Cue.Unverified("CHECK HOLES · FINAL POCKET",pocket,holdUntil,markerOnly:true);
                bool there=Vector2.DistanceSquared(here,pocket)<=1;
                string text=there?(southOpen?"HOLD · C–3":"HOLD · 3"):(southOpen?"MOVE · C–3":"MOVE · 3");
                return new(text,pocket,Arrival:1,KeepMoving:!there);
            }

            if (t-drop>5500) return check;
            var goal=Spots[wave];
            // Use the actual puddle, wherever it was baited. Correct a clip
            // within the assigned stack, never relocate the stack itself.
            var away=goal-bait!.Value;
            if (away.LengthSquared()<Clearance*Clearance) {
                const float nearest=Clearance-Radius;
                if (away.LengthSquared()<nearest*nearest) return check;
                float distance=away.Length();
                goal+=away*(Math.Min(Radius,Clearance+.2f-distance)/distance);
            }
            if (Safe(goal)) {
                // Once the floor resolves, never point across a closed gap,
                // even if Bonds has not arrived yet.
                if (snapshot || (holes&forming)!=0 || t>=Impact) {
                    if (!Clear(holes|forming,here,goal) || !Passes(bait!.Value,here,goal))
                        return Cue.Unverified(Stack[wave]+" · CHECK FLOOR",goal,Impact,markerOnly:true);
                    return Route(here,goal);
                }
                // Only the first mid is still forming. Escape directly outward
                // to the dry stack before impact, never via a shortcut or bend.
                if (wave==1 && Vector2.DistanceSquared(here,Centre)<=HoleRadius*HoleRadius &&
                    Vector2.Dot(here-Centre,goal-here)>0 && CanWalkBefore(t,Impact,here,goal))
                    return DirectStack(here,goal);
                var direct=Route(here,goal);
                // A 10y turn keeps both normal legs 9y from mid. Don't cut
                // the corner as soon as the straight line barely clears 8.4y.
                if (direct is Cue clear && (wave==1 || !clear.KeepMoving ||
                    BlackHoles.Segment(Centre,here,goal)>=9)) return clear;
                var bend=Ground[5-wave];
                var turn=Centre+(bend-Centre)*(10/13.5f);
                var exit=goal-turn;
                float along=Vector2.Dot(here-turn,exit);
                if (along>0) {
                    // Past the bend, rejoin the outgoing leg instead of
                    // steering back to a cardinal that may be collapsing.
                    if (direct!=null) return direct;
                    turn+=exit*Math.Min(1,along/exit.LengthSquared());
                }
                if (Route(here,goal,turn) is Cue via) return via;
                if (direct!=null) return direct;
                return Cue.Unverified(Stack[wave]+" · CHECK HOLES",goal,Impact,markerOnly:true);
            }
            return check;
        }
    }

    // Giant Kefka moves between sets. Lock each attack to its own cast,
    // not to the live heading used to sort the next set of tethers.
    internal sealed class Giant
    {
        struct Tell
        {
            internal long At;
            internal uint Id;
            internal Vector2? Face,Origin;
            internal bool Invalid,Done;
            bool packetFace,badFace;
            internal readonly bool Bad => Invalid || badFace;
            internal readonly bool Live(long t,int window) => Id!=0 && !Done && t>=At && t-At<window;
            internal bool Observe(long t,uint id,float? angle,Vector2? pos=null,bool packet=false)
            {
                bool fresh=Id==0 || t-At>12000;
                if (fresh) this=new Tell { At=t,Id=id };
                if (Id!=id) Invalid=true;
                if (pos is Vector2 p && Inside(p)) {
                    if (Origin is Vector2 old && Vector2.DistanceSquared(p,old)>1) Invalid=true;
                    Origin??=p;
                }
                if (angle is float a && float.IsFinite(a) && (packet || !packetFace)) {
                    // A cast can supersede the turning model, but never a
                    // conflicting origin, action or earlier cast packet.
                    if (packet && !packetFace) { Face=null; badFace=false; packetFace=true; }
                    var f=Forward(a);
                    // The helper's 100x16 stripe goes through mid. Either
                    // end describes the same line, unlike a hand or cleave.
                    if (Face is Vector2 prev && (id==47854?MathF.Abs(Vector2.Dot(f,prev)):Vector2.Dot(f,prev))<.997f)
                        badFace=true;
                    Face=f;
                }
                return fresh;
            }
        }

        Tell slap,edict,look,white;
        readonly Implosion implosion=new();
        int slams;
        bool middle,final,bodyHit,handStaged;
        long slamAt=-1,cleaved=-1,volley=-1,implosionAt=-1;
        uint previousA,previousB;
        Vector2? split,splitTurn,rest,refuge,refugeTurn,group;
        const float StackInset=1.75f, EdictInset=1.75f;
        const int EdictSnapshot=4700, HandWait=1400, HandApproach=500;
        bool Paired => edict.Id!=0 && look.Id!=0 && Math.Abs(look.At-edict.At)<3000;
        internal bool Slapping(long t) => slap.Live(t,9000);
        internal bool Cleaving(long t) => edict.Live(t,5600);
        bool EdictKnown => !edict.Bad && edict.Face!=null && edict.Origin!=null;
        long EdictDue => edict.At+(Practice?EdictSnapshot:5000);
        bool Body(long t) => look.Live(t,6100);
        bool White(long t) => white.Live(t,5600);
        internal bool Active(long t) => Slapping(t)||Cleaving(t)||Body(t)||White(t)||(!implosion.Finished && implosion.Active(t));
        internal bool ImplosionOrFinalStack(long t,int shot) => implosion.Active(t) || shot==9 && Slapping(t);
        bool FinalRoleStack(long t,int shot) => shot==9 && Slapping(t) && slap.Id==47847 && !slap.Bad && slap.Face!=null;
        internal bool PrepareRoleStack(long t,int shot) => FinalRoleStack(t,shot) && implosion.Active(t) && !implosion.FirstPending;
        internal bool MovingToRoleStack(long t,int shot) => FinalRoleStack(t,shot) && implosion.Finished;
        internal bool OnlyEdict(long t) => Cleaving(t) && !Slapping(t) && !Body(t) && !White(t) &&
            (implosion.Finished || !implosion.Active(t));
        internal string Trace => $"hand={slap.Id} slams={slams} mid={middle} edict={edict.At} look={look.At} white={white.At}";

        internal void Cast(long t,uint id,Vector2? pos,float? facing,bool packet=false)
        {
            switch (id) {
                case 47846 or 47847:
                    if (slap.Observe(t,id,facing)) {
                        slams=0; middle=handStaged=false; slamAt=-1; group=null;
                        if (!Cleaving(t)) rest=refuge=refugeTurn=null;
                    }
                    break;
                case 47873:
                    if (edict.Observe(t,id,facing,pos,packet)) rest=refuge=refugeTurn=group=null;
                    break;
                case 47852 or 47853 or 47854:
                    if (look.Observe(t,47854,facing,packet:packet)) {
                        final=bodyHit=splitPlanned=splitHeld=false;
                        split=splitTurn=null; splitEmitter=0; splitHelper=null;
                        // Recheck the Edict route against the stripe before replacing it.
                        if (!Cleaving(t) || !Paired) rest=refuge=refugeTurn=null;
                    }
                    if (id==47853) final=true;
                    if (id==47854) splitHelper??=t;
                    break;
                case 48486: white.Observe(t,id,null); break;
                case 47869 or 47870:
                    if (implosionAt<0) implosionAt=t;
                    implosion.Cast(t,id,pos,facing);
                    break;
            }
        }

        // Relative north is -Face. Kefka's right hand (47846) strikes
        // screen left: everyone stacks east. His left sends DPS southwest.
        static Vector2 East(Vector2 f) => new(f.Y,-f.X);
        Vector2 Danger(Vector2 f) => slap.Id==47846 ? -East(f) : East(f);
        Vector2 Stack(Vector2 f) => Centre+(slap.Id==47846 ? 9*East(f) : 7*(f-East(f)));
        // Healers stack opposite the slap row. Positive distance along
        // this normal is past their 30° cone edge, toward the DPS lane.
        internal static Vector2 DpsNormal(Vector2 row) => new Vector2(-row.Y,row.X)*.8660254f+row*.5f;
        internal const float DpsClearance=1.25f;
        const string PartyStack="PARTY STACK",DpsStack="DPS STACK";
        string Group => slap.Id==47846 ? PartyStack : DpsStack;
        internal string StackPrompt => slap.Id==47846 ? "MOVE NOW · "+PartyStack : "MOVE NOW · "+DpsStack;

        internal bool Hit(long t,uint id,uint source,Vector2? pos)
        {
            switch (id) {
                case 47848 when Slapping(t):
                    // Three r13 hits, near Kefka to far, ~650ms apart.
                    if (slap.Face is Vector2 f && pos is Vector2 p && Inside(p)) {
                        var row=p-Centre-10*Danger(f);
                        int n=(int)MathF.Round(Vector2.Dot(row,f)/10);
                        if (n is <-1 or >1 || Vector2.DistanceSquared(row,10*n*f)>4) slap.Invalid=true;
                        else slams=Math.Max(slams,n+2);
                    } else if (slamAt<0 || t-slamAt>350) slams=Math.Min(3,slams+1);
                    slamAt=t;
                    break;
                case 47849 when Slapping(t): middle=true; break;
                case 47850 or 47851 when Slapping(t): slap.Done=true; break;
                case 47873:
                    // A delayed effect must not restart a released drill walk.
                    if (!edict.Done || !Slapping(t)) cleaved=t;
                    edict.Done=true;
                    break;
                case 47854 when Body(t):
                    bodyHit=true;
                    if (!final || Paired) look.Done=true;
                    break;
                case 48486: white.Done=true; break;
                case 47871: implosion.Hit(t); break;
                case 47868:
                    // Volley 9 has two sources. Neither its lingering links
                    // nor duplicate effects release an identified last laser.
                    if (final && Body(t) && splitEmitter!=0 && source!=0 && source!=splitEmitter) return false;
                    if (volley<0 || t-volley>=BlackHoles.VolleyGap) { volley=t; previousA=source; previousB=0; }
                    else if (source!=previousA) previousB=source;
                    if (Body(t) && !Paired) look.Done=true;
                    break;
            }
            return true;
        }

        int Beams(long t,uint me,int shot,Hole[] holes,Span<BlackHoles.Beam> rays,ref bool pickup,bool preview=false)
        {
            int n=0;
            // The long gaps after volleys 2 and 5 can leave the previous
            // links on the objects. Keep the obstacles, not spent beams.
            bool spent=preview || shot is 3 or 6 && volley>=0 && t-volley<12800;
            foreach (var h in holes) {
                if (h.Id==0 || !Inside(h.Pos)) return -1;
                if (h.Holder==0 || spent) continue;
                if (h.Holder==uint.MaxValue || !Inside(h.HolderPos) || Vector2.DistanceSquared(h.Pos,Centre)<225 ||
                    Vector2.DistanceSquared(h.Pos,h.HolderPos)<1)
                    return -1;
                // Our own line pivots with us. Only the confirmed fifth
                // pull can defer the cleave, handled before Giant.Read.
                if (h.Holder==me) { pickup=true; continue; }
                if (n==rays.Length) return -1;
                rays[n++]=new(h,true,padding:.6f);
            }
            return n;
        }

        bool CanWaitForHand(long t,Vector2 here,Hole[] holes)
        {
            if (!OnlyEdict(t) || refuge!=null || rest!=null || t-edict.At>=HandWait || holes.Length!=0) return false;
            // Budget the full reveal window and a normal start, even live.
            // Any hand can put its stack up to 7√2 from mid. Shelter either
            // takes that spot directly or projects it behind Chaos, keeping
            // its sideways offset. Both extremes must fit without Sprint.
            const float radius=9.9f, reach=(EdictSnapshot-HandWait-HandApproach)*WalkSpeed;
            var offset=here-Centre;
            if (offset.LengthSquared()>(reach-radius)*(reach-radius)) return false;
            var front=edict.Face!.Value;
            float depth=Vector2.Dot(here-edict.Origin!.Value,front);
            if (depth<=-1.5f) return false;
            float back=depth+EdictInset, across=MathF.Abs(Vector2.Dot(offset,East(front)))+radius;
            float edge=back-Vector2.Dot(offset,front);
            return back*back+across*across<=reach*reach && edge*edge+radius*radius<=361;
        }

        // Preview from release without advancing the volley. The
        // links will be spent, but every visible Black Spark still matters.
        internal Cue? PreviewEdict(long t,IPlayerCharacter me,Hole[] holes,float? drillFacing)
        {
            if (!OnlyEdict(t) || !EdictKnown || volley>=edict.At || t>=EdictDue) return null;
            var exit=Shelter(t,me.EntityId,6,Xz(me.Position),holes,null,true,false,false,drillFacing,preview:true);
            return exit is {To:not null,KeepMoving:true,StrategyOnly:false} ? exit : null;
        }

        const int FirstSlap=5750, SlapInterval=650, CenterSlap=8050;
        // The normal 300ms start plus this reserve covers a slower
        // departure. Only the Sprint reminder uses this extra margin.
        const int HandLead=600;
        internal const int StackHit=8400;
        internal const float CenterClearance=6.5f;
        static bool SprintThrough(IPlayerCharacter me,long remaining)
        {
            foreach (var status in me.StatusList)
                if (status.StatusId==50 && status.RemainingTime*1000>=remaining) return true;
            return false;
        }
        // The stack isn't due at the first slap. Project each hand
        // separately, allowing for both an immediate and a delayed start.
        bool HandExit(Vector2 from,Vector2 to,long release,float speed=WalkSpeed,bool moving=false)
        {
            long elapsed=release-slap.At;
            int reaction=moving?0:300;
            float Reach(int at) => Math.Max(0,at-elapsed)*speed;
            float distance=Vector2.DistanceSquared(from,to);
            if (middle) return true;
            var face=slap.Face!.Value;
            var row=Centre+10*Danger(face);
            // If already caught, never withhold the way straight out.
            bool Leaves(Vector2 hit,float radius) => moving && Vector2.DistanceSquared(from,hit)<radius*radius &&
                Vector2.Dot(from-hit,to-from)>=0;
            for (int i=slams;i<3;i++) {
                int at=FirstSlap+i*SlapInterval;
                float walk=Reach(at-reaction);
                // The entire 2y stack disc clears all three hands and mid.
                if (distance<=walk*walk) return true;
                var feet=NearestInDisc(to,from,walk);
                // Allow a late snapshot, not a permanent circle. Once
                // overdue, only a real hit can release the rest of the leg.
                var last=elapsed>=at?to:NearestInDisc(to,from,Reach(at+SnapshotReserve));
                var impact=row+(i-1)*10*face;
                if (BlackHoles.Segment(impact,feet,last)<13.5f && !Leaves(impact,13.5f)) return false;
            }
            return Leaves(Centre,CenterClearance) ||
                BlackHoles.Segment(Centre,NearestInDisc(to,from,Reach(CenterSlap-reaction)),to)>=CenterClearance;
        }

        const float DespairArrival=.5f, ShelterHold=3.5f;
        long shelterWarning;
        // A hand can supply a better tuck once, on reveal. Losing a stack
        // preview or time on the clock never invalidates the Edict walk.
        Cue Shelter(long t,uint me,int shot,Vector2 here,Hole[] holes,Vector2? stack,bool cleave,bool stripe,bool pickup,
            float? drillFacing,bool preview=false)
        {
            Span<BlackHoles.Beam> rays=stackalloc BlackHoles.Beam[3];
            int n=Beams(t,me,shot,holes,rays,ref pickup,preview);
            string check=stripe?"CHECK DESPAIR":"CHECK EDICT";
            if (n<0 || !BlackHoles.Clear(holes,here,here)) return new(check);
            var beams=rays[..n];
            bool pending=stripe && look.Face==null;
            if (pending) stripe=false;
            bool prefer=Practice && cleave && !Paired && stack==null && shot is 5 or 6 &&
                drillFacing is float angle && float.IsFinite(angle) &&
                MathF.Abs(MathF.IEEERemainder(angle,MathF.PI/4))<=.02f;
            var front=edict.Face.GetValueOrDefault();
            var boss=edict.Origin.GetValueOrDefault();
            var axis=prefer?Forward(drillFacing!.Value):look.Face.GetValueOrDefault();
            var across=East(axis);
            // Only the actual cast can invalidate a previously issued walk.
            bool joint=stripe || prefer && (preview || refuge==null && rest==null ||
                MathF.Abs(Vector2.Dot((refuge??rest)!.Value-Centre,across))>=9.5f);
            long due=cleave?EdictDue:look.At+5000;
            string text=stripe?(cleave?"EDICT + DESPAIR":"DESPAIR · off line"):"EDICT · behind Chaos";
            Vector2 Behind(Vector2 p) => p-front*Math.Max(0,Vector2.Dot(p-boss,front)+EdictInset);
            bool Safe(Vector2 p,float stripePad=1.5f) => Vector2.DistanceSquared(p,Centre)<=361 &&
                (!cleave || Vector2.Dot(p-boss,front)<=-1.5f) &&
                (!joint || MathF.Abs(Vector2.Dot(p-Centre,across))>=8+stripePad);
            bool route=stack==null && (Paired || cleave && shot is 5 or 6);
            bool free=!pickup && BlackHoles.Leg(holes,beams,here,here);
            float offset=Vector2.Dot(here-Centre,across);
            var previous=refuge;
            var previousTurn=refugeTurn;
            bool atMarker=previous is Vector2 marker && Vector2.DistanceSquared(here,marker)<=DespairArrival*DespairArrival;
            bool settled=free && Safe(here,rest!=null || atMarker?1.35f:1.5f);
            if (pending && settled) return new("EDICT · watch DESPAIR",Due:due);

            // Once the tell is known, project onto the safe half-plane(s).
            // Compare geometric exits only when the previous one is blocked.
            void Seek(ReadOnlySpan<BlackHoles.Beam> lines)
            {
                refuge=refugeTurn=null;
                float best=float.PositiveInfinity;
                bool nearOnly=false;
                bool Try(Vector2 p,ReadOnlySpan<BlackHoles.Beam> obstacles,bool keep=false)
                {
                    if (!Safe(p) || nearOnly && offset*Vector2.Dot(p-Centre,across)<0) return false;
                    float length=Vector2.Distance(here,p);
                    if (length>=best) return false;
                    var via=keep?previousTurn:null;
                    if (!BlackHoles.Path(holes,obstacles,here,p,ref via,route)) return false;
                    if (via is Vector2 bend) length=ViaDistance(here,bend,p,0);
                    if (length>=best) return false;
                    best=length;
                    refuge=p;
                    refugeTurn=via;
                    return true;
                }
                if (stack is Vector2 goal && !handStaged) {
                    handStaged=true;
                    var tuck=Behind(goal);
                    // The hand reveal is the one chance to improve a long
                    // crossing. Project the actual stack behind Chaos, not mid.
                    if (settled && Vector2.DistanceSquared(here,goal)<=100 && Try(here,lines)) return;
                    if (Vector2.DistanceSquared(tuck,goal)<=4 && Try(tuck,lines)) return;
                    if (previous is Vector2 old && rest==null &&
                        (Vector2.DistanceSquared(old,goal)<=100 || Vector2.Distance(old,goal)<Vector2.Distance(tuck,goal)+1) &&
                        Try(old,lines,true)) return;
                    if (Try(tuck,lines)) return;
                }
                if (previous is Vector2 saved && (!joint || offset*Vector2.Dot(saved-Centre,across)>=0 ||
                    MathF.Abs(offset)<8) && Try(saved,lines,true)) return;
                if (pending) return;
                if (stack is Vector2 target && Try(Behind(target),lines)) return;
                if (cleave && shot==3 && !Slapping(t) && Try(Behind(Centre),lines)) return;
                if (cleave && Try(Behind(here),lines) && refugeTurn==null) return;
                if (joint) {
                    float slope=Vector2.Dot(axis,front);
                    int sign=offset<0?-1:1;
                    for (int i=0;i<2;i++,sign=-sign) {
                        var edge=Centre+9.75f*sign*across;
                        // When Edict already sends us across the stripe,
                        // extend that tuck to the edge. Aiming at the bare
                        // intersection can leave us in front until the last step.
                        if (cleave && sign*offset<0 && previous is Vector2 tuck &&
                            sign*Vector2.Dot(tuck-Centre,across)>0 &&
                            Try(edge+Vector2.Dot(tuck-Centre,axis)*axis,lines)) continue;
                        Try(edge+Vector2.Dot(here-Centre,axis)*axis,lines);
                        if (cleave && MathF.Abs(slope)>.001f)
                            Try(edge-axis*((Vector2.Dot(edge-boss,front)+1.75f)/slope),lines);
                    }
                }
                // Keep the near-side projection, even around a passive.
                // If only the far side fits, check for a clear stop along
                // this edge before sending the player across the stripe.
                if (refuge is Vector2 projected) {
                    if (!joint || offset*Vector2.Dot(projected-Centre,across)>=0) return;
                    nearOnly=true;
                }
                if (cleave) {
                    var edge=here-front*(Vector2.Dot(here-boss,front)+1.75f);
                    for (int j=1;j<=16 && j<best;j++) {
                        Try(edge+j*East(front),lines);
                        Try(edge-j*East(front),lines);
                    }
                }
                if (joint) for (int sign=-1;sign<=1;sign+=2)
                    for (int j=-16;j<=16;j++) Try(Centre+9.75f*sign*across+j*axis,lines);
            }

            if (!settled || stack!=null) {
                Seek(beams);
                if (refuge==null && joint && cleave && (prefer || look.At+5000>due+300)) {
                    // The fifth can still own the walk. Preview through the
                    // spent lines, but never through a remaining Black Spark.
                    if (prefer && shot==5 && free && n==3 && t-edict.At<300) {
                        Seek([]);
                        if (refuge is Vector2 exit && ViaDistance(here,refugeTurn??here,exit,0)<=(due-t-1000)*WalkSpeed)
                            return new("WAIT · LASER 5",Later:exit,After:"AFTER HIT · EDICT",Due:due,Clock:"EDICT",PreviewAt:due);
                    }
                    joint=false;
                    if (stripe) text="EDICT · watch DESPAIR";
                    settled=free && Safe(here);
                    if (!settled) Seek(beams);
                }
            }
            if (stack==null && settled) {
                if (!preview) shelterWarning=0;
                refugeTurn=null;
                if (atMarker && previous is Vector2 pin && Safe(pin) && BlackHoles.Leg(holes,beams,here,pin)) rest=pin;
                else if (rest is not Vector2 anchor || Vector2.DistanceSquared(anchor,here)>ShelterHold*ShelterHold ||
                    !Safe(anchor,1.35f) || !BlackHoles.Leg(holes,beams,here,anchor)) rest=here;
                if (joint && refuge is Vector2 old && Vector2.Dot(old-Centre,across)*offset<0) refuge=null;
                return new(text,rest,Due:due,Arrival:ShelterHold);
            }
            if (refuge is not Vector2 stop) return new(check);
            float arrival=rest==stop?ShelterHold:DespairArrival;
            bool held=settled && Vector2.DistanceSquared(here,stop)<=arrival*arrival;
            rest=held?stop:null;

            // Widen only the chosen walk. Keep the earlier snapshot and its
            // Sprint reserve, and don't turn a safe hold into a detour.
            int lead=stack==null?650:HandApproach;
            if (held) refugeTurn=null;
            else if (!settled && holes.Length!=0 && (previous!=stop || previousTurn!=refugeTurn ||
                BlackHoles.Corridor(holes,here,stop,refugeTurn)<BlackHoles.SteerAt)) {
                long deadline=due-(cleave && Practice?0:300);
                if (stripe && joint) deadline=Math.Min(deadline,look.At+5000-300);
                refugeTurn=BlackHoles.Widen(holes,beams,here,stop,refugeTurn,(deadline-t-lead)*WalkSpeed);
            }

            // The countdown and Sprint reminder describe the issued move,
            // not whether to issue it. Charge only entry behind Chaos at
            // Edict, not arrival at the later stripe or hand stack.
            float Entry(Vector2 origin,Vector2 normal,float pad)
            {
                var from=here;
                var to=stop;
                float walked=0;
                if (refugeTurn is Vector2 via) {
                    if (Vector2.Dot(via-origin,normal)<=-pad) to=via;
                    else { walked=Vector2.Distance(here,via); from=via; }
                }
                float depth=Vector2.Dot(from-origin,normal)+pad;
                return depth<=0?0:walked+Vector2.Distance(from,to)*depth/Vector2.Dot(from-to,normal);
            }
            float Slack()
            {
                float left=float.PositiveInfinity;
                if (cleave && !held) {
                    float behind=Entry(boss,front,1.5f);
                    if (behind>0) left=(due-t-(Practice?0:300))*WalkSpeed-behind;
                }
                if (stripe && joint && !held) {
                    float outside=Entry(Centre,Vector2.Dot(stop-Centre,across)>0?-across:across,9.5f);
                    if (outside>0) left=Math.Min(left,(look.At+5000-t-300)*WalkSpeed-outside);
                }
                return left;
            }
            float slack=Slack();
            // A delayed departure can spend the margin for an optional bend.
            if (slack<0 && refugeTurn is Vector2 detour && BlackHoles.Leg(holes,beams,here,stop)) {
                refugeTurn=null;
                float direct=Slack();
                if (direct>=0) slack=direct;
                else refugeTurn=detour;
            }
            bool warned=slack<(shelterWarning==due?.6f:0);
            if (!preview) shelterWarning=warned?due:0;
            bool sprint=slack<lead*WalkSpeed;
            if (warned) {
                var escape=Cue.Unverified(cleave && stripe?"CHECK EDICT + DESPAIR":check,stop,due) with {Sprint=sprint};
                return refugeTurn is Vector2 bend?escape.Via(bend):escape;
            }

            if (stack is Vector2 center) {
                var from=held?here:stop;
                long release=Math.Max(t,EdictDue);
                if (Vector2.DistanceSquared(stop,center)<=4) group=stop;
                else if (group is not Vector2 old || Vector2.DistanceSquared(old,center)>4 ||
                    !BlackHoles.Leg(holes,beams,from,old)) group=HandSpot(from,center,holes,beams,release);
                if (group is Vector2 end) {
                    // Warn even when the exit is too tight to preview.
                    // Neither setting changes where to stand for Edict.
                    if (!HandExit(from,end,release+HandLead)) {
                        sprint=true;
                        if (!HandExit(from,end,release)) group=null;
                    }
                    if (!held && settled && !HandExit(here,end,release) &&
                        Vector2.Distance(here,stop)>Math.Max(0,EdictDue-t)*WalkSpeed) group=null;
                }
            } else group=null;
            string after=group==null?"":slap.Id==47846?"AFTER EDICT · "+PartyStack:"AFTER EDICT · "+DpsStack;
            var cue=new Cue(text,stop,group,after,due,KeepMoving:!held,PreviewAt:due,Rapid:true,
                Arrival:held?ShelterHold:group==null?.25f:.5f) { Sprint=sprint };
            return refugeTurn is Vector2 turn?cue.Via(turn):cue;
        }

        Vector2? HandSpot(Vector2 from,Vector2 goal,Hole[] holes,ReadOnlySpan<BlackHoles.Beam> lines,
            long release,bool moving=false,Vector2? dpsNormal=null)
        {
            // Keep the first legal stack as a fallback. A wider edge must
            // still clear the pending slaps and make the stack on foot.
            Vector2? best=null;
            float room=0;
            if (!moving) release+=HandLead;
            float reach=Math.Max(0,slap.At+StackHit-release-(moving?0:300))*WalkSpeed;
            for (int i=-2;i<16;i++) {
                var p=i==-2?goal:i==-1?NearestInDisc(from,goal,StackInset):goal+Rotate(new(StackInset,0),i*MathF.PI/8);
                if (dpsNormal is Vector2 normal && Vector2.Dot(p-Centre,normal)<DpsClearance) continue;
                if (!BlackHoles.Leg(holes,lines,from,p)) continue;
                if (holes.Length==0 || Vector2.DistanceSquared(from,goal)<=4) return p;
                float gap=BlackHoles.Corridor(holes,from,p,null);
                if (gap<=room || best!=null && (Vector2.DistanceSquared(from,p)>reach*reach ||
                    !HandExit(from,p,release,moving:moving))) continue;
                room=gap;
                best=p;
                if (room>=BlackHoles.SteeringRoom) break;
            }
            return best;
        }

        // Emergency correction only for an actual obstruction. It is never
        // the party assignment, and it never replaces a clear late walk.
        Cue LocalDodge(long due,Vector2 here,Vector2 side,Vector2 axis,Hole[] holes,BlackHoles.Beam beam)
        {
            float offset=Vector2.Dot(here-Centre,side);
            if (offset<0) { side=-side; offset=-offset; }
            bool Clear(Vector2 p) => Vector2.DistanceSquared(p,Centre)<=361 &&
                (bodyHit || Vector2.Dot(p-Centre,side)>=9.5f) && beam.Allows(here,p) && BlackHoles.ExitClear(holes,here,p);
            Cue Escape(Vector2 p) => Cue.Unverified("ESCAPE ONLY · CHECK SPLIT",p,due);
            if (Clear(here)) return Escape(here);
            var near=here+side*Math.Max(0,9.75f-offset);
            if (Clear(near)) return Escape(near);
            for (int j=1;j<=8;j++) {
                if (Clear(near+j*axis)) return Escape(near+j*axis);
                if (Clear(near-j*axis)) return Escape(near-j*axis);
                if (Clear(near+j*side)) return Escape(near+j*side);
            }
            return new(bodyHit?"CHECK SPLIT · no clear exit":splitCheck,Due:due);
        }

        bool splitPlanned,splitHeld;
        uint splitEmitter;
        Vector2 splitBait;
        long? splitHelper;
        long splitWarning;
        int splitOctant=-1;
        string splitCall="",splitCheck="",splitWait="",splitNext="";

        // The pattern assigns a half of the arena. A hole can put the
        // actual marker on either shoulder of that half.
        void NameSplit(Vector2 direction)
        {
            int octant=(int)MathF.Round(MathF.Atan2(direction.X,-direction.Y)*4/MathF.PI)&7;
            if (octant==splitOctant) return;
            splitOctant=octant;
            string name=Compass[octant];
            splitCall=$"DESPAIR · {name} SIDE";
            splitCheck=$"CHECK SPLIT · {name} SIDE";
            splitNext=$"{name} NEXT";
            splitWait="WAIT · "+splitNext;
        }

        // The emitter and stripe determine the party half. The physical
        // tether can obstruct a walk, but its holder cannot reassign it.
        Cue LastLaser(long t,IPlayerCharacter me,Hole[] holes,Vector2 axis,bool matchedSolo,bool midAtFeet)
        {
            Hole last=default;
            int passive=0;
            for (int i=0;i<holes.Length;i++) {
                var h=holes[i];
                if (h.Id==0 || !Inside(h.Pos)) return new("CHECK BH 10 · dodge DESPAIR");
                for (int j=0;j<i;j++)
                    if (holes[j].Id==h.Id) return new("CHECK BH 10 · dodge DESPAIR");
                if (Vector2.DistanceSquared(h.Pos,Centre)<225) passive++;
                if (h.Holder==0) continue;
                if (last.Id!=0 || !Inside(h.HolderPos) || Vector2.DistanceSquared(h.Pos,Centre)<225 ||
                    (volley>=0 && t-volley<9000 && (h.Id==previousA || h.Id==previousB)))
                    return new("CHECK BH 10 · dodge DESPAIR");
                last=h;
            }
            // Only the matched drill has the short final stripe. The
            // first helper refines the opener; neither clock releases it.
            long stripe=Practice && matchedSolo ? (splitHelper+4700 ?? look.At+4800) : look.At+5000;
            long laser=volley>=0 && t-volley<9000 ? volley+7000 : 0;
            long due=bodyHit ? laser : laser==0 ? stripe : Math.Min(stripe,laser);
            if (last.Id==0 || passive!=8 || last.Holder==uint.MaxValue) {
                if (splitEmitter!=0 && (last.Id==0 || last.Id==splitEmitter)) return new(splitCheck,Due:due);
                return new("DESPAIR · CHECK SPLIT",Due:due);
            }
            bool mine=last.Holder==me.EntityId;
            if (Vector2.DistanceSquared(last.Pos,last.HolderPos)<1)
                return new(mine?"WAIT · CHECK DESPAIR":"DESPAIR · CHECK SPLIT",Due:due);
            var across=East(axis);
            var radial=Vector2.Normalize(last.Pos-Centre);
            if (splitEmitter!=last.Id) {
                // Use the clearer 45° bait, clockwise on ties in the drill.
                // A live emitter on the stripe needs one support-side tell.
                var cw=Rotate(radial,MathF.PI/4);
                var ccw=Rotate(radial,-MathF.PI/4);
                if (!(Practice && matchedSolo) && MathF.Abs(Vector2.Dot(radial,across))<.1f) {
                    if (mine) return new("WAIT · CHECK DESPAIR",Due:due);
                    float handoff=Vector2.Dot(last.HolderPos-Centre,across);
                    if (MathF.Abs(handoff)<3 || last.Holder.GetObject() is not IPlayerCharacter { IsDead:false } carrier ||
                        carrier.GetRole() is not (CombatRole.Tank or CombatRole.Healer))
                        return new(t-look.At<2000?"DESPAIR · WAIT FOR SIDE":"DESPAIR · CHECK SPLIT",Due:due);
                    splitBait=Vector2.Dot(cw,across)*handoff>0?cw:ccw;
                } else {
                    splitBait=MathF.Abs(Vector2.Dot(ccw,across))>MathF.Abs(Vector2.Dot(cw,across))+.02f ? ccw : cw;
                }
                splitEmitter=last.Id;
                split=splitTurn=null;
                splitPlanned=splitHeld=false;
                splitWarning=0;
            }
            var side=-MathF.Sign(Vector2.Dot(splitBait,across))*across;
            var here=Xz(me.Position);
            bool Fits(Vector2 p,float edge=10) => Vector2.DistanceSquared(p,Centre)<=361 &&
                Vector2.Dot(p-Centre,side)>=edge && Vector2.Dot(p-Centre,radial)<=.1f;
            if (mine) {
                // Carrying this laser to the stack would be lethal. Keep
                // the destination as a preview only until support takes it.
                if (split==null) NameSplit(side);
                bool preview=split is Vector2 goal && Fits(goal) && BlackHoles.Clear(holes,goal,goal);
                return new Cue(splitWait,midAtFeet?Centre:null,preview?split:null,splitNext,due,
                    KeepMoving:midAtFeet) { MarkerOnly=midAtFeet };
            }
            var beam=new BlackHoles.Beam(last,true,padding:.6f);
            // Only a planned split earns arrival slack. Merely having stood
            // in a clear spot must not move the split boundary on drift.
            float arrival=splitPlanned?DespairArrival:.25f;
            // A step can skip the arrival ring. Keep the marker within one
            // ring diameter on first stop, then through safe overshoot. Only
            // the original arrival radius earns any stripe slack below.
            const float holdRadius=3.5f;
            float anchorRadius=splitHeld?holdRadius:splitPlanned?2*arrival:arrival;
            float gap=split is Vector2 marker ? Vector2.DistanceSquared(here,marker) : float.PositiveInfinity;
            bool anchored=split is Vector2 anchor && gap<=anchorRadius*anchorRadius &&
                Fits(anchor) && beam.Allows(here,anchor) && BlackHoles.Clear(holes,here,anchor);
            bool near=anchored && gap<=arrival*arrival;
            bool clear=Fits(here,near && splitPlanned?9.5f:10) && beam.Allows(here,here) &&
                BlackHoles.Clear(holes,here,here);
            bool replacing=false;

            // Keep the same stop. Compare both legs, not just the distance
            // to the first turn. A legal narrow walk beats a late detour.
            float reach=Math.Max(0,due-t-300)*WalkSpeed;
            float walk=0;
            bool Choose(Vector2 p,Vector2? via,float length)
            {
                if (replacing && length>reach) return false;
                split=p; splitTurn=via; walk=length;
                return true;
            }
            bool Route(Vector2 p,bool detour,float margin=0)
            {
                if (replacing && (p==split || Vector2.DistanceSquared(here,p)>reach*reach)) return false;
                if (!Fits(p) || !BlackHoles.Clear(holes,p,p,margin) || !beam.Allows(p,p)) return false;
                bool Bend(Vector2 v) => beam.Allows(here,v) && beam.Allows(v,p) &&
                    BlackHoles.ExitClear(holes,here,v) && BlackHoles.Clear(holes,v,p);
                bool linked=beam.Allows(here,p);
                bool direct=linked && (margin>0?BlackHoles.Clear(holes,here,p,margin):BlackHoles.ExitClear(holes,here,p));
                if (!direct && !detour) return false;
                Vector2? turn=null;
                float best=direct?Vector2.Distance(here,p):float.PositiveInfinity;
                float widest=direct?BlackHoles.Corridor(holes,here,p,null):0;
                // Once on the last clear leg, don't add another turn just
                // to recover a few tenths of optional steering room.
                bool finishing=split==p && (splitTurn is not Vector2 tipPoint || !TurnAhead(here,tipPoint,p));
                if (widest>=(finishing?BlackHoles.SteerAt:BlackHoles.SteeringRoom)) return Choose(p,null,best);
                if (split==p && !finishing && splitTurn is Vector2 old && Bend(old)) {
                    float length=ViaDistance(here,old,p,0);
                    // A delayed departure can spend the optional bend's
                    // slack. Drop only the turn, and only for a clear chord.
                    if (direct && best<=reach && length>reach) return Choose(p,null,best);
                    float room=BlackHoles.Corridor(holes,here,p,old);
                    if (room>=BlackHoles.SteerAt) return Choose(p,old,length);
                    if (room>=widest) { turn=old; best=length; widest=room; }
                }
                // Re-steer early on drift, but don't chase tiny gains in
                // an unavoidable gap or reverse to an already passed bend.
                float threshold=Math.Min(BlackHoles.SteeringRoom,widest+(turn!=null?.15f:.05f));
                void Around(Vector2 via)
                {
                    if (Vector2.DistanceSquared(via,Centre)>19*19 || Vector2.Dot(via-here,p-here)<=0) return;
                    float length=ViaDistance(here,via,p,0);
                    if (length>=best && (length>reach || widest>=BlackHoles.SteeringRoom) || !Bend(via)) return;
                    float room=BlackHoles.Corridor(holes,here,p,via);
                    if (best<=reach && (room<widest || room==widest && length>=best || room<threshold)) return;
                    turn=via; best=length; widest=room;
                }
                if (!linked) {
                    // Round the physical endpoint only if it blocks this leg.
                    var direction=Vector2.Normalize(last.HolderPos-last.Pos);
                    var tip=last.HolderPos+direction*1.5f;
                    var flank=East(direction);
                    Around(tip);
                    Around(tip+.5f*flank);
                    Around(tip-.5f*flank);
                    Around(tip+flank);
                    Around(tip-flank);
                }
                foreach (var h in holes) {
                    if (BlackHoles.Segment(h.Pos,here,p)>=BlackHoles.SteeringRoom) continue;
                    for (int j=0;j<32;j++) {
                        var offset=Rotate(new(1,0),j*MathF.PI/16);
                        Around(h.Pos+4.25f*offset);
                        Around(h.Pos+3.5f*offset);
                        Around(h.Pos+5.5f*offset);
                    }
                }
                if (!direct && turn==null) return false;
                return Choose(p,turn,best);
            }

            // Drift into the stopping buffer isn't arrival. Move straight
            // away from that hole before accepting the original hold again.
            var previous=split;
            bool crowded=!BlackHoles.Clear(holes,here,here,BlackHoles.SteerAt-BlackHoles.FloorMargin);
            if (clear && crowded && splitPlanned && !near && split is Vector2 safe &&
                BlackHoles.Clear(holes,safe,safe,BlackHoles.SteerAt-BlackHoles.FloorMargin)) clear=false;
            splitHeld=clear;
            if (clear) {
                if (!anchored) { split=here; splitPlanned=false; }
                else if (!near) arrival=holdRadius;
                splitTurn=null;
            } else {
                var edge=Centre+10.25f*side;
                bool Assign()
                {
                    if (!replacing && split is Vector2 saved && Route(saved,true)) return true;
                    if (crowded) foreach (var h in holes) {
                        var away=here-h.Pos;
                        if (away.LengthSquared() is >0 and <BlackHoles.SteerAt*BlackHoles.SteerAt) {
                            var outward=Vector2.Normalize(away);
                            if (Route(h.Pos+BlackHoles.SteeringRoom*outward,false) || Route(h.Pos+3.15f*outward,false))
                                return true;
                        }
                    }
                    // Prefer the perpendicular lane; when a passive covers
                    // it, use the 4y shoulders, then the outside lanes.
                    float along=Vector2.Dot(here-Centre,axis);
                    var flank=MathF.Abs(along)>arrival ? (along<0?-axis:axis) :
                        Vector2.Dot(splitBait,axis)>0 ? -axis : axis;
                    if ((replacing || Vector2.Dot(here-Centre,side)>8) && Route(edge+along*axis,false,.4f)) return true;
                    if (Route(edge,false,.55f)) return true;
                    // If we're already out on a shoulder, round its passive
                    // rather than walking clear across to the other flank.
                    if (MathF.Abs(along)>=4 || !beam.Allows(here,edge) || BlackHoles.Clear(holes,edge,edge,.55f))
                        for (int d=4;d<=12;d+=4) if (Route(edge+d*flank,true,.55f)) return true;
                    for (int d=4;d<=12;d+=4)
                        if (Route(edge+d*flank,false,.55f) || Route(edge-d*flank,false,.55f)) return true;
                    if (replacing && Route(edge+along*axis,true)) return true;
                    if (Route(edge,true)) return true;
                    for (int d=4;d<=16;d+=4)
                        if (Route(edge+d*flank,true) || Route(edge-d*flank,true)) return true;
                    return false;
                }
                if (!Assign()) {
                    if (split==null) NameSplit(side);
                    if (bodyHit && split is Vector2 mark && Fits(mark) && BlackHoles.Clear(holes,mark,mark))
                        return Cue.Unverified(splitCheck,mark,due,markerOnly:true);
                    return LocalDodge(due,here,side,axis,holes,beam);
                }
                // Warn on a tight walk, but don't charge a second reaction
                // to keep walking it. Only change shoulders if even the
                // arrival ring is out of reach before the snapshot. A new
                // walk still needs the full margin and a clear tether path.
                if (reach>0 && walk>WalkReach(t,due)+DespairArrival && Vector2.Dot(here-Centre,side)+reach>=10) {
                    replacing=true;
                    if (Assign()) splitWarning=0;
                }
                splitPlanned=true;
            }
            var stop=split!.Value;
            if (stop!=previous) NameSplit(stop-Centre);
            // As with Edict, warn immediately but require 100ms of recovered
            // walking room to clear a timing warning. Arrival clears it now.
            bool late=!clear && due>0 && reach-walk<(splitWarning==due?.6f:0);
            splitWarning=late?due:0;
            // Never lead someone back across an imminent stripe from a
            // clear edge. Keep the assignment visible even in that case.
            if (late && (bodyHit && !beam.Allows(here,here) ||
                Vector2.Dot(here-Centre,side)<=-9.5f && beam.Allows(here,here)))
                return Cue.Unverified(splitCheck,stop,due,markerOnly:true);
            var cue=late?Cue.Unverified(splitCheck,stop,due):
                new Cue(bodyHit?"BH 10 · opposite laser":splitCall,stop,Due:due,
                    KeepMoving:!clear,Arrival:arrival,Rapid:!clear);
            return splitTurn is Vector2 bend ? cue.Via(bend) : cue;
        }

        internal Cue? Read(long t,IPlayerCharacter me,int shot,Hole[] holes,Cue? tether,bool previewMid=false,
            bool holdOnArrival=true,float? drillFacing=null,bool matchedSolo=false,bool canSprint=true)
        {
            if (!Active(t)) return null;
            var here=Xz(me.Position);
            bool cleave=Cleaving(t),hand=Slapping(t),stripe=Body(t);
            if (cleave && !EdictKnown)
                return new("CHECK EDICT · behind Chaos");
            if (stripe) {
                if (shot==10) final=true;
                if (look.Bad || look.Face==null && (!cleave || !Paired || hand || final ||
                    t-look.At>=150 || rest==null && refuge==null))
                    return new("CHECK DESPAIR · dodge Kefka's line");
                if (final && !Paired) {
                    if (shot!=10) return new("CHECK DESPAIR · dodge Kefka's line");
                    // A verified mid hold may remain a reference during the
                    // support handoff. Never pull a carrier back to the pile.
                    bool midAtFeet=tether is {To:Vector2 home,KeepMoving:false,StrategyOnly:false} &&
                        home==Centre && BlackHoles.AtMid(here);
                    return LastLaser(t,me,holes,look.Face!.Value,matchedSolo,midAtFeet);
                }
                if (shot==6 && !Paired && (cleaved<0 || t-cleaved>3000))
                    return new("CHECK EDICT + DESPAIR · behind + off line");
            }
            Vector2? goal=hand && !slap.Bad && slap.Face is Vector2 f ? Stack(f) : null;
            // Only the matched solo drill has a known 4.7s snapshot. Its
            // effect arrives ~300ms later. Live and Despair wait for the hit.
            if (Practice && matchedSolo && shot==3 && goal!=null && !stripe && !edict.Done &&
                EdictKnown && slap.At-edict.At is >=0 and <3000 && t>=EdictDue) {
                edict.Done=true;
                cleaved=EdictDue;
                cleave=false;
            }
            if (cleave || stripe) {
                if (shot==3 && tether==null && CanWaitForHand(t,here,holes)) {
                    // Thunder can leave us just beyond the center pile.
                    // Keep the ring in sight, not a command to recenter.
                    bool near=Vector2.DistanceSquared(here,Centre)<=4;
                    return new Cue("EDICT · WAIT FOR HAND",near?Centre:null,Due:EdictDue,
                        KeepMoving:near) { MarkerOnly=near };
                }
                return Shelter(t,me.EntityId,shot,here,holes,goal,cleave,stripe,
                    tether?.TetherSource!=null || (implosion.Active(t) && !implosion.Finished),drillFacing);
            }
            Cue? cue=null;
            if (implosion.Active(t)) {
                if (goal is Vector2 g) {
                    bool roleStack=slap.Id==47847;
                    long stackDue=slap.At+StackHit;
                    // An active Sprint can't be pressed again. Credit it only
                    // if the remaining buff covers the entire exit.
                    canSprint=canSprint || SprintThrough(me,stackDue-t);
                    var step=implosion.Read(t,g,here,Danger(slap.Face!.Value),holes,StackInset,stackDue,
                        roleStack:roleStack,canSprint:canSprint);
                    group=null;
                    if (step.To is not Vector2 dodge || !implosion.CanPreviewExit) return step;
                    var edge=implosion.StackAim??NearestInDisc(dodge,g,StackInset);
                    long release=Math.Max(t,step.Due);
                    bool sprint=!HandExit(dodge,edge,release);
                    if (sprint && (!canSprint || !HandExit(dodge,edge,release,WalkSpeed*1.3f))) return step;
                    group=edge;
                    return step with { Later=edge,After="THEN "+Group,Sprint=step.Sprint || sprint };
                } else if (!hand && t-implosionAt<2000) {
                    // Keep the safe route back for a late returner until
                    // the hand tells us which Implosion dodge is ours.
                    cue=shot==9 && tether is {To:Vector2 mid} home && mid==Centre
                        ? home with { Text="RETURN MID · WAIT FOR HAND",OnSpot="HOLD MID · WAIT FOR HAND" }
                        : new("IMPLOSION · WAIT for hand");
                } else {
                    // The first cones resolve before the hand. The second
                    // pair overlaps it: never guess a safe side of that slap.
                    if (implosion.FirstPending) {
                        var first=implosion.Read(t,null,here,null,holes,0);
                        if (first.To is Vector2 aim)
                            return Cue.Unverified(first.Text+" · CHECK HAND",aim,first.Due);
                    }
                    cue=new("CHECK IMPLOSION · need hand");
                }
            } else if (hand && goal==null) cue=new("CHECK SLAP HAPPY · hand + stack");
            else if (hand) {
                if (shot==3 && (cleaved<0 || t-cleaved>6000)) cue=new("CHECK EDICT · then "+Group);
                else if ((shot==9 || White(t)) && !implosion.Finished) cue=new("CHECK IMPLOSION · then "+Group);
                else {
                    var centre=goal!.Value;
                    Span<BlackHoles.Beam> rays=stackalloc BlackHoles.Beam[3];
                    bool pickup=tether?.TetherSource!=null;
                    int n=Beams(t,me.EntityId,shot,holes,rays,ref pickup);
                    if (n<0) return new("CHECK SLAP PATH · "+Group);
                    var beams=rays[..n];
                    // A late diagonal can enter the stack disc while still
                    // grazing the healer cone. Check feet, not the exit pin.
                    Vector2? dpsNormal=MovingToRoleStack(t,shot)?DpsNormal(Danger(slap.Face!.Value)):null;
                    bool InStack(Vector2 point) => Vector2.DistanceSquared(point,centre)<=4 &&
                        (dpsNormal is not Vector2 normal || Vector2.Dot(point-Centre,normal)>=DpsClearance);
                    bool there=!pickup && InStack(here) && BlackHoles.Leg(holes,beams,here,here);
                    if (group is not Vector2 old || !InStack(old) || !BlackHoles.Leg(holes,beams,here,old))
                        group=HandSpot(here,centre,holes,beams,t,moving:true,dpsNormal:dpsNormal);
                    const string wait="HOLD — WAIT FOR STACK · ";
                    bool slapping=!there && !middle && slams<3;
                    // After the second cone only the stack is due on a route
                    // already clear of the whole slap row and center blast.
                    if (slapping && slap.Id==47847 && implosion.Finished && group is Vector2 finish &&
                        Vector2.Dot(here-Centre,Danger(slap.Face!.Value))<=-3.5f &&
                        BlackHoles.Segment(Centre,here,finish)>=CenterClearance) slapping=false;
                    long due=slap.At+(slapping ? FirstSlap+SlapInterval*slams : StackHit);
                    if (group is not Vector2 aim) return new("CHECK SLAP PATH · "+Group);
                    if (!there && !HandExit(here,aim,t,moving:true) &&
                        !(SprintThrough(me,slap.At+CenterSlap-t) && HandExit(here,aim,t,WalkSpeed*1.3f,moving:true)))
                        return Cue.Unverified("CHECK SLAP PATH · "+Group,aim,due,markerOnly:true);
                    bool tight=shot==3 && !there && canSprint && !HandExit(here,aim,Math.Max(t,cleaved+HandLead));
                    cue=new Cue(Group,aim,previewMid?Centre:null,StackPreview,Due:due,
                        Arrival:4,KeepMoving:!there,Clock:slapping?"SLAP":null,
                        OnSpot:!holdOnArrival?null:slap.Id==47846?wait+PartyStack:wait+DpsStack,
                        PreviewAt:slap.At+StackHit) { Sprint=tight };
                }
            }
            return cue;
        }
    }

    // Trine: three outer triangles, one outer triangle, two outer plus the
    // center. The party takes the first of the opening three clockwise from A.
    internal sealed class Trine(long start)
    {
        const float Vertex=5.773503f; // circumradius of a 10y equilateral triangle
        const float BlastRadius=6, Clearance=BlastRadius+.5f, Transit=BlastRadius+.1f;
        const float HoldRadius=1.65f;
        const int Wave1=(1<<9)-1, Wave2=7<<9, Wave3=Wave1<<12;
        readonly record struct Mark(uint Id,uint Kind,Vector2 Point,long Due);
        readonly Mark[] marks=new Mark[7];
        readonly Vector2[] corners=new Vector2[21];
        int count,wing,blasts,passing;
        bool invalid,invalidFirst,wingDone,centerSeen;
        long firstFlash,wingDue,split=-1,settledAt=-1;
        Vector2 sector;
        Vector2? party;
        string approachText="CHECK TRINES",lateText="CHECK TIME";
        // Only the first accepted double cast can extend the stale cutoff.
        internal bool Active(long t) => t>=start && (t-start<21500 || split>=0 && t-split<=4000);
        internal string Trace => $"trines={count} invalid={invalid} wing={wing}/{wingDone} hits={blasts:X} split={split}";

        internal void Wing(long t,uint id,bool hit)
        {
            if (!Active(t) || t-start>=14000) return;
            wing|=id==47821?1:2; // left wing leaves east safe; right leaves west
            if (!hit && wingDue==0) wingDue=t+4000;
            wingDone|=hit;
        }

        bool Collecting(long t) => count<7 && t-start<13500 &&
            (count==0 || t-firstFlash<(count<3?1000:count==3?3100:5400));

        internal void Flash(long t,uint id,uint kind,Vector2 pos)
        {
            if (invalidFirst || t-start>=13500) return;
            for (int i=0;i<count;i++) {
                var prev=marks[i];
                float distance=Vector2.DistanceSquared(prev.Point,pos);
                if (prev.Id==id && prev.Kind==kind && distance<=.25f) return;
                // Distinct outer centers are about 15.3y apart, even when adjacent.
                if (prev.Id==id || distance<12*12) {
                    invalid=true;
                    invalidFirst=i<3 || t-firstFlash<1000;
                    return;
                }
            }
            if (invalid) return;
            // The two hooks may both deliver a flash. Reject missing or shifted
            // batches rather than treating a later flash as part of the first set.
            if (count==0) firstFlash=t;
            long elapsed=t-firstFlash;
            bool batch=Collecting(t) && (count<3 || elapsed>=(count==3?1000:3100));
            float r2=Vector2.DistanceSquared(pos,Centre);
            bool middle=r2<1;
            bool validSite=middle ? count>=4 : r2>=13.5f*13.5f && r2<=17*17;
            if (!batch || !validSite) {
                invalid=true;
                invalidFirst=count<3 || elapsed<1000;
                return;
            }
            centerSeen|=middle;
            // Each triangle explodes 10.7s after its own flash. Wings can
            // confirm the first release, but cannot delay a later triangle.
            marks[count]=new(id,kind,pos,t+10700);
            // The NW prop at (88.45,90) can display the wrong orientation.
            // Its explosions point west even when the east-pointing prop plays.
            bool east=kind==0x1EBFB2 && Vector2.DistanceSquared(pos,new(88.45f,90))>=1;
            float dx=east?Vertex:-Vertex;
            int j=3*count++;
            corners[j]=pos+new Vector2(dx,0);
            corners[j+1]=pos+new Vector2(-dx/2,5);
            corners[j+2]=pos+new Vector2(-dx/2,-5);
            if (count==7 && centerSeen) Plan();
        }

        void Plan()
        {
            float best=float.PositiveInfinity;
            Vector2 direction=default;
            for (int i=0;i<3;i++) {
                var v=marks[i].Point-Centre;
                float angle=MathF.Atan2(v.X,-v.Y);
                if (angle<0) angle+=MathF.Tau;
                if (angle<best) { best=angle; direction=Vector2.Normalize(v); }
            }
            // Keep the first clockwise sector and the existing 1.5y party
            // pocket. Stop .3y inside its near edge if the middle triangle
            // and all remaining vertices allow it.
            sector=Centre+direction*14;
            if (!ClearEnd(sector)) return;
            string bearing=Compass[(int)MathF.Round(best*4/MathF.PI)&7];
            approachText=$"PARTY {bearing} · CHECK TRINES";
            lateText=$"PARTY {bearing} · CHECK TIME";
            var near=Centre+direction*12.8f;
            party=ClearEnd(near,6.75f)?near:sector;
        }

        bool ClearEnd(Vector2 p,float margin=Clearance)
        {
            for (int i=9;i<corners.Length;i++)
                if ((blasts&(1<<i))==0 && Vector2.DistanceSquared(p,corners[i])<margin*margin) return false;
            return true;
        }

        bool ClearFirst(Vector2 from)
        {
            for (int i=0;i<Math.Min(9,3*count);i++)
                if (Vector2.DistanceSquared(from,corners[i])<Clearance*Clearance) return false;
            return true;
        }

        bool ClearRun(long t,Vector2 from,Vector2 to,int previous,ref long due,out int clear)
        {
            clear=0;
            var run=to-from;
            if (Vector2.DistanceSquared(from,sector)<=HoldRadius*HoldRadius) previous=0;
            for (int i=9;i<corners.Length;i++) {
                int bit=1<<i;
                if ((blasts&bit)!=0) continue;
                var point=corners[i];
                bool committed=(previous&bit)!=0;
                float distance=Vector2.DistanceSquared(from,point);
                if (distance>BlastRadius*BlastRadius) {
                    // A previously clear run that still misses the whole blast
                    // needs no time to cross it. A tangent isn't a miss.
                    float closest=BlackHoles.Segment(point,from,to);
                    if (closest>=Clearance || committed && closest>BlastRadius) {
                        clear|=bit;
                        continue;
                    }
                }
                long impact=marks[i/3].Due;
                due=Math.Min(due,impact);
                // Already inside or leaving the buffer? Keep the exit arrow.
                if (distance<BlastRadius*BlastRadius || Vector2.Dot(point-from,run)<=0) continue;
                // After reaction and snapshot reserve, the remaining path must
                // clear this vertex. We needn't reach the party spot by then.
                float reach=WalkReach(t+300,impact);
                float margin=committed?Transit:Clearance;
                if (reach*reach<run.LengthSquared() &&
                    BlackHoles.Segment(point,from+Vector2.Normalize(run)*reach,to)<margin) return false;
            }
            return true;
        }

        bool InPocket(Vector2 point,float radius=1.5f) =>
            Vector2.DistanceSquared(point,sector)<=radius*radius && ClearEnd(point);

        bool Parked(long t,Vector2 here,Vector2 to,bool held)
        {
            // A settled stop can straddle the fresh edge by a few centimetres.
            // Require clear samples 150ms apart, independent of the Wings clock.
            bool arrived=InPocket(here,held?HoldRadius:1.5f);
            if (arrived || Vector2.DistanceSquared(here,to)>.35f*.35f || !InPocket(here,HoldRadius)) {
                settledAt=-1;
                return arrived;
            }
            if (settledAt<0) settledAt=t;
            return t-settledAt>=150;
        }

        Cue Mid(Vector2 here,Vector2? holding,int side,string text,long due,bool preview)
        {
            var to=Centre+new Vector2(wing==1?1.75f:wing==2?-1.75f:0,0);
            // The wing resolves first. Only its hit permits recentering for
            // a clipped first triangle. Later waves never move this stop.
            if (side==0 && !ClearFirst(to)) to=Centre;
            float radius=side!=0 || count>=3 && !invalidFirst?4:2;
            float limit=radius+(radius==2 && holding==to?.15f:0);
            bool staged=Vector2.DistanceSquared(here,Centre)<=limit*limit &&
                (side==0?ClearFirst(here):side*(here.X-Centre.X)>=1.6f);
            return new(text,to,preview?party:null,"AFTER TRINE 1",Due:due,Arrival:2*radius,
                KeepMoving:!staged,PreviewAt:start+15800);
        }

        internal void Blast(long t,Vector2 pos)
        {
            if (!Active(t) || invalidFirst || count<3 || t-start<13000) return;
            // One effect can be delivered repeatedly for several targets. Count
            // the distinct predicted vertices, never the number of packets.
            for (int i=0;i<3*count;i++)
                if (Vector2.DistanceSquared(pos,corners[i])<1) {
                    if ((blasts&(1<<i))!=0) return;
                    blasts|=1<<i;
                    // A clipped party sector can open after its blocking vertex hits.
                    if (i>=9 && party==null && count==7 && centerSeen && !invalid) Plan();
                    return;
                }
        }

        internal void DoubleWing(long t)
        {
            // The cast also confirms wave 1 when an explosion helper was unavailable.
            if (split<0 && t-start is >=14500 and <18000) split=t;
        }

        internal Cue Read(long t,Vector2 here,Vector2? holding)
        {
            if (wing==3) return new("CHECK WING · safe half unknown");
            // A bad sequence invalidates the outer route, not the separately
            // observed single-wing cleave.
            if (!wingDone && wing!=0 && t-start<12000)
                return Mid(here,holding,wing==1?1:-1,wing==1?"WING · HOLD EAST":"WING · HOLD WEST",wingDue,!invalid);
            bool released=(blasts&Wave1)==Wave1 || split>=0;
            if (invalid || party==null && !Collecting(t)) {
                // A missing later batch or blocked sector doesn't erase the
                // first three triangles. Don't keep a blind hold past impact.
                long firstDue=Math.Min(start+15800,marks[0].Due);
                if (wingDone && !released && !invalidFirst && count>=3 && (blasts&Wave1)==0 && t<firstDue)
                    return Mid(here,holding,0,"MID · wait for Trine 1",firstDue,false);
                return new("CHECK TRINES · incomplete pattern");
            }
            if (party is Vector2 to && released) {
                long wings=split>=0?split+4000:start+20300;
                bool parked=Parked(t,here,to,holding==to);
                bool third=(blasts&Wave3)==Wave3, second=(blasts&Wave2)==Wave2;
                long due=second || third || marks[3].Due<=t?wings:Math.Min(wings,marks[3].Due);
                int previous=passing;
                passing=0;
                if (!parked) {
                    if (!ClearRun(t,here,to,previous,ref due,out int clear))
                        return Cue.Unverified(approachText,to,due,markerOnly:true);
                    if (t>=due) return Cue.Unverified(lateText,to,due);
                    passing=clear;
                }
                string text=third?"WINGS · PARTY":second?"TRINE 3 · PARTY":"TRINE 2 · OUT";
                return new(text,to,Due:due,Arrival:2.7f,KeepMoving:!parked);
            }
            if (t-start>=16900) return new("CHECK TRINES · confirm first explosions");
            if (wingDone) return Mid(here,holding,0,"HOLD MID · wait for Trine 1",start+15800,true);
            return t-start<7300?Mid(here,holding,0,"TRINE · MID, watch wing",0,false):new("CHECK WING · stay near mid");
        }
    }

    const int EpicHero=1, FatedHero=2;

    // Aero is a 15y radial push. Before the first split the bosses always
    // enter west/east; after Limit Cut use their actual positions instead.
    internal sealed class Battle
    {
        long aero=-1,aeroHit=-1,prepare=-1,cast=-1,resolved=-1;
        bool first;
        int splitHits;
        Vector2? origin,chaos,exdeath,provisional,returnSpot;
        BlackHoleThunder? thunder;
        bool AfterCharges => prepare>=0 && !first;
        internal bool Returning => AfterCharges && resolved>=0;
        internal bool ThunderCleared => thunder?.Done==true;
        internal bool Active(long t) => resolved>=0
            ? Returning ? !ThunderCleared && t-resolved<13500 : t-resolved<5000
            : cast>=0?t-cast<(AfterCharges?8000:6000):prepare>=0?t-prepare<12000:
                aeroHit>=0?t-aeroHit<1500:aero>=0 && t-aero<3200;
        internal void Prepare(long t) => prepare=t;

        // Chaos selects the four nearest players, not everyone nearer to
        // Chaos than to Exdeath. Separate the two parties by Chaos radius
        // while keeping both boss centres valid even on a very close pair.
        readonly struct Split(bool ranged,Vector2 chaos,Vector2 exdeath,float gap)
        {
            readonly float inner=Math.Min(4.5f,.6f*gap);
            Vector2 Target => ranged?exdeath:chaos;
            Vector2 Away => (ranged?exdeath-chaos:chaos-exdeath)/gap;
            internal bool Close => gap<3;

            internal bool Fits(Vector2 at)
            {
                if (!(Vector2.DistanceSquared(at,Centre)<=19.5f*19.5f)) return false;
                float d=Vector2.Distance(at,chaos),e=Vector2.Distance(at,exdeath);
                return ranged ? e<=3 && e+.75f<d && d>=inner+Math.Min(.75f,.3f*gap)
                    : d<=inner && d+.75f<e;
            }

            internal Vector2? Mark(Vector2? previous)
            {
                if (gap<=.75f) return null;
                if (previous is Vector2 old && Fits(old) && (!Close || Vector2.Dot(old-Target,Away)>=.75f))
                    return old;
                var aim=Close?Target+Away*(ranged?1.5f:Math.Min(1.5f,inner-.1f)):Target;
                var mark=NearestInDisc(aim,Centre,19);
                if (Fits(mark)) return mark;
                // Clipping the offset can push the marker into the other
                // group's band. Try the boss itself with the hold margin.
                mark=NearestInDisc(Target,Centre,19.5f);
                return Fits(mark)?mark:null;
            }
        }

        const int ApproachMs=4200;
        internal static Vector2? Stage(bool ranged,Vector2 here,Vector2 chaos,Vector2 exdeath,Vector2? previous)
        {
            if (Vector2.DistanceSquared(here,exdeath)<BlackHoleThunder.ClearSq) return null;
            var split=new Split(ranged,chaos,exdeath,Vector2.Distance(chaos,exdeath));
            if (split.Mark(null) is not Vector2 goal) return null;
            // Allow 750ms to react to hit two plus the snapshot reserve.
            // A walk need only enter the legal band, not reach the ring.
            float reach=WalkReach(750,ApproachMs);
            var delta=here-goal;
            float distance=delta.Length();
            if (distance<=reach || split.Fits(here-delta*(reach/distance))) return null;

            // Pin a partial approach outside Thunder. Recheck the *whole*
            // leg, not only the endpoint, as Exdeath can move across it.
            bool Clear(Vector2 p) => Vector2.DistanceSquared(p,Centre)<=19*19 &&
                Vector2.DistanceSquared(p,exdeath)>=10.5f*10.5f &&
                BlackHoles.Segment(exdeath,here,p)>=9.8f;
            if (previous is Vector2 old) {
                var offset=old-goal;
                float remaining=offset.LengthSquared();
                if (remaining>=17*17 && remaining<=reach*reach &&
                    Vector2.Dot(offset,delta)>=.7f*distance*MathF.Sqrt(remaining) && Clear(old)) return old;
            }
            var radial=delta*((reach-1)/distance);
            for (int i=0;i<=16;i++) {
                int step=(i&1)==0?-i/2:(i+1)/2;
                var point=goal+Rotate(radial,step*MathF.PI/32);
                if (Clear(point)) return point;
            }
            return null;
        }
        internal void Cast(long t,uint id,Vector2? pos)
        {
            switch (id) {
                case 50167:
                    if (aero<0) aero=t;
                    if (origin==null && pos is Vector2 a && Inside(a)) origin=a;
                    break;
                case 47842:
                    if (prepare<0) Prepare(t);
                    first=true;
                    break;
                case 49890 or 49891:
                    if (cast<0) cast=t;
                    if (id==49890) chaos??=pos;
                    else exdeath??=pos;
                    break;
                case 47881 when AfterCharges && (resolved>=0 || cast>=0 && t-cast>=3000):
                    // A real Thunder cast also recovers a missed split effect.
                    if (resolved<0) resolved=t-4200;
                    (thunder??=new()).Cast(t,pos);
                    break;
            }
        }
        internal void Hit(long t,uint id)
        {
            if (id==50167) {
                if (aero>=0 && aeroHit<0) aeroHit=t;
            } else if (id==47884) {
                if (!Returning) return;
                if (thunder==null) {
                    thunder=new();
                    thunder.Cast(resolved+4200,exdeath);
                }
                thunder.Hit(t);
            } else if (resolved<0) {
                // Exdeath and Chaos can resolve on neighboring frames. A
                // single actor's duplicate effect isn't the second lock.
                splitHits|=id==49890?1:2;
                if (!AfterCharges || splitHits==3) resolved=t;
            }
        }

        Cue ReturnMid(long t,int hero,Vector2 here)
        {
            // The two bosses can be almost on top of each other at the split.
            // Hero tells us whom to attack, never which boss to stand under.
            long due=thunder?.Due??resolved+9200;
            Cue CheckThunder() => new(hero switch {
                EpicHero when thunder==null=>"CHECK THUNDER III · OUT from Exdeath · ATTACK CHAOS",
                FatedHero when thunder==null=>"CHECK THUNDER III · OUT from Exdeath · ATTACK EXDEATH",
                _=>"CHECK THUNDER III · OUT from Exdeath"
            },Due:due);
            if (P3Position(19509) is not Vector2 boss || !Inside(boss) || !Inside(here))
                return CheckThunder();
            var away=Centre-boss;
            var stop=Centre;
            if (away.LengthSquared()<BlackHoleThunder.ClearSq) {
                // Mid itself is covered. Pin the clear edge even when the
                // boss is dead centre and only our initial side defines it.
                if (returnSpot is Vector2 old && Vector2.DistanceSquared(old,boss) is >=BlackHoleThunder.ClearSq and <=110.25f)
                    stop=old;
                else {
                    if (away.LengthSquared()<.01f) away=here-boss;
                    if (away.LengthSquared()<.01f) return CheckThunder();
                    stop=boss+10*Vector2.Normalize(away);
                    returnSpot=stop;
                }
            } else returnSpot=null;
            // Keep the return unless it would cut through the active pair.
            // From inside the splash, walk out without getting any closer.
            bool clear=Vector2.DistanceSquared(here,boss)>=BlackHoleThunder.ClearSq;
            if (thunder!=null && Vector2.Dot(here-boss,stop-here)<0 &&
                BlackHoles.Segment(boss,here,stop)<9.8f && thunder.Read(t,here,boss,[]) is Cue escape)
                return escape;

            if (thunder!=null)
                return new(thunder.Second?"THUNDER III · stay clear · hit 2":"THUNDER III · clear Exdeath ×2",
                    stop,Due:due,KeepMoving:!clear,Arrival:1.25f);
            return hero switch {
                EpicHero=>new("RETURN MID · ATTACK CHAOS",stop,Due:due,KeepMoving:!clear,Arrival:1.25f,
                    OnSpot:"HOLD MID · ATTACK CHAOS"),
                FatedHero=>new("RETURN MID · ATTACK EXDEATH",stop,Due:due,KeepMoving:!clear,Arrival:1.25f,
                    OnSpot:"HOLD MID · ATTACK EXDEATH"),
                _=>new("RETURN MID · clear Exdeath",stop,Due:due,KeepMoving:!clear,Arrival:1.25f,
                    OnSpot:"HOLD MID · CHECK HERO")
            };
        }
        // The actual projection can veto HOLD, never move the planned ring.
        internal static bool LaunchAligned(Vector2 here,Vector2 from,Vector2 setup,Vector2 landing,
            float push,float radius,float tolerance) =>
            Vector2.DistanceSquared(here,setup)<=radius*radius &&
            ProjectPush(here,from,push) is Vector2 actual &&
            Vector2.DistanceSquared(actual,landing)<=tolerance*tolerance;
        internal Cue? Read(long t,int slot,int hero,Vector2 here)
        {
            if (!Active(t)) return null;
            bool ranged=slot>=2;
            if (cast<0 && prepare<0) {
                if (origin is not Vector2 from || !Inside(from)) return aeroHit<0?new("CHECK AERO · 15y knockback"):null;
                var inward=Centre-from;
                Vector2 dir=inward.LengthSquared()<1?new(ranged?1:-1,0):Vector2.Normalize(inward);
                var setup=from+dir*Math.Max(2,inward.Length()-3);
                var landing=setup+dir*15;
                if (aeroHit>=0) return Cue.PushPreview(landing,"LANDING");
                bool aligned=LaunchAligned(here,from,setup,landing,15,2.25f,2.5f);
                return new("AERO · knockback",setup,landing,"LANDING",aero+3000,
                    Arrival:2.25f,KeepMoving:!aligned,PreviewAt:aero+3000);
            }
            if (AfterCharges && cast>=0 && resolved<0 && hero is EpicHero or FatedHero) resolved=t;
            if (Returning) return ReturnMid(t,hero,here);
            if (hero!=0 || resolved>=0 || (cast>=0 && t-cast>=3200))
                return hero switch {
                    EpicHero=>new("ATTACK CHAOS"),
                    FatedHero=>new("ATTACK EXDEATH"),
                    _=>new("CHECK HERO · confirm your boss")
                };
            var a=chaos??P3Position(19508);
            var b=exdeath??P3Position(19509);
            var target=ranged?b:a;
            var other=ranged?a:b;
            bool projected=target==null;
            if (first && cast<0 && projected) target=new Vector2(ranged?108:92,100);
            string check=ranged?"CHECK SPLIT · near EXDEATH":"CHECK SPLIT · near CHAOS";
            if (target is not Vector2 p || !Inside(p) || other is Vector2 bad && !Inside(bad))
                return new(check);
            bool locked=(ranged?exdeath:chaos)!=null;
            if (AfterCharges) {
                if (a is not Vector2 c || b is not Vector2 e) return new(check);
                float gap=Vector2.Distance(c,e);
                if (gap<=.75f) return new("CHECK SPLIT · bosses together");
                var split=new Split(ranged,c,e,gap);
                provisional=split.Mark(locked?null:provisional);
                if (provisional==null) return new(check);
                bool inBand=split.Fits(here);
                long due=cast>=0?cast+3000:prepare+ApproachMs;
                string text=split.Close?(ranged?"DECISIVE · EXDEATH SIDE":"DECISIVE · CHAOS SIDE"):
                    (ranged?"DECISIVE · EXDEATH":"DECISIVE · CHAOS");
                return new(text,provisional,Due:due,Clock:inBand?null:"ARRIVE",
                    Arrival:ranged?6:9,KeepMoving:!inBand);
            }
            if (other is Vector2 q && Vector2.DistanceSquared(p,q)<9)
                return new("CHECK SPLIT · bosses together");

            // Until the cast locks, keep the original ring while it still
            // belongs to the assigned boss. Never recenter it on our feet.
            float radius=ranged?3:4.5f;
            bool Fits(Vector2 at)
            {
                float d=Vector2.Distance(at,p);
                return d<=radius && Vector2.DistanceSquared(at,Centre)<=19.5f*19.5f &&
                    (other is not Vector2 rival || d+.75f<Vector2.Distance(at,rival));
            }
            if (locked || provisional is not Vector2 mark || !Fits(mark))
                provisional=NearestInDisc(p,Centre,19);
            bool ready=!projected && other!=null && Fits(here);
            return new(ranged?"DECISIVE · EXDEATH":"DECISIVE · CHAOS",provisional,Due:cast>=0?cast+3000:0,
                Arrival:radius,KeepMoving:!ready);
        }
    }

    // Both Implosions alternate two opposite 90° cones. Plan a short step
    // across one diagonal, using Chaos's locked pose rather than his next turn.
    internal sealed class Implosion
    {
        long start=-1;
        uint attack;
        int wave;
        Vector2? origin,axis,goal,hand;
        Vector2 first,second,lastStart;
        float inset;
        int holeCount,plannedWave=-1;
        bool conflict,planned,paired,plannedExit;
        internal bool FirstPending => wave==0;
        internal bool CanPreviewExit { get; private set; }
        internal Vector2? StackAim { get; private set; }
        internal bool Finished => wave==2;
        internal bool Active(long t) => start>=0 && !Finished && t-start is >=0 and <9300;
        internal void Cast(long t,uint id,Vector2? pos,float? facing)
        {
            if (start<0) { start=t; attack=id; }
            if (attack!=id) conflict=true;
            if (pos is Vector2 p && Inside(p)) {
                if (origin is Vector2 old && Vector2.DistanceSquared(old,p)>1) conflict=true;
                origin??=p;
            }
            if (facing is float angle && float.IsFinite(angle)) {
                var dir=Forward(angle+(id==47870?MathF.PI/2:0));
                if (axis is Vector2 previous && MathF.Abs(Vector2.Dot(previous,dir))<.995f) conflict=true;
                axis??=dir;
            }
        }
        internal void Hit(long t)
        {
            if (!Active(t) || t-start<4300) return;
            // Each wave has two simultaneous helpers, ~5.7 and ~7.7s after
            // cast start. A lost first wave must not invert the second one.
            wave=Math.Max(wave,t-start<6700?1:2);
        }
        static bool Open(Vector2 point,Vector2? danger)
        {
            if (Vector2.DistanceSquared(point,Centre)>19*19) return false;
            if (danger is not Vector2 d) return true;
            var v=point-Centre-10*d;
            var side=new Vector2(-d.Y,d.X)*10;
            return v.LengthSquared()>14*14 && (v-side).LengthSquared()>14*14 && (v+side).LengthSquared()>14*14;
        }
        // Positive on the safe side of BOTH first-wave boundaries, negative
        // on the safe side of the second. The cast axis already includes the
        // quarter-turn for 47870. Keep a real perpendicular buffer at feet.
        static float Margin(Vector2 v,Vector2 line) =>
            (MathF.Abs(v.X*line.Y-v.Y*line.X)-MathF.Abs(Vector2.Dot(v,line)))*.70710678f;

        void Plan(Vector2 from,Vector2 forward,Vector2 here,Vector2? target,Vector2? danger,Hole[] holes,
            float rest,float reach,float limit,float nowReach,bool roleStack)
        {
            // On the real first hit revalidate the preview from actual feet,
            // even when the last search failed and the player hasn't moved.
            bool promote=wave==1 && plannedWave==0 && paired && goal==target && hand==danger && inset==rest;
            var previous=second;
            goal=target; hand=danger; inset=rest; plannedWave=wave;
            planned=paired=plannedExit=false;
            lastStart=here; holeCount=holes.Length;
            float best=float.PositiveInfinity,bestShortfall=float.PositiveInfinity;
            int bestRank=int.MaxValue;
            bool bestClear=false;
            StackAim=null;
            Vector2 normal=default,diagonal=default;
            Vector2? shoulder=null;
            if (roleStack && danger is Vector2 row && target is Vector2 stack) {
                var side=new Vector2(-row.Y,row.X);
                normal=Giant.DpsNormal(row);
                // Cross the healer edge at the safe depth for the center
                // slap. On short exits aim through it, onto the DPS diagonal.
                float trim=Vector2.Dot(Centre-stack,row)-Giant.CenterClearance;
                shoulder=stack+row*trim-side*MathF.Sqrt(rest*rest-trim*trim);
                diagonal=Centre+Giant.CenterClearance*(side-row);
            }
            Vector2 StackEdge(Vector2 p,Vector2 end) {
                var edge=NearestInDisc(p,end,rest);
                if (!roleStack) return edge;
                // Project the near edge into the DPS lane. This moves
                // toward the stack's center, so it stays inside the disc.
                float shortfall=Giant.DpsClearance+.1f-Vector2.Dot(edge-Centre,normal);
                return shortfall>0?edge+shortfall*normal:edge;
            }
            bool settled=wave==0 && Margin(here-from,forward)>=1 && Open(here,danger);
            void Consider(Vector2 a,Vector2 b,bool keep=false) {
                // A reachable crossing is preferable to standing deep in
                // the first safe cone. A future exit is a preference, not a veto.
                bool stay=settled && Vector2.DistanceSquared(here,b)<=6*6 && BlackHoles.Clear(holes,here,b);
                if (stay || wave!=0) a=here;
                if (!Open(b,danger) || wave==0 && !Open(a,danger)) return;
                if (!keep && target is Vector2 end) {
                    var shared=StackEdge(a,end);
                    if (Margin(shared-from,forward)<=-1.2f && Open(shared,danger) &&
                        Vector2.DistanceSquared(a,shared)<=6*6 && BlackHoles.Clear(holes,a,shared)) b=shared;
                }
                float approach=Vector2.Distance(here,a),cross=Vector2.Distance(a,b);
                float current=wave==0?approach:cross;
                var edge=target is Vector2 dest?StackEdge(b,dest):b;
                float depth=Giant.DpsClearance-Vector2.Dot(b-Centre,normal);
                Rate(edge,false);
                if (shoulder is Vector2 aim && depth>0 && aim!=edge &&
                    Vector2.DistanceSquared(b,aim)<=reach*reach &&
                    BlackHoles.Segment(Centre,b,aim)>=Giant.CenterClearance) Rate(aim,true);

                void Rate(Vector2 exit,bool angled) {
                    float last=Vector2.Distance(b,exit);
                    bool connects=target!=null && BlackHoles.Clear(holes,b,exit);
                    // Never sacrifice this dodge for the exit. Prefer walking
                    // over Sprint and keep the dodge if neither can reach.
                    int rank=!connects?3:last<=reach?0:last<=limit?1:2;
                    if (current>nowReach) rank+=4;
                    if (rank>bestRank) return;
                    bool clear=roleStack && rank==0 && (angled ||
                        BlackHoles.Segment(Centre,b,exit)>=Giant.CenterClearance);
                    // On a clear walk, buy time to get past the healer edge,
                    // not just to touch the nearest point on the stack disc.
                    // Allow 400ms beyond the usual 300ms reaction if possible.
                    float needed=last;
                    if (clear) needed=depth<=0?0:last*depth/Vector2.Dot(exit-b,normal);
                    float shortfall=roleStack && rank is 0 or 2 ? Math.Max(0,needed+400*WalkSpeed-reach) : 0;
                    if (rank==bestRank && (clear!=bestClear?!clear:shortfall>bestShortfall)) return;
                    float cost=approach+cross+last;
                    if (stay) cost-=1;
                    if (b==exit) cost-=1;
                    if (rank==bestRank && clear==bestClear && shortfall==bestShortfall && cost>=best ||
                        !BlackHoles.Clear(holes,here,a) || !BlackHoles.Clear(holes,a,b)) return;
                    first=a; second=b; best=cost; bestRank=rank; bestShortfall=shortfall; bestClear=clear;
                    planned=paired=true;
                    plannedExit=rank<=1;
                    StackAim=roleStack?exit:null;
                }
            }
            if (promote && Margin(previous-from,forward)<=-1) Consider(here,previous,true);
            if (!plannedExit) for (int i=0;i<4;i++) {
                var along=Rotate(forward,(2*i+1)*MathF.PI/4);
                var across=new Vector2(-along.Y,along.X)*(i%2==0?1.2f:-1.2f);
                void Pair(Vector2 seam) {
                    var entry=seam+across;
                    Consider(entry,seam-across);
                    // Tight final walk: stage nearer the seam, still beyond
                    // the same 1y perpendicular clearance required for HOLD.
                    if (roleStack && bestShortfall>0) Consider(entry,seam-across*.875f);
                }
                // Project both ends onto the same boundary. Include the exact
                // projections; clip around hands, holes and the arena edge.
                float entry=Math.Max(2,Vector2.Dot(here-from,along));
                float exit=Math.Max(2,Vector2.Dot((target??here)-from,along));
                var near=from+entry*along;
                var far=from+exit*along;
                Pair(near);
                Pair(far);
                for (float r=2;r<39;r+=.5f) {
                    var edge=from+along*r;
                    if (!Inside(edge)) break;
                    Pair(edge);
                }
            }
            if (bestRank<4) {
                // Keep one checked exit for the preview, the second-cone
                // HOLD and the released walk. Never stretch a tight exit.
                if (bestClear && bestShortfall==0 && Vector2.Dot(second-Centre,normal)<Giant.DpsClearance &&
                    Vector2.DistanceSquared(second,diagonal)<=reach*reach &&
                    BlackHoles.Segment(Centre,second,diagonal)>=Giant.CenterClearance &&
                    BlackHoles.Clear(holes,second,diagonal)) StackAim=diagonal;
                return;
            }

            // A blocked crossing cannot cancel a reachable current dodge.
            // Do not preview an unverified next spot or ignore an active hand.
            float nearest=float.PositiveInfinity;
            void Single(Vector2 p) {
                float d=Vector2.DistanceSquared(here,p);
                if (d>=nearest || d>nowReach*nowReach || !Open(p,danger) ||
                    Margin(p-from,forward)*(wave==0?1:-1)<1 || !BlackHoles.Clear(holes,here,p)) return;
                if (wave==0) first=p; else second=p;
                nearest=d;
                planned=true;
                paired=plannedExit=false;
            }
            Single(here);
            if (nearest==0) return;
            var safeAxis=wave==0?new Vector2(-forward.Y,forward.X):forward;
            for (int sign=-1;sign<=1;sign+=2) {
                var centreLine=sign*safeAxis;
                for (int side=-1;side<=1;side++) {
                    var ray=Rotate(centreLine,side*MathF.PI/4);
                    var origin=from+1.7f*centreLine;
                    Single(origin+Math.Max(0,Vector2.Dot(here-origin,ray))*ray);
                    for (float r=0;r<38;r++) {
                        var p=origin+r*ray;
                        if (!Inside(p)) break;
                        Single(p);
                    }
                }
            }
        }

        // Cross the boundary nearest this lane, not a guessed arena diagonal.
        // The two sides of that seam must be safe for opposite pairs of cones.
        internal bool Crossing(Vector2 lane,out Vector2 entry,out Vector2 exit)
        {
            entry=exit=default;
            if (conflict || origin is not Vector2 from || axis is not Vector2 line) return false;
            var v=lane-from;
            var diagonal=Rotate(line,MathF.PI/4);
            var other=new Vector2(-diagonal.Y,diagonal.X);
            if (MathF.Abs(Vector2.Dot(v,other))>MathF.Abs(Vector2.Dot(v,diagonal))) diagonal=other;
            var edge=from+Vector2.Dot(v,diagonal)*diagonal;
            var step=new Vector2(-diagonal.Y,diagonal.X)*2;
            entry=edge+step;
            exit=edge-step;
            if (Margin(entry-from,line)<0) (entry,exit)=(exit,entry);
            return Margin(entry-from,line)>=1.9f && Margin(exit-from,line)<=-1.9f &&
                Open(entry,null) && Open(exit,null);
        }

        internal Cue Read(long t,Vector2? target,Vector2 here,Vector2? avoidHand,Hole[] holes,float stackInset,
            long handDue=0,Vector2? crystalEntry=null,bool roleStack=false,bool canSprint=false)
        {
            if (!Active(t) || conflict || origin is not Vector2 from || axis is not Vector2 line || !Inside(here))
                return new("CHECK IMPLOSION · need Chaos facing");
            if (target is Vector2 outside && !Inside(outside)) target=null;
            long due=start+(wave==0?5700:7700);
            float nowReach=Math.Max(0,due-t-300)*WalkSpeed;
            float reach=handDue==0?float.PositiveInfinity:Math.Max(0,handDue-300-Math.Max(t,start+7700))*WalkSpeed;
            float limit=canSprint?reach*1.3f:reach;
            bool CanExit(Vector2 p,Vector2 exit,float budget) =>
                Vector2.DistanceSquared(p,exit)<=budget*budget && BlackHoles.Clear(holes,p,exit);
            if (crystalEntry is Vector2 entry && target is Vector2 crystal) {
                first=entry;
                second=crystal;
                planned=paired=true;
                plannedWave=-1;
                plannedExit=false;
            } else {
                bool refresh=plannedWave!=wave || goal!=target || hand!=avoidHand || inset!=stackInset ||
                    (!plannedExit && holeCount!=holes.Length);
                // Replan on a blocked path, not a change in Sprint status.
                // Recheck the exit budget below without moving the current dodge.
                if (!refresh) refresh=planned
                    ? !BlackHoles.Clear(holes,here,wave==0?first:second) ||
                      wave==0 && paired && !BlackHoles.Clear(holes,first,second) ||
                      plannedExit && target is Vector2 dest && !CanExit(second,
                          StackAim??NearestInDisc(second,dest,stackInset),avoidHand==null?limit:float.PositiveInfinity)
                    : Vector2.DistanceSquared(lastStart,here)>.25f;
                if (refresh) Plan(from,line,here,target,avoidHand,holes,stackInset,reach,limit,nowReach,roleStack);
            }
            if (!planned || t>due+(wave==0?700:800))
                return new("CHECK IMPLOSION · confirm cleaves");
            bool sides=(attack==47869)==(wave==0);
            string text=wave==0?(sides?"IMPLOSION 1 · SIDES":"IMPLOSION 1 · FRONT / BACK"):
                (sides?"IMPLOSION 2 · SIDES":"IMPLOSION 2 · FRONT / BACK");
            var aim=wave==0?first:second;
            var exit=StackAim??(target is Vector2 end?NearestInDisc(second,end,stackInset):second);
            float remaining=Vector2.DistanceSquared(second,exit);
            bool reachable=plannedExit && remaining<=limit*limit;
            CanPreviewExit=wave==1 && reachable;
            bool sprint=avoidHand!=null && reachable && remaining>reach*reach;
            // Don't borrow Sprint to accept drift on a normal walking route.
            bool safe=(crystalEntry==null || Vector2.DistanceSquared(here,aim)<=.65f*.65f) &&
                Open(here,avoidHand) && Margin(here-from,line)*(wave==0?1:-1)>=1 &&
                (wave==0 ? !paired || Vector2.DistanceSquared(here,second)<=6.25f*6.25f && BlackHoles.Clear(holes,here,second) :
                    !reachable || CanExit(here,exit,sprint?limit:reach));
            return new Cue(text,aim,wave==0 && paired?second:null,wave==0 && paired?"AFTER FIRST HIT":"",due,
                KeepMoving:!safe,Arrival:crystalEntry==null?.25f:.65f,PreviewAt:due,Rapid:wave!=0) { Sprint=sprint };
        }
    }

    // Tank LB3 route: only ranged bait both crystals. R2 stays on the
    // windward side of each pair, R1 on the empty quadrant's side.
    internal sealed class Elements(long start)
    {
        readonly Implosion implosion=new();
        BlackHoleThunder? proximity;
        Vector2? wind,fire,water,thunder,bend,preview;
        (Vector2 Entry,Vector2 Bait)? inner;
        string lastSpot="",outLabel="",swapLabel="";
        (string Step,string Label)? warning;
        long circle=-1,busterHit=-1;
        bool applied,circleDone,second,busterDone,cleaves,longBurst;
        bool? observedFirst;
        internal bool Finished { get; private set; }
        internal bool Active(long t) => !Finished && t-start is >=0 and <56000;

        // One DPS and one support per element. Remember each timer once:
        // after the swap even a long timer has less than 20s remaining.
        readonly HashSet<(uint Id,bool Entropy)> timers=[];
        uint fireDps,fluidDps;
        int sampled,order,personal;
        long shortDue,longDue;
        bool conflict;
        bool? ShortFire => observedFirst ?? (order switch { 1=>true,2=>false,_=>(bool?)null });
        internal string Trace => $"BoA shortFire={ShortFire} timers={sampled}/{order} fireDps={fireDps} fluidDps={fluidDps} conflict={conflict} second={second} cleaves={cleaves}/{implosion.Finished} done={Finished}";

        void Sample(long t,IPlayerCharacter member,bool self=false)
        {
            foreach (var s in member.StatusList) {
                if (s.StatusId is not (1600 or 1601)) continue;
                bool entropy=s.StatusId==1600;
                int i=(member.GetRole()==CombatRole.DPS?0:2)+(entropy?0:1);
                uint id=member.EntityId;
                // Only melee fire needs to know who holds Entropy. A
                // disputed remote identity cannot override a personal status.
                if (self) personal|=entropy?1:2;
                if (i<2) {
                    ref uint holder=ref (entropy?ref fireDps:ref fluidDps);
                    if ((entropy?fluidDps:fireDps)==id) fireDps=uint.MaxValue;
                    holder=holder==0 || holder==id?id:uint.MaxValue;
                }
                if (!(s.RemainingTime>0)) continue;
                // Cast +5s applies ~20/45s. Classify by expiry on the
                // encounter clock, including when sampling starts late.
                float expiry=t-start+1000*s.RemainingTime;
                if (expiry is not (>=16000 and <=32000 or >=40000 and <=55000)) continue;
                if (!timers.Add((id,entropy))) continue;
                order|=entropy==(expiry<=32000)?1:2;
                if ((sampled&(1<<i))!=0) continue;
                if (expiry<=32000) shortDue=start+(long)Math.Round(expiry);
                else longDue=start+(long)Math.Round(expiry);
                sampled|=1<<i;
            }
        }

        internal void Cast(long t,uint id,Vector2? pos,float? facing)
        {
            if (!Active(t)) return;
            switch (id) {
                case 47890:
                    if (circle<0) circle=t;
                    thunder??=pos;
                    break;
                case 47881:
                    circleDone=second=true;
                    thunder=pos??thunder;
                    (proximity??=new()).Cast(t,pos);
                    break;
                case 47869: case 47870:
                    cleaves=second=true;
                    implosion.Cast(t,id,pos,facing);
                    break;
            }
        }

        internal void Hit(long t,uint id,uint source,Vector2? pos)
        {
            if (!Active(t)) return;
            switch (id) {
                case 47858: applied=true; break;
                case 47890: circleDone=true; thunder=pos??thunder; break;
                case 47884:
                    circleDone=second=true;
                    proximity?.Hit(t);
                    if (busterHit<0) busterHit=t;
                    else if (t-busterHit>1500) busterDone=true;
                    break;
                case 47871:
                    cleaves=second=true;
                    implosion.Hit(t);
                    break;
                case 47859: case 47862: case 47860: case 47861:
                    // Expiry precedes the actual crystal by ~1s. Neither
                    // double targets nor repeated packets count as wave 2.
                    bool flames=id is 47859 or 47860, crystal=id is 47860 or 47861;
                    if (t-start<35000 && !cleaves) {
                        if (second) break;
                        if (observedFirst!=null && observedFirst!=flames) conflict=true;
                        observedFirst=flames;
                        second=crystal;
                    } else if (ShortFire!=flames) {
                        observedFirst=!flames;
                        longBurst=second=true;
                        Finished=crystal;
                    }
                    break;
            }
        }

        static Vector2? Axis(uint id)
        {
            if (P3Position(id) is not Vector2 p) return null;
            var v=p-Centre;
            if (v.LengthSquared()<36 || MathF.Abs(MathF.Abs(v.X)-MathF.Abs(v.Y))>2) return null;
            return Vector2.Normalize(v);
        }

        // The straight chord between opposite crystals goes right over
        // Exdeath. Leave via the empty quadrant until the rest clears him.
        static bool Clear(Vector2 from,Vector2 to,Vector2 boss,float radius=8)
        {
            if (!Inside(from)) return false;
            var step=to-from;
            float along=Vector2.Dot(boss-from,step);
            // A late start can require leaving the exclusion radius. Never
            // treat a short step that still ends inside it as a safe exit.
            if (along<=0) return Vector2.DistanceSquared(to,boss)>=radius*radius;
            var closest=from+step*Math.Min(1,along/step.LengthSquared());
            return Vector2.DistanceSquared(closest,boss)>=radius*radius;
        }

        // Keep BOTH legs clear. Work in the empty quadrant even for R2,
        // whose short and long spots are on the opposite side of Exdeath.
        static Vector2? Turn(Vector2 here,Vector2 goal,Vector2 boss,Vector2 wind)
        {
            var offset=boss-Centre;
            float along=Vector2.Dot(offset,wind);
            float room=19*19-offset.LengthSquared()+along*along;
            if (room<=0) return null;
            float hi=along+MathF.Sqrt(room),lo=8;
            bool Pass(float r) {
                var via=boss-r*wind;
                return Clear(here,via,boss,8.4f) && Clear(via,goal,boss,8.4f);
            }
            if (hi<=lo || !Pass(hi)) return null;
            for (int i=0;i<8;i++) {
                float mid=(lo+hi)*.5f;
                if (Pass(mid)) hi=mid;
                else lo=mid;
            }
            return boss-hi*wind;
        }

        // Don't run all the way to the outer bait and then double back for
        // Implosion. This staging point still permits a wide buster crossing.
        static Vector2 RangedSpot(int sign,Vector2 element,Vector2 w,bool staging) =>
            staging && sign==1 ? Centre+12*element+w : Centre+17*element+sign*6.5f*w;

        // Long Water only: the wind group stacks. The shared dodge must
        // clear both the Fluid donut and the other ranged player's bait.
        (Vector2 Entry,Vector2 Bait)? InnerPair(Vector2 element,Vector2 w)
        {
            var along=Vector2.Normalize(element-w);
            var across=Vector2.Normalize(element+w);
            var other=RangedSpot(-1,element,w,false);
            var windEdge=Centre+14*w;
            var crystal=Centre+14*element;
            for (int i=1;i<=3;i++) {
                var anchor=Centre+i*along+7*across;
                if (!implosion.Crossing(anchor,out var before,out var after)) return null;
                if (Vector2.Dot(after-Centre,w)<1 || Vector2.Dot(after-Centre,element)<3 ||
                    Vector2.DistanceSquared(after,crystal)>11*11 ||
                    Vector2.DistanceSquared(after,other)<13*13 ||
                    Vector2.DistanceSquared(after,windEdge)<11.5f*11.5f) continue;
                return (before,after);
            }
            return null;
        }

        readonly record struct Lane(Vector2 Spot,Vector2 Axis,Vector2 Side,int Sign,bool Flames,
            Vector2? Hazard,float Clearance,bool Inner=false)
        {
            internal float Radius => Inner?.65f:Sign==0?(Flames?.4f:.65f):Flames?1.25f:1.5f;
            internal bool Fits(Vector2 at,float inset=0)
            {
                var v=at-Centre;
                float room=Radius-inset;
                if (room<0 || !(Vector2.DistanceSquared(at,Spot)<=room*room &&
                    v.LengthSquared()<=(19.5f-inset)*(19.5f-inset)) ||
                    (Hazard is Vector2 h && Vector2.DistanceSquared(at,h)<(Clearance+inset)*(Clearance+inset))) return false;
                // The compact Wind discs already include both players' drift.
                // Outer ranged still need 11y between their nearest edges.
                return Inner || Sign==0 || Vector2.Dot(v,Axis)>=15+inset &&
                    Sign*Vector2.Dot(v-17*Axis,Side)>=5.5f+inset;
            }
        }

        internal Cue? Read(long t,int slot,IPlayerCharacter me,IEnumerable<IPlayerCharacter> party)
        {
            if (!Active(t)) return null;
            if (!applied && t-start<5000) return null;
            if (!conflict && sampled!=15) {
                Sample(t,me,true);
                foreach (var p in party)
                    if (p.EntityId!=me.EntityId) Sample(t,p);
            }
            wind??=Axis(0x1EC03C);
            fire??=Axis(0x1EC03A);
            water??=Axis(0x1EC03B);
            if (!conflict && !second && t-start<5600 && (order==0 || wind==null || (ShortFire==true?fire:water)==null))
                return null;
            if (!conflict && order==0 && t-start<6000) return new("WAIT · crystal assignments");

            // A missing long bait doesn't erase a real Thunder or Implosion
            // cast. Use its own geometry until the assignment is known.
            var here=Xz(me.Position);
            bool dodging=!longBurst && implosion.Active(t);
            bool busters=second && !busterDone && !cleaves && !longBurst;
            Cue? Out() => busters?proximity?.Read(t,here,P3Position(19509),[]):null;
            Cue Check(string text) => dodging?implosion.Read(t,null,here,null,[],0):Out()??new Cue(text);
            if (conflict || ShortFire is not bool firstFire)
                return Check("CHECK ELEMENTS · need short fire/water");
            if ((!second && t-start>29000) || t-start>53500)
                return Check("CHECK ELEMENTS · missing crystal hit");
            bool flames=firstFire!=second, ranged=slot>=2;
            if (wind is not Vector2 w || (flames?fire:water) is not Vector2 active ||
                MathF.Abs(Vector2.Dot(w,active))>.15f ||
                (fire.HasValue && water.HasValue && Vector2.Dot(fire.Value,water.Value)>-.96f))
                return Check("CHECK CRYSTALS · need wind and active element");

            // 13y between ranged clears both a 5y spread and the 4–10y
            // donut, including when a ranged player carries Dynamic Fluid.
            var right=new Vector2(w.Y,-w.X);
            bool entropy=flames && personal==1;
            int sign=ranged?(slot==3?1:-1):0;
            bool staging=slot==3 && second && !cleaves && !longBurst;
            Vector2 goal;
            string text;
            if (ranged) {
                // An inner Inferno can clip the melee spreading off Wind.
                // Plan the cleaves against the outer bait, not a shared stop.
                if (slot==3 && dodging && !flames) inner??=InnerPair(active,w);
                goal=inner?.Bait??RangedSpot(sign,active,w,staging);
                text=staging?(flames?"STAGE · LONG FIRE":"STAGE · LONG WATER"):
                    second?(flames?"LONG FIRE":"LONG WATER"):(flames?"SHORT FIRE":"SHORT WATER");
            } else if (entropy) {
                // Leave room for stackers arriving from the right, without
                // closing the 10y donut gap to the windward ranged bait.
                goal=Centre+17*w+7.5f*right;
                text="FIRE · SPREAD RIGHT facing in";
            } else {
                if (flames && personal!=2 && (personal==3 || fireDps is 0 or uint.MaxValue))
                    return Check("CHECK FIRE · Entropy right, others stack at wind");
                // Water: inside Fluid's 4y hole for both inner and outer
                // supports. Fire: inset and bias right away from support
                // Entropy, leaving >6y between the two melee HOLD discs.
                goal=flames?Centre+16.25f*w+.65f*right:Centre+16.5f*w;
                text=flames?"WIND · STACK clear of fire":"WATER · STACK at wind";
            }
            if (!Inside(goal)) return Check("CHECK CRYSTALS · stay inside wall");
            if (text!=lastSpot) {
                lastSpot=text;
                outLabel=swapLabel="";
            }
            long due=second?longDue:shortDue;
            Vector2? hazard=null;
            float clearance=0;
            // The initial crystal assignment does not need Exdeath. Once
            // Thunder is live, missing geometry can only support a marker.
            if (!circleDone && (circle>=0 || t-start>=17000) && (!second || (circle>=0 && t-circle<7300))) {
                if ((thunder??P3Position(19509)) is not Vector2 origin || !Inside(origin) || (second && circle>=0))
                    return Cue.Unverified("THUNDER III · stay OUT from Exdeath",goal,due,markerOnly:true);
                hazard=origin;
                clearance=15.5f;
                if (Vector2.DistanceSquared(goal,origin)<15.5f*15.5f) {
                    // A wall-side substitute would leave the fixed Wind lane.
                    if (!ranged) return new("CHECK THUNDER III · move OUT from Exdeath");
                    goal=Centre+19*Vector2.Normalize(goal-Centre);
                    if (Vector2.DistanceSquared(goal,origin)<15.5f*15.5f)
                        return new("CHECK THUNDER III · move OUT from Exdeath");
                }
                if (circle>=0) {
                    if (outLabel.Length==0) outLabel="OUT · "+text;
                    text=outLabel;
                }
            }
            if (busters) {
                if ((P3Position(19509)??thunder) is not Vector2 boss || !Inside(boss))
                    return Cue.Unverified(ranged?"SWAP WIDE · check Exdeath":"CHECK WIND STACK · need Exdeath",goal,due,markerOnly:true);
                hazard=boss;
                clearance=8;
            }
            var lane=new Lane(goal,active,w,sign,flames,hazard,clearance,staging || inner!=null);
            if (!lane.Fits(goal))
                return Check(busters?"CHECK SWAP · stay away from Exdeath":"CHECK CRYSTALS · stay inside wall");
            if (!longBurst && !implosion.Finished) {
                if (dodging) {
                    // Prefer a crossing that also reaches the long bait.
                    float inset=inner!=null?0:lane.Fits(goal,.8f)?.8f:lane.Fits(goal,.35f)?.35f:0;
                    var dodge=implosion.Read(t,goal,here,null,[],inset,crystalEntry:inner?.Entry);
                    if (inner is { } pair && dodge.Later==pair.Bait)
                        return dodge with { After="AFTER FIRST HIT · WATER" };
                    if (dodge.To==null || dodge.Later!=null || inner!=null || !implosion.CanPreviewExit) return dodge;
                    return dodge with { Later=goal,After=slot==3 && flames?"AFTER SECOND HIT · LONG FIRE":"AFTER SECOND HIT" };
                }
                if (cleaves || t-start>=43000) return new("CHECK IMPLOSION · dodge both cleaves");
            }
            bool ready=lane.Fits(here);
            if (!ready) {
                Cue Warn(string step) {
                    if (busters && hazard is Vector2 boss &&
                        Vector2.DistanceSquared(here,boss)<BlackHoleThunder.ClearSq && Out() is { To:not null } escape)
                        return escape;
                    if (warning is not { } old || old.Step!=step)
                        warning=(step,step+" · CHECK EXDEATH");
                    return Cue.Unverified(warning.Value.Label,goal,due,markerOnly:true);
                }
                if (!busters && hazard is Vector2 origin) {
                    // Thunder III lands ~24.2s into Bowels. Use the actual
                    // seven-second cast once seen; expiry never clears it.
                    long impact=circle>=0?circle+7000:start+24000;
                    if (due>0) impact=Math.Min(impact,due);
                    if (!Inside(here)) return Warn(text);
                    if (!Clear(here,goal,origin,clearance) &&
                        BlackHoles.Segment(origin,NearestInDisc(goal,here,WalkReach(t,impact)),goal)<clearance)
                        return Warn(text);
                } else if (hazard is Vector2 exdeath && !Clear(here,goal,exdeath,clearance)) {
                    if (!ranged) return Warn(text);
                    if (swapLabel.Length==0) swapLabel="SWAP WIDE · "+text;
                    if (bend is not Vector2 b || !Clear(here,b,exdeath) || !Clear(b,goal,exdeath)) {
                        bend=Turn(here,goal,exdeath,w);
                        if (bend is not Vector2 turn) return Warn(swapLabel);
                        b=turn;
                    }
                    return new Cue(swapLabel,goal,Due:due).Via(b);
                }
            }
            // Show the swap while the short bait is still locked. Never infer
            // a missing crystal or substitute expiry for its actual hit.
            if (!second && ranged && shortDue>0 && (flames?water:fire) is Vector2 next &&
                MathF.Abs(Vector2.Dot(w,next))<=.15f && (hazard??thunder??P3Position(19509)) is Vector2 ex && Inside(ex)) {
                var other=new Lane(RangedSpot(sign,next,w,true),next,w,sign,!flames,ex,8,slot==3);
                if (preview is not Vector2 saved || !other.Fits(saved)) {
                    var after=other.Spot;
                    preview=other.Fits(after) && (Clear(goal,after,ex) || Turn(goal,after,ex,w)!=null)?after:null;
                }
            } else preview=null;
            return new(text,goal,preview,slot==3?"STAGE AFTER CRYSTAL":"AFTER CRYSTAL",due,KeepMoving:!ready,
                Arrival:lane.Radius,PreviewAt:preview!=null?shortDue+1000:0);
        }
    }

    internal readonly record struct Hole(uint Id, Vector2 Pos, uint Holder, Vector2 HolderPos);
    internal sealed class Dashes(long start)
    {
        const float Eighth=MathF.PI/4;
        const int CastGap=400;
        // Even two opposite edges of the agreed stack fit inside a 6y Cyclone.
        const float StackRadius=2;
        readonly (uint Source,long At,int Octant)[] previews=new (uint,long,int)[8];
        readonly HashSet<uint> charges=[];
        internal bool AllCharges => charges.Count==8;
        long setup=-1,vacuum=-1,push=-1;
        int samples,first=-1,step,number;
        bool smashLocked,badPattern,landed,spread,done;
        Vector2? vacuumOrigin,stack,landing,longLanding,windAxis;
        Vector2 lane,launchFeet;
        Cue? limit;
        Cue check=new("CHECK LIMIT CUT · need number");
        string stackText="AFTER PUSH · STACK AS 8";
        internal bool Active(long t) => !done && t>=start && (setup<0?t-start<(smashLocked?14000:12000):t-setup<27000);
        internal string Trace => $"setup={setup} smash={smashLocked} vacuum={vacuum} push={push} spread={spread} first={first} step={step} bad={badPattern} LC={number} charges={charges.Count}";

        // Stack 5y in from Exdeath, with the 10y push through mid. Freeze
        // both points: the boss can move again before the Cyclones snapshot.
        void Vacuum(Vector2? pos)
        {
            if (pos is not Vector2 boss || !Inside(boss) || Vector2.DistanceSquared(boss,Centre)<25) return;
            vacuumOrigin=boss;
            var outward=Vector2.Normalize(boss-Centre);
            stack=boss-5*outward;
            landing=stack-10*outward;
        }

        internal void Cast(long t,uint id,Vector2? pos,float? facing)
        {
            if (!Active(t)) return;
            if (id==47881) { done=true; return; }
            if (id is not (47872 or 47891) || push>=0) return;
            Anchor(t);
            if (id==47872) { smashLocked=true; return; }
            // Only Vacuum starts its own snapshot clock. A repeated cast
            // hook may fill in the origin, never rebase the time or position.
            if (vacuum<0) vacuum=t;
            if (stack==null) Vacuum(pos);
        }

        internal void Hit(long t,uint id,uint source,Vector2? pos,Vector2? feet=null)
        {
            if (!Active(t)) return;
            if (id==47843) {
                // Keep the evidence even if the cast was missed. Do not
                // assume that the first visible clone was the first one.
                if (!smashLocked && setup<0) start=t;
                smashLocked=true;
                Preview(t,source,pos);
                return;
            }
            if (id is 47872 or 47891) {
                smashLocked=true;
                Anchor(t-(id==47872?5000:8000));
            }
            // The stack hit or the following link can still date buffered
            // clones if neither boss cast nor its impact made it through.
            if (setup<0 && samples>0 && id is 47864 or 49892 or 49893)
                Anchor(t-(id==47864?11900:13200));
            if (setup<0) return;
            switch (id) {
                case 47891 when push<0:
                    if (stack==null) Vacuum(pos??P3Position(19509));
                    launchFeet=feet??launchFeet;
                    push=t;
                    break;
                // Early Cyclones can come from the preceding crystal baits.
                // Aetherlink is also positive evidence the stack has resolved.
                case 47864 when push>=0 ? t-push>=2500 : t-setup>=10500:
                case 49892:
                case 49893:
                    spread=true;
                    break;
                case 47844:
                    spread=true;
                    if (limit is Cue cut && t<cut.Due) limit=cut with { Due=t };
                    if (source!=0 && charges.Add(source) && AllCharges) done=true;
                    break;
            }
        }

        void Anchor(long at)
        {
            if (setup>=0 || at<0) return;
            setup=at;
            if (samples>=2) SolveRotation();
        }

        void Preview(long t,uint source,Vector2? pos)
        {
            // A helper can still be at mid on the action frame. Missing
            // geometry is not evidence against the other outer appearances.
            if (badPattern || source==0 || pos is not Vector2 p ||
                Vector2.DistanceSquared(p,Centre) is not (>=16*16 and <=23*23)) return;
            float angle=MathF.Atan2(p.X-Centre.X,Centre.Y-p.Y)/Eighth;
            int octant=(int)MathF.Round(angle);
            if (Math.Abs(angle-octant)>.15f) return;
            octant&=7;
            for (int i=0;i<samples;i++) {
                if (previews[i].Source!=source) continue;
                if (previews[i].Octant!=octant) badPattern=true;
                return;
            }
            if (samples==previews.Length) { badPattern=true; return; }
            previews[samples++]=(source,t,octant);
            if (setup>=0 && samples>=2) SolveRotation();
        }

        void SolveRotation()
        {
            // Each indexed octant implies one starting point per direction.
            // Opposite clones agree with both rotations. Wait for a third;
            // contradictory evidence must withdraw even a previously shown lane.
            int cw=-1,ccw=-1,seen=0;
            for (int i=0;i<samples;i++) {
                var sample=previews[i];
                long age=sample.At-setup;
                if (age is <0 or >=16000 || age%2000 is <200 or >1700) continue;
                int k=(int)(age/2000);
                if ((seen&(1<<k))!=0) { badPattern=true; return; }
                int a=(sample.Octant-k)&7,b=(sample.Octant+k)&7;
                if (seen==0) { cw=a; ccw=b; }
                else {
                    if (cw!=a) cw=-1;
                    if (ccw!=b) ccw=-1;
                }
                seen|=1<<k;
            }
            if (seen==0) return;
            if (cw<0 && ccw<0) { badPattern=true; return; }
            if (step!=0 || cw>=0 && ccw>=0) return;
            first=cw>=0?cw:ccw;
            step=cw>=0?1:-1;
            if (number==0) check=new($"CHECK LC NUMBER · {Order}");
            else if (number>0) AssignLane();
        }

        string Order => $"{(step>0?"CCW":"CW")} from {Compass[(first+4)&7]}";

        internal static uint Vfx(string path)
        {
            const string shortName="vfx/lockon/eff/m0361trg_",longName="vfx/lockon/eff/sph_lockon2_num0";
            const StringComparison cmp=StringComparison.OrdinalIgnoreCase;
            char digit;
            if (path.StartsWith(shortName,cmp) && path.AsSpan(shortName.Length) is
                ['a' or 'b' or 'A' or 'B',var n,.. var end] && end.Equals("t.avfx",cmp)) digit=n;
            else if (path.StartsWith(longName,cmp) && path.AsSpan(longName.Length) is
                [var m,'_','s' or 'S','8','p' or 't' or 'P' or 'T',.. var suffix] && suffix.Equals(".avfx",cmp)) digit=m;
            else return 0;
            return digit switch { >= '1' and <= '4'=>(uint)(336+digit-'1'), >= '5' and <= '8'=>(uint)(437+digit-'5'), _=>0 };
        }

        internal void Icon(long t,uint icon)
        {
            if (!Active(t) || (setup<0 ? samples==0 : t-setup is <8000 or >16500)) return;
            int n=icon switch {>=336 and <=339=>(int)icon-335,>=437 and <=440=>(int)icon-432,_=>0};
            if (n==0 || number==n) return;
            number=number==0?n:-1;
            stackText=number>0?$"STACK AS 8 · then LC {number}":"STACK AS 8 · CHECK LC NUMBER";
            if (number<0) { check=new("CHECK LC NUMBER"); return; }
            check=new($"LC {number} · CHECK FIRST DASH + ROTATION");
            if (!badPattern && step!=0) AssignLane();
        }

        void AssignLane()
        {
            // Opposite clone 1 is relative north. Walk against the previews,
            // starting half a sector over, not directly on a clone's line.
            int north=(first+4)&7;
            // From the Cyclones group the inside of the numbered lane is
            // always nearer. Leave room for stopping error on both axes.
            lane=Rotate(new(0,-1),(north-step*(number-.5f))*Eighth);
            var spot=Centre+18.45f*lane;
            // Live charge 1 hits at +22.85–23.00s; the drill locks its
            // facing at +22.725s from Vacuum (+22.633s from Smash).
            // The timer is for arrival only. Release on eight real hits.
            limit=new($"LC {number} · HOLD for all 8",spot,Due:setup+22600,Clock:"ARRIVE");
        }

        static int Winds(IPlayerCharacter me)
        {
            int winds=0;
            foreach (var s in me.StatusList) {
                if (s.StatusId==1602) winds|=1;
                if (s.StatusId==1603) winds|=2;
            }
            return winds;
        }

        static Vector2? WindLook(Vector2 here,Vector2 boss,bool head)
        {
            var toward=boss-here;
            return Inside(here) && toward.LengthSquared()>=.25f ? Vector2.Normalize(head?-toward:toward) : null;
        }

        internal Cue? Read(long t,int slot,IPlayerCharacter me,int baitSlot,bool showFacing=true,long raisedAt=-1)
        {
            if (!Active(t)) return null;
            var here=Xz(me.Position);
            if (setup<0 && smashLocked) return new("CHECK VACUUM · stack inside Exdeath");
            // AnoMech starts Vacuum 92ms before Chaos picks the farthest
            // player. Keep only the bait out through the normal cast gap;
            // a lost Smash hook must not cost the return to Exdeath.
            if (setup<0 || (slot==baitSlot && !smashLocked && t-setup<CastGap)) {
                if (windAxis is not Vector2 axis) {
                    if (P3Position(0x1EC03C) is not Vector2 wind || Vector2.DistanceSquared(wind,Centre) is not (>=25 and <=441))
                        return new("CHECK UMBRA · need wind crystal");
                    windAxis=axis=Vector2.Normalize(wind-Centre);
                }
                bool bait=slot==baitSlot;
                var party=Centre+5.5f*axis;
                var spot=bait?Centre-17*axis:party;
                float along=Vector2.Dot(here-Centre,axis);
                bool ready=Vector2.DistanceSquared(here,spot)<=1.5f*1.5f && (bait?along<=-16.5f:along>=5);
                return bait
                    ? new("BAIT UMBRA",spot,party,"ON UMBRA CAST",Arrival:1.5f,KeepMoving:!ready)
                    : new("UMBRA · STACK WIND SIDE",spot,Arrival:1.5f,KeepMoving:!ready);
            }
            if (spread) {
                if (number<=0) return badPattern?new("CHECK LIMIT CUT · need number and rotation"):check;
                if (badPattern || limit is not Cue cut) return check;
                // Only actual feet in the numbered sector end the walk.
                var offset=here-Centre;
                bool ready=offset.LengthSquared() is >=18*18 and <=19.5f*19.5f &&
                    Vector2.Dot(offset,lane)>0 && MathF.Abs(offset.X*lane.Y-offset.Y*lane.X)<=.8f;
                return ready?cut with { Arrival=1.55f,Due=0,Clock=null }:cut with { KeepMoving=true };
            }
            // A personal number is also evidence of the post-push stack if
            // the action was lost. Only an actual resolution releases the lane.
            if (push>=0 || number!=0 && t-setup>=10000) {
                long effect=push>=0?push:setup+8000;
                // Live displacement can still be underway at +1s. Keep the
                // assigned landing until arrival or the end of the slide,
                // then correct to the stack even if the push missed.
                long age=t-effect;
                if (!landed) {
                    // A missed windless launch can slide through both the
                    // stack and the planned landing. Measure the actual push.
                    bool sliding=longLanding!=null
                        ? age<1650 && !(Inside(launchFeet) && Inside(here) && Vector2.DistanceSquared(here,launchFeet)>=19.95f*19.95f)
                        : age<1200 && landing is Vector2 at && Vector2.DistanceSquared(here,at)>StackRadius*StackRadius;
                    if (raisedAt<=effect && (age<1000 || sliding)) {
                        // Live spells can turn us back between the action and
                        // wind loss. Retire the bearing on release, not the
                        // frozen Cyclone landing or the separate windless slide.
                        Vector2? holdLook=null;
                        if (!Practice && raisedAt<0 && longLanding==null && vacuumOrigin is Vector2 source) {
                            int remaining=Winds(me);
                            if (remaining is not (1 or 2) || !Inside(launchFeet) ||
                                Vector2.DistanceSquared(here,launchFeet)>.25f*.25f)
                                vacuumOrigin=null;
                            else if (showFacing) holdLook=WindLook(here,source,remaining==1);
                        }
                        return new("HOLD FOR PUSH",null,longLanding??landing,longLanding==null?"AFTER PUSH":"20y LANDING",
                            Look:holdLook,PreviewAt:effect+1000);
                    }
                    landed=true; // Walking back from an overshoot must not re-arm the slide.
                }
                if (age>5500) return new("CHECK CYCLONES · confirm stack resolved");
                if (landing is not Vector2 center) return new("CHECK CYCLONES · stack as 8");
                bool stacked=Vector2.DistanceSquared(here,center)<=StackRadius*StackRadius;
                // Stray Gusts checks the group just before the Cyclone hits.
                string call=raisedAt>=0 && !stacked && number==0?"RETURN · STACK AS 8":stackText;
                return new(call,center,number>0 && !badPattern?limit?.To:null,"AFTER CYCLONES",effect+3600,
                    Arrival:StackRadius,KeepMoving:!stacked,PreviewAt:effect+3900);
            }
            long anchor=Practice?vacuum:setup;
            if (vacuum>=0) {
                if (t-anchor>9000) return new("CHECK VACUUM · stack as 8 after push");
                if (stack==null) Vacuum(P3Position(19509));
            }
            int winds=Winds(me);
            longLanding=null;
            long due=vacuum<0?0:anchor+(Practice?7700:8000);
            // Conflicting winds are actionable even in the cast gap. Once
            // the launch is known, keep it without promising a turn or landing.
            if (winds==3 || stack!=null && (raisedAt>=0 && winds!=0 || raisedAt<0 && winds==0))
                return new("STACK INSIDE EXDEATH · CHECK WIND",stack,Due:due,KeepMoving:true);
            // Umbra can arrive just before Vacuum. Leave the bait immediately,
            // but neither its ground target nor an idle actor supplies the push.
            if (vacuum<0) return !badPattern && t-setup<CastGap
                ? new("STACK INSIDE EXDEATH")
                : new("CHECK VACUUM · stack inside Exdeath");
            if (vacuumOrigin is not Vector2 boss || landing is not Vector2 group)
                return new("CHECK VACUUM · need Exdeath");
            if (winds==0) {
                // Without wind the 20y push always overshoots the group 15y
                // from Exdeath. Launch 3y inside, then run 8y back to the stack.
                var inward=(group-boss)/15;
                var launch=boss+3*inward;
                var end=launch+20*inward;
                longLanding=end;
                launchFeet=here;
                bool ready=Battle.LaunchAligned(here,boss,launch,end,20,1,StackRadius);
                return new("NO WIND · 20y PUSH · RUN BACK",launch,end,"20y LANDING",due,
                    KeepMoving:!ready,Arrival:1,PreviewAt:anchor+9000);
            }
            var aim=stack!.Value;
            bool aligned=Battle.LaunchAligned(here,boss,aim,group,10,1.5f,StackRadius);
            // AnoMech checks facing 300ms before the push effect. Keep
            // the stack and landing preview, but stop asking for a turn.
            if (Practice?t>=due:t>due+250)
                return new("STACK · wait for push",aim,group,"AFTER PUSH",KeepMoving:!aligned,Arrival:1.5f,
                    PreviewAt:anchor+9000);
            bool head=winds==1;
            return new(head?"STACK · FACE AWAY":"STACK · FACE EXDEATH",
                aim,group,"AFTER PUSH",due,KeepMoving:!aligned,Look:showFacing?WindLook(here,boss,head):null,
                Arrival:1.5f,PreviewAt:anchor+9000);
        }
    }

    internal sealed class BlackHoleThunder
    {
        internal const float ClearSq=9.8f*9.8f;
        long cast=-1,first=-1;
        internal bool Second => first>=0;
        internal long Due => Second?first+3100:cast+5000;
        Vector2? origin,spot;
        internal bool Done { get; private set; }
        internal bool Active(long t) => !Done && cast>=0 && t-cast is >=0 and <9000;
        internal bool DoneSince(long t) => Done && cast>=t;

        internal void Cast(long t,Vector2? exdeath)
        {
            // The packet and actor hook describe one cast. A late copy can
            // supply a missing position, never restart a resolved pair.
            if (cast>=0 && t-cast<10000) {
                if (Active(t) && (origin is not Vector2 p || !Inside(p))) origin=exdeath;
                return;
            }
            cast=t; first=-1; Done=false;
            origin=exdeath; spot=null;
        }

        internal void Hit(long t)
        {
            // Two proximity snapshots, at +5s and about +8.1s. Ignore
            // simultaneous targets; a lone late effect can still end the pair.
            if (!Active(t) || t-cast<3500) return;
            if (first>=0) {
                if (t-first>=1800) Done=true;
            } else if (t-cast>=7000) Done=true;
            else first=t;
        }

        internal Cue? Read(long t,Vector2 here,Vector2? exdeath,Hole[] holes,bool returnToMid=false)
        {
            if (!Active(t)) return null;
            long due=Due;
            const string check="CHECK THUNDER III · OUT from Exdeath";
            if (exdeath.HasValue) origin=exdeath;
            if (origin is not Vector2 boss || !Inside(boss) || !Inside(here))
                return new Cue(check,Due:due);

            // The previous volley has fired. Its links can linger but every
            // remaining hole still blocks the entire walk, including our feet.
            const string blocked="THUNDER III · OUT · CHECK PATH";
            foreach (var h in holes)
                if (h.Id==0 || !Inside(h.Pos)) return new Cue(blocked,Due:due);
            if (holes.Length!=0 && !BlackHoles.Clear(holes,here,here)) return new Cue(blocked,Due:due);

            string text=first<0?"THUNDER III · OUT from Exdeath ×2":"THUNDER III · OUT from Exdeath · hit 2";
            Cue Exit(bool hold)
            {
                if (spot is not Vector2 goal) return new Cue(blocked,Due:due,KeepMoving:true,Rapid:true);
                bool preview=returnToMid && Second && Vector2.DistanceSquared(goal,Centre)>=1 &&
                    BlackHoles.Clear(holes,goal,Centre);
                return new Cue(text,goal,preview?Centre:null,preview?ThunderPreview:"",
                    Due:due,KeepMoving:!hold,Arrival:hold?40:.25f,PreviewAt:preview?due:0,Rapid:!hold) { MarkerOnly=hold };
            }
            var away=here-boss;
            // The 5y splash is centered on the target, not Exdeath. Allow
            // for the observed ~4.3y offset plus a margin on both snapshots.
            if (away.LengthSquared()>=ClearSq) {
                // A last sighting can guide an escape, never confirm a hold.
                // Check both ends independently: this ring is not a walk back.
                if (exdeath==null) return new Cue(check,Due:due);
                if (spot is not Vector2 hold || Vector2.DistanceSquared(hold,boss)<ClearSq ||
                    !BlackHoles.Clear(holes,hold,hold)) {
                    spot=here;
                }
                return Exit(hold:true);
            }

            // Nonnegative initial radial speed keeps the entire straight
            // leg moving away from Exdeath, not just its endpoint.
            bool Outward(Vector2 p) => Vector2.Dot(away,p-here)>=0 &&
                Vector2.DistanceSquared(p,Centre)<=361 && BlackHoles.Clear(holes,here,p);
            if (spot is not Vector2 old || Vector2.DistanceSquared(old,boss) is <ClearSq or >110.25f || !Outward(old))
                spot=null;
            // A stalled departure can spend the spare time for a wider
            // flank. Keep it as fallback only if no legal exit still fits.
            float reach=WalkReach(t,due);
            float room=spot is Vector2 kept && Vector2.DistanceSquared(here,kept)<=reach*reach
                ? BlackHoles.Corridor(holes,here,kept,null):0;
            if (room<BlackHoles.SteerAt) {
                // The fan is ordered by walk length. Keep the first legal
                // exit if a wider outward leg would miss this snapshot.
                if (room>0) room+=.2f; // Don't chase tiny gains on a pinned flank.
                var axis=away==Vector2.Zero?Centre-boss:away;
                var radial=10*(axis==Vector2.Zero?-Vector2.UnitY:Vector2.Normalize(axis));
                for (int i=0;i<32;i++) {
                    int step=(i&1)==0?-i/2:(i+1)/2;
                    var p=boss+Rotate(radial,step*MathF.PI/16);
                    if (spot!=null && Vector2.DistanceSquared(here,p)>reach*reach) break;
                    if (!Outward(p)) continue;
                    float gap=BlackHoles.Corridor(holes,here,p,null);
                    if (gap<=room) continue;
                    room=gap;
                    spot=p;
                    if (room>=BlackHoles.SteeringRoom) break;
                }
            }
            return Exit(hold:false);
        }
    }

    internal sealed class BlackHoles
    {
        // 1..3 = numbered DPS, 4..5 = numbered Accretion. Never infer a
        // numbered DPS by the absence of a short debuff after it expired.
        internal int Seat, Shot=1;
        internal long Start=-1;
        internal bool Invalid;
        internal bool VolleysKnown { get; private set; }=true;
        bool Assigned => Seat!=0 && !Invalid;
        const string NoAssignment="CHECK BH · no assignment", BadTiming="CHECK BH · volley timing";
        internal Hole[] Arena=[];
        internal readonly BlackHoleThunder Thunder=new();
        long laser=-1,stackAt=-1,forming=-1,turnRetry,escapeRetry;
        long verifiedAt=-1,seedUntil=-1;
        const int FloorFan=100;
        const string IncompleteFloor="CHECK PATH · incomplete arena";
        (uint Id,bool Linked)[]? formingFloor;
        int floorCount;
        bool returningMid;
        internal const float SparkRadius=2.2f, FloorMargin=2.65f;
        internal const int VolleyGap=1600;
        const int TransferGrace=160, StackGrace=2700, ResultDuration=4500, ReacquireLead=1450;
        const float MidRadius=1.25f, BeamMargin=3.6f;
        long passHitAt=-1,releasedAt=-1;
        internal static bool AtMid(Vector2 p) => Vector2.DistanceSquared(p,Centre)<=MidRadius*MidRadius;
        internal static Cue HoldMid(long until=0) =>
            new Cue("HOLD MID",Centre,Due:until,Arrival:MidRadius,Clock:until>0?"WAIT":null) { MarkerOnly=true };
        static TetherAction WaitFor(int shot) => shot==3?TetherAction.WaitLaser3:TetherAction.WaitLaser6;
        static TetherAction NextLink(Vector2 source)
        {
            var d=source-Centre;
            if (MathF.Abs(d.X)>MathF.Abs(d.Y)) return d.X>0?TetherAction.NextEast:TetherAction.NextWest;
            return d.Y>0?TetherAction.NextSouth:TetherAction.NextNorth;
        }

        internal static string GrabNotice(Vector2 source) => NextLink(source) switch {
            TetherAction.NextNorth=>"GRAB NORTH", TetherAction.NextEast=>"GRAB EAST",
            TetherAction.NextSouth=>"GRAB SOUTH", _=>"GRAB WEST"
        };

        // Keep naming the assigned emitter even with the line effect off.
        // The intercepted extra can move without changing that assignment.
        internal string KeepNotice()
        {
            uint source=AssignedSource;
            foreach (var h in Arena) {
                if (h.Id!=source) continue;
                return NextLink(h.Pos) switch {
                    TetherAction.NextNorth=>"KEEP NORTH · CHECK PATH",
                    TetherAction.NextEast=>"KEEP EAST · CHECK PATH",
                    TetherAction.NextSouth=>"KEEP SOUTH · CHECK PATH",
                    _=>"KEEP WEST · CHECK PATH"
                };
            }
            return "KEEP TETHER · CHECK PATH";
        }

        // Only the seat, actual volley and personal hits select a source.
        // A hazard can change the route, never this choice.
        bool Finished => spent || Hits>=3;
        int CurrentIndex => Assigned && !Finished ? Index(Shot,Seat) : -1;
        bool Handoff => Shot is 4 or 7 && CurrentIndex==0;
        internal bool Incoming => Assigned && !Finished && Shot is 3 or 6 && Index(Shot+1,Seat)==0;
        internal bool WaitingOnLaser(in Cue step) => Incoming && step.Action==WaitFor(Shot);

        // A regroup can stop on the near side of the same mid pile.
        bool MidGoal(in Cue step) => step.To==Centre || !step.KeepMoving && step.To is Vector2 stop && AtMid(stop) &&
            (Shot==9 && Finished && step.Action==TetherAction.None ||
             Shot==3 && Incoming && step.Action is TetherAction.WaitSpawn or TetherAction.WaitLaser3);

        bool ThunderReleased => Shot==6 && laser>=0 && VolleyFired && Thunder.DoneSince(laser);
        // A forecast never releases the stack or the last Thunder hit.
        // Restore pickup timing on arrival, not over the walk to mid.
        internal bool MoveMidNow(long t,in Cue step) =>
            MidGoal(step) && !step.MarkerOnly && !step.StrategyOnly &&
            step.Action is (TetherAction.None or TetherAction.WaitSpawn or TetherAction.WaitLaser3 or
                TetherAction.WaitLaser6 or TetherAction.NextNorth or TetherAction.NextEast or
                TetherAction.NextSouth or TetherAction.NextWest) &&
            (stackAt>=0 && t-stackAt is >=0 and <StackGrace ||
             ThunderReleased && !linksSeen && (forming<0 || !Practice && t-forming is >=0 and <FloorFan));
        uint AssignedSource {
            get {
                int index=Incoming?0:CurrentIndex;
                return index<0 || order.Length==0 || Handoff && !PassVolleyFired() ? 0 : order[index];
            }
        }
        // A previously held line changed hands. A new crossing must
        // survive a few frames before we invite the player back onto it.
        long reacquireAt=-1;
        // Eighth Nothingness at 107.32; wave two still damages players
        // until 109.12, even after the visible holes fade at 108.27.
        const int RegroupDelay=2100;
        uint[] order=[], previous=[];
        Vector2? lane, via, escape, midTurn, join, stackReturn;
        uint routeHole;
        bool pulling,approaching,linksSeen,latePull,lateGrab;
        readonly record struct Pickup(Vector2 Cross,Vector2? Turn,Vector2 Goal,Vector2? Exit,float Approach,float Pull)
        {
            internal float Distance => Approach+Pull;
            // Reserve the entire walk out of the crossing, including any bend.
            internal long TakeBy(long shot,long pass) => shot<=0?0:
                Math.Min(pass,shot-SnapshotReserve-(long)Math.Ceiling(Pull/WalkSpeed));
        }
        Pickup? pickup;
        internal bool FinishingFifth(long t,uint me)
        {
            if (Shot!=5 || MissingVolley(t)) return false;
            foreach (var h in Arena)
                if (h.Holder==me) return true;
            return false;
        }
        internal bool ReleasedFifth(long t) => Shot==6 && Assigned && Index(5,Seat)>=0 &&
            laser>=0 && t-laser is >=0 and <5000;
        internal bool Faded(uint id) => Shot is 2 or 10 &&
            (Array.IndexOf(previous,id)>=0 || Array.IndexOf(sources,id,0,fired)>=0);
        // The world volley advances once. Only distinct emitters with an
        // actual local target count towards our three hits.
        readonly uint[] sources=new uint[3];
        int fired, reported, struck, baseline, observed, settled;
        bool anonymousHit, spent;
        int VolleyHits => Math.Max(BitOperations.PopCount((uint)struck),anonymousHit?1:0);
        internal int Hits => Math.Max(observed,baseline+VolleyHits);
        bool Complete => reported==(1<<Counts[Shot-1])-1;
        internal bool ThunderWindow(long t) => VolleysKnown && Shot is 3 or 6 && Thunder.Active(t);
        internal bool VolleyFired => fired==Counts[Shot-1];
        bool PassVolleyFired()
        {
            // The first emitter persists through three and six. After
            // nine the new order belongs only to the surviving support.
            var emitters=Shot==10?previous:order;
            if (!VolleyFired || emitters.Length!=fired) return false;
            foreach (uint id in emitters)
                if (Array.IndexOf(sources,id,0,fired)<0) return false;
            return true;
        }
        bool MissingVolley(long t) => laser<0 ? t-Start>36500 :
            Shot==5 ? t-laser>=Gaps[Shot]+FifthGrace : t-laser>Gaps[Shot]+2200;

        // A source stays assigned when the route is blocked, the holder
        // changes, or we already own it. Never paint a predicted endpoint.
        internal Hole? AssignedLink(long t,uint me)
        {
            uint source=AssignedSource;
            if (source==0 || MissingVolley(t)) return null;
            foreach (var h in Arena) {
                if (h.Id!=source) continue;
                if (h.Holder is 0 or uint.MaxValue || Incoming && h.Holder==me ||
                    !Inside(h.Pos) || !Inside(h.HolderPos) || Vector2.DistanceSquared(h.Pos,Centre)<225 ||
                    Vector2.DistanceSquared(h.Pos,h.HolderPos)<1) return null;
                return h;
            }
            return null;
        }

        // The hand predicts the stack for the personal HUD only. Duplicate
        // cast callbacks must not restart it. Only the effect unlocks mid.
        long predictedStack=-1,doneAt=-1;
        bool linked;
        internal void HandCast(long t)
        {
            if (Shot is 1 or 3 or 9 && predictedStack<0 && stackAt<0)
                predictedStack=t+Giant.StackHit;
        }
        // Only the banner may look past an unconfirmed stack. Allow a
        // little packet drift, then wait for the effect to restore the clock.
        static int ThirdAfterStack => Practice?7570:7500;
        internal long HandoffWarningAt(long t) =>
            Shot==3 && stackAt<0 && predictedStack>=0 && t<predictedStack+400
                ? predictedStack+ThirdAfterStack : Due;
        internal long PickupAt {
            get {
                if (Incoming) return Due;
                if (linksSeen || CurrentIndex<0) return 0;
                // The second line spawns with the first hit. Its lead
                // belongs on that first pull, not on a second shot timer.
                if (Shot==6 && laser>=0) return laser+(Practice?17700:17400);
                long stack=stackAt>=0?stackAt:predictedStack;
                if (stack<0 || Shot is not (1 or 3 or 9)) return 0;
                return stack+(Practice?1100:Shot==1?600:Shot==3?350:250);
            }
        }
        const string Done="TETHERS DONE", More="1 MORE TETHER LATER";
        internal void ObserveRelease(long t,uint me,Hole[] holes,bool fadingLink)
        {
            if (!Assigned || Hits<2) return;
            // The first emitter persists through these two handoffs.
            // A missing packet or an empty object table isn't a transfer.
            bool released=Shot is not (4 or 7);
            linked=fadingLink;
            foreach (var h in holes) {
                if (h.Holder==0) continue;
                if (h.Holder==me || h.Holder==uint.MaxValue) { linked=true; return; }
                if (order.Length!=0 && h.Id==order[0]) released=true;
            }
            if (linked || !released || !VolleyFired || VolleyHits!=1 || Index(Shot-1,Seat)<0) return;
            if (passHitAt>=0) {
                if (!PassVolleyFired()) return;
                if (releasedAt<0) releasedAt=t;
            }
            if (Hits==3 && doneAt<0) doneAt=t;
        }
        string? ReleasedResult()
        {
            if (!Assigned || linked) return null;
            if (Hits==3 && doneAt>=0) return Done;
            if (Hits==2 && !spent && VolleyFired && VolleyHits==1 &&
                (Shot==6 && Seat==2 || Shot==9 && Seat==3)) return More;
            return null;
        }
        string? AfterTether(long t) =>
            t-(Hits==3?doneAt:laser) is >=0 and <ResultDuration ? ReleasedResult() : null;

        // The fifth hit can spend the entire normal result window under
        // MOVE NOW. Start the HUD lifetime only when the exit has settled
        // or cleared. Never carry it into the next pickup countdown.
        long fifthNoticeAt=-1;
        internal string? ResultBanner(long t)
        {
            if (Shot!=6 || Index(5,Seat)<0) return AfterTether(t);
            if (t-laser is <0 or >=10000 || ReleasedResult() is not string result) return null;
            if (fifthNoticeAt<0) fifthNoticeAt=t;
            return t-fifthNoticeAt is >=0 and <ResultDuration ? result : null;
        }

        // The stack, not the hand cast or the last slap, releases the walk.
        // Three simultaneous role cones must not restart the window.
        internal void StackResolved(long t)
        {
            if (stackAt>=0 || VolleysKnown && Shot is not (1 or 3 or 9)) return;
            stackAt=t;
            if (Assigned && Index(Shot,Seat)>=0) stackReturn=Centre;
        }
        // Give the initial number a location too, before the first hand.
        Cue? gathering;
        internal Cue Gather()
        {
            if (!Assigned) return new Cue(VolleysKnown?NoAssignment:BadTiming);
            if (gathering is Cue c) return c;
            string assignment=Seat>3?$"ACCRETION {Seat-3}":$"IN LINE {Seat}";
            return gathering??=new Cue("RETURN MID · "+assignment,Centre,Arrival:MidRadius,OnSpot:"HOLD MID · "+assignment);
        }
        // The third set follows Edict + Despair, not a hand. Anchor it to
        // the fifth shot. Never start a pickup from a timer alone.
        long Due => stackAt>=0 ? stackAt+(Shot switch {
            // The live ninth shot follows Shocking Impact by ~7s; the
            // longer practice interval would spend the snapshot reserve.
            1=>Practice?7470:7400, 3=>ThirdAfterStack, _=>Practice?7350:7000
        }) : laser<0 || (Gaps[Shot]>7000 && Shot!=6) ? 0 : laser+Gaps[Shot];
        // One deadline through the whole handoff. Second needs a reaction
        // margin after taking six, whether by crossing or automatic transfer.
        const int PullReaction=250;
        long PullBy => Shot==6 && PassAfter ? Due-PullReaction : Due;
        const int FormationEnd=2000;
        bool SettingUp(long t) => Due-t>FormationEnd && Shot is 1 or 2 or 3 or 6 or 9 or 10;
        static readonly int[] Counts=[0,1,2,3,3,3,3,3,3,2,1];
        static readonly int[] Regular=[0,1,1,1,2,2,2,3,3,3,0];
        static readonly int[] Acc=[0,0,0,4,4,4,5,5,5,0,0];
        // AnoMech sends the first holder back at 66.00 and 100.00,
        // following the 62.83 and 97.12 volleys. A live holder has no
        // such clock. In either mode only a real link confirms ownership.
        long PassBy => Practice && CurrentIndex==0 && laser>=0 && Shot is 4 or 7
            ? laser+(Shot==4?3170:2880) : long.MaxValue;
        // The live fifth impact can trail the conservative countdown by
        // >100ms. Bound packet loss separately, without advancing the shot.
        const int FifthGrace=400;
        // Both tables are constant, but a zone switch can change which one applies.
        static ReadOnlySpan<int> Gaps => Practice
            ? [0,0,7000,23500,5100,5100,24090,5100,5100,23500,7000]
            : [0,0,7000,23500,5000,5000,24000,5000,5000,23500,7000];
        internal static int Index(int shot,int seat)
        {
            if (seat==0 || shot<1 || shot>10) return -1;
            return Regular[shot]==seat ? 0 : Acc[shot]==seat ? 2 : -1;
        }
        internal bool Active(long t) => Start>=0 && t-Start<165000 && Shot<=10;
        // A raise can leave the old number visible. Only a new Earthquake
        // may reopen assignment collection; keep the world shots and floor.
        internal void LoseAssignment()
        {
            Invalid=true;
            Seat=0;
            gathering=null; pickup=null;
            lane=via=join=stackReturn=null; pulling=approaching=lateGrab=false;
            verifiedAt=reacquireAt=-1;
        }
        internal void Seed(int number,bool selfAcc,bool twoAcc)
        {
            if (Invalid || Shot!=1 || number is <1 or >3) return;
            if (selfAcc && number==3 || Seat!=0 && Seat!=number && Seat!=number+3) {
                LoseAssignment();
                return;
            }
            if (!selfAcc && !twoAcc && number!=3) return;
            int seat=selfAcc ? number+3 : number;
            if (Seat!=0 && Seat!=seat) LoseAssignment();
            else Seat=seat;
        }
        internal void Observe(long t,bool unbecoming,bool meanest,bool crust)
        {
            // Unbecoming -> Meanest Existence -> Crust consumed. Merely
            // losing a status is not a confirmed hit. Meanest without Crust
            // makes the next beam lethal, even if its packet was lost.
            if (crust || meanest) spent=meanest && !crust;
            observed=Math.Max(observed,meanest?2:unbecoming?1:0);
            // A status can arrive just before its action effect. Don't
            // carry that increment into the base of the very same volley.
            if (laser>=0 && t-laser<Gaps[Shot]-VolleyGap) settled=observed;
        }
        // Reports inside the ninth window can still fill missing targets.
        // After it closes, neither spent emitter can fire the support shot.
        internal bool RepeatNinth(long t,uint source) =>
            Shot==10 && source!=0 && t-laser>=VolleyGap && Faded(source);
        internal void Fire(long t,uint source=0,bool? local=null)
        {
            if (!Active(t) || RepeatNinth(t,source)) return;
            if (laser<0 || t-laser>=VolleyGap) {
                if (laser>=0 && Math.Abs(t-laser-Gaps[Shot])>2400) {
                    VolleysKnown=false;
                    Invalid=true;
                }
                baseline=Math.Max(settled,baseline+VolleyHits);
                fired=reported=struck=0; anonymousHit=false;
                laser=t; Shot++; forming=stackAt=predictedStack=verifiedAt=reacquireAt=seedUntil=-1;
                floorCount=0; returningMid=false;
                passHitAt=releasedAt=-1;
                escape=midTurn=join=stackReturn=null; turnRetry=escapeRetry=0;
                approaching=latePull=lateGrab=false;
                pickup=null;
                if (Shot is not (4 or 5 or 7 or 8)) { previous=order; order=[]; routeHole=0; linksSeen=false; }
            }
            if (source==0) { anonymousHit|=local==true; return; }
            int i=Array.IndexOf(sources,source,0,fired);
            if (i<0) {
                if (fired>=Counts[Shot-1]) return;
                i=fired++; sources[i]=source;
            }
            if (local!=null) reported|=1<<i;
            if (local==true) {
                struck|=1<<i;
                // Only the outgoing numbered DPS passes this line on.
                // Count from our hit, not an earlier emitter in the volley.
                if (passHitAt<0 && Shot is 4 or 7 && Index(Shot-1,Seat)==0 && order.Length!=0 && source==order[0])
                    passHitAt=t;
            }
        }
        internal static float Rank(Vector2 p,float rotation)
        {
            // Match upstream: 0 is north, positive clockwise. Give a hole
            // directly under Kefka priority across small rotation rounding.
            var d=p-Centre;
            return (MathF.Atan2(d.X,-d.Y)+rotation+MathF.PI/36+MathF.Tau*3)%MathF.Tau;
        }
        internal static float Segment(Vector2 p,Vector2 a,Vector2 b)
        {
            var v=b-a;
            float f=Math.Clamp(Vector2.Dot(p-a,v)/MathF.Max(v.LengthSquared(),0.001f),0,1);
            return Vector2.Distance(p,a+f*v);
        }
        static float Clearance(Hole[] holes,Vector2 p)
        {
            float d=100;
            foreach (var h in holes) d=Math.Min(d,Vector2.Distance(p,h.Pos));
            return d;
        }
        internal static bool Clear(Hole[] holes,Vector2 start,Vector2 end,float extra=0)
        {
            if (!Inside(start)||!Inside(end)) return false;
            foreach (var h in holes)
                if (Segment(h.Pos,start,end)<FloorMargin+extra) return false;
            return true;
        }
        // Clear() rejects a leg whose first point is already inside the
        // planning margin. Recovery may only increase distance from every
        // such hole, and must end clear without cutting any other circle.
        internal static bool ExitClear(Hole[] holes,Vector2 from,Vector2 to)
        {
            if (!Inside(from) || !Inside(to)) return false;
            foreach (var h in holes) {
                var away=from-h.Pos;
                float distance=away.LengthSquared();
                // Only relax the planning buffer, never Black Spark itself.
                if (distance<=SparkRadius*SparkRadius) return false;
                if (distance<FloorMargin*FloorMargin) {
                    if (Vector2.Dot(away,to-from)<0 || Vector2.DistanceSquared(to,h.Pos)<FloorMargin*FloorMargin)
                        return false;
                } else if (Segment(h.Pos,from,to)<FloorMargin) return false;
            }
            return true;
        }
        // Only our own aim needs the full Nothingness ray. On someone
        // else's line the only obstacle is the part we could intercept.
        internal readonly struct Beam(Hole h,bool passing=false,float padding=0)
        {
            readonly Vector2 Origin=h.Pos,Axis=Vector2.Normalize(h.HolderPos-h.Pos);
            readonly float guard=padding;
            readonly float end=passing?Vector2.Distance(h.Pos,h.HolderPos):125;
            internal readonly bool EndsInPile=passing && AtMid(h.HolderPos);
            internal Vector2 Side(Vector2 here)
            {
                var normal=new Vector2(-Axis.Y,Axis.X);
                return Vector2.Dot(here-Origin,normal)<0 ? -normal : normal;
            }
            internal Vector2 Sidestep(Vector2 here)
            {
                var side=Side(here);
                return here+(Math.Max(1,guard+.25f)-Vector2.Dot(here-Origin,side))*side;
            }
            internal bool Allows(Vector2 from,Vector2 to,float width=BeamMargin)
            {
                var side=new Vector2(-Axis.Y,Axis.X);
                var a=from-Origin; var b=to-Origin;
                float x=Vector2.Dot(a,Axis),y=Vector2.Dot(b,Axis);
                float u=Vector2.Dot(a,side),v=Vector2.Dot(b,side);
                if (guard>0) {
                    // A closed capsule around the actual tether. From
                    // inside its buffer allow only an outward escape.
                    var away=a-Axis*Math.Clamp(x,0,end);
                    float limit=guard*guard;
                    if ((b-Axis*Math.Clamp(y,0,end)).LengthSquared()<limit) return false;
                    if (away.LengthSquared()<limit)
                        return Vector2.Dot(away,to-from)>=0 && (x<0 || x>end || x==end && y>end || u*v>=0 && v!=0);
                    if ((x<0 || y<0) && Segment(Origin,from,to)<guard ||
                        (x>end || y>end) && Segment(Origin+Axis*end,from,to)<guard) return false;
                    if (u*v>=0) return true;
                    // With endpoints and caps clear, only a crossing of
                    // the interior can bring the segments any closer.
                    float cross=x+(y-x)*u/(u-v);
                    return cross<0 || cross>end;
                }
                if ((x<0 && y<0) || (x>end && y>end)) return true;
                if (end<125) width=.6f;
                if (x<0 || x>end) {
                    float entry=Math.Clamp(x,0,end);
                    u+=(v-u)*(entry-x)/(y-x);
                    if (MathF.Abs(u)<width) return false;
                    x=entry;
                }
                // A long walk can start behind the emitter and finish
                // beyond the holder. Clip both ends of that same leg.
                if (y<0 || y>end) {
                    v+=(u-v)*(Math.Clamp(y,0,end)-y)/(x-y);
                    // We can leave a pile through the open end of the
                    // strip, but must stay on our side up to the actual
                    // holder. Only the projection beyond them can swing.
                    if (end<125 && y>end && MathF.Abs(u)<width)
                        return u==0 ? x==end || v!=0 : u*v>0;
                }
                return MathF.Abs(v)>=width && u*v>=0;
            }
        }
        // In the center pile players share endpoints. They can depart
        // around a tip, but not cross the segment on the way out.
        static Beam Link(Hole h) => new(h,true,padding:AtMid(h.HolderPos)?0:.6f);

        static bool Avoids(ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to)
        {
            foreach (var beam in beams) if (!beam.Allows(from,to)) return false;
            return true;
        }
        internal static bool Leg(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to) =>
            Avoids(beams,from,to) && Clear(holes,from,to);

        // Two adjacent passives can leave less than 3.12y on each side.
        // Seek a walk around the pair, not a larger mandatory hitbox.
        internal const float SteeringRoom=3.5f, SteerAt=3.1f;
        const float SteeringMargin=SteeringRoom-FloorMargin;
        internal static float Corridor(Hole[] holes,Vector2 from,Vector2 to,Vector2? via,float minimum=0)
        {
            float gap=SteeringRoom;
            foreach (var h in holes) {
                gap=Math.Min(gap,Segment(h.Pos,from,via??to));
                if (via is Vector2 p) gap=Math.Min(gap,Segment(h.Pos,p,to));
                if (gap<minimum) break;
            }
            return gap;
        }

        static Vector2? Turn(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to,
            float reach=float.PositiveInfinity,float arrival=0,float radius=3.5f,float minimum=0,Vector2? current=null)
        {
            Vector2? waypoint=null;
            bool widen=minimum>0;
            float limit=Vector2.Distance(from,to)+(widen?8:5), best=limit;
            int samples=widen?32:16;
            foreach (var obs in holes) {
                if (Segment(obs.Pos,from,to)>=(widen?SteeringRoom:3.3f)) continue;
                for (float r=radius;r<=(widen?6.5f:radius);r++)
                for (int i=0;i<samples;i++) {
                    Vector2 turn=obs.Pos+Rotate(new(r,0),i*MathF.Tau/samples);
                    // Extra clearance alone must not reverse the current
                    // leg. A blocked leg gets a fresh search in Path.
                    if (Vector2.DistanceSquared(turn,Centre)>(r>3.5f?19*19:17*17) ||
                        widen && Vector2.Dot(turn-from,to-from)<=0 ||
                        current is Vector2 leg && Vector2.Dot(turn-from,leg-from)<=0) continue;
                    float first=Vector2.Distance(from,turn);
                    if (first>reach) continue;
                    float cost=first+Vector2.Distance(turn,to);
                    if (cost>=limit || cost>reach+arrival ||
                        !Avoids(beams,from,turn) || !Avoids(beams,turn,to)) continue;
                    if (widen) {
                        // A full-width path wins. If neither side works,
                        // centre the gap before considering walk length.
                        float gap=Corridor(holes,from,to,turn,minimum);
                        if (gap<minimum || gap==minimum && cost>=best) continue;
                        minimum=gap;
                    } else if (!Clear(holes,from,turn) || !Clear(holes,turn,to)) continue;
                    if (!widen || minimum>=SteeringRoom) limit=cost;
                    best=cost; waypoint=turn;
                }
            }
            return waypoint;
        }
        // Recheck both legs before retaining a bend. Wait for a little
        // extra clearance before dropping it to avoid clipping a hole.
        internal static bool Path(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to,
            ref Vector2? via,bool search,float reach=float.PositiveInfinity,float arrival=0,float releaseMargin=SteeringMargin)
        {
            float range=reach+arrival;
            if (Vector2.DistanceSquared(from,to)>range*range) { via=null; return false; }
            if (via is Vector2 old && TurnAhead(from,old,to) &&
                (!Clear(holes,from,to,releaseMargin) || !Avoids(beams,from,to)) &&
                ViaDistance(from,old,to,arrival)<=reach &&
                Leg(holes,beams,from,old) && Leg(holes,beams,old,to)) return true;
            via=null;
            if (Leg(holes,beams,from,to)) return true;
            if (search) via=Turn(holes,beams,from,to,reach,arrival);
            return via!=null;
        }
        // A tight bend can have a clear endpoint but clip the hole on
        // the way out. Try a wider arc only when the standard route fails.
        static bool WalkTo(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to,
            ref Vector2? bend,float reach=float.PositiveInfinity,float releaseMargin=SteeringMargin)
        {
            if (Path(holes,beams,from,to,ref bend,true,reach,releaseMargin:releaseMargin)) return true;
            if (Vector2.DistanceSquared(from,to)>reach*reach || !Avoids(beams,to,to) ||
                !Clear(holes,from,from) || !Clear(holes,to,to)) return false;
            bend=Turn(holes,beams,from,to,reach,radius:4.5f) ?? Turn(holes,beams,from,to,reach,radius:5.5f);
            return bend!=null;
        }

        static float WalkLength(Vector2 from,Vector2? bend,Vector2 to) =>
            bend is Vector2 pivot ? ViaDistance(from,pivot,to,0) : Vector2.Distance(from,to);

        // Widen the chosen walk only, not every candidate. Don't pivot a
        // verified corner each frame, or spend time reserved for the exit.
        internal static Vector2? Widen(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to,
            Vector2? bend,float budget,Vector2? previous=null)
        {
            if (from==to || WalkLength(from,bend,to)>budget) return bend;
            float room=Corridor(holes,from,to,bend);
            bool pinned=bend!=null && bend==previous;
            if (room>=(pinned?SteerAt:SteeringRoom)) return bend;
            float ceiling=Math.Min(SteeringRoom,Math.Min(Clearance(holes,from),Clearance(holes,to)));
            if (ceiling-room<.025f) return bend;
            float minimum=Math.Min(ceiling,room+(pinned?.15f:.05f));
            return Turn(holes,beams,from,to,budget,minimum:minimum,current:pinned?bend:null) ?? bend;
        }

        Cue WalkCue(string text,Vector2 spot,Vector2? bend,Vector2 source,bool hold=false,bool escape=false)
        {
            // Pull verifies the player's feet, not just distance from the
            // marker. A safe early catch can finish the walk before its end.
            var cue=new Cue(text,spot,Due:Due,Arrival:hold?float.PositiveInfinity:0,
                KeepMoving:!hold,Rapid:!hold,Clock:"LASER") {
                Action=escape?TetherAction.ClearHole:hold?TetherAction.Hold:TetherAction.Pull,
                TetherSource=source,OwnedHits=escape?0:HitsHere()
            };
            return bend is Vector2 p ? cue.Via(p) : cue;
        }

        Cue PickupCue(in Pickup walk,Vector2 here,Hole source,long by,bool late)
        {
            // Ownership removes the crossing, not the chosen finish.
            lane=walk.Goal; via=walk.Exit; join=walk.Cross;
            // The crossing is a vertex, not an arrival. A catch already
            // underfoot or in the pull lane needs no duplicate segment.
            Vector2? cross=walk.Cross==walk.Goal || walk.Turn==null && walk.Cross==here ? null : walk.Cross;
            var route=new Walk(walk.Goal,walk.Turn,cross,walk.Exit);
            return new Cue(late?"FINISH HERE · WATCH LASER":"FINISH HERE",walk.Goal,
                Due:by,KeepMoving:true,Rapid:true,Clock:"TAKE BY") {
                Action=late?TetherAction.None:TetherAction.Grab,TetherSource=source.Pos,
                Crossing=walk.Cross,Route=route.Count>1?route:null,
                StrategyOnly=late,HighlightId=late?0:source.Id
            };
        }
        // A passing line may rule out a leg, but never create a separate
        // dodge. Only leave a hole or a missed personal pickup underfoot.
        // For a missed pickup the assigned link is always last in beams.
        Cue? Dodge(long t,Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,string text,bool missed=false)
        {
            bool floor=!Clear(holes,here,here);
            if (floor ? Avoids(beams,here,here) : !missed || beams[^1].Allows(here,here)) {
                escape=null; escapeRetry=0;
                return text.Length==0 ? null : new Cue(text,Due:Due);
            }
            if (escape is Vector2 old && (!ExitClear(holes,here,old) || !Avoids(beams,here,old))) escape=null;
            if (escape==null && t>=escapeRetry) {
                // The perpendicular usually clears a single beam. Check
                // both sides on the axis, then wider angles for overlaps.
                float best=float.MaxValue,room=0,reach=WalkReach(t,Due);
                foreach (var beam in floor?beams:beams[^1..]) {
                    if (beam.Allows(here,here)) continue;
                    var step=beam.Sidestep(here);
                    for (int i=0;i<2;i++) {
                        var p=i==0?step:2*here-step;
                        float d=Vector2.DistanceSquared(here,p);
                        if (Vector2.DistanceSquared(Centre,p)>=361 || !Avoids(beams,here,p) || !ExitClear(holes,here,p)) continue;
                        float gap=Corridor(holes,here,p,null);
                        if (d<=reach*reach && best<=reach*reach ? gap>room || gap==room && d<best : d<best) {
                            best=d; room=gap; escape=p;
                        }
                    }
                }
                for (int r=2;r<=8 && escape==null;r+=2) {
                    for (int i=0;i<16;i++) {
                        var p=here+Rotate(new(r,0),i*MathF.PI/8);
                        if (Vector2.DistanceSquared(Centre,p)>=361 || !Avoids(beams,here,p) || !ExitClear(holes,here,p)) continue;
                        // Clear both the beam and the edge of the floor buffer.
                        float lo=r-2,hi=r;
                        for (int j=0;j<4;j++) {
                            float mid=.5f*(lo+hi);
                            var candidate=Vector2.Lerp(here,p,mid/r);
                            if (Avoids(beams,here,candidate) && ExitClear(holes,here,candidate)) hi=mid;
                            else lo=mid;
                        }
                        p=Vector2.Lerp(here,p,Math.Min(1,(hi+.15f)/r));
                        float d=Vector2.DistanceSquared(here,p)+.001f*Vector2.DistanceSquared(Centre,p);
                        if (d<best && Avoids(beams,here,p) && ExitClear(holes,here,p)) { escape=p; best=d; }
                    }
                }
                if (escape==null) escapeRetry=t+150;
            }
            if (floor) text=escape==null?"LEAVE HOLE · CHECK PATH":"LEAVE HOLE";
            return new Cue(text,escape,Due:Due,KeepMoving:true,Rapid:true) {
                Action=floor?TetherAction.ClearHole:TetherAction.Dodge
            };
        }
        // Count personal effects, not elapsed volleys. Keep the same tally
        // on the arrival label and on overlapping Giant instructions.
        (string Text,string? Stop,int Hits) lastCaption;
        string caption="";
        string? atSpot;
        internal Cue? WithTally(long t,Cue? cue)
        {
            if (!Active(t) || !Assigned) return cue;
            // Display progress toward three, not overhits. Keep the actual
            // count for ownership, transfer and completion decisions.
            int hits=Math.Min(Hits,3);
            // Explain a gap between sets without authorizing movement or
            // calling a handoff finished while an outgoing DPS still holds it.
            if (cue==null && Complete && VolleyHits==1 && t-laser<ResultDuration && Index(Shot-1,Seat)>=0) {
                if (AfterTether(t)!=null) cue=new Cue("");
                else if (Shot==2 && Seat==1 && !spent) cue=new Cue("GET READY · NEXT TETHER");
            }
            if (cue==null && t-laser is >=VolleyGap and <ResultDuration &&
                (VolleyHits>0 || Complete && Index(Shot-1,Seat)>=0)) cue=new Cue("");
            if (cue is not Cue c) return null;
            var key=(c.Text,c.OnSpot,hits);
            if (key!=lastCaption) {
                lastCaption=key;
                string tally=$"{hits}/3";
                caption=c.Text.Length==0?tally:c.Text+" · "+tally;
                atSpot=c.OnSpot==null?null:c.OnSpot+" · "+tally;
            }
            return c with { Text=caption,OnSpot=atSpot };
        }
        internal Cue? Read(long t,uint me,Vector2 here,float? rotation,Hole[] holes,bool solo=false,bool fadingLink=false)
        {
            ObserveRelease(t,me,holes,fadingLink);
            var cue=Move(t,me,here,rotation,holes,solo);
            if (cue is Cue wait) {
                // Don't bury a floor correction under the acquisition or
                // countdown banner. A laser escape still owns its own cue.
                if (Assigned && wait.Action!=TetherAction.Grab &&
                    (NeedsFloorWarning(t,holes,here,wait) ||
                     wait is { Action:TetherAction.Dodge,To:null } && Clearance(holes,here)<FloorMargin+SteeringMargin))
                    cue=wait with { Action=TetherAction.ClearHole,Sprint=false,PreviewId=0,PreviewCrossing=null,Later=null };
                else if (Incoming && (wait.Action==TetherAction.WaitSpawn ||
                    wait.Action==TetherAction.None && wait.To is Vector2 mid && AtMid(mid)))
                    cue=wait with { Action=WaitFor(Shot) };
            }
            if (cue is not { Action:TetherAction.Hold }) heldLane=null;
            // Never carry a grace period across a lost link, a handoff or
            // an emergency. A retained marker cannot extend its own lifetime.
            if (cue is { To:not null,TetherSource:not null,StrategyOnly:false } current) {
                if (!current.MarkerOnly) verifiedAt=t;
            } else if (cue is not { MarkerOnly:true,PreviewId:>0 }) verifiedAt=-1;
            return WithTally(t,cue);
        }
        bool Transferring(long t) => verifiedAt>=0 && t-verifiedAt is >=0 and <TransferGrace && SettingUp(t);

        Cue? MissingLinks(long t,bool seen)
        {
            // Only the initial fan-out can stagger. A lost confirmed line
            // cancels the route immediately, even when all actors disappear.
            if (seen && forming<0) forming=t;
            if (linksSeen || (forming>=0 && t-forming>=400) ||
                (Due>0 && t>=Due-2500) || (laser>=0 && t-laser>=Gaps[Shot]-2500))
                return new Cue("CHECK BH · missing tethers",Due:Due);
            return null;
        }

        // The simulator spawns a passive under some stack spots before it
        // becomes harmful. Only permit an immediate exit from inside it,
        // never a shortcut through a different hole or a late crossing.
        bool NeedsFloorWarning(long t,Hole[] holes,Vector2 here,in Cue step)
        {
            foreach (var h in holes) {
                var away=here-h.Pos;
                if (away.LengthSquared()>=FloorMargin*FloorMargin) continue;
                if (!MidGoal(step)) return true;
                if (Practice) return !StackExit(t,holes,here);
                // Live: only an exit already travelling away from the hole.
                if (stackAt<0 || WalkReach(t,stackAt+StackGrace)<FloorMargin ||
                    Vector2.Dot(away,Centre-here)<0) return true;
            }
            return false;
        }

        // No stack before six. In the drill the floor appears about 17s
        // after five. Bound this exit by the first expected link, never by
        // when we noticed the floor (or by a missing tether packet).
        bool SixthFloorExit(long t,Hole[] holes,Vector2 here)
        {
            if (!Practice || Shot!=6 || !VolleysKnown || !Assigned || laser<0 || !VolleyFired ||
                !Thunder.DoneSince(laser) || linksSeen || forming>=0 || t-laser is <17000 or >=17700 ||
                !Inside(here)) return false;
            float reach=WalkReach(t,laser+17700);
            bool leaving=false;
            foreach (var h in holes) {
                if (h.Holder!=0) return false;
                if (Segment(h.Pos,here,Centre)>=FloorMargin) continue;
                var away=here-h.Pos;
                float d2=away.LengthSquared();
                // Only the passive already underfoot. Even a tangential
                // exit must clear the margin before the snapshot reserve.
                if (leaving || Vector2.DistanceSquared(h.Pos,Centre) is <9 or >=225 ||
                    d2>=FloorMargin*FloorMargin || Vector2.Dot(away,Centre-here)<=0 ||
                    d2+reach*reach<FloorMargin*FloorMargin) return false;
                leaving=true;
            }
            return leaving;
        }

        // The drill arms the first, second and last stack floors about
        // 3.36/3.54/2.99s after the hit. The existing 2.7s exit window
        // ends before all three. A late packet can shorten it, never renew it.
        long StackClock => predictedStack>=0 ? Math.Min(predictedStack,stackAt) : stackAt;
        bool StackExit(long t,Hole[] holes,Vector2 here,Vector2? bend=null)
        {
            if (stackAt<0) return SixthFloorExit(t,holes,here);
            if (t-stackAt is <0 or >=StackGrace || !Inside(here)) return false;
            // This is the floor arming check, not the preferred walk width.
            float gap=Practice?3.2f:FloorMargin;
            var last=bend??here;
            bool leaving=false;
            foreach (var h in holes) {
                if (Segment(h.Pos,last,Centre)>=gap && (bend==null || Segment(h.Pos,here,last)>=gap)) continue;
                // Only the passive already under this stack. Never route
                // through another circle, a linked source or a late spawn.
                if (leaving || h.Holder!=0 || Vector2.DistanceSquared(h.Pos,here)>=gap*gap) return false;
                float radius=Vector2.DistanceSquared(Centre,h.Pos);
                if (Practice) {
                    if (!VolleysKnown || radius is <8.5f*8.5f or >9.5f*9.5f) return false;
                    float reach=WalkReach(t+300,StackClock+StackGrace);
                    if (bend!=null) {
                        float first=Vector2.Distance(here,last);
                        if (reach<first && Segment(h.Pos,NearestInDisc(last,here,reach),last)<gap) return false;
                        reach=Math.Max(0,reach-first);
                    }
                    if (Segment(h.Pos,NearestInDisc(Centre,last,reach),Centre)<gap) return false;
                } else if (radius<9 || Vector2.Dot(here-h.Pos,Centre-here)<0) return false;
                leaving=true;
            }
            return leaving;
        }

        // Keep the personal destination without authorizing a crossing,
        // signalling arrival or adding a warning about another player's line.
        Cue MidMarker() => new Cue("MID",Centre,Due:AssignedSource!=0?Due:0,Clock:"LASER",KeepMoving:true) {
            MarkerOnly=true
        };

        // Nine has no pickup after it. Leave the last seed to support:
        // protect the whole segment, including the tip behind the holder.
        Cue FinalReturn(long t,Hole[] holes,Vector2 here,Hole link)
        {
            ReadOnlySpan<Beam> line=stackalloc Beam[] { new(link,true,padding:1.75f) };
            float reach=WalkReach(t,Due);
            var goal=Centre;
            Vector2? turn=null;
            if (!Avoids(line,Centre,Centre) || !WalkTo(holes,line,here,goal,ref turn)) {
                // A support seed in the same pile is not a reason to
                // leave mid. The buffer protects a walk, not stationary feet.
                if (AtMid(here) && Clear(holes,here,here)) return new("HOLD MID",here);
                // Anchor the stage to the emitter, not a drifting holder.
                var axis=Vector2.Normalize(link.Pos-Centre);
                var side=new Vector2(-axis.Y,axis.X);
                goal=Centre+side*MathF.CopySign(3.75f,Vector2.Dot(here-Centre,side));
                turn=midTurn;
                if (!WalkTo(holes,line,here,goal,ref turn)) {
                    midTurn=null;
                    return Clear(holes,here,here)?MidMarker():new("LEAVE HOLE · CHECK PATH",Due:Due);
                }
            }
            midTurn=Widen(holes,line,here,goal,turn,reach,midTurn);
            var cue=goal==Centre ? new Cue("RETURN MID",goal,Arrival:MidRadius,OnSpot:"HOLD MID")
                : new Cue("NEAR MID",goal,Arrival:.6f,OnSpot:"HOLD NEAR MID");
            return midTurn is Vector2 bend ? cue.Via(bend) : cue;
        }

        // Starting in the steering buffer isn't the same as owning the
        // tether. Allow a same-side exit, not a crossing before the tip.
        static bool CutsLink(Vector2 from,Vector2 to,in Hole h)
        {
            var axis=h.HolderPos-h.Pos;
            var normal=new Vector2(-axis.Y,axis.X);
            float a=Vector2.Dot(from-h.Pos,normal), b=Vector2.Dot(to-h.Pos,normal);
            if (a==0 || a*b>0) return false;
            var hit=Vector2.Lerp(from,to,a/(a-b));
            float along=Vector2.Dot(hit-h.Pos,axis);
            return along>=0 && along<=axis.LengthSquared();
        }

        // A tip in the pile can still cut the walk before arrival. Stop
        // testing at the edge of mid, not at the point everyone converges.
        bool CrossesSeed(Hole[] holes,Vector2 here,Vector2? bend)
        {
            if (AtMid(here)) return false;
            var last=bend??here;
            Vector2? edge=null;
            foreach (var h in holes) {
                if (h.Holder==0) continue;
                if (!AtMid(h.HolderPos)) {
                    // Even a partial fan can cut the return. Check both
                    // legs, including a bend retained from the stack.
                    if (h.HolderPos!=here &&
                        (bend!=null && CutsLink(here,last,h) || CutsLink(last,Centre,h))) return true;
                    continue;
                }
                if (bend!=null && (CutsLink(here,last,h) || !new Beam(h,true).Allows(here,last))) return true;
                if (AtMid(last)) continue;
                edge??=Centre+MidRadius*Vector2.Normalize(last-Centre);
                if (CutsLink(last,edge.Value,h)) return true;
            }
            return false;
        }

        // Round the actual end of an incoming link when the stack
        // breaks. No turn is needed for an extension beyond the tip.
        bool TrySeedReturn(long t,uint me,Vector2 here,Hole[] holes,out Cue result)
        {
            result=default;
            if (!Practice || !Assigned || !VolleysKnown || Shot is not (3 or 9) ||
                stackAt<0 || t-StackClock is <0 or >=2400 || AtMid(here)) return false;
            bool Safe(Vector2 a,Vector2 b)
            {
                foreach (var h in holes) {
                    if (h.Holder==0 || h.Holder==me) continue;
                    bool home=AtMid(h.HolderPos);
                    var end=home && b==Centre ? NearestInDisc(a,Centre,MidRadius) : b;
                    if (CutsLink(a,end,h) || !Link(h).Allows(a,end)) return false;
                }
                return true;
            }
            bool Floor(Vector2? turn) => FloorClear(holes,here,turn,Centre) || StackExit(t,holes,here,turn);
            if (!Floor(null)) return false;
            var cue=new Cue("RETURN MID",Centre,Arrival:MidRadius,OnSpot:"HOLD MID");
            if (Safe(here,Centre)) {
                // An exit from a forming hole has its own strict clock.
                // Widen only a fully dry walk and recheck the real links.
                if (Clear(holes,here,Centre) && !Clear(holes,here,Centre,SteeringMargin)) {
                    var arc=midTurn;
                    float budget=WalkReach(t,Due);
                    if (arc is Vector2 oldTurn && (Vector2.Dot(oldTurn-here,Centre-here)<=0 ||
                        WalkLength(here,arc,Centre)>budget || !FloorClear(holes,here,arc,Centre))) arc=null;
                    arc=Widen(holes,[],here,Centre,arc,budget,midTurn);
                    if (arc is Vector2 p && Safe(here,p) && Safe(p,Centre)) {
                        midTurn=p;
                        result=cue.Via(p);
                        return true;
                    }
                }
                midTurn=null;
                result=cue;
                return true;
            }
            // At 3/3 we owe no crossing. A line skimming dead centre
            // needn't block the walk into the pile. Keep the whole marker
            // inside the normal arrival radius and on our side of the line.
            if (Shot==9 && Finished) {
                const float arrival=.25f;
                var near=NearestInDisc(here,Centre,MidRadius-arrival);
                if (Safe(here,near)) {
                    midTurn=null;
                    result=cue with { To=near,Arrival=arrival };
                    return true;
                }
            }
            // Only a short lateral step around the actual end can help.
            // Recheck both legs and the time to clear the stack passive,
            // including the bend. Never backtrack to a moving holder.
            bool Bend(Vector2 p) => Inside(p) && !AtMid(p) &&
                Vector2.DistanceSquared(here,p) is >.04f and <12.25f &&
                Vector2.Distance(p,Centre)<=Vector2.Distance(here,Centre)+.6f &&
                Safe(here,p) && Safe(p,Centre) && Floor(p);
            if (midTurn is not Vector2 old || !Bend(old)) {
                midTurn=null;
                foreach (var h in holes) {
                    if (h.Holder==0 || h.Holder==me || Vector2.DistanceSquared(h.HolderPos,here)>9) continue;
                    var axis=Vector2.Normalize(h.HolderPos-h.Pos);
                    var normal=new Vector2(-axis.Y,axis.X);
                    var side=MathF.CopySign(1,Vector2.Dot(here-h.HolderPos,normal))*normal;
                    var tip=h.HolderPos+1.25f*axis;
                    if (Bend(tip)) midTurn=tip;
                    else if (Bend(tip+.65f*side)) midTurn=tip+.65f*side;
                    if (midTurn!=null) break;
                }
            }
            if (midTurn is not Vector2 corner) return false;
            result=cue.Via(corner);
            return true;
        }

        Cue MidCue(long takeAt=0)
        {
            string move="RETURN MID",hold="HOLD MID";
            if (!Assigned) {
                move=VolleysKnown?"RETURN MID · no assignment":"RETURN MID · CHECK volley timing";
                hold=VolleysKnown?"HOLD MID · no assignment":"HOLD MID · CHECK volley timing";
            } else if (Incoming) {
                move="RETURN MID · DO NOT GRAB"; hold="HOLD MID · DO NOT GRAB";
            }
            return new Cue(move,Centre,Due:takeAt,Clock:takeAt>0?"IN":null,Arrival:MidRadius,OnSpot:hold) {
                Action=takeAt>0?TetherAction.WaitSpawn:TetherAction.None
            };
        }

        Cue Mid(long t,Hole[] holes,ReadOnlySpan<Beam> links,Vector2 here,long takeAt=0)
        {
            bool formingNow=SettingUp(t);
            // Only the ordinary center walk stops at the pile boundary.
            // CrossesSeed checks that approach. A different endpoint or
            // sidestep must clear every physical link all the way there.
            scoped ReadOnlySpan<Beam> danger=links;
            if (formingNow && Assigned && !links.IsEmpty) {
                Span<Beam> outside=stackalloc Beam[3];
                int n=0;
                foreach (ref readonly var link in links)
                    if (!link.EndsInPile) outside[n++]=link;
                danger=outside[..n];
            }
            var cue=MidCue(takeAt);
            Cue Blocked()
            {
                midTurn=null;
                if (!Clear(holes,here,here)) return new("LEAVE HOLE · CHECK PATH",Due:Due);
                return Assigned?MidMarker():new(VolleysKnown?NoAssignment:BadTiming);
            }
            Cue WalkIn()
            {
                if (formingNow && Assigned && CrossesSeed(holes,here,midTurn)) return Blocked();
                return midTurn is Vector2 turn ? cue.Via(turn) : cue;
            }
            bool dry=Clear(holes,here,here);
            bool onLink=!Avoids(danger,here,here);
            // Once inside the pile, a moving line is never a reason
            // to leave and immediately come back.
            if (dry && AtMid(here)) {
                escape=midTurn=null; escapeRetry=0;
                return !onLink && Clear(holes,here,Centre) && Avoids(danger,here,Centre) ? cue : cue with { To=here };
            }
            var prior=midTurn;
            if (!dry) {
                midTurn=null;
                if (releasedAt>=0 && ExitTo(holes,danger,here,Centre,ref midTurn,float.PositiveInfinity))
                    return WalkIn();
                if (StackExit(t,holes,here) && Avoids(danger,here,Centre)) return WalkIn();
            } else if (WalkTo(holes,danger,here,Centre,ref midTurn) &&
                (!formingNow || !Assigned || !CrossesSeed(holes,here,midTurn))) {
                // After passing, someone else's laser is not our deadline.
                var wider=Widen(holes,danger,here,Centre,midTurn,WalkReach(t,takeAt),prior);
                if (!formingNow || !Assigned || !CrossesSeed(holes,here,wider)) midTurn=wider;
                return WalkIn();
            }
            // The destination is the pile, not its precise center. A
            // near-side arrival may also be the exit from a forming hole.
            if (Assigned) {
                const float arrival=.25f;
                foreach (var link in danger) {
                    if (link.Allows(here,Centre)) continue;
                    var stop=Centre+(MidRadius-arrival)*link.Side(here);
                    if (!Avoids(links,here,stop) ||
                        !(Clear(holes,here,stop) || StackExit(t,holes,here,stop))) continue;
                    midTurn=null;
                    return cue with { To=stop,Arrival=arrival };
                }
            }
            if (!dry && onLink && Dodge(t,holes,links,here,"") is Cue exit) return exit;
            return Blocked();
        }

        Cue? AwaitLinks(long t,Vector2 here,Hole[] holes,bool seen)
        {
            // The stack impact itself still confirms the immediate regroup
            // if we lost the volley count. No clock-based staging in recovery.
            if (!VolleysKnown) return linksSeen ? new Cue(BadTiming) : Mid(t,holes,[],here);
            var missing=MissingLinks(t,seen);
            if (missing!=null) return missing;
            if (!Assigned) {
                if (seen) return new Cue("CHECK BH · missing tethers",Due:Due);
                if (stackAt>=0 || ThunderReleased && forming<0) return Mid(t,holes,[],here);
                return holes.Length==0 ? null : new Cue(NoAssignment);
            }
            if (stackAt<0 && !(Shot==6 && laser>=0 && (Thunder.DoneSince(laser) || t-laser>=15500))) return null;
            // The first set of links comes up just after the stack. Wait
            // for the actual tether before offering a crossing.
            var home=Mid(t,holes,[],here,takeAt:PickupAt);
            if (holes.Length==0 && !Practice && (stackAt>=0 || ThunderReleased))
                returningMid=home.To==Centre && !home.MarkerOnly;
            return home;
        }

        // Live actors arrive over several frames. A growing set may keep
        // the released return; losing even one observed obstacle or link
        // is not formation. Holders can change without changing the source.
        bool GrowingFloor(Hole[] holes)
        {
            if (holes.Length<floorCount) return false;
            formingFloor??=new (uint,bool)[11];
            for (int i=0;i<floorCount;i++) {
                var seen=formingFloor[i];
                int j=0;
                while (j<holes.Length && holes[j].Id!=seen.Id) j++;
                if (j==holes.Length || seen.Linked && holes[j].Holder==0) return false;
            }
            floorCount=holes.Length;
            for (int i=0;i<floorCount;i++) formingFloor[i]=(holes[i].Id,holes[i].Holder!=0);
            return true;
        }

        Cue FormingReturn(long t,uint me,Vector2 here,Hole[] holes,int passive)
        {
            midTurn=null;
            bool dry=Clear(holes,here,here);
            if (!dry && !StackExit(t,holes,here)) return new("LEAVE HOLE · CHECK PATH",Due:Due);
            // The innermost passives are on the 9y ring. Outside its
            // clear interior an unseen passive could be on the chord.
            // Never start a walk, route a bend or take a line on this view.
            float limit=(passive<8?9:15)-FloorMargin;
            if (returningMid && dry && Vector2.DistanceSquared(here,Centre)<=limit*limit &&
                Clear(holes,here,Centre) && !CrossesSeed(holes,here,null)) {
                foreach (var h in holes) {
                    if (h.Holder==0) continue;
                    if (h.Holder==me || !AtMid(h.HolderPos) && !Link(h).Allows(here,Centre)) return MidMarker();
                }
                return MidCue(PickupAt);
            }
            return !returningMid && CurrentIndex>=0 ? new("WAIT",Due:Due,Clock:"LASER") : MidMarker();
        }

        Cue PreviewPickup(long t,Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Hole wanted,Cue wait)
        {
            // The stack exit owns the current arrow. Forecast the assigned
            // pickup from the end of that walk, not from the stack.
            if (wait.MarkerOnly ? wait.To!=null : wait.To!=Centre) return wait;
            var preview=wait with {
                Action=NextLink(wanted.Pos),PreviewId=wanted.Id,Due=Due,Clock="LASER"
            };
            // While holding, slight drift within the mid pile must not
            // switch the forecast to the far side of another seed.
            bool returning=wait.To==Centre;
            float back=returning?WalkLength(here,midTurn,Centre):0;
            float reach=WalkReach(t,PullBy)-back;
            if (reach<=0) return preview;
            Track(wanted.Id,false);
            // A forecast can pin a safe finish, never authorize the walk.
            // PlanPickup rechecks both legs against the live links at release.
            var plan=PlanPickup(holes,beams,returning?Centre:here,wanted,reach,float.PositiveInfinity);
            return ForecastFinish(preview,holes,beams,wanted,plan,returning?Centre:here,reach);
        }

        Cue ForecastFinish(Cue preview,Hole[] holes,ReadOnlySpan<Beam> beams,Hole wanted,
            Pickup? plan,Vector2 from,float reach)
        {
            if (plan is Pickup walk && walk.Distance<=reach) {
                lane=walk.Goal;
                long by=walk.TakeBy(PullBy,long.MaxValue);
                return preview with {
                    Later=walk.Goal,After="LATER",PreviewCrossing=walk.Cross,Due=by,Clock=by>0?"TAKE BY":null
                };
            }
            // The contact can disappear while another seed changes hands.
            // A dry, reachable finish is still useful; a stale crossing or
            // TAKE BY timer would imply a walk that hasn't been verified.
            Vector2? bend=null;
            if (lane is Vector2 goal && new PullLane(wanted,holes,order).Safe(holes,beams,goal) &&
                WalkTo(holes,[],from,goal,ref bend,reach))
                return preview with { Later=goal,After="LATER" };
            return preview;
        }

        // After the stack grace expires, a failed interception must not
        // strand a player who can still rejoin safely. Recheck real links
        // and both legs. A later pickup never gates this walk.
        Cue? ContinueReturn(long t,Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Hole wanted,bool pass)
        {
            if (stackReturn is not Vector2 saved || !SettingUp(t)) return null;
            if (!Clear(holes,here,here)) return new Cue("LEAVE HOLE · CHECK PATH",Due:Due);
            float budget=WalkReach(t,Due);
            Span<Beam> hazards=stackalloc Beam[3];
            beams.CopyTo(hazards);
            hazards[beams.Length]=Link(wanted);
            var lines=hazards[..(beams.Length+1)];
            // Prefer the previous endpoint. If a physical link cuts off
            // dead center, try the near edge of the normal 1.25y mid pile.
            for (int i=0;i<=8;i++) {
                var goal=i==0?saved:Centre+Rotate(new(0,-1.1f),(i-1)*MathF.PI/4);
                var turn=midTurn;
                if (!WalkTo(holes,lines,here,goal,ref turn)) continue;
                stackReturn=goal;
                midTurn=Widen(holes,lines,here,goal,turn,budget,midTurn);
                var home=new Cue("RETURN MID",goal,
                    Due:Due,Clock:"LASER",Arrival:.25f) { Action=pass?NextLink(wanted.Pos):TetherAction.None };
                return midTurn is Vector2 bend ? home.Via(bend) : home;
            }
            return null;
        }

        Cue? Move(long t,uint me,Vector2 here,float? rotation,Hole[] holes,bool solo)
        {
            if (!Active(t)) return null;
            if (stackReturn!=null && AtMid(here)) stackReturn=null;
            if (!Assigned) {
                // Never walk an unassigned holder back through the group,
                // even while the other links are missing or still resolving.
                foreach (var h in holes) {
                    if (h.Holder==0) continue;
                    if (stackAt>=0 || ThunderReleased) linksSeen=true;
                    if (h.Holder==me) return new Cue(VolleysKnown?NoAssignment:BadTiming);
                }
            }
            if (!VolleysKnown) {
                if (stackAt<0 || t-stackAt>=StackGrace) return new Cue(BadTiming);
            } else if (MissingVolley(t)) {
                return new Cue(laser<0?"CHECK BH · first volley missing":"CHECK BH · missing volley");
            } else if (laser>=0) {
                long elapsed=t-laser;
                // A timer can flag a missing packet, never release a live line.
                if (elapsed>=500 && ThunderWindow(t) && !VolleyFired)
                    return new Cue("CHECK BH · incomplete volley · watch Thunder",Due:Thunder.Due);
                if (Assigned && Shot==9 && stackAt<0 && elapsed<RegroupDelay) {
                    if (!Clear(holes,here,here)) return new Cue("LEAVE HOLE · WAIT FOR MID");
                    // The floor delay forbids a return, not a stationary
                    // marker for someone who was already safely in the pile.
                    bool home=AtMid(here) && Clear(holes,here,Centre);
                    if (!VolleyFired) return new Cue("HOLD · WAIT FOR LASERS",home?Centre:null,
                        Arrival:MidRadius) { MarkerOnly=home };
                    if (home) return HoldMid(laser+RegroupDelay);
                    return new Cue("HOLD",Due:laser+RegroupDelay,Clock:"MID IN");
                }
                // Fire advances Shot on the first impact. Neither the timer
                // nor a duplicate or missing emitter can release a swap.
                if (Handoff && !VolleyFired && elapsed<VolleyGap) {
                    // Every emitter must resolve before the handoff.
                    return new Cue("WAIT · DO NOT GRAB",Centre,Due:laser,Clock:"IN",
                        Arrival:MidRadius,OnSpot:"HOLD MID · DO NOT GRAB") { MarkerOnly=true,Action=WaitFor(Shot-1) };
                }
                // A confirmed hit on our outgoing line is enough to tell us
                // to pass it. Other emitters need not report their targets.
                if (!Handoff && !Complete && elapsed<VolleyGap && (!Assigned || passHitAt<0)) {
                    // A released third hit on nine needs both emitter IDs,
                    // not the target list for the other player's hit.
                    if (Shot!=10 || !VolleyFired || struck==0 || Hits!=3 || doneAt<0 || linked ||
                        previous.Length!=0 && !PassVolleyFired()) return null;
                }
                if (stackAt<0 && Gaps[Shot]>20000 && elapsed<12800) {
                    // The next hand appears about 7.5s after the eighth
                    // shot. Its actual dodge takes precedence over regroup.
                    if (Assigned && Shot==9 && elapsed<8000) return Mid(t,holes,[],here);
                    return null;
                }
            }
            if (holes.Length==0) return floorCount>0 && !linksSeen ? new Cue(IncompleteFloor) : AwaitLinks(t,here,holes,false);

            Span<Hole> live=stackalloc Hole[3];
            int count=0,passive=0;
            bool lingering=false,unknownCrossing=false;
            for (int i=0;i<holes.Length;i++) {
                var h=holes[i];
                if (h.Id==0 || !Inside(h.Pos)) return new Cue("CHECK BH · missing hole");
                for (int j=0;j<i;j++) if (holes[j].Id==h.Id) return new Cue("CHECK BH · duplicate hole");
                bool inner=Vector2.DistanceSquared(h.Pos,Centre)<225;
                if (inner) passive++;
                if (h.Holder==0) continue;
                if (!VolleysKnown) return new Cue(BadTiming);
                if (order.Length!=0 && Array.IndexOf(order,h.Id)<0) return new Cue("CHECK BH · tether set changed");
                if (inner || !Inside(h.HolderPos) || Vector2.DistanceSquared(h.Pos,h.HolderPos)<1) {
                    // The source order is fixed. Losing another holder cannot
                    // change our line, but its crossing is no longer verifiable.
                    uint source=AssignedSource;
                    if (inner || source==0 || h.Id==source || h.Holder==me)
                        return new Cue("CHECK BH · tether direction");
                    unknownCrossing=true;
                    continue;
                }
                if (Shot==2 && Assigned ? Array.IndexOf(previous,h.Id)>=0 : Faded(h.Id)) { lingering=true; continue; }
                if (count==Counts[Shot]) return new Cue("CHECK BH · tether set changed");
                live[count++]=h;
            }
            if (lingering) return AwaitLinks(t,here,holes,true);
            if (count==Counts[Shot]) LockOrder(live[..count],rotation);
            if (!Practice && Assigned && Shot is 1 or 3 or 6 or 9 && (stackAt>=0 || ThunderReleased)) {
                if (holes.Length==11 && passive==8 && count==Counts[Shot]) floorCount=11;
                else if (!linksSeen) {
                    if (passive>8 || holes.Length-passive>3 || !Inside(here) || !GrowingFloor(holes))
                        return new Cue(IncompleteFloor);
                    if (forming<0) forming=t;
                }
                if (holes.Length<11) {
                    if (holes.Length<floorCount || t-forming is <0 or >=FloorFan || Due-t<=2500 ||
                        stackAt>=0 && t-stackAt is <0 or >=StackGrace || unknownCrossing) return new Cue(IncompleteFloor);
                    // With all passives and active lines, a group member
                    // can also verify an interior route below without a
                    // prior return. A pickup still needs all three sources.
                    if (!linksSeen && (returningMid || passive<8 || count!=Counts[Shot] ||
                        Index(Shot,Seat)>=0 || Index(Shot+1,Seat)>=0))
                        return FormingReturn(t,me,here,holes,passive);
                }
            }
            if (count!=Counts[Shot]) {
                // The initial fan needs every source to rank the lines.
                // After that an unrelated unlink cannot erase our own turn.
                uint assigned=AssignedSource;
                bool found=false;
                foreach (var h in live[..count]) if (h.Id==assigned) { found=true; break; }
                if (!found) return AwaitLinks(t,here,holes,count!=0);
            }
            if (forming<0) forming=t;
            // The opening and closing sets also spawn the *next* emitter
            // before it tethers. Never route through its missing obstacle.
            int outer=Shot is 1 or 9 ? 3 : Counts[Shot];
            if (passive!=8 || !Inside(here)) return new Cue(IncompleteFloor);
            bool missingOuter=holes.Length<8+outer;
            if (missingOuter || Assigned && order.Length==0) {
                bool regroup=count==Counts[Shot] && !unknownCrossing && SettingUp(t) && (stackAt>=0 || ThunderReleased) &&
                    Index(Shot,Seat)<0 && Index(Shot+1,Seat)<0;
                if (!missingOuter || regroup) linksSeen=true;
                if (regroup && InteriorReturn(t,me,here,holes,live[..count]) is Cue home) return home;
                midTurn=null;
                return new Cue(missingOuter?IncompleteFloor:"CHECK BH · locating Kefka");
            }
            linksSeen=true;
            if (unknownCrossing)
                return new Cue("",Due:Due,Clock:Incoming?"IN":"LASER") {
                    Action=Incoming?WaitFor(Shot):TetherAction.None
                };
            return GuideLinks(t,me,here,holes,live[..count],solo);
        }

        // A group return needs no source ranking. The entire walk ends
        // at center, so bounding its length keeps even a bend at least
        // SteeringRoom inside any unseen outer emitter (radius >=15).
        Cue? InteriorReturn(long t,uint me,Vector2 here,Hole[] holes,ReadOnlySpan<Hole> live)
        {
            Span<Beam> rays=stackalloc Beam[3];
            for (int i=0;i<live.Length;i++) {
                if (live[i].Holder==me || live[i].Holder==uint.MaxValue) return null;
                rays[i]=new(live[i],true,padding:.6f);
            }
            var links=rays[..live.Length];
            float reach=Math.Min(15-SteeringRoom,WalkReach(t+300,Due));
            var prior=midTurn;
            if (!WalkTo(holes,links,here,Centre,ref midTurn,reach)) return null;
            midTurn=Widen(holes,links,here,Centre,midTurn,reach,prior);
            var cue=MidCue();
            return midTurn is Vector2 bend ? cue.Via(bend) : cue;
        }

        // Lock only a complete set. Missing floor geometry can block a
        // walk, but it cannot reassign the line as players or Kefka turn.
        void LockOrder(ReadOnlySpan<Hole> live,float? rotation)
        {
            if (!Assigned || order.Length!=0 || rotation is not float facing || !float.IsFinite(facing)) return;
            order=new uint[live.Length];
            Span<float> ranks=stackalloc float[3];
            for (int i=0;i<live.Length;i++) {
                float rank=Rank(live[i].Pos,facing);
                int j=i;
                for (;j>0 && ranks[j-1]>rank;j--) { ranks[j]=ranks[j-1]; order[j]=order[j-1]; }
                ranks[j]=rank; order[j]=live[i].Id;
            }
        }

        Cue? GuideLinks(long t,uint me,Vector2 here,Hole[] holes,ReadOnlySpan<Hole> live,bool solo)
        {
            Span<Beam> rays=stackalloc Beam[3];
            uint source=AssignedSource;
            bool swap=Incoming, staging=SettingUp(t);
            uint target=swap?0:source;
            long due=Due;
            bool regroup=staging && Shot!=10 && Finished && Index(Shot,Seat)<0 && Index(Shot+1,Seat)<0 &&
                Vector2.Distance(here,Centre)<=WalkReach(t,due);
            bool outgoing=Shot is 4 or 7 && Index(Shot-1,Seat)==0;
            bool pass=false,owePass=false;
            Hole wanted=default;
            int n=0;
            foreach (var h in live) {
                if (h.Id==target) { wanted=h; continue; }
                if (h.Holder==me) {
                    pass=true;
                    owePass|=outgoing && h.Id==order[0] && passHitAt>=0;
                    continue;
                }
                // Leave room around the player who just took our line.
                // Re-entering their tip could take it straight back.
                rays[n++]=outgoing && releasedAt>=0 && h.Id==order[0]
                    ? new Beam(h,true,padding:1) : Link(h);
            }
            if (!Assigned || Handoff && source==0) {
                if (!Assigned && stackAt>=0 && staging) return Mid(t,holes,rays[..n],here);
                return Dodge(t,holes,rays[..n],here,
                    Assigned?"CHECK BH · incomplete volley · DO NOT GRAB":NoAssignment);
            }
            if (target!=0) {
                bool mine=wanted.Holder==me;
                if (!mine) rays[n++]=Link(wanted);
                return TakeLine(t,here,holes,live,rays[..n],wanted,mine,pass,solo);
            }

            var hazards=rays[..n];
            if (solo && regroup && TrySeedReturn(t,me,here,holes,out var home)) return home;
            // Only the assigned outgoing hit can ask for a pass. Other
            // attachments can block a pickup, never replace it with an alert.
            if (pass && (!staging || Shot==10 || Finished && !regroup || swap && Vector2.Distance(here,Centre)>WalkReach(t,due))) {
                if (Clear(holes,here,here)) {
                    if (owePass) return new Cue("") { Action=TetherAction.Pass };
                } else if (Dodge(t,holes,hazards,here,"") is Cue exit) return exit;
                if ((swap || Shot==10 && staging) && AtMid(here) && Clear(holes,here,Centre))
                    return Mid(t,holes,hazards,here,takeAt:swap?due:0);
                return new Cue("WAIT",Due:due,Clock:"LASER");
            }
            if (Finished && (Index(Shot,Seat)>=0 || Index(Shot+1,Seat)>=0))
                return Dodge(t,holes,hazards,here,Hits>=3?"STOP PICKUPS":"NO CRUST · STOP PICKUPS");

            // An early transfer doesn't clear the floor. Keep actual
            // dodges available, but don't release mid on a partial volley.
            if (outgoing && passHitAt>=0 && !PassVolleyFired())
                return Dodge(t,holes,hazards,here,"WAIT FOR LASERS");

            if (Shot==10 && staging) {
                if (!VolleyFired || linked) return new Cue("CHECK BH · incomplete handoff");
                return FinalReturn(t,holes,here,live[0]);
            }
            var wait=Mid(t,holes,hazards,here,swap?due:0);
            if (outgoing && !pass && releasedAt>=0 && t-releasedAt is >=0 and <1500 &&
                wait.To==Centre && !AtMid(here))
                return wait with { Action=TetherAction.Released };
            return wait;
        }

        Cue? TakeLine(long t,Vector2 here,Hole[] holes,ReadOnlySpan<Hole> live,ReadOnlySpan<Beam> hazards,
            Hole wanted,bool mine,bool pass,bool solo)
        {
            // Only the assigned link may be crossed, and only on our turn.
            var beams=mine?hazards:hazards[..^1];
            long due=Due;
            // A random seed can be our actual assignment. Ownership ends
            // pickup guidance, but only a clear pull ends the stack exit.
            bool seed=Practice && solo && mine && !pass && stackReturn!=null &&
                Shot is 3 or 9 && t-StackClock is >=0 and <2400;
            if (mine && !seed) stackReturn=null;
            if (pass || mine) seedUntil=0;
            bool regroup=stackReturn!=null && t-stackAt<StackGrace;
            if (!mine && SettingUp(t) && (regroup || pass)) {
                if (regroup || AtMid(here))
                    return PreviewPickup(t,holes,beams,here,wanted,Mid(t,holes,hazards,here));
                // Don't point back to mid when a seed lands on the way out.
                if (approaching && Transferring(t) && Clear(holes,here,here))
                    return PreviewPickup(t,holes,beams,here,wanted,new Cue("WAIT") { MarkerOnly=true });
                if (ContinueReturn(t,holes,beams,here,wanted,true) is Cue home) return home;
            }
            if (pass) {
                // A second attachment suspends the pull. The actual firing
                // clock and a safe finish remain useful, never a grab point.
                if (Dodge(t,holes,hazards,here,"") is Cue exit) return exit;
                var wait=new Cue("WAIT",Due:due,Clock:due>0?"LASER":null);
                if (!mine) return wait with { Action=NextLink(wanted.Pos) };
                return SettingUp(t) && AtMid(here) && lane!=null
                    ? ForecastFinish(wait with {PreviewId=wanted.Id},holes,beams,wanted,null,here,WalkReach(t,PullBy))
                    : wait;
            }
            // Packet grace protects a real pull, not a new crossing after the laser.
            if (!mine && due>0 && t>=due)
                return Dodge(t,holes,hazards,here,"CHECK TETHER · TOO LATE",missed:true);
            if (!Clear(holes,here,here) && StackExit(t,holes,here)) {
                var exit=Mid(t,holes,hazards,here);
                return mine ? exit with { TetherSource=wanted.Pos,Due=due,Clock="LASER" } : exit;
            }
            float reach=WalkReach(t,PullBy);
            Track(wanted.Id,mine);
            if (mine) return Pull(t,holes,beams,here,wanted,reach);
            return Intercept(t,here,holes,live,hazards,wanted,reach);
        }

        // A second physical link on our feet can attach a frame later.
        // Let an obstructed pile settle once, never delay a tight grab.
        bool SettlingSeed(long t,Vector2 here,Hole[] holes,ReadOnlySpan<Hole> live,Hole wanted,Pickup? plan)
        {
            const int settle=400;
            if (approaching || seedUntil>=0 && t>=seedUntil || live.Length<2 ||
                !SettingUp(t+settle) || !AtMid(here) || !Clear(holes,here,here) ||
                plan is Pickup walk && walk.Distance>WalkReach(t+settle+PullReaction,Due)) return false;
            foreach (var h in live) {
                if (h.Id==wanted.Id || !AtMid(h.HolderPos)) continue;
                if (seedUntil<0 && plan!=null && !CutsLink(here,plan.Value.Cross,h)) continue;
                if (seedUntil<0) seedUntil=t+settle;
                return true;
            }
            return false;
        }

        Cue? Intercept(long t,Vector2 here,Hole[] holes,ReadOnlySpan<Hole> live,ReadOnlySpan<Beam> hazards,
            Hole wanted,float reach)
        {
            var beams=hazards[..^1];
            long due=Due;
            long passBy=PassBy;
            // Once the bot has been released, the unowned link is a
            // hazard, not a moving target to chase back through the party.
            // A real ownership packet still goes straight to Pull above.
            if (t>=passBy) return Dodge(t,holes,hazards,here,"LATE PICKUP · WATCH LASER",missed:true);
            float contact=WalkReach(t,passBy);
            var previousPlan=pickup;
            var plan=PlanPickup(holes,beams,here,wanted,reach,contact);
            if (SettlingSeed(t,here,holes,live,wanted,plan)) {
                var wait=new Cue("HOLD MID",here,Arrival:MidRadius) {
                    Action=NextLink(wanted.Pos),PreviewId=wanted.Id,MarkerOnly=true
                };
                return ForecastFinish(wait,holes,beams,wanted,plan,here,reach);
            }
            if (reacquireAt>=0 && due-t>ReacquireLead) {
                // On a lost pull, reject one-frame crossings as the new
                // holder turns. Never delay the initial grab, a tight
                // interception, a danger correction or confirmed ownership.
                if (plan is Pickup retry && retry.Distance<=reach && retry.Approach<=contact) {
                    if (reacquireAt==0 || previousPlan is not Pickup old ||
                        Segment(old.Cross,wanted.Pos,wanted.HolderPos)>.4f ||
                        Vector2.DistanceSquared(old.Cross,wanted.HolderPos)<1)
                        reacquireAt=t+120;
                    if (t<reacquireAt && reach-retry.Distance>1.5f && contact-retry.Approach>1.5f &&
                        Clear(holes,here,here) && Avoids(beams,here,here))
                        return new Cue("WAIT FOR LINE",Due:due,Clock:"LASER");
                    reacquireAt=-1;
                } else reacquireAt=0;
            }
            if (plan is Pickup walk) {
                if (walk.Distance<=reach) {
                    stackReturn=null;
                    approaching=true;
                    long by=walk.TakeBy(PullBy,passBy);
                    // Warn immediately. Recover mint only with a full 100ms
                    // of slack on both legs, or after the actual transfer.
                    float reserve=lateGrab?.6f:0;
                    lateGrab=walk.Approach+reserve>contact || walk.Distance+reserve>reach;
                    return PickupCue(walk,here,wanted,by,lateGrab);
                }
                // A transfer already in progress can register just before
                // the packet. Don't reverse underfoot or promise a timed pull.
                if (approaching && walk.Turn==null && Vector2.DistanceSquared(here,walk.Cross)<=4) {
                    lateGrab=true;
                    return PickupCue(walk,here,wanted,walk.TakeBy(PullBy,passBy),true);
                }
            }
            // During fan-out the crossing itself may be obstructed. Keep
            // the finish while our feet are safe; never draw a walk or
            // authorize a pickup until the crossing is clear again.
            if (plan==null && approaching && Transferring(t) && previousPlan is Pickup prior &&
                Segment(prior.Cross,wanted.Pos,wanted.HolderPos)<=.4f &&
                Vector2.DistanceSquared(prior.Cross,wanted.HolderPos)>=1 &&
                Clearance(holes,prior.Cross)>=3 && Avoids(beams,here,here) &&
                FloorClear(holes,here,prior.Turn,prior.Cross) && new PullLane(wanted,holes,order).Safe(holes,beams,prior.Goal) &&
                FloorClear(holes,prior.Cross,prior.Exit,prior.Goal)) {
                pickup=prior;
                long by=prior.TakeBy(PullBy,passBy);
                return new Cue("WAIT · TETHER",prior.Goal,Due:by,KeepMoving:true,Clock:"TAKE BY") {
                    TetherSource=wanted.Pos,MarkerOnly=true
                };
            }
            if (stackReturn!=null && ContinueReturn(t,holes,beams,here,wanted,false) is Cue homeward)
                return homeward;
            if (SettingUp(t) && !Avoids(beams,here,here))
                return new Cue("WAIT",Due:due,Clock:"LASER") { TetherSource=wanted.Pos };
            // A missed transfer is not permission to go through the beam.
            // Keep the verified finish as a reference, never a GRAB or HOLD.
            if (plan is Pickup missed && Avoids(hazards,here,here))
                return new Cue("LATE PICKUP · WATCH LASER",missed.Goal,Due:due,Clock:"LASER") { MarkerOnly=true };
            bool late=plan!=null || Segment(here,wanted.Pos,wanted.HolderPos)>reach;
            return Dodge(t,holes,hazards,here,late?"LATE PICKUP · WATCH LASER":"WAIT",missed:late);
        }

        void Track(uint id,bool mine)
        {
            if (id==routeHole && mine==pulling) return;
            // Only debounce a reversal on a live handoff. A fresh spawn
            // or ownership from the previous shot should never delay GO.
            reacquireAt=Shot is 4 or 7 && id==routeHole && pulling && !mine && verifiedAt>=0 ? 0 : -1;
            heldLane=null;
            // Ownership changes which legs remain, not the finish. A
            // different emitter is a different assignment and starts fresh.
            if (id!=routeHole) lane=null;
            if (id!=routeHole || !mine || !approaching) {
                verifiedAt=-1;
                via=join=null;
            }
            pickup=null; approaching=latePull=lateGrab=false;
            turnRetry=0; routeHole=id; pulling=mine;
        }

        static bool FloorClear(Hole[] holes,Vector2 from,Vector2? turn,Vector2 to) =>
            turn is Vector2 bend ? Clear(holes,from,bend) && Clear(holes,bend,to) : Clear(holes,from,to);

        bool PassAfter => Shot is 3 or 6 && Index(Shot,Seat)==0;

        // Reserve every permitted clockwise ray, not the other holder's
        // current bearing. For inward travel x and clockwise travel y the
        // shallow boundary is y = slope*x. Stay on its mid side, 3.6y
        // from both it and the clockwise tangent. Every intermediate
        // ray then clears us by at least the same perpendicular distance.
        readonly struct AimSector
        {
            readonly Vector2 origin,radial,normal;

            internal AimSector(Vector2 emitter,float slope)
            {
                origin=emitter;
                radial=Vector2.Normalize(emitter-Centre);
                normal=Vector2.Normalize(slope*radial+new Vector2(-radial.Y,radial.X));
            }

            internal bool Clears(Vector2 p) => Vector2.Dot(origin-p,radial)>=BeamMargin &&
                Vector2.Dot(origin-p,normal)>=BeamMargin;
        }

        readonly struct PullLane
        {
            readonly Hole source;
            readonly float slope;
            readonly AimSector? first,second;
            internal readonly Vector2 Radial,Clockwise;

            internal PullLane(Hole hole,Hole[] holes,uint[] order)
            {
                source=hole;
                Radial=Vector2.Normalize(hole.Pos-Centre);
                Clockwise=new(-Radial.Y,Radial.X);
                if (order.Length<2) return;
                // Both compact finishes fit (7.75/13 and 8.25/14.5).
                // The drill has only outer finishes, even allowing the
                // last .75y of drift, so it can reserve a steeper fan.
                slope=Practice?.75f:.565f;
                foreach (var other in holes) {
                    if (other.Id==hole.Id || Array.IndexOf(order,other.Id)<0) continue;
                    if (first==null) first=new AimSector(other.Pos,slope);
                    else second=new AimSector(other.Pos,slope);
                }
            }

            internal bool Aimed(Vector2 p) =>
                Vector2.Dot(p-Centre,Clockwise)>=slope*Vector2.Dot(source.Pos-p,Radial) &&
                first?.Clears(p)!=false && second?.Clears(p)!=false &&
                new Beam(source with { HolderPos=p }).Allows(Centre,Centre,6.87f);

            // Matching live DPS hits were shorter than the drill's outer
            // rectangle. Never accept offsets alone: keep the projected
            // centreline at least as far from mid as the tightest clear.
            internal bool Contains(Vector2 p)
            {
                float depth=Vector2.Dot(p-Centre,Radial),side=Vector2.Dot(p-Centre,Clockwise);
                return (depth is >=5 and <=8 && side is >=10 and <=13 ||
                    !Practice && depth is >=.4f and <=7 && side is >=5.7f and <10) && Aimed(p);
            }

            internal bool Safe(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 p) =>
                Contains(p) && Clearance(holes,p)>=3 && Avoids(beams,p,p);

            // Only an owner can stop on the way out. The ray from the
            // emitter through their feet must still enter the clockwise
            // 10..13 by 5..8 box; never offer this as a pickup destination.
            internal bool Caught(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 p,bool pass)
            {
                if (Practice && pass) return false; // Keep the bot's outgoing formation.
                float side=Vector2.Dot(p-Centre,Clockwise),depth=Vector2.Dot(p-Centre,Radial);
                if (side<5.7f || side>13 || depth<5) return false;
                float radius=Vector2.Dot(source.Pos-Centre,Radial);
                float inward=radius-depth;
                if (side*(radius-5)<10*inward || side*(radius-8)>13*inward || Clearance(holes,p)<3)
                    return false;

                return Aimed(p) && Avoids(beams,p,p);
            }
        }

        static Vector2 OuterInset(Vector2 from,in PullLane line) =>
            Centre+Math.Clamp(Vector2.Dot(from-Centre,line.Radial),5.05f,7.95f)*line.Radial+
                Math.Clamp(Vector2.Dot(from-Centre,line.Clockwise),10.05f,12.95f)*line.Clockwise;

        static bool FindLane(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,in PullLane line,
            out Vector2 goal,out Vector2? bend,float limit=float.PositiveInfinity)
        {
            var r=line.Radial;
            var cw=line.Clockwise;
            goal=from;
            bend=null;
            // Never pull a player already at the outside lane back toward
            // mid to use a shorter live stop. The drill always pulls out.
            var inset=OuterInset(from,line);
            float outer=Vector2.DistanceSquared(from,inset);
            bool available=outer<=limit*limit && line.Safe(holes,beams,inset);
            bool direct=available && Leg(holes,beams,from,inset);
            if (!Practice) {
                for (int i=0;i<2;i++) {
                    var p=i==0 ? Centre+4*r+7.75f*cw : Centre+2.5f*r+8.25f*cw;
                    if (Vector2.DistanceSquared(from,p)>(direct?outer:limit*limit) || !line.Safe(holes,beams,p) ||
                        !Clear(holes,p,Centre)) continue;
                    Vector2? turn=null;
                    if (!WalkTo(holes,beams,from,p,ref turn,limit)) continue;
                    goal=p; bend=turn;
                    return true;
                }
            }
            if (outer>limit*limit) return false;
            // A bend around a passive can still reach the near edge. Don't
            // add a walk across the box just because the chord was blocked.
            if (direct || available && WalkTo(holes,beams,from,inset,ref bend,limit)) {
                goal=inset;
                return true;
            }
            for (int x=0;x<=6;x++) for (int y=0;y<=6;y++) {
                var p=Centre+(5.05f+.48f*x)*r+(10.05f+.48f*y)*cw;
                if (p==inset || Vector2.DistanceSquared(from,p)>limit*limit || !line.Safe(holes,beams,p))
                    continue;
                Vector2? turn=null;
                if (!WalkTo(holes,beams,from,p,ref turn,limit)) continue;
                goal=p; bend=turn;
                return true;
            }
            return false;
        }

        // Only before committing an outer pull. The first legal inset
        // can sit in the neck of two holes. Look for a roomy stop in
        // that same clockwise box, never replace a short live assignment.
        static Vector2? OuterStop(Hole[] holes,ReadOnlySpan<Beam> beams,in PullLane line,Vector2 goal)
        {
            if (Vector2.Dot(goal-Centre,line.Clockwise)<10) return null;
            if (Clearance(holes,goal)>=SteeringRoom) return goal;
            Vector2? best=null;
            float distance=float.PositiveInfinity;
            for (int i=0;i<4;i++) {
                var p=Centre+((i&1)==0?5.05f:7.95f)*line.Radial+((i&2)==0?10.05f:12.95f)*line.Clockwise;
                float d=Vector2.DistanceSquared(goal,p);
                if (d>=distance || Clearance(holes,p)<SteeringRoom || !line.Aimed(p) || !Avoids(beams,p,p)) continue;
                best=p; distance=d;
            }
            return best;
        }

        static bool WideLeg(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 from,Vector2 to,float budget,out Vector2? bend)
        {
            bend=null;
            if (budget<0 || Vector2.DistanceSquared(from,to)>budget*budget) return false;
            if (Clear(holes,from,to,SteeringMargin) && Avoids(beams,from,to)) return true;
            bend=Turn(holes,beams,from,to,budget,minimum:SteeringRoom);
            return bend!=null;
        }

        int HitsHere()
        {
            // Only volleys within one set can reuse a physical tether.
            int here=1,remaining=3-Hits;
            while (here<remaining && Shot+here is 4 or 5 or 7 or 8 && Index(Shot+here,Seat)>=0) here++;
            return here;
        }

        internal string? OwnedNotice(in Cue step,bool next)
        {
            // While moving, the owned line and timed destination are enough.
            if (step.KeepMoving) return null;
            if (PassAfter) return "HOLD · PASS AFTER HIT";
            if (next) return "HOLD · 1 HIT LEFT · NEXT IN";
            return step.OwnedHits switch {
                3=>"HOLD · 3 HITS LEFT", 2=>"HOLD · 2 HITS LEFT", _=>"HOLD · 1 HIT LEFT"
            };
        }
        Vector2? heldLane;

        // Validate the feet on every frame, but don't chase the last steps
        // with the ring, even when an early catch becomes a normal stop.
        Cue HoldAt(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Hole wanted,in PullLane line,Vector2 goal)
        {
            if (heldLane is Vector2 pin && pin!=goal && Leg(holes,beams,here,pin) &&
                (line.Safe(holes,beams,pin) || line.Caught(holes,beams,pin,PassAfter))) goal=pin;
            heldLane=goal;
            stackReturn=via=join=null;
            latePull=false;
            turnRetry=0;
            return WalkCue("HOLD",goal,null,wanted.Pos,hold:true);
        }

        // Once centered in a tight gap, don't keep pivoting for a small
        // improvement or add a new corner as soon as we can go straight.
        static bool Recenter(Hole[] holes,Vector2 from,Vector2 goal,Vector2? turn,Vector2? previous) =>
            turn!=null && turn!=previous || Corridor(holes,from,goal,turn)<(turn==null?SteerAt:3);

        Cue? Pull(long t,Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Hole wanted,float reach)
        {
            var previousTurn=via;
            var line=new PullLane(wanted,holes,order);
            bool recovering=!Clear(holes,here,here);
            bool settled=line.Safe(holes,beams,here);
            const float outerArrival=.75f;
            bool near=lane is Vector2 marker && Vector2.DistanceSquared(here,marker)<=outerArrival*outerArrival;
            if (!recovering && !settled && !near && line.Caught(holes,beams,here,PassAfter))
                return HoldAt(holes,beams,here,wanted,line,here);
            // A high catch in the adjacent fan may be on the far side
            // of a passive from a compact forecast. Finish out instead
            // of walking back around the hole when the near corner clears.
            if (!recovering && !settled && lane is Vector2 compact &&
                Vector2.Dot(compact-Centre,line.Clockwise)<10 && Vector2.Dot(here-Centre,line.Radial)>8 &&
                !line.Aimed(here)) {
                var corner=OuterInset(here,line);
                if (Vector2.DistanceSquared(here,corner)<Vector2.DistanceSquared(here,compact) &&
                    line.Safe(holes,beams,corner) && Leg(holes,beams,here,corner)) {
                    lane=corner;
                    via=null;
                }
            }
            bool sixth=Shot==6 && PassAfter;
            // An automatic pickup can release us outside the pile. Plan the
            // first walk from that side of the passive, not the mid forecast.
            // An actual pickup walk or an established pull keeps its finish.
            if (lane!=null && verifiedAt<0 && !latePull && !recovering && !settled && !near &&
                Vector2.Dot(here-Centre,line.Radial)>=5) lane=null;
            // Reach already includes the pickup reserve. A late warning
            // needs another 75ms of slack to clear.
            float budget=Math.Max(0,reach-(latePull?.45f:0));
            bool blocked=false;
            if (recovering) {
                // Keep the finish, not a half-yalm correction marker. Only
                // the first leg may leave the buffer, strictly outward.
                if (lane is not Vector2 stop || !line.Safe(holes,beams,stop))
                    return LeaveHole(holes,beams,here,wanted,line.Clockwise);
                // Plan the roomier tangent now, not a second correction
                // just as the player has reached the end of the first one.
                var escapeTurn=via;
                if (ExitTo(holes,beams,here,stop,ref escapeTurn,reach,SteeringMargin)) via=escapeTurn;
                else if (!ExitTo(holes,beams,here,stop,ref via,reach))
                    return LeaveHole(holes,beams,here,wanted,line.Clockwise);
            } else if (settled) {
                // The pickup itself can complete the pull. Hold without
                // moving a still-valid marker to follow the player's feet.
                if (lane is not Vector2 anchor || anchor!=here &&
                    (!line.Safe(holes,beams,anchor) || !Leg(holes,beams,here,anchor))) lane=here;
                via=null;
            } else if (lane is Vector2 saved) {
                bool valid=line.Safe(holes,beams,saved);
                var bend=WalkLength(here,via,saved)<=(sixth?budget:reach)?via:null;
                if (!valid || !WalkTo(holes,beams,here,saved,ref bend)) {
                    // Ownership can arrive in the middle of the group,
                    // before we reach the planned crossing. Rejoin there
                    // if both legs still clear the other tethers.
                    if (valid && join is Vector2 cross && Transferring(t) &&
                        Vector2.Dot(cross-here,saved-here)>0 &&
                        Leg(holes,beams,here,cross) && Leg(holes,beams,cross,saved)) {
                        via=cross;
                    } else if (stackReturn==null && valid && AtMid(here) && Transferring(t) &&
                        Avoids(beams,here,here) && FloorClear(holes,here,via,saved)) {
                        // A transfer can briefly leave only a preview in the pile.
                        return new Cue("",saved,Due:Due,KeepMoving:true,Clock:"LASER") {
                            TetherSource=wanted.Pos,MarkerOnly=true
                        };
                    } else blocked=true;
                } else via=bend;
            }
            join=null;
            // Don't chase a passing tip at our finish. A correct personal
            // aim stays put; otherwise keep the ring without a second walk.
            if (blocked && near && !Avoids(beams,here,here)) {
                if (line.Safe(holes,[],here)) return HoldAt(holes,[],here,wanted,line,here);
                if (line.Safe(holes,[],lane!.Value))
                    return new Cue("",lane,Due:Due,KeepMoving:true,Clock:"LASER") {
                        TetherSource=wanted.Pos,MarkerOnly=true
                    };
            }
            if (blocked || lane==null) {
                // A tether can temporarily close the whole lane. Keep the
                // old goal dormant so it can be rechecked every frame, even
                // while a full search for an alternative is throttled.
                if (t<turnRetry || !FindLane(holes,beams,here,line,out var stop,out via)) {
                    if (t>=turnRetry) turnRetry=t+(SettingUp(t)?32:150);
                    if (stackReturn!=null && TrySeedReturn(t,wanted.Holder,here,holes,out var home) &&
                        home.To is Vector2 mid) {
                        stackReturn=mid;
                        return home with { TetherSource=wanted.Pos,Due=Due,Clock="LASER" };
                    }
                    return new Cue("",Due:Due,Clock:"LASER") { Action=TetherAction.BlockedPull };
                }
                // Don't slide the last step of an otherwise safe arrival
                // along the outside of the box to chase a roomier stop.
                if (Vector2.DistanceSquared(here,stop)>SteeringRoom*SteeringRoom &&
                    Corridor(holes,here,stop,via)<SteeringRoom && Clearance(holes,here)>=SteeringRoom &&
                    OuterStop(holes,beams,line,stop) is Vector2 outer && outer!=stop &&
                    WideLeg(holes,beams,here,outer,sixth?budget:reach,out var wide)) {
                    stop=outer; via=wide;
                }
                lane=stop;
            }
            stackReturn=null;
            turnRetry=0;
            var goal=lane.Value;
            if (!settled && !recovering && (!sixth || Recenter(holes,here,goal,via,previousTurn)))
                via=Widen(holes,beams,here,goal,via,budget,previousTurn);
            // Keep the same outer HOLD through the holder's last step.
            // Only measured feet can use this tenth of a yalm; the marker,
            // first arrival and short live stops still need the full 3y.
            bool there=via==null && (settled ||
                Vector2.DistanceSquared(here,goal)<=outerArrival*outerArrival &&
                Vector2.Dot(goal-Centre,line.Clockwise)>=10 &&
                Clearance(holes,here)>=(heldLane==goal?2.9f:3) &&
                Avoids(beams,here,here) && line.Aimed(here));
            if (there) return HoldAt(holes,beams,here,wanted,line,goal);
            // Budget the verified walk, not the chord. Don't spend the
            // outgoing sixth's reaction margin on a speculative short stop.
            if (WalkLength(here,via,goal)>budget) {
                var start=via??here;
                float left=budget-Vector2.Distance(here,start);
                if (sixth || left<0 || !line.Safe(holes,beams,NearestInDisc(goal,start,left))) {
                    latePull=true;
                    // The geometry is verified even if the clock is tight.
                    // Keep the bend visible; never replace it with the chord.
                    var late=Cue.Unverified("",goal,Due)
                        with { Action=TetherAction.Pull,TetherSource=wanted.Pos,Clock="LASER",OwnedHits=HitsHere() };
                    return via is Vector2 turn ? late.Via(turn) : late;
                }
            }
            latePull=false;
            return WalkCue("",goal,via,wanted.Pos);
        }

        Cue LeaveHole(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Hole wanted,Vector2 cw)
        {
            // If the player has entered the margin, normal paths correctly
            // reject their origin. Escape outward without cutting deeper.
            foreach (var obstacle in holes) {
                var away=here-obstacle.Pos;
                if (away.LengthSquared()>=FloorMargin*FloorMargin) continue;
                var axis=away==Vector2.Zero?cw:Vector2.Normalize(away);
                for (int i=0;i<=8;i++) {
                    var exit=obstacle.Pos+Rotate(3.2f*axis,(i%2==0?-i/2:(i+1)/2)*MathF.PI/8);
                    if (!ExitClear(holes,here,exit) || !Avoids(beams,here,exit)) continue;
                    return WalkCue("LEAVE HOLE · KEEP TETHER",exit,null,wanted.Pos,escape:true);
                }
            }
            return new("LEAVE HOLE · CHECK PATH",Due:Due);
        }

        // A clipped planning margin is not a license to cut the corner.
        // Only the leg leaving it can use ExitClear; the rest of the route
        // must still clear the full buffer and every other tether.
        static bool ExitTo(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Vector2 goal,
            ref Vector2? bend,float reach,float extra=0)
        {
            if (Vector2.DistanceSquared(here,goal)>reach*reach) return false;
            if (ExitClear(holes,here,goal) && Avoids(beams,here,goal)) {
                bend=null;
                return true;
            }
            if (bend is Vector2 old && Vector2.Dot(old-here,goal-here)>0 &&
                WalkLength(here,old,goal)<=reach && ExitClear(holes,here,old) &&
                Avoids(beams,here,old) && Avoids(beams,old,goal) && Clear(holes,old,goal,extra)) return true;

            bend=null;
            foreach (var h in holes) {
                var away=here-h.Pos;
                float d=away.LengthSquared();
                if (d>=FloorMargin*FloorMargin) continue;
                if (d<=SparkRadius*SparkRadius) return false;
                var normal=away/MathF.Sqrt(d);
                var tangent=new Vector2(-normal.Y,normal.X);
                // Start just outside the tangent, then widen the corner
                // only as needed to clear the second leg.
                for (int side=-1;side<=1;side+=2) for (float step=1.5f;step<=4.5f;step++) {
                    var turn=here+.1f*normal+side*step*tangent;
                    float distance=WalkLength(here,turn,goal);
                    if (distance>reach || !ExitClear(holes,here,turn) ||
                        !Avoids(beams,here,turn) || !Avoids(beams,turn,goal) || !Clear(holes,turn,goal,extra)) continue;
                    bend=turn; reach=distance;
                    break;
                }
                break;
            }
            return bend!=null;
        }

        Pickup? PlanPickup(Hole[] holes,ReadOnlySpan<Beam> beams,Vector2 here,Hole wanted,float reach,float contact)
        {
            // No walk starts in Black Spark. Leave the old crossing dormant:
            // on exit it must pass the same link, floor and time checks.
            float gap=Clearance(holes,here);
            if (gap<=SparkRadius) return null;
            bool recovering=gap<FloorMargin;
            const float extra=SteeringMargin;
            var start=wanted.Pos;
            var end=wanted.HolderPos;
            var delta=end-start;
            float length=delta.Length();
            var axis=delta/length;
            var line=new PullLane(wanted,holes,order);
            var finish=lane??pickup?.Goal;
            if (finish is Vector2 savedGoal && !line.Safe(holes,beams,savedGoal)) finish=null;
            float projection=Vector2.Dot(here-start,axis);
            // The seed cushion is not a reason to walk back along a link
            // we are already touching in front of its holder.
            var foot=start+(projection>=3 && projection<=length-1 ? projection :
                Math.Clamp(projection,.15f*length,.85f*length))*axis;
            float closest=Vector2.DistanceSquared(here,foot);
            // Keep the verified crossing while it still lies on our
            // tether and both legs fit, even on a straight approach.
            bool fixedContact=approaching && pickup is Pickup prior &&
                Segment(prior.Cross,start,end)<=.4f && Vector2.DistanceSquared(prior.Cross,end)>=1;
            // Snap round-off before validating the exit, never by dropping
            // a small leg after its geometry and timing have been checked.
            if (closest<1e-8f) foot=here;
            // With a departing holder, minimize the larger fraction of
            // the two clocks spent walking. Otherwise a cheaper pull can
            // consume all the pickup slack a half-yalm at a time.
            float pace=float.IsFinite(reach) && contact>0 && contact<reach?reach/contact:1;
            Pickup? best=null;
            float score=float.PositiveInfinity;
            int bestRank=int.MaxValue;

            // The sample grid finds a safe lane, not the exact intercept.
            // Opposite sides: intersect the chord with the real link. Same
            // side: reflect the endpoint across it to minimize both legs.
            // Never extend the link, lose steering room or delay a handoff.
            bool Shorten(ReadOnlySpan<Beam> lines,Vector2 goal,float? remaining=null,Vector2? exit=null)
            {
                var to=exit??goal;
                var normal=new Vector2(-axis.Y,axis.X);
                float a=Vector2.Dot(here-start,normal), b=Vector2.Dot(to-start,normal);
                float sum=MathF.Abs(a)+MathF.Abs(b);
                bool reflected=a*b>0;
                if (sum<.001f || reflected && remaining==null) return false;
                float along=projection+(Vector2.Dot(to-start,axis)-projection)*(MathF.Abs(a)/sum);
                if (along<3 || along>length-1) return false;
                var p=MathF.Abs(a)<.0001f?here:MathF.Abs(b)<.0001f?to:start+along*axis;
                float first=Vector2.Distance(here,p);
                float second=Vector2.Distance(p,to)+(exit!=null?Vector2.Distance(to,goal):0);
                if (first>contact || first+second>reach ||
                    remaining is float old && first+second>old+(reflected && approaching?-.05f:.001f) ||
                    Vector2.DistanceSquared(p,end)<1 || Clearance(holes,p)<3 ||
                    !Clear(holes,here,p,extra) || !Avoids(lines,here,p) || !Leg(holes,lines,p,to)) return false;
                best=new Pickup(p,null,goal,p==to?null:exit,first,second);
                return true;
            }

            // Spend slack only after choosing the crossing and reserving
            // the whole pull. A wider bend never costs us a timed handoff.
            Pickup? Commit(ReadOnlySpan<Beam> lines,bool shortened=false)
            {
                if (best is not Pickup walk) return pickup=null;
                bool pinned=fixedContact && walk.Cross==pickup?.Cross && walk.Distance<=reach && walk.Approach<=contact;
                if (!shortened && !pinned && !recovering && walk.Cross!=walk.Goal && walk.Cross!=here &&
                    (Shorten(lines,walk.Goal,walk.Distance) ||
                     walk.Exit!=null && Shorten(lines,walk.Goal,walk.Distance,walk.Exit)))
                    walk=best.Value;
                if (walk.Distance>reach || walk.Approach>contact) return pickup=walk;
                var cross=walk.Cross;
                float reserve=lateGrab?.6f:0;
                float budget=Math.Min(contact,reach-walk.Pull)-reserve;
                var bend=walk.Turn;
                if (recovering) {
                    if (bend!=null && !Clear(holes,bend.Value,cross,extra)) {
                        var wider=bend;
                        if (ExitTo(holes,lines,here,cross,ref wider,budget,extra)) bend=wider;
                    }
                } else bend=Widen(holes,lines,here,cross,bend,budget,pickup?.Turn);
                float first=WalkLength(here,bend,cross);
                var exit=Widen(holes,lines,cross,walk.Goal,walk.Exit,reach-first-reserve,pickup?.Exit);
                // A fresh crossing may itself force the narrow gap. Before
                // showing it, try the same physical line from the roomy side.
                // Never chase a new point after showing the pickup or while
                // already touching it. Both clocks still apply independently.
                if (finish==null && !approaching && gap>=SteeringRoom && cross!=walk.Goal &&
                    (Corridor(holes,here,cross,bend)<SteeringRoom || Corridor(holes,cross,walk.Goal,exit)<SteeringRoom) &&
                    OuterStop(holes,lines,line,walk.Goal) is Vector2 outer) {
                    for (int i=18;i>=(closest<=1?18:3);i--) {
                        var point=i==18?cross:start+delta*(i/20f);
                        if (Vector2.DistanceSquared(point,end)<1 || Clearance(holes,point)<SteeringRoom ||
                            !WideLeg(holes,lines,here,point,contact-reserve,out var approach)) continue;
                        float distance=WalkLength(here,approach,point);
                        if (WideLeg(holes,lines,point,outer,reach-reserve-distance,out var pull))
                            return pickup=new Pickup(point,approach,outer,pull,distance,WalkLength(point,pull,outer));
                    }
                }
                return pickup=walk with {
                    Turn=bend,Approach=first,Exit=exit,Pull=WalkLength(cross,exit,walk.Goal)
                };
            }

            // Prefer a plan that meets BOTH deadlines to a shorter walk
            // which only beats the laser. The exit matters with previews off.
            bool Try(Vector2 p,ReadOnlySpan<Beam> lines,Pickup? cached=null)
            {
                if (Vector2.DistanceSquared(p,end)<1 || Clearance(holes,p)<3 ||
                    !Avoids(lines,p,p)) return false;
                var approach=cached?.Turn;
                float limit=bestRank==0?score:float.PositiveInfinity;
                float budget=limit/pace;
                if (recovering) {
                    if (!ExitTo(holes,lines,here,p,ref approach,Math.Min(contact,budget))) return false;
                } else if (!WalkTo(holes,lines,here,p,ref approach,budget,extra)) return false;
                float first=WalkLength(here,approach,p);
                // Revalidate the assigned lane against the floor and the
                // other tethers. A tight countdown is not a new assignment.
                var exit=cached?.Exit;
                Vector2 stop;
                if (finish is Vector2 promised && WalkTo(holes,lines,p,promised,ref exit,limit-first))
                    stop=promised;
                else if (!Practice && line.Contains(p)) { stop=p; exit=null; }
                else if (!FindLane(holes,lines,p,line,out stop,out exit,limit-first)) return false;
                float second=WalkLength(p,exit,stop);
                float total=first+second;
                int rank=total>reach?2:first>contact?1:0;
                if (recovering && rank!=0) return false;
                float cost=Math.Max(total,first*pace);
                if (rank>bestRank || rank==bestRank && cost>=score) return false;
                best=new Pickup(p,approach,stop,exit,first,second);
                bestRank=rank; score=cost;
                return true;
            }

            // Check the actual chord before a now-expensive old turn can
            // disqualify our finish or force a search for another lane.
            if (approaching && !fixedContact && !recovering && finish is Vector2 direct && Shorten(beams,direct))
                return Commit(beams,shortened:true);

            // Keep a valid handoff fixed under sub-tether-width jitter.
            // Pivot at a constant distance only when the old point falls
            // off the line. Never follow the holder back into a hole.
            if (pickup is Pickup previous) {
                var old=previous.Cross;
                if (Segment(old,start,end)>.4f || Vector2.DistanceSquared(old,end)<1) {
                    // A pre-shot preview is not a committed crossing. Once
                    // that line is gone, plan afresh from the actual seed.
                    if (!approaching) pickup=null;
                    else {
                        float radius=Vector2.Distance(start,old);
                        old=start+axis*(radius<=length-1?radius:.85f*length);
                    }
                }
                // Already crossing the physical link: don't turn the player
                // back toward an old intercept while ownership catches up.
                if (closest<.01f || closest<1 && !recovering && !Clear(holes,here,old)) old=foot;
                if (pickup!=null && Try(old,beams,previous) &&
                    (bestRank==0 || Segment(here,start,end)>Math.Min(reach,contact)))
                    return Commit(beams);
                // Close contact is still possible when the normal 15%
                // cushion is not. Never turn back to an unreachable point.
                if (approaching && best==null && length>2 && closest>reach*reach) {
                    var touch=end-axis*Math.Clamp(Vector2.Dot(end-here,axis),1.1f,length);
                    if (Vector2.Dot(touch-here,previous.Cross-here)>=0 && Try(touch,beams)) return Commit(beams);
                }
            }
            if (Try(foot,beams) && closest<=1 && bestRank==0) return Commit(beams);
            // For a live seed in the center pile, compare the nearer
            // contact up front. Waiting until the 85% sample is too late
            // can cost the reaction margin between a pass and pickup.
            bool closeSeed=!Practice && Vector2.DistanceSquared(end,Centre)<8*8;
            if (length>2) {
                var edge=end-1.1f*axis;
                if (closeSeed || line.Contains(edge)) Try(edge,beams);
                var along=start+.9f*delta;
                if (line.Contains(along)) Try(along,beams);
            }
            for (int i=17;i>=3;i--) {
                var p=start+delta*(i/20f);
                if (Vector2.DistanceSquared(p,foot)<.001f) continue;
                Try(p,beams);
            }
            // A departing holder can leave the entire sampled span
            // inside a passive, with a legal contact just beyond 85%.
            // Validate both legs even when the contact isn't a pull lane.
            if (!closeSeed && bestRank!=0 && .15f*length>1.1f) Try(end-1.1f*axis,beams);
            return Commit(beams);
        }
    }
}
