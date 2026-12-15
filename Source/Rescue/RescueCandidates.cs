// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
using System.Collections.Generic;
using RimWorld;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RimWard
{
    /// <summary>What a downed pawn is to the colony; the settings decide which kinds the dispatcher rescues.</summary>
    internal enum RescueKind { None, Colonist, Guest, Prisoner, Enemy, Animal }

    /// <summary>Who may be rescued and who may rescue (the eligibility rules of the emergency rescue).</summary>
    internal static class RescueCandidates
    {
        /// <summary>The kind of downed pawn <paramref name="p"/> is, or None when the dispatcher leaves them alone (switched off, not wanted, not to be rescued).</summary>
        internal static RescueKind KindOf(Pawn p, Settings s)
        {
            if (p == null || !p.Spawned || p.Dead || !p.Downed) return RescueKind.None;
            if (!HealthAIUtility.WantsToBeRescued(p) || p.InBed()) return RescueKind.None;
            if (HeldByRitual(p)) return RescueKind.None;
            Faction player = Faction.OfPlayer;
            if (p.RaceProps.Animal)
                return s.RescueAnimals && p.Faction == player ? RescueKind.Animal : RescueKind.None;
            if (!p.RaceProps.Humanlike) return RescueKind.None;
            if (p.IsPrisonerOfColony) return s.RescuePrisoners && p.guest != null && p.guest.PrisonerIsSecure ? RescueKind.Prisoner : RescueKind.None;
            if (p.Faction == player) return s.RescueColonists ? RescueKind.Colonist : RescueKind.None;
            if (p.HostFaction == player || (p.Faction != null && !p.Faction.HostileTo(player) && p.HostFaction == null))
                return s.RescueGuests ? RescueKind.Guest : RescueKind.None;
            if (p.HostFaction != null) return RescueKind.None;                  // somebody else's prisoner
            if (p.Faction != null && p.Faction.HostileTo(player)) return s.RescueEnemies ? RescueKind.Enemy : RescueKind.None;
            return RescueKind.None;
        }

        /// <summary>
        /// The pawn lies there on purpose: they belong to an Anomaly psychic ritual (its target, usually) or to any lord that keeps its duty while
        /// they are down. Vanilla's own rescue check only knows the ideology rituals (LordJob_Ritual roles that allow downed pawns); carrying a
        /// psychic ritual's target to bed cancels the ritual (Steam, AcetheSuperVillain, 11.12.2026).
        /// </summary>
        internal static bool HeldByRitual(Pawn p)
        {
            Lord l = p?.GetLord();
            // only the player's own lords: a downed cultist in a raid's ritual may still be captured
            return l != null && l.faction == Faction.OfPlayer && l.LordJob != null && KeepsDownedMember(l.LordJob, p);
        }

        internal static bool KeepsDownedMember(LordJob lj, Pawn p) => lj is LordJob_PsychicRitual || lj.DutyActiveWhenDown(p);

        /// <summary>A ritual or gathering lord a doctor is never pulled out of (ideology rituals, parties, Anomaly psychic rituals).</summary>
        internal static bool IsRitualLord(LordJob lj) => lj is LordJob_Ritual || lj is LordJob_VoluntarilyJoinable || lj is LordJob_PsychicRitual;

        /// <summary>An awake, armed hostile pawn other than <paramref name="downedEnemy"/> within <paramref name="radius"/> cells of them (capturing is only for quiet moments).</summary>
        internal static bool OtherEnemyNear(Pawn downedEnemy, float radius)
        {
            IReadOnlyList<Pawn> all = downedEnemy.Map.mapPawns.AllPawnsSpawned;
            float r2 = radius * radius;
            for (int i = 0; i < all.Count; i++)
            {
                Pawn o = all[i];
                if (o == downedEnemy || o.Downed || o.Dead || !o.HostileTo(Faction.OfPlayer) || o.IsPrisoner) continue;
                if (o.Position.DistanceToSquared(downedEnemy.Position) > r2 || o.ThreatDisabled(null)) continue;
                return true;
            }
            return false;
        }

        /// <summary>The job that is already handling <paramref name="patient"/> (rescue, carry to a cell, capture, tend), or null.</summary>
        internal static Pawn HandledBy(Map map, Pawn patient, List<Pawn> colonists)
        {
            for (int i = 0; i < colonists.Count; i++)
            {
                Job j = colonists[i].CurJob;
                if (j == null || j.targetA.Thing != patient) continue;
                JobDef d = j.def;
                if (d == JobDefOf.Rescue || d == JobDefOf.TakeWoundedPrisonerToBed || d == JobDefOf.Capture || d == JobDefOf.TendPatient || d == JobDefOf.EscortPrisonerToBed)
                    return colonists[i];
            }
            return null;
        }

        /// <summary>Basic fitness as a doctor (any Doctor priority, not the work-priority order). Does not look at what the pawn is doing.</summary>
        internal static bool CanBeDoctor(Pawn c, Pawn patient, Settings s)
        {
            if (c == null || c == patient || !c.Spawned || c.Downed || c.Dead || c.InMentalState) return false;
            if (c.workSettings == null || !c.workSettings.WorkIsActive(WorkTypeDefOf.Doctor) || c.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) return false;
            if (!c.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) || !c.health.capacities.CapableOf(PawnCapacityDefOf.Moving)) return false;
            if (c.Drafted && !s.RescueDrafted) return false;
            if (!s.RescueLeaveArea && patient.IsForbidden(c)) return false;
            if (ModsConfig.BiotechActive && c.Deathresting) return false;
            if (c.jobs == null || c.CurJob != null && c.CurJob.targetA.Thing == patient) return false;
            if (NeedsCareThemselves(c)) return false;
            return true;
        }

        /// <summary>The doctor is burning or stands next to fire: whatever job they have, they are busy staying alive.</summary>
        private static bool InDanger(Pawn d)
        {
            if (d.IsBurning()) return true;
            Map m = d.Map;
            if (m == null || !d.Position.InBounds(m)) return false;
            return d.Position.GetFirstThing<Fire>(m) != null || Find.TickManager.TicksGame - d.mindState.lastHarmTick < 120;
        }

        /// <summary>
        /// A bleeding, groggy or bedridden colonist is a patient, not a doctor (vanilla's think tree keeps them in bed too). Lenient on
        /// purpose: a tended or tiny wound does not disqualify anybody who is up and about.
        /// </summary>
        internal static bool NeedsCareThemselves(Pawn c)
        {
            if (c.health.hediffSet.BleedRateTotal > 0.01f) return true;
            if (c.health.capacities.GetLevel(PawnCapacityDefOf.Consciousness) < 0.8f) return true;
            return c.InBed() && HealthAIUtility.ShouldSeekMedicalRest(c);
        }

        /// <summary>
        /// May the doctor be pulled off what they are doing? <paramref name="penalty"/> is the extra cost (ticks) the dispatcher adds
        /// for it: nothing for idle doctors, a little for casual jobs, much for sleepers. Never interrupted: rescues, tending,
        /// operations, carrying a pawn, rituals (psychic ones too), firefighting, jobs the game itself does not let the player interrupt.
        /// </summary>
        internal static bool Interruptible(Pawn d, Settings s, bool critical, out int penalty)
        {
            penalty = 0;
            // never pull a doctor out of a ritual or off a carried pawn, even in the tick between two jobs
            if (d.carryTracker?.CarriedThing is Pawn) return false;
            Lord lord = d.GetLord();
            if (lord != null && IsRitualLord(lord.LordJob)) return false;
            Job cj = d.CurJob;
            if (cj == null) return !InDanger(d);
            JobDef jd = cj.def;
            // fleeing and fighting jobs are "idle" in the job defs, but a doctor running from fire or raiders is the last one to send back
            if (jd == JobDefOf.Flee || jd == JobDefOf.FleeAndCower || jd == JobDefOf.FleeAndCowerShort || jd == JobDefOf.Wait_Combat) return false;
            if (jd == JobDefOf.Rescue || jd == JobDefOf.TakeWoundedPrisonerToBed || jd == JobDefOf.Capture || jd == JobDefOf.TendPatient
                || jd == JobDefOf.EscortPrisonerToBed || jd == JobDefOf.Arrest || jd == JobDefOf.Wait_Downed) return false;
            if (cj.bill is Bill_Medical || (cj.bill?.recipe?.IsSurgery ?? false)) return false;
            if (!d.jobs.IsCurrentJobPlayerInterruptible() || jd.forceCompleteBeforeNextJob) return false;
            if (jd.defName == "BeatFire" || jd.defName == "Firefight") return false;
            if (jd.isIdle || d.mindState.IsIdle) return !InDanger(d);                           // free: Wait, wandering, standing about (after all the never-interrupt checks)
            if (!d.Awake())
            {
                if (!critical || !s.RescueWake) return false;
                penalty = 1500;
                return true;
            }
            if (s.RescueInterruptLevel == RescueInterrupt.IdleOnly && !critical) return false;      // critical cases go one level up
            if (!jd.casualInterruptible && !(critical && s.RescueInterruptLevel == RescueInterrupt.AllButSurgery)) return false;
            if (cj.playerForced && !(critical && s.RescueInterruptLevel == RescueInterrupt.AllButSurgery)) return false;
            penalty = 600;
            return true;
        }
    }
}
