// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
#if JB_TESTS
// rw.rescue.ritual (2.1.2): the emergency rescue leaves alone a downed pawn who belongs to a ritual on purpose (Anomaly psychic rituals, any
// lord that keeps its duty while the pawn is down), and never pulls a doctor out of a psychic ritual. Steam, AcetheSuperVillain, 11.12.2026.
// Compiled only with -p:JBTests=true; never part of a release DLL.
using System.Collections.Generic;
using System.Runtime.Serialization;
using JBFramework.Testing;
using RimWorld;
using Verse;
using Verse.AI.Group;

namespace RimWard.Tests
{
    /// <summary>A lord that wants its downed member to stay where they lie, as a psychic ritual does with its target.</summary>
    public sealed class RwTestHoldDownedLordJob : LordJob
    {
        public override StateGraph CreateGraph()
        {
            var g = new StateGraph();
            g.StartingToil = new RwTestHoldToil();
            return g;
        }

        public override bool DutyActiveWhenDown(Pawn pawn) => true;
    }

    public sealed class RwTestHoldToil : LordToil
    {
        public override void UpdateAllDuties() { }
    }

    sealed class RescueRitualSuite : KitTestSuite
    {
        public override string Name => "rw.rescue.ritual";
        public override int MaxTicks => 6000;
        public override IEnumerable<int> Run(TestContext t)
        {
            Map map = t.Map;
            // the type rules, without starting a real ritual
            var psychic = (LordJob)FormatterServices.GetUninitializedObject(typeof(LordJob_PsychicRitual));
            t.Check(RescueCandidates.KeepsDownedMember(psychic, null), "a psychic ritual keeps its downed members (target)");
            t.Check(RescueCandidates.IsRitualLord(psychic), "a doctor in a psychic ritual is never pulled out");
            t.Check(RescueCandidates.IsRitualLord((LordJob)FormatterServices.GetUninitializedObject(typeof(LordJob_Ritual))), "ideology rituals stay protected as before");
            t.Check(!RescueCandidates.IsRitualLord(new RwTestHoldDownedLordJob()), "an ordinary lord is no ritual");

            RescueT.Begin(t, 1);
            Pawn doc = RescueT.Doctor(map, RescueT.At(map, 8, 0), 1);
            Pawn v = RescueT.Victim(map, RescueT.At(map, -8, 4), 0);
            yield return 5;
            t.Check(v != null && v.Downed, "the ritual target is down");
            Settings s = HospitalMod.Settings;
            t.Check(RescueCandidates.KindOf(v, s) == RescueKind.Colonist, "without a ritual the dispatcher would rescue them");
            Lord lord = LordMaker.MakeNewLord(Faction.OfPlayer, new RwTestHoldDownedLordJob(), map, new List<Pawn> { v });
            yield return 5;
            t.Check(v.GetLord() == lord, "the target belongs to the ritual lord");
            t.Check(RescueCandidates.HeldByRitual(v) && RescueCandidates.KindOf(v, s) == RescueKind.None, "in the ritual: the dispatcher leaves them alone");
            int before = EmergencyRescue.Dispatched;
            int w = 0;
            bool rwCarried = false;
            while (w < 600)
            {
                yield return 10; w += 10;
                if (EmergencyRescue.Dispatched != before) rwCarried = true;
            }
            t.Check(!rwCarried, "600 ticks: RimWard sent nobody for the ritual target (dispatched " + before + " -> " + EmergencyRescue.Dispatched + ")");
            if (v.Spawned && v.GetLord() == lord) lord.RemovePawn(v);
            // positive control in the same setup: out of the ritual the dispatcher sends a doctor (or the pawn is already in bed)
            w = 0;
            while (EmergencyRescue.Dispatched == before && !v.InBed() && w < 600) { yield return 10; w += 10; }
            t.Check(EmergencyRescue.Dispatched > before || v.InBed(), "out of the ritual: RimWard rescues the downed colonist again (" + w + " ticks, dispatched " + before + " -> " + EmergencyRescue.Dispatched + ")");
            if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            RescueT.End(map);
        }
    }
}
#endif
