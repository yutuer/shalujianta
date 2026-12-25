using Godot;
using System.Collections.Generic;

namespace FishEatFish.Battle.Enlighten;

/// <summary>
/// **一级的启灵（命座）条目** —— 描述 + 落地状态 + 未落地项。
/// 数据表字段：<c>Data/enlighten.json</c> 里每个角色的 <c>levels[]</c> 一项。
/// </summary>
public class EnlightenLevelInfo
{
    /// <summary>启灵等级（1 / 2 / 3）</summary>
    public int Level { get; set; }

    /// <summary>启灵名称（如「持灯神使」）</summary>
    public string Name { get; set; } = "";

    /// <summary>启灵描述（照 wiki 原文清洗过：去掉 ''' 与 {{词条|X}} 标记）</summary>
    public string Description { get; set; } = "";

    /// <summary>落地状态：implemented（已实现）/ partial（部分实现）/ pending（未实现）</summary>
    public string Status { get; set; } = "pending";

    /// <summary>备注（口径说明，例如 wiki 里的 X 占位符怎么处理）</summary>
    public string Note { get; set; } = "";

    /// <summary>未落地的子项（逐条登记，缺底层系统的写在这里）</summary>
    public List<string> Pending { get; set; } = new List<string>();

    /// <summary>状态的中文显示名</summary>
    public string StatusText => EnlightenConfig.GetStatusText(Status);
}

/// <summary>
/// **一个角色的启灵（命座）表** —— 0 命是本体，1~3 级是三次强化。
/// </summary>
public class EnlightenCharacterInfo
{
    /// <summary>角色 id（如 <c>pollux</c>）</summary>
    public string CharacterId { get; set; } = "";

    /// <summary>角色中文名</summary>
    public string CharacterName { get; set; } = "";

    /// <summary>启灵等级表（1~3 级）</summary>
    public List<EnlightenLevelInfo> Levels { get; set; } = new List<EnlightenLevelInfo>();
}

/// <summary>
/// **启灵（命座）配置表读取器** —— <c>Data/enlighten.json</c>。
///
/// 用途：**界面展示**（角色一览 / 选人界面显示命座名称与描述）。
/// 战斗里的实际效果在 <see cref="EnlightenSystem"/> 里（那是逻辑，不是数据）。
/// </summary>
public static class EnlightenConfig
{
    /// <summary>数据表路径</summary>
    public const string ConfigPath = "res://Data/enlighten.json";

    /// <summary>本轮实现的最高启灵等级（+7 大招增益、+15 之后以后再说）</summary>
    public const int MaxLevel = 3;

    private static readonly Dictionary<string, EnlightenCharacterInfo> _byCharacterId = new Dictionary<string, EnlightenCharacterInfo>();
    private static bool _loaded = false;

    /// <summary>确保数据表已加载（懒加载，只读一次）</summary>
    public static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;

        if (!FileAccess.FileExists(ConfigPath))
        {
            GD.PrintErr($"[EnlightenConfig] 启灵配置表不存在：{ConfigPath}");
            return;
        }

        using var file = FileAccess.Open(ConfigPath, FileAccess.ModeFlags.Read);
        string json = file.GetAsText();

        Json jsonNode = new Json();
        Error parseError = jsonNode.Parse(json);
        if (parseError != Error.Ok)
        {
            GD.PrintErr($"[EnlightenConfig] 启灵配置表解析失败：{ConfigPath}");
            return;
        }

        if (!jsonNode.Data.AsGodotDictionary().ContainsKey("enlighten"))
        {
            GD.PrintErr($"[EnlightenConfig] 启灵配置表缺少顶层字段 enlighten：{ConfigPath}");
            return;
        }

        foreach (Godot.Collections.Dictionary charDict in jsonNode.Data.AsGodotDictionary()["enlighten"].AsGodotArray())
        {
            EnlightenCharacterInfo info = new EnlightenCharacterInfo
            {
                CharacterId = charDict.ContainsKey("characterId") ? charDict["characterId"].ToString() : "",
                CharacterName = charDict.ContainsKey("characterName") ? charDict["characterName"].ToString() : ""
            };

            if (charDict.ContainsKey("levels"))
            {
                foreach (Godot.Collections.Dictionary levelDict in charDict["levels"].AsGodotArray())
                {
                    EnlightenLevelInfo level = new EnlightenLevelInfo
                    {
                        Level = levelDict.ContainsKey("level") ? levelDict["level"].AsInt32() : 0,
                        Name = levelDict.ContainsKey("name") ? levelDict["name"].ToString() : "",
                        Description = levelDict.ContainsKey("description") ? levelDict["description"].ToString() : "",
                        Status = levelDict.ContainsKey("status") ? levelDict["status"].ToString() : "pending",
                        Note = levelDict.ContainsKey("note") ? levelDict["note"].ToString() : ""
                    };

                    if (levelDict.ContainsKey("pending"))
                    {
                        foreach (var item in levelDict["pending"].AsGodotArray())
                        {
                            level.Pending.Add(item.ToString());
                        }
                    }

                    info.Levels.Add(level);
                }
            }

            if (!string.IsNullOrEmpty(info.CharacterId))
            {
                _byCharacterId[info.CharacterId] = info;
            }
        }

        GD.Print($"[EnlightenConfig] 已加载 {_byCharacterId.Count} 个角色的启灵表");
    }

    /// <summary>取某个角色的启灵表（没有就 null）</summary>
    public static EnlightenCharacterInfo GetCharacter(string characterId)
    {
        EnsureLoaded();
        if (string.IsNullOrEmpty(characterId)) return null;
        return _byCharacterId.TryGetValue(characterId, out EnlightenCharacterInfo info) ? info : null;
    }

    /// <summary>取某个角色某一级的启灵条目（没有就 null）</summary>
    public static EnlightenLevelInfo GetLevel(string characterId, int level)
    {
        EnlightenCharacterInfo info = GetCharacter(characterId);
        if (info == null) return null;

        foreach (EnlightenLevelInfo item in info.Levels)
        {
            if (item.Level == level) return item;
        }
        return null;
    }

    /// <summary>取某个角色已配置的启灵等级数（没有就是 0）</summary>
    public static int GetMaxLevel(string characterId)
    {
        EnlightenCharacterInfo info = GetCharacter(characterId);
        return info?.Levels.Count ?? 0;
    }

    /// <summary>状态码 → 中文显示名</summary>
    public static string GetStatusText(string status)
    {
        switch (status)
        {
            case "implemented": return "已实现";
            case "partial": return "部分实现";
            default: return "未实现";
        }
    }
}
