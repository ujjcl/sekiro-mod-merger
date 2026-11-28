using System;
using System.Collections.Generic;
using System.Text;

namespace SekiroModMerger.Core.Diff;

public static class FriendlyFieldNameResolver {
    // Global common Sekiro param fields -> clean human-readable English names
    private static readonly Dictionary<string, string> GlobalFields = new(StringComparer.OrdinalIgnoreCase) {
        // Spirit Emblems & Resource Costs
        ["resourceItemA"] = "Spirit Emblem Cost",
        ["resourceItemB"] = "Spirit Emblem Cost (Alt 1)",
        ["resourceItemC"] = "Spirit Emblem Cost (Alt 2)",
        ["consumeResourceItemA"] = "Spirit Emblem Cost",
        ["consumeResourceItemB"] = "Spirit Emblem Cost (Alt 1)",
        ["consumeResourceItemC"] = "Spirit Emblem Cost (Alt 2)",

        // Shops & Economy
        ["value"] = "Shop Price (Sen)",
        ["sellQuantity"] = "Shop Stock Quantity",
        ["equipId"] = "Shop Item ID",
        ["equipType"] = "Shop Item Type",
        ["eventFlag"] = "Unlock Event Flag",
        ["mtrlId"] = "Required Material Set ID",
        ["sellValue"] = "Sell Price (Sen)",
        ["saleValue"] = "Base Buy Value (Sen)",
        ["baseChangePrice"] = "Prosthetic Upgrade Cost (Sen)",
        ["reinforcePrice"] = "Reinforce Cost (Sen)",
        ["fixPrice"] = "Repair Cost (Sen)",

        // Upgrade Materials & Skill Points
        ["materialId01"] = "Required Material #1",
        ["materialId02"] = "Required Material #2",
        ["materialId03"] = "Required Material #3",
        ["materialId04"] = "Required Material #4",
        ["materialId05"] = "Required Material #5",
        ["itemNum01"] = "Material #1 Amount",
        ["itemNum02"] = "Material #2 Amount",
        ["itemNum03"] = "Material #3 Amount",
        ["itemNum04"] = "Material #4 Amount",
        ["itemNum05"] = "Material #5 Amount",

        // Items & Consumables (EquipParamGoods)
        ["isConsume"] = "Consumed On Use",
        ["maxNum"] = "Max Carry Limit",
        ["maxRepositoryNum"] = "Max Storage Limit",
        ["refId_default"] = "Effect ID (Default)",
        ["refId_1"] = "Effect ID (Alt)",
        ["goodsUseAnim"] = "Use Animation",
        ["iconId"] = "Icon ID",
        ["sortId"] = "Inventory Sort Order",
        ["isDrop"] = "Can Be Dropped",
        ["enable_live"] = "Usable While Alive",
        ["enable_gray"] = "Usable While Grey",

        // Enemies & Bosses (NpcParam)
        ["hp"] = "Max Vitality (HP)",
        ["mp"] = "Max MP",
        ["stamina"] = "Max Posture",
        ["staminaRecoverBaseVel"] = "Posture Recovery Speed",
        ["getSoul"] = "XP Reward",
        ["itemLotId_enemy"] = "Enemy Drop Table ID",
        ["itemLotId_map"] = "Map Drop Table ID",
        ["def_phys"] = "Physical Defense",
        ["def_slash"] = "Slash Defense",
        ["def_blow"] = "Strike Defense",
        ["def_thrust"] = "Thrust Defense",
        ["def_mag"] = "Magic Defense",
        ["def_fire"] = "Fire Defense",
        ["def_thunder"] = "Lightning Defense",
        ["resist_poison"] = "Poison Resistance",
        ["resist_desease"] = "Terror Resistance",
        ["resist_blood"] = "Burn/Bleed Resistance",
        ["resist_curse"] = "Enfeeble Resistance",
        ["spEffectID0"] = "Passive Effect #1",
        ["spEffectID1"] = "Passive Effect #2",
        ["spEffectID2"] = "Passive Effect #3",
        ["spEffectID3"] = "Passive Effect #4",
        ["spEffectID4"] = "Passive Effect #5",
        ["spEffectID5"] = "Passive Effect #6",
        ["spEffectID6"] = "Passive Effect #7",
        ["spEffectID7"] = "Passive Effect #8",
        ["hitStopType"] = "Hitstop Type",
        ["teamType"] = "Faction / Team",

        // Combat & Attacks (AtkParam)
        ["atkPhys"] = "Physical Attack Power",
        ["atkMag"] = "Magic Attack Power",
        ["atkFire"] = "Fire Attack Power",
        ["atkThun"] = "Lightning Attack Power",
        ["atkStam"] = "Posture Damage",
        ["guardAtkRate"] = "Guard Posture Damage",
        ["guardBreakRate"] = "Guard Break Rate",
        ["atkPhysCorrection"] = "Physical Damage Multiplier",
        ["atkStamCorrection"] = "Posture Damage Multiplier",
        ["dmgLevel"] = "Stagger / Damage Level",
        ["knockbackDist"] = "Knockback Distance",
        ["spEffectId0"] = "On-Hit Effect #1",
        ["spEffectId1"] = "On-Hit Effect #2",
        ["spEffectId2"] = "On-Hit Effect #3",
        ["spEffectId3"] = "On-Hit Effect #4",
        ["spEffectId4"] = "On-Hit Effect #5",
        ["isArrowAtk"] = "Is Projectile Attack",
        ["isDisableParry"] = "Unparryable Attack",

        // Weapons & Prosthetics (EquipParamWeapon)
        ["attackBasePhysics"] = "Base Physical Damage",
        ["attackBaseFire"] = "Base Fire Damage",
        ["attackBaseThunder"] = "Base Lightning Damage",
        ["attackBaseStamina"] = "Base Posture Damage",
        ["saWeaponDamage"] = "Poise Damage",
        ["behaviorVariationId"] = "Moveset Variation ID",
        ["spEffectBehaviorId0"] = "Weapon Passive Effect #1",
        ["spEffectBehaviorId1"] = "Weapon Passive Effect #2",
        ["residentSpEffectId"] = "Equipped Passive Effect #1",
        ["residentSpEffectId1"] = "Equipped Passive Effect #2",
        ["residentSpEffectId2"] = "Equipped Passive Effect #3",

        // Buffs & Status Effects (SpEffectParam)
        ["effectEndurance"] = "Effect Duration (sec)",
        ["motionInterval"] = "Tick Interval (sec)",
        ["maxHpRate"] = "Max Vitality Multiplier",
        ["maxStaminaRate"] = "Max Posture Multiplier",
        ["physicsAttackPowerRate"] = "Physical Damage Multiplier",
        ["fireAttackPowerRate"] = "Fire Damage Multiplier",
        ["physicsDiffenceRate"] = "Physical Defense Multiplier",
        ["staminaAttackRate"] = "Posture Damage Multiplier",
        ["staminaRecoverChangeSpeed"] = "Posture Recovery Bonus",
        ["changeHpRate"] = "HP Change (%)",
        ["changeHpPoint"] = "HP Change (Flat)",
        ["soulRate"] = "XP Gain Multiplier",
        ["itemDropRate"] = "Item Drop Rate Bonus",

        // Loot (ItemLotParam)
        ["lotItemId01"] = "Drop Item #1",
        ["lotItemId02"] = "Drop Item #2",
        ["lotItemId03"] = "Drop Item #3",
        ["lotItemId04"] = "Drop Item #4",
        ["lotItemBasePoint01"] = "Drop Weight #1",
        ["lotItemBasePoint02"] = "Drop Weight #2",
        ["lotItemBasePoint03"] = "Drop Weight #3",
        ["lotItemBasePoint04"] = "Drop Weight #4",
        ["lotItemNum01"] = "Drop Quantity #1",
        ["lotItemNum02"] = "Drop Quantity #2",

        // Camera & Grapple
        ["camDistTarget"] = "Camera Distance",
        ["rotRangeMinX"] = "Camera Min Pitch",
        ["rotRangeMaxX"] = "Camera Max Pitch",
        ["camFovY"] = "Camera Field of View (FOV)",
        ["lockDist"] = "Lock-On Distance",
        ["chrLockRangeMaxRadius"] = "Max Lock-On Range",

        // GraphicsConfig
        ["m_textureFilterQuality"] = "Texture Filtering Quality",
        ["m_aaQuality"] = "Anti-Aliasing Quality",
        ["m_ssaoQuality"] = "SSAO Quality",
        ["m_dofQuality"] = "Depth of Field Quality",
        ["m_motionBlurQuality"] = "Motion Blur Quality",
        ["m_shadowQuality"] = "Shadow Quality",
        ["m_lightingQuality"] = "Lighting Quality",
        ["m_effectQuality"] = "Effects Quality",
        ["m_reflectionQuality"] = "Reflection Quality",
        ["m_waterQuality"] = "Water Quality",
        ["m_shaderQuality"] = "Shader Quality",
        ["m_volumetricEffectQuality"] = "Volumetric Quality"
    };

    public static string Resolve(string tableName, string rawFieldName) {
        if (string.IsNullOrWhiteSpace(rawFieldName)) return "";
        if (rawFieldName.StartsWith("<") && rawFieldName.EndsWith(">")) return rawFieldName;

        if (GlobalFields.TryGetValue(rawFieldName, out var friendly)) {
            return friendly;
        }

        // Smart fallback humanizer: converts camelCase / snake_case into readable words
        return HumanizeIdentifier(rawFieldName);
    }

    private static string HumanizeIdentifier(string raw) {
        if (string.IsNullOrWhiteSpace(raw)) return raw;

        string cleaned = raw.StartsWith("m_", StringComparison.OrdinalIgnoreCase) ? raw[2..] : raw;
        var sb = new StringBuilder(cleaned.Length + 8);
        for (int i = 0; i < cleaned.Length; i++) {
            char c = cleaned[i];
            if (c == '_') {
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
                continue;
            }
            if (i > 0 && char.IsUpper(c) && (char.IsLower(cleaned[i - 1]) || (i + 1 < cleaned.Length && char.IsLower(cleaned[i + 1])))) {
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            }
            sb.Append(sb.Length == 0 || sb[^1] == ' ' ? char.ToUpperInvariant(c) : c);
        }
        return sb.ToString().Trim();
    }
}
