using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using FlaxEngine;

namespace HundunWorld.Game.Services
{
    /// <summary>
    /// 体型档位的客户端本地存档（键 = 角色 Id，值 = 该性别内的第几档）。
    /// <para>
    /// <b>为什么存在这一层</b>：创角时玩家可以选两档体型（甲 / 乙），但这条选择在当前协议里
    /// **没有任何去处** —— <c>AppearanceInfo</c> 只有发色/脸型/服装/发型/瞳色/肤色六个整数，
    /// 服务端 <c>CharacterGrain</c> 也只持久化脸（<c>MetaHumanLook</c>）。
    /// 于是建号后档位立刻丢失，进世界统一按默认档（<c>GetBodyModel(gender)</c> 的第 0 档）取身体，
    /// 表现为"创角选的是瘦体型，进游戏变成胖体型"。
    /// </para>
    /// <para>
    /// 这一层把档位按角色 Id 留在本机，进世界时由 <see cref="Activate"/> 交给身体加载路径。
    /// 已知边界：别人看你仍是默认档（服务端不认识这个字段），要跨端一致必须给服务端加一格。
    /// </para>
    /// </summary>
    public static class BodyShapeStore
    {
        private const string Folder = "Saved/MetaHuman";
        private const string FileName = "bodyshape.json";

        private static readonly Dictionary<long, int> Map = new Dictionary<long, int>();
        private static bool _loaded;
        private static string _path;

        /// <summary>
        /// 当前"本机玩家"的体型档位。进世界前由 <see cref="Activate"/> 写成选中角色的档位，
        /// 世界侧身体加载只读这一格，不要去猜。
        /// </summary>
        public static int CurrentSlot { get; private set; }

        /// <summary>当前档位是否已被显式设置过（false = 还没选过角色，调用方按默认档处理）。</summary>
        public static bool HasCurrentSlot { get; private set; }

        private static string Path => _path ??= System.IO.Path.Combine(
            Globals.ProjectFolder, Folder.Replace('/', System.IO.Path.DirectorySeparatorChar), FileName);

        /// <summary>
        /// 采纳服务端下发的档位（角色表 body_shape 是权威）：更新内存与"当前档"，并回写本机缓存。
        /// <para>
        /// 回写本机不是为了再拿它当权威，而是让旧客户端 / 离线预览仍有一致的值；
        /// 真正的权威源已经是 <see cref="Network.CharacterInfo.BodyShape"/>。
        /// </para>
        /// </summary>
        public static void AdoptFromServer(long characterId, int slot)
        {
            Remember(characterId, slot);
        }

        /// <summary>
        /// 采纳服务端下发的档位并回写本机缓存。角色表 body_shape 是权威：显式 0（甲档）
        /// 同样是有效值，照单采纳，不拿本机残留覆盖。旧服务端没带这一格时反序列化也是 0，
        /// 表现同"该角色是默认甲档"，不会崩。
        /// </summary>
        public static int Resolve(long characterId, int serverSlot)
        {
            int clamped = ClampSlot(serverSlot);
            if (characterId > 0)
                AdoptFromServer(characterId, clamped);
            return clamped;
        }

        /// <summary>把档位记到某个角色名下并落盘（建号成功、易容保存时调用）。</summary>
        public static void Remember(long characterId, int slot)
        {
            if (characterId <= 0)
                return;

            EnsureLoaded();
            int clamped = ClampSlot(slot);
            Map[characterId] = clamped;
            CurrentSlot = clamped;
            HasCurrentSlot = true;
            Save();
        }

        /// <summary>读某个角色记下的档位；没记过返回 0（默认档）。</summary>
        public static int Get(long characterId)
        {
            EnsureLoaded();
            return characterId > 0 && Map.TryGetValue(characterId, out int slot) ? ClampSlot(slot) : 0;
        }

        /// <summary>
        /// 进世界前把当前角色翻成 <see cref="CurrentSlot"/>。
        /// 没有存档时把 <see cref="HasCurrentSlot"/> 置 false，让调用方明确走默认档，
        /// 而不是把上一次会话残留的档位当成本次选择。
        /// </summary>
        public static void Activate(long characterId)
        {
            EnsureLoaded();
            if (characterId > 0 && Map.TryGetValue(characterId, out int slot))
            {
                CurrentSlot = ClampSlot(slot);
                HasCurrentSlot = true;
            }
            else
            {
                CurrentSlot = 0;
                HasCurrentSlot = false;
            }
        }

        /// <summary>把任意写入口拿到的档位夹进合法范围（防止旧存档/坏数据越界）。</summary>
        public static int ClampSlot(int slot)
        {
            int max = Equipment.EquipmentDatabase.BodyShapeSlotsPerGender - 1;
            if (slot < 0)
                return 0;
            return slot > max ? max : slot;
        }

        private static void EnsureLoaded()
        {
            if (_loaded)
                return;

            _loaded = true;
            try
            {
                if (!File.Exists(Path))
                    return;

                var raw = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(Path));
                if (raw == null)
                    return;

                foreach (KeyValuePair<string, int> pair in raw)
                {
                    if (long.TryParse(pair.Key, out long id) && id > 0)
                        Map[id] = ClampSlot(pair.Value);
                }
            }
            catch (Exception ex)
            {
                // 存档坏了不能让进世界失败：当作"没记过"，走默认档，并把原因留在日志里。
                Debug.LogWarning($"[BodyShapeStore] 读取体型档位失败（按默认档处理）: {ex.Message}");
            }
        }

        private static void Save()
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path) ?? Globals.ProjectFolder);

                var raw = new Dictionary<string, int>();
                foreach (KeyValuePair<long, int> pair in Map)
                    raw[pair.Key.ToString()] = pair.Value;

                File.WriteAllText(Path, JsonSerializer.Serialize(raw, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[BodyShapeStore] 保存体型档位失败: {ex.Message}");
            }
        }
    }
}
