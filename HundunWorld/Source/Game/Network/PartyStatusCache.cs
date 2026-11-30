using System;
using System.Collections.Generic;
using System.Threading;
using FlaxEngine;
using Horizon.Game.Message.Network;

namespace HundunWorld.Game.Network
{
    /// <summary>队伍面板可用的临时状态图标（来自服务端 EffectMessage，不编造）。</summary>
    public sealed class PartyStatusView
    {
        public int EffectId;
        public string Name = string.Empty;
        public bool IsBuff;
        public float ExpiresAt;
    }

    /// <summary>某个队友的权威血/气快照（全部来自服务端下行，客户端不推算）。</summary>
    public struct PartyVitalsView
    {
        public float Health;
        public float MaxHealth;
        public float Energy;
        public float MaxEnergy;
        /// <summary>服务端是否下发过法力（<c>MaxMana &gt; 0</c>）；false 时气条/气值不显示。</summary>
        public bool HasEnergy;
    }

    /// <summary>
    /// 队伍面板的唯一数据源：服务端下发的 <see cref="EffectMessage"/>（增益/减益）
    /// 与网络快照里的 HP / 法力。
    /// <para>
    /// <b>为什么要有这一层</b>：面板曾经每 0.2 秒无条件重写一次进度条。而 <c>InkBar</c> 的
    /// <c>Value</c> setter 会重启一次 400ms 过渡动画——每 0.2s 打断一次，条永远停在动画中途，
    /// 看起来就是"血蓝条一直在闪/一直没到位"。改成<b>推送驱动</b>：只有服务端真的改了值
    /// （或某个状态到期）才递增版本号，面板按版本号刷新，写一次就停住。
    /// </para>
    /// <para>
    /// 线程：网络线程只写缓存并递增版本号；GUI 只在主线程按版本号读，不跨线程碰控件。
    /// </para>
    /// </summary>
    public static class PartyStatusCache
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<ulong, List<PartyStatusView>> States = new();
        private static readonly Dictionary<ulong, PartyVitalsView> Vitals = new();
        private static readonly HashSet<ulong> Tracked = new();

        private static int _vitalsRevision;
        private static int _statusRevision;

        /// <summary>血/气版本号：值真的变了才 +1。</summary>
        public static int VitalsRevision => Volatile.Read(ref _vitalsRevision);

        /// <summary>状态图标版本号：有增益/减益新增或到期才 +1。</summary>
        public static int StatusRevision => Volatile.Read(ref _statusRevision);

        /// <summary>
        /// 声明"只关心这些人"（队伍成员 + 自己）。名单外的实体（怪、路人）不写缓存，
        /// 否则每帧快照会把字典塞成整张地图的名册。名单变化时顺手清掉离队的人。
        /// </summary>
        public static void SetTracked(IEnumerable<ulong> characterIds)
        {
            lock (Gate)
            {
                Tracked.Clear();
                if (characterIds != null)
                {
                    foreach (var id in characterIds)
                        if (id != 0UL) Tracked.Add(id);
                }

                if (Vitals.Count == 0 && States.Count == 0) return;
                var stale = new List<ulong>();
                foreach (var id in Vitals.Keys)
                    if (!Tracked.Contains(id)) stale.Add(id);
                foreach (var id in stale) Vitals.Remove(id);
                stale.Clear();
                foreach (var id in States.Keys)
                    if (!Tracked.Contains(id)) stale.Add(id);
                foreach (var id in stale) States.Remove(id);
            }
        }

        // ───────────────────────── 血 / 气 ─────────────────────────

        /// <summary>
        /// 记录一次权威血/气（网络快照或伤害回执）。值没变就直接返回，不递增版本号，
        /// 这样 1Hz 心跳即使每帧都调用也不会让面板重绘。
        /// </summary>
        public static void RecordVitals(ulong characterId, float health, float maxHealth,
            float energy, float maxEnergy)
        {
            if (characterId == 0UL) return;
            bool hasEnergy = maxEnergy > 0f;
            lock (Gate)
            {
                if (!Tracked.Contains(characterId)) return;
                if (Vitals.TryGetValue(characterId, out var cur)
                    && Mathf.Abs(cur.Health - health) < 0.5f
                    && Mathf.Abs(cur.MaxHealth - maxHealth) < 0.5f
                    && cur.HasEnergy == hasEnergy
                    && Mathf.Abs(cur.Energy - energy) < 0.5f
                    && Mathf.Abs(cur.MaxEnergy - maxEnergy) < 0.5f)
                    return;

                Vitals[characterId] = new PartyVitalsView
                {
                    Health = health,
                    MaxHealth = maxHealth,
                    Energy = hasEnergy ? energy : 0f,
                    MaxEnergy = hasEnergy ? maxEnergy : 0f,
                    HasEnergy = hasEnergy,
                };
                _vitalsRevision++;
            }
        }

        /// <summary>
        /// 只更新当前血量（<c>DamageMessage.RemainingHealth</c> 这类不带上限的回执）。
        /// 上限沿用快照里的已知值；连上限都还不知道就先不写，等快照补齐。
        /// </summary>
        public static void RecordHealth(ulong characterId, float health)
        {
            if (characterId == 0UL) return;
            lock (Gate)
            {
                if (!Tracked.Contains(characterId)) return;
                if (!Vitals.TryGetValue(characterId, out var cur)) return;
                if (cur.MaxHealth <= 0f || Mathf.Abs(cur.Health - health) < 0.5f) return;
                cur.Health = health;
                Vitals[characterId] = cur;
                _vitalsRevision++;
            }
        }

        public static bool TryGetVitals(ulong characterId, out PartyVitalsView view)
        {
            lock (Gate)
            {
                if (Vitals.TryGetValue(characterId, out view)) return true;
            }
            view = default;
            return false;
        }

        // ───────────────────────── 增益 / 减益 ─────────────────────────

        public static void Record(EffectMessage effect)
        {
            if (effect == null || effect.TargetId == 0UL || !effect.Applied) return;

            bool buff = effect.EffectType is 0 or 1 or 2 or 3 or 4 or 5 or (int)Horizon.Game.Message.Enums.EffectType.Buff;
            if (effect.EffectType == (int)Horizon.Game.Message.Enums.EffectType.Debuff) buff = false;
            float ttl = Mathf.Max(1f, effect.RemainingDuration > 0f ? effect.RemainingDuration : effect.Duration);
            var view = new PartyStatusView
            {
                EffectId = effect.EffectId,
                Name = string.IsNullOrWhiteSpace(effect.EffectName) ? "效果" : effect.EffectName,
                IsBuff = buff,
                ExpiresAt = Time.TimeSinceStartup + ttl,
            };
            lock (Gate)
            {
                if (!Tracked.Contains(effect.TargetId)) return;
                if (!States.TryGetValue(effect.TargetId, out var list))
                    States[effect.TargetId] = list = new List<PartyStatusView>();
                list.RemoveAll(s => s.EffectId == view.EffectId);
                list.Add(view);
                _statusRevision++;
            }
        }

        public static PartyStatusView[] Get(ulong characterId)
        {
            lock (Gate)
            {
                if (!States.TryGetValue(characterId, out var list) || list.Count == 0)
                    return Array.Empty<PartyStatusView>();
                float now = Time.TimeSinceStartup;
                int before = list.Count;
                list.RemoveAll(s => s.ExpiresAt <= now);
                if (list.Count != before) _statusRevision++;
                return list.ToArray();
            }
        }

        /// <summary>最近一个状态的到期时刻（0 = 没有状态）。面板据此安排下一次刷新，不做轮询。</summary>
        public static float NextExpiry()
        {
            float now = Time.TimeSinceStartup;
            float next = 0f;
            lock (Gate)
            {
                foreach (var list in States.Values)
                {
                    foreach (var s in list)
                    {
                        if (s.ExpiresAt <= now) continue;
                        if (next <= 0f || s.ExpiresAt < next) next = s.ExpiresAt;
                    }
                }
            }
            return next;
        }

        public static void Clear(ulong characterId)
        {
            lock (Gate)
            {
                bool changed = States.Remove(characterId);
                if (Vitals.Remove(characterId)) changed = true;
                if (changed) _statusRevision++;
            }
        }
    }
}
