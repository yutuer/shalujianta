using Godot;
using System;
using System.Collections.Generic;
using FishEatFish.Battle.Card;
using CardBase = FishEatFish.Battle.Card.Card;
using FishEatFish.Battle.CharacterSystem;
using FishEatFish.Battle.Core;
using FishEatFish.Battle.Effects;
using FishEatFish.Battle.Effects.Buffs;
using FishEatFish.Scenes;

namespace FishEatFish.Battle.Enlighten;

/// <summary>
/// **启灵（命座）系统** —— 让角色的**技能真的发生变化**。
///
/// ## 它是什么
/// wiki 里的「启灵」是角色的**天赋树**：本体（0 命）+ 3 次命座强化（启灵 1~3）。
/// 本项目本轮只做 **启灵 1~3**（+7 超限爆发增益、+15 之后的以后再说）。
///
/// ## 分工
/// - <see cref="EnlightenConfig"/>：**数据表**（<c>Data/enlighten.json</c>）—— 名称 / 描述 / 落地状态 / 未落地项。
/// - 本类：**逻辑** —— 战斗里真正生效的那些效果。
///
/// ## 两种修正
/// - **静态型**（只取决于命座等级，如凯蒂古拉 L1 的 ×1.5）→ 走 <see cref="CardEffectCalculator"/>，
///   卡面与战斗**同源**，不会出现「卡面写一套、战斗给另一套」。
/// - **动态型**（依赖运行时状态，如詹金 L1 的累计加成）→ 在出牌前算成 <see cref="EnlightenAdjust"/> 交给引擎。
///
/// ## 口径
/// 缺底层系统的（暴击 / 临时暴击 / 给自己加力量 / 触腕伤害 / 共感 / 献祭 …）**一律不硬凑近似**，
/// 而是在 <c>Data/enlighten.json</c> 里逐条登记为 pending。
/// </summary>
public static class EnlightenSystem
{
    // ==================== 状态计数器 key ====================

    /// <summary>詹金：本场战斗「布朗出动！」释放次数</summary>
    private const string KeyBrownOutCount = "battle.brown_out_count";

    /// <summary>詹金：本场战斗累计的「鼠群冲击」伤害加成百分比</summary>
    private const string KeyBrownOutPercent = "battle.brown_out_percent";

    /// <summary>卡斯托尔：本场战斗「黑羽」打出次数</summary>
    private const string KeyBlackFeatherPlayed = "battle.black_feather_played";

    /// <summary>卡斯托尔：本回合「黑羽」打出次数</summary>
    private const string KeyBlackFeatherTurn = "turn.black_feather_played";

    /// <summary>波吕克斯：本场战斗「圣心」打出次数（尚未被「离垢的审判」消耗）</summary>
    private const string KeySaintPlayed = "battle.pollux_saint_played";

    /// <summary>
    /// 波吕克斯：下一张指令卡额外生效的次数。
    /// ⚠️ **本回合**（wiki：「使自身**本回合**下张指令卡享受『苦痛救赎』效果」）→ 用 turn. 前缀，回合开始清零。
    /// </summary>
    public const string KeyNextExtraRepeat = "turn.next_extra_repeat";

    /// <summary>凯刻斯：本回合「破碎沉戟」额外狂气是否已经用过</summary>
    private const string KeyCaecusRageUsed = "turn.caecus_blood_rage";

    /// <summary>温柯尔：下回合要获得的护盾（绝对值）</summary>
    private const string KeyWinkleNextShield = "turn.winkle_next_shield";

    /// <summary>菲茵特：本场战斗死亡抵抗触发次数</summary>
    private const string KeyDeathResistanceCount = "battle.death_resistance_triggered";

    // ==================== 基础查询 ====================

    /// <summary>取某个角色当前的启灵等级（0 = 本体）</summary>
    public static int GetLevel(CharacterPosition pos)
    {
        return pos?.Character?.EnlightenLevel ?? 0;
    }

    /// <summary>某个角色的启灵等级是否**至少**达到 <paramref name="level"/></summary>
    public static bool Has(CharacterPosition pos, string characterId, int level)
    {
        if (pos == null || pos.Character == null) return false;
        if (pos.Character.CharacterId != characterId) return false;
        return pos.Character.EnlightenLevel >= level;
    }

    /// <summary>
    /// **某个角色的启灵等级是否至少达到 level，且那张卡属于这个角色**。
    /// 卡面与战斗同源时用（静态倍率）。
    /// </summary>
    private static bool CardBelongsTo(CardBase card, string characterId)
    {
        if (card == null) return false;
        return card.OwnerCharacterId == characterId;
    }

    // ==================== 静态型倍率（卡面与战斗同源） ====================

    /// <summary>静态伤害倍率（凯蒂古拉 L1 / 宁菲亚 L2 / 庞托斯 L2）</summary>
    public static float GetStaticDamageMultiplier(string cardId, int enlightenLevel)
    {
        if (string.IsNullOrEmpty(cardId)) return 1f;

        // 凯蒂古拉 L1「不熄之焰」：「打击」、「防御」造成的基础伤害提高 50%
        if (enlightenLevel >= 1 && (cardId == "kathigu_attack" || cardId == "kathigu_defense")) return 1.5f;

        // 宁菲亚 L2「无声浸润」：「夜潮汹涌」造成的伤害提高 50%
        if (enlightenLevel >= 2 && cardId == "nymphaea_special") return 1.5f;

        // 庞托斯 L2「空躯壳」：「纵魇掠袭」基础伤害提高 25%
        if (enlightenLevel >= 2 && cardId == "pontos_special") return 1.25f;

        return 1f;
    }

    /// <summary>静态护盾倍率（凯蒂古拉 L1 / 菲茵特 L2 / 凯刻斯 L2）</summary>
    public static float GetStaticShieldMultiplier(string cardId, int enlightenLevel)
    {
        if (string.IsNullOrEmpty(cardId)) return 1f;

        if (enlightenLevel >= 1 && cardId == "kathigu_defense") return 1.5f;
        if (enlightenLevel >= 2 && cardId == "faint_defense") return 1.25f;
        if (enlightenLevel >= 2 && cardId == "caecus_special") return 1.2f;

        return 1f;
    }

    /// <summary>静态治疗倍率（珈伦 L2）</summary>
    public static float GetStaticHealMultiplier(string cardId, int enlightenLevel)
    {
        if (string.IsNullOrEmpty(cardId)) return 1f;

        // 珈伦 L2「在糖霜里」：「蟾蜍炖菜」的中毒与回复生命效果提高 50%
        if (enlightenLevel >= 2 && cardId == "jialun_special2") return 1.5f;

        return 1f;
    }

    /// <summary>静态减益倍率（珈伦 L2 中毒 / 宁菲亚 L1 中毒）</summary>
    public static float GetStaticDebuffMultiplier(string cardId, string debuffId, int enlightenLevel)
    {
        if (string.IsNullOrEmpty(cardId)) return 1f;

        // 珈伦 L2「在糖霜里」：「蟾蜍炖菜」的中毒提高 50%
        if (enlightenLevel >= 2 && cardId == "jialun_special2" && debuffId == "poison") return 1.5f;

        // 宁菲亚 L1「海之躯体」：「丧钟遥鸣」施加的中毒提高 100%
        if (enlightenLevel >= 1 && cardId == "nymphaea_special2" && debuffId == "poison") return 2f;

        return 1f;
    }

    /// <summary>静态狂气倍率（凯蒂古拉 L1）</summary>
    public static float GetStaticRageMultiplier(string cardId, int enlightenLevel)
    {
        if (string.IsNullOrEmpty(cardId)) return 1f;

        // 凯蒂古拉 L1「不熄之焰」：「打击」、「防御」造成的狂气提高 50%
        if (enlightenLevel >= 1 && (cardId == "kathigu_attack" || cardId == "kathigu_defense")) return 1.5f;

        return 1f;
    }

    // ==================== 卡牌创建时（静态属性） ====================

    /// <summary>
    /// **建卡时把启灵的「静态效果」落到卡上** ——
    /// 艾尔瓦 L1「临战体势」视为防御、诺缔拉 L2「高热区禁入」获得预备1、
    /// 墨菲 L1「螺湮逆流」获得保留、凯刻斯 L2「逆鳞之护」获得保留。
    ///
    /// ⚠️ 只能对**克隆出来的实例**调用（模板是共享实例，改了会漏到下一场战斗）。
    /// </summary>
    public static void ApplyToCard(CardBase card, CharacterDefinition character)
    {
        if (card == null || character == null) return;

        int level = character.EnlightenLevel;
        if (level <= 0) return;

        // 艾尔瓦 L1「固守阵地」：「临战体势」视为「防御」
        if (character.CharacterId == "alva" && level >= 1 && card.CardId == "alva_special")
        {
            card.IsDefense = true;
        }

        // 诺缔拉 L2「缺失的螺母」：「高热区禁入」获得预备1
        if (character.CharacterId == "nuodila" && level >= 2 && card.CardId == "nuodila_special")
        {
            if (!card.Affixes.Contains("prep1"))
            {
                card.Affixes.Add("prep1");
            }
        }

        // 墨菲 L1「隐忍的叛逆」：「螺湮逆流」获得保留
        if (character.CharacterId == "murphy" && level >= 1 && card.CardId == "murphy_special")
        {
            GrantRetain(card);
        }

        // 凯刻斯 L2「鳞刺聚合」：「逆鳞之护」并获得保留
        if (character.CharacterId == "caecus" && level >= 2 && card.CardId == "caecus_special")
        {
            GrantRetain(card);
        }
    }

    /// <summary>给一张卡加上「保留」词缀 + 保留效果</summary>
    private static void GrantRetain(CardBase card)
    {
        if (!card.Affixes.Contains(Card.CardAffix.Retain))
        {
            card.Affixes.Add(Card.CardAffix.Retain);
        }

        bool hasRetainEffect = false;
        foreach (CardEffect effect in card.Effects)
        {
            if (effect.Type == CardEffectType.Retain)
            {
                hasRetainEffect = true;
                break;
            }
        }
        if (!hasRetainEffect)
        {
            card.Effects.Add(new CardEffect { Type = CardEffectType.Retain });
        }
    }

    /// <summary>
    /// **保留叠层的上限**（珈伦 L1「静默守望」最大可叠加次数提高至 3）。
    /// </summary>
    public static int GetRetainStackMax(CardBase card, CardEffect effect)
    {
        int max = effect?.RetainStackMax ?? 0;
        if (card == null) return max;

        if (card.CardId == "jialun_special3" && card.OwnerEnlightenLevel >= 1)
        {
            return 3;
        }
        return max;
    }

    // ==================== 战斗开始 ====================

    /// <summary>
    /// **战斗开始时的启灵效果** ——
    /// 波吕克斯 L1「持灯神使」（置入 1 张「圣心」）、卡斯托尔 L1「囚于地底之鸟」（置入 1 张「黑羽」）。
    /// </summary>
    public static void OnBattleStart(BattleManager bm)
    {
        if (bm == null) return;

        foreach (CharacterPosition pos in bm.CharacterPositions)
        {
            if (pos == null) continue;

            // 重置本场战斗的启灵状态
            pos.ResetBattleEnlightenCounters();

            int level = GetLevel(pos);
            if (level <= 0) continue;

            string characterId = pos.Character.CharacterId;

            // 波吕克斯 L1「持灯神使」：战斗开始时，将 1 张「圣心」置入手中
            if (characterId == "pollux" && level >= 1)
            {
                AddCardToHand(bm, "pollux_derived", pos);
            }

            // 卡斯托尔 L1「囚于地底之鸟」：战斗开始时，将 1 张「黑羽」置入手中
            if (characterId == "castor" && level >= 1)
            {
                AddCardToHand(bm, "castor_black_feather", pos);
            }

            // 希洛 L1「掌政官之女」：置入 1 张「不规则形态」—— 该卡不在数据表里，登记为 pending
            if (characterId == "helot" && level >= 1)
            {
                GD.Print("[Enlighten] 希洛 L1「掌政官之女」：数据表里没有「不规则形态」这张卡，已登记为 pending，本次不置入");
            }
        }
    }

    // ==================== 回合开始 / 回合结束 ====================

    /// <summary>
    /// **回合开始** —— 清掉「本回合」的启灵计数，并兑现温柯尔 L2 的「下回合护盾」。
    /// </summary>
    public static void OnTurnStart(BattleManager bm)
    {
        if (bm == null) return;

        foreach (CharacterPosition pos in bm.CharacterPositions)
        {
            if (pos == null) continue;
            pos.ResetTurnEnlightenCounters();
        }

        Player player = bm.Player;
        if (player == null) return;

        // 温柯尔 L2「遗失故土」：下回合获得等同于防御力 5% 的护盾
        foreach (CharacterPosition pos in bm.CharacterPositions)
        {
            if (pos == null) continue;
            int pendingShield = (int)pos.GetEnlightenCounter(KeyWinkleNextShield);
            if (pendingShield <= 0) continue;

            pos.SetEnlightenCounter(KeyWinkleNextShield, 0);
            player.AddShield(pendingShield);
            GD.Print($"[Enlighten] 温柯尔 L2「遗失故土」：下回合获得 {pendingShield} 点护盾");
            bm.LogBattle($"温柯尔 L2「遗失故土」：获得 {pendingShield} 点护盾", LogType.Shield);
        }
    }

    /// <summary>
    /// **回合结束** —— 图鲁 L3 / 墨菲 L3（+5 狂气）、凯刻斯 L3（回复体质 7.5%）。
    /// </summary>
    public static void OnTurnEnd(BattleManager bm)
    {
        if (bm == null) return;

        foreach (CharacterPosition pos in bm.CharacterPositions)
        {
            if (pos == null || pos.Character == null) continue;

            int level = GetLevel(pos);
            if (level <= 0) continue;

            string characterId = pos.Character.CharacterId;

            // 图鲁 L3「群星归位」：回合结束时图鲁获得 5 点狂气
            if (characterId == "tulu" && level >= 3)
            {
                pos.AddRage(5);
                GD.Print("[Enlighten] 图鲁 L3「群星归位」：回合结束获得 5 点狂气");
                bm.LogBattle("图鲁 L3「群星归位」：回合结束获得 5 点狂气", LogType.System);
            }

            // 墨菲 L3「解放与自由之触」：回合结束时墨菲获得 5 点狂气
            if (characterId == "murphy" && level >= 3)
            {
                pos.AddRage(5);
                GD.Print("[Enlighten] 墨菲 L3「解放与自由之触」：回合结束获得 5 点狂气");
                bm.LogBattle("墨菲 L3「解放与自由之触」：回合结束获得 5 点狂气", LogType.System);
            }

            // 凯刻斯 L3「不被接纳之痛」：回合结束时回复等同于体质 7.5% 的生命
            if (characterId == "caecus" && level >= 3 && bm.Player != null)
            {
                int constitution = pos.Character.BaseConstitution;
                int heal = Mathf.CeilToInt((float)((double)constitution * 0.075));
                if (heal > 0)
                {
                    bm.Player.Heal(heal);
                    GD.Print($"[Enlighten] 凯刻斯 L3「不被接纳之痛」：回合结束回复 {heal} 点生命（体质 {constitution} × 7.5%）");
                    bm.LogBattle($"凯刻斯 L3「不被接纳之痛」：回合结束回复 {heal} 点生命", LogType.Heal);
                }
            }
        }
    }

    // ==================== 出牌：成本修正 ====================

    /// <summary>
    /// **本次出牌的算力消耗降低** —— 波吕克斯 L2（每打出 1 张「圣心」，下次「离垢的审判」-1）、
    /// 卡斯托尔 L2（本回合每打出 1 张「黑羽」，「穿行永夜」-1）。
    ///
    /// ⚠️ 调用方要把结果写进 <c>card.TempCostReduction</c> 并 <c>RecalcCost()</c>。
    /// </summary>
    public static int GetCostReduction(CardBase card, CharacterPosition owner)
    {
        if (card == null || owner == null) return 0;

        int reduction = 0;

        // 波吕克斯 L2「救世光焰」
        if (Has(owner, "pollux", 2) && card.CardId == "pollux_special3")
        {
            int saintCount = (int)owner.GetEnlightenCounter(KeySaintPlayed);
            if (saintCount > 0)
            {
                reduction += saintCount;
                owner.SetEnlightenCounter(KeySaintPlayed, 0);
                GD.Print($"[Enlighten] 波吕克斯 L2「救世光焰」：已打出 {saintCount} 张「圣心」→「离垢的审判」算力消耗降低 {saintCount} 点");
            }
        }

        // 卡斯托尔 L2「不灭不移之志」
        if (Has(owner, "castor", 2) && card.CardId == "castor_special2")
        {
            int featherTurn = (int)owner.GetEnlightenCounter(KeyBlackFeatherTurn);
            if (featherTurn > 0)
            {
                reduction += featherTurn;
                GD.Print($"[Enlighten] 卡斯托尔 L2「不灭不移之志」：本回合已打出 {featherTurn} 张「黑羽」→「穿行永夜」算力消耗降低 {featherTurn} 点");
            }
        }

        return reduction;
    }

    // ==================== 出牌：动态修正 ====================

    /// <summary>
    /// **出牌前算好这张卡的启灵修正**（动态型）。
    /// ⚠️ **每次出牌只算一次**（战斗结算的入口只调一次），否则「每回合只能触发 1 次」那类
    /// 计数器会被重复消耗。
    /// </summary>
    public static EnlightenAdjust GetAdjust(CardBase card, CharacterPosition owner, Player player)
    {
        EnlightenAdjust adjust = new EnlightenAdjust();
        if (card == null || owner == null) return adjust;

        int level = GetLevel(owner);
        if (level <= 0) return adjust;

        string characterId = owner.Character.CharacterId;
        CharacterAttributes attributes = owner.Character.GetAttributes();

        // ---- 波吕克斯 L2「救世光焰」：手中每有 1 张手牌，「打击」与「防御」额外获得 1 点狂气 ----
        if (characterId == "pollux" && level >= 2 && IsBasicCard(card))
        {
            int handCount = player != null ? player.Hand.Count : 0;
            if (handCount > 0)
            {
                adjust.ExtraRage += handCount;
                GD.Print($"[Enlighten] 波吕克斯 L2「救世光焰」：手中 {handCount} 张手牌 → 额外 {handCount} 点狂气");
            }
        }

        // ---- 波吕克斯 L3「神启新约」：下一张指令卡额外生效 1 次 ----
        if (characterId == "pollux" && level >= 3 && card.CardType == CardType.Instruction)
        {
            int pending = (int)owner.GetEnlightenCounter(KeyNextExtraRepeat);
            if (pending > 0)
            {
                adjust.ExtraRepeatCount += pending;
                owner.SetEnlightenCounter(KeyNextExtraRepeat, 0);
                GD.Print($"[Enlighten] 波吕克斯 L3「神启新约」：「{card.Name}」额外生效 {pending} 次");
            }
        }

        // ---- 徐 L2「扇与镰刀」：「打击」和「防御」获得共振3：额外获得 15 点狂气 ----
        if (characterId == "xu" && level >= 2 && IsBasicCard(card))
        {
            adjust.ExtraRage += 15;
            GD.Print("[Enlighten] 徐 L2「扇与镰刀」：「打击」/「防御」额外获得 15 点狂气");
        }

        // ---- 卡斯托尔 L2「不灭不移之志」：手中每有 1 张「黑羽」，「蔽日之羽」获得 5 点狂气 ----
        if (characterId == "castor" && level >= 2 && card.CardId == "castor_special")
        {
            int feathers = 0;
            if (player != null)
            {
                foreach (CardBase held in player.Hand)
                {
                    if (held != null && held.CardId == "castor_black_feather") feathers++;
                }
            }
            if (feathers > 0)
            {
                adjust.ExtraRage += feathers * 5;
                GD.Print($"[Enlighten] 卡斯托尔 L2「不灭不移之志」：手中 {feathers} 张「黑羽」→ 额外 {feathers * 5} 点狂气");
            }
        }

        // ---- 凯刻斯 L1「血脉觉醒」：「破碎沉戟」获得 15 狂气（每回合只能触发 1 次） ----
        if (characterId == "caecus" && level >= 1 && card.CardId == "caecus_special2")
        {
            int used = (int)owner.GetEnlightenCounter(KeyCaecusRageUsed);
            if (used <= 0)
            {
                owner.SetEnlightenCounter(KeyCaecusRageUsed, 1);
                int rage = CardLevelSystem.CalculateFixedValue(card.Level, 15, 1);
                adjust.ExtraRage += rage;
                GD.Print($"[Enlighten] 凯刻斯 L1「血脉觉醒」：「破碎沉戟」额外获得 {rage} 点狂气（本回合首次）");
            }
        }

        // ---- 菲茵特 L1「双生之星」：「基础打击」造成 2 次伤害 ----
        if (characterId == "faint" && level >= 1 && card.CardId == "faint_attack")
        {
            adjust.ExtraHits += 1;
            GD.Print("[Enlighten] 菲茵特 L1「双生之星」：「基础打击」造成 2 次伤害");
        }

        // ---- 墨菲 L1「隐忍的叛逆」：每有 2 条触腕额外造成 1 次伤害 ----
        if (characterId == "murphy" && level >= 1 && card.CardId == "murphy_special")
        {
            int touchArm = owner.GetStack(CardStackIds.TouchArm);
            int extraHits = touchArm / 2;
            if (extraHits > 0)
            {
                adjust.ExtraHits += extraHits;
                GD.Print($"[Enlighten] 墨菲 L1「隐忍的叛逆」：{touchArm} 条触腕 → 额外 {extraHits} 次伤害");
            }
        }

        // ---- 珊 L1「如歌的雕琢」：「封闭创作」额外获得防御力 10% 的护盾 ----
        if (characterId == "sanga" && level >= 1 && card.CardId == "sanga_special2")
        {
            int extra = ExtraShieldByPercent(card, attributes.Defense, 0.10f);
            if (extra > 0)
            {
                adjust.ExtraShield += extra;
                GD.Print($"[Enlighten] 珊 L1「如歌的雕琢」：「封闭创作」额外获得 {extra} 点护盾");
            }
        }

        // ---- 珊 L2「匍匐于美」：「美的怜悯」每有 1 条触腕，额外获得防御力 3% 的护盾 ----
        if (characterId == "sanga" && level >= 2 && card.CardId == "sanga_special")
        {
            int touchArm = owner.GetStack(CardStackIds.TouchArm);
            if (touchArm > 0)
            {
                int extra = ExtraShieldByPercent(card, attributes.Defense, 0.03f * touchArm);
                if (extra > 0)
                {
                    adjust.ExtraShield += extra;
                    GD.Print($"[Enlighten] 珊 L2「匍匐于美」：{touchArm} 条触腕 → 额外 {extra} 点护盾");
                }
            }
        }

        // ---- 宁菲亚 L1「海之躯体」：「丧钟遥鸣」获得防御力 22.5% 的护盾 ----
        if (characterId == "nymphaea" && level >= 1 && card.CardId == "nymphaea_special2")
        {
            int extra = ExtraShieldByPercent(card, attributes.Defense, 0.225f);
            if (extra > 0)
            {
                adjust.ExtraShield += extra;
                GD.Print($"[Enlighten] 宁菲亚 L1「海之躯体」：「丧钟遥鸣」额外获得 {extra} 点护盾");
            }
        }

        // ---- 詹金 L1「红色缎带」：「鼠群冲击」的基础伤害累计提高 ----
        if (characterId == "jenkin" && level >= 1 && card.CardId == "jenkin_mouse_shock")
        {
            float percent = owner.GetEnlightenCounter(KeyBrownOutPercent);
            if (percent > 0f)
            {
                int extra = Mathf.CeilToInt((float)((double)attributes.Attack * percent / 100.0));
                if (extra > 0)
                {
                    adjust.ExtraFlatDamage += extra;
                    GD.Print($"[Enlighten] 詹金 L1「红色缎带」：「鼠群冲击」额外 {extra} 点伤害（累计 +{percent:F1}%）");
                }
            }
        }

        // ---- 詹金 L2「金蝴蝶回忆」：「基础防御」抽 2 张牌，非詹金的卡牌则丢弃 ----
        if (characterId == "jenkin" && level >= 2 && card.CardId == "jenkin_defense")
        {
            adjust.DrawCount += 2;
            adjust.DiscardNonOwnerDrawn = true;
            GD.Print("[Enlighten] 詹金 L2「金蝴蝶回忆」：「基础防御」抽 2 张牌，非詹金的卡牌则丢弃");
        }

        // ---- 卡茜亚 L3「模仿犯」：「隔空取物」将 1 张「灵感」洗入抽牌堆 ----
        if (characterId == "casiah" && level >= 3 && card.CardId == "casiah_special")
        {
            adjust.ShuffleInspiration = true;
        }

        // ---- 珈伦 L3「发酵料理书」：「奇妙料理」有 50% 概率触发一个奇妙效果 ----
        if (characterId == "jialun" && level >= 3 && card.CardId == "jialun_derived")
        {
            adjust.RollCookbook = true;
        }

        // ---- 卡斯托尔 L3「遮盖天幕之翼」：每 3 张「黑羽」最终伤害 +10% ----
        if (characterId == "castor" && level >= 3)
        {
            int feathers = (int)owner.GetEnlightenCounter(KeyBlackFeatherPlayed);
            int tiers = feathers / 3;
            if (tiers > 0)
            {
                adjust.DamageMultiplier *= 1f + 0.1f * tiers;
                GD.Print($"[Enlighten] 卡斯托尔 L3「遮盖天幕之翼」：已打出 {feathers} 张「黑羽」→ 最终伤害 ×{adjust.DamageMultiplier:F2}");
            }
        }

        return adjust;
    }

    /// <summary>是不是「打击」/「防御」这类基本卡</summary>
    private static bool IsBasicCard(CardBase card)
    {
        if (card == null) return false;
        return card.CardId.EndsWith("_attack") || card.CardId.EndsWith("_defense");
    }

    /// <summary>
    /// **按防御力百分比算的额外护盾**（珊 L1/L2、宁菲亚 L1）。
    /// 系数随卡牌等级成长（wiki：「效果随卡的等级提升，满级时为 X%」）→ 乘等级系数。
    /// </summary>
    private static int ExtraShieldByPercent(CardBase card, int defense, float percent)
    {
        if (defense <= 0 || percent <= 0f) return 0;
        double raw = (double)defense * percent * CardLevelSystem.CalculateCoefficient(card.Level);
        return Mathf.CeilToInt((float)raw);
    }

    // ==================== 出牌后 ====================

    /// <summary>
    /// **出牌后结算启灵** —— 需要「这次出了什么牌 / 造成了多少伤害」才能算的那几条。
    /// </summary>
    public static void AfterCardPlayed(BattleManager bm, CardBase card, CharacterPosition owner, int lastDamageTotal)
    {
        if (bm == null || card == null || owner == null) return;

        int level = GetLevel(owner);
        if (level <= 0) return;

        string characterId = owner.Character.CharacterId;
        CharacterAttributes attributes = owner.Character.GetAttributes();

        // ---- 波吕克斯 L2 / L3 ----
        if (characterId == "pollux")
        {
            if (card.CardId == "pollux_derived")
            {
                if (level >= 2)
                {
                    owner.AddEnlightenCounter(KeySaintPlayed, 1);
                }
                if (level >= 3 && card.ConsumeOnPlayCount > 0 && card.UsedCount >= card.ConsumeOnPlayCount)
                {
                    owner.SetEnlightenCounter(KeyNextExtraRepeat, 1);
                    GD.Print("[Enlighten] 波吕克斯 L3「神启新约」：「圣心」第 3 次打出消耗 → 下一张指令卡额外生效 1 次");
                    bm.LogBattle("波吕克斯 L3「神启新约」：下一张指令卡额外生效 1 次", LogType.System);
                }
            }
        }

        // ---- 詹金 L1 / L2 ----
        if (characterId == "jenkin")
        {
            if (level >= 1 && card.CardId == "jenkin_special2")
            {
                owner.AddEnlightenCounter(KeyBrownOutCount, 1);
                // 「效果随「布朗出动！」的等级提升，满级时为 5%」→ 2.5% × 等级系数
                float percent = 2.5f * CardLevelSystem.CalculateCoefficient(card.Level);
                float total = owner.GetEnlightenCounter(KeyBrownOutPercent) + percent;
                owner.SetEnlightenCounter(KeyBrownOutPercent, total);
                GD.Print($"[Enlighten] 詹金 L1「红色缎带」：「布朗出动！」累计 → 「鼠群冲击」伤害 +{total:F1}%");
            }

            if (level >= 2 && card.CardId == "jenkin_defense")
            {
                DrawAndDiscardNonOwner(bm, owner, 2);
            }
        }

        // ---- 徐 L1「情冤」：「入骨相思」胚胎融合 +15（每 1% 伤害强效再 +0.2） ----
        if (characterId == "xu" && level >= 1 && card.CardId == "xu_special")
        {
            float damageBonus = owner.Character.BaseDamageBonus;
            int bonus = Mathf.CeilToInt((float)((double)damageBonus * 0.2));
            int total = 15 + bonus;
            owner.AddStack(CardStackIds.EmbryoFusion, total);
            GD.Print($"[Enlighten] 徐 L1「情冤」：「入骨相思」获得 {total} 层胚胎融合（15 + 伤害强效 {damageBonus}% × 0.2 = {bonus}）");
            bm.LogBattle($"徐 L1「情冤」：「入骨相思」获得 {total} 层胚胎融合", LogType.System);
        }

        // ---- 菲茵特 L1 / L2 ----
        if (characterId == "faint")
        {
            if (level >= 1 && card.CardId == "faint_attack" && lastDamageTotal > 0)
            {
                int counter = Mathf.CeilToInt((float)((double)lastDamageTotal * 0.5));
                if (counter > 0)
                {
                    owner.AddCounter(counter, true);
                    GD.Print($"[Enlighten] 菲茵特 L1「双生之星」：本次伤害 {lastDamageTotal} → 获得 {counter} 层临时反击");
                    bm.LogBattle($"菲茵特 L1「双生之星」：获得 {counter} 层临时反击", LogType.System);
                }
            }

            if (level >= 2 && card.CardId == "faint_defense")
            {
                // 护盾等量的反击 —— 在 AfterShieldGained 里加（那里才知道护盾是多少）
            }
        }

        // ---- 卡斯托尔 L2 / L3 ----
        if (characterId == "castor")
        {
            if (card.CardId == "castor_black_feather")
            {
                owner.AddEnlightenCounter(KeyBlackFeatherPlayed, 1);
                owner.AddEnlightenCounter(KeyBlackFeatherTurn, 1);

                if (level >= 3)
                {
                    int feathers = (int)owner.GetEnlightenCounter(KeyBlackFeatherPlayed);
                    if (feathers % 3 == 0 && bm.Player != null)
                    {
                        bm.Player.CurrentEnergy += 1;
                        GD.Print($"[Enlighten] 卡斯托尔 L3「遮盖天幕之翼」：本场战斗第 {feathers} 张「黑羽」→ 获得 1 点算力");
                        bm.LogBattle("卡斯托尔 L3「遮盖天幕之翼」：获得 1 点算力", LogType.Energy);
                    }
                }
            }
        }

        // ---- 卡茜亚 L3「模仿犯」：「隔空取物」将 1 张「灵感」洗入抽牌堆 ----
        if (characterId == "casiah" && level >= 3 && card.CardId == "casiah_special")
        {
            InsertDerivedCard(bm, owner, "pontos_inspiration", 1);
            GD.Print("[Enlighten] 卡茜亚 L3「模仿犯」：「隔空取物」将 1 张「灵感」洗入抽牌堆");
            bm.LogBattle("卡茜亚 L3「模仿犯」：将 1 张「灵感」洗入抽牌堆", LogType.System);
        }

        // ---- 珈伦 L3「发酵料理书」 ----
        if (characterId == "jialun" && level >= 3 && card.CardId == "jialun_derived")
        {
            RollCookbook(bm, owner);
        }
    }

    /// <summary>
    /// **护盾拿到之后** —— 菲茵特 L2（护盾等量的反击）、温柯尔 L2（下回合护盾）。
    /// </summary>
    public static void AfterShieldGained(BattleManager bm, CardBase card, CardEffectContext ctx, int shield, int discarded)
    {
        if (bm == null || card == null || ctx?.RageTarget == null) return;

        CharacterPosition owner = ctx.RageTarget;
        int level = GetLevel(owner);
        if (level <= 0) return;

        string characterId = owner.Character.CharacterId;

        // 菲茵特 L2「枯萎之歌」：「基础防御」获得与护盾等量的反击
        if (characterId == "faint" && level >= 2 && card.CardId == "faint_defense" && shield > 0)
        {
            owner.AddCounter(shield, false);
            GD.Print($"[Enlighten] 菲茵特 L2「枯萎之歌」：「基础防御」获得 {shield} 层反击（与护盾等量）");
            bm.LogBattle($"菲茵特 L2「枯萎之歌」：获得 {shield} 层反击", LogType.System);
        }

        // 温柯尔 L2「遗失故土」：每弃掉 1 张牌，下回合获得防御力 5% 的护盾
        if (characterId == "winkle" && level >= 2 && card.CardId == "winkle_special2" && discarded > 0)
        {
            int defense = owner.Character.BaseDefense;
            int shieldNext = Mathf.CeilToInt((float)((double)defense * 0.05
                * CardLevelSystem.CalculateCoefficient(card.Level) * discarded));
            if (shieldNext > 0)
            {
                owner.SetEnlightenCounter(KeyWinkleNextShield, shieldNext);
                GD.Print($"[Enlighten] 温柯尔 L2「遗失故土」：弃掉 {discarded} 张牌 → 下回合获得 {shieldNext} 点护盾");
                bm.LogBattle($"温柯尔 L2「遗失故土」：下回合获得 {shieldNext} 点护盾", LogType.Shield);
            }
        }
    }

    /// <summary>
    /// **卡茜亚 L1「读心术」** —— 「统统消失！」每洗入 1 张牌，卡茜亚获得 3 点狂气。
    /// （在 <c>CardEffectEngine.ExecuteShuffleHandToDeck</c> 里调用，那里有洗入张数）
    /// </summary>
    public static void OnHandShuffledToDeck(CardEffectContext ctx, int shuffled)
    {
        if (ctx?.RageTarget == null || shuffled <= 0) return;

        CharacterPosition owner = ctx.RageTarget;
        if (!Has(owner, "casiah", 1)) return;

        int rage = shuffled * 3;
        owner.AddRage(rage);
        GD.Print($"[Enlighten] 卡茜亚 L1「读心术」：洗入 {shuffled} 张牌 → 获得 {rage} 点狂气");
        ctx.Log?.Invoke($"卡茜亚 L1「读心术」：洗入 {shuffled} 张牌，获得 {rage} 点狂气", LogType.System);
    }

    // ==================== 狂气爆发 ====================

    /// <summary>
    /// **狂气爆发前的启灵修正**。
    /// </summary>
    public static EnlightenUltimateAdjust GetUltimateAdjust(CharacterPosition owner)
    {
        EnlightenUltimateAdjust adjust = new EnlightenUltimateAdjust();
        if (owner == null || owner.Character == null) return adjust;

        int level = GetLevel(owner);
        if (level <= 0) return adjust;

        string characterId = owner.Character.CharacterId;

        // 珊 L3「艺术狂欢」：「失落的艺术」基础伤害与护盾提高 25%
        if (characterId == "sanga" && level >= 3)
        {
            adjust.DamageMultiplier *= 1.25f;
            adjust.ShieldMultiplier *= 1.25f;
        }

        // 克莱门汀 L1「叩响心智门扉」：「生命重构治疗」基础伤害提高 20%
        if (characterId == "clementine" && level >= 1)
        {
            adjust.DamageMultiplier *= 1.2f;
        }

        // 克莱门汀 L2「灵魂治愈之旅」：额外获得 200% 克莱门汀银钥充能的银钥能量
        if (characterId == "clementine" && level >= 2)
        {
            adjust.SilverKeyEnergyPercent += 200f;
        }

        // 诺缔拉 L3「模糊的梦想」：「整装待发」触发反击倍率 +50%；释放后自身免疫 1 回合
        if (characterId == "nuodila" && level >= 3)
        {
            adjust.CounterTriggerMultiplier *= 1.5f;
            adjust.ImmuneDebuffs = true;
        }

        // 温柯尔 L3「死而后生」：「无形迁移」造成的护盾和反击提高 25%
        if (characterId == "winkle" && level >= 3)
        {
            adjust.ShieldMultiplier *= 1.25f;
            adjust.CounterGainMultiplier *= 1.25f;
        }

        // 卡茜亚 L2「障眼法」：「魔术嘉年华」额外抽 1 张牌
        if (characterId == "casiah" && level >= 2)
        {
            adjust.ExtraDrawCount += 1;
        }

        // 詹金 L3「黑色溶解」：「雾都街童」额外获得 1 张「布朗出动！」
        if (characterId == "jenkin" && level >= 3)
        {
            adjust.ExtraAddCardToHandCount += 1;
        }

        // 宁菲亚 L3「雪浪浮花」：「自我的葬仪」中毒层数提高攻击力 90%（满级 180%）
        if (characterId == "nymphaea" && level >= 3)
        {
            adjust.DebuffPercentBonus += 90f;
        }

        // 庞托斯 L1「向光之饵」：「无休猎宴」基础力量降低效果提高 5%
        if (characterId == "pontos" && level >= 1)
        {
            adjust.StrengthDownPercentBonus += 5f;
        }

        return adjust;
    }

    // ==================== 死亡抵抗（菲茵特 L3） ====================

    /// <summary>
    /// **死亡抵抗触发时** —— 菲茵特 L3「爱之摇篮」：
    /// 对前排敌人造成 100% 反击的固定伤害，本场战斗中每次触发就使固定伤害提高 25%。
    /// </summary>
    public static void OnDeathResistanceTriggered(BattleManager bm, CharacterPosition owner)
    {
        if (bm == null || owner == null) return;

        int level = GetLevel(owner);
        if (level < 3 || owner.Character.CharacterId != "faint") return;

        owner.AddEnlightenCounter(KeyDeathResistanceCount, 1);
        int triggers = (int)owner.GetEnlightenCounter(KeyDeathResistanceCount);

        Player player = bm.Player;
        if (player == null) return;

        float counter = player.GetTeamCounter();
        if (counter <= 0f)
        {
            GD.Print("[Enlighten] 菲茵特 L3「爱之摇篮」：队伍没有反击层数，本次不造成固定伤害");
            return;
        }

        double raw = (double)counter * (1.0 + 0.25 * (triggers - 1));
        int damage = Mathf.CeilToInt((float)raw);
        if (damage <= 0) return;

        Enemy target = GetFrontEnemy(bm);
        if (target == null)
        {
            GD.Print("[Enlighten] 菲茵特 L3「爱之摇篮」：没有存活的前排敌人，本次不造成固定伤害");
            return;
        }

        target.TakeFixedDamage(damage);
        GD.Print($"[Enlighten] 菲茵特 L3「爱之摇篮」：第 {triggers} 次触发死亡抵抗 → 对 {target.EnemyName} 造成 {damage} 点固定伤害");
        bm.LogBattle($"菲茵特 L3「爱之摇篮」：对{target.EnemyName}造成{damage}点固定伤害", LogType.Damage);
    }

    // ==================== 辅助 ====================

    /// <summary>
    /// **银钥能量的接收口** —— 银钥数是战斗场景里的状态，而狂气爆发执行器拿不到场景。
    /// 由 <c>BattleManager</c> 在进场时挂上。
    /// </summary>
    public static Action<int> SilverKeySink { get; set; }

    /// <summary>获得银钥能量（珈伦 L3「发酵料理书」、克莱门汀 L2「灵魂治愈之旅」）</summary>
    public static void AddSilverKeyEnergy(int amount)
    {
        if (amount <= 0) return;

        if (SilverKeySink == null)
        {
            GD.PrintErr($"[Enlighten] 没有银钥能量的接收口，{amount} 点银钥能量被丢弃");
            return;
        }

        SilverKeySink.Invoke(amount);
    }

    /// <summary>取最前面的存活敌人</summary>
    private static Enemy GetFrontEnemy(BattleManager bm)
    {
        Enemy best = null;
        foreach (Enemy enemy in bm.Enemies)
        {
            if (enemy == null || enemy.IsDead) continue;
            if (best == null || enemy.Position < best.Position) best = enemy;
        }
        return best;
    }

    /// <summary>
    /// **把一张衍生卡置入手中**（波吕克斯 L1「圣心」、卡斯托尔 L1「黑羽」）。
    /// </summary>
    public static void AddCardToHand(BattleManager bm, string cardId, CharacterPosition owner)
    {
        if (bm?.Player == null || string.IsNullOrEmpty(cardId)) return;

        if (!CharacterCardLoader.TryGetCharacterCard(cardId, out CardBase template))
        {
            GD.PrintErr($"[Enlighten] 卡 {cardId} 不在 character_cards.json 里，无法置入手中");
            return;
        }

        Player player = bm.Player;
        if (player.Hand.Count >= player.MaxHandSize)
        {
            GD.Print($"[Enlighten] 手牌已满（{player.Hand.Count}/{player.MaxHandSize}），未能置入「{template.Name}」");
            return;
        }

        CardBase instance = template.Clone();
        if (owner?.Character != null)
        {
            instance.OwnerCharacterId = owner.Character.CharacterId;
            instance.OwnerName = owner.Character.Name;
            instance.OwnerEnlightenLevel = owner.Character.EnlightenLevel;
            instance.LinkedAttributes = owner.Character.GetAttributes();
        }

        player.Hand.Add(instance);
        GD.Print($"[Enlighten] 战斗开始：置入「{template.Name}」到手牌");
        bm.LogBattle($"置入「{template.Name}」到手牌", LogType.System);
    }

    /// <summary>
    /// **把一张衍生卡洗进抽牌堆**（卡茜亚 L3「模仿犯」把 1 张「灵感」洗入抽牌堆）。
    /// </summary>
    public static void InsertDerivedCard(BattleManager bm, CharacterPosition owner, string cardId, int count)
    {
        if (bm?.Player == null) return;

        int inserted = bm.Player.InsertCardsToDeckTop(cardId, count, -1, false, 0, owner);
        if (inserted > 0)
        {
            GD.Print($"[Enlighten] 将 {inserted} 张「{cardId}」洗入抽牌堆");
        }
    }

    /// <summary>
    /// **抽牌并丢弃不是本角色的卡**（詹金 L2「金蝴蝶回忆」）。
    /// </summary>
    private static void DrawAndDiscardNonOwner(BattleManager bm, CharacterPosition owner, int count)
    {
        Player player = bm.Player;
        if (player == null || count <= 0) return;

        List<CardBase> drawn = player.DrawCardsTracked(count);
        if (drawn.Count == 0) return;

        int discarded = 0;
        foreach (CardBase card in drawn)
        {
            if (card == null) continue;
            if (card.OwnerCharacterId == owner.Character.CharacterId) continue;

            player.Hand.Remove(card);
            player.DiscardPile.Add(card);
            discarded++;
        }

        GD.Print($"[Enlighten] 詹金 L2「金蝴蝶回忆」：抽 {drawn.Count} 张，丢弃 {discarded} 张非詹金的卡牌");
        bm.LogBattle($"詹金 L2「金蝴蝶回忆」：抽 {drawn.Count} 张牌，丢弃 {discarded} 张非詹金的卡牌", LogType.System);
    }

    /// <summary>
    /// **珈伦 L3「发酵料理书」** —— 「奇妙料理」有 50% 概率随机触发一个奇妙效果。
    /// </summary>
    private static void RollCookbook(BattleManager bm, CharacterPosition owner)
    {
        RandomNumberGenerator rng = new RandomNumberGenerator();
        rng.Randomize();

        if (rng.Randf() >= 0.5f)
        {
            GD.Print("[Enlighten] 珈伦 L3「发酵料理书」：本次没有触发奇妙效果");
            return;
        }

        // 6 种奇妙效果等概率
        int pick = rng.RandiRange(0, 5);
        Player player = bm.Player;

        switch (pick)
        {
            case 0:
                owner.AddRage(10);
                GD.Print("[Enlighten] 珈伦 L3「发酵料理书」：自身获得 10 点狂气");
                bm.LogBattle("珈伦 L3「发酵料理书」：自身获得 10 点狂气", LogType.System);
                break;
            case 1:
                foreach (CharacterPosition pos in bm.CharacterPositions)
                {
                    if (pos == null || pos == owner) continue;
                    pos.AddRage(5);
                }
                GD.Print("[Enlighten] 珈伦 L3「发酵料理书」：其他友方获得 5 点狂气");
                bm.LogBattle("珈伦 L3「发酵料理书」：其他友方获得 5 点狂气", LogType.System);
                break;
            case 2:
                ApplyDebuffToAll(bm, "vulnerable", 50, 1);
                GD.Print("[Enlighten] 珈伦 L3「发酵料理书」：易伤所有敌人 1 回合");
                bm.LogBattle("珈伦 L3「发酵料理书」：易伤所有敌人 1 回合", LogType.System);
                break;
            case 3:
                ApplyDebuffToAll(bm, "weak", 1, 1);
                GD.Print("[Enlighten] 珈伦 L3「发酵料理书」：虚弱所有敌人 1 回合");
                bm.LogBattle("珈伦 L3「发酵料理书」：虚弱所有敌人 1 回合", LogType.System);
                break;
            case 4:
                player?.DrawCards(1);
                GD.Print("[Enlighten] 珈伦 L3「发酵料理书」：抽 1 张牌");
                bm.LogBattle("珈伦 L3「发酵料理书」：抽 1 张牌", LogType.System);
                break;
            default:
                {
                    // 「获得 200 点银钥能量」
                    int silverKey = 200;
                    AddSilverKeyEnergy(silverKey);
                    GD.Print($"[Enlighten] 珈伦 L3「发酵料理书」：获得 {silverKey} 点银钥能量");
                    bm.LogBattle($"珈伦 L3「发酵料理书」：获得 {silverKey} 点银钥能量", LogType.System);
                    break;
                }
        }
    }

    /// <summary>给所有存活敌人挂一个减益</summary>
    private static void ApplyDebuffToAll(BattleManager bm, string debuffId, int value, int duration)
    {
        if (bm == null) return;

        StatusEffect debuff = EffectRegistry.CreateDebuff(debuffId);
        if (debuff == null)
        {
            GD.PrintErr($"[Enlighten] 未知减益 id：{debuffId}");
            return;
        }

        if (debuff is WeakDebuff weak)
        {
            weak.AttackReduction = value;
            weak.Duration = duration;
        }
        else if (debuff is VulnerableDebuff vulnerable)
        {
            vulnerable.DamageIncrease = value;
            vulnerable.Duration = duration;
        }
        else
        {
            debuff.Duration = duration;
        }

        debuff.Initialize();

        foreach (Enemy enemy in bm.Enemies)
        {
            if (enemy == null || enemy.IsDead) continue;
            enemy.AddStatusEffect(debuff);
        }
    }
}
