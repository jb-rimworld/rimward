// SPDX-License-Identifier: GPL-3.0-only
// RimWard - Hospital for Profit. Copyright (C) 2026 juliusberger00. Written for RimWard 2.1 (a GPL-3.0 fork of Hospital by Adamas and
// Hospital Fix And Tweak by assssssqwww). Licensed under the GNU General Public License version 3 (LICENSE);
// full source: https://github.com/jb-rimworld/rimward
using System.Collections.Generic;
using System.Linq;
using RimWard.Utilities;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimWard
{
    /// <summary>Which bed a rescued pawn is carried to.</summary>
    internal static class RescueBeds
    {
        /// <summary>
        /// Patients of the hospital keep RimWard's own bed rules (hospital and surgery beds, through the FindBedFor patch). For everybody
        /// else: the medical bed with the best tend quality (so Hospital Beds Gen 2's better beds win over a plain hospital bed), but
        /// when the case is urgent the nearest medical bed, unless the best one is hardly further away.
        /// </summary>
        /// <summary>
        /// Urgent case: is the better bed worth <paramref name="extraCells"/> more cells of carrying (at most 600 ticks)? The doctor carries,
        /// so the pace is theirs (as slow as Pawn.TicksPerMove makes a carrier), not the patient's crawl.
        /// </summary>
        internal static bool BestIsWorthIt(float extraCells, Pawn doctor) => extraCells * (doctor.TicksPerMoveCardinal * RescueTriage.CarrySlowdown) <= 600f;

        internal static Building_Bed Find(Pawn patient, Pawn doctor, RescueKind kind, bool urgent)
        {
            GuestStatus? gs = kind == RescueKind.Enemy ? GuestStatus.Prisoner : patient.GuestStatus;
            Building_Bed vanilla = RestUtility.FindBedFor(patient, doctor, false, false, gs);
            if (patient.IsPatient(out _, true) || kind == RescueKind.Enemy || kind == RescueKind.Animal) return vanilla;
            if (!(patient.Map?.listerBuildings != null)) return vanilla;
            Map map = patient.Map;
            Building_Bed best = null, nearest = null;
            float bestQ = float.MinValue, bestD = float.MaxValue, nearD = float.MaxValue;
            List<Building_Bed> beds = map.listerBuildings.AllBuildingsColonistOfClass<Building_Bed>().ToList();
            for (int i = 0; i < beds.Count; i++)
            {
                Building_Bed b = beds[i];
                if (!b.Medical || !b.Spawned || b.IsBurning()) continue;
                if (!RestUtility.IsValidBedFor(b, patient, doctor, false, false, false, gs)) continue;
                float q = b.GetStatValue(StatDefOf.MedicalTendQualityOffset);
                float d = b.Position.DistanceTo(patient.Position);
                if (q > bestQ + 0.0001f || (Mathf.Abs(q - bestQ) <= 0.0001f && d < bestD)) { best = b; bestQ = q; bestD = d; }
                if (d < nearD) { nearest = b; nearD = d; }
            }
            if (best == null) return vanilla;
            if (!urgent) return best;
            return BestIsWorthIt(bestD - nearD, doctor) ? best : nearest;
        }
    }
}
