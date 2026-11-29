// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
using RimWorld;
using Verse;
using Verse.AI;

namespace RimWard
{
    /// <summary>The decision for one patient and one doctor: carry first, or tend where they lie first.</summary>
    internal struct RescuePlan
    {
        public Job job;
        public bool tendFirst;
        public bool noBed;
        public bool waiting;          // no bed and the setting says "wait": nobody touches them
        public Building_Bed bed;
    }

    internal static class RescueTriage
    {
        /// <summary>Slack (ticks) between the patient's bleed-out time and the estimated end of the carry before tending comes first.</summary>
        internal const int Margin = 1500;

        /// <summary>A carrier walks at 0.6 of their speed (Pawn.TicksPerMove), so the carry leg takes this much longer than the plain path cost.</summary>
        internal const float CarrySlowdown = 1f / 0.6f;

        /// <summary>Would the patient bleed out before the carry is done? <paramref name="walkTo"/> to the patient, <paramref name="walkCarry"/> (plain path cost) to the bed.</summary>
        internal static bool TendFirstNeeded(int bleed, float walkTo, float walkCarry)
            => bleed < int.MaxValue && bleed < walkTo + walkCarry * CarrySlowdown + 120f + Margin;

        internal static bool IsCritical(Pawn p, Settings s)
        {
            if (HealthUtility.TicksUntilDeathDueToBloodLoss(p) < s.RescueCriticalHours * 2500f) return true;
            if (p.IsBurning()) return true;
            return Severity(p, HediffDefOf.Hypothermia) > 0.4f || Severity(p, HediffDefOf.Heatstroke) > 0.4f;
        }

        private static float Severity(Pawn p, HediffDef d) => d == null ? 0f : (p.health.hediffSet.GetFirstHediffOfDef(d)?.Severity ?? 0f);

        /// <summary>Ticks the doctor needs to walk to the patient (path cost; a straight-line guess when there is no path).</summary>
        internal static float WalkCost(Pawn doctor, IntVec3 from, IntVec3 to)
        {
            try
            {
                using (PawnPath path = doctor.Map.pathFinder.FindPathNow(from, to, doctor, null, PathEndMode.Touch))
                    if (path != null && path.Found) return path.TotalCost;
            }
            catch { /* fall through to the estimate */ }
            return from.DistanceTo(to) * doctor.TicksPerMoveCardinal * 1.3f;
        }

        internal static Job TendJob(Pawn doctor, Pawn patient)
        {
            Thing med = HealthAIUtility.FindBestMedicine(doctor, patient);
            if (med != null && med.SpawnedParentOrMe != med) return JobMaker.MakeJob(JobDefOf.TendPatient, patient, med, med.SpawnedParentOrMe);
            if (med != null) return JobMaker.MakeJob(JobDefOf.TendPatient, patient, med);
            return JobMaker.MakeJob(JobDefOf.TendPatient, patient);
        }

        internal static RescuePlan Decide(Pawn doctor, Pawn patient, RescueKind kind, bool forceTend, Settings s)
        {
            var plan = new RescuePlan();
            int bleed = HealthUtility.TicksUntilDeathDueToBloodLoss(patient);
            bool needsTend = patient.health.HasHediffsNeedingTend();
            bool canTend = needsTend && kind != RescueKind.Enemy;
            bool urgent = bleed < 6000 || IsCritical(patient, s);
            Building_Bed bed = RescueBeds.Find(patient, doctor, kind, urgent);
            if (bed != null && !doctor.CanReserveAndReach(bed, PathEndMode.OnCell, Danger.Deadly)) bed = null;
            plan.bed = bed;
            if (bed != null && !patient.CanReserve(bed)) bed = plan.bed = null;
            if (bed == null)
            {
                plan.noBed = true;
                if (canTend && s.RescueNoBed == NoBedAction.TendWhereTheyLie) { plan.job = TendJob(doctor, patient); plan.tendFirst = true; }
                else plan.waiting = s.RescueNoBed == NoBedAction.Wait;
                return plan;
            }
            if (canTend && (forceTend || (s.RescueTendFirst && TendFirstNeeded(bleed, WalkCost(doctor, doctor.Position, patient.Position), WalkCost(doctor, patient.Position, bed.Position)))))
            {
                plan.job = TendJob(doctor, patient);
                plan.tendFirst = true;
                return plan;
            }
            Job job;
            if (kind == RescueKind.Prisoner) job = JobMaker.MakeJob(JobDefOf.TakeWoundedPrisonerToBed, patient, bed);
            else if (kind == RescueKind.Enemy) job = JobMaker.MakeJob(JobDefOf.Capture, patient, bed);
            else job = JobMaker.MakeJob(JobDefOf.Rescue, patient, bed);
            job.count = 1;
            plan.job = job;
            return plan;
        }
    }
}
