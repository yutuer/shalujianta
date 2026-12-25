namespace FishEatFish.Battle.Enlighten;

/// <summary>
/// **启灵（命座）对一张卡的数值修正** —— 由 <see cref="EnlightenSystem"/> 在出牌前算好，
/// 传给效果引擎（<c>CardEffectEngine</c>）。
///
/// ⚠️ **只放「动态型」的修正**（依赖运行时状态的）。
/// 「静态型」的倍率（只取决于命座等级，比如凯蒂古拉 L1 的 ×1.5）走
/// <c>CardEffectCalculator</c> —— 那里卡面与战斗同源，不会出现「卡面写一套、战斗给另一套」。
/// </summary>
public class EnlightenAdjust
{
    /// <summary>额外命中次数（菲茵特 L1「基础打击」造成 2 次伤害）</summary>
    public int ExtraHits;

    /// <summary>额外狂气（波吕克斯 L2 / 徐 L2 / 卡斯托尔 L2 / 凯刻斯 L1 …）</summary>
    public int ExtraRage;

    /// <summary>额外护盾（绝对值 —— 珊 L1/L2、宁菲亚 L1）</summary>
    public int ExtraShield;

    /// <summary>额外固定伤害（詹金 L1「鼠群冲击」的累计加成）</summary>
    public int ExtraFlatDamage;

    /// <summary>额外伤害倍率（卡斯托尔 L3「每 3 张黑羽，最终伤害 +10%」）</summary>
    public float DamageMultiplier = 1f;

    /// <summary>整串效果额外生效几次（波吕克斯 L3「下一张指令卡额外生效 1 次」）</summary>
    public int ExtraRepeatCount;

    /// <summary>本次出牌的算力消耗降低（波吕克斯 L2 / 卡斯托尔 L2）</summary>
    public int CostReduction;

    /// <summary>额外抽牌（詹金 L2「基础防御」抽 2 张）</summary>
    public int DrawCount;

    /// <summary>抽到的牌里不是本角色的要丢弃（詹金 L2）</summary>
    public bool DiscardNonOwnerDrawn;

    /// <summary>这张卡额外获得「保留」（墨菲 L1「螺湮逆流」获得保留）</summary>
    public bool GrantRetain;

    /// <summary>打出后额外获得胚胎融合层数（徐 L1「入骨相思」）</summary>
    public int ExtraEmbryoFusion;

    /// <summary>打出后洗 1 张「灵感」进抽牌堆（卡茜亚 L3「模仿犯」）</summary>
    public bool ShuffleInspiration;

    /// <summary>打出后有概率触发「奇妙效果」（珈伦 L3「发酵料理书」）</summary>
    public bool RollCookbook;
}

/// <summary>
/// **启灵（命座）对一次狂气爆发的修正** —— 由 <see cref="EnlightenSystem"/> 在释放狂气爆发前算好。
/// </summary>
public class EnlightenUltimateAdjust
{
    /// <summary>伤害倍率（珊 L3 ×1.25、克莱门汀 L1 ×1.2）</summary>
    public float DamageMultiplier = 1f;

    /// <summary>护盾倍率（珊 L3 ×1.25、温柯尔 L3 ×1.25）</summary>
    public float ShieldMultiplier = 1f;

    /// <summary>获得反击的倍率（温柯尔 L3 ×1.25）</summary>
    public float CounterGainMultiplier = 1f;

    /// <summary>触发反击的倍率（诺缔拉 L3 ×1.5）</summary>
    public float CounterTriggerMultiplier = 1f;

    /// <summary>额外抽牌数（卡茜亚 L2「魔术嘉年华」+1 张）</summary>
    public int ExtraDrawCount;

    /// <summary>额外置入手牌的衍生卡张数（詹金 L3「雾都街童」+1 张「布朗出动！」）</summary>
    public int ExtraAddCardToHandCount;

    /// <summary>减益层数的额外百分比（宁菲亚 L3「自我的葬仪」中毒 +90%）</summary>
    public float DebuffPercentBonus;

    /// <summary>降低力量的额外百分比（庞托斯 L1「无休猎宴」+5%）</summary>
    public float StrengthDownPercentBonus;

    /// <summary>银钥能量的额外百分比（克莱门汀 L2「生命重构治疗」+200% 银钥充能）</summary>
    public float SilverKeyEnergyPercent;

    /// <summary>释放后自身免疫脆弱 / 虚弱 / 易伤 1 回合（诺缔拉 L3）</summary>
    public bool ImmuneDebuffs;
}
