// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimWard
{
    /// <summary>
    /// The emergency rescue: every 30 ticks it looks for downed pawns nobody is looking after and orders the nearest fit doctor
    /// (any Doctor priority) to carry them to a bed, or to tend them where they lie when they would bleed out first. Works through
    /// ordered jobs like the old patient rescue, keeps only transient state (nothing is saved, nothing needs removing).
    /// </summary>
    public static class EmergencyRescue
    {
        /// <summary>Set by the "went down" hook so the next tick scans at once.</summary>
        internal static bool Pending;

        /// <summary>How often a vanilla rescue or a floor tend was re-evaluated (bed search and path finding); the cooldown keeps this low.</summary>
        internal static int RethinkCount;

        private sealed class Entry
        {
            public int dispatchedTick = -99999, nextRethinkTick, cooldownUntil, fails, lastMessageTick = -99999, lastEnemyNoteTick = -99999;
            public bool lastWasCarry, handled, tendFirstOrdered;
            public Pawn lastDoctor;
        }

        private static readonly Dictionary<Pawn, Entry> entries = new Dictionary<Pawn, Entry>();
        private static readonly Dictionary<Pawn, int> doctorCooldown = new Dictionary<Pawn, int>();
        private static readonly List<Pawn> downed = new List<Pawn>(), colonists = new List<Pawn>(), used = new List<Pawn>(), drop = new List<Pawn>();
        private static readonly List<(Pawn p, RescueKind kind, int bleed, bool critical, float dist)> order = new List<(Pawn, RescueKind, int, bool, float)>();

        // ---- counters for the diagnosis
        internal static int Dispatched, TendFirstCount, NoBedCount, EnemyNearCount, NoDoctorCount, TendAfterCount;
        internal static readonly List<string> Recent = new List<string>();

        internal static void Reset()
        {
            entries.Clear(); doctorCooldown.Clear(); Pending = false;
        }

        internal static string Summary()
            => "Rescue: dispatched " + Dispatched + ", tend first " + TendFirstCount + ", tend after tuck-in " + TendAfterCount + ", no bed " + NoBedCount
               + ", held back by enemies " + EnemyNearCount + ", no doctor " + NoDoctorCount + ", " + entries.Count + " pawns on the books";

        private static void Note(string line)
        {
            Recent.Insert(0, GenTicks.TicksGame + ": " + line);
            if (Recent.Count > 20) Recent.RemoveAt(20);
        }

        /// <summary>The dispatcher looks after the hospital's own downed patients (the old patient rescue stays only for when it is off).</summary>
        public static bool Handles(Pawn p)
        {
            Settings s = HospitalMod.Settings;
            return s != null && s.RescueOn && s.RescueGuests;
        }

        public static void Kick(Map map) { if (map != null && HospitalMod.Settings != null && HospitalMod.Settings.RescueOn) Pending = true; }

        internal static void TickAll()
        {
            Pending = false;
            Settings s = HospitalMod.Settings;
            if (s == null || !s.RescueOn || Current.ProgramState != ProgramState.Playing) return;
            List<Map> maps = Find.Maps;
            for (int i = 0; i < maps.Count; i++)
            {
                Map m = maps[i];
                if (m?.mapPawns == null || m.mapPawns.FreeColonistsSpawnedCount == 0) continue;
                try { Scan(m, s); }
                catch (Exception e) { Log.ErrorOnce("[RimWard] emergency rescue failed on map " + m.uniqueID + ": " + e, 0x5e5c0e ^ m.uniqueID); }
            }
        }

        private static void Scan(Map map, Settings s)
        {
            int now = GenTicks.TicksGame;
            downed.Clear();
            IReadOnlyList<Pawn> all = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < all.Count; i++) if (all[i].Downed) downed.Add(all[i]);
            colonists.Clear();
            colonists.AddRange(map.mapPawns.FreeColonistsSpawned);
            used.Clear();
            Prune(map, now);

            // ---- tending right after the tuck-in, for patients this dispatcher handled
            if (s.RescueTendAfter) TendAfterTuckIn(map, s, now);

            if (downed.Count == 0) return;
            order.Clear();
            for (int i = 0; i < downed.Count; i++)
            {
                Pawn p = downed[i];
                RescueKind kind = RescueCandidates.KindOf(p, s);
                if (kind == RescueKind.None) continue;
                Entry e = Book(p);
                if (p.Map != map) continue;
                Pawn on = RescueCandidates.HandledBy(map, p, colonists);
                if (on != null)
                {
                    e.handled = true;
                    Rethink(on, p, kind, e, s, now);
                    continue;
                }
                if (now - e.dispatchedTick < 60) continue;                                           // the order has not started yet
                if (e.handled && e.lastWasCarry && now - e.dispatchedTick < 3000) e.fails++;     // the carry ended and they are still on the floor
                e.handled = false;
                if (now < e.cooldownUntil) continue;
                if (kind == RescueKind.Enemy ? RescueCandidates.OtherEnemyNear(p, 40f) : s.RescueDangerRadius > 0f && GenAI.EnemyIsNear(p, s.RescueDangerRadius))
                {
                    EnemyNearCount++;
                    e.cooldownUntil = now + 120;
                    if (now - e.lastEnemyNoteTick > 2500) { e.lastEnemyNoteTick = now; Note(p.LabelShort + ": held back, enemy near"); }
                    continue;
                }
                int bleed = HealthUtility.TicksUntilDeathDueToBloodLoss(p);
                order.Add((p, kind, bleed, RescueTriage.IsCritical(p, s), 0f));
            }
            if (order.Count == 0) return;
            order.Sort((a, b) => a.bleed != b.bleed ? a.bleed.CompareTo(b.bleed) : (a.critical != b.critical ? (a.critical ? -1 : 1) : 0));

            int active = 0;
            for (int i = 0; i < colonists.Count; i++)
            {
                Job j = colonists[i].CurJob;
                if (j != null && j.targetA.Thing is Pawn tp && (j.def == JobDefOf.Rescue || j.def == JobDefOf.TendPatient || j.def == JobDefOf.TakeWoundedPrisonerToBed || j.def == JobDefOf.Capture)
                    && entries.TryGetValue(tp, out Entry te) && te.lastDoctor == colonists[i]) active++;
            }
            foreach (var o in order)
            {
                if (s.RescueMaxConcurrent > 0 && active >= s.RescueMaxConcurrent) break;
                Entry e = Book(o.p);
                Pawn doctor = PickDoctor(map, o.p, o.critical, s, now);
                if (doctor == null)
                {
                    NoDoctorCount++;
                    e.cooldownUntil = now + 120;
                    continue;
                }
                RescuePlan plan = RescueTriage.Decide(doctor, o.p, o.kind, e.fails >= 3, s);
                if (plan.noBed && (plan.waiting || plan.tendFirst) && now - e.lastMessageTick > 2500)   // only when the text is true: wait, or tended where they lie
                {
                    e.lastMessageTick = now;
                    NoBedCount++;
                    Messages.Message((plan.waiting ? "RimWard.Rescue.NoBedWait" : "RimWard.Rescue.NoBed").Translate(o.p.LabelShort), new LookTargets(o.p), MessageTypeDefOf.NegativeEvent, false);
                    Note(o.p.LabelShort + ": no free bed" + (plan.waiting ? ", waiting" : ", tended where they lie"));
                }
                if (plan.job == null) { e.cooldownUntil = now + 120; continue; }
                if (s.RescueLeaveArea) plan.job.ignoreForbidden = true;
                bool ok;
                try { ok = doctor.jobs.TryTakeOrderedJob(plan.job, JobTag.Misc); }
                catch (Exception ex) { Log.ErrorOnce("[RimWard] emergency rescue order failed: " + ex, 0x5e5c0f); ok = false; }
                if (!ok) { doctorCooldown[doctor] = now + 600; e.cooldownUntil = now + 120; continue; }
                used.Add(doctor);
                active++;
                e.dispatchedTick = now; e.lastDoctor = doctor; e.handled = true; e.lastWasCarry = !plan.tendFirst; e.tendFirstOrdered = plan.tendFirst;
                Dispatched++;
                if (plan.tendFirst) TendFirstCount++;
                Note(doctor.LabelShort + " -> " + o.p.LabelShort + ": " + (plan.tendFirst ? "tend where they lie" : plan.job.def.defName) + " (bleed " + (o.bleed == int.MaxValue ? "-" : (o.bleed / 2500f).ToString("0.0") + " h") + ")");
            }
        }

        /// <summary>
        /// Somebody is already on the case. Two corrections: an idle doctor's own (vanilla) rescue of a patient who would bleed out before
        /// the bed is turned into tending first; and a doctor who tended where the patient lay (because it was urgent or there was no bed)
        /// carries them to the bed as soon as that is safe, so the rest of the tending happens there, with the bed's tend quality.
        /// </summary>
        private static void Rethink(Pawn doctor, Pawn patient, RescueKind kind, Entry e, Settings s, int now)
        {
            Job j = doctor.CurJob;
            if (j == null || patient.InBed() || !patient.Spawned || kind == RescueKind.Enemy) return;
            bool vanillaCarry = (j.def == JobDefOf.Rescue || j.def == JobDefOf.TakeWoundedPrisonerToBed) && !j.playerForced;
            bool floorTend = j.def == JobDefOf.TendPatient && e.tendFirstOrdered && e.lastDoctor == doctor;
            if (!vanillaCarry && !floorTend) return;
            if (vanillaCarry && (!s.RescueTendFirst || HealthUtility.TicksUntilDeathDueToBloodLoss(patient) == int.MaxValue)) return;
            if (now - e.dispatchedTick < 90 || now < e.nextRethinkTick) return;
            RethinkCount++;
            e.nextRethinkTick = now + 150;                                   // bed search and path finding are not cheap: look again in 2.5 s, not every scan
            RescuePlan plan = RescueTriage.Decide(doctor, patient, kind, false, s);
            if (plan.job == null || plan.job.def == j.def) return;
            if (vanillaCarry != plan.tendFirst) return;                      // only: carry -> tend, tend -> carry
            if (s.RescueLeaveArea) plan.job.ignoreForbidden = true;
            if (!doctor.jobs.TryTakeOrderedJob(plan.job, JobTag.Misc)) return;
            e.dispatchedTick = now; e.lastDoctor = doctor; e.lastWasCarry = !plan.tendFirst; e.tendFirstOrdered = plan.tendFirst;
            if (plan.tendFirst) TendFirstCount++;
            Note(doctor.LabelShort + " -> " + patient.LabelShort + ": " + (plan.tendFirst ? "tend where they lie first (instead of carrying)" : "bleeding stopped, now the carry"));
        }

        private static Entry Book(Pawn p)
        {
            if (!entries.TryGetValue(p, out Entry e)) entries[p] = e = new Entry();
            return e;
        }

        private static void Prune(Map map, int now)
        {
            drop.Clear();
            foreach (var kv in entries)
                if (kv.Key == null || kv.Key.Discarded || kv.Key.Dead || (!kv.Key.Spawned && now - kv.Value.dispatchedTick > 6000))
                    drop.Add(kv.Key);
            foreach (Pawn p in drop) entries.Remove(p);
            drop.Clear();
            foreach (var kv in doctorCooldown) if (kv.Key == null || kv.Key.Discarded || now >= kv.Value) drop.Add(kv.Key);
            foreach (Pawn p in drop) doctorCooldown.Remove(p);
        }

        /// <summary>The cheapest fit doctor: walking time plus a penalty for what they would drop, skilled ones a little cheaper.</summary>
        private static Pawn PickDoctor(Map map, Pawn patient, bool critical, Settings s, int now)
        {
            Pawn best = null;
            float bestCost = float.MaxValue;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn c = colonists[i];
                if (used.Contains(c)) continue;
                if (doctorCooldown.TryGetValue(c, out int until) && now < until) continue;
                if (!RescueCandidates.CanBeDoctor(c, patient, s)) continue;
                if (!RescueCandidates.Interruptible(c, s, critical, out int penalty)) continue;
                float cost = c.Position.DistanceTo(patient.Position) * c.TicksPerMoveCardinal + penalty - c.skills.GetSkill(SkillDefOf.Medicine).Level * 20f;
                if (cost >= bestCost) continue;
                if (s.RescueDangerRadius > 0f && GenAI.EnemyIsNear(c, 15f)) continue;
                if (!c.CanReserveAndReach(patient, PathEndMode.OnCell, Danger.Deadly)) { doctorCooldown[c] = now + 600; continue; }
                best = c; bestCost = cost;
            }
            return best;
        }

        /// <summary>A patient this dispatcher carried (or found) is in a bed and still needs tending: the nearest free doctor does it now.</summary>
        private static void TendAfterTuckIn(Map map, Settings s, int now)
        {
            drop.Clear();
            foreach (var kv in entries)
            {
                Pawn p = kv.Key;
                Entry e = kv.Value;
                if (p == null || !p.Spawned || p.Map != map || !p.InBed() || now - e.dispatchedTick > 6000) continue;
                if (!p.health.HasHediffsNeedingTend()) { if (now - e.dispatchedTick > 300) drop.Add(p); continue; }
                bool someone = false;
                for (int i = 0; i < colonists.Count && !someone; i++) someone = colonists[i].CurJobDef == JobDefOf.TendPatient && colonists[i].CurJob.targetA.Thing == p;
                if (someone) continue;
                if (now < e.cooldownUntil) continue;
                bool critical = RescueTriage.IsCritical(p, s);
                Pawn doctor = PickDoctor(map, p, critical, s, now);
                if (doctor == null) { e.cooldownUntil = now + 120; continue; }
                Job job = RescueTriage.TendJob(doctor, p);
                if (s.RescueLeaveArea) job.ignoreForbidden = true;
                if (doctor.jobs.TryTakeOrderedJob(job, JobTag.Misc))
                {
                    used.Add(doctor); e.lastDoctor = doctor; e.dispatchedTick = now; e.lastWasCarry = false;
                    TendAfterCount++;
                    Note(doctor.LabelShort + " -> " + p.LabelShort + ": tend after tuck-in");
                }
                else { doctorCooldown[doctor] = now + 600; e.cooldownUntil = now + 120; }
            }
            foreach (Pawn p in drop) entries.Remove(p);
            drop.Clear();
        }
    }

    /// <summary>
    /// Vanilla's own rescue (idle doctors, and the player's "Rescue" order) asks WantsToBeRescued, which only knows the ideology rituals.
    /// With the emergency rescue on, a downed pawn held by one of the player's psychic rituals does not want rescuing either, exactly as
    /// vanilla treats an ideology ritual's downed role. Section off: vanilla unchanged. Losing this patch brings back only vanilla's old gap.
    /// </summary>
    [HarmonyPatch(typeof(HealthAIUtility), nameof(HealthAIUtility.WantsToBeRescued))]
    internal static class RitualRescuePatch
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn pawn, ref bool __result)
        {
            if (!__result) return;
            try
            {
                Settings s = HospitalMod.Settings;
                if (s != null && s.RescueOn && RescueCandidates.HeldByRitual(pawn)) __result = false;
            }
            catch { /* vanilla answer stands */ }
        }
    }

    /// <summary>Optional: a pawn that goes down asks for a scan at once instead of waiting for the next 30-tick beat. Losing this patch loses only that head start.</summary>
    [HarmonyPatch(typeof(Pawn_HealthTracker), "MakeDowned")]
    internal static class RescueKickPatch
    {
        private static readonly AccessTools.FieldRef<Pawn_HealthTracker, Pawn> PawnField = AccessTools.FieldRefAccess<Pawn_HealthTracker, Pawn>("pawn");

        [HarmonyPostfix]
        private static void Postfix(Pawn_HealthTracker __instance)
        {
            try { EmergencyRescue.Kick(PawnField(__instance)?.Map); } catch { /* the 30-tick beat still finds them */ }
        }
    }
}
