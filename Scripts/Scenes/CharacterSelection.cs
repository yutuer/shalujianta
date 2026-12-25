using Godot;
using System.Collections.Generic;
using FishEatFish.Battle.CharacterSystem;
using FishEatFish.Battle.Enlighten;
using FishEatFish.Scenes;

namespace FishEatFish.Scenes
{
    public partial class CharacterSelection : Control
    {
        private GridContainer _characterContainer;
        private Label _selectedTitle;
        private HBoxContainer _selectedSlots;
        private HBoxContainer _keyOrderContainer;
        private Panel _keyOrderSlot;
        private Label _healthStat;
        private Label _attackStat;
        private Label _defenseStat;
        private Label _energyStat;
        private Button _backButton;
        private Button _startButton;

        private List<CharacterDefinition> _allCharacters;
        private List<CharacterDefinition> _selectedCharacters = new List<CharacterDefinition>();
        private List<KeyOrder> _availableKeyOrders = new List<KeyOrder>();
        private KeyOrder _selectedKeyOrder;
        private const int MaxSelection = 4;

        private List<Label> _slotIcons = new List<Label>();
        private List<Label> _slotLabels = new List<Label>();
        private Label _keyOrderNameLabel;
        private Label _keyOrderDescLabel;

        /// <summary>每个角色的「命座」按钮（循环切换用）</summary>
        private readonly Dictionary<string, Button> _enlightenButtons = new Dictionary<string, Button>();

        /// <summary>每个角色的「命座名称」标签</summary>
        private readonly Dictionary<string, Label> _enlightenLabels = new Dictionary<string, Label>();

        public override void _Ready()
        {
            _characterContainer = GetNode<GridContainer>("SafeArea/Content/MainContent/CharacterGrid/CharacterContainer");
            _selectedTitle = GetNode<Label>("SafeArea/Content/MainContent/RightPanel/SelectedPanel/SelectedMargin/SelectedContent/SelectedTitle");
            _selectedSlots = GetNode<HBoxContainer>("SafeArea/Content/MainContent/RightPanel/SelectedPanel/SelectedMargin/SelectedContent/SelectedSlots");
            _keyOrderContainer = GetNode<HBoxContainer>("SafeArea/Content/MainContent/RightPanel/KeyOrderPanel/KeyOrderMargin/KeyOrderContent/KeyOrderContainer");
            _keyOrderSlot = GetNode<Panel>("SafeArea/Content/MainContent/RightPanel/KeyOrderPanel/KeyOrderMargin/KeyOrderContent/KeyOrderSlot");
            _healthStat = GetNode<Label>("SafeArea/Content/MainContent/RightPanel/StatsPanel/StatsMargin/StatsContent/HealthStat");
            _attackStat = GetNode<Label>("SafeArea/Content/MainContent/RightPanel/StatsPanel/StatsMargin/StatsContent/AttackStat");
            _defenseStat = GetNode<Label>("SafeArea/Content/MainContent/RightPanel/StatsPanel/StatsMargin/StatsContent/DefenseStat");
            _energyStat = GetNode<Label>("SafeArea/Content/MainContent/RightPanel/StatsPanel/StatsMargin/StatsContent/EnergyStat");
            _backButton = GetNode<Button>("SafeArea/Content/BottomBar/BackButton");
            _startButton = GetNode<Button>("SafeArea/Content/BottomBar/StartButton");

            _backButton.Pressed += OnBackPressed;
            _startButton.Pressed += OnStartPressed;

            // ⚠️ 只列**可玩角色**（卡组齐全的）——
            //   GetAllCharacters() 里还有 12 个星座 BOSS，它们没有卡牌（BOSS 卡已删），
            //   选进队伍会得到一个没有卡组的残缺角色（2026-11-04 D63 起：12 生肖测试角色已删，
            //   可玩角色是 波吕克斯 / 珈伦 / 珊 / 泰旖丝 / 菲茵特 / 诺缔拉 6 个 —— 菲茵特 2026-11-07 D67 新增、诺缔拉 2026-11-07 D68 新增）。
            _allCharacters = CharacterDefinition.GetPlayableCharacters();
            LoadKeyOrders();
            BuildCharacterGrid();
            BuildSelectedSlots();
            BuildKeyOrderSelection();
            UpdateStats();
        }

        private void LoadKeyOrders()
        {
            _availableKeyOrders.Add(KeyOrder.CreateSilverSlash());
            _availableKeyOrders.Add(KeyOrder.CreateKeyShield());
            _availableKeyOrders.Add(KeyOrder.CreateEnergyInfusion());
            _availableKeyOrders.Add(KeyOrder.CreateArmorBreak());
            _availableKeyOrders.Add(KeyOrder.CreateLifeKey());
        }

        private void BuildCharacterGrid()
        {
            foreach (var character in _allCharacters)
            {
                CreateCharacterButton(character);
            }
        }

        private void CreateCharacterButton(CharacterDefinition character)
        {
            Panel card = new Panel();
            card.CustomMinimumSize = new Vector2(100, 120);
            card.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            card.SizeFlagsVertical = Control.SizeFlags.ExpandFill;

            StyleBoxFlat normalStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.15f, 0.18f, 0.25f),
                BorderWidthLeft = 2,
                BorderWidthTop = 2,
                BorderWidthRight = 2,
                BorderWidthBottom = 2,
                BorderColor = new Color(0.3f, 0.35f, 0.45f),
                CornerRadiusTopLeft = 12,
                CornerRadiusTopRight = 12,
                CornerRadiusBottomRight = 12,
                CornerRadiusBottomLeft = 12,
                ContentMarginLeft = 8,
                ContentMarginTop = 8,
                ContentMarginRight = 8,
                ContentMarginBottom = 8
            };
            card.AddThemeStyleboxOverride("normal", normalStyle);

            StyleBoxFlat hoverStyle = (StyleBoxFlat)normalStyle.Duplicate();
            hoverStyle.BorderColor = new Color(0.5f, 0.6f, 0.8f);
            card.AddThemeStyleboxOverride("hover", hoverStyle);

            CenterContainer centerContainer = new CenterContainer();
            centerContainer.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            centerContainer.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
            card.AddChild(centerContainer);

            HBoxContainer content = new HBoxContainer();
            centerContainer.AddChild(content);

            // ⚠️ 角色图标用**圆形头像**（avatar_<id>.svg），没有就退回立绘裁头部；
            //   12 生肖测试角色删掉后，这里不再有「动物 emoji」可用（D63）。
            TextureRect iconRect = new TextureRect();
            iconRect.CustomMinimumSize = new Vector2(60, 60);
            iconRect.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
            iconRect.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            string avatarPath = $"res://Assets/Portraits/avatar_{character.CharacterId}.svg";
            if (ResourceLoader.Exists(avatarPath))
            {
                iconRect.Texture = ResourceLoader.Load<Texture2D>(avatarPath);
            }
            else
            {
                string portraitPath = character.GetPortraitPath();
                if (!string.IsNullOrEmpty(portraitPath) && ResourceLoader.Exists(portraitPath))
                {
                    iconRect.Texture = new AtlasTexture
                    {
                        Atlas = ResourceLoader.Load<Texture2D>(portraitPath),
                        Region = new Rect2(46, 40, 164, 130)
                    };
                }
            }
            content.AddChild(iconRect);

            VBoxContainer infoContainer = new VBoxContainer();
            infoContainer.Alignment = BoxContainer.AlignmentMode.Center;
            content.AddChild(infoContainer);

            Label nameLabel = new Label();
            nameLabel.Text = character.Name;
            nameLabel.HorizontalAlignment = HorizontalAlignment.Center;
            nameLabel.VerticalAlignment = VerticalAlignment.Center;
            nameLabel.AddThemeFontSizeOverride("font_size", 20);
            infoContainer.AddChild(nameLabel);

            Label statsLabel = new Label();
            statsLabel.Text = $"HP:{character.BaseHealth} ATK:{character.BaseAttack}";
            statsLabel.HorizontalAlignment = HorizontalAlignment.Center;
            statsLabel.VerticalAlignment = VerticalAlignment.Center;
            statsLabel.Modulate = new Color(0.7f, 0.7f, 0.7f);
            statsLabel.AddThemeFontSizeOverride("font_size", 14);
            infoContainer.AddChild(statsLabel);

            // ⚠️ **启灵（命座）按钮**（D75）——
            //   每个角色卡上一个「命座 0/3」的循环按钮（0 → 1 → 2 → 3 → 0）。
            //   选中的等级写在角色实例上 → 跟着 <c>GlobalData.SelectedCharacters</c> 进战斗。
            //   ⚠️ 这是**动态生成的列表项**（角色数量可变）→ 允许在代码里建 UI。
            Button enlightenButton = new Button();
            enlightenButton.Text = GetEnlightenButtonText(character);
            enlightenButton.AddThemeFontSizeOverride("font_size", 13);
            CharacterDefinition capturedForEnlighten = character;
            enlightenButton.Pressed += () => CycleEnlightenLevel(capturedForEnlighten);
            infoContainer.AddChild(enlightenButton);
            _enlightenButtons[character.CharacterId] = enlightenButton;

            Label enlightenLabel = new Label();
            enlightenLabel.Text = GetEnlightenNameText(character);
            enlightenLabel.HorizontalAlignment = HorizontalAlignment.Center;
            enlightenLabel.Modulate = new Color(0.85f, 0.78f, 0.5f);
            enlightenLabel.AddThemeFontSizeOverride("font_size", 12);
            infoContainer.AddChild(enlightenLabel);
            _enlightenLabels[character.CharacterId] = enlightenLabel;

            CharacterDefinition capturedChar = character;
            card.GuiInput += (InputEvent @event) => OnCardInput(@event, capturedChar);

            _characterContainer.AddChild(card);
        }

        /// <summary>
        /// **命座按钮的文案** —— 「命座 2/3」。
        /// </summary>
        private static string GetEnlightenButtonText(CharacterDefinition character)
        {
            int max = Mathf.Max(1, character.GetMaxEnlightenLevel());
            return $"命座 {character.EnlightenLevel}/{max}";
        }

        /// <summary>
        /// **命座名称的文案** —— 本体 / 「L2 救世光焰」。
        /// </summary>
        private static string GetEnlightenNameText(CharacterDefinition character)
        {
            if (character.EnlightenLevel <= 0) return "本体";

            EnlightenLevelInfo info = EnlightenConfig.GetLevel(character.CharacterId, character.EnlightenLevel);
            if (info == null) return $"L{character.EnlightenLevel}";
            return $"L{info.Level} {info.Name}";
        }

        /// <summary>
        /// **循环切换命座等级**（0 → 1 → 2 → 3 → 0）。
        /// </summary>
        private void CycleEnlightenLevel(CharacterDefinition character)
        {
            if (character == null) return;

            int max = Mathf.Max(1, character.GetMaxEnlightenLevel());
            character.EnlightenLevel = (character.EnlightenLevel + 1) % (max + 1);

            GD.Print($"[CharacterSelection] {character.Name} 命座等级 → {character.EnlightenLevel}");

            if (_enlightenButtons.TryGetValue(character.CharacterId, out Button button))
            {
                button.Text = GetEnlightenButtonText(character);
            }
            if (_enlightenLabels.TryGetValue(character.CharacterId, out Label label))
            {
                label.Text = GetEnlightenNameText(character);
            }

            UpdateStats();
        }

        private void OnCardInput(InputEvent @event, CharacterDefinition character)
        {
            if (@event is InputEventMouseButton mouseEvent && mouseEvent.Pressed && mouseEvent.ButtonIndex == MouseButton.Left)
            {
                OnCharacterSelected(character);
            }
        }

        private void BuildSelectedSlots()
        {
            for (int i = 0; i < MaxSelection; i++)
            {
                Panel slot = new Panel();
                slot.CustomMinimumSize = new Vector2(60, 80);
                slot.SizeFlagsVertical = Control.SizeFlags.ExpandFill;

                StyleBoxFlat slotStyle = new StyleBoxFlat
                {
                    BgColor = new Color(0.1f, 0.12f, 0.18f),
                    BorderWidthLeft = 2,
                    BorderWidthTop = 2,
                    BorderWidthRight = 2,
                    BorderWidthBottom = 2,
                    BorderColor = new Color(0.25f, 0.3f, 0.4f),
                    CornerRadiusTopLeft = 8,
                    CornerRadiusTopRight = 8,
                    CornerRadiusBottomRight = 8,
                    CornerRadiusBottomLeft = 8
                };
                slot.AddThemeStyleboxOverride("normal", slotStyle);

                VBoxContainer slotContent = new VBoxContainer();
                slotContent.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
                slotContent.Alignment = VBoxContainer.AlignmentMode.Center;
                slot.AddChild(slotContent);

                Label iconLabel = new Label();
                iconLabel.Text = "·";
                iconLabel.HorizontalAlignment = HorizontalAlignment.Center;
                iconLabel.AddThemeFontSizeOverride("font_size", 32);
                slotContent.AddChild(iconLabel);
                _slotIcons.Add(iconLabel);

                Label nameLabel = new Label();
                nameLabel.Text = "-";
                nameLabel.HorizontalAlignment = HorizontalAlignment.Center;
                nameLabel.AddThemeFontSizeOverride("font_size", 14);
                slotContent.AddChild(nameLabel);
                _slotLabels.Add(nameLabel);

                _selectedSlots.AddChild(slot);
            }
        }

        private void BuildKeyOrderSelection()
        {
            foreach (var keyOrder in _availableKeyOrders)
            {
                CreateKeyOrderButton(keyOrder);
            }

            VBoxContainer slotContent = new VBoxContainer();
            slotContent.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
            slotContent.Alignment = VBoxContainer.AlignmentMode.Center;
            _keyOrderSlot.AddChild(slotContent);

            Label keyIconLabel = new Label();
            keyIconLabel.Text = "🔑";
            keyIconLabel.HorizontalAlignment = HorizontalAlignment.Center;
            keyIconLabel.AddThemeFontSizeOverride("font_size", 32);
            slotContent.AddChild(keyIconLabel);

            _keyOrderNameLabel = new Label();
            _keyOrderNameLabel.Text = "选择钥令";
            _keyOrderNameLabel.HorizontalAlignment = HorizontalAlignment.Center;
            _keyOrderNameLabel.AddThemeFontSizeOverride("font_size", 14);
            slotContent.AddChild(_keyOrderNameLabel);

            _keyOrderDescLabel = new Label();
            _keyOrderDescLabel.Text = "点击上方选择";
            _keyOrderDescLabel.HorizontalAlignment = HorizontalAlignment.Center;
            _keyOrderDescLabel.Modulate = new Color(0.6f, 0.6f, 0.6f);
            _keyOrderDescLabel.AddThemeFontSizeOverride("font_size", 10);
            _keyOrderDescLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            slotContent.AddChild(_keyOrderDescLabel);
        }

        private void CreateKeyOrderButton(KeyOrder keyOrder)
        {
            Button button = new Button();
            button.CustomMinimumSize = new Vector2(80, 60);
            button.Text = keyOrder.Name;
            button.AddThemeFontSizeOverride("font_size", 12);

            StyleBoxFlat normalStyle = new StyleBoxFlat
            {
                BgColor = new Color(0.2f, 0.2f, 0.25f),
                BorderWidthLeft = 2,
                BorderWidthTop = 2,
                BorderWidthRight = 2,
                BorderWidthBottom = 2,
                BorderColor = new Color(0.4f, 0.4f, 0.5f),
                CornerRadiusTopLeft = 8,
                CornerRadiusTopRight = 8,
                CornerRadiusBottomRight = 8,
                CornerRadiusBottomLeft = 8
            };
            button.AddThemeStyleboxOverride("normal", normalStyle);

            KeyOrder capturedOrder = keyOrder;
            button.Pressed += () => OnKeyOrderSelected(capturedOrder);

            _keyOrderContainer.AddChild(button);
        }

        private void OnKeyOrderSelected(KeyOrder keyOrder)
        {
            _selectedKeyOrder = keyOrder;
            _keyOrderNameLabel.Text = keyOrder.Name;
            _keyOrderDescLabel.Text = keyOrder.Description;
            GD.Print($"选择了钥令: {keyOrder.Name}");
            UpdateStartButton();
        }

        private void OnCharacterSelected(CharacterDefinition character)
        {
            if (_selectedCharacters.Contains(character))
            {
                _selectedCharacters.Remove(character);
                GD.Print($"取消选择: {character.Name}");
            }
            else if (_selectedCharacters.Count < MaxSelection)
            {
                _selectedCharacters.Add(character);
                GD.Print($"选择角色: {character.Name}");
            }
            else
            {
                GD.Print("已达最大选择数量!");
                return;
            }

            UpdateUI();
        }

        private void UpdateUI()
        {
            _selectedTitle.Text = $"已选择角色 ({_selectedCharacters.Count}/{MaxSelection})";

            for (int i = 0; i < MaxSelection; i++)
            {
                if (i < _selectedCharacters.Count)
                {
                    var character = _selectedCharacters[i];
                    // 槽位图标用**名字首字**（12 生肖测试角色删掉后没有动物 emoji 可用了，D63）
                    _slotIcons[i].Text = character.Name.Length > 0 ? character.Name.Substring(0, 1) : "·";
                    _slotLabels[i].Text = character.Name;
                }
                else
                {
                    _slotIcons[i].Text = "·";
                    _slotLabels[i].Text = "-";
                }
            }

            UpdateStats();
            UpdateStartButton();
        }

        private void UpdateStartButton()
        {
            _startButton.Disabled = _selectedCharacters.Count != MaxSelection || _selectedKeyOrder == null;
        }

        private void UpdateStats()
        {
            int totalHealth = 0;
            int totalAttack = 0;
            int totalDefense = 0;
            int totalEnergy = 0;

            foreach (var character in _selectedCharacters)
            {
                totalHealth += character.BaseHealth;
                totalAttack += character.BaseAttack;
                totalDefense += character.BaseDefense;
                totalEnergy += character.BaseEnergy;
            }

            _healthStat.Text = $"生命: {totalHealth}";
            _attackStat.Text = $"攻击: {totalAttack}";
            _defenseStat.Text = $"防御: {totalDefense}";
            _energyStat.Text = $"能量: {totalEnergy}";
        }

        private void OnBackPressed()
        {
            GetTree().ChangeSceneToFile("res://Scenes/LevelMap.tscn");
        }

        private void OnStartPressed()
        {
            if (_selectedCharacters.Count != MaxSelection)
            {
                GD.Print("请选择4个角色!");
                return;
            }

            if (_selectedKeyOrder == null)
            {
                GD.Print("请选择一个钥令!");
                return;
            }

            GlobalData.SelectedCharacters = _selectedCharacters.ToArray();
            GlobalData.EquippedKeyOrder = _selectedKeyOrder;
            GD.Print($"选择完成，角色: {string.Join(", ", _selectedCharacters.ConvertAll(c => c.Name))}, 钥令: {_selectedKeyOrder.Name}");

            if (GlobalData.EnterHexMapMode)
            {
                GlobalData.EnterHexMapMode = false;
                GetTree().ChangeSceneToFile("res://Scenes/HexMapScene.tscn");
            }
            else
            {
                GetTree().ChangeSceneToFile("res://Scenes/BattleScene.tscn");
            }
        }
    }
}
