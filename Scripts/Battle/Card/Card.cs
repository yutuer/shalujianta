using Godot;
using System.Collections.Generic;
using FishEatFish.Battle.Effects;
using FishEatFish.Battle.Effects.Buffs;
using FishEatFish.Battle.Core;
using FishEatFish.Battle.EngravingSystem;
using FishEatFish.Battle.CharacterSystem;

namespace FishEatFish.Battle.Card;

public enum TargetType
{
    None = 0,
    Front = 1,
    Rear = 2,
    Position = 3,
    /// <summary>
    /// **随机敌人**（D73）—— 詹金「鼠群冲击」：「对随机敌人造成 攻击力×30% 点伤害 X+4 次。」
    ///
    /// ⚠️ 以前数据表里的 <c>"random"</c> 被映射成 <see cref="Position"/>（= 按位置取），
    /// 那不是「随机」—— D73 起改成真正的随机。
    /// </summary>
    Random = 4,
    /// <summary>
    /// **生命最高的敌人**（D74）—— 宁菲亚「夜潮汹涌」：「对生命最高的敌人造成…伤害」。
    /// </summary>
    HighestHp = 5,
    /// <summary>
    /// **生命最低的敌人**（D74）—— 庞托斯「无休猎宴」：「对生命最低的敌人造成…固定伤害」。
    /// </summary>
    LowestHp = 6
}

/// <summary>
/// **卡牌类型**（对照参考游戏《终末前夜 Morimens》）：
/// 指令 = 普通指令卡；衍生 = 由狂气爆发 / 卡牌派生出来的卡；灵知觉醒 = 打出后给角色加怒气并产生新能力。
/// </summary>
public enum CardType
{
    /// <summary>指令（普通卡牌）</summary>
    Instruction = 0,
    /// <summary>衍生卡（不属于角色原生卡组，由别处生成）</summary>
    Derived = 1,
    /// <summary>灵知觉醒（打出后加怒气 + 产生新能力）</summary>
    Awakening = 2
}

/// <summary>卡牌词缀（数组，可被 buff 增减）</summary>
public static class CardAffix
{
    /// <summary>保留：回合结束留在手牌，不进弃牌堆</summary>
    public const string Retain = "retain";
    /// <summary>消耗：打出后从牌库移除</summary>
    public const string Consume = "consume";
    /// <summary>回合唯一：每回合只能打出一次</summary>
    public const string UniquePerTurn = "uniquePerTurn";
}

/// <summary>抽牌筛选方式（数据表 <c>drawFilter</c> 字段的取值）</summary>
public static class CardDrawFilter
{
    /// <summary>普通随机抽牌（默认，空值）</summary>
    public const string None = "";
    /// <summary>抽「算力消耗最低的指令卡」（参考游戏：明灯灼魂）</summary>
    public const string LowestCostInstruction = "lowestCostInstruction";
    /// <summary>抽「打击」卡（D71：希洛「绝境求生」「抽 3 张「打击」」）</summary>
    public const string Strike = "strike";
}

public partial class Card : Resource, ICardLevelable
{
	[Export]
	public string CardId { get; set; } = "";

	[Export]
	public string Name { get; set; } = "Card";

	[Export]
	public string Description { get; set; } = "";

	[Export]
	public int Level { get; set; } = 1;

	[Export]
	public int MaxLevel { get; set; } = 6;

	private CardUpgradeInfo _upgradeInfo = new CardUpgradeInfo();
	public CardUpgradeInfo UpgradeInfo => _upgradeInfo;

	public event System.Action<ICardLevelable> OnLevelChanged;
	public event System.Action<Card> OnValuesChanged;

	[Export]
	public float DamageBaseCoefficient { get; set; } = 0.6f;

	[Export]
	public float ShieldBaseCoefficient { get; set; } = 0.6f;

	[Export]
	public float HealBaseCoefficient { get; set; } = 0.6f;

	[Export]
	public float CounterBaseCoefficient { get; set; } = 0.5f;

	[Export]
	public int RageGainPerLevel { get; set; } = 0;

	[Export]
	public int BuffValueBase { get; set; } = 0;

	[Export]
	public int BuffValuePerLevel { get; set; } = 0;

	[Export]
	public int DebuffValueBase { get; set; } = 0;

	[Export]
	public int DebuffValuePerLevel { get; set; } = 0;

	[Export]
	public int EnergyGainBase { get; set; } = 0;

	[Export]
	public int EnergyGainPerLevel { get; set; } = 0;

	[Export]
	public int DrawCountBase { get; set; } = 0;

	[Export]
	public int DrawCountPerLevel { get; set; } = 0;

	private CharacterAttributes _linkedAttributes;

	public CharacterAttributes LinkedAttributes
	{
		get => _linkedAttributes;
		set
		{
			if (_linkedAttributes != value)
			{
				_linkedAttributes = value;
				OnLinkedAttributeChanged();
			}
		}
	}

	public void RefreshCalculatedValues()
	{
		OnValuesChanged?.Invoke(this);
	}

	private void OnLinkedAttributeChanged()
	{
		OnValuesChanged?.Invoke(this);
	}

	public int CalculatedDamage => CardLevelSystem.CalculateAttributeLinkedValue(Level, Damage, DamageBaseCoefficient);

	public int CalculatedShield => CardLevelSystem.CalculateAttributeLinkedValue(Level, ShieldGain, ShieldBaseCoefficient);

	public int CalculatedHeal => CardLevelSystem.CalculateAttributeLinkedValue(Level, HealAmount, HealBaseCoefficient);

	public int CalculatedRageGain => CardLevelSystem.CalculateRageGain(Level, RageGainPerLevel);

	public int CalculatedBuffValue => CardLevelSystem.CalculateFixedValue(Level, BuffValueBase, BuffValuePerLevel);

	public int CalculatedDebuffValue => CardLevelSystem.CalculateFixedValue(Level, DebuffValueBase, DebuffValuePerLevel);

	public int CalculatedEnergyGain => CardLevelSystem.CalculateFixedValue(Level, EnergyGainBase, EnergyGainPerLevel);

	public int CalculatedDrawCount => CardLevelSystem.CalculateFixedValue(Level, DrawCountBase, DrawCountPerLevel);

	/// <summary>
	/// **最终伤害**：优先走**效果列表**（唯一真相源）——
	/// 攻击力 × 伤害效果的百分比 × 等级系数；没配百分比就用效果的固定值。
	/// 效果列表为空时回退旧字段（<c>DamagePercent</c> / <c>Damage</c>）—— 兼容还没迁移的卡。
	/// 卡面文案与战斗结算**必须都调这个函数**（否则两边数值会漂）。
	/// </summary>
	/// <param name="attributes">角色属性（为空时按绝对值算）</param>
	/// <param name="level">按哪一级算（0 = 卡牌当前等级；**升级预览传 等级+1**）</param>
	public int GetFinalDamage(CharacterAttributes attributes, int level = 0)
	{
		int lv = level > 0 ? level : Level;

		CardEffect effect = FindEffect(CardEffectType.Damage);
		if (effect != null)
		{
			return CardEffectCalculator.CalculateDamage(this, effect, attributes);
		}

		if (DamagePercent > 0 && attributes != null)
		{
			return CardLevelSystem.CalculateAttributeLinkedValue(lv, attributes.Attack, DamagePercent / 100f);
		}
		return CardLevelSystem.CalculateAttributeLinkedValue(lv, Damage, DamageBaseCoefficient);
	}

	/// <summary>
	/// **最终护盾**：优先走**效果列表**（唯一真相源）——
	/// 防御力 × 护盾效果的百分比 × 等级系数；没配百分比就用效果的固定值。
	/// 效果列表为空时回退旧字段。
	/// </summary>
	/// <param name="attributes">角色属性（为空时按绝对值算）</param>
	/// <param name="level">按哪一级算（0 = 卡牌当前等级；**升级预览传 等级+1**）</param>
	public int GetFinalShield(CharacterAttributes attributes, int level = 0)
	{
		int lv = level > 0 ? level : Level;

		CardEffect effect = FindEffect(CardEffectType.Shield);
		if (effect != null)
		{
			return CardEffectCalculator.CalculateShield(this, effect, attributes);
		}

		if (ShieldPercent > 0 && attributes != null)
		{
			return CardLevelSystem.CalculateAttributeLinkedValue(lv, attributes.Defense, ShieldPercent / 100f);
		}
		return CardLevelSystem.CalculateAttributeLinkedValue(lv, ShieldGain, ShieldBaseCoefficient);
	}

	/// <summary>在效果列表里找第一个指定类型的效果（找不到返回 null）</summary>
	public CardEffect FindEffect(string type)
	{
		if (Effects == null) return null;
		foreach (CardEffect effect in Effects)
		{
			if (effect != null && effect.Type == type) return effect;
		}
		return null;
	}

	/// <summary>
	/// 这张卡是不是**防御卡**（配色 / 图标 / 列表判定统一走这里）。
	///
	/// ⚠️ 不能再直接判 <c>ShieldGain > 0</c>：百分比化之后绝对值字段恒为 0，
	/// 防御卡会被当成普通卡画成紫边。三个信号任意一个成立即是防御卡：
	/// 卡位标记 <see cref="IsDefense"/> / 绝对值护盾 / 护盾百分比。
	/// </summary>
	public bool IsDefenseCard()
	{
		return IsDefense || ShieldGain > 0 || ShieldPercent > 0;
	}

	public void LevelUp()
	{
		if (Level < MaxLevel)
		{
			Level++;
			_upgradeInfo.CurrentLevel = Level;
			OnLevelChanged?.Invoke(this);
			OnValuesChanged?.Invoke(this);
		}
	}

	public void SetLevel(int level)
	{
		int newLevel = Mathf.Clamp(level, 1, MaxLevel);
		if (Level != newLevel)
		{
			Level = newLevel;
			_upgradeInfo.CurrentLevel = Level;
			OnLevelChanged?.Invoke(this);
			OnValuesChanged?.Invoke(this);
		}
	}

	public void AddExp(int exp)
	{
		_upgradeInfo.AddExp(exp);
		if (_upgradeInfo.CurrentLevel > Level)
		{
			SetLevel(_upgradeInfo.CurrentLevel);
		}
	}

	[Export]
	public int Cost { get; set; } = 1;

	[Export]
	public int BaseCost { get; set; } = 1;

	public bool IsRetain { get; set; } = false;

    [Export]
    public bool IsAttack { get; set; } = false;

    [Export]
    public bool IsAreaAttack { get; set; } = false;

    [Export]
    public TargetType Target { get; set; } = TargetType.None;

    [Export]
    public int TargetPosition { get; set; } = -1;

    [Export]
    public int Damage { get; set; } = 0;

	[Export]
	public int ShieldGain { get; set; } = 0;

	[Export]
    public int EnergyGain { get; set; } = 0;

    [Export]
    public int HealAmount { get; set; } = 0;

	[Export]
	public int DrawCount { get; set; } = 0;

	[Export]
	public int BlockDuration { get; set; } = 0;

	[Export]
	public string ApplyBuffName { get; set; } = "";

	[Export]
	public int ApplyBuffDuration { get; set; } = 0;

	[Export]
	public string ApplyDebuffName { get; set; } = "";

	[Export]
	public int ApplyDebuffDuration { get; set; } = 0;

	/// <summary>
	/// 伤害百分比：**最终伤害 = 角色攻击 × 本百分比 × 等级系数**。
	/// 卡牌不写死伤害绝对值（对照参考游戏：升级界面写的是「护盾：防御力*18%」）。
	/// </summary>
	[Export]
	public int DamagePercent { get; set; } = 0;

	/// <summary>
	/// 护盾百分比：**最终护盾 = 角色防御 × 本百分比 × 等级系数**。
	/// </summary>
	[Export]
	public int ShieldPercent { get; set; } = 0;

    [Export]
    public bool IsEngraved { get; set; } = false;

    [Export]
    public EngravingSystem.EngravingType EngravingType { get; set; } = EngravingSystem.EngravingType.Shield;

    public EngravingSystem.EngravingEffect EngravingEffect { get; set; }

    [Export]
    public bool IsDefense { get; set; } = false;

	/// <summary>
	/// **可使用次数**（0 = 不限；珈伦衍生卡「奇妙料理」= 可以使用 3 次）。
	///
	/// 参考游戏《终末前夜 Morimens》：「获得 1 点算力，**可以使用 3 次**」——
	/// 这张卡带「保留」词缀，打出后留在手里，下次还能再打，用满次数才「消耗」。
	/// </summary>
	[Export]
	public int MaxUsageCount { get; set; } = 0;

	/// <summary>已使用次数（运行时状态，克隆时不带过去）</summary>
	public int UsedCount { get; set; } = 0;

	/// <summary>
	/// **打出后回到抽牌堆顶部**（波吕克斯「圣心」：「打出后将此卡牌洗入抽牌堆顶部」）。
	/// 与「可以使用 N 次」不同：这张牌不是留在手里，而是回到牌堆等下次抽到。
	/// </summary>
	[Export]
	public bool ReturnToDeckTop { get; set; } = false;

	/// <summary>
	/// **第 N 次打出时消耗**（0 = 不限；波吕克斯「圣心」= 第 3 次打出时 ⚠消耗）。
	/// </summary>
	[Export]
	public int ConsumeOnPlayCount { get; set; } = 0;

	/// <summary>
	/// **保留叠加次数**（运行时状态）—— 珈伦「静默守望」：
	/// 回合结束时若它还在手里，就 +1 层（算力消耗 +1、回复与护盾翻倍），叠到上限为止。
	/// </summary>
	public int RetainStackCount { get; set; } = 0;

	/// <summary>
	/// **卡牌身上的「迟缓」层数**（运行时状态）——
	/// 参考游戏「⏱迟缓」词条：「使卡牌的算力消耗提高」。
	/// 珈伦「客官请慢用！」的狂气爆发会「移除所有手牌的迟缓状态」。
	/// </summary>
	public int SlowStacks { get; set; } = 0;

	/// <summary>
	/// **这张卡属于哪个角色**（运行时状态）——
	/// 狂气爆发放进手里的衍生卡（「圣心」「奇妙料理」）不在卡组映射里，靠这个字段归属，
	/// 否则「灵知觉醒：珈伦打出卡牌后……」这类以角色为主语的触发会找不到人。
	/// </summary>
	public string OwnerCharacterId { get; set; } = "";

	/// <summary>
	/// **这张卡属于的角色当前是几命**（运行时状态）——
	/// 启灵（命座）里「静态型」的倍率（凯蒂古拉 L1 的 ×1.5）靠它算，
	/// 所以**卡面显示与战斗结算走同一条路**（不会出现「卡面写一套、战斗给另一套」）。
	///
	/// ⚠️ 0 = 本体（没命座）。克隆时不带（模板永远是 0，由建卡的一方按角色赋值）。
	/// </summary>
	public int OwnerEnlightenLevel { get; set; } = 0;

	/// <summary>
	/// **临时算力消耗降低**（运行时状态）——
	/// 波吕克斯 L2「每打出 1 张「圣心」，下次「离垢的审判」算力消耗降低 1 点」、
	/// 卡斯托尔 L2「本回合每打出 1 张「黑羽」，「穿行永夜」算力消耗降低 1 点」。
	///
	/// ⚠️ 每次出牌前由 <c>EnlightenSystem.GetCostReduction</c> 重算，
	/// 所以**上一张牌留下的旧值要先清零**（否则会叠着算）。
	/// </summary>
	public int TempCostReduction { get; set; } = 0;

    /// <summary>
    /// **卡牌类型**（指令 / 衍生 / 灵知觉醒）—— 决定卡面文案与效果的呈现方式。
    /// 数据表字段：<c>cardType</c>
    /// </summary>
    [Export]
    public CardType CardType { get; set; } = CardType.Instruction;

    /// <summary>
    /// **插画借用哪张卡** —— 衍生卡没有自己的专属插画时，借用别的卡的立绘。
    /// 留空 = 按自己的 cardId 找（<c>Assets/Cards/card_&lt;cardId&gt;.svg</c>）。
    /// 例：圣心借用净世之路的立绘（参考图里两张卡画的是同一张图）。
    /// 数据表字段：<c>artCardId</c>
    /// </summary>
    [Export]
    public string ArtCardId { get; set; } = "";

    /// <summary>
    /// **词缀数组**（保留 / 消耗 / 回合唯一…）—— 后续 buff 可以给卡牌**增减**词缀。
    /// 数据表字段：<c>affixes</c>
    /// ⚠️ 不用 [Export]：Godot 的 C# 绑定不支持导出 <c>List&lt;string&gt;</c>（同 <c>EffectIds</c>）。
    /// </summary>
    public List<string> Affixes { get; set; } = new List<string>();

    /// <summary>
    /// **效果列表**（唯一真相源）—— 战斗结算与卡面数值都从这里取。
    ///
    /// 以前是「一个字段一个分支」（<c>DamagePercent</c> / <c>ApplyBuffName</c> / …），
    /// 现在统一成效果列表：新增一种效果 = 加一个执行器 + 数据表加一行。
    /// 数据表字段：<c>effects</c>
    /// </summary>
    public List<CardEffect> Effects { get; set; } = new List<CardEffect>();

    /// <summary>
    /// **卡牌特有的词缀说明**（长按卡牌弹出的「词缀说明」面板用）。
    /// 通用词缀（保留 / 消耗 / 回合唯一）的说明在 <c>Data/affixes.json</c> 里查。
    /// 数据表字段：<c>affixNotes</c>
    /// </summary>
    public List<CardAffixNote> AffixNotes { get; set; } = new List<CardAffixNote>();

    /// <summary>
    /// **卡面正文要自动补哪些词缀标注**（数据表字段：<c>bodyAffixMarks</c>）。
    ///
    /// 卡面正文末尾会自动补「⚠保留。」「⚠消耗。」「✕罪印。」这类**词缀标注**
    /// （照参考游戏《终末前夜 Morimens》的卡面：**正文带标注**，同时右侧还有一块「词缀说明」—— 两处都有）。
    ///
    /// 这个字段是**按卡微调**的口子：
    ///   - <c>null</c>（不写）= 默认：正文里没提过的词缀**全部**补上；
    ///   - <c>[]</c>（写空数组）= **一律不补** —— 正文完全交给策划文案逐字写
    ///     （例：圣心这张衍生卡的正文照参考图手写，见 <c>Data/character_cards.json</c> 的 <c>pollux_derived</c>）；
    ///   - <c>["prep1"]</c> = 只补这一个。
    /// </summary>
    public List<string> BodyAffixMarks { get; set; } = null;

    /// <summary>
    /// **卡牌自带怒气值**（绝对值，0 = 不指定）。
    ///
    /// 为什么需要：灵知觉醒这类卡的怒气是**它自己的**（参考图：净世之路 50 点），
    /// 不属于「攻击牌 15 / 防御牌 10」那套按卡位给的默认。
    /// 数据表字段：<c>rageGain</c>
    /// </summary>
    [Export]
    public int RageGain { get; set; } = 0;

    /// <summary>
    /// **命中次数**（1 = 打一次；2 = 「造成 x 点伤害 2 次」）。
    /// 数据表字段：<c>hitCount</c>
    /// </summary>
    [Export]
    public int HitCount { get; set; } = 1;

    /// <summary>
    /// **抽牌筛选方式**（空 = 普通随机抽牌）。
    /// 目前支持：<c>lowestCostInstruction</c> = 抽「算力消耗最低的指令卡」。
    /// 数据表字段：<c>drawFilter</c>
    /// </summary>
    [Export]
    public string DrawFilter { get; set; } = "";

    /// <summary>
    /// **所属角色名**（显示用）—— 文案里要写「波吕克斯获得 10 点怒气」这种带角色名的话。
    /// 战斗里由 <c>Attacker</c> 建卡时挂上，界面里由角色一览挂上。
    /// </summary>
    public string OwnerName { get; set; } = "";

    /// <summary>
    /// **策划写的专属说明**（灵知觉醒卡那一大段）。
    /// 数据表字段：<c>description</c>。普通指令卡留空，文案由数值自动生成。
    /// </summary>
    [Export]
    public string TemplateDescription { get; set; } = "";

    [Export]
    public string Style { get; set; } = "striker";

    public List<string> EffectIds { get; set; } = new List<string>();

    public List<Effect> CachedEffects { get; set; } = new List<Effect>();

    public System.Action<Player> Effect { get; set; }

	public Card()
	{
		Effect = (player) => { };
	}

    public void LoadEffects()
    {
        CachedEffects.Clear();
        foreach (var effectId in EffectIds)
        {
            var effect = EffectRegistry.CreateEffect(effectId);
            if (effect != null)
            {
                CachedEffects.Add(effect);
            }
        }
    }

    public List<Effect> GetEffects()
    {
        if (CachedEffects.Count == 0 && EffectIds.Count > 0)
        {
            LoadEffects();
        }
        return CachedEffects;
    }

    public void AddEffectId(string effectId)
    {
        if (!EffectIds.Contains(effectId))
        {
            EffectIds.Add(effectId);
        }
    }

	public void ResetCost()
	{
		Cost = BaseCost;
	}

	/// <summary>
	/// **按当前状态重算算力消耗** = 基础消耗 + 迟缓层数 + 保留叠层数 − 临时降费。
	///
	/// 三个加费来源（参考游戏）：
	///   - 「⏱迟缓」：使卡牌的算力消耗提高（珈伦的狂气爆发会移除它）
	///   - 保留叠层：回合结束还在手里就 +1（珈伦「静默守望」）
	/// 减费来源：
	///   - 启灵（命座）的临时降费（波吕克斯 L2 / 卡斯托尔 L2）
	/// </summary>
	public void RecalcCost()
	{
		Cost = Mathf.Max(0, BaseCost + SlowStacks + RetainStackCount - TempCostReduction);
	}

	public void ReduceCost(int amount)
	{
		Cost = Mathf.Max(0, Cost - amount);
	}

	/// <summary>
	/// 造一份**独立副本**。
	///
	/// 为什么需要：<c>CharacterCardLoader</c> 返回的是**共享的模板实例**，
	/// 而战斗里会改卡牌状态（费用 -1、刻印回填 <c>IsEngraved</c>、升级 <c>Level</c>…）——
	/// 直接用模板会把这些改动漏到下一场战斗，甚至漏进刻印列表。
	/// </summary>
	public Card Clone()
	{
		return new Card
		{
			CardId = CardId,
			Name = Name,
			Description = Description,
			Style = Style,
			Level = Level,
			MaxLevel = MaxLevel,
			Cost = Cost,
			BaseCost = BaseCost,
			// 「可以使用 N 次」是**配置**（要带过去）；已用次数是**运行时状态**（不带）
			MaxUsageCount = MaxUsageCount,
			UsedCount = 0,
			ReturnToDeckTop = ReturnToDeckTop,
			ConsumeOnPlayCount = ConsumeOnPlayCount,
			RetainStackCount = 0,
			SlowStacks = 0,
			OwnerCharacterId = "",
			OwnerEnlightenLevel = 0,
			TempCostReduction = 0,
			IsRetain = IsRetain,
			IsAttack = IsAttack,
			IsAreaAttack = IsAreaAttack,
			IsDefense = IsDefense,
			CardType = CardType,
			Affixes = new List<string>(Affixes),
			TemplateDescription = TemplateDescription,
			RageGain = RageGain,
			HitCount = HitCount,
			DrawFilter = DrawFilter,
			Effects = new List<CardEffect>(Effects),
			AffixNotes = new List<CardAffixNote>(AffixNotes),
			BodyAffixMarks = BodyAffixMarks == null ? null : new List<string>(BodyAffixMarks),
			Target = Target,
			TargetPosition = TargetPosition,
			Damage = Damage,
			ShieldGain = ShieldGain,
			DamagePercent = DamagePercent,
			ShieldPercent = ShieldPercent,
			EnergyGain = EnergyGain,
			HealAmount = HealAmount,
			DrawCount = DrawCount,
			BlockDuration = BlockDuration,
			DamageBaseCoefficient = DamageBaseCoefficient,
			ShieldBaseCoefficient = ShieldBaseCoefficient,
			HealBaseCoefficient = HealBaseCoefficient,
			CounterBaseCoefficient = CounterBaseCoefficient,
			EnergyGainBase = EnergyGainBase,
			EnergyGainPerLevel = EnergyGainPerLevel,
			DrawCountBase = DrawCountBase,
			DrawCountPerLevel = DrawCountPerLevel,
			BuffValueBase = BuffValueBase,
			BuffValuePerLevel = BuffValuePerLevel,
			DebuffValueBase = DebuffValueBase,
			DebuffValuePerLevel = DebuffValuePerLevel,
			ApplyBuffName = ApplyBuffName,
			ApplyBuffDuration = ApplyBuffDuration,
			ApplyDebuffName = ApplyDebuffName,
			ApplyDebuffDuration = ApplyDebuffDuration,
			RageGainPerLevel = RageGainPerLevel,
			EffectIds = new List<string>(EffectIds)
		};
	}

	/// <summary>
	/// 按卡牌数据造出要挂到目标身上的**增益**。
	///
	/// ⚠️ **旧路径**（2026-10-24 起由 <see cref="CardEffectEngine"/> 接管）：
	/// 战斗结算走效果列表（<c>effects[]</c>），这条只剩 <c>CardEffectResolver</c>（未接线的遗留类）在用。
	///
	/// ⚠️ 这里曾经是 <c>switch</c> 直接 <c>new StrengthBuff()</c> 之类**裸 new**：
	///   - 裸 buff 没有 <c>IconPath</c> → 状态生效了但**状态图标画不出来**
	///   - 没有名称 / 描述 → 图标下方的数值与提示也是空的
	///   - 时长直接写 <c>ApplyBuffDuration</c>，数据缺字段时是 0 → **挂上就过期**
	/// 现在统一走 <see cref="EffectRegistry"/>：图标 / 名称 / 描述 / 默认时长都来自配置表
	/// （<c>Data/buffs.json</c>），卡牌只负责「挂哪个 + 挂多久 + 数值多少」。
	/// </summary>
	public StatusEffect CreateBuffFromCard()
	{
		if (string.IsNullOrEmpty(ApplyBuffName)) return null;

		StatusEffect buff = EffectRegistry.CreateBuff(ApplyBuffName);
		if (buff == null)
		{
			GD.PrintErr($"[Card] CreateBuffFromCard 未知增益 id={ApplyBuffName}（卡牌 {CardId}）");
			return null;
		}

		// 时长：卡牌指定的优先；缺省回落配置表（0 会被当成「立刻过期」）
		if (ApplyBuffDuration > 0)
		{
			buff.Duration = ApplyBuffDuration;
		}

		// 数值：取卡牌数据里的 buffValue —— 卡面文案也是从同一个字段生成的，
		// 这样「卡面写 +N」与「实际生效 +N」永远是同一个数。
		ApplyBuffValue(buff, CalculatedBuffValue);

		buff.Initialize();
		return buff;
	}

	/// <summary>
	/// 按卡牌数据造出要挂到目标身上的**减益**（与 <see cref="CreateBuffFromCard"/> 同构）。
	///
	/// ⚠️ **旧路径**（2026-10-24 起由 <see cref="CardEffectEngine"/> 接管）。
	/// </summary>
	public StatusEffect CreateDebuffFromCard()
	{
		if (string.IsNullOrEmpty(ApplyDebuffName)) return null;

		StatusEffect debuff = EffectRegistry.CreateDebuff(ApplyDebuffName);
		if (debuff == null)
		{
			GD.PrintErr($"[Card] CreateDebuffFromCard 未知减益 id={ApplyDebuffName}（卡牌 {CardId}）");
			return null;
		}

		if (ApplyDebuffDuration > 0)
		{
			debuff.Duration = ApplyDebuffDuration;
		}

		ApplyDebuffValue(debuff, CalculatedDebuffValue);

		debuff.Initialize();
		return debuff;
	}

	/// <summary>
	/// 把卡牌的增益数值写进效果对象。
	/// 不同增益的数值字段名字不一样（AttackBonus / DefenseBonus / HealPerTurn…），
	/// 只能按类型分派 —— 没有对应字段的增益会打警告而不是静默丢掉数值。
	/// </summary>
	public static void ApplyBuffValue(StatusEffect buff, int value)
	{
		if (buff == null || value <= 0) return;

		switch (buff)
		{
			case StrengthBuff sb: sb.AttackBonus = value; break;
			case DefenseBuff db: db.DefenseBonus = value; break;
			case RegenerationBuff rb: rb.HealPerTurn = value; break;
			case ThornsBuff tb: tb.DamageReflect = value; break;
			case FuryBuff fb: fb.AttackMultiplier = value; break;
			default:
				GD.PrintErr($"[Card] 增益「{buff.EffectName}」没有对应的数值字段，卡牌数值 {value} 未生效");
				break;
		}
	}

	/// <summary>
	/// 把卡牌的减益数值写进效果对象。
	/// ⚠️ 易伤 / 破甲是**百分比**口径（受到伤害 +N%），其余是固定值 ——
	/// 数据表里的 debuffValue 目前没有任何卡在用，口径等主人定。
	///
	/// ⚠️ 中毒是「**层数即伤害**」（参考游戏「回合结束时受到等量层数的伤害」）：
	/// 所以中毒的层数要**同时**写进 <c>StackCount</c>，
	/// 否则再次施加时层数不累加（41 + 30 层却只掉 41 点）。
	/// </summary>
	public static void ApplyDebuffValue(StatusEffect debuff, int value)
	{
		if (debuff == null || value <= 0) return;

		switch (debuff)
		{
			case WeakDebuff wd: wd.AttackReduction = value; break;
			case PoisonDebuff pd: pd.DamagePerTurn = value; pd.StackCount = value; break;
			// 出血：**层数即伤害**（回合末造成等量层数的纯粹伤害）
			case BleedDebuff bd: bd.StackCount = value; break;
			case SlowDebuff sd: sd.EnergyReduction = value; break;
			case VulnerableDebuff vd: vd.DamageIncrease = value; break;
			case DefenseDownDebuff dd: dd.DamageIncreasePercent = value; break;
			// ⚠️ **力量降低**（wiki 旧称「衰竭」）：N 点力量 = 造成的伤害 −N%
			case StrengthDownDebuff sd: sd.DamageReductionPercent = value; break;
			default:
				GD.PrintErr($"[Card] 减益「{debuff.EffectName}」没有对应的数值字段，卡牌数值 {value} 未生效");
				break;
		}
	}
}
