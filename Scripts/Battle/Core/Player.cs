using System;
using Godot;
using System.Collections.Generic;
using FishEatFish.Battle.Effects.Buffs;
using FishEatFish.Battle.CharacterSystem;
using FishEatFish.Scenes;

namespace FishEatFish.Battle.Core;

public partial class Player : Node, IUnit
{
	[Export]
	public int MaxHealth { get; set; } = 100;

	public int CurrentHealth { get; set; }

	[Export]
	public int Attack { get; set; } = 10;

	[Export]
	public int Shield { get; set; } = 0;

	[Export]
	public int Defense { get; set; } = 0;

	[Export]
	public int MaxEnergy { get; set; } = 3;

	public int CurrentEnergy { get; set; }

	[Export]
	public int DrawCount { get; set; } = 5;

	[Export]
	public int MaxHandSize { get; set; } = 10;

	public List<Card.Card> Hand { get; set; } = new List<Card.Card>();

	public List<Card.Card> Deck { get; set; } = new List<Card.Card>();

	public List<Card.Card> DiscardPile { get; set; } = new List<Card.Card>();

	public string Class { get; set; } = "Default";

	private List<StatusEffect> _statusEffects = new List<StatusEffect>();
	public List<StatusEffect> StatusEffects => _statusEffects;

	public int Id { get; set; } = 0;

	public FactionType Faction => FactionType.Player;

	public string CharacterName { get; set; } = "Player";

	public CharacterDefinition CharacterDef { get; set; }

	public CharacterAttributes Attributes { get; set; }

	/// <summary>
	/// **本场战斗的队伍角色**（4 个唤醒体）—— D66 死亡抵抗要用。
	///
	/// 为什么需要它：本项目的玩家是**整队合并成的一个 Player**
	/// （MaxHealth = 队伍生命总和），Player 本身没有「队伍成员」的概念，
	/// 而死亡抵抗是**队伍里所有角色的总和值**（主人 2026-11-07 口径）→ 必须把队伍挂上来。
	/// 由 <c>BattleManager.InitializePlayer()</c> 赋值。
	/// </summary>
	public CharacterDefinition[] TeamCharacters { get; set; }

	/// <summary>
	/// **本场战斗的队伍角色位置**（运行时状态挂在这里）—— D68 反击要用。
	///
	/// 为什么需要它：反击是**角色身上的 buff**（层数存在 <see cref="CharacterPosition"/> 上），
	/// 而本项目的玩家是**整队合并成的一个 Player**（MaxHealth = 队伍生命总和）
	/// → 队伍受一次伤害时，队伍里**每个角色的反击都该结算**
	/// （参考游戏里每个唤醒体各自挨打、各自反弹）。
	/// 由 <c>BattleManager.InitializePlayer()</c> 赋值。
	/// </summary>
	public List<CharacterPosition> TeamPositions { get; set; } = new List<CharacterPosition>();

	public override void _Ready()
	{
		if (CharacterDef != null)
		{
			Attributes = CharacterDef.GetAttributes();
			MaxHealth = Attributes.MaxHealth;
			Attack = Attributes.Attack;
			Defense = Attributes.Defense;
		}
		CurrentHealth = MaxHealth;
		CurrentEnergy = MaxEnergy;
	}

	public void Initialize(CharacterDefinition charDef)
	{
		CharacterDef = charDef;
		CharacterName = charDef.Name;
		Attributes = charDef.GetAttributes();
		MaxHealth = Attributes.MaxHealth;
		Attack = Attributes.Attack;
		Defense = Attributes.Defense;
		MaxEnergy = charDef.BaseEnergy;
		DrawCount = charDef.BaseDrawCount;
		CurrentHealth = MaxHealth;
		CurrentEnergy = MaxEnergy;
	}

	public void StartTurn()
	{
		CurrentEnergy = MaxEnergy;
		ProcessTurnStartEffects();
		DrawCards(DrawCount);
	}

	public void DrawCards(int count)
	{
		for (int i = 0; i < count; i++)
		{
			if (Deck.Count == 0)
			{
				ShuffleDiscardIntoDeck();
			}

			if (Deck.Count > 0 && Hand.Count < MaxHandSize)
			{
				Card.Card card = Deck[0];
				Deck.RemoveAt(0);
				Hand.Add(card);
			}
		}
	}

	/// <summary>
	/// **抽牌并返回新抽到的那些**（詹金 L2「金蝴蝶回忆」：
	/// 「基础防御」抽 2 张牌，若不是詹金的卡牌则将其丢弃）。
	///
	/// 与 <see cref="DrawCards"/> 的区别：**返回抽到的牌**（调用方要按归属判断要不要丢弃）。
	/// </summary>
	public List<Card.Card> DrawCardsTracked(int count)
	{
		List<Card.Card> drawn = new List<Card.Card>();

		for (int i = 0; i < count; i++)
		{
			if (Deck.Count == 0)
			{
				ShuffleDiscardIntoDeck();
			}

			if (Deck.Count > 0 && Hand.Count < MaxHandSize)
			{
				Card.Card card = Deck[0];
				Deck.RemoveAt(0);
				Hand.Add(card);
				drawn.Add(card);
			}
		}

		return drawn;
	}

	public void ShuffleDiscardIntoDeck()
	{
		foreach (Card.Card card in DiscardPile)
		{
			Deck.Add(card);
		}
		DiscardPile.Clear();
		ShuffleDeck();
	}

	/// <summary>
	/// 抽「**算力消耗最低的指令卡**」（参考游戏：明灯灼魂「抽 2 张算力消耗最低的指令卡」）。
	///
	/// 与 <see cref="DrawCards"/> 的区别：**不是随机抽** ——
	/// 把牌堆里的指令卡按费用升序排序，取最便宜的那几张。
	/// 牌堆里没有指令卡就抽不到（返回实际抽到的张数）。
	/// </summary>
	/// <param name="count">想抽几张</param>
	/// <returns>实际抽到的张数</returns>
	public int DrawLowestCostInstructionCards(int count)
	{
		int drawn = 0;

		for (int i = 0; i < count; i++)
		{
			if (Deck.Count == 0)
			{
				ShuffleDiscardIntoDeck();
			}

			if (Deck.Count == 0) break;
			if (Hand.Count >= MaxHandSize) break;

			// 找牌堆里费用最低的指令卡
			int bestIndex = -1;
			int bestCost = int.MaxValue;

			for (int j = 0; j < Deck.Count; j++)
			{
				Card.Card candidate = Deck[j];
				if (candidate == null) continue;
				if (candidate.CardType != Card.CardType.Instruction) continue;
				if (candidate.Cost < bestCost)
				{
					bestCost = candidate.Cost;
					bestIndex = j;
				}
			}

			if (bestIndex < 0) break;   // 牌堆里没有指令卡了

			Card.Card picked = Deck[bestIndex];
			Deck.RemoveAt(bestIndex);
			Hand.Add(picked);
			drawn++;
		}

		return drawn;
	}

	/// <summary>
	/// 抽「**打击**」卡（D71：希洛「绝境求生」——「【吞噬】：抽 3 张「打击」」）。
	///
	/// 与 <see cref="DrawCards"/> 的区别：**不是随机抽** ——
	/// 从牌堆里按顺序找出打击卡（判定依据 = 卡牌 id 的 <c>_attack</c> 后缀，
	/// 本项目所有角色的打击卡都用这个后缀）并放进手牌。
	/// 牌堆里没有打击卡就抽不到（返回实际抽到的张数）。
	/// </summary>
	/// <param name="count">想抽几张</param>
	/// <returns>实际抽到的张数</returns>
	public int DrawStrikeCards(int count)
	{
		int drawn = 0;

		for (int i = 0; i < count; i++)
		{
			if (Deck.Count == 0)
			{
				ShuffleDiscardIntoDeck();
			}

			if (Deck.Count == 0) break;
			if (Hand.Count >= MaxHandSize) break;

			int foundIndex = -1;
			for (int j = 0; j < Deck.Count; j++)
			{
				Card.Card candidate = Deck[j];
				if (candidate == null) continue;
				if (!candidate.CardId.EndsWith("_attack")) continue;
				foundIndex = j;
				break;
			}

			if (foundIndex < 0) break;   // 牌堆里没有打击卡了

			Card.Card picked = Deck[foundIndex];
			Deck.RemoveAt(foundIndex);
			Hand.Add(picked);
			drawn++;
		}

		return drawn;
	}

	public void ShuffleDeck()
	{
		RandomNumberGenerator rng = new RandomNumberGenerator();
		rng.Randomize();

		for (int i = Deck.Count - 1; i > 0; i--)
		{
			int j = rng.RandiRange(0, i);
			Card.Card temp = Deck[i];
			Deck[i] = Deck[j];
			Deck[j] = temp;
		}
	}

	public void DiscardHand()
	{
		List<Card.Card> cardsToDiscard = new List<Card.Card>();
		foreach (Card.Card card in Hand)
		{
			if (!card.IsRetain)
			{
				cardsToDiscard.Add(card);
			}
		}

		foreach (Card.Card card in cardsToDiscard)
		{
			Hand.Remove(card);
			DiscardPile.Add(card);
		}
	}

	/// <summary>
	/// **把一张衍生卡洗进抽牌堆顶部**（D73）。
	///
	/// 灰机 wiki：
	///   - 詹金「集结鼠群」：「将 1 张造成 攻击力×30% 点伤害 X+4 次伤害的「鼠群冲击」洗入抽牌堆顶部。」
	///   - 卡斯托尔「蔽日之羽」：「将 1 张「黑羽」洗入抽牌堆。」
	///
	/// ⚠️ 洗进去的是**独立实例**（从模板克隆），不共享同一个 Card 对象。
	/// ⚠️ 洗到**牌堆顶部**（索引 0）→ 下次抽牌优先抽到它（wiki 说的「顶部」）。
	/// </summary>
	/// <param name="cardId">衍生卡的 id（在 character_cards.json 里）</param>
	/// <param name="count">洗几张</param>
	/// <param name="costOverride">覆盖算力消耗（-1 = 不覆盖）</param>
	/// <param name="consume">是否附加「消耗」词缀（打出即销毁）</param>
	/// <param name="level">洗进去那张卡的等级（0 = 沿用模板卡自身的等级）</param>
	/// <param name="owner">这张衍生卡归属的角色（决定狂气 / 反击发给谁、命座倍率）</param>
	/// <returns>实际洗入的张数</returns>
	public int InsertCardsToDeckTop(string cardId, int count, int costOverride = -1, bool consume = false, int level = 0, CharacterPosition owner = null)
	{
		if (string.IsNullOrEmpty(cardId) || count <= 0) return 0;
	
		int inserted = 0;
		for (int i = 0; i < count; i++)
		{
			Card.Card template = CharacterCardLoader.GetCharacterCard(cardId);
			if (template == null)
			{
				GD.PrintErr($"[Player] 衍生卡「{cardId}」不在 character_cards.json 里，无法洗入抽牌堆");
				break;
			}
	
			Card.Card instance = template.Clone();

			// ⚠️ **继承来源卡的等级**（D73：詹金「集结鼠群」L1 生成攻击力×30% 的「鼠群冲击」、
			//    L6 生成攻击力×60% 的）—— 不继承的话，6 级的集结鼠群会生成 1 级的鼠群冲击（数值掉一半）。
			if (level > 0)
			{
				instance.Level = Mathf.Clamp(level, 1, instance.MaxLevel);
			}
	
			// ⚠️ **覆盖算力消耗**（詹金「雾都街童」：「算力消耗为 0 的「布朗出动！」」）
			if (costOverride >= 0)
			{
				instance.Cost = costOverride;
				instance.BaseCost = costOverride;
			}
	
			// ⚠️ **附加「消耗」词缀**（同上：「附加{{词条|消耗}}」）——
			//   消耗是由**效果列表里的 consume 条目**生效的（BattleManager 读 ctx.CardConsumed），
			//   所以这里既加词缀（卡面标注「⚠消耗。」）也加效果条目（战斗里真的销毁）。
			if (consume)
			{
				if (!instance.Affixes.Contains(Card.CardAffix.Consume))
				{
					instance.Affixes.Add(Card.CardAffix.Consume);
				}
	
				bool hasConsumeEffect = false;
				foreach (Card.CardEffect e in instance.Effects)
				{
					if (e.Type == Card.CardEffectType.Consume)
					{
						hasConsumeEffect = true;
						break;
					}
				}
				if (!hasConsumeEffect)
				{
					instance.Effects.Add(new Card.CardEffect { Type = Card.CardEffectType.Consume });
				}
			}
	
			// ⚠️ **归属**：洗进去的衍生卡要挂上归属角色 ——
			//   否则它的狂气 / 反击找不到人（「卡斯托尔的「黑羽」被别的角色打出」那种）。
			if (owner?.Character != null)
			{
				instance.OwnerCharacterId = owner.Character.CharacterId;
				instance.OwnerName = owner.Character.Name;
				instance.OwnerEnlightenLevel = owner.Character.EnlightenLevel;
				instance.LinkedAttributes = owner.Character.GetAttributes();
			}

			Deck.Insert(0, instance);
			inserted++;
		}

		GD.Print($"[Player] 洗入抽牌堆：「{cardId}」× {inserted}");
		return inserted;
	}
	
	/// <summary>
	/// **弃掉所有手牌**（「保留」的牌不弃），返回弃掉的张数（D73：温柯尔「精神重建」）。
	///
	/// ⚠️ 与 <see cref="DiscardHand"/> 的区别：**返回张数**（那张卡要用它算护盾加成）。
	/// </summary>
	/// <summary>
	/// **把手牌全部洗回抽牌堆**（D74：卡茜亚「统统消失！」：「将其他手牌洗入抽牌堆」）。
	///
	/// 返回洗回的张数（那张卡要按这个数「抽等量的牌」）。
	/// ⚠️ 手牌上限仍然生效：洗回后立刻抽牌，可能只抽得进一部分。
	/// </summary>
	public int ShuffleHandToDeck()
	{
		int count = Hand.Count;
		if (count <= 0) return 0;
	
		foreach (Card.Card card in Hand)
		{
			Deck.Add(card);
		}
		Hand.Clear();
		ShuffleDeck();
	
		GD.Print($"[Player] 手牌洗回抽牌堆：{count} 张");
		return count;
	}

	public int DiscardHandForShield()
	{
		List<Card.Card> cardsToDiscard = new List<Card.Card>();
		foreach (Card.Card card in Hand)
		{
			if (card == null) continue;
			if (card.IsRetain) continue;
			cardsToDiscard.Add(card);
		}
	
		foreach (Card.Card card in cardsToDiscard)
		{
			Hand.Remove(card);
			DiscardPile.Add(card);
		}
	
		return cardsToDiscard.Count;
	}
	
	public void PlayCard(Card.Card card)
	{
		if (CurrentEnergy >= card.Cost)
		{
			CurrentEnergy -= card.Cost;
			if (Attributes != null)
			{
				int silverKeyGain = Attributes.CalculateSilverKeyFromPower(card.Cost);
			}
			card.Effect(this);
			Hand.Remove(card);
			DiscardPile.Add(card);
		}
	}

	/// <summary>
	/// **受到伤害**（主动伤害通道）。
	/// </summary>
	/// <param name="damage">伤害值</param>
	/// <param name="attacker">
	/// 伤害来源（敌人）。
	/// ⚠️ **反击要用**：「承受主动伤害时，对伤害来源造成等量层数的纯粹伤害」
	/// → 没有来源就反弹不了（null = 无来源伤害，不触发反击）。
	/// </param>
	public void TakeDamage(int damage, Enemy attacker = null)
	{
		int remainingDamage = damage;

		// 记录扣血前是否还活着 —— 死亡抵抗只在「本来活着、被这一击打死」时才判定
		bool wasAlive = CurrentHealth > 0;

		if (Shield > 0)
		{
			if (Shield >= remainingDamage)
			{
				Shield -= remainingDamage;
				remainingDamage = 0;
			}
			else
			{
				remainingDamage -= Shield;
				Shield = 0;
			}
		}

		CurrentHealth = Mathf.Max(0, CurrentHealth - remainingDamage);

		// ⚠️ **反击触发点**（D68）——
		// 官方措辞是「**承受主动伤害时**」→ 判定挂在这一击真正造成了伤害的那一刻。
		// ⚠️ 只认**主动伤害**这条通道：固定伤害 / 纯粹伤害不走 TakeDamage → 不会触发反击
		//    （敌人的毒、反击本身造成的纯粹伤害都不能再反弹回来，否则会无限循环）。
		if (damage > 0 && attacker != null && !attacker.IsDead)
		{
			TriggerCounter(attacker);
		}

		// ⚠️ **死亡抵抗触发点**（D66）——
		// 官方措辞是「**受到致命伤害时**」→ 判定必须挂在扣血的那一刻，
		// 而不是等敌人回合全部打完再判（BattleManager.CheckGameOver 那时已经晚了一步）。
		if (wasAlive && CurrentHealth <= 0)
		{
			TryTriggerDeathResistance();
		}
	}

	/// <summary>
	/// **队伍当前的总反击层数**（D68）——
	/// 队伍里每个角色的反击层数之和（各角色自己的倍率已算进 <see cref="CharacterPosition.TotalCounter"/>）。
	/// </summary>
	public float GetTeamCounter()
	{
		float total = 0f;
		if (TeamPositions == null) return total;

		foreach (CharacterPosition pos in TeamPositions)
		{
			if (pos == null) continue;
			total += pos.TotalCounter;
		}

		return total;
	}

	/// <summary>
	/// **触发反击**（D68）——
	/// 照参考游戏《终末前夜 Morimens》「反击」词条：
	/// 「承受主动伤害时，对伤害来源造成**等量层数的纯粹伤害**。」
	///
	/// ⚠️ 走的是 **纯粹伤害通道**（<c>Enemy.TakePureDamage</c>）：
	/// 不暴击 / 不吃力量·伤害强效·最终伤害·易伤 / 不做防御减免 / **不挂来源**
	/// → 反击本身不会再触发一次反击（不会递归）。
	/// </summary>
	private void TriggerCounter(Enemy attacker)
	{
		float stacks = GetTeamCounter();
		if (stacks <= 0f) return;

		// 层数 → 伤害：照项目惯例**向上取整**（ceil）
		int counterDamage = Mathf.CeilToInt(stacks);
		if (counterDamage <= 0) return;

		GD.Print($"[Counter] 队伍总反击 {stacks:F1} 层触发！对 {attacker.EnemyName} 造成 {counterDamage} 点纯粹伤害");
		attacker.TakePureDamage(counterDamage);
	}

	/// <summary>
	/// **死亡抵抗判定与结算**（D66）。
	///
	/// 官方口径（词条主表 + 参考图 tooltip）：
	/// 「在战斗中受到致命伤害时有概率保留 1 点生命。
	///   触发后下回合获得 2 点算力和抽 2 张牌，队伍的死亡抵抗减半，
	///   后续获得的死亡抵抗减半，持续到调查结束。」
	///
	/// 概率 = **队伍里所有角色的死亡抵抗总和**（主人 2026-11-07 口径）；
	/// 超过 100% 视为必触发（概率不可能大于 100%）。
	/// </summary>
	private void TryTriggerDeathResistance()
	{
		DeathResistanceSystem system = GlobalData.DeathResistance;
		if (system == null) return;

		float total = system.GetTeamTotal(TeamCharacters);
		if (total <= 0f)
		{
			GD.Print($"[DeathResistance] 队伍死亡抵抗为 {total:F1}%，未触发");
			return;
		}

		if (!DeathResistanceSystem.RollChance(total))
		{
			GD.Print($"[DeathResistance] 队伍死亡抵抗 {total:F1}%，本次未触发");
			return;
		}

		// 触发 → 保留 1 点生命
		CurrentHealth = 1;
		system.OnTrigger();

		GD.Print($"[DeathResistance] 队伍死亡抵抗 {total:F1}% 触发！保留 1 点生命");

		// 「触发后下回合获得 2 点算力和抽 2 张牌」
		AddStatusEffect(new DeathResistanceReviveEffect());

		// ⚠️ **死亡抵抗触发的回调**（菲茵特 L3「爱之摇篮」：
		//   每次触发死亡抵抗时，对前排敌人造成 100% 反击的固定伤害）
		OnDeathResistanceTriggered?.Invoke(this);
	}

	/// <summary>
	/// **死亡抵抗触发时的回调**（菲茵特 L3「爱之摇篮」）。
	/// 由 <c>BattleManager</c> 挂上（它要拿战斗场景里的敌人列表）。
	/// </summary>
	public Action<Player> OnDeathResistanceTriggered;

	public void TakeModifiedDamage(int damage, Enemy attacker)
	{
		int modifiedDamage = CalculateModifiedDamage(damage, attacker);
		TakeDamage(modifiedDamage, attacker);
	}

	/// <summary>
	/// <see cref="IUnit.TakeDamage"/> 的显式实现 —— 走的是「无来源」那条（不会触发反击）。
	/// ⚠️ C# 里**可选参数不改变方法签名**，所以 <c>TakeDamage(int, Enemy = null)</c>
	/// 并不实现 <c>IUnit.TakeDamage(int)</c> → 必须显式补一个。
	/// </summary>
	void IUnit.TakeDamage(int damage)
	{
		TakeDamage(damage, null);
	}

	public void Heal(int amount)
	{
		CurrentHealth = Mathf.Min(MaxHealth, CurrentHealth + amount);
	}

	public void AddShield(int amount)
	{
		Shield += amount;
	}

	public void AddStatusEffect(StatusEffect effect)
	{
		// ⚠️ **免疫**（诺缔拉 L3「模糊的梦想」：释放后自身免疫脆弱、虚弱、易伤 1 回合）
		if (effect != null && IsImmuneTo(effect.EffectName))
		{
			GD.Print($"[Immunity] 免疫生效：{effect.EffectName} 没有附加到玩家身上");
			return;
		}

		StatusEffect existing = _statusEffects.Find(e => e.EffectName == effect.EffectName);
		if (existing != null)
		{
			existing.RefreshDuration();
			existing.MergeStacks(effect);   // 同名效果叠加层数（中毒还会把数值也累加）
			return;
		}

		effect.Initialize();
		_statusEffects.Add(effect);
		effect.OnApplyPlayer(this);
	}

	// ==================== 免疫（诺缔拉 L3） ====================

	/// <summary>当前免疫的减益名（区分大小写，按状态对象的 EffectName 比对）</summary>
	private readonly HashSet<string> _immuneDebuffNames = new HashSet<string>();

	/// <summary>免疫还剩几个回合（0 = 不免疫）</summary>
	private int _immunityTurns = 0;

	/// <summary>
	/// **获得免疫** —— 诺缔拉 L3「模糊的梦想」：
	/// 「整装待发」释放后自身免疫脆弱、虚弱、易伤 1 回合。
	/// </summary>
	/// <param name="effectNames">要免疫的状态名</param>
	/// <param name="turns">免疫几个回合</param>
	public void SetImmunity(IEnumerable<string> effectNames, int turns)
	{
		_immuneDebuffNames.Clear();
		if (effectNames != null)
		{
			foreach (string name in effectNames)
			{
				if (!string.IsNullOrEmpty(name)) _immuneDebuffNames.Add(name);
			}
		}

		_immunityTurns = turns > 0 ? turns : 0;

		// 已经挂着的同名减益也一并去掉（「免疫」= 现在没有，之后也不会有）
		foreach (StatusEffect status in _statusEffects.ToArray())
		{
			if (status == null) continue;
			if (!_immuneDebuffNames.Contains(status.EffectName)) continue;
			RemoveStatusEffect(status);
		}

		GD.Print($"[Immunity] 获得免疫（{_immunityTurns} 回合）：{string.Join("、", _immuneDebuffNames)}");
	}

	/// <summary>当前是否免疫某个状态</summary>
	public bool IsImmuneTo(string effectName)
	{
		if (_immunityTurns <= 0) return false;
		if (string.IsNullOrEmpty(effectName)) return false;
		return _immuneDebuffNames.Contains(effectName);
	}

	/// <summary>清掉免疫</summary>
	public void ClearImmunity()
	{
		if (_immunityTurns <= 0 && _immuneDebuffNames.Count == 0) return;
		_immunityTurns = 0;
		_immuneDebuffNames.Clear();
	}

	public void RemoveStatusEffect(StatusEffect effect)
	{
		if (_statusEffects.Remove(effect))
		{
			effect.OnRemovePlayer(this);
		}
	}

	public void ProcessTurnStartEffects()
	{
		foreach (StatusEffect effect in _statusEffects.ToArray())
		{
			effect.OnTurnStartPlayer(this);
		}

		// ⚠️ **免疫倒计时**（诺缔拉 L3）—— 「1 回合」= 到下一个玩家回合开始为止
		if (_immunityTurns > 0)
		{
			_immunityTurns--;
			if (_immunityTurns <= 0)
			{
				GD.Print("[Immunity] 免疫已结束");
				ClearImmunity();
			}
		}
	}

	public void ProcessTurnEndEffects()
	{
		foreach (StatusEffect effect in _statusEffects.ToArray())
		{
			effect.OnTurnEndPlayer(this);
		}
		_statusEffects.RemoveAll(e => e.IsExpired());

		// ⚠️ **临时反击到本回合结束清除**（D68，主人 2026-11-07 拍板）
		ClearTempCounter();
	}

	/// <summary>
	/// **清除队伍里所有角色的临时反击**（D68）——
	/// 主人 2026-11-07 拍板：诺缔拉「高热区禁入」给的「临时反击」**到本回合结束清除**。
	/// </summary>
	private void ClearTempCounter()
	{
		if (TeamPositions == null) return;

		foreach (CharacterPosition pos in TeamPositions)
		{
			if (pos == null) continue;
			pos.ClearTempCounter();
		}
	}

	public int CalculateModifiedDamage(int baseDamage, Enemy attacker)
	{
		int modifiedDamage = baseDamage;
		foreach (StatusEffect effect in _statusEffects)
		{
			modifiedDamage = effect.ModifyDamagePlayer(modifiedDamage, attacker, this);
		}
		return modifiedDamage;
	}

	public float GetHealthPercent()
	{
		return (float)CurrentHealth / MaxHealth;
	}

	public bool IsDead => CurrentHealth <= 0;

	public void ForceRevive(int health)
	{
		CurrentHealth = Mathf.Max(1, health);
	}

	public void UseRage(int amount)
	{
		if (Attributes != null && Attributes.CanUseRage(amount))
		{
			int returnAmount = Attributes.UseRage(amount);
			if (returnAmount > 0)
			{
				GD.Print($"[RageReturn] 怒气回冲：获得 {returnAmount} 点怒气");
			}
		}
	}

	public void AddRage(int amount)
	{
		if (Attributes != null)
		{
			Attributes.AddRage(amount);
		}
	}
}
