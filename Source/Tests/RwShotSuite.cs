// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. GPL-3.0 (LICENSE); full source: https://github.com/jb-rimworld/rimward
#if JB_TESTS
// rw.shots: Workshop gallery shots and a clip (explicit only). JB_UI_SHOTS=1 jbmod RimWard test rw.shots <label>;
// pictures land in /private/tmp/claude-501/hh_tests/jb_shots_<label>/. Test code only, never shipped.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using JBFramework;
using JBFramework.Testing;
using RimWard.MainTab;
using RimWard.Utilities;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimWard.Tests
{
    sealed class ShotSuite : KitTestSuite
    {
        public override string Name => "rw.shots";
        public override bool ExplicitOnly => true;
        public override bool DrivenByFrames => true;
        public override int MaxFrames => 40000;

        static IEnumerable<int> Ticks(TestContext t, int frames, TimeSpeed speed)
        {
            Sh.Speed(speed);
            foreach (int y in Sh.Wait(frames)) yield return y;
            Sh.Pause();
        }

        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            HospitalMap comp = RwT.Comp(map);
            var rnd = new System.Random(11);
            var made = new List<Thing>();
            Prefs.DevMode = false; Sh.NoTips = true; Sh.NoAlerts = true;
            try { typeof(KitMod).Assembly.GetType("JBFramework.KitFirstStartCard")?.GetField("Suppressed", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(null, true); } catch { }
            RwT.CleanLeftovers(t);
            ArrivalScheduler.PausedForTests = true;
            foreach (int y in Sh.Wait(5)) yield return y;
            Sh.Noon(map); Sh.Pause();
            HospitalSave gc = HospitalSave.Get;
            gc.TestClearStats();

            // ---- 1. the welcome card on a fresh colony
            using (t.ScreenHeight(720))
            {
                Window card = t.OpenWelcomeCard();
                foreach (int y in Sh.Take(t, "welcome", 10)) yield return y;
                card?.Close(false);
            }
            foreach (int y in Sh.Wait(3)) yield return y;

            // ---- 2. the Hospital tab on a fresh colony: the checklist with its fix buttons
            HospitalOverview.SetOpen(map, true);
            using (t.ScreenHeight(720))
            {
                TabT.Open("overview");
                foreach (int y in Sh.Wait(6)) yield return y;
                OverviewPage.Invalidate();
                foreach (int y in Sh.Take(t, "tab_checklist", 8)) yield return y;
                TabT.Close();
            }

            // ---- 3. the hospital: a room, eight beds, a doctor, patients
            RwT.SetUp(t, 0, 0);
            foreach (var th in map.listerThings.ThingsInGroup(ThingRequestGroup.Medicine)) th.SetForbidden(false, false);
            var floor = DefDatabase<TerrainDef>.GetNamedSilentFail("SterileTile") ?? TerrainDefOf.WoodPlankFloor;
            var wall = DefDatabase<ThingDef>.GetNamedSilentFail("BlocksMarble") ?? DefDatabase<ThingDef>.GetNamedSilentFail("BlocksSandstone") ?? ThingDefOf.WoodLog;
            t.Check(Sh.Room(map, 9, 7, floor, wall, out CellRect room, made), "a room for the hospital");
            RwT.Spawned.AddRange(made);
            var beds = new List<Building_Bed>();
            ThingDef hb = DefDatabase<ThingDef>.GetNamed("HospitalBed");
            foreach (int row in new[] { 1, 4 })
                for (int col = 0; col < 4; col++)
                {
                    var b = (Building_Bed)Sh.Put(map, hb, new IntVec3(room.minX + 1 + col * 2, 0, room.minZ + row), Rot4.North, null, RwT.Spawned);
                    b.Medical = true;
                    var c = b.TryGetComp<CompHospitalBed>(); if (c != null) c.Hospital = true;
                    beds.Add(b);
                }
            if (DefDatabase<ThingDef>.GetNamedSilentFail("TorchLamp") is ThingDef torch) { Sh.Put(map, torch, new IntVec3(room.minX, 0, room.maxZ), Rot4.North, null, RwT.Spawned); Sh.Put(map, torch, new IntVec3(room.maxX, 0, room.maxZ), Rot4.North, null, RwT.Spawned); }
            if (DefDatabase<ThingDef>.GetNamedSilentFail("EndTable") is ThingDef et) { Sh.Put(map, et, new IntVec3(room.minX, 0, room.minZ + 1), Rot4.North, ThingDefOf.WoodLog, RwT.Spawned); Sh.Put(map, et, new IntVec3(room.maxX, 0, room.minZ + 4), Rot4.North, ThingDefOf.WoodLog, RwT.Spawned); }
            Sh.RemoveBlood(map, room.ExpandedBy(8));
            Cam.Set(room.CenterCell, 5.2f, 0f, 0.4f);
            // a doctor (everybody with Doctor work on; SetUp gave one Medicine 8) and medicine in the room
            foreach (var c in map.mapPawns.FreeColonistsSpawned) c.workSettings?.SetPriority(WorkTypeDefOf.Doctor, 1);
            var med = RwT.Place(ThingDefOf.MedicineIndustrial, 30, map);
            med.Position = room.CenterCell + new IntVec3(0, 0, 0);

            var patients = new List<Pawn>();
            for (int i = 0; i < 6; i++)
            {
                Pawn p = RwT.NewPatient(map, PatientType.Wounds, out PatientData d, true, false);
                if (p == null) continue;
                patients.Add(p);
            }
            t.Check(patients.Count == 6, "six patients (" + patients.Count + ")");
            foreach (var c in map.mapPawns.FreeColonistsSpawned) { c.Position = room.CenterCell + new IntVec3(Rand.Range(-2, 2), 0, 0); }
            // let the game run: patients walk to beds, doctors tend
            Sh.Speed(TimeSpeed.Fast);
            for (int i = 0; i < 900 && patients.Count(p => p.InBed()) < patients.Count; i++) { Cam.Apply(); yield return 1; }
            t.Note("patients in bed: " + patients.Count(p => p.InBed()) + " of " + patients.Count);
            Sh.RemoveBlood(map, room.ExpandedBy(8));
            Sh.Pause();
            foreach (int y in Sh.Wait(8)) yield return y;
            foreach (int y in Sh.Take(t, "ward_1", 8)) yield return y;
            Cam.Set(room.CenterCell, 4.0f, 0f, 0.3f);
            foreach (int y in Sh.Take(t, "ward_2", 8)) yield return y;
            // a clip: the hospital at normal speed, doctors at work, the camera easing in
            Sh.Speed(TimeSpeed.Normal);
            Cam.Set(room.CenterCell, 5.6f, 0f, 0.4f);
            foreach (int y in Sh.Wait(4)) yield return y;
            foreach (int y in Sh.Clip(t, "clip", 80, 3, i => { Cam.Size = Mathf.Lerp(5.6f, 4.2f, i / 79f); Cam.Apply(); })) yield return y;
            Sh.Pause();
            Cam.Off();
            // the Hospital tab with the ward running: beds free, one fix button
            Sh.RemoveBlood(map, room.ExpandedBy(8));
            using (t.ScreenHeight(720))
            {
                TabT.Open("overview");
                foreach (int y in Sh.Wait(6)) yield return y;
                OverviewPage.Invalidate();
                foreach (int y in Sh.Take(t, "tab_ward", 8)) yield return y;
                TabT.Close();
            }
            Cam.Set(room.CenterCell, 5.2f, 0f, 0.4f);

            // ---- 4. an offer letter for an operation: the estimate, the parts it uses
            float modeBefore = RwT.K.Get(Keys.IntakeMode);
            Pawn op = null; PatientData od = null;
            for (int tries = 0; tries < 8 && (op == null || od == null || !od.HasPendingSurgeryBill); tries++)
            {
                if (op != null) { RwT.Discard(op); }
                op = RwT.NewPatient(map, PatientType.Surgery, out od, false, false);
            }
            t.Check(op != null && od != null && od.HasPendingSurgeryBill, "a surgery case for the offer (" + od?.CureRecipe?.defName + ")");
            if (op != null && od != null)
            {
                comp.CreateDropPodOffer(op, od, op.Faction);
                int est = Invoice.Build(op, od, DischargeReason.Estimate).TotalSilver;
                t.Note("estimate " + est + " for " + od.CureRecipe?.defName);
                var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_PatientOffer>().FirstOrDefault();
                t.Check(letter != null, "the offer letter is in the stack");
                Sh.KeepLetters = l => l is ChoiceLetter_PatientOffer;
                Cam.Set(room.CenterCell, 5.2f, 0f, 0.4f);
                foreach (int y in Sh.Take(t, "letter_stack", 8)) yield return y;
                if (letter != null)
                {
                    using (t.ScreenHeight(720))
                    {
                        letter.OpenLetter();
                        foreach (int y in Sh.Wait(2)) yield return y;
                        foreach (var w in Find.WindowStack.Windows.Where(w => w is Dialog_NodeTree)) t.KeepOpen(w);
                        foreach (int y in Sh.Take(t, "offer_letter", 10)) yield return y;
                        foreach (var w in Find.WindowStack.Windows.OfType<Dialog_NodeTree>().ToList()) w.Close(false);
                    }
                }
                Sh.KeepLetters = null;
                foreach (int y in Sh.Wait(2)) yield return y;
                // the same offer on the Inbox page of the tab
                using (t.ScreenHeight(720))
                {
                    TabT.Open("inbox");
                    foreach (int y in Sh.Wait(6)) yield return y;
                    OverviewPage.Invalidate();
                    foreach (int y in Sh.Take(t, "tab_inbox", 8)) yield return y;
                    TabT.Close();
                }
            }

            // ---- 5. patients in every state, the Bill column with the estimate
            Cam.Off();
            var all = TabT.EveryState(t, map, out Pawn cured);
            Pawn armCase = null;
            foreach (var p in all) if (comp.GetPatientData(p, out PatientData pd) && pd.HasPendingSurgeryBill && pd.CureRecipe != null && pd.CureRecipe.defName.Contains("Arm")) { armCase = p; break; }
            t.Note("arm case present: " + (armCase != null));
            foreach (int y in Ticks(t, 30, TimeSpeed.Normal)) yield return y;
            TabT.Open("patients");
            foreach (int y in Sh.Wait(8)) yield return y;
            OverviewPage.Invalidate();
            foreach (int y in Sh.Take(t, "tab_patients", 8)) yield return y;
            // overview with income
            TabT.Open("overview");
            foreach (int y in Sh.Wait(6)) yield return y;
            OverviewPage.Invalidate();
            foreach (int y in Sh.Take(t, "tab_overview", 8)) yield return y;
            TabT.Close();

            // ---- 6. the settings window
            var k = HospitalMod.K;
            RwT.K.Current.SetSection(Sections.Rescue, true);   // the default; the test kit switches it off
            using (t.ScreenHeight(720))
            foreach (var page in new[] { "overview", "section:" + Sections.Intake })
            {
                k.OpenSettings(page);
                var win = Find.WindowStack.Windows.OfType<Dialog_ModSettings>().LastOrDefault();
                t.KeepOpen(win);
                foreach (int y in Sh.Take(t, "settings_" + page.Replace(':', '_'), 8)) yield return y;
                win?.Close(false);
                foreach (int y in Sh.Wait(2)) yield return y;
            }

            TabT.CleanUpAll(map, all);
            RwT.K.Set(Keys.IntakeMode, modeBefore);
            RwT.CleanUp(map);
            t.Check(true, "shots done");
        }
    }
}
#endif
