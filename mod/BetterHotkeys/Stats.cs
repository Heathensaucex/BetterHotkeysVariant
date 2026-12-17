// The stats that matter, computed from the game's data for the editor's right panel: weapon damage per minute
// against each target type, armor penetration, ranges, accuracy; unit health, armor, speeds, vision, cost and
// build time; ability cooldowns and damage; what upgrades, research, veterancy and buffs change, in numbers.
// Read-only: the data objects are only read (through their properties), nothing is changed.
//
// Formulas (from the game's data; the hit chance tables are in code, not data):
// - a weapon with DamagePerMinute deals Damage per minute per model; otherwise each shot deals Damage (or the
//   projectile's impact + blast damage), and a cycle of its burst intervals (shoot / break, Min..Max seconds)
//   fires one shot per barrel of each shoot entry.
// - against a target type the damage is multiplied by the weapon's efficiency for that type; armor then
//   removes 8% per point above the weapon's armor penetration (game_settings: at least 10% stays).
using System;
using System.Collections.Generic;
using System.Linq;
using Il2CppInterop.Runtime.InteropTypes;
using KingArt.Data;

namespace BetterHotkeys;

public static class Stats
{
    public class Section
    {
        public string Title;
        public List<string> Lines = new();
    }

    private static readonly string[] TagNames =
        { "none", "light infantry", "infantry", "heavy infantry", "light vehicles", "vehicles", "heavy vehicles", "monsters", "heroes", "structures" };

    // ---------- entry points ----------

    public static List<Section> For(string kind, string id)
    {
        var s = new List<Section>();
        switch (kind)
        {
            case "unit":
                if (UnitData.TryGetData(id, out var u) && u != null) Unit(u, id, s);
                else if (StructureData.TryGetData(id, out var st) && st != null) Structure(st, s);
                break;
            case "ability":
                if (AbstractAbilityData.TryGetData(id, out var a) && a != null) Ability(a, s, "Ability");
                break;
            case "upgrade":
                if (UpgradeData.TryGetData(id, out var up) && up != null) Upgrade(up, s);
                break;
            case "research":
                if (ResearchData.TryGetData(id, out var r) && r != null) Research(r, s);
                break;
        }
        return s.Where(x => x.Lines.Count > 0).ToList();
    }

    // ---------- units ----------

    private static void Unit(UnitData u, string id, List<Section> s)
    {
        var main = new Section { Title = "Unit" };
        s.Add(main);
        var sim = Get(u, "SimulationData");

        var members = Members(u);
        var totalHp = 0f;
        foreach (var m in members) totalHp += m.Hp * m.Count;
        if (members.Count > 0)
            main.Lines.Add(members.Count == 1
                ? $"Health: {V(members[0].Hp)} × {members[0].Count} model{(members[0].Count > 1 ? "s" : "")} = {V(totalHp)}"
                : $"Health: {string.Join(" + ", members.Select(m => $"{m.Count} × {V(m.Hp)} ({m.Name})"))} = {V(totalHp)}");
        main.Lines.Add($"Armor: {V(F(sim, "Armor"))}" + (F(sim, "InvulnerabilitySave") > 0 ? $" · invulnerable save {Pct(F(sim, "InvulnerabilitySave"))}" : ""));
        var tag = Get(Sys(u, "CombatData"), "SimulationData");
        if (tag != null) main.Lines.Add($"Target type: {Pretty(Get(tag, "Tag")?.ToString())}" + (Get(tag, "Size") is { } size ? $" · size {Pretty(size.ToString())}" : ""));
        var m0 = members.FirstOrDefault();
        if (m0 != null)
            main.Lines.Add($"Speed: run {V(m0.Run)} · in combat {V(m0.Combat)} · charge {V(m0.Charge)}" + (m0.Turn > 0 ? $" · turn {V(m0.Turn)}" : ""));
        main.Lines.Add($"Vision {V(F(sim, "VisionRange"))} · ranged range {V(F(sim, "RangedCombatRange"))} · melee range {V(F(sim, "MeleeCombatRange"))}");
        Cost(id, main.Lines);
        var upkeep = new[] { ("RequisitionUpkeep", "requisition"), ("PowerUpkeep", "power"), ("DominionUpkeep", "dominion") }
            .Select(x => (v: F(sim, x.Item1), x.Item2)).Where(x => x.v > 0).Select(x => $"{V(x.v)} {x.Item2}").ToList();
        if (upkeep.Count > 0) main.Lines.Add("Upkeep: " + string.Join(" · ", upkeep));
        var pop = F(Get(Sys(u, "PopulationCostOptionData"), "SimulationData") ?? Sys(u, "PopulationCostOptionData"), "Amount");
        if (pop > 0) main.Lines.Add($"Population: {V(pop)}");
        if (F(sim, "ForcedRetreatTime") > 0) main.Lines.Add($"Forced retreat: {V(F(sim, "ForcedRetreatTime"))} s at retreat speed {V(F(sim, "RetreatSpeed"))}");

        // Weapons of each model, per squad.
        var weapons = new Section { Title = "Weapons (per squad, before armor)" };
        s.Add(weapons);
        foreach (var m in members)
            foreach (var w in m.Weapons.Distinct())
                Weapon(w, w.Contains("sgt") ? 1 : m.Count, w.Contains("sgt") ? "Sergeant" : $"{m.Name} ×{m.Count}", weapons.Lines);
        foreach (var m in members.Where(m => m.Balance != null))
        {
            var b = m.Balance;
            string R(string k) => $"{V(F(b, k + "MinDamage"))}–{V(F(b, k + "MaxDamage"))}";
            if (F(b, "LightInfantryMaxDamage") + F(b, "VehicleMaxDamage") > 0)
                weapons.Lines.Add($"<color=#9AA3AD>Game's own damage rating ({m.Name}): light infantry {R("LightInfantry")} · heavy infantry {R("HeavyInfantry")} · vehicles {R("Vehicle")} · structures {R("Structure")}</color>");
        }
        weapons.Lines.Add("<color=#9AA3AD>Armor removes 8% of the damage per point above the weapon's AP (10% always gets through).</color>");

        // Weapons the unit's wargear gives (upgrades included).
        var unit = UnitCatalog.Get(id);
        if (unit != null)
        {
            var gear = new Section { Title = "Wargear weapons (per model)" };
            var shown = members.SelectMany(m => m.Weapons).ToHashSet();
            foreach (var up in unit.Upgrades.Where(x => !x.IsResearch))
            {
                if (!UpgradeData.TryGetData(up.Id, out var ud) || ud == null) continue;
                var found = new Found { StopAtAbilities = true, IntoUnits = true };
                Walk(Get(ud, "UpgradeEffects"), found);
                // The upgrade's own weapons: those named like it when there are some (its unit variant carries others too).
                var key = up.Id.Split('_').Last().Replace("*2", "");
                var mine = found.Weapons.Where(w => key.Length > 3 && w.Contains(key)).ToList();
                foreach (var w in (mine.Count > 0 ? mine : found.Weapons).Where(shown.Add))
                    Weapon(w, 1, $"{up.Name}: ", gear.Lines, true);
            }
            s.Add(gear);
        }

        // Hidden modifiers: veterancy, retreat, and what the game's tooltip never says.
        var hidden = new Section { Title = "Hidden modifiers" };
        s.Add(hidden);
        var found2 = new Found();
        Walk(Get(u, "RetreatBuffs"), found2);
        foreach (var e in found2.Effects) hidden.Lines.Add("While retreating: " + e);
        Veterancy(Get(u, "VeterancyData") ?? Get(sim, "VeterancySimulationData"), hidden.Lines);
        var combat = tag;
        if (F(combat, "ConcealedIncomingDamageModifier") is var c && c != 0 && c != 1) hidden.Lines.Add($"Incoming damage while concealed: ×{V(c)}");
        if (F(combat, "ArmorOfContemptMultiplierPerModelKill") is var aoc && aoc > 0 && aoc != 1) hidden.Lines.Add($"Armor of contempt per model kill: ×{V(aoc)}");
        if (F(sim, "FirstDeathHealthPercent") is var fd && fd > 0) hidden.Lines.Add($"First model dies at {V(fd)}% squad health");
    }

    private static void Structure(StructureData st, List<Section> s)
    {
        var main = new Section { Title = "Structure" };
        s.Add(main);
        var sim = Get(st, "SimulationData");
        var systems = (Tooltips.Items(Get(Get(st, "UnitySystemData"), "_list"), 128) ?? new List<object>()).Select(Tooltips.Concrete).ToList();
        // The finished phase (the one with the most health) has the structure's health, armor and vision.
        var phase = (Tooltips.Items(Get(Get(st, "StructurePhases"), "_list"), 128) ?? new List<object>()).Select(x => { var c = Tooltips.Concrete(x); return Get(c, "SimulationData") ?? c; }).OrderBy(x => F(x, "MaxHealth")).LastOrDefault()
                    ?? (Tooltips.Items(Get(sim, "StructureSimPhases"), 128) ?? new List<object>()).Select(Tooltips.Concrete).LastOrDefault();
        if (B(phase, "Invulnerable")) main.Lines.Add("Invulnerable");
        float Num(string n) => new[] { F(phase, n), F(sim, n) }.Concat(systems.Select(x => First(F(Get(x, "SimulationData"), n), F(x, n)))).FirstOrDefault(x => x > 0);
        if (Num("MaxHealth") is var hp && hp > 0) main.Lines.Add($"Health: {V(hp)}");
        if (Num("Armor") is var ar && ar > 0) main.Lines.Add($"Armor: {V(ar)}");
        if (Num("VisionRange") is var vr && vr > 0) main.Lines.Add($"Vision: {V(vr)}");
        Cost(Get(st, "Identifier")?.ToString(), main.Lines);
        var found = new Found();
        Walk(Get(st, "UnitySystemData"), found, 5);
        var w = new Section { Title = "Weapons" };
        foreach (var x in found.Weapons.Distinct()) Weapon(x, 1, "", w.Lines);
        s.Add(w);
    }

    private class Member
    {
        public string Name;
        public int Count;
        public float Hp, Run, Combat, Charge, Turn;
        public List<string> Weapons = new();
        public object Balance;
    }

    private static List<Member> Members(UnitData u)
    {
        var list = new List<Member>();
        foreach (var (amounts, field) in new[] { (Get(u, "Models"), "Model"), (Get(u, "Vehicles"), "Vehicle") })
            foreach (var a in Tooltips.Items(amounts) ?? new List<object>())
            {
                var ma = Tooltips.Concrete(a);
                var md = Tooltips.Concrete(Get(ma, field));
                if (md == null) continue;
                var ms = Get(md, "SimulationData");
                var m = new Member
                {
                    Count = (int)F(ma, "Amount"),
                    Name = ShortName(Get(md, "Identifier")?.ToString() ?? Get(md, "name")?.ToString() ?? field),
                    Hp = First(F(md, "MaxHealth"), F(ms, "MaxHealth")),
                    Run = First(F(md, "RunSpeed"), F(ms, "RunSpeed"), F(md, "MotionSpeed"), F(ms, "MotionSpeed")),
                    Combat = First(F(md, "CombatSpeed"), F(ms, "CombatSpeed"), F(md, "MotionSpeed"), F(ms, "MotionSpeed")),
                    Charge = First(F(md, "ChargeSpeed"), F(ms, "ChargeSpeed"), F(md, "MotionSpeed"), F(ms, "MotionSpeed")),
                    Turn = First(F(md, "ProportionalTurnSpeed"), F(md, "RotationSpeed"), F(ms, "RotationSpeed")),
                };
                var found = new Found();
                Walk(ms, found, 4);
                Walk(Get(md, "UnitySystemData"), found, 4);
                m.Weapons = found.Weapons;
                m.Balance = Get(md, "UIBalancingData");
                var same = list.FirstOrDefault(x => x.Name == m.Name);
                if (same != null) { same.Count += m.Count; continue; }
                list.Add(m);
            }
        return list;
    }

    // ---------- weapons ----------

    private static void Weapon(string id, int models, string label, List<string> lines, bool inline = false, bool perHit = false)
    {
        if (!WeaponSharedData.TryGetData(id, out var w) || w == null) return;
        var name = Loca.First(null, id + "_name", "tooltip_" + id + "_title") ?? ShortName(id);
        var melee = (Get(w, "Type")?.ToString() ?? "").Contains("Melee");
        var proj = Tooltips.Concrete(Get(w, "Projectile"));
        var psim = Get(proj, "SimulationData");
        var perMinute = B(w, "DamagePerMinute");
        var shot = F(w, "Damage");
        var blast = 0f;
        if (psim != null && !perMinute) { shot = F(psim, "ImpactDamage"); blast = F(psim, "BlastDamage"); }
        var ap = (int)First(psim != null ? F(psim, "ArmorPenetration") : 0, F(w, "ArmorPenetration"));

        // Damage per minute of one model.
        float dpm;
        string how;
        if (perMinute) { dpm = shot; how = ""; }
        else
        {
            var (cycle, shots) = Burst(w);
            if (cycle <= 0) { cycle = F(w, "CooldownDuration") + F(w, "ShootDuration"); shots = 1; }
            dpm = cycle > 0 ? (shot + blast) * shots * 60f / cycle : 0;
            how = cycle > 0 ? $" ({V(shot)}{(blast > 0 ? $"+{V(blast)} blast" : "")} × {shots} every {V(cycle)} s)" : "";
        }

        // Per target type: the damage of one model (per minute, or per hit), then of the squad; grouped by equal values.
        var eff = Efficiencies(Get(w, "DamageEfficiencies"));
        if (eff.Count == 0 && psim != null) eff = Efficiencies(Get(psim, "DamageEfficiencies"));
        var perTag = new float[10];
        for (var t = 1; t <= 9; t++) perTag[t] = (perHit ? shot + blast : dpm) * (eff.TryGetValue(t, out var e) ? e : 1f);

        // An adaptive projectile: a different projectile per target type (a frag grenade against infantry, a krak one against vehicles).
        var adaptive = Tooltips.Concrete(Get(w, "AdaptiveProjectile"));
        if (adaptive != null && shot + blast <= 0)
        {
            var def = Tooltips.Concrete(Get(adaptive, "DefaultProjectile"));
            var byTag = new Dictionary<int, object>();
            foreach (var tp in Tooltips.Items(Get(adaptive, "TagProjectiles")) ?? new List<object>())
            {
                var x = Tooltips.Concrete(tp);
                try { byTag[Convert.ToInt32(Get(x, "TargetTag"))] = Tooltips.Concrete(Get(x, "Projectile")); } catch { }
            }
            var (cyc, n) = Burst(w);
            if (cyc <= 0) { cyc = F(w, "CooldownDuration") + F(w, "ShootDuration"); n = 1; }
            for (var t = 1; t <= 9; t++)
            {
                var pr = byTag.TryGetValue(t, out var x) ? x : def;
                var ps = Get(pr, "SimulationData");
                var pe = Efficiencies(Get(ps, "DamageEfficiencies"));
                var hitDmg = (F(ps, "ImpactDamage") + F(ps, "BlastDamage")) * (pe.TryGetValue(t, out var e2) ? e2 : 1f);
                perTag[t] = perHit || cyc <= 0 ? hitDmg : hitDmg * n * 60f / cyc;
            }
            ap = (int)F(Get(def, "SimulationData"), "ArmorPenetration");
            how = cyc > 0 ? $" (a grenade every {V(cyc)} s, picked by target type)" : "";
        }
        var unitName = perHit ? "per hit" : "DPM";
        var byValue = Enumerable.Range(1, 9).GroupBy(t => perTag[t]).OrderByDescending(g => g.Key)
            .Select(g => $"{V(g.Key * (perHit ? 1 : models))} vs {(g.Count() == 9 ? "all targets" : string.Join(", ", g.Select(t => TagNames[t])))}");
        lines.Add($"<b>{label}{(inline || label == "" ? "" : " · ")}{name}</b> ({(melee ? "melee" : "ranged")})");
        var area = F(w, "AreaBlastDamage");
        if (perTag.Max() <= 0 && area > 0)
        {
            var (cyc, _) = Burst(w);
            var beam = Beam(w);
            lines.Add($"   area damage {V(area)} to each model in a {V(F(w, "AreaDamageConeAngle"))}° cone up to {V(F(w, "AreaDamageRadius"))} m" +
                      (beam > 0 && cyc > 0 ? $", firing {V(beam)} s of every {V(cyc)} s" : ""));
        }
        else
            lines.Add($"   {unitName} {string.Join(" · ", byValue)}" + (models > 1 && !perHit ? $"  <color=#9AA3AD>({V(perTag.Max())} per model{how})</color>" : how != "" ? $"  <color=#9AA3AD>{how}</color>" : ""));

        // Range: the weapon's own, or the unit's ranged range. (OptimalRange is 14 on nearly every weapon: not shown.)
        var range = melee ? "" : F(w, "MaxRange") > 0
            ? $" · range {(F(w, "MinRange") > 1 ? V(F(w, "MinRange")) + "–" : "")}{V(F(w, "MaxRange"))}"
            : " · unit's range";
        var extra = new List<string>();
        if (F(w, "InvulnerabilitySavePenetration") > 0) extra.Add($"ignores {Pct(F(w, "InvulnerabilitySavePenetration"))} invulnerable save");
        var hit = HitChances(Get(w, "HitchancePerSize"));
        if (hit != "") extra.Add("hit chance " + hit);
        if (B(w, "CustomMovingModifiers")) extra.Add($"while moving ×{V(F(w, "MovingDamageModifier"))}");
        else if (B(w, "MovingDamageReduction") && !melee) extra.Add("while moving ×0.7 (infantry default)");
        if (B(w, "UsesShootIntoMeleeFightMultiplier") && !melee) extra.Add("into a melee fight ×0.7");
        if (F(w, "AreaDamageRadius") > 0) extra.Add($"area {V(F(w, "AreaDamageRadius"))} m");
        if (psim != null && F(psim, "ImpactRadius") > 0) extra.Add($"blast radius {V(F(psim, "ImpactRadius"))} m");
        if ((Get(w, "Type")?.ToString() ?? "").Contains("AttachedCombi")) extra.Add("combi weapon: fires along with the main one");
        var state = Get(w, "EnablingState")?.ToString();
        if (state == "Moving") extra.Add("only while moving");
        lines.Add($"   AP {ap}{range}" + (extra.Count > 0 ? " · " + string.Join(" · ", extra) : ""));

        // What a hit does beyond damage (buffs on the target or on the shooter).
        var found = new Found();
        Walk(Get(w, "Buffs"), found, 5);
        foreach (var e in found.Effects) lines.Add("   on hit: " + e);
    }

    /// <summary>One burst cycle: its length in seconds and the shots it fires (one per barrel of each shoot entry).</summary>
    private static (float cycle, int shots) Burst(object w)
    {
        var cycle = 0f;
        var shots = 0;
        foreach (var e in Tooltips.Items(Get(w, "BurstIntervalV2"), 128) ?? new List<object>())
        {
            var x = Tooltips.Concrete(e);
            cycle += (F(x, "Min") + F(x, "Max")) / 2f;
            if (Get(x, "Type")?.ToString() == "Shoot")
                shots += Math.Max(1, (Get(x, "Barrels")?.ToString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Length);
        }
        return (cycle, shots);
    }

    /// <summary>Seconds of beam (continuous fire) in one burst cycle.</summary>
    private static float Beam(object w) =>
        (Tooltips.Items(Get(w, "BurstIntervalV2"), 128) ?? new List<object>()).Select(Tooltips.Concrete)
            .Where(x => Get(x, "Type")?.ToString() == "Beam").Sum(x => (F(x, "Min") + F(x, "Max")) / 2f);

    private static Dictionary<int, float> Efficiencies(object list)
    {
        var d = new Dictionary<int, float>();
        foreach (var e in Tooltips.Items(list, 128) ?? new List<object>())
        {
            try
            {
                var tag = Convert.ToInt32(Get(e, "Tag"));
                if (tag > 0 && tag < TagNames.Length) d[tag] = F(e, "Efficiency");
            }
            catch { /* not an entry */ }
        }
        return d;
    }

    private static string HitChances(object list)
    {
        var parts = new List<string>();
        foreach (var e in Tooltips.Items(list) ?? new List<object>())
        {
            var x = Tooltips.Concrete(e);
            var size = Get(x, "Size") ?? Get(x, "Key");
            var v = First(F(x, "HitChance"), F(x, "Chance"), F(x, "Value"));
            if (size != null) parts.Add($"{Pretty(size.ToString())} {Pct(v)}");
            else if (Tooltips.StructText(e) is { Length: > 0 } t) parts.Add(t);
        }
        return string.Join(", ", parts);
    }

    // ---------- abilities, upgrades, research ----------

    private static void Ability(AbstractAbilityData a, List<Section> s, string title)
    {
        var main = new Section { Title = title };
        s.Add(main);
        object sim = null;
        try { sim = a.GetSimulationData(); } catch { }
        var cd = F(sim, "Cooldown");
        if (cd > 0) main.Lines.Add($"Cooldown: {V(cd)} s" + (F(sim, "CooldownRandomness") > 0 ? $" (± {V(F(sim, "CooldownRandomness"))})" : ""));
        if (F(sim, "MaxCharges") > 0) main.Lines.Add($"Charges: {V(F(sim, "MaxCharges"))}, one back every {V(F(sim, "ChargeRefillCooldown"))} s");
        if (F(sim, "Duration") > 0) main.Lines.Add($"Duration: {V(F(sim, "Duration"))} s");
        if (F(sim, "Radius") > 0) main.Lines.Add($"Radius: {V(F(sim, "Radius"))} m");
        if (F(sim, "Range") > 0) main.Lines.Add($"Range: {V(F(sim, "Range"))}");
        if (F(sim, "AidAmount") > 0) main.Lines.Add($"Aid: {V(F(sim, "AidAmount"))} every {V(F(sim, "AidPeriod"))} s" + (F(sim, "CostPercent") > 0 ? $" at {Pct(F(sim, "CostPercent"))} of the cost" : ""));
        if (F(sim, "BlockingDuration") > 0) main.Lines.Add($"Busy for {V(F(sim, "BlockingDuration"))} s after use");

        var found = new Found();
        Walk(a, found, 7);
        if (found.Weapons.Count > 0)
        {
            var d = new Section { Title = "Damage" };
            foreach (var w in found.Weapons.Distinct()) Weapon(w, 1, "", d.Lines, perHit: true);
            s.Add(d);
        }
        foreach (var p in found.Projectiles.Distinct())
            if (Projectile(p) is { Length: > 0 } pl) main.Lines.Add(pl);
        if (found.Effects.Count > 0) s.Add(new Section { Title = "Effects", Lines = found.Effects.Distinct().ToList() });
    }

    private static void Upgrade(UpgradeData u, List<Section> s)
    {
        var main = new Section { Title = "Upgrade" };
        s.Add(main);
        var sim = Get(u, "SimulationData");
        var cost = CostText(Get(sim, "UpgradeCost"));
        main.Lines.Add($"Cost: {(cost == "" ? "free" : cost)} · time {V(F(sim, "UpgradeTime"))} s" + (B(sim, "Removable") ? " · removable" : ""));
        var found = new Found { StopAtAbilities = true, IntoUnits = true };
        Walk(Get(u, "UpgradeEffects"), found, 7);
        foreach (var w in found.Weapons.Distinct()) Weapon(w, 1, "Weapon", main.Lines);
        foreach (var p in found.Projectiles.Distinct())
            if (Projectile(p) is { Length: > 0 } pl) main.Lines.Add(pl);
        if (found.Effects.Count > 0) s.Add(new Section { Title = "Effects", Lines = found.Effects.Distinct().ToList() });
        foreach (var ab in found.Abilities.Distinct())
            if (AbstractAbilityData.TryGetData(ab, out var a) && a != null)
                Ability(a, s, "Gives " + (Loca.First(null, $"tooltip_{ab}_title") ?? ShortName(ab)));
    }

    private static void Research(ResearchData r, List<Section> s)
    {
        var main = new Section { Title = "Research" };
        s.Add(main);
        var sim = Get(r, "SimulationData");
        main.Lines.Add($"Time: {V(F(sim, "Duration"))} s");
        var dep = Get(sim, "DependsOnResearch")?.ToString();
        if (!string.IsNullOrEmpty(dep)) main.Lines.Add("Needs: " + (Loca.First(null, dep + "_name") ?? ShortName(dep)));
        var found = new Found();
        Walk(Get(r, "ResearchEffects"), found, 7);
        if (found.Effects.Count > 0) s.Add(new Section { Title = "Effects", Lines = found.Effects.Distinct().ToList() });
        foreach (var w in found.Weapons.Distinct()) Weapon(w, 1, "Weapon", main.Lines);
    }

    private static string Projectile(string id)
    {
        if (!ProjectileData.TryGetData(id, out var p) || p == null) return "";
        var sim = Get(p, "SimulationData");
        var eff = Efficiencies(Get(sim, "DamageEfficiencies"));
        var dmg = F(sim, "ImpactDamage") + F(sim, "BlastDamage");
        var byValue = Enumerable.Range(1, 9).GroupBy(t => eff.TryGetValue(t, out var e) ? e : 1f).OrderByDescending(g => g.Key)
            .Select(g => $"{V(dmg * g.Key)} vs {(g.Count() == 9 ? "all targets" : string.Join(", ", g.Select(t => TagNames[t])))}");
        return $"<b>{Loca.First(null, id + "_name") ?? ShortName(id)}</b>: damage {string.Join(" · ", byValue)} · AP {V(F(sim, "ArmorPenetration"))}" +
               (F(sim, "ImpactRadius") > 0 ? $" · radius {V(F(sim, "ImpactRadius"))} m" : "");
    }

    // ---------- cost and build time (from the building that builds it) ----------

    private static Dictionary<string, (float time, string cost, string where)> _builds;
    private static bool _buildsLoca;

    private static void Cost(string id, List<string> lines)
    {
        if (id == null) return;
        if (_builds == null || _builds.Count == 0 || (!_buildsLoca && Loca.Ready))
        {
            var d = new Dictionary<string, (float time, string cost, string where)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var entries = AbstractScriptableData<StructureData>.AllEntries();
                if (entries != null)
                {
                    foreach (var st in entries)
                    {
                        if (st == null || string.IsNullOrEmpty(st.Identifier)) continue;
                        var where = Loca.First(null, st.Identifier + "_name") ?? ShortName(st.Identifier);
                        var systems = st.UnitySystemData?._list;
                        for (var i = 0; systems != null && i < systems.Count; i++)
                        {
                            var sys = Tooltips.Concrete(systems[i]);
                            if (sys == null || !sys.GetType().Name.Contains("BuildOption")) continue;
                            var sim = Get(sys, "SimulationData") ?? sys;
                            var unit = (Get(sys, "UnitIdentifier") ?? Get(sim, "UnitIdentifier"))?.ToString();
                            if (!string.IsNullOrEmpty(unit) && !d.ContainsKey(unit))
                                d[unit] = (F(sim, "BuildTime"), CostText(Get(sim, "BuildCost")), where);
                        }
                    }
                }
            }
            catch (Exception e) { Plugin.Dbg("Stats: build options: " + e.Message); }
            if (d.Count > 0) { _builds = d; _buildsLoca = Loca.Ready; }
        }
        if (_builds != null && _builds.TryGetValue(id, out var b))
            lines.Add($"Cost: {(b.cost == "" ? "free" : b.cost)} · build time {V(b.time)} s ({b.where})");
    }

    private static string CostText(object list)
    {
        var parts = new List<string>();
        foreach (var e in Tooltips.Items(list) ?? new List<object>())
        {
            var amount = First(F(e, "Amount"), F(e, "Value"));
            var type = Get(e, "TypeOfResource") ?? Get(e, "Type") ?? Get(e, "Resource");
            if (amount > 0) parts.Add($"{V(amount)} {Pretty(type?.ToString())?.ToLowerInvariant()}".Trim());
        }
        return string.Join(" + ", parts);
    }

    // ---------- walking the data for weapons, projectiles, abilities and buff effects ----------

    private class Found
    {
        public List<string> Weapons = new(), Projectiles = new(), Abilities = new(), Effects = new();
        public HashSet<IntPtr> Seen = new();
        public int Nodes;
        public string Suffix = "";
        public bool StopAtAbilities, IntoUnits;
        public object Root;
    }

    private static readonly string[] SkipNames =
        { "Visual", "Puppet", "Sfx", "SFX", "Audio", "Icon", "Loca", "Animation", "Shout", "Vfx", "VFX", "Prefab", "Decal",
          "Conditions", "ExecutionConditions", "Indicator", "Cursor", "Tooltip", "ToolTip", "Order", "Puppets", "Ai", "Scripting" };

    private static void Walk(object o, Found f, int depth = 6)
    {
        // One odd node (a half-built wrapper) must not cost the whole view.
        try { WalkNode(o, f, depth); }
        catch (Exception e) { Plugin.Dbg($"Stats: skipped a {o?.GetType().Name}: {e.Message}"); }
    }

    private static void WalkNode(object o, Found f, int depth)
    {
        o = Tooltips.Concrete(o);
        if (o == null || depth < 0 || f.Nodes > 1500) return;
        if (o is string str) { Ids(str, f); return; }
        if (o is not Il2CppObjectBase ob) return;
        if (!f.Seen.Add(ob.Pointer)) return;
        f.Nodes++;
        var type = o.GetType().Name;
        if (o is UnityEngine.Object && o is not UnityEngine.ScriptableObject) return;

        f.Root ??= o;
        if (o is WeaponSharedData ws) { Add(f.Weapons, ws.Identifier); return; }
        if (o is ProjectileData pd) { Add(f.Projectiles, pd.Identifier); return; }
        // Other units' data (a spawned unit, the owner) is theirs: not this item's numbers.
        if (!ReferenceEquals(o, f.Root) && (o is UnitData || o is StructureData || type == "ModelData" || type == "VehicleData"))
        {
            // An upgrade that swaps the unit's variant: that variant's weapons, read the safe way (as for a unit),
            // never a generic walk through a whole unit's data (it reaches native state and can crash the game).
            if (f.IntoUnits && o is UnitData ud)
                foreach (var m in Members(ud))
                    foreach (var w in m.Weapons) Add(f.Weapons, w);
            else if (f.IntoUnits && (type == "ModelData" || type == "VehicleData"))
            {
                Walk(Get(o, "SimulationData"), f, 4);
                Walk(Get(o, "UnitySystemData"), f, 4);
            }
            return;
        }
        // A model's weapon: only when enabled (other weapons wait for an upgrade).
        if (type == "WeaponSimulationData" || type == "WeaponData")
        {
            var wid = (Get(o, "WeaponSharedIdentifier") ?? Get(Get(o, "WeaponSharedData"), "Identifier"))?.ToString();
            var en = Get(o, "Enabled") ?? Get(Get(o, "SimulationData"), "Enabled");
            if (wid != null && en is not false) Add(f.Weapons, wid);
            if (wid != null) return;
        }
        if (o is AbstractAbilityData ad)
        {
            Add(f.Abilities, ad.Identifier);
            if (f.StopAtAbilities && !ReferenceEquals(o, f.Root)) return;
        }
        if (type.EndsWith("BuffActivatorData"))
        {
            // Who gets the buff and for how long.
            var old = f.Suffix;
            var target = Get(o, "Target")?.ToString() ?? "";
            var dur = F(o, "BuffDuration");
            f.Suffix = (target.Contains("Enemy") || target == "1" || target.Contains("Hit") ? " on the target" : "") + (dur > 0 ? $" for {V(dur)} s" : "");
            Walk(Get(o, "Buff"), f, depth - 1);
            f.Suffix = old;
            return;
        }
        if (type.Contains("MultipleComponentBasedBuffData")) { Buff(o, f); return; }
        if (type == "ComponentDataList" || type.EndsWith("ComponentDataList"))
        {
            var comps = (Tooltips.Items(Get(o, "_list")) ?? new List<object>()).Select(Tooltips.Concrete).ToList();
            if (comps.Any(c => c?.GetType().Name.Contains("BuffModifierComponentData") == true)) { Effect(comps, null, f.Effects); return; }
        }
        if (Get(o, "LevelBuffs") != null) { Veterancy(o, f.Effects); return; }

        var items = Tooltips.Items(o, 128);
        if (items != null) { foreach (var x in items) Walk(x, f, depth - 1); return; }
        foreach (var p in o.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length > 0 || p.Name.Contains('.') || SkipNames.Any(n => p.Name.Contains(n))) continue;
            if (p.DeclaringType == typeof(Il2CppObjectBase) || p.DeclaringType == typeof(Il2CppSystem.Object) || p.DeclaringType == typeof(UnityEngine.Object)) continue;
            if (p.PropertyType.IsPrimitive || p.PropertyType.IsEnum) continue;
            object v;
            try { v = p.GetValue(o); } catch { continue; }
            if (v is string s) { Ids(s, f); continue; }
            if (v is Il2CppObjectBase) Walk(v, f, depth - 1);
        }
    }

    private static void Ids(string s, Found f)
    {
        if (s.StartsWith("wpn_")) Add(f.Weapons, s);
        else if (s.StartsWith("prjctl_")) Add(f.Projectiles, s);
    }

    private static void Add(List<string> l, string id)
    {
        if (!string.IsNullOrEmpty(id) && !l.Contains(id)) l.Add(id);
    }

    /// <summary>A buff: components common to all its parts (who it applies to), then each part's stat and amount.</summary>
    private static void Buff(object buff, Found f)
    {
        var common = (Tooltips.Items(Get(Get(buff, "CommonComponents"), "_list"), 128) ?? new List<object>()).Select(Tooltips.Concrete).ToList();
        var sets = Tooltips.Items(Get(Get(buff, "EachBuffComponents"), "ComponentSets"), 128) ?? new List<object>();
        var any = false;
        foreach (var set in sets)
        {
            var comps = (Tooltips.Items(Get(Tooltips.Concrete(set), "Components"), 128) ?? new List<object>()).Select(Tooltips.Concrete).ToList();
            any |= Effect(comps, common, f.Effects, f.Suffix);
        }
        if (!any && common.Count > 0) Effect(common, null, f.Effects, f.Suffix);
    }

    private static readonly string[] NotStats =
        { "BuffComponentData", "BuffModifierComponentData", "TimeInterpolatedBuffModifierComponentData", "DefaultComponentData", "AddBuffInfoTagComponentData" };

    /// <summary>"+25% all damage · necron warrior" from a list of buff components; false when it has no amount.</summary>
    private static bool IsStat(string n) =>
        (n.EndsWith("BuffComponentData") || n.EndsWith("ModifierComponentData")) && !NotStats.Contains(n) && !n.StartsWith("ApplyTo") &&
        !n.StartsWith("Area") && !n.StartsWith("Global") && !n.StartsWith("Process") && !n.Contains("Marker") && !n.StartsWith("NonStacking");

    private static bool Effect(List<object> comps, List<object> context, List<string> lines, string suffix = "")
    {
        context ??= new List<object>();
        var all = comps.Concat(context).Where(c => c != null).ToList();
        bool IsMod(object c) => c?.GetType().Name.Contains("BuffModifierComponentData") == true;
        var mod = comps.FirstOrDefault(IsMod) ?? context.FirstOrDefault(IsMod);
        if (mod == null) return false;
        var names = comps.Where(c => c != null).Select(c => c.GetType().Name).Where(IsStat).ToList();
        if (names.Count == 0) names = context.Where(c => c != null).Select(c => c.GetType().Name).Where(IsStat).ToList();
        var stats = names.Select(StatName).ToList();
        if (stats.Count == 0) return false;
        if (all.Any(c => c.GetType().Name.StartsWith("NonStacking"))) suffix += " (doesn't stack)";
        var abs = F(mod, "AbsoluteModifier"); var rel = F(mod, "RelativeModifier"); var mul = F(mod, "MultiplicativeModifier");
        var amount = new List<string>();
        if (Math.Abs(rel) > 1e-4) amount.Add($"{(rel > 0 ? "+" : "")}{V(rel * 100)}%");
        if (Math.Abs(abs) > 1e-4) amount.Add($"{(abs > 0 ? "+" : "")}{V(abs)}");
        if (Math.Abs(mul) > 1e-4) amount.Add($"×{V(1 + mul)}");
        if (amount.Count == 0) return false;
        lines.Add($"{string.Join(" ", amount)} {string.Join(", ", stats)}{Targets(all)}{suffix}");
        return true;
    }

    private static string StatName(string type)
    {
        foreach (var suffix in new[] { "BuffComponentData", "ModifierComponentData", "ComponentData" })
            if (type.EndsWith(suffix)) { type = type.Substring(0, type.Length - suffix.Length); break; }
        type = type.Replace("Modifier", "").Replace("CoDi", "CombatDirector");
        return Pretty(type).ToLowerInvariant().Replace(" multiplier", "");
    }

    private static string Targets(List<object> comps)
    {
        var parts = new List<string>();
        foreach (var c in comps)
        {
            var n = c.GetType().Name;
            if (n.StartsWith("ApplyToTags"))
            {
                foreach (var (field, prefix) in new[] { ("HasTags", ""), ("HasNotTags", "not ") })
                    foreach (var t in Tooltips.Items(Get(c, field)) ?? new List<object>())
                    {
                        var tn = t?.ToString() ?? "";
                        var obj = Tooltips.Concrete(t);
                        var cr = Get(obj, "classRef")?.ToString() ?? Get(obj, "FullName")?.ToString() ?? tn;
                        cr = cr.Split(',')[0];
                        cr = cr.Substring(cr.LastIndexOfAny(new[] { '+', '.' }) + 1).Replace("Unit_", "").Replace("Type_", "");
                        parts.Add(prefix + Pretty(cr).ToLowerInvariant());
                    }
            }
            else if (n.StartsWith("ApplyToOwnerOnly")) parts.Add("itself");
            else if (n.StartsWith("ApplyToAttachedUnit")) parts.Add("the attached unit");
            else if (n.StartsWith("AreaBuff") && F(c, "Radius") > 0) parts.Add($"within {V(F(c, "Radius"))} m");
            else if (n.StartsWith("GlobalBuff")) parts.Add("all your units");
        }
        return parts.Count == 0 ? "" : " · " + string.Join(", ", parts.Distinct());
    }

    private static void Veterancy(object vet, List<string> lines)
    {
        vet = Tooltips.Concrete(vet);
        foreach (var lb in Tooltips.Items(Get(vet, "LevelBuffs"), 128) ?? new List<object>())
        {
            var b = Tooltips.Concrete(lb);
            var comps = (Tooltips.Items(Get(b, "BuffComponents"), 128) ?? new List<object>()).Select(x => Tooltips.Concrete(x)?.GetType().Name ?? "")
                .Where(n => !NotStats.Contains(n)).Select(StatName).ToList();
            var per = (Tooltips.Items(Get(b, "ModifiersPerLevel"), 128) ?? new List<object>()).Select(Tooltips.Concrete).ToList();
            if (per.Count == 0) continue;
            string Amount(object m)
            {
                var rel = F(m, "RelativeModifier");
                if (rel != 0) return $"{(rel > 0 ? "+" : "")}{V(rel * 100)}%";
                var abs = F(m, "AbsoluteModifier");
                return $"{(abs > 0 ? "+" : "")}{V(abs)}";
            }
            lines.Add($"Veterancy: {string.Join(", ", comps.DefaultIfEmpty(Get(b, "BuffName")?.ToString()))} {Amount(per[0])} at level 1 … {Amount(per[^1])} at level {per.Count}");
        }
    }

    // ---------- reading ----------

    private static object Sys(UnitData u, string typeName)
    {
        var systems = u.UnitySystemData?._list;
        for (var i = 0; systems != null && i < systems.Count; i++)
        {
            var sys = Tooltips.Concrete(systems[i]);
            if (sys?.GetType().Name == typeName) return sys;
        }
        return null;
    }

    /// <summary>A property by name, also its backing field forms (_name, _Name_k__BackingField).</summary>
    internal static object Get(object o, string name)
    {
        o = Tooltips.Concrete(o);
        if (o == null) return null;
        var t = o.GetType();
        var lower = char.ToLowerInvariant(name[0]) + name.Substring(1);
        foreach (var n in new[] { name, "_" + lower, "_" + name + "_k__BackingField", "_" + name, lower })
        {
            try
            {
                var p = t.GetProperty(n);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o);
                var fi = t.GetField(n);
                if (fi != null) return fi.GetValue(o);
            }
            catch { }
        }
        return null;
    }

    private static float F(object o, string name)
    {
        var v = Get(o, name);
        if (v == null) return 0;
        try { return v is Enum ? 0 : Convert.ToSingle(v); } catch { return 0; }
    }

    private static bool B(object o, string name) => Get(o, name) is bool b && b;

    private static float First(params float[] v) => v.FirstOrDefault(x => x > 0);

    private static string V(float v) => Math.Abs(v - Math.Round(v)) < 0.005 ? Math.Round(v).ToString("0") : v.ToString(Math.Abs(v) < 10 ? "0.##" : "0.#");

    private static string Pct(float v) => $"{V(v * 100)}%";

    private static string Pretty(string s) => string.IsNullOrEmpty(s) ? s : Tooltips.Pretty(s);

    private static string ShortName(string id) => string.IsNullOrEmpty(id) ? id : Pretty(string.Join("_", id.Split('_').Skip(2)));
}
