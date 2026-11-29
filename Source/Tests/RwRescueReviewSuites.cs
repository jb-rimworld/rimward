// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
#if JB_TESTS
// rw.rescue.review: regression tests for the findings of the independent review of 29.11.2026 (F1-F8, F10). JB_TESTS only.
using System.Collections.Generic;
using System.Linq;
using JBFramework.Testing;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimWard.Tests
{
    sealed class RescueReviewSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.review";
        public override int MaxTicks => 9000;

        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;

            // ---- F1: a fleeing, fighting or burning doctor is never pulled off, an idle one is free
            RescueT.Begin(t, 2);
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            Pawn other = RescueT.Victim(map, RescueT.At(map, -6, 4), 0);
            IntVec3 away = RescueT.At(map, 12, 6);
            foreach (JobDef jd in new[] { JobDefOf.Flee, JobDefOf.FleeAndCower, JobDefOf.Wait_Combat })
            {
                Job j = JobMaker.MakeJob(jd, jd == JobDefOf.Wait_Combat ? (LocalTargetInfo)doc : (LocalTargetInfo)away);
                j.expiryInterval = 600;
                doc.jobs.StartJob(j, JobCondition.InterruptForced);
                bool ok = RescueCandidates.Interruptible(doc, RwT.S, true, out int pen);
                t.Check(doc.CurJobDef == jd && !ok, "F1: a doctor in " + jd.defName + " is not interruptible, not even for a critical case (job " + doc.CurJobDef?.defName + ", " + ok + ")");
            }
            Job wait = JobMaker.MakeJob(JobDefOf.Wait, 600);
            doc.jobs.StartJob(wait, JobCondition.InterruptForced);
            t.Check(doc.CurJobDef == JobDefOf.Wait && RescueCandidates.Interruptible(doc, RwT.S, false, out int pen0) && pen0 == 0, "F1: a doctor who just stands about is free (penalty 0)");
            Fire fire = (Fire)ThingMaker.MakeThing(ThingDefOf.Fire);
            GenSpawn.Spawn(fire, doc.Position, map);
            RwT.Spawned.Add(fire);
            t.Check(!RescueCandidates.Interruptible(doc, RwT.S, true, out _), "F1: standing in fire the doctor keeps looking after themselves");
            fire.Destroy();
            RescueT.End(map);

            // ---- F2: a bleeding doctor is a patient, not a doctor
            RescueT.Begin(t, 2);
            doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            other = RescueT.Victim(map, RescueT.At(map, -6, 4), 0);
            t.Check(RescueCandidates.CanBeDoctor(doc, other, RwT.S), "F2: a healthy colonist is a doctor");
            foreach (BodyPartRecord bp in doc.RaceProps.body.AllParts.Where(b => b.def.defName == "Arm"))
                doc.TakeDamage(new DamageInfo(DamageDefOf.Cut, 9f, 999f, -1f, null, bp));
            t.Check(doc.health.hediffSet.BleedRateTotal > 0.01f && !RescueCandidates.CanBeDoctor(doc, other, RwT.S), "F2: a bleeding colonist is not (bleed " + doc.health.hediffSet.BleedRateTotal.ToString("0.00") + ")");
            int disp0 = EmergencyRescue.Dispatched, w2 = 0;
            while (w2 < 240 && doc.health.hediffSet.BleedRateTotal > 0.01f) { yield return 10; w2 += 10; }
            t.Check(EmergencyRescue.Dispatched == disp0 && w2 >= 60, "F2: and while they bleed (" + w2 + " ticks) the dispatcher does not send them (" + (EmergencyRescue.Dispatched - disp0) + " orders)");
            RescueT.End(map);

            // ---- F3: no "nobody touches them" message for somebody with nothing to tend (setting: tend where they lie)
            RescueT.Begin(t, 0);
            doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            Pawn calm = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            foreach (Hediff h in calm.health.hediffSet.hediffs.Where(h => h is Hediff_Injury).ToList()) calm.health.RemoveHediff(h);
            int msgs0 = EmergencyRescue.NoBedCount, w3 = 0;
            bool still = true;
            while (w3 < 400) { yield return 10; w3 += 10; if (!calm.Downed || calm.health.HasHediffsNeedingTend()) { still = false; break; } }
            t.Check(still, "F3: the pawn stays down with nothing to tend (" + w3 + " ticks; downed " + calm.Downed + ", needs tend: " + string.Join(",", calm.health.hediffSet.hediffs.Where(h => h.TendableNow()).Select(h => h.def.defName)) + ")");
            t.Check(EmergencyRescue.NoBedCount == msgs0, "F3: no no-bed message for them (" + (EmergencyRescue.NoBedCount - msgs0) + ")");
            RescueT.End(map);

            // ---- F4: a vanilla carry is re-evaluated every 150 ticks at most, not every 30-tick scan
            RescueT.Begin(t, 1);
            doc = RescueT.Doctor(map, RescueT.At(map, 14, 0), 2);
            Pawn v = RescueT.Victim(map, RescueT.At(map, -14, 3), 20000);
            yield return 5;
            Building_Bed bed = RescueBeds.Find(v, doc, RescueKind.Colonist, false);
            t.Check(bed != null, "F4: a bed to carry to");
            if (bed != null)
            {
                Job carry = JobMaker.MakeJob(JobDefOf.Rescue, v, bed);
                carry.count = 1;
                doc.jobs.StartJob(carry, JobCondition.InterruptForced);
                int r0 = EmergencyRescue.RethinkCount, s0 = RwT.Now;
                while (RwT.Now - s0 < 900 && RescueT.On(doc, v) && !v.InBed()) yield return 10;
                int el = RwT.Now - s0, n = EmergencyRescue.RethinkCount - r0;
                t.Note("F4: " + n + " evaluations in " + el + " ticks");
                t.Check(el >= 300 && n >= 1 && n <= el / 150 + 2, "F4: " + n + " evaluations in " + el + " ticks (at most " + (el / 150 + 2) + ", every scan would be " + el / 30 + ")");
            }
            RescueT.End(map);

            // ---- F5: the urgent bed choice counts the doctor's carrying pace, not the patient's crawl
            RescueT.Begin(t, 0);
            doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            float perCell = doc.TicksPerMoveCardinal * RescueTriage.CarrySlowdown;
            float cells = 600f / perCell;
            t.Check(RescueBeds.BestIsWorthIt(cells * 0.9f, doc) && !RescueBeds.BestIsWorthIt(cells * 1.2f, doc), "F5: the tolerance is " + cells.ToString("0.0") + " cells at the doctor's pace (" + perCell.ToString("0.0") + " ticks per cell)");
            Pawn crawler = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            t.Check(cells > 4f && crawler.TicksPerMoveCardinal * 1f > doc.TicksPerMoveCardinal, "F5: the downed pawn's own pace is slower than the doctor's, so the old tolerance was shorter (" + crawler.TicksPerMoveCardinal + " vs " + doc.TicksPerMoveCardinal + ")");
            RescueT.End(map);

            // ---- F6: the carry leg is 1/0.6 slower
            t.Check(System.Math.Abs(RescueTriage.CarrySlowdown - 1f / 0.6f) < 0.001f, "F6: the carry slowdown is 1/0.6");
            t.Check(RescueTriage.TendFirstNeeded(5000, 500f, 2000f), "F6: 5000 ticks to live, 500 walk + 2000 carry: tend first (the carry takes 3333, the old 1.35 said 2700)");
            t.Check(!RescueTriage.TendFirstNeeded(6000, 500f, 2000f) && !RescueTriage.TendFirstNeeded(int.MaxValue, 500f, 2000f), "F6: enough time or no bleeding: carry first");

            // ---- F10: the text of "Idle only" says what the code does (critical cases still pull casual jobs)
            string desc = "RimWard.Setting.rw.rescue.interrupt.Desc".Translate().ToString();
            t.Check(desc.Contains("critical") || desc.Contains("kritisch"), "F10: the setting text names the critical-case exception (" + desc.Substring(0, System.Math.Min(80, desc.Length)) + ")");

            // ---- F8: the Inbox counts the beds Accept can use (reserve left out)
            RescueT.Begin(t, 2);
            HospitalMap comp = RwT.Comp(map);
            RwT.K.Set(Keys.RescueReserveBeds, 1f);
            Pawn guest = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            comp.Patients[guest] = new PatientData();
            t.Check(comp.FreeMedicalBeds() == 1 && comp.FreeForIntake() == 0, "F8: 2 beds, 1 patient, 1 reserved: one free bed, none for intake (" + comp.FreeMedicalBeds() + "/" + comp.FreeForIntake() + ")");
            t.Check(MainTabInbox.Free(comp) == 0, "F8: the Inbox shows no usable bed, so Accept is not offered as possible");
            comp.Patients.Remove(guest);
            RescueT.End(map);
        }
    }

    /// <summary>Test door to the Inbox page's bed count.</summary>
    internal static class MainTabInbox
    {
        internal static int Free(HospitalMap comp) => RimWard.MainTab.InboxPage.FreeBeds(comp);
    }
}
#endif
