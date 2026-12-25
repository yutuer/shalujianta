using Godot;
using System.Collections.Generic;
using FishEatFish.Battle;
using FishEatFish.Battle.Core;
using FishEatFish.Battle.Card;
using FishEatFish.Battle.Effects.Buffs;
using FishEatFish.Battle.CharacterSystem;
using FishEatFish.Battle.EngravingSystem;
using FishEatFish.Battle.Enlighten;
using FishEatFish.Scenes;
using FishEatFish.AI;
using FishEatFish.Shop;
using FishEatFish.UI;

namespace FishEatFish.Scenes
{
    /// <summary>
    /// 战斗管理器 - 核心战斗系统
    /// 功能：管理战斗流程、玩家/敌人状态、卡牌系统、银钥/怒气系统
    /// 初始化顺序：Attacker → Managers → UI → Player → Enemies → Cards → StartBattle
    /// </summary>
    public partial class BattleManager : Node2D
    {
	// ========== 核心战斗数据 ==========
	private Player player;
	private List<Enemy> enemies = new List<Enemy>();
	private int turnCount = 1;

		/// <summary>
		/// 本场战斗已进行的回合数（结算界面要用）
		/// </summary>
		public int TurnCount => turnCount;
	private bool isPlayerTurn = true;

	/// <summary>
	/// **战斗是否已经分出胜负**（幂等守卫）。
	/// `CheckGameOver` 会被多处调用（出牌 / 狂气爆发 / 回合末），同一帧可能连进两次 ——
	/// 不加守卫会导致结束按钮上挂两个处理函数（点一下触发两遍）。
	/// </summary>
	private bool _battleOver = false;

	// ========== UI节点引用 ==========
	private HBoxContainer handContainer;
	private HBoxContainer enemyContainer;
	private HBoxContainer playerStatsContainer;
	private Button endTurnButton;
	private DeckStatusPanel deckStatusPanel;
	private DrawPileViewer drawPileViewer;
	private FishEatFish.UI.CardDetailPanel.CardDetailUI cardDetailUI;
	private Button mapButton;
	private Button keyOrderButton;
	private Button logButton;

	// ========== UI组件 ==========
	private List<EnemyUI> enemyUIs = new List<EnemyUI>();
	private List<CardUI> cardUIs = new List<CardUI>();
	private PlayerStatsUI playerStatsUI;
	private PlayerZoneUI playerZoneUI;

	private BattleLogWindow battleLogWindow;
	private EnemyIntentDisplay intentDisplay;
	private CardLayoutManager cardLayoutManager;
	private EnemyManager enemyManager;
	private ResourceManager resourceManager;

	// ========== CardLayoutManager 节点引用 ==========
	private CardLayoutManager cardLayoutManagerNode;

	// ========== 银钥系统 ==========
	private SilverKeyConfig silverKeyConfig;
	private KeyOrderManager keyOrderManager;
	private int currentSilverKey = 0;
	private bool isKeyOrderSelectionOpen = false;
	public System.Action<int, int> OnSilverKeyChanged;

	// ========== 其他 ==========
	private int hoveredCardIndex = -1;
	private Attacker attacker;

	// ========== 怒气系统 ==========
	private RageManager rageManager;
	private BattleEndRageHandler battleEndRageHandler;
	private List<CharacterPosition> characterPositions = new List<CharacterPosition>();

	// ========== 新增UI组件 ==========
	private SilverKeyProgressIndicator silverKeyProgressIndicator;
	private AttackerDisplayUI attackerDisplayUI;
	private RageDisplayUI rageDisplayUI;
	private KeyOrderSelectionUI keyOrderSelectionUI;
	private KeyOrderDescriptionUI keyOrderDescriptionUI;

	// ==================== 对外只读入口（启灵系统要用） ====================

	/// <summary>玩家（启灵系统要加护盾 / 抽牌 / 拿银钥能量）</summary>
	public Player Player => player;

	/// <summary>敌人列表（启灵系统要给前排敌人造成固定伤害、给全体挂减益）</summary>
	public List<Enemy> Enemies => enemies;

	/// <summary>队伍里的角色位置（启灵系统要读命座等级、记启灵计数）</summary>
	public IReadOnlyList<CharacterPosition> CharacterPositions => characterPositions;

	/// <summary>往战斗日志写一条消息（启灵系统用）</summary>
	public void LogBattle(string message, LogType type = LogType.System)
	{
		AddMessage(message, type);
	}

	/// <summary>
	/// **获得银钥能量**（不是「算力」—— 是银钥那一栏的数）。
	/// 启灵（珈伦 L3 / 克莱门汀 L2）与狂气爆发都要用。
	/// </summary>
	public void AddSilverKeyAmount(int amount)
	{
		if (amount <= 0) return;
		currentSilverKey = Mathf.Min(currentSilverKey + amount, silverKeyConfig.MaxStackSilverKey);
		GD.Print($"[BattleManager] 获得 {amount} 点银钥能量（当前 {currentSilverKey}/{silverKeyConfig.MaxStackSilverKey}）");
		UpdateSilverKeyUI();
	}

	public override void _Ready()
	{
		// ⚠️ **启灵（命座）的银钥能量接收口** —— 狂气爆发执行器拿不到战斗场景 → 走全局接收口
		EnlightenSystem.SilverKeySink = AddSilverKeyAmount;

		InitializeAttacker();
		InitializeManagers();
		InitializeUI();
		InitializePlayer();
		InitializeEnemies();
		InitializeCards();
		StartBattle();
	}

	public override void _ExitTree()
	{
		// 离开战斗 → 摘掉全局接收口（别让下一次战斗收到上一场的银钥）
		EnlightenSystem.SilverKeySink = null;
	}

	/// <summary>
	/// 初始化攻击体和钥令
	/// 优先级：GlobalData.SelectedCharacters > 默认角色
	/// </summary>
	private void InitializeAttacker()
	{
		if (GlobalData.SelectedCharacters != null && GlobalData.SelectedCharacters.Length == 4)
		{
			attacker = new Attacker();
			AddChild(attacker);
			attacker.SetCharacters(GlobalData.SelectedCharacters);
			GD.Print($"Attacker created with characters: {string.Join(", ", System.Array.ConvertAll(GlobalData.SelectedCharacters, c => c.Name))}");
		}
		else
		{
			GD.PrintErr("No valid character selection found! Using default.");
			CharacterDefinition[] defaultChars = new CharacterDefinition[]
			{
				CharacterDefinition.CreatePollux(),
				CharacterDefinition.CreateJialun(),
				CharacterDefinition.CreateSanga(),
				CharacterDefinition.CreateThais()
			};
			attacker = new Attacker();
			AddChild(attacker);
			attacker.SetCharacters(defaultChars);
		}

		if (GlobalData.EquippedKeyOrder != null)
		{
			keyOrderManager = new KeyOrderManager();
			AddChild(keyOrderManager);
			keyOrderManager.EquipKeyOrder(GlobalData.EquippedKeyOrder);
			GD.Print($"KeyOrder equipped: {GlobalData.EquippedKeyOrder.Name}");
		}
	}

	/// <summary>
	/// 初始化各类管理器
	/// 包含：ResourceManager、EnemyManager、RageManager、BattleEndRageHandler
	/// </summary>
	private void InitializeManagers()
	{
		GD.Print("[BattleManager] 开始初始化Manager...");
		resourceManager = new ResourceManager();
		resourceManager.LoadAll();
		GD.Print("[BattleManager] ResourceManager加载完成");

		enemyManager = new EnemyManager();
		silverKeyConfig = SilverKeyConfig.CreateDefault();

		if (keyOrderManager == null)
		{
			keyOrderManager = new KeyOrderManager();
			AddChild(keyOrderManager);
			KeyOrder defaultOrder = KeyOrder.CreateSilverSlash();
			keyOrderManager.EquipKeyOrder(defaultOrder);
			GD.Print("[BattleManager] 默认钥令装备完成");
		}

		rageManager = new RageManager();
		AddChild(rageManager);
		GD.Print("[BattleManager] RageManager初始化完成");

		battleEndRageHandler = new BattleEndRageHandler();
		AddChild(battleEndRageHandler);
		GD.Print("[BattleManager] BattleEndRageHandler初始化完成");
	}

	public override void _Process(double delta)
	{
		int newHoveredIndex = cardLayoutManager.CheckCardHover(
			cardUIs,
			handContainer,
			GetGlobalMousePosition(),
			hoveredCardIndex);

		if (newHoveredIndex != hoveredCardIndex)
		{
			hoveredCardIndex = newHoveredIndex;
		}

		cardLayoutManager.UpdateCardPositions(cardUIs, handContainer, hoveredCardIndex);
	}

	public override void _Input(InputEvent @event)
	{
		if (@event is InputEventMouseButton mouseEvent)
		{
			if (mouseEvent.ButtonIndex == MouseButton.Right && mouseEvent.Pressed)
			{
				TryQuickPlayCard();
			}
		}
	}

	private void TryQuickPlayCard()
	{
		if (hoveredCardIndex >= 0 && hoveredCardIndex < cardUIs.Count)
		{
			CardUI hoveredCard = cardUIs[hoveredCardIndex];
			if (hoveredCard != null && isPlayerTurn && player.CurrentEnergy >= hoveredCard.GetCardData().Cost)
			{
				hoveredCard.Play();
			}
		}
	}

	/// <summary>
	/// 初始化UI节点引用和事件绑定
	/// 关键节点：HandArea、EnemyZone、TopBar、BottomBar
	/// </summary>
	private void InitializeUI()
	{
		GD.Print("[BattleManager] 开始初始化UI...");

		handContainer = GetNodeOrNull<HBoxContainer>("UI/HandArea/HandContainer");
		enemyContainer = GetNodeOrNull<HBoxContainer>("UI/EnemyZone/EnemyContainer");
		playerStatsContainer = GetNodeOrNull<HBoxContainer>("UI/TopBar/PlayerStats");
		endTurnButton = GetNodeOrNull<Button>("UI/BottomBar/EndTurnButton");
		deckStatusPanel = GetNodeOrNull<DeckStatusPanel>("UI/BottomBar/DeckStatusPanel");
		drawPileViewer = GetNodeOrNull<DrawPileViewer>("UI/DrawPileViewer");
	cardDetailUI = GetNodeOrNull<FishEatFish.UI.CardDetailPanel.CardDetailUI>("UI/CardDetailUI");
	if (cardDetailUI == null)
	{
			GD.PrintErr("[BattleManager] 未找到 CardDetailUI 节点，点手牌看不到详情");
	}

		// 抽牌堆图标可点击 → 打开抽牌池查看器（看还剩哪些牌）
		if (deckStatusPanel != null)
		{
			deckStatusPanel.SetDrawPileClickCallback(OnDrawPileIconClicked);
		}
		else
		{
			GD.PrintErr("[BattleManager] 未找到 DeckStatusPanel 节点，右下角牌堆面板不可用");
		}
		mapButton = GetNodeOrNull<Button>("UI/BottomBar/MapButton");
		keyOrderButton = GetNodeOrNull<Button>("UI/BottomBar/KeyOrderButton");
	logButton = GetNodeOrNull<Button>("UI/BottomBar/LogButton");

		if (handContainer == null || enemyContainer == null || endTurnButton == null)
		{
			GD.PrintErr("[BattleManager] 关键UI节点缺失，初始化失败!");
			return;
		}

		GD.Print("[BattleManager] UI节点获取成功");

		// 玩家区：场景里已经是 PlayerZoneUI 组件（带立绘 / 血条 / buff 条 / 钥令徽标）
		playerZoneUI = GetNodeOrNull<PlayerZoneUI>("UI/PlayerZone");
		if (playerZoneUI != null)
		{
			GD.Print("[BattleManager] PlayerZoneUI 从场景节点加载成功");
		}
		else
		{
			GD.PrintErr("[BattleManager] 未找到 UI/PlayerZone 节点");
		}

		cardLayoutManagerNode = GetNodeOrNull<CardLayoutManager>("CardLayoutManager");
		if (cardLayoutManagerNode != null)
		{
			cardLayoutManager = cardLayoutManagerNode;
			GD.Print("[BattleManager] CardLayoutManager 从场景节点加载成功");
		}
		else
		{
			cardLayoutManager = new CardLayoutManager();
			AddChild(cardLayoutManager);
			GD.Print("[BattleManager] CardLayoutManager 创建新实例");
		}

		endTurnButton.Pressed += OnEndTurnPressed;
		mapButton.Pressed += OnMapPressed;

		if (keyOrderButton != null)
		{
			keyOrderButton.Pressed += OnKeyOrderPressed;
			keyOrderButton.Disabled = true;
		}

		// 战斗日志：默认隐藏，点底部「日志」按钮开/关
		if (logButton != null)
		{
			logButton.Pressed += OnLogButtonPressed;
		}

		InitializeNewUIComponents();
		InitializeBattleLogWindow();
		GD.Print("[BattleManager] UI初始化完成");
	}

	/// <summary>
	/// 初始化新增的UI组件
	/// 包含：银钥进度指示器、攻击体显示UI、怒气显示UI、钥令选择UI
	/// 支持从.tscn场景文件加载，也支持代码创建fallback
	/// </summary>
	private void InitializeNewUIComponents()
	{
		GD.Print("[BattleManager] 开始初始化新UI组件...");

		// 各组件的**位置全部由 .tscn 的锚定容器决定**，
		// 代码里不再写死坐标（之前散落着 new Vector2(200,10) / (20,150) / (50,400)，
		// 元素会随内容长度漂移，是「画面乱」的主因）。
		var teamSlot = GetNodeOrNull<Control>("UI/TopBar/TeamSlot");
		// 银钥进度环不再放在顶部 —— 银钥数挪到**左下角玩家区**的钥令徽标旁（信息只留一处）
		silverKeyProgressIndicator = null;

		if (teamSlot != null)
		{
			attackerDisplayUI = LoadUIComponent<AttackerDisplayUI>(
				"res://Scenes/UI/AttackerDisplayUI.tscn",
				() => new AttackerDisplayUI(),
				teamSlot
			);
			if (attackerDisplayUI != null)
			{
				if (attacker != null)
				{
					attackerDisplayUI.SetAttacker(attacker);
				}
				// 点击角色槽位释放狂气爆发（怒气满时才可点）
				attackerDisplayUI.SetUltimateClickCallback(OnUltimateSlotClicked);
			}
			GD.Print("[BattleManager] 攻击体角色显示UI初始化成功");
		}

		InitializeCharacterPositions();
		GD.Print("[BattleManager] 角色位置初始化完成");

		// 怒气条已经画在顶部头像的圆环上（CharacterSlotUI），
		// 旧的左上角「怒气值 0/100」文字条是重复信息 —— 不再实例化。
		rageDisplayUI = null;

		keyOrderSelectionUI = LoadUIComponent<KeyOrderSelectionUI>(
			"res://Scenes/UI/KeyOrderSelectionUI.tscn",
			() => new KeyOrderSelectionUI(),
			GetNode<CanvasLayer>("UI")
		);
		GD.Print("[BattleManager] 钥令选择UI初始化成功");

		keyOrderDescriptionUI = LoadUIComponent<KeyOrderDescriptionUI>(
			"res://Scenes/UI/KeyOrderDescriptionUI.tscn",
			() => new KeyOrderDescriptionUI(),
			GetNode<CanvasLayer>("UI")
		);
		GD.Print("[BattleManager] 钥令说明UI初始化成功");
	}

	/// <summary>
	/// 点击角色槽位 → 尝试释放该角色的狂气爆发（tasks.md 1.4.2 / 1.4.3）。
	/// </summary>
	/// <param name="slotIndex">槽位索引 0~3</param>
	private void OnUltimateSlotClicked(int slotIndex)
	{
		GD.Print($"[BattleManager] OnUltimateSlotClicked called: slot={slotIndex}");

		if (rageManager == null || !isPlayerTurn) return;
		if (slotIndex < 0 || slotIndex >= characterPositions.Count) return;

		CharacterPosition position = characterPositions[slotIndex];
		if (position == null || !position.CanUseUltimate())
		{
			AddMessage("怒气不足，无法释放狂气爆发!", LogType.System);
			return;
		}

		bool released = rageManager.UseUltimate(slotIndex, player, enemies.ToArray());
		if (!released)
		{
			AddMessage("狂气爆发释放失败!", LogType.System);
			return;
		}

		// 释放动画 + 表现刷新
		position.PlayUltimateAnimation(player, enemies.ToArray());
		AddMessage($"{position.Character?.Name ?? "角色"} 释放了狂气爆发！", LogType.System);

		// 把**实际执行摘要**也显示出来 —— 玩家必须知道狂气爆发到底做了什么，
		// 尤其是「手牌已满（10/10），未能获得「圣心」」这种**没拿到东西**的提示
		// （2026-10-27 主人要求：手牌满了要明确告诉玩家）。
		UltimateSkill usedSkill = GetUsedUltimate(position);
		string ultimateDetail = usedSkill?.LastExecuteSummary ?? "";
		if (!string.IsNullOrEmpty(ultimateDetail))
		{
			AddMessage(ultimateDetail, LogType.System);
		}

		// ⚠️ 「衍生卡没拿到」必须让玩家**看见** —— 战斗日志窗口默认是折叠的，
		//    只写进日志等于没提示 → 把窗口弹出来。
		if (usedSkill != null && usedSkill.LastAddCardToHandFailed)
		{
			battleLogWindow?.ShowWindow();
		}

		UpdateRageDisplay();
		UpdateUI();
		UpdateEnemyUI();
		UpdateBuffDebuffDisplay();
		UpdateEnemyStatusIcons();

		// ⚠️ 必须刷新手牌：**狂气爆发会往手里塞衍生卡**
		// （波吕克斯「无罪的圣裁」→ 1 张「圣心」；珈伦「客官请慢用！」→ 1 张「奇妙料理」）。
		// `UpdateUI()` 只更新血条 / 怒气 / 牌堆计数，**不重建手牌** ——
		// 不补这一句，新卡就躺在 `player.Hand` 里但界面上看不见（直到下一次出牌才刷新）。
		UpdateHandUI();

		CheckGameOver();
		GD.Print($"[BattleManager] OnUltimateSlotClicked completed: slot={slotIndex}");
	}

	/// <summary>
	/// 取该角色**刚释放的狂气爆发**的数据（含执行摘要）。
	///
	/// 摘要由 <c>UltimateExecutor</c> 按实际结算生成（不是说明文本）——
	/// 说明里写着的机制没实现时，日志不能说假话。
	/// 返回 null 表示拿不到（没有狂气爆发数据）。
	/// </summary>
	private UltimateSkill GetUsedUltimate(CharacterPosition position)
	{
		if (position?.Character == null) return null;

		string skillId = position.Character.UltimateSkillId;
		if (string.IsNullOrEmpty(skillId)) return null;

		UltimateSkill skill = UltimateSkill.GetUltimateById(skillId);
		if (skill == null)
		{
			GD.PrintErr($"[BattleManager] 找不到狂气爆发数据：{skillId}");
			return null;
		}

		return skill;
	}

	/// <summary>
	/// 战斗日志默认隐藏，点底部「日志」按钮切换开/关。
	/// </summary>
	private void OnLogButtonPressed()
	{
		GD.Print("[BattleManager] OnLogButtonPressed called");
		battleLogWindow?.ToggleWindow();
		GD.Print("[BattleManager] OnLogButtonPressed completed");
	}

	/// <summary>
	/// 通用UI组件加载方法
	/// 优先从.tscn场景文件加载，如果失败则使用代码创建
	/// </summary>
	private T LoadUIComponent<T>(string scenePath, System.Func<T> fallbackCreator, Node parent) where T : Control
	{
		try
		{
			if (ResourceLoader.Exists(scenePath))
			{
				var packedScene = ResourceLoader.Load<PackedScene>(scenePath);
				if (packedScene != null)
				{
					var instance = packedScene.Instantiate<T>();
					if (instance != null)
					{
						parent.AddChild(instance);
						GD.Print($"[BattleManager] 从场景加载: {scenePath}");
						return instance;
					}
				}
			}

			GD.Print($"[BattleManager] 场景加载失败，使用代码创建: {scenePath}");
		}
		catch (System.Exception ex)
		{
			GD.PrintErr($"[BattleManager] 加载场景异常: {scenePath}, {ex.Message}");
		}

		var fallback = fallbackCreator();
		if (fallback != null)
		{
			parent.AddChild(fallback);
		}
		return fallback;
	}

	/// <summary>
	/// 初始化角色位置并注册到怒气管理器
	/// 创建4个CharacterPosition实例并绑定到attacker的角色
	/// </summary>
	private void InitializeCharacterPositions()
	{
		characterPositions.Clear();
		if (attacker != null && attacker.Characters != null)
		{
			for (int i = 0; i < 4 && i < attacker.Characters.Length; i++)
			{
				CharacterPosition pos = new CharacterPosition();
				pos.PositionIndex = i;
				pos.Character = attacker.Characters[i];
				AddChild(pos);
				characterPositions.Add(pos);
				rageManager.RegisterCharacterPosition(pos);

				if (rageDisplayUI != null && attacker.Characters[i] != null)
				{
					Color charColor = new Color(1f, 0.9f, 0.7f);
					rageDisplayUI.SetCharacterInfo(i, attacker.Characters[i].Name, charColor);
				}
			}
		}

		UpdateRageDisplay();
		GD.Print($"[BattleManager] 角色位置初始化完成，共{characterPositions.Count}个角色");
	}

	private void InitializeBattleLogWindow()
	{
		battleLogWindow = resourceManager.BattleLogScene.Instantiate<BattleLogWindow>();
		GetNode<CanvasLayer>("UI").AddChild(battleLogWindow);
		intentDisplay = new EnemyIntentDisplay();
	}

	/// <summary>
	/// **死亡抵抗触发的回调**（启灵：菲茵特 L3「爱之摇篮」）。
	/// </summary>
	private void OnDeathResistanceTriggered(Player triggeredPlayer)
	{
		foreach (CharacterPosition pos in characterPositions)
		{
			if (pos == null) continue;
			EnlightenSystem.OnDeathResistanceTriggered(this, pos);
		}
	}

	/// <summary>
	/// 初始化玩家
	/// 属性来源：attacker（攻击体）或默认值
	/// </summary>
	private void InitializePlayer()
	{
		GD.Print("[BattleManager] 开始初始化Player...");
		player = new Player();
		AddChild(player);

		if (attacker != null)
		{
			player.MaxHealth = attacker.TotalHealth;
			player.MaxEnergy = attacker.TotalEnergy;
			player.DrawCount = attacker.TotalDrawCount;
			player.Class = "攻击者";

			// ⚠️ **D66**：死亡抵抗是**队伍里所有角色的总和值**（主人 2026-11-07 口径），
			// 而玩家是整队合并成的一个 Player → 必须把队伍挂到 Player 上，
			// 死亡抵抗的判定点（Player.TakeDamage）才知道该算谁的总和。
			player.TeamCharacters = attacker.Characters;

			// ⚠️ **D68 反击**：反击是**角色身上的 buff**（层数存在 CharacterPosition 上），
			// 玩家是整队合并成的一个 Player → 必须把队伍的角色位置也挂上去，
			// 队伍受一次伤害时才知道该算哪些角色的反击总和。
			player.TeamPositions = characterPositions;

			GD.Print($"[BattleManager] 使用Attacker属性: HP={player.MaxHealth}, Energy={player.MaxEnergy}, Draw={player.DrawCount}");
		}
		else
		{
			player.MaxHealth = 100;
			player.MaxEnergy = 3;
			player.DrawCount = 5;
			GD.Print("[BattleManager] 使用默认Player属性");
		}

		player.CurrentHealth = player.MaxHealth;

		// ⚠️ **启灵（命座）：死亡抵抗触发的回调**（菲茵特 L3「爱之摇篮」——
		//   每次触发死亡抵抗时，对前排敌人造成 100% 反击的固定伤害）
		player.OnDeathResistanceTriggered = OnDeathResistanceTriggered;

		// 带着地图上的当前血量进战斗（血量在地图与战斗之间是同一份）
		BattleTransitionManager transitionManager = BattleTransitionManager.Instance;
		if (transitionManager != null && transitionManager.HasSavedMap)
		{
			float carriedHealth = transitionManager.GetSavedPlayerHealth();
			if (carriedHealth > 0f)
			{
				player.CurrentHealth = (int)Mathf.Min(carriedHealth, player.MaxHealth);
				GD.Print($"[BattleManager] 携带地图血量进入战斗: {player.CurrentHealth}/{player.MaxHealth}");
			}
		}

		player.MaxHandSize = 10;
		GD.Print("[BattleManager] Player初始化完成");
	}

	/// <summary>
	/// 初始化敌人
	/// 敌人组合由地图上的战斗格子决定（普通 / 精英 / BOSS），配置见 Data/enemies.json
	/// </summary>
	private void InitializeEnemies()
	{
		GD.Print("[BattleManager] 开始初始化敌人...");
		ClearEnemyUI();
		ClearEnemies();

		string waveKey = ResolveEnemyWaveKey();
		List<Enemy> waveEnemies = EnemyConfigLoader.CreateEnemies(waveKey);

		if (waveEnemies.Count == 0)
		{
			GD.PrintErr($"[BattleManager] 波次 '{waveKey}' 没有配置敌人，回退到默认阵容");
			AddEnemy("守卫 A", 54, 8, 0, "balanced", 2);
			AddEnemy("精锐 B", 50, 10, 1, "aggressive", 1);
			AddEnemy("背信 C", 38, 6, 2, "defensive", 0);
		}
		else
		{
			foreach (Enemy enemy in waveEnemies)
			{
				enemies.Add(enemy);
				AddChild(enemy);
				CreateEnemyUI(enemy);
				GD.Print($"[BattleManager] 创建敌人: {enemy.EnemyName} HP={enemy.MaxHealth} ATK={enemy.Attack} DEF={enemy.Defense} 行为={enemy.Behavior}");
			}
		}

		enemyManager.SetEnemies(enemies);
		GD.Print($"[BattleManager] 敌人初始化完成，共{enemies.Count}个敌人 (波次: {waveKey})");
	}

	/// <summary>
	/// 解析本次战斗使用的敌人波次键
	/// 优先取地图战斗格子指定的配置，没有则用普通波次
	/// </summary>
	private string ResolveEnemyWaveKey()
	{
		BattleTransitionManager transitionManager = BattleTransitionManager.Instance;
		if (transitionManager != null && !string.IsNullOrEmpty(transitionManager.CurrentEnemyConfig))
		{
			GD.Print($"[BattleManager] 使用地图指定的敌人波次: {transitionManager.CurrentEnemyConfig}");
			return transitionManager.CurrentEnemyConfig;
		}

		GD.Print("[BattleManager] 未指定敌人波次，回退到 normal_wave");
		return "normal_wave";
	}

	private void ClearEnemies()
	{
		foreach (Enemy enemy in enemies)
		{
			if (enemy != null)
			{
				enemy.QueueFree();
			}
		}
		enemies.Clear();
	}

	private void AddEnemy(string name, int maxHealth, int attack, int position, string behavior = "aggressive", int defense = 0, bool isElite = false, bool isBoss = false)
	{
		Enemy enemy = new Enemy
		{
			EnemyName = name,
			MaxHealth = maxHealth,
			CurrentHealth = maxHealth,
			Attack = attack,
			Defense = defense,
			Position = position,
			Behavior = behavior,
			IsElite = isElite,
			IsBoss = isBoss
		};
		enemies.Add(enemy);
		AddChild(enemy);
		CreateEnemyUI(enemy);
	}

	private void CreateEnemyUI(Enemy enemy)
	{
		if (enemyContainer == null)
		{
			GD.PrintErr("[BattleManager] enemyContainer为null，无法创建敌人UI!");
			return;
		}

		EnemyUI enemyUI = resourceManager.EnemyScene.Instantiate<EnemyUI>();
		enemyUI.Setup(enemy);
		enemyUI.SetSprite(ResolveEnemyPortrait(enemy));
		enemyContainer.AddChild(enemyUI);
		enemyUIs.Add(enemyUI);
		GD.Print($"[BattleManager] 创建敌人UI: {enemy.EnemyName}");
	}

	/// <summary>
	/// 敌人类型 → 立绘资源路径（程序化占位；找不到就退回通用贴图）
	/// </summary>
	private static readonly System.Collections.Generic.Dictionary<string, string> EnemyPortraits =
		new System.Collections.Generic.Dictionary<string, string>
		{
			{ "守卫", "res://Assets/Portraits/enemy_guard.svg" },
			{ "游兵", "res://Assets/Portraits/enemy_raider.svg" },
			{ "斥候", "res://Assets/Portraits/enemy_scout.svg" },
			{ "精锐·虎", "res://Assets/Portraits/enemy_elite_tiger.svg" },
			{ "精锐·蛇", "res://Assets/Portraits/enemy_elite_snake.svg" },
			{ "千夜之主", "res://Assets/Portraits/enemy_boss.svg" }
		};

	/// <summary>
	/// 取敌人立绘（没有专属立绘时退回通用贴图）
	/// </summary>
	private Texture2D ResolveEnemyPortrait(Enemy enemy)
	{
		if (enemy != null)
		{
			string path;
			if (EnemyPortraits.TryGetValue(enemy.EnemyName, out path) && ResourceLoader.Exists(path))
			{
				Texture2D portrait = ResourceLoader.Load<Texture2D>(path);
				if (portrait != null) return portrait;
			}
		}
		return resourceManager.EnemyTexture;
	}

	private void ClearEnemyUI()
	{
		foreach (EnemyUI ui in enemyUIs)
		{
			ui.QueueFree();
		}
		enemyUIs.Clear();
	}

	/// <summary>
	/// 初始化卡组
	/// 卡组来源：attacker.GetTeamDeck() 或 CardConfigLoader
	/// </summary>
	private void InitializeCards()
	{
		GD.Print("[BattleManager] 开始初始化卡牌...");
		if (player == null)
		{
			GD.PrintErr("[BattleManager] Player为null，无法初始化卡牌!");
			return;
		}

		if (attacker != null)
		{
			player.Deck = attacker.GetTeamDeck();
			GD.Print($"[BattleManager] 使用Attacker卡组，共{player.Deck.Count}张牌");
		}
		else
		{
			CardConfigLoader.LoadCards();
			player.Deck = CardConfigLoader.CreateDeck();
			GD.Print($"[BattleManager] 使用默认卡组，共{player.Deck.Count}张牌");
		}

		foreach (var card in player.Deck)
		{
			// ⚠️ 打印**最终数值**（百分比口径），不要打印 card.Damage ——
			// 百分比化之后 card.Damage 恒为 0，日志会误导成「所有卡都没伤害」。
			GD.Print($"  [Card] {card.Name} ({card.CardId}), Cost: {card.Cost}, 伤害: {card.GetFinalDamage(card.LinkedAttributes)}, 护盾: {card.GetFinalShield(card.LinkedAttributes)}");
		}

		player.ShuffleDeck();

		// 刻印回填：卡组每场战斗都重新 new 出来，不回填就等于「上回合刻的印」全丢了
		EngravingManager engravingManager = EngravingManager.Instance;
		if (engravingManager != null)
		{
			int engravedCount = engravingManager.ApplyToDeck(player.Deck);
			GD.Print($"[BattleManager] 刻印回填完成: {engravedCount} 张卡带刻印");
		}

		GD.Print("[BattleManager] 卡牌初始化完成");
	}

	/// <summary>
	/// 刷新战斗中的 Buff / Debuff 图标层（角色区下方那排）。
	/// 玩家侧的状态条在 PlayerZone 里（血条下方那排图标）。
	/// </summary>
	private void UpdateBuffDebuffDisplay()
	{
		if (playerZoneUI == null) return;
		playerZoneUI.SetStatus(BuildPlayerStatusList());
	}

	/// <summary>
	/// **玩家侧状态列表** = 玩家身上的状态 + **角色身上的罪印**。
	///
	/// ⚠️ 罪印是**角色身上的 buff**（主人 2026-10-25 23:38 拍板：
	/// 「罪印打出后, 就是记在玩家身上了, 以buff的形式存在。」）——
	/// 但队伍里可能有 4 个角色，罪印只属于**打出它的那个角色**（波吕克斯），
	/// 所以这里从角色位置取，**不是**塞进 <c>player.StatusEffects</c>（那是「玩家」的）。
	/// </summary>
	private List<StatusEffect> BuildPlayerStatusList()
	{
		List<StatusEffect> list = new List<StatusEffect>();
		if (player?.StatusEffects != null) list.AddRange(player.StatusEffects);

		foreach (CharacterPosition pos in characterPositions)
		{
			if (pos == null) continue;
			StatusEffect sinMark = pos.GetSinMarkStatus();
			if (sinMark != null) list.Add(sinMark);

			// ⚠️ **D68 反击**：和罪印一样挂在**角色**身上 → 从角色位置取
			StatusEffect counter = pos.GetCounterStatus();
			if (counter != null) list.Add(counter);
		}

		return list;
	}

	/// <summary>
	/// 刷新敌人身上的 Buff / Debuff 图标（敌人血条下方那排）。
	/// </summary>
	private void UpdateEnemyStatusIcons()
	{
		for (int i = 0; i < enemies.Count && i < enemyUIs.Count; i++)
		{
			if (enemyUIs[i] == null || enemies[i] == null) continue;
			enemyUIs[i].UpdateStatusIcons(enemies[i].StatusEffects);
		}
	}

	private void StartBattle()
	{
		GD.Print("[BattleManager] ========== 战斗开始 ==========");

		// ⚠️ **D66**：死亡抵抗的**战斗级**状态在这场战斗开始时重置
		// （「本场战斗中是否触发过」「本场战斗的衰减率」），
		// 而**调查级**状态（两个乘区 + 累计加成）**跨战斗保留**（「持续到调查结束」）。
		GlobalData.DeathResistance?.OnBattleStart();

		battleEndRageHandler?.OnBattleStart();
		AddMessage("战斗开始!", LogType.System);

		// ⚠️ **启灵（命座）的战斗开始效果** ——
		//   波吕克斯 L1「持灯神使」（置入 1 张「圣心」）、卡斯托尔 L1「囚于地底之鸟」（置入 1 张「黑羽」）
		EnlightenSystem.OnBattleStart(this);

		StartTurn();
	}

	private void StartTurn()
	{
		UpdateBuffDebuffDisplay();

		AddMessage($"第 {turnCount} 回合开始", LogType.System);

		isPlayerTurn = true;
		player.StartTurn();
		player.Shield = 0;

		keyOrderManager.ResetTurnUsage();

		// ⚠️ **启灵（命座）的回合开始效果** ——
		//   清「本回合」计数 + 兑现温柯尔 L2 的「下回合护盾」
		EnlightenSystem.OnTurnStart(this);

		UpdateUI();
		UpdateHandUI();
		UpdateEnemyUI();
		UpdateSilverKeyUI();

		endTurnButton.Text = "结束回合";
		endTurnButton.Disabled = false;
	}

	private void EndTurn()
	{
		if (!isPlayerTurn) return;

		battleEndRageHandler?.OnTurnEnd(turnCount);

		// ⚠️ **启灵（命座）的回合结束效果** ——
		//   图鲁 L3 / 墨菲 L3（+5 狂气）、凯刻斯 L3（回复体质 7.5%）
		EnlightenSystem.OnTurnEnd(this);

		AddMessage("玩家结束了回合", LogType.System);
		endTurnButton.Disabled = true;

		// 保留叠层的回合末结算（要在弃牌之前 —— 弃牌会把「没被保留」的卡丢掉）
		ProcessRetainStacks();

		// 玩家身上的回合末效果（持续时间递减等）—— 以前也漏了
		player?.ProcessTurnEndEffects();

		player.DiscardHand();
		isPlayerTurn = false;

		// **弃牌阶段后**：灵知觉醒登记的持续层数效果（罪印）——
		// 照参考游戏《终末前夜 Morimens》—— 波吕克斯「净世之路」：
		// 「⚠灵知觉醒：打出时和**弃牌阶段后**获得 3 层 ✕罪印，每有 1 张手牌额外获得 1 层 ✕罪印。」
		// （「打出时」那一次由效果列表自己结算；这里执行的是「弃牌阶段后」每回合那一次）
		ProcessAwakeningDiscardPhaseEffects();

		CallDeferred(nameof(EnemyTurn));
	}

	/// <summary>
	/// **弃牌阶段后**结算灵知觉醒登记的层数效果（罪印）。
	///
	/// 照参考游戏《终末前夜 Morimens》—— 波吕克斯「净世之路」：
	/// 「⚠灵知觉醒：打出时和**弃牌阶段后**获得 3 层 ✕罪印，每有 1 张手牌额外获得 1 层 ✕罪印。」
	///
	/// 层数 = 「基础层数 + **当时手牌数** × 每手牌层数」（主人 2026-10-25 23:58 拍板，**不设上限**）。
	/// ⚠️ 「当时手牌数」= 弃牌阶段之后剩下的手牌（没被保留的已经进弃牌堆了）。
	/// </summary>
	private void ProcessAwakeningDiscardPhaseEffects()
	{
		if (player == null) return;

		foreach (CharacterPosition pos in characterPositions)
		{
			if (pos == null || !pos.AwakeningActive) continue;

			foreach (AwakeningStackSpec spec in pos.AwakeningDiscardStacks)
			{
				if (spec == null) continue;

				int count = spec.Count + spec.CountPerHand * player.Hand.Count;
				if (count <= 0) continue;

				pos.AddStack(spec.StackId, count);
				GD.Print($"[Awakening] 弃牌阶段后：{pos.Character?.Name ?? "角色"} 获得 {count} 层{CardStackIds.DisplayName(spec.StackId)}（当时手牌数 {player.Hand.Count}，当前 {pos.GetStack(spec.StackId)} 层）");
				AddMessage($"弃牌阶段后：{pos.Character?.Name ?? "角色"} 获得 {count} 层{CardStackIds.DisplayName(spec.StackId)}（当前 {pos.GetStack(spec.StackId)} 层）", LogType.System);
			}
		}
	}

	/// <summary>
	/// **保留叠层的回合末结算**（珈伦「静默守望」）。
	///
	/// 照参考游戏《终末前夜 Morimens》：「回合结束时若在手中，算力消耗提高 1，
	/// 回复生命和护盾翻倍。最多叠加 2 次。」
	///
	/// → 每次回合结束、这张卡**还在手里** → 叠 1 层：
	///   算力消耗 +1（`Cost` 重算），回复与护盾的倍率变成 2^层数。
	/// </summary>
	private void ProcessRetainStacks()
	{
		if (player == null) return;

		foreach (Card card in player.Hand)
		{
			if (card == null) continue;

			CardEffect effect = card.FindEffect(CardEffectType.RetainStack);
			if (effect == null || effect.RetainStackMax <= 0) continue;

			// ⚠️ **启灵（命座）**：珈伦 L1「女仆守则」——「静默守望」最大可叠加次数提高至 3
			int maxStack = EnlightenSystem.GetRetainStackMax(card, effect);
			if (card.RetainStackCount >= maxStack) continue;

			card.RetainStackCount++;
			card.RecalcCost();

			AddMessage($"「{card.Name}」留在手中，算力消耗提高到 {card.Cost}，回复生命和护盾翻倍（叠加 {card.RetainStackCount}/{maxStack}）", LogType.System);
		}
	}

	private void EnemyTurn()
	{
		AddMessage("敌人回合", LogType.Enemy);

		List<Enemy> living = enemyManager.GetLivingEnemies();

		// 回合开始：结算敌人身上的「回合开始」效果（持续时间刷新等）
		foreach (Enemy enemy in living)
		{
			if (enemy == null || enemy.IsDead) continue;
			enemy.ProcessTurnStartEffects();
		}

		foreach (Enemy enemy in living)
		{
			enemy.PerformAction(player, enemies);
			AIAction action = enemy.CurrentAction;
			if (action != null)
			{
				if (action.Type == AIActionType.Attack)
				{
					battleEndRageHandler?.OnPlayerDamaged(enemy.Attack);
				}

				string actionDesc = action.Type switch
				{
					AIActionType.Attack => $"攻击了你，造成 {enemy.Attack} 点伤害",
					AIActionType.Defend => $"增加了 {action.Value} 点防御",
					AIActionType.Buff => $"增加了 {action.Value} 点攻击",
					AIActionType.Heal => $"恢复了 {action.Value} 点生命",
					_ => "采取了行动"
				};
				AddMessage($"{enemy.EnemyName} {actionDesc}", LogType.Damage);
			}
		}

		// ⚠️ **回合末结算**（2026-10-25 D54 补上）——
		// 这一步以前**从来没跑过**：`TurnManager` 里有 `ProcessEnemyTurnEndEffects()`，
		// 但那个类**从没被实例化**（死代码），真实回合流程在 BattleManager 里，
		// 而这里漏了调用 → 敌人身上的回合末效果全是死的：
		//   - 中毒「回合结束时受到等量层数的伤害」→ **从来没掉过血**
		//   - 出血 / 虚弱（回合结束时移除 1 层）→ 层数从来不减
		// 现在按参考游戏的口径：回合结束 → 扣血、减层。
		foreach (Enemy enemy in living)
		{
			if (enemy == null || enemy.IsDead) continue;
			enemy.ProcessTurnEndEffects();
		}

		UpdateUI();
		UpdateEnemyUI();
		UpdateBuffDebuffDisplay();
		UpdateEnemyStatusIcons();

		if (CheckGameOver())
		{
			return;
		}

		turnCount++;
		CallDeferred(nameof(StartTurn));
	}

	private bool CheckGameOver()
	{
		if (player.CurrentHealth <= 0)
		{
			if (_battleOver) return true;
			_battleOver = true;

			battleEndRageHandler?.OnBattleEnd(false, player.CurrentHealth, player.MaxHealth);
			ProcessPostBattleRage(false);
			AddMessage("你输掉了战斗!", LogType.System);
			endTurnButton.Text = "重新开始";
			endTurnButton.Disabled = false;
			endTurnButton.Pressed -= OnEndTurnPressed;
			endTurnButton.Pressed += OnRestartPressed;
			return true;
		}

		if (!enemyManager.HasLivingEnemies())
		{
			// ⚠️ **幂等守卫**（2026-10-25 D54 补）：`CheckGameOver` 会被**多处**调用
			// （出牌结算 / 释放狂气爆发 / 回合末），同一帧里可能连着进两次。
			// 第二次进来时 `Pressed -= OnEndTurnPressed` 会报「disconnect a nonexistent connection」，
			// `Pressed += OnNextLevelPressed` 会报「already connected」——
			// 结果按钮上可能挂着**两个**处理函数，点一下触发两遍。
			if (_battleOver) return true;
			_battleOver = true;

			battleEndRageHandler?.OnBattleEnd(true, player.CurrentHealth, player.MaxHealth);
			ProcessPostBattleRage(true);

			// 战斗胜利：把剩余血量写回地图存档（战败不写回，战斗会重开，血量保持战前值）
			BattleTransitionManager.Instance?.UpdateSavedPlayerHealth(player.CurrentHealth);

			AddMessage("你赢得了战斗!", LogType.System);
			endTurnButton.Text = "下一关";
			endTurnButton.Disabled = false;
			endTurnButton.Pressed -= OnEndTurnPressed;
			endTurnButton.Pressed += OnNextLevelPressed;
			return true;
		}

		return false;
	}

	private Enemy ResolveCardTarget(Card card)
	{
		return enemyManager.ResolveTarget(card.Target, card.TargetPosition);
	}

	/// <summary>
	/// 组装**效果执行上下文** —— 引擎要用的玩家 / 敌人 / 属性 / 怒气目标 / 目标解析 / 日志。
	/// </summary>
	private CardEffectContext BuildEffectContext(Card card)
	{
		return new CardEffectContext
		{
			Player = player,
			Enemies = enemyManager != null ? enemyManager.GetLivingEnemies() : new List<Enemy>(),
			Card = card,
			Attributes = card.LinkedAttributes,
			RageTarget = ResolveRageTarget(card),
			ResolveEnemyTarget = ResolveCardTarget,
			Log = AddMessage,
			// ⚠️ 启灵（命座）要用战斗场景（拿敌人列表、加银钥能量、写日志）
			BattleManager = this,
			AddSilverKeyEnergy = AddSilverKeyAmount
		};
	}

	/// <summary>
	/// 找出这张卡属于哪个角色（**怒气发给谁**）。
	/// 找不到就回退到第一个角色位置。
	/// </summary>
	private CharacterPosition ResolveRageTarget(Card card)
	{
		if (rageManager == null || characterPositions.Count == 0) return null;

		CharacterPosition targetPosition = null;

		// ⚠️ **运行时置入的衍生卡**（「圣心」「奇妙料理」）不在卡组映射里 ——
		//   靠卡上记的归属找角色。**必须先查这一条**：
		//   否则它会掉到「第一个角色位置」上 → 罪印加错人（罪印必须加在**波吕克斯**身上）。
		if (card != null && attacker != null && !string.IsNullOrEmpty(card.OwnerCharacterId))
		{
			for (int i = 0; i < attacker.Characters.Length && i < characterPositions.Count; i++)
			{
				if (attacker.Characters[i]?.CharacterId == card.OwnerCharacterId)
				{
					targetPosition = characterPositions[i];
					break;
				}
			}
		}

		if (targetPosition == null && attacker != null && attacker.GetCharacterByCard(card) != null)
		{
			var character = attacker.GetCharacterByCard(card);
			for (int i = 0; i < attacker.Characters.Length; i++)
			{
				if (attacker.Characters[i] == character && i < characterPositions.Count)
				{
					targetPosition = characterPositions[i];
					break;
				}
			}
		}

		if (targetPosition == null && characterPositions.Count > 0)
		{
			targetPosition = characterPositions[0];
		}

		return targetPosition;
	}
	private void UpdateUI()
	{
		if (playerStatsUI == null)
		{
			playerStatsUI = resourceManager.PlayerStatsScene.Instantiate<PlayerStatsUI>();
			playerStatsContainer.AddChild(playerStatsUI);
		}
		playerStatsUI.Setup(player, turnCount);
		if (playerZoneUI != null)
		{
			playerZoneUI.Setup(player);
		}
		// 右下角牌堆面板：手牌 x/x + 抽牌堆张数 + 弃牌堆张数（对照参考图 R-08 右下角）
		if (deckStatusPanel != null && player != null)
		{
			deckStatusPanel.Setup(player.Hand.Count, player.MaxHandSize, player.Deck.Count, player.DiscardPile.Count);
		}

		UpdateRageDisplay();
	}

	/// <summary>
	/// 右下角**抽牌堆图标被点击**：打开抽牌池查看器，列出抽牌池里还剩哪些牌。
	/// （对照参考图 R-08 右下角：点牌堆图标能看剩余卡牌）
	/// </summary>
	private void OnDrawPileIconClicked()
	{
		GD.Print("[BattleManager] OnDrawPileIconClicked called");

		if (drawPileViewer == null)
		{
			GD.PrintErr("[BattleManager] 未找到 DrawPileViewer 节点，无法显示抽牌池");
			return;
		}
		if (player == null)
		{
			GD.PrintErr("[BattleManager] player 为空，无法显示抽牌池");
			return;
		}

		drawPileViewer.ShowCards(player.Deck);
		GD.Print("[BattleManager] OnDrawPileIconClicked completed");
	}

	/// <summary>
	/// 敌人这一回合**预告**要对玩家造成的总伤害。
	/// 显示在玩家血条上：紧跟绿条的深红段 + 下面的「-XXX」（对照参考图 R-08）。
	/// </summary>
	private int GetPredictedIncomingDamage()
	{
		if (intentDisplay == null || player == null) return 0;

		int total = 0;
		foreach (Enemy enemy in enemies)
		{
			if (enemy == null || enemy.IsDead) continue;

			AIAction predicted = intentDisplay.PredictEnemyAction(enemy, player, enemies);
			if (predicted != null && predicted.Type == AIActionType.Attack)
			{
				total += Mathf.Max(0, predicted.Value);
			}
		}
		return total;
	}

	private void UpdateEnemyUI()
	{
		for (int i = 0; i < enemies.Count && i < enemyUIs.Count; i++)
		{
			enemyUIs[i].UpdateHealth();
			Enemy enemy = enemies[i];
			if (!enemy.IsDead && intentDisplay != null)
			{
				AIAction predictedAction = intentDisplay.PredictEnemyAction(enemy, player, enemies);
				if (predictedAction != null)
				{
					enemyUIs[i].UpdateIntent(predictedAction.Type, predictedAction.Value);
				}
			}
		}

		// 敌人这一回合预告要打掉的血 → 反映到玩家血条上（深红段 + 「-XXX」）
		playerZoneUI?.SetIncomingDamage(GetPredictedIncomingDamage());
	}

	/// <summary>
	/// 更新怒气显示
	/// 同步RageManager的怒气值到UI组件
	/// </summary>
	private void UpdateRageDisplay()
	{
		if (characterPositions.Count == 0) return;

		for (int i = 0; i < characterPositions.Count; i++)
		{
			if (characterPositions[i] != null)
			{
				bool canUse = characterPositions[i].CanUseUltimate();
				attackerDisplayUI?.UpdateCharacterStatus(i, characterPositions[i].CurrentRage, canUse);
			}
		}
	}

	/// <summary>
	/// 处理战斗后的怒气获取
	/// 算法：BattleEndRageHandler计算 → 分配到各角色 → 更新UI显示
	/// </summary>
	/// <param name="victory">是否胜利</param>
	private void ProcessPostBattleRage(bool victory)
	{
		if (battleEndRageHandler == null || characterPositions.Count == 0) return;

		var rageResults = battleEndRageHandler.CalculateRageGains(victory);
		int totalRageGained = 0;

		for (int i = 0; i < rageResults.Length && i < characterPositions.Count; i++)
		{
			var result = rageResults[i];
			if (characterPositions[i] != null)
			{
				int oldRage = characterPositions[i].CurrentRage;
				characterPositions[i].AddRage(result.TotalRage);
				int actualGain = characterPositions[i].CurrentRage - oldRage;
				totalRageGained += actualGain;

				GD.Print($"[BattleManager] 位置{i}获得{actualGain}怒气 (基础:{result.BaseRage}, 奖励:{result.BonusRage})");

				attackerDisplayUI?.PlayRageGainAnimation(i);
			}
		}

		AddMessage($"战斗结束，获得{totalRageGained}点怒气!", LogType.System);
		UpdateRageDisplay();

		if (victory && attackerDisplayUI != null)
		{
			attackerDisplayUI.HighlightCharacterWithFullRage();
		}
	}

	private void UpdateHandUI()
	{
		ClearHandUI();

		for (int i = 0; i < player.Hand.Count; i++)
		{
			CreateCardUI(player.Hand[i], i);
		}

		hoveredCardIndex = -1;
	}

	private void ClearHandUI()
	{
		foreach (CardUI ui in cardUIs)
		{
			ui.QueueFree();
		}
		cardUIs.Clear();
	}

	private void CreateCardUI(Card card, int cardIndex)
	{
		CardUI cardUI = resourceManager.CardScene.Instantiate<CardUI>();
		bool canPlay = isPlayerTurn && player.CurrentEnergy >= card.Cost;
		cardUI.Setup(card, cardIndex, canPlay);

		Texture2D cardTexture = ResolveCardTexture(card);
		if (cardTexture != null)
		{
				cardUI.SetTexture(cardTexture);
		}

		int capturedIndex = cardIndex;
		cardUI.SetPlayCallback(() => OnCardPlayed(card, capturedIndex));

		// 点一下卡牌 → 打开卡牌详情界面（长按则是就地放大详情）
		cardUI.OnCardClicked = OnHandCardClicked;

		handContainer.AddChild(cardUI);
		cardUIs.Add(cardUI);
		cardUI.ZIndex = cardIndex;

		PlayCardDrawAnimation(cardUI, cardIndex);
	}

	/// <summary>
	/// 取卡牌插画（统一走 <see cref="CardArtResolver"/>，别再各处手抄一份）。
	/// </summary>
	private Texture2D ResolveCardTexture(Card card)
	{
		return CardArtResolver.Resolve(card, resourceManager.CardTextures);
	}

	/// <summary>
	/// 点手牌 → 打开卡牌详情界面（属性系数 / 当前值 / 下一级预览）。
	/// </summary>
	private void OnHandCardClicked(Card card)
	{
		GD.Print("[BattleManager] OnHandCardClicked called");

		if (cardDetailUI == null)
		{
				GD.PrintErr("[BattleManager] 未找到 CardDetailUI 节点，无法显示卡牌详情");
				return;
		}

		cardDetailUI.ShowCard(card, ResolveCardTexture(card));

		GD.Print("[BattleManager] OnHandCardClicked completed");
	}

	private void PlayCardDrawAnimation(CardUI cardUI, int cardIndex)
	{
		Vector2 startPos = cardLayoutManager.GetCardDrawStartPosition(handContainer);

		cardUI.OffsetLeft = startPos.X;
		cardUI.OffsetTop = startPos.Y;
		cardUI.OffsetRight = startPos.X + cardLayoutManager.CardWidth;
		cardUI.OffsetBottom = startPos.Y + cardLayoutManager.CardHeight;
		cardUI.Scale = new Vector2(0.5f, 0.5f);
		cardUI.Modulate = new Color(1f, 1f, 1f, 0.5f);

		Tween tween = CreateTween();
		tween.SetParallel(true);

		int totalCards = player.Hand.Count;
		var (targetX, targetY) = cardLayoutManager.GetCardDrawTargetPosition(handContainer, cardIndex, totalCards);

		tween.TweenProperty(cardUI, "offset_left", targetX, 0.3f).SetEase(Tween.EaseType.Out);
		tween.TweenProperty(cardUI, "offset_top", targetY, 0.3f).SetEase(Tween.EaseType.Out);
		tween.TweenProperty(cardUI, "scale", Vector2.One, 0.3f).SetEase(Tween.EaseType.Out);
		tween.TweenProperty(cardUI, "modulate:a", 1f, 0.2f);

		tween.Play();
	}

	private void OnCardPlayed(Card card, int cardIndex)
	{
		if (!isPlayerTurn || player.CurrentEnergy < card.Cost)
		{
			return;
		}

		// ⚠️ **启灵（命座）的临时降费**（波吕克斯 L2 / 卡斯托尔 L2）——
		//   必须在扣费**之前**算 → 这张卡这一次的消耗才真的便宜。
		//   ⚠️ 上一张牌留下的旧折扣要先清零（否则会叠着算）。
		CharacterPosition cardOwner = ResolveCardOwner(card);
		card.TempCostReduction = 0;
		int costReduction = EnlightenSystem.GetCostReduction(card, cardOwner);
		if (costReduction > 0)
		{
			card.TempCostReduction = costReduction;
			card.RecalcCost();
			AddMessage($"启灵：{card.Name} 算力消耗降低 {costReduction} 点（{card.Cost}）", LogType.System);
		}

		if (!isPlayerTurn || player.CurrentEnergy < card.Cost)
		{
			return;
		}

		player.CurrentEnergy -= card.Cost;
		AddSilverKey(card.Cost);

		// 结算：**效果列表引擎**（唯一真相源）——
		// 怒气 / 护盾 / 能量 / 治疗 / 抽牌 / 增益 / 减益 / 伤害 全由数据表的 effects[] 驱动，
		// 词缀（保留 / 消耗）也在这一刻生效。
		CardEffectContext effectContext = BuildEffectContext(card);

		// ⚠️ **启灵（命座）的修正** —— 每次出牌只算一次
		//   （「每回合只能触发 1 次」那类计数器会被重复消耗）。
		effectContext.Adjust = EnlightenSystem.GetAdjust(card, cardOwner, player);

		CardEffectEngine.Execute(card, card.Effects, effectContext, CardEffectTiming.OnPlay);
		UpdateRageDisplay();

		TriggerEngraving(card);

		// 灵知觉醒：「珈伦打出卡牌后，回复体质×N% 生命，获得 5 点狂气」
		// ⚠️ 是**每次打出卡牌后**触发，不是打出觉醒卡那一刻 —— 所以挂在出牌之后。
		TriggerAwakening(card);

		// 出牌计数（「可以使用 N 次」与「第 N 次打出时消耗」都用它）
		card.UsedCount++;

		if (player.Hand.Contains(card))
		{
			player.Hand.Remove(card);

			// 「可以使用 N 次」：还没用满就**留在手里**（靠「保留」词缀留住），
			// 用满次数才真正消耗（从牌库移除）。
			bool reusable = card.MaxUsageCount > 0 && card.UsedCount < card.MaxUsageCount;
			if (reusable)
			{
				player.Hand.Add(card);
			}
			else
			{
				// 「第 N 次打出时 ⚠消耗」（波吕克斯「圣心」= 第 3 次）→ 这张牌彻底离场
				bool consumedOnPlay = card.ConsumeOnPlayCount > 0 && card.UsedCount >= card.ConsumeOnPlayCount;
				if (consumedOnPlay)
				{
					GD.Print($"[BattleManager] 「{card.Name}」第 {card.UsedCount} 次打出，触发消耗（从牌库移除）");
				}
				else if (card.ReturnToDeckTop)
				{
					// 「打出后将此卡牌洗入抽牌堆顶部」（波吕克斯「圣心」）
					player.Deck.Insert(0, card);
					GD.Print($"[BattleManager] 「{card.Name}」洗入抽牌堆顶部（第 {card.UsedCount} 次打出）");
				}
				else if (effectContext.CardConsumed)
				{
					// ⚠️ 「消耗」= 打出后**不进弃牌堆、从牌库移除**（灵知觉醒卡「打出即销毁」）
					GD.Print($"[BattleManager] 「{card.Name}」打出后消耗（不进弃牌堆，从牌库移除）");
				}
				else
				{
					player.DiscardPile.Add(card);
				}
			}
		}

		UpdateUI();
		UpdateEnemyUI();
		UpdateHandUI();
		UpdateBuffDebuffDisplay();
		UpdateEnemyStatusIcons();

		// ⚠️ **启灵（命座）的出牌后结算** ——
		//   放在这里（牌已经离开手牌、消耗判定也过了）→
		//   波吕克斯 L3「圣心」第 3 次打出消耗 / 詹金 L1+L2 / 徐 L1 / 菲茵特 L1 /
		//   卡斯托尔 L2+L3 / 卡茜亚 L3 / 珈伦 L3
		EnlightenSystem.AfterCardPlayed(this, card, cardOwner, effectContext.LastDamageTotal);

		// 这次的临时降费只对这一张牌这一次生效 → 用完清零（否则留在手里的牌会一直便宜）
		if (card.TempCostReduction != 0)
		{
			card.TempCostReduction = 0;
			card.RecalcCost();
		}

		CheckGameOver();
	}

	/// <summary>
	/// 触发这张卡的刻印效果（tasks.md 1.2.2）。
	/// 没有刻印就什么都不做；触发了就把描述打进战斗日志。
	/// </summary>
	private void TriggerEngraving(Card card)
	{
		EngravingManager engravingManager = EngravingManager.Instance;
		if (engravingManager == null || card == null) return;
		if (!card.IsEngraved) return;

		CharacterPosition owner = ResolveCardOwner(card);
		string description = engravingManager.OnCardPlayed(card, player, enemies.ToArray(), owner, characterPositions);

		if (!string.IsNullOrEmpty(description))
		{
			AddMessage(description, LogType.System);
		}
	}

	/// <summary>
	/// **灵知觉醒的持续触发**。
	///
	/// 照参考游戏《终末前夜 Morimens》—— 珈伦「凸月之舞」：
	/// 「⚠灵知觉醒：**珈伦打出卡牌后**，回复 体质×9% 点生命，获得 5 点狂气。
	/// 打出「奇妙料理」后，对所有敌人施加 攻击力×15% 层中毒。」
	///
	/// ⚠️ 关键：**是「每次打出卡牌后」触发**，不是「打出觉醒卡那一刻」——
	/// 所以触发点挂在出牌流程之后（觉醒卡自己打出时不算，觉醒是「打出后」才生效的）。
	/// </summary>
	private void TriggerAwakening(Card card)
	{
		if (card == null) return;

		CharacterPosition owner = ResolveCardOwner(card);
		if (owner == null || !owner.AwakeningActive) return;

		// 打出觉醒卡本身不触发（觉醒是「打出后」才开始生效的）
		if (!string.IsNullOrEmpty(owner.AwakeningSourceCardId) && card.CardId == owner.AwakeningSourceCardId)
		{
			return;
		}

		if (owner.AwakeningHealAmount > 0 && player != null)
		{
			player.Heal(owner.AwakeningHealAmount);
			AddMessage($"灵知觉醒：回复{owner.AwakeningHealAmount}点生命", LogType.Heal);
		}

		if (owner.AwakeningRageGain > 0)
		{
			owner.AddRage(owner.AwakeningRageGain);
			// 「每打出一张卡牌获得 N% 攻击力的反击」（D74：凯刻斯「蜕变之躯」）
			if (owner.AwakeningCounterGain > 0f)
			{
				float gained = owner.AddCounter(owner.AwakeningCounterGain, false);
				AddMessage($"灵知觉醒：获得{gained:F1}层反击", LogType.System);
			}
			AddMessage($"灵知觉醒：获得{owner.AwakeningRageGain}点狂气", LogType.System);
		}

		// 打出指定那张衍生卡时，再叠一步「对所有敌人施加减益」
		if (!string.IsNullOrEmpty(owner.AwakeningTriggerCardId) &&
			card.CardId == owner.AwakeningTriggerCardId &&
			!string.IsNullOrEmpty(owner.AwakeningDebuffId))
		{
			CardEffectContext ctx = BuildEffectContext(card);
			CardEffectEngine.ApplyDebuffToAllEnemies(card, owner.AwakeningDebuffId, owner.AwakeningDebuffStacks, ctx);
		}

		UpdateRageDisplay();
	}

	/// <summary>
	/// **调试用**：把指定 id 的卡补进手牌（调试场景准备器 / 自动化测试用）。
	///
	/// 为什么需要：灵知觉醒卡（净世之路）**一场战斗只出现一次**，
	/// 随机抽牌几乎抽不到 —— 测「罪印 / 出血 / 纯粹伤害」这条链必须能稳定拿到这张卡。
	/// （主人的约定：加测试用例 = 往预设 JSON 加一条 + 加一个应用钩子。）
	/// </summary>
	/// <param name="cardIds">逗号分隔的卡牌 id</param>
	/// <returns>实际补进手牌的张数</returns>
	public int DebugAddCardsToHand(string cardIds)
	{
		if (player == null || string.IsNullOrEmpty(cardIds)) return 0;

		int added = 0;
		foreach (string raw in cardIds.Split(','))
		{
			string id = raw.Trim();
			if (id.Length == 0) continue;

			CharacterDefinition owner = FindCharacterOwningCard(id);
			if (owner == null)
			{
				GD.PrintErr($"[BattleManager] 调试补牌失败：队伍里没有角色拥有卡牌 {id}");
				continue;
			}

			// ⚠️ 百分比口径的伤害要靠**卡上挂的角色属性**（否则伤害算成 0）
			//   ⚠️ 同时挂上**归属 + 命座等级**（启灵）→ 静态倍率与卡面一致。
			Card card = CharacterCardLoader.CreateInstance(id, owner.GetAttributes(), owner);
			if (card == null)
			{
				GD.PrintErr($"[BattleManager] 调试补牌失败：数据表里没有卡牌 {id}");
				continue;
			}

			// 归属标记（「圣心」这种衍生卡不在卡组映射里，靠它找角色）
			card.OwnerCharacterId = owner.CharacterId;

			player.Hand.Add(card);
			added++;
			GD.Print($"[BattleManager] 调试补牌：{card.Name}（{card.CardId}，属主 {owner.Name}，命座 {owner.EnlightenLevel}）");
		}

		if (added > 0) UpdateHandUI();
		return added;
	}

	/// <summary>
	/// **调试用**：打出手里指定 id 的卡（自动化测试 / 调试场景准备器用）。
	///
	/// 为什么需要：启灵（命座）的效果大多在**出牌那一刻**结算
	/// （波吕克斯 L2 的额外狂气 / 徐 L2 的共振 / 卡斯托尔 L2 的黑羽计数 …），
	/// 只看静态数值测不出来 —— 必须真的把这张牌打出去。
	/// </summary>
	/// <param name="cardId">要打出的卡牌 id</param>
	/// <returns>打出了返回 true</returns>
	public bool DebugPlayCardById(string cardId)
	{
		if (player == null || string.IsNullOrEmpty(cardId)) return false;

		foreach (Card card in player.Hand.ToArray())
		{
			if (card == null || card.CardId != cardId) continue;

			int index = player.Hand.IndexOf(card);
			GD.Print($"[BattleManager] 调试出牌：{card.Name}（{card.CardId}，当前算力 {player.CurrentEnergy}，消耗 {card.Cost}）");
			OnCardPlayed(card, index);
			return true;
		}

		GD.PrintErr($"[BattleManager] 调试出牌失败：手里没有卡牌 {cardId}");
		return false;
	}

	/// <summary>
	/// **调试用**：结束当前回合（自动化测试 / 调试场景准备器用）。
	///
	/// 为什么需要：启灵里有一批效果是**回合末**结算的
	/// （图鲁 L3 / 墨菲 L3 的 +5 狂气、凯刻斯 L3 的回合末回血），
	/// 不真的结束回合就测不出来。
	/// </summary>
	public void DebugEndTurn()
	{
		GD.Print("[BattleManager] DebugEndTurn called");
		EndTurn();
		GD.Print("[BattleManager] DebugEndTurn completed");
	}

	/// <summary>找出队伍里拥有这张卡的角色（按数据表的 characterId 归属）</summary>
	private CharacterDefinition FindCharacterOwningCard(string cardId)
	{
		if (attacker == null || string.IsNullOrEmpty(cardId)) return null;

		foreach (CharacterDefinition character in attacker.Characters)
		{
			if (character == null) continue;
			List<string> ids = CharacterCardLoader.GetCharacterCardIds(character.CharacterId);
			if (ids.Contains(cardId)) return character;
		}
		return null;
	}

	/// <summary>
	/// 找出这张卡属于哪个角色（用于「自身怒气」「团队怒气」这类需要出牌者的刻印）。
	/// 找不到就返回 null，刻印里会做 null 保护。
	/// </summary>
	private CharacterPosition ResolveCardOwner(Card card)
	{
		if (card == null || attacker == null) return null;

		// 运行时置入的衍生卡（「圣心」「奇妙料理」）不在卡组映射里 —— 靠卡上记的归属找
		if (!string.IsNullOrEmpty(card.OwnerCharacterId))
		{
			for (int i = 0; i < attacker.Characters.Length && i < characterPositions.Count; i++)
			{
				if (attacker.Characters[i]?.CharacterId == card.OwnerCharacterId)
				{
					return characterPositions[i];
				}
			}
		}

		CharacterDefinition character = attacker.GetCharacterByCard(card);
		if (character == null) return null;

		for (int i = 0; i < attacker.Characters.Length && i < characterPositions.Count; i++)
		{
			if (attacker.Characters[i] == character)
			{
				return characterPositions[i];
			}
		}

		return null;
	}

	private void AddSilverKey(int energyCost)
	{
		int silverToAdd = (int)(energyCost * silverKeyConfig.SilverPerEnergy);
		currentSilverKey = Mathf.Min(currentSilverKey + silverToAdd, silverKeyConfig.MaxStackSilverKey);
		UpdateSilverKeyUI();
	}

	private void UpdateSilverKeyUI()
	{
		// 银钥数显示在左下角玩家区（钥令徽标旁）
		playerZoneUI?.RefreshKeyOrderInfo();
		if (silverKeyProgressIndicator != null)
		{
			silverKeyProgressIndicator.SetValue(currentSilverKey);
		}

		if (keyOrderButton != null)
		{
			bool canUse = currentSilverKey >= silverKeyConfig.BaseMaxSilverKey &&
						 keyOrderManager.CanUseKeyOrder();
			keyOrderButton.Disabled = !canUse;
		}

		OnSilverKeyChanged?.Invoke(currentSilverKey, silverKeyConfig.BaseMaxSilverKey);
	}

	/// <summary>
	/// 追踪卡牌使用产生的怒气
	/// 规则：攻击卡+15怒气，防御卡+10怒气
	/// </summary>
	/// <param name="card">使用的卡牌</param>
	/// <summary>
	/// 钥令按钮点击处理
	/// 逻辑分支（每回合上限 2 次）：
	/// - 银钥不足：显示钥令说明（使用按钮禁用）
	/// - 本回合 0 次用过：显示钥令说明（使用按钮启用）→ 释放「已装备的钥令」
	/// - 本回合 1 次用过：提示 + 随机 3 个钥令三选一
	/// - 本回合 2 次用过（已用满）：拒绝，给出提示
	/// </summary>
	private void OnKeyOrderPressed()
	{
		if (isKeyOrderSelectionOpen || !isPlayerTurn) return;

		KeyOrder equippedOrder = GlobalData.EquippedKeyOrder;

		if (equippedOrder == null)
		{
			AddMessage("未装备钥令!", LogType.System);
			return;
		}

		if (currentSilverKey < silverKeyConfig.BaseMaxSilverKey)
		{
			ShowKeyOrderDescription(false);
			return;
		}

		if (!keyOrderManager.CanUseKeyOrder())
		{
			AddMessage($"本回合钥令已用满（{keyOrderManager.GetUsedCountThisTurn()}/{KeyOrderManager.MaxKeyOrderUsePerTurn} 次）!", LogType.System);
			return;
		}

		if (keyOrderManager.IsFirstUseThisTurn())
		{
			// 第一次用：释放已装备的钥令
			ShowKeyOrderDescription(true);
		}
		else
		{
			// 第二次用：从随机 3 个钥令里挑一个
			ShowPromptAndRandomSelection();
		}
	}

	/// <summary>
	/// 显示钥令说明界面
	/// </summary>
	/// <param name="useButtonEnabled">使用按钮是否启用</param>
	private void ShowKeyOrderDescription(bool useButtonEnabled)
	{
		if (keyOrderDescriptionUI == null || GlobalData.EquippedKeyOrder == null)
		{
			GD.PrintErr("[BattleManager] KeyOrderDescriptionUI或钥令数据未初始化");
			return;
		}

		keyOrderDescriptionUI.ShowKeyOrderDescription(
			GlobalData.EquippedKeyOrder,
			useButtonEnabled,
			(keyOrder) =>
			{
				UseEquippedKeyOrder();
			},
			() =>
			{
				AddMessage("取消了钥令选择", LogType.System);
			}
		);
	}

	/// <summary>
	/// 使用已装备的钥令
	/// </summary>
	private void UseEquippedKeyOrder()
	{
		KeyOrder equippedOrder = GlobalData.EquippedKeyOrder;

		if (equippedOrder == null || currentSilverKey < equippedOrder.SilverKeyCost)
		{
			AddMessage("银钥不足，无法释放钥令!", LogType.System);
			return;
		}

		if (!keyOrderManager.CanUseKeyOrder())
		{
			AddMessage($"本回合钥令已用满（{keyOrderManager.GetUsedCountThisTurn()}/{KeyOrderManager.MaxKeyOrderUsePerTurn} 次）!", LogType.System);
			return;
		}

		currentSilverKey -= equippedOrder.SilverKeyCost;
		// 使用次数由 KeyOrderManager.ApplyKeyOrderEffect 内部记录，这里不要再记一次
		if (!keyOrderManager.ApplyKeyOrderEffect(equippedOrder, player, enemies.ToArray()))
		{
			// 释放失败要把银钥退回去
			currentSilverKey += equippedOrder.SilverKeyCost;
			AddMessage("钥令释放失败!", LogType.System);
			return;
		}
		AddMessage($"你释放了钥令：{equippedOrder.Name}！", LogType.System);

		UpdateSilverKeyUI();
		UpdateUI();
		UpdateEnemyUI();
		UpdateBuffDebuffDisplay();
		UpdateEnemyStatusIcons();

		// 第 1 次用完后仍有余量 → 提示玩家可以再挑一个随机钥令（第 2 次）
		if (keyOrderManager.CanUseKeyOrder() && currentSilverKey >= silverKeyConfig.BaseMaxSilverKey)
		{
			AddMessage("本回合还可以再使用 1 次钥令！", LogType.System);
		}
	}

	/// <summary>
	/// 显示提示和随机钥令选择
	/// </summary>
	private void ShowPromptAndRandomSelection()
	{
		AddMessage("本回合已使用过一次钥令，请选择额外钥令", LogType.System);

		keyOrderDescriptionUI.ShowPrompt(
			"本回合已使用过一次钥令",
			() =>
			{
				ShowRandomKeyOrderSelection();
			},
			() =>
			{
				AddMessage("取消了钥令选择", LogType.System);
			}
		);
	}

	/// <summary>
	/// 显示随机钥令选择界面
	/// 从KeyOrderManager获取3个随机钥令供玩家选择
	/// </summary>
	private void ShowRandomKeyOrderSelection()
	{
		if (keyOrderSelectionUI == null)
		{
			GD.PrintErr("[BattleManager] KeyOrderSelectionUI未初始化");
			return;
		}

		isKeyOrderSelectionOpen = true;
		List<KeyOrder> randomOrders = keyOrderManager.GetRandomKeyOrders(3);

		AddMessage("选择额外的钥令技能", LogType.System);

		keyOrderSelectionUI.ShowSelection(
			randomOrders,
			(selectedOrder) =>
			{
				if (!keyOrderManager.CanUseKeyOrder())
				{
					AddMessage($"本回合钥令已用满（{keyOrderManager.GetUsedCountThisTurn()}/{KeyOrderManager.MaxKeyOrderUsePerTurn} 次）!", LogType.System);
				}
				else if (currentSilverKey >= selectedOrder.SilverKeyCost)
				{
					currentSilverKey -= selectedOrder.SilverKeyCost;
					// 使用次数由 KeyOrderManager.ApplyKeyOrderEffect 内部记录
					if (!keyOrderManager.ApplyKeyOrderEffect(selectedOrder, player, enemies.ToArray()))
					{
						// 释放失败要把银钥退回去
						currentSilverKey += selectedOrder.SilverKeyCost;
						AddMessage("钥令释放失败!", LogType.System);
						isKeyOrderSelectionOpen = false;
						return;
					}
					AddMessage($"你释放了钥令：{selectedOrder.Name}！", LogType.System);
					UpdateSilverKeyUI();
					UpdateUI();
					UpdateEnemyUI();
					UpdateBuffDebuffDisplay();
					UpdateEnemyStatusIcons();
				}
				else
				{
					AddMessage("银钥不足，无法释放!", LogType.System);
				}
				isKeyOrderSelectionOpen = false;
			},
			() =>
			{
				AddMessage("取消了钥令选择", LogType.System);
				isKeyOrderSelectionOpen = false;
			}
		);
	}

	private void AddMessage(string message, LogType logType = LogType.Info)
	{
		if (battleLogWindow != null)
		{
			battleLogWindow.AddLog(message, logType);
		}
	}

	private void OnEndTurnPressed()
	{
		EndTurn();
	}

	private void OnRestartPressed()
	{
		GetTree().ReloadCurrentScene();
	}


	private void OnNextLevelPressed()
	{
		GD.Print("[BattleManager] OnNextLevelPressed called");
		BattleTransitionManager transitionManager = BattleTransitionManager.Instance;

		if (transitionManager == null)
		{
			GD.PrintErr("[BattleManager] BattleTransitionManager 为空，直接回关卡地图");
			GetTree().ChangeSceneToFile("res://Scenes/LevelMap.tscn");
			return;
		}

		// 战斗胜利流程：奖励三选一 → 「调查完成」结算界面 → 回地图
		// 奖励先于结算（对照参考图 R-10 / R-11 的「中途选择」语义）
		BattleResultData result = BuildResultData();
		transitionManager.SetPendingResult(result);

		List<BattleRewardChoice> choices = GenerateRewardChoices();
		if (choices.Count > 0)
		{
			transitionManager.ShowBattleReward(choices);
			return;
		}

		// 没有奖励可发（例如背包满且无刻印候选）→ 直接进结算
		transitionManager.ShowBattleResult(result);
	}

	/// <summary>
	/// 生成本场战斗的奖励候选（三选一）。
	/// </summary>
	private List<BattleRewardChoice> GenerateRewardChoices()
	{
		BattleRewardManager rewardManager = BattleRewardManager.Instance;
		if (rewardManager == null)
		{
			GD.PrintErr("[BattleManager] BattleRewardManager 未初始化，本次不发奖励");
			return new List<BattleRewardChoice>();
		}

		return rewardManager.GenerateChoices();
	}

	/// <summary>
	/// 组装战斗结算数据（星级评价 / 唤醒体同调率 / 调查奖励）
	/// </summary>
	private BattleResultData BuildResultData()
	{
		GD.Print("[BattleManager] BuildResultData called");

		BattleResultData data = new BattleResultData();
		data.MapId = GlobalData.CurrentMap?.MapId ?? "未知关卡";
		data.MapName = GlobalData.CurrentMap?.Name ?? "";
		data.TurnCount = turnCount;
		data.StarCount = BattleResultRules.GetStarCount(turnCount);
		data.StarDescription = BattleResultRules.GetStarDescription(turnCount);
		data.SyncEntries = BattleResultRules.BuildSyncEntries(GlobalData.SelectedCharacters);
		data.Rewards = BuildRewards();

		GD.Print($"[BattleManager] BuildResultData completed: map={data.MapId}, turns={data.TurnCount}, stars={data.StarCount}, sync={data.SyncEntries.Count}, rewards={data.Rewards.Count}");
		return data;
	}

	/// <summary>
	/// 组装调查奖励：金币 + 造物（取前 3 个，确定性，不随机）
	/// </summary>
	private List<BattleRewardEntry> BuildRewards()
	{
		List<BattleRewardEntry> rewards = new List<BattleRewardEntry>();

		int gold = MapManager.Instance?.GetMapReward() ?? 0;
		if (gold > 0)
		{
			rewards.Add(new BattleRewardEntry
			{
				RewardName = "金币",
				IconPath = "",
				Amount = gold
			});
		}

		BlackMarkShopManager shop = BlackMarkShopManager.Instance;
		if (shop != null)
		{
			List<ArtifactData> allArtifacts = shop.GetAllArtifacts();
			int count = Mathf.Min(3, allArtifacts.Count);
			for (int i = 0; i < count; i++)
			{
				rewards.Add(new BattleRewardEntry
				{
					RewardName = allArtifacts[i].name,
					IconPath = allArtifacts[i].icon,
					Amount = 1
				});
			}
		}

		GD.Print($"[BattleManager] BuildRewards completed: {rewards.Count} 项");
		return rewards;
	}
	private void OnMapPressed()
	{
		GD.Print("[BattleManager] OnMapPressed called");
		if (TryReturnToHexMap(false))
		{
			return;
		}
		GetTree().ChangeSceneToFile("res://Scenes/LevelMap.tscn");
	}

	/// <summary>
	/// 若本次战斗是从六边形地图进入的，则回到地图并恢复状态；否则返回关卡地图
	/// </summary>
	/// <param name="victory">是否胜利</param>
	/// <returns>true 表示已切回六边形地图</returns>
	private bool TryReturnToHexMap(bool victory)
	{
		BattleTransitionManager transitionManager = BattleTransitionManager.Instance;

		if (transitionManager == null || !transitionManager.HasSavedMap)
		{
			GD.Print("[BattleManager] 无地图存档，返回关卡地图");
			transitionManager?.ClearSavedState();
			return false;
		}

		GD.Print($"[BattleManager] 返回六边形地图 (胜利: {victory})");
		transitionManager.EndBattle(victory);
		return true;
	}
    }
}

