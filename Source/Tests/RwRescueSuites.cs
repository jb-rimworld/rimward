// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
#if JB_TESTS
// rw.rescue.*: the emergency rescue with real downed pawns, real doctors and real bleeding (RimWard 2.1). Every suite builds its own little
// world (doctors with chosen work priorities, victims who bleed, beds), lets the game run and asserts what the pawns really do.
// Compiled only with -p:JBTests=true; never part of a release DLL.
using System;
using System.Collections.Generic;
using System.Linq;
using JBFramework;
using JBFramework.Testing;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RimWard.Tests
{
    internal static class RescueT
    {
        internal static readonly List<Pawn> Made = new List<Pawn>();
        internal static readonly List<Zone> Zones = new List<Zone>();
        internal static readonly List<Area> Areas = new List<Area>();
        private static readonly Dictionary<Pawn, int> savedDoctor = new Dictionary<Pawn, int>();
        private static readonly Dictionary<string, float> savedKeys = new Dictionary<string, float>();
        private static bool sectionWas = true;
        private static readonly string[] RescueKeys =
        {
            Keys.RescueColonists, Keys.RescueGuests, Keys.RescuePrisoners, Keys.RescueEnemies, Keys.RescueAnimals, Keys.RescueInterrupt, Keys.RescueDrafted,
            Keys.RescueWake, Keys.RescueLeaveArea, Keys.RescueMaxConcurrent, Keys.RescueDanger, Keys.RescueTendFirst, Keys.RescueCriticalHours,
            Keys.RescueTendAfter, Keys.RescueNoBed, Keys.RescueReserveBeds,
        };

        internal static Map Map;
        private static bool manualWas;

        /// <summary>A quiet hospital: <paramref name="beds"/> patient beds, the colonists of the test game switched off as doctors, every rescue setting at its default.</summary>
        internal static void Begin(TestContext t, int beds)
        {
            Map = t.Map;
            // the work priorities 1-4 only mean something with manual priorities (as Julius plays); otherwise every active type counts the same
            manualWas = Find.PlaySettings.useWorkPriorities;
            Find.PlaySettings.useWorkPriorities = true;
            savedKeys.Clear();
            foreach (string k in RescueKeys) savedKeys[k] = RwT.K.Get(k);
            sectionWas = RwT.K.On(Sections.Rescue);
            RwT.SetUp(t, beds, 0);
            RwT.K.Current.SetSection(Sections.Rescue, true);
            RwT.K.Set(Keys.RescueColonists, true); RwT.K.Set(Keys.RescueGuests, true); RwT.K.Set(Keys.RescuePrisoners, true);
            RwT.K.Set(Keys.RescueEnemies, false); RwT.K.Set(Keys.RescueAnimals, false);
            RwT.K.Set(Keys.RescueInterrupt, (float)(int)RescueInterrupt.Casual);
            RwT.K.Set(Keys.RescueDrafted, false); RwT.K.Set(Keys.RescueWake, true); RwT.K.Set(Keys.RescueLeaveArea, true);
            RwT.K.Set(Keys.RescueMaxConcurrent, 0f); RwT.K.Set(Keys.RescueDanger, 25f); RwT.K.Set(Keys.RescueTendFirst, true);
            RwT.K.Set(Keys.RescueCriticalHours, 18f); RwT.K.Set(Keys.RescueTendAfter, true);
            RwT.K.Set(Keys.RescueNoBed, (float)(int)NoBedAction.TendWhereTheyLie); RwT.K.Set(Keys.RescueReserveBeds, 0f);
            savedDoctor.Clear();
            foreach (Pawn c in Map.mapPawns.FreeColonistsSpawned.ToList())
            {
                if (c.workSettings == null) continue;
                savedDoctor[c] = c.workSettings.GetPriority(WorkTypeDefOf.Doctor);
                if (!c.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) c.workSettings.SetPriority(WorkTypeDefOf.Doctor, 0);
            }
            EmergencyRescue.Reset();
        }

        internal static void End(Map map)
        {
            foreach (var kv in savedDoctor) if (kv.Key != null && !kv.Key.Dead && kv.Key.workSettings != null && !kv.Key.WorkTypeIsDisabled(WorkTypeDefOf.Doctor)) kv.Key.workSettings.SetPriority(WorkTypeDefOf.Doctor, kv.Value);
            savedDoctor.Clear();
            foreach (Pawn p in Made.ToList()) Discard(p);
            Made.Clear();
            foreach (Zone z in Zones) { try { z.Delete(); } catch { /* already gone */ } }
            Zones.Clear();
            foreach (Area a in Areas) { try { a.Delete(); } catch { /* already gone */ } }
            Areas.Clear();
            foreach (IntVec3 c in roofed) map.roofGrid.SetRoof(c, null);
            roofed.Clear();
            RestoreRelations();
            foreach (var kv in savedKeys) RwT.K.Set(kv.Key, kv.Value);
            RwT.K.Current.SetSection(Sections.Rescue, sectionWas);
            Find.PlaySettings.useWorkPriorities = manualWas;
            RwT.CleanUp(map);
            EmergencyRescue.Reset();
        }

        internal static void Discard(Pawn p)
        {
            if (p == null || p.Discarded) return;
            try
            {
                p.GetLord()?.RemovePawn(p);
                if (p.Dead && p.Corpse != null && !p.Corpse.Destroyed) p.Corpse.Destroy(DestroyMode.Vanish);
                if (p.Spawned) p.DeSpawn();
                p.holdingOwner?.Remove(p);
                if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemovePawn(p);
                if (!p.Discarded) Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard);
            }
            catch (Exception e) { Log.Warning("[JBTEST] rescue test could not discard " + p.LabelShort + ": " + e.Message); }
        }

        internal static IntVec3 At(Map map, int dx, int dz)
        {
            IntVec3 c = CellFinder.StandableCellNear(TestCells.Anchor(map) + new IntVec3(dx, 0, dz), map, 4f);
            return c.IsValid ? c : TestCells.Anchor(map);
        }

        private static Pawn NewColonist(Map map, IntVec3 at)
        {
            Pawn p = null;
            for (int i = 0; i < 12; i++)
            {
                p = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
                if (!p.WorkTypeIsDisabled(WorkTypeDefOf.Doctor) && !p.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)
                    && p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation)) break;
                Discard(p);
                p = null;
            }
            if (p == null) return null;
            GenSpawn.Spawn(p, at, map);
            Made.Add(p);
            p.workSettings.EnableAndInitialize();
            foreach (WorkTypeDef w in DefDatabase<WorkTypeDef>.AllDefsListForReading) if (!p.WorkTypeIsDisabled(w)) p.workSettings.SetPriority(w, 0);
            p.skills.GetSkill(SkillDefOf.Medicine).Level = 8;
            for (int h = 0; h < 24; h++) p.timetable?.SetAssignment(h, TimeAssignmentDefOf.Anything);
            Calm(p);
            return p;
        }

        internal static void Calm(Pawn p)
        {
            if (p.needs == null) return;
            if (p.needs.rest != null) p.needs.rest.CurLevel = 1f;
            if (p.needs.food != null) p.needs.food.CurLevel = 1f;
            if (p.needs.joy != null) p.needs.joy.CurLevel = 1f;
            if (p.needs.mood != null) p.needs.mood.CurLevel = 1f;
        }

        /// <summary>A colonist with Doctor work at <paramref name="doctorPriority"/> (Medicine 8) and other work as given; nothing else switched on.</summary>
        internal static Pawn Doctor(Map map, IntVec3 at, int doctorPriority, params (WorkTypeDef work, int priority)[] other)
        {
            Pawn p = NewColonist(map, at);
            if (p == null) return null;
            p.workSettings.SetPriority(WorkTypeDefOf.Doctor, doctorPriority);
            foreach (var o in other) if (!p.WorkTypeIsDisabled(o.work)) p.workSettings.SetPriority(o.work, o.priority);
            return p;
        }

        /// <summary>A downed colonist (anesthetic) with wounds; <paramref name="bleedTicks"/> above 0 makes them bleed out in about that many ticks.</summary>
        internal static Pawn Victim(Map map, IntVec3 at, int bleedTicks)
        {
            Pawn v = NewColonist(map, at);
            if (v == null) return null;
            Hurt(v, bleedTicks);
            return v;
        }

        /// <summary>Wounds (and for <paramref name="bleedTicks"/> above 0 bleeding that kills in about that long) plus anesthetic, so the pawn is down and stays down.</summary>
        internal static void Hurt(Pawn v, int bleedTicks)
        {
            v.health.AddHediff(DefDatabase<HediffDef>.GetNamed("Anesthetic"));
            var limbs = v.RaceProps.body.AllParts.Where(bp => bp.def.defName == "Arm").ToList();
            if (bleedTicks > 0)
            {
                for (int round = 0; round < 1; round++)
                    foreach (BodyPartRecord bp in limbs)
                        v.TakeDamage(new DamageInfo(DamageDefOf.Cut, 9f, 999f, -1f, null, bp));
                float rate = v.health.hediffSet.BleedRateTotal;
                float sev = 1f - bleedTicks * rate / 60000f;
                if (sev > 0.02f)
                {
                    Hediff bl = v.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.BloodLoss) ?? v.health.AddHediff(HediffDefOf.BloodLoss);
                    bl.Severity = Math.Min(0.985f, sev);
                }
            }
            else
            {
                BodyPartRecord torso = v.RaceProps.body.corePart;
                v.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 6f, 999f, -1f, null, torso));
            }
        }

        internal static string Describe(Pawn v)
            => (v.Dead ? "dead" : "alive") + ", bed " + v.InBed() + ", bleed " + (v.Dead ? "-" : Bleed(v).ToString()) + ", needs tend: "
               + string.Join(",", v.health.hediffSet.hediffs.Where(h => h.TendableNow()).Select(h => h.def.defName + " " + h.Severity.ToString("0.0")))
               + ", job of the doctors: " + string.Join("/", Map.mapPawns.FreeColonistsSpawned.Select(c => c.CurJobDef?.defName ?? "-"));

        internal static int Bleed(Pawn v) => HealthUtility.TicksUntilDeathDueToBloodLoss(v);

        internal static bool On(Pawn d, Pawn v) => d != null && d.CurJob != null && d.CurJob.targetA.Thing == v
            && (d.CurJobDef == JobDefOf.Rescue || d.CurJobDef == JobDefOf.TendPatient || d.CurJobDef == JobDefOf.TakeWoundedPrisonerToBed || d.CurJobDef == JobDefOf.Capture);

        internal static Pawn Handler(IEnumerable<Pawn> docs, Pawn v) => docs.FirstOrDefault(d => On(d, v));

        internal static List<Pawn> Handlers(IEnumerable<Pawn> docs, Pawn v) => docs.Where(d => On(d, v)).ToList();

        /// <summary>Stock to haul far away from the doctor's feet: a stockpile and many loose stacks. Doctors with Hauling work have plenty to do.</summary>
        internal static bool HaulWork(Map map)
        {
            if (!TestCells.TryFindFreeRect(map, 5, 5, out CellRect r, 14)) return false;
            Zone_Stockpile z = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
            map.zoneManager.RegisterZone(z);
            foreach (IntVec3 c in r) z.AddCell(c);
            Zones.Add(z);
            int n = 0;
            for (int i = 0; i < 1200 && n < 90; i++)
            {
                IntVec3 c = CellFinder.RandomClosewalkCellNear(TestCells.Anchor(map), map, 18);
                if (!c.IsValid || r.Contains(c) || c.GetFirstItem(map) != null || c.GetFirstBuilding(map) != null) continue;
                Thing th = ThingMaker.MakeThing(ThingDefOf.WoodLog);
                th.stackCount = 10;
                GenSpawn.Spawn(th, c, map);
                RwT.Spawned.Add(th);
                n++;
            }
            return n >= 40;
        }

        internal static bool Hauling(Pawn d) => d.CurJob != null && (d.CurJobDef == JobDefOf.HaulToCell || d.CurJobDef == JobDefOf.HaulToContainer || d.CurJobDef == JobDefOf.HaulToTransporter);

        private static readonly List<(Faction a, Faction b, FactionRelationKind was)> relations = new List<(Faction, Faction, FactionRelationKind)>();

        /// <summary>A humanlike faction that is hostile to the colony (made so for the test, put back by <see cref="End"/>).</summary>
        internal static Faction Hostile()
        {
            Faction player = Faction.OfPlayer;
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => !x.IsPlayer && !x.defeated && !x.def.hidden && x.def.humanlikeFaction && x.HostileTo(player));
            if (f != null) return f;
            f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => !x.IsPlayer && !x.defeated && !x.def.hidden && x.def.humanlikeFaction && !x.def.permanentEnemy);
            if (f == null) return null;
            FactionRelation r1 = f.RelationWith(player), r2 = player.RelationWith(f);
            relations.Add((f, player, r1.kind));
            r1.kind = FactionRelationKind.Hostile; r2.kind = FactionRelationKind.Hostile;
            return f;
        }

        internal static void RestoreRelations()
        {
            foreach (var r in relations) { r.a.RelationWith(r.b).kind = r.was; r.b.RelationWith(r.a).kind = r.was; }
            relations.Clear();
        }

        /// <summary>Roof and walls of a small room so the game sees a real room (prison cells need one).</summary>
        internal static void Roof(Map map, CellRect r)
        {
            foreach (IntVec3 c in r) { map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed); roofed.Add(c); }
        }

        private static readonly List<IntVec3> roofed = new List<IntVec3>();

        internal static Building_Bed Bed(Pawn p) => p.CurrentBed();
    }

    /// <summary>
    /// rw.rescue.baseline (case 1): what vanilla does and what the emergency rescue does. Switched off, a doctor with Doctor work at 4 and
    /// Hauling at 1 hauls while a bleeding colonist dies; switched on, the same doctor drops the logs and the colonist lives.
    /// </summary>
    sealed class RescueBaselineSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.baseline";
        public override int MaxTicks => 14000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 1);
            t.Check(RescueT.HaulWork(map), "a stockpile and stacks of wood to haul");
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 4, (WorkTypeDefOf.Hauling, 1));
            t.Check(doc != null, "a doctor with Doctor 4 and Hauling 1");
            RwT.K.Current.SetSection(Sections.Rescue, false);
            Pawn v = RescueT.Victim(map, RescueT.At(map, -6, 4), 3000);
            yield return 5;
            t.Check(v.Downed, "the victim is down");
            int start = RwT.Now, bleed0 = RescueT.Bleed(v);
            t.Note("victim bleeds out in " + bleed0 + " ticks (asked for 3000)");
            t.Check(bleed0 > 1500 && bleed0 < 4500, "the bleeding is as designed (" + bleed0 + " ticks)");
            bool hauled = false, everOn = false;
            int firstOn = -1;
            while (RwT.Now - start < 3600 && !v.Dead)
            {
                yield return 60;
                hauled |= RescueT.Hauling(doc);
                if (firstOn < 0 && RescueT.On(doc, v)) { firstOn = RwT.Now - start; t.Note("t+" + firstOn + ": the doctor's job is " + doc.CurJobDef?.defName + " on the victim; " + RescueT.Describe(v)); }
                everOn |= RescueT.On(doc, v);
            }
            t.Check(hauled, "vanilla: the doctor hauls (Hauling outranks Doctor work)");
            t.Check(firstOn < 0 || firstOn > 1500, "section OFF: nobody rescues or tends the victim in the first 1500 ticks" + (everOn ? " (vanilla gets round to it at t+" + firstOn + ")" : ""));
            t.Check(v.Dead, "section OFF: the colonist bleeds to death, as in vanilla");
            RescueT.Discard(v);

            // the same again with the emergency rescue on
            RwT.K.Current.SetSection(Sections.Rescue, true);
            Pawn w = RescueT.Victim(map, RescueT.At(map, -6, 4), 0);
            yield return 5;
            t.Check(w.Downed && w.health.HasHediffsNeedingTend(), "second victim: down, wounded");
            int s2 = RwT.Now, waited = 0;
            while (!RescueT.On(doc, w) && waited < 150) { yield return 10; waited += 10; }
            t.Check(RescueT.On(doc, w) && doc.CurJobDef == JobDefOf.Rescue, "section ON: the hauling doctor is on the Rescue job within " + waited + " ticks (" + doc.CurJobDef?.defName + ")");
            while (!w.InBed() && RwT.Now - s2 < 3000) yield return 60;
            t.Check(w.InBed(), "and the victim lies in a bed within " + (RwT.Now - s2) + " ticks");
            int s3 = RwT.Now;
            while (w.health.HasHediffsNeedingTend() && RwT.Now - s3 < 1500) yield return 60;
            t.Check(!w.health.HasHediffsNeedingTend() && !w.Dead, "and is tended right after the tuck-in (" + (RwT.Now - s3) + " ticks)");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.priority (case 2): the work priority does not matter, the nearest free doctor goes; nobody else touches the patient.</summary>
    sealed class RescuePrioritySuite : KitTestSuite
    {
        public override string Name => "rw.rescue.priority";
        public override int MaxTicks => 6000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            IntVec3 vc = RescueT.At(map, 0, 0);
            // all three are busy hauling (Hauling 1): vanilla would not send any of them, the dispatcher picks by distance
            t.Check(RescueT.HaulWork(map), "stock to haul");
            Pawn near = RescueT.Doctor(map, RescueT.At(map, 6, 0), 4, (WorkTypeDefOf.Hauling, 1));
            Pawn mid = RescueT.Doctor(map, RescueT.At(map, 22, 0), 2, (WorkTypeDefOf.Hauling, 1));
            Pawn far = RescueT.Doctor(map, RescueT.At(map, -24, 4), 3, (WorkTypeDefOf.Hauling, 1));
            t.Check(near != null && mid != null && far != null, "three doctors with Doctor 4, 2 and 3");
            var docs = new[] { near, mid, far };
            int hw = 0;
            while (!docs.All(RescueT.Hauling) && hw < 600) { yield return 20; hw += 20; }   // an idle doctor would cost less than a hauling one: wait until all haul
            t.Check(docs.All(RescueT.Hauling), "all three are hauling (" + hw + " ticks)");
            Pawn v = RescueT.Victim(map, vc, 0);
            yield return 5;
            int w = 0;
            while (RescueT.Handler(docs, v) == null && w < 150) { yield return 10; w += 10; }
            Pawn h = RescueT.Handler(docs, v);
            t.Note("handler " + h?.LabelShort + ", distances " + string.Join("/", docs.Select(d => (int)d.Position.DistanceTo(v.Position))));
            t.Check(h == near, "the nearest doctor (priority 4, the lowest) goes, not the one with priority 2 (" + h?.LabelShort + ")");
            yield return 60;
            t.Check(RescueT.Handlers(docs, v).Count == 1, "exactly one doctor is on the patient (" + RescueT.Handlers(docs, v).Count + ")");
            int s = RwT.Now;
            bool strangers = false;
            while (!v.InBed() && RwT.Now - s < 3000) { yield return 30; strangers |= RescueT.On(mid, v) || RescueT.On(far, v); }
            t.Check(v.InBed(), "the patient is in a bed (" + (RwT.Now - s) + " ticks)");
            t.Check(!strangers, "the doctors further away never took the job");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.interrupt (case 3): what doctors drop. A hauling doctor is left alone at "idle only", pulled at "casual"; a sleeper only for a critical case.</summary>
    sealed class RescueInterruptSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.interrupt";
        public override int MaxTicks => 9000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            t.Check(RescueT.HaulWork(map), "stock to haul");
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2, (WorkTypeDefOf.Hauling, 1));
            var docs = new[] { doc };
            RwT.K.Set(Keys.RescueInterrupt, (float)(int)RescueInterrupt.IdleOnly);
            int w = 0;
            while (!RescueT.Hauling(doc) && w < 400) { yield return 20; w += 20; }       // the victim only after that: a doctor who has not picked a job yet is idle and would go at once
            t.Check(RescueT.Hauling(doc), "the doctor is hauling (" + doc.CurJobDef?.defName + ")");
            Pawn v = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            yield return 200;
            t.Check(RescueT.Handler(docs, v) == null && RescueT.Hauling(doc), "idle only: the hauling doctor is not pulled off");
            RwT.K.Set(Keys.RescueInterrupt, (float)(int)RescueInterrupt.Casual);
            w = 0;
            while (RescueT.Handler(docs, v) == null && w < 400) { yield return 10; w += 10; }
            t.Check(RescueT.Handler(docs, v) != null, "casual: the same doctor drops the logs within " + w + " ticks (" + doc.CurJobDef?.defName + ")");
            if (RescueT.Handler(docs, v) == null)
            {
                bool ok = RescueCandidates.Interruptible(doc, RwT.S, false, out int pen);
                t.Note("diagnosis: interruptible " + ok + " (penalty " + pen + "), level " + RwT.S.RescueInterruptLevel + ", job " + doc.CurJob?.def.defName + ", playerForced " + doc.CurJob?.playerForced
                    + ", casualInterruptible " + doc.CurJob?.def.casualInterruptible + ", canBeDoctor " + RescueCandidates.CanBeDoctor(doc, v, RwT.S) + ", kind " + RescueCandidates.KindOf(v, RwT.S) + " (downed " + v.Downed + ", bed " + v.InBed() + ", wants " + HealthAIUtility.WantsToBeRescued(v) + ", spawned " + v.Spawned + ")"
                    + ", reach " + doc.CanReserveAndReach(v, PathEndMode.OnCell, Danger.Deadly) + "; " + EmergencyRescue.Summary());
                foreach (string l in EmergencyRescue.Recent.Take(6)) t.Note("  " + l);
            }
            int s = RwT.Now;
            while (!v.InBed() && RwT.Now - s < 3000) yield return 60;
            t.Check(v.InBed(), "and the patient is in bed");

            // a sleeper: only critical cases wake them
            RescueT.End(map);
            RescueT.Begin(t, 2);
            Pawn sleeper = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            docs = new[] { sleeper };
            Job lay = JobMaker.MakeJob(JobDefOf.LayDown, sleeper.Position);
            lay.forceSleep = true;
            sleeper.jobs.StartJob(lay, JobCondition.InterruptForced);
            yield return 40;
            t.Check(!sleeper.Awake(), "the doctor sleeps");
            Pawn calm = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            yield return 300;
            t.Check(RescueT.Handler(docs, calm) == null && !sleeper.Awake(), "an ordinary case does not wake a sleeping doctor");
            Pawn crit = RescueT.Victim(map, RescueT.At(map, -3, -4), 3000);
            w = 0;
            while (RescueT.Handler(docs, crit) == null && w < 200) { yield return 10; w += 10; }
            t.Check(RescueT.Handler(docs, crit) != null && sleeper.Awake(), "a critical case wakes the sleeper and gets the doctor within " + w + " ticks");
            RwT.K.Set(Keys.RescueWake, false);
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.surgery (case 3b): a doctor in the middle of an operation is never pulled off; another doctor goes.</summary>
    sealed class RescueSurgerySuite : KitTestSuite
    {
        public override string Name => "rw.rescue.surgery";
        public override int MaxTicks => 20000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            RwT.K.Set(Keys.RescueInterrupt, (float)(int)RescueInterrupt.AllButSurgery);
            Pawn surgeon = RescueT.Doctor(map, RescueT.At(map, 2, 2), 1);
            Pawn p = RwT.NewPatient(map, PatientType.Wounds, out PatientData d, true, false);
            t.Check(BillingSuite.MakeArmCase(p, d, out Bill_Medical bill, out Thing arm), "a bionic arm operation for a patient");
            Test_ForceSurgeryOutcome.Force = ForcedOutcome.Success;
            int w = 0;
            while (!(surgeon.CurJobDef == JobDefOf.DoBill && surgeon.CurJob.bill is Bill_Medical) && w < 9000) { yield return 100; w += 100; }
            bool operating = surgeon.CurJobDef == JobDefOf.DoBill && surgeon.CurJob.bill is Bill_Medical;
            t.Check(operating, "the doctor is operating after " + w + " ticks (" + surgeon.CurJobDef?.defName + ")");
            if (!operating) { Test_ForceSurgeryOutcome.Force = ForcedOutcome.None; RescueT.End(map); yield break; }
            Pawn spare = RescueT.Doctor(map, RescueT.At(map, -25, 4), 4);
            var docs = new[] { surgeon, spare };
            Pawn v = RescueT.Victim(map, RescueT.At(map, 3, -3), 3000);   // critical, and the surgeon is right next to them
            w = 0;
            while (RescueT.Handler(docs, v) == null && w < 300) { yield return 10; w += 10; }
            t.Check(RescueT.Handler(docs, v) == spare, "even a critical case never takes the surgeon off the operation: the other doctor goes (" + RescueT.Handler(docs, v)?.LabelShort + ")");
            t.Check(surgeon.CurJobDef == JobDefOf.DoBill, "the surgeon is still operating");
            Test_ForceSurgeryOutcome.Force = ForcedOutcome.None;
            RescueT.End(map);
        }
    }

    /// <summary>
    /// rw.rescue.tendfirst (case 4): bleeding out before the carry is done: tend where they lie first, then carry; switched off the order is
    /// reversed and the patient still lives; an idle doctor's own vanilla rescue is turned into tending first.
    /// </summary>
    sealed class RescueTendFirstSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.tendfirst";
        public override int MaxTicks => 20000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            // 1) the dispatcher decides (the doctor is hauling)
            RescueT.Begin(t, 1);
            t.Check(RescueT.HaulWork(map), "stock to haul");
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 10, 0), 3, (WorkTypeDefOf.Hauling, 1));
            var docs = new[] { doc };
            Pawn v = RescueT.Victim(map, RescueT.At(map, -10, 3), 1900);
            yield return 5;
            int bleed0 = RescueT.Bleed(v);
            t.Note("bleeds out in " + bleed0 + " ticks");
            JobDef first = null; bool carried = false, tended = false; int start = RwT.Now;
            while (RwT.Now - start < 3600 && !v.Dead && !(v.InBed() && !v.health.HasHediffsNeedingTend()))
            {
                yield return 10;
                if ((RwT.Now - start) % 400 == 0) t.Note("t+" + (RwT.Now - start) + ": doc " + doc.CurJobDef?.defName + " toil " + doc.jobs.curDriver?.CurToilIndex + " dist " + (int)doc.Position.DistanceTo(v.Position) + " med " + doc.CurJob?.targetB.Thing?.def.defName + " " + RescueT.Describe(v));
                if (first == null && RescueT.On(doc, v)) first = doc.CurJobDef;
                if (RescueT.On(doc, v) && doc.CurJobDef == JobDefOf.Rescue) carried = true;
                if (!v.health.HasHediffsNeedingTend()) tended = true;
            }
            t.Check(first == JobDefOf.TendPatient, "tend first: the first job is Tend on the floor (" + first?.defName + ")");
            t.Check(carried, "then the carry follows (tended " + tended + ", carried " + carried + ")");
            t.Note(RescueT.Describe(v));
            t.Check(!v.Dead && v.InBed() && !v.health.HasHediffsNeedingTend(), "the patient lives, in bed, tended (" + (RwT.Now - start) + " ticks of " + bleed0 + " to live)");
            RescueT.End(map);

            // 2) with tend first off the carry is first (the bed is near) and the tending follows at the bed
            RescueT.Begin(t, 1);
            RwT.K.Set(Keys.RescueTendFirst, false);
            t.Check(RescueT.HaulWork(map), "stock to haul");
            doc = RescueT.Doctor(map, RescueT.At(map, 10, 0), 3, (WorkTypeDefOf.Hauling, 1));
            docs = new[] { doc };
            v = RescueT.Victim(map, RescueT.At(map, -10, 3), 4500);
            yield return 5;
            first = null; JobDef second = null; start = RwT.Now;
            while (RwT.Now - start < 3600 && !v.Dead && !(v.InBed() && !v.health.HasHediffsNeedingTend()))
            {
                yield return 10;
                if (RescueT.On(doc, v))
                {
                    if (first == null) first = doc.CurJobDef;
                    else if (second == null && doc.CurJobDef != first) second = doc.CurJobDef;
                }
            }
            t.Check(first == JobDefOf.Rescue, "tend first off: the first job is Rescue (" + first?.defName + ")");
            t.Check(second == JobDefOf.TendPatient, "and Tend follows at the bed, ordered by tend-after (" + second?.defName + ")");
            t.Note(RescueT.Describe(v));
            t.Check(!v.Dead && v.InBed() && !v.health.HasHediffsNeedingTend(), "the patient still lives, tended in bed");
            RescueT.End(map);

            // 3) an idle doctor starts the vanilla rescue by himself: the dispatcher turns it into tending first
            RescueT.Begin(t, 1);
            doc = RescueT.Doctor(map, RescueT.At(map, 10, 0), 3);
            docs = new[] { doc };
            v = RescueT.Victim(map, RescueT.At(map, -10, 3), 1900);
            yield return 5;
            bleed0 = RescueT.Bleed(v);
            start = RwT.Now; tended = false;
            while (RwT.Now - start < 3600 && !v.Dead && !(v.InBed() && !v.health.HasHediffsNeedingTend()))
            {
                yield return 10;
                if (!v.health.HasHediffsNeedingTend()) tended = true;
            }
            t.Note(RescueT.Describe(v));
            t.Check(!v.Dead && v.InBed() && !v.health.HasHediffsNeedingTend(), "an idle doctor: the patient lives too, in bed, tended (" + (RwT.Now - start) + " ticks of " + bleed0 + " to live)");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.nobed (case 5): no bed at all: tended where they lie and one warning; or left alone at "wait".</summary>
    sealed class RescueNoBedSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.nobed";
        public override int MaxTicks => 8000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 0);
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            var docs = new[] { doc };
            int msgs0 = EmergencyRescue.NoBedCount;
            Pawn v = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            yield return 5;
            t.Check(v.health.HasHediffsNeedingTend(), "the victim needs tending");
            int w = 0;
            while (RescueT.Handler(docs, v) == null && w < 200) { yield return 10; w += 10; }
            t.Check(RescueT.Handler(docs, v) != null && doc.CurJobDef == JobDefOf.TendPatient, "no bed: the doctor tends where the patient lies (" + doc.CurJobDef?.defName + ")");
            int s = RwT.Now;
            while (v.health.HasHediffsNeedingTend() && RwT.Now - s < 2500) yield return 20;
            t.Check(!v.health.HasHediffsNeedingTend(), "the wounds are treated (" + (RwT.Now - s) + " ticks)");
            yield return 700;
            t.Check(EmergencyRescue.NoBedCount - msgs0 == 1, "exactly one \"no free bed\" warning (" + (EmergencyRescue.NoBedCount - msgs0) + ")");
            t.Check(!v.InBed() && RescueT.Handler(docs, v) == null, "nobody does anything silly afterwards");
            RescueT.End(map);

            RescueT.Begin(t, 0);
            RwT.K.Set(Keys.RescueNoBed, (float)(int)NoBedAction.Wait);
            doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            docs = new[] { doc };
            msgs0 = EmergencyRescue.NoBedCount;
            v = RescueT.Victim(map, RescueT.At(map, -4, 3), 0);
            yield return 600;
            t.Check(RescueT.Handler(docs, v) == null && v.health.HasHediffsNeedingTend(), "no bed and \"wait\": nothing is done");
            t.Check(EmergencyRescue.NoBedCount - msgs0 == 1, "but the warning is shown once (" + (EmergencyRescue.NoBedCount - msgs0) + ")");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.danger (case 6): an armed enemy within 25 cells holds the rescue back, the radius 0 setting does not, and it starts at once when the enemy is gone.</summary>
    sealed class RescueDangerSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.danger";
        public override int MaxTicks => 6000;

        private static Pawn Raider(Map map, IntVec3 at, TestContext t)
        {
            Faction pirates = RescueT.Hostile();
            if (pirates == null) return null;
            Pawn r = PawnGenerator.GeneratePawn(PawnKindDef.Named("Pirate"), pirates);
            GenSpawn.Spawn(r, at, map);
            RescueT.Made.Add(r);
            r.stances.stunner.StunFor(3000, null, false);
            return r;
        }

        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, -10, 0), 2);
            var docs = new[] { doc };
            Pawn v = RescueT.Victim(map, RescueT.At(map, 0, 0), 0);
            Pawn raider = Raider(map, RescueT.At(map, 20, 0), t);
            if (raider == null) { t.Check(false, "a pirate faction exists in the test game"); RescueT.End(map); yield break; }
            yield return 2;
            Threats.ClearCache();
            bool near = GenAI.EnemyIsNear(v, 25f);
            t.Check(near, "the armed raider counts as an enemy near the patient (" + (int)raider.Position.DistanceTo(v.Position) + " cells)");
            int held0 = EmergencyRescue.EnemyNearCount;
            yield return 240;
            t.Check(RescueT.Handler(docs, v) == null, "radius 25: nobody goes while the enemy is near");
            t.Check(EmergencyRescue.EnemyNearCount > held0, "the hold-back is counted (" + (EmergencyRescue.EnemyNearCount - held0) + ")");
            RescueT.Discard(raider);
            Threats.ClearCache();
            int w = 0;
            while (RescueT.Handler(docs, v) == null && w < 300) { yield return 10; w += 10; }
            t.Check(RescueT.Handler(docs, v) != null, "the enemy is gone: a doctor goes within " + w + " ticks");
            int s = RwT.Now;
            while (!v.InBed() && RwT.Now - s < 3000) yield return 60;
            t.Check(v.InBed(), "and the patient is in bed");
            RescueT.End(map);

            RescueT.Begin(t, 2);
            RwT.K.Set(Keys.RescueDanger, 0f);
            doc = RescueT.Doctor(map, RescueT.At(map, -10, 0), 2);
            docs = new[] { doc };
            v = RescueT.Victim(map, RescueT.At(map, 0, 0), 0);
            raider = Raider(map, RescueT.At(map, 20, 0), t);
            yield return 2;
            Threats.ClearCache();
            w = 0;
            while (RescueT.Handler(docs, v) == null && w < 200) { yield return 10; w += 10; }
            t.Check(raider != null && GenAI.EnemyIsNear(v, 25f) && RescueT.Handler(docs, v) != null, "radius 0: the doctor goes although the enemy is near (" + w + " ticks)");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.area (case 7): a doctor restricted to an area still goes to a patient outside it, unless the setting says otherwise.</summary>
    sealed class RescueAreaSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.area";
        public override int MaxTicks => 8000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 1);
            Building_Bed bed = RwT.Spawned.OfType<Building_Bed>().FirstOrDefault();
            Pawn doc = RescueT.Doctor(map, bed.Position + new IntVec3(1, 0, 3), 2);
            t.Check(map.areaManager.TryMakeNewAllowed(out Area_Allowed area), "an allowed area can be made");
            RescueT.Areas.Add(area);
            foreach (IntVec3 c in GenRadial.RadialCellsAround(bed.Position, 5f, true)) if (c.InBounds(map)) area[c] = true;
            doc.playerSettings.AreaRestrictionInPawnCurrentMap = area;
            Pawn v = RescueT.Victim(map, RescueT.At(map, -14, 10), 0);
            var docs = new[] { doc };
            t.Check(!area[v.Position] && v.IsForbidden(doc), "the patient lies outside the doctor's area");
            RwT.K.Set(Keys.RescueLeaveArea, false);
            yield return 300;
            t.Check(RescueT.Handler(docs, v) == null && !v.InBed(), "leave-area off: the doctor stays inside, nobody is rescued");
            RwT.K.Set(Keys.RescueLeaveArea, true);
            int w = 0;
            while (RescueT.Handler(docs, v) == null && w < 200) { yield return 10; w += 10; }
            t.Check(RescueT.Handler(docs, v) != null, "leave-area on: the doctor goes out within " + w + " ticks");
            int s = RwT.Now;
            while (!v.InBed() && RwT.Now - s < 3500) yield return 60;
            t.Check(v.InBed(), "and carries the patient into the bed inside the area (" + (RwT.Now - s) + " ticks)");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.kinds (case 8): hospital patients get exactly one rescue (the old patient rescue stays out), prisoners a prison bed, enemies are left alone unless the setting says otherwise.</summary>
    sealed class RescueKindsSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.kinds";
        public override int MaxTicks => 16000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            Pawn d1 = RescueT.Doctor(map, RescueT.At(map, 8, 0), 1);
            Pawn d2 = RescueT.Doctor(map, RescueT.At(map, -8, 0), 1);
            var docs = new[] { d1, d2 };
            int warn0 = RwT.LogLines("TryMakePreToilReservations", true).Count;
            Pawn patient = RwT.NewPatient(map, PatientType.Wounds, out PatientData pd, true, false);
            patient.health.AddHediff(DefDatabase<HediffDef>.GetNamed("Anesthetic"));
            yield return 5;
            t.Check(patient.Downed, "the hospital patient is down");
            var seen = new HashSet<Pawn>();
            int s = RwT.Now;
            while (!patient.InBed() && RwT.Now - s < 4000)
            {
                yield return 10;
                foreach (Pawn d in docs) if (d.CurJobDef == JobDefOf.Rescue && d.CurJob.targetA.Thing == patient) seen.Add(d);
            }
            t.Check(patient.InBed(), "the patient is in a bed (" + (RwT.Now - s) + " ticks)");
            t.Check(seen.Count == 1, "exactly one doctor carried them (" + seen.Count + ")");
            t.Check(patient.CurrentBed()?.GetComp<CompHospitalBed>()?.Hospital == true, "into a hospital bed");
            t.Check(RwT.LogLines("TryMakePreToilReservations", true).Count == warn0, "no reservation warning");
            RescueT.End(map);

            // prisoners and enemies need a prison room
            RescueT.Begin(t, 0);
            Building_Bed pbed = null;
            if (TestCells.TryFindFreeRect(map, 7, 6, out CellRect r, 8))
            {
                foreach (IntVec3 c in r.EdgeCells)
                {
                    bool door = c.z == r.minZ && c.x == r.CenterCell.x;
                    Thing th = ThingMaker.MakeThing(door ? ThingDefOf.Door : ThingDefOf.Wall, ThingDefOf.WoodLog);
                    th.SetFaction(Faction.OfPlayer);
                    GenSpawn.Spawn(th, c, map);
                    RwT.Spawned.Add(th);
                }
                Thing bt = ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog);
                bt.SetFaction(Faction.OfPlayer);
                GenSpawn.Spawn(bt, r.CenterCell, map, Rot4.North);
                RwT.Spawned.Add(bt);
                pbed = (Building_Bed)bt;
                pbed.ForPrisoners = true;
                pbed.Medical = true;
                RescueT.Roof(map, r);
            }
            t.Check(pbed != null, "a prison cell with a prisoner bed");
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 14, 6), 2);
            docs = new[] { doc };
            yield return 60;
            pbed?.GetRoom()?.Notify_RoomShapeChanged();
            yield return 5;
            Pawn prisoner = IncidentHelper.GenerateValidPatientPawn(RwT.PatientFaction());
            GenSpawn.Spawn(prisoner, RescueT.At(map, -6, 4), map);
            RescueT.Made.Add(prisoner);
            prisoner.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
            RescueT.Hurt(prisoner, 0);
            yield return 5;
            bool bedOk = pbed != null && RestUtility.FindBedFor(prisoner, doc, false, false, GuestStatus.Prisoner) == pbed;
            if (!bedOk && pbed != null)
                t.Note("prison: in cell " + pbed.Position.IsInPrisonCell(map) + ", room role " + pbed.GetRoom()?.Role?.defName + ", seek rest " + HealthAIUtility.ShouldSeekMedicalRest(prisoner)
                    + ", valid " + RestUtility.IsValidBedFor(pbed, prisoner, doc, false, false, false, GuestStatus.Prisoner) + ", usable " + RestUtility.CanUseBedNow(pbed, prisoner, false, false, GuestStatus.Prisoner)
                    + ", reach " + doc.CanReach(pbed, PathEndMode.OnCell, Danger.Some) + ", prisoner status " + prisoner.GuestStatus + ", host " + prisoner.HostFaction);
            t.Check(bedOk, "the game finds the prisoner bed for the prisoner (" + RestUtility.FindBedFor(prisoner, doc, false, false, GuestStatus.Prisoner)?.ThingID + ")");
            if (bedOk)
            {
                int w = 0;
                while (!RescueT.On(doc, prisoner) && w < 300) { yield return 10; w += 10; }
                t.Check(RescueT.On(doc, prisoner) && doc.CurJobDef == JobDefOf.TakeWoundedPrisonerToBed, "the prisoner is taken to the prisoner bed (" + doc.CurJobDef?.defName + ")");
                s = RwT.Now;
                while (!prisoner.InBed() && RwT.Now - s < 3500) yield return 60;
                t.Check(prisoner.InBed() && prisoner.CurrentBed() == pbed, "and lies in it (" + (RwT.Now - s) + " ticks)");
            }

            // a downed enemy: left alone by default
            Faction pirates = RescueT.Hostile();
            if (pirates != null && bedOk)
            {
                prisoner.Destroy(DestroyMode.Vanish);
                Pawn enemy = PawnGenerator.GeneratePawn(PawnKindDef.Named("Pirate"), pirates);
                GenSpawn.Spawn(enemy, RescueT.At(map, -6, 4), map);
                RescueT.Made.Add(enemy);
                RescueT.Hurt(enemy, 0);
                yield return 5;
                yield return 300;
                t.Check(RescueT.Handler(docs, enemy) == null, "a downed enemy is left alone by default");
                RwT.K.Set(Keys.RescueEnemies, true);
                int w = 0;
                while (RescueT.Handler(docs, enemy) == null && w < 400) { yield return 10; w += 10; }
                t.Check(RescueT.Handler(docs, enemy) != null && doc.CurJobDef == JobDefOf.Capture, "with the setting on, the enemy is captured (" + doc.CurJobDef?.defName + ")");
            }
            else t.Note("no pirate faction or no prison bed: the enemy case is skipped");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.concurrency (case 9): two doctors, three patients: one each, the third waits and is rescued afterwards; a limit of one doctor is honoured; no reservation clashes.</summary>
    sealed class RescueConcurrencySuite : KitTestSuite
    {
        public override string Name => "rw.rescue.concurrency";
        public override int MaxTicks => 14000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            // the doctors are busy hauling, so it is the dispatcher (not vanilla's idle rescue) that sends them
            RescueT.Begin(t, 3);
            t.Check(RescueT.HaulWork(map), "stock to haul");
            int warn0 = RwT.LogLines("TryMakePreToilReservations", true).Count;
            Pawn d1 = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2, (WorkTypeDefOf.Hauling, 1));
            Pawn d2 = RescueT.Doctor(map, RescueT.At(map, -8, 0), 2, (WorkTypeDefOf.Hauling, 1));
            var docs = new[] { d1, d2 };
            int disp0 = EmergencyRescue.Dispatched;
            var vs = new[] { RescueT.Victim(map, RescueT.At(map, 0, 6), 0), RescueT.Victim(map, RescueT.At(map, 3, -6), 0), RescueT.Victim(map, RescueT.At(map, -3, 8), 0) };
            yield return 90;
            int active = vs.Count(v => RescueT.Handler(docs, v) != null);
            t.Check(active == 2, "two doctors are busy with two different patients (" + active + ")");
            t.Check(vs.All(v => RescueT.Handlers(docs, v).Count <= 1), "nobody is double-booked");
            var waiting = vs.Where(v => RescueT.Handler(docs, v) == null).ToList();
            t.Check(waiting.Count == 1 && !waiting[0].InBed(), "the third patient waits");
            t.Check(EmergencyRescue.Dispatched - disp0 == 2, "the dispatcher sent two doctors (" + (EmergencyRescue.Dispatched - disp0) + ")");
            int s = RwT.Now;
            while (!vs.All(v => v.InBed()) && RwT.Now - s < 9000) yield return 100;
            t.Check(vs.All(v => v.InBed()), "all three patients are in beds in the end (" + (RwT.Now - s) + " ticks)");
            t.Check(RwT.LogLines("TryMakePreToilReservations", true).Count == warn0, "no reservation warning");
            RescueT.End(map);

            RescueT.Begin(t, 3);
            RwT.K.Set(Keys.RescueMaxConcurrent, 1f);
            t.Check(RescueT.HaulWork(map), "stock to haul");
            d1 = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2, (WorkTypeDefOf.Hauling, 1));
            d2 = RescueT.Doctor(map, RescueT.At(map, -8, 0), 2, (WorkTypeDefOf.Hauling, 1));
            docs = new[] { d1, d2 };
            disp0 = EmergencyRescue.Dispatched;
            vs = new[] { RescueT.Victim(map, RescueT.At(map, 0, 6), 0), RescueT.Victim(map, RescueT.At(map, 3, -6), 0) };
            yield return 90;
            t.Check(EmergencyRescue.Dispatched - disp0 == 1 && vs.Count(v => RescueT.Handler(docs, v) != null) == 1, "limit 1: the dispatcher sends one doctor at a time (" + (EmergencyRescue.Dispatched - disp0) + ")");
            s = RwT.Now;
            while (!vs.All(v => v.InBed()) && RwT.Now - s < 8000) yield return 100;
            t.Check(vs.All(v => v.InBed()), "the second case follows (" + (RwT.Now - s) + " ticks)");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.beds (case 10 and the bed preference): free beds kept for colonists; a better bed beats a nearer plain one.</summary>
    sealed class RescueBedsSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.beds";
        public override int MaxTicks => 12000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            HospitalMap comp = RwT.Comp(map);
            RwT.K.Set(Keys.RescueReserveBeds, 1f);
            t.Check(comp.FreeMedicalBeds() == 2 && comp.FreeForIntake() == 1 && !comp.IsFull(), "two beds, one kept: free 2, free for intake 1");
            Pawn p = RwT.NewPatient(map, PatientType.Wounds, out _, true, false);
            t.Check(comp.FreeMedicalBeds() == 1 && comp.FreeForIntake() == 0 && comp.IsFull(), "one patient: free 1, intake full");
            t.Check(IncidentHelper.ArrivalBlockReason(map) == "RimWard.Block.Full".Translate(), "arrivals are blocked as full");
            IncidentDef inc = DefDatabase<IncidentDef>.GetNamed("RimWard_PatientArrives");
            int before = comp.Patients.Count;
            t.Check(!inc.Worker.TryExecute(new IncidentParms { target = map }) && comp.Patients.Count == before, "no second patient arrives");
            RwT.K.Set(Keys.RescueReserveBeds, 3f);
            t.Check(comp.ReservedBeds() == 1, "never more than half the beds are kept (" + comp.ReservedBeds() + " of 2)");
            RwT.K.Current.SetSection(Sections.Rescue, false);
            t.Check(comp.FreeForIntake() == 1, "with the emergency rescue off nothing is kept");
            RwT.K.Current.SetSection(Sections.Rescue, true);
            RwT.K.Set(Keys.RescueReserveBeds, 1f);
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 2);
            var docs = new[] { doc };
            Pawn v = RescueT.Victim(map, RescueT.At(map, -6, 4), 0);
            int s = RwT.Now;
            while (!v.InBed() && RwT.Now - s < 4000) yield return 60;
            t.Check(v.InBed(), "a downed colonist still finds a bed (" + (RwT.Now - s) + " ticks)");
            RescueT.End(map);

            // one bed, one kept: still a working hospital
            RescueT.Begin(t, 1);
            comp = RwT.Comp(map);
            RwT.K.Set(Keys.RescueReserveBeds, 1f);
            t.Check(comp.ReservedBeds() == 0 && comp.FreeForIntake() == 1, "a one-bed hospital keeps nothing back");
            RescueT.End(map);

            // the better bed wins over a nearer plain one
            RescueT.Begin(t, 0);
            ThingDef fine = DefDatabase<ThingDef>.GetNamedSilentFail("HBG2_BedCyber") ?? DefDatabase<ThingDef>.GetNamed("HospitalBed");
            Thing plain = ThingMaker.MakeThing(ThingDefOf.Bed, ThingDefOf.WoodLog);
            plain.SetFaction(Faction.OfPlayer);
            IntVec3 a = RescueT.At(map, -4, 10), b = RescueT.At(map, 12, 10);
            GenSpawn.Spawn(plain, a, map, Rot4.North);
            RwT.Spawned.Add(plain);
            ((Building_Bed)plain).Medical = true;
            Thing good = ThingMaker.MakeThing(fine, fine.MadeFromStuff ? ThingDefOf.WoodLog : null);
            good.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(good, b, map, Rot4.North);
            RwT.Spawned.Add(good);
            ((Building_Bed)good).Medical = true;
            doc = RescueT.Doctor(map, RescueT.At(map, 0, 8), 2);
            docs = new[] { doc };
            v = RescueT.Victim(map, RescueT.At(map, -5, 7), 0);
            float qa = plain.GetStatValue(StatDefOf.MedicalTendQualityOffset), qb = good.GetStatValue(StatDefOf.MedicalTendQualityOffset);
            t.Note("tend offsets: plain " + qa + ", " + fine.defName + " " + qb);
            t.Check(qb > qa, "the finer bed has the better tend quality");
            s = RwT.Now;
            while (!v.InBed() && RwT.Now - s < 4000) yield return 60;
            t.Check(v.InBed() && v.CurrentBed() == good, "the patient is carried to the better bed although the plain one is nearer (" + v.CurrentBed()?.def.defName + ")");
            RescueT.End(map);
        }
    }

    /// <summary>rw.rescue.kick (case 11): the hook fires when somebody goes down, the diagnosis reports the work, and the old patient rescue is still there with the area off.</summary>
    sealed class RescueOffSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.off";
        public override int MaxTicks => 9000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            RescueT.Begin(t, 2);
            t.Check(EmergencyRescue.Summary().StartsWith("Rescue:"), "the diagnosis line exists (" + EmergencyRescue.Summary() + ")");
            RwT.K.Current.SetSection(Sections.Rescue, false);
            t.Check(!EmergencyRescue.Handles(null), "section off: the dispatcher leaves the patients to the old patient rescue");
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 1);
            Pawn p = RwT.NewPatient(map, PatientType.Wounds, out _, true, false);
            p.health.AddHediff(DefDatabase<HediffDef>.GetNamed("Anesthetic"));
            int s = RwT.Now;
            while (!p.InBed() && RwT.Now - s < 5000) yield return 100;
            t.Check(p.InBed(), "section off: an idle doctor still carries a hospital patient to bed, as in 2.0 (" + (RwT.Now - s) + " ticks)");
            RescueT.End(map);
        }
    }
}
#endif
