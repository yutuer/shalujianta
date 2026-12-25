using Godot;
using System.Collections.Generic;
using System.Linq;
using FishEatFish.Battle.Card;
using FishEatFish.Battle.Core;
using FishEatFish.Battle.Effects.Buffs;
using FishEatFish.Battle.Enlighten;
using FishEatFish.Scenes;

namespace FishEatFish.Battle.CharacterSystem;

/// <summary>
/// 狂气爆发效果执行器
/// 负责按 ultimates.json 的字段结算：伤害 / 治疗 / 护盾 / 抽牌 / 能量 / 附加减益
/// 并输出中文执行摘要，便于日志与测试断言
/// </summary>
public static class UltimateExecutor
{
    /// <summary>
    /// 执行狂气爆发的所有字段效果
    /// </summary>
    /// <param name="skill">狂气爆发数据</param>
    /// <param name="player">玩家（可为空，空时跳过治疗/护盾/抽牌/能量）</param>
    /// <param name="enemies">敌人数组（可为空，空时跳过伤害与减益）</param>
    /// <param name="owner">释放者（置入手中的衍生卡靠它归属，可为空）</param>
    /// <returns>中文执行摘要，例如「全体敌人受20伤害，抽3张」</returns>
    public static string Execute(UltimateSkill skill, Player player, Enemy[] enemies, CharacterPosition owner = null)
    {
        if (skill == null)
        {
            GD.PrintErr("[UltimateExecutor] Execute called: 狂气爆发数据为空，无法结算");
            return "狂气爆发数据缺失";
        }

        GD.Print($"[UltimateExecutor] Execute called: {skill.SkillId}（{skill.Name}）");

        var summary = new List<string>();

        // ⚠️ **启灵（命座）对狂气爆发的修正**（珊 L3 / 克莱门汀 L1+L2 / 诺缔拉 L3 /
        //   温柯尔 L3 / 卡茜亚 L2 / 詹金 L3 / 宁菲亚 L3 / 庞托斯 L1）
        EnlightenUltimateAdjust adjust = EnlightenSystem.GetUltimateAdjust(owner);

        List<Enemy> aliveEnemies = GetAliveEnemies(enemies);
        List<Enemy> targets = ResolveTargets(skill, aliveEnemies);

        ApplyDamage(skill, targets, summary, adjust);
        ApplyDebuff(skill, targets, summary, adjust);
        ApplyTriggerPoison(skill, targets, summary);
        ApplyStrengthDown(skill, targets, summary, adjust);
        ApplyHeal(skill, player, summary);
        ApplyShield(skill, player, owner, summary, adjust);
        ApplyShieldBonus(skill, player, summary);
        ApplyCounter(skill, owner, summary, adjust);
        ApplyCounterTrigger(skill, player, enemies, summary, adjust);
        ApplyDrawCards(skill, player, summary, adjust);
        ApplyEnergy(skill, player, summary);
        ApplyRemoveSlowFromHand(skill, player, summary);
        ApplyAddCardToHand(skill, player, owner, summary, adjust);
        ApplySilverKeyEnergy(skill, owner, summary, adjust);
        ApplyImmunity(player, summary, adjust);
        ApplyDeathResistance(skill, player, owner, summary);
        ApplyDisperseSelfVulnerable(skill, player, summary);
        ApplyDisperseSelfDebuff(skill, player, summary);
        ApplyStack(skill, owner, summary);
        ApplyShuffleIntoDeck(skill, player, owner, summary);
        ApplyEnemyDamageReduction(skill, targets, summary);

        string result = summary.Count > 0 ? string.Join("，", summary) : "无实际效果";
        GD.Print($"[UltimateExecutor] Execute completed: {skill.Name} -> {result}");
        return result;
    }

    /// <summary>
    /// **移除所有手牌的「迟缓」状态**（珈伦「客官请慢用！」）。
    ///
    /// 照参考游戏《终末前夜 Morimens》：「移除所有手牌的 ⏱迟缓状态。」
    /// 「迟缓」是**卡牌身上的状态**（使这张卡的算力消耗提高），
    /// 不是敌人身上的减益 —— 所以这里改的是手牌，不是 <c>player.StatusEffects</c>。
    /// </summary>
    private static void ApplyRemoveSlowFromHand(UltimateSkill skill, Player player, List<string> summary)
    {
        if (!skill.RemoveSlowFromHand || player == null) return;

        int removed = 0;
        foreach (Card.Card card in player.Hand)
        {
            if (card == null || card.SlowStacks <= 0) continue;
            card.SlowStacks = 0;
            card.RecalcCost();
            removed++;
        }

        GD.Print($"[UltimateExecutor] 【{skill.Name}】移除手牌迟缓状态 {removed} 张");
        summary.Add(removed > 0 ? $"移除{removed}张手牌的迟缓状态" : "手牌没有迟缓状态");
    }

    /// <summary>
    /// **把衍生卡置入手中**（珈伦「客官请慢用！」→ 1 张「奇妙料理」）。
    ///
    /// 衍生卡不在卡组映射里（卡组只有打击 / 防御 / 专属卡），
    /// 所以这里从 <c>character_cards.json</c> 取模板 → 克隆一份独立实例 →
    /// 挂上释放者的属性与归属 → 放进手牌。
    ///
    /// ⚠️ **手牌满了就不放**（2026-10-27 主人要求）——
    ///   以前是**无条件塞进 <c>player.Hand</c>**，于是卡排在第 11 位：
    ///   界面不显示（手牌区只有 10 个位）、玩家也用不了，卡就凭空消失了。
    ///   现在满了就**不放**，并在执行摘要里写明「手牌已满」，
    ///   由 <c>BattleManager</c> 把摘要显示到战斗日志里给玩家看。
    /// </summary>
    private static void ApplyAddCardToHand(UltimateSkill skill, Player player, CharacterPosition owner, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        if (string.IsNullOrEmpty(skill.AddCardToHandId) || skill.AddCardToHandCount <= 0 || player == null) return;

        // ⚠️ 启灵：詹金 L3「黑色溶解」——「雾都街童」额外获得 1 张「布朗出动！」
        int totalCount = skill.AddCardToHandCount;
        if (adjust != null && adjust.ExtraAddCardToHandCount > 0)
        {
            totalCount += adjust.ExtraAddCardToHandCount;
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：置入手牌 {skill.AddCardToHandCount} + {adjust.ExtraAddCardToHandCount} → {totalCount} 张");
        }

        if (!CharacterCardLoader.TryGetCharacterCard(skill.AddCardToHandId, out Card.Card template))
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】衍生卡 {skill.AddCardToHandId} 不在 character_cards.json 里，无法置入手中");
            return;
        }

        string ownerCharacterId = !string.IsNullOrEmpty(skill.AddCardOwnerCharacterId)
            ? skill.AddCardOwnerCharacterId
            : (owner?.Character?.CharacterId ?? "");

        int added = 0;
        for (int i = 0; i < totalCount; i++)
        {
            // ⚠️ 手牌上限 —— 与 Player.DrawCards 的规则一致（满了就抽不到）
            if (player.Hand.Count >= player.MaxHandSize)
            {
                GD.Print($"[UltimateExecutor] 【{skill.Name}】手牌已满（{player.Hand.Count}/{player.MaxHandSize}），未能置入「{template.Name}」");
                summary.Add($"手牌已满（{player.Hand.Count}/{player.MaxHandSize}），未能获得「{template.Name}」");
                // ⚠️ 明确标记 —— UI 要靠它把战斗日志弹出来（摘要默认是折叠的，玩家看不到）
                skill.LastAddCardToHandFailed = true;
                return;
            }

            Card.Card card = template.Clone();
            card.OwnerCharacterId = ownerCharacterId;

            // ⚠️ **命座等级**（D75 启灵）—— 静态型倍率靠它算（卡面与战斗同源）
            if (owner?.Character != null)
            {
                card.OwnerEnlightenLevel = owner.Character.EnlightenLevel;
                card.OwnerName = owner.Character.Name;
            }

            // ⚠️ **覆盖算力消耗 + 附加「消耗」词缀**（D73：詹金「雾都街童」
            //   「将 3 张附加{{词条|消耗}}、算力消耗为 0 的「布朗出动！」置入手牌。」）
            if (skill.AddCardCost >= 0)
            {
                card.Cost = skill.AddCardCost;
                card.BaseCost = skill.AddCardCost;
            }
            if (skill.AddCardConsume)
            {
                if (!card.Affixes.Contains(Card.CardAffix.Consume))
                {
                    card.Affixes.Add(Card.CardAffix.Consume);
                }
                bool hasConsumeEffect = false;
                foreach (Card.CardEffect e in card.Effects)
                {
                    if (e.Type == Card.CardEffectType.Consume)
                    {
                        hasConsumeEffect = true;
                        break;
                    }
                }
                if (!hasConsumeEffect)
                {
                    card.Effects.Add(new Card.CardEffect { Type = Card.CardEffectType.Consume });
                }
            }

            // 挂上释放者的属性 —— 卡面与战斗结算都按这个角色的属性算
            if (owner?.Character != null)
            {
                card.LinkedAttributes = owner.Character.GetAttributes();
            }

            player.Hand.Add(card);
            added++;
        }

        if (added > 0)
        {
            GD.Print($"[UltimateExecutor] 【{skill.Name}】将 {added} 张「{template.Name}」置入手中（归属 {ownerCharacterId}）");
            summary.Add($"将{added}张「{template.Name}」置入手中");
        }
    }

    /// <summary>
    /// 取出所有存活敌人
    /// </summary>
    private static List<Enemy> GetAliveEnemies(Enemy[] enemies)
    {
        var alive = new List<Enemy>();
        if (enemies == null)
        {
            return alive;
        }

        foreach (Enemy enemy in enemies)
        {
            if (enemy == null)
            {
                continue;
            }

            if (enemy.IsDead)
            {
                continue;
            }

            alive.Add(enemy);
        }

        return alive;
    }

    /// <summary>
    /// 按 IsAreaAttack / Target 解析受击目标
    /// front=Position 最小者，rear=Position 最大者，random=随机存活敌人，其它=第一个存活敌人
    /// </summary>
    private static List<Enemy> ResolveTargets(UltimateSkill skill, List<Enemy> aliveEnemies)
    {
        var targets = new List<Enemy>();
        if (aliveEnemies.Count == 0)
        {
            return targets;
        }

        if (skill.IsAreaAttack)
        {
            targets.AddRange(aliveEnemies);
            return targets;
        }

        Enemy selected = null;
        switch (skill.Target?.ToLower())
        {
            case "front":
                selected = aliveEnemies[0];
                foreach (Enemy enemy in aliveEnemies)
                {
                    if (enemy.Position < selected.Position)
                    {
                        selected = enemy;
                    }
                }
                break;

            case "rear":
                selected = aliveEnemies[0];
                foreach (Enemy enemy in aliveEnemies)
                {
                    if (enemy.Position > selected.Position)
                    {
                        selected = enemy;
                    }
                }
                break;

            case "random":
                var random = new RandomNumberGenerator();
                random.Randomize();
                selected = aliveEnemies[random.RandiRange(0, aliveEnemies.Count - 1)];
                break;

            // D74：生命最高 / 生命最低（宁菲亚「夜潮汹涌」/ 庞托斯「无休猎宴」）
            case "highesthp":
                {
                    Enemy best = aliveEnemies[0];
                    foreach (Enemy enemy in aliveEnemies)
                    {
                        if (enemy.CurrentHealth > best.CurrentHealth) best = enemy;
                    }
                    selected = best;
                }
                break;

            case "lowesthp":
                {
                    Enemy worst = aliveEnemies[0];
                    foreach (Enemy enemy in aliveEnemies)
                    {
                        if (enemy.CurrentHealth < worst.CurrentHealth) worst = enemy;
                    }
                    selected = worst;
                }
                break;

            default:
                selected = aliveEnemies[0];
                break;
        }

        if (selected != null)
        {
            targets.Add(selected);
        }

        return targets;
    }

    /// <summary>
    /// 伤害结算
    /// </summary>
    private static void ApplyDamage(UltimateSkill skill, List<Enemy> targets, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        int damage = skill.CalculatedDamage;

        // ⚠️ 启灵：珊 L3「艺术狂欢」+25% / 克莱门汀 L1「叩响心智门扉」+20%
        if (adjust != null && adjust.DamageMultiplier != 1f)
        {
            damage = Mathf.CeilToInt(damage * adjust.DamageMultiplier);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：伤害 ×{adjust.DamageMultiplier:F2} → {damage}");
        }

        if (damage <= 0 || targets.Count == 0)
        {
            return;
        }

        foreach (Enemy enemy in targets)
        {
            int healthBefore = enemy.CurrentHealth;
            enemy.TakeDamage(damage);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】对 {enemy.EnemyName} 造成 {damage} 点伤害（生命 {healthBefore} → {enemy.CurrentHealth}）");
        }

        if (skill.IsAreaAttack)
        {
            summary.Add($"全体敌人受{damage}伤害");
        }
        else
        {
            summary.Add($"{targets[0].EnemyName}受{damage}伤害");
        }
    }

    /// <summary>
    /// 附加减益（poison / weak / slow / silence）
    /// </summary>
    private static void ApplyDebuff(UltimateSkill skill, List<Enemy> targets, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        string debuffName = skill.ApplyDebuffName?.ToLower();
        if (string.IsNullOrEmpty(debuffName) || targets.Count == 0)
        {
            return;
        }

        int buffValue = skill.CalculatedDebuffValue;

        // ⚠️ 启灵：宁菲亚 L3「雪浪浮花」——「自我的葬仪」的中毒层数再提高攻击力 90%（满级 180%）
        if (adjust != null && adjust.DebuffPercentBonus > 0f
            && skill.DebuffValuePercent > 0 && skill.LinkedAttributes != null)
        {
            float percent = skill.DebuffValuePercent + adjust.DebuffPercentBonus;
            buffValue = CardLevelSystem.CalculateAttributeLinkedValue(
                skill.Level, skill.LinkedAttributes.Attack, percent / 100f);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：中毒层数百分比 {skill.DebuffValuePercent}% + {adjust.DebuffPercentBonus}% → {buffValue}");
        }

        int buffDuration = skill.BuffDuration;

        foreach (Enemy enemy in targets)
        {
            StatusEffect debuff = CreateDebuff(debuffName, buffValue, buffDuration);
            if (debuff == null)
            {
                GD.PrintErr($"[UltimateExecutor] 未知的减益类型：{debuffName}，已跳过附加");
                continue;
            }

            enemy.AddStatusEffect(debuff);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】为 {enemy.EnemyName} 附加减益 {debuff.EffectName}（数值 {buffValue}，持续 {buffDuration} 回合）");
        }

        summary.Add($"附加{debuffName}（数值{buffValue}，持续{buffDuration}回合）");
    }

    /// <summary>
    /// **触发目标身上的中毒**（D74：宁菲亚「自我的葬仪」）。
    ///
    /// wiki 原文（6 级）：「对所有敌人施加 [攻击力*90%] 层中毒并**触发 120% 其中毒效果**。」
    /// → 对每个目标造成「其身上中毒层数 × 百分比」的**纯粹伤害**（与卡牌的 triggerPoison 同一条通道）。
    /// ⚠️ 百分比**不乘等级系数**（wiki 效果1~6 都是 120%）。
    /// ⚠️ **不消耗毒层**（与卡牌那条一致）。
    /// </summary>
    private static void ApplyTriggerPoison(UltimateSkill skill, List<Enemy> targets, List<string> summary)
    {
        if (skill.TriggerPoisonPercent <= 0 || targets.Count == 0) return;

        int total = 0;
        foreach (Enemy enemy in targets)
        {
            int stacks = enemy.GetPoisonStacks();
            if (stacks <= 0)
            {
                GD.Print($"[UltimateExecutor] 【{skill.Name}】{enemy.EnemyName} 身上没有中毒层数，未触发中毒");
                continue;
            }

            // ⚠️ 先转 double 再算，避免 float 精度少一格（踩坑 §107 / §114）
            double raw = (double)stacks * skill.TriggerPoisonPercent / 100.0;
            int damage = Mathf.CeilToInt((float)raw);
            if (damage <= 0) continue;

            // ⚠️ 纯粹伤害（与中毒回合末那条同一通道）：不走防御、不吃易伤/破甲
            enemy.TakePureDamage(damage);
            total += damage;
            GD.Print($"[UltimateExecutor] 【{skill.Name}】触发 {enemy.EnemyName} 的 {stacks} 层中毒，造成 {damage} 点纯粹伤害");
        }

        if (total > 0)
        {
            summary.Add($"触发中毒造成{total}点纯粹伤害");
        }
    }

    /// <summary>
    /// **降低所有敌人的力量**（wiki 旧称「衰竭」，D72）。
    ///
    /// 灰机 wiki：「【吞噬】：临时降低所有敌人 [防御力×N%] 点衰竭。」
    /// ⚠️ 词条「衰竭」的 displayname 是「**力量**」，力量是百分比型 →
    ///    降低 N 点力量 = 敌人造成的伤害 −N%。
    ///
    /// ⚠️ 这是**第二个减益槽**（第一个是 <see cref="ApplyDebuff"/> 给的中毒）——
    ///    狂气爆发以前只有「一个减益槽」，所以这类效果只能挂 pendingMechanics；
    ///    本轮加了这个槽位，「降低力量」就能真跑了。
    /// </summary>
    private static void ApplyStrengthDown(UltimateSkill skill, List<Enemy> targets, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        if (skill.StrengthDownPercent <= 0 || targets.Count == 0) return;

        int value = skill.CalculatedStrengthDown;

        // ⚠️ 启灵：庞托斯 L1「向光之饵」——「无休猎宴」基础力量降低效果提高 5%
        if (adjust != null && adjust.StrengthDownPercentBonus > 0f && skill.LinkedAttributes != null)
        {
            float percent = skill.StrengthDownPercent + adjust.StrengthDownPercentBonus;
            value = CardLevelSystem.CalculateAttributeLinkedValue(
                skill.Level, skill.LinkedAttributes.Defense, percent / 100f);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：力量降低 {skill.StrengthDownPercent}% + {adjust.StrengthDownPercentBonus}% → {value}");
        }

        if (value <= 0) return;

        int duration = skill.StrengthDownDuration > 0 ? skill.StrengthDownDuration : skill.BuffDuration;

        foreach (Enemy enemy in targets)
        {
            StatusEffect debuff = new StrengthDownDebuff
            {
                DamageReductionPercent = value,
                Duration = duration
            };
            debuff.Initialize();
            enemy.AddStatusEffect(debuff);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】为 {enemy.EnemyName} 附加力量降低（伤害 -{value}%，持续 {duration} 回合）");
        }

        summary.Add($"附加力量降低（伤害-{value}%，持续{duration}回合）");
    }

    /// <summary>
    /// **获得银钥能量**（启灵：克莱门汀 L2「灵魂治愈之旅」——
    /// 「生命重构治疗」额外获得 200% 克莱门汀银钥充能的银钥能量）。
    ///
    /// ⚠️ 银钥数是**战斗场景**里的状态，狂气爆发执行器拿不到场景 →
    ///    走 <see cref="EnlightenSystem.AddSilverKeyEnergy"/> 的全局接收口。
    /// </summary>
    private static void ApplySilverKeyEnergy(UltimateSkill skill, CharacterPosition owner, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        if (adjust == null || adjust.SilverKeyEnergyPercent <= 0f) return;

        if (owner?.Character == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】银钥能量需要归属角色，已跳过");
            return;
        }

        float charge = owner.Character.BaseSilverKeyCharge;
        double raw = (double)charge * adjust.SilverKeyEnergyPercent / 100.0;
        int energy = Mathf.CeilToInt((float)raw);
        if (energy <= 0) return;

        EnlightenSystem.AddSilverKeyEnergy(energy);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：获得 {energy} 点银钥能量（银钥充能 {charge:F1} × {adjust.SilverKeyEnergyPercent:F0}%）");
        summary.Add($"获得{energy}银钥能量");
    }

    /// <summary>
    /// **释放后自身免疫脆弱 / 虚弱 / 易伤 1 回合**（启灵：诺缔拉 L3「模糊的梦想」）。
    /// </summary>
    private static void ApplyImmunity(Player player, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        if (player == null) return;
        if (adjust == null || !adjust.ImmuneDebuffs) return;

        // ⚠️ 状态名按**状态对象**里的 EffectName 比对（Weak / Vulnerable）
        player.SetImmunity(new[] { "Weak", "Vulnerable" }, 1);
        summary.Add("自身免疫虚弱与易伤 1 回合");
    }

    /// <summary>
    /// **把衍生卡洗进抽牌堆**（D73：卡斯托尔「不屈的孤嚎鸟」：「将 3 张「黑羽」洗入抽牌堆。」）。
    /// </summary>
    private static void ApplyShuffleIntoDeck(UltimateSkill skill, Player player, CharacterPosition owner, List<string> summary)
    {
        if (string.IsNullOrEmpty(skill.ShuffleCardId) || skill.ShuffleCount <= 0 || player == null) return;

        int inserted = player.InsertCardsToDeckTop(
            skill.ShuffleCardId, skill.ShuffleCount, skill.ShuffleCost, skill.ShuffleConsume, skill.Level, owner);

        GD.Print($"[UltimateExecutor] 【{skill.Name}】将 {inserted} 张「{skill.ShuffleCardId}」洗入抽牌堆");
        summary.Add($"将{inserted}张衍生卡洗入抽牌堆");
    }

    /// <summary>
    /// **全体敌人伤害降低 N%**（D73：墨菲「虚妄继承者」：「所有敌人本回合伤害降低 50%。」）。
    ///
    /// ⚠️ 复用 <see cref="StrengthDownDebuff"/>（力量降低 = 造成的伤害 −N%）——
    ///    词条「力量」本身就是百分比型，所以「伤害降低 50%」= 力量降低 50 点。
    /// </summary>
    private static void ApplyEnemyDamageReduction(UltimateSkill skill, List<Enemy> targets, List<string> summary)
    {
        if (skill.EnemyDamageReductionPercent <= 0 || targets.Count == 0) return;

        int duration = skill.EnemyDamageReductionDuration > 0 ? skill.EnemyDamageReductionDuration : 1;

        foreach (Enemy enemy in targets)
        {
            StatusEffect debuff = new StrengthDownDebuff
            {
                DamageReductionPercent = skill.EnemyDamageReductionPercent,
                Duration = duration
            };
            debuff.Initialize();
            enemy.AddStatusEffect(debuff);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】{enemy.EnemyName} 伤害降低 {skill.EnemyDamageReductionPercent}%，持续 {duration} 回合");
        }

        summary.Add($"所有敌人伤害降低{skill.EnemyDamageReductionPercent}%（持续{duration}回合）");
    }

    /// <summary>
    /// 按减益名创建减益实例（Duration 与数值都显式赋值，不使用类内默认值）
    /// </summary>
    private static StatusEffect CreateDebuff(string debuffName, int buffValue, int buffDuration)
    {
        switch (debuffName)
        {
            case "poison":
                return new PoisonDebuff
                {
                    DamagePerTurn = buffValue,
                    Duration = buffDuration
                };

            case "weak":
                return new WeakDebuff
                {
                    AttackReduction = buffValue,
                    Duration = buffDuration
                };

            case "slow":
                return new SlowDebuff
                {
                    EnergyReduction = buffValue,
                    Duration = buffDuration
                };

            case "silence":
                return new SilenceDebuff
                {
                    Duration = buffDuration
                };

            // ⚠️ **易伤**（D71，艾尔瓦「无止境的正义」：「易伤所有敌人 1 回合」）
            //
            // 复用已有的 VulnerableDebuff（词条：受到伤害 +N%）。
            // ⚠️ wiki 原文没给数值 → 用减益表里的标准值（50 = 受到伤害 +50%）。
            case "vulnerable":
                return new VulnerableDebuff
                {
                    DamageIncrease = buffValue,
                    Duration = buffDuration
                };

            // ⚠️ **力量降低**（wiki 旧称「衰竭」，D72）
            //
            // 词条「衰竭」的 displayname 是「**力量**」，desc =「降低造成的主动伤害和触腕伤害。」
            // → 力量是百分比型：N 点力量 = 伤害 +N% → 降低 N 点 = 伤害 −N%。
            case "strengthdown":
                return new StrengthDownDebuff
                {
                    DamageReductionPercent = buffValue,
                    Duration = buffDuration
                };

            // ⚠️ **出血**（泰旖丝「丰穰之仪」2026-11-01 新增）
            //
            // 复用**已有的** BleedDebuff（词条：回合结束时受到等量层数的纯粹伤害并移除该状态），
            // 只是把「减益槽」从 poison/weak/slow/silence 扩到 bleed。
            //
            // ⚠️ 出血的「层数即伤害」字段是 StatusEffect.StackCount（不像中毒有独立的 DamagePerTurn），
            // 所以这里直接写 StackCount。
            case "bleed":
                return new BleedDebuff
                {
                    StackCount = buffValue,
                    Duration = buffDuration
                };

            default:
                return null;
        }
    }

    /// <summary>
    /// 治疗结算
    /// </summary>
    private static void ApplyHeal(UltimateSkill skill, Player player, List<string> summary)
    {
        int heal = skill.CalculatedHeal;
        if (heal <= 0)
        {
            return;
        }

        if (player == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】需要玩家才能治疗，已跳过");
            return;
        }

        int healthBefore = player.CurrentHealth;
        player.Heal(heal);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】回复 {heal} 点生命（生命 {healthBefore} → {player.CurrentHealth}）");
        summary.Add($"回复{heal}生命");
    }

    /// <summary>
    /// 护盾结算
    /// </summary>
    private static void ApplyShield(UltimateSkill skill, Player player, CharacterPosition owner, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        int shield = skill.CalculatedShield;
        if (shield <= 0)
        {
            return;
        }

        if (player == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】需要玩家才能获得护盾，已跳过");
            return;
        }

        // ⚠ 「**施加的**护盾提高 50%」→ 狂气爆发给的护盾也是「施加的护盾」，
        // 一样要乘觉醒倍率（卡牌的护盾走 CardEffectEngine.ShieldGainMultiplier，两边口径一致）
        float multiplier = owner != null ? owner.ShieldGainMultiplier : 1f;

        // ⚠️ 启灵：珊 L3「艺术狂欢」+25% / 温柯尔 L3「死而后生」+25%
        if (adjust != null && adjust.ShieldMultiplier != 1f)
        {
            multiplier *= adjust.ShieldMultiplier;
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：护盾 ×{adjust.ShieldMultiplier:F2}");
        }

        int finalShield = Mathf.CeilToInt((float)((double)shield * multiplier));
        if (finalShield <= 0) return;

        int shieldBefore = player.Shield;
        player.AddShield(finalShield);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】获得 {finalShield} 点护盾（护盾 {shieldBefore} → {player.Shield}）");
        summary.Add($"获得{finalShield}护盾");
    }

    /// <summary>
    /// **使当前的护盾提高 N%**（诺缔拉「整装待发」：「使当前的护盾提高 50%」）。
    ///
    /// ⚠️ 是**当前护盾**（含这次新加的）整体提高，不是「新加的那部分提高」。
    /// </summary>
    private static void ApplyShieldBonus(UltimateSkill skill, Player player, List<string> summary)
    {
        if (skill.ShieldBonusPercent <= 0) return;
        if (player == null || player.Shield <= 0) return;

        int before = player.Shield;
        player.Shield = Mathf.CeilToInt(before * (100 + skill.ShieldBonusPercent) / 100f);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】当前护盾提高 {skill.ShieldBonusPercent}%（{before} → {player.Shield}）");
        summary.Add($"当前护盾提高{skill.ShieldBonusPercent}%");
    }

    /// <summary>
    /// **获得反击层数**（诺缔拉「整装待发」/ 菲茵特「星之摇篮」）。
    ///
    /// wiki 原文：「获得 <font color=#b75a64>[攻击力*50%]</font> 层{{词条|反击}}。」
    /// → 层数挂在**释放者身上**（永久层）。
    /// </summary>
    private static void ApplyCounter(UltimateSkill skill, CharacterPosition owner, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        if (skill.CounterGainPercent <= 0) return;

        if (owner == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】获得反击需要归属角色，已跳过");
            return;
        }

        float stacks = skill.CalculatedCounterGain;

        // ⚠️ 启灵：温柯尔 L3「死而后生」——「无形迁移」获得的反击提高 25%
        if (adjust != null && adjust.CounterGainMultiplier != 1f)
        {
            stacks = (float)((double)stacks * adjust.CounterGainMultiplier);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：反击 ×{adjust.CounterGainMultiplier:F2}");
        }

        if (stacks <= 0f) return;

        // ⚠ 用**实际获得**的层数（已含「施加的反击提高 X%」倍率），别用未乘倍率的原始值
        float gained = owner.AddCounter(stacks, false);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】获得 {gained:F1} 层反击");
        summary.Add($"获得{gained:F1}层反击");
    }

    /// <summary>
    /// **对所有敌人触发反击**（诺缔拉「整装待发」：「对所有敌人触发 100% {{词条|反击}}」）。
    ///
    /// → 对每个**活着的敌人**造成「队伍当前总反击 × 百分比」的**纯粹伤害**。
    /// </summary>
    private static void ApplyCounterTrigger(UltimateSkill skill, Player player, Enemy[] enemies, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        if (skill.CounterTriggerPercent <= 0) return;
        if (player == null) return;

        float teamCounter = player.GetTeamCounter();
        if (teamCounter <= 0f)
        {
            GD.Print($"[UltimateExecutor] 【{skill.Name}】队伍当前没有反击层数，未触发反击");
            summary.Add("队伍没有反击层数，未触发反击");
            return;
        }

        // ⚠️ 启灵：诺缔拉 L3「模糊的梦想」——「整装待发」触发反击倍率 +50%
        float triggerMultiplier = 1f;
        if (adjust != null && adjust.CounterTriggerMultiplier != 1f)
        {
            triggerMultiplier = adjust.CounterTriggerMultiplier;
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：触发反击 ×{triggerMultiplier:F2}");
        }

        List<Enemy> alive = GetAliveEnemies(enemies);
        if (alive.Count == 0) return;

        double raw = (double)teamCounter * skill.CounterTriggerPercent / 100.0 * triggerMultiplier;
        int damage = Mathf.CeilToInt((float)raw);
        if (damage <= 0) return;

        GD.Print($"[UltimateExecutor] 【{skill.Name}】对所有敌人触发反击：队伍总反击 {teamCounter:F1} 层 × {skill.CounterTriggerPercent}% → {damage} 点纯粹伤害（{alive.Count} 个目标）");

        foreach (Enemy enemy in alive)
        {
            enemy.TakePureDamage(damage);
        }

        summary.Add($"对所有敌人触发{damage}点反击伤害");
    }

    /// <summary>
    /// 抽牌结算
    /// </summary>
    private static void ApplyDrawCards(UltimateSkill skill, Player player, List<string> summary, EnlightenUltimateAdjust adjust)
    {
        int drawCount = skill.CalculatedDrawCount;

        // ⚠️ 启灵：卡茜亚 L2「障眼法」——「魔术嘉年华」额外抽 1 张牌
        if (adjust != null && adjust.ExtraDrawCount > 0)
        {
            drawCount += adjust.ExtraDrawCount;
            GD.Print($"[UltimateExecutor] 【{skill.Name}】启灵：抽牌 +{adjust.ExtraDrawCount} → {drawCount} 张");
        }

        if (drawCount <= 0)
        {
            return;
        }

        if (player == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】需要玩家才能抽牌，已跳过");
            return;
        }

        int handBefore = player.Hand.Count;
        if (skill.DrawFilter == CardDrawFilter.Strike)
        {
            // D71：希洛「绝境求生」—— 抽 N 张「打击」（不是随机抽，是从牌堆里找打击卡）
            int drawn = player.DrawStrikeCards(drawCount);
            GD.Print($"[UltimateExecutor] 【{skill.Name}】抽 {drawn} 张打击卡");
            summary.Add(drawn > 0 ? $"抽{drawn}张打击卡" : "牌堆里没有打击卡");
            return;
        }

        player.DrawCards(drawCount);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】抽 {drawCount} 张牌（手牌 {handBefore} → {player.Hand.Count}）");
        summary.Add($"抽{drawCount}张");
    }

    /// <summary>
    /// 能量结算
    /// </summary>
    private static void ApplyEnergy(UltimateSkill skill, Player player, List<string> summary)
    {
        if (skill.EnergyGain <= 0)
        {
            return;
        }

        if (player == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】需要玩家才能获得能量，已跳过");
            return;
        }

        int energyBefore = player.CurrentEnergy;
        player.CurrentEnergy += skill.EnergyGain;
        GD.Print($"[UltimateExecutor] 【{skill.Name}】获得 {skill.EnergyGain} 点能量（能量 {energyBefore} → {player.CurrentEnergy}）");
        summary.Add($"获得{skill.EnergyGain}能量");
    }

    /// <summary>
    /// **队伍死亡抵抗加成**（菲茵特「星之摇篮」）。
    ///
    /// wiki 原文（6 级）：
    /// 「获得 [攻击力*120%] 层反击。**若{{词条|死亡抵抗}}不足 300% + x%，则 +150%。** 驱散自身{{词条|脆弱}}。」
    /// 1 级：「…不足 200% + x%，则 +100%。」
    ///
    /// ## x% 是什么
    /// wiki 天赋1「次生襁褓」：「菲茵特每拥有 1% 死亡抵抗属性，就使「星之摇篮」和「无边星彩」
    /// 获得的{{词条|反击}}提高 0.2%，**「星之摇篮」的死亡抵抗上限 +2%**。」
    /// → **x% = 菲茵特自己的死亡抵抗 × 2%**（菲茵特 33.6 → x = 67.2）。
    ///
    /// ## 口径（与主人的话对齐）
    /// 主人 2026-11-07：「她的必杀技就是加死亡抵抗的。死亡抵抗是队伍里面的所有角色的总和值。」
    /// → 这里的「死亡抵抗」是**队伍总和**，不是菲茵特个人值。
    ///
    /// ⚠️ 「若不足上限则 +N」= **门槛**：队伍总和已经 ≥ 上限时**不加**（不是加到上限为止）。
    /// </summary>
    private static void ApplyDeathResistance(UltimateSkill skill, Player player, CharacterPosition owner, List<string> summary)
    {
        if (skill.DeathResistanceGain <= 0) return;

        if (player == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】需要玩家才能结算队伍死亡抵抗，已跳过");
            return;
        }

        DeathResistanceSystem system = GlobalData.DeathResistance;
        if (system == null)
        {
            GD.PrintErr($"[UltimateExecutor] 【{skill.Name}】死亡抵抗系统不可用，已跳过");
            return;
        }

        // 天赋1「次生襁褓」：菲茵特每 1% 死亡抵抗 → 「星之摇篮」的死亡抵抗上限 +2%
        float ownDeathResistance = 0f;
        if (owner?.Character != null)
        {
            ownDeathResistance = owner.Character.BaseDeathResistance;
        }
        float capBonus = ownDeathResistance * 2f;

        float cap = skill.CalculatedDeathResistanceCap + capBonus;
        float teamTotal = system.GetTeamTotal(player.TeamCharacters);
        int gain = skill.CalculatedDeathResistanceGain;

        if (teamTotal >= cap)
        {
            GD.Print($"[UltimateExecutor] 【{skill.Name}】队伍死亡抵抗 {teamTotal:F1}% 已达上限 {cap:F1}%（上限 = 基础 {skill.CalculatedDeathResistanceCap}% + 菲茵特死亡抵抗 {ownDeathResistance:F1}% × 2% = {capBonus:F1}%），本次不加成");
            summary.Add($"队伍死亡抵抗已达上限 {cap:F1}%");
            return;
        }

        system.AddBonus(gain);
        GD.Print($"[UltimateExecutor] 【{skill.Name}】队伍死亡抵抗 +{gain}%（上限 {cap:F1}%，加前 {teamTotal:F1}%，加后 {system.GetTeamTotal(player.TeamCharacters):F1}%）");
        summary.Add($"队伍死亡抵抗 +{gain}%");
    }

    /// <summary>
    /// **驱散自身脆弱**（菲茵特「星之摇篮」）。
    ///
    /// 照 wiki：「驱散自身{{词条|脆弱}}。」
    /// 脆弱词条：「获得的所有护盾降低 25%，回合结束时移除 1 层。」
    /// </summary>
    /// <summary>
    /// **驱散自身减益**（D71，希洛「绝境求生」）。
    ///
    /// wiki 原文（6 级）：「驱散自身{{词条|虚弱}}和非永久{{词条|力量}}降低状态。」
    /// → 数据表字段 <c>disperseSelfDebuffName</c> = 减益 id（weak），
    ///    执行器按状态名（Weak）比对，**不区分大小写**。
    /// ⚠️ 只认减益 id 里的那一种 —— 「非永久力量降低」那部分还没实现（见数据表的 pendingMechanics）。
    /// </summary>
    private static void ApplyDisperseSelfDebuff(UltimateSkill skill, Player player, List<string> summary)
    {
        if (string.IsNullOrEmpty(skill.DisperseSelfDebuffName) || player == null) return;

        string wanted = skill.DisperseSelfDebuffName.Trim();
        int removed = 0;

        foreach (StatusEffect effect in player.StatusEffects.ToArray())
        {
            if (effect == null) continue;
            if (!string.Equals(effect.EffectName, wanted, System.StringComparison.OrdinalIgnoreCase)) continue;
            player.RemoveStatusEffect(effect);
            removed++;
        }

        GD.Print($"[UltimateExecutor] [{skill.Name}] 驱散自身 {wanted} {removed} 层");
        summary.Add(removed > 0 ? $"驱散自身{wanted}状态 {removed} 层" : "自身没有可驱散的状态");
    }

    /// <summary>
    /// **获得层数**（D71，图鲁「星辰正位之刻」：「获得 1 条触腕。」）。
    ///
    /// → 层数加在**释放者身上**（跟卡牌的 <c>stack</c> 效果同一套：<see cref="CharacterPosition.AddStack"/>）。
    /// ⚠️ 本项目的触腕只有「层数」没有「触腕攻击」执行器 → 只影响显示与上限（见图鲁「不朽威仪」）。
    /// </summary>
    private static void ApplyStack(UltimateSkill skill, CharacterPosition owner, List<string> summary)
    {
        if (string.IsNullOrEmpty(skill.StackId) || skill.StackCount <= 0) return;

        if (owner == null)
        {
            GD.PrintErr($"[UltimateExecutor] [{skill.Name}] 获得层数需要归属角色，已跳过");
            return;
        }

        owner.AddStack(skill.StackId, skill.StackCount);
        int current = owner.GetStack(skill.StackId);
        GD.Print($"[UltimateExecutor] [{skill.Name}] 获得 {skill.StackCount} 层 {CardStackIds.DisplayName(skill.StackId)}（当前 {current} 层）");
        summary.Add($"获得{skill.StackCount}层{CardStackIds.DisplayName(skill.StackId)}");
    }

    private static void ApplyDisperseSelfVulnerable(UltimateSkill skill, Player player, List<string> summary)
    {
        if (!skill.DisperseSelfVulnerable || player == null) return;

        int removed = 0;
        foreach (StatusEffect effect in player.StatusEffects.ToArray())
        {
            if (effect == null) continue;
            if (effect.EffectName != "Vulnerable" && effect.EffectName != "脆弱") continue;

            player.RemoveStatusEffect(effect);
            removed++;
        }

        GD.Print($"[UltimateExecutor] 【{skill.Name}】驱散自身脆弱 {removed} 层");
        summary.Add(removed > 0 ? $"驱散自身脆弱 {removed} 层" : "自身没有脆弱状态");
    }
}
